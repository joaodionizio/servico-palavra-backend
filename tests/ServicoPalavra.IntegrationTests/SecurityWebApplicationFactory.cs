using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ServicoPalavra.Application.Auth;

namespace ServicoPalavra.IntegrationTests;

public sealed class SecurityWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"servico-palavra-security-{Guid.NewGuid():N}.db");
    private readonly string _databaseProvider;
    private readonly string _connectionString;
    private readonly IInterceptor[] _interceptors;

    internal bool RecoveryEnabled { get; init; } = true;

    public CapturingPasswordResetEmailSender PasswordResetEmailSender { get; } = new();
    public DashboardCommandCounterInterceptor DashboardCommandCounter { get; } = new();

    public SecurityWebApplicationFactory() : this(null)
    {
    }

    internal SecurityWebApplicationFactory(int? postgresPort, params IInterceptor[] interceptors)
    {
        _databaseProvider = postgresPort.HasValue ? "postgresql" : "sqlite";
        _connectionString = postgresPort.HasValue
            ? $"Host=127.0.0.1;Port={postgresPort.Value};Database=servico_palavra_content_tests;Username=servico_palavra_tests;Password=disposable-content-tests;SSL Mode=Disable"
            : $"Data Source={_databasePath}";
        _interceptors = interceptors;
        Environment.SetEnvironmentVariable("DATABASE_PROVIDER", _databaseProvider);
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", _connectionString);
        Environment.SetEnvironmentVariable("INITIAL_ADMIN_EMAIL", "admin@tests.local");
        Environment.SetEnvironmentVariable("INITIAL_ADMIN_PASSWORD", "Admin12");
        Environment.SetEnvironmentVariable("INITIAL_ADMIN_NAME", "Admin Tests");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Maintenance:Mode"] = "open",
                ["DATABASE_PROVIDER"] = _databaseProvider,
                ["ConnectionStrings:DefaultConnection"] = _connectionString,
                ["INITIAL_ADMIN_EMAIL"] = "admin@tests.local",
                ["INITIAL_ADMIN_PASSWORD"] = "Admin12",
                ["INITIAL_ADMIN_NAME"] = "Admin Tests"
            });
        });
        builder.ConfigureServices(services =>
        {
            if (RecoveryEnabled)
            {
                services.RemoveAll<PasswordRecoveryAvailability>();
                services.AddSingleton(new PasswordRecoveryAvailability(true));
            }
            services.RemoveAll<IPasswordResetEmailSender>();
            services.AddSingleton<IPasswordResetEmailSender>(PasswordResetEmailSender);
            services.AddSingleton<IInterceptor>(DashboardCommandCounter);
            foreach (var interceptor in _interceptors)
            {
                services.AddSingleton<IInterceptor>(interceptor);
            }
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Environment.SetEnvironmentVariable("DATABASE_PROVIDER", null);
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", null);
        Environment.SetEnvironmentVariable("INITIAL_ADMIN_EMAIL", null);
        Environment.SetEnvironmentVariable("INITIAL_ADMIN_PASSWORD", null);
        Environment.SetEnvironmentVariable("INITIAL_ADMIN_NAME", null);
        TryDelete(_databasePath);
        TryDelete(_databasePath + "-shm");
        TryDelete(_databasePath + "-wal");
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
