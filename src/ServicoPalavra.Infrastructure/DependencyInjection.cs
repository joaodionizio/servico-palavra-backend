using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ServicoPalavra.Application.Common;
using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Infrastructure.Email;
using ServicoPalavra.Infrastructure.Persistence;
using ServicoPalavra.Infrastructure.Persistence.Import;
using ServicoPalavra.Infrastructure.Persistence.Seed;
using ServicoPalavra.Infrastructure.Time;

namespace ServicoPalavra.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration, bool allowPasswordRecoveryForTests = false)
    {
        var provider = (configuration["DATABASE_PROVIDER"] ?? "sqlite").Trim().ToLowerInvariant();
        var connectionString = configuration.GetConnectionString("DefaultConnection") ?? configuration["CONNECTION_STRING"];
        var isPostgres = provider is "postgresql" or "postgres";

        void ConfigureDatabase(DbContextOptionsBuilder options)
        {
            if (isPostgres)
            {
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    throw new InvalidOperationException("ConnectionStrings:DefaultConnection deve ser configurada para DATABASE_PROVIDER=postgresql.");
                }

                options.UseNpgsql(connectionString);
            }
            else if (provider == "sqlite")
            {
                options.UseSqlite(string.IsNullOrWhiteSpace(connectionString) ? "Data Source=servico-palavra-dev.db" : connectionString);
            }
            else
            {
                throw new InvalidOperationException("DATABASE_PROVIDER deve ser 'sqlite' ou 'postgresql'.");
            }
        }

        services.AddDbContext<AppDbContext>((serviceProvider, options) =>
        {
            ConfigureDatabase(options);

            var interceptors = serviceProvider.GetServices<IInterceptor>().ToArray();
            if (interceptors.Length > 0)
            {
                options.AddInterceptors(interceptors);
            }
        });

        var dataProtection = services
            .AddDataProtection()
            .SetApplicationName("ServicoPalavra");

        if (isPostgres)
        {
            services.AddDbContext<DataProtectionDbContext>((serviceProvider, options) =>
            {
                ConfigureDatabase(options);
                var interceptors = serviceProvider.GetServices<IInterceptor>().ToArray();
                if (interceptors.Length > 0) options.AddInterceptors(interceptors);
            });
            dataProtection.PersistKeysToDbContext<DataProtectionDbContext>();

            var certificateBase64 = configuration["DATA_PROTECTION_CERTIFICATE_BASE64"];
            var certificatePassword = configuration["DATA_PROTECTION_CERTIFICATE_PASSWORD"];
            if (!string.IsNullOrWhiteSpace(certificateBase64))
            {
                if (string.IsNullOrWhiteSpace(certificatePassword))
                {
                    throw new InvalidOperationException("DATA_PROTECTION_CERTIFICATE_PASSWORD deve ser configurada quando DATA_PROTECTION_CERTIFICATE_BASE64 estiver presente.");
                }

#pragma warning disable SYSLIB0057
                var certificate = new X509Certificate2(
                    Convert.FromBase64String(certificateBase64),
                    certificatePassword,
                    X509KeyStorageFlags.EphemeralKeySet);
#pragma warning restore SYSLIB0057
                dataProtection.ProtectKeysWithCertificate(certificate);
            }

            services.AddHostedService<DataProtectionKeyStoreInitializer>();
        }

        services.AddSingleton(sp => MaintenanceSettings.Read(configuration, sp.GetService<IHostEnvironment>()?.IsProduction() == true));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ICalendarClock, CalendarClock>();
        services.AddSingleton<ICalendarSimulationProtector, CalendarSimulationProtector>();
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<IUsuarioRepository, UsuarioRepository>();
        services.AddScoped<ICategoriaRepository, CategoriaRepository>();
        services.AddScoped<IConteudoRepository, ConteudoRepository>();
        services.AddScoped<IFavoritoRepository, FavoritoRepository>();
        services.AddScoped<IProgressoRepository, ProgressoRepository>();
        services.AddScoped<IPlanoBiblicoRepository, PlanoBiblicoRepository>();
        services.AddScoped<IDashboardReadRepository, DashboardReadRepository>();
        var emailProvider = (configuration["Email:PasswordReset:Provider"] ?? "mailjet").Trim().ToLowerInvariant();
        switch (emailProvider)
        {
            case "mailjet":
                AddEmailHttpClient<MailjetPasswordResetEmailSender>(services);
                break;
            case "brevo":
                AddEmailHttpClient<BrevoPasswordResetEmailSender>(services);
                break;
            case "smtp":
                services.AddScoped<IPasswordResetEmailSender, SmtpPasswordResetEmailSender>();
                break;
            default:
                throw new InvalidOperationException("Email:PasswordReset:Provider deve ser mailjet, brevo ou smtp.");
        }

        services.AddSingleton(sp => new PasswordResetQueueOptions(configuration,
            sp.GetRequiredService<MaintenanceSettings>(), allowPasswordRecoveryForTests));
        services.AddSingleton<PasswordResetQueueSignal>();
        services.AddScoped<PasswordResetEmailQueue>();
        services.AddScoped<IPasswordResetExecutor, PasswordResetExecutor>();
        services.AddScoped<IPasswordResetEmailQueue>(sp => sp.GetRequiredService<PasswordResetEmailQueue>());
        services.AddScoped<PasswordResetEmailProcessor>();
        services.AddHostedService<PasswordResetEmailWorker>();
        services.AddScoped<DatabaseSeeder>();
        services.AddScoped<BaseBiblicaV2Importer>();

        return services;
    }

    private static void AddEmailHttpClient<TSender>(IServiceCollection services)
        where TSender : class, IPasswordResetEmailSender
    {
        services.AddHttpClient<IPasswordResetEmailSender, TSender>(client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false
            })
            .RemoveAllLoggers();
    }
}
