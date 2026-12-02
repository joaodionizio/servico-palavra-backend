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
    public async Task Progress_and_schedule_use_same_instant_when_civil_midnight_passes(bool complete)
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
            new PlanoBiblicoCalendarService(repository, db), clock, db, new PlanoBiblicoTransaction(repository, db));

        var result = complete
            ? await service.ConcluirDiaAsync(seeded.UserId, seeded.DayIds[0])
            : await service.DesmarcarDiaAsync(seeded.UserId, seeded.DayIds[0]);

        var progress = await db.ProgressosLeitura.AsNoTracking().SingleAsync();
        var position = await db.PosicoesBiblicasUsuario.AsNoTracking().SingleAsync();
        var days = await db.PlanosBiblicosDias.AsNoTracking().OrderBy(x => x.DiaNumero).ToListAsync();
        Assert.Equal(complete, result.Concluido);
        Assert.Equal(complete ? beforeMidnight.UtcDateTime : (DateTime?)null, progress.ConcluidoEm);
        Assert.Equal(beforeMidnight.UtcDateTime, position.AtualizadoEm);
        Assert.Equal(new DateOnly(2026, 10, complete ? 27 : 29), days[0].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 30), days[1].DataPrevista);
        Assert.Equal(beforeMidnight.UtcDateTime, days[1].AtualizadoEm);
        Assert.Equal(1, time.ReadCount);
    }

    [Fact]
    public async Task Dashboard_reuses_one_civil_day_for_detection_repair_and_response()
    {
        await using var db = await CreateDbAsync();
        var seeded = await SeedPlanAsync(db, [new DateOnly(2026, 10, 28)]);
        var beforeMidnight = new DateTimeOffset(2026, 10, 30, 2, 59, 59, TimeSpan.Zero);
        var time = new CalendarTestTimeProvider(beforeMidnight, beforeMidnight.AddSeconds(1));
        var repository = new PlanoBiblicoRepository(db);
        var dashboard = new DashboardService(new DashboardReadRepository(db),
            new PlanoBiblicoCalendarService(repository, db),
            new CalendarClock(time, new ConfigurationBuilder().Build()),
            new PlanoBiblicoTransaction(repository, db));

        var response = await dashboard.GetMeAsync(seeded.UserId);

        Assert.Equal(new DateOnly(2026, 10, 29), response.LeituraHoje?.DataPrevista);
        var day = await db.PlanosBiblicosDias.AsNoTracking().SingleAsync();
        Assert.Equal(beforeMidnight.UtcDateTime, day.AtualizadoEm);
        Assert.Equal(1, time.ReadCount);
    }

    [Fact]
    public async Task RealignForRead_moves_only_pending_days_and_is_idempotent()
    {
        await using var db = await CreateDbAsync();
        var seeded = await SeedPlanAsync(
            db,
            [new DateOnly(2026, 10, 20), new DateOnly(2026, 10, 21), new DateOnly(2026, 10, 22)],
            completedDayNumbers: [1]);
        var clock = new FixedCalendarClock(
            new DateTimeOffset(2026, 10, 29, 15, 0, 0, TimeSpan.Zero),
            new DateOnly(2026, 10, 29));
        var service = new PlanoBiblicoCalendarService(new PlanoBiblicoRepository(db), db);

        var changed = await service.RealignForReadAsync(seeded.UserId, seeded.PlanId, clock.GetCurrent());
        Assert.True(changed);

        db.ChangeTracker.Clear();
        var days = await db.PlanosBiblicosDias
            .AsNoTracking()
            .Where(x => x.PlanoBiblicoUsuarioId == seeded.PlanId)
            .OrderBy(x => x.DiaNumero)
            .ToListAsync();
        var plan = await db.PlanosBiblicosUsuario.AsNoTracking().SingleAsync(x => x.Id == seeded.PlanId);

        Assert.Equal(new DateOnly(2026, 10, 20), days[0].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 29), days[1].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 30), days[2].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 30), plan.DataFimPrevista);
        Assert.Equal(days.Count, days.Where(x => x.DataPrevista.HasValue).Select(x => x.DataPrevista).Distinct().Count());

        var changedAgain = await service.RealignForReadAsync(seeded.UserId, seeded.PlanId, clock.GetCurrent());
        Assert.False(changedAgain);
    }

    [Fact]
    public async Task Completing_day_records_utc_timestamp_and_moves_pending_from_local_tomorrow()
    {
        await using var db = await CreateDbAsync();
        var seeded = await SeedPlanAsync(
            db,
            [new DateOnly(2026, 10, 29), new DateOnly(2026, 10, 29), new DateOnly(2026, 10, 30)]);
        var utcNow = new DateTimeOffset(2026, 10, 29, 23, 30, 0, TimeSpan.Zero);
        var clock = new FixedCalendarClock(utcNow, new DateOnly(2026, 10, 29));
        var repository = new PlanoBiblicoRepository(db);
        var calendar = new PlanoBiblicoCalendarService(repository, db);
        var service = new PlanoBiblicoService(
            repository,
            new BiblePlanGeneratorService(repository),
            calendar,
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
        Assert.Equal(new DateOnly(2026, 10, 30), days[1].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 31), days[2].DataPrevista);
    }

    [Fact]
    public async Task Reopening_day_reenters_pending_sequence_from_local_today_without_touching_other_history()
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
        var calendar = new PlanoBiblicoCalendarService(repository, db);
        var service = new PlanoBiblicoService(
            repository,
            new BiblePlanGeneratorService(repository),
            calendar,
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

    [Fact]
    public async Task Realignment_skips_dates_occupied_by_completed_history()
    {
        await using var db = await CreateDbAsync();
        var seeded = await SeedPlanAsync(
            db,
            [new DateOnly(2026, 10, 30), new DateOnly(2026, 10, 20), new DateOnly(2026, 10, 21)],
            completedDayNumbers: [1]);
        var clock = new FixedCalendarClock(
            new DateTimeOffset(2026, 10, 29, 15, 0, 0, TimeSpan.Zero),
            new DateOnly(2026, 10, 29));
        var service = new PlanoBiblicoCalendarService(new PlanoBiblicoRepository(db), db);

        await service.RealignForReadAsync(seeded.UserId, seeded.PlanId, clock.GetCurrent());

        db.ChangeTracker.Clear();
        var days = await db.PlanosBiblicosDias
            .AsNoTracking()
            .Where(x => x.PlanoBiblicoUsuarioId == seeded.PlanId)
            .OrderBy(x => x.DiaNumero)
            .ToListAsync();

        Assert.Equal(new DateOnly(2026, 10, 30), days[0].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 29), days[1].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 31), days[2].DataPrevista);
        Assert.Equal(3, days.Select(x => x.DataPrevista).Distinct().Count());
    }

    [Fact]
    public async Task Fully_completed_plan_keeps_history_and_reconciles_end_date()
    {
        await using var db = await CreateDbAsync();
        var seeded = await SeedPlanAsync(
            db,
            [new DateOnly(2026, 10, 20), new DateOnly(2026, 10, 21)],
            completedDayNumbers: [1, 2],
            dataFimOverride: new DateOnly(2026, 12, 31));
        var clock = new FixedCalendarClock(
            new DateTimeOffset(2026, 10, 29, 12, 0, 0, TimeSpan.Zero),
            new DateOnly(2026, 10, 29));
        var service = new PlanoBiblicoCalendarService(new PlanoBiblicoRepository(db), db);

        var changed = await service.RealignForReadAsync(seeded.UserId, seeded.PlanId, clock.GetCurrent());
        Assert.True(changed);

        db.ChangeTracker.Clear();
        var plan = await db.PlanosBiblicosUsuario.AsNoTracking().SingleAsync(x => x.Id == seeded.PlanId);
        var days = await db.PlanosBiblicosDias
            .AsNoTracking()
            .Where(x => x.PlanoBiblicoUsuarioId == seeded.PlanId)
            .OrderBy(x => x.DiaNumero)
            .ToListAsync();

        Assert.Equal(new DateOnly(2026, 10, 21), plan.DataFimPrevista);
        Assert.Equal(new DateOnly(2026, 10, 20), days[0].DataPrevista);
        Assert.Equal(new DateOnly(2026, 10, 21), days[1].DataPrevista);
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
        IReadOnlyCollection<int>? completedDayNumbers = null,
        DateOnly? dataFimOverride = null)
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
            DataFimPrevista = dataFimOverride ?? dates.Max(),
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
