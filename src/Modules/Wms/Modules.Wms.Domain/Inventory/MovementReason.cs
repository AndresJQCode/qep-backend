namespace Modules.Wms.Domain.Inventory;

/// <summary>Por qué se movió el stock. Se persiste como texto: el nombre es contrato con la base y con los reportes.</summary>
public enum MovementReason
{
    Receipt,
    Putaway,
    InternalMove,
    TransferDispatch,
    TransferReceipt,
    Pick,
    Ship,
    Adjustment,
    InitialLoad,
    Reversal,
    StatusChange,
    ReturnToSupplier,
    WriteOff,

    /// <summary>Reabastecimiento de picking desde reserva por un pedido de salida (spec T5 §5.5). Se guarda por nombre, sin <c>CHECK</c>.</summary>
    Replenish,

    /// <summary>Meter o sacar mercancía de una placa en la estación de empaque (spec T7 §5.4). Se guarda por nombre, sin <c>CHECK</c>.</summary>
    Pack,

    /// <summary>Llevar una placa entera de la estación a un carril de despacho (spec T7 §5.7). Se guarda por nombre, sin <c>CHECK</c>.</summary>
    Stage,

    /// <summary>Llevar lo cruzado del muelle a una estación de empaque (spec T8 §5.4). Se guarda por nombre, sin <c>CHECK</c>.</summary>
    CrossDock,
}
