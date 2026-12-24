using BuildingBlocks.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Los 404 dentro del tenant: la búsqueda va acotada al tenant de la ruta, y uno de otro tenant ya fue 403 por
/// <see cref="ProjectsAuthorization"/> antes de llegar acá.
/// </summary>
internal static class ProjectsNotFound
{
    public static ResourceNotFoundException Role(Guid id) =>
        new(ProjectsErrorCodes.RoleNotFound, $"The role '{id}' does not exist.");

    public static ResourceNotFoundException ServiceType(Guid id) =>
        new("projects.service_type.not_found", $"The service type '{id}' does not exist.");

    public static ResourceNotFoundException Project(Guid id) =>
        new("projects.project.not_found", $"The project '{id}' does not exist.");

    public static ResourceNotFoundException Story(Guid id) =>
        new("projects.story.not_found", $"The story '{id}' does not exist in the project.");

    public static ResourceNotFoundException Epic(Guid id) =>
        new("projects.epic.not_found", $"The epic '{id}' does not exist in the project.");

    public static ResourceNotFoundException TimeEntry(Guid id) =>
        new("projects.time_entry.not_found", $"The time entry '{id}' does not exist in the story.");

    /// <summary>Un hito (o el soporte) que no está en el plan de cobro del proyecto: también el de un proyecto en blanco, que no tiene plan.</summary>
    public static ResourceNotFoundException Milestone(Guid id) =>
        new("projects.milestone.not_found", $"The milestone '{id}' is not in the billing plan of the project.");

    public static ResourceNotFoundException Support() =>
        new("projects.milestone.not_found", "The project has no support with a price in its billing plan.");

    public static ResourceNotFoundException Charge(Guid id) =>
        new("projects.charge.not_found", $"The charge '{id}' does not exist in the project.");

    public static ResourceNotFoundException PurchaseOrder(Guid id) =>
        new(ProjectsErrorCodes.PurchaseOrderNotFound, $"The purchase order '{id}' does not exist in the project.");

    public static ResourceNotFoundException PreInvoice(Guid chargeId) =>
        new(ProjectsErrorCodes.PreInvoiceNotFound, $"The charge '{chargeId}' has no pre-invoice.");

    public static ResourceNotFoundException Quotation(Guid id) =>
        new("projects.quotation.not_found", $"The quotation '{id}' does not exist.");

    public static ResourceNotFoundException NoQuotedScope(Guid id) =>
        new("projects.project.no_quoted_scope", $"The project '{id}' has no quoted scope because it was not created from a quotation.");

    public static ResourceNotFoundException ScopeTemplate(Guid id) =>
        new("projects.scope_template.not_found", $"The scope template '{id}' does not exist.");
}
