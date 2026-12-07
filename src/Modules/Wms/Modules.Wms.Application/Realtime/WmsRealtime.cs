using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Spec 2026-11-28 §4.3: los tópicos de Bodegas en el hub global. El prefijo es lo anterior al primer <c>:</c>.</summary>
public static class WmsRealtimeTopics
{
    public const string Prefix = "wms";

    /// <summary>El tópico de una bodega: <c>wms:warehouse:{id}</c>, con el Guid en minúscula y con guiones.</summary>
    public static string WarehouseOf(Guid warehouseId) => $"{Prefix}:warehouse:{warehouseId:D}";

    /// <summary>Sólo la forma canónica: otra escritura del mismo Guid caería en otro grupo del hub y nunca recibiría nada.</summary>
    public static bool TryParseWarehouse(string? topic, out Guid warehouseId)
    {
        warehouseId = Guid.Empty;
        const string head = $"{Prefix}:warehouse:";
        return topic is not null
            && topic.StartsWith(head, StringComparison.Ordinal)
            && Guid.TryParseExact(topic.AsSpan(head.Length), "D", out warehouseId)
            && string.Equals(topic, WarehouseOf(warehouseId), StringComparison.Ordinal);
    }

    /// <summary>Spec 2026-11-30 §7.4: el tablero de operarios de una bodega, <c>wms:operators:{id}</c>. Aparte del de la bodega a propósito:
    /// ése lo escuchan los operarios con <c>wms.document.read</c>, y el estado de sus compañeros no les toca.</summary>
    public static string OperatorsOf(Guid warehouseId) => $"{Prefix}:operators:{warehouseId:D}";

    /// <summary>Sólo la forma canónica, como <see cref="TryParseWarehouse"/>.</summary>
    public static bool TryParseOperators(string? topic, out Guid warehouseId)
    {
        warehouseId = Guid.Empty;
        const string head = $"{Prefix}:operators:";
        return topic is not null
            && topic.StartsWith(head, StringComparison.Ordinal)
            && Guid.TryParseExact(topic.AsSpan(head.Length), "D", out warehouseId)
            && string.Equals(topic, OperatorsOf(warehouseId), StringComparison.Ordinal);
    }
}

/// <summary>Los nombres de los eventos del hub: la app los escucha tal cual (<c>target.on("wmsTaskChanged")</c>).</summary>
public static class WmsRealtimeEvents
{
    /// <summary><c>{ taskId, kind }</c> al miembro afectado, en todos sus dispositivos.</summary>
    public const string TaskChanged = "wmsTaskChanged";

    /// <summary><c>{ warehouseId }</c> al tópico de la bodega.</summary>
    public const string WarehouseTasksChanged = "wmsWarehouseTasksChanged";

    /// <summary>Spec 2026-11-30 §7.4: <c>{ version }</c> al miembro (todos sus dispositivos) cuando cambia <b>su</b> estado. La app relee
    /// <c>GET /me/availability</c> si la versión es mayor que la que tiene.</summary>
    public const string AvailabilityChanged = "wmsAvailabilityChanged";

    /// <summary><c>{ warehouseId }</c> al tópico <c>wms:operators:{id}</c>: cambió el estado o la tarea en curso de un operario de esa bodega.
    /// Uno por bodega y por commit; la consola relee el tablero.</summary>
    public const string OperatorsChanged = "wmsOperatorsChanged";

    /// <summary>Spec 2026-12-07: <c>{ movementId, reason, fromLocationId, toLocationId, handlingUnitCode, occurredAt }</c> al tópico de la
    /// bodega, uno por ruta y por commit. <c>reason</c> va por nombre (<c>Putaway</c>, <c>Pick</c>, <c>InternalMove</c>…). Un lado nulo es una
    /// ubicación virtual (<c>PROVEEDOR</c>, <c>AJUSTE</c>…): el visor no la dibuja. <c>handlingUnitCode</c> es nulo si el stock va suelto.
    /// Sólo ids y un código, ni producto ni cantidad: el canal avisa, no transporta, y el visor relee <c>GET …/layout/bins</c>.</summary>
    public const string StockMoved = "wmsStockMoved";
}

/// <summary>
/// Spec 2026-11-28 §4.3: quién puede escuchar el tópico de una bodega. Vive en Application para no agregar una referencia de proyecto a
/// <c>Wms.Api</c> ni romper <c>ApplicationOnlyReferencesTenancyAmongTheModules</c>; el autorizador del hub sólo la llama. Exige el módulo
/// <c>wms</c> prendido (la misma regla que <c>TenantModuleGuard</c>: un tenant sin fila, el stub de desarrollo, no se niega),
/// <c>wms.document.read</c> del miembro <b>ahora</b> (se resuelve de la base: el <c>Subscribe</c> llega mucho después del apretón y el hub
/// no tiene claims de la petición) y que la bodega sea del tenant de la conexión. No hay permiso por bodega: <c>member_scopes</c> está vacía
/// y nadie la lee, así que se usa el permiso del tablero. Una bodega ajena es lo mismo que una inexistente: nunca un 404 que confirme que
/// el id existe en otro tenant.
/// </summary>
public sealed class WmsRealtimeAccess(ITenantModules tenantModules, IWmsMemberDirectory members, IWarehouseRepository warehouses)
{
    public async Task<bool> CanSubscribeAsync(Guid tenantId, Guid memberId, string topic, CancellationToken cancellationToken)
    {
        // Dos formas (spec 2026-11-30 §7.4): la bodega pide ver documentos; el tablero de operarios, gestionar tareas (D-2).
        string permission;
        Guid warehouseId;
        if (WmsRealtimeTopics.TryParseWarehouse(topic, out var warehouse))
        {
            (permission, warehouseId) = (WmsPermissions.DocumentRead, warehouse);
        }
        else if (WmsRealtimeTopics.TryParseOperators(topic, out var board))
        {
            (permission, warehouseId) = (WmsPermissions.TaskManage, board);
        }
        else
        {
            return false;
        }

        var modules = await tenantModules.FindAsync(tenantId, cancellationToken);
        if (modules is not null && !modules.IsEnabled(TenantModuleKeys.Wms))
        {
            return false;
        }

        return await members.CanPerformAsync(tenantId, memberId, permission, cancellationToken)
            && await warehouses.ExistsAsync(tenantId, new WarehouseId(warehouseId), cancellationToken);
    }
}
