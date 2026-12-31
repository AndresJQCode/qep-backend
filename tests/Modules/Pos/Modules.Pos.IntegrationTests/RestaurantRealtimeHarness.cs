using System.Collections.Concurrent;
using System.Text.Json;
using BuildingBlocks.Application.Realtime;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pos.Application.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;

namespace Modules.Pos.IntegrationTests;

/// <summary>
/// El cliente oficial de SignalR contra el TestServer, para el hub global (spec 909). Calco del de Bodegas: el harness no se
/// comparte entre proyectos de prueba. Long polling porque el TestServer no abre sockets reales.
/// </summary>
internal static class RestaurantRealtimeHarness
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Una conexión ya iniciada de un usuario del tenant.</summary>
    public static async Task<(HubConnection Connection, Received Received)> StartAsync(
        QepApiFactory factory, Guid tenantId, Guid userId)
    {
        var url = new Uri(factory.Server.BaseAddress, $"api/v1/hubs/app?tenantId={tenantId}");
        var connection = new HubConnectionBuilder()
            .WithUrl(url, options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.Headers["X-Subject-Id"] = userId.ToString();
                options.Headers["X-Qep-Client"] = "web";
            })
            .Build();
        var received = new Received();
        connection.On<JsonElement>(
            RestaurantRealtimeEvents.FloorChanged, payload => received.Add(RestaurantRealtimeEvents.FloorChanged, payload));
        connection.On<JsonElement>(
            RestaurantRealtimeEvents.KitchenChanged, payload => received.Add(RestaurantRealtimeEvents.KitchenChanged, payload));
        await connection.StartAsync(Ct);
        return (connection, received);
    }

    /// <summary>
    /// El oyente puede no estar todavía en <c>LISTEN</c>: una sonda publicada hasta que llega confirma todo el camino antes de
    /// que la prueba afirme algo que dependa de él. Después se deja llegar lo que sigue en vuelo y se vacía la lista.
    /// </summary>
    public static async Task WaitUntilDeliveredAsync(
        QepApiFactory factory, Guid tenantId, string topic, string kind, Received received)
    {
        var probe = Guid.CreateVersion7();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<IRealtimePublisher>()
                    .PublishAsync(tenantId, topic, kind, new { checkId = probe }, Ct);
            }

            await Task.Delay(200, Ct);
            if (received.Has(kind, probe))
            {
                await Task.Delay(400, Ct);
                received.Clear();
                return;
            }
        }

        throw new TimeoutException($"The probe of {topic} never arrived.");
    }

    internal sealed class Received
    {
        private readonly ConcurrentQueue<(string Event, Guid? CheckId)> _entries = new();

        public IReadOnlyList<(string Event, Guid? CheckId)> Entries => [.. _entries];

        public void Add(string @event, JsonElement payload)
        {
            var checkId = payload.GetProperty("checkId");
            _entries.Enqueue((@event, checkId.ValueKind == JsonValueKind.Null ? null : checkId.GetGuid()));
        }

        public void Clear() => _entries.Clear();

        public bool Has(string @event, Guid checkId) => Entries.Contains((@event, checkId));

        public async Task WaitForAsync(string @event, Guid checkId)
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (Has(@event, checkId))
                {
                    return;
                }

                await Task.Delay(50, Ct);
            }

            throw new TimeoutException($"{@event} for check {checkId} never arrived.");
        }
    }
}
