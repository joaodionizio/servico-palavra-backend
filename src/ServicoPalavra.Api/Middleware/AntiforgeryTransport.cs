using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;
using ServicoPalavra.Application.Common;

namespace ServicoPalavra.Api.Middleware;

internal static class AntiforgeryTransport
{
    internal static void RequireVerifiedHttps(HttpContext context)
    {
        if (!context.Request.IsHttps
            && context.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.SecurePolicy
                == CookieSecurePolicy.Always)
        {
            throw new AppException("A requisição exige HTTPS verificado.", StatusCodes.Status403Forbidden);
        }
    }
}
