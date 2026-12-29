using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ServicoPalavra.Application.Common;
using ServicoPalavra.Application.PlanosBiblicos;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;
using ServicoPalavra.Infrastructure.Persistence;
using ServicoPalavra.Infrastructure.Persistence.Import;
using ServicoPalavra.Infrastructure.Time;

namespace ServicoPalavra.IntegrationTests;

public sealed class BiblePlanGenerationTests : IDisposable
{
    private static readonly DateTime CreatedAt = new(2026, 10, 29, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"servico-palavra-plan-generation-{Guid.NewGuid():N}.db");

    [Theory]
    [InlineData(null, 0, 30, 0, 29)]
    [InlineData(null, 2, 59, 59, 29)]
    [InlineData(null, 3, 0, 0, 30)]
    [InlineData("America/Manaus", 3, 0, 0, 29)]
    public async Task Creating_without_date_uses_configured_civil_day(
        string? timeZone, int hour, int minute, int second, int civilDay)
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var userId = await SeedUserAsync(db);
        var utcNow = new DateTimeOffset(2026, 10, 30, hour, minute, second, TimeSpan.Zero);
        var time = new CalendarTestTimeProvider(utcNow);
        var service = CreateService(db, time, timeZone);

        var plan = await service.CriarAsync(userId, new("Plano local", 0, 1));

