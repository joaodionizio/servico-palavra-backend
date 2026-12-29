using ServicoPalavra.Domain.Entities;

namespace ServicoPalavra.Infrastructure.Persistence;

internal static class PlanoBiblicoReadQueries
{
    internal static IQueryable<PlanoBiblicoDia> DiasPendentes(this AppDbContext db, Guid usuarioId) =>
        db.PlanosBiblicosDias.Where(dia => !db.ProgressosLeitura.Any(progresso =>
            progresso.PlanoBiblicoDiaId == dia.Id && progresso.UsuarioId == usuarioId && progresso.Concluido));
}
