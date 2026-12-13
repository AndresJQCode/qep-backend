using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-11-28 (plantillas de rol de bodega): los roles «Supervisor de bodega» y «Operario de bodega» aparecen en un tenant
/// ya creado cuando se le prende <c>wms</c> (consola del operador) o, si ya lo tenía, en el siguiente arranque; nunca duplican, nunca
/// pisan un rol del tenant y no reviven uno borrado.
/// </summary>
/// <remarks>
/// El stub de desarrollo toma los permisos de <c>X-Permissions</c> y no de los roles: las pruebas de endpoints resuelven los
/// permisos efectivos de un miembro real con <see cref="IAuthorizationService"/> (rol sembrado más enmascarado por módulos) y esos
/// son los que mandan en el header, que es lo que hace el esquema real de cookie.
/// </remarks>
public sealed class WarehouseRoleTemplatesTests(OwnTenancyHost host) : IClassFixture<OwnTenancyHost>
{
    // OwnTenancyHost y no el pool: esta fábrica fija operador y stub de auth, y un par del pool tiene un solo host.
    private static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000c0de");

    private static readonly string[] OperatorConsolePermissions =
        ["operator.tenants.read", "operator.modules.manage", "operator.tenants.manage"];

    private static readonly string[] ManagerPermissions =
        ["advisorship.invite", "advisorship.read", "advisorship.manage", "advisorship.roles.manage"];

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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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
        using (var first = new WarehouseFactory(database.GetConnectionString()))
        {
            withWms = await InsertTenantAsync(first, withWms: true);
            withoutWms = await InsertTenantAsync(first, withWms: false);
        }

        using var second = new WarehouseFactory(database.GetConnectionString());

        var withRoles = await ListRolesAsync(second, new Registered(withWms, Guid.CreateVersion7()));
        Assert.Contains(withRoles, role => role.Role == RoleTemplateKeys.WarehouseSupervisor);
        Assert.Contains(withRoles, role => role.Role == RoleTemplateKeys.WarehouseOperator);
        var withoutRoles = await ListRolesAsync(second, new Registered(withoutWms, Guid.CreateVersion7()));
        Assert.DoesNotContain(withoutRoles, role => IsWarehouse(role.Role));

        // Un tercer arranque no duplica.
        using var third = new WarehouseFactory(database.GetConnectionString());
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
        var member = await AddActiveMemberAsync(factory, tenant, OperatorRole);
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
        var member = await AddActiveMemberAsync(factory, tenant, SupervisorRole);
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
        var member = await AddActiveMemberAsync(factory, tenant, OperatorRole);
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

    private WarehouseFactory Factory() => host.Factory(connectionString => new WarehouseFactory(connectionString));

