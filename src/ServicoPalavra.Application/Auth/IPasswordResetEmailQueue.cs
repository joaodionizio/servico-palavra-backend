namespace ServicoPalavra.Application.Auth;

public interface IPasswordResetEmailQueue
{
    bool Enabled { get; }
    Task RequestAsync(string normalizedEmail, Guid? userId, string? securityStamp, CancellationToken cancellationToken = default);
}
