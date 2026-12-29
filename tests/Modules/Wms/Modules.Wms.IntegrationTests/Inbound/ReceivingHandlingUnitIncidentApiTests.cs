using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Spec T3b R3: las novedades de una placa se resuelven con la clave de la placa, el conteo tardío entra en la placa si sigue
/// <c>Active</c> (si no, suelto), y la recepción imprime las etiquetas de sus placas con el tipo, la orden y el proveedor.</summary>
public sealed class ReceivingHandlingUnitIncidentApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(ReceivingFixture F, Guid Variant, Guid LineId, InboundDocumentDto Document, ReceiptDto Receipt);

    private static async Task<Setup> ArrangeAsync(string code, decimal expected = 10, Action<IServiceCollection>? configure = null)
    {
        var f = await CreateAsync(configure: configure);
        return await DisposeOnFailureAsync(f.DisposeAsync, async () =>
        {
            var variant = await f.VariantAsync(code);
            var line = Line(variant, expected);
            var document = await f.OpenDocumentAsync(f.ConfirmedOrder(line).Id);
            return new Setup(f, variant, line.LineId, document, await f.StartReceiptAsync(document.Id));
        });
    }

    private static async Task<HttpResponseMessage> ResolveRawAsync(
        ReceivingFixture f, Guid incidentId, string resolution, string? note = null, HttpClient? client = null)
    {
        var incident = (await f.Manager.GetFromJsonAsync<IncidentDto>($"{f.Url}/incidents/{incidentId}", Ct))!;
        return await (client ?? f.Manager).PostAsJsonAsync(
            $"{f.Url}/incidents/{incidentId}/resolve", new { version = incident.Version, resolution, note }, Ct);
    }

    private static Task<Guid> IncidentOfAsync(ReceivingFixture f, Guid receiptId, string type) =>
        ScalarAsync<Guid>(f.Database, "SELECT id FROM wms.incidents WHERE receipt_id = @r AND type = @t", ("r", receiptId), ("t", type));

    private static Task<decimal> LooseAtDockAsync(ReceivingFixture f, Guid variant, string status) =>
        ScalarAsync<decimal>(
            f.Database,
            """
            SELECT coalesce(sum(on_hand), 0) FROM wms.stock_balances
            WHERE handling_unit_id IS NULL AND variant_id = @v AND status = @s
              AND location_id = (SELECT receiving_dock_id FROM wms.warehouses WHERE id = @w)
            """,
            ("v", variant),
            ("s", status),
            ("w", f.WarehouseId));

    /// <summary>10 esperados: 10 sueltos y 3 en el palet, que se queda sólo con el sobrante en cuarentena.</summary>
    private static async Task<(HandlingUnitDto Pallet, Guid Over)> PalletWithOnlyTheSurplusAsync(Setup s)
    {
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 10));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, handlingUnitId: pallet.Id));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        return (pallet, await IncidentOfAsync(s.F, s.Receipt.Id, "OverReceipt"));
    }

    [Fact]
    public async Task ReturningThePalletSurplusEmptiesAndClosesIt()
    {
        var s = await ArrangeAsync("HUI-RET-1");
        await using var _ = s.F;
        var (pallet, over) = await PalletWithOnlyTheSurplusAsync(s);
        Assert.Equal((3m, "Active"), (await s.F.OnHandInUnitAsync(pallet.Id, "Quarantine"), await s.F.UnitStatusAsync(pallet.Id)));

        var response = await ResolveRawAsync(s.F, over, "ReturnToSupplier", note: "Se devuelve al transportador.");

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Equal((0m, "Closed"), (await s.F.OnHandInUnitAsync(pallet.Id, "Quarantine"), await s.F.UnitStatusAsync(pallet.Id)));
        Assert.Equal(10m, await LooseAtDockAsync(s.F, s.Variant, "Received"));
    }

    [Fact]
    public async Task AcceptingThePalletSurplusLeavesItReceivedInThePalletWithItsPlacaPutaway()
    {
        var s = await ArrangeAsync("HUI-ACC-1");
        await using var _ = s.F;
        var (pallet, over) = await PalletWithOnlyTheSurplusAsync(s);

        var response = await ResolveRawAsync(s.F, over, "AcceptIntoStock");

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Equal((3m, 0m), (await s.F.OnHandInUnitAsync(pallet.Id, "Received"), await s.F.OnHandInUnitAsync(pallet.Id, "Quarantine")));
        Assert.Equal("Active", await s.F.UnitStatusAsync(pallet.Id));
        // T4b §5.2: sin Putaway suelto; el palet, ya listo, recibe el suyo de placa.
        Assert.Equal(pallet.Id, await ScalarAsync<Guid>(
            s.F.Database,
            "SELECT l.handling_unit_id FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id WHERE t.type = 'Putaway' AND t.source_id = @i AND l.variant_id IS NULL",
            ("i", over)));
        Assert.Equal(1L, await ScalarAsync<long>(
            s.F.Database, "SELECT count(*) FROM wms.tasks WHERE type = 'Putaway' AND source_id = @i", ("i", over)));
    }

    [Fact]
    public async Task ALateCountEntersThePalletWhileItIsActiveAndLooseOnceItIsClosed()
    {
        var s = await ArrangeAsync("HUI-LATE-1", expected: 20);
        await using var _ = s.F;
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        var box = await s.F.OpenUnitAsync(s.Receipt.Id, "Box");
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4, handlingUnitId: pallet.Id));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        Assert.Equal(("Active", "Closed"), (await s.F.UnitStatusAsync(pallet.Id), await s.F.UnitStatusAsync(box.Id)));

        var intoPallet = await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2, handlingUnitId: pallet.Id));
        var intoBox = await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 5, handlingUnitId: box.Id));
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        var first = await ResolveRawAsync(s.F, intoPallet.LateCountIncidentId!.Value, "AcceptIntoStock", client: other);
        var second = await ResolveRawAsync(s.F, intoBox.LateCountIncidentId!.Value, "AcceptIntoStock", client: other);

        Assert.True(first.IsSuccessStatusCode, await BodyAsync(first));
        Assert.True(second.IsSuccessStatusCode, await BodyAsync(second));
        Assert.Equal(6m, await s.F.OnHandInUnitAsync(pallet.Id, "Received"));
        Assert.Equal((0m, "Closed"), (await s.F.OnHandInUnitAsync(box.Id, "Received"), await s.F.UnitStatusAsync(box.Id)));
        Assert.Equal(5m, await LooseAtDockAsync(s.F, s.Variant, "Received"));
        Assert.Equal(box.Id, await ScalarAsync<Guid>(
            s.F.Database, "SELECT handling_unit_id FROM wms.incidents WHERE id = @i", ("i", intoBox.LateCountIncidentId.Value)));
    }

    /// <summary>Revisión de T3b: un conteo es tardío también si la orden deja de estar confirmada con la recepción aún contando. Se cuentan 5
    /// en P1, la orden se des-confirma, llegan 3 más en P1 (LateCount) y la orden vuelve a confirmarse: aceptar la novedad las deja en P1, que
    /// sigue armándose.</summary>
    private static async Task<(HandlingUnitDto Pallet, HttpClient Other)> LateCountAcceptedIntoABuildingPalletAsync(Setup s)
    {
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 5, handlingUnitId: pallet.Id));
        s.F.Orders.SetStatus(s.Document.SourceId, WmsPurchaseOrderStatus.Sent);
        var late = await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, handlingUnitId: pallet.Id));
        Assert.NotNull(late.LateCountIncidentId);
        s.F.Orders.SetStatus(s.Document.SourceId, WmsPurchaseOrderStatus.Confirmed);
        var (other, _) = await s.F.SecondMemberAsync();

        var accepted = await ResolveRawAsync(s.F, late.LateCountIncidentId!.Value, "AcceptIntoStock", client: other);

        Assert.True(accepted.IsSuccessStatusCode, await BodyAsync(accepted));
        Assert.Equal((3m, "Building"), (await s.F.OnHandInUnitAsync(pallet.Id, "Received"), await s.F.UnitStatusAsync(pallet.Id)));
        Assert.Equal(0m, await LooseAtDockAsync(s.F, s.Variant, "Received"));
        Assert.Equal(0L, await ScalarAsync<long>(
            s.F.Database, "SELECT count(*) FROM wms.tasks WHERE type = 'Putaway' AND source_id = @i", ("i", late.LateCountIncidentId.Value)));
        return (pallet, other);
    }

    [Fact]
    public async Task ALateCountAcceptedWhileThePalletIsBuildingEntersItAndConfirmingLeavesItActive()
    {
        var s = await ArrangeAsync("HUI-BLD-1", expected: 20);
        await using var _ = s.F;
        var (pallet, other) = await LateCountAcceptedIntoABuildingPalletAsync(s);
        using var __ = other;

        var confirmation = await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal((8m, "Active"), (await s.F.OnHandInUnitAsync(pallet.Id, "Received"), await s.F.UnitStatusAsync(pallet.Id)));
        Assert.Equal("Active", Assert.Single(confirmation.HandlingUnits).Status);
        Assert.Equal(0m, await LooseAtDockAsync(s.F, s.Variant, "Received"));
    }

    [Fact]
    public async Task DiscardingTheReceiptKeepsAPalletWithStockActive()
    {
        var s = await ArrangeAsync("HUI-BLD-2", expected: 20);
        await using var _ = s.F;
        var (pallet, other) = await LateCountAcceptedIntoABuildingPalletAsync(s);
        using var __ = other;
        var empty = await s.F.OpenUnitAsync(s.Receipt.Id, "Box");

        var discarded = await s.F.DiscardRawAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.True(discarded.IsSuccessStatusCode, await BodyAsync(discarded));
        Assert.Equal(("Active", "Closed"), (await s.F.UnitStatusAsync(pallet.Id), await s.F.UnitStatusAsync(empty.Id)));
        Assert.Equal(3m, await s.F.OnHandInUnitAsync(pallet.Id, "Received"));
    }

    private sealed class FakeHandlingUnitLabels : IHandlingUnitLabelRenderer
    {
        public IReadOnlyList<HandlingUnitLabel>? Received { get; private set; }

        public Task<byte[]> RenderAsync(IReadOnlyList<HandlingUnitLabel> labels, CancellationToken ct)
        {
            Received = labels;
            return Task.FromResult("%PDF-1.7"u8.ToArray());
        }
    }

    private static Task<HttpResponseMessage> LabelsRawAsync(ReceivingFixture f, Guid receiptId, params Guid[] ids) =>
        f.Manager.PostAsJsonAsync($"{f.Url}/receipts/{receiptId}/handling-units/labels", new { handlingUnitIds = ids }, Ct);

    [Fact]
    public async Task TheReceiptPrintsItsUnitsWithKindOrderAndSupplier()
    {
        var renderer = new FakeHandlingUnitLabels();
        var s = await ArrangeAsync("HUI-LBL-1", configure: services =>
        {
            services.RemoveAll<IHandlingUnitLabelRenderer>();
            services.AddSingleton<IHandlingUnitLabelRenderer>(renderer);
        });
        await using var _ = s.F;
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        var box = await s.F.OpenUnitAsync(s.Receipt.Id, "Box");

        var response = await LabelsRawAsync(s.F, s.Receipt.Id, box.Id, pallet.Id);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(
            [
                (box.Code, "Caja", (string?)s.Document.SourceNumber, (string?)s.Document.SupplierName, (string?)null),
                (pallet.Code, "Palet", s.Document.SourceNumber, s.Document.SupplierName, null),
            ],
            renderer.Received!.Select(label => (label.Code, label.Kind, label.PurchaseOrderNumber, label.SupplierName, label.OrderNumber)));
    }

    [Fact]
    public async Task ALabelOfAUnitThatIsNotOfTheReceiptIs422()
    {
        var s = await ArrangeAsync("HUI-LBL-2");
        await using var _ = s.F;
        var otherDocument = await s.F.OpenDocumentAsync(s.F.ConfirmedOrder(Line(s.Variant, 5)).Id);
        var otherReceipt = await s.F.StartReceiptAsync(otherDocument.Id);
        var foreign = await s.F.OpenUnitAsync(otherReceipt.Id);
        var own = await s.F.OpenUnitAsync(s.Receipt.Id);

        var mixed = await LabelsRawAsync(s.F, s.Receipt.Id, own.Id, foreign.Id);
        var unknown = await LabelsRawAsync(s.F, s.Receipt.Id, Guid.NewGuid());
        var empty = await LabelsRawAsync(s.F, s.Receipt.Id);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.receipt.handling_unit_invalid"), (mixed.StatusCode, await CodeOfAsync(mixed)));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.receipt.handling_unit_invalid"), (unknown.StatusCode, await CodeOfAsync(unknown)));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "validation.failed"), (empty.StatusCode, await CodeOfAsync(empty)));
    }
}
