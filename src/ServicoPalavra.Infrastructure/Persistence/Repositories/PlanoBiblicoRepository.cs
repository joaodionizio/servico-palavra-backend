using Microsoft.EntityFrameworkCore;
using System.Data;
using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.PlanosBiblicos;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Domain.Enums;

namespace ServicoPalavra.Infrastructure.Persistence;

public sealed class PlanoBiblicoRepository : IPlanoBiblicoRepository
{
    private readonly AppDbContext _db;
    public PlanoBiblicoRepository(AppDbContext db) => _db = db;

    public async Task<T> ReadSnapshotAsync<T>(Func<Task<T>> read, CancellationToken cancellationToken)
    {
        // Plano, progresso e dias devem representar o mesmo instante mesmo se
        // outra sessão concluir uma leitura ou substituir o plano durante a consulta.
        var isolation = _db.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Serializable;
        await using var transaction = await _db.Database.BeginTransactionAsync(isolation, cancellationToken);
        var result = await read();
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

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

    public Task<PlanoBiblicoUsuario?> GetAtivoForUpdateAsync(Guid usuarioId, CancellationToken cancellationToken = default) =>
        PlanosAtivos(usuarioId).FirstOrDefaultAsync(cancellationToken);

    public async Task<(PlanoBiblicoUsuario Plano, int DiasEmAtraso)?> GetAtivoComAtrasosAsync(
        Guid usuarioId, DateOnly today, CancellationToken cancellationToken)
    {
        var atrasados = _db.DiasPendentes(usuarioId).Where(dia => dia.DataPrevista < today);
        var ativo = await PlanosAtivos(usuarioId).AsNoTracking()
            .Select(plano => new
            {
                Plano = plano,
                DiasEmAtraso = atrasados.Count(dia => dia.PlanoBiblicoUsuarioId == plano.Id)
            })
            .FirstOrDefaultAsync(cancellationToken);
        return ativo is null ? null : (ativo.Plano, ativo.DiasEmAtraso);
    }

    private IQueryable<PlanoBiblicoUsuario> PlanosAtivos(Guid usuarioId) =>
        _db.PlanosBiblicosUsuario.Where(x => x.UsuarioId == usuarioId && x.Ativo && x.Status == StatusPlanoBiblico.Ativo);

    public Task<PlanoBiblicoUsuario?> GetByIdAsync(Guid id, Guid usuarioId, CancellationToken cancellationToken = default) => _db.PlanosBiblicosUsuario.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.UsuarioId == usuarioId, cancellationToken);

    public async Task<PlanoBiblicoCalendarState?> GetCalendarAsync(
        Guid planoId, Guid usuarioId, bool forUpdate, CancellationToken cancellationToken)
    {
        // Uma única instrução mantém plano, dias e progresso no mesmo snapshot também nas consultas.
        var query =
            from plano in _db.PlanosBiblicosUsuario
            where plano.Id == planoId && plano.UsuarioId == usuarioId
            join dia in _db.PlanosBiblicosDias on plano.Id equals dia.PlanoBiblicoUsuarioId into dias
            from dia in dias.DefaultIfEmpty()
            join progresso in _db.ProgressosLeitura.Where(x => x.UsuarioId == usuarioId)
                on dia.Id equals progresso.PlanoBiblicoDiaId into progressos
            from progresso in progressos.DefaultIfEmpty()
            orderby dia.DiaNumero, dia.Id
            select new { Plano = plano, Dia = dia, Progresso = progresso };

        var rows = await (forUpdate ? query.AsTracking() : query.AsNoTrackingWithIdentityResolution())
            .ToListAsync(cancellationToken);
        return rows.Count == 0
            ? null
            : new PlanoBiblicoCalendarState(rows[0].Plano, rows.Where(x => x.Dia is not null)
                .Select(x => new PlanoBiblicoCalendarDay(x.Dia, x.Progresso)).ToArray());
    }

