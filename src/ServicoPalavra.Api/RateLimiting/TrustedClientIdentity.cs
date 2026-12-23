using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using ServicoPalavra.Api.Middleware;

namespace ServicoPalavra.Api.RateLimiting;

internal sealed record RateLimitClientAddress(IPAddress? Address);
internal sealed record VerifiedClientIdentity(IPAddress Address);

internal sealed class TrustedClientIdentity(byte[] key, bool requireForAuth, TimeProvider clock)
{
    private const string HeaderName = "X-ServicoPalavra-Client-Identity";
    private const int MaxAgeSeconds = 120;
    private const int FutureSkewSeconds = 5;
    private const int MaxNonces = 32768;

    private readonly object _nonceLock = new();
    private readonly HashSet<Guid> _nonces = [];
    private readonly PriorityQueue<Guid, long> _expirations = new();

    internal static TrustedClientIdentity? FromConfiguration(IConfiguration configuration, TimeProvider clock)
    {
        var mode = configuration["TrustedClientIdentity:Mode"];
        if (mode is null or "disabled")
        {
            return null;
        }

        if (mode is not ("optional" or "required"))
        {
            throw new InvalidOperationException("TrustedClientIdentity:Mode must be disabled, optional or required.");
        }

        var value = configuration["TRUSTED_CLIENT_IDENTITY_KEY"];
        if (value is not { Length: 64 } || !value.All(Uri.IsHexDigit))
        {
            throw new InvalidOperationException("TRUSTED_CLIENT_IDENTITY_KEY must contain 32 bytes encoded as hex.");
        }

        return new TrustedClientIdentity(Convert.FromHexString(value), mode == "required", clock);
    }

    internal async Task InvokeAsync(HttpContext context, RequestDelegate next, bool maintenanceRestricted = false)
    {
        if (!context.Request.Headers.TryGetValue(HeaderName, out var assertion))
        {
            if (requireForAuth && context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == "auth")
            {
                await RejectAsync(context, maintenanceRestricted, "hmac_missing");
                return;
            }

            await next(context);
            return;
        }

        context.Request.Headers.Remove(HeaderName);
        if (assertion.Count != 1 || Verify(context.Request, assertion[0]) is not { } address)
        {
            await RejectAsync(context, maintenanceRestricted, "hmac_invalid");
            return;
        }

        context.Features.Set(new RateLimitClientAddress(address));
        context.Features.Set(new VerifiedClientIdentity(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address));
        // The signer issues assertions only for HTTPS upstream requests.
        context.Request.Scheme = Uri.UriSchemeHttps;
        await next(context);
    }

    private static Task RejectAsync(HttpContext context, bool maintenanceRestricted, string reason)
    {
        context.Response.StatusCode = maintenanceRestricted ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status403Forbidden;
        AuthenticationDiagnostics.RecordFailure(context, reason);
        return maintenanceRestricted ? MaintenanceGate.UnavailableAsync(context) : Task.CompletedTask;
    }

    private IPAddress? Verify(HttpRequest request, string? assertion)
    {
        if (assertion is null || assertion.Length > 192)
        {
            return null;
        }

        var fields = assertion.Split('|');
        if (fields.Length != 5 || fields[0] != "v1"
            || !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var issued)
            || !Guid.TryParseExact(fields[2], "N", out var nonce)
            || fields[3].Contains('%') || !IPAddress.TryParse(fields[3], out var address)
            || fields[4].Length != 64 || !fields[4].All(Uri.IsHexDigit))
        {
            return null;
        }

        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (issued < now - MaxAgeSeconds || issued > now + FutureSkewSeconds)
        {
            return null;
        }

        var rawTarget = request.HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        var target = string.IsNullOrEmpty(rawTarget)
            ? request.PathBase.ToUriComponent() + request.Path.ToUriComponent() + request.QueryString.ToUriComponent()
            : rawTarget;
        var message = $"v1\n{fields[1]}\n{fields[2]}\n{fields[3]}\n{request.Method}\n{target}";
        var expected = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(message));
        if (!CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(fields[4]))
            || !ReserveNonce(nonce, issued + MaxAgeSeconds, now))
        {
            return null;
        }

        return address;
    }

    private bool ReserveNonce(Guid nonce, long expiration, long now)
    {
        lock (_nonceLock)
        {
            while (_expirations.TryPeek(out var expired, out var expiresAt) && expiresAt < now)
            {
                _expirations.Dequeue();
                _nonces.Remove(expired);
            }

            if (_nonces.Count >= MaxNonces || !_nonces.Add(nonce))
            {
                return false;
            }

            _expirations.Enqueue(nonce, expiration);
            return true;
        }
    }
}
