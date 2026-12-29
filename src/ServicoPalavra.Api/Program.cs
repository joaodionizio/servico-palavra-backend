using System.Diagnostics;
using Microsoft.AspNetCore.ResponseCompression;
using System.IO.Compression;
using System.Globalization;
using System.Text;
using System.Reflection;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using ServicoPalavra.Api.Middleware;
using ServicoPalavra.Api.Observability;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ServicoPalavra.Api.RateLimiting;
using ServicoPalavra.Api.Services;
using ServicoPalavra.Application;
using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.Common;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Infrastructure;
using ServicoPalavra.Infrastructure.Persistence;
using ServicoPalavra.Infrastructure.Persistence.Import;
using ServicoPalavra.Infrastructure.Persistence.Seed;

var appStartupTimer = Stopwatch.StartNew();
var startupDiagnostics = string.Equals(Environment.GetEnvironmentVariable("STARTUP_DIAGNOSTICS"), "true", StringComparison.OrdinalIgnoreCase);
void StartupTrace(string message)
{
    if (startupDiagnostics)
    {
        Console.Error.WriteLine($"[startup] {message}");
    }
}

static string ResolveOperationalFilePath(string contentRootPath, string path)
{
    if (Path.IsPathRooted(path))
    {
        return path;
    }

    var directory = new DirectoryInfo(contentRootPath);
    while (directory is not null)
    {
        var candidate = Path.Combine(directory.FullName, path);
        if (File.Exists(candidate))
        {
            return candidate;
        }

        directory = directory.Parent;
    }

    return Path.Combine(contentRootPath, path);
}

StartupTrace("Main iniciado.");
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = Directory.GetCurrentDirectory(),
    EnvironmentName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
});
builder.WebHost.UseKestrel();
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.JsonWriterOptions = new System.Text.Json.JsonWriterOptions { Indented = false });
// Framework request, SQL and exception logs may contain paths, SQL or values.
builder.Logging.AddFilter("Microsoft", LogLevel.None);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.None);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.None);
builder.Logging.AddFilter("System", LogLevel.None);
builder.Logging.AddFilter("Npgsql", LogLevel.None);
StartupTrace("Builder criado.");
builder.Configuration
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
    .AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.json", optional: true, reloadOnChange: false)
    .AddEnvironmentVariables()
    .AddCommandLine(args);
var configuredUrls = builder.Configuration["ASPNETCORE_URLS"] ?? builder.Configuration["urls"];
if (!string.IsNullOrWhiteSpace(configuredUrls))
{
    builder.WebHost.UseUrls(configuredUrls);
}
else
{
    var port = builder.Configuration["PORT"];
    if (int.TryParse(port, out var renderPort) && renderPort is > 0 and <= 65535)
    {
        builder.WebHost.UseUrls($"http://0.0.0.0:{renderPort}");
    }
}

StartupTrace("Configuracao carregada.");
var configurationMs = appStartupTimer.Elapsed.TotalMilliseconds;
var runMode = builder.Configuration["run-mode"];
var importBaseBiblicaV2 = string.Equals(runMode, "import-base-biblica-v2", StringComparison.OrdinalIgnoreCase);
if (importBaseBiblicaV2)
{
    builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
}

builder.Services.AddControllers();
builder.Services.AddResponseCompression(options =>
{
    // O middleware é aplicado somente aos calendários abaixo. Esses GETs não
    // incluem tokens nem refletem parâmetros da requisição no corpo.
    options.EnableForHttps = true;
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ["application/json"];
});
builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "Servico da Palavra API", Version = "v2" });
    options.AddSecurityDefinition("Cookie", new OpenApiSecurityScheme
    {
        Name = "__Host-ServicoPalavra",
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Cookie
    });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Cookie"
                }
            },
            []
        }
    });
});
StartupTrace("Swagger configurado.");