        var expected = new DateOnly(2026, 10, civilDay);
        Assert.Equal(expected, plan.DataInicio);
        Assert.Equal(expected.AddDays(29), plan.DataFimPrevista);
        var firstDay = await db.PlanosBiblicosDias.AsNoTracking().SingleAsync(x => x.DiaNumero == 1);
        Assert.Equal(expected, firstDay.DataPrevista);
        Assert.Equal(utcNow.UtcDateTime, firstDay.CriadoEm);
        Assert.Equal(1, time.ReadCount);
    }

    [Fact]
    public async Task Creating_with_explicit_date_preserves_requested_civil_day()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var userId = await SeedUserAsync(db);
        var service = CreateService(db, new CalendarTestTimeProvider(
            new DateTimeOffset(2026, 10, 30, 0, 30, 0, TimeSpan.Zero)));
        var explicitDate = new DateOnly(2026, 11, 15);

        var plan = await service.CriarAsync(userId, new("Plano agendado", 0, 1, explicitDate));

        Assert.Equal(explicitDate, plan.DataInicio);
        Assert.Equal(explicitDate.AddDays(29), plan.DataFimPrevista);
        var firstDay = await db.PlanosBiblicosDias.AsNoTracking().SingleAsync(x => x.DiaNumero == 1);
        Assert.Equal(explicitDate, firstDay.DataPrevista);
    }

    [Theory]
    [InlineData(ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei)]
    [InlineData(ModoAlteracaoPlanoBiblico.RecomecarDoInicio)]
    public async Task Successor_uses_same_instant_for_start_and_replacement(ModoAlteracaoPlanoBiblico modo)
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var userId = await SeedUserAsync(db);
        var original = await CreateService(db, new CalendarTestTimeProvider(new DateTimeOffset(CreatedAt)))
            .CriarAsync(userId, new("Plano original", 0, 1));
        var beforeMidnight = new DateTimeOffset(2026, 10, 30, 2, 59, 59, TimeSpan.Zero);
        var time = new CalendarTestTimeProvider(beforeMidnight, beforeMidnight.AddSeconds(1));

        var successor = await CreateService(db, time).AlterarAsync(userId, new(0, 1, modo));

        var expectedStart = new DateOnly(2026, 10, 29);
        Assert.Equal(expectedStart, successor.DataInicio);
        var previousPlan = await db.PlanosBiblicosUsuario.AsNoTracking().SingleAsync(x => x.Id == original.Id);
        var newPlan = await db.PlanosBiblicosUsuario.AsNoTracking().SingleAsync(x => x.Id == successor.Id);
        var firstDay = await db.PlanosBiblicosDias.AsNoTracking()
            .SingleAsync(x => x.PlanoBiblicoUsuarioId == successor.Id && x.DiaNumero == 1);
        Assert.Equal(StatusPlanoBiblico.Substituido, previousPlan.Status);
        Assert.Equal(original.Id, newPlan.PlanoOrigemId);
        Assert.Equal(beforeMidnight.UtcDateTime, previousPlan.AtualizadoEm);
        Assert.Equal(beforeMidnight.UtcDateTime, newPlan.CriadoEm);
        Assert.Equal(expectedStart, firstDay.DataPrevista);
        Assert.Equal(1, time.ReadCount);
    }

    [Fact]
    public async Task Continuation_starts_at_first_gap_and_preserves_order_and_history_across_duration_change()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var userId = await SeedUserAsync(db);
        var service = CreateService(db, new CalendarTestTimeProvider(new DateTimeOffset(CreatedAt)));
        var original = await service.CriarAsync(userId, new("Plano original", 0, 1));
        var days = await ReadDaysAsync(db, original.Id);
        await service.ConcluirDiaAsync(userId, days[2].Id);
        await service.ConcluirDiaAsync(userId, days[0].Id);
        var originalCompletions = await db.ProgressosLeitura.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.PlanoBiblicoDiaId, x.Concluido, x.ConcluidoEm }).ToListAsync();

        var next = await service.AlterarAsync(userId, new(0, 2, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei, original.Id));
        var expected = Occurrences(days.Where((_, index) => index is not (0 or 2)));
        var nextDays = await ReadDaysAsync(db, next.Id);

        Assert.Equal(60, next.DuracaoDias);
        Assert.Equal(days[1].Capitulos.Min(x => x.Ordem), next.OrdemInicio);
        Assert.True(next.OrdemInicio < days[2].Capitulos.Max(x => x.Ordem));
        Assert.Equal(expected, Occurrences(nextDays));
        Assert.Equal(2, nextDays[0].SalmoNumero);
        Assert.DoesNotContain(nextDays, day => day.SalmoNumero is 1 or 3);
        Assert.Equal(originalCompletions, await db.ProgressosLeitura.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.PlanoBiblicoDiaId, x.Concluido, x.ConcluidoEm }).ToListAsync());
        Assert.Equal(StatusPlanoBiblico.Substituido, (await db.PlanosBiblicosUsuario.FindAsync(original.Id))!.Status);
    }

    [Fact]
    public async Task Chained_continuations_reopen_unmarked_gap_and_restart_begins_a_new_cycle()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var userId = await SeedUserAsync(db);
        var service = CreateService(db, new CalendarTestTimeProvider(new DateTimeOffset(CreatedAt)));
        var original = await service.CriarAsync(userId, new("Plano encadeado", 0, 1));
        var originalDays = await ReadDaysAsync(db, original.Id);
        await service.ConcluirDiaAsync(userId, originalDays[0].Id);
        var firstSuccessor = await service.AlterarAsync(userId, new(0, 2, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei));
        var firstDays = await ReadDaysAsync(db, firstSuccessor.Id);
        await service.ConcluirDiaAsync(userId, firstDays[0].Id);
        await service.ConcluirDiaAsync(userId, firstDays[1].Id);
        await service.DesmarcarDiaAsync(userId, firstDays[0].Id);

        var secondSuccessor = await service.AlterarAsync(userId, new(0, 3, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei));
        var secondDays = await ReadDaysAsync(db, secondSuccessor.Id);
        var excluded = Occurrences([originalDays[0], firstDays[1]]).ToHashSet();
        Assert.Equal(firstDays[0].Capitulos.Min(chapter => chapter.Ordem), secondSuccessor.OrdemInicio);
        Assert.Equal(Occurrences(originalDays).Where(x => !excluded.Contains(x)), Occurrences(secondDays));

        var restart = await service.AlterarAsync(userId, new(0, 1, ModoAlteracaoPlanoBiblico.RecomecarDoInicio));
        var afterRestart = await service.AlterarAsync(userId, new(0, 1, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei));
        Assert.Equal(1, restart.OrdemInicio);
        Assert.Equal(1, afterRestart.OrdemInicio);
        Assert.Equal(Occurrences(originalDays), Occurrences(await ReadDaysAsync(db, afterRestart.Id)));
        Assert.Equal(1, (await ReadDaysAsync(db, afterRestart.Id))[0].SalmoNumero);
    }

    [Fact]
    public async Task Generation_matches_pastoral_occurrences_without_collapsing_intentional_chapter_repetitions()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var generator = CreateGenerator(db);
        var start = DateOnly.FromDateTime(CreatedAt);
        var original = await generator.GenerateAsync(Guid.NewGuid(), "Original", 0, 1, start,
            ModoCriacaoPlanoBiblico.NovoDoInicio, PlanoBiblicoConclusoes.Empty, null, CreatedAt);
        var originalChapters = Occurrences(original.Dias);
        var completed = new HashSet<OcorrenciaPastoral> { originalChapters[0], new(2, Guid.NewGuid()) };

        var next = await generator.GenerateAsync(Guid.NewGuid(), "Continuar", 0, 1, start,
            ModoCriacaoPlanoBiblico.Continuacao, PlanoBiblicoConclusoes.Empty with { Capitulos = completed }, original.Id, CreatedAt);

        Assert.Equal(2, next.OrdemInicio);
        Assert.Equal(originalChapters.Skip(1), Occurrences(next.Dias));
        Assert.Contains(Occurrences(next.Dias), chapter => chapter.BaseBiblicaId == originalChapters[0].BaseBiblicaId);
    }

    [Fact]
    public async Task Unmarking_a_repeated_occurrence_in_a_legacy_successor_wins_over_its_ancestor()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var userId = await SeedUserAsync(db);
        var service = CreateService(db, new CalendarTestTimeProvider(new DateTimeOffset(CreatedAt)));
        var original = await service.CriarAsync(userId, new("Original", 0, 1));
        var originalFirst = (await ReadDaysAsync(db, original.Id))[0];
        await service.ConcluirDiaAsync(userId, originalFirst.Id);
        var completedAt = await db.ProgressosLeitura.Where(x => x.PlanoBiblicoDiaId == originalFirst.Id)
            .Select(x => x.ConcluidoEm).SingleAsync();

        var legacy = await CreateGenerator(db).GenerateAsync(userId, "Sucessor legado", 0, 1,
            DateOnly.FromDateTime(CreatedAt), ModoCriacaoPlanoBiblico.Continuacao,
            PlanoBiblicoConclusoes.Empty, original.Id, CreatedAt);
        var persistedOriginal = (await db.PlanosBiblicosUsuario.FindAsync(original.Id))!;
        persistedOriginal.Ativo = false;
        persistedOriginal.Status = StatusPlanoBiblico.Substituido;
        db.PlanosBiblicosUsuario.Add(legacy);
        await db.SaveChangesAsync();

        var legacyFirst = (await ReadDaysAsync(db, legacy.Id))[0];
        await service.ConcluirDiaAsync(userId, legacyFirst.Id);
        await service.DesmarcarDiaAsync(userId, legacyFirst.Id);
        var next = await service.AlterarAsync(userId, new(0, 1, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei));

        Assert.Equal(1, next.OrdemInicio);
        Assert.Equal(1, (await ReadDaysAsync(db, next.Id))[0].SalmoNumero);
        var historical = await db.ProgressosLeitura.AsNoTracking().SingleAsync(x => x.PlanoBiblicoDiaId == originalFirst.Id);
        Assert.True(historical.Concluido);
        Assert.Equal(completedAt, historical.ConcluidoEm);
    }

    [Fact]
    public async Task Text_only_legacy_psalm_remains_in_history_and_is_not_inferred_as_completed()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var userId = await SeedUserAsync(db);
        var service = CreateService(db, new CalendarTestTimeProvider(new DateTimeOffset(CreatedAt)));
        var original = await service.CriarAsync(userId, new("Plano textual legado", 0, 1));
        var first = await db.PlanosBiblicosDias.SingleAsync(x => x.PlanoBiblicoUsuarioId == original.Id && x.DiaNumero == 1);
        Assert.Equal(1, first.SalmoNumero);
        Assert.EndsWith("Salmos 1", first.LeiturasTexto);
        first.SalmoNumero = null;
        await db.SaveChangesAsync();
        await service.ConcluirDiaAsync(userId, first.Id);

        var successor = await service.AlterarAsync(userId, new(0, 2, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei, original.Id));

        Assert.True(successor.OrdemInicio > original.OrdemInicio);
        Assert.Equal(1, (await ReadDaysAsync(db, successor.Id))[0].SalmoNumero);
        var historical = Assert.Single(await service.ListDiasAsync(userId, original.Id), x => x.Concluido);
        Assert.Equal(first.Id, historical.Id);
        Assert.Equal(first.DataPrevista, historical.DataPrevista);
        Assert.EndsWith("Salmos 1", historical.LeiturasTexto);
        Assert.Null(historical.SalmoNumero);
    }

    [Fact]
    public async Task GenerateAsync_with_real_base_uses_pastoral_sequence_and_preserves_reading_weight()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var generator = CreateGenerator(db);

        var plan = await generator.GenerateAsync(
            Guid.NewGuid(),
            "Plano real",
            duracaoAnos: 0,
            duracaoMeses: 6,
            DateOnly.FromDateTime(CreatedAt),
            ModoCriacaoPlanoBiblico.NovoDoInicio,
            conclusoes: PlanoBiblicoConclusoes.Empty,
            planoOrigemId: null,
            criadoEmUtc: CreatedAt);

        var generatedChapters = plan.Dias.SelectMany(x => x.Capitulos).OrderBy(x => x.Ordem).ToArray();
        var orders = generatedChapters.Select(x => x.Ordem).ToArray();
        var weights = generatedChapters.Sum(x => x.BaseBiblica.PesoLeitura);

        var days = plan.Dias.OrderBy(x => x.DiaNumero).ToArray();

        Assert.Equal(180, days.Length);
        Assert.Equal("1 João", generatedChapters[0].BaseBiblica.Livro);
        Assert.NotEqual("Gênesis", generatedChapters[0].BaseBiblica.Livro);
        Assert.Equal(1215, generatedChapters.Length);
        Assert.Equal(Enumerable.Range(1, 1215), orders);
        Assert.Equal(orders.Length, orders.Distinct().Count());
        Assert.True(weights > 0);
        Assert.Contains("Salmos 1", days[0].LeiturasTexto);
    }

    [Fact]
    public async Task GenerateAsync_repeats_joannine_books_as_pastoral_sequence_requires()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var generator = CreateGenerator(db);

        var plan = await generator.GenerateAsync(
            Guid.NewGuid(),
            "Plano real",
            duracaoAnos: 0,
            duracaoMeses: 6,
            DateOnly.FromDateTime(CreatedAt),
            ModoCriacaoPlanoBiblico.NovoDoInicio,
            conclusoes: PlanoBiblicoConclusoes.Empty,
            planoOrigemId: null,
            criadoEmUtc: CreatedAt);

        var generatedChapters = plan.Dias.SelectMany(x => x.Capitulos).OrderBy(x => x.Ordem).ToArray();

        Assert.Equal(15, generatedChapters.Count(x => x.BaseBiblica.Livro == "1 João"));
        Assert.Equal(3, generatedChapters.Count(x => x.BaseBiblica.Livro == "1 João" && x.BaseBiblica.Capitulo == 1));
        Assert.Equal(42, generatedChapters.Count(x => x.BaseBiblica.Livro == "João"));
        Assert.Equal(2, generatedChapters.Count(x => x.BaseBiblica.Livro == "João" && x.BaseBiblica.Capitulo == 1));
    }

    [Fact]
    public async Task GenerateAsync_distributes_psalms_as_parallel_daily_reading()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var generator = CreateGenerator(db);

        var plan = await generator.GenerateAsync(
            Guid.NewGuid(),
            "Plano com salmos",
            duracaoAnos: 0,
            duracaoMeses: 6,
            DateOnly.FromDateTime(CreatedAt),
            ModoCriacaoPlanoBiblico.NovoDoInicio,
            conclusoes: PlanoBiblicoConclusoes.Empty,
            planoOrigemId: null,
            criadoEmUtc: CreatedAt);

        var days = plan.Dias.OrderBy(x => x.DiaNumero).ToArray();

        Assert.Contains("Salmos 1", days[0].LeiturasTexto);
        Assert.Contains("Salmos 2", days[1].LeiturasTexto);
        Assert.Contains("Salmos 150", days[149].LeiturasTexto);
        Assert.DoesNotContain("Salmos", days[150].LeiturasTexto);
    }

    [Fact]
    public async Task GenerateAsync_respects_isaiah_pastoral_blocks()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var generator = CreateGenerator(db);

        var plan = await generator.GenerateAsync(
            Guid.NewGuid(),
            "Plano com Isaias",
            duracaoAnos: 0,
            duracaoMeses: 6,
            DateOnly.FromDateTime(CreatedAt),
            ModoCriacaoPlanoBiblico.NovoDoInicio,
            conclusoes: PlanoBiblicoConclusoes.Empty,
            planoOrigemId: null,
            criadoEmUtc: CreatedAt);

        var generatedChapters = plan.Dias.SelectMany(x => x.Capitulos).OrderBy(x => x.Ordem).ToArray();
        var firstBlockEnd = Array.FindLastIndex(generatedChapters, x => x.BaseBiblica.Livro == "Isaías" && x.BaseBiblica.Capitulo <= 39);
        var secondBlockStart = Array.FindIndex(generatedChapters, x => x.BaseBiblica.Livro == "Isaías" && x.BaseBiblica.Capitulo == 40);
        var secondBlockEnd = Array.FindLastIndex(generatedChapters, x => x.BaseBiblica.Livro == "Isaías" && x.BaseBiblica.Capitulo <= 55);
        var thirdBlockStart = Array.FindIndex(generatedChapters, x => x.BaseBiblica.Livro == "Isaías" && x.BaseBiblica.Capitulo == 56);

        Assert.True(firstBlockEnd > 0);
        Assert.True(secondBlockStart > firstBlockEnd);
        Assert.True(thirdBlockStart > secondBlockEnd);
        Assert.Equal(66, generatedChapters.Last(x => x.BaseBiblica.Livro == "Isaías").BaseBiblica.Capitulo);
    }

    [Fact]
    public async Task GenerateAsync_generates_only_existing_base_chapters()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var generator = CreateGenerator(db);

        var plan = await generator.GenerateAsync(
            Guid.NewGuid(),
            "Plano real",
            duracaoAnos: 0,
            duracaoMeses: 6,
            DateOnly.FromDateTime(CreatedAt),
            ModoCriacaoPlanoBiblico.NovoDoInicio,
            conclusoes: PlanoBiblicoConclusoes.Empty,
            planoOrigemId: null,
            criadoEmUtc: CreatedAt);

        var baseIds = await db.BaseBiblica.Select(x => x.Id).ToListAsync();
        var generatedBaseIds = plan.Dias.SelectMany(x => x.Capitulos).Select(x => x.BaseBiblicaId).ToArray();

        Assert.All(generatedBaseIds, id => Assert.Contains(id, baseIds));
    }

    [Theory]
    [InlineData(0, 6, 180)]
    [InlineData(1, 0, 365)]
    [InlineData(2, 0, 730)]
    public async Task GenerateAsync_creates_expected_day_count_for_common_durations(int years, int months, int expectedDays)
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var generator = CreateGenerator(db);

        var plan = await generator.GenerateAsync(
            Guid.NewGuid(),
            "Plano por duracao",
            years,
            months,
            DateOnly.FromDateTime(CreatedAt),
            ModoCriacaoPlanoBiblico.NovoDoInicio,
            conclusoes: PlanoBiblicoConclusoes.Empty,
            planoOrigemId: null,
            criadoEmUtc: CreatedAt);

        Assert.Equal(expectedDays, plan.DuracaoDias);
        Assert.Equal(expectedDays, plan.Dias.Count);
    }

    [Fact]
    public async Task GenerateAsync_continue_starts_after_last_completed_order()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var generator = CreateGenerator(db);

        var original = await generator.GenerateAsync(Guid.NewGuid(), "Original", 0, 1,
            DateOnly.FromDateTime(CreatedAt), ModoCriacaoPlanoBiblico.NovoDoInicio,
            PlanoBiblicoConclusoes.Empty, null, CreatedAt);
        var completed = original.Dias.SelectMany(dia => dia.Capitulos).Where(chapter => chapter.Ordem <= 10)
            .Select(chapter => new OcorrenciaPastoral(chapter.Ordem, chapter.BaseBiblicaId)).ToHashSet();

        var plan = await generator.GenerateAsync(
            Guid.NewGuid(),
            "Continuar",
            0,
            1,
            DateOnly.FromDateTime(CreatedAt),
            ModoCriacaoPlanoBiblico.Continuacao,
            conclusoes: PlanoBiblicoConclusoes.Empty with { Capitulos = completed },
            planoOrigemId: Guid.NewGuid(),
            criadoEmUtc: CreatedAt);

        var firstOrder = plan.Dias.SelectMany(x => x.Capitulos).Min(x => x.Ordem);

        Assert.Equal(11, plan.OrdemInicio);
        Assert.Equal(11, firstOrder);
        Assert.DoesNotContain(plan.Dias.SelectMany(x => x.Capitulos), x => x.Ordem <= 10);
    }

    [Fact]
    public async Task GenerateAsync_restart_starts_from_first_order()
    {
        await using var db = await CreateDbWithRealBaseAsync();
        var generator = CreateGenerator(db);

        var plan = await generator.GenerateAsync(
            Guid.NewGuid(),
            "Recomecar",
            0,
            1,
            DateOnly.FromDateTime(CreatedAt),
            ModoCriacaoPlanoBiblico.Reinicio,
            conclusoes: PlanoBiblicoConclusoes.Empty,
            planoOrigemId: Guid.NewGuid(),
            criadoEmUtc: CreatedAt);

        Assert.Equal(1, plan.OrdemInicio);
        Assert.Equal(1, plan.Dias.SelectMany(x => x.Capitulos).Min(x => x.Ordem));
    }

    [Fact]
    public async Task GenerateAsync_returns_clear_error_when_base_is_empty()
    {
        await using var db = CreateDbContext();
        await db.Database.EnsureCreatedAsync();
        var generator = CreateGenerator(db);

        var exception = await Assert.ThrowsAsync<AppException>(() => generator.GenerateAsync(
            Guid.NewGuid(),
            "Sem base",
            0,
            1,
            DateOnly.FromDateTime(CreatedAt),
            ModoCriacaoPlanoBiblico.NovoDoInicio,
            conclusoes: PlanoBiblicoConclusoes.Empty,
            planoOrigemId: null,
            criadoEmUtc: CreatedAt));

        Assert.Equal(422, exception.StatusCode);
        Assert.Contains("Base biblica pastoral", exception.Message);
    }

    public void Dispose()
    {
        TryDelete(_databasePath);
        TryDelete(_databasePath + "-shm");
        TryDelete(_databasePath + "-wal");
    }

    private async Task<AppDbContext> CreateDbWithRealBaseAsync()
    {
        var db = CreateDbContext();
        await db.Database.EnsureCreatedAsync();
        var importer = new BaseBiblicaV2Importer(db);
        await importer.ImportAsync(FindRepositoryFile("docs/examples/base-biblica-capitulos-com-versiculos.v2.json"));
        return db;
    }

    private AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_databasePath}")
            .Options;
        return new AppDbContext(options);
    }

    private static BiblePlanGeneratorService CreateGenerator(AppDbContext db) =>
        new(new PlanoBiblicoRepository(db));

    private static Task<List<PlanoBiblicoDia>> ReadDaysAsync(AppDbContext db, Guid planId) =>
        db.PlanosBiblicosDias.AsNoTracking().Where(day => day.PlanoBiblicoUsuarioId == planId)
            .Include(day => day.Capitulos).OrderBy(day => day.DiaNumero).ToListAsync();

    private static OcorrenciaPastoral[] Occurrences(IEnumerable<PlanoBiblicoDia> days) =>
        days.SelectMany(day => day.Capitulos).OrderBy(chapter => chapter.Ordem)
            .Select(chapter => new OcorrenciaPastoral(chapter.Ordem, chapter.BaseBiblicaId)).ToArray();

    private static PlanoBiblicoService CreateService(AppDbContext db, TimeProvider time, string? timeZone = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Calendar:TimeZone"] = timeZone })
            .Build();
        var repository = new PlanoBiblicoRepository(db);
        return new PlanoBiblicoService(repository, new BiblePlanGeneratorService(repository),
            new CalendarClock(time, configuration),
            db, new PlanoBiblicoTransaction(repository, db));
    }

    private static async Task<Guid> SeedUserAsync(AppDbContext db)
    {
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            Nome = "Calendar Test",
            UserName = "calendar@tests.local",
            Email = "calendar@tests.local",
            Ativo = true,
            CriadoEm = CreatedAt
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    internal static string FindRepositoryFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Arquivo nao encontrado no repositorio: {relativePath}");
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
