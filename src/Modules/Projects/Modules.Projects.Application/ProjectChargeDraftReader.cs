using BuildingBlocks.Domain.Taxes;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Lo que un borrador dice hoy, la empresa que lo factura, los fondos del anticipo con que se calculó (<c>null</c> si no hay
/// anticipo), el plan (su empresa congelada da la cuenta de la prefactura al confirmar, tarjeta 658) y los ajustes con que se leyó: el detalle
/// no los vuelve a leer (tarjeta 725).</summary>
public sealed record ProjectChargeDraftView(
    ProjectChargeDraft Draft, ProjectBillingCompanyDto? Company, ProjectAdvanceFunds? Advance, ProjectsBillingPlan Plan,
    ProjectBillingSettings? Settings);

/// <summary>La empresa que factura un proyecto, con lo que decide su IVA: la congelada en la cotización o, en uno en blanco, la de los ajustes.</summary>
internal sealed record ProjectBillingIssuerFacts(ProjectBillingCompanyDto? Company, string? Country, bool ChargesVat)
{
    /// <summary>El único sitio de «qué empresa factura»: la de la cotización o, en un proyecto en blanco, la de los ajustes.</summary>
    public static Guid? CompanyIdOf(Guid? quotationId, ProjectsBillingPlan plan, ProjectBillingSettings? settings) =>
        quotationId is null ? settings?.BillingCompanyId : plan.Issuer?.CompanyId;

    /// <summary>Si la cotización trae la cuenta: con una, la cuenta no se elige en los ajustes (tarjeta 658).</summary>
    public static bool BringsAccount(ProjectsBillingIssuer? issuer) => issuer is { BankName: not null, AccountNumber: not null };

    /// <summary>El único sitio de «quién factura y a qué cuenta se le transfiere hoy» (tarjeta 658): con cotización, su empresa y su cuenta o, si no
    /// la trae, la de los ajustes; en blanco, las dos de los ajustes.</summary>
    public static ProjectBillingPayee PayeeOf(bool quoted, ProjectsBillingIssuer? issuer, ProjectBillingSettings? settings) =>
        quoted
            ? new ProjectBillingPayee(
                issuer?.CompanyId,
                BringsAccount(issuer)
                    ? new ProjectBillingAccount(issuer!.BankName!, issuer.AccountNumber!, issuer.AccountCurrency)
                    : settings?.BillingAccount)
            : new ProjectBillingPayee(settings?.BillingCompanyId, settings?.BillingAccount);

    public static async Task<ProjectBillingIssuerFacts> FindAsync(
        IProjectsCompanyLookup companies,
        Guid tenantId,
        Project project,
        ProjectsBillingPlan plan,
        ProjectBillingSettings? settings,
        CancellationToken cancellationToken)
    {
        var quoted = project.QuotationId is not null;
        var facts = CompanyIdOf(project.QuotationId, plan, settings) is { } id ? await companies.FindAsync(tenantId, id, cancellationToken) : null;
        // Con cotización manda el «cobra IVA» y el país que la cotización congeló, no los de la empresa hoy.
        var chargesVat = quoted ? plan.Issuer?.ChargesVat ?? false : facts?.ChargesVat ?? false;
        var country = quoted ? plan.Issuer?.Country : facts?.Country;
        var company = facts is null ? null : new ProjectBillingCompanyDto(facts.Id, facts.Name, chargesVat);
        return new ProjectBillingIssuerFacts(company, country, chargesVat);
    }
}

/// <summary>
/// Lee lo que un borrador de cobro necesita y llama a <see cref="ChargeDraftCalculator"/> (spec 2026-12-23, tarjeta 650): el único camino a los
/// montos de un borrador, que no se guardan. Consultas constantes, nunca una por hora: las horas reclamadas, las ya cobradas, las tarifas, la
/// empresa, los tipos de servicio y sus variantes, y los cobros del proyecto para los fondos del anticipo (tarjeta 655). <b>Quien lo use tiene que haber comprobado <c>projects.billing.manage</c></b>.
/// </summary>
public sealed class ProjectChargeDraftReader(
    ITimeEntryRepository timeEntries,
    ProjectMemberRatesLoader ratesLoader,
    IProjectsCompanyLookup companies,
    IServiceTypeRepository serviceTypes,
    IProjectsCatalogLookup catalog,
    IProjectRepository projects,
    IProjectChargeRepository charges)
{
    /// <summary><paramref name="projectCharges"/> son todos los cobros del proyecto, ya leídos por quien llama (tarjeta 655): de ahí salen el pago
    /// del anticipo y lo aplicado, de la misma foto que lo demás que quien llama responde.</summary>
    public async Task<ProjectChargeDraftView> ReadAsync(
        Guid tenantId,
        Project project,
        ProjectCharge charge,
        IReadOnlyList<ProjectCharge> projectCharges,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(charge);
        var entries = await timeEntries.ListByChargeAsync(tenantId, charge.Id, cancellationToken);
        return await ReadAsync(tenantId, project, charge, entries, projectCharges, cancellationToken);
    }

    /// <summary>Con las horas ya leídas (tarjeta 651): confirmar congela lo calculado con las mismas filas cuya <c>Version</c> sube, así que las
    /// lee una sola vez, con seguimiento.</summary>
    public async Task<ProjectChargeDraftView> ReadAsync(
        Guid tenantId,
        Project project,
        ProjectCharge charge,
        IReadOnlyList<TimeEntry> entries,
        IReadOnlyList<ProjectCharge> projectCharges,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(charge);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(projectCharges);
        var billed = await charges.ListBilledByStoryAsync(tenantId, project.Id, cancellationToken);
        // Quien llama cargó el proyecto antes de leer las horas (al crear, antes del candado): una historia nacida en medio no está en él.
        var known = project.Stories.Select(story => story.Id).ToHashSet();
        if (entries.Select(entry => entry.StoryId).Concat(billed.Select(row => row.StoryId)).Any(id => !known.Contains(id)))
        {
            project = await projects.FindAsync(tenantId, project.Id, cancellationToken) ?? throw ProjectsNotFound.Project(project.Id);
        }

        var loaded = await ratesLoader.LoadAsync(tenantId, project, charge.Currency, cancellationToken);
        var issuer = await ProjectBillingIssuerFacts.FindAsync(companies, tenantId, project, loaded.Plan, loaded.Settings, cancellationToken);
        var advance = AdvanceFundsOf(loaded.Plan, projectCharges, charge.Id);
        var stories = project.Stories.ToDictionary(story => story.Id);
        var hours = entries
            .Select(entry =>
            {
                var story = stories[entry.StoryId];
                return new ClaimedHour(
                    entry.Id, story.Id, story.Number, story.Title, story.EpicId, entry.MemberId, entry.Date, entry.Minutes, story.ServiceTypeId);
            })
            .ToList();

        var draft = ChargeDraftCalculator.Compute(
            hours,
            charge.ExcludedEntryIds.ToHashSet(),
            loaded.Rates,
            await ServiceTypesOfAsync(tenantId, hours, cancellationToken),
            issuer.ChargesVat && TaxCountries.ItemizesTaxIn(charge.Currency, issuer.Country),
            charge.PeriodFrom ?? DateOnly.MinValue,
            PhasesOf(project, loaded, billed, stories, compareWithEstimate: charge.Kind != ProjectChargeKind.OutOfScope),
            advance?.Available ?? 0m);
        return new ProjectChargeDraftView(draft, issuer.Company, advance, loaded.Plan, loaded.Settings);
    }

    /// <summary>Los fondos del anticipo según el plan y los cobros del proyecto, sin contar <paramref name="exceptChargeId"/> en lo aplicado. Lo
    /// usan el borrador, el plan de cobro y el detalle de un cobro.</summary>
    internal static ProjectAdvanceFunds? AdvanceFundsOf(
        ProjectsBillingPlan plan, IReadOnlyCollection<ProjectCharge> charges, Guid? exceptChargeId) =>
        ProjectAdvance.FundsOf(
            plan.BillingMode, plan.AdvanceMilestones.Select(milestone => milestone.Id).ToList(), charges, exceptChargeId);

    // Un tipo de servicio archivado sigue valiendo para una historia que ya lo tiene; uno cuya variante ya no está en el catálogo no sale, y sus
    // horas quedan sin valorar.
    private async Task<IReadOnlyDictionary<Guid, ChargeServiceType>> ServiceTypesOfAsync(
        Guid tenantId, IReadOnlyList<ClaimedHour> hours, CancellationToken cancellationToken)
    {
        var used = hours.Where(hour => hour.ServiceTypeId is not null).Select(hour => hour.ServiceTypeId!.Value).ToHashSet();
        if (used.Count == 0)
        {
            return new Dictionary<Guid, ChargeServiceType>();
        }

        var types = (await serviceTypes.ListAsync(tenantId, cancellationToken)).Where(type => used.Contains(type.Id)).ToList();
        var variants = await catalog.FindVariantsAsync(
            tenantId, types.Select(type => type.Variant.VariantId).Distinct().ToList(), cancellationToken);
        return types
            .Where(type => variants.ContainsKey(type.Variant.VariantId))
            .ToDictionary(
                type => type.Id,
                type => new ChargeServiceType(type.Id, type.Name, variants[type.Variant.VariantId].TaxPercentage ?? 0));
    }

    // Una fase por épica, en el orden del tablero, y los ítems sueltos del alcance en la fila sin épica. Lo cobrado es lo congelado en las líneas,
    // llevado a la épica que la historia tiene hoy, igual que las horas del borrador. Lo fuera del alcance no se compara con el estimado (tarjeta
    // 668): el estimado no incluía ese trabajo.
    private static List<ChargePhaseInput> PhasesOf(
        Project project,
        LoadedProjectRates loaded,
        IReadOnlyList<BilledStory> billed,
        Dictionary<Guid, ProjectStory> stories,
        bool compareWithEstimate)
    {
        var billedByEpic = new Dictionary<Guid, decimal>();
        foreach (var row in billed)
        {
            if (stories.TryGetValue(row.StoryId, out var story))
            {
                var epic = story.EpicId ?? Guid.Empty;
                billedByEpic[epic] = billedByEpic.GetValueOrDefault(epic) + row.Value;
            }
        }

        var scope = project.QuotedScope;
        var phases = project.Epics
            .OrderBy(epic => epic.Position)
            .Select(epic => new ChargePhaseInput(
                epic.Id,
                epic.Name,
                compareWithEstimate && epic.SourcePhaseId is { } source && scope?.FindPhase(source) is { } phase
                    ? EstimateOf(phase.Items, loaded.Card)
                    : null,
                billedByEpic.GetValueOrDefault(epic.Id)))
            .ToList();
        phases.Add(new ChargePhaseInput(
            null,
            null,
            compareWithEstimate && scope is { Items.Count: > 0 } ? EstimateOf(scope.Items, loaded.Card) : null,
            billedByEpic.GetValueOrDefault(Guid.Empty)));
        return phases;
    }

    // Σ horas × tarifa; null si algún rol estimado no tiene tarifa: un total a medias engañaría.
    private static decimal? EstimateOf(IReadOnlyList<QuotedItem> items, ProjectRateCard card)
    {
        var total = 0m;
        foreach (var estimate in items.SelectMany(item => item.Estimates))
        {
            if (card.Find(estimate.RoleId)?.HourlyRate is not { } rate)
            {
                return null;
            }

            total += estimate.Hours * rate;
        }

        return Math.Round(total, 2, MidpointRounding.AwayFromZero);
    }
}
