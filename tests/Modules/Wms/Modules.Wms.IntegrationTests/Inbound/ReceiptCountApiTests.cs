using System.Net;
using System.Net.Http.Json;
using Modules.Storage.Domain;
using Modules.Wms.Application;
using Modules.Wms.IntegrationTests.Incidents;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Empezar la recepción y contar por deltas desde varios celulares (spec T3a §6.2, §12 B2, B3, I2, I6, I11, Q4).</summary>
public sealed class ReceiptCountApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(ReceivingFixture F, Guid Variant, InboundDocumentDto Document, ReceiptDto Receipt)> ArrangeAsync(
        string code, decimal expected = 10)
    {
        var f = await CreateAsync();
        return await DisposeOnFailureAsync(f.DisposeAsync, async () =>
        {
            var variant = await f.VariantAsync(code);
            var document = await f.OpenDocumentAsync(f.ConfirmedOrder(Line(variant, expected)).Id);
            var receipt = await f.StartReceiptAsync(document.Id);
            return (f, variant, document, receipt);
        });
    }

    [Fact]
    public async Task StartingTwiceReturnsTheCountingReceipt()
    {
        await using var f = await CreateAsync();
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(Line(await f.VariantAsync("S-1"), 5)).Id);

        var first = await f.StartReceiptRawAsync(document.Id);
        var second = await f.StartReceiptRawAsync(document.Id);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(
            (await first.Content.ReadFromJsonAsync<ReceiptDto>(Ct))!.Id,
            (await second.Content.ReadFromJsonAsync<ReceiptDto>(Ct))!.Id);
        Assert.Equal("Counting", (await f.GetDocumentAsync(document.Id)).Receipts.Single().Status);
    }

    [Fact]
    public async Task StartingRefreshesALinkedLineThatGainedItsVariant()
    {
        await using var f = await CreateAsync();
        var v1 = await f.VariantAsync("R-1");
        var v2 = await f.VariantAsync("R-2");
        var l1 = Line(v1, 5);
        var l2 = Line(null, 3);
        var order = f.ConfirmedOrder(l1, l2);
        var document = await f.OpenDocumentAsync(order.Id);
        Assert.Null(document.Lines.Single(line => line.SourceLineId == l2.LineId).VariantId);
        f.Orders.SetLineVariant(order.Id, l2.LineId, v2);

        var receipt = await f.StartReceiptAsync(document.Id);

        var refreshed = receipt.Lines.Single(line => line.SourceLineId == l2.LineId);
        Assert.Equal(v2, refreshed.VariantId);
        Assert.Equal("None", refreshed.Tracking);
        var count = await f.CountAsync(receipt.Id, CountBody(v2, 2));
        Assert.NotNull(count.CountId);
    }

    [Fact]
    public async Task TwoPhonesCountingTheSameLineAdd()
    {
        var (f, v, _, receipt) = await ArrangeAsync("T-1");
        await using var _f = f;
        var (second, secondMember) = await f.SecondMemberAsync();
        using var __ = second;

        await f.CountAsync(receipt.Id, CountBody(v, 3));
        await f.CountAsync(receipt.Id, CountBody(v, 2), second);

        var mine = await f.GetReceiptAsync(receipt.Id);
        var key = Assert.Single(mine.Keys);
        Assert.Equal(5m, key.Total);
        Assert.Equal(3m, key.Mine);
        Assert.Equal(5m, mine.Lines.Single().CountingQty);
        Assert.Equal(2m, Assert.Single((await f.GetReceiptAsync(receipt.Id, second)).Keys).Mine);
        Assert.NotEqual(f.MemberId, secondMember);
    }

    [Fact]
    public async Task ARepeatedIdempotencyKeyCountsOnce()
    {
        var (f, v, _, receipt) = await ArrangeAsync("K-1");
        await using var _f = f;
        var key = Guid.NewGuid().ToString();

        // El mismo cuerpo: la clave repetida con otro cuerpo (otra hora de celular) es 409.
        var body = CountBody(v, 3);
        var first = await (await f.CountRawAsync(receipt.Id, body, key)).Content.ReadFromJsonAsync<ReceiptCountResultDto>(Ct);
        var second = await (await f.CountRawAsync(receipt.Id, body, key)).Content.ReadFromJsonAsync<ReceiptCountResultDto>(Ct);

        Assert.Equal(first!.CountId, second!.CountId);
        Assert.Equal(3m, second.KeyTotal);
        Assert.Equal(1L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.receipt_counts WHERE operation_key = @k", ("k", key)));
    }

    [Fact]
    public async Task ACountOnAConfirmedReceiptIsALateCount()
    {
        var (f, v, _, receipt) = await ArrangeAsync("L-1");
        await using var _f = f;
        await ExecuteAsync(f.Database, "UPDATE wms.receipts SET status = 'Confirmed', confirmed_by = @m, confirmed_at = now() WHERE id = @r", ("m", f.MemberId), ("r", receipt.Id));
        var key = Guid.NewGuid().ToString();

        var response = await f.CountRawAsync(receipt.Id, CountBody(v, 3), key);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<ReceiptCountResultDto>(Ct))!;
        Assert.Null(result.CountId);
        var incident = result.LateCountIncidentId!.Value;
        Assert.Equal("LateCount", await ScalarAsync<string>(f.Database, "SELECT type FROM wms.incidents WHERE id = @i", ("i", incident)));
        Assert.Equal(f.MemberId, await ScalarAsync<Guid>(f.Database, "SELECT reported_by FROM wms.incidents WHERE id = @i", ("i", incident)));
        Assert.Equal(key, await ScalarAsync<string>(f.Database, "SELECT operation_key FROM wms.incidents WHERE id = @i", ("i", incident)));
        Assert.Equal(3m, await ScalarAsync<decimal>(f.Database, "SELECT actual_qty FROM wms.incidents WHERE id = @i", ("i", incident)));
        Assert.Equal(0L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.receipt_counts WHERE receipt_id = @r", ("r", receipt.Id)));
    }

    [Fact]
    public async Task ACountWhenTheOrderWasCancelledIsALateCount()
    {
        await using var f = await CreateAsync();
        var v = await f.VariantAsync("C-1");
        var order = f.ConfirmedOrder(Line(v, 5));
        var receipt = await f.StartReceiptAsync((await f.OpenDocumentAsync(order.Id)).Id);
        f.Orders.SetStatus(order.Id, WmsPurchaseOrderStatus.Cancelled);

        var result = (await (await f.CountRawAsync(receipt.Id, CountBody(v, 2))).Content.ReadFromJsonAsync<ReceiptCountResultDto>(Ct))!;

        Assert.NotNull(result.LateCountIncidentId);
        Assert.Null(result.CountId);
    }

    [Fact]
    public async Task ACorrectionBelowZeroIs422()
    {
        var (f, v, _, receipt) = await ArrangeAsync("N-1");
        await using var _f = f;
        await f.CountAsync(receipt.Id, CountBody(v, 2));

        var response = await f.CountRawAsync(receipt.Id, CountBody(v, -3));

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.receipt.count_negative", await CodeOfAsync(response));
        var ok = await f.CountAsync(receipt.Id, CountBody(v, -2));
        Assert.Equal(0m, ok.KeyTotal);
    }

    [Fact]
    public async Task ALotTrackedVariantNeedsItsLotUnlessTheOperatorDoesNotKnowIt()
    {
        var (f, v, _, receipt) = await ArrangeAsync("LT-1");
        await using var _f = f;
        await f.SetTrackingAsync(v, "Lot");

        var missing = await f.CountRawAsync(receipt.Id, CountBody(v, 2));
        var unknown = await f.CountAsync(receipt.Id, CountBody(v, 2, lotUnknown: true));
        var withLot = await f.CountAsync(receipt.Id, CountBody(v, 1, lot: "L-9"));

        Assert.Equal("wms.lot.required", await CodeOfAsync(missing));
        Assert.NotNull(unknown.CountId);
        Assert.NotNull(withLot.CountId);
        Assert.True(await ScalarAsync<bool>(f.Database, "SELECT lot_unknown FROM wms.receipt_counts WHERE id = @c", ("c", unknown.CountId!.Value)));
    }

    [Fact]
    public async Task AnExpiryTrackedLotNeedsItsExpiry()
    {
        var (f, v, _, receipt) = await ArrangeAsync("LE-1");
        await using var _f = f;
        await f.SetTrackingAsync(v, "Lot", tracksExpiry: true);

        var response = await f.CountRawAsync(receipt.Id, CountBody(v, 2, lot: "L-1"));

        Assert.Equal("wms.lot.expiry_required", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ALotOnAVariantWithoutLotsIs422()
    {
        var (f, v, _, receipt) = await ArrangeAsync("LN-1");
        await using var _f = f;

        var response = await f.CountRawAsync(receipt.Id, CountBody(v, 2, lot: "L-1"));

        Assert.Equal("wms.lot.not_allowed", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ASerialVariantCannotBeReceived()
    {
        var (f, v, _, receipt) = await ArrangeAsync("SE-1");
        await using var _f = f;
        await f.SetTrackingAsync(v, "Serial");

        var response = await f.CountRawAsync(receipt.Id, CountBody(v, 1));

        Assert.Equal("wms.serial.required", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AServiceIsNotPhysical()
    {
        var (f, v, _, receipt) = await ArrangeAsync("SV-1");
        await using var _f = f;
        await ExecuteAsync(f.Database, "UPDATE catalog.products SET kind = 'Service' WHERE id = @v", ("v", v));

        var response = await f.CountRawAsync(receipt.Id, CountBody(v, 1));

        Assert.Equal("wms.inbound.not_physical", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AnUnknownVariantIs422()
    {
        var (f, _, _, receipt) = await ArrangeAsync("UV-1");
        await using var _f = f;

        var response = await f.CountRawAsync(receipt.Id, CountBody(Guid.CreateVersion7(), 1));

        Assert.Equal("wms.profile.variant_unknown", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AnExistingLotWithAnotherExpiryIs422()
    {
        var (f, v, _, receipt) = await ArrangeAsync("EX-1");
        await using var _f = f;
        await f.SetTrackingAsync(v, "Lot", tracksExpiry: true);
        await f.SeedLotAsync(v, "L-7", new DateOnly(2027, 1, 1));

        var wrong = await f.CountRawAsync(receipt.Id, CountBody(v, 1, lot: "L-7", expiresOn: new DateOnly(2027, 2, 2)));
        var right = await f.CountRawAsync(receipt.Id, CountBody(v, 1, lot: "L-7", expiresOn: new DateOnly(2027, 1, 1)));

        Assert.Equal("wms.lot.expiry_mismatch", await CodeOfAsync(wrong));
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
    }

    [Fact]
    public async Task ADecimalDeltaBeyondThePrecisionIs422()
    {
        var (f, v, _, receipt) = await ArrangeAsync("PR-1");
        await using var _f = f;

        var response = await f.CountRawAsync(receipt.Id, CountBody(v, 1.5m));

        Assert.Equal("wms.uom.precision_exceeded", await CodeOfAsync(response));
    }

    [Fact]
    public async Task PhotosOnlyWithDamagedAndOnlyEvidenceFiles()
    {
        var (f, v, _, receipt) = await ArrangeAsync("PH-1");
        await using var _f = f;
        var evidence = await IncidentTestSupport.SeedEvidenceFileAsync(f.Factory, Tenant);
        var other = await IncidentTestSupport.SeedEvidenceFileAsync(f.Factory, Tenant, FileOwnerType.User);

        var good = await f.CountRawAsync(receipt.Id, CountBody(v, 1, photos: [evidence]));
        var notEvidence = await f.CountRawAsync(receipt.Id, CountBody(v, 1, condition: "Damaged", photos: [other]));
        var damaged = await f.CountRawAsync(receipt.Id, CountBody(v, 1, condition: "Damaged", photos: [evidence]));

        Assert.Equal("wms.incident.evidence_invalid", await CodeOfAsync(good));
        Assert.Equal("wms.incident.evidence_invalid", await CodeOfAsync(notEvidence));
        Assert.Equal(HttpStatusCode.OK, damaged.StatusCode);
    }

    [Fact]
    public async Task ALineWithoutVariantCannotBeCounted()
    {
        await using var f = await CreateAsync();
        var v = await f.VariantAsync("NV-1");
        var orphan = Line(null, 3);
        var receipt = await f.StartReceiptAsync((await f.OpenDocumentAsync(f.ConfirmedOrder(Line(v, 5), orphan).Id)).Id);

        var response = await f.CountRawAsync(receipt.Id, CountBody(v, 1, lineId: orphan.LineId));

        Assert.Equal("wms.inbound.line_without_variant", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ALineOfAnotherVariantIsAFieldError()
    {
        await using var f = await CreateAsync();
        var v1 = await f.VariantAsync("OV-1");
        var v2 = await f.VariantAsync("OV-2");
        var l1 = Line(v1, 5);
        var receipt = await f.StartReceiptAsync((await f.OpenDocumentAsync(f.ConfirmedOrder(l1, Line(v2, 5)).Id)).Id);

        var response = await f.CountRawAsync(receipt.Id, CountBody(v2, 1, lineId: l1.LineId));

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
        Assert.Contains("sourceLineId", await BodyAsync(response), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ACountWithoutALineGoesToTheFirstLineOfThatVariant()
    {
        await using var f = await CreateAsync();
        var v = await f.VariantAsync("FL-1");
        var first = Line(v, 4);
        var second = Line(v, 6);
        var receipt = await f.StartReceiptAsync((await f.OpenDocumentAsync(f.ConfirmedOrder(first, second).Id)).Id);

        await f.CountAsync(receipt.Id, CountBody(v, 3));

        var read = await f.GetReceiptAsync(receipt.Id);
        Assert.Equal(first.LineId, Assert.Single(read.Keys).SourceLineId);
        Assert.Equal(3m, read.Lines.Single(line => line.SourceLineId == first.LineId).CountingQty);
        Assert.Equal(0m, read.Lines.Single(line => line.SourceLineId == second.LineId).CountingQty);
    }

    [Fact]
    public async Task AVariantOutsideTheOrderHasNoLine()
    {
        var (f, _, _, receipt) = await ArrangeAsync("OU-1");
        await using var _f = f;
        var stranger = await f.VariantAsync("OU-2");

        await f.CountAsync(receipt.Id, CountBody(stranger, 2));

        Assert.Null(Assert.Single((await f.GetReceiptAsync(receipt.Id)).Keys).SourceLineId);
    }

    [Fact]
    public async Task AnUnreadableLabelCountAlsoReportsTheIncident()
    {
        var (f, v, document, receipt) = await ArrangeAsync("UL-1");
        await using var _f = f;

        var result = await f.CountAsync(receipt.Id, CountBody(v, 2, unreadable: true));

        Assert.NotNull(result.CountId);
        var incident = result.UnreadableLabelIncidentId!.Value;
        Assert.Equal("UnreadableLabel", await ScalarAsync<string>(f.Database, "SELECT type FROM wms.incidents WHERE id = @i", ("i", incident)));
        Assert.Equal(document.Id, await ScalarAsync<Guid>(f.Database, "SELECT inbound_document_id FROM wms.incidents WHERE id = @i", ("i", incident)));
        Assert.Equal(receipt.Id, await ScalarAsync<Guid>(f.Database, "SELECT receipt_id FROM wms.incidents WHERE id = @i", ("i", incident)));
    }

    [Fact]
    public async Task CountingDoesNotBumpTheReceiptVersion()
    {
        var (f, v, _, receipt) = await ArrangeAsync("VE-1");
        await using var _f = f;

        await f.CountAsync(receipt.Id, CountBody(v, 2));
        await f.CountAsync(receipt.Id, CountBody(v, 1));

        Assert.Equal(receipt.Version, await ScalarAsync<long>(f.Database, "SELECT version FROM wms.receipts WHERE id = @r", ("r", receipt.Id)));
        Assert.Equal(receipt.Version, (await f.GetReceiptAsync(receipt.Id)).Version);
    }

    [Fact]
    public async Task WithReceivingOffCountingIs422()
    {
        var (f, v, _, receipt) = await ArrangeAsync("OF-1");
        await using var _f = f;
        await f.SetReceivingAsync(false);

        var response = await f.CountRawAsync(receipt.Id, CountBody(v, 1));

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.receiving_disabled", await CodeOfAsync(response));
    }
}
