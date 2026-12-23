namespace Modules.Projects.Domain;

/// <summary>
/// Rol (<c>ProjectRole</c>): perfil que trabaja en un proyecto, con su tarifa por hora (<see cref="HourlyRate"/>). No se borra:
/// las horas de las plantillas de alcance, y desde la rebanada 2 las de las cotizaciones, lo nombran; se archiva. La lista del
/// tenant se reemplaza entera por <see cref="ProjectRoleCatalog.Replace"/>, que fija también la <see cref="Position"/>.
/// </summary>
public sealed class ProjectRole
{
    public const int NameMaxLength = 80;

    // Tope de la tarifa: cabe en numeric(14,2) con holgura y es lo que el validador deja pasar.
    public const decimal MaxHourlyRate = 999_999_999_999.99m;

    private ProjectRole() => Name = string.Empty;

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; }

    public decimal HourlyRate { get; private set; }

    public bool IsArchived { get; private set; }

    /// <summary>Lugar en la lista del tenant, desde 1. La pantalla repinta la lista en este orden.</summary>
    public int Position { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>La red del dominio: el 422 con campo lo da antes el validador de Application.</summary>
    public static ProjectRole Create(
        Guid tenantId, Guid id, string name, decimal hourlyRate, bool archived, int position, DateTimeOffset now)
    {
        var role = new ProjectRole { Id = id, TenantId = tenantId, CreatedAt = now };
        role.Place(name, hourlyRate, archived, position, now);
        return role;
    }

    /// <summary>Renombrar, cambiar la tarifa, archivar y restaurar son la misma operación con otros valores: el <c>PUT</c> reemplaza todo.</summary>
    public void Place(string name, decimal hourlyRate, bool archived, int position, DateTimeOffset now)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > NameMaxLength)
        {
            throw new ArgumentException($"A role name has 1 to {NameMaxLength} characters.", nameof(name));
        }

        if (hourlyRate is < 0m or > MaxHourlyRate)
        {
            throw new ArgumentOutOfRangeException(nameof(hourlyRate), hourlyRate, "The hourly rate is out of range.");
        }

        if (position < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(position), position, "Positions start at 1.");
        }

        Name = trimmed;
        HourlyRate = hourlyRate;
        IsArchived = archived;
        Position = position;
        UpdatedAt = now;
    }
}
