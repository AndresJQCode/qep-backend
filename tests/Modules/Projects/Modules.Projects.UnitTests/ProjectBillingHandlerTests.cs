using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 631), pasos 4 y 5: el plan de cobro de un proyecto. El puerto hacia Quotations y el reloj son dobles; los
/// esperados son literales de la siembra del spec, no se calculan con el código bajo prueba.</summary>
public sealed class ProjectBillingHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid OtherTenant = Guid.Parse("01900000-0000-7000-8000-0000000000ff");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();

    private GetProjectBillingHandler Handler(
        Guid tenant, FakeTenantModules? modules = null, DateTimeOffset? now = null, params string[] permissions) => new(
        new FakeExecutionContext(tenant, permissions),
        modules ?? new FakeTenantModules(),
        _projects,
        new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP")),
        new FakeTenantClock(now ?? new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero)));

    private Project BlankProject()
    {
        var project = Project.CreateBlank(Tenant, "Mantenimiento", MemberId, ClientId, "Verde Esencial S.A.S.", DateTimeOffset.UtcNow);
        _projects.Add(project);
        return project;
    }

    [Fact]
    public async Task ABlankProjectIsExecutedWithoutMilestonesInTheTenantCurrency()
    {
        var project = BlankProject();

        var billing = await Handler(Tenant, permissions: ProjectsPermissions.BillingManage)
            .HandleAsync(new GetProjectBillingQuery(Tenant, project.Id), CancellationToken.None);

        Assert.Equal("Executed", billing.BillingMode);
        Assert.Equal("COP", billing.Currency);
        Assert.Empty(billing.Milestones);
        Assert.Empty(billing.Charges);
        Assert.Null(billing.Support);
        Assert.Null(billing.Totals.Agreed);
        Assert.Equal(0m, billing.Totals.Charged);
        Assert.Equal(0m, billing.Totals.Paid);
        Assert.Equal(0m, billing.Totals.Pending);
        Assert.Null(billing.CutDay);
        Assert.Empty(billing.AllowedActions);
        Assert.Equal(0, billing.Version);
    }

    [Fact]
    public async Task TheNextCutUsesTheTenantDay()
    {
        var project = BlankProject();

        // 2027-02-01T03:00Z son las 22:00 del 31 de enero en Bogotá (UTC−5): el mes en curso todavía es enero.
        var billing = await Handler(
                Tenant, now: new DateTimeOffset(2027, 2, 1, 3, 0, 0, TimeSpan.Zero), permissions: ProjectsPermissions.BillingManage)
            .HandleAsync(new GetProjectBillingQuery(Tenant, project.Id), CancellationToken.None);

        Assert.Equal(new DateOnly(2027, 1, 31), billing.NextCutOn);
    }

    [Fact]
    public async Task WithoutBillingManageOrInAnotherTenantItIsDenied()
    {
        var project = BlankProject();
        var query = new GetProjectBillingQuery(Tenant, project.Id);

        var withoutPermission = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(Tenant, permissions: [ProjectsPermissions.Read, ProjectsPermissions.Manage]).HandleAsync(query, CancellationToken.None));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(OtherTenant, permissions: ProjectsPermissions.BillingManage).HandleAsync(query, CancellationToken.None));

        Assert.Equal("authorization.denied", withoutPermission.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
    }

    [Fact]
    public async Task WithTheModuleOffItIsModuleNotEnabled()
    {
        var project = BlankProject();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(Tenant, new FakeTenantModules([]), permissions: ProjectsPermissions.BillingManage)
                .HandleAsync(new GetProjectBillingQuery(Tenant, project.Id), CancellationToken.None));

        Assert.Equal("tenancy.module_not_enabled", error.Code);
    }

    [Fact]
    public async Task AnUnknownProjectIsNotFound()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler(Tenant, permissions: ProjectsPermissions.BillingManage)
                .HandleAsync(new GetProjectBillingQuery(Tenant, Guid.CreateVersion7()), CancellationToken.None));

        Assert.Equal("projects.project.not_found", error.Code);
    }

    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid AdvanceId = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DiscoveryDeliveryId = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly Guid ClosingId = Guid.Parse("01900000-0000-7000-8000-000000000b03");
    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid MobilePhase = Guid.Parse("01900000-0000-7000-8000-000000000c02");

    private Project ProjectFromQuotation()
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty),
            null,
            DateTimeOffset.UtcNow);
        _projects.Add(project);
        return project;
    }

    private Task<ProjectBillingDto> BillingOfAsync(Project project) =>
        Handler(Tenant, permissions: ProjectsPermissions.BillingManage)
            .HandleAsync(new GetProjectBillingQuery(Tenant, project.Id), CancellationToken.None);

    [Fact]
    public async Task AFixedProjectShowsItsMilestonesSupportAndTotals()
    {
        // Los montos son los de la siembra del spec, en USD (la empresa es COP): lo que se lee es lo congelado, no se recalcula.
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed,
            "USD",
            [
                new ProjectsBillingMilestone(
                    AdvanceId, "Anticipo", "Approval", null, null, 40m, new ProjectsBillingAmounts(4000000m, 3000000m, 1000000m, 570000m)),
                new ProjectsBillingMilestone(
                    DiscoveryDeliveryId, "Entrega de Descubrimiento", "PhaseDelivery", DiscoveryPhase, null, null,
                    new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m)),
                new ProjectsBillingMilestone(
                    ClosingId, "Cierre", "Date", null, new DateOnly(2027, 3, 31), 10m,
                    new ProjectsBillingAmounts(1000000m, 0m, 1000000m, 0m)),
                new ProjectsBillingMilestone(
                    MobilePhase, "App móvil", "PhaseDelivery", MobilePhase, null, null,
                    new ProjectsBillingAmounts(2000000m, 2000000m, 0m, 380000m)),
            ],
            new ProjectsBillingAmounts(500000m, 500000m, 0m, 95000m));

        var billing = await BillingOfAsync(ProjectFromQuotation());

        Assert.Equal("Fixed", billing.BillingMode);
        Assert.Equal("USD", billing.Currency);
        Assert.Null(billing.NextCutOn);
        Assert.Null(billing.CutDay);
        Assert.Equal(
            [AdvanceId, DiscoveryDeliveryId, ClosingId, MobilePhase], billing.Milestones.Select(milestone => milestone.Id));
        Assert.Equal(
            ["Anticipo", "Entrega de Descubrimiento", "Cierre", "App móvil"], billing.Milestones.Select(milestone => milestone.Name));
        Assert.Equal(
            ["Approval", "PhaseDelivery", "Date", "PhaseDelivery"], billing.Milestones.Select(milestone => milestone.Trigger));
        Assert.Equal([null, DiscoveryPhase, null, MobilePhase], billing.Milestones.Select(milestone => milestone.PhaseId));
        Assert.Equal([null, null, new DateOnly(2027, 3, 31), null], billing.Milestones.Select(milestone => milestone.Date));
        Assert.Equal([40m, null, 10m, null], billing.Milestones.Select(milestone => milestone.Percent));
        Assert.Equal([4000000m, 5000000m, 1000000m, 2000000m], billing.Milestones.Select(milestone => milestone.Base));
        Assert.Equal([3000000m, 5000000m, 0m, 2000000m], billing.Milestones.Select(milestone => milestone.TaxableBase));
        Assert.Equal([1000000m, 0m, 1000000m, 0m], billing.Milestones.Select(milestone => milestone.ExemptBase));
        Assert.Equal([570000m, 950000m, 0m, 380000m], billing.Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal([4570000m, 5950000m, 1000000m, 2380000m], billing.Milestones.Select(milestone => milestone.Total));
        Assert.All(billing.Milestones, milestone => Assert.Null(milestone.ChargeId));
        var support = Assert.IsType<ProjectBillingSupportDto>(billing.Support);
        Assert.Equal(500000m, support.Base);
        Assert.Equal(500000m, support.TaxableBase);
        Assert.Equal(0m, support.ExemptBase);
        Assert.Equal(95000m, support.TaxAmount);
        Assert.Equal(595000m, support.Total);
        Assert.Null(support.ChargeId);
        Assert.Empty(billing.Charges);
        Assert.Equal(12500000m, billing.Totals.Agreed);
        Assert.Equal(0m, billing.Totals.Charged);
        Assert.Equal(0m, billing.Totals.Paid);
        Assert.Equal(12500000m, billing.Totals.Pending);
        Assert.Empty(billing.AllowedActions);
        Assert.Equal(0, billing.Version);
    }

    [Fact]
    public async Task AnExecutedProjectKeepsItsAdvanceAndHasNoAgreedTotal()
    {
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Executed,
            "USD",
            [
                new ProjectsBillingMilestone(
                    AdvanceId, "Anticipo", "Approval", null, null, 20m, new ProjectsBillingAmounts(2000000m, 2000000m, 0m, 380000m)),
            ],
            null);

        var billing = await BillingOfAsync(ProjectFromQuotation());

        Assert.Equal("Executed", billing.BillingMode);
        var advance = Assert.Single(billing.Milestones);
        Assert.Equal(2000000m, advance.Base);
        Assert.Equal(2380000m, advance.Total);
        Assert.Null(billing.Support);
        Assert.Null(billing.Totals.Agreed);
        Assert.Equal(2000000m, billing.Totals.Pending);
        Assert.Equal(new DateOnly(2026, 12, 31), billing.NextCutOn);
    }

    [Fact]
    public async Task AQuotationWithoutAFrozenPlanFailsLoudly()
    {
        var project = ProjectFromQuotation();

        await Assert.ThrowsAsync<InvalidOperationException>(() => BillingOfAsync(project));
    }
}
