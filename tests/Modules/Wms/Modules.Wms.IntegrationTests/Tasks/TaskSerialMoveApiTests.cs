using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Spec serie R3: los movimientos de un paso con serie. <c>confirm</c> y <c>short</c> traen los textos escaneados, que se resuelven
/// antes del ledger con el texto que falló en la extensión <c>serials</c>; la línea dice si la variante es por serie.</summary>
public sealed class TaskSerialMoveApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Floor(LedgerSetup Setup, Guid Destination, TaskDto Task, HttpClient Client);

    /// <summary>Dos series en A-01-02, un movimiento de dos a B-01-01 y un operario que ya lo reclamó.</summary>
    private static async Task<Floor> ArrangeFloorAsync(PostgreSqlContainer database, QepApiFactory factory)
    {
        var s = await ArrangeAsync(database, factory);
        await SetTrackingAsync(s.Manager, s.VariantId, "Serial");
        var destination = await CreateDestinationAsync(s);
        await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);
        await ReceiveSerialAsync(factory, s, "IMEI-2", s.BinA);
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 2)]));
        var (_, client) = await SeedOperatorAsync(factory);
        var task = await ReadAsync<TaskDto>(await NextRawAsync(client, s.WarehouseId));
        return new Floor(s, destination, task, client);
    }

    private static async Task<HttpResponseMessage> PostKeyedAsync(HttpClient client, string url, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    private static Task<HttpResponseMessage> ConfirmAsync(Floor floor, decimal quantity, string[]? serials) =>
        PostKeyedAsync(
            floor.Client,
            $"{TasksUrl()}/{floor.Task.Id}/lines/{floor.Task.Lines[0].Id}/confirm",
            new
            {
                leaseToken = floor.Task.LeaseToken,
                fromLocationId = floor.Setup.BinA,
                toLocationId = floor.Destination,
                quantity,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
                serials,
            });

    private static Task<HttpResponseMessage> ShortAsync(Floor floor, decimal found, string[]? serials) =>
        PostKeyedAsync(
            floor.Client,
            $"{TasksUrl()}/{floor.Task.Id}/lines/{floor.Task.Lines[0].Id}/short",
            new
            {
                leaseToken = floor.Task.LeaseToken,
                quantityFound = found,
                incidentType = "ShortMove",
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
                serials,
            });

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
    public async Task PutawayOfSerialsMovesEachSerial()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        Assert.Equal("Serial", floor.Task.Lines[0].Tracking);
        var response = await ConfirmAsync(floor, 2, ["IMEI-2", " IMEI-1 "]);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Equal(floor.Destination, await LocationOfAsync(database, "IMEI-1"));
        Assert.Equal(floor.Destination, await LocationOfAsync(database, "IMEI-2"));
        Assert.Equal(
            2L,
            await ScalarAsync<long>(
                database,
                "SELECT count(*) FROM wms.stock_movements WHERE document_type = 'Task' AND quantity = 1 AND serial_unit_id IS NOT NULL"));
    }

    [Fact]
    public async Task UnknownSerialIs422WithTheSerial()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var unknown = await ConfirmAsync(floor, 2, ["IMEI-1", "IMEI-9"]);
        var missing = await ConfirmAsync(floor, 2, null);
        var fewer = await ConfirmAsync(floor, 2, ["IMEI-1"]);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.unknown", "IMEI-9"), await ProblemAsync(unknown));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.required"), (missing.StatusCode, await CodeOfAsync(missing)));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.count_mismatch", "IMEI-1"), await ProblemAsync(fewer));
        Assert.Equal(floor.Setup.BinA, await LocationOfAsync(database, "IMEI-1"));
    }

    [Fact]
    public async Task SerialFromAnotherBinIsNotAtLocation()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        await ReceiveSerialAsync(factory, floor.Setup, "IMEI-3", floor.Setup.Receiving);

        var response = await ConfirmAsync(floor, 2, ["IMEI-1", "IMEI-3"]);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.not_at_location", "IMEI-3"), await ProblemAsync(response));
    }

    [Fact]
    public async Task AShortMovesTheSerialsThatWereFound()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ShortAsync(floor, 1, ["IMEI-2"]);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Equal(floor.Destination, await LocationOfAsync(database, "IMEI-2"));
        Assert.Equal(floor.Setup.BinA, await LocationOfAsync(database, "IMEI-1"));
    }

    /// <summary>Un <c>Replenish</c> de dos series con su asignación abierta en la reserva: las series viajan con la asignación (una entrada con
    /// dos series y la fila de reserva), y lo apartado llega al destino.</summary>
    [Fact]
    public async Task ReplenishCarriesSerials()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await SetTrackingAsync(s.Manager, s.VariantId, "Serial");
        var destination = await CreateDestinationAsync(s);
        await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);
        await ReceiveSerialAsync(factory, s, "IMEI-2", s.BinA);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
            var reservation = Reservation.OpenLocated(
                s.TenantId, s.OwnerId, s.WarehouseId, s.VariantId, s.BinA, null, 2m,
                InventoryDocumentTypes.Order, Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow);
            dbContext.Set<Reservation>().Add(reservation);
            var replenish = WarehouseTask.CreateReplenish(
                s.TenantId,
                $"T-{Guid.NewGuid():N}"[..32],
                new WarehouseId(s.WarehouseId),
                new OwnerId(s.OwnerId),
                [WarehouseTaskLine.Create(
                    s.VariantId, null, StockStatus.Available, new LocationId(s.BinA), new LocationId(destination), 2m, reservation.Id)],
                Guid.CreateVersion7(),
                DateTimeOffset.UtcNow);
            await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
            dbContext.Set<WarehouseTask>().Add(replenish);
            await scope.ServiceProvider.GetRequiredService<IInventoryLedger>().PostAsync(
                new LedgerBatch(
                    s.TenantId,
                    Guid.CreateVersion7(),
                    $"seed-{Guid.NewGuid():N}",
                    new LedgerActor(Guid.Empty, LedgerActorType.System, null),
                    [],
                    [new ReservationShift(new StockKey(s.OwnerId, s.BinA, s.VariantId, null, StockStatus.Available), 2m)]),
                Ct);
            await unitOfWork.SaveChangesAsync(Ct);
        }

        var (_, client) = await SeedOperatorAsync(factory);
        using var _c = client;
        var floor = new Floor(s, destination, await ReadAsync<TaskDto>(await NextRawAsync(client, s.WarehouseId)), client);

        var response = await ConfirmAsync(floor, 2, ["IMEI-1", "IMEI-2"]);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Equal(destination, await LocationOfAsync(database, "IMEI-1"));
        Assert.Equal(destination, await LocationOfAsync(database, "IMEI-2"));
        Assert.Equal(
            2m,
            await ScalarAsync<decimal>(
                database,
                "SELECT reserved FROM wms.stock_balances WHERE location_id = @l AND variant_id = @v",
                ("l", destination),
                ("v", s.VariantId)));
    }

    [Fact]
    public async Task SerialsOnAVariantWithoutSerialAreNotAllowed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 5);
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 2)]));
        var (_, client) = await SeedOperatorAsync(factory);
        using var _c = client;
        var floor = new Floor(s, destination, await ReadAsync<TaskDto>(await NextRawAsync(client, s.WarehouseId)), client);

        var response = await ConfirmAsync(floor, 2, ["IMEI-1", "IMEI-2"]);

        Assert.Equal("None", floor.Task.Lines[0].Tracking);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.not_allowed", "IMEI-1,IMEI-2"), await ProblemAsync(response));
    }
}
