using System.Net;
using System.Text.Json;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.AdjustmentTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// Spec 2026-12-11: <c>DELETE /catalog/products/{productId}</c> de un producto que WMS usa responde 409
/// <c>catalog.product.in_use</c> y no toca nada. El adaptador es el real contra el esquema migrado; el uso de WMS se siembra por la
/// API del harness. Vive en este proyecto porque es el que tiene el harness de WMS (workers y estado propios, un host por prueba).
/// </summary>
public sealed class ProductDeletionWmsGuardApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string ProductUrl(Guid productId) => $"/api/v1/tenants/{TenantId}/catalog/products/{productId}";

    private static HttpClient CatalogClient(QepApiFactory factory) =>
        CreateClient(factory, SubjectId, TenantId, "catalog.product.manage", "catalog.product.read");

    private static async Task<long> VersionAsync(HttpClient catalog, Guid productId)
    {
        var response = await catalog.GetAsync(ProductUrl(productId), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await BodyAsync(response));
        return body.RootElement.GetProperty("version").GetInt64();
    }

    // El producto y su variante por defecto comparten el Guid (WmsApiHarness.CreateVariantAsync).
    private static HttpRequestMessage DeleteRequest(Guid productId, long version)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, ProductUrl(productId));
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        request.Headers.Add("X-Qep-Client", "web");
        return request;
    }

    private static async Task<IReadOnlyList<string>> OutboxPayloadsAsync(PostgreSqlContainer database, string eventName)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT payload::text FROM platform.outbox_messages WHERE event_name = @name ORDER BY occurred_at", connection);
        command.Parameters.AddWithValue("name", eventName);
        var payloads = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            payloads.Add(reader.GetString(0));
        }

        return payloads;
    }

    private static async Task<bool> HasDeletedAuditAsync(PostgreSqlContainer database, Guid productId) =>
        (await OutboxPayloadsAsync(database, "platform.audit.recorded.v1"))
            .Select(json => JsonDocument.Parse(json).RootElement)
            .Any(payload => payload.GetProperty("action").GetString() == "catalog.product.deleted"
                && payload.GetProperty("resourceId").GetString() == productId.ToString());

    [Fact]
    public async Task DeletingAProductWithAWmsMovementIs409AndTouchesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await PostedAsync(s.Manager, s, s.BinA, 2m);
        using var catalog = CatalogClient(factory);
        var version = await VersionAsync(catalog, s.VariantId);

        using var request = DeleteRequest(s.VariantId, version);
        var response = await catalog.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("catalog.product.in_use", await CodeOfAsync(response));
        Assert.Equal(version, await VersionAsync(catalog, s.VariantId));
        Assert.Empty(await OutboxPayloadsAsync(database, "catalog.product.images-released.v1"));
        Assert.False(await HasDeletedAuditAsync(database, s.VariantId));

        await ApiEvidence.WriteAsync("delete_product_in_wms_returns_409.json", request, null, response);
    }

    [Fact]
    public async Task DeletingAProductWhoseOnlyWmsUseIsAnOpenAdjustmentIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var proposed = await CreateVariantAsync(factory, "V-PROPOSED", null, [12]);
        await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, proposed, 3m)]));
        using var catalog = CatalogClient(factory);

        var response = await catalog.SendAsync(DeleteRequest(proposed, await VersionAsync(catalog, proposed)), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("catalog.product.in_use", await CodeOfAsync(response));
        Assert.Equal(HttpStatusCode.OK, (await catalog.GetAsync(ProductUrl(proposed), Ct)).StatusCode);
    }

    [Fact]
    public async Task DeletingAProductWhoseOnlyWmsUseIsALotIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var lotted = await CreateVariantAsync(factory, "V-LOT", null, [12]);
        await CreateLotAsync(factory, s, lotted, "LOT-1");
        using var catalog = CatalogClient(factory);

        var response = await catalog.SendAsync(DeleteRequest(lotted, await VersionAsync(catalog, lotted)), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("catalog.product.in_use", await CodeOfAsync(response));
        Assert.Equal(HttpStatusCode.OK, (await catalog.GetAsync(ProductUrl(lotted), Ct)).StatusCode);
    }

    // Un ajuste rechazado no escribe nada en el ledger: no cuenta como uso y el producto se borra como siempre.
    [Fact]
    public async Task DeletingAProductWithARejectedAdjustmentOnlyIs204()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var rejectedVariant = await CreateVariantAsync(factory, "V-REJECTED", null, [12]);
        var rejected = await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, rejectedVariant, 3m)]));
        var rejection = await ActionRawAsync(s.Manager, rejected.Id, "reject", new { version = rejected.Version, note = "no" });
        Assert.Equal(HttpStatusCode.OK, rejection.StatusCode);
        using var catalog = CatalogClient(factory);

        var response = await catalog.SendAsync(DeleteRequest(rejectedVariant, await VersionAsync(catalog, rejectedVariant)), Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await catalog.GetAsync(ProductUrl(rejectedVariant), Ct)).StatusCode);
        // Control de las aserciones negativas de arriba: cuando sí borra, la auditoría queda en el outbox.
        Assert.True(await HasDeletedAuditAsync(database, rejectedVariant));
    }
}
