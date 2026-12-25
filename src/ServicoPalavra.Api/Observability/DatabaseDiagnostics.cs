using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ServicoPalavra.Api.Observability;

// Durations cover command execution to reader creation, not reader consumption.
// No command text, parameters, connection strings or exception messages are read.
public sealed class CommandDiagnostics(IHttpContextAccessor accessor, OperationalTelemetry telemetry) : DbCommandInterceptor
{
    private void Record(TimeSpan duration, bool failed)
    {
        accessor.HttpContext?.Features.Get<RequestMeasurements>()?.Command(duration, failed);
        telemetry.Command(duration, failed);
    }

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData data, DbDataReader result)
    { Record(data.Duration, false); return result; }
    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData data, DbDataReader result, CancellationToken token = default)
    { Record(data.Duration, false); return ValueTask.FromResult(result); }
    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData data, int result)
    { Record(data.Duration, false); return result; }
    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData data, int result, CancellationToken token = default)
    { Record(data.Duration, false); return ValueTask.FromResult(result); }
    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData data, object? result)
    { Record(data.Duration, false); return result; }
    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData data, object? result, CancellationToken token = default)
    { Record(data.Duration, false); return ValueTask.FromResult(result); }
    public override void CommandFailed(DbCommand command, CommandErrorEventData data) => Record(data.Duration, true);
    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData data, CancellationToken token = default)
    { Record(data.Duration, true); return Task.CompletedTask; }
    public override void CommandCanceled(DbCommand command, CommandEndEventData data) => Record(data.Duration, true);
    public override Task CommandCanceledAsync(DbCommand command, CommandEndEventData data, CancellationToken token = default)
    { Record(data.Duration, true); return Task.CompletedTask; }
}

public sealed class ConnectionDiagnostics(IHttpContextAccessor accessor, OperationalTelemetry telemetry,
    IConfiguration configuration, ILogger<ConnectionDiagnostics> logger) : DbConnectionInterceptor
{
    private readonly bool _startupDiagnostics = string.Equals(configuration["STARTUP_DIAGNOSTICS"], "true", StringComparison.OrdinalIgnoreCase);

    private void Record(TimeSpan duration, bool failed)
    {
        accessor.HttpContext?.Features.Get<RequestMeasurements>()?.Connection(duration, failed);
        telemetry.Connection(duration, failed);
        if (_startupDiagnostics && accessor.HttpContext is null)
            logger.LogInformation(new EventId(3302, "BootstrapStage"), "Bootstrap {Stage} {DurationMs}",
                failed ? "database_connection_failed" : "database_connection", Math.Round(duration.TotalMilliseconds, 1));
    }
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData data) => Record(data.Duration, false);
    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData data, CancellationToken token = default)
    { Record(data.Duration, false); return Task.CompletedTask; }
    public override void ConnectionFailed(DbConnection connection, ConnectionErrorEventData data) => Record(data.Duration, true);
    public override Task ConnectionFailedAsync(DbConnection connection, ConnectionErrorEventData data, CancellationToken token = default)
    { Record(data.Duration, true); return Task.CompletedTask; }
    public override void ConnectionCanceled(DbConnection connection, ConnectionEndEventData data) => Record(data.Duration, true);
    public override Task ConnectionCanceledAsync(DbConnection connection, ConnectionEndEventData data, CancellationToken token = default)
    { Record(data.Duration, true); return Task.CompletedTask; }
}
