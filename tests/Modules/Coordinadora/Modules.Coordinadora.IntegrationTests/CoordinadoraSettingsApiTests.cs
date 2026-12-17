using System.Net;
using System.Net.Http.Json;
using FluentValidation;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Coordinadora.Application.Settings;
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

    // CA-10: en el código el campo es LabelId (el id_rotulo), pero el contrato con la pantalla es `labelFormat`, también en la clave del 422.
    [Fact]
    public async Task TheLabelIdTravelsAsLabelFormatInThePutAndTheGet()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        await world.SaveLabelFormatAsync("58");

        var loaded = await world.Client.GetAsync(world.SettingsRoute, ct);
        var body = await ReadAsync(loaded);

        Assert.Equal("58", body.GetProperty("labelFormat").GetString());
        Assert.False(body.TryGetProperty("labelId", out _), body.ToString());

        var tooLong = await PutAsync(
            world, CoordinadoraShipmentWorld.SettingsBody(await ServedCityIdAsync(world.ConnectionString), labelFormat: new string('1', 51)), loaded.Headers.ETag!.Tag);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        var problem = await tooLong.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.Equal(["labelFormat"], problem.GetProperty("errors").EnumerateObject().Select(error => error.Name));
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

    // CA-5 del spec 2026-12-17-coordinadora-ubl-producto: sin el validador (primera capa) la regla de dominio (segunda capa) llega por el mapeo central.
    [Fact]
    public async Task WithoutTheValidatorTheDomainRuleAnswers422WithItsOwnCode()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var ct = TestContext.Current.CancellationToken;
        var cityId = await ServedCityIdAsync(world.ConnectionString);
        await using var host = WithoutTheSettingsValidator(world.Factory);
        using var client = CreateClient(host, world.Tenant.OwnerUserId, world.TenantId, ManagerPermissions);
        using var request = new HttpRequestMessage(HttpMethod.Put, world.SettingsRoute)
        {
            Content = JsonContent.Create(CoordinadoraShipmentWorld.SettingsBody(cityId, productCode: "58", packagingType: 0)),
        };
        request.Headers.TryAddWithoutValidation("If-Match", "\"0\"");

        var response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
        Assert.Equal("coordinadora.settings.product_code_must_be_zero", problem.GetProperty("code").GetString());
        Assert.False(problem.TryGetProperty("errors", out _), problem.ToString());
        Assert.Equal("\"0\"", (await world.Client.GetAsync(world.SettingsRoute, ct)).Headers.ETag?.Tag);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(100)]
    public async Task AServiceLevelOutsideTheClosedListIs422OnTheServiceLevelField(int level)
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var ct = TestContext.Current.CancellationToken;
        var cityId = await ServedCityIdAsync(world.ConnectionString);
        var body = CoordinadoraShipmentWorld.SettingsBody(cityId, serviceLevel: level);
        using var request = new HttpRequestMessage(HttpMethod.Put, world.SettingsRoute) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", "\"0\"");

        var response = await world.Client.SendAsync(request, ct);
        await ApiEvidence.WriteAsync($"Coordinadora_configuracion_nivel_servicio_{level}_422.json", request, body, response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.Equal(["serviceLevel"], problem.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToList());
        Assert.Equal("\"0\"", (await world.Client.GetAsync(world.SettingsRoute, ct)).Headers.ETag?.Tag);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(22)]
    [InlineData(26)]
    public async Task TheServiceLevelsOfTheClosedListSave(int level)
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var ct = TestContext.Current.CancellationToken;
        var cityId = await ServedCityIdAsync(world.ConnectionString);
        var body = CoordinadoraShipmentWorld.SettingsBody(cityId, serviceLevel: level);
        using var request = new HttpRequestMessage(HttpMethod.Put, world.SettingsRoute) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", "\"0\"");

        var response = await world.Client.SendAsync(request, ct);
        await ApiEvidence.WriteAsync($"Coordinadora_configuracion_nivel_servicio_{level}_200.json", request, body, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"1\"", response.Headers.ETag?.Tag);
        var read = await ReadAsync(await world.Client.GetAsync(world.SettingsRoute, ct));
        Assert.Equal(level, read.GetProperty("serviceLevel").GetInt32());
    }

    [Fact]
    public async Task AServiceLevelNullSavesAndTheSettingsStayIncomplete()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var cityId = await ServedCityIdAsync(world.ConnectionString);

        var saved = await PutAsync(world, CoordinadoraShipmentWorld.SettingsBody(cityId, serviceLevel: null), "\"0\"");

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await ReadAsync(saved);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, body.GetProperty("serviceLevel").ValueKind);
        Assert.Contains(
            "sender_incomplete",
            body.GetProperty("readiness").GetProperty("missingCodes").EnumerateArray().Select(item => item.GetString()),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task AStoredServiceLevelOutsideTheListIsReadAsIsAndTheQuoteAndTheGuideSendIt()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        // Siembra de prueba de una fila anterior a la regla (no es una migración): el armador manda lo guardado.
        await ExecuteAsync(
            world.ConnectionString,
            "UPDATE coordinadora.settings SET service_level = 5 WHERE connection_id = @id",
            ("id", world.ConnectionId));

        var loaded = await world.Client.GetAsync(world.SettingsRoute, ct);
        Assert.Equal(HttpStatusCode.OK, loaded.StatusCode);
        var stored = await ReadAsync(loaded);
        Assert.Equal(5, stored.GetProperty("serviceLevel").GetInt32());
        Assert.True(stored.GetProperty("readiness").GetProperty("complete").GetBoolean());

        // Sólo se afirma el cuerpo que recibió el doble: la respuesta de Cotizador.cotizar no está verificada (V-4), así que no se mira el status.
        await world.Client.PostAsync($"{world.ShipmentRoute}/quote", null, ct);
        var quote = world.Coordinadora.Calls.Single(entry => entry.Operation == "Cotizador.cotizar");
        using var quoted = System.Text.Json.JsonDocument.Parse(quote.Body);
        var levels = quoted.RootElement.GetProperty("params").GetProperty("p").GetProperty("nivel_servicio");
        Assert.Equal([5], levels.EnumerateArray().Select(item => item.GetInt32()).ToList());

        await EnsureSuccessAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        var call = world.Coordinadora.Calls.Single(entry => entry.Operation == FakeCoordinadoraApi.CreateGuide);
        using var sent = System.Text.Json.JsonDocument.Parse(call.Body);
        var level = sent.RootElement.GetProperty("params").GetProperty("nivel_servicio");
        Assert.Equal(System.Text.Json.JsonValueKind.Number, level.ValueKind);
        Assert.Equal(5, level.GetInt32());

        var rejected = await PutAsync(world, CoordinadoraShipmentWorld.SettingsBody(await ServedCityIdAsync(world.ConnectionString), serviceLevel: 5), loaded.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.True((await rejected.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct)).GetProperty("errors").TryGetProperty("serviceLevel", out _));
    }

    [Fact]
    public async Task AnAutomaticPackagingWithProductCodeZeroSavesAndGoodsAcceptsAnyCode()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var ct = TestContext.Current.CancellationToken;
        var cityId = await ServedCityIdAsync(world.ConnectionString);

        var zeroBody = CoordinadoraShipmentWorld.SettingsBody(cityId, productCode: "0", packagingType: 0);
        using var zeroRequest = new HttpRequestMessage(HttpMethod.Put, world.SettingsRoute) { Content = JsonContent.Create(zeroBody) };
        zeroRequest.Headers.TryAddWithoutValidation("If-Match", "\"0\"");
        var zero = await world.Client.SendAsync(zeroRequest, ct);
        await ApiEvidence.WriteAsync("Coordinadora_configuracion_ubl0_producto0_200.json", zeroRequest, zeroBody, zero);
        Assert.Equal(HttpStatusCode.OK, zero.StatusCode);
        Assert.Equal("\"1\"", zero.Headers.ETag?.Tag);
        Assert.Equal("0", (await ReadAsync(zero)).GetProperty("productCode").GetString());

        // El caso con espacios (CA-2 del spec padre) queda fuera de la evidencia, que muestra el "0" exacto de la tarjeta.
        var padded = await PutAsync(world, CoordinadoraShipmentWorld.SettingsBody(cityId, productCode: " 0 ", packagingType: 0), "\"1\"");
        Assert.Equal(HttpStatusCode.OK, padded.StatusCode);
        Assert.Equal("\"2\"", padded.Headers.ETag?.Tag);
        Assert.Equal("0", (await ReadAsync(padded)).GetProperty("productCode").GetString());

        var goods = await PutAsync(world, CoordinadoraShipmentWorld.SettingsBody(cityId, productCode: "58", packagingType: 1), "\"2\"");
        Assert.Equal(HttpStatusCode.OK, goods.StatusCode);
        var read = await ReadAsync(await world.Client.GetAsync(world.SettingsRoute, ct));
        Assert.Equal("58", read.GetProperty("productCode").GetString());
        Assert.Equal(1, read.GetProperty("packagingType").GetInt32());
    }

    [Fact]
    public async Task AnAutomaticPackagingWithoutProductCodeSavesAndTheSettingsStayIncomplete()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var cityId = await ServedCityIdAsync(world.ConnectionString);

        var saved = await PutAsync(world, CoordinadoraShipmentWorld.SettingsBody(cityId, productCode: null, packagingType: 0), "\"0\"");

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await ReadAsync(saved);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, body.GetProperty("productCode").ValueKind);
        Assert.Contains(
            "sender_incomplete",
            body.GetProperty("readiness").GetProperty("missingCodes").EnumerateArray().Select(item => item.GetString()),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task AStoredAutomaticPackagingWithAnotherProductCodeIsReadAsIsAndTheGuideSendsIt()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        // Siembra de prueba de una fila anterior a la regla (no es una migración): el armador manda lo guardado.
        await ExecuteAsync(
            world.ConnectionString,
            "UPDATE coordinadora.settings SET product_code = '58' WHERE connection_id = @id",
            ("id", world.ConnectionId));

        var loaded = await world.Client.GetAsync(world.SettingsRoute, ct);
        Assert.Equal(HttpStatusCode.OK, loaded.StatusCode);
        var stored = await ReadAsync(loaded);
        Assert.Equal("58", stored.GetProperty("productCode").GetString());
        Assert.Equal(0, stored.GetProperty("packagingType").GetInt32());

        await EnsureSuccessAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        var call = world.Coordinadora.Calls.Single(entry => entry.Operation == FakeCoordinadoraApi.CreateGuide);
        using var sent = System.Text.Json.JsonDocument.Parse(call.Body);
        var guide = sent.RootElement.GetProperty("params");
        Assert.Equal(58, guide.GetProperty("codigo_producto").GetInt64());
        Assert.Equal("0", guide.GetProperty("detalle")[0].GetProperty("ubl").GetString());

        var rejected = await PutAsync(world, CoordinadoraShipmentWorld.SettingsBody(await ServedCityIdAsync(world.ConnectionString), productCode: "58", packagingType: 0), loaded.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.True((await rejected.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct)).GetProperty("errors").TryGetProperty("productCode", out _));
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

    // Host derivado sin reglas de validación: quita la primera capa para que se vea la segunda (dominio -> mapeo central).
    private static WebApplicationFactory<Program> WithoutTheSettingsValidator(QepApiFactory factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IValidator<UpdateCoordinadoraSettingsCommand>>();
            services.AddScoped<IValidator<UpdateCoordinadoraSettingsCommand>>(_ => new InlineValidator<UpdateCoordinadoraSettingsCommand>());
        }));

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
