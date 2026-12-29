namespace ServicoPalavra.Application.Abstractions;

public interface ICalendarClock
{
    CalendarInstant GetCurrent();
}

public readonly record struct CalendarInstant(DateTimeOffset UtcNow, DateOnly Today);
