namespace ServicoPalavra.Api.Middleware;

internal sealed class RequestDrain
{
    private readonly object _gate = new();
    private readonly ILogger<RequestDrain> _logger;
    private bool _stopping;
    private int _active;

    public RequestDrain(IHostApplicationLifetime lifetime, ILogger<RequestDrain> logger)
    {
        _logger = logger;
        lifetime.ApplicationStopping.Register(Stop);
    }

    internal bool TryEnter()
    {
        lock (_gate)
        {
            if (_stopping) return false;
            _active++;
            return true;
        }
    }

    internal void Exit()
    {
        lock (_gate)
        {
            _active--;
            if (_stopping && _active == 0) _logger.LogInformation("HTTP request drain complete.");
        }
    }

    private void Stop()
    {
        lock (_gate)
        {
            _stopping = true;
            _logger.LogInformation("HTTP admission stopped. In-flight requests: {ActiveRequests}", _active);
            if (_active == 0) _logger.LogInformation("HTTP request drain complete.");
        }
    }
}
