using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record GetProjectBillingQuery(Guid TenantId, Guid Id) : IQuery<ProjectBillingDto>;

/// <summary>Lo que se puede hacer desde la raíz del plan de cobro, con lo que nadie ha tocado todavía (<c>ChargeId</c> en <c>null</c>). Viaja
/// por nombre: el frontend tiene el diccionario. Las acciones de un cobro están en <see cref="ProjectChargeAction"/>.</summary>
public enum ProjectBillingAction
{
    ChargeMilestone,
    VoidMilestone,
    ChargeSupport,
}

/// <summary>
/// El plan de cobro de un proyecto (spec 2026-12-22, tarjetas 631 y 633). Pide <c>projects.billing.manage</c>, no <c>projects.manage</c>: es
/// dinero. El plan sale de <see cref="ProjectBillingPlanReader"/> (en blanco o congelado, nunca recalculado) y los cobros de
/// <see cref="ProjectChargeComposer"/>. <c>ChargeId</c> de un hito o del soporte es su cobro más reciente, también si está anulado (D-1):
/// <c>null</c> sólo para lo que nadie ha tocado, y eso es lo único que cuenta como «por cobrar».
/// </summary>
public sealed class GetProjectBillingHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectBillingPlanReader planReader,
    ProjectChargeComposer chargeComposer,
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
        var plan = await planReader.ReadAsync(query.TenantId, project, cancellationToken);
        var charges = await chargeComposer.LoadAsync(query.TenantId, project.Id, cancellationToken);
        return Compose(plan.BillingMode, plan.Currency, plan.Milestones, plan.Support, charges, calendar.Today);
    }

    // Nada acá calcula un monto de la cotización: sólo suma lo congelado para los totales y arma el total de cada hito (base + IVA).
    private static ProjectBillingDto Compose(
        ProjectBillingMode mode,
        string currency,
        IReadOnlyList<ProjectsBillingMilestone> milestones,
        ProjectsBillingAmounts? support,
        ProjectChargeSet charges,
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
                charges.LatestOfMilestone(milestone.Id)?.Id))
            .ToList();
        var supportDto = support is null
            ? null
            : new ProjectBillingSupportDto(
                support.Base, support.TaxableBase, support.ExemptBase, support.TaxAmount, support.Base + support.TaxAmount,
                charges.LatestOfSupport()?.Id);

        // Antes de IVA. «Por cobrar» es lo que nadie ha tocado: un hito o el soporte anulados no vuelven a esa suma al anularse (D-3).
        var agreed = milestoneDtos.Sum(milestone => milestone.Base) + (supportDto?.Base ?? 0m);
        var pending = milestoneDtos.Where(milestone => milestone.ChargeId is null).Sum(milestone => milestone.Base)
            + (supportDto is { ChargeId: null } ? supportDto.Base : 0m);
        var charged = charges.Charges
            .Where(charge => charge.Status is ProjectChargeStatus.Confirmed or ProjectChargeStatus.Invoiced or ProjectChargeStatus.Paid)
            .Sum(charge => charge.Base);
        var paid = charges.Charges.Where(charge => charge.Status == ProjectChargeStatus.Paid).Sum(charge => charge.Base);

        var actions = new List<string>();
        if (milestoneDtos.Any(milestone => milestone.ChargeId is null))
        {
            actions.Add(nameof(ProjectBillingAction.ChargeMilestone));
            actions.Add(nameof(ProjectBillingAction.VoidMilestone));
        }

        if (supportDto is { ChargeId: null })
        {
            actions.Add(nameof(ProjectBillingAction.ChargeSupport));
        }

        return new ProjectBillingDto(
            mode.ToString(),
            currency,
            null,
            mode == ProjectBillingMode.Executed ? BillingCut.NextOn(today) : null,
            milestoneDtos,
            supportDto,
            charges.Dtos,
            new ProjectBillingTotalsDto(mode == ProjectBillingMode.Executed ? null : agreed, charged, paid, pending),
            actions,
            0);
    }
}
