using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Modules.Authorization.Application;
using Modules.Tenancy.Domain;
using Npgsql;
using static Modules.Tenancy.IntegrationTests.RoleTemplateTestSupport;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-11-28 (plantillas de rol de bodega): los roles «Supervisor de bodega» y «Operario de bodega» aparecen en un tenant
/// ya creado cuando se le prende <c>wms</c> (consola del operador) o, si ya lo tenía, en el siguiente arranque; nunca duplican, nunca
/// pisan un rol del tenant y no reviven uno borrado.
/// </summary>
/// <remarks>Los helpers comunes a las plantillas con módulo están en <see cref="RoleTemplateTestSupport"/>.</remarks>
public sealed class WarehouseRoleTemplatesTests(OwnTenancyHost host) : IClassFixture<OwnTenancyHost>
{
    // OwnTenancyHost y no el pool: esta fábrica fija operador y stub de auth, y un par del pool tiene un solo host.
    private static readonly string[] SupervisorPermissions =
    [
        "wms.document.read", "wms.stock.read", "wms.task.manage", "wms.discrepancy.resolve",
        "wms.adjustment.approve", "wms.count.approve", "wms.outbound.manage", "wms.productivity.read",
        "wms.receipt.manage",
    ];

    // T4 D-7: el operario cuenta en el muelle, así que lleva wms.receipt.perform. T6 D-10: y recoge pedidos. T7 D-10: y los empaca y despacha.
    private static readonly string[] OperatorPermissions =
        ["wms.document.read", "wms.receipt.perform", "wms.putaway.perform", "wms.count.perform", "wms.pick.perform", "wms.pack.perform", "wms.shipment.dispatch"];
    private static readonly string[] ReadDocuments = ["wms.document.read"];
    private static readonly string[] SupervisorRole = [RoleTemplateKeys.WarehouseSupervisor];
    private static readonly string[] OperatorRole = [RoleTemplateKeys.WarehouseOperator];
    private static readonly string[] WarehouseAdmin = ["wms.warehouse.manage"];

    [Fact]
    public async Task TurningOnWmsCreatesTheTwoWarehouseRolesForAnExistingTenant()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        Assert.DoesNotContain(await ListRolesAsync(factory, tenant), role => IsWarehouse(role.Role));

        await ChangeWmsAsync(factory, tenant, "active");

        var roles = await ListRolesAsync(factory, tenant);
        var supervisor = Assert.Single(roles, role => role.Role == RoleTemplateKeys.WarehouseSupervisor);
        var operatorRole = Assert.Single(roles, role => role.Role == RoleTemplateKeys.WarehouseOperator);
        Assert.False(supervisor.IsSystem);
        Assert.False(operatorRole.IsSystem);
        Assert.Equal("Supervisor de bodega", supervisor.DisplayName);
        Assert.Equal("Operario de bodega", operatorRole.DisplayName);
        Assert.Equal(SupervisorPermissions.Order(StringComparer.Ordinal), supervisor.Permissions.Order(StringComparer.Ordinal));
        Assert.Equal(OperatorPermissions.Order(StringComparer.Ordinal), operatorRole.Permissions.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ATenantWithoutWmsHasNoWarehouseRoles()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);

        // Prender otro módulo no siembra las de bodega.
        await ChangeModuleAsync(factory, tenant, "pos", "active");

