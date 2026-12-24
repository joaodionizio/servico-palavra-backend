using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.PlanosBiblicos;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;
using ServicoPalavra.Infrastructure.Persistence;

namespace ServicoPalavra.IntegrationTests;

public sealed class AdaptiveCalendarEdgeCaseTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"servico-palavra-calendar-edge-{Guid.NewGuid():N}.db");

    private static readonly DateOnly Today = new(2026, 12, 31);
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 2, 59, 59, TimeSpan.Zero);

    [Fact]
    public async Task Calendar_snapshot_preserves_order_dates_and_progress_without_tracking()
    {
        await using var db = await CreateDbAsync();
        var seeded = await SeedAsync(db, Today, [null, Today.AddDays(-2), Today], completedDayNumbers: [2]);
        var repository = new PlanoBiblicoRepository(db);

        Assert.Null(await repository.GetCalendarSnapshotAsync(seeded.PlanId, Guid.NewGuid(), default));
        var snapshot = await repository.GetCalendarSnapshotAsync(seeded.PlanId, seeded.UserId, default);
        var original = await repository.GetCalendarAsync(seeded.PlanId, seeded.UserId, forUpdate: false, default);

        Assert.NotNull(snapshot);
        Assert.NotNull(original);
        Assert.Equal(original.Plano.Id, snapshot.Plano.Id);
        Assert.Equal(original.Plano.DataInicio, snapshot.Plano.DataInicio);
        Assert.Equal(original.Plano.DataFimPrevista, snapshot.Plano.DataFimPrevista);
        Assert.Equal(original.Dias.Count, snapshot.Dias.Count);
        for (var i = 0; i < original.Dias.Count; i++)
        {
            var expected = original.Dias[i];
            var actual = snapshot.Dias[i];
            Assert.Equal(expected.Dia.Id, actual.Id);
            Assert.Equal(expected.Dia.DiaNumero, actual.DiaNumero);
            Assert.Equal(expected.Dia.DataPrevista, actual.DataPrevista);
            Assert.Equal(expected.Concluido, actual.Concluido);
            Assert.Equal(expected.Progresso?.Id, actual.Progresso?.Id);
            Assert.Equal(expected.Progresso?.ConcluidoEm, actual.Progresso?.ConcluidoEm);
            Assert.Equal(expected.Progresso?.CriadoEm, actual.Progresso?.CriadoEm);
            Assert.Equal(expected.Progresso?.AtualizadoEm, actual.Progresso?.AtualizadoEm);
        }
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Voluntary_adjustment_reports_integrity_issues_and_skips_completed_dates_across_year_boundary()
    {
        await using var db = await CreateDbAsync();
        var dates = new DateOnly?[] { null, Today.AddDays(1), Today, Today.AddDays(1), Today.AddDays(6) };
        var seeded = await SeedAsync(db, Today, dates, completedDayNumbers: [2, 5], end: Today.AddDays(20));
        var calendar = CreateCalendar(db);

        var simulation = await calendar.SimularAsync(seeded.UserId, seeded.PlanId);
        Assert.True(simulation.TemAlteracoes);
        Assert.Equal(0, simulation.Situacao.DiasEmAtraso);
        Assert.Equal(3, simulation.Situacao.LeiturasPendentes);
        Assert.Equal(new CalendarioDiagnosticoResponse(1, 0, 1, true), simulation.Situacao.Diagnostico);
        Assert.Equal(Today.AddDays(6), simulation.DataFimEstimada);
        Assert.Equal(dates, await ReadDatesAsync(db, seeded.PlanId));
        Assert.Empty(db.ChangeTracker.Entries());

        var confirmation = await calendar.ConfirmarAsync(seeded.UserId, seeded.PlanId, simulation.TokenSimulacao!);

        Assert.Equal(3, confirmation.DiasReajustados);
        Assert.Equal(simulation.DataFimEstimada, confirmation.DataFimPrevista);
        Assert.Equal(new DateOnly?[] { Today, Today.AddDays(1), Today.AddDays(2), Today.AddDays(3), Today.AddDays(6) },
            await ReadDatesAsync(db, seeded.PlanId));
        var persisted = await db.PlanosBiblicosUsuario.AsNoTracking().SingleAsync();
        Assert.Equal(Today, persisted.DataInicio);
        Assert.Equal(simulation.DataFimEstimada, persisted.DataFimPrevista);
    }

    [Fact]
    public async Task Future_duplicate_pending_dates_are_reported_separately_from_overdue_readings()
    {
        await using var db = await CreateDbAsync();
        var dates = new DateOnly?[] { Today.AddDays(2), Today.AddDays(2) };
        var seeded = await SeedAsync(db, Today, dates);
        var calendar = CreateCalendar(db);

        var simulation = await calendar.SimularAsync(seeded.UserId, seeded.PlanId);

        Assert.Equal(0, simulation.Situacao.DiasEmAtraso);
        Assert.Equal(1, simulation.Situacao.Diagnostico.DatasPendentesDuplicadas);
        Assert.True(simulation.TemAlteracoes);
        Assert.Equal(Today.AddDays(1), simulation.DataFimEstimada);
        Assert.Equal(dates, await ReadDatesAsync(db, seeded.PlanId));
    }

    [Fact]
    public async Task Overdue_count_agrees_across_reads_even_with_duplicate_null_and_colliding_dates()
    {
        await using var db = await CreateDbAsync();
        var yesterday = Today.AddDays(-1);
        DateOnly?[] dates = [yesterday, yesterday, null, yesterday, Today];
        var seeded = await SeedAsync(db, Today, dates, completedDayNumbers: [4], end: Today.AddDays(4));
        var calendar = CreateCalendar(db);
        var repository = new PlanoBiblicoRepository(db);

        var active = await repository.GetAtivoComAtrasosAsync(seeded.UserId, Today, default);
        var dashboard = await new DashboardReadRepository(db).GetMeAsync(seeded.UserId, Today);
        var status = await calendar.GetSituacaoAsync(seeded.UserId, seeded.PlanId);

        Assert.Equal(2, status.DiasEmAtraso);
        Assert.Equal(status.DiasEmAtraso, active!.Value.DiasEmAtraso);
        Assert.Equal(new CalendarioAtrasosResumoResponse(Today, 2), dashboard.PlanoBiblicoAtivo!.CalendarioAtrasos);
        Assert.Equal(1, dashboard.LeituraHoje!.DiaNumero);
        Assert.Equal(new CalendarioDiagnosticoResponse(1, 1, 1, true), status.Diagnostico);
        Assert.Equal(dates, await ReadDatesAsync(db, seeded.PlanId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Calendar_without_changes_or_pending_days_has_no_confirmation_token(bool completed)
    {
        await using var db = await CreateDbAsync();
        var dates = new DateOnly?[] { Today, Today.AddDays(1) };
        var end = completed ? Today.AddDays(4) : Today.AddDays(1);
        var seeded = await SeedAsync(db, Today, dates, completed ? [1, 2] : [], end);
        var calendar = CreateCalendar(db);

        var simulation = await calendar.SimularAsync(seeded.UserId, seeded.PlanId);

        Assert.Equal(0, simulation.Situacao.DiasEmAtraso);
        Assert.Equal(completed ? 0 : 2, simulation.Situacao.LeiturasPendentes);
        Assert.Equal(completed, simulation.Situacao.Diagnostico.PrevisaoFimDivergente);
        Assert.False(simulation.Situacao.PodeSimular);
        Assert.False(simulation.TemAlteracoes);
        Assert.Null(simulation.TokenSimulacao);
        Assert.Equal(end, simulation.DataFimEstimada);
        Assert.Equal(dates, await ReadDatesAsync(db, seeded.PlanId));
        Assert.Equal(end, await db.PlanosBiblicosUsuario.Select(x => x.DataFimPrevista).SingleAsync());
    }

    [Fact]
    public async Task Confirmation_can_reconcile_only_the_forecast_when_dates_are_already_aligned()
    {
        await using var db = await CreateDbAsync();
        var dates = new DateOnly?[] { Today, Today.AddDays(1) };
        var seeded = await SeedAsync(db, Today, dates, end: Today.AddDays(20));
        var calendar = CreateCalendar(db);

        var simulation = await calendar.SimularAsync(seeded.UserId, seeded.PlanId);
        Assert.True(simulation.TemAlteracoes);
        Assert.Equal(0, simulation.Situacao.DiasEmAtraso);
        Assert.True(simulation.Situacao.Diagnostico.PrevisaoFimDivergente);

        var result = await calendar.ConfirmarAsync(seeded.UserId, seeded.PlanId, simulation.TokenSimulacao!);
        Assert.Equal(new CalendarioReajusteResponse(seeded.PlanId, Today.AddDays(1), 0), result);
        Assert.Equal(dates, await ReadDatesAsync(db, seeded.PlanId));
        Assert.Equal(Today.AddDays(1), await db.PlanosBiblicosUsuario.Select(x => x.DataFimPrevista).SingleAsync());
    }

    private static PlanoBiblicoCalendarService CreateCalendar(AppDbContext db)
    {
        var repository = new PlanoBiblicoRepository(db);
        return new PlanoBiblicoCalendarService(repository, db, new FixedClock(),
            new PlanoBiblicoTransaction(repository, db), new TestProtector());
    }

    private static Task<DateOnly?[]> ReadDatesAsync(AppDbContext db, Guid planId) =>
        db.PlanosBiblicosDias.AsNoTracking().Where(x => x.PlanoBiblicoUsuarioId == planId)
            .OrderBy(x => x.DiaNumero).Select(x => x.DataPrevista).ToArrayAsync();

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

    private static async Task<SeededPlan> SeedAsync(
        AppDbContext db,
        DateOnly today,
        IReadOnlyList<DateOnly?> dates,
        IReadOnlyCollection<int>? completedDayNumbers = null,
        DateOnly? end = null)
    {
        var userId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var now = new DateTime(2026, 10, 29, 12, 0, 0, DateTimeKind.Utc);
        var email = $"calendar-edge-{userId:N}@tests.local";

        db.Users.Add(new ApplicationUser
        {
            Id = userId,
            Nome = "Calendar Edge",
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            SecurityStamp = Guid.NewGuid().ToString("N"),
            ConcurrencyStamp = Guid.NewGuid().ToString("N"),
            Ativo = true,
            CriadoEm = now
        });
        db.PlanosBiblicosUsuario.Add(new PlanoBiblicoUsuario
        {
            Id = planId,
            UsuarioId = userId,
            Nome = "Plano edge",
            DuracaoDias = dates.Count,
            DuracaoMeses = 1,
            DataInicio = today,
            DataFimPrevista = end ?? dates.Max() ?? today,
            Ativo = true,
            Status = StatusPlanoBiblico.Ativo,
            ModoCriacao = ModoCriacaoPlanoBiblico.NovoDoInicio,
            OrdemInicio = 1,
            OrdemFim = dates.Count,
            CriadoEm = now
        });

        var ids = new List<Guid>(dates.Count);
        for (var index = 0; index < dates.Count; index++)
        {
            var id = Guid.NewGuid();
            ids.Add(id);
            db.PlanosBiblicosDias.Add(new PlanoBiblicoDia
            {
                Id = id,
                PlanoBiblicoUsuarioId = planId,
                DiaNumero = index + 1,
                MesNumero = 1,
                DataPrevista = dates[index],
                LeiturasTexto = $"Leitura {index + 1}",
                CriadoEm = now
            });
        }

        foreach (var dayNumber in completedDayNumbers ?? [])
        {
            db.ProgressosLeitura.Add(new ProgressoLeitura
            {
                Id = Guid.NewGuid(),
                UsuarioId = userId,
                PlanoBiblicoDiaId = ids[dayNumber - 1],
                Concluido = true,
                ConcluidoEm = now,
                CriadoEm = now
            });
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return new SeededPlan(userId, planId);
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private sealed record SeededPlan(Guid UserId, Guid PlanId);

    private sealed class FixedClock : ICalendarClock
    {
        public CalendarInstant GetCurrent() => new(Now, Today);
    }

    private sealed class TestProtector : ICalendarSimulationProtector
    {
        private readonly IDataProtector _protector = new EphemeralDataProtectionProvider().CreateProtector("calendar-tests");

        public string Protect(string payload) => _protector.Protect(payload);
        public string Unprotect(string token) => _protector.Unprotect(token);
    }
}
