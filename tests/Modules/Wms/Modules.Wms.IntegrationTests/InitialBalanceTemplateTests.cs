using System.Net;
using ClosedXML.Excel;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>G-4: la plantilla de la carga inicial trae los encabezados que el lector espera, en orden y sin filas.</summary>
public sealed class InitialBalanceTemplateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheTemplateHasTheHeadersInOrderAndNoRows()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);

        var response = await client.GetAsync($"{WmsUrl()}/imports/initial-balances/template", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", response.Content.Headers.ContentType?.MediaType);
        using var stream = new MemoryStream(await response.Content.ReadAsByteArrayAsync(Ct));
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheets.First();
        var headers = sheet.Row(1).CellsUsed().Select(cell => cell.GetString()).ToList();
        Assert.Equal(["code", "location", "lot", "expiration", "quantity", "uom"], headers);
        Assert.Equal(1, sheet.LastRowUsed()?.RowNumber());
    }

    [Fact]
    public async Task TheTemplateNeedsTheProposePermission()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateReader(factory);

        var response = await reader.GetAsync($"{WmsUrl()}/imports/initial-balances/template", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
