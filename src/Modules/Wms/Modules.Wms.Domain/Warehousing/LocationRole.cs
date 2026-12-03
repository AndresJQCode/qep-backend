namespace Modules.Wms.Domain.Warehousing;

public enum LocationRole
{
    Receiving,
    Storage,
    Picking,
    Shipping,
    Quarantine,
    Returns,
    Transit,
    Adjustment,
    Supplier,
    Customer,

    /// <summary>T6: la mano o el carro del operario en una tarea de dos pasos. La crea sólo el sistema, una por bodega.</summary>
    Handling,

    /// <summary>T6: estación de empaque, destino de la entrega de un picking. Nunca admite almacenamiento ni picking.</summary>
    Packing,
}
