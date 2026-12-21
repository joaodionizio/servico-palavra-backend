using System.Security.Cryptography;
using System.Text.Json;
using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.Common;
using ServicoPalavra.Domain.Enums;

namespace ServicoPalavra.Application.PlanosBiblicos;

public sealed class PlanoBiblicoCalendarService(
    IPlanoBiblicoRepository planos,
    IUnitOfWork unitOfWork,
    ICalendarClock clock,
    PlanoBiblicoTransaction transaction,
    ICalendarSimulationProtector protector) : IPlanoBiblicoCalendarService
{
    public async Task<CalendarioSituacaoResponse> GetSituacaoAsync(
        Guid usuarioId, Guid planoId, CancellationToken cancellationToken = default) =>
        (await ProjetarAsync(usuarioId, planoId, cancellationToken)).Proposta.Situacao;

    public async Task<CalendarioSimulacaoResponse> SimularAsync(
        Guid usuarioId, Guid planoId, CancellationToken cancellationToken = default)
    {
        var (state, proposta) = await ProjetarAsync(usuarioId, planoId, cancellationToken);
        string? token = null;
        if (proposta.Situacao.PodeSimular)
        {
            var simulation = new SimulationToken(usuarioId, planoId, proposta.Situacao.Hoje,
                Fingerprint(state, state.Plano.DataFimPrevista),
                Fingerprint(state, proposta.DataFim, proposta.DatasAlteradas), proposta.DatasAlteradas.Count);
            token = protector.Protect(JsonSerializer.Serialize(simulation));
        }

        return new CalendarioSimulacaoResponse(proposta.Situacao, proposta.DataFim, token);
    }

    public Task<CalendarioReajusteResponse> ConfirmarAsync(
        Guid usuarioId, Guid planoId, string token, CancellationToken cancellationToken = default) =>
        transaction.ExecuteAsync(usuarioId, async () =>
        {
            var state = await planos.GetCalendarAsync(planoId, usuarioId, forUpdate: true, cancellationToken)
                ?? throw PlanoNaoEncontrado();
            var instant = clock.GetCurrent();
            var payload = protector.Unprotect(token);
            var simulation = payload is null ? null : JsonSerializer.Deserialize<SimulationToken>(payload);
            if (simulation is null || simulation.UsuarioId != usuarioId || simulation.PlanoId != planoId ||
                simulation.Hoje != instant.Today || !IsActive(state))
            {
                throw SimulacaoObsoleta();
            }

            var plano = state.Plano;
            var current = Fingerprint(state, plano.DataFimPrevista);
            if (current == simulation.After)
            {
                // A proposta já foi aplicada. Devolve o mesmo resultado sem regravar as linhas.
                return new CalendarioReajusteResponse(planoId, plano.DataFimPrevista, simulation.DiasReajustados);
            }

            if (current != simulation.Before)
            {
                throw SimulacaoObsoleta();
            }

            var proposta = Calcular(state, instant.Today);
            if (!proposta.Situacao.PodeSimular ||
                Fingerprint(state, proposta.DataFim, proposta.DatasAlteradas) != simulation.After)
            {
                throw SimulacaoObsoleta();
            }

            var now = instant.UtcNow.UtcDateTime;
            foreach (var dia in state.Dias)
            {
                if (proposta.DatasAlteradas.TryGetValue(dia.Dia.Id, out var data))
                {
                    dia.Dia.DataPrevista = data;
                    dia.Dia.AtualizadoEm = now;
                }
            }

            plano.DataFimPrevista = proposta.DataFim;
            plano.AtualizadoEm = now;
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return new CalendarioReajusteResponse(planoId, proposta.DataFim, proposta.DatasAlteradas.Count);
        }, cancellationToken);

    private async Task<(PlanoBiblicoCalendarState State, Proposta Proposta)> ProjetarAsync(
        Guid usuarioId, Guid planoId, CancellationToken cancellationToken)
    {
        var today = clock.GetCurrent().Today;
        var state = await planos.GetCalendarAsync(planoId, usuarioId, forUpdate: false, cancellationToken);
        if (state is null || !IsActive(state))
        {
            throw PlanoNaoEncontrado();
        }

        return (state, Calcular(state, today));
    }

    private static Proposta Calcular(PlanoBiblicoCalendarState state, DateOnly today)
    {
        var plano = state.Plano;
        var pendentes = state.Dias.Where(x => !x.Concluido).Select(x => x.Dia).ToArray();
        var datasPendentes = pendentes.Select(x => x.DataPrevista).OfType<DateOnly>().ToArray();
        var historico = state.Dias.Where(x => x.Concluido).Select(x => x.Dia.DataPrevista).OfType<DateOnly>().ToHashSet();
        var previsaoDerivada = historico.Concat(datasPendentes).DefaultIfEmpty(plano.DataInicio).Max();
        var diagnostico = new CalendarioDiagnosticoResponse(
            pendentes.Length - datasPendentes.Length,
            datasPendentes.GroupBy(x => x).Count(x => x.Count() > 1),
            datasPendentes.Intersect(historico).Count(),
            previsaoDerivada != plano.DataFimPrevista);

        var alteracoes = new Dictionary<Guid, DateOnly>();
        var dataFim = plano.DataFimPrevista;
        if (pendentes.Length > 0)
        {
            var data = today;
            var datasOcupadas = historico;
            foreach (var dia in pendentes)
            {
                while (!datasOcupadas.Add(data))
                {
                    data = data.AddDays(1);
                }

                if (dia.DataPrevista != data)
                {
                    alteracoes.Add(dia.Id, data);
                }
            }

            dataFim = datasOcupadas.Max();
        }

        var situacao = new CalendarioSituacaoResponse(plano.Id, today,
            datasPendentes.Count(x => x < today), pendentes.Length, plano.DataFimPrevista,
            alteracoes.Count > 0 || dataFim != plano.DataFimPrevista, diagnostico);
        return new Proposta(situacao, dataFim, alteracoes);
    }

    private static string Fingerprint(
        PlanoBiblicoCalendarState state, DateOnly dataFim, IReadOnlyDictionary<Guid, DateOnly>? datasAlteradas = null)
    {
        var canonical = new
        {
            state.Plano.DataInicio,
            DataFim = dataFim,
            Dias = state.Dias.Select(x => new
            {
                x.Dia.Id,
                x.Dia.DiaNumero,
                DataPrevista = datasAlteradas is not null && datasAlteradas.TryGetValue(x.Dia.Id, out var data)
                    ? data : x.Dia.DataPrevista,
                Progresso = x.Progresso is null ? null : new
                {
                    x.Progresso.Id,
                    x.Progresso.Concluido,
                    ConcluidoEm = x.Progresso.ConcluidoEm?.Ticks,
                    CriadoEm = x.Progresso.CriadoEm.Ticks,
                    AtualizadoEm = x.Progresso.AtualizadoEm?.Ticks
                }
            })
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical)));
    }

    private static bool IsActive(PlanoBiblicoCalendarState state) => state.Plano.Ativo && state.Plano.Status == StatusPlanoBiblico.Ativo;

    private static AppException PlanoNaoEncontrado() => new("Plano biblico ativo nao encontrado.", 404);
    private static AppException SimulacaoObsoleta() => new("A simulacao do calendario esta desatualizada. Simule novamente antes de confirmar.", 409);

    private sealed record Proposta(CalendarioSituacaoResponse Situacao, DateOnly DataFim, Dictionary<Guid, DateOnly> DatasAlteradas);

    private sealed record SimulationToken(Guid UsuarioId, Guid PlanoId, DateOnly Hoje, string Before, string After, int DiasReajustados);
}
