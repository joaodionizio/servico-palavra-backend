using ServicoPalavra.Application.Abstractions;

namespace ServicoPalavra.Application.PlanosBiblicos;

public sealed class PlanoBiblicoTransaction(IPlanoBiblicoRepository planos, IUnitOfWork unitOfWork)
{
    public async Task<T> ExecuteAsync<T>(Guid usuarioId, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        T result = default!;
        await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            await planos.LockUsuarioAsync(usuarioId, cancellationToken);
            result = await action();
        }, cancellationToken);
        return result;
    }
}
