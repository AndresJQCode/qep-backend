using System.Net;
using ClosedXML.Excel;
using Modules.Wms.Domain.Warehousing;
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

    private static async Task<List<(string Warehouse, string Location)>> LocationsSheetAsync(HttpClient client, string tenantId = TenantId)
    {
        var response = await client.GetAsync($"{WmsUrl(tenantId)}/imports/initial-balances/template", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var stream = new MemoryStream(await response.Content.ReadAsByteArrayAsync(Ct));
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheet("Ubicaciones");
        return [.. sheet.RowsUsed().Skip(1).Select(row => (row.Cell(1).GetString(), row.Cell(2).GetString()))];
    }

    [Fact]
    public async Task TheLocationsSheetListsOnlyTheLocationsThatCanHoldStock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(client, "BOG");
        await CreateBinAsync(client, warehouse.Id, "ZA", "A-01");
        await CreateBinAsync(client, warehouse.Id, "ZA", "A-02", allowsPicking: false);

        var all = await ListLocationsAsync(client, warehouse.Id);
        var expected = all
            .Where(location => !location.IsVirtual && location.AllowsStorage)
            .Select(location => ("BOG", location.Code))
            .OrderBy(pair => pair.Item2, StringComparer.Ordinal)
            .ToList();
        var listed = await LocationsSheetAsync(client);

        Assert.Equal(expected, listed);
        Assert.Contains(("BOG", "A-01"), listed);
        Assert.Contains(("BOG", "A-02"), listed);
        // Las virtuales (SUPPLIER, CUSTOMER, ADJUSTMENT, TRANSIT) y las que no admiten almacenar (la zona RECEIVING) no reciben saldo.
        foreach (var excluded in all.Where(location => location.IsVirtual || !location.AllowsStorage))
        {
            Assert.DoesNotContain(("BOG", excluded.Code), listed);
        }

        foreach (var code in new[] { LocationCodes.Supplier, LocationCodes.Customer, LocationCodes.Adjustment, LocationCodes.Transit, LocationCodes.ReceivingZone })
        {
            Assert.DoesNotContain(listed, pair => pair.Location == code);
        }
    }

    [Fact]
    public async Task AnotherTenantDoesNotSeeTheLocationsOfTheFirst()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        using var manager = CreateManager(factory);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);
        var mine = await CreateWarehouseAsync(manager, "BOG");
        await CreateBinAsync(manager, mine.Id, "ZA", "MINE-01");
        var theirs = await CreateWarehouseAsync(other, "MED", OtherTenantId);
        await CreateBinAsync(other, theirs.Id, "ZB", "THEIRS-01", tenantId: OtherTenantId);

        var mineListed = await LocationsSheetAsync(manager);
        var theirsListed = await LocationsSheetAsync(other, OtherTenantId);

        Assert.Contains(("BOG", "MINE-01"), mineListed);
        Assert.DoesNotContain(mineListed, pair => pair.Warehouse == "MED" || pair.Location == "THEIRS-01");
        Assert.Contains(("MED", "THEIRS-01"), theirsListed);
        Assert.DoesNotContain(theirsListed, pair => pair.Warehouse == "BOG" || pair.Location == "MINE-01");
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
