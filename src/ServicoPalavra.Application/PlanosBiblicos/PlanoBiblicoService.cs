using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.Common;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;

namespace ServicoPalavra.Application.PlanosBiblicos;

public sealed class PlanoBiblicoService : IPlanoBiblicoService
{
    private readonly IPlanoBiblicoRepository _planos;
    private readonly IBiblePlanGeneratorService _generator;
    private readonly ICalendarClock _clock;
    private readonly IUnitOfWork _unitOfWork;
    private readonly PlanoBiblicoTransaction _transaction;

    public PlanoBiblicoService(
        IPlanoBiblicoRepository planos,
        IBiblePlanGeneratorService generator,
        ICalendarClock clock,
        IUnitOfWork unitOfWork,
        PlanoBiblicoTransaction transaction)
    {
        _planos = planos;
        _generator = generator;
        _clock = clock;
        _unitOfWork = unitOfWork;
        _transaction = transaction;
    }

    public async Task<PlanoBiblicoResponse?> GetAtivoAsync(Guid usuarioId, CancellationToken cancellationToken = default)
    {
        var today = _clock.GetCurrent().Today;
        var ativo = await _planos.GetAtivoComAtrasosAsync(usuarioId, today, cancellationToken);
        return ativo is { } result
            ? ToResponse(result.Plano) with { CalendarioAtrasos = new(today, result.DiasEmAtraso) }
            : null;
    }

    public Task<PlanoBiblicoCronogramaResponse?> GetCronogramaAtivoAsync(Guid usuarioId, CancellationToken cancellationToken = default) =>
        _planos.ReadSnapshotAsync<PlanoBiblicoCronogramaResponse?>(async () =>
        {
            var plano = await GetAtivoAsync(usuarioId, cancellationToken);
            if (plano is null) return null;
            var dias = await _planos.ListDiaResponsesAsync(plano.Id, usuarioId, cancellationToken);
            return new(plano, dias);
        }, cancellationToken);

    public Task<PlanoBiblicoResumoResponse?> GetResumoAtivoAsync(Guid usuarioId, CancellationToken cancellationToken = default) =>
        _planos.ReadSnapshotAsync<PlanoBiblicoResumoResponse?>(async () =>
        {
            var plano = await GetAtivoAsync(usuarioId, cancellationToken);
            if (plano is null) return null;
            var resumo = await _planos.GetResumoDiasAsync(plano.Id, usuarioId, cancellationToken);
            return new(plano, resumo.Total, resumo.Concluidos, resumo.Sequencia, resumo.Proxima, resumo.Primeiros);
        }, cancellationToken);

    public Task<PlanoBiblicoResponse> CriarAsync(Guid usuarioId, CriarPlanoBiblicoRequest request, CancellationToken cancellationToken = default)
    {
        var instant = _clock.GetCurrent();
        return _transaction.ExecuteAsync(usuarioId, async () =>
        {
            var ativo = await _planos.GetAtivoForUpdateAsync(usuarioId, cancellationToken);
            if (ativo is not null)
            {
                throw new AppException("Usuario ja possui plano biblico ativo.");
            }

            var plano = await _generator.GenerateAsync(
                usuarioId, request.Nome, request.DuracaoAnos, request.DuracaoMeses, request.DataInicio ?? instant.Today,
                ModoCriacaoPlanoBiblico.NovoDoInicio, PlanoBiblicoConclusoes.Empty, null, instant.UtcNow.UtcDateTime, cancellationToken);
            _planos.Add(plano);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return ToResponse(plano);
        }, cancellationToken);
    }

