using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ServicoPalavra.Infrastructure.Email;

public sealed class PasswordResetEmailWorker(
    IServiceScopeFactory scopeFactory,
    PasswordResetQueueOptions options,
    PasswordResetQueueSignal signal,
    TimeProvider clock,
    ILogger<PasswordResetEmailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogWarning("Fila de recuperacao desativada por configuracao.");
            return;
        }

        var cleanupAfter = DateTime.MinValue;
        var consecutiveFailures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                DateTime? wake;
                using (var scope = scopeFactory.CreateScope())
                {
                    var queue = scope.ServiceProvider.GetRequiredService<PasswordResetEmailQueue>();
                    await queue.RecoverAsync(stoppingToken);
                    var now = clock.GetUtcNow().UtcDateTime;
                    if (now >= cleanupAfter)
                    {
                        await queue.CleanAsync(stoppingToken);
                        cleanupAfter = now.AddHours(1);
                    }

                    var job = await queue.ClaimAsync(stoppingToken);
                    if (job is not null)
                    {
                        var processor = scope.ServiceProvider.GetRequiredService<PasswordResetEmailProcessor>();
                        await processor.ProcessAsync(job, stoppingToken);
                        consecutiveFailures = 0;
                        continue;
                    }

                    wake = await queue.NextWakeAsync(stoppingToken);
                }

                consecutiveFailures = 0;
                await signal.WaitAsync(wake - clock.GetUtcNow().UtcDateTime, clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                logger.LogError("Falha operacional na fila de recuperacao de senha.");
                consecutiveFailures++;
                // Bound recovery probes when the DB is down. A new request or startup wakes the worker.
                var delay = consecutiveFailures <= 3 ? TimeSpan.FromSeconds(30 * consecutiveFailures) : (TimeSpan?)null;
                await signal.WaitAsync(delay, clock, stoppingToken);
            }
        }
    }
}