        var roles = await ListRolesAsync(factory, tenant);
        Assert.DoesNotContain(roles, role => IsWarehouse(role.Role));
        // admin y las cinco de siempre.
        Assert.Equal(6, roles.Length);
    }

    [Fact]
    public async Task TurningOnWmsTwiceDoesNotDuplicateTheWarehouseRoles()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);

        await ChangeWmsAsync(factory, tenant, "active");
        await ChangeWmsAsync(factory, tenant, "inactive");
        await ChangeWmsAsync(factory, tenant, "active");

        var roles = await ListRolesAsync(factory, tenant);
        Assert.Single(roles, role => role.Role == RoleTemplateKeys.WarehouseSupervisor);
        Assert.Single(roles, role => role.Role == RoleTemplateKeys.WarehouseOperator);
        Assert.Equal(8, roles.Length);
        Assert.Equal(
            2,
            await CountAsync(factory, "SELECT count(*) FROM \"authorization\".role_template_seeds WHERE tenant_id = @t", tenant));
    }

    [Fact]
    public async Task TurningOnWmsDoesNotOverwriteAnEditedWarehouseRole()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        await ChangeWmsAsync(factory, tenant, "active");
        var edited = Assert.Single(
            await ListRolesAsync(factory, tenant), role => role.Role == RoleTemplateKeys.WarehouseOperator);
        using (var owner = StubClient(factory, Guid.CreateVersion7(), tenant.TenantId, ManagerPermissions))
        {
            using var update = new HttpRequestMessage(
                HttpMethod.Put, $"/api/v1/tenants/{tenant.TenantId}/authorization/roles/{edited.Id}")
            {
                Content = JsonContent.Create(new
                {
                    displayName = "Operario editado",
                    description = string.Empty,
                    permissions = ReadDocuments,
                }),
            };
            update.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{edited.Version}\""));
            Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(update, Ct)).StatusCode);
        }

        await ChangeWmsAsync(factory, tenant, "inactive");
        await ChangeWmsAsync(factory, tenant, "active");

        var after = Assert.Single(
            await ListRolesAsync(factory, tenant), role => role.Role == RoleTemplateKeys.WarehouseOperator);
        Assert.Equal("Operario editado", after.DisplayName);
        Assert.Equal(ReadDocuments, after.Permissions);
    }

    [Fact]
    public async Task ADeletedWarehouseRoleIsNotRevivedWhenWmsIsTurnedOffAndOn()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        await ChangeWmsAsync(factory, tenant, "active");
        var supervisor = Assert.Single(
            await ListRolesAsync(factory, tenant), role => role.Role == RoleTemplateKeys.WarehouseSupervisor);
        using (var owner = StubClient(factory, Guid.CreateVersion7(), tenant.TenantId, ManagerPermissions))
        {
            var deleted = await owner.DeleteAsync(
                $"/api/v1/tenants/{tenant.TenantId}/authorization/roles/{supervisor.Id}", Ct);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        await ChangeWmsAsync(factory, tenant, "inactive");
        await ChangeWmsAsync(factory, tenant, "active");

        var roles = await ListRolesAsync(factory, tenant);
        Assert.DoesNotContain(roles, role => role.Role == RoleTemplateKeys.WarehouseSupervisor);
        Assert.Single(roles, role => role.Role == RoleTemplateKeys.WarehouseOperator);
    }

    // Spec §4: un tenant con wms prendido cuando se despliega esto recibe los roles en el arranque; uno sin wms, no.
    [Fact]
    public async Task StartupSeedsTheWarehouseRolesOfATenantThatAlreadyHasWms()
    {
        await using var database = await StartDatabaseAsync();
        Guid withWms;
        Guid withoutWms;
        using (var first = new RoleTemplatesFactory(database.GetConnectionString()))
        {
            withWms = await InsertTenantAsync(first, TenantModuleKeys.All);
            withoutWms = await InsertTenantAsync(first, TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Wms).ToArray());
        }

        using var second = new RoleTemplatesFactory(database.GetConnectionString());

        var withRoles = await ListRolesAsync(second, new Registered(withWms, Guid.CreateVersion7()));
        Assert.Contains(withRoles, role => role.Role == RoleTemplateKeys.WarehouseSupervisor);
        Assert.Contains(withRoles, role => role.Role == RoleTemplateKeys.WarehouseOperator);
        var withoutRoles = await ListRolesAsync(second, new Registered(withoutWms, Guid.CreateVersion7()));
        Assert.DoesNotContain(withoutRoles, role => IsWarehouse(role.Role));

        // Un tercer arranque no duplica.
        using var third = new RoleTemplatesFactory(database.GetConnectionString());
        var again = await ListRolesAsync(third, new Registered(withWms, Guid.CreateVersion7()));
        Assert.Single(again, role => role.Role == RoleTemplateKeys.WarehouseOperator);
    }

    [Fact]
    public async Task AnOperatorWithTheOperatorRoleCanClaimNextButNotReadStock()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        await ChangeWmsAsync(factory, tenant, "active");
        var warehouseId = await CreateWarehouseAsync(factory, tenant);
        var member = await AddActiveMemberAsync(factory, host.Database.GetConnectionString(), tenant, OperatorRole);
        using var client = await MemberClientAsync(factory, tenant, member);

        var next = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.TenantId}/wms/tasks/next", new { warehouseId, deviceId = "dispositivo-1" }, Ct);
        var stock = await client.GetAsync($"/api/v1/tenants/{tenant.TenantId}/wms/stock", Ct);

        // Pool vacío: sin tarea que entregar, pero autorizado.
        Assert.Equal(HttpStatusCode.NoContent, next.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, stock.StatusCode);
    }

    [Fact]
    public async Task TheSupervisorRoleCanSeeAndManageButNotPerformOrDiscardInventoryEvents()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        await ChangeWmsAsync(factory, tenant, "active");
        var warehouseId = await CreateWarehouseAsync(factory, tenant);
        var member = await AddActiveMemberAsync(factory, host.Database.GetConnectionString(), tenant, SupervisorRole);
        using var client = await MemberClientAsync(factory, tenant, member);
        var wms = $"/api/v1/tenants/{tenant.TenantId}/wms";

        var board = await client.GetAsync($"{wms}/tasks/summary?warehouseId={warehouseId}", Ct);
        var stock = await client.GetAsync($"{wms}/stock", Ct);
        var assignees = await client.GetAsync($"{wms}/tasks/assignees?warehouseId={warehouseId}", Ct);
        var next = await client.PostAsJsonAsync(
            $"{wms}/tasks/next", new { warehouseId, deviceId = "dispositivo-1" }, Ct);
        var stopped = await client.GetAsync($"{wms}/inventory/stopped-events", Ct);
        var export = await client.PostAsJsonAsync($"{wms}/stock/export", new { }, Ct);

        Assert.Equal(HttpStatusCode.OK, board.StatusCode);
        Assert.Equal(HttpStatusCode.OK, stock.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, assignees.StatusCode);
        // No ejecuta tareas (sin permisos de proceso), ni toca los eventos detenidos, ni exporta existencias.
        Assert.Equal(HttpStatusCode.Forbidden, next.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, stopped.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, export.StatusCode);
    }

    [Fact]
    public async Task TurningWmsOffMasksTheWarehouseRolePermissionsAndMakesTheRoleUnassignable()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        await ChangeWmsAsync(factory, tenant, "active");
        var member = await AddActiveMemberAsync(factory, host.Database.GetConnectionString(), tenant, OperatorRole);
        Assert.Equal(
            OperatorPermissions.Order(StringComparer.Ordinal),
            (await ResolveAsync(factory, member, tenant)).Order(StringComparer.Ordinal));

        await ChangeWmsAsync(factory, tenant, "inactive");

        // Quien ya tiene el rol lo conserva, sin permisos efectivos.
        Assert.DoesNotContain(await ResolveAsync(factory, member, tenant), permission => permission.StartsWith("wms.", StringComparison.Ordinal));
        // El rol sigue en el tenant pero ya no se puede agregar.
        Assert.Contains(await ListRolesAsync(factory, tenant), role => role.Role == RoleTemplateKeys.WarehouseOperator);
        using var owner = StubClient(factory, Guid.CreateVersion7(), tenant.TenantId, ManagerPermissions);
        var invite = await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.TenantId}/memberships",
            new { email = $"member-{Guid.NewGuid():N}@example.com", displayName = "Ana Pérez", roles = OperatorRole, advisorCode = (int?)null },
            Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invite.StatusCode);
        Assert.Contains("tenancy.membership.role_unavailable", await invite.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    // ---- helpers ----

    private static bool IsWarehouse(string key) =>
        key is RoleTemplateKeys.WarehouseSupervisor or RoleTemplateKeys.WarehouseOperator;

    private RoleTemplatesFactory Factory() => host.Factory(connectionString => new RoleTemplatesFactory(connectionString));

    private static Task ChangeWmsAsync(WebApplicationFactory<Program> factory, Registered tenant, string status) =>
        ChangeModuleAsync(factory, tenant, "wms", status);

    private static async Task<Guid> CreateWarehouseAsync(WebApplicationFactory<Program> factory, Registered tenant)
    {
        using var client = StubClient(factory, Guid.CreateVersion7(), tenant.TenantId, WarehouseAdmin);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.TenantId}/wms/warehouses",
            new { code = $"B{Random.Shared.Next(1000, 9999)}", name = "Bodega de prueba", cityId = (Guid?)null },
            Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WarehousePayload>(Ct))!.Id;
    }

    private async Task<long> CountAsync(WebApplicationFactory<Program> factory, string sql, Registered tenant)
    {
        _ = factory;
        await using var connection = new NpgsqlConnection(host.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("t", tenant.TenantId);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed record WarehousePayload(Guid Id);
}
