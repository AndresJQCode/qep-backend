using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record GetProjectBillingQuery(Guid TenantId, Guid Id) : IQuery<ProjectBillingDto>;

/// <summary>
/// El plan de cobro de un proyecto (spec 2026-12-22, tarjeta 631). Pide <c>projects.billing.manage</c>, no <c>projects.manage</c>: es
/// dinero. Un proyecto en blanco se cobra por lo ejecutado y no tiene hitos. Uno nacido de una cotización lee sus hitos y su soporte
/// congelados por <see cref="IProjectsBillingPlanSource"/>; no los recalcula.
/// </summary>
public sealed class GetProjectBillingHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IProjectsBillingPlanSource plans,
    ITenantDefaultCurrency defaultCurrency,
    ITenantClock clock)
    : IQueryHandler<GetProjectBillingQuery, ProjectBillingDto>
{
    public async Task<ProjectBillingDto> HandleAsync(GetProjectBillingQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.Id, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.Id);

        var calendar = await clock.GetAsync(query.TenantId, cancellationToken);
        if (project.QuotationId is null)
        {
            // Sin cotización no hay plan acordado: se cobra lo ejecutado, en la moneda de la empresa.
            return Compose(
                ProjectBillingMode.Executed,
                await defaultCurrency.GetAsync(query.TenantId, cancellationToken),
                [],
                null,
                calendar.Today);
        }

        // Un proyecto sólo nace de una cotización aprobada, y ésta no se puede anular (EnsureEditable) ni eliminar (CanBeDeleted): que el
        // plan falte es un dato roto, y no se disfraza de proyecto en blanco.
        var plan = await plans.FindAsync(query.TenantId, project.QuotationId.Value, cancellationToken)
            ?? throw new InvalidOperationException(
                $"The quotation '{project.QuotationId}' of project '{project.Id}' has no frozen billing plan.");
        return Compose(plan.BillingMode, plan.Currency, plan.Milestones, plan.Support, calendar.Today);
    }

    // Nada acá calcula un monto de la cotización: sólo suma lo congelado para los totales y arma el total de cada hito (base + IVA).
    private static ProjectBillingDto Compose(
        ProjectBillingMode mode,
        string currency,
        IReadOnlyList<ProjectsBillingMilestone> milestones,
        ProjectsBillingAmounts? support,
        DateOnly today)
    {
        var milestoneDtos = milestones
            .Select(milestone => new ProjectBillingMilestoneDto(
                milestone.Id,
                milestone.Name,
                milestone.Trigger,
                milestone.PhaseId,
                milestone.Date,
                milestone.Percent,
                milestone.Amounts.Base,
                milestone.Amounts.TaxableBase,
                milestone.Amounts.ExemptBase,
                milestone.Amounts.TaxAmount,
                milestone.Amounts.Base + milestone.Amounts.TaxAmount,
                null))
            .ToList();
        var supportDto = support is null
            ? null
            : new ProjectBillingSupportDto(
                support.Base, support.TaxableBase, support.ExemptBase, support.TaxAmount, support.Base + support.TaxAmount, null);

        // Antes de IVA. Ningún cobro existe todavía, así que todo lo acordado está pendiente.
        var agreed = milestoneDtos.Sum(milestone => milestone.Base) + (supportDto?.Base ?? 0m);
        var pending = milestoneDtos.Where(milestone => milestone.ChargeId is null).Sum(milestone => milestone.Base)
            + (supportDto is { ChargeId: null } ? supportDto.Base : 0m);
        return new ProjectBillingDto(
            mode.ToString(),
            currency,
            null,
            mode == ProjectBillingMode.Executed ? BillingCut.NextOn(today) : null,
            milestoneDtos,
            supportDto,
            [],
            new ProjectBillingTotalsDto(mode == ProjectBillingMode.Executed ? null : agreed, 0m, 0m, pending),
            [],
            0);
    }
}
