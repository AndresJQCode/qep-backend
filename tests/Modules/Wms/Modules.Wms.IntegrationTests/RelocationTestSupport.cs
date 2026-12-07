using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// La bodega de las pruebas de la reubicación (spec 2026-12-07): dos pasillos con una estantería de tres niveles cada uno (los niveles
/// 1 y 2 son cómodos), un muelle como origen del recorrido, la estantería 1 a 6,5 y 10,5 m y la 2 a 43,5 y 47,5 m. El producto que
/// más rota está lejos, el segundo lejos y en alto, y uno sin rotación ocupa la mejor posición.
/// </summary>
internal static class RelocationTestSupport
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public sealed record Site(
        LedgerSetup Setup,
        Guid Slow,
        Guid Idle,
        Guid Aisle1,
        Guid Aisle2,
        Guid Near1A,
        Guid Near1B,
        Guid Near2A,
        Guid Near3A,
        Guid Far1A,
        Guid Far1B,
        Guid Far2A,
        Guid Far3A)
    {
        /// <summary>El que más rota: la variante del montaje.</summary>
        public Guid Fast => Setup.VariantId;

        public Guid Warehouse => Setup.WarehouseId;

        public Guid[] Aisle1Bins => [Near1A, Near1B, Near2A, Near3A];

        public Guid[] Aisle2Bins => [Far1A, Far1B, Far2A, Far3A];

        public Guid[] ComfortBins => [Near1A, Near1B, Near2A, Far1A, Far1B, Far2A];
    }

    public static string SummaryUrl(Guid warehouseId, string tenantId = TenantId) =>
        $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/intelligence/summary";

    public static string ProposalsUrl(Guid warehouseId, string tenantId = TenantId) =>
        $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/relocation-proposals";

    public static string ProposalUrl(Guid warehouseId, Guid id, string tenantId = TenantId) =>
        $"{ProposalsUrl(warehouseId, tenantId)}/{id}";

    /// <summary>El cuerpo por defecto: menos recorrido, todo y hasta diez movimientos, sin reglas prendidas.</summary>
    public static object ProposalBody(
        string objective = "LessTravel",
        string scope = "All",
        int maxMoves = 10,
        bool comfortLevelsOnly = false,
        bool sameAisleOnly = false) =>
        new { objective, scope, maxMoves, rules = new { comfortLevelsOnly, sameAisleOnly } };

    public static HttpRequestMessage Post(string url, object? body = null, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Content = body is null ? null : JsonContent.Create(body);
        request.Headers.Add("X-Qep-Client", "web");
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return request;
    }

    /// <summary>Calcula con una clave nueva y devuelve la propuesta.</summary>
    public static async Task<JsonElement> CalculateAsync(HttpClient client, Guid warehouseId, object? body = null) =>
        await JsonAsync(
            await client.SendAsync(
                Post(ProposalsUrl(warehouseId), body ?? ProposalBody(), Guid.NewGuid().ToString()), Ct),
            HttpStatusCode.Created);

    public static async Task<JsonElement> ReadProposalAsync(HttpClient client, Guid warehouseId, Guid id) =>
        await JsonAsync(await client.GetAsync(ProposalUrl(warehouseId, id), Ct), HttpStatusCode.OK);

    public static List<JsonElement> MovesOf(JsonElement proposal) => [.. proposal.GetProperty("moves").EnumerateArray()];

    public static (Guid From, Guid To)[] RouteOf(JsonElement proposal) =>
        [.. MovesOf(proposal).Select(move => (move.GetProperty("fromLocationId").GetGuid(), move.GetProperty("toLocationId").GetGuid()))];

    /// <summary>Quien calcula, aprueba y descarta.</summary>
    public static HttpClient CreatePlanner(QepApiFactory factory) =>
        CreateClient(
            factory,
            SubjectId,
            TenantId,
            WmsPermissions.IntelligenceRead,
            WmsPermissions.IntelligenceManage,
            WmsPermissions.TaskManage,
            WmsPermissions.DocumentRead);

    public static async Task<Site> ArrangeSiteAsync(
        PostgreSqlContainer database, QepApiFactory factory, bool withLayout = true, bool withPicks = true, bool fastByLot = false)
    {
        var s = await ArrangeAsync(database, factory);
        var slow = await CreateVariantAsync(factory, "V2", null, [12], "Producto lento");
        var idle = await CreateVariantAsync(factory, "V3", null, [12], "Producto quieto");
        var zone = (await ListLocationsAsync(s.Manager, s.WarehouseId)).Single(location => location.Code == "A").Id;

        var (aisle1, rack1, near) = await CreateRackAsync(s, zone, "1");
        var (aisle2, rack2, far) = await CreateRackAsync(s, zone, "2");

        if (withLayout)
        {
            await ExecuteAsync(
                database,
                """
                INSERT INTO wms.warehouse_layouts (warehouse_id, tenant_id, width_m, length_m, height_m, version, created_at, updated_at)
                VALUES (@w, @t, 40, 60, 8.5, 3, now(), now())
                """,
                ("w", s.WarehouseId),
                ("t", s.TenantId));
            await ExecuteAsync(
                database,
                """
                INSERT INTO wms.layout_elements
                    (id, tenant_id, warehouse_id, kind, location_id, name, x_m, z_m, width_m, depth_m, height_m, rotation_deg, levels, positions)
                VALUES
                    (@e1, @t, @w, 'Rack', @rack1, 'Estantería 1', 3, 3, 8, 1, 4.5, 0, 3, 2),
                    (@e2, @t, @w, 'Rack', @rack2, 'Estantería 2', 3, 40, 8, 1, 4.5, 0, 3, 2),
                    (@dock, @t, @w, 'Dock', NULL, 'Muelle', 0, 0, 2, 2, 0.1, 0, NULL, NULL)
                """,
                ("e1", Guid.CreateVersion7()),
                ("e2", Guid.CreateVersion7()),
                ("dock", Guid.CreateVersion7()),
                ("t", s.TenantId),
                ("w", s.WarehouseId),
                ("rack1", rack1),
                ("rack2", rack2));
        }

        var site = new Site(s, slow, idle, aisle1, aisle2, near[0], near[1], near[2], near[3], far[0], far[1], far[2], far[3]);
        if (fastByLot)
        {
            // El producto que más rota controlado por lote: 6 de un lote y 2 de otro en la misma ubicación.
            await SetTrackingAsync(s.Manager, s.VariantId, "Lot");
            await StockAsync(factory, s, site.Far1B, 6, await CreateLotAsync(factory, s, s.VariantId, "L-1"));
            await StockAsync(factory, s, site.Far1B, 2, await CreateLotAsync(factory, s, s.VariantId, "L-2"));
        }
        else
        {
            await StockAsync(factory, s, site.Far1B, 6);
        }

        await StockAsync(factory, s, site.Far3A, 4, variant: slow);
        await StockAsync(factory, s, site.Near1A, 5, variant: idle);

        if (withPicks)
        {
            // La primera línea hace 9 días y medio: la ventana efectiva son 10 días.
            var first = DateTimeOffset.UtcNow.AddDays(-9.5);
            for (var index = 0; index < 10; index++)
            {
                await SeedPickAsync(database, site, site.Far1B, site.Fast, first.AddHours(index));
            }

            for (var index = 0; index < 3; index++)
            {
                await SeedPickAsync(database, site, site.Far3A, slow, first.AddHours(index + 1));
            }
        }

        return site;
    }

    // Bins en el orden: L1-B1, L1-B2, L2-B1, L3-B1.
    private static async Task<(Guid Aisle, Guid Rack, Guid[] Bins)> CreateRackAsync(LedgerSetup s, Guid zone, string number)
    {
        var aisle = await CreateLocationAsync(s, zone, $"AI-{number}", "Aisle");
        var rack = await CreateLocationAsync(s, aisle, $"RK-{number}", "Rack");
        var level1 = await CreateLocationAsync(s, rack, $"RK-{number}-L1", "Level");
        var level2 = await CreateLocationAsync(s, rack, $"RK-{number}-L2", "Level");
        var level3 = await CreateLocationAsync(s, rack, $"RK-{number}-L3", "Level");
        Guid[] bins =
        [
            await CreateLocationAsync(s, level1, $"RK-{number}-L1-B1", "Bin", bin: true),
            await CreateLocationAsync(s, level1, $"RK-{number}-L1-B2", "Bin", bin: true),
            await CreateLocationAsync(s, level2, $"RK-{number}-L2-B1", "Bin", bin: true),
            await CreateLocationAsync(s, level3, $"RK-{number}-L3-B1", "Bin", bin: true),
        ];
        return (aisle, rack, bins);
    }

    private static async Task<Guid> CreateLocationAsync(LedgerSetup s, Guid parent, string code, string kind, bool bin = false)
    {
        var response = await s.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/warehouses/{s.WarehouseId}/locations",
            new LocationRequest(parent, code, kind, bin ? "Picking" : "Storage", bin, bin, null, null, null, 0, null),
            Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<LocationDto>(Ct))!.Id;
    }

    /// <summary>Una línea de picking en el libro (insertar sí se puede: el trigger sólo impide cambiar o borrar).</summary>
    public static async Task SeedPickAsync(
        PostgreSqlContainer database, Site site, Guid from, Guid variant, DateTimeOffset occurredAt) =>
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.stock_movements
                (id, tenant_id, owner_id, variant_id, from_location_id, from_status, to_location_id, to_status, quantity, reason,
                 batch_id, idempotency_key, actor_id, actor_type, occurred_at, recorded_at)
            SELECT @id, @tenant, @owner, @variant, @from, 'Available', w.handling_location_id, 'Available', 1, 'Pick',
                   @batch, @key, @actor, 'Human', @at, now()
            FROM wms.warehouses w WHERE w.id = @warehouse
            """,
            ("id", Guid.CreateVersion7()),
            ("tenant", site.Setup.TenantId),
            ("owner", site.Setup.OwnerId),
            ("variant", variant),
            ("from", from),
            ("warehouse", site.Warehouse),
            ("batch", Guid.CreateVersion7()),
            ("key", Guid.NewGuid().ToString()),
            ("actor", Guid.Parse(SubjectId)),
            ("at", occurredAt));

    /// <summary>Guarda y activa una versión del perfil operativo por la API.</summary>
    public static async Task ActivateProfileAsync(QepApiFactory factory, Site site)
    {
        using var intelligence = OperatingProfileTestSupport.CreateIntelligence(factory);
        await OperatingProfileTestSupport.SaveAsync(
            intelligence,
            site.Warehouse,
            OperatingProfileTestSupport.ValidProfile(profile => profile["operators"] = new[] { OperatingProfileTestSupport.Picker(site.Setup.MemberId) }),
            activate: true);
    }

    /// <summary>Lo que ninguna lectura ni cálculo puede cambiar: tareas, movimientos y saldos.</summary>
    public static async Task<(long Tasks, long Movements, decimal OnHand, decimal Reserved)> InventoryOfAsync(PostgreSqlContainer database) =>
        (await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks"),
         await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements"),
         await ScalarAsync<decimal>(database, "SELECT coalesce(sum(abs(on_hand)), 0) FROM wms.stock_balances"),
         await ScalarAsync<decimal>(database, "SELECT coalesce(sum(reserved), 0) FROM wms.stock_balances"));

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }
}
