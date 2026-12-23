namespace ServicoPalavra.Application.Auth;

public interface IPasswordResetEmailSender
{
    Task<PasswordResetEmailAcceptance> SendPasswordResetAsync(
        string email,
        string nome,
        Guid userId,
        string encodedToken,
        CancellationToken cancellationToken = default);
}

// Acceptance means the provider took responsibility for the message.
// Delivery and bounces are reported separately by the provider.
public sealed class PasswordResetEmailAcceptance(string? providerMessageId = null)
{
    public string? ProviderMessageId { get; } = providerMessageId;
}
