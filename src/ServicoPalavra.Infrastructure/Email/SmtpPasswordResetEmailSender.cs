using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Microsoft.Extensions.Configuration;
using ServicoPalavra.Application.Auth;

namespace ServicoPalavra.Infrastructure.Email;

public sealed class SmtpPasswordResetEmailSender : IPasswordResetEmailSender
{
    private readonly IConfiguration _configuration;

    public SmtpPasswordResetEmailSender(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public async Task<PasswordResetEmailAcceptance> SendPasswordResetAsync(
        string email,
        string nome,
        Guid userId,
        string encodedToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var frontendBaseUrl = Read("Email:PasswordReset:FrontendBaseUrl", "FRONTEND_BASE_URL");
        var host = Read("Email:Smtp:Host", "SMTP_HOST");
        var fromAddress = Read("Email:Smtp:FromAddress", "SMTP_FROM_ADDRESS");

        if (!PasswordResetLinkBuilder.IsValidOrigin(frontendBaseUrl)
            || string.IsNullOrWhiteSpace(host)
            || string.IsNullOrWhiteSpace(fromAddress))
        {
            throw new PasswordResetEmailException(PasswordResetEmailFailure.InvalidConfiguration);
        }

        var resetUrl = PasswordResetLinkBuilder.Build(frontendBaseUrl, userId, encodedToken);
        var content = PasswordResetEmailMessage.Create(nome, resetUrl);
        var fromName = Read("Email:Smtp:FromName", "SMTP_FROM_NAME") ?? "Servico da Palavra";
        var userName = Read("Email:Smtp:UserName", "SMTP_USERNAME");
        var password = Read("Email:Smtp:Password", "SMTP_PASSWORD");
        var port = ReadInt("Email:Smtp:Port", "SMTP_PORT", 587);
        var enableSsl = ReadBool("Email:Smtp:EnableSsl", "SMTP_ENABLE_SSL", true);

        try
        {
            using var message = new MailMessage
            {
                From = new MailAddress(fromAddress, fromName, Encoding.UTF8),
                Subject = PasswordResetEmailMessage.Subject,
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8,
                Body = content.Text
            };
            message.To.Add(new MailAddress(email));
            message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(content.Html, Encoding.UTF8, MediaTypeNames.Text.Html));

            using var client = new SmtpClient(host, port)
            {
                EnableSsl = enableSsl,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false
            };

            if (!string.IsNullOrWhiteSpace(userName))
            {
                client.Credentials = new NetworkCredential(userName, password ?? string.Empty);
            }

            await client.SendMailAsync(message, cancellationToken);
            return new PasswordResetEmailAcceptance();
        }
        catch (SmtpException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var status = (int)exception.StatusCode;
            var failure = status is >= 400 and < 500 or (int)SmtpStatusCode.GeneralFailure
                ? PasswordResetEmailFailure.TransientFailure
                : PasswordResetEmailFailure.Rejected;
            throw new PasswordResetEmailException(failure);
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException)
        {
            throw new PasswordResetEmailException(PasswordResetEmailFailure.Rejected);
        }
    }

    private string? Read(string configKey, string envKey) =>
        _configuration[configKey] ?? _configuration[envKey];

    private int ReadInt(string configKey, string envKey, int fallback) =>
        int.TryParse(Read(configKey, envKey), out var value) ? value : fallback;

    private bool ReadBool(string configKey, string envKey, bool fallback) =>
        bool.TryParse(Read(configKey, envKey), out var value) ? value : fallback;
}
