using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;

namespace ServicoPalavra.Application.PlanosBiblicos;

public sealed record PlanoBiblicoCalendarState(PlanoBiblicoUsuario Plano, IReadOnlyList<PlanoBiblicoCalendarDay> Dias);

public sealed record PlanoBiblicoCalendarDay(PlanoBiblicoDia Dia, ProgressoLeitura? Progresso)
{
    public bool Concluido => Progresso?.Concluido == true;
}

// Dados necessários à projeção e à assinatura do calendário.
public sealed record PlanoBiblicoCalendarSnapshot(
    CalendarPlan Plano, IReadOnlyList<CalendarDay> Dias);

public sealed record CalendarPlan(
    Guid Id, DateOnly DataInicio, DateOnly DataFimPrevista, bool Ativo, StatusPlanoBiblico Status);

public sealed record CalendarDay(
    Guid Id, int DiaNumero, DateOnly? DataPrevista, CalendarProgress? Progresso)
{
    public bool Concluido => Progresso?.Concluido == true;
}

public sealed record CalendarProgress(
    Guid Id, bool Concluido, DateTime? ConcluidoEm, DateTime CriadoEm, DateTime? AtualizadoEm);
