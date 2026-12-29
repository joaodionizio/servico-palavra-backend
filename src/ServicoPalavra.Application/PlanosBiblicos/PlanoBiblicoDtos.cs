namespace ServicoPalavra.Application.PlanosBiblicos;

public enum ModoAlteracaoPlanoBiblico
{
    ContinuarDeOndeParei = 1,
    RecomecarDoInicio = 2
}

public sealed record CriarPlanoBiblicoRequest(string Nome, int DuracaoAnos, int DuracaoMeses, DateOnly? DataInicio = null);
public sealed record AlterarPlanoBiblicoRequest(int DuracaoAnos, int DuracaoMeses, ModoAlteracaoPlanoBiblico Modo, Guid? PlanoAtivoId = null);
public sealed record CalendarioAtrasosResumoResponse(DateOnly Hoje, int DiasEmAtraso);
public sealed record PlanoBiblicoResponse(Guid Id, string Nome, int DuracaoDias, int DuracaoAnos, int DuracaoMeses, DateOnly DataInicio, DateOnly DataFimPrevista, string Status, int OrdemInicio, int? OrdemFim, string ModoCriacao)
{
    public CalendarioAtrasosResumoResponse? CalendarioAtrasos { get; init; }
}
public sealed record PlanoBiblicoDiaResponse(Guid Id, int DiaNumero, int MesNumero, DateOnly? DataPrevista, string? LeiturasTexto, int? SalmoNumero, bool Concluido);
public sealed record PlanoBiblicoCronogramaResponse(PlanoBiblicoResponse Plano, IReadOnlyList<PlanoBiblicoDiaResponse> Dias);
public sealed record PlanoBiblicoResumoResponse(
    PlanoBiblicoResponse Plano, int TotalDias, int DiasConcluidos, int Sequencia,
    PlanoBiblicoDiaResponse? ProximaLeitura, IReadOnlyList<PlanoBiblicoDiaResponse> PrimeirosDias);
public sealed record PosicaoBiblicaResponse(int UltimaOrdemConcluida, Guid? UltimaBaseBiblicaConcluidaId);
