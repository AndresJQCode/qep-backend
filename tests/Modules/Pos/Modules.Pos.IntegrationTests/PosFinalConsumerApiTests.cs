using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Qep.Testing;
using static Modules.Pos.IntegrationTests.PosApiHarness;

namespace Modules.Pos.IntegrationTests;

/// <summary>
/// Spec 2026-12-12 (consumidor final por país de la empresa facturadora), C3, por HTTP y contra Postgres: la venta sin
/// cliente de una caja de empresa española no lleva documento y no pasa de 400 EUR. La tabla por país la cubren las
/// unitarias de <c>FinalConsumers</c> y de <c>PosSale</c>; acá sólo lo que pasa por el host real. Datos de seed: nada real
/// llega a los archivos de evidencia.
/// </summary>
public sealed class PosFinalConsumerApiTests
{
    // Una caja española: empresa ES/NIF, tenant en EUR antes de abrir (la caja congela moneda y país) y un
    // producto de 300 EUR sin impuesto: una unidad (300) pasa el tope de 400; dos (600) no.
    private static async Task<(PosWorld World, Guid CashSessionId, Guid ProductId)> ArrangeSpanishRegisterAsync(
        QepApiFactory factory, Testcontainers.PostgreSql.PostgreSqlContainer database)
    {
        var world = await PosWorld.ArrangeAsync(factory, database, country: "ES");
        await ExecuteSqlAsync(
            database, "UPDATE tenancy.tenants SET default_currency = 'EUR' WHERE id = @id", ("id", world.Tenant.TenantId));
        var product = await CreateProductAsync(
            world.Tenant.Seeder, world.Tenant.TenantId, "EU-01", "Crema EUR", 0m, null,
            new Dictionary<string, decimal> { ["EUR"] = 300m });
        var session = await world.OpenSessionAsync(world.Admin);
        Assert.Equal("EUR", session.Currency);
        return (world, session.Id, product);
    }

    private static object[] EurLine(Guid productId, decimal quantity) =>
        [new { variantId = productId, quantity, discountPercentage = 0m, expectedUnitPrice = 300m, expectedTaxPercentage = 0 }];

    [Fact]
    public async Task ASaleWithoutCustomerInASpanishRegisterHasNoDocument()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (world, sessionId, product) = await ArrangeSpanishRegisterAsync(factory, database);
        var body = PosWorld.SaleBody(Guid.CreateVersion7(), sessionId, EurLine(product, 1m), PosWorld.CashPayment(300m));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{world.Url}/sales") { Content = JsonContent.Create(body) };

        var response = await world.Admin.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
        var customer = json.GetProperty("customer");
        Assert.Equal("Consumidor final", customer.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, customer.GetProperty("identificationNumber").ValueKind);
        await ApiEvidence.WriteAsync("Pos_sale_final_consumer_es_without_document.json", request, body, response);
    }

    [Fact]
    public async Task ASaleWithoutCustomerInASpanishRegisterOverTheLimitIs422()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (world, sessionId, product) = await ArrangeSpanishRegisterAsync(factory, database);
        var body = PosWorld.SaleBody(Guid.CreateVersion7(), sessionId, EurLine(product, 2m), PosWorld.CashPayment(600m));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{world.Url}/sales") { Content = JsonContent.Create(body) };

        var response = await world.Admin.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
        Assert.Equal("pos.sale.final_consumer_over_limit", json.GetProperty("code").GetString());
        Assert.Equal(400m, json.GetProperty("limit").GetDecimal());
        Assert.Equal("EUR", json.GetProperty("currency").GetString());
        await ApiEvidence.WriteAsync("Pos_sale_final_consumer_es_over_limit.json", request, body, response);
    }
}
