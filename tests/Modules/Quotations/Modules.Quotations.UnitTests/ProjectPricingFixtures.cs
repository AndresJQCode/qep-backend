using BuildingBlocks.Domain;
using BuildingBlocks.Domain.Catalog;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El caso del prototipo (spec 2026-12-15 de precio, §6) armado a mano, con los montos escritos como literales: «Desarrollo»
/// exento (el tipo por defecto) e «Implantación» al 19 %. Cinco fases: la 1 con 4.000.000 gravados y 8.000.000 exentos, la 2 con
/// 31.000.000, la 3 con 16.000.000, la 4 con 3.000.000 gravados y 6.000.000 exentos y la 5, opcional, con 9.500.000 exentos.
/// Gravado 7.000.000, exento 61.000.000, total 68.000.000 antes de IVA y 77.500.000 con la opcional.
/// </summary>
internal sealed class ProjectPricingFixtures
{
    public Guid DevelopmentRole { get; } = Guid.CreateVersion7();

    public Guid DesignRole { get; } = Guid.CreateVersion7();

    public Guid DevelopmentType { get; } = Guid.CreateVersion7();

    public Guid ImplantationType { get; } = Guid.CreateVersion7();

    public Guid DevelopmentVariant { get; } = Guid.CreateVersion7();

    public Guid ImplantationVariant { get; } = Guid.CreateVersion7();

    public Guid Discovery { get; } = Guid.CreateVersion7();

    public Guid Build { get; } = Guid.CreateVersion7();

    public Guid Testing { get; } = Guid.CreateVersion7();

    public Guid GoLive { get; } = Guid.CreateVersion7();

    public Guid Mobile { get; } = Guid.CreateVersion7();

    public Guid Workshops { get; } = Guid.CreateVersion7();

    public Guid Survey { get; } = Guid.CreateVersion7();

    public Guid Modules { get; } = Guid.CreateVersion7();

    public Guid TestPlan { get; } = Guid.CreateVersion7();

    public Guid Training { get; } = Guid.CreateVersion7();

    public Guid InitialSupport { get; } = Guid.CreateVersion7();

    public Guid App { get; } = Guid.CreateVersion7();

    public ProjectServiceTypeSnapshot Development =>
        new(DevelopmentType, "Desarrollo", DevelopmentVariant, DevelopmentVariant, 0, ProductKind.Service, SalesUnit.Hour);

    public ProjectServiceTypeSnapshot Implantation =>
        new(ImplantationType, "Implantación", ImplantationVariant, ImplantationVariant, 19, ProductKind.Service, SalesUnit.Service);

    public IReadOnlyList<ProjectServiceTypeSnapshot> ServiceTypes => [Development, Implantation];

    public IReadOnlyList<ProjectRoleRate> Rates =>
        [new ProjectRoleRate(DevelopmentRole, "Desarrollo", 120_000m), new ProjectRoleRate(DesignRole, "Diseño", 110_000m)];

    /// <summary>El alcance que arma el estimador: fases e ítems con horas y sin dinero.</summary>
    public ProjectPlanScope UnpricedScope(IReadOnlyList<int?>? durations = null) => Scope(priced: false, durations);

    /// <summary>Ítems con sus valores ya repartidos, como quedan guardados tras un guardado de precio.</summary>
    public ProjectPlanScope PricedScope() => Scope(priced: true);

    public ProjectPlan Plan(ProjectPlanScope? scope = null) =>
        new(
            "Portal de pacientes",
            "Un portal para agendar citas",
            Guid.CreateVersion7(),
            null,
            ProjectQuotationStage.Pricing,
            scope ?? PricedScope());

    public ProjectPricing Pricing(
        IReadOnlyList<ProjectMilestone>? milestones = null,
        ProjectSupport? support = null,
        ProjectBillingMode billing = ProjectBillingMode.Fixed) =>
        new(
            ProjectPricingMode.PerPhase,
            null,
            DevelopmentType,
            billing,
            Rates,
            ServiceTypes,
            support ?? new ProjectSupport(0, null, null),
            milestones ?? [],
            ProjectClientViewSettings.Default);

