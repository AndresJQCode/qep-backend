namespace Modules.Pos.Domain.Restaurant;

// Los nombres son contrato (spec 905): viajan así por HTTP y se guardan como texto.
public enum TableShape
{
    Round,
    Square,
    Rectangular,
}

public enum FloorElementKind
{
    Wall,
    Door,
    Window,
    Bar,
    Column,
    Plant,
}

public enum FloorStyle
{
    Oak,
    Terracotta,
    Terrace,
    Stone,
}

public enum TableCheckStatus
{
    Open,
    Released,

    /// <summary>Cobrada (spec 911): la mesa queda libre y la venta guarda el dinero.</summary>
    Charged,
}

/// <summary>Listo y entregado llegaron con la cocina (spec 909); se guarda como texto, así que no piden migración.</summary>
public enum CheckItemStatus
{
    Sent,
    Cancelled,
    Ready,
    Served,
}
