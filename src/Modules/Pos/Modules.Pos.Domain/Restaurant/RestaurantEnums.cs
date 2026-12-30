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
}

/// <summary>Los estados de listo y entregado llegan con la cocina; se guarda como texto, así que no piden migración.</summary>
public enum CheckItemStatus
{
    Sent,
    Cancelled,
}