    /// <summary>El cuerpo del guardado del prototipo: el precio por fase, los valores de la fase 1 y la 4 escritos y los de las
    /// otras fases por repartir.</summary>
    public ProjectPricingEdit Edit(
        IReadOnlyList<ProjectMilestone>? milestones = null,
        ProjectSupport? support = null,
        ProjectBillingMode billing = ProjectBillingMode.Fixed) =>
        new(
            ProjectPricingMode.PerPhase,
            null,
            DevelopmentType,
            billing,
            Rates,
            [
                new ProjectPhasePriceEdit(Discovery, false, 12_000_000m),
                new ProjectPhasePriceEdit(Build, false, 31_000_000m),
                new ProjectPhasePriceEdit(Testing, false, 16_000_000m),
                new ProjectPhasePriceEdit(GoLive, false, 9_000_000m),
                new ProjectPhasePriceEdit(Mobile, true, 9_500_000m)
            ],
            [
                new ProjectItemPriceEdit(Workshops, ImplantationType, 4_000_000m),
                new ProjectItemPriceEdit(Survey, null, 8_000_000m),
                new ProjectItemPriceEdit(Modules, null, null),
                new ProjectItemPriceEdit(TestPlan, null, null),
                new ProjectItemPriceEdit(Training, ImplantationType, 3_000_000m),
                new ProjectItemPriceEdit(InitialSupport, null, 6_000_000m),
                new ProjectItemPriceEdit(App, null, null)
            ],
            support ?? new ProjectSupport(0, null, null),
            milestones ?? []);

    /// <summary>El mismo guardado, pero con un precio global, sin valores por fase ni por ítem (el global es el único precio).</summary>
    public ProjectPricingEdit GlobalEdit() =>
        new(
            ProjectPricingMode.Global,
            68_000_000m,
            DevelopmentType,
            ProjectBillingMode.Fixed,
            Rates,
            [
                new ProjectPhasePriceEdit(Discovery, false, null),
                new ProjectPhasePriceEdit(Build, false, null),
                new ProjectPhasePriceEdit(Testing, false, null),
                new ProjectPhasePriceEdit(GoLive, false, null),
                new ProjectPhasePriceEdit(Mobile, false, null)
            ],
            new[] { Workshops, Survey, Modules, TestPlan, Training, InitialSupport, App }
                .Select(item => new ProjectItemPriceEdit(item, null, null))
                .ToList(),
            new ProjectSupport(0, null, null),
            [Percent("Al aprobar", 100m)]);

    /// <summary>Un guardado sin ningún precio escrito: ni de fase, ni global, ni de soporte, ni de ítem.</summary>
    public ProjectPricingEdit BlankEdit(ProjectPricingMode mode = ProjectPricingMode.PerPhase)
    {
        var edit = mode == ProjectPricingMode.Global ? GlobalEdit() with { GlobalPrice = null, Milestones = [] } : Edit();
        return edit with
        {
            Phases = [.. edit.Phases.Select(phase => phase with { Price = null })],
            Items = [.. edit.Items.Select(item => item with { Value = null })]
        };
    }

    public static readonly string ClientRequest = "Un portal para agendar citas con cinco sedes";

    /// <summary>Los días hábiles de cada fase del prototipo, en su orden (spec 798). La última es la opcional «App móvil».</summary>
    public static readonly IReadOnlyList<int?> PrototypeDurations = [10, 30, 15, 5, 20];

    /// <summary>El prototipo en «Pricing», con el 40/30/30 y la vigencia, sin empresa (IVA del catálogo y moneda del tenant): lo
    /// que el líder dejaría guardado. <paramref name="durations"/> son los días hábiles de cada fase, en su orden.</summary>
    public Quotation PricedQuotation(
        ProjectClientViewSettings? view = null, ProjectSupport? support = null, ProjectPricingEdit? edit = null,
        IReadOnlyList<int?>? durations = null)
    {
        var lead = new MemberId(Guid.CreateVersion7());
        var estimator = new MemberId(Guid.CreateVersion7());
        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var quotation = SubmittedQuotation(lead, estimator, now, durations);
        quotation.ApplyProjectPricing(
            edit ?? Edit(
                [
                    Percent("Al aprobar", 40m),
                    Percent("Al entregar construcción", 30m, ProjectMilestoneTrigger.PhaseDelivery, Build),
                    Percent("Al cierre", 30m, ProjectMilestoneTrigger.Closing),
                ],
                support),
            null,
            new DateOnly(2027, 1, 20),
            MunicipalContext.None,
            ServiceTypes,
            lead,
            now);
        if (view is not null)
        {
            quotation.SetProjectClientView(view, lead, now);
        }

        return quotation;
    }

