using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Spec serie R2 (T3b R4–R5): la serie en el conteo y al confirmar. Una serie por conteo con delta ±1, suma 0 o 1 por recepción,
/// <c>ReceiptKeyDto.serials</c> con las netas, y al confirmar un movimiento por serie; las que sobran quedan en cuarentena con su serie.</summary>
public sealed class ReceivingSerialApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(ReceivingFixture F, Guid Variant, Guid LineId, InboundDocumentDto Document, ReceiptDto Receipt);

    private static async Task<Setup> ArrangeAsync(string code, decimal expected = 10, bool serial = true)
    {
        var f = await CreateAsync();
        return await DisposeOnFailureAsync(f.DisposeAsync, async () =>
        {
            var variant = await f.VariantAsync(code);
            var line = Line(variant, expected);
            var document = await f.OpenDocumentAsync(f.ConfirmedOrder(line).Id);
            if (serial)
            {
                await f.SetTrackingAsync(variant, "Serial");
            }

            return new Setup(f, variant, line.LineId, document, await f.StartReceiptAsync(document.Id));
        });
    }

    private static object SerialBody(Guid variant, string? serial, decimal delta = 1, Guid? handlingUnitId = null) =>
        new
        {
            variantId = variant,
            sourceLineId = (Guid?)null,
            delta,
            lotCode = (string?)null,
            expiresOn = (DateOnly?)null,
            condition = "Good",
            photoFileIds = Array.Empty<Guid>(),
            rawCode = (string?)null,
            deviceId = "zebra-01",
            countedAt = DateTimeOffset.UtcNow,
            unreadableLabel = false,
            lotUnknown = false,
            handlingUnitId,
            serial,
        };

    private static async Task<(HttpStatusCode Status, string? Code, string[] Serials)> ProblemAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var code = json.RootElement.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
        var serials = json.RootElement.TryGetProperty("serials", out var list)
            ? [.. list.EnumerateArray().Select(item => item.GetString()!)]
            : Array.Empty<string>();
        return (response.StatusCode, code, serials);
    }

    [Fact]
    public async Task ASerialVariantNeedsASerial()
    {
        var s = await ArrangeAsync("SER-REQ-1");
        await using var _ = s.F;

        var missing = await s.F.CountRawAsync(s.Receipt.Id, SerialBody(s.Variant, null));
        var two = await s.F.CountRawAsync(s.Receipt.Id, SerialBody(s.Variant, "IMEI-1", delta: 2));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.required"), (missing.StatusCode, await CodeOfAsync(missing)));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.count_mismatch"), (two.StatusCode, await CodeOfAsync(two)));
    }

    [Fact]
    public async Task ASerialOnAVariantWithoutSerialIsNotAllowed()
    {
        var s = await ArrangeAsync("SER-NA-1", serial: false);
        await using var _ = s.F;

        var response = await s.F.CountRawAsync(s.Receipt.Id, SerialBody(s.Variant, "IMEI-1"));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.not_allowed"), (response.StatusCode, await CodeOfAsync(response)));
    }

    [Fact]
    public async Task ASerialLongerThanTheColumnIsAValidationError()
    {
        var s = await ArrangeAsync("SER-LEN-1");
        await using var _ = s.F;

        var response = await s.F.CountRawAsync(s.Receipt.Id, SerialBody(s.Variant, new string('9', 129)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("validation.failed", json.RootElement.GetProperty("code").GetString());
        Assert.True(json.RootElement.GetProperty("errors").TryGetProperty("serial", out var serialErrors));
        Assert.NotEqual(0, serialErrors.GetArrayLength());
    }

    [Fact]
    public async Task ASerialCountedTwiceIsDuplicateAndUndoingRemovesIt()
    {
        var s = await ArrangeAsync("SER-DUP-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, SerialBody(s.Variant, "IMEI-1"));
        await s.F.CountAsync(s.Receipt.Id, SerialBody(s.Variant, "IMEI-2"));

        var twice = await s.F.CountRawAsync(s.Receipt.Id, SerialBody(s.Variant, " IMEI-1 "));
        var undo = await s.F.CountAsync(s.Receipt.Id, SerialBody(s.Variant, "IMEI-1", delta: -1));
        var notCounted = await s.F.CountRawAsync(s.Receipt.Id, SerialBody(s.Variant, "IMEI-9", delta: -1));

        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "wms.receipt.serial_duplicate", "IMEI-1"),
            await ProblemAsync(twice) is var problem ? (problem.Status, problem.Code, string.Join(",", problem.Serials)) : default);
        Assert.Equal(1m, undo.KeyTotal);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.receipt.count_negative"), (notCounted.StatusCode, await CodeOfAsync(notCounted)));
        var key = Assert.Single((await s.F.GetReceiptAsync(s.Receipt.Id)).Keys);
        Assert.Equal((1m, "IMEI-2"), (key.Total, string.Join(",", key.Serials)));
    }

    [Fact]
    public async Task ASerialAlreadyInStockIsRejectedWhenCounting()
    {
        var s = await ArrangeAsync("SER-STK-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, SerialBody(s.Variant, "IMEI-1"));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var otherDocument = await s.F.OpenDocumentAsync(s.F.ConfirmedOrder(Line(s.Variant, 5)).Id);
        var other = await s.F.StartReceiptAsync(otherDocument.Id);

        var response = await s.F.CountRawAsync(other.Id, SerialBody(s.Variant, "IMEI-1"));

        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "wms.serial.already_in_stock", "IMEI-1"),
            await ProblemAsync(response) is var problem ? (problem.Status, problem.Code, string.Join(",", problem.Serials)) : default);
    }

    // T3b R5: 3 esperadas y 4 contadas. Las primeras tres entran Received; la cuarta queda en cuarentena con su serie, y aceptar la novedad
    // la pasa a Received moviendo esa serie.
    [Fact]
    public async Task ThreeExpectedAndFourCountedQuarantinesTheFourthWithItsSerial()
    {
        var s = await ArrangeAsync("SER-OVR-1", expected: 3);
        await using var _ = s.F;
        foreach (var serial in new[] { "IMEI-1", "IMEI-2", "IMEI-3", "IMEI-4" })
        {
            await s.F.CountAsync(s.Receipt.Id, SerialBody(s.Variant, serial));
        }

        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        var dock = await s.F.DockAsync();
        Assert.Equal(3L, await SerialsAtAsync(s.F, dock, "Received"));
        Assert.Equal("Quarantine", await SerialStatusAsync(s.F, "IMEI-4"));
        Assert.Equal(
            4L,
            await ScalarAsync<long>(
                s.F.Database,
                "SELECT count(*) FROM wms.stock_movements WHERE variant_id = @v AND reason = 'Receipt' AND quantity = 1 AND serial_unit_id IS NOT NULL",
                ("v", s.Variant)));
        var over = (await s.F.IncidentsOfAsync(s.Document.Id, "OverReceipt"))[0].Id;
        var incident = (await s.F.Manager.GetFromJsonAsync<IncidentDto>($"{s.F.Url}/incidents/{over}", Ct))!;

        var accepted = await s.F.Manager.PostAsJsonAsync(
            $"{s.F.Url}/incidents/{over}/resolve", new { version = incident.Version, resolution = "AcceptIntoStock" }, Ct);

        Assert.True(accepted.IsSuccessStatusCode, await BodyAsync(accepted));
        Assert.Equal("Received", await SerialStatusAsync(s.F, "IMEI-4"));
        Assert.Equal(4L, await SerialsAtAsync(s.F, dock, "Received"));
    }

    [Fact]
    public async Task SerialReceivedInPlacaKnowsItsPlaca()
    {
        var s = await ArrangeAsync("SER-HU-1");
        await using var _ = s.F;
        var box = await s.F.OpenUnitAsync(s.Receipt.Id, "Box");
        await s.F.CountAsync(s.Receipt.Id, SerialBody(s.Variant, "IMEI-1", handlingUnitId: box.Id));
        await s.F.CountAsync(s.Receipt.Id, SerialBody(s.Variant, "IMEI-2"));

        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal(
            box.Id,
            await ScalarAsync<Guid>(s.F.Database, "SELECT handling_unit_id FROM wms.serial_units WHERE serial = 'IMEI-1'"));
        Assert.Equal(
            0L,
            await ScalarAsync<long>(
                s.F.Database, "SELECT count(*) FROM wms.serial_units WHERE serial = 'IMEI-2' AND handling_unit_id IS NOT NULL"));
    }

    private static Task<long> SerialsAtAsync(ReceivingFixture f, Guid location, string status) =>
        ScalarAsync<long>(
            f.Database,
            "SELECT count(*) FROM wms.serial_units WHERE current_location_id = @l AND status = @s",
            ("l", location),
            ("s", status));

    private static Task<string> SerialStatusAsync(ReceivingFixture f, string serial) =>
        ScalarAsync<string>(f.Database, "SELECT status FROM wms.serial_units WHERE serial = @s", ("s", serial));
}
