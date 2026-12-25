using Microsoft.EntityFrameworkCore;
using Npgsql;
using ServicoPalavra.Infrastructure.Persistence;

// Exclusivo do laboratório. Cria o modelo em um banco vazio e registra o estado
// de schema esperado para ensaiar o caminho sem migrações pendentes.
var connection = Environment.GetEnvironmentVariable("SP37_FIXTURE_CONNECTION")
    ?? throw new InvalidOperationException("Conexão do laboratório ausente.");
var settings = new NpgsqlConnectionStringBuilder(connection);
if (settings.Host != "127.0.0.1" || settings.Database != "sp37lab" || settings.Username != "sp37lab")
    throw new InvalidOperationException("O banco deve ser o laboratório local sp37lab.");

await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);
await using var keys = new DataProtectionDbContext(new DbContextOptionsBuilder<DataProtectionDbContext>().UseNpgsql(connection).Options);
if (db.Database.GetDbConnection().State != System.Data.ConnectionState.Closed)
    throw new InvalidOperationException("Conexão inesperadamente aberta.");
if (await db.Database.CanConnectAsync() is false)
    throw new InvalidOperationException("Banco local indisponível.");
var tables = await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'").SingleAsync();
if (tables != 0) throw new InvalidOperationException("O banco deve estar vazio.");
await db.Database.EnsureCreatedAsync();
await keys.Database.ExecuteSqlRawAsync(keys.Database.GenerateCreateScript());
await db.Database.ExecuteSqlRawAsync("CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" varchar(150) PRIMARY KEY, \"ProductVersion\" varchar(32) NOT NULL)");
const string version = "10.0.16";
foreach (var id in db.Database.GetMigrations().Concat(keys.Database.GetMigrations()).Distinct())
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ({id}, {version})");
Console.WriteLine("Schema do laboratório preparado.");
