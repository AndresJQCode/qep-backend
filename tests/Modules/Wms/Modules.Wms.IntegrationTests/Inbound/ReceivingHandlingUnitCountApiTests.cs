using System.Net;
using Modules.Wms.Application;
using Modules.Wms.IntegrationTests.Outbound;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Spec T3b R2: contar dentro de una placa y confirmar. La placa entra en la clave de suma, el saldo nace con
/// <c>handling_unit_id</c> en el muelle, la placa queda <c>Active</c> con saldo o <c>Closed</c> vacía, y lo de una placa no se cruza ni genera
/// <c>Putaway</c> suelto: T4b le genera uno de placa.</summary>
public sealed class ReceivingHandlingUnitCountApiTests
{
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

    private static Task<long> PutawayTasksAsync(ReceivingFixture f, Guid receiptId) =>
        ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.tasks WHERE type = 'Putaway' AND source_id = @r", ("r", receiptId));

    [Fact]
    public async Task TwoOperatorsCountingTheSamePalletAddUpInItsKey()
    {
        var s = await ArrangeAsync("HUC-TWO-1");
        await using var _ = s.F;
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        var (second, _) = await s.F.SecondMemberAsync();

        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, handlingUnitId: pallet.Id));
        var other = await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4, handlingUnitId: pallet.Id), second);
        var loose = await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2));

        Assert.Equal((7m, 2m), (other.KeyTotal, loose.KeyTotal));
        var receipt = await s.F.GetReceiptAsync(s.Receipt.Id);
        var inPallet = Assert.Single(receipt.Keys, key => key.HandlingUnitId == pallet.Id);
        var outside = Assert.Single(receipt.Keys, key => key.HandlingUnitId is null);
        Assert.Equal((7m, 3m, pallet.Code), (inPallet.Total, inPallet.Mine, inPallet.HandlingUnitCode));
        Assert.Equal((2m, (string?)null), (outside.Total, outside.HandlingUnitCode));
        Assert.Equal(
            (pallet.Id, pallet.Code, "Pallet", "Building"),
            Assert.Single(receipt.HandlingUnits) is var unit ? (unit.Id, unit.Code, unit.Kind, unit.Status) : default);
    }

    [Fact]
    public async Task UndoingInsideAPalletCannotSubtractTheLooseCount()
    {
        var s = await ArrangeAsync("HUC-UNDO-1");
        await using var _ = s.F;
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 5));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2, handlingUnitId: pallet.Id));

        var tooMuch = await s.F.CountRawAsync(s.Receipt.Id, CountBody(s.Variant, -3, handlingUnitId: pallet.Id));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.receipt.count_negative"), (tooMuch.StatusCode, await CodeOfAsync(tooMuch)));
    }

    [Fact]
    public async Task AUnitThatIsNotOfThisReceiptIs422()
    {
        var s = await ArrangeAsync("HUC-INV-1");
        await using var _ = s.F;
        var otherDocument = await s.F.OpenDocumentAsync(s.F.ConfirmedOrder(Line(s.Variant, 5)).Id);
        var otherReceipt = await s.F.StartReceiptAsync(otherDocument.Id);
        var foreign = await s.F.OpenUnitAsync(otherReceipt.Id);

        var fromOtherReceipt = await s.F.CountRawAsync(s.Receipt.Id, CountBody(s.Variant, 1, handlingUnitId: foreign.Id));
        var unknown = await s.F.CountRawAsync(s.Receipt.Id, CountBody(s.Variant, 1, handlingUnitId: Guid.NewGuid()));

        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "wms.receipt.handling_unit_invalid"),
            (fromOtherReceipt.StatusCode, await CodeOfAsync(fromOtherReceipt)));
        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "wms.receipt.handling_unit_invalid"), (unknown.StatusCode, await CodeOfAsync(unknown)));
        Assert.Equal(0L, await ScalarAsync<long>(
            s.F.Database, "SELECT count(*) FROM wms.receipt_counts WHERE receipt_id = @r", ("r", s.Receipt.Id)));
    }

    [Fact]
    public async Task DamagedInsideAUnitIs422()
    {
        var s = await ArrangeAsync("HUC-DMG-1");
        await using var _ = s.F;
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);

        var response = await s.F.CountRawAsync(s.Receipt.Id, CountBody(s.Variant, 1, condition: "Damaged", handlingUnitId: pallet.Id));

        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "wms.receipt.handling_unit_damaged"), (response.StatusCode, await CodeOfAsync(response)));
    }

    [Fact]
    public async Task ConfirmingPostsThePalletStockInTheDockAndLeavesItActive()
    {
        var s = await ArrangeAsync("HUC-CONF-1");
        await using var _ = s.F;
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        var empty = await s.F.OpenUnitAsync(s.Receipt.Id, "Box");
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 9, handlingUnitId: pallet.Id));

        var confirmation = await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        // 10 esperados: 4 sueltos y 6 del palet entran Received; los 3 de más se quedan en el palet en cuarentena.
        Assert.Equal((6m, 3m), (await s.F.OnHandInUnitAsync(pallet.Id, "Received"), await s.F.OnHandInUnitAsync(pallet.Id, "Quarantine")));
        Assert.Equal(10m, await s.F.OnHandAtDockAsync(s.Variant, "Received"));
        Assert.Equal(("Active", "Closed"), (await s.F.UnitStatusAsync(pallet.Id), await s.F.UnitStatusAsync(empty.Id)));
        Assert.Equal(
            await s.F.DockAsync(),
            await ScalarAsync<Guid>(s.F.Database, "SELECT current_location_id FROM wms.handling_units WHERE id = @u", ("u", pallet.Id)));
        Assert.Equal(
            [(pallet.Id, "Active"), (empty.Id, "Closed")],
            confirmation.HandlingUnits.OrderBy(unit => unit.Kind == "Box").Select(unit => (unit.Id, unit.Status)));

        // Sólo lo suelto va a Putaway: lo del palet espera en el muelle (D-4).
        Assert.Equal(1L, await PutawayTasksAsync(s.F, s.Receipt.Id));
        Assert.Equal(4m, await ScalarAsync<decimal>(
            s.F.Database,
            "SELECT coalesce(sum(l.quantity_planned), 0) FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id WHERE t.type = 'Putaway' AND t.source_id = @r",
            ("r", s.Receipt.Id)));

        // La novedad del sobrante guarda la placa.
        Assert.Equal(pallet.Id, await ScalarAsync<Guid>(
            s.F.Database, "SELECT handling_unit_id FROM wms.incidents WHERE type = 'OverReceipt' AND receipt_id = @r", ("r", s.Receipt.Id)));
    }

    [Fact]
    public async Task ConfirmingTwiceWithThePalletReturnsTheSameAnswer()
    {
        var s = await ArrangeAsync("HUC-SK-1");
        await using var _ = s.F;
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 5, handlingUnitId: pallet.Id));

        var first = await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var second = await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal((first.BatchId, "Active"), (second.BatchId, Assert.Single(second.HandlingUnits).Status));
        Assert.Equal(5m, await s.F.OnHandInUnitAsync(pallet.Id, "Received"));
        // T4b §5.2: el palet listo recibe un Putaway de placa, una sola vez.
        Assert.Equal(1L, await PutawayTasksAsync(s.F, s.Receipt.Id));
    }

    [Fact]
    public async Task OnlyEmptyUnitsAndNoCountIsStillAnEmptyReceipt()
    {
        var s = await ArrangeAsync("HUC-EMPTY-1");
        await using var _ = s.F;
        await s.F.OpenUnitAsync(s.Receipt.Id);

        var response = await s.F.ConfirmRawAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.receipt.empty"), (response.StatusCode, await CodeOfAsync(response)));
    }

    [Fact]
    public async Task TheDocumentSummaryCountsTheReceiptUnits()
    {
        var s = await ArrangeAsync("HUC-SUM-1");
        await using var _ = s.F;
        await s.F.OpenUnitAsync(s.Receipt.Id);
        await s.F.OpenUnitAsync(s.Receipt.Id, "Box");

        var document = await s.F.GetDocumentAsync(s.Document.Id);

        Assert.Equal(2, Assert.Single(document.Receipts, receipt => receipt.Id == s.Receipt.Id).HandlingUnitCount);
    }

    [Fact]
    public async Task WhatArrivesInAPalletIsNotCrossDocked()
    {
        await using var x = await CrossDockFixture.CreateAsync();
        await x.ShortOrderAsync(5);
        var document = await x.Receiving.OpenDocumentAsync(x.Receiving.ConfirmedOrder(Line(x.Variant, 5)).Id);
        var receipt = await x.Receiving.StartReceiptAsync(document.Id);
        var pallet = await x.Receiving.OpenUnitAsync(receipt.Id);
        await x.Receiving.CountAsync(receipt.Id, CountBody(x.Variant, 5, handlingUnitId: pallet.Id));

        await x.Receiving.ConfirmAsync(receipt.Id, receipt.Version);

        Assert.Equal(string.Empty, await x.TaskQuantitiesAsync("CrossDock"));
        // T4b §5.2: sólo el Putaway de placa (cantidad 1), sin uno suelto por la variante.
        Assert.Equal("1", await x.TaskQuantitiesAsync("Putaway"));
        Assert.Equal(5m, await x.Receiving.OnHandInUnitAsync(pallet.Id, "Received"));
    }
}
