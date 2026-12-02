using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.PlanosBiblicos;

namespace ServicoPalavra.Application.Dashboard;

public sealed class DashboardService : IDashboardService
{
    private readonly IDashboardReadRepository _dashboard;
    private readonly IPlanoBiblicoCalendarService _calendar;
    private readonly ICalendarClock _clock;
    private readonly PlanoBiblicoTransaction _transaction;

    public DashboardService(
        IDashboardReadRepository dashboard,
        IPlanoBiblicoCalendarService calendar,
        ICalendarClock clock,
        PlanoBiblicoTransaction transaction)
    {
        _dashboard = dashboard;
        _calendar = calendar;
        _clock = clock;
        _transaction = transaction;
    }

    public async Task<DashboardMeResponse> GetMeAsync(Guid usuarioId, CancellationToken cancellationToken = default)
    {
        var instant = _clock.GetCurrent();
        var result = await _dashboard.GetMeAsync(usuarioId, instant.Today, cancellationToken);

        if (!result.NeedsCalendarRealignment || result.Response.PlanoBiblicoAtivo is null)
        {
            return result.Response;
        }

        return await _transaction.ExecuteAsync(usuarioId, async () =>
        {
            // O sinal inicial pode ficar obsoleto enquanto outra operação detém o bloqueio.
            var current = await _dashboard.GetMeAsync(usuarioId, instant.Today, cancellationToken);
            var plano = current.Response.PlanoBiblicoAtivo;
            if (current.NeedsCalendarRealignment && plano is not null &&
                await _calendar.RealignForReadAsync(usuarioId, plano.Id, instant, cancellationToken))
            {
                return (await _dashboard.GetMeAsync(usuarioId, instant.Today, cancellationToken)).Response;
            }

            return current.Response;
        }, cancellationToken);
    }
}