    public async Task<PlanoBiblicoCalendarSnapshot?> GetCalendarSnapshotAsync(
        Guid planoId, Guid usuarioId, CancellationToken cancellationToken)
    {
        var rows = await (
            from plano in _db.PlanosBiblicosUsuario
            where plano.Id == planoId && plano.UsuarioId == usuarioId
            join dia in _db.PlanosBiblicosDias on plano.Id equals dia.PlanoBiblicoUsuarioId into dias
            from dia in dias.DefaultIfEmpty()
            join progresso in _db.ProgressosLeitura.Where(x => x.UsuarioId == usuarioId)
                on dia.Id equals progresso.PlanoBiblicoDiaId into progressos
            from progresso in progressos.DefaultIfEmpty()
            orderby dia.DiaNumero, dia.Id
            select new
            {
                plano.Id, plano.DataInicio, plano.DataFimPrevista, plano.Ativo, plano.Status,
                DiaId = dia == null ? (Guid?)null : dia.Id,
                DiaNumero = dia == null ? (int?)null : dia.DiaNumero,
                dia.DataPrevista,
                ProgressoId = progresso == null ? (Guid?)null : progresso.Id,
                Concluido = progresso == null ? (bool?)null : progresso.Concluido,
                ConcluidoEm = progresso == null ? null : progresso.ConcluidoEm,
                CriadoEm = progresso == null ? (DateTime?)null : progresso.CriadoEm,
                AtualizadoEm = progresso == null ? null : progresso.AtualizadoEm
            }).ToListAsync(cancellationToken);

        if (rows.Count == 0) return null;

        var first = rows[0];
        return new PlanoBiblicoCalendarSnapshot(
            new CalendarPlan(first.Id, first.DataInicio, first.DataFimPrevista, first.Ativo, first.Status),
            rows.Where(x => x.DiaId.HasValue).Select(x => new CalendarDay(
                x.DiaId!.Value, x.DiaNumero!.Value, x.DataPrevista,
                x.ProgressoId is { } id
                    ? new CalendarProgress(id, x.Concluido!.Value, x.ConcluidoEm, x.CriadoEm!.Value, x.AtualizadoEm)
                    : null)).ToArray());
    }

    private IQueryable<PlanoBiblicoDiaResponse> DiasResponse(Guid planoId, Guid usuarioId, bool apenasPendentes = false) => _db.PlanosBiblicosDias
        .AsNoTracking()
        .Where(x => x.PlanoBiblicoUsuarioId == planoId && x.PlanoBiblicoUsuario.UsuarioId == usuarioId)
        .Where(x => !apenasPendentes || !_db.ProgressosLeitura.Any(
            p => p.UsuarioId == usuarioId && p.PlanoBiblicoDiaId == x.Id && p.Concluido))
        .OrderBy(x => x.DiaNumero)
        .Select(x => new PlanoBiblicoDiaResponse(
            x.Id,
            x.DiaNumero,
            x.MesNumero,
            x.DataPrevista,
            x.LeiturasTexto,
            x.SalmoNumero,
            _db.ProgressosLeitura.Any(p => p.UsuarioId == usuarioId && p.PlanoBiblicoDiaId == x.Id && p.Concluido)));

    public async Task<IReadOnlyList<PlanoBiblicoDiaResponse>> ListDiaResponsesAsync(Guid planoId, Guid usuarioId, CancellationToken cancellationToken = default) =>
        await DiasResponse(planoId, usuarioId).ToListAsync(cancellationToken);

