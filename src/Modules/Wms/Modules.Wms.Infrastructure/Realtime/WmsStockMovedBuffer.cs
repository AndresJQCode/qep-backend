using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Infrastructure.Realtime;

/// <summary>
/// Spec 2026-12-07 §2.1: un movimiento que el ledger escribió, con lo que ya tenía en memoria para avisarlo (bodega y si es virtual cada
/// lado, y el código de la placa de cada lado). Nunca lleva producto ni cantidad: el canal avisa, no transporta.
/// </summary>
internal sealed record StagedStockMovement(
    Guid TenantId,
    Guid MovementId,
    MovementReason Reason,
    Guid FromWarehouseId,
    Guid FromLocationId,
    bool FromIsVirtual,
    string? FromHandlingUnitCode,
    Guid ToWarehouseId,
    Guid ToLocationId,
    bool ToIsVirtual,
    string? ToHandlingUnitCode,
    DateTimeOffset OccurredAt);

/// <summary>
/// Spec 2026-12-07 §2.1: lo que el ledger escribió en esta unidad de trabajo, hasta su commit. Scoped, como <c>_staged</c> de
/// <c>BalanceChangeQueue</c>: <c>InventoryLedger</c> anota y <c>WmsUnitOfWork</c> lo avisa tras <c>CommitAsync</c>. Si la transacción se
/// deshace, se dispone sin guardar o el guardado falla, <see cref="Clear"/> lo descarta y no sale nada.
/// </summary>
internal sealed class WmsStockMovedBuffer
{
    private readonly List<StagedStockMovement> _staged = [];

    public bool IsEmpty => _staged.Count == 0;

    public void Stage(IEnumerable<StagedStockMovement> movements)
    {
        ArgumentNullException.ThrowIfNull(movements);
        _staged.AddRange(movements);
    }

    /// <summary>Lo anotado, en orden de anotación; deja el buffer vacío.</summary>
    public IReadOnlyList<StagedStockMovement> Drain()
    {
        var drained = _staged.ToArray();
        _staged.Clear();
        return drained;
    }

    public void Clear() => _staged.Clear();
}