builder.Services.AddHealthChecks();
builder.Services.AddRequestTimeouts(options => options.DefaultPolicy = new RequestTimeoutPolicy
{
    Timeout = TimeSpan.FromSeconds(Math.Clamp(builder.Configuration.GetValue("Resilience:ReadTimeoutSeconds", 85), 1, 85)),
    TimeoutStatusCode = StatusCodes.Status504GatewayTimeout
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<OperationalTelemetry>();
builder.Services.AddSingleton<OperationalLogBudget>();
builder.Services.AddSingleton<IInterceptor, CommandDiagnostics>();
builder.Services.AddSingleton<IInterceptor, ConnectionDiagnostics>();
builder.Services.AddHostedService<ProcessTelemetryService>();
builder.Services.AddSingleton<RequestDrain>();
builder.Services.AddSingleton<MaintenanceGate>();
builder.Services.AddCors(options =>
{
    options.AddPolicy("DefaultCors", policy =>
    {
        var origins = (builder.Configuration["ALLOWED_ORIGINS"]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            ?? builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
            ?? ["http://localhost:3000"]);

        policy
            .WithOrigins(origins)
            .WithHeaders("Content-Type", "X-Correlation-ID", "X-CSRF-TOKEN")
            .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS");

        if (origins.Length > 0)
        {
            policy.AllowCredentials();
        }
    });
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            var seconds = Math.Max(1, (long)Math.Ceiling(retryAfter.TotalSeconds));
            context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        return ValueTask.CompletedTask;
    };

    FixedWindowRateLimiterOptions FixedWindow(string policy, int permitLimit)
    {
        if (builder.Environment.IsEnvironment("Testing"))
        {
            permitLimit = builder.Configuration.GetValue($"RateLimiting:Testing:{policy}", 1000);
        }

        return new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        };
    }

    var auth = FixedWindow("auth", 5);
    var sensitive = FixedWindow("sensitive", 20);
    var general = FixedWindow("general", 120);
    var global = FixedWindow("global", 180);

    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(RateLimitPartitionKey.ForIp(context), _ => auth));
    options.AddPolicy("sensitive", context =>
        RateLimitPartition.GetFixedWindowLimiter(RateLimitPartitionKey.ForUserOrIp(context), _ => sensitive));
    options.AddPolicy("general", context =>
        RateLimitPartition.GetFixedWindowLimiter(RateLimitPartitionKey.ForUserOrIp(context), _ => general));
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(RateLimitPartitionKey.ForUserOrIp(context), _ => global));
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.Services.AddScoped<ICurrentUserService>(sp => (CurrentUser)sp.GetRequiredService<ICurrentUser>());
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
StartupTrace("Servicos de aplicacao e infraestrutura configurados.");
builder.Services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(options =>
    {
        options.Password.RequiredLength = 6;
        options.Password.RequireNonAlphanumeric = false;
        options.User.RequireUniqueEmail = true;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

builder.Services.Configure<DataProtectionTokenProviderOptions>(options =>
{
    options.TokenLifespan = TimeSpan.FromHours(1);
});

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "__Host-ServicoPalavra";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.None;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.ExpireTimeSpan = TimeSpan.FromHours(4);
    options.SlidingExpiration = true;
    var validateIdentityPrincipal = options.Events.OnValidatePrincipal;
    // Validate the native Identity stamp on every authenticated request.
    // Avoid rebuilding or renewing the ticket on every validation.
    options.Events.OnValidatePrincipal = async context =>
    {
        var signIn = context.HttpContext.RequestServices.GetRequiredService<SignInManager<ApplicationUser>>();
        var user = await signIn.ValidateSecurityStampAsync(context.Principal);
        if (user is null || !user.Ativo)
        {
            AuthenticationDiagnostics.MarkRevoked(context.HttpContext);
            context.RejectPrincipal();
            return;
        }
        // Retain Identity's periodic claims refresh and normal ticket behavior.
        await validateIdentityPrincipal(context);
    };
    options.Events.OnRedirectToLogin = async context =>
    {
        var result = await context.HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (DatabaseAvailability.IsUnavailable(result.Failure))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            AuthenticationDiagnostics.RecordFailure(context.HttpContext, "backend_unavailable");
            return;
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await AuthenticationDiagnostics.ClassifyChallengeAsync(context.HttpContext);
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        AuthenticationDiagnostics.RecordFailure(context.HttpContext, "authorization_denied");
        return Task.CompletedTask;
    };
});

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = "__Host-ServicoPalavra-Csrf";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.None;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
});

builder.Services.AddAuthorization();
StartupTrace("Identity, cookies, antiforgery e autorizacao configurados.");

var registrationMs = appStartupTimer.Elapsed.TotalMilliseconds;
var app = builder.Build();
StartupTrace("Aplicacao construida.");
if (startupDiagnostics)
{
    app.Logger.LogInformation(new EventId(3302, "BootstrapStage"), "Bootstrap {Stage} {DurationMs}",
        "configuration", Math.Round(configurationMs, 1));
    app.Logger.LogInformation(new EventId(3302, "BootstrapStage"), "Bootstrap {Stage} {DurationMs}",
        "service_registration", Math.Round(registrationMs - configurationMs, 1));
    app.Logger.LogInformation(new EventId(3302, "BootstrapStage"), "Bootstrap {Stage} {DurationMs}",
        "host_build", Math.Round(appStartupTimer.Elapsed.TotalMilliseconds - registrationMs, 1));
    app.Lifetime.ApplicationStarted.Register(() => app.Logger.LogInformation(
        new EventId(3302, "BootstrapStage"), "Bootstrap {Stage} {DurationMs}",
        "main_to_host_started", Math.Round(appStartupTimer.Elapsed.TotalMilliseconds, 1)));
}

