namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// Una versión del perfil operativo de una bodega (spec 2026-12-07). Una versión es una foto inmutable: <see cref="Profile"/> se
/// fija en <see cref="Save"/> y no hay método que lo cambie, que es lo que hace cumplir «una versión guardada no se edita». Sólo
/// cambian el estado y los sellos de activación y reemplazo. Guarda <see cref="Guid"/> y no los ids de <c>Warehousing</c>: la FK a
/// bodega la crea la migración a mano, como la de equipos.
/// </summary>
public sealed class OperatingProfileVersion
{
    private OperatingProfileVersion()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    /// <summary>1, 2, 3… por bodega.</summary>
    public int Number { get; private set; }

    public OperatingProfileStatus Status { get; private set; }

    /// <summary>La forma del <c>jsonb</c>: deja que un corte futuro lea una forma vieja sin migrar datos.</summary>
    public short SchemaVersion { get; private set; } = 1;

    public OperatingProfileSettings Profile { get; private set; } = default!;

    /// <summary>La huella de <see cref="Profile"/> sin estrategia, calculada al guardar y no al leer: así no cambia si mañana cambia la
    /// forma canónica y activar compara contra lo que se calculó entonces. <c>null</c> en las versiones anteriores a ella.</summary>
    public string? ProfileFingerprint { get; private set; }

    /// <summary>La versión del motor de simulación con la que se guardó; <c>null</c> en las anteriores.</summary>
    public string? EngineVersion { get; private set; }

    /// <summary>Membresía de quien guardó la versión.</summary>
    public Guid CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? ActivatedBy { get; private set; }

    public DateTimeOffset? ActivatedAt { get; private set; }

    public Guid? SupersededBy { get; private set; }

    public DateTimeOffset? SupersededAt { get; private set; }

    public long Version { get; private set; }

    /// <summary>Las violaciones son defectos de quien llama (el handler ya respondió 422 antes): lanzan <see cref="ArgumentException"/>.</summary>
    public static OperatingProfileVersion Save(
        Guid id,
        Guid tenantId,
        Guid warehouseId,
        int number,
        OperatingProfileSettings profile,
        string profileFingerprint,
        string engineVersion,
        Guid by,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!OperatingProfileStrategy.IsFingerprint(profileFingerprint))
        {
            throw new ArgumentException("The fingerprint is PRM- and six upper-case hex digits.", nameof(profileFingerprint));
        }

        if (string.IsNullOrEmpty(engineVersion) || engineVersion.Length > 16)
        {
            throw new ArgumentException("The engine version has from 1 to 16 characters.", nameof(engineVersion));
        }

        if (number < 1)
        {
            throw new ArgumentException("The version number starts at 1.", nameof(number));
        }

        if (profile.Goals is null
            || profile.Goals.Count != OperatingProfileCatalog.Goals.Count
            || !profile.Goals.ToHashSet(StringComparer.Ordinal).SetEquals(OperatingProfileCatalog.Goals))
        {
            throw new ArgumentException("The goals must be a permutation of the catalog.", nameof(profile));
        }

        if (profile.CutoffTimes is null || profile.CutoffTimes.Distinct(StringComparer.Ordinal).Count() != profile.CutoffTimes.Count)
        {
            throw new ArgumentException("The cutoff times must not repeat.", nameof(profile));
        }

        return new OperatingProfileVersion
        {
            Id = id,
            TenantId = tenantId,
            WarehouseId = warehouseId,
            Number = number,
            Status = OperatingProfileStatus.Saved,
            Profile = profile,
            ProfileFingerprint = profileFingerprint,
            EngineVersion = engineVersion,
            CreatedBy = by,
            CreatedAt = now,
            Version = 1,
        };
    }

    /// <summary>Desde <c>Saved</c> o <c>Superseded</c> (volver a una anterior limpia sus marcas de reemplazo). Desde
    /// <c>Active</c> es un defecto: el handler responde antes, sin escribir.</summary>
    public void Activate(Guid by, DateTimeOffset now)
    {
        if (Status == OperatingProfileStatus.Active)
        {
            throw new InvalidOperationException("The version is already active.");
        }

        Status = OperatingProfileStatus.Active;
        ActivatedBy = by;
        ActivatedAt = now;
        SupersededBy = null;
        SupersededAt = null;
        Version++;
    }

    /// <summary>Sólo se reemplaza lo que estuvo activo; <paramref name="by"/> es quien activó la que la reemplaza.</summary>
    public void Supersede(Guid by, DateTimeOffset now)
    {
        if (Status != OperatingProfileStatus.Active)
        {
            throw new InvalidOperationException("Only an active version can be superseded.");
        }

        Status = OperatingProfileStatus.Superseded;
        SupersededBy = by;
        SupersededAt = now;
        Version++;
    }
}
