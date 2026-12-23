using Microsoft.AspNetCore.Identity;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Infrastructure.Persistence;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Infrastructure;
using ServicoPalavra.Infrastructure.Email;

namespace ServicoPalavra.IntegrationTests;

public sealed class MailjetPasswordResetEmailTests
{
    private const string Address = "recipient@example.invalid";
    private const string From = "sender@example.invalid";
    private const string ApiKey = "fake-mailjet-api-key";
    private const string SecretKey = "fake-mailjet-secret-key";
    private const string Name = "<Ana & Família>";
    private const string Token = "fake-reset-token_123-abc";
    private const string Origin = "https://servico-teste.vercel.app";
    private const string MessageId = "456789012345678900";
    private static readonly Guid UserId = Guid.Parse("333bbefb-61ee-4ca6-aa67-f05cc248ab4a");
    private static readonly string ResetUrl = $"{Origin}/redefinir-senha#userId={UserId}&token={Token}";
    private static readonly string BasicCredentials = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{ApiKey}:{SecretKey}"));
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null)]
    [InlineData(" Mailjet ")]
    public async Task Sends_one_message_with_both_formats_and_tracking_disabled(string? selectedProvider)
    {
        using var host = new TestServices(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.mailjet.com/v3.1/send", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
            Assert.Equal(BasicCredentials, request.Headers.Authorization.Parameter);
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            using var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
            var payload = json.RootElement;
            Assert.False(payload.GetProperty("SandboxMode").GetBoolean());
            var message = Assert.Single(payload.GetProperty("Messages").EnumerateArray());
            var sender = message.GetProperty("From");
            Assert.Equal(From, sender.GetProperty("Email").GetString());
            Assert.Equal("Serviço da Palavra — Sentinelas da Manhã", sender.GetProperty("Name").GetString());
            Assert.Equal(Address, Assert.Single(message.GetProperty("To").EnumerateArray()).GetProperty("Email").GetString());
            Assert.Equal("disabled", message.GetProperty("TrackOpens").GetString());
            Assert.Equal("disabled", message.GetProperty("TrackClicks").GetString());
            Assert.Equal("Redefinição de senha — Serviço da Palavra", message.GetProperty("Subject").GetString());

            var html = message.GetProperty("HTMLPart").GetString()!;
            var plain = message.GetProperty("TextPart").GetString()!;
            foreach (var body in new[] { html, plain })
            {
                Assert.Contains("Serviço da Palavra — Sentinelas da Manhã", body);
                Assert.Contains("Recebemos uma solicitação para redefinir", body);
                Assert.Contains("Redefinir minha senha", body);
                Assert.Contains("válido por uma hora", body);
                Assert.Contains("pode ignorar esta mensagem", body);
            }

            Assert.Contains($"href=\"{WebUtility.HtmlEncode(ResetUrl)}\"", html);
            Assert.Contains(WebUtility.HtmlEncode(Name), html);
            Assert.Contains("#004b87", html);
            Assert.Contains("#ffffff", html);
            Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("src=", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(ResetUrl, plain);
            Assert.Contains(Name, plain);
            return Accepted();
        }, ("Email:PasswordReset:Provider", selectedProvider));

        var acceptance = await SendAsync(host.Sender);

        Assert.Equal(MessageId, acceptance.ProviderMessageId);
        Assert.Equal(1, host.Requests);
        Assert.Single(host.Scope.ServiceProvider.GetServices<IPasswordResetEmailSender>());
    }

    [Theory]
    [InlineData("smtp", "SmtpPasswordResetEmailSender")]
    [InlineData("brevo", "BrevoPasswordResetEmailSender")]
    public void Legacy_providers_are_selected_explicitly(string provider, string senderType)
    {
        using var host = new TestServices((_, _) => throw new InvalidOperationException(),
            ("Email:PasswordReset:Provider", provider));

        Assert.Equal(senderType, host.Sender.GetType().Name);
        Assert.Single(host.Scope.ServiceProvider.GetServices<IPasswordResetEmailSender>());
        Assert.Equal(0, host.Requests);
    }

    [Theory]
    [InlineData("Email:Mailjet:ApiKey", null)]
    [InlineData("Email:Mailjet:ApiKey", "bad:key")]
    [InlineData("Email:Mailjet:SecretKey", null)]
    [InlineData("Email:Mailjet:SecretKey", "bad\r\nsecret")]
    [InlineData("Email:Mailjet:FromAddress", "Sender <sender@example.invalid>")]
    [InlineData("Email:Mailjet:FromName", " ")]
    [InlineData("FRONTEND_BASE_URL", null)]
    [InlineData("FRONTEND_BASE_URL", "http://servico-teste.vercel.app")]
    [InlineData("FRONTEND_BASE_URL", "https://servico-teste.vercel.app/path")]
    [InlineData("FRONTEND_BASE_URL", "https://servico-teste.vercel.app?path=reset")]
    [InlineData("FRONTEND_BASE_URL", "https://name:secret@servico-teste.vercel.app")]
    [InlineData("FRONTEND_BASE_URL", "https://servico-teste.vercel.app/#fragment")]
    [InlineData("Email:Mailjet:TimeoutSeconds", "61")]
    public async Task Invalid_configuration_fails_before_sending(string key, string? value)
    {
        using var host = new TestServices((_, _) => Task.FromResult(Accepted()), (key, value));

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() => SendAsync(host.Sender));

        Assert.Equal(PasswordResetEmailFailure.InvalidConfiguration, error.Failure);
        Assert.Equal(0, host.Requests);
        Assert.Null(error.InnerException);
    }

    [Theory]
    [InlineData(401, PasswordResetEmailFailure.AuthenticationRejected)]
    [InlineData(403, PasswordResetEmailFailure.Rejected)]
    [InlineData(400, PasswordResetEmailFailure.Rejected)]
    [InlineData(429, PasswordResetEmailFailure.RateLimited)]
    [InlineData(408, PasswordResetEmailFailure.TransientFailure)]
    [InlineData(500, PasswordResetEmailFailure.TransientFailure)]
    [InlineData(503, PasswordResetEmailFailure.TransientFailure)]
    [InlineData(307, PasswordResetEmailFailure.Rejected)]
    [InlineData(201, PasswordResetEmailFailure.InvalidResponse)]
    public async Task Classifies_http_status_without_retrying_or_switching_provider(
        int status, PasswordResetEmailFailure expected)
    {
        using var host = new TestServices((_, _) => Task.FromResult(Response(status, SensitiveErrorBody())));

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() => SendAsync(host.Sender));

        Assert.Equal(expected, error.Failure);
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(SecretKey, error.ToString());
        Assert.Equal(1, host.Requests);
    }

    [Theory]
    [InlineData(401, PasswordResetEmailFailure.AuthenticationRejected)]
    [InlineData(403, PasswordResetEmailFailure.Rejected)]
    [InlineData(400, PasswordResetEmailFailure.Rejected)]
    [InlineData(429, PasswordResetEmailFailure.RateLimited)]
    [InlineData(503, PasswordResetEmailFailure.TransientFailure)]
    public async Task Http_success_with_individual_message_error_is_a_failure(
        int status, PasswordResetEmailFailure expected)
    {
        using var host = new TestServices((_, _) => Task.FromResult(MessageErrors(status)));

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() => SendAsync(host.Sender));

        Assert.Equal(expected, error.Failure);
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Equal(1, host.Requests);
    }

    [Fact]
    public async Task Definitive_message_error_takes_precedence_over_temporary_error()
    {
        using var host = new TestServices((_, _) => Task.FromResult(MessageErrors(429, 400)));

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() => SendAsync(host.Sender));

        Assert.Equal(PasswordResetEmailFailure.Rejected, error.Failure);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal(1, host.Requests);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"Messages\":[]}")]
    [InlineData("{\"Messages\":[{\"Status\":\"success\",\"To\":[]}]}")]
    [InlineData("{\"Messages\":[{\"Status\":\"error\"}]}")]
    [InlineData("{\"Messages\":[{\"Status\":\"error\",\"Errors\":[{\"StatusCode\":200}]}]}")]
    [InlineData("{\"Messages\":[{\"Status\":\"success\",\"To\":[{\"Email\":\"recipient@example.invalid\",\"MessageID\":0}]}]}")]
    [InlineData("{\"Messages\":[{\"Status\":\"success\",\"To\":[{\"Email\":\"different@example.invalid\",\"MessageID\":42}]}]}")]
    [InlineData("{\"Messages\":[{\"Status\":\"success\",\"Errors\":[{\"StatusCode\":400}],\"To\":[{\"Email\":\"recipient@example.invalid\",\"MessageID\":42}]}]}")]
    public async Task Unverifiable_http_success_is_an_indeterminate_result(string json)
    {
        using var host = new TestServices((_, _) => Task.FromResult(Response(200, json)));

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() => SendAsync(host.Sender));

        Assert.Equal(PasswordResetEmailFailure.InvalidResponse, error.Failure);
        Assert.Equal(HttpStatusCode.OK, error.StatusCode);
        Assert.Equal(1, host.Requests);
    }

    [Theory]
    [InlineData(429, false, false, 23)]
    [InlineData(429, true, true, 47)]
    [InlineData(503, false, true, 47)]
    [InlineData(400, false, false, null)]
    public async Task Preserves_retry_after_from_outer_or_individual_status(
        int status, bool individualError, bool absolute, int? expectedSeconds)
    {
        using var host = new TestServices((_, _) =>
        {
            var response = individualError ? MessageErrors(status) : Response(status, SensitiveErrorBody());
            response.Headers.RetryAfter = absolute
                ? new RetryConditionHeaderValue(Now.AddSeconds(47))
                : new RetryConditionHeaderValue(TimeSpan.FromSeconds(23));
            return Task.FromResult(response);
        });

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() => SendAsync(host.Sender));

        Assert.Equal(expectedSeconds is int seconds ? TimeSpan.FromSeconds(seconds) : null, error.RetryAfter);
        Assert.Equal(1, host.Requests);
    }

    [Fact]
    public async Task Network_failure_does_not_include_provider_exception_or_switch_provider()
    {
        using var host = new TestServices((_, _) => throw new HttpRequestException(SensitiveErrorBody()));

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() => SendAsync(host.Sender));

        Assert.Equal(PasswordResetEmailFailure.TransientFailure, error.Failure);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(Token, error.ToString());
        Assert.DoesNotContain(SecretKey, error.ToString());
        Assert.Equal(1, host.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deadline_covers_headers_and_body(bool stallBody)
    {
        using var host = new TestServices(async (_, token) =>
        {
            if (stallBody)
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StalledContent() };
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Accepted();
        }, ("Email:Mailjet:TimeoutSeconds", "1"));

        var error = await Assert.ThrowsAsync<PasswordResetEmailException>(() =>
            SendAsync(host.Sender).WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(PasswordResetEmailFailure.TimedOut, error.Failure);
        Assert.Equal(1, host.Requests);
    }

    [Fact]
    public async Task Caller_cancellation_is_preserved()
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
    public async Task Worker_logs_only_sanitized_categories_and_provider_acceptance()
    {
        var calls = 0;
        var actualSensitiveValues = new ConcurrentQueue<string>();
        using var host = new TestServices(async (request, cancellationToken) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var message = json.RootElement.GetProperty("Messages")[0];
            var recipient = message.GetProperty("To")[0].GetProperty("Email").GetString()!;
            var link = message.GetProperty("TextPart").GetString()!.Split('\n')
                .Single(line => line.StartsWith("https://", StringComparison.Ordinal)).Trim();
            actualSensitiveValues.Enqueue(recipient);
            actualSensitiveValues.Enqueue(link);
            actualSensitiveValues.Enqueue(link[(link.IndexOf("&token=", StringComparison.Ordinal) + 7)..]);
            return Interlocked.Increment(ref calls) switch
            {
                1 => MessageErrors(429),
                2 => throw new HttpRequestException(SensitiveErrorBody()),
                3 => throw new InvalidOperationException(SensitiveErrorBody()),
                _ => Accepted(recipient)
            };
        });
        await PasswordResetWorkerTestSetup.SeedAndEnqueueAsync(host.Root, 4, Address, Name);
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

        Assert.Equal(4, host.Requests);
        var logs = string.Join('\n', host.Log.Entries);
        Assert.Contains("RateLimited", logs);
        Assert.Contains("TransientFailure", logs);
        Assert.Contains("Falha inesperada", logs);
        Assert.Contains("aceito pelo provedor", logs);
        foreach (var secret in new[] { Address, From, ApiKey, SecretKey, BasicCredentials, Token, ResetUrl, Name, MessageId, "echoed body" })
        {
            Assert.DoesNotContain(secret, logs);
        }
        foreach (var secret in actualSensitiveValues)
        {
            Assert.DoesNotContain(secret, logs);
        }
    }

    private static Task<PasswordResetEmailAcceptance> SendAsync(
        IPasswordResetEmailSender sender, CancellationToken token = default) =>
        sender.SendPasswordResetAsync(Address, Name, UserId, Token, token);

    private static HttpResponseMessage Accepted(string address = Address) => Response(200, JsonSerializer.Serialize(new
    {
        Messages = new[] { new { Status = "success", To = new[] { new { Email = address, MessageID = 456789012345678900L } } } }
    }));

    private static HttpResponseMessage MessageErrors(params int[] codes) => Response(200, JsonSerializer.Serialize(new
    {
        Messages = new[] { new { Status = "error", Errors = codes.Select(code => new { StatusCode = code, ErrorMessage = SensitiveErrorBody() }) } }
    }));

    private static string SensitiveErrorBody() => $"echoed body: {Address} {From} {Name} {ResetUrl} {ApiKey} {SecretKey} {BasicCredentials}";

    private static HttpResponseMessage Response(int status, string body) => new((HttpStatusCode)status)
    {
        Content = new StringContent(body)
    };

    private sealed class TestServices : IDisposable
    {
        private readonly SimulatedMailjet _handler;
        private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"email-transport-{Guid.NewGuid():N}.db");

        public TestServices(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond,
            params (string Key, string? Value)[] overrides)
        {
            var values = new Dictionary<string, string?>
            {
                ["FRONTEND_BASE_URL"] = Origin,
                ["DATABASE_PROVIDER"] = "sqlite",
                ["ConnectionStrings:DefaultConnection"] = $"Data Source={_dbPath};Pooling=False",
                ["Maintenance:Mode"] = "open",
                ["Email:PasswordReset:Enabled"] = "true",
                ["Email:PasswordReset:Queue:HmacKey"] = new string('a', 64),
                ["Email:Mailjet:ApiKey"] = ApiKey,
                ["Email:Mailjet:SecretKey"] = SecretKey,
                ["Email:Mailjet:FromAddress"] = From,
                ["Email:Mailjet:FromName"] = "Serviço da Palavra — Sentinelas da Manhã",
                ["Email:Brevo:ApiKey"] = "unused-fake-brevo-key",
                ["Email:Brevo:FromAddress"] = From,
                ["Email:Brevo:FromName"] = "Serviço da Palavra"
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
            _handler = new SimulatedMailjet(respond);
            services.AddHttpClient(nameof(IPasswordResetEmailSender)).ConfigurePrimaryHttpMessageHandler(() => _handler);
            Root = services.BuildServiceProvider();
            Scope = Root.CreateScope();
            Sender = Scope.ServiceProvider.GetRequiredService<IPasswordResetEmailSender>();
        }

        public ServiceProvider Root { get; }
        public IServiceScope Scope { get; }
        public IPasswordResetEmailSender Sender { get; }
        public LogCapture Log { get; } = new();
        public int Requests => _handler.Requests;

        public void Dispose()
        {
            Scope.Dispose();
            Root.Dispose();
            File.Delete(_dbPath);
        }
    }

    private sealed class SimulatedMailjet(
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
