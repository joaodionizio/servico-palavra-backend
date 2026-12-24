using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

// Loaded only by the disposable benchmark container.
public static class StartupHook
{
    private static long _commands, _opens, _sqlTicks, _openTicks;
    private static IDisposable? _listeners;
    private static readonly List<IDisposable> Subscriptions = [];

    public static void Initialize()
    {
        _listeners = DiagnosticListener.AllListeners.Subscribe(new Listeners());
        _ = Task.Run(Serve);
    }

    private sealed class Listeners : IObserver<DiagnosticListener>
    {
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore")
                Subscriptions.Add(listener.Subscribe(new Events(), name =>
                    name == "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted" ||
                    name == "Microsoft.EntityFrameworkCore.Database.Connection.ConnectionOpened"));
        }
        public void OnError(Exception error) { }
        public void OnCompleted() { }
    }

    private sealed class Events : IObserver<KeyValuePair<string, object?>>
    {
        public void OnNext(KeyValuePair<string, object?> item)
        {
            var duration = item.Value?.GetType().GetProperty("Duration")?.GetValue(item.Value) as TimeSpan? ?? TimeSpan.Zero;
            if (item.Key.EndsWith("CommandExecuted", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _commands);
                Interlocked.Add(ref _sqlTicks, duration.Ticks);
            }
            else
            {
                Interlocked.Increment(ref _opens);
                Interlocked.Add(ref _openTicks, duration.Ticks);
            }
        }
        public void OnError(Exception error) { }
        public void OnCompleted() { }
    }

    private static async Task Serve()
    {
        var listener = new TcpListener(IPAddress.Loopback, int.Parse(Environment.GetEnvironmentVariable("SP346_METRICS_PORT") ?? "9099"));
        listener.Start();
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var process = Process.GetCurrentProcess();
            var json = JsonSerializer.Serialize(new
            {
                cpu_ms = process.TotalProcessorTime.TotalMilliseconds, rss = process.WorkingSet64,
                allocated = GC.GetTotalAllocatedBytes(), gen0 = GC.CollectionCount(0),
                gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2),
                threads = ThreadPool.ThreadCount, pending = ThreadPool.PendingWorkItemCount,
                commands = Interlocked.Read(ref _commands), opens = Interlocked.Read(ref _opens),
                sql_ms = Interlocked.Read(ref _sqlTicks) / 10000d,
                open_ms = Interlocked.Read(ref _openTicks) / 10000d
            });
            await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes(json + "\n"));
        }
    }
}
