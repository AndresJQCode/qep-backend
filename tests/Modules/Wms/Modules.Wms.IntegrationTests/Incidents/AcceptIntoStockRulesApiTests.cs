using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Incidents.IncidentTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Incidents;

/// <summary>Cuándo <c>AcceptIntoStock</c> de un <c>SyncConflict</c> tiene algo seguro que aplicar (revisión final de T2, M3 y L3): la
/// acción rechazada que apuntó a otro destino, la variante de lotes sin lote y una cantidad mayor que lo que falta de la línea no
/// se ofrecen ni se aceptan: sólo se rechazan.</summary>
public sealed class AcceptIntoStockRulesApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Floor(LedgerSetup Setup, Guid Destination, TaskDto Task, Incident Incident);

    /// <summary>10 en A-01-02, un movimiento de 5 hacia B-01-01 y un <c>SyncConflict</c> por <paramref name="found"/> con el cuerpo
    /// crudo que se indique.</summary>
    private static async Task<Floor> ArrangeAsync(
        PostgreSqlContainer database, QepApiFactory factory, decimal found = 3, Func<Guid, string?>? payload = null, string? tracking = null)
    {
        var s = await WmsLedgerSeeding.ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        if (tracking is not null)
        {
            await SetTrackingAsync(s.Manager, s.VariantId, tracking);
        }
        else
        {
            await StockAsync(factory, s, s.BinA, 10);
        }

        var task = await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 5)]));
        var subject = new IncidentSubject(
            task.Id, task.Lines[0].Id, new LocationId(s.BinA), s.VariantId, null, StockStatus.Available, null, found);
        var incident = await NumberAndSaveAsync(
            factory,
            s,
            number => NewIncident(
                s,
                number,
                IncidentType.SyncConflict,
                subject,
                rawPayload: payload?.Invoke(destination),
                reportedBy: Guid.CreateVersion7(),
                operationKey: Guid.NewGuid().ToString()));
        return new Floor(s, destination, task, incident);
    }

    // Otro conflicto sobre la misma línea (el mismo operario reenvía la acción con otra clave).
    private static Task<Incident> AnotherConflictAsync(QepApiFactory factory, Floor floor, decimal found) =>
        NumberAndSaveAsync(
            factory,
            floor.Setup,
            number => NewIncident(
                floor.Setup,
                number,
                IncidentType.SyncConflict,
                new IncidentSubject(
                    floor.Task.Id, floor.Task.Lines[0].Id, new LocationId(floor.Setup.BinA), floor.Setup.VariantId, null,
                    StockStatus.Available, null, found),
                reportedBy: Guid.CreateVersion7(),
                operationKey: Guid.NewGuid().ToString()));

    private static async Task<IncidentDto> GetIncidentAsync(HttpClient client, Guid id)
    {
        var response = await client.GetAsync($"{WmsUrl()}/incidents/{id}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IncidentDto>(Ct))!;
    }

    private static Task<HttpResponseMessage> AcceptIntoStockAsync(HttpClient client, Guid id) =>
        client.PostAsJsonAsync($"{WmsUrl()}/incidents/{id}/resolve", new { version = 1, resolution = "AcceptIntoStock" }, Ct);

    private static async Task AssertNotOfferedNorAcceptedAsync(PostgreSqlContainer database, Floor floor)
    {
        var dto = await GetIncidentAsync(floor.Setup.Manager, floor.Incident.Id);
        Assert.DoesNotContain("AcceptIntoStock", dto.AllowedResolutions);
        Assert.True(dto.CanBeRejected);

        var response = await AcceptIntoStockAsync(floor.Setup.Manager, floor.Incident.Id);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.incident.resolution_not_allowed", await CodeOfAsync(response));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE document_type = 'Incident'"));
        Assert.Equal("Open", (await GetIncidentAsync(floor.Setup.Manager, floor.Incident.Id)).Status);
    }

    [Fact]
    public async Task ARejectedActionThatTargetedAnotherDestinationCannotBeAcceptedIntoStock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(
            database, factory, payload: _ => $$"""{"action":"confirm","toLocationId":"{{Guid.NewGuid()}}","quantity":3}""");

        await AssertNotOfferedNorAcceptedAsync(database, floor);
    }

    [Fact]
    public async Task ARejectedActionThatTargetedTheLineDestinationIsStillAccepted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(
            database, factory, payload: destination => $$"""{"action":"confirm","toLocationId":"{{destination}}","quantity":3}""");

        var dto = await GetIncidentAsync(floor.Setup.Manager, floor.Incident.Id);
        var response = await AcceptIntoStockAsync(floor.Setup.Manager, floor.Incident.Id);

        Assert.Contains("AcceptIntoStock", dto.AllowedResolutions);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AConflictOfALotTrackedVariantWithoutLotCannotBeAcceptedIntoStock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory, tracking: "Lot");

        await AssertNotOfferedNorAcceptedAsync(database, floor);
    }

    [Fact]
    public async Task AQuantityBeyondWhatTheLineStillMissesCannotBeAcceptedIntoStock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory, found: 6);

        await AssertNotOfferedNorAcceptedAsync(database, floor);
    }

    [Fact]
    public async Task ConflictsOnOneLineCannotTogetherMoveMoreThanItMisses()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory, found: 3);
        var second = await AnotherConflictAsync(factory, floor, 3);

        var first = await AcceptIntoStockAsync(floor.Setup.Manager, floor.Incident.Id);
        var offered = await GetIncidentAsync(floor.Setup.Manager, second.Id);
        var refused = await AcceptIntoStockAsync(floor.Setup.Manager, second.Id);

        // 3 + 3 son 6 y a la línea le faltaban 5: la primera pasa y la segunda ya no se ofrece ni se acepta.
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.DoesNotContain("AcceptIntoStock", offered.AllowedResolutions);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal("wms.incident.resolution_not_allowed", await CodeOfAsync(refused));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE document_type = 'Incident'"));
    }

    [Fact]
    public async Task TwoConcurrentResolvesOnOneLineMoveStockOnlyOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory, found: 3);
        var second = await AnotherConflictAsync(factory, floor, 3);

        var responses = await Task.WhenAll(
            AcceptIntoStockAsync(floor.Setup.Manager, floor.Incident.Id), AcceptIntoStockAsync(floor.Setup.Manager, second.Id));

        Assert.DoesNotContain(responses, response => (int)response.StatusCode >= 500);
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE document_type = 'Incident'"));
    }

    [Fact]
    public async Task AQuantityEqualToWhatTheLineStillMissesIsAccepted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeAsync(database, factory, found: 5);

        var dto = await GetIncidentAsync(floor.Setup.Manager, floor.Incident.Id);
        var response = await AcceptIntoStockAsync(floor.Setup.Manager, floor.Incident.Id);

        Assert.Contains("AcceptIntoStock", dto.AllowedResolutions);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // --- T6 §5.10 (D-9, V-11): conflictos sobre líneas que llevan una asignación ---

    /// <summary>Un <c>SyncConflict</c> por <paramref name="found"/> sobre la primera línea de la tarea, desde <paramref name="from"/>.</summary>
    private static Task<Incident> ConflictOnAsync(Outbound.OutboundFixture f, TaskDto task, Guid from, decimal found) =>
        NumberAndSaveAsync(
            f.Factory,
            f.Setup,
            number => NewIncident(
                f.Setup,
                number,
                IncidentType.SyncConflict,
                new IncidentSubject(task.Id, task.Lines[0].Id, new LocationId(from), f.Variant, null, StockStatus.Available, null, found),
                reportedBy: Guid.CreateVersion7(),
                operationKey: Guid.NewGuid().ToString()));

    /// <summary>Un pedido de 5 sin nada en picking y 5 en una reserva: su <c>Replenish</c> (reserva → picking) está publicado.</summary>
    private static async Task<(Outbound.OutboundFixture F, Guid Reserve, TaskDto Replenish, Guid OutboundId)> ReplenishingOrderAsync()
    {
        var f = await Outbound.OutboundFixture.CreateAsync();
        var reserve = await CreateBinAsync(f.Manager, f.WarehouseId, "R", "R-01-01", allowsPicking: false);
        await f.StockAsync(reserve.Id, 5);
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);
        await f.AllocateAsync(released.Id, released.Version);
        var replenishId = await Outbound.OutboundPickingApiTests.ReplenishIdAsync(f, released.Id);
        return (f, reserve.Id, await GetAsync(f.Manager, replenishId), released.Id);
    }

    [Fact]
    public async Task ASyncConflictOnAnOpenReplenishCannotBeAccepted()
    {
        var (f, reserve, replenish, _) = await ReplenishingOrderAsync();
        await using var _f = f;
        var incident = await ConflictOnAsync(f, replenish, reserve, 3);

        var dto = await GetIncidentAsync(f.Manager, incident.Id);
        var response = await AcceptIntoStockAsync(f.Manager, incident.Id);

        Assert.DoesNotContain("AcceptIntoStock", dto.AllowedResolutions);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.incident.resolution_not_allowed", await CodeOfAsync(response));
        Assert.Contains("La tarea sigue abierta", await BodyAsync(response), StringComparison.Ordinal);
        Assert.Equal(5m, await OnHandAsync(f.Database, reserve, f.Variant, StockStatus.Available));
    }

    [Fact]
    public async Task ASyncConflictOnAClosedReplenishIsAcceptedWithoutReservedError()
    {
        var (f, reserve, replenish, _) = await ReplenishingOrderAsync();
        await using var _f = f;
        var incident = await ConflictOnAsync(f, replenish, reserve, 3);
        // Cancelar el Replenish suelta su asignación en la reserva (y la re-asignación no vuelve a pedirle a esa reserva).
        await ActionAsync(f.Manager, replenish.Id, "cancel", new { reason = "se resuelve por la novedad", version = replenish.Version });

        var dto = await GetIncidentAsync(f.Manager, incident.Id);
        var response = await AcceptIntoStockAsync(f.Manager, incident.Id);

        Assert.Contains("AcceptIntoStock", dto.AllowedResolutions);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        Assert.Equal((2m, 3m), (
            await OnHandAsync(f.Database, reserve, f.Variant, StockStatus.Available),
            await OnHandAsync(f.Database, f.Bin, f.Variant, StockStatus.Available)));
    }

    [Fact]
    public async Task ASyncConflictOnAPickCanOnlyBeRejected()
    {
        await using var f = await Outbound.OutboundFixture.CreateAsync();
        var (_, allocated) = await Outbound.OutboundPickingApiTests.AllocatedAsync(f, quantity: 3, stock: 3);
        var pick = await GetAsync(f.Manager, Assert.Single(await Outbound.OutboundPickingApiTests.PicksAsync(f, allocated.Id)).Id);
        var incident = await ConflictOnAsync(f, pick, f.Bin, 2);

        var dto = await GetIncidentAsync(f.Manager, incident.Id);
        var response = await AcceptIntoStockAsync(f.Manager, incident.Id);

        Assert.DoesNotContain("AcceptIntoStock", dto.AllowedResolutions);
        Assert.True(dto.CanBeRejected);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.incident.resolution_not_allowed", await CodeOfAsync(response));
        Assert.Equal(3m, await OnHandAsync(f.Database, f.Bin, f.Variant, StockStatus.Available));
    }
}
