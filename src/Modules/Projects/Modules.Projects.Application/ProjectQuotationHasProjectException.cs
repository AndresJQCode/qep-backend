using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>409 <c>projects.project.quotation_has_project</c> con el proyecto que ya existe en <c>extensions.projectId</c>, para que la
/// pantalla ofrezca «Abrir el proyecto» sin otra consulta (tarjeta 575, D-2). Sigue siendo un <see cref="ResourceConflictException"/>: el
/// mapeo central a 409 la reconoce por el tipo base y copia las extensiones sin pisar <c>code</c> ni <c>traceId</c>.</summary>
public sealed class ProjectQuotationHasProjectException(Guid projectId, Exception? innerException = null)
    : ResourceConflictException(ProjectsErrorCodes.QuotationHasProject, "That quotation already has a project.", innerException),
      IHasProblemExtensions
{
    public Guid ProjectId { get; } = projectId;

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["projectId"] = projectId };
}
