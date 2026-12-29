using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using Npgsql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Lo que dejó la revisión del bloque B de T3a: el candado del documento en el camino tardío del conteo, el apagado de la
/// recepción en cada ruta, y casos de borde de cierre, numeración y resolución.</summary>
public sealed class ReceivingReviewFollowUpTests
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

    private static async Task<Guid> ConfirmAndFindAsync(Setup s, string type)
    {
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        return (await s.F.IncidentsOfAsync(s.Document.Id, type))[0].Id;
    }

    private static Task<HttpResponseMessage> ResolveRawAsync(
        ReceivingFixture f, Guid incidentId, string resolution, string? note = null, HttpClient? client = null) =>
        ResolveRawCoreAsync(f, incidentId, resolution, note, client);

    private static async Task<HttpResponseMessage> ResolveRawCoreAsync(
        ReceivingFixture f, Guid incidentId, string resolution, string? note, HttpClient? client)
    {
        var incident = (await f.Manager.GetFromJsonAsync<IncidentDto>($"{f.Url}/incidents/{incidentId}", Ct))!;
        return await (client ?? f.Manager).PostAsJsonAsync(
            $"{f.Url}/incidents/{incidentId}/resolve",
            new { version = incident.Version, resolution, note, lotCode = (string?)null, expiresOn = (DateOnly?)null },
            Ct);
    }

    private static Task<HttpResponseMessage> CloseRawAsync(ReceivingFixture f, InboundDocumentDto document, bool acceptShortfall = false) =>
        f.Manager.PostAsJsonAsync($"{f.Url}/inbound-documents/{document.Id}/close", new { version = document.Version, acceptShortfall }, Ct);

    // Spec 12 B1: con la recepción apagada, cada escritura es 422 y la lectura de una recepción es 404.
    [Theory]
    [InlineData("start")]
    [InlineData("confirm")]
    [InlineData("discard")]
    [InlineData("close")]
    public async Task WithReceivingOffEveryReceiptRouteIs422AndTheReceiptReadsAs404(string route)
    {
        var s = await ArrangeAsync("OFF-" + route);
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4));
        await s.F.SetReceivingAsync(false);

        var response = route switch
        {
            "start" => await s.F.StartReceiptRawAsync(s.Document.Id),
            "confirm" => await s.F.ConfirmRawAsync(s.Receipt.Id, s.Receipt.Version),
            "discard" => await s.F.DiscardRawAsync(s.Receipt.Id, s.Receipt.Version),
            _ => await CloseRawAsync(s.F, s.Document),
        };
        var read = await s.F.Manager.GetAsync($"{s.F.Url}/receipts/{s.Receipt.Id}", Ct);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.receiving_disabled", await CodeOfAsync(response));
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
    }

    [Fact]
    public async Task ACloseIsBlockedByAnOpenLateCount()
    {
        var s = await ArrangeAsync("CB-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 10));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var late = await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 1));
        Assert.NotNull(late.LateCountIncidentId);
        var document = await s.F.GetDocumentAsync(s.Document.Id);

        var response = await CloseRawAsync(s.F, document);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.inbound.pending_incidents", await CodeOfAsync(response));
        Assert.Equal("Open", (await s.F.GetDocumentAsync(s.Document.Id)).Status);
    }

    // Dos confirmaciones a la vez, de documentos distintos del mismo tenant, cada una abriendo novedades: la numeración sale en serie.
    [Fact]
    public async Task TwoConfirmsOnDifferentDocumentsNumberTheirIncidentsUniquelyAndConsecutively()
    {
        await using var f = await CreateAsync();
        var receipts = new List<ReceiptDto>();
        for (var index = 0; index < 2; index++)
        {
            var variant = await f.VariantAsync($"NUM-{index}");
            var document = await f.OpenDocumentAsync(f.ConfirmedOrder(Line(variant, 10)).Id);
            var receipt = await f.StartReceiptAsync(document.Id);
            await f.CountAsync(receipt.Id, CountBody(variant, 12));
            await f.CountAsync(receipt.Id, CountBody(variant, 2, condition: "Damaged"));
            receipts.Add(receipt);
        }

        var confirms = receipts.Select(receipt => Task.Run(() => f.ConfirmRawAsync(receipt.Id, receipt.Version), Ct)).ToList();
        var responses = await Task.WhenAll(confirms);

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var numbers = new List<string>();
        await using (var connection = new NpgsqlConnection(f.Database.GetConnectionString()))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("SELECT number FROM wms.incidents ORDER BY number", connection);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                numbers.Add(reader.GetString(0));
            }
        }

        // Únicos y consecutivos dentro de cada día: si la prueba cruza la medianoche, la numeración reinicia con otro prefijo (NOV-AAAAMMDD-).
        Assert.Equal(4, numbers.Count);
        Assert.Equal(numbers.Count, numbers.Distinct().Count());
        foreach (var day in numbers.GroupBy(number => number[..^4]))
        {
            var sequence = day.Select(number => int.Parse(number[^4..], System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
            Assert.Equal(Enumerable.Range(1, sequence.Count), sequence);
        }
    }

    // Revisión final: sin un lote en el ledger no hay nada recibido, así que la orden no se marca ReceivedByWms (el inventario básico
    // podría todavía sumarla): un confirmar donde todo es de lote desconocido deja la fila de estado sin tocar.
    [Fact]
    public async Task AConfirmWhereEveryCountIsLotUnknownLeavesTheStockStateUntouched()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("LU-1");
        var order = f.ConfirmedOrder(Line(variant, 10));
        var document = await f.OpenDocumentAsync(order.Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        await f.SetTrackingAsync(variant, "Lot");
        await f.CountAsync(receipt.Id, CountBody(variant, 3, lotUnknown: true));

        await f.ConfirmAsync(receipt.Id, receipt.Version);

        Assert.Equal(
            0L,
            await ScalarAsync<long>(
                f.Database, "SELECT count(*) FROM wms.document_stock_states WHERE document_type = 'PurchaseOrder' AND document_id = @o", ("o", order.Id)));
        Assert.Single(await f.IncidentsOfAsync(document.Id, "LotMissing"));
    }

    [Fact]
    public async Task TheCloseEventCarriesTheDamagedReceivedAndExpectedQuantitiesOfALineWithDamage()
    {
        var s = await ArrangeAsync("EV-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 5));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2, condition: "Damaged"));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var document = await s.F.GetDocumentAsync(s.Document.Id);

        var response = await CloseRawAsync(s.F, document, acceptShortfall: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await ScalarAsync<string>(
            s.F.Database,
            "SELECT payload::text FROM platform.outbox_messages WHERE event_name = 'wms.inbound.closed.v1' AND payload::text LIKE @p",
            ("p", $"%{s.Document.Id}%"));
        using var evt = JsonDocument.Parse(payload);
        Assert.True(evt.RootElement.GetProperty("closedWithShortfall").GetBoolean());
        var line = evt.RootElement.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal(
            (s.LineId, 10m, 5m, 2m),
            (line.GetProperty("sourceLineId").GetGuid(),
                line.GetProperty("expectedQty").GetDecimal(),
                line.GetProperty("receivedQty").GetDecimal(),
                line.GetProperty("damagedQty").GetDecimal()));
    }

    [Fact]
    public async Task TheCounterCannotAcceptTheirOwnLateCount()
    {
        var s = await ArrangeAsync("SL-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 10));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var late = await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 1));
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        var own = await ResolveRawAsync(s.F, late.LateCountIncidentId!.Value, "AcceptIntoStock");
        var another = await ResolveRawAsync(s.F, late.LateCountIncidentId!.Value, "AcceptIntoStock", client: other);

        Assert.Equal((HttpStatusCode)422, own.StatusCode);
        Assert.Equal("wms.incident.self_resolution", await CodeOfAsync(own));
        Assert.Equal(HttpStatusCode.OK, another.StatusCode);
    }

    [Theory]
    [InlineData("DamagedOnReceipt", "WriteOff")]
    [InlineData("DamagedOnReceipt", "ReturnToSupplier")]
    [InlineData("OverReceipt", "ReturnToSupplier")]
    public async Task ReturningOrWritingOffWithoutANoteIs422AndMovesNothing(string type, string resolution)
    {
        var s = await ArrangeAsync("NT-" + type + resolution);
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, type == "OverReceipt" ? CountBody(s.Variant, 12) : CountBody(s.Variant, 3, condition: "Damaged"));
        var incident = await ConfirmAndFindAsync(s, type);
        var supplierBefore = await s.F.OnHandAtSupplierAsync(s.Variant);

        var response = await ResolveRawAsync(s.F, incident, resolution);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.incident.invalid", await CodeOfAsync(response));
        Assert.Equal(supplierBefore, await s.F.OnHandAtSupplierAsync(s.Variant));
    }

    // Devolver lo dañado cuando el documento ya está cerrado: el ledger lo manda a SUPPLIER y el dañado del documento baja.
    [Fact]
    public async Task ReturningADamagedCountAfterTheCloseSendsItToTheSupplierAndLowersTheDamaged()
    {
        var s = await ArrangeAsync("RC-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 7));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, condition: "Damaged"));
        var damaged = await ConfirmAndFindAsync(s, "DamagedOnReceipt");
        var closed = await CloseRawAsync(s.F, await s.F.GetDocumentAsync(s.Document.Id));
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        Assert.Equal(-10m, await s.F.OnHandAtSupplierAsync(s.Variant));

        var response = await ResolveRawAsync(s.F, damaged, "ReturnToSupplier", note: "Devolución al proveedor.");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0m, await s.F.OnHandAtDockAsync(s.Variant, "Damaged"));
        Assert.Equal(-7m, await s.F.OnHandAtSupplierAsync(s.Variant));
        var line = (await s.F.GetDocumentAsync(s.Document.Id)).Lines.Single();
        Assert.Equal((0m, 7m), (line.DamagedQty, line.ReceivedQty));
    }

    // Decisión del owner, 2026-11-28 (spec 6.1): una bodega inactiva no recibe, y se dice con su propio código.
    [Fact]
    public async Task OpeningInAnInactiveWarehouseIs422WarehouseInactive()
    {
        await using var f = await CreateAsync();
        var order = f.ConfirmedOrder(Line(await f.VariantAsync("IW-1"), 5));
        await ExecuteAsync(f.Database, "UPDATE wms.warehouses SET is_active = false WHERE id = @w", ("w", f.WarehouseId));

        var response = await f.OpenRawAsync(order.Id);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.warehouse.inactive", await CodeOfAsync(response));
    }
}
