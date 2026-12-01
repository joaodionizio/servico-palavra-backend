using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace ServicoPalavra.IntegrationTests;

public sealed class ContentTransactionFixture : IDisposable
{
    internal const string PostgresPortVariable = "SERVICO_PALAVRA_TEST_POSTGRES_PORT";
    internal const string RequirePostgresVariable = "SERVICO_PALAVRA_TEST_REQUIRE_POSTGRES";
    internal static bool RequiresPostgres => Environment.GetEnvironmentVariable(RequirePostgresVariable) == "true";
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    internal SecurityWebApplicationFactory Factory { get; }
    private readonly MaterialDeletionInterceptor _materialDeletion = new();
    private readonly CommitInterceptor _commit = new();

    public ContentTransactionFixture()
    {
        var value = Environment.GetEnvironmentVariable(PostgresPortVariable);
        if (string.IsNullOrEmpty(value) && RequiresPostgres)
        {
            throw new InvalidOperationException($"{PostgresPortVariable} is required when {RequirePostgresVariable} is true.");
        }

        int? port = null;
        if (!string.IsNullOrEmpty(value))
        {
            if (!int.TryParse(value, out var parsed) || parsed is < 1 or > 65535)
            {
                throw new InvalidOperationException($"{PostgresPortVariable} must be a valid loopback port.");
            }

            port = parsed;
        }

        Factory = new SecurityWebApplicationFactory(port, _materialDeletion, _commit);
    }

    internal DatabasePause PauseNextMaterialDeletion() => _materialDeletion.Pause.Schedule();
    internal DatabasePause PauseNextCommit() => _commit.Pause.Schedule();

    public void Dispose() => Factory.Dispose();

    private sealed class MaterialDeletionInterceptor : DbCommandInterceptor
    {
        internal PauseSlot Pause { get; } = new();

        public override async ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("DELETE FROM \"MateriaisApoio\"", StringComparison.Ordinal))
            {
                await Pause.WaitAsync(command.Connection, cancellationToken);
            }

            return result;
        }
    }

    private sealed class CommitInterceptor : DbTransactionInterceptor
    {
        internal PauseSlot Pause { get; } = new();

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            await Pause.WaitAsync(transaction.Connection, cancellationToken);
            return result;
        }
    }

    private sealed class PauseSlot
    {
        private DatabasePause? _pending;

        internal DatabasePause Schedule()
        {
            var pause = new DatabasePause(ClearPending);
            if (Interlocked.CompareExchange(ref _pending, pause, null) is not null)
            {
                throw new InvalidOperationException("A database pause is already pending.");
            }

            return pause;
        }

        private void ClearPending(DatabasePause pause) => Interlocked.CompareExchange(ref _pending, null, pause);

        internal async Task WaitAsync(DbConnection? connection, CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _pending, null) is { } pause)
            {
                pause.Reached.TrySetResult((connection as NpgsqlConnection)?.ProcessID);
                await pause.Released.Task.WaitAsync(Timeout, cancellationToken);
            }
        }
    }

    internal sealed class DatabasePause(Action<DatabasePause> clearPending) : IDisposable
    {
        internal TaskCompletionSource<int?> Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose()
        {
            clearPending(this);
            Released.TrySetResult();
        }
    }
}

internal sealed class PostgreSqlFactAttribute : FactAttribute
{
    public PostgreSqlFactAttribute()
    {
        if (!ContentTransactionFixture.RequiresPostgres &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ContentTransactionFixture.PostgresPortVariable)))
        {
            Skip = $"Set {ContentTransactionFixture.PostgresPortVariable} to the disposable PostgreSQL loopback port.";
        }
    }
}
