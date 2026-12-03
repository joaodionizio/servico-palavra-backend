using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Infrastructure.Persistence;

namespace ServicoPalavra.IntegrationTests;

public sealed class RateLimitingTests : IDisposable
{
    private const string FirstClient = "192.0.2.10";
    private const string SecondClient = "192.0.2.11";
    private const string Proxy = "198.51.100.10";
    private const string CreatePlan = "/api/planos-biblicos";
    private const string ChangePlan = "/api/planos-biblicos/alterar";
    private const string AdjustCalendar = "/api/planos-biblicos/a355a1a7-1412-49b3-89b0-cec559a17655/calendario/reajustes";
    private readonly SecurityWebApplicationFactory _factory = new();

    [Theory]
    [InlineData("login")]
    [InlineData("register")]
    [InlineData("password/forgot")]
    [InlineData("password/reset")]
    public async Task Auth_routes_share_two_requests_per_ip(string action)
    {
        using var host = CreateHost();
        using var client = CreateClient(host);
        await RefreshCsrfAsync(client);

        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("absent@tests.local", "Admin12"));
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        using var forgot = await client.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest("absent@tests.local"));
        Assert.Equal(HttpStatusCode.OK, forgot.StatusCode);

        var register = new RegisterRequest("Rate limited", "rejected@tests.local", "Admin12");
        object payload = action switch
        {
            "login" => new LoginRequest("admin@tests.local", "Admin12"),
            "register" => register,
            "password/forgot" => new ForgotPasswordRequest("admin@tests.local"),
            _ => new ResetPasswordRequest(Guid.Empty, "invalid", "Admin12")
        };
        using var rejected = await client.PostAsJsonAsync($"/api/auth/{action}", payload);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        await AssertRateLimitResponseAsync(rejected);

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.DoesNotContain(db.Users, user => user.Email == register.Email);
        Assert.Null(db.Users.Single(user => user.Email == "admin@tests.local").UltimoAcessoEm);

        using var general = await client.GetAsync("/api/categorias");
        Assert.Equal(HttpStatusCode.OK, general.StatusCode);
    }

    [Theory]
    [InlineData(CreatePlan, HttpStatusCode.BadRequest)]
    [InlineData(ChangePlan, HttpStatusCode.NotFound)]
    [InlineData(AdjustCalendar, HttpStatusCode.BadRequest)]
    public async Task Sensitive_routes_share_three_requests_per_authenticated_user(string route, HttpStatusCode normalStatus)
    {
        using var host = CreateHost();
        using var first = CreateClient(host);
        using var second = CreateClient(host);
        await RegisterAsync(first, "first@tests.local");
        await RegisterAsync(second, "second@tests.local");

        await AssertPostStatusAsync(first, CreatePlan, HttpStatusCode.BadRequest);
        // The change action responds 404 because the user has no active plan.
        await AssertPostStatusAsync(first, ChangePlan, HttpStatusCode.NotFound);
        await AssertPostStatusAsync(first, route, normalStatus);
        await AssertPostStatusAsync(first, route, HttpStatusCode.TooManyRequests);
        await AssertPostStatusAsync(second, route, normalStatus);

        using var me = await first.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task Auth_budget_is_shared_at_one_ip_and_independent_at_another()
    {
        using var host = CreateHost();
        using var first = CreateClient(host);
        using var second = CreateClient(host, SecondClient);
        await RegisterAsync(first, "first@tests.local");
        using var forgot = await first.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest("absent@tests.local"));
        Assert.Equal(HttpStatusCode.OK, forgot.StatusCode);
        using var rejected = await first.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest("absent@tests.local"));
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);

        await RegisterAsync(second, "second@tests.local");
    }

    [Fact]
    public async Task General_routes_share_eight_requests_and_normalize_mapped_ipv4()
    {
        using var host = CreateHost();
        for (var i = 0; i < 7; i++)
        {
            var response = await GetAsync(host, FirstClient, "/api/categorias");
            Assert.Equal(StatusCodes.Status200OK, response.Response.StatusCode);
        }

        var last = await GetAsync(host, FirstClient, "/");
        Assert.Equal(StatusCodes.Status200OK, last.Response.StatusCode);
        var rejected = await GetAsync(host, $"::ffff:{FirstClient}", "/health");
        Assert.Equal(StatusCodes.Status429TooManyRequests, rejected.Response.StatusCode);
        var independent = await GetAsync(host, SecondClient, "/health");
        Assert.Equal(StatusCodes.Status200OK, independent.Response.StatusCode);
    }

    [Fact]
    public async Task Global_budget_includes_multiple_policies_and_unmatched_paths()
    {
        using var host = CreateHost(globalLimit: 3);
        using var client = CreateClient(host);
        await RefreshCsrfAsync(client);
        using var forgot = await client.PostAsJsonAsync("/api/auth/password/forgot", new ForgotPasswordRequest("absent@tests.local"));
        Assert.Equal(HttpStatusCode.OK, forgot.StatusCode);
        using var unmatched = await client.GetAsync("/not-a-route");
        Assert.Equal(HttpStatusCode.NotFound, unmatched.StatusCode);

        using var rejected = await client.GetAsync("/api/categorias");
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        await AssertRateLimitResponseAsync(rejected);
    }

    [Theory]
    [InlineData(4, 20)]
    [InlineData(8, 4)]
    public async Task General_and_global_budgets_are_independent_for_users_at_the_same_ip(int generalLimit, int globalLimit)
    {
        using var host = CreateHost(generalLimit: generalLimit, globalLimit: globalLimit);
        using var first = CreateClient(host);
        using var second = CreateClient(host);
        await RegisterAsync(first, "first@tests.local");
        await RegisterAsync(second, "second@tests.local");

        for (var i = 0; i < 3; i++)
        {
            using var response = await first.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var rejected = await first.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        using var independent = await second.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, independent.StatusCode);
    }

    [Theory]
    [InlineData(FirstClient)]
    [InlineData(null)]
    public async Task Forwarded_headers_require_a_known_transport_peer(string? remoteIp)
    {
        using var host = CreateHost(globalLimit: 1, knownProxy: Proxy, render: true);
        var first = await GetAsync(host, remoteIp, "/health", FirstClient, "https");
        var second = await GetAsync(host, remoteIp, "/health", SecondClient, "https");

        Assert.Equal(remoteIp, first.Connection.RemoteIpAddress?.ToString());
        Assert.Equal("http", first.Request.Scheme);
        Assert.Equal(StatusCodes.Status200OK, first.Response.StatusCode);
        Assert.Equal(StatusCodes.Status429TooManyRequests, second.Response.StatusCode);
    }

    [Theory]
    [InlineData(Proxy, null, "::ffff:198.51.100.10")]
    [InlineData(null, "2001:db8:1::/64", "2001:db8:1::10")]
    public async Task Explicit_proxy_or_network_forwards_one_hop(string? knownProxy, string? knownNetwork, string peer)
    {
        using var host = CreateHost(globalLimit: 1, knownProxy: knownProxy, knownNetwork: knownNetwork);
        var first = await GetAsync(host, peer, "/health", $"2001:db8:2::1, {FirstClient}", "http, https");
        var second = await GetAsync(host, peer, "/health", $"2001:db8:2::2, {SecondClient}", "http, https");
        var firstAgain = await GetAsync(host, peer, "/health", $"2001:db8:2::3, {FirstClient}", "http, https");

        Assert.Equal(FirstClient, first.Connection.RemoteIpAddress?.ToString());
        Assert.Equal(SecondClient, second.Connection.RemoteIpAddress?.ToString());
        Assert.Equal("https", first.Request.Scheme);
        Assert.Equal(StatusCodes.Status200OK, first.Response.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, second.Response.StatusCode);
        Assert.Equal(StatusCodes.Status429TooManyRequests, firstAgain.Response.StatusCode);
    }

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("::/0")]
    [InlineData("invalid")]
    public void Invalid_proxy_networks_fail_configuration(string network)
    {
        using var host = CreateHost(knownNetwork: network);
        var exception = Assert.Throws<InvalidOperationException>(() => host.CreateClient());
        Assert.Contains("ForwardedHeaders:KnownNetworks:0", exception.Message);
    }

    [Fact]
    public async Task Render_marker_alone_does_not_enable_forwarding()
    {
        using var host = CreateHost(render: true);
        var response = await GetAsync(host, Proxy, "/health", FirstClient, "https");

        Assert.Equal(Proxy, response.Connection.RemoteIpAddress?.ToString());
        Assert.Equal("http", response.Request.Scheme);
    }

    [Fact]
    public async Task Normal_session_and_dashboard_preserve_authorization_and_csrf()
    {
        using var host = CreateHost(generalLimit: 10);
        using var client = CreateClient(host);
        using var anonymous = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        await RegisterAsync(client, "dashboard@tests.local");
        foreach (var path in new[] { "/api/auth/me", "/api/dashboard/me", "/api/favoritos", "/api/categorias" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var admin = await client.GetAsync("/api/admin/categorias");
        Assert.Equal(HttpStatusCode.Forbidden, admin.StatusCode);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var missingCsrf = await client.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        await RefreshCsrfAsync(client);
        using var logout = await client.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
    }

    private WebApplicationFactory<Program> CreateHost(int globalLimit = 20, string? knownProxy = null, string? knownNetwork = null, bool render = false, int generalLimit = 8) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["RateLimiting:Testing:auth"] = "2",
                ["RateLimiting:Testing:sensitive"] = "3",
                ["RateLimiting:Testing:general"] = generalLimit.ToString(CultureInfo.InvariantCulture),
                ["RateLimiting:Testing:global"] = globalLimit.ToString(CultureInfo.InvariantCulture),
                ["ForwardedHeaders:KnownProxies:0"] = knownProxy,
                ["ForwardedHeaders:KnownNetworks:0"] = knownNetwork,
                ["RENDER"] = render ? "true" : "false"
            };
            configuration.AddInMemoryCollection(settings.Where(pair => pair.Value is not null));
        }));

    private static HttpClient CreateClient(WebApplicationFactory<Program> host, string remoteIp = FirstClient) =>
        new(new CookieContainerHandler
        {
            InnerHandler = host.Server.CreateHandler(context => context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp))
        }) { BaseAddress = host.Server.BaseAddress };

    private static Task<HttpContext> GetAsync(WebApplicationFactory<Program> host, string? remoteIp, string path, string? forwardedFor = null, string? forwardedProto = null) =>
        host.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = remoteIp is null ? null : IPAddress.Parse(remoteIp);
            context.Request.Method = HttpMethods.Get;
            context.Request.Scheme = "http";
            context.Request.Path = path;
            context.Request.Headers["X-Forwarded-For"] = forwardedFor;
            context.Request.Headers["X-Forwarded-Proto"] = forwardedProto;
        });

    private static async Task RegisterAsync(HttpClient client, string email)
    {
        await RefreshCsrfAsync(client);
        using var response = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest("Rate Limit Tests", email, "Admin12"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await RefreshCsrfAsync(client);
    }

    private static async Task RefreshCsrfAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/csrf");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", data.RootElement.GetProperty("data").GetProperty("token").GetString());
    }

    private static async Task AssertPostStatusAsync(HttpClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.PostAsJsonAsync(path, new { });
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task AssertRateLimitResponseAsync(HttpResponseMessage response)
    {
        var retryAfter = Assert.IsType<TimeSpan>(response.Headers.RetryAfter?.Delta);
        Assert.InRange(retryAfter.TotalSeconds, 1, 60);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    public void Dispose() => _factory.Dispose();
}
