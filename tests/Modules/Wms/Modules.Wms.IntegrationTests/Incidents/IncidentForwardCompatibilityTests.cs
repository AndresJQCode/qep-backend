using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Incidents.IncidentTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Incidents;

// Host propio en todas: deja DDL en la base.
/// <summary>Un pod más nuevo puede escribir un tipo o una resolución de novedad que este build no conoce (el corte siguiente se
/// despliega encima de éste): la bandeja y el tablero de uno más viejo no pueden responder 500 por esa fila (spec T3a §12 «Menores»,
/// spec T4 §5.10). Cada prueba tiene su base, así que puede quitar un <c>CHECK</c> para escribir el valor «del futuro».</summary>
public sealed class IncidentForwardCompatibilityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnUnknownTypeDoesNotBreakTheList()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var known = await NumberAndSaveAsync(factory, s, number => NewIncident(s, number));
        var future = await NumberAndSaveAsync(factory, s, number => NewIncident(s, number));
        await ExecuteAsync(database, "ALTER TABLE wms.incidents DROP CONSTRAINT \"CK_incidents_type\"");
        await ExecuteAsync(database, "UPDATE wms.incidents SET type = 'FutureType' WHERE id = @id", ("id", future.Id));

        var list = await s.Manager.GetAsync($"{WmsUrl()}/incidents?warehouseId={s.WarehouseId}", Ct);
        var board = await s.Manager.GetAsync($"{TasksUrl()}/summary?warehouseId={s.WarehouseId}", Ct);

        Assert.True(list.IsSuccessStatusCode, await BodyAsync(list));
        var page = (await list.Content.ReadFromJsonAsync<IncidentPageDto>(Ct))!;
        Assert.Equal(1, page.TotalCount);
        Assert.Equal([known.Id], page.Items.Select(item => item.Id));
        Assert.True(board.IsSuccessStatusCode, await BodyAsync(board));
        // El tablero cuenta sólo lo que este build sabe leer.
        Assert.Equal(1, (await board.Content.ReadFromJsonAsync<TaskBoardDto>(Ct))!.OpenIncidents);
    }

    [Fact]
    public async Task AnUnknownResolutionDoesNotBreakTheList()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var known = await NumberAndSaveAsync(factory, s, number => NewIncident(s, number));
        var future = await NumberAndSaveAsync(factory, s, number => NewIncident(s, number));
        await ExecuteAsync(database, "ALTER TABLE wms.incidents DROP CONSTRAINT \"CK_incidents_resolution\"");
        await ExecuteAsync(database, "UPDATE wms.incidents SET resolution = 'FutureResolution' WHERE id = @id", ("id", future.Id));

        var list = await s.Manager.GetAsync($"{WmsUrl()}/incidents?warehouseId={s.WarehouseId}", Ct);

        Assert.True(list.IsSuccessStatusCode, await BodyAsync(list));
        var page = (await list.Content.ReadFromJsonAsync<IncidentPageDto>(Ct))!;
        Assert.Equal([known.Id], page.Items.Select(item => item.Id));
    }
}
