using Microsoft.AspNetCore.DataProtection;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Infrastructure;
using ServicoPalavra.Infrastructure.Email;
using ServicoPalavra.Infrastructure.Persistence;

namespace ServicoPalavra.IntegrationTests;

public sealed class PasswordResetEmailQueueTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("invalid", false)]
    [InlineData("true", true)]
    public void Recovery_requires_explicit_opt_in_even_with_valid_queue_key(string? flag, bool expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Maintenance:Mode"] = "open",
                ["Email:PasswordReset:Enabled"] = flag,
            ["Email:PasswordReset:Queue:HmacKey"] = new string('c', 64)
        }).Build();
        Assert.Equal(expected, new PasswordResetQueueOptions(configuration, allowPasswordRecoveryForTests: true).Enabled);
    }

    [Fact]
    public void Application_registration_keeps_recovery_disabled_even_with_valid_configuration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Maintenance:Mode"] = "open",
            ["Email:PasswordReset:Enabled"] = "true",
            ["Email:PasswordReset:Queue:HmacKey"] = new string('c', 64)
        }).Build();
        var services = new ServiceCollection();
        services.AddInfrastructure(configuration);
        using var provider = services.BuildServiceProvider();
        Assert.False(provider.GetRequiredService<PasswordResetQueueOptions>().Enabled);
    }

    [Fact]
    public async Task Active_capacity_remains_bounded_and_new_admission_recovers_after_completion()
    {
        await using var host = await QueueHost.CreateAsync();
        for (var index = 0; index < PasswordResetQueueOptions.ActiveCapacity; index++)
        {
            await host.UseQueueAsync(queue => queue.RequestAsync($"UNKNOWN-{index}@EXAMPLE.INVALID", null, null));
        }

        var user = await host.CreateUserAsync();
        await host.RequestAsync(user);
        await host.UseDbAsync(async db => Assert.Equal(PasswordResetQueueOptions.ActiveCapacity,
            await db.PasswordResetEmailWork.CountAsync()));

        await host.ProcessAsync((await host.ClaimAsync())!);
        await host.RequestAsync(user);
        Assert.Equal(PasswordResetEmailState.Pending, (await host.WorkAsync(user)).State);
        Assert.Empty(host.Sender.Messages);
    }

    [Fact]
    public async Task Persists_requests_and_suppresses_same_identity_across_restart()
    {
        await using var host = await QueueHost.CreateAsync();
        var user = await host.CreateUserAsync();
        await host.RequestAsync(user);
        var original = await host.WorkAsync(user);
        host.Restart();
        await host.RequestAsync(user);
        var duplicate = await host.WorkAsync(user);
        Assert.Equal(original.RequestId, duplicate.RequestId);
        Assert.Equal(PasswordResetEmailState.Pending, duplicate.State);
        Assert.DoesNotContain(user.Email!, duplicate.IdentityKey);
        Assert.NotEqual(user.SecurityStamp, duplicate.StampFingerprint);

        host.Clock.Advance(TimeSpan.FromMinutes(5));
        await host.RequestAsync(user);
        var replacement = await host.WorkAsync(user);
        Assert.NotEqual(original.RequestId, replacement.RequestId);
        Assert.Equal(host.Clock.GetUtcNow().UtcDateTime.AddMinutes(15), replacement.ExpiresAt);
        await host.ProcessAsync((await host.ClaimAsync())!);
        Assert.Equal(PasswordResetEmailState.Accepted, (await host.WorkAsync(user)).State);
        Assert.Single(host.Sender.Messages);
    }

    [PostgreSqlFact]
    public async Task Concurrent_requests_and_workers_share_one_identity_and_one_lease()
    {
        await using var host = await QueueHost.CreateAsync(postgres: true);
        var user = await host.CreateUserAsync();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => host.RequestAsync(user)));

        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => host.ClaimAsync()));
        var job = Assert.Single(claims.OfType<PasswordResetEmailWork>());
        Assert.Equal(user.Id, job.UserId);
        await host.ProcessAsync(job);
        Assert.Single(host.Sender.Messages);
        Assert.Equal(1, await host.ReservationCountAsync());
        Assert.Null(await host.ClaimAsync());
    }

    [PostgreSqlFact]
    public async Task PostgreSql_reservation_is_committed_before_simulated_mailjet_http_call()
    {
        await using var host = await QueueHost.CreateAsync(postgres: true, useHttp: true);
        var user = await host.CreateUserAsync();
        await host.RequestAsync(user);
        await host.ProcessAsync((await host.ClaimAsync())!);

        Assert.Equal(1, host.Http.Requests);
        Assert.True(host.Http.ReservationCommitted);
        Assert.Equal(PasswordResetEmailState.Accepted, (await host.WorkAsync(user)).State);
        Assert.Equal(1, await host.ReservationCountAsync());
    }

    [PostgreSqlFact]
    public async Task Abandoned_lease_before_dispatch_recovers_after_restart_and_stale_owner_is_fenced()
    {
        await using var host = await QueueHost.CreateAsync(postgres: true);
        var user = await host.CreateUserAsync();
        await host.RequestAsync(user);
        var first = (await host.ClaimAsync())!;
        Assert.NotNull(first.LeaseId);
        host.Clock.Advance(PasswordResetQueueOptions.LeaseDuration);
        host.Restart();
        await host.RecoverAsync();
        var second = (await host.ClaimAsync())!;
        Assert.Equal(first.RequestId, second.RequestId);
        Assert.NotEqual(first.LeaseId, second.LeaseId);
        Assert.Equal(DispatchReservationResult.Stale, await host.ReserveAsync(first, user));
        await host.CompleteAsync(first, PasswordResetEmailState.Accepted);
        Assert.Equal(second.LeaseId, (await host.WorkAsync(user)).LeaseId);

        await host.ProcessAsync(second);
        Assert.Single(host.Sender.Messages);
        Assert.Equal(1, await host.ReservationCountAsync());
    }

    [Fact]
    public async Task A_reservation_cannot_be_used_for_a_different_user_or_a_changed_stamp()
    {
        await using var host = await QueueHost.CreateAsync();
        var first = await host.CreateUserAsync();
        var second = await host.CreateUserAsync();
        await host.RequestAsync(first);
        var job = (await host.ClaimAsync())!;
        Assert.Equal(DispatchReservationResult.Stale, await host.ReserveAsync(job, second));
        await host.UseDbAsync(db => db.Users.Where(user => user.Id == first.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.SecurityStamp, "new-security-stamp")));
        Assert.Equal(DispatchReservationResult.Stale, await host.ReserveAsync(job, first));
        await host.ProcessAsync(job);
        Assert.Equal(PasswordResetEmailState.Expired, (await host.WorkAsync(first)).State);

        await host.RequestAsync(second);
        await host.ProcessAsync((await host.ClaimAsync())!);
        Assert.Equal(second.Id, Assert.Single(host.Sender.Messages));
        Assert.Equal(1, await host.ReservationCountAsync());
    }

    [PostgreSqlFact]
    public async Task Abandoned_dispatch_is_indeterminate_and_never_automatically_resent()
    {
        await using var host = await QueueHost.CreateAsync(postgres: true);
        var user = await host.CreateUserAsync();
        await host.RequestAsync(user);
        var job = (await host.ClaimAsync())!;
        Assert.Equal(DispatchReservationResult.Reserved, await host.ReserveAsync(job, user));
        Assert.True((await host.WorkAsync(user)).DispatchStarted);
        host.Clock.Advance(PasswordResetQueueOptions.LeaseDuration);
        host.Restart();
        await host.RecoverAsync();
        Assert.Equal(PasswordResetEmailState.Indeterminate, (await host.WorkAsync(user)).State);
        Assert.Null(await host.ClaimAsync());
        Assert.Equal(DispatchReservationResult.Stale, await host.ReserveAsync(job, user));
        Assert.Equal(1, await host.ReservationCountAsync());
        Assert.Empty(host.Sender.Messages);
    }

    [PostgreSqlFact]
    public async Task Account_change_after_reservation_prevents_dispatch_and_preserves_charge()
    {
        await using var host = await QueueHost.CreateAsync(postgres: true);
        var user = await host.CreateUserAsync();
        await host.RequestAsync(user);
        var job = (await host.ClaimAsync())!;
        Assert.Equal(DispatchReservationResult.Reserved, await host.ReserveAsync(job, user));
        await host.UseQueueAsync(async queue =>
            Assert.True(await queue.CanDispatchAsync(job, user.Id, user.SecurityStamp!, user.NormalizedEmail!, user.Email!)));
        await host.UseDbAsync(db => db.Users.Where(account => account.Id == user.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(account => account.SecurityStamp, "changed-after-reservation")));
        await host.UseQueueAsync(async queue =>
            Assert.False(await queue.CanDispatchAsync(job, user.Id, user.SecurityStamp!, user.NormalizedEmail!, user.Email!)));
        await host.CompleteAsync(job, PasswordResetEmailState.Expired);
        Assert.Equal(1, await host.ReservationCountAsync());
        Assert.Empty(host.Sender.Messages);
    }

    [PostgreSqlFact]
    public async Task Actual_provider_acceptance_before_persistence_can_only_recover_as_indeterminate()
    {
        await using var host = await QueueHost.CreateAsync(postgres: true);
        var user = await host.CreateUserAsync();
        await host.RequestAsync(user);
        var job = (await host.ClaimAsync())!;
        Assert.Equal(DispatchReservationResult.Reserved, await host.ReserveAsync(job, user));

        // Simulate the process stopping after the external provider accepted the attempt.
        await host.Sender.SendPasswordResetAsync(user.Email!, user.Nome, user.Id, "fake-token");
        host.Restart();
        host.Clock.Advance(PasswordResetQueueOptions.LeaseDuration);
        await host.RecoverAsync();
        Assert.Null(await host.ClaimAsync());
        Assert.Single(host.Sender.Messages);
        Assert.Equal(PasswordResetEmailState.Indeterminate, (await host.WorkAsync(user)).State);
        Assert.Equal(1, await host.ReservationCountAsync());
    }

    [Theory]
    [InlineData(PasswordResetEmailFailure.TimedOut)]
    [InlineData(PasswordResetEmailFailure.InvalidResponse)]
    [InlineData(PasswordResetEmailFailure.TransientFailure)]
    public async Task Ambiguous_transport_failures_are_terminal_and_charged(PasswordResetEmailFailure failure)
    {
        await using var host = await QueueHost.CreateAsync();
        var user = await host.CreateUserAsync();
        host.Sender.Failure = new PasswordResetEmailException(failure);
        await host.RequestAsync(user);
        await host.ProcessAsync((await host.ClaimAsync())!);
        Assert.Equal(PasswordResetEmailState.Indeterminate, (await host.WorkAsync(user)).State);
        host.Restart();
        await host.RecoverAsync();
        Assert.Null(await host.ClaimAsync());
        Assert.Equal(1, await host.ReservationCountAsync());
        Assert.Single(host.Sender.Messages);
    }

    [Fact]
    public async Task Retry_after_is_respected_and_explicit_rejections_are_limited()
    {
        await using var host = await QueueHost.CreateAsync();
        var user = await host.CreateUserAsync();
        await host.RequestAsync(user);
        host.Sender.Failure = new PasswordResetEmailException(PasswordResetEmailFailure.RateLimited, retryAfter: TimeSpan.FromSeconds(90));
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await host.ProcessAsync((await host.ClaimAsync())!);
            var row = await host.WorkAsync(user);
            Assert.Equal(attempt, row.Attempts);
            Assert.Null(await host.ClaimAsync());
            if (attempt < 3)
            {
                Assert.Equal(PasswordResetEmailState.Pending, row.State);
                Assert.True(row.NextAttemptAt >= host.Clock.GetUtcNow().UtcDateTime.AddSeconds(90));
                Assert.True(row.NextAttemptAt <= host.Clock.GetUtcNow().UtcDateTime.AddSeconds(95));
                host.Clock.Advance(row.NextAttemptAt - host.Clock.GetUtcNow().UtcDateTime - TimeSpan.FromSeconds(1));
                Assert.Null(await host.ClaimAsync());
                host.Clock.Advance(TimeSpan.FromSeconds(1));
            }
            else
            {
                Assert.Equal(PasswordResetEmailState.DefinitiveFailure, row.State);
            }
        }

        Assert.Equal(3, await host.ReservationCountAsync());
        Assert.Equal(3, host.Sender.Messages.Count);
    }

    [Fact]
    public void Backoff_jitter_and_expiry_are_deterministic()
    {
        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        var work = new PasswordResetEmailWork { ExpiresAt = now.AddMinutes(15) };
        Assert.Equal(now.AddSeconds(19), PasswordResetEmailProcessor.CalculateRetryAt(work, now, null, 4));
        work.Attempts = 1;
        Assert.Equal(now.AddSeconds(34), PasswordResetEmailProcessor.CalculateRetryAt(work, now, null, 4));
        Assert.Equal(now.AddSeconds(94), PasswordResetEmailProcessor.CalculateRetryAt(work, now, TimeSpan.FromSeconds(90), 4));
        Assert.Null(PasswordResetEmailProcessor.CalculateRetryAt(work, now, TimeSpan.MaxValue, 4));
        work.Attempts = 2;
        Assert.Null(PasswordResetEmailProcessor.CalculateRetryAt(work, now, null, 4));
    }

    [Fact]
    public async Task Expired_and_changed_accounts_and_unknown_identities_do_not_send()
    {
        await using var host = await QueueHost.CreateAsync();
        var expired = await host.CreateUserAsync();
        await host.RequestAsync(expired);
        host.Clock.Advance(TimeSpan.FromMinutes(15));
        await host.RecoverAsync();
        Assert.Equal(PasswordResetEmailState.Expired, (await host.WorkAsync(expired)).State);

        var changed = await host.CreateUserAsync();
        await host.RequestAsync(changed);
        await host.UseDbAsync(db => db.Users.Where(u => u.Id == changed.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.SecurityStamp, "changed-stamp")));
        await host.ProcessAsync((await host.ClaimAsync())!);
        Assert.Equal(PasswordResetEmailState.Expired, (await host.WorkAsync(changed)).State);

        var disabled = await host.CreateUserAsync();
        await host.RequestAsync(disabled);
        await host.UseDbAsync(db => db.Users.Where(u => u.Id == disabled.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Ativo, false)));
        await host.ProcessAsync((await host.ClaimAsync())!);
        Assert.Equal(PasswordResetEmailState.Expired, (await host.WorkAsync(disabled)).State);

        await host.UseQueueAsync(async queue => await queue.RequestAsync("UNKNOWN@EXAMPLE.INVALID", null, null));
        await host.ProcessAsync((await host.ClaimAsync())!);
        Assert.Empty(host.Sender.Messages);
        Assert.Equal(0, await host.ReservationCountAsync());
    }

    [PostgreSqlFact]
    public async Task Daily_and_monthly_quotas_are_atomic_across_workers_and_restart()
    {
        await using var host = await QueueHost.CreateAsync(postgres: true, daily: 2, monthly: 3);
        var users = new List<ApplicationUser>();
        for (var index = 0; index < 5; index++)
        {
            users.Add(await host.CreateUserAsync());
            await host.RequestAsync(users[^1]);
        }

        var jobs = new List<PasswordResetEmailWork>();
        for (var index = 0; index < 5; index++)
        {
            jobs.Add((await host.ClaimAsync())!);
        }

        var reservations = await Task.WhenAll(jobs.Select(job => host.ReserveAsync(job, users.Single(user => user.Id == job.UserId))));
        Assert.Equal(2, reservations.Count(result => result == DispatchReservationResult.Reserved));
        Assert.Equal(3, reservations.Count(result => result == DispatchReservationResult.QuotaExhausted));
        Assert.Equal(2, await host.ReservationCountAsync());

        host.Restart();
        host.Clock.Advance(PasswordResetQueueOptions.DailyWindow.Add(TimeSpan.FromSeconds(1)));
        await host.RecoverAsync();
        var next = await host.CreateUserAsync();
        await host.RequestAsync(next);
        await host.ProcessAsync((await host.ClaimAsync())!);
        Assert.Equal(3, await host.ReservationCountAsync());
        var limited = await host.CreateUserAsync();
        await host.RequestAsync(limited);
        await host.ProcessAsync((await host.ClaimAsync())!);
        Assert.Equal(PasswordResetEmailState.DefinitiveFailure, (await host.WorkAsync(limited)).State);

        host.Clock.Advance(PasswordResetQueueOptions.MonthlyWindow.Add(TimeSpan.FromSeconds(1)));
        var renewed = await host.CreateUserAsync();
        await host.RequestAsync(renewed);
        await host.ProcessAsync((await host.ClaimAsync())!);
        Assert.Equal(PasswordResetEmailState.Accepted, (await host.WorkAsync(renewed)).State);
        Assert.Equal(4, await host.ReservationCountAsync());
    }

    [PostgreSqlFact]
    public async Task Failed_reservation_rolls_back_dispatch_marker_and_quota_together()
    {
        var interceptor = new FailReservationInterceptor();
        await using var host = await QueueHost.CreateAsync(postgres: true, interceptor: interceptor);
        var user = await host.CreateUserAsync();
        await host.RequestAsync(user);
        var job = (await host.ClaimAsync())!;
        interceptor.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.ReserveAsync(job, user));
        var work = await host.WorkAsync(user);
        Assert.False(work.DispatchStarted);
        Assert.Equal(0, work.Attempts);
        Assert.Equal(0, await host.ReservationCountAsync());

        interceptor.Fail = false;
        host.Clock.Advance(PasswordResetQueueOptions.LeaseDuration);
        await host.RecoverAsync();
        await host.ProcessAsync((await host.ClaimAsync())!);
        Assert.Equal(1, await host.ReservationCountAsync());
        Assert.Single(host.Sender.Messages);
    }

    [Fact]
    public async Task Cleanup_removes_only_old_terminal_rows_and_old_reservations()
    {
        await using var host = await QueueHost.CreateAsync();
        var user = await host.CreateUserAsync();
        await host.RequestAsync(user);
        await host.ProcessAsync((await host.ClaimAsync())!);
        host.Clock.Advance(TimeSpan.FromDays(2));
        var recent = await host.CreateUserAsync();
        await host.RequestAsync(recent);
        await host.UseQueueAsync(queue => queue.CleanAsync());
        await host.UseDbAsync(async db =>
        {
            Assert.Single(await db.PasswordResetEmailWork.ToListAsync());
            Assert.Single(await db.PasswordResetEmailReservations.ToListAsync());
        });
        host.Clock.Advance(TimeSpan.FromDays(33));
        await host.RecoverAsync();
        await host.UseQueueAsync(queue => queue.CleanAsync());
        Assert.Equal(0, await host.ReservationCountAsync());
    }

    [PostgreSqlFact]
    public async Task Additive_migration_and_rollback_preserve_identity_calendar_and_data_protection()
    {
        await using var host = await QueueHost.CreateAsync(postgres: true, createSchema: false);
        const string previous = "20260618213419_MakeConteudoCategoryOptional";
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(), UserName = "historical@example.invalid", NormalizedUserName = "HISTORICAL@EXAMPLE.INVALID",
            Email = "historical@example.invalid", NormalizedEmail = "HISTORICAL@EXAMPLE.INVALID", SecurityStamp = "historical-stamp",
            Nome = "Historical account", CriadoEm = host.Clock.GetUtcNow().UtcDateTime
        };
        var planId = Guid.NewGuid();
        await host.UseDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync(previous);
            db.Users.Add(user);
            db.PlanosBiblicosUsuario.Add(new PlanoBiblicoUsuario
            {
                Id = planId, UsuarioId = user.Id, Nome = "Historical plan", DuracaoDias = 365,
                DataInicio = new DateOnly(2026, 1, 1), DataFimPrevista = new DateOnly(2026, 12, 31),
                CriadoEm = host.Clock.GetUtcNow().UtcDateTime
            });
            await db.SaveChangesAsync();
        });

        await using var keys = new DataProtectionDbContext(new DbContextOptionsBuilder<DataProtectionDbContext>()
            .UseNpgsql(host.ConnectionString).Options);
        await keys.Database.MigrateAsync();
        var protectedValue = host.Protector().Protect("historical-protected-value");
        var originalKeys = await keys.DataProtectionKeys.AsNoTracking().OrderBy(key => key.Id).ToListAsync();
        Assert.NotEmpty(originalKeys);
        var originalHistory = await keys.Database.GetAppliedMigrationsAsync();

        await host.UseDbAsync(db => db.Database.MigrateAsync());
        await host.RequestAsync(user);
        await host.ProcessAsync((await host.ClaimAsync())!);
        Assert.Equal(1, await host.ReservationCountAsync());
        await host.UseDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync(previous);
            Assert.Equal("historical-stamp", (await db.Users.AsNoTracking().SingleAsync()).SecurityStamp);
            Assert.Equal(planId, (await db.PlanosBiblicosUsuario.AsNoTracking().SingleAsync()).Id);
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM information_schema.tables WHERE table_name IN ('PasswordResetEmailWork','PasswordResetEmailReservations')").SingleAsync());
            Assert.Contains(previous, await db.Database.GetAppliedMigrationsAsync());
        });
        var restoredKeys = await keys.DataProtectionKeys.AsNoTracking().OrderBy(key => key.Id).ToListAsync();
        Assert.Equal(originalKeys.Select(key => (key.Id, key.FriendlyName, key.Xml)),
            restoredKeys.Select(key => (key.Id, key.FriendlyName, key.Xml)));
        Assert.Equal(originalHistory.Order(), (await keys.Database.GetAppliedMigrationsAsync()).Order());
        host.Restart();
        Assert.Equal("historical-protected-value", host.Protector().Unprotect(protectedValue));
        await host.UseDbAsync(db => db.Database.MigrateAsync());
        Assert.Equal(0, await host.ReservationCountAsync());
    }

    private sealed class FailReservationInterceptor : SaveChangesInterceptor
    {
        public bool Fail { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Fail && eventData.Context!.ChangeTracker.Entries<PasswordResetEmailReservation>().Any(entry => entry.State == EntityState.Added))
            {
                throw new InvalidOperationException("Disposable test reservation failure.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class QueueHost : IAsyncDisposable
    {
        private readonly bool _postgres;
        private readonly int _daily;
        private readonly int _monthly;
        private readonly IInterceptor? _interceptor;
        private readonly bool _useHttp;
        private readonly string _sqlitePath = Path.Combine(Path.GetTempPath(), $"recovery-queue-{Guid.NewGuid():N}.db");
        private ServiceProvider _root;

        private QueueHost(bool postgres, int daily, int monthly, IInterceptor? interceptor, bool useHttp)
        {
            _postgres = postgres;
            _daily = daily;
            _monthly = monthly;
            _interceptor = interceptor;
            _useHttp = useHttp;
            if (postgres)
            {
                if (!int.TryParse(Environment.GetEnvironmentVariable(ContentTransactionFixture.PostgresPortVariable), out var port)
                    || port is < 1 or > 65535)
                {
                    throw new InvalidOperationException("Disposable PostgreSQL port required.");
                }

                ConnectionString = new NpgsqlConnectionStringBuilder
                {
                    Host = "127.0.0.1", Port = port, Database = $"recovery_{Guid.NewGuid():N}",
                    Username = "servico_palavra_tests", Password = "disposable-content-tests", Pooling = false, SslMode = SslMode.Disable
                }.ConnectionString;
            }
            else
            {
                ConnectionString = $"Data Source={_sqlitePath};Pooling=False";
            }

            _root = Build();
        }

        public string ConnectionString { get; }
        public QueueClock Clock { get; } = new();
        public RecordingSender Sender { get; } = new();
        public SimulatedMailjet Http { get; } = new();

        public static async Task<QueueHost> CreateAsync(bool postgres = false, int daily = 150, int monthly = 4500,
            IInterceptor? interceptor = null, bool createSchema = true, bool useHttp = false)
        {
            var host = new QueueHost(postgres, daily, monthly, interceptor, useHttp);
            if (createSchema)
            {
                await host.UseDbAsync(db => db.Database.EnsureCreatedAsync());
                if (postgres)
                {
                    await using var keys = new DataProtectionDbContext(new DbContextOptionsBuilder<DataProtectionDbContext>()
                        .UseNpgsql(host.ConnectionString).Options);
                    await keys.Database.MigrateAsync();
                }
            }

            return host;
        }

        private ServiceProvider Build()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DATABASE_PROVIDER"] = _postgres ? "postgresql" : "sqlite",
                ["ConnectionStrings:DefaultConnection"] = ConnectionString,
                ["Maintenance:Mode"] = "open",
                ["Email:PasswordReset:Enabled"] = "true",
                ["Email:PasswordReset:Queue:HmacKey"] = new string('c', 64),
                ["Email:PasswordReset:Queue:DailyLimit"] = _daily.ToString(),
                ["Email:PasswordReset:Queue:MonthlyLimit"] = _monthly.ToString(),
                ["FRONTEND_BASE_URL"] = "https://recovery.vercel.app",
                ["Email:Mailjet:ApiKey"] = "fake-mailjet-key",
                ["Email:Mailjet:SecretKey"] = "fake-mailjet-secret",
                ["Email:Mailjet:FromAddress"] = "sender@example.invalid",
                ["Email:Mailjet:FromName"] = "Serviço da Palavra"
            }).Build();
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddLogging();
            services.AddInfrastructure(configuration, allowPasswordRecoveryForTests: true);
            services.AddIdentityCore<ApplicationUser>().AddEntityFrameworkStores<AppDbContext>().AddDefaultTokenProviders();
            services.AddSingleton<TimeProvider>(Clock);
            if (_useHttp)
            {
                services.AddHttpClient(nameof(IPasswordResetEmailSender)).ConfigurePrimaryHttpMessageHandler(() => Http);
            }
            else
            {
                services.AddSingleton<IPasswordResetEmailSender>(Sender);
            }
            if (_interceptor is not null)
            {
                services.AddSingleton(_interceptor);
            }
            return services.BuildServiceProvider();
        }

        public void Restart()
        {
            _root.Dispose();
            _root = Build();
        }

        public IDataProtector Protector() =>
            _root.GetRequiredService<IDataProtectionProvider>().CreateProtector("isolated-migration-verification");

        public async Task<ApplicationUser> CreateUserAsync()
        {
            using var scope = _root.CreateScope();
            var address = $"user-{Guid.NewGuid():N}@example.invalid";
            var user = new ApplicationUser { Id = Guid.NewGuid(), Email = address, UserName = address, Nome = "Test user",
                CriadoEm = Clock.GetUtcNow().UtcDateTime };
            Assert.True((await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().CreateAsync(user)).Succeeded);
            return user;
        }

        public async Task UseDbAsync(Func<AppDbContext, Task> operation)
        {
            using var scope = _root.CreateScope();
            await operation(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        }

        public async Task UseQueueAsync(Func<PasswordResetEmailQueue, Task> operation)
        {
            using var scope = _root.CreateScope();
            await operation(scope.ServiceProvider.GetRequiredService<PasswordResetEmailQueue>());
        }

        public Task RequestAsync(ApplicationUser user) => UseQueueAsync(queue =>
            queue.RequestAsync(user.NormalizedEmail!, user.Id, user.SecurityStamp));

        public async Task<PasswordResetEmailWork> WorkAsync(ApplicationUser user)
        {
            using var scope = _root.CreateScope();
            var key = scope.ServiceProvider.GetRequiredService<PasswordResetQueueOptions>().IdentityKey(user.NormalizedEmail!);
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().PasswordResetEmailWork.AsNoTracking().SingleAsync(work => work.IdentityKey == key);
        }

        public async Task<PasswordResetEmailWork?> ClaimAsync()
        {
            using var scope = _root.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<PasswordResetEmailQueue>().ClaimAsync();
        }

        public async Task<DispatchReservationResult> ReserveAsync(PasswordResetEmailWork job, ApplicationUser user)
        {
            using var scope = _root.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<PasswordResetEmailQueue>()
                .ReserveDispatchAsync(job, user.Id, user.SecurityStamp!, user.NormalizedEmail!);
        }

        public Task CompleteAsync(PasswordResetEmailWork job, PasswordResetEmailState state) =>
            UseQueueAsync(queue => queue.CompleteAsync(job, state));

        public Task RecoverAsync() => UseQueueAsync(queue => queue.RecoverAsync());

        public async Task ProcessAsync(PasswordResetEmailWork job)
        {
            using var scope = _root.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Http.CheckReservation = async () => db.Database.CurrentTransaction is null
                && db.Database.GetDbConnection().State == System.Data.ConnectionState.Closed
                && (await WorkAsyncByKey(job.IdentityKey)).DispatchStarted
                && await ReservationCountAsync() > 0;
            try
            {
                await scope.ServiceProvider.GetRequiredService<PasswordResetEmailProcessor>().ProcessAsync(job);
            }
            finally
            {
                Http.CheckReservation = null;
            }
        }

        private async Task<PasswordResetEmailWork> WorkAsyncByKey(string key)
        {
            using var scope = _root.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().PasswordResetEmailWork.AsNoTracking()
                .SingleAsync(work => work.IdentityKey == key);
        }

        public async Task<int> ReservationCountAsync()
        {
            using var scope = _root.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().PasswordResetEmailReservations.CountAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await UseDbAsync(db => db.Database.EnsureDeletedAsync());
            await _root.DisposeAsync();
            if (!_postgres)
            {
                File.Delete(_sqlitePath);
            }
        }
    }

    private sealed class QueueClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan amount) => _now += amount;
    }

    private sealed class RecordingSender : IPasswordResetEmailSender
    {
        public List<Guid> Messages { get; } = [];
        public PasswordResetEmailException? Failure { get; set; }

        public Task<PasswordResetEmailAcceptance> SendPasswordResetAsync(string email, string nome, Guid userId,
            string encodedToken, CancellationToken cancellationToken = default)
        {
            Messages.Add(userId);
            return Failure is { } failure ? Task.FromException<PasswordResetEmailAcceptance>(failure)
                : Task.FromResult(new PasswordResetEmailAcceptance("simulated"));
        }
    }

    private sealed class SimulatedMailjet : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public bool ReservationCommitted { get; private set; }
        public Func<Task<bool>>? CheckReservation { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            ReservationCommitted = await CheckReservation!();
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var address = payload.RootElement.GetProperty("Messages")[0].GetProperty("To")[0].GetProperty("Email").GetString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    Messages = new[] { new { Status = "success", To = new[] { new { Email = address, MessageID = 123456L } } } }
                }))
            };
        }
    }
}
