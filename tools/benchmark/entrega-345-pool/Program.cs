using System.Diagnostics;
using System.Text.Json;
using Npgsql;

// The caller supplies only the loopback endpoint of the disposable database.
var port = int.Parse(args[0]);
var cs = new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = port, Database = "sp345lab", Username = "sp345lab",
    ApplicationName = "sp345-pool", MinPoolSize = 0, MaxPoolSize = 2,
    Timeout = 1, CommandTimeout = 5, SslMode = SslMode.Disable
};
await using var source = NpgsqlDataSource.Create(cs.ConnectionString);
static void Emit(object value) => Console.WriteLine(JsonSerializer.Serialize(value));
var defaults = new NpgsqlConnectionStringBuilder();
Emit(new { stage = "defaults", pooling = defaults.Pooling, min = defaults.MinPoolSize,
    max = defaults.MaxPoolSize, idle_seconds = defaults.ConnectionIdleLifetime,
    lifetime_seconds = defaults.ConnectionLifetime, timeout_seconds = defaults.Timeout,
    command_seconds = defaults.CommandTimeout, reset_disabled = defaults.NoResetOnClose });
static async Task<object?> Scalar(NpgsqlConnection c, string sql)
{
    await using var cmd = new NpgsqlCommand(sql, c);
    return await cmd.ExecuteScalarAsync();
}
var pids = new HashSet<int>();
var opens = new List<double>();
for (var i = 0; i < 20; i++)
{
    var sw = Stopwatch.StartNew();
    await using var c = await source.OpenConnectionAsync();
    opens.Add(sw.Elapsed.TotalMilliseconds);
    pids.Add((int)(await Scalar(c, "SELECT pg_backend_pid()"))!);
    if (i == 0) await Scalar(c, "SELECT set_config('application_name','sp345-dirty',false)");
    if (i == 1)
    {
        var name = (string)(await Scalar(c, "SELECT current_setting('application_name')"))!;
        if (name != "sp345-pool") throw new Exception("Pool reset failed");
    }
}
Emit(new { stage = "pool_reuse", logical = opens.Count, physical_pids = pids.Count,
    open_p50_ms = opens.Order().ElementAt(opens.Count / 2), open_max_ms = opens.Max(), reset_verified = true });

await using (var first = await source.OpenConnectionAsync())
await using (var second = await source.OpenConnectionAsync())
{
    var sw = Stopwatch.StartNew();
    using var cancel = new CancellationTokenSource(150);
    try
    {
        await using var unexpected = await source.OpenConnectionAsync(cancel.Token);
        throw new Exception("Expected cancellation");
    }
    catch (OperationCanceledException)
    {
        Emit(new { stage = "pool_cancel", elapsed_ms = sw.Elapsed.TotalMilliseconds });
    }
    sw.Restart();
    try
    {
        await using var unexpected = await source.OpenConnectionAsync();
        throw new Exception("Expected timeout");
    }
    catch (NpgsqlException e) when (e.InnerException is TimeoutException)
    {
        Emit(new { stage = "pool_timeout", elapsed_ms = sw.Elapsed.TotalMilliseconds });
    }
}
var waits = new double[8];
var concurrentPids = new int[8];
await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
{
    var sw = Stopwatch.StartNew();
    await using var c = await source.OpenConnectionAsync();
    waits[i] = sw.Elapsed.TotalMilliseconds;
    concurrentPids[i] = (int)(await Scalar(c, "SELECT pg_backend_pid() FROM pg_sleep(0.08)"))!;
}));
Emit(new { stage = "pool_saturation", logical = 8, physical_pids = concurrentPids.Distinct().Count(),
    wait_p50_ms = waits.Order().ElementAt(4), wait_max_ms = waits.Max() });

await using (var c = await source.OpenConnectionAsync())
{
    using var cancel = new CancellationTokenSource(150);
    await using var command = new NpgsqlCommand("SELECT pg_sleep(5)", c);
    try
    {
        await command.ExecuteNonQueryAsync(cancel.Token);
        throw new Exception("Expected command cancellation");
    }
    catch (OperationCanceledException) { Emit(new { stage = "command_cancel", detected = true }); }
    if ((int)(await Scalar(c, "SELECT 1"))! != 1) throw new Exception("Connection did not recover");
}

int killed;
await using (var victim = await source.OpenConnectionAsync())
{
    killed = (int)(await Scalar(victim, "SELECT pg_backend_pid()"))!;
    // A separate unpooled connection can terminate only this lab's own backend.
    var admin = new NpgsqlConnectionStringBuilder(cs.ConnectionString) { Pooling = false };
    await using var control = new NpgsqlConnection(admin.ConnectionString);
    await control.OpenAsync();
    await Scalar(control, $"SELECT pg_terminate_backend({killed})");
    try
    {
        await Scalar(victim, "SELECT 1");
        throw new Exception("Expected terminated connection");
    }
    catch (NpgsqlException) { Emit(new { stage = "pool_transient_failure", detected = true }); }
}
await using (var recovered = await source.OpenConnectionAsync())
{
    var pid = (int)(await Scalar(recovered, "SELECT pg_backend_pid()"))!;
    Emit(new { stage = "pool_recovery", recovered = true, different_pid = pid != killed });
}
