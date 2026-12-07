namespace Modules.Wms.Application;

/// <summary>
/// Spec WMS 2026-10-31 §11.5 y RF-100, más el del motor de tareas (spec 2026-11-26 §6.11) y el de los eventos de inventario detenidos (spec 2026-11-28 §4), más los de cada corte posterior: permisos
/// <c>wms.&lt;recurso&gt;.&lt;acción&gt;</c>, todos con
/// <c>RequiredModules: [wms]</c> (con el módulo apagado la máscara de entitlements los quita). Se registran todos desde el primer
/// corte aunque sus casos de uso lleguen después: <c>CompositionRootTests</c> exige definición y política por cada constante, y
/// sin la política <c>RequireAuthorization</c> no resuelve y el síntoma es 500, no 403.
/// </summary>
public static class WmsPermissions
{
    /// <summary>Crear y editar bodegas y ubicaciones.</summary>
    public const string WarehouseManage = "wms.warehouse.manage";

    /// <summary>Crear y editar dueños de inventario.</summary>
    public const string OwnerManage = "wms.owner.manage";

    /// <summary>Crear y editar perfiles de variante, unidades de medida y conversiones.</summary>
    public const string ProfileManage = "wms.profile.manage";

    /// <summary>Ver bodegas, ubicaciones, documentos y tareas.</summary>
    public const string DocumentRead = "wms.document.read";

    /// <summary>Ver existencias.</summary>
    public const string StockRead = "wms.stock.read";

    /// <summary>Exportar existencias.</summary>
    public const string StockExport = "wms.stock.export";

    /// <summary>Proponer un ajuste de inventario.</summary>
    public const string AdjustmentPropose = "wms.adjustment.propose";

    /// <summary>Aprobar un ajuste de inventario.</summary>
    public const string AdjustmentApprove = "wms.adjustment.approve";

    /// <summary>Crear y gestionar órdenes de compra.</summary>
    public const string PurchaseOrderManage = "wms.purchase_order.manage";

    /// <summary>Crear y gestionar traslados.</summary>
    public const string TransferManage = "wms.transfer.manage";

    /// <summary>Despachar un traslado.</summary>
    public const string TransferDispatch = "wms.transfer.dispatch";

    /// <summary>Recibir mercancía.</summary>
    public const string ReceiptPerform = "wms.receipt.perform";

    /// <summary>Abrir el documento de entrada, iniciar, confirmar y descartar una recepción (spec 2026-12-04, aprobado por el owner): es
    /// del supervisor. El operario sólo cuenta, con <see cref="ReceiptPerform"/>.</summary>
    public const string ReceiptManage = "wms.receipt.manage";

    /// <summary>Ubicar mercancía recibida.</summary>
    public const string PutawayPerform = "wms.putaway.perform";

    /// <summary>Resolver discrepancias de recepción.</summary>
    public const string DiscrepancyResolve = "wms.discrepancy.resolve";

    /// <summary>Contar inventario.</summary>
    public const string CountPerform = "wms.count.perform";

    /// <summary>Aprobar un conteo.</summary>
    public const string CountApprove = "wms.count.approve";

    /// <summary>Supervisar tareas: crear, asignar, priorizar, cancelar.</summary>
    public const string TaskManage = "wms.task.manage";

    /// <summary>Ver, reintentar y descartar los eventos de inventario que dejaron de aplicarse (spec 2026-11-28). Lo que se ve es un
    /// error interno y descartar un evento deja su inventario sin aplicar: sólo tiene sentido para quien puede arreglarlo.</summary>
    public const string InventoryEventsManage = "wms.inventory_event.manage";

    /// <summary>Gestionar pedidos de salida y sus reglas (spec T5 2026-11-28 D-8): liberar, asignar y cancelar pedidos de clientes, y
    /// decidir por fuente si se liberan y asignan solos. No es lo mismo que mover tareas (<see cref="TaskManage"/>).</summary>
    public const string OutboundManage = "wms.outbound.manage";

    /// <summary>Recoger pedidos de salida (spec T6 §6.5, D-10): tomar del bin y entregar en una estación de empaque.</summary>
    public const string PickPerform = "wms.pick.perform";

    /// <summary>Empacar y alistar pedidos de salida (spec T7 §6.5): abrir, llenar y cerrar placas en la estación y terminar el empaque.</summary>
    public const string PackPerform = "wms.pack.perform";

    /// <summary>Despachar pedidos de salida (spec T7 §6.5, DA-15): sacar de la bodega las placas de un pedido empacado o alistado.</summary>
    public const string ShipmentDispatch = "wms.shipment.dispatch";

    /// <summary>Ver la productividad de los operarios de una bodega (spec 2026-12-02 de productividad del supervisor, D-1): aparte de
    /// <see cref="TaskManage"/> a propósito, repartir tareas no es ver el rendimiento de las personas.</summary>
    public const string ProductivityRead = "wms.productivity.read";

    /// <summary>Ver el perfil operativo de una bodega y lo que QEP calcula de su historial (Warehouse Intelligence, D3).</summary>
    public const string IntelligenceRead = "wms.intelligence.read";

    /// <summary>Guardar y activar versiones del perfil operativo (Warehouse Intelligence, D3). Activar no crea ni cambia tareas.</summary>
    public const string IntelligenceManage = "wms.intelligence.manage";
}
