using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.Common;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;

namespace ServicoPalavra.Application.PlanosBiblicos;

public sealed class PlanoBiblicoService : IPlanoBiblicoService
{
    private readonly IPlanoBiblicoRepository _planos;
    private readonly IBiblePlanGeneratorService _generator;
    private readonly IPlanoBiblicoCalendarService _calendar;
    private readonly ICalendarClock _clock;
    private readonly IUnitOfWork _unitOfWork;
    private readonly PlanoBiblicoTransaction _transaction;

    public PlanoBiblicoService(
        IPlanoBiblicoRepository planos,
        IBiblePlanGeneratorService generator,
        IPlanoBiblicoCalendarService calendar,
        ICalendarClock clock,
        IUnitOfWork unitOfWork,
        PlanoBiblicoTransaction transaction)
    {
        _planos = planos;
        _generator = generator;
        _calendar = calendar;
        _clock = clock;
        _unitOfWork = unitOfWork;
        _transaction = transaction;
    }

    public Task<PlanoBiblicoResponse?> GetAtivoAsync(Guid usuarioId, CancellationToken cancellationToken = default)
    {
        var instant = _clock.GetCurrent();
        return _transaction.ExecuteAsync<PlanoBiblicoResponse?>(usuarioId, async () =>
        {
            var plano = await _planos.GetAtivoAsync(usuarioId, cancellationToken);
            if (plano is null)
            {
                return null;
            }

            await _calendar.RealignForReadAsync(usuarioId, plano.Id, instant, cancellationToken);
            return ToResponse(plano);
        }, cancellationToken);
    }

    public Task<PlanoBiblicoResponse> CriarAsync(Guid usuarioId, CriarPlanoBiblicoRequest request, CancellationToken cancellationToken = default)
    {
        var instant = _clock.GetCurrent();
        return _transaction.ExecuteAsync(usuarioId, async () =>
        {
            var ativo = await _planos.GetAtivoAsync(usuarioId, cancellationToken);
            if (ativo is not null)
            {
                throw new AppException("Usuario ja possui plano biblico ativo.");
            }

            var plano = await _generator.GenerateAsync(
                usuarioId, request.Nome, request.DuracaoAnos, request.DuracaoMeses, request.DataInicio ?? instant.Today,
                ModoCriacaoPlanoBiblico.NovoDoInicio, 1, null, instant.UtcNow.UtcDateTime, cancellationToken);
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
            var planoAtual = await _planos.GetAtivoAsync(usuarioId, cancellationToken)
                ?? throw new AppException("Plano biblico ativo nao encontrado.", 404);
            var posicao = await _planos.GetPosicaoAsync(usuarioId, cancellationToken);
            var continuar = request.Modo == ModoAlteracaoPlanoBiblico.ContinuarDeOndeParei;
            var ordemInicio = continuar ? (posicao?.UltimaOrdemConcluida ?? 0) + 1 : 1;
            var modo = continuar ? ModoCriacaoPlanoBiblico.Continuacao : ModoCriacaoPlanoBiblico.Reinicio;
            var novoPlano = await _generator.GenerateAsync(
                usuarioId, planoAtual.Nome, request.DuracaoAnos, request.DuracaoMeses, instant.Today,
                modo, ordemInicio, planoAtual.Id, instant.UtcNow.UtcDateTime, cancellationToken);

            planoAtual.Ativo = false;
            planoAtual.Status = StatusPlanoBiblico.Substituido;
            planoAtual.AtualizadoEm = instant.UtcNow.UtcDateTime;

            _planos.Add(novoPlano);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return ToResponse(novoPlano);
        }, cancellationToken);
    }

    public Task<PlanoBiblicoResponse> GetAsync(Guid usuarioId, Guid planoId, CancellationToken cancellationToken = default)
    {
        var instant = _clock.GetCurrent();
        return _transaction.ExecuteAsync(usuarioId, async () =>
        {
            await _calendar.RealignForReadAsync(usuarioId, planoId, instant, cancellationToken);
            return ToResponse(await _planos.GetByIdAsync(planoId, usuarioId, cancellationToken)
                ?? throw new AppException("Plano biblico nao encontrado.", 404));
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<PlanoBiblicoResponse>> GetHistoricoAsync(Guid usuarioId, CancellationToken cancellationToken = default) =>
        (await _planos.ListHistoricoAsync(usuarioId, cancellationToken)).Select(ToResponse).ToList();

    public Task<IReadOnlyList<PlanoBiblicoDiaResponse>> ListDiasAsync(Guid usuarioId, Guid planoId, CancellationToken cancellationToken = default)
    {
        var instant = _clock.GetCurrent();
        return _transaction.ExecuteAsync(usuarioId, async () =>
        {
            await _calendar.RealignForReadAsync(usuarioId, planoId, instant, cancellationToken);
            return await _planos.ListDiaResponsesAsync(planoId, usuarioId, cancellationToken);
        }, cancellationToken);
    }

    public async Task<PosicaoBiblicaResponse> GetPosicaoAtualAsync(Guid usuarioId, CancellationToken cancellationToken = default)
    {
        var posicao = await _planos.GetPosicaoAsync(usuarioId, cancellationToken);
        return new PosicaoBiblicaResponse(posicao?.UltimaOrdemConcluida ?? 0, posicao?.UltimaBaseBiblicaConcluidaId);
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

                if (concluido)
                {
                    await _calendar.RealignAfterCompletionAsync(usuarioId, dia.PlanoBiblicoUsuarioId, instant, cancellationToken);
                }
                else
                {
                    await _calendar.RealignAfterReopenAsync(usuarioId, dia.PlanoBiblicoUsuarioId, instant, cancellationToken);
                }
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