app.UseMiddleware<RequestTimingMiddleware>();
app.UseMiddleware<GlobalExceptionMiddleware>();

var isRender = string.Equals(app.Configuration["RENDER"], "true", StringComparison.OrdinalIgnoreCase);
var trustedClientIdentity = TrustedClientIdentity.FromConfiguration(app.Configuration, app.Services.GetRequiredService<TimeProvider>());
if (trustedClientIdentity is not null)
{
    app.Use((context, next) =>
    {
        context.Features.Set(new RateLimitClientAddress(context.Connection.RemoteIpAddress));
        return next(context);
    });
}

if (TrustedForwardedHeaders.FromConfiguration(app.Configuration) is { } forwardedHeadersOptions)
{
    // Without a transport peer the framework cannot check its allowlist.
    app.UseWhen(context => context.Connection.RemoteIpAddress is not null,
        branch => branch.UseForwardedHeaders(forwardedHeadersOptions));
}
else if (isRender && trustedClientIdentity is null)
{
    app.Logger.LogWarning("Forwarded headers are disabled because no trusted proxies or networks are configured.");
}

app.Use(async (context, next) =>
{
    context.Response.Headers.TryAdd("X-Content-Type-Options", "nosniff");
    context.Response.Headers.TryAdd("Referrer-Policy", "no-referrer");
    context.Response.Headers.TryAdd("Permissions-Policy", "camera=(), microphone=(), geolocation=()");
    context.Response.Headers.TryAdd("X-Frame-Options", "DENY");
    if (context.Request.Path.StartsWithSegments("/api/auth/password", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.Headers.CacheControl = "no-store";
    }
    await next();
});

var maintenance = app.Services.GetRequiredService<MaintenanceSettings>();
var maintenanceGate = app.Services.GetRequiredService<MaintenanceGate>();
app.Logger.LogInformation("Maintenance mode: {Mode}", maintenance.Mode);
app.Use(maintenanceGate.AdmitAsync);

if (maintenance.Mode == MaintenanceMode.Open && app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

var isEfTool = Assembly.GetEntryAssembly()?.GetName().Name == "ef";
StartupTrace("Aplicacao configurada; iniciando bootstrap de banco.");
if (!EF.IsDesignTime && !isEfTool)
{
    var bootstrapStage = "database_schema";
    try
    {
        var databaseBootstrapTimer = Stopwatch.StartNew();
        var stageTimer = Stopwatch.StartNew();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (startupDiagnostics)
        {
            _ = db.Model;
            app.Logger.LogInformation(new EventId(3302, "BootstrapStage"), "Bootstrap {Stage} {DurationMs}",
                "context_and_model", Math.Round(stageTimer.Elapsed.TotalMilliseconds, 1));
            stageTimer.Restart();
        }
        var databaseProvider = (app.Configuration["DATABASE_PROVIDER"] ?? "sqlite").Trim().ToLowerInvariant();
        if (app.Environment.IsEnvironment("Testing") || databaseProvider == "sqlite")
        {
            StartupTrace("Executando EnsureCreated para SQLite/Testing.");
            await db.Database.EnsureCreatedAsync();
        }
        else
        {
            StartupTrace("Executando Migrate para provider relacional configurado.");
            await db.Database.MigrateAsync();
        }

        app.Logger.LogInformation(new EventId(3302, "BootstrapStage"),
            "Bootstrap {Stage} {DurationMs}", "database_schema", Math.Round(stageTimer.Elapsed.TotalMilliseconds, 1));
        stageTimer.Restart();
        bootstrapStage = "seed";
        StartupTrace("Executando seed de roles/admin.");
        await scope.ServiceProvider.GetRequiredService<DatabaseSeeder>().SeedAsync();

        app.Logger.LogInformation(new EventId(3302, "BootstrapStage"),
            "Bootstrap {Stage} {DurationMs}", "seed", Math.Round(stageTimer.Elapsed.TotalMilliseconds, 1));

        if (importBaseBiblicaV2)
        {
            bootstrapStage = "import";
            var configuredImportPath = app.Configuration["base-biblica-v2-path"]
                ?? "docs/examples/base-biblica-capitulos-com-versiculos.v2.json";
            var importPath = ResolveOperationalFilePath(app.Environment.ContentRootPath, configuredImportPath);
            var result = await scope.ServiceProvider.GetRequiredService<BaseBiblicaV2Importer>().ImportAsync(importPath);
            Console.WriteLine($"BaseBiblica V2 importada: processados={result.Processed}; inseridos={result.Inserted}; atualizados={result.Updated}.");
        }

        databaseBootstrapTimer.Stop();
        app.Logger.LogInformation(
            "Database bootstrap completed in {ElapsedMs:0.0} ms using provider {DatabaseProvider}",
            databaseBootstrapTimer.Elapsed.TotalMilliseconds,
            databaseProvider);
        StartupTrace("Bootstrap de banco concluido.");
    }
    catch (Exception) when (!app.Environment.IsEnvironment("Testing"))
    {
        app.Logger.LogCritical(new EventId(3305, "BootstrapFailure"),
            "Bootstrap failed {Stage}", bootstrapStage);
        Environment.ExitCode = 1;
        return;
    }
}

if (importBaseBiblicaV2)
{
    StartupTrace("Modo import-base-biblica-v2 concluido; servidor HTTP nao sera iniciado.");
    return;
}

app.UseRouting();
if (trustedClientIdentity is not null)
{
    app.Use((context, next) => trustedClientIdentity.InvokeAsync(context, next, maintenance.Mode is MaintenanceMode.Restricted or MaintenanceMode.OperatorNetwork));
}
app.Use(maintenanceGate.VerifyTransportAsync);
// Writes keep their existing execution semantics. Read deadlines propagate
// RequestAborted to EF and the database provider.
app.UseWhen(context => HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method),
    branch => branch.UseRequestTimeouts());

if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
{
    app.UseHsts();
}

// Render redirects public HTTP before terminating TLS and forwarding to Kestrel.
if (!app.Environment.IsEnvironment("Testing") && !(isRender && trustedClientIdentity is not null))
{
    app.UseHttpsRedirection();
}
app.UseCors("DefaultCors");
app.UseAuthentication();
app.Use(maintenanceGate.AuthorizeOperatorAsync);
app.UseRateLimiter();
app.UseAuthorization();

// Apenas os corpos grandes de calendário negociam gzip.
app.UseWhen(context => HttpMethods.IsGet(context.Request.Method) &&
    (context.Request.Path.StartsWithSegments("/api/planos-biblicos/me/ativo/cronograma") ||
     (context.Request.Path.StartsWithSegments("/api/planos-biblicos") &&
      context.Request.Path.Value?.EndsWith("/dias", StringComparison.Ordinal) == true)),
    branch => branch.UseResponseCompression());

app.Use(async (context, next) =>
{
    if (HttpMethods.IsPost(context.Request.Method)
        || HttpMethods.IsPut(context.Request.Method)
        || HttpMethods.IsPatch(context.Request.Method)
        || HttpMethods.IsDelete(context.Request.Method))
    {
        AntiforgeryTransport.RequireVerifiedHttps(context);
        var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
        await antiforgery.ValidateRequestAsync(context);
    }

    await next();
});

app.MapGet("/", () => Results.Ok(new
{
    nome = "Serviço da Palavra API",
    status = "online",
    ambiente = app.Environment.EnvironmentName,
    health = "/health"
})).RequireRateLimiting("general");
app.MapHealthChecks("/health").RequireRateLimiting("general");
app.MapControllers().Finally(endpoint =>
{
    if (!endpoint.Metadata.Any(metadata => metadata is EnableRateLimitingAttribute or DisableRateLimitingAttribute))
    {
        endpoint.Metadata.Add(new EnableRateLimitingAttribute("general"));
    }
});

app.Logger.LogInformation(
    "Application ready in {ElapsedMs:0.0} ms in environment {EnvironmentName}",
    appStartupTimer.Elapsed.TotalMilliseconds,
    app.Environment.EnvironmentName);

if (!EF.IsDesignTime && !isEfTool)
{
    StartupTrace("Chamando app.Run().");
    try
    {
        app.Run();
    }
    catch (Exception) when (!app.Environment.IsEnvironment("Testing"))
    {
        app.Logger.LogCritical(new EventId(3305, "BootstrapFailure"),
            "Application failed {Stage}", "host_start_or_run");
        Environment.ExitCode = 1;
    }
}

public partial class Program;
