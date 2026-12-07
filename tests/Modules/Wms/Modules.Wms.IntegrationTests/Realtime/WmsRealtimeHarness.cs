using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application.Realtime;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Realtime;

/// <summary>
/// El cliente oficial de SignalR contra el TestServer, para el hub global (spec 2026-11-28 §4.3). Calco del <c>AppHubHarness</c> de
/// Soporte: el harness no se comparte entre proyectos de prueba. El tenant va sólo en el query <c>tenantId</c>, como el WebSocket del
/// navegador; long polling porque el TestServer no abre sockets reales.
/// </summary>
internal static class WmsRealtimeHarness
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static HubConnection Connect(QepApiFactory factory, string tenantId, string subjectId)
    {
        var url = new Uri(factory.Server.BaseAddress, $"api/v1/hubs/app?tenantId={tenantId}");
        return new HubConnectionBuilder()
            .WithUrl(url, options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.Headers["X-Subject-Id"] = subjectId;
                options.Headers["X-Qep-Client"] = "web";
            })
            .Build();
    }

    public static Received Listen(HubConnection connection)
    {
        var received = new Received();
        connection.On<JsonElement>(WmsRealtimeEvents.TaskChanged, payload => received.Add(WmsRealtimeEvents.TaskChanged, payload));
        connection.On<JsonElement>(
            WmsRealtimeEvents.WarehouseTasksChanged, payload => received.Add(WmsRealtimeEvents.WarehouseTasksChanged, payload));
        connection.On<JsonElement>(WmsRealtimeEvents.StockMoved, payload => received.Add(WmsRealtimeEvents.StockMoved, payload));
        return received;
    }

    /// <summary>Confirma la primera línea de una tarea reclamada, con el cliente del operario que la tiene.</summary>
    public static async Task ConfirmAsync(HttpClient client, TaskDto task, decimal quantity)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/confirm")
        {
            Content = JsonContent.Create(new
            {
                leaseToken = task.LeaseToken,
                fromLocationId = task.Lines[0].FromLocationId,
                toLocationId = task.Lines[0].ToLocationId,
                quantity,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Una conexión ya iniciada de un miembro que ya existe (su membresía la sembró quien llama).</summary>
    public static async Task<(HubConnection Connection, Received Received)> StartAsync(
        QepApiFactory factory, string tenantId, string subjectId)
    {
        var connection = Connect(factory, tenantId, subjectId);
        var received = Listen(connection);
        await connection.StartAsync(Ct);
        return (connection, received);
    }

    /// <summary>
    /// El oyente puede no estar todavía en <c>LISTEN</c> justo después de arrancar el host: una sonda publicada hasta que llega confirma
    /// todo el camino (publicador, NOTIFY, oyente, grupo) antes de que la prueba afirme algo que dependa de él. Las sondas llevan un
    /// <c>taskId</c> propio y <c>kind = Probe</c>; después se espera a que las que siguen en vuelo lleguen y se vacía la lista.
    /// </summary>
    public static async Task WaitUntilDeliveredToMemberAsync(QepApiFactory factory, Guid tenantId, Guid memberId, Received received)
    {
        var probe = Guid.CreateVersion7();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<IRealtimeMemberPublisher>().PublishToMemberAsync(
                    tenantId, memberId, WmsRealtimeEvents.TaskChanged, new { taskId = probe, kind = "Probe" }, Ct);
            }

            await Task.Delay(200, Ct);
            if (received.HasTask(probe))
            {
                await Task.Delay(400, Ct);
                received.Clear();
                return;
            }
        }

        throw new TimeoutException("The member probe never arrived.");
    }

    /// <summary>Lo mismo para un tópico de bodega: la sonda lleva un <c>warehouseId</c> inventado.</summary>
    public static async Task WaitUntilDeliveredToTopicAsync(QepApiFactory factory, Guid tenantId, Guid warehouseId, Received received)
    {
        var probe = Guid.CreateVersion7();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<IRealtimePublisher>().PublishAsync(
                    tenantId, WmsRealtimeTopics.WarehouseOf(warehouseId), WmsRealtimeEvents.WarehouseTasksChanged, new { warehouseId = probe }, Ct);
            }

            await Task.Delay(200, Ct);
            if (received.HasWarehouse(probe))
            {
                await Task.Delay(400, Ct);
                received.Clear();
                return;
            }
        }

        throw new TimeoutException("The topic probe never arrived.");
    }

    internal sealed class Received
    {
        private readonly ConcurrentQueue<(string Event, JsonElement Payload)> _entries = new();

        public IReadOnlyList<(string Event, JsonElement Payload)> Entries => [.. _entries];

        public void Add(string @event, JsonElement payload) => _entries.Enqueue((@event, payload.Clone()));

        public void Clear() => _entries.Clear();

        public bool HasTask(Guid taskId) => Tasks().Any(entry => entry.TaskId == taskId);

        public bool HasWarehouse(Guid warehouseId) => Warehouses().Any(id => id == warehouseId);

        /// <summary>Los <c>wmsTaskChanged</c> recibidos, en orden de llegada.</summary>
        public IReadOnlyList<(Guid TaskId, string Kind)> Tasks() =>
            [.. Entries
                .Where(entry => entry.Event == WmsRealtimeEvents.TaskChanged)
                .Select(entry => (entry.Payload.GetProperty("taskId").GetGuid(), entry.Payload.GetProperty("kind").GetString()!))];

        /// <summary>Los <c>warehouseId</c> de los <c>wmsWarehouseTasksChanged</c> recibidos, en orden de llegada.</summary>
        public IReadOnlyList<Guid> Warehouses() =>
            [.. Entries
                .Where(entry => entry.Event == WmsRealtimeEvents.WarehouseTasksChanged)
                .Select(entry => entry.Payload.GetProperty("warehouseId").GetGuid())];

        /// <summary>Los <c>wmsStockMoved</c> recibidos, en orden de llegada. Un lado nulo es una ubicación virtual.</summary>
        public IReadOnlyList<(Guid MovementId, string Reason, Guid? FromLocationId, Guid? ToLocationId, string? HandlingUnitCode)> StockMoved() =>
            [.. Entries
                .Where(entry => entry.Event == WmsRealtimeEvents.StockMoved)
                .Select(entry => (
                    entry.Payload.GetProperty("movementId").GetGuid(),
                    entry.Payload.GetProperty("reason").GetString()!,
                    OptionalGuid(entry.Payload, "fromLocationId"),
                    OptionalGuid(entry.Payload, "toLocationId"),
                    entry.Payload.GetProperty("handlingUnitCode").GetString()))];

        public async Task WaitForStockMovedAsync(Guid movementId)
        {
            await WaitAsync(() => StockMoved().Any(entry => entry.MovementId == movementId), $"wmsStockMoved for {movementId}");
        }

        private static Guid? OptionalGuid(JsonElement payload, string name) =>
            payload.GetProperty(name) is { ValueKind: not JsonValueKind.Null } value ? value.GetGuid() : null;

        public async Task WaitForTaskAsync(Guid taskId, string kind)
        {
            await WaitAsync(() => Tasks().Any(entry => entry.TaskId == taskId && entry.Kind == kind), $"wmsTaskChanged {kind} for {taskId}");
        }

        public async Task WaitForWarehouseAsync(Guid warehouseId, int times = 1)
        {
            await WaitAsync(() => Warehouses().Count(id => id == warehouseId) >= times, $"wmsWarehouseTasksChanged for {warehouseId}");
        }

        private static async Task WaitAsync(Func<bool> condition, string what)
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (condition())
                {
                    return;
                }

                await Task.Delay(50, Ct);
            }

            throw new TimeoutException($"{what} never arrived.");
        }
    }
}
