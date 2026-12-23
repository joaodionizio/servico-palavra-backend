using Microsoft.AspNetCore.Identity;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Infrastructure.Persistence;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Infrastructure;
using ServicoPalavra.Infrastructure.Email;

namespace ServicoPalavra.IntegrationTests;

public sealed class BrevoPasswordResetEmailTests
{
    private const string Address = "recipient@example.invalid";
    private const string From = "sender@example.invalid";
    private const string ApiKey = "fake-api-key-for-http-simulation";
    private const string Token = "fake-reset-token_123-abc";
    private const string Name = "<Ana & Família>";
    private const string Origin = "https://servico-teste.vercel.app";
    private const string MessageId = "fake-provider-message-id";
    private static readonly Guid UserId = Guid.Parse("333bbefb-61ee-4ca6-aa67-f05cc248ab4a");
    private static readonly string ResetUrl = $"{Origin}/redefinir-senha#userId={UserId}&token={Token}";
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("html", "htmlContent", "textContent")]
    [InlineData("text", "textContent", "htmlContent")]
    public async Task Sends_compatible_link_and_requested_body_and_reports_provider_acceptance(
        string format, string bodyProperty, string otherBodyProperty)
    {
        using var host = new TestServices(async (request, cancellationToken) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.brevo.com/v3/smtp/email", request.RequestUri!.AbsoluteUri);
            Assert.Equal(ApiKey, Assert.Single(request.Headers.GetValues("api-key")));
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            using var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            var payload = json.RootElement;
            var sender = payload.GetProperty("sender");
            Assert.Equal(From, sender.GetProperty("email").GetString());
            Assert.Equal("Equipe do Serviço da Palavra", sender.GetProperty("name").GetString());
            var recipient = Assert.Single(payload.GetProperty("to").EnumerateArray());
            Assert.Equal(Address, recipient.GetProperty("email").GetString());
            Assert.False(recipient.GetProperty("contactPixelTrackingConsent").GetBoolean());
            Assert.True(recipient.GetProperty("removeTrackingPixel").GetBoolean());
            Assert.Equal("Redefinição de senha — Serviço da Palavra", payload.GetProperty("subject").GetString());
            Assert.False(payload.TryGetProperty(otherBodyProperty, out _));

            var body = payload.GetProperty(bodyProperty).GetString()!;
            Assert.Contains("Serviço da Palavra — Sentinelas da Manhã", body);
            Assert.Contains("Recebemos uma solicitação para redefinir", body);
            Assert.Contains("Redefinir minha senha", body);
            Assert.Contains("válido por uma hora", body);
            Assert.Contains("pode ignorar esta mensagem", body);
            if (format == "html")
            {
                Assert.Contains($"href=\"{WebUtility.HtmlEncode(ResetUrl)}\"", body);
                Assert.Contains(WebUtility.HtmlEncode(Name), body);
                Assert.DoesNotContain(Name, body);
                Assert.Contains("#004b87", body);
                Assert.Contains("#ffffff", body);
                Assert.DoesNotContain("<img", body, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("src=", body, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                Assert.Contains(ResetUrl, body);
                Assert.Contains(Name, body);
                Assert.DoesNotContain("<html", body);
            }

            return Accepted();
        }, ("Email:Brevo:BodyFormat", format));

        var acceptance = await SendAsync(host.Sender);

        Assert.Equal(MessageId, acceptance.ProviderMessageId);
        Assert.Equal(1, host.Requests);
    }

    [Theory]
    [InlineData("Email:Brevo:ApiKey", null)]
    [InlineData("Email:Brevo:ApiKey", "bad\r\nkey")]
    [InlineData("Email:Brevo:FromAddress", "Sender <sender@example.invalid>")]
    [InlineData("Email:Brevo:FromName", " ")]
    [InlineData("FRONTEND_BASE_URL", "http://servico-teste.vercel.app")]
    [InlineData("FRONTEND_BASE_URL", "https://servico-teste.vercel.app?path=reset")]
    [InlineData("FRONTEND_BASE_URL", "https://name:secret@servico-teste.vercel.app")]
    [InlineData("Email:Brevo:TimeoutSeconds", "0")]
    [InlineData("Email:Brevo:BodyFormat", "both")]
    public async Task Rejects_invalid_configuration_before_sending(string key, string? value)
    {
        using var host = new TestServices((_, _) => Task.FromResult(Accepted()), (key, value));

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() => SendAsync(host.Sender));

        Assert.Equal(PasswordResetEmailFailure.InvalidConfiguration, error.Failure);
        Assert.Null(error.InnerException);
        Assert.Equal(0, host.Requests);
    }

    [Theory]
    [InlineData(401, "unauthorized", PasswordResetEmailFailure.AuthenticationRejected)]
    [InlineData(403, "permission_denied", PasswordResetEmailFailure.AuthenticationRejected)]
    [InlineData(400, "invalid_parameter", PasswordResetEmailFailure.Rejected)]
    [InlineData(402, "account_under_validation", PasswordResetEmailFailure.Rejected)]
    [InlineData(402, "not_enough_credits", PasswordResetEmailFailure.QuotaExhausted)]
    [InlineData(400, "not_enough_credits", PasswordResetEmailFailure.QuotaExhausted)]
    [InlineData(429, "not_enough_credits", PasswordResetEmailFailure.QuotaExhausted)]
    [InlineData(429, "too_many_requests", PasswordResetEmailFailure.RateLimited)]
    [InlineData(408, null, PasswordResetEmailFailure.TransientFailure)]
    [InlineData(500, null, PasswordResetEmailFailure.TransientFailure)]
    [InlineData(503, null, PasswordResetEmailFailure.TransientFailure)]
    [InlineData(307, null, PasswordResetEmailFailure.Rejected)]
    [InlineData(200, null, PasswordResetEmailFailure.InvalidResponse)]
    [InlineData(201, null, PasswordResetEmailFailure.InvalidResponse)]
    public async Task Classifies_responses_without_retrying(int status, string? code, PasswordResetEmailFailure expected)
    {
        using var host = new TestServices((_, _) => Task.FromResult(Rejected(status, code)));

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() => SendAsync(host.Sender));

        Assert.Equal(expected, error.Failure);
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(ApiKey, error.ToString());
        Assert.Equal(1, host.Requests);
    }

    [Theory]
    [InlineData(429, "too_many_requests", "delta", 23)]
    [InlineData(429, "too_many_requests", "date", 47)]
    [InlineData(429, "too_many_requests", null, 90)]
    [InlineData(429, "not_enough_credits", null, null)]
    [InlineData(429, "not_enough_credits", "date", 47)]
    [InlineData(503, null, "delta", 23)]
    [InlineData(400, "invalid_parameter", "delta", null)]
    public async Task Preserves_retry_timing_and_uses_rate_window_only_for_throttling(
        int status, string? code, string? header, int? expectedSeconds)
    {
        using var host = new TestServices((_, _) =>
        {
            var response = Rejected(status, code);
            response.Headers.Add("x-sib-ratelimit-reset", "90");
            response.Headers.RetryAfter = header switch
            {
                "date" => new RetryConditionHeaderValue(Now.AddSeconds(47)),
                "delta" => new RetryConditionHeaderValue(TimeSpan.FromSeconds(23)),
                _ => null
            };
            return Task.FromResult(response);
        });

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() => SendAsync(host.Sender));

        Assert.Equal(expectedSeconds is int seconds ? TimeSpan.FromSeconds(seconds) : null, error.RetryAfter);
        Assert.Equal(1, host.Requests);
    }

    [Fact]
    public async Task Classifies_network_failure_without_exposing_raw_exception()
    {
        using var host = new TestServices((_, _) => throw new HttpRequestException($"{ApiKey} {ResetUrl}"));

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() => SendAsync(host.Sender));

        Assert.Equal(PasswordResetEmailFailure.TransientFailure, error.Failure);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(ApiKey, error.ToString());
        Assert.DoesNotContain(Token, error.ToString());
        Assert.Equal(1, host.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deadline_covers_response_headers_and_body(bool stallBody)
    {
        using var host = new TestServices(async (_, token) =>
        {
            if (stallBody)
            {
                return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StalledContent() };
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Accepted();
        }, ("Email:Brevo:TimeoutSeconds", "1"));

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() =>
            SendAsync(host.Sender).WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(PasswordResetEmailFailure.TimedOut, error.Failure);
        Assert.Equal(1, host.Requests);
    }

    [Fact]
    public async Task Preserves_caller_cancellation_without_classifying_it_as_timeout()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        using var host = new TestServices(async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Accepted();
        });
        var sending = SendAsync(host.Sender, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SendAsync(host.Sender, cancellation.Token));
        Assert.Equal(1, host.Requests);
    }

    [Fact]
    public async Task Worker_logs_sanitized_failure_and_continues_to_provider_acceptance()
    {
        var call = 0;
        using var host = new TestServices((_, _) => Interlocked.Increment(ref call) switch
        {
            1 => Task.FromResult(Rejected(429, "not_enough_credits")),
            2 => throw new InvalidOperationException($"{Address} {ResetUrl} {ApiKey} {Name}"),
            _ => Task.FromResult(Accepted())
        });
        await PasswordResetWorkerTestSetup.SeedAndEnqueueAsync(host.Root, 3, Address, Name);
        var worker = host.Root.GetServices<IHostedService>().OfType<PasswordResetEmailWorker>().Single();

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await host.Log.Accepted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        Assert.Equal(3, host.Requests);
        var logs = string.Join('\n', host.Log.Entries);
        Assert.Contains("QuotaExhausted", logs);
        Assert.Contains("429", logs);
        Assert.Contains("Falha inesperada", logs);
        Assert.Contains("aceito pelo provedor", logs);
        foreach (var secret in new[] { Address, From, ApiKey, ResetUrl, Token, MessageId, Name, "echoed body" })
        {
            Assert.DoesNotContain(secret, logs);
        }
    }

    private static Task<PasswordResetEmailAcceptance> SendAsync(
        IPasswordResetEmailSender sender, CancellationToken token = default) =>
        sender.SendPasswordResetAsync(Address, Name, UserId, Token, token);

    private static HttpResponseMessage Accepted() => new(HttpStatusCode.Created)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { messageId = MessageId }))
    };

    private static HttpResponseMessage Rejected(int status, string? code) => new((HttpStatusCode)status)
    {
        Content = new StringContent(JsonSerializer.Serialize(
            new { code, message = $"echoed body: {Address} {ResetUrl} {ApiKey}" }))
    };

    private sealed class TestServices : IDisposable
    {
        private readonly IServiceScope _scope;
        private readonly SimulatedBrevo _handler;
        private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"email-transport-{Guid.NewGuid():N}.db");

        public TestServices(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond,
            params (string Key, string? Value)[] overrides)
        {
            var values = new Dictionary<string, string?>
            {
                ["Email:PasswordReset:Provider"] = "brevo",
                ["FRONTEND_BASE_URL"] = Origin,
                ["DATABASE_PROVIDER"] = "sqlite",
                ["ConnectionStrings:DefaultConnection"] = $"Data Source={_dbPath};Pooling=False",
                ["Maintenance:Mode"] = "open",
                ["Email:PasswordReset:Enabled"] = "true",
                ["Email:PasswordReset:Queue:HmacKey"] = new string('a', 64),
                ["Email:Brevo:ApiKey"] = ApiKey,
                ["Email:Brevo:FromAddress"] = From,
                ["Email:Brevo:FromName"] = "Equipe do Serviço da Palavra"
            };
            foreach (var (key, value) in overrides)
            {
                values[key] = value;
            }

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(Log));
            services.AddInfrastructure(configuration, allowPasswordRecoveryForTests: true);
            services.AddIdentityCore<ApplicationUser>().AddEntityFrameworkStores<AppDbContext>().AddDefaultTokenProviders();
            services.AddSingleton<TimeProvider>(new FixedClock());
            _handler = new SimulatedBrevo(respond);
            services.AddHttpClient(nameof(IPasswordResetEmailSender)).ConfigurePrimaryHttpMessageHandler(() => _handler);
            Root = services.BuildServiceProvider();
            _scope = Root.CreateScope();
            Sender = _scope.ServiceProvider.GetRequiredService<IPasswordResetEmailSender>();
        }

        public ServiceProvider Root { get; }
        public IPasswordResetEmailSender Sender { get; }
        public LogCapture Log { get; } = new();
        public int Requests => _handler.Requests;

        public void Dispose()
        {
            _scope.Dispose();
            Root.Dispose();
            File.Delete(_dbPath);
        }
    }

    private sealed class SimulatedBrevo(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int _requests;
        public int Requests => Volatile.Read(ref _requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            return respond(request, cancellationToken);
        }
    }

    private sealed class StalledContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new NotSupportedException();

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token) =>
            Task.Delay(Timeout.InfiniteTimeSpan, token);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class LogCapture : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Entries { get; } = new();
        public TaskCompletionSource Accepted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Dispose() { }

        public void Log<TState>(
            LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, error);
            Entries.Enqueue(error is null ? message : $"{message} {error}");
            if (message.Contains("aceito pelo provedor", StringComparison.Ordinal))
            {
                Accepted.TrySetResult();
            }
        }
    }
}
