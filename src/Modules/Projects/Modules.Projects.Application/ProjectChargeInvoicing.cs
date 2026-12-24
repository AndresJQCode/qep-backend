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
    public async Task<ProjectChargeInvoicingFacts> GetAsync(ProjectChargeKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        var tenantId = key.TenantId;
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, tenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(tenantId, key.ProjectId, cancellationToken) ?? throw ProjectsNotFound.Project(key.ProjectId);
        var charge = await charges.FindUntrackedAsync(tenantId, project.Id, key.ChargeId, cancellationToken)
            ?? throw ProjectsNotFound.Charge(key.ChargeId);
        var plan = await planReader.ReadAsync(tenantId, project, cancellationToken);
        var settings = await settingsRepository.FindAsync(tenantId, project.Id, cancellationToken);
        var confirmed = charge.Status == ProjectChargeStatus.Confirmed;
        var (gate, orders) = await gates.ReadWithOrdersAsync(tenantId, project.Id, confirmed ? [charge.Id] : [], cancellationToken);

        var amounts = new ProjectChargeAmounts(charge.Base, charge.TaxableBase, charge.ExemptBase, charge.TaxAmount);
        var blockers = new List<string>(charge.InvoiceBlockers(gate));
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
        var (values, others) = QuotedFor(charge, plan, quoted, amounts);
        // Con el desglose congelado (tarjeta 731) cada tasa sale de los tipos de su tasa: los de la fase y, si no la tiene, los del alcance, que
        // son los que trae Others.
        if (charge.TaxedBases is { } taxedBases)
        {
            return ProjectInvoiceLines.OfTaxedBases(ServicesOf([.. values, .. others]), taxedBases, amounts);
        }

        var lines = LinesOf(values, amounts);
        // Lo que pasó del valor de su fase salió de la mezcla de lo demás: si el IVA del cobro no sale de las tasas de la fase, entran las otras.
        return others.Count == 0 || lines.Sum(line => line.TaxAmount) == amounts.TaxAmount
            ? lines
            : LinesOf([.. values, .. others], amounts);
    }

    private static IReadOnlyList<ProjectInvoiceLine> LinesOf(
        IEnumerable<ProjectsQuotedServiceValue> values, ProjectChargeAmounts amounts) =>
        ProjectInvoiceLines.OfAmounts(ServicesOf(values), amounts);

    private static List<ProjectInvoiceService> ServicesOf(IEnumerable<ProjectsQuotedServiceValue> values) =>
        [.. values.Select(value => new ProjectInvoiceService(
            value.ServiceTypeId, value.Name, value.VariantId, value.IsService, value.TaxPercentage, value.Value))];

    // Soporte: su tipo. La entrega de una fase acordada por monto (también la agregada después): los de la fase, y aparte (Others) los del
    // alcance con las tasas gravadas que a la fase le faltan. Cualquier otro hito, también el de entrega por porcentaje: todo el alcance no
    // opcional, sin el soporte. Es la regla con que Cotizaciones reparte (ProjectMilestoneAllocation).
    private static (List<ProjectsQuotedServiceValue> Values, List<ProjectsQuotedServiceValue> Others) QuotedFor(
        ProjectCharge charge, ProjectsBillingPlan plan, IReadOnlyList<ProjectsQuotedServiceValue> quoted, ProjectChargeAmounts amounts)
    {
        if (charge.Kind == ProjectChargeKind.Support)
        {
            return (quoted.Where(value => value.IsSupport).ToList(), []);
        }

        var scope = quoted.Where(value => !value.InOptionalPhase && !value.IsSupport).ToList();
        // El primero, como al marcar: un hito del líder puede traer el id de una fase opcional aceptada, que también nombra el suyo.
        var milestone = plan.Milestones.FirstOrDefault(candidate => candidate.Id == charge.MilestoneId)
            ?? throw new InvalidOperationException($"The milestone of the charge '{charge.Id}' is not in the billing plan.");
        if (milestone is not { Trigger: ProjectMilestoneTrigger.PhaseDelivery, PhaseId: { } phaseId, AgreedByAmount: true })
        {
            return (scope, []);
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

        var rates = phase.Select(value => value.TaxPercentage).ToHashSet();
        return (phase, [.. scope.Where(value => value.TaxPercentage > 0 && !rates.Contains(value.TaxPercentage))]);
    }

    private async Task<IReadOnlyList<ProjectInvoiceLine>> HourLinesAsync(
        Guid tenantId, ProjectCharge charge, ProjectChargeAmounts amounts, CancellationToken cancellationToken)
    {
        var frozen = (await charges.ListLinesAsync(tenantId, charge.Id, cancellationToken)).Select(line => line.ToDraftLine()).ToList();
        // Cuánto se descontó a la base gravada y a la exenta sale de lo congelado (tarjeta 724); dentro de cada lado, las líneas lo reparten por
        // tipo de servicio.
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
