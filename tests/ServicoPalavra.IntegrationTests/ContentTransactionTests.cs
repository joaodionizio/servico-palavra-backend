using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Application.Common;
using ServicoPalavra.Application.Conteudos;
using ServicoPalavra.Domain.Enums;
using ServicoPalavra.Infrastructure.Persistence;

namespace ServicoPalavra.IntegrationTests;

public sealed class ContentTransactionTests : IClassFixture<ContentTransactionFixture>
{
    private const string Endpoint = "/api/admin/conteudos";
    private readonly ContentTransactionFixture _fixture;
    private SecurityWebApplicationFactory Factory => _fixture.Factory;

    public ContentTransactionTests(ContentTransactionFixture fixture) => _fixture = fixture;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Omitted_or_null_materials_preserve_existing_rows(bool includeNull)
    {
        using var admin = await CreateAdminClientAsync();
        var (id, original) = await CreateContentAsync(admin);
        var before = await ReadMaterialsAsync(id);

        var update = new Dictionary<string, object?>
        {
            ["titulo"] = "Titulo atualizado",
            ["slug"] = original.Slug,
            ["descricao"] = "Descricao atualizada",
            ["tipo"] = TipoConteudo.Video,
            ["origem"] = OrigemConteudo.YouTube,
            ["url"] = "https://www.youtube.com/watch?v=dQw4w9WgXcQ"
        };
        if (includeNull)
        {
            update["materiaisApoio"] = null;
        }

        var response = await PutAsync(admin, id, update);
        Assert.Equal("Titulo atualizado", response.Titulo);
        Assert.Equal("Descricao atualizada", response.Descricao);
        await AssertResponseMatchesDetailAsync(admin, response);
        Assert.Equal(before, await ReadMaterialsAsync(id));
    }

    [Fact]
    public async Task Empty_list_removes_all_materials()
    {
        using var admin = await CreateAdminClientAsync();
        var (id, original) = await CreateContentAsync(admin);
        Assert.Single(await ReadMaterialsAsync(id));

        var response = await PutAsync(admin, id, original with { MateriaisApoio = [] });

        var detail = await AssertResponseMatchesDetailAsync(admin, response);
        Assert.Empty(detail.MateriaisApoio);
        Assert.Empty(await ReadMaterialsAsync(id));
    }

    [Fact]
    public async Task Replacement_matches_persisted_content_and_leaves_other_content_untouched()
    {
        using var admin = await CreateAdminClientAsync();
        var (id, original) = await CreateContentAsync(admin);
        var (otherId, _) = await CreateContentAsync(admin);
        var previous = Assert.Single(await ReadMaterialsAsync(id));
        var otherMaterials = await ReadMaterialsAsync(otherId);

        var response = await PutAsync(admin, id, original with
        {
            Titulo = "Conteudo alterado",
            Descricao = "Nova descricao",
            MateriaisApoio = [
                new("Novo roteiro", "Material editavel", TipoMaterialApoio.Documento, "https://example.com/novo.doc", 3, false),
                new("Novo slide", null, TipoMaterialApoio.Slide, "https://example.com/novo.pdf", 1)
            ]
        });

        Assert.Equal("Conteudo alterado", response.Titulo);
        Assert.Equal("Nova descricao", response.Descricao);
        var detail = await AssertResponseMatchesDetailAsync(admin, response);
        var persisted = await ReadMaterialsAsync(id);
        Assert.Equal(persisted, detail.MateriaisApoio);
        Assert.DoesNotContain(persisted, material => material.Id == previous.Id);
        Assert.Collection(persisted,
            slide => Assert.Equal(new MaterialApoioAdminResponse(
                slide.Id, "Novo slide", null, TipoMaterialApoio.Slide, "https://example.com/novo.pdf", 1, true), slide),
            roteiro => Assert.Equal(new MaterialApoioAdminResponse(
                roteiro.Id, "Novo roteiro", "Material editavel", TipoMaterialApoio.Documento, "https://example.com/novo.doc", 3, false), roteiro));
        Assert.Equal(otherMaterials, await ReadMaterialsAsync(otherId));
    }

    [Fact]
    public Task Failed_material_insert_rolls_back_deletion_and_content_update() =>
        AssertRollbackAsync("INSERT ON \"MateriaisApoio\"");

    [Fact]
    public Task Failed_content_update_rolls_back_material_replacement() =>
        AssertRollbackAsync("UPDATE ON \"Conteudos\"");

