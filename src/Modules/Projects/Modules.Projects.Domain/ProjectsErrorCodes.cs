namespace Modules.Projects.Domain;

/// <summary>Los códigos 422 del módulo, literales del contrato de la tarjeta 487. <c>ApiExceptionHandler</c> los responde tal cual.</summary>
public static class ProjectsErrorCodes
{
    public const string RoleNameTaken = "projects.role.name_taken";

    public const string ServiceTypeNameTaken = "projects.service_type.name_taken";

    public const string ServiceTypeVariantInvalid = "projects.service_type.variant_invalid";

    public const string QuotationNotApproved = "projects.project.quotation_not_approved";

    public const string ResponsibleNotEligible = "projects.project.responsible_not_eligible";

    /// <summary>Lo usan Application (la comprobación previa) e Infrastructure (el índice único de la carrera).</summary>
    public const string QuotationHasProject = "projects.project.quotation_has_project";

    public const string ValidationFailed = "validation.failed";
}
