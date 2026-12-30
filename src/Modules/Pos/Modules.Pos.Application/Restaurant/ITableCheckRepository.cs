using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

public interface ITableCheckRepository
{
    /// <param name="forUpdate">Bloquea la fila de la cuenta; necesita una transacción abierta.</param>
    Task<TableCheck?> FindAsync(Guid tenantId, TableCheckId id, bool forUpdate, CancellationToken cancellationToken);

    Task<IReadOnlyList<TableCheck>> ListOpenAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<bool> HasOpenAsync(Guid tenantId, Guid tableId, CancellationToken cancellationToken);

    void Add(TableCheck check);
}
