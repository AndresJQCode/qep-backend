using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// La guarda de las rutas de noviembre ante una cotización con plan (spec 2026-12-15 §2, CA-2): una cotización con plan no se
/// atiende por <c>/quotations/{id}</c>, porque sus precios y su estructura son otros y sólo los ve quien gestiona proyectos.
/// Responde <c>422 quotation.project.plan_required</c>. Va en cada handler por id <b>después</b> de <see cref="ProjectModuleGuard"/>:
/// con el módulo apagado sigue saliendo <c>403 tenancy.module_not_enabled</c>, y con él prendido, este 422. Un handler nuevo de
/// <c>/quotations/{id}</c> la llama; si no, filtra precios de una cotización con plan (<c>.claude/rules/quotations-pos-catalog.md</c>).
/// </summary>
internal static class ProjectPlanGuard
{
    public static void EnsureNone(Quotation quotation) => quotation.EnsureNoProjectPlan();

    /// <summary>Para el historial, que sólo lee el encabezado (<see cref="IQuotationRepository.FindHeaderAsync"/>) y no carga la
    /// cotización.</summary>
    public static void EnsureNone(QuotationHeader header)
    {
        if (header.HasProjectPlan)
        {
            throw new QuotationsDomainException(ProjectErrors.PlanRequired, ProjectErrors.PlanRequiredMessage);
        }
    }
}
