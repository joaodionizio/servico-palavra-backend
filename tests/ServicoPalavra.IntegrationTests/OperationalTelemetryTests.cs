using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ServicoPalavra.Api.Observability;

namespace ServicoPalavra.IntegrationTests;

public sealed class OperationalTelemetryTests
{
    [Fact]
    public async Task Request_log_uses_route_template_and_aggregates_without_sensitive_values()
    {
        using var capture = new Capture();
        using var factory = new SecurityWebApplicationFactory { RecoveryEnabled = false };
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(capture));
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Observability:SlowRequestThresholdMs"] = "1"
            }));
        });
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var id = Guid.NewGuid();
        var untrusted = Guid.NewGuid().ToString("D");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/conteudos/{id}?private=synthetic-sensitive-value");
        request.Headers.Add("X-Correlation-ID", untrusted);
        request.Headers.Add("traceparent", "00-11111111111111111111111111111111-2222222222222222-01");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var correlation = Assert.Single(response.Headers.GetValues("X-Correlation-ID"));
        Assert.NotEqual(untrusted, correlation);
        var entry = Assert.Single(capture.Entries, e => Equals(e["CorrelationId"], correlation));
        Assert.Equal("api/conteudos/{id:guid}", entry["Route"]);
        Assert.True(Convert.ToInt32(entry["SqlCommands"]) >= 1);
        Assert.True(Convert.ToInt32(entry["ConnectionOpens"]) >= 1);
        Assert.Null(entry["TraceId"]);
        Assert.DoesNotContain(entry.Values, v => v?.ToString()?.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase) == true
            || v?.ToString()?.Contains("synthetic-sensitive-value", StringComparison.Ordinal) == true
            || v?.ToString() == untrusted);
    }

    [Fact]
    public async Task Read_timeout_cancels_work_and_returns_504()
    {
        using var factory = new SecurityWebApplicationFactory { RecoveryEnabled = false };
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Resilience:ReadTimeoutSeconds"] = "1"
            }));
            builder.ConfigureServices(services => services.Configure<MvcOptions>(options => options.Filters.Add(new SlowReadFilter())));
        });
        using var client = host.CreateClient();
        using var response = await client.GetAsync("/api/conteudos");
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        using var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    private sealed class SlowReadFilter : IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (context.HttpContext.Request.Path == "/api/conteudos")
                await Task.Delay(Timeout.InfiniteTimeSpan, context.HttpContext.RequestAborted);
            await next();
        }
    }

    [Fact]
    public void Log_budget_and_saturation_are_bounded()
    {
        var budget = new OperationalLogBudget();
        for (var i = 0; i < 60; i++) Assert.True(budget.Request(true));
        Assert.False(budget.Request(true));
        for (var i = 0; i < 120; i++) Assert.True(budget.Auth());
        Assert.False(budget.Auth());
        Assert.Equal(2, budget.TakeSuppressed());
        Assert.Equal(0, budget.TakeSuppressed());
        using var telemetry = new OperationalTelemetry();
        Assert.Equal(1, telemetry.Enter());
        Assert.Equal(2, telemetry.Enter());
        telemetry.Exit("health", "GET", 200, 1, "success");
        Assert.Equal((1, 2), telemetry.Snapshot());
        telemetry.Exit("health", "GET", 200, 1, "success");
        Assert.Equal((0, 1), telemetry.Snapshot());
    }

    private sealed class Capture : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<IReadOnlyDictionary<string, object?>> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel level) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Dispose() { }
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (id.Name == "HttpRequest" && state is IEnumerable<KeyValuePair<string, object?>> fields)
                Entries.Enqueue(fields.ToDictionary(field => field.Key, field => field.Value));
        }
    }
}
