using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Application.Common;

namespace ServicoPalavra.Infrastructure.Email;

public sealed class PasswordResetEmailWorker : BackgroundService
{
    private readonly IPasswordResetEmailQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PasswordResetEmailWorker> _logger;
    private readonly PasswordRecoveryAvailability _recovery;
    private readonly MaintenanceSettings _maintenance;

    public PasswordResetEmailWorker(
        IPasswordResetEmailQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<PasswordResetEmailWorker> logger,
        PasswordRecoveryAvailability recovery,
        MaintenanceSettings maintenance)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
        _recovery = recovery;
        _maintenance = maintenance;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_recovery.Enabled || _maintenance.Mode != MaintenanceMode.Open) return;

        await foreach (var job in _queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var sender = scope.ServiceProvider.GetRequiredService<IPasswordResetEmailSender>();
                await sender.SendPasswordResetAsync(
                    job.Email,
                    job.Nome,
                    job.UserId,
                    job.EncodedToken,
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Falha ao processar email de recuperacao de senha em background.");
            }
        }
    }
}
