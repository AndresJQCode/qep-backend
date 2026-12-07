using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>El plano sembrado que comparten las pruebas del visor, del diagnóstico y de la simulación.</summary>
internal static class LayoutTestSupport
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public sealed record Plan(
        LedgerSetup Setup,
        Guid Zone,
        Guid Aisle,
        Guid Rack,
        Guid Level1,
        Guid Level2,
        Guid Bin1A,
        Guid Bin1B,
        Guid Bin2A,
        Guid RackElement,
        Guid ZoneElement);

    public static async Task<Guid> CreateLocationAsync(
        HttpClient manager, Guid warehouseId, Guid? parent, string code, string kind, bool stores = false, int? maxUnits = null)
    {
        var response = await manager.PostAsJsonAsync(
            $"{WmsUrl()}/warehouses/{warehouseId}/locations",
            new LocationRequest(parent, code, kind, "Storage", stores, false, null, null, maxUnits, 0, null),
            Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var location = await response.Content.ReadFromJsonAsync<LocationDto>(Ct);
        return location!.Id;
    }

    /// <summary>La zona «A» (la de <see cref="ArrangeAsync"/>, con el bin de piso <c>A-01-02</c>) con un pasillo, una estantería, dos niveles
    /// y tres bins; el plano con un elemento para la estantería y otro para la zona.</summary>
    public static async Task<Plan> ArrangePlanAsync(PostgreSqlContainer database, QepApiFactory factory, bool withLayout = true)
    {
        var s = await ArrangeAsync(database, factory);
        var zone = (await ListLocationsAsync(s.Manager, s.WarehouseId)).Single(location => location.Code == "A").Id;
        var aisle = await CreateLocationAsync(s.Manager, s.WarehouseId, zone, "AI-01", "Aisle");
        var rack = await CreateLocationAsync(s.Manager, s.WarehouseId, aisle, "RK-1", "Rack");
        // Los niveles a propósito en orden inverso al de los códigos: el nivel sale del orden por código, no del de creación.
        var level2 = await CreateLocationAsync(s.Manager, s.WarehouseId, rack, "RK-1-L2", "Level");
        var level1 = await CreateLocationAsync(s.Manager, s.WarehouseId, rack, "RK-1-L1", "Level");
        var bin1B = await CreateLocationAsync(s.Manager, s.WarehouseId, level1, "RK-1-L1-B2", "Bin", stores: true, maxUnits: 10);
        var bin1A = await CreateLocationAsync(s.Manager, s.WarehouseId, level1, "RK-1-L1-B1", "Bin", stores: true, maxUnits: 10);
        var bin2A = await CreateLocationAsync(s.Manager, s.WarehouseId, level2, "RK-1-L2-B1", "Bin", stores: true);

        var rackElement = Guid.CreateVersion7();
        var zoneElement = Guid.CreateVersion7();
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
                    (@zoneElement, @t, @w, 'Zone', @zone, 'Zona A', 0, 0, 20, 30, 0.1, 0, NULL, NULL),
                    (@rackElement, @t, @w, 'Rack', @rack, 'Estantería 1', 2.5, 4, 1.2, 8, 4.5, 90, 2, 4),
                    (@dock, @t, @w, 'Dock', NULL, 'Muelle libre', 30, 0, 3, 3, 0.1, 0, NULL, NULL)
                """,
                ("zoneElement", zoneElement),
                ("rackElement", rackElement),
                ("dock", Guid.CreateVersion7()),
                ("t", s.TenantId),
                ("w", s.WarehouseId),
                ("zone", zone),
                ("rack", rack));
        }

        return new Plan(s, zone, aisle, rack, level1, level2, bin1A, bin1B, bin2A, rackElement, zoneElement);
    }
}
