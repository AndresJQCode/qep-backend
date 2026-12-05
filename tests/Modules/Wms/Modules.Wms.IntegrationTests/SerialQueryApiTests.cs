using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec serie R6 (§7): <c>GET /serials</c> dice dónde está cada serie. Exige al menos un filtro de serie, variante, ubicación o placa, y
/// sólo ve las del tenant.</summary>
public sealed class SerialQueryApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string SerialsUrl(string query, string tenantId = TenantId) => $"{WmsUrl(tenantId)}/serials?{query}";

    private static async Task<SerialUnitPageDto> ReadPageAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync(SerialsUrl(query), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<SerialUnitPageDto>(Ct))!;
    }

    [Fact]
    public async Task SerialsQueryRequiresAFilter()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var none = await s.Manager.GetAsync(SerialsUrl(string.Empty), Ct);
        var onlyWarehouse = await s.Manager.GetAsync(SerialsUrl($"warehouseId={s.WarehouseId}"), Ct);
        var blankSerial = await s.Manager.GetAsync(SerialsUrl("serial=%20%20"), Ct);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "validation.failed"), (none.StatusCode, await CodeOfAsync(none)));
        Assert.Contains("\"errors\"", await BodyAsync(none), StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "validation.failed"), (onlyWarehouse.StatusCode, await CodeOfAsync(onlyWarehouse)));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "validation.failed"), (blankSerial.StatusCode, await CodeOfAsync(blankSerial)));
    }

    [Fact]
    public async Task SerialsQueryIsTenantScoped()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await SetTrackingAsync(s.Manager, s.VariantId, "Serial");
        await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);
        await ReceiveSerialAsync(factory, s, "IMEI-2", s.BinA);
        // La misma variante y la misma ubicación, pero la fila es de otro tenant: no aparece en ninguna búsqueda.
        await ExecuteAsync(
            database, "UPDATE wms.serial_units SET tenant_id = @o WHERE serial = 'IMEI-2'", ("o", Guid.Parse(OtherTenantId)));
        using var intruder = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);
        using var withoutPermission = CreateClient(factory, SubjectId, TenantId, WmsPermissions.DocumentRead);

        var foreign = await intruder.GetAsync(SerialsUrl("serial=IMEI-1"), Ct);
        var denied = await withoutPermission.GetAsync(SerialsUrl("serial=IMEI-1"), Ct);
        var byLocation = await ReadPageAsync(s.Manager, $"locationId={s.BinA}");
        var bySerial = await ReadPageAsync(s.Manager, "serial=IMEI-2");

        Assert.Equal((HttpStatusCode.Forbidden, "authorization.denied"), (foreign.StatusCode, await CodeOfAsync(foreign)));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(["IMEI-1"], byLocation.Items.Select(item => item.Serial));
        Assert.Equal(1, byLocation.TotalCount);
        Assert.Empty(bySerial.Items);
    }

    [Fact]
    public async Task SerialsQuerySaysWhereEachSerialIs()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await SetTrackingAsync(s.Manager, s.VariantId, "Serial");
        var placa = await SeedHandlingUnitAsync(database, s, s.Receiving);
        await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);
        await ReceiveSerialAsync(factory, s, "IMEI-2", s.Receiving, placa);
        await ReceiveSerialAsync(factory, s, "IMEI-3", s.BinA);

        var byVariant = await ReadPageAsync(s.Manager, $"variantId={s.VariantId}&pageSize=2");
        var byPlaca = await ReadPageAsync(s.Manager, $"handlingUnitId={placa}");
        var bySerial = await ReadPageAsync(s.Manager, $"serial=IMEI-1&warehouseId={s.WarehouseId}");

        Assert.Equal((3, 2, 1), (byVariant.TotalCount, byVariant.Items.Count, byVariant.Page));
        Assert.Equal(2, byVariant.PageSize);
        var inPlaca = Assert.Single(byPlaca.Items);
        Assert.Equal(
            ("IMEI-2", s.Receiving, "REC-01", "Receiving", "Available", placa, (string?)Modules.Wms.Domain.Inventory.HandlingUnit.CodeOf(placa)),
            (inPlaca.Serial, inPlaca.LocationId, inPlaca.LocationCode, inPlaca.LocationRole, inPlaca.Status, inPlaca.HandlingUnitId, inPlaca.HandlingUnitCode));
        var loose = Assert.Single(bySerial.Items);
        Assert.Equal(
            (s.VariantId, "V1", s.OwnerId, "A-01-02", (Guid?)null, (string?)null),
            (loose.VariantId, loose.VariantCode, loose.OwnerId, loose.LocationCode, loose.HandlingUnitId, loose.HandlingUnitCode));
        Assert.False(string.IsNullOrEmpty(loose.ProductName));
    }
}
