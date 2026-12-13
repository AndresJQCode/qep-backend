using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Store.Application;
using Qep.Testing;
using static Modules.Store.IntegrationTests.StoreApiHarness;

namespace Modules.Store.IntegrationTests;

/// <summary>El pedido que crea el checkout aparece en la pantalla de pedidos con su origen. Necesitan Docker.</summary>
public sealed class StoreOrderDetailApiTests
{
    [Fact]
    public async Task TheOrdersListFiltersByStoreSource()
    {
        await using var fixture = await PublicStoreFixture.OpenAsync(configureServices: services =>
        {
            services.RemoveAll<ICaptchaVerifier>();
            services.AddSingleton<ICaptchaVerifier>(new FakeCaptchaVerifier());
        });
        var orderId = await SubmitAsync(fixture);
        using var reader = fixture.Settings.ClientFor(TenantId, "quotations.order.read");

        var store = await ListAsync(reader, "Store");
        var manual = await ListAsync(reader, "Manual");

        var item = Assert.Single(store["items"]!.AsArray())!;
        Assert.Equal(orderId, (Guid)item["id"]!);
        Assert.Equal("Store", (string)item["source"]!);
        Assert.Empty(manual["items"]!.AsArray());
    }

    [Fact]
    public async Task TheStoreOrderDetailCarriesNoStoreRequest()
    {
        // La bandeja se quitó (spec 2026-11-09): el detalle de un pedido de la tienda es el de cualquier pedido.
        await using var fixture = await PublicStoreFixture.OpenAsync(configureServices: services =>
        {
            services.RemoveAll<ICaptchaVerifier>();
            services.AddSingleton<ICaptchaVerifier>(new FakeCaptchaVerifier());
        });
        var orderId = await SubmitAsync(fixture);
        using var reader = fixture.Settings.ClientFor(TenantId, "quotations.order.read");

        var response = await reader.GetAsync(
            $"/api/v1/tenants/{TenantId}/orders/{orderId}", TestContext.Current.CancellationToken);
        var detail = (await PublicStoreFixture.JsonAsync(response)).AsObject();

        Assert.True(response.IsSuccessStatusCode, detail.ToJsonString());
        Assert.Equal("Store", (string)detail["order"]!["source"]!);
        Assert.False(detail.ContainsKey("storeRequest"));
    }

    // Spec 2026-12-13 (recoger en tienda): el detalle trae la copia del punto, y un pedido con envío no la tiene.
    [Fact]
    public async Task TheStoreOrderDetailCarriesThePickupPointCopy()
    {
        await using var fixture = await OpenPickupStoreAsync();
        var pickup = await SubmitAsync(fixture, pickupPointId: await PickupPointIdAsync(fixture));
        var home = await SubmitAsync(fixture);
        using var reader = fixture.Settings.ClientFor(TenantId, "quotations.order.read");

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/orders/{pickup}");
        var response = await reader.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("store_order_detail_pickup_point.json", request, null, response);

        var order = (await PublicStoreFixture.JsonAsync(response))["order"]!;
        Assert.True((bool)order["isStorePickup"]!);
        AssertPickupPoint(order);
        var shipped = (await DetailAsync(reader, home))["order"]!.AsObject();
        Assert.True(shipped.ContainsKey("pickupPoint"));
        Assert.Null(shipped["pickupPoint"]);
    }

