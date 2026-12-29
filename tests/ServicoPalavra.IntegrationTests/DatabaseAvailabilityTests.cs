using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using ServicoPalavra.Application.Auth;

namespace ServicoPalavra.IntegrationTests;

public sealed class DatabaseAvailabilityTests
{
    [Fact]
    public async Task Temporary_database_failures_preserve_the_ticket_and_never_authorize_without_validation()
    {
        var fault = new DatabaseFault();
        using var factory = new SecurityWebApplicationFactory(null, fault) { RecoveryEnabled = false };
        using var client = factory.CreateClient();
        using var csrf = JsonDocument.Parse(await (await client.GetAsync("/api/auth/csrf")).Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf.RootElement.GetProperty("data").GetProperty("token").GetString());
        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@tests.local", "Admin12"));
        login.EnsureSuccessStatusCode();
        using var anonymous = factory.CreateClient();

        foreach (var error in new Exception[]
        {
            new NpgsqlException("synthetic detail", new TimeoutException()),
            new PostgresException("synthetic detail", "ERROR", "ERROR", "57P01"),
            new PostgresException("synthetic detail", "ERROR", "ERROR", "57014")
        })
        {
            fault.Error = error;
            using var protectedResponse = await client.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, protectedResponse.StatusCode);
            Assert.False(protectedResponse.Headers.TryGetValues("Set-Cookie", out _));
            Assert.DoesNotContain("synthetic detail", await protectedResponse.Content.ReadAsStringAsync());
            using var publicResponse = await anonymous.GetAsync("/api/conteudos");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, publicResponse.StatusCode);

            fault.Error = null;
            using var recovered = await client.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        }

        foreach (var code in new[] { "23505", "08007" })
        {
            fault.Error = new PostgresException("synthetic detail", "ERROR", "ERROR", code);
            using var unclassified = await anonymous.GetAsync("/api/conteudos");
            Assert.Equal(HttpStatusCode.InternalServerError, unclassified.StatusCode);
        }
        fault.Error = null;
    }

    private sealed class DatabaseFault : DbCommandInterceptor
    {
        public Exception? Error { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (Error is { } error) throw error;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
