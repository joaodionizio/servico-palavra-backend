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
        Assert.NotNull(previous.Position);
        Assert.True(previous.Position!.Order > 0);
        Assert.Equal(previous.Position.Order + 1, successor.OrdemInicio);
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
        Assert.Equal(before.Position, previous.Position);
        var next = await ReadScheduleAsync(user.Id, successor.Id);
        Assert.Empty(next.Progress);
        Assert.Equal(successor.DataInicio, next.Days[0].Date);
        Assert.Equal(successor.DataFimPrevista, next.End);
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
        Assert.Equal(before.Days[0], after.Days[0]);
        Assert.Equal(Today.AddDays(1), after.Days[1].Date);
        Assert.Equal(Today.AddDays(29), after.End);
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
        Assert.Equal(before.Days[1], after.Days[1]);
        Assert.Equal(Today, after.Days[0].Date);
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

    [PostgreSqlFact]
    public async Task Completion_waits_for_day_list_repair_and_preserves_its_committed_date()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-4));
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        using var second = await LoginAsync(user.Email);
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => user.Client.GetAsync($"{Endpoint}/{plan.Id}/dias"),
            () => SetCompletionAsync(second, before.Days[0].Id, complete: true));
        using var days = firstResponse;
        using var completion = secondResponse;

        var repaired = (await ReadDataAsync<PlanoBiblicoDiaResponse[]>(days))[0];
        Assert.False(repaired.Concluido);
        Assert.Equal(Today, repaired.DataPrevista);
        Assert.Equal(repaired with { Concluido = true }, await ReadDataAsync<PlanoBiblicoDiaResponse>(completion));
        var persisted = await ReadScheduleAsync(user.Id, plan.Id);
        Assert.Equal(Today, persisted.Days[0].Date);
        Assert.Equal(Today.AddDays(1), persisted.Days[1].Date);
        Assert.Equal(FirstInstant.UtcDateTime, Assert.Single(persisted.Progress).CompletedAt);
    }

    [PostgreSqlFact]
    public async Task Dashboard_rechecks_overdue_calendar_after_waiting_for_completion()
    {
        using var user = await RegisterAsync();
        var plan = await SeedPlanAsync(user.Client, Today.AddDays(-4));
        var before = await ReadScheduleAsync(user.Id, plan.Id);
        using var second = await LoginAsync(user.Email);
        var (firstResponse, secondResponse) = await RunInOrderAsync(
            () => SetCompletionAsync(user.Client, before.Days[0].Id, complete: true),
            () => second.GetAsync("/api/dashboard/me"));
        using var completion = firstResponse;
        using var dashboard = secondResponse;

        Assert.True((await ReadDataAsync<PlanoBiblicoDiaResponse>(completion)).Concluido);
        var result = await ReadDataAsync<DashboardMeResponse>(dashboard);
        var persisted = await ReadScheduleAsync(user.Id, plan.Id);
        Assert.Equal(1, result.PlanoBiblicoAtivo!.DiasConcluidos);
        Assert.Equal(persisted.End, result.PlanoBiblicoAtivo.DataFimPrevista);
        Assert.Equal(persisted.Days[1].Id, result.LeituraHoje!.DiaId);
        Assert.Equal(Today.AddDays(1), result.LeituraHoje.DataPrevista);
        Assert.Equal(before.Days[0], persisted.Days[0]);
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
    public Task Failure_after_calendar_save_rolls_back_progress_position_and_calendar() => AssertRollbackAsync(saveNumber: 3);

    [PostgreSqlFact]
    public async Task Cancellation_before_commit_rolls_back_all_calendar_changes()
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
        Assert.True(db.Database.IsNpgsql());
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

    private static Task<HttpResponseMessage> SetCompletionAsync(HttpClient client, Guid dayId, bool complete) =>
        client.PostAsync($"{Endpoint}/dias/{dayId}/{(complete ? "concluir" : "desmarcar")}", null);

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

        public void Arm(int saveNumber) => _remaining = saveNumber;

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (result > 0 && _remaining > 0 && --_remaining == 0)
            {
                throw new InvalidOperationException(Message);
            }

            return ValueTask.FromResult(result);
        }
    }
}