    public Task<PlanoBiblicoResponse> AlterarAsync(Guid usuarioId, AlterarPlanoBiblicoRequest request, CancellationToken cancellationToken = default)
    {
        var instant = _clock.GetCurrent();
        return _transaction.ExecuteAsync(usuarioId, async () =>
        {
            var planoAtual = await _planos.GetAtivoForUpdateAsync(usuarioId, cancellationToken)
                ?? throw new AppException("Plano biblico ativo nao encontrado.", 404);
            if (request.PlanoAtivoId is { } esperado && esperado != planoAtual.Id)
            {
                throw new AppException("O plano biblico ativo foi alterado. Recarregue o plano antes de continuar.", 409);
            }

            var continuar = request.Modo == ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei;
            var conclusoes = continuar
                ? await GetConclusoesDoCicloAsync(planoAtual, cancellationToken)
                : PlanoBiblicoConclusoes.Empty;
            var modo = continuar ? ModoCriacaoPlanoBiblico.Continuacao : ModoCriacaoPlanoBiblico.Reinicio;
            var novoPlano = await _generator.GenerateAsync(
                usuarioId, planoAtual.Nome, request.DuracaoAnos, request.DuracaoMeses, instant.Today,
                modo, conclusoes, planoAtual.Id, instant.UtcNow.UtcDateTime, cancellationToken);

            planoAtual.Ativo = false;
            planoAtual.Status = StatusPlanoBiblico.Substituido;
            planoAtual.AtualizadoEm = instant.UtcNow.UtcDateTime;

            var posicao = await _planos.GetPosicaoAsync(usuarioId, cancellationToken);
            if (posicao is not null && (posicao.UltimaOrdemConcluida != 0 || posicao.UltimaBaseBiblicaConcluidaId is not null))
            {
                posicao.UltimaOrdemConcluida = 0;
                posicao.UltimaBaseBiblicaConcluidaId = null;
                posicao.AtualizadoEm = instant.UtcNow.UtcDateTime;
            }

            _planos.Add(novoPlano);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return ToResponse(novoPlano);
        }, cancellationToken);
    }

    private async Task<PlanoBiblicoConclusoes> GetConclusoesDoCicloAsync(PlanoBiblicoUsuario plano, CancellationToken cancellationToken)
    {
        var planoIds = new List<Guid> { plano.Id };
        if (ContinuaCicloAnterior(plano) && plano.PlanoOrigemId.HasValue)
        {
            var historico = await _planos.ListHistoricoAsync(plano.UsuarioId, cancellationToken);
            var porId = historico.ToDictionary(x => x.Id);
            porId.Remove(plano.Id);
            while (ContinuaCicloAnterior(plano) && plano.PlanoOrigemId is { } origemId &&
                porId.Remove(origemId, out var origem))
            {
                planoIds.Add(origemId);
                plano = origem;
            }
        }

        return await _planos.GetConclusoesAsync(plano.UsuarioId, planoIds, cancellationToken);
    }

    private static bool ContinuaCicloAnterior(PlanoBiblicoUsuario plano) =>
        plano.ModoCriacao is ModoCriacaoPlanoBiblico.Continuacao or ModoCriacaoPlanoBiblico.AjusteDeDuracao;

    public async Task<PlanoBiblicoResponse> GetAsync(Guid usuarioId, Guid planoId, CancellationToken cancellationToken = default) =>
        ToResponse(await _planos.GetByIdAsync(planoId, usuarioId, cancellationToken)
            ?? throw new AppException("Plano biblico nao encontrado.", 404));

    public async Task<IReadOnlyList<PlanoBiblicoResponse>> GetHistoricoAsync(Guid usuarioId, CancellationToken cancellationToken = default) =>
        (await _planos.ListHistoricoAsync(usuarioId, cancellationToken)).Select(ToResponse).ToList();

    public Task<IReadOnlyList<PlanoBiblicoDiaResponse>> ListDiasAsync(Guid usuarioId, Guid planoId, CancellationToken cancellationToken = default) =>
        _planos.ListDiaResponsesAsync(planoId, usuarioId, cancellationToken);

    public async Task<PosicaoBiblicaResponse> GetPosicaoAtualAsync(Guid usuarioId, CancellationToken cancellationToken = default)
    {
        var posicao = await _planos.GetUltimaPosicaoConcluidaAsync(usuarioId, cancellationToken);
        return new PosicaoBiblicaResponse(posicao.Ordem, posicao.BaseBiblicaId);
    }