    // CA-6: pasar el pedido a envío desde «Editar pedido» borra la copia.
    [Fact]
    public async Task TurningAPickupStoreOrderToDeliveryClearsThePickupPoint()
    {
        await using var fixture = await OpenPickupStoreAsync();
        var pickup = await SubmitAsync(fixture, pickupPointId: await PickupPointIdAsync(fixture));
        await StoreApiHarness.SeedCallerMembershipAsync(fixture.Settings.Factory, "Quien atiende");
        using var console = fixture.Settings.ClientFor(TenantId, "quotations.order.manage", "quotations.order.read");
        var current = await DetailAsync(console, pickup);
        var version = current["order"]!["version"]!.ToString();
        // El guardado reemplaza las líneas: se mandan las mismas y sólo cambia la entrega.
        var body = new
        {
            items = current["items"]!.AsArray()
                .Select(item => new { variantId = (Guid)item!["variantId"]!, quantity = (decimal)item["quantity"]! })
                .ToArray(),
            delivery = new { isStorePickup = false, shipping = (object?)null },
        };

        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/tenants/{TenantId}/orders/{pickup}")
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        var response = await console.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("order_edit_to_delivery_clears_pickup_point.json", request, body, response);

        var json = await PublicStoreFixture.JsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, json.ToJsonString());
        foreach (var order in new[] { json["order"]!.AsObject(), (await DetailAsync(console, pickup))["order"]!.AsObject() })
        {
            Assert.False((bool)order["isStorePickup"]!);
            Assert.True(order.ContainsKey("pickupPoint"));
            Assert.Null(order["pickupPoint"]);
        }
    }

    private static async Task<PublicStoreFixture> OpenPickupStoreAsync() =>
        await PublicStoreFixture.OpenAsync(
            (_, body) =>
            {
                body["deliveryMethods"] = new { homeDelivery = true, storePickup = true };
                body["paymentMethods"] = new { cashOnDelivery = true, transfer = false, payInStore = true };
                body["pickupPoints"] = new[]
                {
                    new
                    {
                        id = (Guid?)null,
                        name = "Bodega Centro",
                        address = "100 Biscayne Blvd",
                        country = "US",
                        departmentId = (Guid?)null,
                        cityId = (Guid?)null,
                        cityName = "Miami",
                        schedule = "Lunes a viernes 8:00 a 17:00",
                        isActive = true,
                    },
                };
            },
            configureServices: services =>
            {
                services.RemoveAll<ICaptchaVerifier>();
                services.AddSingleton<ICaptchaVerifier>(new FakeCaptchaVerifier());
            });

    private static async Task<Guid> PickupPointIdAsync(PublicStoreFixture fixture) =>
        (Guid)(await PublicStoreFixture.JsonAsync(await fixture.Settings.GetAsync()))["pickupPoints"]![0]!["id"]!;

    private static void AssertPickupPoint(JsonNode order) =>
        Assert.Equal(
            ("Bodega Centro", "100 Biscayne Blvd", "Miami", "Lunes a viernes 8:00 a 17:00"),
            ((string)order["pickupPoint"]!["name"]!, (string)order["pickupPoint"]!["address"]!,
                (string)order["pickupPoint"]!["cityName"]!, (string)order["pickupPoint"]!["schedule"]!));

    private static async Task<JsonNode> DetailAsync(HttpClient reader, Guid orderId)
    {
        var response = await reader.GetAsync(
            $"/api/v1/tenants/{TenantId}/orders/{orderId}", TestContext.Current.CancellationToken);
        var json = await PublicStoreFixture.JsonAsync(response);
        Assert.True(response.IsSuccessStatusCode, json.ToJsonString());
        return json;
    }

    // Un envío público mínimo: la primera ciudad sembrada de DIVIPOLA y un producto visible.
    private static async Task<Guid> SubmitAsync(PublicStoreFixture fixture, Guid? pickupPointId = null)
    {
        var (_, variant) = await fixture.CreateProductAsync(
            "Camiseta", pickupPointId is null ? "CAM-S" : "CAM-P", PublicStoreFixture.Prices(10_000m));
        var (department, city) = await FirstCityAsync(fixture);
        using var request = new HttpRequestMessage(HttpMethod.Post, PublicStoreFixture.Url("/order-requests"))
        {
            Content = JsonContent.Create(new
            {
                clientRequestId = Guid.CreateVersion7(),
                turnstileToken = "token",
                currency = "COP",
                paymentMethod = pickupPointId is null ? "CashOnDelivery" : "PayInStore",
                deliveryMethod = pickupPointId is null ? "HomeDelivery" : "StorePickup",
                pickupPointId,
                billing = new
                {
                    name = "Ana Pérez",
                    identificationType = "CC",
                    identificationNumber = "123456",
                    phone = "3001234567",
                    email = "ana@test.co",
                    address = "Calle 1 # 2-3",
                    country = "CO",
                    departmentId = department,
                    cityId = city,
                    cityName = (string?)null,
                },
                shipping = (object?)null,
                note = (string?)null,
                acceptsDataPolicy = true,
                lines = new[] { new { variantId = variant, quantity = 1 } },
            }),
        };
        request.Headers.Add("X-Qep-Visitor-Ip", "203.0.113.10");
        var response = await fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
        var json = await PublicStoreFixture.JsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.Created, json.ToJsonString());
        return (Guid)json["id"]!;
    }

    private static async Task<(Guid Department, Guid City)> FirstCityAsync(PublicStoreFixture fixture)
    {
        var departments = await fixture.GetJsonAsync("/geography/departments");
        foreach (var department in departments["items"]!.AsArray())
        {
            var departmentId = (Guid)department!["id"]!;
            var cities = await fixture.GetJsonAsync($"/geography/departments/{departmentId}/cities");
            if (cities["items"]!.AsArray().FirstOrDefault() is { } first)
            {
                return (departmentId, (Guid)first["id"]!);
            }
        }

        throw new InvalidOperationException("The geography seed has no city.");
    }

    private static async Task<JsonNode> ListAsync(HttpClient reader, string source)
    {
        var response = await reader.GetAsync(
            $"/api/v1/tenants/{TenantId}/orders?source={source}", TestContext.Current.CancellationToken);
        var json = await PublicStoreFixture.JsonAsync(response);
        Assert.True(response.IsSuccessStatusCode, json.ToJsonString());
        return json;
    }
}
