using System.Net;
using System.Net.Http.Json;
using Qep.Testing;
using static Modules.Coordinadora.IntegrationTests.CoordinadoraApiHarness;

namespace Modules.Coordinadora.IntegrationTests;

/// <summary>Spec 2026-11-21 §5.2 y §5.6: la configuración de la conexión (If-Match, ETag) y la doble capa de autorización (403, nunca 404).</summary>
public sealed class CoordinadoraSettingsApiTests
{
    [Fact]
    public async Task TheHarnessStartsWithACityThatCoordinadoraServes()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);

        var name = await ScalarAsync<string>(
            world.ConnectionString,
            "SELECT coordinadora_name FROM geography.cities WHERE id = @id",
            ("id", await ServedCityIdAsync(world.ConnectionString)));

        Assert.False(string.IsNullOrWhiteSpace(name));
    }

    [Fact]
    public async Task ThePutRequiresIfMatchRejectsAStaleVersionAndAnswersTheNewETag()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var ct = TestContext.Current.CancellationToken;
        var cityId = await ServedCityIdAsync(world.ConnectionString);

        var loaded = await world.Client.GetAsync(world.SettingsRoute, ct);
        Assert.Equal(HttpStatusCode.OK, loaded.StatusCode);
        Assert.Equal("\"0\"", loaded.Headers.ETag?.Tag);

        var withoutIfMatch = await world.Client.PutAsJsonAsync(world.SettingsRoute, CoordinadoraShipmentWorld.SettingsBody(cityId), ct);
        Assert.Equal(HttpStatusCode.PreconditionRequired, withoutIfMatch.StatusCode);

        var saved = await PutAsync(world, CoordinadoraShipmentWorld.SettingsBody(cityId), "\"0\"");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("\"1\"", saved.Headers.ETag?.Tag);
        var body = await ReadAsync(saved);
        Assert.Equal(1, body.GetProperty("version").GetInt64());
        Assert.True(body.GetProperty("readiness").GetProperty("complete").GetBoolean(), body.ToString());

        var stale = await PutAsync(world, CoordinadoraShipmentWorld.SettingsBody(cityId, "Otra bodega"), "\"0\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("Bodega Origen", (await ReadAsync(await world.Client.GetAsync(world.SettingsRoute, ct))).GetProperty("senderName").GetString());
    }

    [Fact]
    public async Task AnAutomaticPackagingWithAProductCodeOtherThanZeroIs422OnTheProductCodeField()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var ct = TestContext.Current.CancellationToken;
        var cityId = await ServedCityIdAsync(world.ConnectionString);
        var body = CoordinadoraShipmentWorld.SettingsBody(cityId, productCode: "58", packagingType: 0);
        using var request = new HttpRequestMessage(HttpMethod.Put, world.SettingsRoute) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", "\"0\"");

        var response = await world.Client.SendAsync(request, ct);
        await ApiEvidence.WriteAsync("Coordinadora_configuracion_ubl0_producto58_422.json", request, body, response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.Equal(["productCode"], problem.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToList());
        Assert.Equal("\"0\"", (await world.Client.GetAsync(world.SettingsRoute, ct)).Headers.ETag?.Tag);
    }

    [Fact]
    public async Task AnotherTenantsRouteOrConnectionIs403NeverNotFound()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var ct = TestContext.Current.CancellationToken;
        // Otro tenant con el módulo prendido: el 403 tiene que salir del handler (tenant de la ruta), no de la máscara de módulos.
        var other = await RegisterTenantAsync(world.Factory);
        await EnableCoordinadoraAsync(world.ConnectionString, other.TenantId);
        using var outsider = CreateClient(world.Factory, other.OwnerUserId, other.TenantId, ManagerPermissions);

        var foreignRoute = await outsider.GetAsync(world.SettingsRoute, ct);
        Assert.Equal(HttpStatusCode.Forbidden, foreignRoute.StatusCode);
        Assert.Equal(CoordinadoraTestCodes.Denied, await CodeOfAsync(foreignRoute));

        // Ruta propia con la conexión del otro tenant: tampoco confirma que exista.
        var foreignConnection = await outsider.GetAsync(
            $"/api/v1/tenants/{other.TenantId}/coordinadora/connections/{world.ConnectionId}/settings", ct);
        Assert.Equal(HttpStatusCode.Forbidden, foreignConnection.StatusCode);
        Assert.Equal(CoordinadoraTestCodes.Denied, await CodeOfAsync(foreignConnection));
    }

    [Fact]
    public async Task WithoutThePermissionSettingsAndShipmentsAre403()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var ct = TestContext.Current.CancellationToken;
        using var advisor = CreateClient(
            world.Factory, world.Tenant.OwnerUserId, world.TenantId, [.. ManagerPermissions.Where(p => !p.StartsWith("coordinadora.", StringComparison.Ordinal))]);

        Assert.Equal(HttpStatusCode.Forbidden, (await advisor.GetAsync(world.SettingsRoute, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await advisor.PostAsync(world.ShipmentRoute, null, ct)).StatusCode);
        Assert.Empty(world.Coordinadora.Calls);
    }

    [Fact]
    public async Task WithTheModuleOffTheRoutesAre403WithoutCallingCoordinadora()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var ct = TestContext.Current.CancellationToken;
        // Un tenant que nunca prendió coordinadora (no está en DefaultForNewTenants), con su conexión y un cliente con los dos permisos.
        var other = await RegisterTenantAsync(world.Factory);
        var connectionId = await LinkCoordinadoraConnectionAsync(world.Factory, other.TenantId);
        using var client = CreateClient(world.Factory, other.OwnerUserId, other.TenantId, ManagerPermissions);

        var settings = await client.GetAsync($"/api/v1/tenants/{other.TenantId}/coordinadora/connections/{connectionId}/settings", ct);
        var shipment = await client.PostAsync($"/api/v1/tenants/{other.TenantId}/orders/{Guid.CreateVersion7()}/coordinadora-shipment", null, ct);

        // Los dos permisos exigen el módulo (RequiredModules), así que ModuleEntitlementMask los quita antes del handler: 403 de la política,
        // sin tenancy.module_not_enabled (mismo comportamiento que Store y Loans).
        Assert.Equal(HttpStatusCode.Forbidden, settings.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, shipment.StatusCode);
        Assert.DoesNotContain("tenancy.module_not_enabled", await settings.Content.ReadAsStringAsync(ct));
        Assert.Empty(world.Coordinadora.Calls);
    }

    private static async Task<HttpResponseMessage> PutAsync(CoordinadoraShipmentWorld world, object body, string ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, world.SettingsRoute) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return await world.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}

internal static class CoordinadoraTestCodes
{
    public const string Denied = "authorization.denied";
}
