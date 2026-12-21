namespace ServicoPalavra.Application.Abstractions;

public interface ICalendarSimulationProtector
{
    string Protect(string payload);
    string? Unprotect(string token);
}
