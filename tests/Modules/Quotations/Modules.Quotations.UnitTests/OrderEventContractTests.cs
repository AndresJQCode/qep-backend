using System.Text.Json;
using BuildingBlocks.Domain.Catalog;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El contrato de los eventos de pedido que consumen Pipeline (<c>QuotationEventPayloads</c>), Shopify
/// (<c>QuotationOrderEventPayloads</c>), Compras (<c>WholesaleOrderEventPayloads</c>) y el inventario básico del WMS. Cada prueba
/// serializa el payload con el publicador real y fija <b>los campos viejos con su nombre exacto</b> (ninguno se renombra ni se
/// quita: los lectores los toman por nombre) además de los nuevos, que sólo se agregan al final.
/// </summary>
public sealed class OrderEventContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly MemberId Advisor = new(Guid.CreateVersion7());

    private readonly QuotationsDbContext _context = new QuotationsDbContextFactory().CreateDbContext([]);

    private QuotationLifecycleEventPublisher Publisher() => new(_context);

    private JsonElement Single(string eventName)
    {
        var message = Assert.Single(_context.Outbox.Local, candidate => candidate.EventName == eventName);
        return JsonDocument.Parse(message.PayloadJson).RootElement.Clone();
    }

    private static Order ManualOrder(params OrderLineInput[] lines) =>
        Order.CreateManual(
            OrderId.New(),
            TenantId,
            "PED-2026-0001",
            new OrderHeader(Guid.CreateVersion7(), Advisor, "COP", null, IsRetail: false, null, false, []),
            QuotationParties.Empty,
            OrderBuilders.BillingAccount,
            ShippingDetails.None,
            lines,
            notes: null,
            Advisor,
            [],
            Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime));

    private static OrderLineInput PhysicalLine(decimal quantity = 2m) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), quantity, 119_000m, 0m, 19);

    private static Order ApprovedWholesaleOrder(out Guid sourceLineId)
    {
        sourceLineId = Guid.CreateVersion7();
        var order = WholesaleOrderFixtures.Wholesale(
            WholesaleOrderFixtures.Line(Guid.CreateVersion7(), 4m, 10_000m, sourceLineId));
        order.ApproveWholesale(WholesaleOrderFixtures.Advisor, WholesaleOrderFixtures.Now);
        return order;
    }

    // El inventario del WMS lee estos eventos por nombre de campo: si un publicador renombra uno, esta prueba falla y no el consumidor
    // en producción. Se parsea el payload REAL del publicador con el lector de Wms.
    [Fact]
    public void EveryOrderEventParsesWithTheWmsReader()
    {
        var order = ManualOrder(PhysicalLine(2m), PhysicalLine(5m));
        var publisher = Publisher();
        publisher.PublishOrderCreated(order, Now);
        publisher.PublishOrderEdited(order, Now);
        publisher.PublishOrderPrepared(order, OrderEventOrigins.Manual, Now);
        publisher.PublishOrderUnprepared(order, Now);
        publisher.PublishOrderArchived(order, Now);
        publisher.PublishOrderUnarchived(order, Now);
        publisher.PublishOrderCancelled(order, fromPlatform: true, Now);
        var approved = ApprovedWholesaleOrder(out _);
        publisher.PublishWholesaleApproved(approved, Now);

        var expectedLines = order.Items.OrderBy(item => item.Position).Select(item => (item.Id.Value, (Guid?)item.VariantId, item.Quantity)).ToArray();
        var seen = new HashSet<InventoryEventKind>();
        foreach (var message in _context.Outbox.Local.Where(candidate => InventoryEventPayloads.EventNames.Contains(candidate.EventName)))
        {
            Assert.True(
                InventoryEventPayloads.TryParse(message.EventName, message.PayloadJson, out var parsed),
                $"{message.EventName} no lo lee el consumidor de inventario: {message.PayloadJson}");
            seen.Add(parsed.Kind);
            Assert.Equal(InventoryDocumentTypes.Order, parsed.DocumentType);
            var source = parsed.Kind == InventoryEventKind.OrderWholesaleApproved ? approved : order;
            Assert.Equal((source.TenantId, source.Id.Value, source.Version), (parsed.TenantId, parsed.DocumentId, parsed.Version));
            Assert.Equal(Now, parsed.OccurredAt);
            switch (parsed.Kind)
            {
                case InventoryEventKind.OrderCreated or InventoryEventKind.OrderEdited or InventoryEventKind.OrderPrepared or InventoryEventKind.OrderArchived:
                    Assert.Equal(expectedLines, parsed.Lines.Select(line => (line.LineId, line.VariantId, line.Quantity)).ToArray());
                    Assert.All(parsed.Lines, line => Assert.Equal(BuildingBlocks.Domain.Catalog.ProductKind.Physical, line.Kind));
                    break;
                case InventoryEventKind.OrderWholesaleApproved:
                    Assert.NotEmpty(parsed.Lines);
                    break;
            }

            if (parsed.Kind == InventoryEventKind.OrderPrepared)
            {
                Assert.Equal(OrderEventOrigins.Manual, parsed.Origin);
            }

            if (parsed.Kind == InventoryEventKind.OrderCancelled)
            {
                Assert.True(parsed.FromPlatform);
            }
        }

        Assert.Equal(
            [
                InventoryEventKind.OrderCreated, InventoryEventKind.OrderWholesaleApproved, InventoryEventKind.OrderEdited, InventoryEventKind.OrderPrepared,
                InventoryEventKind.OrderUnprepared, InventoryEventKind.OrderCancelled, InventoryEventKind.OrderArchived, InventoryEventKind.OrderUnarchived,
            ],
            seen.Order().ToArray());
    }

    // Tarjeta 606: el payload del borrado es contrato con Pipeline y con el WMS. Sin número, cliente ni total.
    [Fact]
    public void TheDeletedOrderPayloadCarriesOnlyItsIdentityAndVersion()
    {
        var manual = ManualOrder(PhysicalLine());
        manual.Delete(Now);
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", Guid.CreateVersion7(), Advisor, new DateOnly(2027, 1, 31), "Transferencia",
            null, QuotationParties.Empty, OrderBuilders.BillingAccount, "COP", customerVatSurplus: false, [], MunicipalContext.None,
            Advisor, Now);
        quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 119_000m, 0m, 19, Advisor, Now);
        quotation.ConvertToOrder(Advisor, Now, QuotationProductSnapshot.None);
        var fromQuotation = Order.FromQuotation(
            OrderId.New(), TenantId, "PED-2026-0002", quotation, null, Advisor, [], Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime));
        fromQuotation.Delete(Now);
        var publisher = Publisher();

        publisher.PublishOrderDeleted(manual, Now);
        publisher.PublishOrderDeleted(fromQuotation, Now);

        var payloads = _context.Outbox.Local
            .Where(candidate => candidate.EventName == "quotations.order.deleted.v1")
            .ToDictionary(
                message => Guid.Parse(message.CorrelationId), message => JsonDocument.Parse(message.PayloadJson).RootElement.Clone());
        Assert.Equal(2, payloads.Count);
        foreach (var order in new[] { manual, fromQuotation })
        {
            var payload = payloads[order.Id.Value];
            Assert.Equal(
                ["occurredAt", "orderId", "quotationId", "tenantId", "version"],
                payload.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Equal(TenantId, payload.GetProperty("tenantId").GetGuid());
            Assert.Equal(order.Id.Value, payload.GetProperty("orderId").GetGuid());
            Assert.Equal(2, payload.GetProperty("version").GetInt64());
            Assert.Equal(Now, payload.GetProperty("occurredAt").GetDateTimeOffset());
        }

        Assert.Equal(JsonValueKind.Null, payloads[manual.Id.Value].GetProperty("quotationId").ValueKind);
        Assert.Equal(quotation.Id.Value, payloads[fromQuotation.Id.Value].GetProperty("quotationId").GetGuid());
    }

    // Tarjeta 606: el inventario básico lee el borrado como una anulación, con la versión que dejó Delete.
    [Fact]
    public void TheDeletedOrderEventIsReadByTheInventoryAsACancellation()
    {
        var order = ManualOrder(PhysicalLine());
        order.Delete(Now);

        Publisher().PublishOrderDeleted(order, Now);

        var message = Assert.Single(_context.Outbox.Local, candidate => candidate.EventName == "quotations.order.deleted.v1");
        Assert.True(InventoryEventPayloads.TryParse(message.EventName, message.PayloadJson, out var parsed), message.PayloadJson);
        Assert.Equal(
            (InventoryEventKind.OrderCancelled, InventoryDocumentTypes.Order, order.TenantId, order.Id.Value, 2L, Now),
            (parsed.Kind, parsed.DocumentType, parsed.TenantId, parsed.DocumentId, parsed.Version, parsed.OccurredAt));
        Assert.Empty(parsed.Lines);
    }

    [Fact]
    public void CreatedKeepsItsFieldsAndAddsVersionAndLines()
    {
        var order = ManualOrder(PhysicalLine(2m), PhysicalLine(5m));

        Publisher().PublishOrderCreated(order, Now);

        var payload = Single("quotations.order.created.v1");
        // Los que ya leía Pipeline, por nombre.
        Assert.Equal(order.TenantId, payload.GetProperty("tenantId").GetGuid());
        Assert.Equal(order.Id.Value, payload.GetProperty("orderId").GetGuid());
        Assert.Equal(order.OrderNumber, payload.GetProperty("orderNumber").GetString());
        Assert.Equal(order.ClientId, payload.GetProperty("clientId").GetGuid());
        Assert.Equal(order.AdvisorId.Value, payload.GetProperty("advisorMemberId").GetGuid());
        Assert.Equal(order.Total, payload.GetProperty("total").GetDecimal());
        Assert.Equal("COP", payload.GetProperty("currency").GetString());
        Assert.Equal(order.Source.ToString(), payload.GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("quotationId").ValueKind);
        Assert.Equal(Now, payload.GetProperty("occurredAt").GetDateTimeOffset());
        // Los nuevos.
        Assert.Equal(order.Version, payload.GetProperty("version").GetInt64());
        Assert.False(payload.GetProperty("awaitingWholesaleApproval").GetBoolean());
        var lines = payload.GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal(
            order.Items.OrderBy(item => item.Position).Select(item => (item.Id.Value, item.VariantId, item.Quantity)).ToArray(),
            lines.Select(line => (line.GetProperty("lineId").GetGuid(), line.GetProperty("variantId").GetGuid(), line.GetProperty("quantity").GetDecimal())).ToArray());
        Assert.All(lines, line => Assert.Equal("Physical", line.GetProperty("productKind").GetString()));
    }

    [Fact]
    public void CreatedOfAnUnapprovedWholesaleOrderIsMarkedAsAwaitingApproval()
    {
        var order = WholesaleOrderFixtures.Wholesale(WholesaleOrderFixtures.Line(Guid.CreateVersion7(), 4m, 10_000m));

        Publisher().PublishOrderCreated(order, Now);

        Assert.True(Single("quotations.order.created.v1").GetProperty("awaitingWholesaleApproval").GetBoolean());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelledAddsVersionAndFromPlatform(bool fromPlatform)
    {
        var order = ManualOrder(PhysicalLine());
        order.Cancel(Advisor, "Ya no lo quiere", Now);

        Publisher().PublishOrderCancelled(order, fromPlatform, Now);

        var payload = Single("quotations.order.cancelled.v1");
        // Los que ya leían Pipeline y el resto de los consumidores.
        Assert.Equal(order.TenantId, payload.GetProperty("tenantId").GetGuid());
        Assert.Equal(order.Id.Value, payload.GetProperty("orderId").GetGuid());
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("quotationId").ValueKind);
        Assert.Equal(order.Source.ToString(), payload.GetProperty("source").GetString());
        Assert.Equal(Now, payload.GetProperty("occurredAt").GetDateTimeOffset());
        // Los nuevos.
        Assert.Equal(order.Version, payload.GetProperty("version").GetInt64());
        Assert.Equal(fromPlatform, payload.GetProperty("fromPlatform").GetBoolean());
    }

    [Fact]
    public void WholesaleApprovedAddsVersionOccurredAtAndLineIds()
    {
        var order = ApprovedWholesaleOrder(out var sourceLineId);

        Publisher().PublishWholesaleApproved(order, Now);

        var payload = Single("quotations.order.wholesale-approved.v1");
        // Los que ya leía Compras, por nombre.
        Assert.Equal(order.TenantId, payload.GetProperty("tenantId").GetGuid());
        Assert.Equal(order.Id.Value, payload.GetProperty("orderId").GetGuid());
        Assert.Equal(order.OrderNumber, payload.GetProperty("orderNumber").GetString());
        Assert.Equal(WholesaleOrderFixtures.BuyerTenantId, payload.GetProperty("buyerTenantId").GetGuid());
        Assert.Equal(WholesaleOrderFixtures.PurchaseOrderId, payload.GetProperty("purchaseOrderId").GetGuid());
        Assert.Equal("COP", payload.GetProperty("currency").GetString());
        Assert.Equal(order.WholesaleApprovedAt, payload.GetProperty("approvedAt").GetDateTimeOffset());
        var line = Assert.Single(payload.GetProperty("lines").EnumerateArray());
        Assert.Equal(sourceLineId, line.GetProperty("sourcePurchaseOrderLineId").GetGuid());
        Assert.Equal(order.Items.Single().VariantId, line.GetProperty("variantId").GetGuid());
        Assert.False(string.IsNullOrEmpty(line.GetProperty("code").GetString()));
        Assert.False(string.IsNullOrEmpty(line.GetProperty("name").GetString()));
        Assert.Equal(4m, line.GetProperty("quantity").GetDecimal());
        Assert.Equal(order.Items.Single().UnitPrice, line.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(order.Items.Single().TaxPercentage, line.GetProperty("taxPercentage").GetDecimal());
        // Los nuevos.
        Assert.Equal(order.Version, payload.GetProperty("version").GetInt64());
        Assert.Equal(Now, payload.GetProperty("occurredAt").GetDateTimeOffset());
        Assert.Equal(order.Items.Single().Id.Value, line.GetProperty("lineId").GetGuid());
        Assert.Equal("Physical", line.GetProperty("productKind").GetString());
    }

    // Tarjeta 941: el motivo de las líneas finales va en ellas y el de las quitadas aparte, por la línea de la orden.
    [Fact]
    public void WholesaleApprovedCarriesTheReasonsOfFinalAndRemovedLines()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var c = Guid.CreateVersion7();
        var d = Guid.CreateVersion7();
        var sourceB = Guid.CreateVersion7();
        var sourceC = Guid.CreateVersion7();
        var order = WholesaleOrderFixtures.Wholesale(
            WholesaleOrderFixtures.Line(a, 10m, 11_900m),
            WholesaleOrderFixtures.Line(b, 5m, 8_000m, sourceB),
            WholesaleOrderFixtures.Line(c, 2m, 3_000m, sourceC));
        var advisor = WholesaleOrderFixtures.Advisor;
        order.UpdateItemQuantity(order.Items.Single(item => item.VariantId == a).Id, 6m, 0m, 0, advisor, Now);
        order.RemoveItem(order.Items.Single(item => item.VariantId == b).Id, advisor, Now);
        order.RemoveItem(order.Items.Single(item => item.VariantId == c).Id, advisor, Now);
        order.AddItem(OrderItemId.New(), d, d, 1m, 5_000m, 0m, 0, OrderLineCosts.None, advisor, Now);
        order.SetChangeReasons(
            new Dictionary<Guid, string?> { [a] = "Sin existencias", [b] = "Descontinuado" }, advisor, Now);
        order.ApproveWholesale(advisor, Now);

        Publisher().PublishWholesaleApproved(order, Now);

        var payload = Single("quotations.order.wholesale-approved.v1");
        Assert.Equal(
            [(a, "Sin existencias"), (d, null)],
            payload.GetProperty("lines").EnumerateArray()
                .Select(line => (line.GetProperty("variantId").GetGuid(), line.GetProperty("changeReason").GetString())));
        Assert.Equal(
            [(sourceB, "Descontinuado"), (sourceC, null)],
            payload.GetProperty("removedLines").EnumerateArray()
                .Select(line => (line.GetProperty("sourcePurchaseOrderLineId").GetGuid(), line.GetProperty("changeReason").GetString())));
    }

    [Fact]
    public void WholesaleApprovedWithoutAdjustmentsHasNoReasons()
    {
        var order = ApprovedWholesaleOrder(out _);

        Publisher().PublishWholesaleApproved(order, Now);

        var payload = Single("quotations.order.wholesale-approved.v1");
        var line = Assert.Single(payload.GetProperty("lines").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, line.GetProperty("changeReason").ValueKind);
        Assert.Empty(payload.GetProperty("removedLines").EnumerateArray());
    }

    [Fact]
    public void AServiceLineTravelsWithServiceKind()
    {
        var order = ManualOrder(
            PhysicalLine(),
            new OrderLineInput(Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 50_000m, 0m, 19, Kind: ProductKind.Service));

        Publisher().PublishOrderCreated(order, Now);

        var kinds = Single("quotations.order.created.v1").GetProperty("lines").EnumerateArray()
            .Select(line => line.GetProperty("productKind").GetString()!)
            .ToArray();
        Assert.Equal(["Physical", "Service"], kinds);
    }

    private static void AssertCommon(JsonElement payload, Order order)
    {
        Assert.Equal(order.TenantId, payload.GetProperty("tenantId").GetGuid());
        Assert.Equal(order.Id.Value, payload.GetProperty("orderId").GetGuid());
        Assert.Equal(order.Version, payload.GetProperty("version").GetInt64());
        Assert.Equal(Now, payload.GetProperty("occurredAt").GetDateTimeOffset());
    }

    private static void AssertLines(JsonElement payload, Order order) =>
        Assert.Equal(
            order.Items.OrderBy(item => item.Position).Select(item => (item.Id.Value, item.VariantId, item.Quantity, "Physical")).ToArray(),
            payload.GetProperty("lines").EnumerateArray()
                .Select(line => (line.GetProperty("lineId").GetGuid(), line.GetProperty("variantId").GetGuid(), line.GetProperty("quantity").GetDecimal(), line.GetProperty("productKind").GetString()!))
                .ToArray());

    [Fact]
    public void EditedCarriesTheCommonFieldsAndAllTheLines()
    {
        var order = ManualOrder(PhysicalLine(2m), PhysicalLine(5m));

        Publisher().PublishOrderEdited(order, Now);

        var payload = Single("quotations.order.edited.v1");
        AssertCommon(payload, order);
        AssertLines(payload, order);
    }

    [Fact]
    public void PreparedCarriesTheOriginAndTheLines()
    {
        var order = ManualOrder(PhysicalLine(2m));
        order.Prepare(Advisor, Now);

        Publisher().PublishOrderPrepared(order, OrderEventOrigins.WmsPacking, Now);

        var payload = Single("quotations.order.prepared.v1");
        AssertCommon(payload, order);
        Assert.Equal("WmsPacking", payload.GetProperty("origin").GetString());
        AssertLines(payload, order);
    }

    [Fact]
    public void UnpreparedCarriesOnlyTheCommonFields()
    {
        var order = ManualOrder(PhysicalLine());
        order.Prepare(Advisor, Now);
        order.UndoPreparation(Now);

        Publisher().PublishOrderUnprepared(order, Now);

        var payload = Single("quotations.order.unprepared.v1");
        AssertCommon(payload, order);
        Assert.False(payload.TryGetProperty("lines", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArchivedAndUnarchivedCarryIsPrepared(bool prepared)
    {
        var order = ManualOrder(PhysicalLine(3m));
        if (prepared)
        {
            order.Prepare(Advisor, Now);
        }

        order.Archive(Advisor, Now);
        Publisher().PublishOrderArchived(order, Now);
        var archived = Single("quotations.order.archived.v1");
        order.Unarchive(Now);
        Publisher().PublishOrderUnarchived(order, Now);
        var unarchived = Single("quotations.order.unarchived.v1");

        Assert.Equal(prepared, archived.GetProperty("isPrepared").GetBoolean());
        Assert.Equal(prepared, unarchived.GetProperty("isPrepared").GetBoolean());
        Assert.Equal(order.TenantId, archived.GetProperty("tenantId").GetGuid());
        Assert.Equal(order.Id.Value, unarchived.GetProperty("orderId").GetGuid());
        Assert.True(unarchived.GetProperty("version").GetInt64() > archived.GetProperty("version").GetInt64());
        Assert.Equal(1, archived.GetProperty("lines").GetArrayLength());
        Assert.False(unarchived.TryGetProperty("lines", out _));
    }
}
