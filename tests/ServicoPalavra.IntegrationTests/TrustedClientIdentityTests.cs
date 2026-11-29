using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ServicoPalavra.IntegrationTests;

public sealed class TrustedClientIdentityTests : IDisposable
{
    private const string Header = "X-ServicoPalavra-Client-Identity";
    private const string Login = "/api/auth/login";
    private const string Csrf = "/api/auth/csrf";
    private const string FirstIp = "192.0.2.10";
    private const string Edge = "198.51.100.10";
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly SecurityWebApplicationFactory _factory = new();

    [Fact]
    public async Task Required_mode_blocks_direct_auth_but_preserves_health_and_public_reads()
    {
        using var host = CreateHost();

        foreach (var route in new[] { Login, "/api/auth/register", "/api/auth/password/forgot", "/api/auth/password/reset" })
        {
            Assert.Equal(403, (await SendAsync(host, "POST", route, forwardedFor: FirstIp)).Response.StatusCode);
        }

        Assert.Equal(200, (await SendAsync(host, "GET", "/health")).Response.StatusCode);
        Assert.Equal(200, (await SendAsync(host, "GET", "/api/categorias")).Response.StatusCode);
    }

    [Fact]
    public async Task Valid_assertions_partition_auth_by_normalized_client_and_preserve_csrf()
    {
        using var host = CreateHost();

        // Including an unsigned address header cannot override an authenticated assertion.
        var first = await SendAsync(host, "POST", Login, Sign("POST", Login, FirstIp), "192.0.2.11");
        Assert.Equal(400, first.Response.StatusCode); // Missing CSRF.
        Assert.Equal("https", first.Request.Scheme);
        Assert.False(first.Request.Headers.ContainsKey(Header));
        Assert.Equal(400, (await SendAsync(host, "POST", Login, Sign("POST", Login, $"::ffff:{FirstIp}"))).Response.StatusCode);
        var rejected = await SendAsync(host, "POST", Login, Sign("POST", Login, FirstIp), "192.0.2.12");
        Assert.Equal(429, rejected.Response.StatusCode);
        Assert.True(rejected.Response.Headers.ContainsKey("Retry-After"));
        Assert.Equal(400, (await SendAsync(host, "POST", Login, Sign("POST", Login, "2001:db8::10"))).Response.StatusCode);
    }

    [Fact]
    public async Task Direct_requests_share_transport_budget_even_with_a_native_forwarded_ip()
    {
        using var host = CreateHost();

        foreach (var ip in new[] { "192.0.2.10", "192.0.2.11", "192.0.2.12" })
        {
            var response = await SendAsync(host, "GET", "/api/categorias", forwardedFor: ip);
            Assert.Equal(ip, response.Connection.RemoteIpAddress?.ToString());
            Assert.Equal(200, response.Response.StatusCode);
        }

        Assert.Equal(429, (await SendAsync(host, "GET", "/health", forwardedFor: "192.0.2.13")).Response.StatusCode);
    }

    [Theory]
    [InlineData(-121, 403)]
    [InlineData(-60, 200)]
    [InlineData(-120, 200)]
    [InlineData(5, 200)]
    [InlineData(6, 403)]
    public async Task Validity_window_handles_cold_start_and_clock_skew(int secondsFromNow, int expected)
    {
        using var host = CreateHost();
        var proof = Sign("GET", "/health", FirstIp, secondsFromNow);
        Assert.Equal(expected, (await SendAsync(host, "GET", "/health", proof)).Response.StatusCode);
    }

    [Fact]
    public async Task Invalid_signature_and_changed_context_are_rejected_before_nonce_is_reserved()
    {
        using var host = CreateHost();
        const string target = "/health?source=a%2Fb&source=c";
        var proof = Sign("GET", target, FirstIp);
        var invalidSignature = proof[..^1] + (proof[^1] == '0' ? '1' : '0');

        Assert.Equal(403, (await SendAsync(host, "GET", target, invalidSignature)).Response.StatusCode);
        Assert.Equal(403, (await SendAsync(host, "POST", target, proof)).Response.StatusCode);
        Assert.Equal(403, (await SendAsync(host, "GET", "/?source=a%2Fb&source=c", proof)).Response.StatusCode);
        Assert.Equal(403, (await SendAsync(host, "GET", "/health?source=c", proof)).Response.StatusCode);
        Assert.Equal(403, (await SendAsync(host, "GET", target, proof + ", " + proof)).Response.StatusCode);
        Assert.Equal(200, (await SendAsync(host, "GET", target, proof)).Response.StatusCode);
    }

