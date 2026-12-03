using ServicoPalavra.Domain.Entities;

namespace ServicoPalavra.Application.PlanosBiblicos;

public sealed record PlanoBiblicoCalendarState(PlanoBiblicoUsuario Plano, IReadOnlyList<PlanoBiblicoCalendarDay> Dias);

public sealed record PlanoBiblicoCalendarDay(PlanoBiblicoDia Dia, ProgressoLeitura? Progresso)
{
    public bool Concluido => Progresso?.Concluido == true;
}
