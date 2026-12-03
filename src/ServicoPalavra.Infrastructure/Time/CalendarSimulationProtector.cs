using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using ServicoPalavra.Application.Abstractions;

namespace ServicoPalavra.Infrastructure.Time;

internal sealed class CalendarSimulationProtector(IDataProtectionProvider provider) : ICalendarSimulationProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("ServicoPalavra.PlanoBiblico.Reajuste.v1");

    public string Protect(string payload) => _protector.Protect(payload);

    public string? Unprotect(string token)
    {
        try
        {
            return _protector.Unprotect(token);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
