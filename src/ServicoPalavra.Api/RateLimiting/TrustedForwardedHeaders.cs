using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace ServicoPalavra.Api.RateLimiting;

internal static class TrustedForwardedHeaders
{
    internal static ForwardedHeadersOptions? FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection("ForwardedHeaders");
        var proxies = section.GetSection("KnownProxies").GetChildren();
        var networks = section.GetSection("KnownNetworks").GetChildren();
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1
        };
        options.KnownProxies.Clear();
        options.KnownNetworks.Clear();

        foreach (var proxy in proxies)
        {
            if (!IPAddress.TryParse(proxy.Value, out var address))
            {
                throw new InvalidOperationException($"{proxy.Path} must contain a proxy IP address.");
            }

            address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            {
                throw new InvalidOperationException($"{proxy.Path} must identify a proxy, not an unspecified address.");
            }

            options.KnownProxies.Add(address);
        }

        foreach (var entry in networks)
        {
            if (!System.Net.IPNetwork.TryParse(entry.Value, out var network)
                || network.PrefixLength == 0
                || network.BaseAddress.IsIPv4MappedToIPv6)
            {
                throw new InvalidOperationException($"{entry.Path} must contain a specific IPv4 or IPv6 CIDR range.");
            }

            options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(network.BaseAddress, network.PrefixLength));
        }

        return options.KnownProxies.Count + options.KnownNetworks.Count > 0 ? options : null;
    }
}
