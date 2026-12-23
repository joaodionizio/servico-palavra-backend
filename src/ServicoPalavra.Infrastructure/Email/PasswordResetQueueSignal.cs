namespace ServicoPalavra.Infrastructure.Email;

public sealed class PasswordResetQueueSignal : IDisposable
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Notify()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Several requests can share one wakeup.
        }
    }

    public async Task WaitAsync(TimeSpan? delay, TimeProvider clock, CancellationToken token)
    {
        if (delay is null)
        {
            await _signal.WaitAsync(token);
            return;
        }

        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        using var deadline = new CancellationTokenSource(delay.Value, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        try
        {
            await _signal.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
        {
        }
    }

    public void Dispose() => _signal.Dispose();
}
