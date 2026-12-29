using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Spec T3b R1: el palet y la placa de recepción. Se abre en el muelle, nace <c>Building</c> con la recepción como origen, y
/// descartar la recepción la cierra.</summary>
public sealed class ReceivingHandlingUnitApiTests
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
    public async Task OpeningABoxAndAPalletPutsThemBuildingInTheDock()
    {
        var s = await ArrangeAsync("HU-OPEN-1");
        await using var _ = s.F;

        var response = await s.F.OpenUnitRawAsync(s.Receipt.Id, "Pallet");
        var box = await s.F.OpenUnitAsync(s.Receipt.Id, "Box");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var pallet = (await response.Content.ReadFromJsonAsync<HandlingUnitDto>(Ct))!;
        Assert.Equal(
            ("Pallet", "Building", await s.F.DockAsync(), "Receipt", (Guid?)s.Receipt.Id, (Guid?)s.Document.Id, s.Document.SourceNumber),
            (pallet.Kind, pallet.Status, pallet.LocationId, pallet.SourceType, pallet.ReceiptId, pallet.InboundDocumentId, pallet.PurchaseOrderNumber));
        Assert.Empty(pallet.Contents);
        Assert.Null(pallet.OutboundOrderId);
        Assert.Matches("^HU:[0-9A-F]{12}$", pallet.Code);
        Assert.Equal(("Box", "Building"), (box.Kind, box.Status));
        Assert.Equal(
            "Receipt",
            await ScalarAsync<string>(s.F.Database, "SELECT source_type FROM wms.handling_units WHERE id = @u", ("u", pallet.Id)));
        Assert.Equal(1, await CountAuditEntriesAsync(s.F.Factory, "wms.handling_unit.opened", pallet.Id.ToString()));

        // La placa se lee como cualquier otra, por id y por código.
        var read = (await s.F.Manager.GetFromJsonAsync<HandlingUnitDto>($"{s.F.Url}/handling-units/{pallet.Id}", Ct))!;
        Assert.Equal(("Receipt", (Guid?)s.Receipt.Id, s.Document.SourceNumber), (read.SourceType, read.ReceiptId, read.PurchaseOrderNumber));
    }

    [Fact]
    public async Task RepeatingTheOpeningWithTheSameKeyReturnsTheSameUnit()
    {
        var s = await ArrangeAsync("HU-IK-1");
        await using var _ = s.F;
        var key = Guid.NewGuid().ToString();

        var first = await s.F.OpenUnitRawAsync(s.Receipt.Id, "Box", key);
        var again = await s.F.OpenUnitRawAsync(s.Receipt.Id, "Box", key);

        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        Assert.Equal(
            (await first.Content.ReadFromJsonAsync<HandlingUnitDto>(Ct))!.Id,
            (await again.Content.ReadFromJsonAsync<HandlingUnitDto>(Ct))!.Id);
        Assert.Equal(1L, await ScalarAsync<long>(
            s.F.Database, "SELECT count(*) FROM wms.handling_units WHERE source_id = @r", ("r", s.Receipt.Id)));
    }

    [Fact]
    public async Task OpeningInAReceiptThatIsNotCountingIs422()
    {
        var s = await ArrangeAsync("HU-NC-1");
        await using var _ = s.F;
        Assert.True((await s.F.DiscardRawAsync(s.Receipt.Id, s.Receipt.Version)).IsSuccessStatusCode);

        var response = await s.F.OpenUnitRawAsync(s.Receipt.Id);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.receipt.not_counting"), (response.StatusCode, await CodeOfAsync(response)));
    }

    [Fact]
    public async Task AnUnknownKindIsAValidationError()
    {
        var s = await ArrangeAsync("HU-KIND-1");
        await using var _ = s.F;

        var response = await s.F.OpenUnitRawAsync(s.Receipt.Id, "Crate");

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "validation.failed"), (response.StatusCode, await CodeOfAsync(response)));
    }

    [Fact]
    public async Task DiscardingTheReceiptClosesItsBuildingUnits()
    {
        var s = await ArrangeAsync("HU-DISC-1");
        await using var _ = s.F;
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        var box = await s.F.OpenUnitAsync(s.Receipt.Id, "Box");

        var discarded = await s.F.DiscardRawAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.True(discarded.IsSuccessStatusCode, await BodyAsync(discarded));
        Assert.Equal(("Closed", "Closed"), (await s.F.UnitStatusAsync(pallet.Id), await s.F.UnitStatusAsync(box.Id)));
        Assert.Equal(0L, await ScalarAsync<long>(
            s.F.Database, "SELECT count(*) FROM wms.handling_units WHERE source_id = @r AND closed_at IS NULL", ("r", s.Receipt.Id)));
    }
}
