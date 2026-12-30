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