    private static async Task<Registered> RegisterAsync(WebApplicationFactory<Program> factory)
    {
        using var bootstrap = StubClient(factory, Guid.CreateVersion7(), Guid.CreateVersion7());
        bootstrap.DefaultRequestHeaders.Add("X-Email", $"owner-{Guid.NewGuid():N}@example.com");
        bootstrap.DefaultRequestHeaders.Add("X-Email-Verified", "true");
        var response = await bootstrap.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new
            {
                displayName = "Bodega Test Org",
                slug = $"wh-{Guid.NewGuid():N}"[..12],
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            },
            Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Registered>(Ct))!;
    }

    private static Task ChangeWmsAsync(WebApplicationFactory<Program> factory, Registered tenant, string status) =>
        ChangeModuleAsync(factory, tenant, "wms", status);

    private static async Task ChangeModuleAsync(
        WebApplicationFactory<Program> factory, Registered tenant, string key, string status)
    {
        using var client = StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, OperatorConsolePermissions);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{OperatorTenantId}/operator/tenants/{tenant.TenantId}/modules/changes",
            new
            {
                changes = new[] { new { key, status } },
                reason = status == "active" ? "contract" : "cancellation",
                note = (string?)null,
            },
            Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<RolePayload[]> ListRolesAsync(WebApplicationFactory<Program> factory, Registered tenant)
    {
        using var client = StubClient(factory, Guid.CreateVersion7(), tenant.TenantId, ManagerPermissions);
        var roles = await client.GetFromJsonAsync<RolePayload[]>(
            $"/api/v1/tenants/{tenant.TenantId}/authorization/roles", Ct);
        Assert.NotNull(roles);
        return roles;
    }

    // Saltea la vuelta de invitar-aceptar, como CachedAuthorizationTests: la aceptación tiene su propia prueba.
    private async Task<Guid> AddActiveMemberAsync(
        WebApplicationFactory<Program> factory, Registered tenant, IReadOnlyCollection<string> roles)
    {
        using var owner = StubClient(
            factory, Guid.CreateVersion7(), tenant.TenantId, [.. StubPermissions.Admin(factory.Services)]);
        var response = await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.TenantId}/memberships",
            new { email = $"member-{Guid.NewGuid():N}@example.com", displayName = "Ana Pérez", roles, advisorCode = (int?)null },
            Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var member = (await response.Content.ReadFromJsonAsync<MemberPayload>(Ct))!;
        await using var connection = new NpgsqlConnection(host.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "UPDATE tenancy.memberships SET state = 'Active', accepted_at = now() WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", member.Id);
        await command.ExecuteNonQueryAsync(Ct);
        return member.UserId;
    }

    private static async Task<IReadOnlyCollection<string>> ResolveAsync(
        WebApplicationFactory<Program> factory, Guid userId, Registered tenant)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var permissions = await scope.ServiceProvider.GetRequiredService<IAuthorizationService>()
            .ResolvePermissionsAsync(userId, tenant.TenantId, Ct);
        Assert.NotNull(permissions);
        return permissions;
    }

    private static async Task<HttpClient> MemberClientAsync(
        WebApplicationFactory<Program> factory, Registered tenant, Guid userId) =>
        StubClient(factory, userId, tenant.TenantId, [.. await ResolveAsync(factory, userId, tenant)]);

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

    /// <summary>Un tenant escrito directo en la base, sin pasar por el alta, con el módulo <c>wms</c> prendido o no.</summary>
    private static async Task<Guid> InsertTenantAsync(WarehouseFactory factory, bool withWms)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var tenantId = TenantId.New();
        var now = DateTimeOffset.UtcNow;
        dbContext.Tenants.Add(Tenant.Create(
            tenantId, $"t-{Guid.NewGuid():N}", "QCode Demo", "es-CO", "America/Bogota", "yyyy-MM-dd", MembershipId.New(), now));
        foreach (var key in TenantModuleKeys.All.Where(key => withWms || key != TenantModuleKeys.Wms))
        {
            dbContext.Add(TenantModule.Create(tenantId, key, TenantModuleSources.Seed, now, note: null));
        }

        await dbContext.SaveChangesAsync(Ct);
        return tenantId.Value;
    }

    private static HttpClient StubClient(
        WebApplicationFactory<Program> factory, Guid subjectId, Guid tenantId, params string[] permissions)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId.ToString());
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }

    private sealed record Registered(Guid TenantId, Guid OwnerUserId);

    private sealed record MemberPayload(Guid Id, Guid UserId);

    private sealed record WarehousePayload(Guid Id);

    private sealed record RolePayload(
        Guid? Id,
        string Role,
        string DisplayName,
        IReadOnlyCollection<string> Permissions,
        bool IsSystem,
        long Version);

    private sealed class WarehouseFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            // Pinned, never inherited: the developer's user-secrets may turn the seed on.
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            builder.UseSetting("Registration:PublicTenantSignupEnabled", "true");
            builder.UseSetting("Authentication:UseDevelopmentStub", "true");
            builder.UseSetting("Platform:OperatorTenantId", OperatorTenantId.ToString());
        }
    }
}
