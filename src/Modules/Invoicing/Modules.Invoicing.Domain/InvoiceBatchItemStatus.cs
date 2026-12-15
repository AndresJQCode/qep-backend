namespace Modules.Invoicing.Domain;

/// <summary>El estado de un pedido dentro de una tanda de facturación. Se guarda por nombre: no se reordena y uno nuevo va al final.
/// <c>Pending</c> espera su turno; <c>Sending</c> un worker lo tiene reclamado; <c>Invoiced</c> la factura existe en el proveedor; <c>Skipped</c>
/// el pedido no estaba en condiciones y no se llamó al proveedor para crear; <c>Failed</c> no se facturó y se sabe (rechazo de datos,
/// conexión, permiso o corte antes de mandar; y también un pedido cuya factura existe pero cuya de flete sigue <c>Pending</c>, haya
/// salido o no); <c>ToConfirm</c> se mandó y no se sabe si el proveedor creó la del pedido: la fila de la factura sigue viva con la misma clave
/// y la tanda ya no depende del worker sino de una persona.</summary>
public enum InvoiceBatchItemStatus
{
    Pending,
    Sending,
    Invoiced,
    Skipped,
    Failed,
    ToConfirm,
}
