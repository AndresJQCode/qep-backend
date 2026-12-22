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
        _plans,
        new FakeTenantDefaultCurrency("COP"),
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
}
