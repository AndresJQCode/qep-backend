using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// La guarda de las rutas de <c>/quotations/{id}</c> ante una cotización de proyecto (spec 2026-12-15 §2, CA-2, y spec
/// 2026-12-24, 756): con plan, sus precios y su estructura son otros y sólo los ve quien gestiona proyectos; sin plan es del
/// modelo retirado. Responde <c>422 quotation.project.plan_required</c>. Va en cada handler por id <b>después</b> de <see cref="ProjectModuleGuard"/>:
/// con el módulo apagado sigue saliendo <c>403 tenancy.module_not_enabled</c>, y con él prendido, este 422. Un handler nuevo de
/// <c>/quotations/{id}</c> la llama; si no, filtra precios de una cotización con plan (<c>.claude/rules/quotations-pos-catalog.md</c>).
/// </summary>
internal static class ProjectQuotationGuard
{
    public static void EnsureNotProject(Quotation quotation) => quotation.EnsureNotProject();

    /// <summary>Para el historial, que sólo lee el encabezado (<see cref="IQuotationRepository.FindHeaderAsync"/>) y no carga la
    /// cotización.</summary>
    public static void EnsureNotProject(QuotationHeader header)
    {
        if (header.Kind == QuotationKind.Project)
        {
            throw new QuotationsDomainException(ProjectErrors.PlanRequired, ProjectErrors.PlanRequiredMessage);
        }
    }
}
