namespace ServicoPalavra.Application.PlanosBiblicos;

public interface IPlanoBiblicoCalendarService
{
    Task<CalendarioSituacaoResponse> GetSituacaoAsync(Guid usuarioId, Guid planoId, CancellationToken cancellationToken = default);
    Task<CalendarioSimulacaoResponse> SimularAsync(Guid usuarioId, Guid planoId, CancellationToken cancellationToken = default);
    Task<CalendarioReajusteResponse> ConfirmarAsync(Guid usuarioId, Guid planoId, string token, CancellationToken cancellationToken = default);
}
