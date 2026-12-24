using Npgsql;

namespace ServicoPalavra.Api.Middleware;

internal static class DatabaseAvailability
{
    // Only failures that can result from an unavailable server, connection,
    // pool or canceled server command receive the temporary-unavailability response.
    internal static bool IsUnavailable(Exception? error)
    {
        for (var current = error; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres)
            {
                return postgres.SqlState is "57P01" or "57P02" or "57P03" or "53300" or "57014"
                    or "08000" or "08001" or "08003" or "08006";
            }

            if (current is NpgsqlException npgsql && npgsql.IsTransient)
            {
                return true;
            }
        }

        return false;
    }
}
