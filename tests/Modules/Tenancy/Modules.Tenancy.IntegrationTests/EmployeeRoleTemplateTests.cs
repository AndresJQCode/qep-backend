using System.Net;
using System.Net.Http.Json;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Tenancy.IntegrationTests.RoleTemplateTestSupport;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-12-13 (acceso del empleado): el rol «Empleado» aparece en un tenant ya creado cuando se le prende <c>hr</c> o, si ya lo
/// tenía, en el siguiente arranque; y lo único que concede es pedir lo propio.
/// </summary>
public sealed class EmployeeRoleTemplateTests(OwnTenancyHost host) : IClassFixture<OwnTenancyHost>
{
    private const string Employee = "employee";

    private static readonly string[] EmployeeRole = [Employee];
    private static readonly string[] RequestOwnOnly = ["payroll.request.own"];

    [Fact]
    public async Task TurningOnHrCreatesTheEmployeeRoleForAnExistingTenant()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        Assert.DoesNotContain(await ListRolesAsync(factory, tenant), role => role.Role == Employee);

        // `companies`, de la que depende `hr`, ya viene prendida desde el alta.
        await ChangeModuleAsync(factory, tenant, "hr", "active");

        var employee = Assert.Single(await ListRolesAsync(factory, tenant), role => role.Role == Employee);
        Assert.False(employee.IsSystem);
        Assert.Equal("Empleado", employee.DisplayName);
        Assert.Equal(RequestOwnOnly, employee.Permissions);
    }

    [Fact]
    public async Task ATenantWithoutHrHasNoEmployeeRole()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);

        await ChangeModuleAsync(factory, tenant, "pos", "active");

        Assert.DoesNotContain(await ListRolesAsync(factory, tenant), role => role.Role == Employee);
    }

    [Fact]
    public async Task StartupSeedsTheEmployeeRoleOfATenantThatAlreadyHasHr()
    {
        await using var database = await StartDatabaseAsync();
        Guid withHr;
        Guid withoutHr;
        using (var first = new RoleTemplatesFactory(database.GetConnectionString()))
        {
            withHr = await InsertTenantAsync(first, TenantModuleKeys.All);
            withoutHr = await InsertTenantAsync(
                first,
                TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Hr && key != TenantModuleKeys.Payroll).ToArray());
        }

        using var second = new RoleTemplatesFactory(database.GetConnectionString());

        Assert.Single(
            await ListRolesAsync(second, new Registered(withHr, Guid.CreateVersion7())), role => role.Role == Employee);
        Assert.DoesNotContain(
            await ListRolesAsync(second, new Registered(withoutHr, Guid.CreateVersion7())), role => role.Role == Employee);

        // Un tercer arranque no duplica.
        using var third = new RoleTemplatesFactory(database.GetConnectionString());
        Assert.Single(
            await ListRolesAsync(third, new Registered(withHr, Guid.CreateVersion7())), role => role.Role == Employee);
    }

    [Fact]
    public async Task AMemberWithOnlyTheEmployeeRoleCannotReadHrNorPayroll()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        await ChangeModuleAsync(factory, tenant, "hr", "active");
        await ChangeModuleAsync(factory, tenant, "payroll", "active");
        var member = await AddActiveMemberAsync(factory, host.Database.GetConnectionString(), tenant, EmployeeRole);

        Assert.Equal(RequestOwnOnly, await ResolveAsync(factory, member, tenant));

        using var client = await MemberClientAsync(factory, tenant, member);
        var employees = await client.GetAsync($"/api/v1/tenants/{tenant.TenantId}/hr/employees", Ct);
        var companies = await client.GetAsync($"/api/v1/tenants/{tenant.TenantId}/payroll/companies", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, employees.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, companies.StatusCode);
    }

    // Desviación 1 del spec: el único permiso del rol es de nómina, así que con `payroll` apagado no concede nada ofrecido.
    [Fact]
    public async Task TheEmployeeRoleIsNotAssignableWithoutPayroll()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        await ChangeModuleAsync(factory, tenant, "hr", "active");
        using var owner = StubClient(
            factory, Guid.CreateVersion7(), tenant.TenantId, [.. StubPermissions.Admin(factory.Services)]);

        var invite = await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.TenantId}/memberships",
            new { email = $"member-{Guid.NewGuid():N}@example.com", displayName = "Ana Pérez", roles = EmployeeRole, advisorCode = (int?)null },
            Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, invite.StatusCode);
        Assert.Contains("tenancy.membership.role_unavailable", await invite.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    private RoleTemplatesFactory Factory() => host.Factory(connectionString => new RoleTemplatesFactory(connectionString));
}
