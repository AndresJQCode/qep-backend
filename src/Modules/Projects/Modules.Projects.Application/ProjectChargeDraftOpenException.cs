using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>409 <c>projects.charge.draft_open</c> con el borrador que ya existe en <c>extensions.chargeId</c>, para que la pantalla lo abra
/// (tarjeta 650). Sigue siendo un <see cref="ResourceConflictException"/>: el mapeo central lo responde 409 y copia las extensiones.</summary>
public sealed class ProjectChargeDraftOpenException(Guid chargeId)
    : ResourceConflictException(ProjectsErrorCodes.ChargeDraftOpen, "That project already has an open draft charge."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["chargeId"] = chargeId };
}
