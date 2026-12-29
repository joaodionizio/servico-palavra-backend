using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using ServicoPalavra.Api.RateLimiting;
using ServicoPalavra.Api.Observability;

namespace ServicoPalavra.Api.Middleware;

internal sealed class AuthenticationDiagnostics
{
    internal const string CorrelationHeader = "X-Correlation-ID";

    private sealed record Correlation(string Value);
    private sealed record Failure(string Reason);

    private static readonly Action<ILogger, string, string, int, double, Exception?> RevalidationLog =
        LoggerMessage.Define<string, string, int, double>(LogLevel.Information,
            new EventId(3201, "SessionRevalidation"),
            "Session revalidation {AuthOutcome} CorrelationId {CorrelationId} StatusCode {StatusCode} DurationMs {DurationMs:0.0}");

    private static readonly Action<ILogger, string, string, int, Exception?> FailureLog =
        LoggerMessage.Define<string, string, int>(LogLevel.Information,
            new EventId(3202, "AuthenticationFailure"),
            "Authentication failure {AuthOutcome} CorrelationId {CorrelationId} StatusCode {StatusCode}");

    internal static bool IsRevalidation(HttpContext context) =>
        HttpMethods.IsGet(context.Request.Method) && context.Request.Path.Equals("/api/auth/me", StringComparison.OrdinalIgnoreCase);

    internal static void MarkRevoked(HttpContext context) => context.Features.Set(new Failure("session_revoked"));

    internal static async Task ClassifyChallengeAsync(HttpContext context)
    {
        // The cookie handler caches its authentication result for this request.
        // Never log the raw failure message or any ticket/claim contents.
        var reason = context.Features.Get<Failure>()?.Reason;
        if (reason is null)
        {
            var result = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
            reason = result.Failure?.Message switch
            {
                "Ticket expired" => "session_expired",
                "Unprotect ticket failed" => "data_protection_failed",
                _ => result.None ? "session_missing" : "session_invalid"
            };
        }
        RecordFailure(context, reason);
    }

    internal static void RecordFailure(HttpContext context, string reason)
    {
        context.Features.Set(new Failure(reason));
        if (IsRevalidation(context)) return;
        if (context.RequestServices.GetRequiredService<OperationalLogBudget>().Auth())
            FailureLog(Logger(context), reason, GetCorrelationId(context), context.Response.StatusCode, null);
    }

    internal static void RecordRevalidation(HttpContext context, double durationMs)
    {
        var outcome = context.Features.Get<Failure>()?.Reason ?? (context.RequestAborted.IsCancellationRequested
            ? "cancelled"
            : context.Response.StatusCode switch
            {
                StatusCodes.Status200OK => "session_valid",
                StatusCodes.Status401Unauthorized => "session_invalid",
                StatusCodes.Status403Forbidden => "authorization_denied",
                StatusCodes.Status429TooManyRequests => "rate_limited",
                StatusCodes.Status503ServiceUnavailable when context.Response.Headers.ContainsKey("X-ServicoPalavra-Maintenance") => "maintenance",
                StatusCodes.Status504GatewayTimeout => "timeout",
                >= 500 => "backend_unavailable",
                _ => "unexpected_response"
            });
        if (context.RequestServices.GetRequiredService<OperationalLogBudget>().Auth())
            RevalidationLog(Logger(context), outcome, GetCorrelationId(context), context.Response.StatusCode, durationMs, null);
    }

    internal static string GetCorrelationId(HttpContext context)
    {
        if (context.Features.Get<Correlation>() is { } existing) return existing.Value;

        var supplied = context.Request.Headers[CorrelationHeader];
        // Only a verified transport may supply a correlation ID. Direct or
        // rejected requests receive an independent random ID.
        var correlationId = context.Features.Get<VerifiedClientIdentity>() is not null && supplied.Count == 1
            && Guid.TryParseExact(supplied[0], "D", out var parsed) ? parsed : Guid.NewGuid();
        var value = correlationId.ToString("D");
        context.Features.Set(new Correlation(value));
        if (!context.Response.HasStarted) context.Response.Headers[CorrelationHeader] = value;
        return value;
    }

    private static ILogger Logger(HttpContext context) => context.RequestServices.GetRequiredService<ILogger<AuthenticationDiagnostics>>();
}
