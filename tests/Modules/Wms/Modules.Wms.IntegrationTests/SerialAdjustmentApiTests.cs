using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.AdjustmentTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec serie R6 (§6.7): el ajuste manual por serie. Una baja saca las series escaneadas hacia <c>ADJUSTMENT</c>; un alta registra las
/// desconocidas o hace volver a entrar las que están en una ubicación virtual; una serie que está en una ubicación física no se ajusta.</summary>
public sealed class SerialAdjustmentApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<LedgerSetup> ArrangeSerialAsync(PostgreSqlContainer database, QepApiFactory factory)
    {
        var s = await ArrangeAsync(database, factory);
        await SetTrackingAsync(s.Manager, s.VariantId, "Serial");
        return s;
    }

    private static async Task<AdjustmentDto> PostApprovedAsync(HttpClient manager, AdjustmentDto approved)
    {
        var response = await PostRawAsync(manager, approved.Id, approved.Version);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<AdjustmentDto>(Ct))!;
    }

    private static async Task<(HttpStatusCode Status, string? Code, string Serials)> ProblemAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var code = json.RootElement.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
        var serials = json.RootElement.TryGetProperty("serials", out var list)
            ? string.Join(",", list.EnumerateArray().Select(item => item.GetString()))
            : string.Empty;
        return (response.StatusCode, code, serials);
    }

    private static Task<Guid> LocationOfAsync(PostgreSqlContainer database, string serial) =>
        ScalarAsync<Guid>(database, "SELECT current_location_id FROM wms.serial_units WHERE serial = @s", ("s", serial));

    [Fact]
    public async Task WriteOffSerialMovesItToAdjustment()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);
        await ReceiveSerialAsync(factory, s, "IMEI-2", s.BinA);

        var approved = await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, -1, serials: [" IMEI-1 "])], "Loss", autoApprove: true));
        var posted = await PostApprovedAsync(s.Manager, approved);

        Assert.Equal(["IMEI-1"], approved.Lines[0].Serials);
        Assert.Equal(["IMEI-1"], posted.Lines[0].Serials);
        Assert.Equal(s.Adjustment, await LocationOfAsync(database, "IMEI-1"));
        Assert.Equal(s.BinA, await LocationOfAsync(database, "IMEI-2"));
        Assert.Equal(1m, await OnHandAsync(database, s.BinA, s.VariantId, StockStatus.Available));
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                database,
                "SELECT count(*) FROM wms.stock_movements WHERE document_id = @d AND quantity = 1 AND serial_unit_id IS NOT NULL",
                ("d", approved.Id)));
    }

    [Fact]
    public async Task AddUnknownSerialRegistersIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);

        var approved = await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, 2, serials: ["NEW-1", " NEW-2 "])], "Found", autoApprove: true));
        var registeredBeforePosting = await ScalarAsync<long>(database, "SELECT count(*) FROM wms.serial_units WHERE serial LIKE 'NEW-%'");
        var posted = await PostApprovedAsync(s.Manager, approved);

        Assert.Equal(0L, registeredBeforePosting);
        Assert.Equal(["NEW-1", "NEW-2"], posted.Lines[0].Serials);
        Assert.Equal(s.BinA, await LocationOfAsync(database, "NEW-1"));
        Assert.Equal(s.BinA, await LocationOfAsync(database, "NEW-2"));
        Assert.Equal(
            s.OwnerId,
            await ScalarAsync<Guid>(database, "SELECT owner_id FROM wms.serial_units WHERE serial = 'NEW-1'"));
        Assert.Equal(2m, await OnHandAsync(database, s.BinA, s.VariantId, StockStatus.Available));
    }

    [Fact]
    public async Task WrittenOffSerialComesBackByAnAddition()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);
        await PostApprovedAsync(
            s.Manager, await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, -1, serials: ["IMEI-1"])], "Loss", autoApprove: true)));

        await PostApprovedAsync(
            s.Manager, await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, 1, serials: ["IMEI-1"])], "Found", autoApprove: true)));

        Assert.Equal(s.BinA, await LocationOfAsync(database, "IMEI-1"));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.serial_units WHERE serial = 'IMEI-1'"));
        Assert.Equal(1m, await OnHandAsync(database, s.BinA, s.VariantId, StockStatus.Available));
    }

    [Fact]
    public async Task AddSerialInStockIsRejected()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);

        var inStock = await ProposeRawAsync(s.Manager, Body(s, [Line(s.Receiving, s.VariantId, 1, serials: ["IMEI-1"])], "Found"));
        var missing = await ProposeRawAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, -1)], "Loss"));
        var fewer = await ProposeRawAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, -2, serials: ["IMEI-1"])], "Loss"));
        var unknown = await ProposeRawAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, -1, serials: ["IMEI-9"])], "Loss"));
        var blank = await ProposeRawAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, -1, serials: ["  "])], "Loss"));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.already_in_stock", "IMEI-1"), await ProblemAsync(inStock));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.required"), (missing.StatusCode, await CodeOfAsync(missing)));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.count_mismatch", "IMEI-1"), await ProblemAsync(fewer));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.unknown", "IMEI-9"), await ProblemAsync(unknown));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "validation.failed"), (blank.StatusCode, await CodeOfAsync(blank)));
        Assert.Contains("Lines[0].Serials", await BodyAsync(blank), StringComparison.Ordinal);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.adjustments"));
    }

    /// <summary>La validación al proponer es un aviso; la autoridad es el ledger al contabilizar: dos bajas de la misma serie aprobadas, la
    /// segunda ya no la encuentra en el bin.</summary>
    [Fact]
    public async Task WriteOffOfASerialAlreadyGoneIsRejectedAtPosting()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);
        await ReceiveSerialAsync(factory, s, "IMEI-2", s.BinA);
        var first = await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, -1, serials: ["IMEI-1"])], "Loss", autoApprove: true));
        var second = await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, -1, serials: ["IMEI-1"])], "Loss", autoApprove: true));
        await PostApprovedAsync(s.Manager, first);

        var response = await PostRawAsync(s.Manager, second.Id, second.Version);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.not_at_location", "IMEI-1"), await ProblemAsync(response));
        Assert.Equal(s.BinA, await LocationOfAsync(database, "IMEI-2"));
        Assert.Equal(1m, await OnHandAsync(database, s.BinA, s.VariantId, StockStatus.Available));
    }
}
