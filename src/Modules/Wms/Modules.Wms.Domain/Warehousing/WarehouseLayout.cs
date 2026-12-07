namespace Modules.Wms.Domain.Warehousing;

/// <summary>Los tipos de elemento del plano (spec 2026-12-06 §3). Los nombres viajan por la API y viven en <c>CK_layout_elements_kind</c>.</summary>
public enum LayoutElementKind
{
    Rack,
    Zone,
    Dock,
}

/// <summary>
/// Un elemento como llega para guardarse (spec 2026-12-06 §2.3): <see cref="Id"/> nulo es un elemento nuevo y el servidor le da el suyo.
/// <see cref="Levels"/> y <see cref="Positions"/> sólo los pone el generador de estanterías; un elemento existente conserva los suyos.
/// </summary>
public sealed record LayoutElementDraft(
    Guid? Id,
    LayoutElementKind Kind,
    Guid? LocationId,
    string Name,
    decimal X,
    decimal Z,
    decimal WidthM,
    decimal DepthM,
    decimal HeightM,
    decimal RotationDeg,
    int? Levels = null,
    int? Positions = null);

/// <summary>
/// El plano de una bodega: las medidas del edificio y sus elementos (spec 2026-12-06). Una fila por bodega; sin fila la bodega no tiene
/// plano. Guarda <see cref="Guid"/> y no los ids de <c>Warehousing</c>: las FKs a bodega y ubicación las crea la migración a mano, como
/// las de <c>HandlingUnit</c>. La rebanada 1 sólo lo lee; escribirlo (y sus reglas) es la rebanada 2.
/// </summary>
public sealed class WarehouseLayout
{
    private readonly List<LayoutElement> _elements = [];

    private WarehouseLayout()
    {
    }

    public Guid WarehouseId { get; private set; }

    public Guid TenantId { get; private set; }

    public decimal WidthM { get; private set; }

    public decimal LengthM { get; private set; }

    public decimal HeightM { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<LayoutElement> Elements => _elements;

    public static WarehouseLayout Create(
        Guid tenantId, Guid warehouseId, decimal widthM, decimal lengthM, decimal heightM, DateTimeOffset now)
    {
        if (widthM <= 0 || lengthM <= 0 || heightM <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(widthM), "The building dimensions must be positive.");
        }

        return new WarehouseLayout
        {
            TenantId = tenantId,
            WarehouseId = warehouseId,
            WidthM = widthM,
            LengthM = lengthM,
            HeightM = heightM,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }
}

/// <summary>Un elemento del plano: posición en metros desde la esquina del edificio, tamaño y giro. <c>LocationId</c> lo ata a una ubicación.</summary>
public sealed class LayoutElement
{
    private LayoutElement()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public LayoutElementKind Kind { get; private set; }

    public Guid? LocationId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public decimal XM { get; private set; }

    public decimal ZM { get; private set; }

    public decimal WidthM { get; private set; }

    public decimal DepthM { get; private set; }

    public decimal HeightM { get; private set; }

    public decimal RotationDeg { get; private set; }

    public int? Levels { get; private set; }

    public int? Positions { get; private set; }
}
