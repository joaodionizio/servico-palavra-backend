using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using ServicoPalavra.Application.Auth;

namespace ServicoPalavra.Infrastructure.Email;

internal sealed class MailjetPasswordResetEmailSender(
    HttpClient client,
    IConfiguration configuration,
    TimeProvider clock) : IPasswordResetEmailSender
{
    private static readonly Uri SendEndpoint = new("https://api.mailjet.com/v3.1/send");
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
        var payload = new
        {
            SandboxMode = false,
            Messages = new[]
            {
                new
                {
                    From = new { Email = settings.FromAddress, Name = settings.FromName },
                    To = new[] { new { Email = email } },
                    Subject = PasswordResetEmailMessage.Subject,
                    HTMLPart = message.Html,
                    TextPart = message.Text,
                    TrackOpens = "disabled",
                    TrackClicks = "disabled"
                }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, SendEndpoint)
        {
            Content = JsonContent.Create(payload, options: JsonSerializerOptions.Default)
        };
        var credentials = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{settings.ApiKey}:{settings.SecretKey}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        using var deadline = new CancellationTokenSource(settings.Timeout, clock);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return await ReadMessageResultAsync(response, email, attempt.Token);
            }

            throw ClassifyRejection(response.StatusCode, response.Headers);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new PasswordResetEmailException(PasswordResetEmailFailure.TimedOut);
        }
        catch (HttpRequestException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new PasswordResetEmailException(deadline.IsCancellationRequested
                ? PasswordResetEmailFailure.TimedOut
                : PasswordResetEmailFailure.TransientFailure);
        }
    }

    private async Task<PasswordResetEmailAcceptance> ReadMessageResultAsync(
        HttpResponseMessage response, string email, CancellationToken cancellationToken)
    {
        try
        {
            await response.Content.LoadIntoBufferAsync(ResponseBodyLimit, cancellationToken);
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (TryGetSingleObject(json.RootElement, "Messages", out var message)
                && message.TryGetProperty("Status", out var status) && status.ValueKind == JsonValueKind.String)
            {
                if (status.GetString() == "error")
                {
                    throw ClassifyMessageErrors(message, response.Headers);
                }

                if (status.GetString() == "success"
                    && (!message.TryGetProperty("Errors", out var errors)
                        || errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() == 0)
                    && TryGetSingleObject(message, "To", out var recipient)
                    && recipient.TryGetProperty("Email", out var address) && address.ValueKind == JsonValueKind.String
                    && string.Equals(address.GetString(), email, StringComparison.OrdinalIgnoreCase)
                    && recipient.TryGetProperty("MessageID", out var id) && id.ValueKind == JsonValueKind.Number
                    && id.TryGetUInt64(out var messageId) && messageId > 0)
                {
                    return new PasswordResetEmailAcceptance(messageId.ToString(CultureInfo.InvariantCulture));
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or HttpRequestException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        throw new PasswordResetEmailException(PasswordResetEmailFailure.InvalidResponse, response.StatusCode);
    }

    private PasswordResetEmailException ClassifyMessageErrors(JsonElement message, HttpResponseHeaders headers)
    {
        if (!message.TryGetProperty("Errors", out var errors) || errors.ValueKind != JsonValueKind.Array)
        {
            return new PasswordResetEmailException(PasswordResetEmailFailure.InvalidResponse, HttpStatusCode.OK);
        }

        PasswordResetEmailException? failure = null;
        foreach (var error in errors.EnumerateArray())
        {
            if (error.ValueKind != JsonValueKind.Object || !error.TryGetProperty("StatusCode", out var status)
                || status.ValueKind != JsonValueKind.Number || !status.TryGetInt32(out var code) || code is < 400 or > 599)
            {
                return new PasswordResetEmailException(PasswordResetEmailFailure.InvalidResponse, HttpStatusCode.OK);
            }

            var current = ClassifyRejection((HttpStatusCode)code, headers);
            // A definitive error takes precedence over a temporary error for the same message.
            if (current.Failure is PasswordResetEmailFailure.AuthenticationRejected or PasswordResetEmailFailure.Rejected)
            {
                return current;
            }

            failure ??= current;
        }

        return failure ?? new PasswordResetEmailException(PasswordResetEmailFailure.InvalidResponse, HttpStatusCode.OK);
    }

    private PasswordResetEmailException ClassifyRejection(HttpStatusCode status, HttpResponseHeaders headers)
    {
        var failure = status switch
        {
            HttpStatusCode.Unauthorized => PasswordResetEmailFailure.AuthenticationRejected,
            HttpStatusCode.TooManyRequests => PasswordResetEmailFailure.RateLimited,
            HttpStatusCode.RequestTimeout => PasswordResetEmailFailure.TransientFailure,
            _ when (int)status >= 500 => PasswordResetEmailFailure.TransientFailure,
            _ when (int)status is >= 200 and < 300 => PasswordResetEmailFailure.InvalidResponse,
            _ => PasswordResetEmailFailure.Rejected
        };

        var retryAfter = failure is PasswordResetEmailFailure.RateLimited or PasswordResetEmailFailure.TransientFailure
            ? ReadRetryAfter(headers)
            : null;
        return new PasswordResetEmailException(failure, status, retryAfter);
    }

    private TimeSpan? ReadRetryAfter(HttpResponseHeaders headers)
    {
        if (headers.RetryAfter?.Delta is { } delay)
        {
            return delay;
        }

        if (headers.RetryAfter?.Date is { } date)
        {
            var remaining = date - clock.GetUtcNow();
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        return null;
    }

    private static bool TryGetSingleObject(JsonElement parent, string property, out JsonElement item)
    {
        item = default;
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(property, out var array)
            || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() != 1)
        {
            return false;
        }

        item = array[0];
        return item.ValueKind == JsonValueKind.Object;
    }

    private Settings ReadSettings()
    {
        var section = configuration.GetSection("Email:Mailjet");
        var key = section["ApiKey"]?.Trim();
        var secret = section["SecretKey"]?.Trim();
        var address = section["FromAddress"]?.Trim();
        var name = section["FromName"]?.Trim();
        var origin = configuration["Email:PasswordReset:FrontendBaseUrl"] ?? configuration["FRONTEND_BASE_URL"];

        if (!IsValidCredential(key) || key.Contains(':') || !IsValidCredential(secret)
            || !MailAddress.TryCreate(address, out var sender) || sender.Address != address
            || string.IsNullOrEmpty(name) || name.Any(char.IsControl)
            || !Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0
            || !int.TryParse(section["TimeoutSeconds"] ?? "10", NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds is < 1 or > 60)
        {
            throw new PasswordResetEmailException(PasswordResetEmailFailure.InvalidConfiguration);
        }

        return new Settings(key, secret, address, name, uri.GetLeftPart(UriPartial.Authority), TimeSpan.FromSeconds(seconds));
    }

    private static bool IsValidCredential([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? value) =>
        !string.IsNullOrEmpty(value) && value.All(character => character is >= '!' and <= '~');

    private sealed record Settings(
        string ApiKey, string SecretKey, string FromAddress, string FromName, string FrontendOrigin, TimeSpan Timeout);
}
