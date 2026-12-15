using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Arma la cotización de proyecto con plan como la pantalla la dibuja (spec 2026-12-15 §2): cabecera con los nombres ya resueltos,
/// avance, huecos, acciones y, sólo para quien gestiona, el <c>pricing</c>. Una llamada a cada puerto por documento, para que
/// la pantalla no pida cliente, miembros y roles por separado. Público porque el composition root lo registra.
/// </summary>
public sealed class ProjectQuotationComposer(
    IQuotationCustomerLookup customers,
    IQuotationAdvisorLookup advisors,
    IProjectRoleDirectory roles,
    ITenantModules tenantModules,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext)
{
    public async Task<ProjectQuotationDto> ComposeAsync(
        Guid tenantId, Quotation quotation, CancellationToken cancellationToken)
    {
        var plan = quotation.ProjectPlan
            ?? throw new InvalidOperationException("Only a quotation with a project plan can be composed.");
        var clientNames = await customers.FindNamesAsync(tenantId, [quotation.ClientId], cancellationToken);
        var people = await advisors.FindAsync(
            tenantId, [.. new[] { quotation.AdvisorId.Value, plan.EstimatorMemberId }.Distinct()], cancellationToken);
        var catalog = await roles.ListAsync(tenantId, cancellationToken);
        var tasksAvailable = await TasksAvailableAsync(tenantId, cancellationToken);
        var canManage = ProjectQuotationAccess.CanSeePricing(executionContext);
        var isEstimator = await membershipDirectory.FindActiveMembershipIdAsync(
            executionContext.SubjectId, tenantId, cancellationToken) == plan.EstimatorMemberId;

        return new ProjectQuotationDto(
            quotation.Id.Value,
            quotation.QuotationNumber,
            plan.Name,
            quotation.ClientId,
            clientNames.GetValueOrDefault(quotation.ClientId),
            plan.ClientRequest,
            quotation.AdvisorId.Value,
            people.GetValueOrDefault(quotation.AdvisorId.Value)?.Label,
            plan.EstimatorMemberId,
            people.GetValueOrDefault(plan.EstimatorMemberId)?.Label,
            plan.PromisedOn,
            plan.Stage.ToString(),
            quotation.Status.ToString(),
            ToDto(plan.Scope),
            canManage ? PricingOf(plan.Scope, catalog) : null,
            ProgressOf(plan.Scope, catalog),
            [.. plan.Scope.Gaps().Select(gap => new ProjectPlanGapDto(gap.Code.ToString(), gap.PhaseId, gap.Count))],
            ProjectQuotationActions.For(quotation, canManage, isEstimator),
            tasksAvailable,
            quotation.CreatedAt,
            quotation.UpdatedAt,
            quotation.Version);
    }

    /// <summary>Las filas de una página, con una llamada a cada puerto para toda la página (no una por fila).</summary>
    public async Task<IReadOnlyList<ProjectQuotationListItemDto>> ComposeRowsAsync(
        Guid tenantId, IReadOnlyList<Quotation> quotations, CancellationToken cancellationToken)
    {
        if (quotations.Count == 0)
        {
            return [];
        }

        var clientNames = await customers.FindNamesAsync(
            tenantId, [.. quotations.Select(quotation => quotation.ClientId).Distinct()], cancellationToken);
        var leads = await advisors.FindAsync(
            tenantId, [.. quotations.Select(quotation => quotation.AdvisorId.Value).Distinct()], cancellationToken);
        var catalog = await roles.ListAsync(tenantId, cancellationToken);
        var canManage = ProjectQuotationAccess.CanSeePricing(executionContext);

        return
        [
            .. quotations.Select(quotation =>
            {
                var plan = quotation.ProjectPlan!;
                return new ProjectQuotationListItemDto(
                    quotation.Id.Value,
                    quotation.QuotationNumber,
                    plan.Name,
                    quotation.ClientId,
                    clientNames.GetValueOrDefault(quotation.ClientId),
                    quotation.AdvisorId.Value,
                    leads.GetValueOrDefault(quotation.AdvisorId.Value)?.Label,
                    plan.Stage.ToString(),
                    quotation.Status.ToString(),
                    plan.PromisedOn,
                    quotation.CreatedAt,
                    ProgressOf(plan.Scope, catalog),
                    canManage ? new ProjectQuotationListPricingDto(PricingOf(plan.Scope, catalog).SuggestedTotal) : null,
                    quotation.Version);
            })
        ];
    }

    // Las tareas viven en Soporte (decisión 4 de la necesidad): sin ese módulo prendido, la pantalla no las ofrece. Con el tenant
    // simulado por el stub (sin conjunto de módulos) se ofrece, como ProjectModuleGuard.IsEnabledAsync.
    private async Task<bool> TasksAvailableAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var set = await tenantModules.FindAsync(tenantId, cancellationToken);
        return set is null || set.IsEnabled(TenantModuleKeys.Support);
    }

    private static ProjectPlanScopeDto ToDto(ProjectPlanScope scope) =>
        new(
            [.. scope.Phases.Select(phase => new ProjectPlanPhaseDto(
                phase.Id, phase.Name, phase.Optional, [.. phase.Items.Select(ToDto)]))],
            [.. scope.Items.Select(ToDto)],
            scope.Assumptions,
            scope.Exclusions);

    private static ProjectPlanItemDto ToDto(ProjectPlanItem item) =>
        new(
            item.Id,
            item.Text,
            item.Detail,
            [.. item.Estimates.Select(estimate => new ProjectPlanEstimateDto(estimate.RoleId, estimate.Hours))]);

    private static ProjectPlanProgressDto ProgressOf(ProjectPlanScope scope, IReadOnlyList<ProjectRoleFacts> catalog)
    {
        var progress = scope.Progress();
        return new ProjectPlanProgressDto(
            progress.Phases,
            progress.Items,
            progress.Hours,
            [.. InRoleOrder(progress.HoursByRole, catalog)
                .Select(role => new ProjectPlanRoleHoursDto(role.RoleId, NameOf(role.RoleId, catalog), role.Hours))],
            progress.ItemsWithoutEstimate);
    }

    // Sólo quien gestiona: la tarifa, el sugerido por rol, por fase y en total, y por id lo que le pone el líder.
    private static ProjectPlanPricingDto PricingOf(ProjectPlanScope scope, IReadOnlyList<ProjectRoleFacts> catalog)
    {
        var rates = InRoleOrder(scope.Progress().HoursByRole, catalog)
            .Select(role => new ProjectRoleRateDto(
                role.RoleId,
                NameOf(role.RoleId, catalog),
                RateOf(role.RoleId, catalog),
                role.Hours,
                Suggested(role.Hours, RateOf(role.RoleId, catalog))))
            .ToList();
        var phases = scope.Phases
            .Select(phase =>
            {
                var byRole = phase.Items
                    .SelectMany(item => item.Estimates)
                    .GroupBy(estimate => estimate.RoleId)
                    .Select(group => (RoleId: group.Key, Hours: group.Sum(estimate => estimate.Hours)))
                    .ToList();
                return new ProjectPhasePricingDto(
                    phase.Id,
                    phase.Optional,
                    byRole.Sum(role => role.Hours),
                    byRole.Sum(role => Suggested(role.Hours, RateOf(role.RoleId, catalog))),
                    phase.Price);
            })
            .ToList();
        var items = scope.Phases.SelectMany(phase => phase.Items).Concat(scope.Items)
            .Select(item => new ProjectItemPricingDto(item.Id, item.ServiceTypeId, item.Value))
            .ToList();
        return new ProjectPlanPricingDto(rates, rates.Sum(rate => rate.Suggested), phases, items);
    }

    // El sugerido de un rol es horas por tarifa, a dos decimales y con el medio hacia arriba (D-19): el total es la suma de lo
    // que se ve, no de otro cálculo.
    private static decimal Suggested(decimal hours, decimal hourlyRate) =>
        Math.Round(hours * hourlyRate, 2, MidpointRounding.AwayFromZero);

    private static IEnumerable<ProjectPlanRoleHours> InRoleOrder(
        IReadOnlyList<ProjectPlanRoleHours> hoursByRole, IReadOnlyList<ProjectRoleFacts> catalog) =>
        hoursByRole.OrderBy(role => catalog.FirstOrDefault(fact => fact.Id == role.RoleId)?.Position ?? int.MaxValue);

    private static string NameOf(Guid roleId, IReadOnlyList<ProjectRoleFacts> catalog) =>
        catalog.FirstOrDefault(fact => fact.Id == roleId)?.Name ?? string.Empty;

    private static decimal RateOf(Guid roleId, IReadOnlyList<ProjectRoleFacts> catalog) =>
        catalog.FirstOrDefault(fact => fact.Id == roleId)?.HourlyRate ?? 0m;
}
