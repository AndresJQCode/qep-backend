using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Modules.Wms.IntegrationTests.Incidents;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Resolver las novedades de recepción (spec T3a §5.4, §6.4, §6.5, §10b.12 a 14, §12 B1, Q2).</summary>
public sealed class ReceivingIncidentResolutionApiTests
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

    private static async Task<Guid> ConfirmAndFindAsync(Setup s, string type)
    {
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        return (await s.F.IncidentsOfAsync(s.Document.Id, type))[0].Id;
    }

    private static async Task<IncidentDto> GetAsync(ReceivingFixture f, Guid incidentId) =>
        (await f.Manager.GetFromJsonAsync<IncidentDto>($"{f.Url}/incidents/{incidentId}", Ct))!;

    private static async Task<HttpResponseMessage> ResolveRawAsync(
        ReceivingFixture f,
        Guid incidentId,
        string resolution,
        string? note = null,
        string? lotCode = null,
        DateOnly? expiresOn = null,
        HttpClient? client = null)
    {
        var incident = await GetAsync(f, incidentId);
        return await (client ?? f.Manager).PostAsJsonAsync(
            $"{f.Url}/incidents/{incidentId}/resolve",
            new { version = incident.Version, resolution, note, lotCode, expiresOn },
            Ct);
    }

    [Fact]
    public async Task AcceptingAnOverReceiptMovesItToReceivedAndAddsToTheLine()
    {
        var s = await ArrangeAsync("AO-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 12));
        var over = await ConfirmAndFindAsync(s, "OverReceipt");

        var response = await ResolveRawAsync(s.F, over, "AcceptIntoStock");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var resolution = (await response.Content.ReadFromJsonAsync<IncidentResolutionDto>(Ct))!;
        Assert.NotNull(resolution.BatchId);
        Assert.Equal(12m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
        Assert.Equal(0m, await s.F.OnHandAtDockAsync(s.Variant, "Quarantine"));
        var line = (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single();
        Assert.Equal(12m, line.ReceivedQty);
        Assert.Equal(0m, line.QuarantinedQty);
        Assert.Equal("StatusChange", await ScalarAsync<string>(
            s.F.Database, "SELECT DISTINCT reason FROM wms.stock_movements WHERE batch_id = @b", ("b", resolution.BatchId!.Value)));
        Assert.Equal("Resolved", (await GetAsync(s.F, over)).Status);
    }

    [Fact]
    public async Task TheConfirmerCanAcceptTheOverReceiptOfTheirConfirmation()
    {
        var s = await ArrangeAsync("CF-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 11));
        var over = await ConfirmAndFindAsync(s, "OverReceipt");

        // El sistema la reportó (ReportedBy = Guid.Empty): quien confirmó puede resolverla.
        Assert.Equal(Guid.Empty, (await GetAsync(s.F, over)).ReportedBy);
        Assert.Equal(HttpStatusCode.OK, (await ResolveRawAsync(s.F, over, "AcceptIntoStock")).StatusCode);
    }

    [Fact]
    public async Task ReturningAnOverReceiptSendsItBackToTheSupplier()
    {
        var s = await ArrangeAsync("RT-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 12));
        var over = await ConfirmAndFindAsync(s, "OverReceipt");

        var response = await ResolveRawAsync(s.F, over, "ReturnToSupplier", note: "Se devuelve al transportador.");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var batch = (await response.Content.ReadFromJsonAsync<IncidentResolutionDto>(Ct))!.BatchId!.Value;
        Assert.Equal(0m, await s.F.OnHandAtDockAsync(s.Variant, "Quarantine"));
        Assert.Equal(10m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
        Assert.Equal(-10m, await s.F.OnHandAtSupplierAsync(s.Variant));
        Assert.Equal("ReturnToSupplier", await ScalarAsync<string>(
            s.F.Database, "SELECT DISTINCT reason FROM wms.stock_movements WHERE batch_id = @b", ("b", batch)));
        var line = (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single();
        Assert.Equal(0m, line.QuarantinedQty);
        Assert.Equal(10m, line.ReceivedQty);
    }

    [Fact]
    public async Task ReturningWithoutANoteIs422()
    {
        var s = await ArrangeAsync("NN-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 12));
        var over = await ConfirmAndFindAsync(s, "OverReceipt");

        var response = await ResolveRawAsync(s.F, over, "ReturnToSupplier");

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.incident.invalid", await CodeOfAsync(response));
        Assert.Equal(2m, await s.F.OnHandAtDockAsync(s.Variant, "Quarantine"));
    }

    [Fact]
    public async Task WritingOffDamagedSendsItToAdjustment()
    {
        var s = await ArrangeAsync("WO-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, condition: "Damaged"));
        var damaged = await ConfirmAndFindAsync(s, "DamagedOnReceipt");

        var response = await ResolveRawAsync(s.F, damaged, "WriteOff", note: "Aplastadas.");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var batch = (await response.Content.ReadFromJsonAsync<IncidentResolutionDto>(Ct))!.BatchId!.Value;
        Assert.Equal(0m, await s.F.OnHandAtDockAsync(s.Variant, "Damaged"));
        Assert.Equal("WriteOff", await ScalarAsync<string>(
            s.F.Database, "SELECT DISTINCT reason FROM wms.stock_movements WHERE batch_id = @b", ("b", batch)));
        Assert.Equal(0m, (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single().DamagedQty);
        Assert.Equal(3m, await ScalarAsync<decimal>(
            s.F.Database,
            "SELECT coalesce(sum(b.on_hand), 0) FROM wms.stock_balances b JOIN wms.locations l ON l.id = b.location_id WHERE l.role = 'Adjustment' AND b.variant_id = @v",
            ("v", s.Variant)));
    }

    [Fact]
    public async Task AcceptingDamagedLeavesItAtTheDock()
    {
        var s = await ArrangeAsync("AD-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, condition: "Damaged"));
        var damaged = await ConfirmAndFindAsync(s, "DamagedOnReceipt");

        var response = await ResolveRawAsync(s.F, damaged, "Accept");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null((await response.Content.ReadFromJsonAsync<IncidentResolutionDto>(Ct))!.BatchId);
        Assert.Equal(3m, await s.F.OnHandAtDockAsync(s.Variant, "Damaged"));
    }

    [Fact]
    public async Task ReturningDamagedSendsItBackToTheSupplier()
    {
        var s = await ArrangeAsync("RD-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, condition: "Damaged"));
        var damaged = await ConfirmAndFindAsync(s, "DamagedOnReceipt");

        var response = await ResolveRawAsync(s.F, damaged, "ReturnToSupplier", note: "Devolución.");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0m, await s.F.OnHandAtDockAsync(s.Variant, "Damaged"));
        Assert.Equal(0m, await s.F.OnHandAtSupplierAsync(s.Variant));
        Assert.Equal(0m, (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single().DamagedQty);
    }

    [Fact]
    public async Task AcceptingAnUnexpectedItemMovesItToReceivedWithoutALine()
    {
        var s = await ArrangeAsync("UX-1");
        await using var _ = s.F;
        var stranger = await s.F.VariantAsync("UX-2");
        await s.F.CountAsync(s.Receipt.Id, CountBody(stranger, 3));
        var unexpected = await ConfirmAndFindAsync(s, "UnexpectedItem");

        var response = await ResolveRawAsync(s.F, unexpected, "AcceptIntoStock");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3m, await s.F.OnHandAtDockAsync(stranger, "Received"));
        Assert.Equal(0m, await s.F.OnHandAtDockAsync(stranger, "Quarantine"));
        Assert.Equal(0m, (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single().ReceivedQty);
    }

    [Fact]
    public async Task CompletingTheLotPostsWithThatLot()
    {
        var s = await ArrangeAsync("CL-1");
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot");
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, lotUnknown: true));
        var missing = await ConfirmAndFindAsync(s, "LotMissing");
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        var response = await ResolveRawAsync(s.F, missing, "CompleteLot", lotCode: "L-9", client: other);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
        Assert.Equal(
            "Received:3.000000:L-9",
            await ScalarAsync<string>(
                s.F.Database,
                "SELECT string_agg(b.status || ':' || b.on_hand || ':' || coalesce(l.code, 'sin-lote'), ',') FROM wms.stock_balances b LEFT JOIN wms.lots l ON l.id = b.lot_id WHERE b.variant_id = @v AND b.location_id = (SELECT receiving_dock_id FROM wms.warehouses WHERE id = @w)",
                ("v", s.Variant),
                ("w", s.F.WarehouseId)));
        Assert.Equal(3m, (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single().ReceivedQty);
    }

    [Fact]
    public async Task CompletingTheLotOfADamagedCountPostsItAsDamaged()
    {
        var s = await ArrangeAsync("CD-1");
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot");
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2, condition: "Damaged", lotUnknown: true));
        var missing = await ConfirmAndFindAsync(s, "LotMissing");
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        var response = await ResolveRawAsync(s.F, missing, "CompleteLot", lotCode: "L-D", client: other);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2m, await s.F.OnHandAtDockAsync(s.Variant, "Damaged"));
        Assert.Equal(0m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
        Assert.Single(await s.F.IncidentsOfAsync(s.Document.Id, "DamagedOnReceipt"));
        Assert.Equal(2m, (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single().DamagedQty);
    }

    [Fact]
    public async Task CompletingTheLotOverWhatIsMissingCreatesAnOverReceipt()
    {
        var s = await ArrangeAsync("CO-1", expected: 2);
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot");
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 5, lotUnknown: true));
        var missing = await ConfirmAndFindAsync(s, "LotMissing");
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        await ResolveRawAsync(s.F, missing, "CompleteLot", lotCode: "L-5", client: other);

        Assert.Equal(2m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
        Assert.Equal(3m, await s.F.OnHandAtDockAsync(s.Variant, "Quarantine"));
        var over = Assert.Single(await s.F.IncidentsOfAsync(s.Document.Id, "OverReceipt"));
        Assert.Equal(Guid.Empty, over.ReportedBy);
    }

    [Fact]
    public async Task CompletingTheLotNeedsALotCodeAndAMatchingExpiry()
    {
        var s = await ArrangeAsync("CE-1");
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot", tracksExpiry: true);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, lotUnknown: true));
        var missing = await ConfirmAndFindAsync(s, "LotMissing");
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        var noLot = await ResolveRawAsync(s.F, missing, "CompleteLot", client: other);
        var noExpiry = await ResolveRawAsync(s.F, missing, "CompleteLot", lotCode: "L-1", client: other);

        Assert.Equal("wms.lot.required", await CodeOfAsync(noLot));
        Assert.Equal("wms.lot.expiry_required", await CodeOfAsync(noExpiry));
    }

    [Fact]
    public async Task TheCounterCannotCompleteTheirOwnLotMissing()
    {
        var s = await ArrangeAsync("SR-1");
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot");
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, lotUnknown: true));
        var missing = await ConfirmAndFindAsync(s, "LotMissing");
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        var own = await ResolveRawAsync(s.F, missing, "CompleteLot", lotCode: "L-1");
        var another = await ResolveRawAsync(s.F, missing, "CompleteLot", lotCode: "L-1", client: other);

        Assert.Equal((HttpStatusCode)422, own.StatusCode);
        Assert.Equal("wms.incident.self_resolution", await CodeOfAsync(own));
        Assert.Equal(HttpStatusCode.OK, another.StatusCode);
    }

    [Fact]
    public async Task AcceptingALateCountAppliesItAsAConfirmationOfThatCount()
    {
        var s = await ArrangeAsync("LA-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var late = await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3));
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        var own = await ResolveRawAsync(s.F, late.LateCountIncidentId!.Value, "AcceptIntoStock");
        var accepted = await ResolveRawAsync(s.F, late.LateCountIncidentId.Value, "AcceptIntoStock", client: other);

        Assert.Equal("wms.incident.self_resolution", await CodeOfAsync(own));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(7m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
        Assert.Equal(7m, (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single().ReceivedQty);
    }

    [Fact]
    public async Task ALateCountOnAClosedDocumentIsOnlyRejected()
    {
        var s = await ArrangeAsync("LR-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 10));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var document = await s.F.GetDocumentAsync(s.Document.Id);
        await s.F.Manager.PostAsJsonAsync($"{s.F.Url}/inbound-documents/{document.Id}/close", new { version = document.Version, acceptShortfall = false }, Ct);
        var late = await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2));
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        var accept = await ResolveRawAsync(s.F, late.LateCountIncidentId!.Value, "AcceptIntoStock", client: other);
        var incident = await GetAsync(s.F, late.LateCountIncidentId.Value);
        var reject = await other.PostAsJsonAsync(
            $"{s.F.Url}/incidents/{incident.Id}/reject", new { version = incident.Version, note = "Llegó tarde." }, Ct);

        Assert.Equal((HttpStatusCode)422, accept.StatusCode);
        Assert.Equal("wms.incident.resolution_not_allowed", await CodeOfAsync(accept));
        Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
        Assert.Equal(10m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
    }

    [Fact]
    public async Task ALotMissingCanBeRejected()
    {
        var s = await ArrangeAsync("MR-1");
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot");
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, lotUnknown: true));
        var missing = await ConfirmAndFindAsync(s, "LotMissing");
        var incident = await GetAsync(s.F, missing);

        var reject = await s.F.Manager.PostAsJsonAsync(
            $"{s.F.Url}/incidents/{missing}/reject", new { version = incident.Version, note = "No era de esta orden." }, Ct);

        Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
        Assert.Equal("Rejected", (await GetAsync(s.F, missing)).Status);
    }

    [Fact]
    public async Task WithReceivingOffResolvingAReceivingIncidentIs422()
    {
        var s = await ArrangeAsync("OF-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 12));
        var over = await ConfirmAndFindAsync(s, "OverReceipt");
        await s.F.SetReceivingAsync(false);

        var response = await ResolveRawAsync(s.F, over, "AcceptIntoStock");

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.receiving_disabled", await CodeOfAsync(response));
    }

    [Fact]
    public async Task TheIncidentShowsItsInboundIdsAndHasEvidence()
    {
        var s = await ArrangeAsync("EV-1");
        await using var _ = s.F;
        var photo = await IncidentTestSupport.SeedEvidenceFileAsync(s.F.Factory, Tenant);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2, condition: "Damaged", photos: [photo]));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 12));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var damaged = (await s.F.IncidentsOfAsync(s.Document.Id, "DamagedOnReceipt")).Single().Id;
        var over = (await s.F.IncidentsOfAsync(s.Document.Id, "OverReceipt")).Single().Id;

        var withPhoto = await GetAsync(s.F, damaged);
        var without = await GetAsync(s.F, over);

        Assert.True(withPhoto.HasEvidence);
        Assert.False(without.HasEvidence);
        Assert.Equal(s.Document.Id, withPhoto.InboundDocumentId);
        Assert.Equal(s.Receipt.Id, withPhoto.ReceiptId);
        Assert.Equal("Accept,ReturnToSupplier,WriteOff", string.Join(',', withPhoto.AllowedResolutions.Order()));
        Assert.Equal("AcceptIntoStock,ReturnToSupplier", string.Join(',', without.AllowedResolutions.Order()));
    }
}
