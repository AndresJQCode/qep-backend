using System.Net;
using System.Text.Json;
using BuildingBlocks.Application.Realtime;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Wms.Application;
using Modules.Wms.Infrastructure.Workers;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Realtime.WmsRealtimeHarness;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Realtime;

/// <summary>Spec 2026-11-30 §7.4 (R1) contra el hub real: <c>wmsAvailabilityChanged</c> a todos los dispositivos del operario y
/// <c>wmsOperatorsChanged</c> al tópico <c>wms:operators:{id}</c>, que pide <c>wms.task.manage</c>. Los publica <c>WmsUnitOfWork</c> tras
/// el commit.</summary>
public sealed class AvailabilityRealtimeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid TenantGuid = Guid.Parse(TenantId);

    /// <summary>Los <c>version</c> de los <c>wmsAvailabilityChanged</c> y los <c>warehouseId</c> de los <c>wmsOperatorsChanged</c> que llegan.</summary>
    private sealed class Heard
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(string Event, JsonElement Payload)> _entries = new();

        public void Attach(HubConnection connection)
        {
            connection.On<JsonElement>(WmsRealtimeEvents.AvailabilityChanged, payload => _entries.Enqueue((WmsRealtimeEvents.AvailabilityChanged, payload.Clone())));
            connection.On<JsonElement>(WmsRealtimeEvents.OperatorsChanged, payload => _entries.Enqueue((WmsRealtimeEvents.OperatorsChanged, payload.Clone())));
        }

        public IReadOnlyList<long> Versions() =>
            [.. _entries.Where(entry => entry.Event == WmsRealtimeEvents.AvailabilityChanged).Select(entry => entry.Payload.GetProperty("version").GetInt64())];

        public IReadOnlyList<Guid> Boards() =>
            [.. _entries.Where(entry => entry.Event == WmsRealtimeEvents.OperatorsChanged).Select(entry => entry.Payload.GetProperty("warehouseId").GetGuid())];

        public void Clear() => _entries.Clear();

        public async Task WaitAsync(Func<Heard, bool> condition, string what)
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (condition(this))
                {
                    return;
                }

                await Task.Delay(50, Ct);
            }

            throw new TimeoutException($"{what} never arrived.");
        }
    }

    private static async Task<(HubConnection Hub, Heard Heard)> ConnectAsync(QepApiFactory factory, string subjectId)
    {
        var hub = Connect(factory, TenantId, subjectId);
        var heard = new Heard();
        heard.Attach(hub);
        await hub.StartAsync(Ct);
        return (hub, heard);
    }

    /// <summary>La consola del supervisor suscrita al tablero de operarios, con el camino ya probado por una sonda (el oyente puede no
    /// estar en <c>LISTEN</c> justo después de arrancar el host).</summary>
    private static async Task<(HubConnection Hub, Heard Heard)> SubscribeBoardAsync(QepApiFactory factory, Guid warehouseId)
    {
        var (hub, heard) = await ConnectAsync(factory, SubjectId);
        await hub.InvokeAsync("Subscribe", WmsRealtimeTopics.OperatorsOf(warehouseId), Ct);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<IRealtimePublisher>().PublishAsync(
                    TenantGuid, WmsRealtimeTopics.OperatorsOf(warehouseId), WmsRealtimeEvents.OperatorsChanged, new { warehouseId }, Ct);
            }

            await Task.Delay(200, Ct);
            if (heard.Boards().Count > 0)
            {
                await Task.Delay(400, Ct);
                heard.Clear();
                return (hub, heard);
            }
        }

        throw new TimeoutException("The operators board probe never arrived.");
    }

    [Fact]
    public async Task AvailabilityChangeReachesEveryDeviceOfTheMember()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (member, client) = await SeedOperatorAsync(factory);
        var (phone, phoneHeard) = await ConnectAsync(factory, OperatorSubject);
        var (tablet, tabletHeard) = await ConnectAsync(factory, OperatorSubject);
        await using var _p = phone;
        await using var _t = tablet;
        var probe = Listen(phone);
        await WaitUntilDeliveredToMemberAsync(factory, TenantGuid, member, probe);

        await PutAsync(client, "Available", warehouse.Id);
        await PutAsync(client, "Paused", warehouse.Id, "Meeting");

        await phoneHeard.WaitAsync(heard => heard.Versions().Count >= 2, "two wmsAvailabilityChanged on the phone");
        await tabletHeard.WaitAsync(heard => heard.Versions().Count >= 2, "two wmsAvailabilityChanged on the tablet");
        Assert.Equal([1L, 2L], phoneHeard.Versions());
        Assert.Equal([1L, 2L], tabletHeard.Versions());
    }

    [Fact]
    public async Task RepeatingTheSameStateNoticesNobody()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (member, client) = await SeedOperatorAsync(factory);
        var (phone, heard) = await ConnectAsync(factory, OperatorSubject);
        await using var _p = phone;
        await WaitUntilDeliveredToMemberAsync(factory, TenantGuid, member, Listen(phone));
        await PutAsync(client, "Available", warehouse.Id);
        await heard.WaitAsync(value => value.Versions().Count == 1, "the first wmsAvailabilityChanged");

        await PutAsync(client, "Available", warehouse.Id);

        await Task.Delay(1000, Ct);
        Assert.Equal([1L], heard.Versions());
    }

    // Spec 2026-12-01 §5.3 paso 5 y §7.6 (S2): el cierre automático del turno guarda por la unidad de trabajo, así que el operario recibe
    // wmsAvailabilityChanged con la versión nueva y el tablero de su bodega wmsOperatorsChanged, sin evento nuevo. Turno MaxDuration (bodega sin
    // horario): el barrido corre con la hora de su cierre.
    [Fact]
    public async Task CloseReachesTheMemberAndTheBoard()
    {
        var (database, factory) = await OpenAsync(
            configureServices: services => services.AddSingleton(new WmsShiftOptions { AutoCloseEnabled = true }));
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (member, client) = await SeedOperatorAsync(factory);
        var (phone, heard) = await ConnectAsync(factory, OperatorSubject);
        await using var _p = phone;
        await WaitUntilDeliveredToMemberAsync(factory, TenantGuid, member, Listen(phone));
        await PutAsync(client, "Available", warehouse.Id);
        await heard.WaitAsync(value => value.Versions().Count == 1, "the wmsAvailabilityChanged of the start");
        var (console, board) = await SubscribeBoardAsync(factory, warehouse.Id);
        await using var _c = console;

        var sweeper = factory.Services.GetServices<IHostedService>().OfType<OperatorSignalSweeper>().Single();
        await sweeper.RunOnceAsync(DateTimeOffset.UtcNow.AddHours(10).AddMinutes(1), Ct);

        await heard.WaitAsync(value => value.Versions().Count == 2, "the wmsAvailabilityChanged of the close");
        Assert.Equal([1L, 2L], heard.Versions());
        await board.WaitAsync(value => value.Boards().Contains(warehouse.Id), "wmsOperatorsChanged after the close");
    }

    // Spec 2026-12-01 §4.6 y §7.6 (S3): extender el turno sube la versión de la disponibilidad (TouchShift), así que los dispositivos del
    // operario reciben wmsAvailabilityChanged y el tablero wmsOperatorsChanged sin evento nuevo: la instantánea de WmsTaskNoticeBuffer ya mira
    // la versión. Turno MaxDuration (bodega sin horario) desde la hora fija: avisa a las 9 h 45.
    [Fact]
    public async Task ExtensionReachesTheMemberAndTheBoard()
    {
        var clock = new Shifts.ShiftExtensionApiTests.MovableClock(Shifts.OperatorShiftApiTests.Now);
        var (database, factory) = await OpenAsync(configureServices: services => services.AddSingleton<BuildingBlocks.Application.IClock>(clock));
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (member, client) = await SeedOperatorAsync(factory);
        var (phone, heard) = await ConnectAsync(factory, OperatorSubject);
        await using var _p = phone;
        await WaitUntilDeliveredToMemberAsync(factory, TenantGuid, member, Listen(phone));
        var started = await ReadAsync<MyAvailabilityDto>(await PutRawAsync(client, "Available", warehouse.Id));
        await heard.WaitAsync(value => value.Versions().Count == 1, "the wmsAvailabilityChanged of the start");
        var (console, board) = await SubscribeBoardAsync(factory, warehouse.Id);
        await using var _c = console;
        clock.UtcNow = started.Shift!.WarnAt!.Value.AddMinutes(1);

        var response = await Shifts.ShiftExtensionApiTests.ExtendAsync(client, started.Shift.EndsAt);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await heard.WaitAsync(value => value.Versions().Count == 2, "the wmsAvailabilityChanged of the extension");
        Assert.Equal([1L, 2L], heard.Versions());
        await board.WaitAsync(value => value.Boards().Contains(warehouse.Id), "wmsOperatorsChanged after the extension");
    }

    [Fact]
    public async Task AvailabilityChangePublishesToTheOperatorsTopic()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (_, client) = await SeedOperatorAsync(factory);
        var (console, board) = await SubscribeBoardAsync(factory, warehouse.Id);
        await using var _c = console;

        await PutAsync(client, "Available", warehouse.Id);

        await board.WaitAsync(heard => heard.Boards().Contains(warehouse.Id), "wmsOperatorsChanged");
    }

    [Fact]
    public async Task ClaimingATaskPublishesToTheOperatorsTopic()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 1)]));
        var (_, client) = await SeedOperatorAsync(factory);
        var (console, board) = await SubscribeBoardAsync(factory, s.WarehouseId);
        await using var _c = console;

        var next = await NextRawAsync(client, s.WarehouseId);

        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        await board.WaitAsync(heard => heard.Boards().Contains(s.WarehouseId), "wmsOperatorsChanged after the claim");
    }

    // Revisión M-2: turno en una bodega y tarea de otra. El tablero que lo muestra es el de su turno, y también se entera.
    [Fact]
    public async Task ClaimingATaskOfAnotherWarehousePublishesToTheShiftBoard()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 1)]));
        var shift = await CreateWarehouseAsync(s.Manager, "MED");
        var (_, client) = await SeedOperatorAsync(factory);
        await PutAsync(client, "Available", shift.Id);
        var (console, board) = await SubscribeBoardAsync(factory, shift.Id);
        await using var _c = console;

        var next = await NextRawAsync(client, s.WarehouseId);

        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        await board.WaitAsync(heard => heard.Boards().Contains(shift.Id), "wmsOperatorsChanged on the shift board after the claim");
    }

    [Fact]
    public async Task OperatorsTopicNeedsTaskManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        // Un asesor no tiene ningún permiso de WMS: la membresía existe y el módulo está prendido, falta wms.task.manage.
        var (_, advisorClient) = await SeedOperatorAsync(factory, SecondOperatorSubject, ["advisor"]);
        using var _a = advisorClient;
        var (hub, _) = await ConnectAsync(factory, SecondOperatorSubject);
        await using var _h = hub;

        var failure = await Assert.ThrowsAsync<HubException>(
            () => hub.InvokeAsync("Subscribe", WmsRealtimeTopics.OperatorsOf(warehouse.Id), Ct));

        Assert.Contains("wms.realtime.topic_forbidden", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OperatorsTopicOfAnotherTenantIsForbidden()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherSubjectId);
        var foreign = await CreateWarehouseAsync(CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions), "MED", OtherTenantId);
        await SeedCallerMembershipAsync(factory);
        var (hub, _) = await ConnectAsync(factory, SubjectId);
        await using var _h = hub;

        var failure = await Assert.ThrowsAsync<HubException>(
            () => hub.InvokeAsync("Subscribe", WmsRealtimeTopics.OperatorsOf(foreign.Id), Ct));

        Assert.Contains("wms.realtime.topic_forbidden", failure.Message, StringComparison.Ordinal);
    }
}
