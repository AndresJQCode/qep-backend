using System.Net.Http.Json;
using System.Text.Json;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Modules.Wms.Application;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Tarjeta 611, de punta a punta con los adaptadores reales de Catalog, WMS, Wholesale y Suppliers: la confirmación del mayorista usa el
/// vínculo del producto del proveedor antes que el código. Dos mayoristas que venden el mismo código quedan en dos variantes y al
/// recibirse suman a stocks separados (CA-1); un producto nuevo nace con el código elegido cuando el mayorista aprueba, no antes
/// (CA-2); sin vínculo la confirmación sigue por código y, si creó el producto, deja el vínculo (CA-6).
/// </summary>
public sealed class SupplierProductConfirmationTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // El worker de WMS que aplica el stock del host espera WorkerStartupSeconds (30 s) antes de su primera pasada.
    private static readonly TimeSpan StockTimeout = TimeSpan.FromSeconds(150);

    private QepApiFactory Factory => host.Factory;

    // CA-1: dos mayoristas venden «001»; uno se vincula a un producto propio y el otro a uno nuevo con código «001-2». Las dos
    // órdenes confirmadas quedan en variantes distintas y al recibirlas el stock de cada una suma por separado.
    [Fact]
    public async Task TwoWholesalersWithTheSameCodeEndInTwoVariantsAndSeparateStocks()
    {
        using var first = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        using var second = await LinkedPurchasesHarness.AddWholesalerAsync(Factory, first);
        var buyerTenant = first.BuyerTenant.TenantId;
        var firstSupplierVariant = await CreateVariantAsync(first.Wholesaler, first.WholesalerTenant.TenantId, "001", "Guante nitrilo M", null);
        var secondSupplierVariant = await CreateVariantAsync(second.Wholesaler, second.WholesalerTenant.TenantId, "001", "Guante nitrilo L", null);
        var own = await CreateVariantAsync(first.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        await EnsureCreatedAsync(await PostLinkAsync(
            first.Buyer, buyerTenant, new { supplierId = first.SupplierId, supplierVariantId = firstSupplierVariant, variantId = own }));
        await EnsureCreatedAsync(await PostLinkAsync(
            second.Buyer,
            buyerTenant,
            new { supplierId = second.SupplierId, supplierVariantId = secondSupplierVariant, newProduct = new { name = "Guante nitrilo L (par)", code = "001-2" } }));

        var firstOrder = await SendAndApproveAsync(first, (firstSupplierVariant, 5m));
        var secondOrder = await SendAndApproveAsync(second, (secondSupplierVariant, 3m));
        await first.ProcessEventsAsync();

        var firstConfirmed = await GetOrderAsync(first.Buyer, buyerTenant, firstOrder.Id);
        var secondConfirmed = await GetOrderAsync(second.Buyer, buyerTenant, secondOrder.Id);
        var firstLine = Assert.Single(firstConfirmed.Lines);
        var secondLine = Assert.Single(secondConfirmed.Lines);
        Assert.Equal(("Confirmed", (Guid?)own, false),(firstConfirmed.Status, firstLine.VariantId, firstLine.CreatedInCatalog));
        Assert.Equal(("Confirmed", true), (secondConfirmed.Status, secondLine.CreatedInCatalog));
        var created = secondLine.VariantId!.Value;
        Assert.NotEqual(own, created);
        Assert.Equal(
            "001-2",
            await ScalarAsync<string>(Factory, $"""SELECT code AS "Value" FROM catalog.product_variants WHERE id = {created}"""));
        Assert.Equal(
            0,
            await ScalarAsync<int>(
                Factory,
                $"""SELECT count(*)::int AS "Value" FROM catalog.product_variants WHERE tenant_id = {buyerTenant} AND code = '001'"""));

        var firstReceived = await TransitionAsync(first.Buyer, buyerTenant, firstConfirmed, "receive");
        var secondReceived = await TransitionAsync(second.Buyer, buyerTenant, secondConfirmed, "receive");
        Assert.Equal([(own, 5m)], await ReceivedLinesAsync(firstReceived.Id));
        Assert.Equal([(created, 3m)], await ReceivedLinesAsync(secondReceived.Id));

        // El stock lo aplica el worker de WMS del host: se sondea hasta que cada variante tenga lo suyo y nada más.
        var stocks = await WaitForStocksAsync(first, firstSupplierVariant, own, created);
        Assert.Equal((5m, 3m), (stocks.GetValueOrDefault(own), stocks.GetValueOrDefault(created)));
    }

    // CA-2: el producto nuevo no existe antes de aprobar y nace con el código elegido, sin precio y con el costo confirmado.
    [Fact]
    public async Task ThePendingProductIsBornWithTheChosenCodeOnApproval()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        await EnsureCreatedAsync(await PostLinkAsync(
            world.Buyer,
            buyerTenant,
            new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, newProduct = new { name = "Aceite de cocina", code = "ACE-NUEVO" } }));
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await TransitionAsync(world.Buyer, buyerTenant, draft, "send");
        Assert.Equal(0, await VariantsWithCodeAsync(buyerTenant, "ACE-NUEVO"));

        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();

        var confirmed = await GetOrderAsync(world.Buyer, buyerTenant, sent.Id);
        var line = Assert.Single(confirmed.Lines);
        Assert.True(line.CreatedInCatalog);
        var variantId = line.VariantId!.Value;
        Assert.Equal(1, await VariantsWithCodeAsync(buyerTenant, "ACE-NUEVO"));
        Assert.Equal(
            "Aceite de cocina",
            await ScalarAsync<string>(
                Factory,
                $"""
                SELECT p.name AS "Value" FROM catalog.products p
                JOIN catalog.product_variants v ON v.product_id = p.id WHERE v.id = {variantId}
                """));
        Assert.Equal(
            0, await ScalarAsync<int>(Factory, $"""SELECT count(*)::int AS "Value" FROM catalog.product_prices WHERE variant_id = {variantId}"""));
        Assert.Equal(
            PurchaseOrderMath.NetOfVat(LinkedPurchasesHarness.ListPrice, 19m),
            await ScalarAsync<decimal>(
                Factory,
                $"""SELECT amount AS "Value" FROM catalog.product_variant_costs WHERE variant_id = {variantId} AND currency = 'COP'"""));
        // El vínculo queda completo: apunta a la variante recién creada y suelta el nombre y el código elegidos.
        Assert.Equal(
            ((Guid?)variantId, (string?)null, (string?)null),
            await LinkAsync(buyerTenant, world.SupplierId, world.VariantA));
    }

    // CA-2: si otro producto tomó el código elegido entre el vínculo y la aprobación, el producto nace con el siguiente libre.
    [Fact]
    public async Task ThePendingProductGetsTheNextFreeCodeWhenTheChosenOneWasTakenMeanwhile()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        await EnsureCreatedAsync(await PostLinkAsync(
            world.Buyer,
            buyerTenant,
            new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, newProduct = new { name = "Aceite de cocina", code = "ACE-NUEVO" } }));
        var taken = await CreateVariantAsync(world.Buyer, buyerTenant, "ACE-NUEVO", "Otro aceite", null);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await TransitionAsync(world.Buyer, buyerTenant, draft, "send");

        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();

        var line = Assert.Single((await GetOrderAsync(world.Buyer, buyerTenant, sent.Id)).Lines);
        Assert.True(line.CreatedInCatalog);
        Assert.NotEqual(taken, line.VariantId);
        var createdId = line.VariantId!.Value;
        Assert.Equal(
            "ACE-NUEVO-2",
            await ScalarAsync<string>(Factory, $"""SELECT code AS "Value" FROM catalog.product_variants WHERE id = {createdId}"""));
        Assert.Equal(1, await VariantsWithCodeAsync(buyerTenant, "ACE-NUEVO"));
        Assert.Equal(
            (line.VariantId, (string?)null, (string?)null),
            await LinkAsync(buyerTenant, world.SupplierId, world.VariantA));
    }

    // CA-6: sin vínculo la confirmación sigue por código; si creó el producto, deja el vínculo.
    [Fact]
    public async Task AnUnlinkedApprovalStillWorksByCodeAndLeavesTheLink()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await TransitionAsync(world.Buyer, buyerTenant, draft, "send");

        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();

        var line = Assert.Single((await GetOrderAsync(world.Buyer, buyerTenant, sent.Id)).Lines);
        Assert.True(line.CreatedInCatalog);
        Assert.Equal("ACE-1", line.Code);
        var link = await LinkAsync(buyerTenant, world.SupplierId, world.VariantA);
        Assert.Equal((line.VariantId, (string?)null, (string?)null), link);
        Assert.Equal(
            "ACE-1",
            await ScalarAsync<string>(
                Factory,
                $"""
                SELECT supplier_code AS "Value" FROM purchases.supplier_products
                WHERE tenant_id = {buyerTenant} AND supplier_id = {world.SupplierId} AND supplier_variant_id = {world.VariantA}
                """));
    }

    // CA-6: si el producto ya existía por código (el cruce dudoso, de la rebanada 5), se usa y no se deja ningún vínculo.
    [Fact]
    public async Task AnUnlinkedApprovalThatFindsTheProductByCodeLeavesNoLink()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var own = await CreateVariantAsync(world.Buyer, buyerTenant, "ACE-1", "Aceite propio", null);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await TransitionAsync(world.Buyer, buyerTenant, draft, "send");

        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();

        var line = Assert.Single((await GetOrderAsync(world.Buyer, buyerTenant, sent.Id)).Lines);
        Assert.Equal((own, false), (line.VariantId, line.CreatedInCatalog));
        Assert.Equal(
            0,
            await ScalarAsync<int>(
                Factory,
                $"""SELECT count(*)::int AS "Value" FROM purchases.supplier_products WHERE tenant_id = {buyerTenant} AND supplier_id = {world.SupplierId}"""));
    }

    private static async Task<PurchaseOrderDetailDto> SendAndApproveAsync(
        LinkedPurchasesHarness.LinkedWorld world, params (Guid VariantId, decimal Quantity)[] lines)
    {
        var draft = await world.CreateDraftAsync(lines);
        var sent = await TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        await world.ApproveAsync(sent.Id);
        return sent;
    }

    private static async Task<HttpResponseMessage> PostLinkAsync(HttpClient client, Guid tenantId, object body) =>
        await client.PostAsJsonAsync($"/api/v1/tenants/{tenantId}/purchases/supplier-products", body, Ct);

    private static async Task EnsureCreatedAsync(HttpResponseMessage response) =>
        Assert.True(response.StatusCode == System.Net.HttpStatusCode.Created, await BodyAsync(response));

    private Task<int> VariantsWithCodeAsync(Guid tenantId, string code) =>
        ScalarAsync<int>(
            Factory,
            $"""SELECT count(*)::int AS "Value" FROM catalog.product_variants WHERE tenant_id = {tenantId} AND code = {code}""");

    // La variante propia y lo que el vínculo guardó de un producto por crear: nulos cuando ya está vinculado.
    private async Task<(Guid? VariantId, string? NewName, string? NewCode)> LinkAsync(Guid tenantId, Guid supplierId, Guid supplierVariantId)
    {
        var rows = await RowsAsync<LinkRow>(
            Factory,
            $"""
            SELECT variant_id AS "VariantId", new_product_name AS "NewName", new_product_code AS "NewCode"
            FROM purchases.supplier_products
            WHERE tenant_id = {tenantId} AND supplier_id = {supplierId} AND supplier_variant_id = {supplierVariantId}
            """);
        var row = Assert.Single(rows);
        return (row.VariantId, row.NewName, row.NewCode);
    }

    private sealed record LinkRow(Guid? VariantId, string? NewName, string? NewCode);

    // Las líneas del evento de recepción de esa orden, tal como las consume el WMS.
    private async Task<(Guid VariantId, decimal Quantity)[]> ReceivedLinesAsync(Guid orderId)
    {
        var payload = await ScalarAsync<string>(
            Factory,
            $"""
            SELECT payload::text AS "Value" FROM platform.outbox_messages
            WHERE event_name = 'purchases.order.received.v1' AND correlation_id = {orderId.ToString("D")}
            """);
        var received = JsonSerializer.Deserialize<PurchaseOrderReceivedEvent>(payload)!;
        return [.. received.lines.Select(line => (line.variantId!.Value, line.quantity))];
    }

    // El existente propio de cada variante, leído por donde lo lee quien vincula: los candidatos con wms.stock.read.
    private async Task<Dictionary<Guid, decimal>> WaitForStocksAsync(
        LinkedPurchasesHarness.LinkedWorld world, Guid supplierVariantId, params Guid[] variantIds)
    {
        using var reader = CreateClient(
            Factory, world.BuyerTenant.SubjectId, world.BuyerTenant.TenantId, PurchasesPermissions.OrderManage, WmsPermissions.StockRead);
        var url = $"/api/v1/tenants/{world.BuyerTenant.TenantId}/purchases/suppliers/{world.SupplierId}/link-candidates"
            + $"?supplierVariantId={supplierVariantId}&search={Uri.EscapeDataString("Guante nitrilo")}";
        var deadline = DateTimeOffset.UtcNow + StockTimeout;
        Dictionary<Guid, decimal> stocks;
        do
        {
            var result = (await reader.GetFromJsonAsync<LinkCandidatesDto>(url, Ct))!;
            stocks = result.Items
                .Where(item => variantIds.Contains(item.VariantId))
                .ToDictionary(item => item.VariantId, item => item.Stock ?? 0m);
            if (variantIds.All(id => stocks.TryGetValue(id, out var stock) && stock > 0m) || DateTimeOffset.UtcNow >= deadline)
            {
                return stocks;
            }

            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        }
        while (true);
    }
}
