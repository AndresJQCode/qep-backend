using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Una serie y dónde está, para resolver lo que escanea la app (spec serie §5.5). La autoridad sigue siendo el ledger, que bloquea
/// las filas y vuelve a verificar el origen: lo que se lee acá es para responder temprano y con el texto.</summary>
public interface ISerialUnitRepository
{
    /// <summary>Las series de esa variante con esos textos (recortados), sin bloquear, incluidas las agregadas con <see cref="Add"/> que
    /// todavía no se guardaron. Las que no existen no aparecen.</summary>
    Task<IReadOnlyList<SerialUnit>> FindAsync(Guid tenantId, Guid variantId, IReadOnlyCollection<string> serials, CancellationToken ct);

    /// <summary>De esas ubicaciones del tenant (de cualquier bodega), las de re-entrada: <c>SUPPLIER</c>, <c>CUSTOMER</c> y
    /// <c>ADJUSTMENT</c>. Una serie ahí fue devuelta, despachada o dada de baja y puede volver a entrar (§5.3, D-8).</summary>
    Task<IReadOnlySet<Guid>> ReentryLocationsAsync(Guid tenantId, IReadOnlyCollection<Guid> locationIds, CancellationToken ct);

    /// <summary>Spec serie §6.4: las series que un <c>Pick</c> tiene en la mano: las que están en <c>HANDLING</c> y cuyo último movimiento del
    /// documento <c>("Task", taskId)</c> las llevó ahí (ninguna otra tarea saca de <c>HANDLING</c> lo que ésta tomó). <c>LineId</c> es la línea
    /// de la tarea que las tomó. Ve las series rastreadas en esta transacción con su ubicación de ahora.</summary>
    Task<IReadOnlyList<SerialInHand>> ListInHandAsync(Guid tenantId, Guid taskId, CancellationToken ct);

    /// <summary>Spec serie §7: las series que están dentro de esas placas, con su estado de ahora (también las que esta transacción movió y
    /// todavía no guardó).</summary>
    Task<IReadOnlyList<SerialUnit>> ListInHandlingUnitsAsync(Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken ct);

    /// <summary>Spec serie §7: las series que salieron con el despacho de ese pedido de salida (movimientos <c>Ship</c> con documento
    /// <c>("OutboundOrder", outboundOrderId)</c>), con la línea del pedido de salida que las llevó.</summary>
    Task<IReadOnlyList<ShippedSerial>> ListShippedAsync(Guid tenantId, Guid outboundOrderId, CancellationToken ct);

    /// <summary>Spec serie §7 (<c>GET /serials</c>): las series del tenant con esos filtros, ordenadas por texto, con su ubicación y su placa.
    /// Lectura sin rastreo; los filtros nulos no acotan.</summary>
    Task<SerialSearchPage> SearchAsync(SerialSearch search, CancellationToken ct);

    void Add(SerialUnit unit);
}

public sealed record SerialSearch(
    Guid TenantId, Guid? WarehouseId, Guid? VariantId, Guid? LocationId, Guid? HandlingUnitId, string? Serial, long Offset, int Limit);

public sealed record SerialSearchPage(IReadOnlyList<SerialSearchRow> Rows, int Total);

/// <summary>Una serie con dónde está: el rol de la ubicación y el estado van por nombre.</summary>
public sealed record SerialSearchRow(
    Guid Id,
    string Serial,
    Guid VariantId,
    Guid OwnerId,
    Guid LocationId,
    string LocationCode,
    string LocationRole,
    string Status,
    Guid? HandlingUnitId,
    string? HandlingUnitCode);

/// <summary>Una serie despachada: su texto y la línea del pedido de salida (<c>outbound_order_lines.id</c>) que la llevó.</summary>
public sealed record ShippedSerial(string Serial, Guid? LineId);

/// <summary>Una serie en la mano de un <c>Pick</c>: su id, su texto, su variante y la línea que la tomó.</summary>
public sealed record SerialInHand(Guid Id, string Serial, Guid VariantId, Guid? LineId);
