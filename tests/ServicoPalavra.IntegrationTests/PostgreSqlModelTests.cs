using Microsoft.EntityFrameworkCore;
using ServicoPalavra.Infrastructure.Persistence;

namespace ServicoPalavra.IntegrationTests;

public sealed class PostgreSqlModelTests
{
    private const string ConnectionString = "Host=127.0.0.1;Database=servico_palavra_model_tests";

    [Fact]
    public void ApplicationModelMatchesThePostgreSqlSnapshot()
    {
        using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ConnectionString).Options);

        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public void DataProtectionModelMatchesThePostgreSqlSnapshot()
    {
        using var context = new DataProtectionDbContext(new DbContextOptionsBuilder<DataProtectionDbContext>()
            .UseNpgsql(ConnectionString).Options);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
