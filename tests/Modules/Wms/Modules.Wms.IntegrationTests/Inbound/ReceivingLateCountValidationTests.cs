using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Revisión final de T3a: aceptar un conteo tardío en el stock corre las mismas reglas del §6.2 que un conteo normal (el camino
/// tardío no las corre al contar, porque el celular sin señal no debe reintentar para siempre).</summary>
public sealed class ReceivingLateCountValidationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AcceptingALateCountWithAnotherExpiryThanTheExistingLotIs422AndPostsNothing()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("LV-1");
        var line = Line(variant, 10);
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(line).Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        await f.SetTrackingAsync(variant, "Lot", tracksExpiry: true);
        await f.SeedLotAsync(variant, "L-7", new DateOnly(2027, 1, 1));
        await f.CountAsync(receipt.Id, CountBody(variant, 4, lot: "L-7", expiresOn: new DateOnly(2027, 1, 1)));
        await f.ConfirmAsync(receipt.Id, receipt.Version);
        // El conteo tardío se guarda sin validar: trae otro vencimiento para un lote que ya existe.
        var late = await f.CountAsync(receipt.Id, CountBody(variant, 3, lot: "L-7", expiresOn: new DateOnly(2027, 2, 2)));
        var (other, _) = await f.SecondMemberAsync();
        using var _ = other;
        var incidentId = late.LateCountIncidentId!.Value;
        var incident = (await f.Manager.GetFromJsonAsync<IncidentDto>($"{f.Url}/incidents/{incidentId}", Ct))!;

        var response = await other.PostAsJsonAsync(
            $"{f.Url}/incidents/{incidentId}/resolve",
            new { version = incident.Version, resolution = "AcceptIntoStock", note = (string?)null, lotCode = (string?)null, expiresOn = (DateOnly?)null },
            Ct);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.lot.expiry_mismatch", await CodeOfAsync(response));
        Assert.Equal(4m, await f.OnHandAtDockAsync(variant, "Received"));
        Assert.Equal("Open", Assert.Single(await f.IncidentsOfAsync(document.Id, "LateCount")).Status);
        Assert.Equal(1L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.lots WHERE variant_id = @v AND code = 'L-7'", ("v", variant)));
    }
}
