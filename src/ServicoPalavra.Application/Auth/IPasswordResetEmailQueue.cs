namespace ServicoPalavra.Application.Auth;

public interface IPasswordResetEmailQueue
{
    Task RequestAsync(string normalizedEmail, Guid? userId, string? securityStamp, CancellationToken cancellationToken = default);
}