    public async Task<(int Total, int Concluidos, int Sequencia, PlanoBiblicoDiaResponse? Proxima, IReadOnlyList<PlanoBiblicoDiaResponse> Primeiros)>
        GetResumoDiasAsync(Guid planoId, Guid usuarioId, CancellationToken cancellationToken = default)
    {
        var dias = _db.PlanosBiblicosDias.AsNoTracking()
            .Where(d => d.PlanoBiblicoUsuarioId == planoId && d.PlanoBiblicoUsuario.UsuarioId == usuarioId);
        // As contagens são independentes de cada linha e o PostgreSQL pode
        // executá-las como subconsultas únicas junto dos sete primeiros dias.
        var rows = await DiasResponse(planoId, usuarioId).Take(7)
            .Select(dia => new
            {
                Dia = dia,
                Total = dias.Count(),
                Concluidos = dias.Count(d => _db.ProgressosLeitura.Any(
                    p => p.UsuarioId == usuarioId && p.PlanoBiblicoDiaId == d.Id && p.Concluido))
            }).ToListAsync(cancellationToken);
        var total = rows.FirstOrDefault()?.Total ?? 0;
        var concluidos = rows.FirstOrDefault()?.Concluidos ?? 0;
        var primeiros = rows.Select(row => row.Dia).ToList();
        var proxima = primeiros.FirstOrDefault(d => !d.Concluido);
        if (proxima is null && concluidos < total)
        {
            proxima = await DiasResponse(planoId, usuarioId, apenasPendentes: true).FirstOrDefaultAsync(cancellationToken);
        }
        var sequencia = proxima is null ? total
            : primeiros.FindIndex(d => d.Id == proxima.Id);
        if (sequencia < 0 && proxima is not null)
            sequencia = await dias.CountAsync(d => d.DiaNumero < proxima.DiaNumero, cancellationToken);
        return (total, concluidos, sequencia, proxima, primeiros);
    }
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
                && x.PlanoBiblicoDia.PlanoBiblicoUsuario.Status == StatusPlanoBiblico.Ativo)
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

    public async Task InsertPlanAsync(PlanoBiblicoUsuario plano, CancellationToken cancellationToken)
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A criação do plano exige uma transação ativa.");

        // Track only the root. SaveChanges also persists the replacement and position
        // of the previous plan inside the same user-locked transaction.
        _db.Entry(plano).State = EntityState.Added;
        await _db.SaveChangesAsync(cancellationToken);

        if (_db.Database.IsNpgsql())
        {
            await InsertPostgresDaysAsync(plano, cancellationToken);
            return;
        }

        await InsertRowsAsync(
            """INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","SalmoNumero","CriadoEm","AtualizadoEm") VALUES """,
            plano.Dias.Select(d => new object?[] { d.Id, plano.Id, d.DiaNumero, d.MesNumero, d.DataPrevista, d.LeiturasTexto, d.SalmoNumero, d.CriadoEm, d.AtualizadoEm }),
            cancellationToken);
        await InsertRowsAsync(
            """INSERT INTO "PlanosBiblicosDiasCapitulos" ("Id","PlanoBiblicoDiaId","BaseBiblicaId","Ordem","CriadoEm") VALUES """,
            plano.Dias.SelectMany(d => d.Capitulos).Select(c => new object?[] { c.Id, c.PlanoBiblicoDiaId, c.BaseBiblicaId, c.Ordem, c.CriadoEm }),
            cancellationToken);
    }

    private async Task InsertPostgresDaysAsync(PlanoBiblicoUsuario plano, CancellationToken cancellationToken)
    {
        var days = plano.Dias.ToArray();
        var links = days.SelectMany(d => d.Capitulos).ToArray();
        // One parameter per column, independent of duration. Both commands use the
        // existing transaction. No identifier, date or reading is interpolated as SQL.
        var written = await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PlanosBiblicosDias"
                ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","SalmoNumero","CriadoEm","AtualizadoEm")
            SELECT id, {plano.Id}, dia, mes, data, texto, salmo, criado, atualizado
            FROM unnest({days.Select(d => d.Id).ToArray()}, {days.Select(d => d.DiaNumero).ToArray()},
                {days.Select(d => d.MesNumero).ToArray()}, {days.Select(d => d.DataPrevista).ToArray()},
                {days.Select(d => d.LeiturasTexto).ToArray()}, {days.Select(d => d.SalmoNumero).ToArray()},
                {days.Select(d => d.CriadoEm).ToArray()}, {days.Select(d => d.AtualizadoEm).ToArray()})
                AS dias(id, dia, mes, data, texto, salmo, criado, atualizado);
            INSERT INTO "PlanosBiblicosDiasCapitulos"
                ("Id","PlanoBiblicoDiaId","BaseBiblicaId","Ordem","CriadoEm")
            SELECT * FROM unnest({links.Select(c => c.Id).ToArray()}, {links.Select(c => c.PlanoBiblicoDiaId).ToArray()},
                {links.Select(c => c.BaseBiblicaId).ToArray()}, {links.Select(c => c.Ordem).ToArray()},
                {links.Select(c => c.CriadoEm).ToArray()});
            """, cancellationToken);
        if (written != days.Length + links.Length)
            throw new DbUpdateException("Gravação incompleta do plano bíblico.");
    }

    private async Task InsertRowsAsync(string insert, IEnumerable<object?[]> rows, CancellationToken cancellationToken)
    {
        // SQLite: at most 900 parameters. Only parameter indices enter the SQL text.
        foreach (var batch in rows.Chunk(100))
        {
            var values = new List<object>(batch.Length * batch[0].Length);
            var sql = new System.Text.StringBuilder(insert);
            foreach (var row in batch)
            {
                if (values.Count > 0) sql.Append(',');
                sql.Append('(');
                for (var i = 0; i < row.Length; i++)
                {
                    if (i > 0) sql.Append(',');
                    if (row[i] is not { } value)
                    {
                        sql.Append("NULL");
                        continue;
                    }
                    sql.Append('{').Append(values.Count).Append('}');
                    values.Add(value);
                }
                sql.Append(')');
            }
            var written = await _db.Database.ExecuteSqlRawAsync(sql.ToString(), values, cancellationToken);
            if (written != batch.Length) throw new DbUpdateException("Gravação incompleta do plano bíblico.");
        }
    }

    public void Add(ProgressoLeitura progresso) => _db.ProgressosLeitura.Add(progresso);
    public void Add(PosicaoBiblicaUsuario posicao) => _db.PosicoesBiblicasUsuario.Add(posicao);
}
