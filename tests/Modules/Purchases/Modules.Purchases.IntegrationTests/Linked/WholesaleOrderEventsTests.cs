using System.Net.Http.Json;
using System.Text.Json;
using Modules.Purchases.Domain;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Mayorista fase 3: los eventos de vuelta. El mayorista aprueba (tal cual o con cambios) o anula; Compras los consume con su
/// inbox, confirma o cancela la orden y crea en el catálogo propio lo que falte, en la misma transacción.
/// </summary>
public sealed class WholesaleOrderEventsTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private PurchasesApiHarness.QepApiFactory Factory => host.Factory;

    // El payload lleva todas las líneas finales, en camelCase; la que agregó el mayorista sin línea de origen.
    [Fact]
    public async Task ApprovedPayloadCarriesEveryFinalLineInCamelCase()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        var orderId = await world.WholesaleOrderIdAsync(sent.Id);
        await world.EditWholesaleOrderAsync(orderId, (world.VariantA, 2m, null), (world.VariantB, 1m, null));

        await world.ApproveAsync(sent.Id);
        var payload = await world.ApprovedPayloadAsync(orderId);

        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        Assert.Equal(
            (world.BuyerTenant.TenantId, sent.Id, "COP"),
            (root.GetProperty("buyerTenantId").GetGuid(), root.GetProperty("purchaseOrderId").GetGuid(), root.GetProperty("currency").GetString()));
        var lines = root.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(2, lines.Count);
        var original = lines.Single(line => line.GetProperty("variantId").GetGuid() == world.VariantA);
        var added = lines.Single(line => line.GetProperty("variantId").GetGuid() == world.VariantB);
        Assert.Equal(Assert.Single(sent.Lines).Id, original.GetProperty("sourcePurchaseOrderLineId").GetGuid());
        Assert.Equal(JsonValueKind.Null, added.GetProperty("sourcePurchaseOrderLineId").ValueKind);
        Assert.Equal(("JAB-2", LinkedPurchasesHarness.ListPrice, 19m), (added.GetProperty("code").GetString(), added.GetProperty("unitPrice").GetDecimal(), added.GetProperty("taxPercentage").GetDecimal()));
    }

    // Cantidad y precio cambiados, una línea quitada y una agregada: la orden vuelve confirmada con cambios, línea por línea.
    [Fact]
    public async Task ApprovedWithChangesComesBackAsConfirmedWithChanges()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m), (world.VariantB, 1m));
        var sent = await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        var orderId = await world.WholesaleOrderIdAsync(sent.Id);
        await world.EditWholesaleOrderAsync(orderId, (world.VariantA, 3m, 8000m), (world.VariantC, 4m, null));

        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();
        var confirmed = await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, sent.Id);

        Assert.Equal(("Confirmed", true), (confirmed.Status, confirmed.ConfirmedWithChanges));
        var a = confirmed.Lines.Single(line => line.Code == "ACE-1");
        var b = confirmed.Lines.Single(line => line.Code == "JAB-2");
        var c = confirmed.Lines.Single(line => line.Code == "SAL-3");
        Assert.Equal(("Changed", 3m, PurchaseOrderMath.NetOfVat(8000m, 19m)), (a.LineStatus, a.ConfirmedQuantity!.Value, a.ConfirmedUnitCost!.Value));
        Assert.Equal(("Rejected", 0m), (b.LineStatus, b.ConfirmedQuantity!.Value));
        Assert.Equal(("Added", (decimal?)null, 4m), (c.LineStatus, c.Quantity, c.ConfirmedQuantity!.Value));
        // Tarjeta 613: «productos creados» sólo cuenta los que nacen de un vínculo; aquí ninguna línea tenía uno.
        Assert.Equal(new Application.PurchaseOrderChangesDto(1, 1, 1, 0), confirmed.Changes);
        Assert.Equal("El mayorista", confirmed.History[^1].ActorName);
    }

    // Tarjeta 941: el distribuidor lee por qué cambió o quitó el mayorista cada línea.
    [Fact]
    public async Task TheDistributorReadsWhyEachLineChanged()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m), (world.VariantB, 1m));
        var sent = await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        var orderId = await world.WholesaleOrderIdAsync(sent.Id);
        await world.EditWholesaleOrderAsync(
            orderId,
            [(world.VariantA, "Venía en caja de 3"), (world.VariantB, "Descontinuado")],
            (world.VariantA, 3m, null), (world.VariantC, 4m, null));

        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();
        var confirmed = await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, sent.Id);

        var a = confirmed.Lines.Single(line => line.Code == "ACE-1");
        var b = confirmed.Lines.Single(line => line.Code == "JAB-2");
        var c = confirmed.Lines.Single(line => line.Code == "SAL-3");
        Assert.Equal(("Changed", "Venía en caja de 3"), (a.LineStatus, a.ChangeReason));
        Assert.Equal(("Rejected", "Descontinuado"), (b.LineStatus, b.ChangeReason));
        Assert.Equal(("Added", (string?)null), (c.LineStatus, c.ChangeReason));
    }

    // Tarjeta 941: quitar y volver a agregar la misma línea confirma la original, no una rechazada y otra agregada.
    [Fact]
    public async Task ALineRemovedAndAddedBackConfirmsTheOriginalLine()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m), (world.VariantB, 1m));
        var sent = await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        var orderId = await world.WholesaleOrderIdAsync(sent.Id);
        await world.EditWholesaleOrderAsync(orderId, [(world.VariantB, "Descontinuado")], (world.VariantA, 2m, null));
        await world.EditWholesaleOrderAsync(orderId, (world.VariantA, 2m, null), (world.VariantB, 1m, null));

        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();
        var confirmed = await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, sent.Id);

        var b = confirmed.Lines.Single(line => line.Code == "JAB-2");
        Assert.Equal(("Unchanged", (string?)null), (b.LineStatus, b.ChangeReason));
        Assert.DoesNotContain(confirmed.Lines, line => line.LineStatus == "Added");
    }

    [Fact]
    public async Task MissingProductsAreCreatedWithCostAndNoPrice()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        await world.LinkNewProductAsync(world.VariantA, "Aceite", "ACE-1");
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");

        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();
        var confirmed = await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, sent.Id);

        var line = Assert.Single(confirmed.Lines);
        Assert.True(line.CreatedInCatalog);
        var variantId = line.VariantId!.Value;
        var prices = await PurchasesApiHarness.ScalarAsync<int>(
            Factory, $"""SELECT count(*)::int AS "Value" FROM catalog.product_prices WHERE variant_id = {variantId}""");
        var cost = await PurchasesApiHarness.ScalarAsync<decimal>(
            Factory, $"""SELECT amount AS "Value" FROM catalog.product_variant_costs WHERE variant_id = {variantId} AND currency = 'COP'""");
        var source = await PurchasesApiHarness.RowsAsync<string>(
            Factory,
            $"""
            SELECT p.external_source AS "Value" FROM catalog.products p
            JOIN catalog.product_variants v ON v.product_id = p.id
            WHERE v.id = {variantId} AND v.tenant_id = {world.BuyerTenant.TenantId} AND v.code = 'ACE-1' AND p.external_source IS NOT NULL
            """);
        Assert.Equal(0, prices);
        Assert.Equal(PurchaseOrderMath.NetOfVat(LinkedPurchasesHarness.ListPrice, 19m), cost);
        Assert.Empty(source);
    }

    // Review Focus 4: un producto propio vinculado se usa y no se toca: misma fila y misma versión.
    [Fact]
    public async Task ExistingProductsStayByteForByte()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var own = await PurchasesApiHarness.CreateVariantAsync(world.Buyer, world.BuyerTenant.TenantId, "ACE-1", "Aceite propio", null);
        await world.LinkOwnProductAsync(world.VariantA, own);
        var before = await world.ProductRowAsync(own);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");

        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();
        var confirmed = await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, sent.Id);

        var line = Assert.Single(confirmed.Lines);
        Assert.Equal((own, false), (line.VariantId!.Value, line.CreatedInCatalog));
        Assert.Equal(before, await world.ProductRowAsync(own));
    }

    // Spec 2026-12-17 rama 1 (R2/R6/R7): la migración agrega las columnas con 0 (una orden aprobada sin envío ni retenciones
    // queda en cero y sin desglose) y el detalle lee de la tabla hija el desglose que guarda la aprobación.
    [Fact]
    public async Task TheApprovalPhotoColumnsDefaultToZeroAndTheWithholdingBreakdownReachesTheDetail()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var sent = await PurchasesApiHarness.TransitionAsync(
            world.Buyer, world.BuyerTenant.TenantId, await world.CreateDraftAsync((world.VariantA, 2m)), "send");
        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();

        var zeros = await PurchasesApiHarness.ScalarAsync<string>(
            Factory,
            $"""
            SELECT freight_subtotal::text || '|' || freight_tax_amount::text || '|' || vat_surplus::text || '|' || retention_amount::text AS "Value"
            FROM purchases.purchase_orders WHERE id = {sent.Id}
            """);
        Assert.Equal("0.00|0.00|false|0.00", zeros);
        var withoutPhoto = await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, sent.Id);
        Assert.Null(withoutPhoto.Totals!.NetTotal);
        Assert.Null(withoutPhoto.Totals.Withholdings);

        await PurchasesApiHarness.ExecuteAsync(
            Factory,
            $"""
            UPDATE purchases.purchase_orders
            SET freight_subtotal = 8403.36, freight_tax_amount = 1596.64, retention_amount = 1470.59
            WHERE id = {sent.Id}
            """);
        await PurchasesApiHarness.ExecuteAsync(
            Factory,
            $"""
            INSERT INTO purchases.purchase_order_withholdings (order_id, sequence, name, tax_rate_percent, base, amount)
            VALUES ({sent.Id}, 0, 'Retefuente', 2.5, 58823.53, 1470.59)
            """);
        var withPhoto = await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, sent.Id);

        var totals = withPhoto.Totals!;
        Assert.Equal((8403.36m, 1596.64m, 1470.59m), (totals.FreightSubtotal, totals.FreightTax, totals.RetentionAmount));
        Assert.Equal(totals.Total - 1470.59m, totals.NetTotal);
        var withholding = Assert.Single(totals.Withholdings!);
        Assert.Equal(("Retefuente", 2.5m, 58823.53m, 1470.59m), (withholding.Name, withholding.RatePercent, withholding.Base, withholding.Amount));
    }

    // D-21: la anulación del mayorista cancela la orden salvo si ya se recibió.
    [Fact]
    public async Task WholesalerCancelAfterApprovalCancelsUnlessReceived()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var toCancel = await PurchasesApiHarness.TransitionAsync(
            world.Buyer, world.BuyerTenant.TenantId, await world.CreateDraftAsync((world.VariantA, 2m)), "send");
        // Tarjeta 613: sólo se recibe una orden con todas sus líneas vinculadas.
        await world.LinkNewProductAsync(world.VariantB, "Jabón", "JAB-2");
        var toReceive = await PurchasesApiHarness.TransitionAsync(
            world.Buyer, world.BuyerTenant.TenantId, await world.CreateDraftAsync((world.VariantB, 1m)), "send");
        await world.ApproveAsync(toCancel.Id);
        await world.ApproveAsync(toReceive.Id);
        await world.ProcessEventsAsync();
        var confirmed = await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, toReceive.Id);
        await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, confirmed, "receive");

        await world.CancelWholesaleOrderAsync(await world.WholesaleOrderIdAsync(toCancel.Id));
        await world.CancelWholesaleOrderAsync(await world.WholesaleOrderIdAsync(toReceive.Id));
        await world.ProcessEventsAsync();

        Assert.Equal("Cancelled", (await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, toCancel.Id)).Status);
        Assert.Equal("Received", (await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, toReceive.Id)).Status);
    }

    // Ruling X8b: la orden sigue en borrador porque el envío no terminó de guardarse. No se marca: vuelve tras la espera de la curva
    // (5 s el primer intento), no cuando venza el reclamo largo.
    [Fact]
    public async Task ACancellationForAnUnsentDraftIsRetriedWithTheCurveAndChangesNothing()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var messageId = Guid.CreateVersion7();
        var payload = JsonSerializer.Serialize(new
        {
            tenantId = world.WholesalerTenant.TenantId,
            orderId = Guid.CreateVersion7(),
            buyerTenantId = world.BuyerTenant.TenantId,
            purchaseOrderId = draft.Id,
        });
        await PurchasesApiHarness.ExecuteAsync(
            Factory,
            $"""
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES ({messageId}, 'quotations.order.wholesale-cancelled.v1', CAST({payload} AS jsonb), {draft.Id.ToString("D")}, now(), 0)
            """);
        var before = DateTimeOffset.UtcNow;

        await world.ProcessEventsAsync();

        var row = await WmsInboundClosedConsumerTests.InboxRowAsync(Factory, "purchases.wholesale-order-events", messageId);
        Assert.Null(row.ProcessedAt);
        Assert.Equal(1, row.Attempts);
        Assert.InRange(row.ClaimedUntil!.Value, before.AddSeconds(4), DateTimeOffset.UtcNow.AddSeconds(6));
        var order = await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, draft.Id);
        Assert.Equal(("Draft", draft.Version), (order.Status, order.Version));

        await world.ProcessEventsAsync();

        Assert.Equal(1, (await WmsInboundClosedConsumerTests.InboxRowAsync(Factory, "purchases.wholesale-order-events", messageId)).Attempts);
    }

    // Tarjeta 943 (CA-1): el evento sale en la misma transacción que la confirmación y una sola vez, aunque la aprobación se repita.
    [Fact]
    public async Task ApprovingAnOrderLeavesOneConfirmationEventEvenIfTheApprovalIsRepeated()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        var orderId = await world.WholesaleOrderIdAsync(sent.Id);
        await world.EditWholesaleOrderAsync(orderId, (world.VariantA, 3m, null));
        await world.ApproveAsync(sent.Id);
        var approval = await world.ApprovedPayloadAsync(orderId);

        await world.ProcessEventsAsync();

        var payload = Assert.Single(await ConfirmationsOfAsync(sent.Id));
        using var document = JsonDocument.Parse(payload);
        Assert.True(document.RootElement.GetProperty("withChanges").GetBoolean());
        Assert.Equal(world.BuyerTenant.MemberId, document.RootElement.GetProperty("createdByMemberId").GetGuid());

        var repeatedId = Guid.CreateVersion7();
        await PurchasesApiHarness.ExecuteAsync(
            Factory,
            $"""
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES ({repeatedId}, 'quotations.order.wholesale-approved.v1', CAST({approval} AS jsonb), {sent.Id.ToString("D")}, now(), 0)
            """);
        await world.ProcessEventsAsync();

        Assert.NotNull((await WmsInboundClosedConsumerTests.InboxRowAsync(Factory, "purchases.wholesale-order-events", repeatedId)).ProcessedAt);
        Assert.Single(await ConfirmationsOfAsync(sent.Id));
    }

    // Tarjeta 943: el recorrido completo. Este host corre los workers de Notifications, así que la entrada llega sola.
    [Fact]
    public async Task TheCreatorReadsInTheBellThatTheOrderWasApprovedWithChanges()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m), (world.VariantB, 1m));
        var sent = await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        var orderId = await world.WholesaleOrderIdAsync(sent.Id);
        await world.EditWholesaleOrderAsync(orderId, (world.VariantA, 2m, null));
        await world.ApproveAsync(sent.Id);

        await world.ProcessEventsAsync();
        var confirmed = await PurchasesApiHarness.GetOrderAsync(world.Buyer, world.BuyerTenant.TenantId, sent.Id);

        var data = (await WaitForApprovedNoticeAsync(world.Buyer, world.BuyerTenant.TenantId)).GetProperty("data");
        Assert.Equal(sent.Id, data.GetProperty("purchaseOrderId").GetGuid());
        Assert.Equal(confirmed.Number, data.GetProperty("purchaseOrderNumber").GetString());
        Assert.Equal(confirmed.Supplier.Name, data.GetProperty("supplierName").GetString());
        Assert.True(data.GetProperty("withChanges").GetBoolean());
        Assert.DoesNotContain(
            await BellAsync(world.Wholesaler, world.WholesalerTenant.TenantId),
            entry => entry.GetProperty("kind").GetString() == "WholesaleOrderApproved");
        // CA-5: sólo la campana reclama el evento; ningún worker de correo.
        var consumers = await PurchasesApiHarness.RowsAsync<string>(
            Factory,
            $"""
            SELECT i.consumer AS "Value" FROM notifications.inbox_messages i
            JOIN platform.outbox_messages o ON o.id = i.message_id
            WHERE o.event_name = 'purchases.order.wholesale-confirmed.v1' AND o.correlation_id = {sent.Id.ToString("D")}
            """);
        Assert.Equal("notifications.in-app.purchases", Assert.Single(consumers));
    }

    private static async Task<IReadOnlyList<JsonElement>> BellAsync(HttpClient client, Guid tenantId)
    {
        var page = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/tenants/{tenantId}/notifications", TestContext.Current.CancellationToken);
        return [.. page.GetProperty("items").EnumerateArray()];
    }

    private static async Task<JsonElement> WaitForApprovedNoticeAsync(HttpClient client, Guid tenantId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            var entry = (await BellAsync(client, tenantId))
                .SingleOrDefault(candidate => candidate.GetProperty("kind").GetString() == "WholesaleOrderApproved");
            if (entry.ValueKind == JsonValueKind.Object)
            {
                return entry;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, "The bell did not get the approved order notice in 30 seconds.");
            await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
        }
    }

    private async Task<IReadOnlyList<string>> ConfirmationsOfAsync(Guid purchaseOrderId) =>
        await PurchasesApiHarness.RowsAsync<string>(
            Factory,
            $"""
            SELECT payload::text AS "Value" FROM platform.outbox_messages
            WHERE event_name = 'purchases.order.wholesale-confirmed.v1' AND correlation_id = {purchaseOrderId.ToString("D")}
            """);
}