    /// <summary>El plan con su alcance entregado por el estimador y sin precio guardado: lo que queda antes del primer guardado de
    /// precio.</summary>
    public Quotation UnpricedQuotation(IReadOnlyList<int?>? durations = null)
    {
        var lead = new MemberId(Guid.CreateVersion7());
        var estimator = new MemberId(Guid.CreateVersion7());
        return SubmittedQuotation(lead, estimator, new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero), durations);
    }

    private Quotation SubmittedQuotation(
        MemberId lead, MemberId estimator, DateTimeOffset now, IReadOnlyList<int?>? durations)
    {
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), Guid.CreateVersion7(), "COT-2026-0001", Guid.CreateVersion7(), lead,
            new ProjectPlanHeader("Portal de pacientes", ClientRequest, estimator.Value, null), "COP", false, [], lead, now);
        quotation.ReplaceProjectPlanScope(UnpricedScope(durations), estimator, now);
        quotation.SubmitProjectScope(estimator, now);
        return quotation;
    }

    /// <summary>Lo que ve el cliente de <paramref name="quotation"/>, con los nombres de la empresa y del cliente de las pruebas.</summary>
    public static ProjectClientViewDto ClientViewOf(Quotation quotation) =>
        ProjectClientView.Build(
            quotation,
            "Verde Esencial S.A.S.",
            "Ferretería El Tornillo");

    public static ProjectMilestone Percent(string name, decimal percent, ProjectMilestoneTrigger trigger = ProjectMilestoneTrigger.Approval, Guid? phaseId = null) =>
        new(Guid.CreateVersion7(), name, trigger, phaseId, null, ProjectMilestoneUnit.Percent, percent);

    public static ProjectMilestone Amount(string name, decimal amount, ProjectMilestoneTrigger trigger = ProjectMilestoneTrigger.Approval, Guid? phaseId = null) =>
        new(Guid.CreateVersion7(), name, trigger, phaseId, null, ProjectMilestoneUnit.Amount, amount);

    private ProjectPlanScope Scope(bool priced, IReadOnlyList<int?>? durations = null)
    {
        ProjectPlanItem Item(Guid id, string text, decimal value, Guid? type, decimal hours) =>
            new(
                id, text, null, [new ProjectPlanEstimate(DevelopmentRole, hours)],
                priced ? type : null,
                priced ? value : null);

        ProjectPlanItem Typed(Guid id, string text, decimal value, decimal hours) =>
            Item(id, text, value, ImplantationType, hours);

        decimal? Price(decimal value) => priced ? value : null;

        return ProjectPlanScope.Create(
            [
                new ProjectPlanPhase(
                    Discovery, "Descubrimiento", false,
                    [Typed(Workshops, "Talleres", 4_000_000m, 20m), Item(Survey, "Levantamiento", 8_000_000m, null, 40m)],
                    Price(12_000_000m), durations?[0]),
                new ProjectPlanPhase(Build, "Construcción", false, [Item(Modules, "Módulos", 31_000_000m, null, 100m)], Price(31_000_000m), durations?[1]),
                new ProjectPlanPhase(Testing, "Pruebas", false, [Item(TestPlan, "Pruebas", 16_000_000m, null, 60m)], Price(16_000_000m), durations?[2]),
                new ProjectPlanPhase(
                    GoLive, "Salida a producción", false,
                    [Typed(Training, "Capacitación", 3_000_000m, 10m), Item(InitialSupport, "Soporte inicial", 6_000_000m, null, 20m)],
                    Price(9_000_000m), durations?[3]),
                new ProjectPlanPhase(Mobile, "App móvil", true, [Item(App, "App", 9_500_000m, null, 50m)], Price(9_500_000m), durations?[4])
            ],
            [],
            "Supuestos del cliente",
            "Fuera del alcance: hosting");
    }
}