    [Fact]
    public async Task Publishing_draft_returns_the_persisted_publication_timestamp()
    {
        using var admin = await CreateAdminClientAsync();
        var (id, draft) = await CreateContentAsync(admin, published: false);

        var response = await PutAsync(admin, id, draft with { Publicado = true });

        Assert.True(response.Publicado);
        Assert.NotNull(response.PublicadoEm);
        await AssertResponseMatchesDetailAsync(admin, response);
    }

    [Fact]
    public async Task Update_requires_admin_role_and_preserves_original_when_denied()
    {
        using var admin = await CreateAdminClientAsync();
        var (id, original) = await CreateContentAsync(admin);
        var before = await ReadMaterialsAsync(id);
        var update = original with { Titulo = "Alteracao restrita", MateriaisApoio = [] };
        using var user = Factory.CreateClient();

        await EnsureCsrfAsync(user);
        using var anonymous = await user.PutAsJsonAsync($"{Endpoint}/{id}", update);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var registration = await user.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("Usuario comum", $"materiais-{id:N}@tests.local", "StrongPass123"));
        registration.EnsureSuccessStatusCode();
        await EnsureCsrfAsync(user);
        using var forbidden = await user.PutAsJsonAsync($"{Endpoint}/{id}", update);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(original.Titulo, (await GetDetailAsync(admin, id)).Titulo);
        Assert.Equal(before, await ReadMaterialsAsync(id));

