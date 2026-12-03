using Microsoft.EntityFrameworkCore;
using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.PlanosBiblicos;
using ServicoPalavra.Domain.Entities;

namespace ServicoPalavra.Infrastructure.Persistence;

public sealed class PlanoBiblicoRepository : IPlanoBiblicoRepository
{
    private readonly AppDbContext _db;
    public PlanoBiblicoRepository(AppDbContext db) => _db = db;

    public async Task LockUsuarioAsync(Guid usuarioId, CancellationToken cancellationToken = default)
    {
        if (_db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("O bloqueio do plano bíblico exige uma transação ativa.");
        }

        if (_db.Database.IsNpgsql())
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"""SELECT "Id" FROM "Usuarios" WHERE "Id" = {usuarioId} FOR NO KEY UPDATE""",
                cancellationToken);
        }
        // SQLite serializa os escritores ao iniciar a transação.
    }

    public Task<PlanoBiblicoUsuario?> GetAtivoAsync(Guid usuarioId, CancellationToken cancellationToken = default) => _db.PlanosBiblicosUsuario.FirstOrDefaultAsync(x => x.UsuarioId == usuarioId && x.Ativo && x.Status == Domain.Enums.StatusPlanoBiblico.Ativo, cancellationToken);
    public Task<PlanoBiblicoUsuario?> GetByIdAsync(Guid id, Guid usuarioId, CancellationToken cancellationToken = default) => _db.PlanosBiblicosUsuario.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.UsuarioId == usuarioId, cancellationToken);
    public Task<PlanoBiblicoUsuario?> GetByIdForUpdateAsync(Guid id, Guid usuarioId, CancellationToken cancellationToken = default) => _db.PlanosBiblicosUsuario.FirstOrDefaultAsync(x => x.Id == id && x.UsuarioId == usuarioId, cancellationToken);
    public async Task<IReadOnlyList<PlanoBiblicoDia>> ListDiasAsync(Guid planoId, Guid usuarioId, CancellationToken cancellationToken = default) => await _db.PlanosBiblicosDias.AsNoTracking().Where(x => x.PlanoBiblicoUsuarioId == planoId && x.PlanoBiblicoUsuario.UsuarioId == usuarioId).OrderBy(x => x.DiaNumero).ToListAsync(cancellationToken);
    public async Task<IReadOnlyList<PlanoBiblicoDia>> ListDiasPendentesForUpdateAsync(Guid planoId, Guid usuarioId, CancellationToken cancellationToken = default) => await _db.PlanosBiblicosDias
        .Where(x =>
            x.PlanoBiblicoUsuarioId == planoId &&
            x.PlanoBiblicoUsuario.UsuarioId == usuarioId &&
            !_db.ProgressosLeitura.Any(p =>
                p.UsuarioId == usuarioId &&
                p.PlanoBiblicoDiaId == x.Id &&
                p.Concluido))
        .OrderBy(x => x.DiaNumero)
        .ToListAsync(cancellationToken);
    public async Task<IReadOnlyList<DateOnly>> ListDatasDiasConcluidosAsync(Guid planoId, Guid usuarioId, CancellationToken cancellationToken = default) => await _db.PlanosBiblicosDias
        .AsNoTracking()
        .Where(x =>
            x.PlanoBiblicoUsuarioId == planoId &&
            x.PlanoBiblicoUsuario.UsuarioId == usuarioId &&
            x.DataPrevista.HasValue &&
            _db.ProgressosLeitura.Any(p =>
                p.UsuarioId == usuarioId &&
                p.PlanoBiblicoDiaId == x.Id &&
                p.Concluido))
        .Select(x => x.DataPrevista!.Value)
        .ToListAsync(cancellationToken);
    public async Task<IReadOnlyList<PlanoBiblicoDiaResponse>> ListDiaResponsesAsync(Guid planoId, Guid usuarioId, CancellationToken cancellationToken = default) => await _db.PlanosBiblicosDias
        .AsNoTracking()
        .Where(x => x.PlanoBiblicoUsuarioId == planoId && x.PlanoBiblicoUsuario.UsuarioId == usuarioId)
        .OrderBy(x => x.DiaNumero)
        .Select(x => new PlanoBiblicoDiaResponse(
            x.Id,
            x.DiaNumero,
            x.MesNumero,
            x.DataPrevista,
            x.LeiturasTexto,
            x.SalmoNumero,
            _db.ProgressosLeitura.Any(p => p.UsuarioId == usuarioId && p.PlanoBiblicoDiaId == x.Id && p.Concluido)))
        .ToListAsync(cancellationToken);
    public Task<PlanoBiblicoDiaResponse?> GetDiaResponseAsync(Guid diaId, Guid usuarioId, CancellationToken cancellationToken = default) => _db.PlanosBiblicosDias
        .AsNoTracking()
        .Where(x => x.Id == diaId && x.PlanoBiblicoUsuario.UsuarioId == usuarioId)
        .Select(x => new PlanoBiblicoDiaResponse(
            x.Id,
            x.DiaNumero,
            x.MesNumero,
            x.DataPrevista,
            x.LeiturasTexto,
            x.SalmoNumero,
            _db.ProgressosLeitura.Any(p => p.UsuarioId == usuarioId && p.PlanoBiblicoDiaId == x.Id && p.Concluido)))
        .FirstOrDefaultAsync(cancellationToken);
    public Task<PlanoBiblicoDia?> GetDiaAsync(Guid diaId, Guid usuarioId, CancellationToken cancellationToken = default) =>
        _db.PlanosBiblicosDias.AsNoTracking().Include(x => x.PlanoBiblicoUsuario)
            .FirstOrDefaultAsync(x => x.Id == diaId && x.PlanoBiblicoUsuario.UsuarioId == usuarioId, cancellationToken);
    public Task<PosicaoBiblicaUsuario?> GetPosicaoAsync(Guid usuarioId, CancellationToken cancellationToken = default) => _db.PosicoesBiblicasUsuario.FirstOrDefaultAsync(x => x.UsuarioId == usuarioId, cancellationToken);
    public async Task<(int Ordem, Guid? BaseBiblicaId)> GetUltimaPosicaoConcluidaAsync(Guid usuarioId, CancellationToken cancellationToken = default)
    {
        var ultimo = await _db.ProgressosLeitura
            .AsNoTracking()
            .Where(x => x.UsuarioId == usuarioId
                && x.Concluido
                && x.PlanoBiblicoDia.PlanoBiblicoUsuario.UsuarioId == usuarioId
                && x.PlanoBiblicoDia.PlanoBiblicoUsuario.Ativo
                && x.PlanoBiblicoDia.PlanoBiblicoUsuario.Status == Domain.Enums.StatusPlanoBiblico.Ativo)
            .SelectMany(x => x.PlanoBiblicoDia.Capitulos)
            .OrderByDescending(x => x.Ordem)
            .Select(x => new { x.Ordem, x.BaseBiblicaId })
            .FirstOrDefaultAsync(cancellationToken);

        return ultimo is null ? (0, null) : (ultimo.Ordem, ultimo.BaseBiblicaId);
    }

    public async Task<PlanoBiblicoConclusoes> GetConclusoesAsync(
        Guid usuarioId, IReadOnlyList<Guid> planoIds, CancellationToken cancellationToken = default)
    {
        var progresso = _db.ProgressosLeitura.AsNoTracking()
            .Where(x => x.UsuarioId == usuarioId && (x.Concluido || x.AtualizadoEm.HasValue) &&
                planoIds.Contains(x.PlanoBiblicoDia.PlanoBiblicoUsuarioId) &&
                x.PlanoBiblicoDia.PlanoBiblicoUsuario.UsuarioId == usuarioId);
        var capitulos = await progresso.SelectMany(x => x.PlanoBiblicoDia.Capitulos,
            (registro, capitulo) => new
            {
                registro.PlanoBiblicoDia.PlanoBiblicoUsuarioId, registro.Concluido, capitulo.Ordem, capitulo.BaseBiblicaId
            }).Distinct().ToListAsync(cancellationToken);
        var salmos = await progresso.Where(x => x.PlanoBiblicoDia.SalmoNumero.HasValue)
            .Select(x => new { x.PlanoBiblicoDia.PlanoBiblicoUsuarioId, x.Concluido, Numero = x.PlanoBiblicoDia.SalmoNumero!.Value })
            .Distinct().ToListAsync(cancellationToken);

        var ordemPlanos = planoIds.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        return new PlanoBiblicoConclusoes(
            SelecionarConclusoes(capitulos.Select(x => (x.PlanoBiblicoUsuarioId, x.Concluido,
                new OcorrenciaPastoral(x.Ordem, x.BaseBiblicaId))), ordemPlanos),
            SelecionarConclusoes(salmos.Select(x => (x.PlanoBiblicoUsuarioId, x.Concluido, x.Numero)), ordemPlanos));
    }

    private static HashSet<T> SelecionarConclusoes<T>(
        IEnumerable<(Guid PlanoId, bool Concluido, T Leitura)> registros, IReadOnlyDictionary<Guid, int> ordemPlanos) =>
        registros.OrderBy(x => ordemPlanos[x.PlanoId]).DistinctBy(x => x.Leitura)
            .Where(x => x.Concluido).Select(x => x.Leitura).ToHashSet();
    public async Task<IReadOnlyList<BaseBiblica>> ListBaseAsync(int ordemInicio, CancellationToken cancellationToken = default) => await _db.BaseBiblica.AsNoTracking().Where(x => x.Ativo && x.Ordem >= ordemInicio).OrderBy(x => x.Ordem).ToListAsync(cancellationToken);
    public async Task<IReadOnlyList<BaseBiblica>> ListBaseAtivaAsync(CancellationToken cancellationToken = default) => await _db.BaseBiblica.Where(x => x.Ativo).OrderBy(x => x.Ordem).ToListAsync(cancellationToken);
    public async Task<IReadOnlyList<PlanoBiblicoUsuario>> ListHistoricoAsync(Guid usuarioId, CancellationToken cancellationToken = default) => await _db.PlanosBiblicosUsuario.AsNoTracking().Where(x => x.UsuarioId == usuarioId).OrderByDescending(x => x.CriadoEm).ToListAsync(cancellationToken);
    public Task<ProgressoLeitura?> GetProgressoLeituraAsync(Guid usuarioId, Guid diaId, CancellationToken cancellationToken = default) => _db.ProgressosLeitura.FirstOrDefaultAsync(x => x.UsuarioId == usuarioId && x.PlanoBiblicoDiaId == diaId, cancellationToken);
    public void Add(PlanoBiblicoUsuario plano) => _db.PlanosBiblicosUsuario.Add(plano);
    public void Add(ProgressoLeitura progresso) => _db.ProgressosLeitura.Add(progresso);
    public void Add(PosicaoBiblicaUsuario posicao) => _db.PosicoesBiblicasUsuario.Add(posicao);
}
