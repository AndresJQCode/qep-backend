using BuildingBlocks.Domain.Catalog;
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

    public ProjectServiceTypeSnapshot Development =>
        new(DevelopmentType, "Desarrollo", DevelopmentVariant, DevelopmentVariant, 0, ProductKind.Service, SalesUnit.Hour);

    public ProjectServiceTypeSnapshot Implantation =>
        new(ImplantationType, "Implantación", ImplantationVariant, ImplantationVariant, 19, ProductKind.Service, SalesUnit.Service);

    public IReadOnlyList<ProjectServiceTypeSnapshot> ServiceTypes => [Development, Implantation];

    /// <summary>Ítems con sus valores ya repartidos, como quedan guardados tras un guardado de precio.</summary>
    public ProjectPlanScope PricedScope()
    {
        ProjectPlanItem Item(string text, decimal value, Guid? type, decimal developmentHours) =>
            new(Guid.CreateVersion7(), text, null, [new ProjectPlanEstimate(DevelopmentRole, developmentHours)], type, value);

        return ProjectPlanScope.Create(
            [
                new ProjectPlanPhase(
                    Discovery, "Descubrimiento", false,
                    [Item("Talleres", 4_000_000m, ImplantationType, 20m), Item("Levantamiento", 8_000_000m, null, 40m)],
                    12_000_000m),
                new ProjectPlanPhase(Build, "Construcción", false, [Item("Módulos", 31_000_000m, null, 100m)], 31_000_000m),
                new ProjectPlanPhase(Testing, "Pruebas", false, [Item("Pruebas", 16_000_000m, null, 60m)], 16_000_000m),
                new ProjectPlanPhase(
                    GoLive, "Salida a producción", false,
                    [Item("Capacitación", 3_000_000m, ImplantationType, 10m), Item("Soporte inicial", 6_000_000m, null, 20m)],
                    9_000_000m),
                new ProjectPlanPhase(Mobile, "App móvil", true, [Item("App", 9_500_000m, null, 50m)], 9_500_000m)
            ],
            [],
            "Supuestos del cliente",
            "Fuera del alcance: hosting");
    }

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
            [new ProjectRoleRate(DevelopmentRole, "Desarrollo", 120_000m), new ProjectRoleRate(DesignRole, "Diseño", 110_000m)],
            ServiceTypes,
            support ?? new ProjectSupport(0, null, null),
            milestones ?? [],
            ProjectClientViewSettings.Default);

    public static ProjectMilestone Percent(string name, decimal percent, ProjectMilestoneTrigger trigger = ProjectMilestoneTrigger.Approval, Guid? phaseId = null) =>
        new(Guid.CreateVersion7(), name, trigger, phaseId, null, ProjectMilestoneUnit.Percent, percent);

    public static ProjectMilestone Amount(string name, decimal amount, ProjectMilestoneTrigger trigger = ProjectMilestoneTrigger.Approval, Guid? phaseId = null) =>
        new(Guid.CreateVersion7(), name, trigger, phaseId, null, ProjectMilestoneUnit.Amount, amount);
}
