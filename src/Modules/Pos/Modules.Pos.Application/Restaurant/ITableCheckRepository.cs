using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

public interface ITableCheckRepository
{
    /// <param name="forUpdate">Bloquea la fila de la cuenta; necesita una transacción abierta.</param>
    Task<TableCheck?> FindAsync(Guid tenantId, TableCheckId id, bool forUpdate, CancellationToken cancellationToken);

    /// <summary>La cuenta con sus comandas y platos.</summary>
    /// <param name="forUpdate">
    /// Bloquea la fila de la cuenta y lee los platos después; necesita una transacción abierta. Sin candado todo sale de una
    /// sola consulta, para que el total y los platos sean de la misma foto.
    /// </param>
    Task<TableCheck?> FindWithRoundsAsync(Guid tenantId, TableCheckId id, bool forUpdate, CancellationToken cancellationToken);

    /// <summary>De qué cuenta es el plato, sin traer nada al seguimiento; <c>null</c> si no existe en el tenant.</summary>
    Task<TableCheckId?> FindIdByItemAsync(Guid tenantId, CheckItemId itemId, CancellationToken cancellationToken);

    Task<IReadOnlyList<TableCheck>> ListOpenAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<bool> HasOpenAsync(Guid tenantId, Guid tableId, CancellationToken cancellationToken);

    void Add(TableCheck check);
}
