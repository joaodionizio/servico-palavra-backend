using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;
using ServicoPalavra.Infrastructure.Persistence;

namespace ServicoPalavra.IntegrationTests;

public sealed class ConteudoPaginationTests
{
    [Fact]
    public async Task Pages_project_only_summary_fields_and_break_ties_by_id()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var commands = new CommandRecorder();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).AddInterceptors(commands).Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(), Nome = "Creator", UserName = "creator", Email = "creator@example.invalid",
            NormalizedUserName = "CREATOR", NormalizedEmail = "CREATOR@EXAMPLE.INVALID", CriadoEm = now
        };
        var active = new CategoriaConteudo { Id = Guid.NewGuid(), Nome = "Ativa", Slug = "ativa", Ativo = true, CriadoEm = now };
        var inactive = new CategoriaConteudo { Id = Guid.NewGuid(), Nome = "Inativa", Slug = "inativa", Ativo = false, CriadoEm = now };
        db.Users.Add(user);
        db.CategoriasConteudo.AddRange(active, inactive);
        for (var i = 1; i <= 5; i++)
        {
            db.Conteudos.Add(new Conteudo
            {
                Id = Guid.Parse($"00000000-0000-0000-0000-{i:D12}"),
                Titulo = "Mesmo título", Slug = $"item-{i}", Descricao = "Descrição pesquisável",
                Tipo = TipoConteudo.Audio, Origem = OrigemConteudo.Interno, Url = "https://example.invalid/item",
                CategoriaConteudoId = i == 4 ? inactive.Id : active.Id, CriadoPorUsuarioId = user.Id,
                Publicado = i != 5, Ordem = 1, PublicadoEm = now, CriadoEm = now
            });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        commands.Commands.Clear();

        var repository = new ConteudoRepository(db);
        var first = await repository.ListPublicadosAsync(null, null, null, 0, 2);
        Assert.Equal(4, first.Total);
        Assert.Equal(new[] { "item-1", "item-2" }, first.Items.Select(x => x.Slug));
        Assert.All(first.Items, x => Assert.Equal("Ativa", x.Categoria));
        Assert.Equal(2, commands.Commands.Count);
        Assert.All(commands.Commands, sql =>
        {
            Assert.DoesNotContain("Usuarios", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Descricao", sql, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Empty(db.ChangeTracker.Entries());

        var second = await repository.ListPublicadosAsync(null, null, null, 2, 2);
        Assert.Equal(new[] { "item-3", "item-4" }, second.Items.Select(x => x.Slug));
        var inactivePublic = await repository.ListPublicadosAsync(null, "inativa", null, 0, 10);
        Assert.Equal(0, inactivePublic.Total);
        var inactiveAdmin = await repository.ListAdminAsync("pesquisável", "inativa", TipoConteudo.Audio, true, 0, 10);
        Assert.Equal("item-4", Assert.Single(inactiveAdmin.Items).Slug);
        var unpublished = await repository.ListAdminAsync(null, null, null, false, 0, 10);
        Assert.Equal("item-5", Assert.Single(unpublished.Items).Slug);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    private sealed class CommandRecorder : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