    [Fact]
    public async Task Concurrent_replay_is_rejected_atomically()
    {
        using var host = CreateHost();
        _ = host.Server;
        var proof = Sign("GET", "/health", FirstIp);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => SendAsync(host, "GET", "/health", proof)));
        Assert.Single(responses, response => response.Response.StatusCode == 200);
        Assert.Equal(7, responses.Count(response => response.Response.StatusCode == 403));
    }

    [Fact]
    public async Task Optional_mode_preserves_direct_auth_and_rejects_invalid_declarations()
    {
        using var host = CreateHost("optional");
        Assert.Equal(400, (await SendAsync(host, "POST", Login)).Response.StatusCode);
        Assert.Equal(403, (await SendAsync(host, "POST", Login, "invalid")).Response.StatusCode);
    }

    [Theory]
    [InlineData("optional")]
    [InlineData("required")]
    public async Task Unverified_transport_rejects_requests_that_require_secure_antiforgery(string mode)
    {
        using var host = CreateHost(mode, requireSecureAntiforgery: true);

        var token = await SendAsync(host, "GET", Csrf);
        Assert.Equal(403, token.Response.StatusCode);
        Assert.False(token.Response.Headers.ContainsKey("Set-Cookie"));

        var unverifiedForwarding = await SendAsync(host, "GET", Csrf,
            forwardedFor: FirstIp, forwardedProto: "https", remoteIp: FirstIp);
        Assert.Equal(403, unverifiedForwarding.Response.StatusCode);
        Assert.False(unverifiedForwarding.Response.Headers.ContainsKey("Set-Cookie"));

        Assert.Equal(403, (await SendAsync(host, "POST", Login)).Response.StatusCode);
        Assert.Equal(200, (await SendAsync(host, "GET", "/health")).Response.StatusCode);
    }

    [Fact]
    public async Task Verified_forwarding_or_signature_preserves_secure_antiforgery()
    {
        using var host = CreateHost(requireSecureAntiforgery: true);

        var forwarded = await SendAsync(host, "GET", Csrf, forwardedFor: FirstIp, forwardedProto: "https");
        var signed = await SendAsync(host, "GET", Csrf, Sign("GET", Csrf, FirstIp));

        foreach (var response in new[] { forwarded, signed })
        {
            Assert.Equal(200, response.Response.StatusCode);
            var cookie = response.Response.Headers["Set-Cookie"].ToString();
            Assert.Contains("__Host-ServicoPalavra-Csrf=", cookie);
            Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        }

        var missingToken = await SendAsync(host, "POST", Login, Sign("POST", Login, FirstIp));
        Assert.Equal(400, missingToken.Response.StatusCode);
    }

    private WebApplicationFactory<Program> CreateHost(string mode = "required", bool requireSecureAntiforgery = false) =>
        _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TrustedClientIdentity:Mode"] = mode,
                ["TRUSTED_CLIENT_IDENTITY_KEY"] = Convert.ToHexString(_key),
                ["ForwardedHeaders:KnownProxies:0"] = Edge,
                ["RateLimiting:Testing:auth"] = "2",
                ["RateLimiting:Testing:general"] = "3"
            }));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(new FixedClock());
                if (requireSecureAntiforgery)
                {
                    services.PostConfigure<AntiforgeryOptions>(options => options.Cookie.SecurePolicy = CookieSecurePolicy.Always);
                }
            });
        });

    private string Sign(string method, string target, string ip, int secondsFromNow = 0)
    {
        var issued = Now.AddSeconds(secondsFromNow).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = Guid.NewGuid().ToString("N");
        var signature = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"v1\n{issued}\n{nonce}\n{ip}\n{method}\n{target}"));
        return $"v1|{issued}|{nonce}|{ip}|{Convert.ToHexString(signature)}";
    }

    private static Task<HttpContext> SendAsync(WebApplicationFactory<Program> host, string method, string target,
        string? proof = null, string? forwardedFor = null, string? forwardedProto = null, string remoteIp = Edge) =>
        host.Server.SendAsync(context =>
        {
            var query = target.IndexOf('?');
            context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
            context.Request.Method = method;
            context.Request.Scheme = "http";
            context.Request.Path = query < 0 ? target : target[..query];
            context.Request.QueryString = query < 0 ? QueryString.Empty : new QueryString(target[query..]);
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = target;
            if (proof is not null)
            {
                context.Request.Headers[Header] = proof;
            }
            if (forwardedFor is not null)
            {
                context.Request.Headers["X-Forwarded-For"] = forwardedFor;
            }
            if (forwardedProto is not null)
            {
                context.Request.Headers["X-Forwarded-Proto"] = forwardedProto;
            }
        });

    public void Dispose() => _factory.Dispose();

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
