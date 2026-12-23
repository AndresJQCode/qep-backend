using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

public sealed class ProjectRolesHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRoleRepository _roles = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();

    private FakeProjectRoleQuotationCounts _counts = new();

    private ListProjectRolesHandler ListHandler(params string[] permissions) =>
        new(new FakeExecutionContext(Tenant, permissions), new FakeTenantModules(), _roles, _counts, new FakeTenantDefaultCurrency("COP"));

    private ReplaceProjectRolesHandler ReplaceHandler(Guid contextTenant, params string[] permissions) =>
        new(
            new FakeExecutionContext(contextTenant, permissions),
            new FakeTenantModules(),
            new FakeClock(Now),
            _roles,
            _counts,
            new FakeTenantDefaultCurrency("COP"),
            _unitOfWork,
            _audit,
            new ReplaceProjectRolesValidator());

    private void Save(string name, decimal rate, bool archived, int position) =>
        _roles.Stored.Add(ProjectRole.Create(Tenant, Guid.CreateVersion7(), name, RoleRates.Of(("COP", rate)), "COP", archived, position, Now.AddDays(-1)));

    [Fact]
    public async Task WithOnlyReadTheListHasNoRate()
    {
        Save("Desarrollador", 120_000m, archived: false, position: 1);
        Save("Diseñador", 90_000m, archived: true, position: 2);

        var asReader = await ListHandler(ProjectsPermissions.Read)
            .HandleAsync(new ListProjectRolesQuery(Tenant), CancellationToken.None);
        var asManager = await ListHandler(ProjectsPermissions.Read, ProjectsPermissions.Manage)
            .HandleAsync(new ListProjectRolesQuery(Tenant), CancellationToken.None);

        Assert.Equal(2, asReader.Count);
        Assert.All(asReader, role =>
        {
            Assert.Null(role.HourlyRate);
            Assert.Equal(0, role.QuotationCount);
        });
        Assert.Equal([120_000m, 90_000m], asManager.Select(role => role.HourlyRate));
        Assert.Equal(["Desarrollador", "Diseñador"], asManager.Select(role => role.Name));
        Assert.Equal([false, true], asManager.Select(role => role.Archived));
    }

    // D-17: la columna «cotizaciones» de la pantalla la llena el puerto de Quotations; el rol que no aparece en él no tiene ninguna.
    [Fact]
    public async Task TheListCarriesTheQuotationCountOfEachRole()
    {
        var development = Guid.CreateVersion7();
        var design = Guid.CreateVersion7();
        _roles.Stored.Add(ProjectRole.Create(Tenant, development, "Desarrollo", RoleRates.Of(("COP", 120_000m)), "COP", false, 1, Now.AddDays(-1)));
        _roles.Stored.Add(ProjectRole.Create(Tenant, design, "Diseño", RoleRates.Of(("COP", 110_000m)), "COP", false, 2, Now.AddDays(-1)));
        _counts = new FakeProjectRoleQuotationCounts(new Dictionary<Guid, int> { [development] = 2 });

        var asReader = await ListHandler(ProjectsPermissions.Read)
            .HandleAsync(new ListProjectRolesQuery(Tenant), CancellationToken.None);
        var asManager = await ListHandler(ProjectsPermissions.Read, ProjectsPermissions.Manage)
            .HandleAsync(new ListProjectRolesQuery(Tenant), CancellationToken.None);

        // Con o sin projects.manage: el conteo no es dato comercial, la tarifa sí.
        foreach (var list in new[] { asReader, asManager })
        {
            Assert.Equal([("Desarrollo", 2), ("Diseño", 0)], list.Select(role => (role.Name, role.QuotationCount)));
        }

        Assert.Equal([Tenant, Tenant], _counts.AskedFor);
    }

    // El guardado repinta la lista entera: sus filas traen el mismo conteo que la lectura.
    [Fact]
    public async Task ReplacingReturnsTheQuotationCountsToo()
    {
        var development = Guid.CreateVersion7();
        _counts = new FakeProjectRoleQuotationCounts(new Dictionary<Guid, int> { [development] = 3 });

        var result = await ReplaceHandler(Tenant, ProjectsPermissions.Manage).HandleAsync(
            new ReplaceProjectRolesCommand(
                Tenant,
                new ReplaceProjectRolesRequest(
                [
                    new ProjectRoleRequest(development, "Desarrollo", 120_000m, false),
                    new ProjectRoleRequest(Guid.CreateVersion7(), "Diseño", 110_000m, false),
                ])),
            CancellationToken.None);

        Assert.Equal([("Desarrollo", 3), ("Diseño", 0)], result.Select(role => (role.Name, role.QuotationCount)));
    }

    [Fact]
    public async Task AnotherTenantIsDeniedBeforeTouchingTheRepository()
    {
        var handler = ReplaceHandler(Guid.CreateVersion7(), ProjectsPermissions.Read, ProjectsPermissions.Manage);
        var command = new ReplaceProjectRolesCommand(Tenant, new ReplaceProjectRolesRequest([]));

        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(() => handler.HandleAsync(command, CancellationToken.None));

        Assert.Equal("authorization.denied", denied.Code);
        Assert.Equal(0, _roles.ListCalls);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task ReplacingNeedsTheManagePermission()
    {
        var handler = ReplaceHandler(Tenant, ProjectsPermissions.Read);
        var command = new ReplaceProjectRolesCommand(Tenant, new ReplaceProjectRolesRequest([]));

        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(() => handler.HandleAsync(command, CancellationToken.None));

        Assert.Equal("authorization.denied", denied.Code);
        Assert.Equal(0, _roles.ListCalls);
    }

    [Fact]
    public async Task ReplacingAuditsRolesReplacedOnce()
    {
        var request = new ReplaceProjectRolesRequest(
        [
            new ProjectRoleRequest(Guid.CreateVersion7(), "Desarrollador", 120_000m, false),
            new ProjectRoleRequest(Guid.CreateVersion7(), "Diseñador", 90_000m, false),
        ]);

        var result = await ReplaceHandler(Tenant, ProjectsPermissions.Manage)
            .HandleAsync(new ReplaceProjectRolesCommand(Tenant, request), CancellationToken.None);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((Tenant, "projects.roles.replaced", "role_list", Tenant.ToString(), "success"), entry);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(["Desarrollador", "Diseñador"], result.Select(role => role.Name));
        Assert.Equal([120_000m, 90_000m], result.Select(role => role.HourlyRate));
    }
}
