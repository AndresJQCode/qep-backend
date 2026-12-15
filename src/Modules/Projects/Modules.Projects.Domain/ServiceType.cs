using BuildingBlocks.Domain;

namespace Modules.Projects.Domain;

/// <summary>
/// La foto de la variante de servicio al guardar el tipo, para pintarlo si la variante desaparece del catálogo (spec 2026-12-15,
/// decisión 7). El nombre, el código y el IVA vigentes salen del catálogo; esta foto sólo es el respaldo.
/// </summary>
public sealed record ServiceVariantSnapshot
{
    public const int NameMaxLength = 200;

    // El mismo tope que el código de una variante del catálogo (Product.CodeMaxLength).
    public const int CodeMaxLength = 60;

    public ServiceVariantSnapshot(Guid variantId, Guid productId, string name, string code)
    {
        VariantId = variantId;
        ProductId = productId;
        Name = SnapshotText.Fit(name, NameMaxLength);
        Code = SnapshotText.Fit(code, CodeMaxLength);
    }

    public Guid VariantId { get; }

    public Guid ProductId { get; }

    public string Name { get; }

    public string Code { get; }
}

/// <summary>
/// Tipo de servicio (<c>ServiceType</c>): el nombre con que se cobra un ítem, apoyado en una variante de servicio del catálogo. Se
/// archiva y se restaura, no se borra. A lo sumo uno por tenant es el tipo por defecto. Toda escritura sube <see cref="Version"/>,
/// el token de concurrencia: dos ediciones o dos «por defecto» a la vez chocan en 412.
/// </summary>
public sealed class ServiceType
{
    public const int NameMaxLength = 80;

    private ServiceType()
    {
        Name = string.Empty;
        Variant = null!;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; }

    public ServiceVariantSnapshot Variant { get; private set; }

    public bool IsDefault { get; private set; }

    public bool IsArchived { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>La red del dominio: el 422 con campo lo da antes el validador de Application.</summary>
    public static ServiceType Create(Guid tenantId, string name, ServiceVariantSnapshot variant, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Name = NormalizeName(name),
            Variant = variant,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

    public void Update(string name, ServiceVariantSnapshot variant, DateTimeOffset now)
    {
        Name = NormalizeName(name);
        Variant = variant;
        Touch(now);
    }

    /// <summary>Un tipo archivado no puede ser el de por defecto. Devuelve <c>false</c> si ya lo era (nada cambia).</summary>
    public bool MarkDefault(DateTimeOffset now)
    {
        if (IsArchived)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ValidationFailed,
                "An archived service type cannot be the default one.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["IsDefault"] = ["Restaura el tipo antes de marcarlo por defecto."],
                });
        }

        if (IsDefault)
        {
            return false;
        }

        IsDefault = true;
        Touch(now);
        return true;
    }

    public bool UnmarkDefault(DateTimeOffset now)
    {
        if (!IsDefault)
        {
            return false;
        }

        IsDefault = false;
        Touch(now);
        return true;
    }

    /// <summary>Archivar también desmarca el tipo por defecto. Idempotente: <c>false</c> si ya estaba archivado.</summary>
    public bool Archive(DateTimeOffset now)
    {
        if (IsArchived)
        {
            return false;
        }

        IsArchived = true;
        IsDefault = false;
        Touch(now);
        return true;
    }

    /// <summary>Restaurar no lo vuelve a marcar por defecto. Idempotente: <c>false</c> si no estaba archivado.</summary>
    public bool Restore(DateTimeOffset now)
    {
        if (!IsArchived)
        {
            return false;
        }

        IsArchived = false;
        Touch(now);
        return true;
    }

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }

    private static string NormalizeName(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > NameMaxLength)
        {
            throw new ArgumentException($"A service type name has 1 to {NameMaxLength} characters.", nameof(name));
        }

        return trimmed;
    }
}
