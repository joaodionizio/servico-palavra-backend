using Microsoft.AspNetCore.Identity;
using ServicoPalavra.Domain.Entities;

namespace ServicoPalavra.Application.Auth;

public interface IPasswordResetExecutor
{
    Task<IdentityResult> ResetAsync(ApplicationUser user, string token, string password, CancellationToken cancellationToken);
}
