using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;

namespace ServicoPalavra.Application.PlanosBiblicos;

public interface IBiblePlanGeneratorService
{
    Task<PlanoBiblicoUsuario> GenerateAsync(
        Guid usuarioId,
        string nome,
        int duracaoAnos,
        int duracaoMeses,
        DateOnly dataInicio,
        ModoCriacaoPlanoBiblico modo,
        PlanoBiblicoConclusoes conclusoes,
        Guid? planoOrigemId,
        DateTime criadoEmUtc,
        CancellationToken cancellationToken = default);
}
