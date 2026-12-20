using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Infrastructure.Persistence;

namespace ServicoPalavra.Infrastructure.Email;

internal sealed class PasswordResetExecutor(AppDbContext db, UserManager<ApplicationUser> users) : IPasswordResetExecutor
{
    public async Task<IdentityResult> ResetAsync(ApplicationUser user, string token, string password, CancellationToken cancellationToken)
    {
        var result = IdentityResult.Failed();
        await db.ExecuteInTransactionAsync(async () =>
        {
            // Identity updates both security and concurrency stamps with the password.
            result = await users.ResetPasswordAsync(user, token, password);
            if (!result.Succeeded) return;

            // Admission uses this same lock and rechecks the stamp under it.
            if (db.Database.IsNpgsql())
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(72323003)", cancellationToken);

            await db.PasswordResetEmailWork.Where(work => work.UserId == user.Id
                && (work.State == PasswordResetEmailState.Pending || work.State == PasswordResetEmailState.Processing))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(work => work.State, PasswordResetEmailState.Expired)
                    .SetProperty(work => work.LeaseId, (Guid?)null)
                    .SetProperty(work => work.LeaseUntil, (DateTime?)null)
                    .SetProperty(work => work.DispatchStarted, false), cancellationToken);
        }, cancellationToken);
        return result;
    }
}
