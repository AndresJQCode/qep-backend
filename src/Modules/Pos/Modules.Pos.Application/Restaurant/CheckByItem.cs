using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Lo que comparten cancelar, marcar listo y entregar: de un plato a su cuenta, con el candado tomado.</summary>
internal static class CheckByItem
{
    /// <summary>
    /// Con una transacción abierta. El plato se lee por primera vez después del candado de la cuenta: de dos acciones a la vez,
    /// una ve la otra.
    /// </summary>
    public static async Task<TableCheck> LockAsync(
        ITableCheckRepository checks, Guid tenantId, Guid itemId, CancellationToken cancellationToken)
    {
        var checkId = await checks.FindIdByItemAsync(tenantId, new CheckItemId(itemId), cancellationToken)
            ?? throw TableCheckErrors.ItemNotFound(itemId);
        return await checks.FindWithRoundsAsync(tenantId, checkId, forUpdate: true, cancellationToken)
            ?? throw TableCheckErrors.ItemNotFound(itemId);
    }
}
