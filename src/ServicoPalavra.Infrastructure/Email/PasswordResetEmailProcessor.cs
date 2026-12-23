using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Domain.Entities;

namespace ServicoPalavra.Infrastructure.Email;

public sealed class PasswordResetEmailProcessor(
    PasswordResetEmailQueue queue,
    PasswordResetQueueOptions options,
    UserManager<ApplicationUser> users,
    IPasswordResetEmailSender sender,
    TimeProvider clock,
    ILogger<PasswordResetEmailProcessor> logger)
{
    public async Task ProcessAsync(PasswordResetEmailWork job, CancellationToken stoppingToken = default)
    {
        if (!options.Enabled) return;

        var user = job.UserId is { } id ? await users.FindByIdAsync(id.ToString()) : null;
        if (user is not { Ativo: true, SecurityStamp: { } stamp, NormalizedEmail: { } normalized, Email: { } email }
            || job.StampFingerprint != options.StampFingerprint(user.Id, stamp)
            || job.IdentityKey != options.IdentityKey(normalized))
        {
            await queue.CompleteAsync(job, PasswordResetEmailState.Expired, token: stoppingToken);
            return;
        }

        // Generate only for the still-current identity. No token enters the database.
        var resetToken = await users.GeneratePasswordResetTokenAsync(user);
        var encodedToken = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(resetToken));
        var reservation = await queue.ReserveDispatchAsync(job, user.Id, stamp, normalized, stoppingToken);
        if (reservation != DispatchReservationResult.Reserved)
        {
            if (reservation == DispatchReservationResult.QuotaExhausted)
            {
                logger.LogWarning("Orcamento de recuperacao de senha esgotado.");
            }

            await queue.CompleteAsync(job, reservation == DispatchReservationResult.Stale
                ? PasswordResetEmailState.Expired : PasswordResetEmailState.DefinitiveFailure, token: stoppingToken);
            return;
        }

        // No DB transaction survives the durable reservation. Losing this process
        // after the marker commits is treated as possibly accepted by the provider.
        if (!await queue.CanDispatchAsync(job, user.Id, stamp, normalized, email, stoppingToken))
        {
            await queue.CompleteAsync(job, PasswordResetEmailState.Expired, token: stoppingToken);
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var deadline = job.ExpiresAt < job.LeaseUntil!.Value ? job.ExpiresAt : job.LeaseUntil.Value;
        var remaining = deadline - now;
        if (remaining <= TimeSpan.Zero)
        {
            await queue.CompleteAsync(job, PasswordResetEmailState.Expired, token: stoppingToken);
            return;
        }

        PasswordResetEmailState state;
        DateTime? retryAt = null;
        using var timeout = new CancellationTokenSource(remaining < TimeSpan.FromSeconds(60) ? remaining : TimeSpan.FromSeconds(60), clock);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
        try
        {
            await sender.SendPasswordResetAsync(email, user.Nome, user.Id, encodedToken, attempt.Token);
            state = PasswordResetEmailState.Accepted;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Startup recovery records the abandoned dispatch as indeterminate.
            throw;
        }
        catch (PasswordResetEmailException exception)
        {
            logger.LogWarning(
                "Envio de recuperacao de senha falhou. Categoria: {Failure}. Status HTTP: {StatusCode}. Aguardar: {RetryAfter}.",
                exception.Failure, (int?)exception.StatusCode, exception.RetryAfter);

            state = exception.Failure switch
            {
                PasswordResetEmailFailure.RateLimited => PasswordResetEmailState.DefinitiveFailure,
                PasswordResetEmailFailure.InvalidConfiguration or PasswordResetEmailFailure.AuthenticationRejected
                    or PasswordResetEmailFailure.Rejected or PasswordResetEmailFailure.QuotaExhausted => PasswordResetEmailState.DefinitiveFailure,
                _ => PasswordResetEmailState.Indeterminate
            };

            // A documented 429 explicitly rejects the attempt. Transport errors,
            // timeouts, 5xx and malformed successful replies may have accepted it.
            if (exception.Failure == PasswordResetEmailFailure.RateLimited)
            {
                retryAt = CalculateRetryAt(job, clock.GetUtcNow().UtcDateTime, exception.RetryAfter, Random.Shared.Next(0, 6));
                if (retryAt is not null)
                {
                    state = PasswordResetEmailState.Pending;
                }
            }
        }
        catch (Exception)
        {
            logger.LogError("Falha inesperada ao processar email de recuperacao de senha em background.");
            state = PasswordResetEmailState.Indeterminate;
        }

        await queue.CompleteAsync(job, state, retryAt, stoppingToken);
        if (state == PasswordResetEmailState.Accepted)
        {
            logger.LogDebug("Email de recuperacao de senha aceito pelo provedor.");
        }
    }

    public static DateTime? CalculateRetryAt(PasswordResetEmailWork job, DateTime now, TimeSpan? retryAfter, int jitterSeconds)
    {
        var attempts = job.Attempts + 1;
        if (attempts >= PasswordResetQueueOptions.MaxAttempts)
        {
            return null;
        }

        var backoff = TimeSpan.FromSeconds(15 * Math.Pow(2, attempts - 1));
        var delay = retryAfter is { } requested && requested > backoff ? requested : backoff;
        var jitter = TimeSpan.FromSeconds(jitterSeconds);
        return delay < job.ExpiresAt - now - jitter ? now + delay + jitter : null;
    }
}
