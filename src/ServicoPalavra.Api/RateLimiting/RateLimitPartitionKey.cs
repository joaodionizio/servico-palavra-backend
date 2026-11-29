using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace ServicoPalavra.Api.RateLimiting;

/// <summary>
/// Stable keys based on the authenticated user or the transport address after
/// trusted forwarding. The effective address can still belong to a proxy or NAT.
/// </summary>
public static class RateLimitPartitionKey
{
    public static string ForIp(HttpContext context)
    {
        var address = context.Features.Get<RateLimitClientAddress>() is { } client
            ? client.Address
            : context.Connection.RemoteIpAddress;
        if (address is null)
        {
            return "ip:unknown";
        }

        // Treat IPv4 and IPv4-mapped IPv6 addresses as the same client.
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return $"ip:{address}";
    }

    public static string ForUserOrIp(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrWhiteSpace(userId))
            {
                return $"user:{userId}";
            }
        }

        return ForIp(context);
    }
}
