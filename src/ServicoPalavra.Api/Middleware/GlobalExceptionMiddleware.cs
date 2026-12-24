using System.Net;
using Microsoft.AspNetCore.Antiforgery;
using ServicoPalavra.Application.Common;

namespace ServicoPalavra.Api.Middleware;

public sealed class GlobalExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IHostEnvironment _environment;

    public GlobalExceptionMiddleware(RequestDelegate next, IHostEnvironment environment)
    {
        _next = next;
        _environment = environment;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (AppException ex)
        {
            context.Response.StatusCode = ex.StatusCode;
            await context.Response.WriteAsJsonAsync(ApiResponse.Fail(ex.Message));
        }
        catch (AntiforgeryValidationException)
        {
            context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
            await context.Response.WriteAsJsonAsync(ApiResponse.Fail("Token CSRF invalido."));
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            if (!context.Response.HasStarted) context.Response.StatusCode = 499;
        }
        catch (Exception ex) when (DatabaseAvailability.IsUnavailable(ex))
        {
            if (context.RequestAborted.IsCancellationRequested)
            {
                if (!context.Response.HasStarted) context.Response.StatusCode = 499;
                return;
            }

            if (context.Response.HasStarted) throw;
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(ApiResponse.Fail("Serviço temporariamente indisponível."));
        }
        catch (Exception ex)
        {
            // RequestTimingMiddleware records the bounded, sanitized failure event.
            context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;
            var message = _environment.IsEnvironment("Testing") ? ex.Message : "Erro interno no servidor.";
            await context.Response.WriteAsJsonAsync(ApiResponse.Fail(message));
        }
    }
}
