using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Infrastructure.Persistence;

namespace ServicoPalavra.Infrastructure.Email;

public enum DispatchReservationResult
{
    Stale,
    QuotaExhausted,
    Reserved
}

public sealed class PasswordResetEmailQueue(
    AppDbContext db,
    PasswordResetQueueOptions options,
    PasswordResetQueueSignal signal,
    TimeProvider clock,
    ILogger<PasswordResetEmailQueue> logger) : IPasswordResetEmailQueue
{
    public bool Enabled => options.Enabled;

    // Serialize short admission and quota transactions across PostgreSQL instances.
    // SQLite uses its write transaction lock in local development/tests.
    private Task LockAsync(CancellationToken token) => db.Database.IsNpgsql()
        ? db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(72323003)", token)
        : Task.CompletedTask;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task RequestAsync(string normalizedEmail, Guid? userId, string? securityStamp, CancellationToken cancellationToken = default)
    {
        if (!options.Enabled)
        {
            logger.LogWarning("Fila de recuperacao de senha indisponivel por configuracao.");
            return;
        }

        var key = options.IdentityKey(normalizedEmail);
        var stamp = userId is { } id && !string.IsNullOrEmpty(securityStamp)
            ? options.StampFingerprint(id, securityStamp)
            : null;
        if (stamp is null)
        {
            userId = null;
        }

        try
        {
            await db.ExecuteInTransactionAsync(async () =>
            {
                await LockAsync(cancellationToken);
                // A request may have read the account before a concurrent reset committed.
                var current = await db.Users.AsNoTracking().Where(user => user.NormalizedEmail == normalizedEmail)
                    .Select(user => new { user.Id, user.Ativo, user.SecurityStamp }).SingleOrDefaultAsync(cancellationToken);
                if (current is null || current.Id != userId || !current.Ativo || current.SecurityStamp != securityStamp)
                {
                    userId = null;
                    stamp = null;
                }
                var now = Now;
                var cutoff = now - options.Cooldown;
                var requestId = Guid.NewGuid();
                var expires = now + PasswordResetQueueOptions.Lifetime;

                var active = await db.PasswordResetEmailWork.CountAsync(work =>
                    (work.State == PasswordResetEmailState.Pending || work.State == PasswordResetEmailState.Processing)
                    && work.ExpiresAt > now, cancellationToken);
                if (active >= PasswordResetQueueOptions.ActiveCapacity)
                {
                    logger.LogWarning("Capacidade de trabalhos ativos de recuperacao atingida.");
                    return;
                }

                var updated = await db.PasswordResetEmailWork
                    .Where(work => work.IdentityKey == key && work.RequestedAt <= cutoff
                        && (work.State != PasswordResetEmailState.Processing || work.LeaseUntil <= now))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(work => work.RequestId, requestId)
                        .SetProperty(work => work.UserId, userId)
                        .SetProperty(work => work.StampFingerprint, stamp)
                        .SetProperty(work => work.RequestedAt, now)
                        .SetProperty(work => work.ExpiresAt, expires)
                        .SetProperty(work => work.NextAttemptAt, now)
                        .SetProperty(work => work.LeaseUntil, (DateTime?)null)
                        .SetProperty(work => work.LeaseId, (Guid?)null)
                        .SetProperty(work => work.DispatchStarted, false)
                        .SetProperty(work => work.Attempts, 0)
                        .SetProperty(work => work.State, PasswordResetEmailState.Pending), cancellationToken);

                if (updated != 0 || await db.PasswordResetEmailWork.AnyAsync(work => work.IdentityKey == key, cancellationToken))
                {
                    return;
                }

                if (await db.PasswordResetEmailWork.CountAsync(cancellationToken) >= PasswordResetQueueOptions.IdentityCapacity)
                {
                    logger.LogWarning("Capacidade da fila de recuperacao atingida.");
                    return;
                }

                db.PasswordResetEmailWork.Add(new PasswordResetEmailWork
                {
                    IdentityKey = key, RequestId = requestId, UserId = userId, StampFingerprint = stamp,
                    RequestedAt = now, ExpiresAt = expires, NextAttemptAt = now, State = PasswordResetEmailState.Pending
                });
                await db.SaveChangesAsync(cancellationToken);
            }, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Falha ao persistir solicitacao de recuperacao de senha.");
        }
        finally
        {
            // Even a suppressed request can wake a worker to recover abandoned work.
            signal.Notify();
        }
    }

    public async Task RecoverAsync(CancellationToken token = default)
    {
        var now = Now;
        await db.PasswordResetEmailWork.Where(work => work.State == PasswordResetEmailState.Processing && work.LeaseUntil <= now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(work => work.State, work => work.DispatchStarted ? PasswordResetEmailState.Indeterminate
                    : work.ExpiresAt <= now ? PasswordResetEmailState.Expired : PasswordResetEmailState.Pending)
                .SetProperty(work => work.LeaseUntil, (DateTime?)null)
                .SetProperty(work => work.LeaseId, (Guid?)null)
                .SetProperty(work => work.DispatchStarted, false), token);
        await db.PasswordResetEmailWork.Where(work => work.State == PasswordResetEmailState.Pending && work.ExpiresAt <= now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(work => work.State, PasswordResetEmailState.Expired), token);
    }

    public async Task<PasswordResetEmailWork?> ClaimAsync(CancellationToken token = default)
    {
        if (!Enabled) return null;

        while (true)
        {
            var now = Now;
            var candidate = await db.PasswordResetEmailWork.AsNoTracking()
                .Where(work => work.State == PasswordResetEmailState.Pending && work.NextAttemptAt <= now && work.ExpiresAt > now)
                .OrderBy(work => work.NextAttemptAt).ThenBy(work => work.RequestId)
                .FirstOrDefaultAsync(token);
            if (candidate is null)
            {
                return null;
            }

            var leaseId = Guid.NewGuid();
            var leaseUntil = now + PasswordResetQueueOptions.LeaseDuration;
            var claimed = await db.PasswordResetEmailWork.Where(work => work.IdentityKey == candidate.IdentityKey
                    && work.RequestId == candidate.RequestId && work.State == PasswordResetEmailState.Pending
                    && work.NextAttemptAt <= now && work.ExpiresAt > now)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(work => work.State, PasswordResetEmailState.Processing)
                    .SetProperty(work => work.LeaseId, leaseId)
                    .SetProperty(work => work.LeaseUntil, leaseUntil), token);
            if (claimed == 1)
            {
                candidate.State = PasswordResetEmailState.Processing;
                candidate.LeaseId = leaseId;
                candidate.LeaseUntil = leaseUntil;
                return candidate;
            }
        }
    }

    public async Task<DispatchReservationResult> ReserveDispatchAsync(PasswordResetEmailWork job, Guid userId, string stamp,
        string normalizedEmail, CancellationToken token = default)
    {
        var result = DispatchReservationResult.Stale;
        if (job.UserId != userId || job.StampFingerprint != options.StampFingerprint(userId, stamp)
            || job.IdentityKey != options.IdentityKey(normalizedEmail))
        {
            return result;
        }

        await db.ExecuteInTransactionAsync(async () =>
        {
            await LockAsync(token);
            var now = Now;
            var current = await db.Users.AsNoTracking().AnyAsync(user => user.Id == userId && user.Ativo
                && user.SecurityStamp == stamp && user.NormalizedEmail == normalizedEmail, token);
            if (!current)
            {
                return;
            }

            var dailyCutoff = now - PasswordResetQueueOptions.DailyWindow;
            var monthlyCutoff = now - PasswordResetQueueOptions.MonthlyWindow;
            var counts = await db.PasswordResetEmailReservations.Where(entry => entry.ReservedAt >= monthlyCutoff)
                .GroupBy(_ => 1)
                .Select(group => new { Monthly = group.Count(), Daily = group.Count(entry => entry.ReservedAt >= dailyCutoff) })
                .SingleOrDefaultAsync(token);
            if (counts is not null && (counts.Daily >= options.DailyLimit || counts.Monthly >= options.MonthlyLimit))
            {
                result = DispatchReservationResult.QuotaExhausted;
                return;
            }

            var updated = await Owned(job).Where(work => !work.DispatchStarted && work.LeaseUntil > now
                    && work.ExpiresAt > now && work.Attempts < PasswordResetQueueOptions.MaxAttempts)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(work => work.DispatchStarted, true)
                    .SetProperty(work => work.Attempts, work => work.Attempts + 1), token);
            if (updated != 1)
            {
                return;
            }

            db.PasswordResetEmailReservations.Add(new PasswordResetEmailReservation { Id = Guid.NewGuid(), ReservedAt = now });
            await db.SaveChangesAsync(token);
            result = DispatchReservationResult.Reserved;
        }, token);
        return result;
    }

    public async Task CompleteAsync(PasswordResetEmailWork job, PasswordResetEmailState state, DateTime? retryAt = null,
        CancellationToken token = default)
    {
        var now = Now;
        // The lease remains fenced even if a different process has already recovered it.
        await Owned(job).Where(work => work.LeaseUntil > now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(work => work.State, state)
                .SetProperty(work => work.NextAttemptAt, retryAt ?? now)
                .SetProperty(work => work.LeaseId, (Guid?)null)
                .SetProperty(work => work.LeaseUntil, (DateTime?)null)
                .SetProperty(work => work.DispatchStarted, false), token);
    }

    public Task<bool> CanDispatchAsync(PasswordResetEmailWork job, Guid userId, string stamp, string normalizedEmail,
        string email, CancellationToken token = default)
    {
        var now = Now;
        return Owned(job).AnyAsync(work => work.DispatchStarted && work.LeaseUntil > now && work.ExpiresAt > now
            && db.Users.Any(user => user.Id == userId && user.Ativo && user.SecurityStamp == stamp
                && user.NormalizedEmail == normalizedEmail && user.Email == email), token);
    }

    public async Task<DateTime?> NextWakeAsync(CancellationToken token = default)
    {
        return await db.PasswordResetEmailWork.Where(work => work.State == PasswordResetEmailState.Pending
                || work.State == PasswordResetEmailState.Processing)
            .Select(work => work.State == PasswordResetEmailState.Processing ? work.LeaseUntil
                : work.NextAttemptAt < work.ExpiresAt ? work.NextAttemptAt : work.ExpiresAt)
            .MinAsync(token);
    }

    public async Task CleanAsync(CancellationToken token = default)
    {
        var now = Now;
        await db.PasswordResetEmailWork.Where(work => work.RequestedAt < now - PasswordResetQueueOptions.Retention
                && work.State != PasswordResetEmailState.Pending && work.State != PasswordResetEmailState.Processing)
            .ExecuteDeleteAsync(token);
        await db.PasswordResetEmailReservations.Where(entry => entry.ReservedAt < now - TimeSpan.FromDays(32))
            .ExecuteDeleteAsync(token);
    }

    private IQueryable<PasswordResetEmailWork> Owned(PasswordResetEmailWork job) =>
        db.PasswordResetEmailWork.Where(work => work.IdentityKey == job.IdentityKey && work.RequestId == job.RequestId
            && work.State == PasswordResetEmailState.Processing && work.LeaseId == job.LeaseId);
}