        var response = await PutAsync(admin, id, update);
        Assert.Equal(update.Titulo, response.Titulo);
        Assert.Empty(await ReadMaterialsAsync(id));
    }

    [Fact]
    public async Task Cancellation_after_bulk_delete_rolls_back_materials()
    {
        using var admin = await CreateAdminClientAsync();
        var (id, original) = await CreateContentAsync(admin);
        var before = await ReadMaterialsAsync(id);
        using var scope = Factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IConteudoService>();
        using var cancellation = new CancellationTokenSource();
        using var pause = _fixture.PauseNextMaterialDeletion();
        var task = service.UpdateAsync(id, original with { Titulo = "Cancelado", MateriaisApoio = [] }, cancellation.Token);

        try
        {
            await pause.Reached.Task.WaitAsync(ContentTransactionFixture.Timeout);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => task.WaitAsync(ContentTransactionFixture.Timeout));
        }
        finally
        {
            pause.Dispose();
            cancellation.Cancel();
        }

        Assert.Equal(original.Titulo, (await GetDetailAsync(admin, id)).Titulo);
        Assert.Equal(before, await ReadMaterialsAsync(id));
    }

    [PostgreSqlFact]
    public Task Concurrent_replacements_do_not_mix_existing_materials() =>
        AssertConcurrentReplacementAsync(createWithMaterials: true);

    [PostgreSqlFact]
    public Task Concurrent_replacements_do_not_mix_when_original_list_is_empty() =>
        AssertConcurrentReplacementAsync(createWithMaterials: false);

    [PostgreSqlFact]
    public Task Publish_waits_for_an_update_that_unpublishes() => AssertPublicationAfterUpdateAsync(publish: true);

    [PostgreSqlFact]
    public Task Unpublish_waits_for_an_update_that_publishes() => AssertPublicationAfterUpdateAsync(publish: false);

    [PostgreSqlFact]
    public async Task Opposite_patches_serialize_and_each_returns_its_own_state()
    {
        using var firstAdmin = await CreateAdminClientAsync();
        using var secondAdmin = await CreateAdminClientAsync();
        var (id, _) = await CreateContentAsync(firstAdmin, published: false);
        var materials = await ReadMaterialsAsync(id);
        using var pause = _fixture.PauseNextCommit();
        var publish = PatchPublicationAsync(firstAdmin, id, publish: true);
        Task<ConteudoResponse> unpublish;
        try
        {
            var blocker = await pause.Reached.Task.WaitAsync(ContentTransactionFixture.Timeout);
            unpublish = PatchPublicationAsync(secondAdmin, id, publish: false);
            await WaitForBlockedOperationAsync(unpublish, Assert.IsType<int>(blocker));
        }
        finally
        {
            pause.Dispose();
        }

        var responses = await Task.WhenAll(publish, unpublish).WaitAsync(ContentTransactionFixture.Timeout);
        Assert.True(responses[0].Publicado);
        Assert.NotNull(responses[0].PublicadoEm);
        Assert.False(responses[1].Publicado);
        Assert.Equal(responses[0].PublicadoEm, responses[1].PublicadoEm);
        await AssertResponseMatchesDetailAsync(secondAdmin, responses[1]);
        Assert.Equal(materials, await ReadMaterialsAsync(id));
    }

    [Fact]
    public async Task Publication_preserves_timestamp_and_content_across_repeated_patches()
    {
        using var admin = await CreateAdminClientAsync();
        var (id, _) = await CreateContentAsync(admin, published: false);
        var materials = await ReadMaterialsAsync(id);

        var draft = await PatchPublicationAsync(admin, id, publish: false, dedicatedRoute: true);
        Assert.False(draft.Publicado);
        Assert.Null(draft.PublicadoEm);
        var published = await PatchPublicationAsync(admin, id, publish: true, dedicatedRoute: true);
        Assert.True(published.Publicado);
        Assert.NotNull(published.PublicadoEm);
        await AssertResponseMatchesDetailAsync(admin, published);
        Assert.Equal(published, await PatchPublicationAsync(admin, id, publish: true));
        var unpublished = await PatchPublicationAsync(admin, id, publish: false);
        Assert.Equal(published with { Publicado = false }, unpublished);
        await AssertResponseMatchesDetailAsync(admin, unpublished);
        Assert.Equal(published, await PatchPublicationAsync(admin, id, publish: true));
        await AssertResponseMatchesDetailAsync(admin, published);
        Assert.Equal(materials, await ReadMaterialsAsync(id));
    }

    [Fact]
    public async Task Publication_of_missing_content_returns_not_found()
    {
        using var admin = await CreateAdminClientAsync();
        await EnsureCsrfAsync(admin);
        var id = Guid.NewGuid();
        using var publish = await admin.PatchAsync($"{Endpoint}/{id}/publicar", null);
        using var unpublish = await admin.PatchAsync($"{Endpoint}/{id}/despublicar", null);
        Assert.Equal(HttpStatusCode.NotFound, publish.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unpublish.StatusCode);
    }

    [PostgreSqlFact]
    public Task Patch_returns_not_found_when_concurrent_delete_wins() =>
        AssertNotFoundAfterConcurrentDeleteAsync((admin, id, _) => admin.PatchAsync($"{Endpoint}/{id}/publicar", null));

    [PostgreSqlFact]
    public Task Put_returns_not_found_when_concurrent_delete_wins() =>
        AssertNotFoundAfterConcurrentDeleteAsync((admin, id, original) => admin.PutAsJsonAsync($"{Endpoint}/{id}", original));

    [PostgreSqlFact]
    public Task Delete_returns_not_found_when_concurrent_delete_wins() =>
        AssertNotFoundAfterConcurrentDeleteAsync((admin, id, _) => admin.DeleteAsync($"{Endpoint}/{id}"));

    [PostgreSqlFact]
    public Task Delete_waits_for_patch_to_commit() => AssertDeleteAfterWriteAsync(patch: true);

    [PostgreSqlFact]
    public Task Delete_waits_for_put_to_commit() => AssertDeleteAfterWriteAsync(patch: false);

    [PostgreSqlFact]
    public async Task Publication_of_another_content_completes_while_the_first_content_is_locked()
    {
        using var firstAdmin = await CreateAdminClientAsync();
        using var secondAdmin = await CreateAdminClientAsync();
        var (firstId, _) = await CreateContentAsync(firstAdmin, published: false);
        var (secondId, _) = await CreateContentAsync(secondAdmin, published: false);
        var secondMaterials = await ReadMaterialsAsync(secondId);
        using var pause = _fixture.PauseNextCommit();
        var first = PatchPublicationAsync(firstAdmin, firstId, publish: true);
        try
        {
            await pause.Reached.Task.WaitAsync(ContentTransactionFixture.Timeout);
            Assert.False(first.IsCompleted);
            var second = await PatchPublicationAsync(secondAdmin, secondId, publish: true)
                .WaitAsync(ContentTransactionFixture.Timeout);
            Assert.True(second.Publicado);
            Assert.False(first.IsCompleted);
            Assert.False((await GetDetailAsync(secondAdmin, firstId)).Publicado);
            await AssertResponseMatchesDetailAsync(secondAdmin, second);
            Assert.Equal(secondMaterials, await ReadMaterialsAsync(secondId));
        }
        finally
        {
            pause.Dispose();
        }

        Assert.True((await first.WaitAsync(ContentTransactionFixture.Timeout)).Publicado);
    }

    [PostgreSqlFact]
    public async Task Cancellation_before_publication_commit_rolls_back_publication()
    {
        using var admin = await CreateAdminClientAsync();
        var (id, _) = await CreateContentAsync(admin, published: false);
        var before = await GetDetailAsync(admin, id);
        using var scope = Factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IConteudoService>();
        using var cancellation = new CancellationTokenSource();
        using var pause = _fixture.PauseNextCommit();
        var task = service.PublicarAsync(id, cancellation.Token);
        try
        {
            await pause.Reached.Task.WaitAsync(ContentTransactionFixture.Timeout);
            Assert.False(task.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => task.WaitAsync(ContentTransactionFixture.Timeout));
        }
        finally
        {
            cancellation.Cancel();
            pause.Dispose();
        }

        var after = await GetDetailAsync(admin, id);
        Assert.False(after.Publicado);
        Assert.Null(after.PublicadoEm);
        Assert.Equal(before.Titulo, after.Titulo);
        Assert.Equal(before.MateriaisApoio, after.MateriaisApoio);
    }

    private async Task AssertPublicationAfterUpdateAsync(bool publish)
    {
        using var firstAdmin = await CreateAdminClientAsync();
        using var secondAdmin = await CreateAdminClientAsync();
        var (id, original) = await CreateContentAsync(firstAdmin, published: publish);
        var before = await GetDetailAsync(firstAdmin, id);
        using var pause = _fixture.PauseNextCommit();
        var update = PutAsync(firstAdmin, id, original with
        {
            Titulo = "Titulo novo do PUT",
            Descricao = "Descricao nova do PUT",
            Publicado = !publish,
            MateriaisApoio = [new("Material novo", null, TipoMaterialApoio.PDF, "https://example.com/novo.pdf")]
        });
        Task<ConteudoResponse> patch;
        try
        {
            var blocker = await pause.Reached.Task.WaitAsync(ContentTransactionFixture.Timeout);
            patch = PatchPublicationAsync(secondAdmin, id, publish, dedicatedRoute: true);
            await WaitForBlockedOperationAsync(patch, Assert.IsType<int>(blocker));
        }
        finally
        {
            pause.Dispose();
        }

        var responses = await Task.WhenAll(update, patch).WaitAsync(ContentTransactionFixture.Timeout);
        Assert.Equal(!publish, responses[0].Publicado);
        Assert.Equal(publish, responses[1].Publicado);
        var detail = await AssertResponseMatchesDetailAsync(secondAdmin, responses[1]);
        Assert.Equal("Titulo novo do PUT", detail.Titulo);
        Assert.Equal("Descricao nova do PUT", detail.Descricao);
        Assert.NotNull(detail.PublicadoEm);
        Assert.Equal(publish ? before.PublicadoEm : responses[0].PublicadoEm, detail.PublicadoEm);
        Assert.Equal("Material novo", Assert.Single(detail.MateriaisApoio).Titulo);
        Assert.Equal(await ReadMaterialsAsync(id), detail.MateriaisApoio);
    }

    private async Task AssertNotFoundAfterConcurrentDeleteAsync(Func<HttpClient, Guid, ConteudoRequest, Task<HttpResponseMessage>> send)
    {
        using var admin = await CreateAdminClientAsync();
        var (id, original) = await CreateContentAsync(admin);
        await EnsureCsrfAsync(admin);
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        Assert.Equal(1, await db.Conteudos.Where(x => x.Id == id).ExecuteDeleteAsync());

        var request = send(admin, id, original);
        await WaitForBlockedOperationAsync(request, Assert.IsType<NpgsqlConnection>(db.Database.GetDbConnection()).ProcessID);
        await transaction.CommitAsync();

        using var response = await request.WaitAsync(ContentTransactionFixture.Timeout);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(await ReadMaterialsAsync(id));
    }

    private async Task AssertDeleteAfterWriteAsync(bool patch)
    {
        using var firstAdmin = await CreateAdminClientAsync();
        using var secondAdmin = await CreateAdminClientAsync();
        var (id, original) = await CreateContentAsync(firstAdmin, published: false);
        await EnsureCsrfAsync(secondAdmin);
        using var pause = _fixture.PauseNextCommit();
        var write = patch
            ? PatchPublicationAsync(firstAdmin, id, publish: true)
            : PutAsync(firstAdmin, id, original with { Publicado = true });
        Task<HttpResponseMessage> delete;
        try
        {
            var blocker = await pause.Reached.Task.WaitAsync(ContentTransactionFixture.Timeout);
            delete = secondAdmin.DeleteAsync($"{Endpoint}/{id}");
            await WaitForBlockedOperationAsync(delete, Assert.IsType<int>(blocker));
        }
        finally
        {
            pause.Dispose();
        }

        Assert.True((await write.WaitAsync(ContentTransactionFixture.Timeout)).Publicado);
        using var deleted = await delete.WaitAsync(ContentTransactionFixture.Timeout);
        using var detail = await firstAdmin.GetAsync($"{Endpoint}/{id}");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        Assert.Empty(await ReadMaterialsAsync(id));
    }

    private async Task WaitForBlockedOperationAsync(Task operation, int blocker)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(db.Database.IsNpgsql());
        using var timeout = new CancellationTokenSource(ContentTransactionFixture.Timeout);
        var blocked = db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM pg_stat_activity
            WHERE datname = current_database() AND {blocker} = ANY(pg_blocking_pids(pid))
            """);
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
        do
        {
            Assert.False(operation.IsCompleted, "The operation completed before PostgreSQL reported a lock wait.");
            if (await blocked.AnyAsync(count => count > 0, timeout.Token))
            {
                return;
            }
        }
        while (await poll.WaitForNextTickAsync(timeout.Token));
    }

    private async Task AssertConcurrentReplacementAsync(bool createWithMaterials)
    {
        using var firstAdmin = await CreateAdminClientAsync();
        using var secondAdmin = await CreateAdminClientAsync();
        var (id, original) = await CreateContentAsync(firstAdmin, createWithMaterials);
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(db.Database.IsNpgsql());
        Assert.False(db.Database.CreateExecutionStrategy().RetriesOnFailure);

        using var pause = _fixture.PauseNextMaterialDeletion();
        var first = PutAsync(firstAdmin, id, original with
        {
            Titulo = "Primeira atualizacao",
            Publicado = false,
            Destaque = true,
            MateriaisApoio = [new("Material A", null, TipoMaterialApoio.PDF, "https://example.com/a.pdf")]
        });
        Task<ConteudoResponse>? second = null;
        try
        {
            var blocker = await pause.Reached.Task.WaitAsync(ContentTransactionFixture.Timeout);
            second = PutAsync(secondAdmin, id, original with
            {
                Titulo = "Segunda atualizacao",
                Publicado = null,
                Destaque = null,
                MateriaisApoio = [new("Material B", null, TipoMaterialApoio.PDF, "https://example.com/b.pdf")]
            });
            await WaitForBlockedOperationAsync(second, Assert.IsType<int>(blocker));
        }
        finally
        {
            pause.Dispose();
        }

        var responses = await Task.WhenAll(first, second!).WaitAsync(ContentTransactionFixture.Timeout);
        Assert.Equal("Primeira atualizacao", responses[0].Titulo);
        Assert.Equal("Segunda atualizacao", responses[1].Titulo);
        var persisted = await ReadMaterialsAsync(id);
        Assert.True(persisted.Select(material => material.Titulo).SequenceEqual(["Material B"]),
            $"Expected only Material B; found [{string.Join(", ", persisted.Select(material => material.Titulo))}].");
        Assert.False(responses[1].Publicado);
        Assert.True(responses[1].Destaque);
        await AssertResponseMatchesDetailAsync(secondAdmin, responses[1]);
    }

    private async Task AssertRollbackAsync(string triggerTarget)
    {
        using var admin = await CreateAdminClientAsync();
        var (id, original) = await CreateContentAsync(admin);
        var before = await ReadMaterialsAsync(id);
        Assert.Single(before);
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var postgres = db.Database.IsNpgsql();
        if (postgres)
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION force_content_test_failure() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'forced failure for rollback test'; END;
                $$;
                """);
        }

        try
        {
            var triggerBody = postgres
                ? "FOR EACH ROW EXECUTE FUNCTION force_content_test_failure()"
                : "BEGIN SELECT RAISE(ABORT, 'forced failure for rollback test'); END;";
            var createTrigger = $"CREATE TRIGGER content_test_failure BEFORE {triggerTarget} {triggerBody}";
            await db.Database.ExecuteSqlRawAsync(createTrigger);

            var update = original with
            {
                Titulo = "Alteracao rejeitada",
                Descricao = "Descricao rejeitada",
                MateriaisApoio = [new("Novo roteiro", null, TipoMaterialApoio.PDF, "https://example.com/new.pdf")]
            };
            await EnsureCsrfAsync(admin);
            using var response = await admin.PutAsJsonAsync($"{Endpoint}/{id}", update);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        }
        finally
        {
            if (postgres)
            {
                await db.Database.ExecuteSqlRawAsync("DROP FUNCTION IF EXISTS force_content_test_failure() CASCADE");
            }
            else
            {
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS content_test_failure");
            }
        }

        var detail = await GetDetailAsync(admin, id);
        Assert.Equal(original.Titulo, detail.Titulo);
        Assert.Equal(original.Descricao, detail.Descricao);
        Assert.Equal(before, detail.MateriaisApoio);
        Assert.Equal(before, await ReadMaterialsAsync(id));
    }

    private async Task<HttpClient> CreateAdminClientAsync()
    {
        var client = Factory.CreateClient();
        await EnsureCsrfAsync(client);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin@tests.local", "Admin12"));
        login.EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<(Guid Id, ConteudoRequest Original)> CreateContentAsync(
        HttpClient client, bool withMaterials = true, bool published = true)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var original = new ConteudoRequest(
            $"Conteudo original {suffix}", $"auditoria-transacao-{suffix}", "Descricao original", "Resumo",
            TipoConteudo.Video, OrigemConteudo.YouTube, "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            null, 5, null, published, false, 1,
            withMaterials ? [new("Roteiro original", null, TipoMaterialApoio.PDF, "https://example.com/original.pdf")] : null);

        await EnsureCsrfAsync(client);
        using var create = await client.PostAsJsonAsync(Endpoint, original);
        return ((await ReadDataAsync<ConteudoResponse>(create)).Id, original);
    }

    private static async Task<ConteudoResponse> PutAsync<T>(HttpClient client, Guid id, T update)
    {
        await EnsureCsrfAsync(client);
        using var response = await client.PutAsJsonAsync($"{Endpoint}/{id}", update);
        return await ReadDataAsync<ConteudoResponse>(response);
    }

    private static async Task<ConteudoResponse> PatchPublicationAsync(HttpClient client, Guid id, bool publish, bool dedicatedRoute = false)
    {
        await EnsureCsrfAsync(client);
        using var response = dedicatedRoute
            ? await client.PatchAsync($"{Endpoint}/{id}/{(publish ? "publicar" : "despublicar")}", null)
            : await client.PatchAsJsonAsync($"{Endpoint}/{id}/publicacao", new ConteudoPublicacaoRequest(publish));
        return await ReadDataAsync<ConteudoResponse>(response);
    }

    private static async Task<ConteudoAdminDetalheResponse> GetDetailAsync(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync($"{Endpoint}/{id}");
        return await ReadDataAsync<ConteudoAdminDetalheResponse>(response);
    }

    private static async Task<ConteudoAdminDetalheResponse> AssertResponseMatchesDetailAsync(HttpClient admin, ConteudoResponse response)
    {
        var detail = await GetDetailAsync(admin, response.Id);
        Assert.Equal(new ConteudoResponse(
            detail.Id, detail.Titulo, detail.Slug, detail.Descricao, detail.Resumo, detail.Tipo, detail.Origem, detail.Url,
            detail.UrlThumbnail, detail.DuracaoMinutos, detail.CategoriaConteudoId, detail.Categoria, detail.Publicado,
            detail.Destaque, detail.Ordem, detail.PublicadoEm), response);
        return detail;
    }

    private async Task<List<MaterialApoioAdminResponse>> ReadMaterialsAsync(Guid id)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.MateriaisApoio.AsNoTracking()
            .Where(x => x.ConteudoId == id)
            .OrderBy(x => x.Ordem).ThenBy(x => x.Titulo)
            .Select(x => new MaterialApoioAdminResponse(x.Id, x.Titulo, x.Descricao, x.Tipo, x.Url, x.Ordem, x.Ativo))
            .ToListAsync();
    }

    private static async Task<T> ReadDataAsync<T>(HttpResponseMessage response) where T : class
    {
        response.EnsureSuccessStatusCode();
        var envelope = await response.Content.ReadFromJsonAsync<ApiResponse<T>>();
        return Assert.IsType<T>(envelope?.Data);
    }

    private static async Task EnsureCsrfAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/csrf");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = json.RootElement.GetProperty("data").GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
    }
}
