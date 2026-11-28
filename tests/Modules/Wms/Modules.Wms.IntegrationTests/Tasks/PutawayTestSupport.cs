using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Cómo arman las pruebas del almacenamiento dirigido (spec T4): lo recibido en el muelle, los bins de almacenamiento con
/// prioridad, clase y tope, las tareas <c>Putaway</c> sembradas con el dominio y las llamadas del operario.</summary>
internal static class PutawayTestSupport
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Un bin de almacenamiento (<c>Storage</c>, no pickea) en la zona <c>S</c>, con su prioridad, clases y tope.</summary>
    public static async Task<Guid> CreateStorageBinAsync(
        LedgerSetup s, string code, int priority = 0, string[]? classes = null, int? maxUnits = null)
    {
        var url = $"{WmsUrl()}/warehouses/{s.WarehouseId}/locations";
        var zone = (await ListLocationsAsync(s.Manager, s.WarehouseId)).FirstOrDefault(value => value.Code == "S");
        if (zone is null)
        {
            var created = await s.Manager.PostAsJsonAsync(
                url, new LocationRequest(null, "S", "Zone", "Storage", false, false, null, null, null, 0, null), Ct);
            created.EnsureSuccessStatusCode();
            zone = (await created.Content.ReadFromJsonAsync<LocationDto>(Ct))!;
        }

        var response = await s.Manager.PostAsJsonAsync(
            url, new LocationRequest(zone.Id, code, "Bin", "Storage", true, false, null, null, maxUnits, priority, classes), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LocationDto>(Ct))!.Id;
    }

    /// <summary>Deja <paramref name="quantity"/> recibidas en el muelle, traídas del proveedor, como lo hace una recepción.</summary>
    public static Task<LedgerPosting> ReceiveAtDockAsync(
        QepApiFactory factory, LedgerSetup s, decimal quantity, Guid? lot = null) =>
        PostAsync(
            factory,
            Batch(s, Entry(s, s.Supplier, StockStatus.Received, s.Receiving, StockStatus.Received, quantity, MovementReason.Receipt, lot)));

    /// <summary>Una tarea <c>Putaway</c> de una línea con lo recibido en el muelle, publicada y sin destino, guardada como lo hace el
    /// generador.</summary>
    public static async Task<WarehouseTask> SeedPutawayAsync(
        QepApiFactory factory, LedgerSetup s, decimal quantity = 10, Guid? lot = null)
    {
        var task = WarehouseTask.CreatePutaway(
            s.TenantId,
            $"T-{Guid.NewGuid():N}"[..32],
            new WarehouseId(s.WarehouseId),
            new OwnerId(s.OwnerId),
            [WarehouseTaskLine.CreatePutaway(s.VariantId, lot is { } id ? new LotId(id) : null, new LocationId(s.Receiving), quantity)],
            TaskSourceType.Receipt,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        await SaveAsync(factory, task);
        return task;
    }

    /// <summary>Una tarea <c>Putaway</c> con una línea por cantidad (todas del muelle, la misma variante y sin lote).</summary>
    public static async Task<WarehouseTask> SeedPutawayLinesAsync(QepApiFactory factory, LedgerSetup s, params decimal[] quantities)
    {
        var task = WarehouseTask.CreatePutaway(
            s.TenantId,
            $"T-{Guid.NewGuid():N}"[..32],
            new WarehouseId(s.WarehouseId),
            new OwnerId(s.OwnerId),
            [.. quantities.Select(quantity => WarehouseTaskLine.CreatePutaway(s.VariantId, null, new LocationId(s.Receiving), quantity))],
            TaskSourceType.Receipt,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        await SaveAsync(factory, task);
        return task;
    }

    /// <summary>El cuerpo de <c>location-full</c>: el bin escaneado que no tiene espacio.</summary>
    public static object LocationFullBody(
        TaskDto task, Guid location, string? note = null, IReadOnlyList<Guid>? photos = null, Guid? token = null) =>
        new
        {
            leaseToken = token ?? task.LeaseToken,
            locationId = location,
            note,
            photoFileIds = photos,
            occurredAt = DateTimeOffset.UtcNow,
            deviceId = "zebra-01",
        };

    public static async Task<HttpResponseMessage> LocationFullRawAsync(
        HttpClient client, Guid taskId, Guid lineId, object body, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/{taskId}/lines/{lineId}/location-full")
        {
            Content = JsonContent.Create(body),
        };
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request, Ct);
    }

    public static async Task<TaskDto> LocationFullAsync(HttpClient client, TaskDto task, Guid location, int line = 0)
    {
        var response = await LocationFullRawAsync(
            client, task.Id, task.Lines[line].Id, LocationFullBody(task, location), Guid.NewGuid().ToString());
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return await ReadAsync<TaskDto>(response);
    }

    public static async Task<TaskDto> NextAsync(HttpClient client, Guid warehouseId)
    {
        var response = await NextRawAsync(client, warehouseId);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return await ReadAsync<TaskDto>(response);
    }

    public static object ConfirmBody(
        TaskDto task, decimal quantity, Guid? to = null, string? overrideReason = null, Guid? lotId = null) =>
        new
        {
            leaseToken = task.LeaseToken,
            fromLocationId = task.Lines[0].FromLocationId,
            toLocationId = to ?? task.Lines[0].ToLocationId,
            lotId,
            quantity,
            overrideReason,
            occurredAt = DateTimeOffset.UtcNow,
            deviceId = "zebra-01",
        };

    public static async Task<HttpResponseMessage> ConfirmRawAsync(HttpClient client, TaskDto task, object body, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/confirm")
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    /// <summary>Las ubicaciones sugeridas guardadas en la línea, tal como están en la base y en orden.</summary>
    public static async Task<Guid[]> StoredSuggestionsAsync(PostgreSqlContainer database, Guid taskId) =>
        await ScalarAsync<Guid[]?>(
            database,
            "SELECT suggested_location_ids FROM wms.task_lines WHERE task_id = @id",
            ("id", taskId)) ?? [];

    public static Task<Guid?> StoredDestinationAsync(PostgreSqlContainer database, Guid taskId) =>
        ScalarAsync<Guid?>(database, "SELECT to_location_id FROM wms.task_lines WHERE task_id = @id", ("id", taskId));

    public static Task<decimal> OnHandAtAsync(
        PostgreSqlContainer database, Guid location, Guid variant, StockStatus status, Guid? lot = null) =>
        OnHandAsync(database, location, variant, status, lot);

    /// <summary>Un cliente de operario nuevo con la membresía sembrada.</summary>
    public static async Task<HttpClient> OperatorAsync(QepApiFactory factory, string subject = OperatorSubject) =>
        (await SeedOperatorAsync(factory, subject)).Client;

    public static async Task<IReadOnlyList<WarehouseTaskLine>> LinesOfAsync(QepApiFactory factory, WarehouseTask task) =>
        (await ReloadAsync(factory, task)).Lines;

    public static async Task<T> InScopeAsync<T>(QepApiFactory factory, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }
}
