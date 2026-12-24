using System.Globalization;
using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>
/// Junta lo que un facturador necesita de un cobro (spec 2026-12-23, tarjeta 676): autoriza, lee y arma las líneas. Un cobro por horas sale de
/// sus líneas congeladas, menos lo que descontó del anticipo; uno de hito o de soporte reparte sus bases entre lo cotizado. Sólo lee: ningún
/// candado ni escritura.
/// </summary>
public sealed class ProjectChargeInvoicing(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IProjectChargeRepository charges,
    ProjectInvoiceGateReader gates,
    ProjectBillingPlanReader planReader,
    IProjectBillingSettingsRepository settingsRepository,
    IServiceTypeRepository serviceTypes,
    IProjectsCatalogLookup catalog,
    IProjectsMemberDirectory members,
    ITenantClock clock) : IProjectChargeInvoicing
{
    public async Task<ProjectChargeInvoicingFacts> GetAsync(
        Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, tenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(tenantId, projectId, cancellationToken) ?? throw ProjectsNotFound.Project(projectId);
        var charge = await charges.FindAsync(tenantId, project.Id, chargeId, cancellationToken) ?? throw ProjectsNotFound.Charge(chargeId);
        var plan = await planReader.ReadAsync(tenantId, project, cancellationToken);
        var settings = await settingsRepository.FindAsync(tenantId, project.Id, cancellationToken);
        var (gate, orders) = await gates.ReadWithOrdersAsync(tenantId, project.Id, cancellationToken);

        var amounts = new ProjectChargeAmounts(charge.Base, charge.TaxableBase, charge.ExemptBase, charge.TaxAmount);
        var blockers = new List<string>(charge.InvoiceBlockers(gate));
        var confirmed = charge.Status == ProjectChargeStatus.Confirmed;
        // El anticipo lo cubrió todo: no hay qué facturar. Escribir su factura a mano sigue permitido, así que no es un bloqueo del agregado.
        if (confirmed && charge.Total == 0m)
        {
            blockers.Add(ProjectsErrorCodes.ChargeNothingToBill);
        }

        var canBePrepared = confirmed && charge.Total != 0m;
        var lines = canBePrepared
            ? await LinesAsync(tenantId, project, charge, plan, amounts, cancellationToken)
            : [];
        var names = await members.FindNamesAsync(tenantId, [project.ResponsibleMemberId], cancellationToken);
        var order = charge.PurchaseOrderId is { } orderId && gate.PurchaseOrdersInForce.Contains(orderId)
            ? orders.Single(candidate => candidate.Id == orderId).Number
            : null;

        return new ProjectChargeInvoicingFacts(
            project.Id,
            charge.Id,
            charge.Version,
            project.CustomerId,
            project.QuotationId,
            charge.BillingCompanyId ?? ProjectBillingIssuerFacts.CompanyIdOf(project.QuotationId, plan, settings),
            charge.Currency,
            (await clock.GetAsync(tenantId, cancellationToken)).Today,
            amounts,
            lines,
            blockers,
            canBePrepared,
            confirmed,
            AccountOf(project, charge, plan, settings),
            project.ResponsibleMemberId,
            names.GetValueOrDefault(project.ResponsibleMemberId),
            charge.Concept,
            ObservationsOf(project, charge, order));
    }

    // La de la prefactura vigente, que es la que el cliente vio; sin ella, la de hoy, con la misma regla de la empresa congelada.
    private static ProjectBillingAccount? AccountOf(
        Project project, ProjectCharge charge, ProjectsBillingPlan plan, ProjectBillingSettings? settings) =>
        charge.PreInvoices.SingleOrDefault(preInvoice => preInvoice.IsLive)?.BillingAccount
        ?? charge.AccountOf(ProjectBillingIssuerFacts.PayeeOf(project.QuotationId is not null, plan.Issuer, settings));

    // La orden de compra va antes que los textos largos para que el tope de las observaciones no la corte.
    private static string ObservationsOf(Project project, ProjectCharge charge, string? orderNumber)
    {
        var order = orderNumber is null ? string.Empty : $" Orden de compra {orderNumber}.";
        return string.Create(
            CultureInfo.InvariantCulture, $"Cobro {charge.Number}.{order} {charge.Concept}. Proyecto {project.Name}.");
    }

    private async Task<IReadOnlyList<ProjectInvoiceLine>> LinesAsync(
        Guid tenantId,
        Project project,
        ProjectCharge charge,
        ProjectsBillingPlan plan,
        ProjectChargeAmounts amounts,
        CancellationToken cancellationToken)
    {
        if (charge.IsByHours)
        {
            return await HourLinesAsync(tenantId, charge, amounts, cancellationToken);
        }

        var quoted = await planReader.ListServiceValuesAsync(tenantId, project, cancellationToken);
        return ProjectInvoiceLines.OfAmounts(
            [.. QuotedFor(charge, plan, quoted, amounts).Select(value => new ProjectInvoiceService(
                value.ServiceTypeId, value.Name, value.VariantId, value.IsService, value.TaxPercentage, value.Value))],
            amounts);
    }

    // Soporte: su tipo. La entrega de una fase (también la agregada después): los de la fase. Cualquier otro hito: todo el alcance no
    // opcional, sin el soporte.
    private static IEnumerable<ProjectsQuotedServiceValue> QuotedFor(
        ProjectCharge charge, ProjectsBillingPlan plan, IReadOnlyList<ProjectsQuotedServiceValue> quoted, ProjectChargeAmounts amounts)
    {
        if (charge.Kind == ProjectChargeKind.Support)
        {
            return quoted.Where(value => value.IsSupport);
        }

        var scope = quoted.Where(value => !value.InOptionalPhase && !value.IsSupport).ToList();
        var milestone = plan.Milestones.SingleOrDefault(candidate => candidate.Id == charge.MilestoneId)
            ?? throw new InvalidOperationException($"The milestone of the charge '{charge.Id}' is not in the billing plan.");
        if (milestone is not { Trigger: ProjectMilestoneTrigger.PhaseDelivery, PhaseId: { } phaseId })
        {
            return scope;
        }

        var phase = quoted.Where(value => value.PhaseId == phaseId && !value.IsSupport).ToList();
        // El hito tomó de la mezcla general lo que su fase no tiene: ese lado usa el de todo el alcance.
        if (amounts.TaxableBase > 0m && !phase.Any(value => value.TaxPercentage > 0))
        {
            phase.AddRange(scope.Where(value => value.TaxPercentage > 0));
        }

        if (amounts.ExemptBase > 0m && !phase.Any(value => value.TaxPercentage == 0))
        {
            phase.AddRange(scope.Where(value => value.TaxPercentage == 0));
        }

        return phase;
    }

    private async Task<IReadOnlyList<ProjectInvoiceLine>> HourLinesAsync(
        Guid tenantId, ProjectCharge charge, ProjectChargeAmounts amounts, CancellationToken cancellationToken)
    {
        var frozen = (await charges.ListLinesAsync(tenantId, charge.Id, cancellationToken)).Select(line => line.ToDraftLine()).ToList();
        // Lo descontado a cada base sale de lo congelado (tarjeta 724): no se vuelve a repartir.
        var advance = new ProjectChargeDraft(frozen, [], [], [], amounts, charge.AdvanceApplied).AdvanceSplit;

        // El producto es el que el tipo tiene hoy, también archivado; la tasa, la que se congeló.
        var types = (await serviceTypes.ListAsync(tenantId, cancellationToken)).ToDictionary(type => type.Id);
        var variants = await catalog.FindVariantsAsync(
            tenantId,
            [.. frozen.Select(line => types[line.ServiceType.Id].Variant.VariantId).Distinct()],
            cancellationToken);
        var services = frozen.Select(line =>
        {
            var variantId = types[line.ServiceType.Id].Variant.VariantId;
            // Una variante que ya no está en el catálogo se cuenta como servicio: el proveedor dirá que no está vinculada.
            var isService = !variants.TryGetValue(variantId, out var variant) || variant.IsService;
            return new ProjectInvoiceService(
                line.ServiceType.Id, line.ServiceType.Name, variantId, isService, line.TaxPercentage, line.Value);
        });

        return ProjectInvoiceLines.OfHours([.. services], advance, amounts);
    }
}
