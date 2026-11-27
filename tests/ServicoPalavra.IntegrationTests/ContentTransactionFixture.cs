using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ServicoPalavra.IntegrationTests;

public sealed class ContentTransactionFixture : IDisposable
{
    internal const string PostgresPortVariable = "SERVICO_PALAVRA_TEST_POSTGRES_PORT";
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    internal SecurityWebApplicationFactory Factory { get; }
    private readonly MaterialDeletionInterceptor _interceptor = new();

    public ContentTransactionFixture()
    {
        var value = Environment.GetEnvironmentVariable(PostgresPortVariable);
        int? port = null;
        if (!string.IsNullOrEmpty(value))
        {
            if (!int.TryParse(value, out var parsed) || parsed is < 1 or > 65535)
            {
                throw new InvalidOperationException($"{PostgresPortVariable} must be a valid loopback port.");
            }

            port = parsed;
        }

        Factory = new SecurityWebApplicationFactory(port, _interceptor);
    }

    internal MaterialDeletionPause PauseNextMaterialDeletion() => _interceptor.PauseNext();

    public void Dispose() => Factory.Dispose();

    private sealed class MaterialDeletionInterceptor : DbCommandInterceptor
    {
        private MaterialDeletionPause? _nextPause;

        internal MaterialDeletionPause PauseNext()
        {
            var pause = new MaterialDeletionPause();
            if (Interlocked.CompareExchange(ref _nextPause, pause, null) is not null)
            {
                throw new InvalidOperationException("A material deletion pause is already pending.");
            }

            return pause;
        }

        public override async ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("DELETE FROM \"MateriaisApoio\"", StringComparison.Ordinal) &&
                Interlocked.Exchange(ref _nextPause, null) is { } pause)
            {
                pause.Reached.TrySetResult();
                await pause.Released.Task.WaitAsync(Timeout, cancellationToken);
            }

            return result;
        }
    }

    internal sealed class MaterialDeletionPause : IDisposable
    {
        internal TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose() => Released.TrySetResult();
    }
}

internal sealed class PostgreSqlFactAttribute : FactAttribute
{
    public PostgreSqlFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ContentTransactionFixture.PostgresPortVariable)))
        {
            Skip = $"Set {ContentTransactionFixture.PostgresPortVariable} to the disposable PostgreSQL loopback port.";
        }
    }
}
