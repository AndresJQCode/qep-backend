using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Abrir el documento de entrada de una orden y leerlo (spec T3a §6.1, §7, §12 B1, I1, I2, I11).</summary>
public sealed class InboundDocumentApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OpeningCreatesTheDocumentWithItsLines()
    {
        await using var f = await CreateAsync();
        var v1 = await f.VariantAsync("A-1");
        var v2 = await f.VariantAsync("A-2");
        var order = f.ConfirmedOrder(Line(v1, 10), Line(v2, 4));

        var response = await f.OpenRawAsync(order.Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var document = (await response.Content.ReadFromJsonAsync<InboundDocumentDto>(Ct))!;
        Assert.Equal("Open", document.Status);
        Assert.Equal(order.Id, document.SourceId);
        Assert.Equal(f.WarehouseId, document.WarehouseId);
        Assert.Equal(10m, document.Lines.Single(line => line.Position == 0).ExpectedQty);
        Assert.Equal(4m, document.Lines.Single(line => line.Position == 1).ExpectedQty);
        Assert.All(document.Lines, line => Assert.Equal(0m, line.ReceivedQty));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.inbound.opened", document.Id.ToString()));
    }

    [Fact]
    public async Task OpeningTwiceReturnsTheSameDocument()
    {
        await using var f = await CreateAsync();
        var order = f.ConfirmedOrder(Line(await f.VariantAsync("B-1"), 5));

        var first = await f.OpenDocumentAsync(order.Id);
        var second = await f.OpenRawAsync(order.Id);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(first.Id, (await second.Content.ReadFromJsonAsync<InboundDocumentDto>(Ct))!.Id);
    }

    [Fact]
    public async Task OpeningFromAnotherWarehouseReturnsTheOpenOne()
    {
        await using var f = await CreateAsync();
        var order = f.ConfirmedOrder(Line(await f.VariantAsync("C-1"), 5));
        var other = await CreateWarehouseAsync(f.Manager, "MED");
        var first = await f.OpenDocumentAsync(order.Id);

        var second = await f.OpenRawAsync(order.Id, other.Id);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var document = (await second.Content.ReadFromJsonAsync<InboundDocumentDto>(Ct))!;
        Assert.Equal(first.Id, document.Id);
        Assert.Equal(f.WarehouseId, document.WarehouseId);
    }

    [Fact]
    public async Task TwoConcurrentOpensCreateOneDocument()
    {
        await using var f = await CreateAsync();
        var order = f.ConfirmedOrder(Line(await f.VariantAsync("D-1"), 5));

        var responses = await Task.WhenAll(f.OpenRawAsync(order.Id), f.OpenRawAsync(order.Id));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Equal(
            1L,
            await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.inbound_documents WHERE source_id = @s", ("s", order.Id)));
    }

    [Theory]
    [InlineData(WmsPurchaseOrderStatus.Cancelled)]
    [InlineData(WmsPurchaseOrderStatus.Received)]
    public async Task ACancelledOrReceivedOrderIsNotReceivable(WmsPurchaseOrderStatus status)
    {
        await using var f = await CreateAsync();
        var order = f.ConfirmedOrder(Line(await f.VariantAsync("E-1"), 5));
        f.Orders.SetStatus(order.Id, status);

        var response = await f.OpenRawAsync(order.Id);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.source_not_receivable", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AnUnknownOrderIsNotReceivable()
    {
        await using var f = await CreateAsync();

        var response = await f.OpenRawAsync(Guid.CreateVersion7());

        Assert.Equal("wms.inbound.source_not_receivable", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AnOrderWithAClosedDocumentIsNotReceivable()
    {
        await using var f = await CreateAsync();
        var order = f.ConfirmedOrder(Line(await f.VariantAsync("F-1"), 5));
        await f.SeedClosedDocumentAsync(order);

        var response = await f.OpenRawAsync(order.Id);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.source_not_receivable", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AnOrderTheBasicInventoryAlreadyReceivedIsRejected()
    {
        await using var f = await CreateAsync();
        var order = f.ConfirmedOrder(Line(await f.VariantAsync("G-1"), 5));
        await f.SeedStockStateAsync(order.Id, DocumentStockStatus.Received);

        var response = await f.OpenRawAsync(order.Id);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.already_received", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AWarehouseWithoutDockCannotOpen()
    {
        await using var f = await CreateAsync();
        var order = f.ConfirmedOrder(Line(await f.VariantAsync("H-1"), 5));
        await ExecuteAsync(f.Database, "UPDATE wms.warehouses SET receiving_dock_id = NULL WHERE id = @w", ("w", f.WarehouseId));

        var response = await f.OpenRawAsync(order.Id);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.warehouse_without_dock", await CodeOfAsync(response));
    }

    [Fact]
    public async Task WithReceivingOffWritesAre422AndReadsAreEmpty()
    {
        await using var f = await CreateAsync();
        var order = f.ConfirmedOrder(Line(await f.VariantAsync("I-1"), 5));
        var document = await f.OpenDocumentAsync(order.Id);
        await f.SetReceivingAsync(false);

        var write = await f.OpenRawAsync(order.Id);
        var list = await f.Manager.GetFromJsonAsync<InboundDocumentPageDto>($"{f.Url}/inbound-documents", Ct);
        var receivable = await f.Manager.GetFromJsonAsync<ReceivableOrderPageDto>($"{f.Url}/inbound/receivable-orders", Ct);
        var read = await f.Manager.GetAsync($"{f.Url}/inbound-documents/{document.Id}", Ct);

        Assert.Equal("wms.inbound.receiving_disabled", await CodeOfAsync(write));
        Assert.Empty(list!.Items);
        Assert.Equal(0, list.TotalCount);
        Assert.Empty(receivable!.Items);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal("wms.inbound.not_found", await CodeOfAsync(read));
    }

    [Fact]
    public async Task TheReceivableListShowsTheOpenDocument()
    {
        await using var f = await CreateAsync();
        var v = await f.VariantAsync("J-1");
        var opened = f.ConfirmedOrder(Line(v, 5), Line(v, 2));
        var free = f.ConfirmedOrder(Line(v, 1));
        var document = await f.OpenDocumentAsync(opened.Id);

        var page = (await f.Manager.GetFromJsonAsync<ReceivableOrderPageDto>($"{f.Url}/inbound/receivable-orders", Ct))!;

        Assert.Equal(2, page.TotalCount);
        Assert.Equal(document.Id, page.Items.Single(item => item.Id == opened.Id).OpenDocumentId);
        Assert.Equal(2, page.Items.Single(item => item.Id == opened.Id).LineCount);
        Assert.Null(page.Items.Single(item => item.Id == free.Id).OpenDocumentId);
    }

    [Fact]
    public async Task TheReceivableListDropsAnOrderWhoseDocumentIsClosed()
    {
        await using var f = await CreateAsync();
        var v = await f.VariantAsync("J-2");
        var closed = f.ConfirmedOrder(Line(v, 5));
        var free = f.ConfirmedOrder(Line(v, 1));
        await f.SeedClosedDocumentAsync(closed);

        var page = (await f.Manager.GetFromJsonAsync<ReceivableOrderPageDto>($"{f.Url}/inbound/receivable-orders", Ct))!;

        Assert.Equal(free.Id, Assert.Single(page.Items).Id);
    }

    [Fact]
    public async Task TheReceivableListDropsAnOrderWithoutReceivableLines()
    {
        await using var f = await CreateAsync();
        var v = await f.VariantAsync("J-3");
        var empty = f.ConfirmedOrder();
        var free = f.ConfirmedOrder(Line(v, 1));

        var page = (await f.Manager.GetFromJsonAsync<ReceivableOrderPageDto>($"{f.Url}/inbound/receivable-orders", Ct))!;

        Assert.Equal(free.Id, Assert.Single(page.Items).Id);
        Assert.DoesNotContain(page.Items, item => item.Id == empty.Id);
    }

    [Fact]
    public async Task TheDocumentShowsEveryLineEvenAtZeroWithItsVariantFacts()
    {
        await using var f = await CreateAsync();
        var v = await f.VariantAsync("K-1", barcode: "7701234567890");
        var order = f.ConfirmedOrder(Line(v, 10), Line(null, 3));

        var document = await f.OpenDocumentAsync(order.Id);
        var read = await f.GetDocumentAsync(document.Id);

        Assert.Equal(2, read.Lines.Count);
        var line = read.Lines.Single(l => l.VariantId == v);
        Assert.Contains("7701234567890", line.Barcodes);
        Assert.Equal("None", line.Tracking);
        Assert.False(line.TracksExpiry);
        Assert.Equal("UND", line.BaseUom);
        Assert.Equal(0, line.BaseUomPrecision);
        Assert.Equal(0m, line.CountingQty);
        Assert.Equal(10m, line.ShortfallQty);
        var withoutVariant = read.Lines.Single(l => l.VariantId is null);
        Assert.Empty(withoutVariant.Barcodes);
        Assert.Null(withoutVariant.Tracking);
        Assert.Null(withoutVariant.BaseUom);
        Assert.Empty(read.Receipts);
        Assert.Null(read.CountingReceiptId);
    }

    [Fact]
    public async Task OpeningWithoutReceiptPermissionIs403()
    {
        await using var f = await CreateAsync();
        var order = f.ConfirmedOrder(Line(await f.VariantAsync("L-1"), 5));
        using var reader = CreateClient(f.Factory, SubjectId, TenantId, WmsPermissions.DocumentRead);

        var response = await f.OpenRawAsync(order.Id, client: reader);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
