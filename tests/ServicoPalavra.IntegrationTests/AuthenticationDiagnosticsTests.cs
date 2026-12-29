using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Domain.Entities;

namespace ServicoPalavra.IntegrationTests;

public sealed class AuthenticationDiagnosticsTests
{
    private const string Me = "/api/auth/me";
    private const string CookieName = "__Host-ServicoPalavra";
    private const string CorrelationHeader = "X-Correlation-ID";

    [Fact]
    public async Task Revalidation_distinguishes_valid_missing_expired_unprotect_and_revoked_without_sensitive_fields()
    {
        using var capture = new AuthLogCapture();
        using var factory = new SecurityWebApplicationFactory { RecoveryEnabled = false };
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(capture)));
        using var client = host.CreateClient();
        var (id, cookie) = await RegisterAsync(client);
        using var raw = host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        await AssertOutcome(raw, capture, cookie, HttpStatusCode.OK, "session_valid");
        await AssertOutcome(raw, capture, null, HttpStatusCode.Unauthorized, "session_missing");
        await AssertOutcome(raw, capture, CookieName + "=invalid-synthetic-ticket", HttpStatusCode.Unauthorized, "data_protection_failed");

        var options = host.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var ticket = options.TicketDataFormat.Unprotect(cookie[(CookieName.Length + 1)..])!;
        ticket.Properties.IssuedUtc = DateTimeOffset.UtcNow.AddHours(-5);
        ticket.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddHours(-1);
        var expired = CookieName + "=" + options.TicketDataFormat.Protect(ticket);
        await AssertOutcome(raw, capture, expired, HttpStatusCode.Unauthorized, "session_expired");

        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(id.ToString()))!;
        Assert.True((await users.UpdateSecurityStampAsync(user)).Succeeded);
        await AssertOutcome(raw, capture, cookie, HttpStatusCode.Unauthorized, "session_revoked");

        // Structured state is restricted to a fixed event schema. Never render a
        // cookie, ID of a user, security stamp, URL or exception in an assertion.
        Assert.All(capture.Entries, entry =>
        {
            Assert.Equal(new[] { "AuthOutcome", "CorrelationId", "DurationMs", "StatusCode", "{OriginalFormat}" }, entry.Keys.Order(StringComparer.Ordinal).ToArray());
            Assert.True(Guid.TryParseExact(entry["CorrelationId"]?.ToString(), "D", out _));
            Assert.True(Convert.ToDouble(entry["DurationMs"]) >= 0);
        });
    }

    [Fact]
    public async Task Hmac_and_role_denial_have_distinct_outcomes_and_correlation_is_transport_verified()
    {
        using var capture = new AuthLogCapture();
        using var factory = new SecurityWebApplicationFactory { RecoveryEnabled = false };
        var key = RandomNumberGenerator.GetBytes(32);
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(capture));
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TrustedClientIdentity:Mode"] = "optional",
                ["TRUSTED_CLIENT_IDENTITY_KEY"] = Convert.ToHexString(key)
            }));
        });
        using var client = host.CreateClient();
        await RegisterAsync(client);

        var invalidCorrelation = "arbitrary-untrusted-value";
        using var invalid = new HttpRequestMessage(HttpMethod.Get, Me);
        invalid.Headers.Add(CorrelationHeader, invalidCorrelation);
        invalid.Headers.Add("X-ServicoPalavra-Client-Identity", "invalid-proof");
        using var rejected = await client.SendAsync(invalid);
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
        var rejectedId = Assert.Single(rejected.Headers.GetValues(CorrelationHeader));
        Assert.True(Guid.TryParseExact(rejectedId, "D", out _));
        Assert.Equal("hmac_invalid", Find(capture, rejectedId)["AuthOutcome"]);

        var correlationId = Guid.NewGuid().ToString("D");
        using var signed = new HttpRequestMessage(HttpMethod.Get, Me);
        signed.Headers.Add(CorrelationHeader, correlationId);
        signed.Headers.Add("X-ServicoPalavra-Client-Identity", Sign(key, "GET", Me));
        using var verified = await client.SendAsync(signed);
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        Assert.Equal(correlationId, Assert.Single(verified.Headers.GetValues(CorrelationHeader)));
        Assert.Equal("session_valid", Find(capture, correlationId)["AuthOutcome"]);

        using var denied = await client.GetAsync("/api/admin/categorias");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("authorization_denied", Find(capture, Assert.Single(denied.Headers.GetValues(CorrelationHeader)))["AuthOutcome"]);
        Assert.All(capture.Entries, entry => Assert.DoesNotContain(entry.Values, value => value?.ToString() == invalidCorrelation));
    }

    [Fact]
    public async Task Required_signature_and_maintenance_fail_closed_with_distinct_diagnostics()
    {
        using var capture = new AuthLogCapture();
        using var factory = new SecurityWebApplicationFactory { RecoveryEnabled = false };
        var key = RandomNumberGenerator.GetBytes(32);
        using var required = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(capture));
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TrustedClientIdentity:Mode"] = "required",
                ["TRUSTED_CLIENT_IDENTITY_KEY"] = Convert.ToHexString(key)
            }));
        });
        using var direct = required.CreateClient();
        using var missing = await direct.PostAsync("/api/auth/login", null);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal("hmac_missing", Find(capture, Assert.Single(missing.Headers.GetValues(CorrelationHeader)))["AuthOutcome"]);

        using var closed = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(capture));
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Maintenance:Mode"] = "closed"
            }));
        });
        using var closedClient = closed.CreateClient();
        await AssertOutcome(closedClient, capture, null, HttpStatusCode.ServiceUnavailable, "maintenance");
    }

    [Fact]
    public async Task Rate_limited_revalidation_is_not_classified_as_expiration()
    {
        using var capture = new AuthLogCapture();
        using var factory = new SecurityWebApplicationFactory { RecoveryEnabled = false };
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(capture));
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RateLimiting:Testing:general"] = "1"
            }));
        });
        using var raw = host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        await AssertOutcome(raw, capture, null, HttpStatusCode.Unauthorized, "session_missing");
        await AssertOutcome(raw, capture, null, HttpStatusCode.TooManyRequests, "rate_limited");
    }

    private static async Task<(Guid Id, string Cookie)> RegisterAsync(HttpClient client)
    {
        using var csrfResponse = await client.GetAsync("/api/auth/csrf");
        csrfResponse.EnsureSuccessStatusCode();
        using var csrf = JsonDocument.Parse(await csrfResponse.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf.RootElement.GetProperty("data").GetProperty("token").GetString());
        using var response = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Synthetic member", $"diagnostics-{Guid.NewGuid():N}@example.invalid", "Fixture123"));
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var id = document.RootElement.GetProperty("data").GetProperty("usuario").GetProperty("id").GetGuid();
        var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith(CookieName + "=", StringComparison.Ordinal)).Split(';')[0];
        return (id, cookie);
    }

    private static async Task AssertOutcome(HttpClient client, AuthLogCapture capture, string? cookie, HttpStatusCode expected, string outcome)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Me);
        if (cookie is not null) request.Headers.Add("Cookie", cookie);
        using var response = await client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        var correlationId = Assert.Single(response.Headers.GetValues(CorrelationHeader));
        Assert.Equal(outcome, Find(capture, correlationId)["AuthOutcome"]);
    }

    private static IReadOnlyDictionary<string, object?> Find(AuthLogCapture capture, string correlationId) =>
        Assert.Single(capture.Entries, entry => Equals(entry["CorrelationId"], correlationId));

    private static string Sign(byte[] key, string method, string path)
    {
        var fields = new[] { "v1", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), Guid.NewGuid().ToString("N"), "192.0.2.8" };
        var message = string.Join('\n', fields.Append(method).Append(path));
        return string.Join('|', fields.Append(Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(message)))));
    }

    private sealed class AuthLogCapture : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<IReadOnlyDictionary<string, object?>> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Dispose() { }
        public void Log<TState>(LogLevel logLevel, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (id.Name is "SessionRevalidation" or "AuthenticationFailure" && state is IEnumerable<KeyValuePair<string, object?>> fields)
                Entries.Enqueue(fields.ToDictionary(field => field.Key, field => field.Value));
        }
    }
}