    public Task<PlanoBiblicoDiaResponse> ConcluirDiaAsync(Guid usuarioId, Guid diaId, CancellationToken cancellationToken = default) =>
        AlterarConclusaoDiaAsync(usuarioId, diaId, concluido: true, cancellationToken);

    public Task<PlanoBiblicoDiaResponse> DesmarcarDiaAsync(Guid usuarioId, Guid diaId, CancellationToken cancellationToken = default) =>
        AlterarConclusaoDiaAsync(usuarioId, diaId, concluido: false, cancellationToken);

    private Task<PlanoBiblicoDiaResponse> AlterarConclusaoDiaAsync(Guid usuarioId, Guid diaId, bool concluido, CancellationToken cancellationToken)
    {
        var instant = _clock.GetCurrent();
        var now = instant.UtcNow.UtcDateTime;

        return _transaction.ExecuteAsync(usuarioId, async () =>
        {
            var dia = await _planos.GetDiaAsync(diaId, usuarioId, cancellationToken)
                ?? throw new AppException("Dia do plano nao encontrado.", 404);
            if (!dia.PlanoBiblicoUsuario.Ativo || dia.PlanoBiblicoUsuario.Status != StatusPlanoBiblico.Ativo)
            {
                throw new AppException("O plano biblico permite apenas consulta historica.", 409);
            }

            var progresso = await _planos.GetProgressoLeituraAsync(usuarioId, dia.Id, cancellationToken);

            if ((progresso?.Concluido ?? false) != concluido)
            {
                if (progresso is null)
                {
                    _planos.Add(new ProgressoLeitura
                    {
                        Id = Guid.NewGuid(),
                        UsuarioId = usuarioId,
                        PlanoBiblicoDiaId = dia.Id,
                        Concluido = true,
                        ConcluidoEm = now,
                        CriadoEm = now
                    });
                }
                else
                {
                    progresso.Concluido = concluido;
                    progresso.ConcluidoEm = concluido ? now : null;
                    progresso.AtualizadoEm = now;
                }

                await _unitOfWork.SaveChangesAsync(cancellationToken);
                await RecalcularPosicaoBiblicaAsync(usuarioId, now, cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }

            return await _planos.GetDiaResponseAsync(diaId, usuarioId, cancellationToken)
                ?? throw new AppException("Dia do plano nao encontrado.", 404);
        }, cancellationToken);
    }

    private async Task RecalcularPosicaoBiblicaAsync(Guid usuarioId, DateTime now, CancellationToken cancellationToken)
    {
        var ultimaPosicao = await _planos.GetUltimaPosicaoConcluidaAsync(usuarioId, cancellationToken);
        var posicao = await _planos.GetPosicaoAsync(usuarioId, cancellationToken);

        if (posicao is null)
        {
            _planos.Add(new PosicaoBiblicaUsuario
            {
                Id = Guid.NewGuid(),
                UsuarioId = usuarioId,
                UltimaOrdemConcluida = ultimaPosicao.Ordem,
                UltimaBaseBiblicaConcluidaId = ultimaPosicao.BaseBiblicaId,
                AtualizadoEm = now
            });

            return;
        }

        posicao.UltimaOrdemConcluida = ultimaPosicao.Ordem;
        posicao.UltimaBaseBiblicaConcluidaId = ultimaPosicao.BaseBiblicaId;
        posicao.AtualizadoEm = now;
    }

    private static PlanoBiblicoResponse ToResponse(PlanoBiblicoUsuario plano) =>
        new(plano.Id, plano.Nome, plano.DuracaoDias, plano.DuracaoAnos, plano.DuracaoMeses, plano.DataInicio, plano.DataFimPrevista, plano.Status.ToString(), plano.OrdemInicio, plano.OrdemFim, plano.ModoCriacao.ToString());
}
