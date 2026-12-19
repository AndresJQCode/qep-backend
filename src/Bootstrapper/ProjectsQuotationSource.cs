using Modules.Projects.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Bootstrapper;

/// <summary>
/// Quotations → Projects (spec 2026-12-19): lo que Proyectos lee de una cotización de proyecto para crear el proyecto y listar las
/// aprobadas que esperan el suyo. Projects no referencia Quotations: este adaptador del composition root le pide la cotización al
/// repositorio de cotizaciones y el nombre del cliente al buscador de clientes. <b>No decide nada</b> —qué fases son épica lo aplica
/// Proyectos— y <b>no copia ningún precio</b>: ni <c>ProjectPlanPhase.Price</c> ni <c>ProjectPlanItem.Value</c> ni los hitos de la
/// aprobación tienen campo en lo que devuelve. Mismo criterio que <see cref="ProjectRoleQuotationCounts"/>.
/// </summary>
internal sealed class ProjectsQuotationSource(IQuotationRepository quotations, IQuotationCustomerLookup customers)
    : IProjectsQuotationSource
{
    public async Task<ProjectsQuotationFacts?> FindAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        var quotation = await quotations.FindUntrackedAsync(tenantId, new QuotationId(quotationId), cancellationToken);
        if (quotation is null)
        {
            return null;
        }

        var names = await customers.FindNamesAsync(tenantId, [quotation.ClientId], cancellationToken);
        var plan = quotation.ProjectPlan;
        return new ProjectsQuotationFacts(
            quotation.Id.Value,
            quotation.QuotationNumber,
            quotation.ClientId,
            names.GetValueOrDefault(quotation.ClientId),
            quotation.AdvisorId.Value,
            quotation.HasProjectPlan,
            quotation.Status == QuotationStatus.Approved,
            plan?.Name,
            plan is null ? null : ScopeOf(plan.Scope),
            quotation.ProjectApproval?.AcceptedOptionalPhaseIds ?? []);
    }

    public async Task<IReadOnlyList<ProjectsApprovedQuotation>> ListApprovedAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var approved = await quotations.ListApprovedProjectPlansAsync(tenantId, cancellationToken);
        var names = await customers.FindNamesAsync(
            tenantId, approved.Select(quotation => quotation.ClientId).Distinct().ToList(), cancellationToken);
        return approved
            .Select(quotation => new ProjectsApprovedQuotation(
                quotation.Id.Value,
                quotation.QuotationNumber,
                quotation.ProjectPlan?.Name ?? quotation.QuotationNumber,
                names.GetValueOrDefault(quotation.ClientId)))
            .ToList();
    }

    private static ProjectsQuotationScope ScopeOf(ProjectPlanScope scope) => new(
        scope.Phases.Select(phase => new ProjectsQuotationPhase(
            phase.Id, phase.Name, phase.Optional, phase.Items.Select(ItemOf).ToList())).ToList(),
        scope.Items.Select(ItemOf).ToList(),
        scope.Assumptions,
        scope.Exclusions);

    private static ProjectsQuotationItem ItemOf(ProjectPlanItem item) => new(
        item.Id,
        item.Text,
        item.Detail,
        item.ServiceTypeId,
        item.Estimates.Select(estimate => new ProjectsQuotationEstimate(estimate.RoleId, estimate.Hours)).ToList());
}
