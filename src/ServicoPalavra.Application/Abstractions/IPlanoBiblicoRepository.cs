using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Application.PlanosBiblicos;

namespace ServicoPalavra.Application.Abstractions;

public interface IPlanoBiblicoRepository
{
    Task<T> ReadSnapshotAsync<T>(Func<Task<T>> read, CancellationToken cancellationToken);
    Task LockUsuarioAsync(Guid usuarioId, CancellationToken cancellationToken = default);
    Task<PlanoBiblicoUsuario?> GetAtivoForUpdateAsync(Guid usuarioId, CancellationToken cancellationToken = default);
    Task<(PlanoBiblicoUsuario Plano, int DiasEmAtraso)?> GetAtivoComAtrasosAsync(Guid usuarioId, DateOnly today, CancellationToken cancellationToken);
    Task<PlanoBiblicoUsuario?> GetByIdAsync(Guid id, Guid usuarioId, CancellationToken cancellationToken = default);
    Task<PlanoBiblicoCalendarState?> GetCalendarAsync(Guid planoId, Guid usuarioId, bool forUpdate, CancellationToken cancellationToken);
    Task<PlanoBiblicoCalendarSnapshot?> GetCalendarSnapshotAsync(Guid planoId, Guid usuarioId, CancellationToken cancellationToken);
    Task<IReadOnlyList<PlanoBiblicoDiaResponse>> ListDiaResponsesAsync(Guid planoId, Guid usuarioId, CancellationToken cancellationToken = default);
    Task<(int Total, int Concluidos, int Sequencia, PlanoBiblicoDiaResponse? Proxima, IReadOnlyList<PlanoBiblicoDiaResponse> Primeiros)> GetResumoDiasAsync(
        Guid planoId, Guid usuarioId, CancellationToken cancellationToken = default);
    Task<PlanoBiblicoDiaResponse?> GetDiaResponseAsync(Guid diaId, Guid usuarioId, CancellationToken cancellationToken = default);
    Task<PlanoBiblicoDia?> GetDiaAsync(Guid diaId, Guid usuarioId, CancellationToken cancellationToken = default);
    Task<PosicaoBiblicaUsuario?> GetPosicaoAsync(Guid usuarioId, CancellationToken cancellationToken = default);
    Task<(int Ordem, Guid? BaseBiblicaId)> GetUltimaPosicaoConcluidaAsync(Guid usuarioId, CancellationToken cancellationToken = default);
    Task<PlanoBiblicoConclusoes> GetConclusoesAsync(Guid usuarioId, IReadOnlyList<Guid> planoIds, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BaseBiblica>> ListBaseAsync(int ordemInicio, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BaseBiblica>> ListBaseAtivaAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PlanoBiblicoUsuario>> ListHistoricoAsync(Guid usuarioId, CancellationToken cancellationToken = default);
    Task<ProgressoLeitura?> GetProgressoLeituraAsync(Guid usuarioId, Guid diaId, CancellationToken cancellationToken = default);
    Task InsertPlanAsync(PlanoBiblicoUsuario plano, CancellationToken cancellationToken);
    void Add(ProgressoLeitura progresso);
    void Add(PosicaoBiblicaUsuario posicao);
}
