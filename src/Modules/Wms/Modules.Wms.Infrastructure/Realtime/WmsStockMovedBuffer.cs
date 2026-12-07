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
