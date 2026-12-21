using ServicoPalavra.Application.Abstractions;

namespace ServicoPalavra.Application.Dashboard;

public sealed class DashboardService(IDashboardReadRepository dashboard, ICalendarClock clock) : IDashboardService
{
    public Task<DashboardMeResponse> GetMeAsync(Guid usuarioId, CancellationToken cancellationToken = default) =>
        dashboard.GetMeAsync(usuarioId, clock.GetCurrent().Today, cancellationToken);
}
