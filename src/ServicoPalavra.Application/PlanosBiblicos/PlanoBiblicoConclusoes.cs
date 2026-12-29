using System.Collections.Frozen;

namespace ServicoPalavra.Application.PlanosBiblicos;

public readonly record struct OcorrenciaPastoral(int Ordem, Guid BaseBiblicaId);

public sealed record PlanoBiblicoConclusoes(IReadOnlySet<OcorrenciaPastoral> Capitulos, IReadOnlySet<int> Salmos)
{
    public static PlanoBiblicoConclusoes Empty { get; } = new(FrozenSet<OcorrenciaPastoral>.Empty, FrozenSet<int>.Empty);
}
