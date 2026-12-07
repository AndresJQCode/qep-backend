namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// Un equipo de picking de una bodega (spec 2026-12-07): carro, estibador, montacargas… El <c>PUT</c> reemplaza la ficha entera y el
/// equipo no cambia de bodega. Guarda <see cref="Guid"/> y no los ids de <c>Warehousing</c>: la FK a bodega la crea la migración a
/// mano, como la del plano. Restricciones y modalidades van sin repetir y en el orden del enum; por dentro son texto
/// (<c>text[]</c>), mismo patrón que <c>Location._storageClasses</c>.
/// </summary>
public sealed class Equipment
{
    public const int CodeMaxLength = 32;
    public const int NameMaxLength = 80;

    private readonly List<string> _restrictions = [];
    private readonly List<string> _pickingModes = [];

    private Equipment()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public Guid TypeId { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public int Quantity { get; private set; }

    public decimal? MaxWeightKg { get; private set; }

    public decimal? MaxVolumeL { get; private set; }

    public decimal? LengthCm { get; private set; }

    public decimal? WidthCm { get; private set; }

    public decimal? HeightCm { get; private set; }

    public int? Compartments { get; private set; }

    public IReadOnlyList<EquipmentRestriction> Restrictions => [.. _restrictions.Select(Enum.Parse<EquipmentRestriction>)];

    public IReadOnlyList<PickingMode> PickingModes => [.. _pickingModes.Select(Enum.Parse<PickingMode>)];

    public EquipmentStatus Status { get; private set; }

    /// <summary>Las tres columnas de la posición base: todas o ninguna (<c>CK_equipment_base_position</c>).</summary>
    public decimal? BaseXM { get; private set; }

    public decimal? BaseZM { get; private set; }

    public decimal? BaseRotationDeg { get; private set; }

    /// <summary>La vista tipada de las tres columnas; la persistencia mapea las columnas, no esta propiedad.</summary>
    public EquipmentBasePosition? BasePosition =>
        BaseXM is { } x && BaseZM is { } z && BaseRotationDeg is { } rotation ? new EquipmentBasePosition(x, z, rotation) : null;

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Equipment Create(
        Guid id,
        Guid tenantId,
        Guid warehouseId,
        Guid typeId,
        string code,
        string name,
        int quantity,
        decimal? maxWeightKg,
        decimal? maxVolumeL,
        decimal? lengthCm,
        decimal? widthCm,
        decimal? heightCm,
        int? compartments,
        IEnumerable<EquipmentRestriction> restrictions,
        IEnumerable<PickingMode> pickingModes,
        EquipmentStatus status,
        EquipmentBasePosition? basePosition,
        DateTimeOffset now)
    {
        var equipment = new Equipment
        {
            Id = id,
            TenantId = tenantId,
            WarehouseId = warehouseId,
            Version = 1,
            CreatedAt = now,
        };
        equipment.Apply(
            typeId, code, name, quantity, maxWeightKg, maxVolumeL, lengthCm, widthCm, heightCm, compartments, restrictions, pickingModes,
            status, basePosition, now);
        return equipment;
    }

    /// <summary>Reemplaza todos los campos editables y sube la versión.</summary>
    public void Update(
        Guid typeId,
        string code,
        string name,
        int quantity,
        decimal? maxWeightKg,
        decimal? maxVolumeL,
        decimal? lengthCm,
        decimal? widthCm,
        decimal? heightCm,
        int? compartments,
        IEnumerable<EquipmentRestriction> restrictions,
        IEnumerable<PickingMode> pickingModes,
        EquipmentStatus status,
        EquipmentBasePosition? basePosition,
        DateTimeOffset now)
    {
        Apply(
            typeId, code, name, quantity, maxWeightKg, maxVolumeL, lengthCm, widthCm, heightCm, compartments, restrictions, pickingModes,
            status, basePosition, now);
        Version++;
    }

    private static string NormalizeCode(string code)
    {
        // El validador da el 422 con el campo; acá sólo se protege el agregado (no se reutiliza LocationCodes.Normalize: lanza un
        // WmsDomainException con el código de error de una bodega o ubicación, y el contrato no tiene uno para equipos).
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        var normalized = code.Trim().ToUpperInvariant();
        if (normalized.Length > CodeMaxLength || !normalized.All(IsAllowed))
        {
            throw new ArgumentException("The code must have 1 to 32 characters among A-Z, 0-9, '.', '_' and '-'.", nameof(code));
        }

        return normalized;
    }

    private static bool IsAllowed(char c) =>
        c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-';

    private static string NormalizeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, NameMaxLength);
        return trimmed;
    }

    private static decimal? Positive(decimal? value)
    {
        if (value is { } measure)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(measure, nameof(value));
        }

        return value;
    }

    private void Apply(
        Guid typeId,
        string code,
        string name,
        int quantity,
        decimal? maxWeightKg,
        decimal? maxVolumeL,
        decimal? lengthCm,
        decimal? widthCm,
        decimal? heightCm,
        int? compartments,
        IEnumerable<EquipmentRestriction> restrictions,
        IEnumerable<PickingMode> pickingModes,
        EquipmentStatus status,
        EquipmentBasePosition? basePosition,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(restrictions);
        ArgumentNullException.ThrowIfNull(pickingModes);
        ArgumentOutOfRangeException.ThrowIfLessThan(quantity, 1);
        if (compartments is { } count)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(count, 1, nameof(compartments));
        }

        // Todo se valida antes de asignar: un lanzamiento a medias no deja la ficha mezclada.
        var normalizedCode = NormalizeCode(code);
        var normalizedName = NormalizeName(name);
        var weight = Positive(maxWeightKg);
        var volume = Positive(maxVolumeL);
        var length = Positive(lengthCm);
        var width = Positive(widthCm);
        var height = Positive(heightCm);
        var restrictionNames = restrictions.Distinct().Order().Select(restriction => restriction.ToString()).ToList();
        var modeNames = pickingModes.Distinct().Order().Select(mode => mode.ToString()).ToList();

        TypeId = typeId;
        Code = normalizedCode;
        Name = normalizedName;
        Quantity = quantity;
        MaxWeightKg = weight;
        MaxVolumeL = volume;
        LengthCm = length;
        WidthCm = width;
        HeightCm = height;
        Compartments = compartments;
        _restrictions.Clear();
        _restrictions.AddRange(restrictionNames);
        _pickingModes.Clear();
        _pickingModes.AddRange(modeNames);
        Status = status;
        BaseXM = basePosition?.X;
        BaseZM = basePosition?.Z;
        BaseRotationDeg = basePosition?.RotationDeg;
        UpdatedAt = now;
    }
}
