using BuildingBlocks.Domain;

namespace Modules.Projects.Domain;

/// <summary>Épica (<c>ProjectEpic</c>): grupo de historias del tablero; nace de una fase de la cotización o se crea en el proyecto.
/// Sólo el agregado <see cref="Project"/> la crea.</summary>
public sealed class ProjectEpic
{
    /// <summary>El tope de <c>ProjectPlanLimits.PhaseNameMaxLength</c> de Quotations (la épica nace del nombre de una fase): Projects no lo ve.</summary>
    public const int NameMaxLength = 200;

    private ProjectEpic()
    {
        Name = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    public string Name { get; private set; }

    /// <summary>Desde 1, en el orden en que se dibuja.</summary>
    public int Position { get; private set; }

    /// <summary>La fase de la cotización de la que nació; <c>null</c> en una épica creada en el proyecto.</summary>
    public Guid? SourcePhaseId { get; private set; }

    /// <summary>Una épica creada en el proyecto: sin fase de origen. El 422 con campo lo da antes el validador de Application.</summary>
    internal static ProjectEpic Create(Guid tenantId, Guid projectId, int position, string name) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProjectId = projectId,
            Name = NormalizeName(name),
            Position = position,
            SourcePhaseId = null,
        };

    /// <summary>Devuelve si cambió: el mismo nombre (recortado) no cambia nada.</summary>
    internal bool Rename(string name)
    {
        var normalized = NormalizeName(name);
        if (Name == normalized)
        {
            return false;
        }

        Name = normalized;
        return true;
    }

    /// <summary>La red del dominio: el 422 con campo lo da antes el validador de Application.</summary>
    private static string NormalizeName(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > NameMaxLength)
        {
            throw new ArgumentException($"An epic name has 1 to {NameMaxLength} characters.", nameof(name));
        }

        return trimmed;
    }

    internal static ProjectEpic FromPhase(Guid tenantId, Guid projectId, int position, QuotedPhase phase) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProjectId = projectId,
            Name = SnapshotText.Fit(phase.Name, NameMaxLength),
            Position = position,
            SourcePhaseId = phase.Id,
        };
}
