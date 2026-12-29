using System.Net;
using System.Net.Http.Json;
using Modules.Storage.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.IntegrationTests.Incidents;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Confirmar y descartar una recepción (spec T3a §6.3, §6.7, §5.6.3, §12 B2, I1, I6, I7, Q2) y las carreras que la rodean.</summary>
public sealed class ReceiptConfirmApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(ReceivingFixture F, Guid Variant, Guid LineId, InboundDocumentDto Document, ReceiptDto Receipt);

    private static async Task<Setup> ArrangeAsync(string code, decimal expected = 10)
    {
        var f = await CreateAsync();
        return await DisposeOnFailureAsync(f.DisposeAsync, async () =>
        {
            var variant = await f.VariantAsync(code);
            var line = Line(variant, expected);
            var document = await f.OpenDocumentAsync(f.ConfirmedOrder(line).Id);
            return new Setup(f, variant, line.LineId, document, await f.StartReceiptAsync(document.Id));
        });
    }

    [Fact]
    public async Task ConfirmingPutsTheExpectedInReceivedAndTheRestInQuarantine()
    {
        var s = await ArrangeAsync("OK-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 12));

        var confirmation = await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal(10m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
        Assert.Equal(2m, await s.F.OnHandAtDockAsync(s.Variant, "Quarantine"));
        Assert.Equal(-12m, await s.F.OnHandAtSupplierAsync(s.Variant));
        var line = (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single();
        Assert.Equal(10m, line.ReceivedQty);
        Assert.Equal(2m, line.QuarantinedQty);
        var over = Assert.Single(await s.F.IncidentsOfAsync(s.Document.Id, "OverReceipt"));
        Assert.Equal(Guid.Empty, over.ReportedBy);
        Assert.Equal(2m, over.ActualQty);
        Assert.Equal(0m, over.ExpectedQty);
        Assert.Equal(over.Id, Assert.Single(confirmation.IncidentIds));
        Assert.NotNull(confirmation.BatchId);
        Assert.Equal(s.Receipt.Version + 1, confirmation.Version);
        Assert.Equal(
            "Receipt",
            await ScalarAsync<string>(s.F.Database, "SELECT DISTINCT reason FROM wms.stock_movements WHERE batch_id = @b", ("b", confirmation.BatchId!.Value)));
    }

    [Fact]
    public async Task AnUnexpectedVariantGoesToQuarantineWithItsIncident()
    {
        var s = await ArrangeAsync("UN-1");
        await using var _ = s.F;
        var stranger = await s.F.VariantAsync("UN-2");
        await s.F.CountAsync(s.Receipt.Id, CountBody(stranger, 3));

        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal(3m, await s.F.OnHandAtDockAsync(stranger, "Quarantine"));
        Assert.Equal(0m, await s.F.OnHandAtDockAsync(stranger, "Received"));
        var incident = Assert.Single(await s.F.IncidentsOfAsync(s.Document.Id, "UnexpectedItem"));
        Assert.Equal(3m, incident.ActualQty);
        Assert.Null(incident.InboundSourceLineId);
        Assert.Equal(0m, (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single().QuarantinedQty);
    }

    [Fact]
    public async Task ACountForAVariantInTheOrderIsNeverUnexpected()
    {
        await using var f = await CreateAsync();
        var v = await f.VariantAsync("FI-1");
        var first = Line(v, 4);
        var second = Line(v, 6);
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(first, second).Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        await f.CountAsync(receipt.Id, CountBody(v, 12));

        await f.ConfirmAsync(receipt.Id, receipt.Version);

        Assert.Empty(await f.IncidentsOfAsync(document.Id, "UnexpectedItem"));
        var read = await f.GetDocumentAsync(document.Id);
        Assert.Equal(4m, read.Lines.Single(line => line.SourceLineId == first.LineId).ReceivedQty);
        Assert.Equal(8m, read.Lines.Single(line => line.SourceLineId == first.LineId).QuarantinedQty);
        Assert.Equal(0m, read.Lines.Single(line => line.SourceLineId == second.LineId).ReceivedQty);
    }

    [Fact]
    public async Task DamagedGoesToDamagedWithOneIncidentPerCountAndItsPhotos()
    {
        var s = await ArrangeAsync("DM-1");
        await using var _ = s.F;
        var photo = await IncidentTestSupport.SeedEvidenceFileAsync(s.F.Factory, Tenant);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2, condition: "Damaged", photos: [photo]));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 1, condition: "Damaged"));

        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal(3m, await s.F.OnHandAtDockAsync(s.Variant, "Damaged"));
        var incidents = await s.F.IncidentsOfAsync(s.Document.Id, "DamagedOnReceipt");
        Assert.Equal(2, incidents.Count);
        Assert.Equal(3m, incidents.Sum(incident => incident.ActualQty));
        Assert.Equal(1L, await ScalarAsync<long>(
            s.F.Database,
            "SELECT count(*) FROM wms.incident_evidence e JOIN wms.incidents i ON i.id = e.incident_id WHERE i.inbound_document_id = @d",
            ("d", s.Document.Id)));
        Assert.Equal(3m, (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single().DamagedQty);
    }

    [Fact]
    public async Task ALotTrackedCountCreatesTheLotAndPostsWithIt()
    {
        var s = await ArrangeAsync("LO-1");
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot", tracksExpiry: true);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 5, lot: "L-1", expiresOn: new DateOnly(2027, 5, 1)));

        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal(new DateOnly(2027, 5, 1), await ScalarAsync<DateOnly>(
            s.F.Database, "SELECT expiration_date FROM wms.lots WHERE variant_id = @v AND code = 'L-1'", ("v", s.Variant)));
        var balances = await ScalarAsync<string>(
            s.F.Database,
            "SELECT string_agg(b.status || ':' || b.on_hand || ':' || coalesce(l.code, 'sin-lote'), ',') FROM wms.stock_balances b LEFT JOIN wms.lots l ON l.id = b.lot_id WHERE b.variant_id = @v AND b.location_id = (SELECT receiving_dock_id FROM wms.warehouses WHERE id = @w)",
            ("v", s.Variant),
            ("w", s.F.WarehouseId));
        Assert.Equal("Received:5.000000:L-1", balances);

    }

    [Fact]
    public async Task ALotUnknownCountBecomesLotMissingAtConfirmAndMovesNothing()
    {
        var s = await ArrangeAsync("LU-1");
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot");
        var counter = s.F.MemberId;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, lotUnknown: true));

        var confirmation = await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Null(confirmation.BatchId);
        Assert.Equal(0m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
        var missing = Assert.Single(await s.F.IncidentsOfAsync(s.Document.Id, "LotMissing"));
        Assert.Equal(counter, missing.ReportedBy);
        Assert.Equal(3m, missing.ActualQty);
        Assert.Equal(0m, (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single().ReceivedQty);
    }

    [Fact]
    public async Task ConfirmingMarksTheOrderReceivedByWms()
    {
        var s = await ArrangeAsync("MK-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4));

        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal("ReceivedByWms", await ScalarAsync<string>(
            s.F.Database,
            "SELECT status FROM wms.document_stock_states WHERE document_type = 'PurchaseOrder' AND document_id = @o",
            ("o", s.Document.SourceId)));
    }

    [Fact]
    public async Task ConfirmingTwiceWithTheSameVersionReturnsTheSameBatch()
    {
        var s = await ArrangeAsync("RP-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4));

        var first = await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var second = await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal(first.BatchId, second.BatchId);
        Assert.Equal(1L, await ScalarAsync<long>(s.F.Database, "SELECT count(DISTINCT batch_id) FROM wms.stock_movements WHERE variant_id = @v", ("v", s.Variant)));
    }

    [Fact]
    public async Task ConfirmingWithAStaleVersionIs412()
    {
        var s = await ArrangeAsync("ST-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4));

        var response = await s.F.ConfirmRawAsync(s.Receipt.Id, s.Receipt.Version + 5);

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal("Counting", (await s.F.GetReceiptAsync(s.Receipt.Id)).Status);
    }

    [Fact]
    public async Task ConfirmingWithTheOrderCancelledIs422()
    {
        await using var f = await CreateAsync();
        var v = await f.VariantAsync("CA-1");
        var order = f.ConfirmedOrder(Line(v, 5));
        var document = await f.OpenDocumentAsync(order.Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        await f.CountAsync(receipt.Id, CountBody(v, 2));
        f.Orders.SetStatus(order.Id, WmsPurchaseOrderStatus.Cancelled);

        var response = await f.ConfirmRawAsync(receipt.Id, receipt.Version);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.source_not_receivable", await CodeOfAsync(response));
        Assert.Equal("Counting", (await f.GetReceiptAsync(receipt.Id)).Status);
    }

    [Fact]
    public async Task ConfirmingAfterTheBasicInventoryReceivedIs422()
    {
        var s = await ArrangeAsync("AR-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2));
        await s.F.SeedStockStateAsync(s.Document.SourceId, DocumentStockStatus.Received);

        var response = await s.F.ConfirmRawAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.already_received", await CodeOfAsync(response));
        Assert.Equal(0m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
    }

    [Fact]
    public async Task AnEmptyReceiptIs422()
    {
        var s = await ArrangeAsync("EM-1");
        await using var _ = s.F;

        var response = await s.F.ConfirmRawAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.receipt.empty", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AConfirmOnABlockedDockChangesNothingAndCanBeRetried()
    {
        var s = await ArrangeAsync("BL-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 12));
        var dock = await s.F.DockAsync();
        await ExecuteAsync(s.F.Database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @d", ("d", dock));

        var blocked = await s.F.ConfirmRawAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal((HttpStatusCode)422, blocked.StatusCode);
        Assert.Equal("wms.location.blocked", await CodeOfAsync(blocked));
        Assert.Equal("Counting", (await s.F.GetReceiptAsync(s.Receipt.Id)).Status);
        Assert.Empty(await s.F.IncidentsOfAsync(s.Document.Id));
        Assert.Equal(0L, await ScalarAsync<long>(s.F.Database, "SELECT count(*) FROM wms.stock_balances WHERE variant_id = @v", ("v", s.Variant)));
        Assert.Equal(0m, (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single().ReceivedQty);

        await ExecuteAsync(s.F.Database, "UPDATE wms.locations SET status = 'Active' WHERE id = @d", ("d", dock));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        Assert.Equal(10m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
    }

    [Fact]
    public async Task ADockBeingCountedIsRejectedToo()
    {
        var s = await ArrangeAsync("CO-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2));
        await ExecuteAsync(s.F.Database, "UPDATE wms.locations SET status = 'Counting' WHERE id = @d", ("d", await s.F.DockAsync()));

        var response = await s.F.ConfirmRawAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal("wms.location.counting", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ASecondReceiptOnlyFillsWhatIsStillMissing()
    {
        var s = await ArrangeAsync("SE-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 6));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var second = await s.F.StartReceiptAsync(s.Document.Id);
        await s.F.CountAsync(second.Id, CountBody(s.Variant, 6));

        await s.F.ConfirmAsync(second.Id, second.Version);

        Assert.Equal(10m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
        Assert.Equal(2m, await s.F.OnHandAtDockAsync(s.Variant, "Quarantine"));
        var over = Assert.Single(await s.F.IncidentsOfAsync(s.Document.Id, "OverReceipt"));
        Assert.Equal(2m, over.ActualQty);
        Assert.Equal(0m, over.ExpectedQty);
        var line = (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single();
        Assert.Equal(10m, line.ReceivedQty);
        Assert.Equal(2m, line.QuarantinedQty);
    }

    [Fact]
    public async Task ConfirmingRaisesTheDocumentVersion()
    {
        var s = await ArrangeAsync("DV-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2));

        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.True((await s.F.GetDocumentAsync(s.Document.Id)).Version > s.Document.Version);
    }

    [Fact]
    public async Task DiscardingKeepsTheCountsAndMovesNothing()
    {
        var s = await ArrangeAsync("DI-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4));

        var response = await s.F.DiscardRawAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var discarded = (await response.Content.ReadFromJsonAsync<ReceiptDto>(Ct))!;
        Assert.Equal("Discarded", discarded.Status);
        Assert.Equal(4m, Assert.Single(discarded.Keys).Total);
        Assert.Equal(0L, await ScalarAsync<long>(s.F.Database, "SELECT count(*) FROM wms.stock_balances WHERE variant_id = @v", ("v", s.Variant)));
        Assert.Equal(1, await CountAuditEntriesAsync(s.F.Factory, "wms.receipt.discarded", s.Receipt.Id.ToString()));
        var next = await s.F.StartReceiptRawAsync(s.Document.Id);
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
    }

    [Fact]
    public async Task TheMovementsCannotBeReversedByHand()
    {
        var s = await ArrangeAsync("RV-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4));
        var confirmation = await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var movement = await ScalarAsync<Guid>(
            s.F.Database, "SELECT id FROM wms.stock_movements WHERE batch_id = @b LIMIT 1", ("b", confirmation.BatchId!.Value));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{s.F.Url}/stock/movements/{movement}/reverse")
        {
            Content = JsonContent.Create(new { overrideReason = "prueba" }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await s.F.Manager.SendAsync(request, Ct);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.movement.reverse_from_document", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AReplayedCountAfterConfirmReturnsTheOriginalResponse()
    {
        var s = await ArrangeAsync("RC-1");
        await using var _ = s.F;
        var key = Guid.NewGuid().ToString();
        var body = CountBody(s.Variant, 4);
        var original = (await (await s.F.CountRawAsync(s.Receipt.Id, body, key)).Content.ReadFromJsonAsync<ReceiptCountResultDto>(Ct))!;
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        var replay = await s.F.CountRawAsync(s.Receipt.Id, body, key);

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var again = (await replay.Content.ReadFromJsonAsync<ReceiptCountResultDto>(Ct))!;
        Assert.Equal(original.CountId, again.CountId);
        Assert.Null(again.LateCountIncidentId);
        Assert.Empty(await s.F.IncidentsOfAsync(s.Document.Id, "LateCount"));
    }

    [Fact]
    public async Task ACountRacingAConfirmEndsInTheReceiptOrInALateCountExactlyOnce()
    {
        var s = await ArrangeAsync("RA-1", expected: 100);
        await using var _ = s.F;
        for (var index = 0; index < 5; index++)
        {
            await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 1));
        }

        var keys = Enumerable.Range(0, 15).Select(_ => Guid.NewGuid().ToString()).ToList();
        var counts = keys.Select(key => Task.Run(() => s.F.CountRawAsync(s.Receipt.Id, CountBody(s.Variant, 1), key), Ct)).ToList();
        var confirm = Task.Run(() => s.F.ConfirmRawAsync(s.Receipt.Id, s.Receipt.Version), Ct);
        var responses = await Task.WhenAll(counts);
        var confirmed = await confirm;

        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var inReceipt = await ScalarAsync<decimal>(
            s.F.Database, "SELECT coalesce(sum(quantity), 0) FROM wms.stock_movements WHERE variant_id = @v AND to_location_id = @d", ("v", s.Variant), ("d", await s.F.DockAsync()));
        var late = await ScalarAsync<decimal>(
            s.F.Database, "SELECT coalesce(sum(actual_qty), 0) FROM wms.incidents WHERE inbound_document_id = @d AND type = 'LateCount'", ("d", s.Document.Id));
        Assert.Equal(20m, inReceipt + late);
        // Ninguna clave quedó en los dos lados: o es una fila de conteos o es una novedad tardía.
        Assert.Equal(0L, await ScalarAsync<long>(
            s.F.Database,
            "SELECT count(*) FROM wms.receipt_counts c JOIN wms.incidents i ON i.operation_key = c.operation_key WHERE c.receipt_id = @r",
            ("r", s.Receipt.Id)));
    }
}
