using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Las novedades de un documento de entrada vistas desde la pantalla de recepcion (BFF): el filtro <c>inboundDocumentId</c> de
/// <c>GET /incidents</c>, el conteo de pendientes y los nombres de las recepciones del documento, y el indicador de recepcion encendida
/// de la lista de ordenes por recibir.</summary>
public sealed class InboundIncidentsByDocumentApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Un documento con una LotMissing abierta: la variante se controla por lote y una de las cuentas llega sin lote.
    private static async Task<InboundDocumentDto> DocumentWithLotMissingAsync(ReceivingFixture f, string code)
    {
        var variant = await f.VariantAsync(code);
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(Line(variant, 10)).Id);
        await f.SetTrackingAsync(variant, "Lot");
        var receipt = await f.StartReceiptAsync(document.Id);
        await f.CountAsync(receipt.Id, CountBody(variant, 4, lot: "L-1"));
        await f.CountAsync(receipt.Id, CountBody(variant, 2, lotUnknown: true));
        await f.ConfirmAsync(receipt.Id, receipt.Version);
        return await f.GetDocumentAsync(document.Id);
    }

    private static async Task<IncidentPageDto> ListIncidentsAsync(ReceivingFixture f, string query)
    {
        var response = await f.Manager.GetAsync($"{f.Url}/incidents?{query}", Ct);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<IncidentPageDto>(Ct))!;
    }

    [Fact]
    public async Task FilteringByDocumentReturnsOnlyItsIncidentsAndCombinesWithTheOtherFilters()
    {
        await using var f = await CreateAsync();
        var first = await DocumentWithLotMissingAsync(f, "BD-1");
        var second = await DocumentWithLotMissingAsync(f, "BD-2");

        var all = await ListIncidentsAsync(f, "");
        var ofFirst = await ListIncidentsAsync(f, $"inboundDocumentId={first.Id}");
        var combined = await ListIncidentsAsync(f, $"inboundDocumentId={first.Id}&type=LotMissing");
        var otherType = await ListIncidentsAsync(f, $"inboundDocumentId={first.Id}&type=LateCount");

        Assert.Equal(2, all.TotalCount);
        var item = Assert.Single(ofFirst.Items);
        Assert.Equal(first.Id, item.InboundDocumentId);
        Assert.Equal(1, ofFirst.TotalCount);
        Assert.Single(combined.Items);
        Assert.Empty(otherType.Items);
        Assert.Equal(0, otherType.TotalCount);
        var ofSecond = await ListIncidentsAsync(f, $"inboundDocumentId={second.Id}");
        Assert.Equal(second.Id, Assert.Single(ofSecond.Items).InboundDocumentId);
    }

    [Fact]
    public async Task AnUnknownDocumentOrOneFromAnotherTenantIs403NotFoundIsNeverSaid()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("BD-3");
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(Line(variant, 5)).Id);
        await ExecuteAsync(
            f.Database, "UPDATE wms.inbound_documents SET tenant_id = @o WHERE id = @d", ("o", Guid.Parse(OtherTenantId)), ("d", document.Id));

        foreach (var id in new[] { Guid.NewGuid(), document.Id })
        {
            var response = await f.Manager.GetAsync($"{f.Url}/incidents?inboundDocumentId={id}", Ct);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", await CodeOfAsync(response));
        }
    }

    [Fact]
    public async Task ThePendingCountIsTheOpenBlockingIncidentsOfTheDocument()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("BD-4");
        var fresh = await f.OpenDocumentAsync(f.ConfirmedOrder(Line(variant, 5)).Id);

        var withLotMissing = await DocumentWithLotMissingAsync(f, "BD-5");

        Assert.Equal(0, fresh.PendingIncidentCount);
        Assert.Equal(0, (await f.GetDocumentAsync(fresh.Id)).PendingIncidentCount);
        Assert.Equal(1, withLotMissing.PendingIncidentCount);
        var pending = Assert.Single(await f.IncidentsOfAsync(withLotMissing.Id, "LotMissing"));
        var close = await f.Manager.PostAsJsonAsync(
            $"{f.Url}/inbound-documents/{withLotMissing.Id}/close", new { version = withLotMissing.Version, acceptShortfall = true }, Ct);
        Assert.Equal("wms.inbound.pending_incidents", await CodeOfAsync(close));
        Assert.Equal("Open", pending.Status);
    }

    [Fact]
    public async Task EachReceiptNamesWhoStartedAndWhoConfirmedIt()
    {
        await using var f = await CreateAsync();
        await ExecuteAsync(
            f.Database, "UPDATE tenancy.memberships SET display_name = 'Ana Bodega' WHERE id = @m", ("m", f.MemberId));
        var variant = await f.VariantAsync("BD-6");
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(Line(variant, 5)).Id);
        var receipt = await f.StartReceiptAsync(document.Id);

        var counting = (await f.GetDocumentAsync(document.Id)).Receipts.Single();
        await f.CountAsync(receipt.Id, CountBody(variant, 5));
        await f.ConfirmAsync(receipt.Id, receipt.Version);
        var confirmed = (await f.GetDocumentAsync(document.Id)).Receipts.Single();

        Assert.Equal("Ana Bodega", counting.StartedByName);
        Assert.Null(counting.ConfirmedByName);
        Assert.Equal("Ana Bodega", confirmed.StartedByName);
        Assert.Equal("Ana Bodega", confirmed.ConfirmedByName);
    }

    [Fact]
    public async Task TheReceivableListSaysWhetherReceivingIsOnInItsEnvelope()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("BD-7");
        f.ConfirmedOrder(Line(variant, 5));

        var on = await f.Manager.GetFromJsonAsync<JsonElement>($"{f.Url}/inbound/receivable-orders", Ct);
        await f.SetReceivingAsync(false);
        var off = await f.Manager.GetFromJsonAsync<JsonElement>($"{f.Url}/inbound/receivable-orders", Ct);

        Assert.True(on.GetProperty("receivingEnabled").GetBoolean());
        Assert.Equal(1, on.GetProperty("items").GetArrayLength());
        Assert.False(off.GetProperty("receivingEnabled").GetBoolean());
        Assert.Equal(0, off.GetProperty("items").GetArrayLength());
    }
}
