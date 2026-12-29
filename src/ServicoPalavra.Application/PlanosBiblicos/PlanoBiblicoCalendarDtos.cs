using System.ComponentModel.DataAnnotations;

namespace ServicoPalavra.Application.PlanosBiblicos;

public sealed record CalendarioDiagnosticoResponse(
    int PendenciasSemData,
    int DatasPendentesDuplicadas,
    int DatasEmColisaoComHistorico,
    bool PrevisaoFimDivergente);

public sealed record CalendarioSituacaoResponse(
    Guid PlanoId,
    DateOnly Hoje,
    int DiasEmAtraso,
    int LeiturasPendentes,
    DateOnly DataFimPrevista,
    bool PodeSimular,
    CalendarioDiagnosticoResponse Diagnostico);

public sealed record CalendarioSimulacaoResponse(
    CalendarioSituacaoResponse Situacao,
    DateOnly DataFimEstimada,
    string? TokenSimulacao)
{
    public bool TemAlteracoes => Situacao.PodeSimular;
}

public sealed record ConfirmarReajusteRequest(
    [Required, StringLength(2048)] string TokenSimulacao);

public sealed record CalendarioReajusteResponse(Guid PlanoId, DateOnly DataFimPrevista, int DiasReajustados);
