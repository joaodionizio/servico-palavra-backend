using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using ServicoPalavra.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ServicoPalavra.Application.Common;
using ServicoPalavra.Api.Middleware;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Infrastructure.Email;

namespace ServicoPalavra.IntegrationTests;

public sealed class MaintenanceTests
{
    private const string OperatorIp = "192.0.2.42";
    private const string OtherIp = "192.0.2.43";
    private const string Header = "X-ServicoPalavra-Client-Identity";
    private const string Marker = "X-ServicoPalavra-Maintenance";
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("Open")]
    [InlineData("restricted")]
    [InlineData("operator-network")]
    [InlineData("open")]
    public void Invalid_or_incomplete_production_settings_fail_closed(string? mode)
    {
        var settings = MaintenanceSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Maintenance:Mode"] = mode, ["TrustedClientIdentity:Mode"] = "optional"
        }).Build(), requireProxy: true);
        Assert.Equal(MaintenanceMode.Closed, settings.Mode);
    }

    [Fact]
    public async Task Drain_atomically_rejects_new_requests_after_stopping()
    {
        using var lifetime = new TestLifetime();
        var drain = new RequestDrain(lifetime, NullLogger<RequestDrain>.Instance);
        Assert.True(drain.TryEnter());
        lifetime.StopApplication();
        var attempts = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(drain.TryEnter)));
        Assert.All(attempts, admitted => Assert.False(admitted));
        drain.Exit();
        Assert.False(drain.TryEnter());
    }

    [PostgreSqlFact]
    public async Task Closed_restricted_and_open_preserve_sessions_and_require_verified_operator_authorization()
    {
        using var original = new SecurityWebApplicationFactory(Port()) { RecoveryEnabled = false };
        using var admin = original.CreateClient();
        var adminCookie = await LoginAsync(admin, new LoginRequest("admin@tests.local", "Admin12"));
        var adminId = await WhoAmIAsync(admin);
        using var person = original.CreateClient();
        await CsrfAsync(person);
        using var registered = await person.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Maintenance test", $"maintenance-{Guid.NewGuid():N}@tests.local", "Fixture123"));
        registered.EnsureSuccessStatusCode();
        var userCookie = Cookie(registered);
        var userId = await WhoAmIAsync(person);

        using var closed = Host(original, "closed", adminId);
        using var client = Raw(closed);
        using var health = await SendAsync(client, "GET", "/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using var head = await SendAsync(client, "HEAD", "/health");
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        foreach (var route in new[] { "/", "/health/other", "/api/auth/me", "/api/dashboard/me", "/api/planos-biblicos/me/ativo", "/api/planos-biblicos/me/historico", "/api/planos-biblicos/00000000-0000-0000-0000-000000000001/dias", "/api/auth/csrf" })
        {
            using var blocked = await SendAsync(client, "GET", route, adminCookie, Sign("GET", route));
            AssertMaintenance(blocked);
        }
        using (var blocked = await SendAsync(client, "POST", "/api/planos-biblicos", userCookie)) AssertMaintenance(blocked);
        using (var blocked = await SendAsync(client, "POST", "/health")) AssertMaintenance(blocked);

        using var window = Host(original, "operator-network", adminId);
        using var tester = Raw(window);
        const string profile = "/api/auth/me";
        using (var direct = await SendAsync(tester, "GET", profile, adminCookie)) AssertMaintenance(direct);
        using (var other = await SendAsync(tester, "GET", profile, userCookie, Sign("GET", profile, OtherIp))) AssertMaintenance(other);
        foreach (var cookie in new[] { adminCookie, userCookie })
        {
            using var access = await SendAsync(tester, "GET", profile, cookie, Sign("GET", profile));
            Assert.Equal(HttpStatusCode.OK, access.StatusCode);
        }
        const string resetPath = "/api/auth/password/forgot";
        using (var deniedReset = await SendAsync(tester, "POST", resetPath, adminCookie, Sign("POST", resetPath))) AssertMaintenance(deniedReset);

        const string loginPath = "/api/auth/login";
        using (var unsigned = await SendAsync(tester, "POST", loginPath)) AssertMaintenance(unsigned);
        using (var signed = await SendAsync(tester, "POST", loginPath, proof: Sign("POST", loginPath)))
            Assert.Equal(HttpStatusCode.BadRequest, signed.StatusCode);

        using var restricted = Host(original, "restricted", adminId);
        using var validation = Raw(restricted);
        const string me = "/api/auth/me";
        foreach (var (cookie, proof) in new[]
        {
            (adminCookie, (string?)null),
            (adminCookie, "invalid"),
            (adminCookie, Sign("GET", me, OtherIp)),
            (adminCookie, Sign("GET", me, seconds: -121)),
            (userCookie, Sign("GET", me)),
            ("", Sign("GET", me))
        })
        {
            using var denied = await SendAsync(validation, "GET", me, cookie, proof);
            AssertMaintenance(denied);
        }
        var cookieOptions = original.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var ticket = cookieOptions.TicketDataFormat.Unprotect(userCookie[(userCookie.IndexOf('=') + 1)..])!;
        ticket.Properties.IssuedUtc = DateTimeOffset.UtcNow.AddHours(-3);
        ticket.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1);
        var agedCookie = "__Host-ServicoPalavra=" + cookieOptions.TicketDataFormat.Protect(ticket);
        using (var denied = await SendAsync(validation, "GET", me, agedCookie, Sign("GET", me))) AssertMaintenance(denied);

        var validProof = Sign("GET", me);
        using (var allowed = await SendAsync(validation, "GET", me, adminCookie, validProof))
        {
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            Assert.Equal(adminId, await ResponseIdAsync(allowed));
        }
        using (var replay = await SendAsync(validation, "GET", me, adminCookie, validProof)) AssertMaintenance(replay);
        using (var denied = await SendAsync(validation, "POST", "/api/auth/password/forgot", adminCookie, Sign("POST", "/api/auth/password/forgot"))) AssertMaintenance(denied);
        using (var denied = await SendAsync(validation, "POST", "/api/auth/password/reset", adminCookie, Sign("POST", "/api/auth/password/reset"))) AssertMaintenance(denied);
        using (var csrf = await SendAsync(validation, "POST", "/api/auth/logout", adminCookie, Sign("POST", "/api/auth/logout"))) Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);

        // Even a signed, designated account must still hold the Admin role in Identity.
        using var nonAdmin = Host(original, "restricted", userId);
        using var nonAdminClient = Raw(nonAdmin);
        using (var denied = await SendAsync(nonAdminClient, "GET", me, userCookie, Sign("GET", me))) AssertMaintenance(denied);

        using (var scope = original.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var operatorUser = (await users.FindByIdAsync(adminId.ToString()))!;
            Assert.True((await users.RemoveFromRoleAsync(operatorUser, "Admin")).Succeeded);
            try
            {
                using var denied = await SendAsync(validation, "GET", me, adminCookie, Sign("GET", me));
                AssertMaintenance(denied);
            }
            finally { Assert.True((await users.AddToRoleAsync(operatorUser, "Admin")).Succeeded); }
        }

        using var invalid = Host(original, "not-a-mode", adminId);
        using var invalidClient = Raw(invalid);
        using (var denied = await SendAsync(invalidClient, "GET", me, adminCookie, Sign("GET", me))) AssertMaintenance(denied);
        using var missingOperator = Host(original, "restricted", Guid.Empty);
        using var missingClient = Raw(missingOperator);
        using (var denied = await SendAsync(missingClient, "GET", me, adminCookie, Sign("GET", me))) AssertMaintenance(denied);
        using var noRequiredHmac = Host(original, "restricted", adminId, "optional");
        using var noRequiredClient = Raw(noRequiredHmac);
        using (var denied = await SendAsync(noRequiredClient, "GET", me, adminCookie, Sign("GET", me))) AssertMaintenance(denied);

        using var reopened = Host(original, "open", adminId);
        using var openClient = Raw(reopened);
        using (var response = await SendAsync(openClient, "GET", me, userCookie, Sign("GET", me)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(userId, await ResponseIdAsync(response));
        }
        using (var response = await SendAsync(openClient, "GET", me, adminCookie, Sign("GET", me))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await SendAsync(openClient, "POST", "/api/auth/login")) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [PostgreSqlFact]
    public async Task Workers_stop_in_closed_and_restricted_even_with_recovery_configured()
    {
        using var seed = new SecurityWebApplicationFactory(Port()) { RecoveryEnabled = true, DisableEmailWorker = true };
        using var seedClient = seed.CreateClient();
        await CsrfAsync(seedClient);
        var email = $"pending-maintenance-{Guid.NewGuid():N}@tests.local";
        using var register = await seedClient.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Pending test", email, "Fixture123"));
        register.EnsureSuccessStatusCode();
        await CsrfAsync(seedClient);
        using var forgot = await seedClient.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest(email));
        forgot.EnsureSuccessStatusCode();
        var pendingUserId = await WhoAmIAsync(seedClient);
        using var original = new SecurityWebApplicationFactory(Port()) { RecoveryEnabled = true };
        foreach (var mode in new[] { "closed", "restricted" })
        {
            using var host = Host(original, mode, Guid.NewGuid());
            using var client = Raw(host);
            var worker = host.Services.GetServices<IHostedService>().OfType<PasswordResetEmailWorker>().Single();
            await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(original.PasswordResetEmailSender.Messages);
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pending = await db.PasswordResetEmailWork.AsNoTracking().SingleAsync(work => work.UserId == pendingUserId);
            Assert.Equal(PasswordResetEmailState.Pending, pending.State);
            Assert.Equal(0, pending.Attempts);
            using var recovery = await SendAsync(client, "POST", "/api/auth/password/forgot", proof: Sign("POST", "/api/auth/password/forgot"));
            AssertMaintenance(recovery);
        }
        using var cleanup = seed.Services.CreateScope();
        var cleanupDb = cleanup.ServiceProvider.GetRequiredService<AppDbContext>();
        await cleanupDb.PasswordResetEmailWork.Where(work => work.UserId == pendingUserId).ExecuteDeleteAsync();
    }

    [PostgreSqlFact]
    public async Task Rollback_recovery_is_unavailable_even_with_flag_true_and_open_mode()
    {
        using var original = new SecurityWebApplicationFactory(Port()) { RecoveryEnabled = false };
        using var host = original.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Email:PasswordReset:Enabled"] = "true" })));
        using var client = host.CreateClient();
        await LoginAsync(client, new LoginRequest("admin@tests.local", "Admin12"));
        await CsrfAsync(client);
        var id = await WhoAmIAsync(client);
        using var forgot = await client.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest("admin@tests.local"));
        using var reset = await client.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, "fixture", "Fixture456"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, forgot.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, reset.StatusCode);
        var worker = host.Services.GetServices<IHostedService>().OfType<PasswordResetEmailWorker>().Single();
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(original.PasswordResetEmailSender.Messages);
        Assert.Equal(id, await WhoAmIAsync(client));
    }

    [PostgreSqlFact]
    public async Task Overlapping_instances_do_not_imply_old_requests_have_drained()
    {
        var pause = new ReadPause();
        using var original = new SecurityWebApplicationFactory(Port(), pause) { RecoveryEnabled = false };
        using var client = original.CreateClient();
        await LoginAsync(client, new LoginRequest("admin@tests.local", "Admin12"));
        var adminId = await WhoAmIAsync(client);
        using var closed = Host(original, "closed", adminId);
        using var closedClient = Raw(closed);
        pause.Arm();
        var pending = client.GetAsync("/api/auth/me");
        try
        {
            await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(pending.IsCompleted);
            using var denied = await SendAsync(closedClient, "GET", "/api/planos-biblicos/me/ativo");
            AssertMaintenance(denied);
            Assert.False(pending.IsCompleted);
        }
        finally { pause.Release.TrySetResult(); }
        using var completed = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        // Signal the old host; admission closes immediately during graceful stop.
        original.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
    }

    private WebApplicationFactory<Program> Host(SecurityWebApplicationFactory origin, string mode, Guid user, string hmac = "required") =>
        origin.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Maintenance:Mode"] = mode, ["Maintenance:OperatorUserId"] = user.ToString(), ["Maintenance:OperatorIp"] = OperatorIp,
            ["TrustedClientIdentity:Mode"] = hmac, ["TRUSTED_CLIENT_IDENTITY_KEY"] = Convert.ToHexString(_key)
        })));

    private static HttpClient Raw(WebApplicationFactory<Program> host) => host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    private static int Port() => int.Parse(Environment.GetEnvironmentVariable(ContentTransactionFixture.PostgresPortVariable)!);
    private static string Cookie(HttpResponseMessage response) => response.Headers.GetValues("Set-Cookie").First(value => value.StartsWith("__Host-ServicoPalavra=", StringComparison.Ordinal)).Split(';')[0];
    private static async Task<Guid> ResponseIdAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("data").GetProperty("id").GetGuid();
    }
    private static async Task<Guid> WhoAmIAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/me");
        response.EnsureSuccessStatusCode();
        return await ResponseIdAsync(response);
    }
    private static async Task CsrfAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/csrf");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", json.RootElement.GetProperty("data").GetProperty("token").GetString());
    }
    private static async Task<string> LoginAsync(HttpClient client, LoginRequest login)
    {
        await CsrfAsync(client);
        using var response = await client.PostAsJsonAsync("/api/auth/login", login);
        response.EnsureSuccessStatusCode();
        return Cookie(response);
    }
    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path, string? cookie = null, string? proof = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (!string.IsNullOrEmpty(cookie)) request.Headers.Add("Cookie", cookie);
        if (proof is not null) request.Headers.Add(Header, proof);
        return await client.SendAsync(request);
    }
    private string Sign(string method, string target, string ip = OperatorIp, int seconds = 0)
    {
        var issued = DateTimeOffset.UtcNow.AddSeconds(seconds).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = Guid.NewGuid().ToString("N");
        var signature = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"v1\n{issued}\n{nonce}\n{ip}\n{method}\n{target}"));
        return $"v1|{issued}|{nonce}|{ip}|{Convert.ToHexString(signature)}";
    }
    private static void AssertMaintenance(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("active", response.Headers.GetValues(Marker).Single());
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(TimeSpan.FromSeconds(60), response.Headers.RetryAfter?.Delta);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    private sealed class TestLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => _stopping.Token;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() => _stopping.Cancel();
        public void Dispose() => _stopping.Dispose();
    }

    private sealed class ReadPause : DbCommandInterceptor
    {
        private int _armed;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Arm() => Interlocked.Exchange(ref _armed, 1);
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }
}
