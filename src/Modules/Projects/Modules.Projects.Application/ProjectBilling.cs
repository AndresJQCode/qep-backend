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
    EditBillingSettings,
    ChooseBillingCompany,
    CreateChargeDraft,

    /// <summary>Elegir en los ajustes la cuenta de la empresa que factura, porque la cotización no la trae (tarjeta 658). La pantalla no lo puede
    /// deducir: una vez elegida, <c>billingAccount</c> deja de ser <c>null</c>.</summary>
    ChooseBillingAccount,

    /// <summary>Cobrar lo hecho fuera del alcance (tarjeta 668): un proyecto de precio fijo con historias fuera del alcance y sin borrador
    /// abierto. La pantalla no puede deducir si hay historias así desde el plan de cobro.</summary>
    CreateOutOfScopeCharge,
}

/// <summary>
/// El plan de cobro de un proyecto (spec 2026-12-22, tarjetas 631 y 633). Pide <c>projects.billing.manage</c>, no <c>projects.manage</c>: es
/// dinero. El plan sale de <see cref="ProjectBillingPlanReader"/> (en blanco o congelado, nunca recalculado) y la respuesta la arma
/// <see cref="ProjectBillingComposer"/>, la misma del <c>PUT …/billing/settings</c>.
/// </summary>
public sealed class GetProjectBillingHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IProjectBillingSettingsRepository settings,
    ProjectBillingPlanReader planReader,
    ProjectBillingComposer composer,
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
        var stored = await settings.FindAsync(query.TenantId, project.Id, cancellationToken);
        return await composer.ComposeAsync(query.TenantId, project, plan, stored, calendar.Today, cancellationToken);
    }
}

/// <summary>El único sitio de «qué corte se le muestra a la pantalla» (tarjeta 725): lo usan el plan de cobro y el detalle de un cobro, para
/// que las dos pantallas no den cortes distintos. Es el vigente (<see cref="BillingCutSchedule"/>) a <c>today</c> de la empresa; <c>NextCutOn</c>
/// sólo existe en un proyecto por lo ejecutado.</summary>
internal sealed record ProjectBillingCutFacts(int? CutDay, DateOnly? NextCutOn)
{
    public static ProjectBillingCutFacts Of(ProjectsBillingPlan plan, ProjectBillingSettings? settings, DateOnly today)
    {
        var cut = BillingCutSchedule.Of(plan.CutDay, settings);
        return new ProjectBillingCutFacts(
            cut.CutDay, plan.BillingMode == ProjectBillingMode.Executed ? cut.NextOn(today) : null);
    }
}

/// <summary>
/// Arma el plan de cobro, un solo sitio para el <c>GET</c> y el <c>PUT …/billing/settings</c>. <c>ChargeId</c> de un hito o del soporte es su
/// cobro más reciente, también si está anulado (D-1): <c>null</c> sólo para lo que nadie ha tocado, y eso es lo único que cuenta como «por
/// cobrar». <c>Version</c> es la de los ajustes de cobro (0 sin fila), la misma que lleva <c>GET …/team</c> (tarjeta 645). El corte es el vigente
/// (<see cref="BillingCutSchedule"/>). La empresa que factura es la congelada en la cotización o, en un proyecto en blanco, la de los ajustes.
/// </summary>
public sealed class ProjectBillingComposer(ProjectChargeComposer chargeComposer, IProjectsCompanyLookup companies)
{
    public async Task<ProjectBillingDto> ComposeAsync(
        Guid tenantId,
        Project project,
        ProjectsBillingPlan plan,
        ProjectBillingSettings? settings,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(plan);
        var charges = await chargeComposer.LoadAsync(tenantId, project, cancellationToken);
        var quoted = project.QuotationId is not null;
        var company = (await ProjectBillingIssuerFacts.FindAsync(companies, tenantId, project, plan, settings, cancellationToken)).Company;
        var account = ProjectBillingAccountDto.Of(ProjectBillingIssuerFacts.PayeeOf(quoted, plan.Issuer, settings).Account);
        var advance = ProjectAdvanceDto.Of(
            ProjectChargeDraftReader.AdvanceFundsOf(plan, charges.Charges, exceptChargeId: null), here: null);
        return Compose(
            plan, charges, ProjectBillingCutFacts.Of(plan, settings, today), settings?.Version ?? 0, company, account, quoted, advance,
            settings?.PreInvoiceEnabled ?? false, settings?.PurchaseOrderRequired ?? false, project.OutOfScopeCount > 0);
    }

    // Nada acá calcula un monto de la cotización: sólo suma lo congelado para los totales; el total de cada hito y del soporte (base + IVA) lo arma ProjectBillingAmountsDto.
    private static ProjectBillingDto Compose(
        ProjectsBillingPlan plan,
        ProjectChargeSet charges,
        ProjectBillingCutFacts cut,
        long version,
        ProjectBillingCompanyDto? company,
        ProjectBillingAccountDto? account,
        bool quoted,
        ProjectAdvanceDto? advance,
        bool preInvoiceEnabled,
        bool purchaseOrderRequired,
        bool hasOutOfScopeStories)
    {
        var mode = plan.BillingMode;
        var support = plan.Support;
        var milestoneDtos = plan.Milestones
            .Select(milestone => new ProjectBillingMilestoneDto(milestone, charges.LatestOfMilestone(milestone.Id)?.Id))
            .ToList();
        var supportDto = support is null
            ? null
            : new ProjectBillingSupportDto(support, charges.LatestOfSupport()?.Id);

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

        // En los dos modos de cobro: la opción de prefactura se guarda en los ajustes (tarjeta 658), y los hitos viven en los de precio fijo.
        actions.Add(nameof(ProjectBillingAction.EditBillingSettings));
        if (quoted && plan.Issuer is not null && !ProjectBillingIssuerFacts.BringsAccount(plan.Issuer))
        {
            actions.Add(nameof(ProjectBillingAction.ChooseBillingAccount));
        }

        if (mode == ProjectBillingMode.Fixed && hasOutOfScopeStories && !charges.Charges.Any(charge => charge.IsOpenDraft))
        {
            actions.Add(nameof(ProjectBillingAction.CreateOutOfScopeCharge));
        }

        if (mode == ProjectBillingMode.Executed)
        {
            if (!quoted)
            {
                actions.Add(nameof(ProjectBillingAction.ChooseBillingCompany));
            }

            if (!charges.Charges.Any(charge => charge.IsOpenDraft))
            {
                actions.Add(nameof(ProjectBillingAction.CreateChargeDraft));
            }
        }

        return new ProjectBillingDto(
            mode.ToString(),
            plan.Currency,
            cut.CutDay,
            cut.NextCutOn,
            company,
            account,
            milestoneDtos,
            supportDto,
            charges.Dtos,
            new ProjectBillingTotalsDto(mode == ProjectBillingMode.Executed ? null : agreed, charged, paid, pending),
            actions,
            version,
            advance,
            preInvoiceEnabled,
            purchaseOrderRequired);
    }
}
