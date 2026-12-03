using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using ServicoPalavra.Application.Auth;

namespace ServicoPalavra.Infrastructure.Email;

internal sealed class BrevoPasswordResetEmailSender(
    HttpClient client,
    IConfiguration configuration,
    TimeProvider clock) : IPasswordResetEmailSender
{
    private static readonly Uri SendEndpoint = new("https://api.brevo.com/v3/smtp/email");
    private const string RateLimitResetHeader = "x-sib-ratelimit-reset";
    private const int ResponseBodyLimit = 8 * 1024;

    public async Task<PasswordResetEmailAcceptance> SendPasswordResetAsync(
        string email,
        string nome,
        Guid userId,
        string encodedToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = ReadSettings();
        var resetUrl = PasswordResetLinkBuilder.Build(settings.FrontendOrigin, userId, encodedToken);
        var message = PasswordResetEmailMessage.Create(nome, resetUrl);

        // The Brevo inline API takes one body format per request.
        var payload = new Dictionary<string, object>
        {
            ["sender"] = new { email = settings.FromAddress, name = settings.FromName },
            ["to"] = new[] { new { email, contactPixelTrackingConsent = false, removeTrackingPixel = true } },
            ["subject"] = PasswordResetEmailMessage.Subject,
            [settings.UsePlainText ? "textContent" : "htmlContent"] = settings.UsePlainText ? message.Text : message.Html
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, SendEndpoint) { Content = JsonContent.Create(payload) };
        request.Headers.Add("api-key", settings.ApiKey);
        using var deadline = new CancellationTokenSource(settings.Timeout, clock);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
            if (response.StatusCode == HttpStatusCode.Created)
            {
                var messageId = await ReadResponseFieldAsync(response.Content, "messageId", attempt.Token);
                if (string.IsNullOrWhiteSpace(messageId))
                {
                    throw new PasswordResetEmailException(PasswordResetEmailFailure.InvalidResponse, response.StatusCode);
                }

                return new PasswordResetEmailAcceptance(messageId);
            }

            throw await ClassifyRejectionAsync(response, attempt.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new PasswordResetEmailException(PasswordResetEmailFailure.TimedOut);
        }
        catch (HttpRequestException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new PasswordResetEmailException(PasswordResetEmailFailure.TransientFailure);
        }
    }

    private async Task<PasswordResetEmailException> ClassifyRejectionAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = response.StatusCode;
        var code = status is HttpStatusCode.BadRequest or HttpStatusCode.PaymentRequired
            or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
            ? await ReadResponseFieldAsync(response.Content, "code", cancellationToken)
            : null;

        var failure = (status, code) switch
        {
            (_, "not_enough_credits") => PasswordResetEmailFailure.QuotaExhausted,
            (HttpStatusCode.TooManyRequests, _) => PasswordResetEmailFailure.RateLimited,
            (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, _) => PasswordResetEmailFailure.AuthenticationRejected,
            (HttpStatusCode.RequestTimeout, _) => PasswordResetEmailFailure.TransientFailure,
            _ when (int)status >= 500 => PasswordResetEmailFailure.TransientFailure,
            _ when response.IsSuccessStatusCode => PasswordResetEmailFailure.InvalidResponse,
            _ => PasswordResetEmailFailure.Rejected
        };

        var retryAfter = failure is PasswordResetEmailFailure.RateLimited or PasswordResetEmailFailure.QuotaExhausted
            or PasswordResetEmailFailure.TransientFailure ? ReadRetryAfter(response, failure) : null;
        return new PasswordResetEmailException(failure, status, retryAfter);
    }

    private TimeSpan? ReadRetryAfter(HttpResponseMessage response, PasswordResetEmailFailure failure)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delay)
        {
            return delay;
        }

        if (retryAfter?.Date is { } date)
        {
            var remaining = date - clock.GetUtcNow();
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        // This header describes API throttling, not the email quota period.
        if (failure == PasswordResetEmailFailure.RateLimited
            && response.Headers.TryGetValues(RateLimitResetHeader, out var values)
            && int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return TimeSpan.FromSeconds(seconds);
        }

        return null;
    }

    private static async Task<string?> ReadResponseFieldAsync(
        HttpContent content, string field, CancellationToken cancellationToken)
    {
        try
        {
            await content.LoadIntoBufferAsync(ResponseBodyLimit, cancellationToken);
            using var stream = await content.ReadAsStreamAsync(cancellationToken);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty(field, out var value)
                && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (Exception exception) when (exception is JsonException or HttpRequestException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private Settings ReadSettings()
    {
        var section = configuration.GetSection("Email:Brevo");
        var key = section["ApiKey"]?.Trim();
        var address = section["FromAddress"]?.Trim();
        var name = section["FromName"]?.Trim();
        var format = (section["BodyFormat"] ?? "html").Trim().ToLowerInvariant();
        var origin = configuration["Email:PasswordReset:FrontendBaseUrl"] ?? configuration["FRONTEND_BASE_URL"];

        if (string.IsNullOrEmpty(key) || key.Any(character => character is < '!' or > '~')
            || !MailAddress.TryCreate(address, out var sender) || sender.Address != address
            || string.IsNullOrEmpty(name) || name.Any(char.IsControl)
            || !Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0
            || format is not ("html" or "text")
            || !int.TryParse(section["TimeoutSeconds"] ?? "10", NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds is < 1 or > 60)
        {
            throw new PasswordResetEmailException(PasswordResetEmailFailure.InvalidConfiguration);
        }

        return new Settings(key, address, name, uri.GetLeftPart(UriPartial.Authority), format == "text", TimeSpan.FromSeconds(seconds));
    }

    private sealed record Settings(
        string ApiKey, string FromAddress, string FromName, string FrontendOrigin, bool UsePlainText, TimeSpan Timeout);
}
