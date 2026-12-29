using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;
using ServicoPalavra.Infrastructure.Persistence;

namespace ServicoPalavra.IntegrationTests;

public sealed class DashboardPerformanceTests : IClassFixture<SecurityWebApplicationFactory>
{
    private readonly SecurityWebApplicationFactory _factory;

    public DashboardPerformanceTests(SecurityWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Dashboard_without_active_plan_uses_four_read_commands_plus_session_validation()
    {
        var (client, _) = await RegisterUserAsync();

        _factory.DashboardCommandCounter.Reset();

        var response = await client.GetAsync("/api/dashboard/me");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5, _factory.DashboardCommandCounter.Count);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    [InlineData(-5, true)]
    public async Task Dashboard_with_an_active_plan_uses_four_read_commands_plus_session_validation(int daysFromToday, bool complete)
    {
        var (client, userId) = await RegisterUserAsync();
        var planId = Guid.NewGuid();
        var dayId = Guid.NewGuid();
        DateOnly scheduledDate;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var today = scope.ServiceProvider.GetRequiredService<ICalendarClock>().GetCurrent().Today;
            scheduledDate = today.AddDays(daysFromToday);
            db.PlanosBiblicosUsuario.Add(new PlanoBiblicoUsuario
            {
                Id = planId,
                UsuarioId = userId,
                Nome = "Plano performance",
                DuracaoDias = 1,
                DataInicio = scheduledDate,
                DataFimPrevista = scheduledDate,
                ModoCriacao = ModoCriacaoPlanoBiblico.NovoDoInicio,
                Ativo = true,
                Status = StatusPlanoBiblico.Ativo,
                CriadoEm = DateTime.UtcNow
            });
            db.PlanosBiblicosDias.Add(new PlanoBiblicoDia
            {
                Id = dayId,
                PlanoBiblicoUsuarioId = planId,
                DiaNumero = 1,
                MesNumero = 1,
                DataPrevista = scheduledDate,
                LeiturasTexto = "Evangelho de Joao 1",
                CriadoEm = DateTime.UtcNow
            });
            if (complete)
            {
                db.ProgressosLeitura.Add(new ProgressoLeitura
                {
                    Id = Guid.NewGuid(),
                    UsuarioId = userId,
                    PlanoBiblicoDiaId = dayId,
                    Concluido = true,
                    ConcluidoEm = DateTime.UtcNow,
                    CriadoEm = DateTime.UtcNow
                });
            }
            await db.SaveChangesAsync();
        }

        _factory.DashboardCommandCounter.Reset();

        var response = await client.GetAsync("/api/dashboard/me");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5, _factory.DashboardCommandCounter.Count);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = document.RootElement.GetProperty("data");
        Assert.Equal(planId, data.GetProperty("planoBiblicoAtivo").GetProperty("id").GetGuid());
        var atrasos = data.GetProperty("planoBiblicoAtivo").GetProperty("calendarioAtrasos");
        Assert.Equal(scheduledDate.AddDays(-daysFromToday), atrasos.GetProperty("hoje").Deserialize<DateOnly>());
        Assert.Equal(daysFromToday < 0 && !complete ? 1 : 0, atrasos.GetProperty("diasEmAtraso").GetInt32());
        var leitura = data.GetProperty("leituraHoje");
        if (complete)
        {
            Assert.Equal(JsonValueKind.Null, leitura.ValueKind);
        }
        else
        {
            Assert.Equal(1, leitura.GetProperty("diaNumero").GetInt32());
            Assert.Equal(scheduledDate, leitura.GetProperty("dataPrevista").Deserialize<DateOnly>());
        }
    }

    private async Task<(HttpClient Client, Guid UserId)> RegisterUserAsync()
    {
        var client = _factory.CreateClient();
        await EnsureCsrfAsync(client);
        var email = $"dashboard-{Guid.NewGuid():N}@tests.local";

        var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("Dashboard Performance", email, "StrongPass123"));
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var userId = document.RootElement
            .GetProperty("data")
            .GetProperty("usuario")
            .GetProperty("id")
            .GetGuid();

        return (client, userId);
    }

    [Fact]
    public async Task Dashboard_next_reading_ignores_other_users_progress_and_advances_after_completion()
    {
        var (client, userId) = await RegisterUserAsync();
        var (_, otherId) = await RegisterUserAsync();
        var planId = Guid.NewGuid();
        var firstDay = Guid.NewGuid();
        var secondDay = Guid.NewGuid();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var today = scope.ServiceProvider.GetRequiredService<ICalendarClock>().GetCurrent().Today;
            db.PlanosBiblicosUsuario.Add(new PlanoBiblicoUsuario
            {
                Id = planId, UsuarioId = userId, Nome = "Plano isolamento", DuracaoDias = 2,
                DataInicio = today, DataFimPrevista = today.AddDays(1),
                ModoCriacao = ModoCriacaoPlanoBiblico.NovoDoInicio,
                Ativo = true, Status = StatusPlanoBiblico.Ativo, CriadoEm = DateTime.UtcNow
            });
            foreach (var (id, number) in new[] { (firstDay, 1), (secondDay, 2) })
                db.PlanosBiblicosDias.Add(new PlanoBiblicoDia
                {
                    Id = id, PlanoBiblicoUsuarioId = planId, DiaNumero = number, MesNumero = 1,
                    DataPrevista = today.AddDays(number - 1), CriadoEm = DateTime.UtcNow
                });
            db.ProgressosLeitura.Add(new ProgressoLeitura
            {
                Id = Guid.NewGuid(), UsuarioId = otherId, PlanoBiblicoDiaId = firstDay,
                Concluido = true, ConcluidoEm = DateTime.UtcNow, CriadoEm = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        async Task<Guid> ReadNextAsync()
        {
            using var response = await client.GetAsync("/api/dashboard/me");
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.GetProperty("data").GetProperty("leituraHoje").GetProperty("diaId").GetGuid();
        }

        Assert.Equal(firstDay, await ReadNextAsync());
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.ProgressosLeitura.Add(new ProgressoLeitura
            {
                Id = Guid.NewGuid(), UsuarioId = userId, PlanoBiblicoDiaId = firstDay,
                Concluido = true, ConcluidoEm = DateTime.UtcNow, CriadoEm = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
        Assert.Equal(secondDay, await ReadNextAsync());
    }

    private static async Task EnsureCsrfAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/auth/csrf");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = document.RootElement.GetProperty("data").GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
    }
}
