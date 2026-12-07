namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// Un tipo de equipo del catálogo del tenant (spec 2026-12-07). Las seis semillas nacen con <see cref="IsSeed"/> y se pueden renombrar
/// y borrar si no están en uso. El nombre es único por tenant sin distinguir mayúsculas: lo garantiza el índice, no el dominio.
/// </summary>
public sealed class EquipmentType
{
    public const int NameMaxLength = 80;

    private EquipmentType()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public bool IsSeed { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static EquipmentType Create(Guid id, Guid tenantId, string name, DateTimeOffset now) => Build(id, tenantId, name, false, now);

    /// <summary>Lo usan las pruebas: la siembra real es SQL (<c>EquipmentTypeSeeds</c>) con los mismos valores.</summary>
    public static EquipmentType CreateSeed(Guid id, Guid tenantId, string name, DateTimeOffset now) => Build(id, tenantId, name, true, now);

    public void Rename(string name, DateTimeOffset now)
    {
        Name = NormalizeName(name);
        Version++;
        UpdatedAt = now;
    }

    private static EquipmentType Build(Guid id, Guid tenantId, string name, bool isSeed, DateTimeOffset now) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            Name = NormalizeName(name),
            IsSeed = isSeed,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

    private static string NormalizeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, NameMaxLength);
        return trimmed;
    }
}
