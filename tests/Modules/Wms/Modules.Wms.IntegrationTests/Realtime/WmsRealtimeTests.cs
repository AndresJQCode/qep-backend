using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Application.Realtime;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modules.Wms.Application;
using Modules.Wms.Infrastructure.Workers;
using static Modules.Wms.IntegrationTests.Realtime.WmsRealtimeHarness;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Realtime;

/// <summary>Spec 2026-11-28 §4.1 a §4.3 contra el hub real: <c>wmsTaskChanged</c> al miembro afectado y
/// <c>wmsWarehouseTasksChanged</c> al tópico de la bodega, publicados por <c>WmsUnitOfWork</c> después del commit.</summary>
public sealed class WmsRealtimeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid TenantGuid = Guid.Parse(TenantId);

    private static string OtherTenantSubject => OtherSubjectId;

    /// <summary>Un movimiento publicado de una unidad de A-01-02 a B-01-01, creado por el supervisor.</summary>
    private static async Task<TaskDto> NewTaskAsync(LedgerSetup s, Guid destination, Guid? assignTo = null) =>
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 1)], assignTo: assignTo));

    private static Task<TaskDto> AssignAsync(HttpClient manager, TaskDto task, Guid member) =>
        ActionAsync(manager, task.Id, "assign", new { memberId = member, version = task.Version });

    /// <summary>La consola: quien lee el tablero, suscrita al tópico de la bodega y con el camino ya probado.</summary>
    private static async Task<(HubConnection Hub, Received Received)> SubscribeConsoleAsync(QepApiFactory factory, Guid warehouseId)
    {
        var (hub, received) = await StartAsync(factory, TenantId, SubjectId);
        await hub.InvokeAsync("Subscribe", WmsRealtimeTopics.WarehouseOf(warehouseId), Ct);
        await WaitUntilDeliveredToTopicAsync(factory, TenantGuid, warehouseId, received);
        return (hub, received);
    }

    private static async Task ConfirmAsync(HttpClient client, TaskDto task, decimal quantity)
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

    // La ventana del coalescedor es de 1 s: tras una acción hay que dejarla correr antes de contar.
    private static Task LetTheWindowCloseAsync() => Task.Delay(TimeSpan.FromMilliseconds(1600), Ct);

    private sealed class ThrowingMemberPublisher : IRealtimeMemberPublisher
    {
        public Task PublishToMemberAsync(Guid tenantId, Guid memberId, string kind, object payload, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("pg_notify failed");
    }

    [Fact]
    public async Task AssigningATaskPushesWmsTaskChangedToTheAssigneeOnly()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        var (other, otherClient) = await SeedOperatorAsync(factory, SecondOperatorSubject);
        using var _w = workerClient;
        using var _o = otherClient;
        var task = await NewTaskAsync(s, destination);
        var (workerHub, workerReceived) = await StartAsync(factory, TenantId, OperatorSubject);
        var (otherHub, otherReceived) = await StartAsync(factory, TenantId, SecondOperatorSubject);
        await using var _wh = workerHub;
        await using var _oh = otherHub;
        await WaitUntilDeliveredToMemberAsync(factory, TenantGuid, worker, workerReceived);
        await WaitUntilDeliveredToMemberAsync(factory, TenantGuid, other, otherReceived);

        await AssignAsync(s.Manager, task, worker);

        await workerReceived.WaitForTaskAsync(task.Id, "Assigned");
        await Task.Delay(1000, Ct);
        Assert.Equal([(task.Id, "Assigned")], workerReceived.Tasks());
        Assert.Empty(otherReceived.Tasks());
    }

    [Fact]
    public async Task ReassigningATaskTellsThePreviousAssigneeItWasUnassigned()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (first, firstClient) = await SeedOperatorAsync(factory);
        var (second, secondClient) = await SeedOperatorAsync(factory, SecondOperatorSubject);
        using var _f = firstClient;
        using var _s = secondClient;
        var task = await NewTaskAsync(s, destination, assignTo: first);
        var (firstHub, firstReceived) = await StartAsync(factory, TenantId, OperatorSubject);
        var (secondHub, secondReceived) = await StartAsync(factory, TenantId, SecondOperatorSubject);
        await using var _fh = firstHub;
        await using var _sh = secondHub;
        await WaitUntilDeliveredToMemberAsync(factory, TenantGuid, first, firstReceived);
        await WaitUntilDeliveredToMemberAsync(factory, TenantGuid, second, secondReceived);

        await AssignAsync(s.Manager, task, second);

        await firstReceived.WaitForTaskAsync(task.Id, "Unassigned");
        await secondReceived.WaitForTaskAsync(task.Id, "Assigned");
    }

    [Fact]
    public async Task CreatingAPublishedTaskAssignedToAMemberTellsHimAndTheWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        var (workerHub, workerReceived) = await StartAsync(factory, TenantId, OperatorSubject);
        await using var _wh = workerHub;
        await WaitUntilDeliveredToMemberAsync(factory, TenantGuid, worker, workerReceived);
        var (console, consoleReceived) = await SubscribeConsoleAsync(factory, s.WarehouseId);
        await using var _c = console;

        var task = await NewTaskAsync(s, destination, assignTo: worker);

        await workerReceived.WaitForTaskAsync(task.Id, "Assigned");
        await consoleReceived.WaitForWarehouseAsync(s.WarehouseId);
    }

    [Fact]
    public async Task OperatorOfAnotherTenantNeverReceivesWmsTaskChanged()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await SeedTenantAsync(factory, OtherTenantId);
        var strangerMember = await SeedCallerMembershipAsync(factory, OtherTenantId, OtherTenantSubject);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        var task = await NewTaskAsync(s, destination);
        var (workerHub, workerReceived) = await StartAsync(factory, TenantId, OperatorSubject);
        var (strangerHub, strangerReceived) = await StartAsync(factory, OtherTenantId, OtherTenantSubject);
        await using var _wh = workerHub;
        await using var _sh = strangerHub;
        await WaitUntilDeliveredToMemberAsync(factory, TenantGuid, worker, workerReceived);
        await WaitUntilDeliveredToMemberAsync(factory, Guid.Parse(OtherTenantId), strangerMember, strangerReceived);

        await AssignAsync(s.Manager, task, worker);

        await workerReceived.WaitForTaskAsync(task.Id, "Assigned");
        await Task.Delay(1000, Ct);
        Assert.Empty(strangerReceived.Tasks());
        Assert.Empty(strangerReceived.Warehouses());
    }

    [Fact]
    public async Task SubscribeToAWarehouseOfTheTenantIsAllowed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var (hub, _) = await StartAsync(factory, TenantId, SubjectId);
        await using var _h = hub;

        await hub.InvokeAsync("Subscribe", WmsRealtimeTopics.WarehouseOf(s.WarehouseId), Ct);
    }

    [Fact]
    public async Task SubscribeWithoutWmsModuleIsForbidden()
    {
        var modules = Modules.Tenancy.Domain.TenantModuleKeys.All.Where(key => key != Modules.Tenancy.Domain.TenantModuleKeys.Wms).ToList();
        var (database, factory) = await OpenAsync(modules);
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        var (hub, _) = await StartAsync(factory, TenantId, SubjectId);
        await using var _h = hub;

        var failure = await Assert.ThrowsAsync<HubException>(
            () => hub.InvokeAsync("Subscribe", WmsRealtimeTopics.WarehouseOf(Guid.CreateVersion7()), Ct));

        Assert.Contains("wms.realtime.topic_forbidden", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SubscribeWithoutDocumentReadIsForbidden()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        // Un asesor no tiene ningún permiso de WMS: la membresía existe y el módulo está prendido, falta el permiso.
        var (_, advisorClient) = await SeedOperatorAsync(factory, SecondOperatorSubject, ["advisor"]);
        using var _a = advisorClient;
        var (hub, _) = await StartAsync(factory, TenantId, SecondOperatorSubject);
        await using var _h = hub;

        var failure = await Assert.ThrowsAsync<HubException>(
            () => hub.InvokeAsync("Subscribe", WmsRealtimeTopics.WarehouseOf(s.WarehouseId), Ct));

        Assert.Contains("wms.realtime.topic_forbidden", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SubscribeToAWarehouseOfAnotherTenantIsForbidden()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherTenantSubject);
        var (hub, _) = await StartAsync(factory, OtherTenantId, OtherTenantSubject);
        await using var _h = hub;

        // Es lo mismo que no existir: el mismo código, nunca un 404 que confirme que el id es de otro tenant.
        var foreign = await Assert.ThrowsAsync<HubException>(
            () => hub.InvokeAsync("Subscribe", WmsRealtimeTopics.WarehouseOf(s.WarehouseId), Ct));
        var missing = await Assert.ThrowsAsync<HubException>(
            () => hub.InvokeAsync("Subscribe", WmsRealtimeTopics.WarehouseOf(Guid.CreateVersion7()), Ct));

        Assert.Equal(missing.Message, foreign.Message);
        Assert.Contains("wms.realtime.topic_forbidden", foreign.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMalformedWmsTopicIsForbidden()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        var (hub, _) = await StartAsync(factory, TenantId, SubjectId);
        await using var _h = hub;

        var failure = await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync("Subscribe", "wms:warehouse:not-a-guid", Ct));

        Assert.Contains("wms.realtime.topic_forbidden", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WarehouseBurstIsCoalescedIntoOneEvent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (console, received) = await SubscribeConsoleAsync(factory, s.WarehouseId);
        await using var _c = console;
        // Calienta el camino (JIT, conexiones) y deja que su ventana cierre: lo que sigue mide una ráfaga, no un arranque en frío.
        await SaveAsync(factory, NewMove(s, s.BinA, destination));
        await received.WaitForWarehouseAsync(s.WarehouseId);
        await LetTheWindowCloseAsync();
        received.Clear();

        // Cinco commits seguidos dentro de la misma ventana: el primero sale de inmediato y los otros cuatro se funden en uno.
        for (var index = 0; index < 5; index++)
        {
            await SaveAsync(factory, NewMove(s, s.BinA, destination));
        }

        await LetTheWindowCloseAsync();
        var events = received.Warehouses().Count(id => id == s.WarehouseId);
        Assert.InRange(events, 2, 3);
    }

    [Fact]
    public async Task ManyTasksInOneCommitSendOneWarehouseEvent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (console, received) = await SubscribeConsoleAsync(factory, s.WarehouseId);
        await using var _c = console;

        await SaveAsync(factory, NewMove(s, s.BinA, destination), NewMove(s, s.BinA, destination), NewMove(s, s.BinA, destination));

        await received.WaitForWarehouseAsync(s.WarehouseId);
        await LetTheWindowCloseAsync();
        Assert.Single(received.Warehouses(), id => id == s.WarehouseId);
    }

    [Fact]
    public async Task SweeperExpiringManyLeasesPublishesOneEventPerWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var claimedAt = DateTimeOffset.UtcNow;
        var tasks = Enumerable.Range(0, 4).Select(_ =>
        {
            var task = NewMove(s, s.BinA, destination, createdAt: claimedAt);
            task.Claim(Guid.CreateVersion7(), "device-1", claimedAt);
            return task;
        }).ToArray();
        await SaveAsync(factory, tasks);
        var (console, received) = await SubscribeConsoleAsync(factory, s.WarehouseId);
        await using var _c = console;
        await LetTheWindowCloseAsync();
        received.Clear();
        var sweeper = factory.Services.GetServices<IHostedService>().OfType<TaskLeaseSweeper>().Single();

        var expired = await sweeper.RunOnceAsync(claimedAt.AddMinutes(16), Ct);

        Assert.Equal(4, expired);
        await received.WaitForWarehouseAsync(s.WarehouseId);
        await LetTheWindowCloseAsync();
        Assert.Single(received.Warehouses(), id => id == s.WarehouseId);
    }

    [Fact]
    public async Task ClaimingATaskNoticesTheWarehouseButNotTheMember()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        var task = await NewTaskAsync(s, destination);
        var (workerHub, workerReceived) = await StartAsync(factory, TenantId, OperatorSubject);
        await using var _wh = workerHub;
        await WaitUntilDeliveredToMemberAsync(factory, TenantGuid, worker, workerReceived);
        var (console, consoleReceived) = await SubscribeConsoleAsync(factory, s.WarehouseId);
        await using var _c = console;
        await LetTheWindowCloseAsync();
        consoleReceived.Clear();

        var response = await NextRawAsync(workerClient, s.WarehouseId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await consoleReceived.WaitForWarehouseAsync(s.WarehouseId);
        Assert.Empty(workerReceived.Tasks());
    }

    [Fact]
    public async Task ConfirmingAPartOfALineIsProgressAndFinishingTheTaskIsNotice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        var (_, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 4)]));
        var claimed = await ReadAsync<TaskDto>(await NextRawAsync(workerClient, s.WarehouseId));
        var (console, received) = await SubscribeConsoleAsync(factory, s.WarehouseId);
        await using var _c = console;
        await LetTheWindowCloseAsync();
        received.Clear();

        await ConfirmAsync(workerClient, claimed, 1);
        await LetTheWindowCloseAsync();
        var afterProgress = received.Warehouses().Count(id => id == s.WarehouseId);
        await ConfirmAsync(workerClient, claimed, 3);

        await received.WaitForWarehouseAsync(s.WarehouseId);
        Assert.Equal(0, afterProgress);
    }

    [Fact]
    public async Task ReportingAnIncidentThatOpensACountNoticesTheWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var (_, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        var (console, received) = await SubscribeConsoleAsync(factory, s.WarehouseId);
        await using var _c = console;
        await LetTheWindowCloseAsync();
        received.Clear();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{WmsUrl()}/incidents")
        {
            Content = JsonContent.Create(new
            {
                warehouseId = s.WarehouseId,
                type = "LocationMismatch",
                locationId = s.BinA,
                variantId = s.VariantId,
                rawCode = "7701234",
                note = "No está",
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await workerClient.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await received.WaitForWarehouseAsync(s.WarehouseId);
    }

    [Fact]
    public async Task FailingPublisherNeverFailsTheAction()
    {
        var (database, factory) = await OpenAsync(configureServices: services =>
        {
            services.RemoveAll<IRealtimeMemberPublisher>();
            services.AddSingleton<IRealtimeMemberPublisher, ThrowingMemberPublisher>();
        });
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        var task = await NewTaskAsync(s, destination);

        var assigned = await AssignAsync(s.Manager, task, worker);

        Assert.Equal(("Assigned", worker), (assigned.Status, assigned.AssignedMemberId));
        Assert.Equal("Assigned", (await GetAsync(s.Manager, task.Id)).Status);
    }
}
