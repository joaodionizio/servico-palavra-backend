using System.Diagnostics;
using System.Globalization;
using ServicoPalavra.Api.Observability;

namespace ServicoPalavra.Api.Middleware;

public sealed class RequestTimingMiddleware(
    RequestDelegate next, ILogger<RequestTimingMiddleware> logger, IConfiguration configuration,
    OperationalTelemetry telemetry, OperationalLogBudget budget)
{
    private readonly double _slowMs = Math.Max(1, configuration.GetValue<double?>("Observability:SlowRequestThresholdMs") ?? 1000);

    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        var measurements = new RequestMeasurements();
        context.Features.Set(measurements);
        var active = telemetry.Enter();
        var revalidation = AuthenticationDiagnostics.IsRevalidation(context);
        context.Response.OnStarting(() =>
        {
            AuthenticationDiagnostics.GetCorrelationId(context);
            // Recovery timing can disclose account existence.
            if (!context.Request.Path.StartsWithSegments("/api/auth/password", StringComparison.OrdinalIgnoreCase))
                context.Response.Headers["Server-Timing"] = "app;dur=" + Stopwatch.GetElapsedTime(started).TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture);
            return Task.CompletedTask;
        });
        try
        {
            await next(context);
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var status = context.Response.StatusCode;
            var outcome = context.RequestAborted.IsCancellationRequested ? "cancelled" : status switch
            {
                429 => "rate_limited",
                503 when context.Response.Headers.ContainsKey("X-ServicoPalavra-Maintenance") => "maintenance",
                504 => "timeout",
                >= 500 when measurements.ConnectionFailures > 0 => "database_connection_error",
                >= 500 when measurements.CommandFailures > 0 => "database_command_error",
                >= 500 => "server_error",
                >= 400 => "client_error",
                _ => "success"
            };
            var route = OperationalTelemetry.Route(context);
            var method = OperationalTelemetry.Method(context.Request.Method);
            telemetry.Exit(route, method, status, elapsed, outcome);
            if (revalidation) AuthenticationDiagnostics.RecordRevalidation(context, elapsed);
            // Do not create a correlation from a request that has yet to pass transport validation.
            var correlation = AuthenticationDiagnostics.GetCorrelationId(context);
            var important = elapsed >= _slowMs || status >= 500 || status == 429 || outcome == "cancelled";
            if (budget.Request(important))
            {
                var trace = Activity.Current?.TraceId.ToHexString();
                var trustedTrace = trace == correlation.Replace("-", "", StringComparison.Ordinal) ? trace : null;
                logger.Log(important ? LogLevel.Warning : LogLevel.Information, new EventId(3301, "HttpRequest"),
                    "HTTP {Route} {Method} {StatusCode} {Outcome} {CorrelationId} {TraceId} {DurationMs} {SqlCommands} {SqlMs} {ConnectionOpens} {ConnectionMs} {CommandFailures} {ConnectionFailures} {ActiveAtStart}",
                    route, method, status, outcome, correlation, trustedTrace, Math.Round(elapsed, 1),
                    measurements.Commands, Math.Round(measurements.CommandMs, 1), measurements.Connections,
                    Math.Round(measurements.ConnectionMs, 1), measurements.CommandFailures, measurements.ConnectionFailures, active);
            }
        }
    }
}
