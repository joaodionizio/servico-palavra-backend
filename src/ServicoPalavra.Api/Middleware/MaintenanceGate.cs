using Microsoft.AspNetCore.Identity;
using ServicoPalavra.Api.RateLimiting;
using ServicoPalavra.Application.Common;
using ServicoPalavra.Domain.Entities;

namespace ServicoPalavra.Api.Middleware;

internal sealed class MaintenanceGate(MaintenanceSettings settings, RequestDrain drain)
{
    private const string Header = "X-ServicoPalavra-Maintenance";

    public async Task AdmitAsync(HttpContext context, RequestDelegate next)
    {
        if (!drain.TryEnter())
        {
            await UnavailableAsync(context);
            return;
        }

        try
        {
            if (settings.Mode != MaintenanceMode.Open && IsHealth(context.Request))
            {
                // Render health probes must not read or renew application cookies.
                context.Response.StatusCode = StatusCodes.Status200OK;
                context.Response.Headers.CacheControl = "no-store";
                if (HttpMethods.IsGet(context.Request.Method)) await context.Response.WriteAsync("Healthy");
                return;
            }
            if (settings.Mode == MaintenanceMode.Closed)
            {
                await UnavailableAsync(context);
                return;
            }
            if (settings.Mode == MaintenanceMode.Restricted)
            {
                // The cookie handler can schedule a renewal while authenticating a denied user.
                // Register before authentication so this callback runs after the handler's callback.
                context.Response.OnStarting(() =>
                {
                    if (context.Response.Headers.ContainsKey(Header)) context.Response.Headers.Remove("Set-Cookie");
                    return Task.CompletedTask;
                });
            }
            await next(context);
        }
        finally { drain.Exit(); }
    }

    public Task VerifyTransportAsync(HttpContext context, RequestDelegate next)
    {
        if (settings.Mode is (MaintenanceMode.Restricted or MaintenanceMode.OperatorNetwork)
            && (context.Features.Get<VerifiedClientIdentity>()?.Address.Equals(settings.OperatorAddress) != true
                || context.Request.Path.StartsWithSegments("/api/auth/password", StringComparison.OrdinalIgnoreCase)))
            return UnavailableAsync(context);

        return next(context);
    }

    public async Task AuthorizeOperatorAsync(HttpContext context, RequestDelegate next)
    {
        if (settings.Mode == MaintenanceMode.Restricted)
        {
            var users = context.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
            if (context.User.Identity?.IsAuthenticated != true
                || !Guid.TryParse(users.GetUserId(context.User), out var userId) || userId != settings.OperatorUserId
                || await users.GetUserAsync(context.User) is not { Ativo: true } user
                || !await users.IsInRoleAsync(user, "Admin"))
            {
                await UnavailableAsync(context);
                return;
            }
        }
        await next(context);
    }

    internal static Task UnavailableAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.RetryAfter = "60";
        context.Response.Headers[Header] = "active";
        return context.Response.WriteAsJsonAsync(ApiResponse.Fail("Servico temporariamente em manutencao."));
    }

    private static bool IsHealth(HttpRequest request) => request.Path.Equals("/health", StringComparison.OrdinalIgnoreCase)
        && !request.PathBase.HasValue && (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method));
}
