namespace Modules.Messaging.Domain;

/// <summary>
/// Spec 2026-12-06 §2: un equipo de la bandeja (Ventas, Soporte…). Sólo agrupa personas para que quien transfiere una conversación vea a
/// qué equipo pertenece cada asesor; no condiciona nada más. La unicidad del nombre (sin distinguir mayúsculas, por tenant) no la
/// arbitra esta clase sino <c>IX_teams_tenant_name</c>, y <c>MessagingSaveChanges</c> la traduce a <c>messaging.team.name_taken</c>.
/// Las personas viven en <see cref="TeamMember"/>.
/// </summary>
public sealed class Team
{
    public const int NameMaxLength = 60;

    // EF Core materializa por acá; Create es el único punto de entrada.
    private Team()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public long Version { get; private set; }

    public static Team Create(Guid tenantId, string? name, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        TenantId = tenantId,
        Name = NormalizeName(name),
        CreatedAt = now,
        UpdatedAt = now,
        Version = 1,
    };

    /// <summary>Valida antes de asignar: un rechazo deja el equipo como estaba.</summary>
    public void Update(string? name, DateTimeOffset now)
    {
        var normalized = NormalizeName(name);

        Name = normalized;
        UpdatedAt = now;
        Version++;
    }

    /// <summary>Recortar es parte del invariante: el índice único compara nombres ya recortados. Los espacios de adentro se conservan.</summary>
    public static string NormalizeName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > NameMaxLength)
        {
            throw new MessagingDomainException(
                MessagingErrorCodes.TeamNameInvalid,
                $"El nombre del equipo debe tener entre 1 y {NameMaxLength} caracteres.");
        }

        return trimmed;
    }
}
