using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Routing;

namespace ServicoPalavra.Api.Observability;

// Process-local limits keep log volume bounded even during an outage.
public sealed class OperationalLogBudget
{
    private readonly object _gate = new();
    private long _window = Stopwatch.GetTimestamp();
    private long _dayStarted = Stopwatch.GetTimestamp();
    private int _requests, _auth, _suppressed, _sequence, _dailyRequests, _dailyAuth;

    public bool Request(bool important)
    {
        lock (_gate)
        {
            Rotate();
            if (!important && ++_sequence % 100 != 0) return false;
            if (_requests < 60 && _dailyRequests < 600)
            {
                _requests++;
                _dailyRequests++;
                return true;
            }
            _suppressed++;
            return false;
        }
    }

    public bool Auth()
    {
        lock (_gate)
        {
            Rotate();
            if (_auth < 120 && _dailyAuth < 600)
            {
                _auth++;
                _dailyAuth++;
                return true;
            }
            _suppressed++;
            return false;
        }
    }

    public int TakeSuppressed()
    {
        lock (_gate)
        {
            var value = _suppressed;
            _suppressed = 0;
            return value;
        }
    }

    private void Rotate()
    {
        if (Stopwatch.GetElapsedTime(_dayStarted) >= TimeSpan.FromHours(24))
        {
            _dayStarted = Stopwatch.GetTimestamp();
            _dailyRequests = _dailyAuth = 0;
        }
        if (Stopwatch.GetElapsedTime(_window) < TimeSpan.FromMinutes(1)) return;
        _window = Stopwatch.GetTimestamp();
        _requests = _auth = _sequence = 0;
    }
}

public sealed class RequestMeasurements
{
    private int _commands, _connections, _commandFailures, _connectionFailures;
    private long _commandTicks, _connectionTicks;

    public int Commands => Volatile.Read(ref _commands);
    public int Connections => Volatile.Read(ref _connections);
    public int CommandFailures => Volatile.Read(ref _commandFailures);
    public int ConnectionFailures => Volatile.Read(ref _connectionFailures);
    public double CommandMs => TimeSpan.FromTicks(Interlocked.Read(ref _commandTicks)).TotalMilliseconds;
    public double ConnectionMs => TimeSpan.FromTicks(Interlocked.Read(ref _connectionTicks)).TotalMilliseconds;

    public void Command(TimeSpan duration, bool failed)
    {
        Interlocked.Increment(ref _commands);
        Interlocked.Add(ref _commandTicks, duration.Ticks);
        if (failed) Interlocked.Increment(ref _commandFailures);
    }

    public void Connection(TimeSpan duration, bool failed)
    {
        Interlocked.Increment(ref _connections);
        Interlocked.Add(ref _connectionTicks, duration.Ticks);
        if (failed) Interlocked.Increment(ref _connectionFailures);
    }
}

public sealed class OperationalTelemetry : IDisposable
{
    public const string MeterName = "ServicoPalavra.Operations";
    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _requests;
    private readonly Histogram<double> _latency;
    private readonly Counter<long> _commands;
    private readonly Histogram<double> _sqlDuration;
    private readonly Histogram<double> _connectionDuration;
    private int _active, _peak;

    public OperationalTelemetry()
    {
        _requests = _meter.CreateCounter<long>("http.server.requests");
        _latency = _meter.CreateHistogram<double>("http.server.duration", "ms");
        _commands = _meter.CreateCounter<long>("db.client.commands");
        _sqlDuration = _meter.CreateHistogram<double>("db.client.command.duration", "ms");
        _connectionDuration = _meter.CreateHistogram<double>("db.client.connection.open.duration", "ms");
        _meter.CreateObservableGauge("http.server.active_requests", () => Volatile.Read(ref _active));
    }

    public int Enter()
    {
        var active = Interlocked.Increment(ref _active);
        int previous;
        do { previous = Volatile.Read(ref _peak); }
        while (active > previous && Interlocked.CompareExchange(ref _peak, active, previous) != previous);
        return active;
    }

    public void Exit(string route, string method, int status, double duration, string outcome)
    {
        Interlocked.Decrement(ref _active);
        var tags = new TagList { { "http.route", route }, { "http.request.method", method },
            { "http.response.status_code", status }, { "outcome", outcome } };
        _requests.Add(1, tags);
        _latency.Record(duration, tags);
    }

    public void Command(TimeSpan duration, bool failed)
    {
        var tags = new TagList { { "outcome", failed ? "failed" : "success" } };
        _commands.Add(1, tags);
        _sqlDuration.Record(duration.TotalMilliseconds, tags);
    }

    public void Connection(TimeSpan duration, bool failed) =>
        _connectionDuration.Record(duration.TotalMilliseconds, new KeyValuePair<string, object?>("outcome", failed ? "failed" : "success"));

    public (int Active, int Peak) Snapshot() => (Volatile.Read(ref _active), Interlocked.Exchange(ref _peak, Volatile.Read(ref _active)));
    public void Dispose() => _meter.Dispose();

    public static string Route(HttpContext context) =>
        (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";

    public static string Method(string method) => method switch
    {
        "GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD" or "OPTIONS" => method,
        _ => "OTHER"
    };
}

public sealed class ProcessTelemetryService(
    OperationalTelemetry telemetry, OperationalLogBudget budget, ILogger<ProcessTelemetryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var process = Process.GetCurrentProcess();
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        var previousCpu = process.TotalProcessorTime;
        var previousTime = Stopwatch.GetTimestamp();
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                process.Refresh();
                var now = Stopwatch.GetTimestamp();
                var cpu = process.TotalProcessorTime;
                var elapsed = Stopwatch.GetElapsedTime(previousTime, now).TotalMilliseconds;
                var (active, peak) = telemetry.Snapshot();
                logger.LogInformation(new EventId(3303, "ProcessResources"),
                    "Process resources {WorkingSetBytes} {CpuPercent} {ActiveRequests} {PeakRequests} {SuppressedLogs}",
                    process.WorkingSet64, Math.Round((cpu - previousCpu).TotalMilliseconds / elapsed * 100, 1),
                    active, peak, budget.TakeSuppressed());
                previousCpu = cpu;
                previousTime = now;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
