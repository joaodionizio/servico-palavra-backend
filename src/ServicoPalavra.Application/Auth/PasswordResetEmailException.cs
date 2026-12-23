using System.Net;

namespace ServicoPalavra.Application.Auth;

public enum PasswordResetEmailFailure
{
    InvalidConfiguration,
    AuthenticationRejected,
    Rejected,
    RateLimited,
    QuotaExhausted,
    TransientFailure,
    TimedOut,
    InvalidResponse
}

public sealed class PasswordResetEmailException(
    PasswordResetEmailFailure failure,
    HttpStatusCode? statusCode = null,
    TimeSpan? retryAfter = null) : Exception($"Password reset email attempt failed: {failure}.")
{
    public PasswordResetEmailFailure Failure { get; } = failure;
    public HttpStatusCode? StatusCode { get; } = statusCode;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
