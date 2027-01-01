using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.RfidTagTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Lo que comparten las pruebas del conteo por RFID (tarjeta 974).</summary>
internal static class RfidCountTestSupport
{
    private static int _sequence;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Un producto y los EPC de sus etiquetas RFID registradas.</summary>
    public sealed record Product(Guid Id, string[] Epcs);

    public static string CountsUrl(Guid warehouseId, string tenantId = TenantId) =>
        $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/rfid-counts";

    public static string[] NewEpcs(int count) =>
        [.. Enumerable.Range(0, count).Select(_ =>
            "E280" + Interlocked.Increment(ref _sequence).ToString("X", CultureInfo.InvariantCulture).PadLeft(20, '0'))];

    public static async Task<Product> ProductAsync(QepApiFactory factory, Plan plan, string name, int tags)
    {
        var id = await CreateVariantAsync(factory, $"C-{Guid.NewGuid():N}"[^12..], null, [12], name: name);
        var epcs = NewEpcs(tags);
        if (tags > 0)
        {
            await AssignAsync(plan.Setup.Manager, id, epcs);
        }

        return new Product(id, epcs);
    }

    /// <summary>Un producto con <paramref name="tags"/> etiquetas RFID y <paramref name="onHand"/> disponibles en una ubicación.</summary>
    public static async Task<Product> StockedAsync(
        QepApiFactory factory, Plan plan, string name, int tags, decimal onHand, Guid location)
    {
        var product = await ProductAsync(factory, plan, name, tags);
        await StockAsync(factory, plan.Setup, location, onHand, variant: product.Id);
        return product;
    }

    public static Task<HttpResponseMessage> PreviewRawAsync(
        HttpClient client, Guid warehouseId, Guid locationId, string[] epcs, string tenantId = TenantId) =>
        client.PostAsJsonAsync($"{CountsUrl(warehouseId, tenantId)}/preview", new { locationId, epcs }, Ct);

    public static async Task<RfidCountPreviewDto> PreviewAsync(
        HttpClient client, Guid warehouseId, Guid locationId, string[] epcs, string tenantId = TenantId) =>
        await ReadAsync<RfidCountPreviewDto>(await PreviewRawAsync(client, warehouseId, locationId, epcs, tenantId));

    /// <summary>Sin <paramref name="placements"/> el campo no se manda, como la app de la rebanada 1.</summary>
    public static object SubmitBody(
        Guid locationId,
        string[]? epcs,
        (Guid VariantId, decimal Quantity)[]? quantities = null,
        DateTimeOffset? occurredAt = null,
        (Guid VariantId, Guid LocationId)[]? placements = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["locationId"] = locationId,
            ["epcs"] = epcs,
            ["quantities"] = quantities?.Select(item => new { variantId = item.VariantId, quantity = item.Quantity }),
            ["occurredAt"] = occurredAt ?? DateTimeOffset.UtcNow,
            ["deviceId"] = "c72-01",
        };
        if (placements is not null)
        {
            body["placements"] = placements.Select(item => new { variantId = item.VariantId, locationId = item.LocationId });
        }

        return body;
    }

    public static async Task<HttpResponseMessage> SubmitRawAsync(
        HttpClient client, Guid warehouseId, object body, string? key = null, string tenantId = TenantId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, CountsUrl(warehouseId, tenantId))
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    public static async Task<RfidCountDto> SubmitAsync(
        HttpClient client,
        Guid warehouseId,
        Guid locationId,
        string[] epcs,
        (Guid VariantId, decimal Quantity)[]? quantities = null,
        (Guid VariantId, Guid LocationId)[]? placements = null) =>
        await ReadAsync<RfidCountDto>(
            await SubmitRawAsync(client, warehouseId, SubmitBody(locationId, epcs, quantities, placements: placements)));

    public static Task<long> CountRowsAsync(TestDatabase database, string table) =>
        ScalarAsync<long>(database, $"SELECT count(*) FROM wms.{table}");

    /// <summary>Lo que un preview no puede tocar.</summary>
    public static Task<string> WrittenRowsAsync(TestDatabase database) =>
        ScalarAsync<string>(
            database,
            """
            SELECT (SELECT count(*) FROM wms.rfid_counts) || '|' || (SELECT count(*) FROM wms.adjustments) || '|'
                || (SELECT count(*) FROM wms.incidents) || '|' || (SELECT count(*) FROM wms.operation_receipts) || '|'
                || (SELECT count(*) FROM wms.variant_profiles)
            """);

    /// <summary>Una estantería nueva, con su zona y su pasillo, por la API.</summary>
    public static async Task<Guid> CreateRackAsync(HttpClient manager, Guid warehouseId, string tenantId = TenantId)
    {
        async Task<Guid> CreateAsync(Guid? parent, string code, string kind)
        {
            var response = await manager.PostAsJsonAsync(
                $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/locations",
                new LocationRequest(parent, code, kind, "Storage", false, false, null, null, null, 0, null),
                Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
            return (await response.Content.ReadFromJsonAsync<LocationDto>(Ct))!.Id;
        }

        var zone = await CreateAsync(null, "ZR", "Zone");
        var aisle = await CreateAsync(zone, "AI-R", "Aisle");
        return await CreateAsync(aisle, "RK-X", "Rack");
    }

    /// <summary>Un conteo con una línea, por SQL: para lo que sólo necesita que la fila exista.</summary>
    public static async Task InsertCountAsync(TestDatabase database, Guid tenantId, Guid warehouseId, Guid rackId, Guid memberId)
    {
        var count = Guid.CreateVersion7();
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.rfid_counts
                (id, tenant_id, warehouse_id, rack_id, counted_by, device_id, occurred_at, recorded_at, unknown_tags)
            VALUES (@id, @t, @w, @rack, @member, 'c72-01', now(), now(), 0)
            """,
            ("id", count),
            ("t", tenantId),
            ("w", warehouseId),
            ("rack", rackId),
            ("member", memberId));
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.rfid_count_lines (id, rfid_count_id, variant_id, tags_read, expected_qty, status)
            VALUES (@id, @count, @variant, 0, 0, 'Matches')
            """,
            ("id", Guid.CreateVersion7()),
            ("count", count),
            ("variant", Guid.CreateVersion7()));
    }
}
