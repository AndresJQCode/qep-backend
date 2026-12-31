using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Cerrar el documento de entrada y publicar <c>wms.inbound.closed.v1</c> (spec T3a §6.7, §5.5, §12 B3, Q1, Q3).</summary>
public sealed class InboundCloseApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(ReceivingFixture F, Guid Variant, Guid LineId, WmsPurchaseOrder Order, InboundDocumentDto Document);

    private static async Task<Setup> ArrangeAsync(string code, decimal expected = 10)
    {
        var f = await CreateAsync();
        return await DisposeOnFailureAsync(f.DisposeAsync, async () =>
        {
            var variant = await f.VariantAsync(code);
            var line = Line(variant, expected);
            var order = f.ConfirmedOrder(line);
            return new Setup(f, variant, line.LineId, order, await f.OpenDocumentAsync(order.Id));
        });
    }

    // Cuenta y confirma una recepción; devuelve el documento como quedó.
    private static async Task<InboundDocumentDto> ReceiveAsync(Setup s, decimal good, decimal damaged = 0)
    {
        var receipt = await s.F.StartReceiptAsync(s.Document.Id);
        if (good > 0)
        {
            await s.F.CountAsync(receipt.Id, CountBody(s.Variant, good));
        }

        if (damaged > 0)
        {
            await s.F.CountAsync(receipt.Id, CountBody(s.Variant, damaged, condition: "Damaged"));
        }

        await s.F.ConfirmAsync(receipt.Id, receipt.Version);
        return await s.F.GetDocumentAsync(s.Document.Id);
    }

    private static Task<HttpResponseMessage> CloseRawAsync(ReceivingFixture f, InboundDocumentDto document, bool acceptShortfall = false, HttpClient? client = null) =>
        (client ?? f.Manager).PostAsJsonAsync($"{f.Url}/inbound-documents/{document.Id}/close", new { version = document.Version, acceptShortfall }, Ct);

    private static async Task<JsonDocument> EventOfAsync(ReceivingFixture f, Guid documentId)
    {
        var payload = await ScalarAsync<string>(
            f.Database,
            "SELECT payload::text FROM platform.outbox_messages WHERE event_name = 'wms.inbound.closed.v1' AND payload::text LIKE @p",
            ("p", $"%{documentId}%"));
        return JsonDocument.Parse(payload);
    }

    [Fact]
    public async Task ClosingACompleteDocumentPublishesTheEventWithoutShortfall()
    {
        var s = await ArrangeAsync("CL-1");
        await using var _ = s.F;
        var document = await ReceiveAsync(s, 10);

        var response = await CloseRawAsync(s.F, document);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var closed = (await response.Content.ReadFromJsonAsync<InboundDocumentDto>(Ct))!;
        Assert.Equal("Closed", closed.Status);
        Assert.Equal(s.F.MemberId, closed.ClosedBy);
        using var evt = await EventOfAsync(s.F, s.Document.Id);
        var root = evt.RootElement;
        Assert.Equal(s.Order.Id, root.GetProperty("purchaseOrderId").GetGuid());
        Assert.Equal(s.F.MemberId, root.GetProperty("closedBy").GetGuid());
        Assert.False(root.GetProperty("closedWithShortfall").GetBoolean());
        var line = root.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal(s.LineId, line.GetProperty("sourceLineId").GetGuid());
        Assert.Equal(10m, line.GetProperty("expectedQty").GetDecimal());
        Assert.Equal(10m, line.GetProperty("receivedQty").GetDecimal());
        Assert.Equal(0m, line.GetProperty("damagedQty").GetDecimal());
        Assert.Equal(1, await CountAuditEntriesAsync(s.F.Factory, "wms.inbound.closed", s.Document.Id.ToString()));
    }

    [Fact]
    public async Task ClosingShortWithoutAcceptingIs422WithTheLines()
    {
        var s = await ArrangeAsync("SH-1");
        await using var _ = s.F;
        var document = await ReceiveAsync(s, 7);

        var response = await CloseRawAsync(s.F, document);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.shortfall_not_acknowledged", await CodeOfAsync(response));
        using var body = JsonDocument.Parse(await BodyAsync(response));
        var line = body.RootElement.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal(3m, line.GetProperty("shortfallQty").GetDecimal());
        Assert.Equal(10m, line.GetProperty("expectedQty").GetDecimal());
        Assert.Equal(7m, line.GetProperty("arrivedQty").GetDecimal());
        Assert.Equal(s.LineId, line.GetProperty("sourceLineId").GetGuid());
        Assert.Equal("Open", (await s.F.GetDocumentAsync(s.Document.Id)).Status);
    }

    [Fact]
    public async Task ClosingShortAcceptingCreatesOneResolvedShortReceiptPerLine()
    {
        var s = await ArrangeAsync("SA-1");
        await using var _ = s.F;
        var document = await ReceiveAsync(s, 6, damaged: 1);

        var response = await CloseRawAsync(s.F, document, acceptShortfall: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var short_ = Assert.Single(await s.F.IncidentsOfAsync(s.Document.Id, "ShortReceipt"));
        Assert.Equal("Resolved", short_.Status);
        Assert.Equal("Accept", short_.Resolution);
        Assert.Equal(Guid.Empty, short_.ReportedBy);
        Assert.Equal(7m, short_.ActualQty);
        Assert.Equal(10m, short_.ExpectedQty);
        using var evt = await EventOfAsync(s.F, s.Document.Id);
        Assert.True(evt.RootElement.GetProperty("closedWithShortfall").GetBoolean());
        Assert.Equal(1m, evt.RootElement.GetProperty("lines").EnumerateArray().Single().GetProperty("damagedQty").GetDecimal());
    }

    [Fact]
    public async Task DamagedCountsAsArrived()
    {
        var s = await ArrangeAsync("DA-1");
        await using var _ = s.F;
        var document = await ReceiveAsync(s, 8, damaged: 2);

        var response = await CloseRawAsync(s.F, document);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(await s.F.IncidentsOfAsync(s.Document.Id, "ShortReceipt"));
    }

    [Fact]
    public async Task ClosingWithAReceiptInProgressIs422()
    {
        var s = await ArrangeAsync("IP-1");
        await using var _ = s.F;
        var document = await ReceiveAsync(s, 10);
        await s.F.StartReceiptAsync(s.Document.Id);

        var response = await CloseRawAsync(s.F, await s.F.GetDocumentAsync(document.Id));

        Assert.Equal("wms.inbound.receipt_in_progress", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ClosingWithNothingReceivedIs422()
    {
        var s = await ArrangeAsync("NR-1");
        await using var _ = s.F;

        var response = await CloseRawAsync(s.F, s.Document);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.nothing_received", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ClosingWithAnOpenLotMissingOrLateCountIs422()
    {
        var s = await ArrangeAsync("PE-1");
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot");
        var receipt = await s.F.StartReceiptAsync(s.Document.Id);
        await s.F.CountAsync(receipt.Id, CountBody(s.Variant, 4, lot: "L-1"));
        await s.F.CountAsync(receipt.Id, CountBody(s.Variant, 2, lotUnknown: true));
        await s.F.ConfirmAsync(receipt.Id, receipt.Version);

        var withLotMissing = await CloseRawAsync(s.F, await s.F.GetDocumentAsync(s.Document.Id), acceptShortfall: true);

        Assert.Equal((HttpStatusCode)422, withLotMissing.StatusCode);
        Assert.Equal("wms.inbound.pending_incidents", await CodeOfAsync(withLotMissing));
    }

    [Fact]
    public async Task OpenQuarantineIncidentsDoNotBlockClosing()
    {
        var s = await ArrangeAsync("OQ-1");
        await using var _ = s.F;
        var document = await ReceiveAsync(s, 12);
        Assert.Single(await s.F.IncidentsOfAsync(s.Document.Id, "OverReceipt"));

        var response = await CloseRawAsync(s.F, document);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ACancelledOrderClosesWithoutShortReceipts()
    {
        var s = await ArrangeAsync("CN-1");
        await using var _ = s.F;
        var document = await ReceiveAsync(s, 4);
        s.F.Orders.SetStatus(s.Order.Id, WmsPurchaseOrderStatus.Cancelled);

        var response = await CloseRawAsync(s.F, document);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(await s.F.IncidentsOfAsync(s.Document.Id, "ShortReceipt"));
        using var evt = await EventOfAsync(s.F, s.Document.Id);
        Assert.False(evt.RootElement.GetProperty("closedWithShortfall").GetBoolean());
    }

    [Fact]
    public async Task ClosingTwiceWithTheSameVersionReturnsTheSameResponse()
    {
        var s = await ArrangeAsync("TW-1");
        await using var _ = s.F;
        var document = await ReceiveAsync(s, 10);

        var first = await CloseRawAsync(s.F, document);
        var second = await CloseRawAsync(s.F, document);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(
            (await first.Content.ReadFromJsonAsync<InboundDocumentDto>(Ct))!.ClosedAt,
            (await second.Content.ReadFromJsonAsync<InboundDocumentDto>(Ct))!.ClosedAt);
        Assert.Equal(1L, await ScalarAsync<long>(
            s.F.Database, "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'wms.inbound.closed.v1' AND payload::text LIKE @p", ("p", $"%{s.Document.Id}%")));
    }

    [Fact]
    public async Task ClosingWithAStaleVersionIs412()
    {
        var s = await ArrangeAsync("SV-1");
        await using var _ = s.F;
        var document = await ReceiveAsync(s, 10);

        var response = await s.F.Manager.PostAsJsonAsync(
            $"{s.F.Url}/inbound-documents/{document.Id}/close", new { version = document.Version - 1, acceptShortfall = false }, Ct);

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
    }

    [Fact]
    public async Task ACountAfterClosingIsALateCountThatCanOnlyBeRejected()
    {
        var s = await ArrangeAsync("LC-1");
        await using var _ = s.F;
        var receipt = await s.F.StartReceiptAsync(s.Document.Id);
        await s.F.CountAsync(receipt.Id, CountBody(s.Variant, 10));
        await s.F.ConfirmAsync(receipt.Id, receipt.Version);
        var document = await s.F.GetDocumentAsync(s.Document.Id);
        Assert.Equal(HttpStatusCode.OK, (await CloseRawAsync(s.F, document)).StatusCode);

        var late = await s.F.CountAsync(receipt.Id, CountBody(s.Variant, 2));

        var incident = await s.F.Manager.GetFromJsonAsync<IncidentDto>($"{s.F.Url}/incidents/{late.LateCountIncidentId}", Ct);
        Assert.Empty(incident!.AllowedResolutions);
        Assert.True(incident.CanBeRejected);
    }

    // La columna es numeric(18,6): PostgreSQL redondea esta cantidad al billón y el conteo tardío salía como 500.
    [Fact]
    public async Task ALateCountThatDoesNotFitTheColumnIsAValidationError()
    {
        var s = await ArrangeAsync("LC-2");
        await using var _ = s.F;
        var receipt = await s.F.StartReceiptAsync(s.Document.Id);
        await s.F.CountAsync(receipt.Id, CountBody(s.Variant, 10));
        await s.F.ConfirmAsync(receipt.Id, receipt.Version);

        var response = await s.F.CountRawAsync(receipt.Id, CountBody(s.Variant, 999_999_999_999.9999999m));

        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, body);
        Assert.Contains("validation.failed", body, StringComparison.Ordinal);
        Assert.Contains("\"delta\"", body, StringComparison.Ordinal);
        Assert.Contains("The quantity is too large.", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClosingNeedsDiscrepancyResolve()
    {
        var s = await ArrangeAsync("PM-1");
        await using var _ = s.F;
        var document = await ReceiveAsync(s, 10);
        using var performer = CreateClient(s.F.Factory, SubjectId, TenantId, WmsPermissions.ReceiptPerform, WmsPermissions.DocumentRead);

        var response = await CloseRawAsync(s.F, document, client: performer);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
