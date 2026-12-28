using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Application.Dashboard;
using ServicoPalavra.Application.PlanosBiblicos;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;
using ServicoPalavra.Infrastructure.Persistence;
using ServicoPalavra.Infrastructure.Persistence.Import;
using ServicoPalavra.Infrastructure.Time;

namespace ServicoPalavra.IntegrationTests;

public sealed class BiblePlanConcurrencyTests : IClassFixture<ContentTransactionFixture>, IDisposable
{
    private const string Endpoint = "/api/planos-biblicos";
    private const string Password = "User12";
    private static readonly TimeSpan Timeout = ContentTransactionFixture.Timeout;
    private static readonly DateOnly Today = new(2026, 10, 29);
    private static readonly DateTimeOffset FirstInstant = new(2026, 10, 29, 15, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ContentTransactionFixture _fixture;
    private readonly WebApplicationFactory<Program> _app;
    private readonly MutableTimeProvider _time = new();
    private readonly SaveFailure _failure = new();

    public BiblePlanConcurrencyTests(ContentTransactionFixture fixture)
    {
        _fixture = fixture;
        _app = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICalendarClock>();
            services.AddSingleton<ICalendarClock>(sp => new CalendarClock(_time, sp.GetRequiredService<IConfiguration>()));
            services.AddSingleton<IInterceptor>(_failure);
            services.AddLogging(logging => logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning));
        }));
    }

    [PostgreSqlFact]
    public async Task Invalid_chapter_in_last_batch_rolls_back_the_entire_425_day_plan()
    {
        await SeedBibleBaseAsync();
        using var user = await RegisterAsync();
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var repository = new PlanoBiblicoRepository(db);
        var plan = await new BiblePlanGeneratorService(repository).GenerateAsync(
            user.Id, "Plano", 1, 2, Today, ModoCriacaoPlanoBiblico.NovoDoInicio,
            PlanoBiblicoConclusoes.Empty, null, FirstInstant.UtcDateTime);
        Assert.Equal(425, plan.Dias.Count);
        var links = plan.Dias.SelectMany(d => d.Capitulos).ToArray();
        Assert.Equal(1215, links.Length);
        links[^1].BaseBiblicaId = Guid.NewGuid();

        var failure = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            db.ExecuteInTransactionAsync(async () =>
            {
                await repository.LockUsuarioAsync(user.Id);
                await repository.InsertPlanAsync(plan, CancellationToken.None);
            }));
        Assert.Equal(Npgsql.PostgresErrorCodes.ForeignKeyViolation, failure.SqlState);
        db.ChangeTracker.Clear();
        Assert.False(await db.PlanosBiblicosUsuario.AnyAsync(p => p.Id == plan.Id));
        Assert.False(await db.PlanosBiblicosDias.AnyAsync(d => d.PlanoBiblicoUsuarioId == plan.Id));
        Assert.False(await db.PlanosBiblicosDiasCapitulos.AnyAsync(c => c.Id == links[0].Id));
    }

    [PostgreSqlFact]
    public async Task Concurrent_creation_returns_existing_conflict_and_persists_one_active_plan()
    {
        await SeedBibleBaseAsync();
        using var user = await RegisterAsync();
        using var second = await LoginAsync(user.Email);
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => CreateAsync(user.Client, Today),
            () => CreateAsync(second, Today));
        using var created = firstResponse;
        using var duplicate = secondResponse;

        var plan = await ReadDataAsync<PlanoBiblicoResponse>(created);
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        var error = await duplicate.Content.ReadAsStringAsync();
        Assert.Contains("Usuario ja possui plano biblico ativo.", error);
        var persisted = Assert.Single(await ReadPlansAsync(user.Id));
        Assert.Equal(plan.Id, persisted.Id);
        Assert.True(persisted.Ativo);
        Assert.Equal(StatusPlanoBiblico.Ativo, persisted.Status);
    }

    [PostgreSqlFact]
    public async Task Concurrent_changes_from_older_clients_create_sequential_successors_with_one_active_plan()
    {
        using var user = await RegisterAsync();
        var original = await SeedPlanAsync(user.Client, Today);
        using var second = await LoginAsync(user.Email);
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => AlterAsync(user.Client, ModoAlteracaoPlanoBiblico.RecomecarDoInicio),
            () => AlterAsync(second, ModoAlteracaoPlanoBiblico.RecomecarDoInicio));
        using var first = firstResponse;
        using var last = secondResponse;

        var firstSuccessor = await ReadDataAsync<PlanoBiblicoResponse>(first);
        var lastSuccessor = await ReadDataAsync<PlanoBiblicoResponse>(last);
        var history = (await ReadPlansAsync(user.Id)).ToDictionary(plan => plan.Id);
        Assert.Equal(3, history.Count);
        Assert.Equal(StatusPlanoBiblico.Substituido, history[original.Id].Status);
        Assert.Equal(original.Id, history[firstSuccessor.Id].PlanoOrigemId);
        Assert.Equal(StatusPlanoBiblico.Substituido, history[firstSuccessor.Id].Status);
        Assert.Equal(firstSuccessor.Id, history[lastSuccessor.Id].PlanoOrigemId);
        Assert.Equal(lastSuccessor.Id, Assert.Single(history.Values, plan => plan.Ativo).Id);
        Assert.Equal(StatusPlanoBiblico.Ativo, history[lastSuccessor.Id].Status);
    }

    [PostgreSqlFact]
    public async Task Concurrent_changes_with_same_expected_plan_create_one_successor_and_return_conflict()
    {
        using var user = await RegisterAsync();
        var original = await SeedPlanAsync(user.Client, Today);
        using var second = await LoginAsync(user.Email);
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => AlterAsync(user.Client, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei, original.Id),
            () => AlterAsync(second, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei, original.Id));
        using var first = firstResponse;
        using var conflict = secondResponse;

        var successor = await ReadDataAsync<PlanoBiblicoResponse>(first);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var retry = await AlterAsync(second, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei, original.Id);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        var history = await ReadPlansAsync(user.Id);
        Assert.Equal(2, history.Count);
        Assert.Equal(successor.Id, Assert.Single(history, plan => plan.Ativo).Id);
        Assert.Equal(original.Id, Assert.Single(history, plan => plan.Id == successor.Id).PlanoOrigemId);
    }

    [PostgreSqlFact]
    public async Task Change_waits_for_completion_and_continues_from_committed_position()
    {
        using var user = await RegisterAsync();
        var original = await SeedPlanAsync(user.Client, Today.AddDays(-4));
        var before = await ReadScheduleAsync(user.Id, original.Id);
        using var second = await LoginAsync(user.Email);
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => SetCompletionAsync(user.Client, before.Days[0].Id, complete: true),
            () => AlterAsync(second, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei));
        using var completion = firstResponse;
        using var change = secondResponse;

        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(completion)).Concluido);
        var successor = await ReadDataAsync<PlanoBiblicoResponse>(change);
        var previous = await ReadScheduleAsync(user.Id, original.Id);
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var lastCompletedOrder = await db.PlanosBiblicosDiasCapitulos
            .Where(chapter => chapter.PlanoBiblicoDiaId == before.Days[0].Id).MaxAsync(chapter => chapter.Ordem);
        Assert.Equal(lastCompletedOrder + 1, successor.OrdemInicio);
        Assert.Equal(new PosicaoBiblicaResponse(0, null), await ReadPositionAsync(user.Client));
        Assert.Equal(before.Days[0], previous.Days[0]);
        Assert.Equal(FirstInstant.UtcDateTime, Assert.Single(previous.Progress).CompletedAt);
        Assert.Equal(successor.Id, Assert.Single(await ReadPlansAsync(user.Id), plan => plan.Ativo).Id);
    }

    [PostgreSqlFact]
    public async Task Replacement_blocks_progress_mutations_and_preserves_historical_reads()
    {
        using var user = await RegisterAsync();
        var original = await SeedPlanAsync(user.Client, Today.AddDays(-4));
        var initial = await ReadScheduleAsync(user.Id, original.Id);
        using var completed = await SetCompletionAsync(user.Client, initial.Days[0].Id, complete: true);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(completed)).Concluido);
        var before = await ReadScheduleAsync(user.Id, original.Id);
        using var second = await LoginAsync(user.Email);
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => AlterAsync(user.Client, ModoAlteracaoPlanoBiblico.RecomecarDoInicio),
            () => SetCompletionAsync(second, before.Days[1].Id, complete: true));
        using var change = firstResponse;
        using var completion = secondResponse;

        var successor = await ReadDataAsync<PlanoBiblicoResponse>(change);
        Assert.Equal(HttpStatusCode.Conflict, completion.StatusCode);
        using var reopen = await SetCompletionAsync(second, before.Days[0].Id, complete: false);
        Assert.Equal(HttpStatusCode.Conflict, reopen.StatusCode);
        using var detail = await user.Client.GetAsync($"{Endpoint}/{original.Id}");
        Assert.Equal("Substituido", (await ReadDataAsync<PlanoBiblicoResponse>(detail)).Status);
        using var days = await user.Client.GetAsync($"{Endpoint}/{original.Id}/dias");
        var historicalDays = await ReadDataAsync<PlanoBiblicoDiaResponse[]>(days);
        Assert.True(historicalDays[0].Concluido);
        Assert.False(historicalDays[1].Concluido);
        var previous = await ReadScheduleAsync(user.Id, original.Id);
        Assert.Equal(before.Days, previous.Days);
        Assert.Equal(before.End, previous.End);
        Assert.Equal(before.Progress, previous.Progress);
        Assert.NotNull(before.Position);
        Assert.NotNull(previous.Position);
        Assert.Equal(0, previous.Position.Order);
        Assert.Null(previous.Position.ChapterId);
        Assert.Equal(new PosicaoBiblicaResponse(0, null), await ReadPositionAsync(user.Client));
        var next = await ReadScheduleAsync(user.Id, successor.Id);
        Assert.Empty(next.Progress);
        Assert.Equal(successor.DataInicio, next.Days[0].Date);
        Assert.Equal(successor.DataFimPrevista, next.End);
    }

    [PostgreSqlFact]
    public async Task Reading_position_reports_active_maximum_even_after_a_legacy_replacement_left_a_stale_projection()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-5));
        var before = await ReadScheduleAsync(user.Id, plan.Id);

        using var later = await SetCompletionAsync(user.Client, before.Days[2].Id, complete: true);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(later)).Concluido);
        var laterPosition = await ReadPositionAsync(user.Client);
        Assert.True(laterPosition.UltimaOrdemConcluida > 0);
        using var first = await SetCompletionAsync(user.Client, before.Days[0].Id, complete: true);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(first)).Concluido);
        Assert.Equal(laterPosition, await ReadPositionAsync(user.Client));

        using var reopen = await SetCompletionAsync(user.Client, before.Days[2].Id, complete: false);
        Assert.False((await ReadDataAsync<PlanoBiblicoDiaResponse>(reopen)).Concluido);
        var earlier = await ReadPositionAsync(user.Client);
        Assert.InRange(earlier.UltimaOrdemConcluida, 1, laterPosition.UltimaOrdemConcluida - 1);

        using var changed = await AlterAsync(user.Client, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei, plan.Id);
        var successor = await ReadDataAsync<PlanoBiblicoResponse>(changed);
        Assert.Equal(earlier.UltimaOrdemConcluida + 1, successor.OrdemInicio);
        Assert.Equal(new PosicaoBiblicaResponse(0, null), await ReadPositionAsync(user.Client));

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var legacy = await db.PosicoesBiblicasUsuario.SingleAsync(x => x.UsuarioId == user.Id);
        legacy.UltimaOrdemConcluida = earlier.UltimaOrdemConcluida;
        legacy.UltimaBaseBiblicaConcluidaId = earlier.UltimaBaseBiblicaConcluidaId;
        await db.SaveChangesAsync();
        Assert.Equal(new PosicaoBiblicaResponse(0, null), await ReadPositionAsync(user.Client));
        Assert.Equal(earlier.UltimaOrdemConcluida, await db.PosicoesBiblicasUsuario.AsNoTracking()
            .Where(x => x.UsuarioId == user.Id).Select(x => x.UltimaOrdemConcluida).SingleAsync());
    }

    [PostgreSqlFact]
    public async Task Failure_after_replacement_save_rolls_back_plan_and_historical_progress()
    {
        using var user = await RegisterAsync();
        var original = await SeedPlanAsync(user.Client, Today);
        var before = await ReadScheduleAsync(user.Id, original.Id);
        using var complete = await SetCompletionAsync(user.Client, before.Days[0].Id, complete: true);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(complete)).Concluido);
        before = await ReadScheduleAsync(user.Id, original.Id);

        await using (var scope = _app.Services.CreateAsyncScope())
        {
            _failure.Arm(1);
            var service = scope.ServiceProvider.GetRequiredService<IPlanoBiblicoService>();
            var request = new AlterarPlanoBiblicoRequest(0, 2, ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei, original.Id);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => service.AlterarAsync(user.Id, request));
            Assert.Equal(SaveFailure.Message, failure.Message);
        }

        var persisted = Assert.Single(await ReadPlansAsync(user.Id));
        Assert.Equal(original.Id, persisted.Id);
        Assert.True(persisted.Ativo);
        Assert.Equal(StatusPlanoBiblico.Ativo, persisted.Status);
        AssertSameSchedule(before, await ReadScheduleAsync(user.Id, original.Id));
    }

    [PostgreSqlFact]
    public async Task Concurrent_repeated_completion_keeps_utc_timestamp_and_calendar_on_another_civil_day()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-4));
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        using var second = await LoginAsync(user.Email);
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => SetCompletionAsync(user.Client, before.Days[0].Id, complete: true),
            () =>
            {
                _time.Now = FirstInstant.AddDays(2);
                return SetCompletionAsync(second, before.Days[0].Id, complete: true);
            });
        using var first = firstResponse;
        using var repeat = secondResponse;

        var originalResponse = await ReadDataAsync<PlanoBiblicoDiaResponse>(first);
        Assert.True(originalResponse.Concluido);
        Assert.Equal(originalResponse, await ReadDataAsync<PlanoBiblicoDiaResponse>(repeat));
        var after = await ReadScheduleAsync(user.Id, plan.Id);
        var progress = Assert.Single(after.Progress);
        Assert.Equal(FirstInstant.UtcDateTime, progress.CompletedAt);
        Assert.Equal(DateTimeKind.Utc, progress.CompletedAt!.Value.Kind);
        Assert.Null(progress.UpdatedAt);
        Assert.Equal(FirstInstant.UtcDateTime, after.Position!.UpdatedAt);
        Assert.Equal(before.Days, after.Days);
        Assert.Equal(before.End, after.End);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
    }

    [PostgreSqlFact]
    public async Task Concurrent_repeated_reopening_keeps_dates_position_and_other_completed_readings()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-4));
        var initial = await ReadScheduleAsync(user.Id, plan.Id);
        var firstDay = initial.Days[0].Id;
        var otherDay = initial.Days[1].Id;
        using var completed = await SetCompletionAsync(user.Client, firstDay, complete: true);
        using var otherCompleted = await SetCompletionAsync(user.Client, otherDay, complete: true);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(completed)).Concluido);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(otherCompleted)).Concluido);
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        var reopeningInstant = FirstInstant.AddHours(1);
        _time.Now = reopeningInstant;
        using var second = await LoginAsync(user.Email);
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => SetCompletionAsync(user.Client, firstDay, complete: false),
            () =>
            {
                _time.Now = FirstInstant.AddDays(2);
                return SetCompletionAsync(second, firstDay, complete: false);
            });
        using var first = firstResponse;
        using var repeat = secondResponse;

        var reopened = await ReadDataAsync<PlanoBiblicoDiaResponse>(first);
        Assert.False(reopened.Concluido);
        Assert.Equal(reopened, await ReadDataAsync<PlanoBiblicoDiaResponse>(repeat));
        var after = await ReadScheduleAsync(user.Id, plan.Id);
        var progress = after.Progress.Single(item => item.DayId == firstDay);
        Assert.False(progress.Completed);
        Assert.Null(progress.CompletedAt);
        Assert.Equal(reopeningInstant.UtcDateTime, progress.UpdatedAt);
        Assert.Equal(reopeningInstant.UtcDateTime, after.Position!.UpdatedAt);
        Assert.Equal(before.Progress.Single(item => item.DayId == otherDay),
            after.Progress.Single(item => item.DayId == otherDay));
        Assert.Equal(before.Days, after.Days);
        Assert.Equal(before.End, after.End);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
    }

    [PostgreSqlFact]
    public async Task Reopening_a_never_completed_day_does_not_write_even_when_the_plan_is_late()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-4));
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        var dayId = before.Days[0].Id;
        using var first = await SetCompletionAsync(user.Client, dayId, complete: false);
        _time.Now = FirstInstant.AddDays(1);
        using var repeat = await SetCompletionAsync(user.Client, dayId, complete: false);

        var originalResponse = await ReadDataAsync<PlanoBiblicoDiaResponse>(first);
        Assert.False(originalResponse.Concluido);
        Assert.Equal(before.Days[0].Date, originalResponse.DataPrevista);
        Assert.Equal(originalResponse, await ReadDataAsync<PlanoBiblicoDiaResponse>(repeat));
        AssertSameSchedule(before, await ReadScheduleAsync(user.Id, plan.Id));
    }

    [Fact]
    public async Task Plan_reads_dashboard_progress_and_simulation_preserve_a_calendar_with_five_overdue_days()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-5));
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        var savesBefore = _failure.PositiveSaves;

        foreach (var route in new[] { "ativo", "me/ativo", plan.Id.ToString() })
        {
            using var response = await user.Client.GetAsync($"{Endpoint}/{route}");
            var read = await ReadDataAsync<PlanoBiblicoResponse>(response);
            Assert.Equal(plan, read with { CalendarioAtrasos = null });
            if (route != plan.Id.ToString()) Assert.Equal(new CalendarioAtrasosResumoResponse(Today, 5), read.CalendarioAtrasos);
        }

        using var daysResponse = await user.Client.GetAsync($"{Endpoint}/{plan.Id}/dias");
        var days = await ReadDataAsync<PlanoBiblicoDiaResponse[]>(daysResponse);
        Assert.Equal(before.Days.Select(x => x.Date), days.Select(x => x.DataPrevista));
        using var dashboard = await user.Client.GetAsync("/api/dashboard/me");
        var dashboardData = await ReadDataAsync<DashboardMeResponse>(dashboard);
        Assert.Equal(before.End, dashboardData.PlanoBiblicoAtivo!.DataFimPrevista);
        Assert.Equal(new CalendarioAtrasosResumoResponse(Today, 5), dashboardData.PlanoBiblicoAtivo.CalendarioAtrasos);
        Assert.Equal(days[0].Id, dashboardData.LeituraHoje!.DiaId);
        AssertSameSchedule(before, await ReadScheduleAsync(user.Id, plan.Id));

        using var summaryResponse = await user.Client.GetAsync($"{CalendarRoute(plan.Id)}/atrasos");
        var summary = await ReadDataAsync<CalendarioSituacaoResponse>(summaryResponse);
        Assert.True(summaryResponse.Headers.CacheControl?.NoStore);
        Assert.Equal(new CalendarioSituacaoResponse(plan.Id, Today, 5, days.Length, before.End, true,
            new CalendarioDiagnosticoResponse(0, 0, 0, false)), summary);

        var simulation = await SimulateAsync(user.Client, plan.Id);
        var repeated = await SimulateAsync(user.Client, plan.Id);
        Assert.Equal(summary, simulation.Situacao);
        Assert.Equal(before.End.AddDays(5), simulation.DataFimEstimada);
        Assert.Equal(simulation with { TokenSimulacao = null }, repeated with { TokenSimulacao = null });
        AssertSameSchedule(before, await ReadScheduleAsync(user.Id, plan.Id));

        Assert.Equal(savesBefore, _failure.PositiveSaves);

        using var completed = await SetCompletionAsync(user.Client, days[0].Id, complete: true);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(completed)).Concluido);
        using var reopened = await SetCompletionAsync(user.Client, days[0].Id, complete: false);
        Assert.False((await ReadDataAsync<PlanoBiblicoDiaResponse>(reopened)).Concluido);
        var after = await ReadScheduleAsync(user.Id, plan.Id);
        AssertSameSchedule(before with { Progress = after.Progress, Position = after.Position }, after);
        using var stale = await ConfirmAsync(user.Client, plan.Id, simulation.TokenSimulacao!);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        AssertSameSchedule(after, await ReadScheduleAsync(user.Id, plan.Id));
    }

    [Fact]
    public async Task Explicit_confirmation_preserves_out_of_order_history_and_replay_does_not_write_again()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-5));
        var initial = await ReadScheduleAsync(user.Id, plan.Id);
        using var completion = await SetCompletionAsync(user.Client, initial.Days[5].Id, complete: true);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(completion)).Concluido);
        var before = await ReadScheduleAsync(user.Id, plan.Id);

        var simulation = await SimulateAsync(user.Client, plan.Id);
        using var confirmation = await ConfirmAsync(user.Client, plan.Id, simulation.TokenSimulacao!);
        var result = await ReadDataAsync<CalendarioReajusteResponse>(confirmation);
        Assert.Equal(plan.Id, result.PlanoId);
        Assert.Equal(simulation.DataFimEstimada, result.DataFimPrevista);

        var after = await ReadScheduleAsync(user.Id, plan.Id);
        Assert.Equal(before.Start, after.Start);
        Assert.Equal(result.DataFimPrevista, after.End);
        Assert.Equal(before.Days[5], after.Days[5]);
        Assert.Equal(before.Progress, after.Progress);
        Assert.Equal(before.Position, after.Position);
        var pendingDays = after.Days.Where(day => day.Id != before.Days[5].Id).ToArray();
        Assert.Equal(Today.AddDays(1), pendingDays[0].Date);
        Assert.Equal(Enumerable.Range(1, pendingDays.Length).Select(n => (DateOnly?)Today.AddDays(n)),
            pendingDays.Select(x => x.Date));
        Assert.Equal(before.Days.Zip(after.Days).Count(pair => pair.First.Date != pair.Second.Date), result.DiasReajustados);

        _time.Now = _time.Now.AddMinutes(5);
        using var retry = await ConfirmAsync(user.Client, plan.Id, simulation.TokenSimulacao!);
        Assert.Equal(result, await ReadDataAsync<CalendarioReajusteResponse>(retry));
        AssertSameSchedule(after, await ReadScheduleAsync(user.Id, plan.Id));
    }

    [Fact]
    public async Task Confirmation_rejects_replaced_plan_and_never_applies_to_its_successor()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-5));
        var simulation = await SimulateAsync(user.Client, plan.Id);
        using var replacement = await AlterAsync(user.Client, ModoAlteracaoPlanoBiblico.RecomecarDoInicio, plan.Id);
        var successor = await ReadDataAsync<PlanoBiblicoResponse>(replacement);
        var oldState = await ReadScheduleAsync(user.Id, plan.Id);
        var newState = await ReadScheduleAsync(user.Id, successor.Id);

        using var original = await ConfirmAsync(user.Client, plan.Id, simulation.TokenSimulacao!);
        using var wrongPlan = await ConfirmAsync(user.Client, successor.Id, simulation.TokenSimulacao!);
        using var oldSummary = await user.Client.GetAsync($"{CalendarRoute(plan.Id)}/atrasos");
        Assert.Equal(HttpStatusCode.Conflict, original.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, wrongPlan.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, oldSummary.StatusCode);
        AssertSameSchedule(oldState, await ReadScheduleAsync(user.Id, plan.Id));
        AssertSameSchedule(newState, await ReadScheduleAsync(user.Id, successor.Id));
    }

    [Fact]
    public async Task Confirmation_rejects_a_calendar_edited_since_simulation_without_any_progress_change()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-5));
        var simulation = await SimulateAsync(user.Client, plan.Id);
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var day = await db.PlanosBiblicosDias.SingleAsync(x => x.PlanoBiblicoUsuarioId == plan.Id && x.DiaNumero == 2);
            day.DataPrevista = Today.AddDays(100);
            await db.SaveChangesAsync();
        }

        var edited = await ReadScheduleAsync(user.Id, plan.Id);
        using var stale = await ConfirmAsync(user.Client, plan.Id, simulation.TokenSimulacao!);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        AssertSameSchedule(edited, await ReadScheduleAsync(user.Id, plan.Id));
    }

    [Fact]
    public async Task A_simulation_expires_at_civil_midnight_even_when_the_utc_date_does_not_change()
    {
        _time.Now = new DateTimeOffset(2027, 1, 1, 2, 59, 59, TimeSpan.Zero);
        var civilDay = new DateOnly(2026, 12, 31);
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, civilDay.AddDays(-5));
        var simulation = await SimulateAsync(user.Client, plan.Id);
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        Assert.Equal(civilDay, simulation.Situacao.Hoje);

        _time.Now = _time.Now.AddSeconds(1);
        using var response = await ConfirmAsync(user.Client, plan.Id, simulation.TokenSimulacao!);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        AssertSameSchedule(before, await ReadScheduleAsync(user.Id, plan.Id));
        var fresh = await SimulateAsync(user.Client, plan.Id);
        Assert.Equal(civilDay.AddDays(1), fresh.Situacao.Hoje);
        Assert.Equal(simulation.DataFimEstimada.AddDays(1), fresh.DataFimEstimada);
    }

    [Fact]
    public async Task Confirmation_rejects_foreign_plans_missing_csrf_and_invalid_tokens()
    {
        using var owner = await RegisterAsync();
        using var other = await RegisterAsync();
        var plan = await SeedPlanAsync(owner.Client, Today.AddDays(-5));
        var simulation = await SimulateAsync(owner.Client, plan.Id);
        var before = await ReadScheduleAsync(owner.Id, plan.Id);

        using var foreignSummary = await other.Client.GetAsync($"{CalendarRoute(plan.Id)}/atrasos");
        using var foreignSimulation = await other.Client.GetAsync($"{CalendarRoute(plan.Id)}/simulacao");
        using var foreignConfirm = await ConfirmAsync(other.Client, plan.Id, simulation.TokenSimulacao!);
        Assert.Equal(HttpStatusCode.NotFound, foreignSummary.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignSimulation.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignConfirm.StatusCode);
        using var invalid = await ConfirmAsync(owner.Client, plan.Id, "token-invalido");
        Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
        using var missing = await ConfirmAsync(owner.Client, plan.Id, "");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var anonymous = _app.CreateClient();
        using var unauthenticated = await anonymous.GetAsync($"{CalendarRoute(plan.Id)}/simulacao");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        owner.Client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var csrfRejected = await ConfirmAsync(owner.Client, plan.Id, simulation.TokenSimulacao!);
        Assert.Equal(HttpStatusCode.BadRequest, csrfRejected.StatusCode);
        AssertSameSchedule(before, await ReadScheduleAsync(owner.Id, plan.Id));
    }

    [PostgreSqlFact]
    public async Task Concurrent_confirmations_apply_once_and_return_the_same_result()
    {
        using var user = await RegisterAsync();
        using var second = await LoginAsync(user.Email);
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-5));
        var simulation = await SimulateAsync(user.Client, plan.Id);
        var savesBefore = _failure.PositiveSaves;
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => ConfirmAsync(user.Client, plan.Id, simulation.TokenSimulacao!),
            () => ConfirmAsync(second, plan.Id, simulation.TokenSimulacao!));
        using var first = firstResponse;
        using var retry = secondResponse;
        var result = await ReadDataAsync<CalendarioReajusteResponse>(first);
        Assert.Equal(result, await ReadDataAsync<CalendarioReajusteResponse>(retry));
        var persisted = await ReadScheduleAsync(user.Id, plan.Id);
        Assert.Equal(simulation.DataFimEstimada, persisted.End);
        Assert.Equal(Today, persisted.Days[0].Date);
        Assert.Equal(1, _failure.PositiveSaves - savesBefore);
    }

    [PostgreSqlFact]
    public async Task Completion_waits_for_confirmation_and_preserves_the_confirmed_date()
    {
        using var user = await RegisterAsync();
        using var second = await LoginAsync(user.Email);
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-5));
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        var simulation = await SimulateAsync(user.Client, plan.Id);
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => ConfirmAsync(user.Client, plan.Id, simulation.TokenSimulacao!),
            () => SetCompletionAsync(second, before.Days[0].Id, complete: true));
        using var confirmation = firstResponse;
        using var completion = secondResponse;
        Assert.Equal(simulation.DataFimEstimada, (await ReadDataAsync<CalendarioReajusteResponse>(confirmation)).DataFimPrevista);
        var day = await ReadDataAsync<PlanoBiblicoDiaResponse>(completion);
        Assert.True(day.Concluido);
        Assert.Equal(Today, day.DataPrevista);
        var persisted = await ReadScheduleAsync(user.Id, plan.Id);
        Assert.Equal(Today.AddDays(1), persisted.Days[1].Date);
        Assert.Equal(FirstInstant.UtcDateTime, Assert.Single(persisted.Progress).CompletedAt);

        using var retry = await ConfirmAsync(user.Client, plan.Id, simulation.TokenSimulacao!);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        AssertSameSchedule(persisted, await ReadScheduleAsync(user.Id, plan.Id));
    }

    [PostgreSqlFact]
    public async Task Confirmation_waits_for_completion_and_conflicts_without_redistributing()
    {
        using var user = await RegisterAsync();
        using var second = await LoginAsync(user.Email);
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-5));
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        var simulation = await SimulateAsync(user.Client, plan.Id);
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => SetCompletionAsync(user.Client, before.Days[0].Id, complete: true),
            () => ConfirmAsync(second, plan.Id, simulation.TokenSimulacao!));
        using var completion = firstResponse;
        using var confirmation = secondResponse;
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(completion)).Concluido);
        Assert.Equal(HttpStatusCode.Conflict, confirmation.StatusCode);
        var persisted = await ReadScheduleAsync(user.Id, plan.Id);
        Assert.Equal(before.End, persisted.End);
        Assert.Equal(before.Days, persisted.Days);
        Assert.True(Assert.Single(persisted.Progress).Completed);
    }

    [PostgreSqlFact]
    public async Task Dashboard_reads_committed_calendar_without_waiting_for_an_uncommitted_progress_write()
    {
        using var user = await RegisterAsync();
        using var second = await LoginAsync(user.Email);
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-5));
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        using var pause = _fixture.PauseNextCommit();
        var operation = SetCompletionAsync(user.Client, before.Days[0].Id, complete: true);
        try
        {
            Assert.IsType<int>(await pause.Reached.Task.WaitAsync(Timeout));
            using var dashboard = await second.GetAsync("/api/dashboard/me").WaitAsync(Timeout);
            var response = await ReadDataAsync<DashboardMeResponse>(dashboard);
            Assert.Equal(0, response.PlanoBiblicoAtivo!.DiasConcluidos);
            Assert.Equal(before.End, response.PlanoBiblicoAtivo.DataFimPrevista);
            Assert.Equal(before.Days[0].Date, response.LeituraHoje!.DataPrevista);
        }
        finally
        {
            pause.Dispose();
        }

        using var completion = await operation.WaitAsync(Timeout);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(completion)).Concluido);
        Assert.Equal(before.Days, (await ReadScheduleAsync(user.Id, plan.Id)).Days);
    }

    [PostgreSqlFact]
    public async Task Another_user_completes_creation_while_first_user_holds_the_lock()
    {
        await SeedBibleBaseAsync();
        using var firstUser = await RegisterAsync();
        using var otherUser = await RegisterAsync();
        using var pause = _fixture.PauseNextCommit();
        var first = CreateAsync(firstUser.Client, Today);
        try
        {
            Assert.IsType<int>(await pause.Reached.Task.WaitAsync(Timeout));
            using var other = await CreateAsync(otherUser.Client, Today).WaitAsync(Timeout);
            var plan = await ReadDataAsync<PlanoBiblicoResponse>(other);
            Assert.False(first.IsCompleted);
            Assert.Empty(await ReadPlansAsync(firstUser.Id));
            Assert.Equal(plan.Id, Assert.Single(await ReadPlansAsync(otherUser.Id)).Id);
        }
        finally
        {
            pause.Dispose();
        }

        using var created = await first.WaitAsync(Timeout);
        var firstPlan = await ReadDataAsync<PlanoBiblicoResponse>(created);
        Assert.Equal(firstPlan.Id, Assert.Single(await ReadPlansAsync(firstUser.Id)).Id);
    }

    [PostgreSqlFact]
    public Task Failure_after_progress_save_rolls_back() => AssertRollbackAsync(saveNumber: 1);

    [PostgreSqlFact]
    public Task Failure_after_position_save_rolls_back() => AssertRollbackAsync(saveNumber: 2);

    [PostgreSqlFact]
    public async Task Failure_after_adjustment_save_rolls_back_calendar_and_allows_retry_of_the_same_token()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-5));
        var original = await ReadScheduleAsync(user.Id, plan.Id);
        using var completed = await SetCompletionAsync(user.Client, original.Days[0].Id, complete: true);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(completed)).Concluido);
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        var simulation = await SimulateAsync(user.Client, plan.Id);
        _failure.Arm(1);

        using var failed = await ConfirmAsync(user.Client, plan.Id, simulation.TokenSimulacao!);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Contains(SaveFailure.Message, await failed.Content.ReadAsStringAsync());
        AssertSameSchedule(before, await ReadScheduleAsync(user.Id, plan.Id));

        using var retry = await ConfirmAsync(user.Client, plan.Id, simulation.TokenSimulacao!);
        var result = await ReadDataAsync<CalendarioReajusteResponse>(retry);
        Assert.Equal(simulation.DataFimEstimada, result.DataFimPrevista);
    }

    [PostgreSqlFact]
    public async Task Cancellation_before_commit_rolls_back_progress_and_position()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-4));
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        await using var scope = _app.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IPlanoBiblicoService>();
        using var cancellation = new CancellationTokenSource();
        using var pause = _fixture.PauseNextCommit();
        var operation = service.ConcluirDiaAsync(user.Id, before.Days[0].Id, cancellation.Token);
        try
        {
            Assert.IsType<int>(await pause.Reached.Task.WaitAsync(Timeout));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.WaitAsync(Timeout));
        }
        finally
        {
            cancellation.Cancel();
            pause.Dispose();
        }

        AssertSameSchedule(before, await ReadScheduleAsync(user.Id, plan.Id));
    }

    private async Task AssertRollbackAsync(int saveNumber)
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-4));
        var initial = await ReadScheduleAsync(user.Id, plan.Id);
        using var completed = await SetCompletionAsync(user.Client, initial.Days[0].Id, complete: true);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(completed)).Concluido);
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        var secondDay = before.Days[1].Id;
        _time.Now = FirstInstant.AddDays(2);
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            _failure.Arm(saveNumber);
            var service = scope.ServiceProvider.GetRequiredService<IPlanoBiblicoService>();
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.ConcluirDiaAsync(user.Id, secondDay));
            Assert.Equal(SaveFailure.Message, failure.Message);
        }

        AssertSameSchedule(before, await ReadScheduleAsync(user.Id, plan.Id));
        using var retry = await SetCompletionAsync(user.Client, secondDay, complete: true);
        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(retry)).Concluido);
    }

    private async Task<(HttpResponseMessage First, HttpResponseMessage Second)> RunInOrderAsync(
        Func<Task<HttpResponseMessage>> sendFirst, Func<Task<HttpResponseMessage>> sendSecond)
    {
        using var pause = _fixture.PauseNextCommit();
        var first = sendFirst();
        Task<HttpResponseMessage> second;
        try
        {
            var blocker = Assert.IsType<int>(await pause.Reached.Task.WaitAsync(Timeout));
            second = sendSecond();
            var waiter = await ContentTransactionFixture.WaitForBlockedOperationAsync(_app.Services, second, blocker);
            Assert.NotEqual(blocker, waiter);
        }
        finally
        {
            pause.Dispose();
        }

        var responses = await Task.WhenAll(first, second).WaitAsync(Timeout);
        return (responses[0], responses[1]);
    }

    private async Task<PlanoBiblicoResponse> SeedPlanAsync(HttpClient client, DateOnly start)
    {
        await SeedBibleBaseAsync();
        using var response = await CreateAsync(client, start);
        return await ReadDataAsync<PlanoBiblicoResponse>(response);
    }

    private async Task SeedBibleBaseAsync()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!await db.BaseBiblica.AnyAsync())
        {
            await new BaseBiblicaV2Importer(db).ImportAsync(BiblePlanGenerationTests.FindRepositoryFile(
                "docs/examples/base-biblica-capitulos-com-versiculos.v2.json"));
        }
    }

    private async Task<TestUser> RegisterAsync()
    {
        var client = _app.CreateClient();
        var email = $"bible-race-{Guid.NewGuid():N}@tests.local";
        await EnsureCsrfAsync(client);
        using var register = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Usuário teste", email, Password));
        register.EnsureSuccessStatusCode();
        await EnsureCsrfAsync(client);
        using var me = await client.GetAsync("/api/auth/me");
        var account = await ReadDataAsync<JsonElement>(me);
        return new TestUser(client, account.GetProperty("id").GetGuid(), email);
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        var client = _app.CreateClient();
        await EnsureCsrfAsync(client);
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, Password));
        response.EnsureSuccessStatusCode();
        await EnsureCsrfAsync(client);
        return client;
    }

    private static async Task EnsureCsrfAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/csrf");
        var data = await ReadDataAsync<JsonElement>(response);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", data.GetProperty("token").GetString());
    }

    private static Task<HttpResponseMessage> CreateAsync(HttpClient client, DateOnly start) =>
        client.PostAsJsonAsync(Endpoint, new CriarPlanoBiblicoRequest("Plano concorrente", 0, 1, start));

    private static Task<HttpResponseMessage> AlterAsync(HttpClient client, ModoAlteracaoPlanoBiblico mode, Guid? expectedPlan = null) =>
        expectedPlan.HasValue
            ? client.PostAsJsonAsync($"{Endpoint}/alterar", new AlterarPlanoBiblicoRequest(0, 1, mode, expectedPlan))
            : client.PostAsJsonAsync($"{Endpoint}/alterar", new { duracaoAnos = 0, duracaoMeses = 1, modo = mode });

    private static string CalendarRoute(Guid planId) => $"{Endpoint}/{planId}/calendario";

    private static async Task<CalendarioSimulacaoResponse> SimulateAsync(HttpClient client, Guid planId)
    {
        using var response = await client.GetAsync($"{CalendarRoute(planId)}/simulacao");
        var simulation = await ReadDataAsync<CalendarioSimulacaoResponse>(response);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.True(simulation.TemAlteracoes);
        Assert.False(string.IsNullOrEmpty(simulation.TokenSimulacao));
        return simulation;
    }

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Guid planId, string token) =>
        client.PostAsJsonAsync($"{CalendarRoute(planId)}/reajustes", new ConfirmarReajusteRequest(token));

    private static Task<HttpResponseMessage> SetCompletionAsync(HttpClient client, Guid dayId, bool complete) =>
        client.PostAsync($"{Endpoint}/dias/{dayId}/{(complete ? "concluir" : "desmarcar")}", null);

    private static async Task<PosicaoBiblicaResponse> ReadPositionAsync(HttpClient client)
    {
        using var response = await client.GetAsync($"{Endpoint}/progresso/posicao-atual");
        return await ReadDataAsync<PosicaoBiblicaResponse>(response);
    }

    private static async Task<T> ReadDataAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"HTTP {(int)response.StatusCode}: {body}");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("data").Deserialize<T>(JsonOptions)!;
    }

    private async Task<List<PlanoBiblicoUsuario>> ReadPlansAsync(Guid userId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.PlanosBiblicosUsuario.AsNoTracking().Where(plan => plan.UsuarioId == userId).ToListAsync();
    }

    private async Task<ScheduleState> ReadScheduleAsync(Guid userId, Guid planId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var plan = await db.PlanosBiblicosUsuario.AsNoTracking().SingleAsync(item => item.Id == planId && item.UsuarioId == userId);
        var days = await db.PlanosBiblicosDias.AsNoTracking().Where(day => day.PlanoBiblicoUsuarioId == planId)
            .OrderBy(day => day.DiaNumero)
            .Select(day => new ScheduledDay(day.Id, day.DataPrevista, day.AtualizadoEm)).ToArrayAsync();
        var progress = await db.ProgressosLeitura.AsNoTracking().Where(item =>
                item.UsuarioId == userId && item.PlanoBiblicoDia.PlanoBiblicoUsuarioId == planId)
            .OrderBy(item => item.PlanoBiblicoDia.DiaNumero)
            .Select(item => new ProgressState(item.Id, item.PlanoBiblicoDiaId, item.Concluido,
                item.ConcluidoEm, item.CriadoEm, item.AtualizadoEm)).ToArrayAsync();
        var position = await db.PosicoesBiblicasUsuario.AsNoTracking().Where(item => item.UsuarioId == userId)
            .Select(item => new PositionState(item.Id, item.UltimaOrdemConcluida, item.UltimaBaseBiblicaConcluidaId, item.AtualizadoEm))
            .SingleOrDefaultAsync();
        return new ScheduleState(plan.DataInicio, plan.DataFimPrevista, plan.AtualizadoEm, days, progress, position);
    }

    private static void AssertSameSchedule(ScheduleState before, ScheduleState after)
    {
        Assert.Equal(before.Start, after.Start);
        Assert.Equal(before.End, after.End);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        Assert.Equal(before.Days, after.Days);
        Assert.Equal(before.Progress, after.Progress);
        Assert.Equal(before.Position, after.Position);
    }

    public void Dispose() => _app.Dispose();

    private sealed record TestUser(HttpClient Client, Guid Id, string Email) : IDisposable
    {
        public void Dispose() => Client.Dispose();
    }

    private sealed record ScheduledDay(Guid Id, DateOnly? Date, DateTime? UpdatedAt);
    private sealed record ProgressState(Guid Id, Guid DayId, bool Completed, DateTime? CompletedAt,
        DateTime CreatedAt, DateTime? UpdatedAt);
    private sealed record PositionState(Guid Id, int Order, Guid? ChapterId, DateTime UpdatedAt);
    private sealed record ScheduleState(DateOnly Start, DateOnly End, DateTime? UpdatedAt, ScheduledDay[] Days,
        ProgressState[] Progress, PositionState? Position);

    private sealed class MutableTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = FirstInstant;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class SaveFailure : SaveChangesInterceptor
    {
        public const string Message = "Falha controlada após gravação do plano.";
        private int _remaining;
        private int _positiveSaves;

        public int PositiveSaves => Volatile.Read(ref _positiveSaves);

        public void Arm(int saveNumber) => _remaining = saveNumber;

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (result > 0)
            {
                Interlocked.Increment(ref _positiveSaves);
            }

            if (result > 0 && _remaining > 0 && --_remaining == 0)
            {
                throw new InvalidOperationException(Message);
            }

            return ValueTask.FromResult(result);
        }
    }
}
