using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Infrastructure.Email;
using ServicoPalavra.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace ServicoPalavra.IntegrationTests;

public sealed class PasswordSecurityTests(ITestOutputHelper output)
{
    private const string OldPassword = "StrongPass123";
    private const string NewPassword = "NewStrongPass456";

    [Fact]
    public async Task Reset_revokes_all_old_sessions_but_preserves_other_accounts_and_does_not_sign_in()
    {
        using var factory = new SecurityWebApplicationFactory();
        var (email, id, token) = await CreateUserAsync(factory);
        var (otherEmail, _, _) = await CreateUserAsync(factory);
        using var first = await LoginAsync(factory, email, OldPassword);
        using var second = await LoginAsync(factory, email, OldPassword);
        using var other = await LoginAsync(factory, otherEmail, OldPassword);
        using var reset = factory.CreateClient();
        await CsrfAsync(reset);
        var response = await reset.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, NewPassword));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [],
            value => value.StartsWith("__Host-ServicoPalavra=", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/auth/me")).StatusCode);
        using var login = factory.CreateClient();
        await CsrfAsync(login);
        Assert.Equal(HttpStatusCode.Unauthorized, (await login.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, OldPassword))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await login.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, NewPassword))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await reset.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, OldPassword))).StatusCode);
    }

    [Fact]
    public async Task Fresh_cookie_is_not_renewed_and_valid_sliding_cookie_is_renewed()
    {
        using var factory = new SecurityWebApplicationFactory();
        var (email, _, _) = await CreateUserAsync(factory);
        using var login = factory.CreateClient();
        await CsrfAsync(login);
        using var signedIn = await login.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, OldPassword));
        signedIn.EnsureSuccessStatusCode();
        var cookie = signedIn.Headers.GetValues("Set-Cookie").First(value => value.StartsWith("__Host-ServicoPalavra=", StringComparison.Ordinal)).Split(';')[0];
        using var raw = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var fresh = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        fresh.Headers.Add("Cookie", cookie);
        using var freshResponse = await raw.SendAsync(fresh);
        Assert.Equal(HttpStatusCode.OK, freshResponse.StatusCode);
        Assert.False(freshResponse.Headers.Contains("Set-Cookie"));

        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var ticket = options.TicketDataFormat.Unprotect(cookie[(cookie.IndexOf('=') + 1)..])!;
        ticket.Properties.IssuedUtc = DateTimeOffset.UtcNow.AddHours(-3);
        ticket.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1);
        using var aged = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        aged.Headers.Add("Cookie", "__Host-ServicoPalavra=" + options.TicketDataFormat.Protect(ticket));
        using var renewed = await raw.SendAsync(aged);
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        Assert.True(renewed.Headers.TryGetValues("Set-Cookie", out var values));
        Assert.Contains(values, value => value.StartsWith("__Host-ServicoPalavra=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Expired_token_is_rejected_without_changing_password()
    {
        using var factory = new SecurityWebApplicationFactory();
        var (email, id, _) = await CreateUserAsync(factory);
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(id.ToString()))!;
        var protector = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("DataProtectorTokenProvider");
        // Construct a protected historical Identity token without waiting an hour.
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(DateTimeOffset.UtcNow.AddHours(-2).UtcTicks);
            writer.Write(id.ToString());
            writer.Write("ResetPassword");
            writer.Write(user.SecurityStamp!);
        }
        var expired = Convert.ToBase64String(protector.Protect(payload.ToArray()));
        using var client = factory.CreateClient();
        await CsrfAsync(client);
        var result = await client.PostAsJsonAsync("/api/auth/password/reset",
            new ResetPasswordRequest(id, WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(expired)), NewPassword));
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        using var valid = await LoginAsync(factory, email, OldPassword);
    }

    [Fact]
    public async Task Token_for_another_identity_purpose_is_rejected()
    {
        using var factory = new SecurityWebApplicationFactory();
        var (email, id, _) = await CreateUserAsync(factory);
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(id.ToString()))!;
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        using var client = factory.CreateClient();
        await CsrfAsync(client);
        var response = await client.PostAsJsonAsync("/api/auth/password/reset",
            new ResetPasswordRequest(id, WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token)), NewPassword));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var valid = await LoginAsync(factory, email, OldPassword);
    }

    [PostgreSqlFact]
    public async Task Recovery_with_postgres_and_simulated_mailjet_revokes_sessions_end_to_end()
    {
        var mailjet = new MailjetCapture();
        using var factory = new SecurityWebApplicationFactory(PostgresPort()) { SimulatedMailjet = mailjet };
        var (email, id, _) = await CreateUserAsync(factory);
        using var oldSession = await LoginAsync(factory, email, OldPassword);
        using var recovery = factory.CreateClient();
        await CsrfAsync(recovery);
        using var requested = await recovery.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest(email));
        Assert.Equal(HttpStatusCode.OK, requested.StatusCode);
        var body = await mailjet.Received.Task.WaitAsync(TimeSpan.FromSeconds(15));
        using var document = JsonDocument.Parse(body);
        var message = document.RootElement.GetProperty("Messages")[0];
        Assert.Equal("disabled", message.GetProperty("TrackOpens").GetString());
        Assert.Equal("disabled", message.GetProperty("TrackClicks").GetString());
        var text = message.GetProperty("TextPart").GetString()!;
        var html = message.GetProperty("HTMLPart").GetString()!;
        Assert.Contains("válido por uma hora", text);
        Assert.Contains("pode ignorar", html);
        var link = new Uri(text.Split('\n').Single(line => line.StartsWith("https://", StringComparison.Ordinal)).Trim());
        Assert.Empty(link.Query);
        var parameters = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery("?" + link.Fragment[1..]);
        Assert.Equal(id.ToString(), parameters["userId"].ToString());
        using var reset = await recovery.PostAsJsonAsync("/api/auth/password/reset",
            new ResetPasswordRequest(id, parameters["token"].ToString(), NewPassword));
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldSession.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await recovery.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, OldPassword))).StatusCode);
        using var newSession = await LoginAsync(factory, email, NewPassword);
    }

    [PostgreSqlFact]
    public async Task Concurrent_resets_use_independent_connections_and_only_one_commits()
    {
        var barrier = new PasswordSaveBarrier();
        using var factory = new SecurityWebApplicationFactory(PostgresPort(), barrier);
        var (_, id, token) = await CreateUserAsync(factory);
        using var first = factory.CreateClient();
        using var second = factory.CreateClient();
        await CsrfAsync(first);
        await CsrfAsync(second);
        barrier.Arm();
        var responses = await Task.WhenAll(
            first.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, NewPassword)),
            second.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, "OtherStrongPass789")))
            .WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(2, barrier.ConnectionCount);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.BadRequest);
    }

    [PostgreSqlFact]
    public async Task Reset_invalidates_queue_and_rejects_late_admission_using_old_stamp()
    {
        using var factory = new SecurityWebApplicationFactory(PostgresPort()) { DisableEmailWorker = true };
        var (email, id, token) = await CreateUserAsync(factory);
        string stamp;
        string normalized;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.AsNoTracking().SingleAsync(user => user.Id == id);
            stamp = user.SecurityStamp!;
            normalized = user.NormalizedEmail!;
            await scope.ServiceProvider.GetRequiredService<IPasswordResetEmailQueue>().RequestAsync(normalized, id, stamp);
            Assert.Equal(1, await db.PasswordResetEmailWork.Where(work => work.UserId == id
                && work.State == PasswordResetEmailState.Pending).ExecuteUpdateAsync(set => set
                    .SetProperty(work => work.State, PasswordResetEmailState.Processing)
                    .SetProperty(work => work.LeaseId, Guid.NewGuid())
                    .SetProperty(work => work.LeaseUntil, DateTime.UtcNow.AddMinutes(2))));
        }
        using var client = factory.CreateClient();
        await CsrfAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, NewPassword))).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(PasswordResetEmailState.Expired, (await db.PasswordResetEmailWork.AsNoTracking()
                .SingleAsync(work => work.UserId == id)).State);
            await scope.ServiceProvider.GetRequiredService<IPasswordResetEmailQueue>().RequestAsync(normalized, id, stamp);
            Assert.False(await db.PasswordResetEmailWork.AnyAsync(work => work.UserId == id &&
                (work.State == PasswordResetEmailState.Pending || work.State == PasswordResetEmailState.Processing)));
        }
        Assert.False(string.IsNullOrEmpty(email));
    }

    [PostgreSqlFact]
    public async Task Admission_waiting_for_reset_commit_cannot_restore_an_old_stamp()
    {
        var commit = new ResetCommitPause();
        var admission = new QueueLockNotification();
        using var factory = new SecurityWebApplicationFactory(PostgresPort(), commit, admission) { DisableEmailWorker = true };
        var (_, id, token) = await CreateUserAsync(factory);
        string stamp;
        string normalized;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.AsNoTracking().SingleAsync(user => user.Id == id);
            stamp = user.SecurityStamp!;
            normalized = user.NormalizedEmail!;
        }
        using var client = factory.CreateClient();
        await CsrfAsync(client);
        commit.Arm();
        var reset = client.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, NewPassword));
        await commit.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
        using var queueScope = factory.Services.CreateScope();
        admission.Arm();
        var queued = queueScope.ServiceProvider.GetRequiredService<IPasswordResetEmailQueue>().RequestAsync(normalized, id, stamp);
        try
        {
            await admission.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(queued.IsCompleted);
        }
        finally { commit.Release.TrySetResult(); }
        Assert.Equal(HttpStatusCode.OK, (await reset.WaitAsync(TimeSpan.FromSeconds(15))).StatusCode);
        await queued.WaitAsync(TimeSpan.FromSeconds(15));
        var context = queueScope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await context.PasswordResetEmailWork.AnyAsync(work => work.UserId == id &&
            (work.State == PasswordResetEmailState.Pending || work.State == PasswordResetEmailState.Processing)));
    }

    [PostgreSqlFact]
    public async Task Login_read_before_reset_cannot_create_a_valid_session_after_reset()
    {
        var pause = new UserReadPause();
        using var factory = new SecurityWebApplicationFactory(PostgresPort(), pause);
        var (email, id, token) = await CreateUserAsync(factory);
        using var login = factory.CreateClient();
        using var reset = factory.CreateClient();
        await CsrfAsync(login);
        await CsrfAsync(reset);
        pause.Arm();
        var pendingLogin = login.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, OldPassword));
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
        try
        {
            var changed = await reset.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, NewPassword));
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        }
        finally { pause.Release.TrySetResult(); }
        using var result = await pendingLogin.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Contains(result.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized });
        Assert.Equal(HttpStatusCode.Unauthorized, (await login.GetAsync("/api/auth/me")).StatusCode);
    }

    [PostgreSqlFact]
    public async Task Sliding_renewal_racing_reset_cannot_restore_a_valid_session()
    {
        var pause = new UserReadPause();
        using var factory = new SecurityWebApplicationFactory(PostgresPort(), pause);
        var (email, id, token) = await CreateUserAsync(factory);
        using var login = factory.CreateClient();
        await CsrfAsync(login);
        using var signedIn = await login.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, OldPassword));
        signedIn.EnsureSuccessStatusCode();
        var cookie = signedIn.Headers.GetValues("Set-Cookie").First(value => value.StartsWith("__Host-ServicoPalavra=", StringComparison.Ordinal)).Split(';')[0];
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var ticket = options.TicketDataFormat.Unprotect(cookie[(cookie.IndexOf('=') + 1)..])!;
        ticket.Properties.IssuedUtc = DateTimeOffset.UtcNow.AddHours(-3);
        ticket.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1);
        var agedCookie = "__Host-ServicoPalavra=" + options.TicketDataFormat.Protect(ticket);
        using var raw = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var reset = factory.CreateClient();
        await CsrfAsync(reset);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Add("Cookie", agedCookie);
        pause.Arm();
        var renewal = raw.SendAsync(request);
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
        try
        {
            var changed = await reset.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, NewPassword));
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        }
        finally { pause.Release.TrySetResult(); }
        using var response = await renewal.WaitAsync(TimeSpan.FromSeconds(15));
        var renewed = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(value => value.StartsWith("__Host-ServicoPalavra=", StringComparison.Ordinal))?.Split(';')[0] : null;
        using var replay = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        replay.Headers.Add("Cookie", renewed ?? agedCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, (await raw.SendAsync(replay)).StatusCode);
    }

    [PostgreSqlFact]
    public async Task Identity_tokens_and_cookies_survive_a_restart_until_reset()
    {
        using var first = new SecurityWebApplicationFactory(PostgresPort()) { LegacyStampValidation = true };
        var (email, id, token) = await CreateUserAsync(first);
        using var login = first.CreateClient();
        await CsrfAsync(login);
        using var signedIn = await login.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, OldPassword));
        signedIn.EnsureSuccessStatusCode();
        var cookie = signedIn.Headers.GetValues("Set-Cookie").First(value => value.StartsWith("__Host-ServicoPalavra=", StringComparison.Ordinal)).Split(';')[0];
        using var restarted = new SecurityWebApplicationFactory(PostgresPort());
        using var raw = restarted.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.OK, (await raw.SendAsync(request)).StatusCode);
        using var reset = restarted.CreateClient();
        await CsrfAsync(reset);
        Assert.Equal(HttpStatusCode.OK, (await reset.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, NewPassword))).StatusCode);
        using var replay = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        replay.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, (await raw.SendAsync(replay)).StatusCode);
    }

    [PostgreSqlFact]
    public async Task Disabled_recovery_preserves_pending_work_password_and_existing_session()
    {
        using var enabled = new SecurityWebApplicationFactory(PostgresPort()) { DisableEmailWorker = true };
        var (email, id, token) = await CreateUserAsync(enabled);
        using var login = enabled.CreateClient();
        await CsrfAsync(login);
        using var signedIn = await login.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, OldPassword));
        signedIn.EnsureSuccessStatusCode();
        var cookie = signedIn.Headers.GetValues("Set-Cookie").First(value => value.StartsWith("__Host-ServicoPalavra=", StringComparison.Ordinal)).Split(';')[0];
        await CsrfAsync(login);
        Assert.Equal(HttpStatusCode.OK, (await login.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest(email))).StatusCode);

        using var disabled = new SecurityWebApplicationFactory(PostgresPort()) { RecoveryEnabled = false };
        using var client = disabled.CreateClient();
        await CsrfAsync(client);
        using var known = await client.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest(email));
        using var unknown = await client.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest($"missing-{Guid.NewGuid():N}@tests.local"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, known.StatusCode);
        Assert.Equal(known.StatusCode, unknown.StatusCode);
        Assert.Equal(await known.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
        Assert.True(known.Headers.CacheControl?.NoStore);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, NewPassword))).StatusCode);

        using (var scope = disabled.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var queue = scope.ServiceProvider.GetRequiredService<PasswordResetEmailQueue>();
            var pending = await db.PasswordResetEmailWork.SingleAsync(work => work.UserId == id);
            Assert.Equal(PasswordResetEmailState.Pending, pending.State);
            Assert.False(queue.Enabled);
            Assert.Null(await queue.ClaimAsync());
            await scope.ServiceProvider.GetRequiredService<PasswordResetEmailProcessor>().ProcessAsync(pending);
            Assert.Empty(disabled.PasswordResetEmailSender.Messages);
            Assert.Equal(PasswordResetEmailState.Pending, (await db.PasswordResetEmailWork.AsNoTracking().SingleAsync(work => work.UserId == id)).State);
        }
        var worker = disabled.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<PasswordResetEmailWorker>().Single();
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(disabled.PasswordResetEmailSender.Messages);

        using var raw = disabled.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        me.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.OK, (await raw.SendAsync(me)).StatusCode);
        using var oldPassword = await LoginAsync(disabled, email, OldPassword);
        Assert.Equal(HttpStatusCode.OK, (await oldPassword.GetAsync("/api/auth/me")).StatusCode);
    }

    [PostgreSqlFact]
    public async Task Queue_failure_rolls_back_password_and_stamp()
    {
        var failure = new QueueUpdateFailure();
        using var factory = new SecurityWebApplicationFactory(PostgresPort(), failure);
        var (email, id, token) = await CreateUserAsync(factory);
        using var client = factory.CreateClient();
        await CsrfAsync(client);
        failure.Armed = true;
        var failed = await client.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, NewPassword));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        failure.Armed = false;
        using var oldLogin = await LoginAsync(factory, email, OldPassword);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/password/reset", new ResetPasswordRequest(id, token, NewPassword))).StatusCode);
    }

    [Fact]
    public async Task Recovery_responses_hide_timing_and_do_not_cache()
    {
        using var factory = new SecurityWebApplicationFactory();
        var (email, _, _) = await CreateUserAsync(factory);
        var (inactive, inactiveId, _) = await CreateUserAsync(factory);
        var (locked, lockedId, _) = await CreateUserAsync(factory);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Users.Where(user => user.Id == inactiveId).ExecuteUpdateAsync(set => set.SetProperty(user => user.Ativo, false));
            await db.Users.Where(user => user.Id == lockedId).ExecuteUpdateAsync(set => set
                .SetProperty(user => user.LockoutEnabled, true)
                .SetProperty(user => user.LockoutEnd, DateTimeOffset.UtcNow.AddHours(1)));
        }
        using var client = factory.CreateClient();
        await CsrfAsync(client);
        var addresses = new[] { email, "missing@tests.local", inactive, locked, "admin@tests.local" };
        var measurements = addresses.Select(_ => new List<double>()).ToArray();
        string? expected = null;
        for (var i = 0; i < 20; i++)
        {
            foreach (var kind in i % 2 == 0 ? Enumerable.Range(0, addresses.Length) : Enumerable.Range(0, addresses.Length).Reverse())
            {
                var watch = Stopwatch.StartNew();
                using var response = await client.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest(addresses[kind]));
                watch.Stop();
                measurements[kind].Add(watch.Elapsed.TotalMilliseconds);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.False(response.Headers.Contains("Server-Timing"));
                Assert.True(response.Headers.CacheControl?.NoStore);
                Assert.Contains("no-referrer", response.Headers.GetValues("Referrer-Policy"));
                var body = await response.Content.ReadAsStringAsync();
                expected ??= body;
                Assert.Equal(expected, body);
            }
        }
        using var noCsrf = factory.CreateClient();
        using var rejected = await noCsrf.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest(email));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.True(rejected.Headers.CacheControl?.NoStore);
        Assert.False(rejected.Headers.Contains("Server-Timing"));
        for (var kind = 0; kind < addresses.Length; kind++)
            output.WriteLine($"forgot kind={kind} n=20 p50={Percentile(measurements[kind], .50):F2}ms p95={Percentile(measurements[kind], .95):F2}ms");
    }

    [PostgreSqlFact]
    public async Task Measure_authenticated_endpoints_with_legacy_and_immediate_stamp_validation()
    {
        using var legacy = new SecurityWebApplicationFactory(PostgresPort()) { LegacyStampValidation = true };
        using var current = new SecurityWebApplicationFactory(PostgresPort());
        var (email, _, _) = await CreateUserAsync(legacy);
        using var before = await LoginAsync(legacy, email, OldPassword);
        using var after = await LoginAsync(current, email, OldPassword);
        foreach (var path in new[] { "/api/auth/me", "/api/dashboard/me", "/api/conteudos", "/api/planos-biblicos/me/ativo" })
        {
            foreach (var (name, factory, client) in new[] { ("before", legacy, before), ("after", current, after) })
            {
                using var warmup = await client.GetAsync(path);
                factory.DashboardCommandCounter.Reset();
                var times = new List<double>();
                using var process = Process.GetCurrentProcess();
                var cpu = process.TotalProcessorTime;
                for (var i = 0; i < 20; i++)
                {
                    var watch = Stopwatch.StartNew();
                    using var response = await client.GetAsync(path);
                    _ = await response.Content.ReadAsByteArrayAsync();
                    watch.Stop();
                    times.Add(watch.Elapsed.TotalMilliseconds);
                    Assert.InRange((int)response.StatusCode, 200, 404);
                }
                process.Refresh();
                output.WriteLine($"{name} {path} n=20 SQL/request={factory.DashboardCommandCounter.Count / 20.0:F2} p50={Percentile(times, .50):F2}ms p95={Percentile(times, .95):F2}ms CPU={(process.TotalProcessorTime - cpu).TotalMilliseconds:F0}ms");
            }
        }
    }

    private static double Percentile(List<double> values, double fraction) =>
        values.Order().ElementAt((int)Math.Ceiling(values.Count * fraction) - 1);

    private static int PostgresPort() => int.Parse(Environment.GetEnvironmentVariable(ContentTransactionFixture.PostgresPortVariable)!);

    private static async Task<(string Email, Guid Id, string Token)> CreateUserAsync(SecurityWebApplicationFactory factory)
    {
        var email = $"security-{Guid.NewGuid():N}@tests.local";
        using var client = factory.CreateClient();
        await CsrfAsync(client);
        using var response = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Security Test", email, OldPassword));
        response.EnsureSuccessStatusCode();
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        var token = await users.GeneratePasswordResetTokenAsync(user);
        return (email, user.Id, WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token)));
    }

    private static async Task<HttpClient> LoginAsync(SecurityWebApplicationFactory factory, string email, string password)
    {
        var client = factory.CreateClient();
        await CsrfAsync(client);
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
        response.EnsureSuccessStatusCode();
        return client;
    }

    private static async Task CsrfAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/csrf");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", document.RootElement.GetProperty("data").GetProperty("token").GetString());
    }

    private sealed class MailjetCapture : HttpMessageHandler
    {
        internal TaskCompletionSource<string> Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://api.mailjet.com/v3.1/send", request.RequestUri!.AbsoluteUri);
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Received.TrySetResult(body);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"Messages":[{"Status":"success","To":[{"MessageID":123}]}]}""", Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class PasswordSaveBarrier : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte> _connections = new();
        private int _remaining;
        internal int ConnectionCount => _connections.Count;
        internal void Arm() => Volatile.Write(ref _remaining, 2);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _remaining) > 0 && eventData.Context!.ChangeTracker.Entries<ApplicationUser>()
                .Any(entry => entry.State == EntityState.Modified && entry.Property(user => user.PasswordHash).IsModified))
            {
                var connection = (Npgsql.NpgsqlConnection)eventData.Context.Database.GetDbConnection();
                // Open the independent connection before releasing either writer.
                if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(cancellationToken);
                _connections.TryAdd(connection.ProcessID, 0);
                if (Interlocked.Decrement(ref _remaining) == 0) _ready.TrySetResult();
                await _ready.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }

    private sealed class ResetCommitPause : DbTransactionInterceptor
    {
        internal TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;
        internal void Arm() => Volatile.Write(ref _armed, 1);

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Reached.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }

    private sealed class QueueLockNotification : DbCommandInterceptor
    {
        internal TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;
        internal void Arm() => Volatile.Write(ref _armed, 1);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_advisory_xact_lock(72323003)", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _armed, 0) == 1) Reached.TrySetResult();
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class UserReadPause : DbCommandInterceptor
    {
        internal TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;
        internal void Arm() => Volatile.Write(ref _armed, 1);

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"Usuarios\"", StringComparison.Ordinal)
                && Interlocked.CompareExchange(ref _armed, 0, 1) == 1)
            {
                Reached.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }

    private sealed class QueueUpdateFailure : DbCommandInterceptor
    {
        internal bool Armed { get; set; }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.CommandText.Contains("UPDATE \"PasswordResetEmailWork\"", StringComparison.Ordinal))
                throw new InvalidOperationException("Disposable test failure.");
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
