using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Modules.Tenancy.Domain;
using static Modules.Tenancy.IntegrationTests.RoleTemplateTestSupport;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-12-30 (restaurante, salón y mesas): los roles «Mesero» y «Cocina» aparecen en un tenant ya creado cuando se le prende
/// <c>restaurant</c> o, si ya lo tenía, en el siguiente arranque; el Cajero que ya existe no cambia.
/// </summary>
/// <remarks>Los helpers comunes a las plantillas con módulo están en <see cref="RoleTemplateTestSupport"/>.</remarks>
public sealed class RestaurantRoleTemplatesTests(OwnTenancyHost host) : IClassFixture<OwnTenancyHost>
{
    private const string Waiter = "waiter";
    private const string Kitchen = "kitchen";
    private const string Cashier = "cashier";
    private const string TableRead = "restaurant.table.read";

    private static readonly string[] WaiterPermissions = [TableRead, "restaurant.table.serve"];
    private static readonly string[] KitchenPermissions = ["restaurant.kitchen.operate"];

    [Fact]
    public async Task TurningOnRestaurantCreatesTheWaiterAndKitchenRoles()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        Assert.DoesNotContain(await ListRolesAsync(factory, tenant), role => IsRestaurant(role.Role));

        await TurnOnRestaurantAsync(factory, tenant);

        var roles = await ListRolesAsync(factory, tenant);
        var waiter = Assert.Single(roles, role => role.Role == Waiter);
        var kitchen = Assert.Single(roles, role => role.Role == Kitchen);
        Assert.False(waiter.IsSystem);
        Assert.False(kitchen.IsSystem);
        Assert.Equal("Mesero", waiter.DisplayName);
        Assert.Equal("Cocina", kitchen.DisplayName);
        Assert.Equal(WaiterPermissions.Order(StringComparer.Ordinal), waiter.Permissions.Order(StringComparer.Ordinal));
        Assert.Equal(KitchenPermissions, kitchen.Permissions);
    }

    [Fact]
    public async Task ATenantWithoutRestaurantHasNeitherRole()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);

        await ChangeModuleAsync(factory, tenant, "pos", "active");

        Assert.DoesNotContain(await ListRolesAsync(factory, tenant), role => IsRestaurant(role.Role));
    }

    [Fact]
    public async Task StartupSeedsTheRolesOnceForATenantThatAlreadyHasRestaurant()
    {
        await using var database = await StartDatabaseAsync();
        Guid tenantId;
        using (var first = new RoleTemplatesFactory(database.GetConnectionString()))
        {
            tenantId = await InsertTenantAsync(first, TenantModuleKeys.All);
        }

        var tenant = new Registered(tenantId, Guid.CreateVersion7());
        using (var second = new RoleTemplatesFactory(database.GetConnectionString()))
        {
            var seeded = await ListRolesAsync(second, tenant);
            Assert.Single(seeded, role => role.Role == Waiter);
            Assert.Single(seeded, role => role.Role == Kitchen);
        }

        // Un tercer arranque no duplica.
        using var third = new RoleTemplatesFactory(database.GetConnectionString());
        var roles = await ListRolesAsync(third, tenant);
        Assert.Single(roles, role => role.Role == Waiter);
        Assert.Single(roles, role => role.Role == Kitchen);
    }

    [Fact]
    public async Task TheCashierOfAnExistingTenantDoesNotChange()
    {
        await using var database = await StartDatabaseAsync();
        Registered tenant;
        string[] kept;
        using (var first = new RoleTemplatesFactory(database.GetConnectionString()))
        {
            tenant = await RegisterAsync(first);
            var cashier = Assert.Single(await ListRolesAsync(first, tenant), role => role.Role == Cashier);
            Assert.Contains(TableRead, cashier.Permissions);
            kept = [.. cashier.Permissions.Where(permission => permission != TableRead)];

            // Así queda el Cajero de un tenant anterior al restaurante: sin ver el salón.
            using var owner = StubClient(first, Guid.CreateVersion7(), tenant.TenantId, ManagerPermissions);
            using var update = new HttpRequestMessage(
                HttpMethod.Put, $"/api/v1/tenants/{tenant.TenantId}/authorization/roles/{cashier.Id}")
            {
                Content = JsonContent.Create(new
                {
                    displayName = cashier.DisplayName,
                    description = string.Empty,
                    permissions = kept,
                }),
            };
            update.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{cashier.Version}\""));
            Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(update, Ct)).StatusCode);
            await TurnOnRestaurantAsync(first, tenant);
        }

        using var second = new RoleTemplatesFactory(database.GetConnectionString());

        var after = Assert.Single(await ListRolesAsync(second, tenant), role => role.Role == Cashier);
        Assert.Equal(kept.Order(StringComparer.Ordinal), after.Permissions.Order(StringComparer.Ordinal));
    }

    private static bool IsRestaurant(string role) => role is Waiter or Kitchen;

    // `restaurant` depende de `pos`, que no viene con el alta.
    private static async Task TurnOnRestaurantAsync(WebApplicationFactory<Program> factory, Registered tenant)
    {
        await ChangeModuleAsync(factory, tenant, "pos", "active");
        await ChangeModuleAsync(factory, tenant, "restaurant", "active");
    }

    private RoleTemplatesFactory Factory() => host.Factory(connectionString => new RoleTemplatesFactory(connectionString));
}
