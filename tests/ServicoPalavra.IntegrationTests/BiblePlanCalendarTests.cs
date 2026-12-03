using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.Dashboard;
using ServicoPalavra.Application.PlanosBiblicos;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;
using ServicoPalavra.Infrastructure.Persistence;
using ServicoPalavra.Infrastructure.Time;

namespace ServicoPalavra.IntegrationTests;

public sealed class BiblePlanCalendarTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"servico-palavra-calendar-{Guid.NewGuid():N}.db");

    [Fact]
    public void CalendarClock_uses_local_calendar_date_before_sao_paulo_midnight()
    {
        var utcNow = new DateTimeOffset(2026, 10, 30, 0, 30, 0, TimeSpan.Zero);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Calendar:TimeZone"] = "America/Sao_Paulo"
            })
            .Build();
        var clock = new CalendarClock(new CalendarTestTimeProvider(utcNow), configuration);

        var instant = clock.GetCurrent();

        Assert.Equal(utcNow, instant.UtcNow);
        Assert.Equal(new DateOnly(2026, 10, 29), instant.Today);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Progress_uses_one_instant_and_preserves_schedule_across_civil_midnight(bool complete)
    {
        await using var db = await CreateDbAsync();
        var seeded = await SeedPlanAsync(
            db, [new DateOnly(2026, 10, 27), new DateOnly(2026, 10, 28)],
            completedDayNumbers: complete ? [] : [1]);
        var beforeMidnight = new DateTimeOffset(2026, 10, 30, 2, 59, 59, TimeSpan.Zero);
        var time = new CalendarTestTimeProvider(beforeMidnight, beforeMidnight.AddSeconds(1));
        var clock = new CalendarClock(time, new ConfigurationBuilder().Build());
        var repository = new PlanoBiblicoRepository(db);
        var service = new PlanoBiblicoService(repository, new BiblePlanGeneratorService(repository),
            clock, db, new PlanoBiblicoTransaction(repository, db));

        var result = complete
            ? await service.ConcluirDiaAsync(seeded.UserId, seeded.DayIds[0])
            : await service.DesmarcarDiaAsync(seeded.UserId, seeded.DayIds[0]);

        var progress = await db.ProgressosLeitura.AsNoTracking().SingleAsync();
        var position = await db.PosicoesBiblicasUsuario.AsNoTracking().SingleAsync();
        var days = await db.PlanosBiblicosDias.AsNoTracking().OrderBy(x => x.DiaNumero).ToListAsync();
        Assert.Equal(complete, result.Concluido);
        Assert.Equal(complete ? beforeMidnight.UtcDateTime : (DateTime?)null, progress.ConcluidoEm);
        Assert.Equal(beforeMidnight.UtcDateTime, position.AtualizadoEm);
        Assert.Equal(new DateOnly(2026, 10, 27), days[0].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 28), days[1].DataPrevista);
        Assert.All(days, day => Assert.Null(day.AtualizadoEm));
        Assert.Equal(1, time.ReadCount);
    }

    [Fact]
    public async Task Dashboard_reads_the_civil_clock_once_and_leaves_overdue_reading_unchanged()
    {
        await using var db = await CreateDbAsync();
        var seeded = await SeedPlanAsync(db, [new DateOnly(2026, 10, 28)]);
        var beforeMidnight = new DateTimeOffset(2026, 10, 30, 2, 59, 59, TimeSpan.Zero);
        var time = new CalendarTestTimeProvider(beforeMidnight, beforeMidnight.AddSeconds(1));
        var dashboard = new DashboardService(new DashboardReadRepository(db),
            new CalendarClock(time, new ConfigurationBuilder().Build()));

        var response = await dashboard.GetMeAsync(seeded.UserId);

        Assert.Equal(new DateOnly(2026, 10, 28), response.LeituraHoje?.DataPrevista);
        var day = await db.PlanosBiblicosDias.AsNoTracking().SingleAsync();
        Assert.Null(day.AtualizadoEm);
        Assert.Equal(1, time.ReadCount);
    }

    [Fact]
    public async Task Completing_day_records_utc_timestamp_and_leaves_duplicates_for_calendar_diagnosis()
    {
        await using var db = await CreateDbAsync();
        var seeded = await SeedPlanAsync(
            db,
            [new DateOnly(2026, 10, 29), new DateOnly(2026, 10, 29), new DateOnly(2026, 10, 30)]);
        var utcNow = new DateTimeOffset(2026, 10, 29, 23, 30, 0, TimeSpan.Zero);
        var clock = new FixedCalendarClock(utcNow, new DateOnly(2026, 10, 29));
        var repository = new PlanoBiblicoRepository(db);
        var service = new PlanoBiblicoService(
            repository,
            new BiblePlanGeneratorService(repository),
            clock,
            db,
            new PlanoBiblicoTransaction(repository, db));

        await service.ConcluirDiaAsync(seeded.UserId, seeded.DayIds[0]);

        db.ChangeTracker.Clear();
        var progress = await db.ProgressosLeitura.AsNoTracking().SingleAsync(x => x.PlanoBiblicoDiaId == seeded.DayIds[0]);
        var days = await db.PlanosBiblicosDias
            .AsNoTracking()
            .Where(x => x.PlanoBiblicoUsuarioId == seeded.PlanId)
            .OrderBy(x => x.DiaNumero)
            .ToListAsync();

        Assert.True(progress.Concluido);
        Assert.Equal(utcNow.UtcDateTime, progress.ConcluidoEm);
        Assert.Equal(new DateOnly(2026, 10, 29), days[0].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 29), days[1].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 30), days[2].DataPrevista);
    }

    [Fact]
    public async Task Reopening_day_leaves_all_dates_and_other_history_unchanged()
    {
        await using var db = await CreateDbAsync();
        var seeded = await SeedPlanAsync(
            db,
            [new DateOnly(2026, 10, 20), new DateOnly(2026, 10, 29), new DateOnly(2026, 10, 30)],
            completedDayNumbers: [1, 2]);
        var clock = new FixedCalendarClock(
            new DateTimeOffset(2026, 10, 29, 18, 0, 0, TimeSpan.Zero),
            new DateOnly(2026, 10, 29));
        var repository = new PlanoBiblicoRepository(db);
        var service = new PlanoBiblicoService(
            repository,
            new BiblePlanGeneratorService(repository),
            clock,
            db,
            new PlanoBiblicoTransaction(repository, db));

        await service.DesmarcarDiaAsync(seeded.UserId, seeded.DayIds[1]);

        db.ChangeTracker.Clear();
        var days = await db.PlanosBiblicosDias
            .AsNoTracking()
            .Where(x => x.PlanoBiblicoUsuarioId == seeded.PlanId)
            .OrderBy(x => x.DiaNumero)
            .ToListAsync();
        var reopened = await db.ProgressosLeitura.AsNoTracking().SingleAsync(x => x.PlanoBiblicoDiaId == seeded.DayIds[1]);

        Assert.Equal(new DateOnly(2026, 10, 20), days[0].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 29), days[1].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 30), days[2].DataPrevista);
        Assert.False(reopened.Concluido);
        Assert.Null(reopened.ConcluidoEm);
    }

    public void Dispose()
    {
        TryDelete(_databasePath);
        TryDelete(_databasePath + "-shm");
        TryDelete(_databasePath + "-wal");
    }

    private async Task<AppDbContext> CreateDbAsync()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_databasePath}")
            .Options;
        var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static async Task<SeededPlan> SeedPlanAsync(
        AppDbContext db,
        IReadOnlyList<DateOnly> dates,
        IReadOnlyCollection<int>? completedDayNumbers = null)
    {
        var userId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var now = new DateTime(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);
        var email = $"calendar-{userId:N}@tests.local";
        var user = new ApplicationUser
        {
            Id = userId,
            Nome = "Calendar Test",
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            SecurityStamp = Guid.NewGuid().ToString("N"),
            ConcurrencyStamp = Guid.NewGuid().ToString("N"),
            Ativo = true,
            CriadoEm = now
        };
        var plan = new PlanoBiblicoUsuario
        {
            Id = planId,
            UsuarioId = userId,
            Nome = "Plano adaptativo",
            DuracaoDias = dates.Count,
            DuracaoMeses = 1,
            DuracaoAnos = 0,
            DataInicio = dates[0],
            DataFimPrevista = dates.Max(),
            Ativo = true,
            Status = StatusPlanoBiblico.Ativo,
            ModoCriacao = ModoCriacaoPlanoBiblico.NovoDoInicio,
            OrdemInicio = 1,
            OrdemFim = dates.Count,
            CriadoEm = now
        };
        var dayIds = new List<Guid>(dates.Count);
        var days = dates.Select((date, index) =>
        {
            var id = Guid.NewGuid();
            dayIds.Add(id);
            return new PlanoBiblicoDia
            {
                Id = id,
                PlanoBiblicoUsuarioId = planId,
                DiaNumero = index + 1,
                MesNumero = 1,
                DataPrevista = date,
                LeiturasTexto = $"Leitura {index + 1}",
                CriadoEm = now
            };
        }).ToList();

        db.Users.Add(user);
        db.PlanosBiblicosUsuario.Add(plan);
        db.PlanosBiblicosDias.AddRange(days);

        foreach (var dayNumber in completedDayNumbers ?? [])
        {
            db.ProgressosLeitura.Add(new ProgressoLeitura
            {
                Id = Guid.NewGuid(),
                UsuarioId = userId,
                PlanoBiblicoDiaId = dayIds[dayNumber - 1],
                Concluido = true,
                ConcluidoEm = now,
                CriadoEm = now
            });
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return new SeededPlan(userId, planId, dayIds);
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private sealed record SeededPlan(Guid UserId, Guid PlanId, IReadOnlyList<Guid> DayIds);

    private sealed class FixedCalendarClock(DateTimeOffset utcNow, DateOnly today) : ICalendarClock
    {
        public CalendarInstant GetCurrent() => new(utcNow, today);
    }

}

internal sealed class CalendarTestTimeProvider(DateTimeOffset first, DateTimeOffset? later = null) : TimeProvider
{
    public int ReadCount { get; private set; }

    public override DateTimeOffset GetUtcNow()
    {
        ReadCount++;
        return ReadCount == 1 ? first : later ?? first;
    }
}
