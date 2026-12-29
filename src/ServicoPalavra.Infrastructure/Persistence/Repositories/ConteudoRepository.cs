using Microsoft.EntityFrameworkCore;
using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.Conteudos;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;

namespace ServicoPalavra.Infrastructure.Persistence;

public sealed class ConteudoRepository : IConteudoRepository
{
    private readonly AppDbContext _db;
    public ConteudoRepository(AppDbContext db) => _db = db;
    public async Task<IReadOnlyList<Conteudo>> ListPublicadosAsync(CancellationToken cancellationToken = default) => await ReadQuery().Where(x => x.Publicado).OrderBy(x => x.Ordem).ThenBy(x => x.Titulo).ToListAsync(cancellationToken);
    public async Task<(IReadOnlyList<ConteudoResumoResponse> Items, int Total)> ListPublicadosAsync(string? busca, string? categoriaSlug, TipoConteudo? tipo, int skip, int take, CancellationToken cancellationToken = default)
    {
        var query = Filtrar(_db.Conteudos.AsNoTracking().Where(x => x.Publicado), busca, categoriaSlug, tipo, categoriaAtiva: true);
        var total = await query.CountAsync(cancellationToken);
        var items = await Pagina(query, skip, take)
            .Select(x => new ConteudoResumoResponse(x.Id, x.Titulo, x.Slug, x.Resumo, x.Tipo, x.Origem,
                x.Url, x.UrlThumbnail, x.DuracaoMinutos, x.CategoriaConteudoId,
                x.CategoriaConteudo == null ? null : x.CategoriaConteudo.Nome, x.Destaque, x.PublicadoEm))
            .ToListAsync(cancellationToken);

        return (items, total);
    }
    public async Task<(IReadOnlyList<ConteudoAdminResumoResponse> Items, int Total)> ListAdminAsync(string? busca, string? categoriaSlug, TipoConteudo? tipo, bool? publicado, int skip, int take, CancellationToken cancellationToken = default)
    {
        var query = Filtrar(_db.Conteudos.AsNoTracking(), busca, categoriaSlug, tipo, categoriaAtiva: false);
        if (publicado.HasValue)
        {
            query = query.Where(x => x.Publicado == publicado.Value);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await Pagina(query, skip, take)
            .Select(x => new ConteudoAdminResumoResponse(x.Id, x.Titulo, x.Slug, x.Resumo, x.Tipo, x.Origem,
                x.UrlThumbnail, x.DuracaoMinutos, x.CategoriaConteudoId,
                x.CategoriaConteudo == null ? null : x.CategoriaConteudo.Nome, x.Publicado, x.Destaque, x.Ordem, x.PublicadoEm))
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    private static IQueryable<Conteudo> Filtrar(IQueryable<Conteudo> query, string? busca, string? categoriaSlug,
        TipoConteudo? tipo, bool categoriaAtiva)
    {
        if (!string.IsNullOrWhiteSpace(busca))
        {
            var term = busca.Trim();
            query = query.Where(x => x.Titulo.Contains(term) || (x.Resumo != null && x.Resumo.Contains(term)) || (x.Descricao != null && x.Descricao.Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(categoriaSlug))
        {
            var slug = categoriaSlug.Trim();
            query = query.Where(x => x.CategoriaConteudo != null &&
                (!categoriaAtiva || x.CategoriaConteudo.Ativo) && x.CategoriaConteudo.Slug == slug);
        }

        if (tipo.HasValue)
        {
            query = query.Where(x => x.Tipo == tipo.Value);
        }

        return query;
    }

    private static IQueryable<Conteudo> Pagina(IQueryable<Conteudo> query, int skip, int take) =>
        query.OrderBy(x => x.Ordem).ThenByDescending(x => x.PublicadoEm ?? x.CriadoEm)
            .ThenBy(x => x.Titulo).ThenBy(x => x.Id).Skip(skip).Take(take);
    public Task<Conteudo?> GetByIdAsync(Guid id, bool includePrivate = false, CancellationToken cancellationToken = default) => Query().FirstOrDefaultAsync(x => x.Id == id && (includePrivate || x.Publicado), cancellationToken);
    public Task<Conteudo?> GetByIdForUpdateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // SQLite already serializes writers when the transaction begins.
        if (!_db.Database.IsNpgsql())
        {
            return GetByIdAsync(id, includePrivate: true, cancellationToken);
        }

        // Lock the parent before replacing children, even when it has no materials.
        var lockedContent = _db.Conteudos.FromSql(
            $"""SELECT * FROM "Conteudos" WHERE "Id" = {id} FOR NO KEY UPDATE""");
        return Query(lockedContent).FirstOrDefaultAsync(cancellationToken);
    }

    public Task ReloadAsync(Conteudo conteudo, CancellationToken cancellationToken = default) =>
        _db.Entry(conteudo).ReloadAsync(cancellationToken);

    public Task<Conteudo?> GetByIdWithMaterialsAsync(Guid id, bool includePrivate = false, bool tracking = false, CancellationToken cancellationToken = default)
    {
        var query = tracking ? Query() : ReadQuery();
        return query.Include(x => x.MateriaisApoio).FirstOrDefaultAsync(x => x.Id == id && (includePrivate || x.Publicado), cancellationToken);
    }
    public Task<Conteudo?> GetBySlugAsync(string slug, bool includePrivate = false, CancellationToken cancellationToken = default) => ReadQuery(includeMaterials: true).FirstOrDefaultAsync(x => x.Slug == slug && (includePrivate || x.Publicado), cancellationToken);
    public Task<bool> SlugExistsAsync(string slug, Guid? exceptId = null, CancellationToken cancellationToken = default) => _db.Conteudos.AnyAsync(x => x.Slug == slug && (!exceptId.HasValue || x.Id != exceptId.Value), cancellationToken);
    public async Task DeleteMateriaisApoioAsync(Guid conteudoId, CancellationToken cancellationToken = default) => await _db.MateriaisApoio.Where(x => x.ConteudoId == conteudoId).ExecuteDeleteAsync(cancellationToken);
    public void Add(Conteudo conteudo) => _db.Conteudos.Add(conteudo);
    public void AddMaterialApoio(MaterialApoio material) => _db.MateriaisApoio.Add(material);
    public void Remove(Conteudo conteudo) => _db.Conteudos.Remove(conteudo);
    private IQueryable<Conteudo> Query(IQueryable<Conteudo>? source = null) =>
        (source ?? _db.Conteudos).Include(x => x.CategoriaConteudo).Include(x => x.CriadoPorUsuario);
    private IQueryable<Conteudo> ReadQuery(bool includeMaterials = false)
    {
        var query = _db.Conteudos.AsNoTracking().Include(x => x.CategoriaConteudo).Include(x => x.CriadoPorUsuario);
        return includeMaterials ? query.Include(x => x.MateriaisApoio) : query;
    }
}
