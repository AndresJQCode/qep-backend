using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Modules.Pos.Application.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantRealtimeHarness;
using static Modules.Pos.IntegrationTests.RestaurantScene;
using static Modules.Pos.IntegrationTests.RestaurantTenant;

namespace Modules.Pos.IntegrationTests;

// Host propio en todas: usa el hub.
/// <summary>Spec 909 contra el hub real: el permiso sale del rol guardado, no de un header.</summary>
public sealed class RestaurantRealtimeApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task SubscribeAsync(HubConnection hub, string topic) => hub.InvokeAsync("Subscribe", topic, Ct);

    private static async Task<(HubConnection Hub, Received Received)> ListenAsync(
        QepApiFactory factory, Guid tenantId, Guid userId, bool kitchen)
    {
        var (hub, received) = await StartAsync(factory, tenantId, userId);
        await SubscribeAsync(hub, RestaurantRealtimeTopics.Floor);
        await WaitUntilDeliveredAsync(
            factory, tenantId, RestaurantRealtimeTopics.Floor, RestaurantRealtimeEvents.FloorChanged, received);
        if (kitchen)
        {
            await SubscribeAsync(hub, RestaurantRealtimeTopics.Kitchen);
            await WaitUntilDeliveredAsync(
                factory, tenantId, RestaurantRealtimeTopics.Kitchen, RestaurantRealtimeEvents.KitchenChanged, received);
        }

        return (hub, received);
    }

    private static async Task HearBothAsync(Received received, Guid checkId)
    {
        await received.WaitForAsync(RestaurantRealtimeEvents.FloorChanged, checkId);
        await received.WaitForAsync(RestaurantRealtimeEvents.KitchenChanged, checkId);
        received.Clear();
    }

    private static async Task<TableCheckDetailDto> SendRoundAsync(RestaurantScene scene) =>
        await DetailAsync(
            await SendAsync(
                scene.Url, scene.Manager, scene.CheckId, Guid.CreateVersion7(), Item(scene.BurgerId), Item(scene.LemonadeId)),
            HttpStatusCode.Created);

    private static async Task<KitchenBoardDto> KitchenAsync(RestaurantScene scene) =>
        (await scene.Manager.GetFromJsonAsync<KitchenBoardDto>($"{scene.Url}/kitchen", Ct))!;

    [Fact]
    public async Task TheFloorAndTheKitchenHearEachChange()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var (hub, received) = await ListenAsync(factory, scene.TenantId, scene.Restaurant.Tenant.OwnerUserId, kitchen: true);
        await using var _ = hub;

        var sent = await SendRoundAsync(scene);
        await HearBothAsync(received, scene.CheckId);
        Assert.Single((await KitchenAsync(scene)).Rounds);

        var burger = sent.Rounds[0].Items[0].Id;
        var ready = await scene.Manager.PostAsync($"{scene.Url}/items/{burger}/ready", content: null, Ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        await HearBothAsync(received, scene.CheckId);
        Assert.True((await scene.Restaurant.GetAsync()).Tables[0].Check!.HasReadyItems);

        var served = await scene.Manager.PostAsync($"{scene.Url}/items/{burger}/served", content: null, Ct);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        await HearBothAsync(received, scene.CheckId);
        Assert.False((await scene.Restaurant.GetAsync()).Tables[0].Check!.HasReadyItems);

        await DetailAsync(
            await CancelAsync(scene.Url, scene.Manager, sent.Rounds[0].Items[1].Id, "cambió"), HttpStatusCode.OK);
        await HearBothAsync(received, scene.CheckId);
        Assert.Equal("Cancelled", Assert.Single((await KitchenAsync(scene)).Rounds).Items[1].Status);
    }

    [Fact]
    public async Task TheKitchenHearsAMoveWithOnlyCancelledItems()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var other = Guid.CreateVersion7();
        await scene.Restaurant.SaveAsync(1, Layout(Table(TableId, "Mesa 1", 3m), Table(other, "Mesa 2", 6m)));
        var sent = await SendRoundAsync(scene);
        foreach (var item in sent.Rounds[0].Items)
        {
            await DetailAsync(await CancelAsync(scene.Url, scene.Manager, item.Id, "cambió"), HttpStatusCode.OK);
        }

        var (hub, received) = await ListenAsync(factory, scene.TenantId, scene.Restaurant.Tenant.OwnerUserId, kitchen: true);
        await using var _ = hub;

        var moved = await scene.Manager.PostAsJsonAsync($"{scene.Url}/checks/{scene.CheckId}/move", new { tableId = other }, Ct);

        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        await HearBothAsync(received, scene.CheckId);
        Assert.Equal("Mesa 2", Assert.Single((await KitchenAsync(scene)).Rounds).TableName);
    }

    [Fact]
    public async Task ACashierHearsTheFloorButNotTheKitchen()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var waiter = await InviteMemberAsync(factory, database, scene.Restaurant.Tenant, WaiterPermissions, "cashier");
        var (hub, received) = await ListenAsync(factory, scene.TenantId, waiter.UserId, kitchen: false);
        await using var _ = hub;

        var failure = await Assert.ThrowsAsync<HubException>(() => SubscribeAsync(hub, RestaurantRealtimeTopics.Kitchen));
        Assert.Contains("restaurant.realtime.topic_forbidden", failure.Message, StringComparison.Ordinal);

        await SendRoundAsync(scene);
        await received.WaitForAsync(RestaurantRealtimeEvents.FloorChanged, scene.CheckId);
        Assert.DoesNotContain(received.Entries, entry => entry.Event == RestaurantRealtimeEvents.KitchenChanged);
    }

    [Fact]
    public async Task WithRestaurantOffTheTopicsAreForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory);
        await EnablePosAsync(database, tenant.TenantId);
        var (hub, _) = await StartAsync(factory, tenant.TenantId, tenant.OwnerUserId);
        await using var __ = hub;

        foreach (var topic in new[] { RestaurantRealtimeTopics.Floor, RestaurantRealtimeTopics.Kitchen })
        {
            var failure = await Assert.ThrowsAsync<HubException>(() => SubscribeAsync(hub, topic));
            Assert.Contains("restaurant.realtime.topic_forbidden", failure.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task NobodyHearsAnotherTenant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var first = await ArrangeSceneAsync(factory, database);
        var second = await ArrangeSceneAsync(factory, database);
        var (firstHub, firstReceived) = await ListenAsync(
            factory, first.TenantId, first.Restaurant.Tenant.OwnerUserId, kitchen: true);
        await using var _ = firstHub;
        var (secondHub, secondReceived) = await ListenAsync(
            factory, second.TenantId, second.Restaurant.Tenant.OwnerUserId, kitchen: true);
        await using var __ = secondHub;

        await SendRoundAsync(first);
        await SendRoundAsync(second);

        // Los avisos salen en orden: cuando al segundo le llega lo suyo, lo del primero ya se repartió.
        await secondReceived.WaitForAsync(RestaurantRealtimeEvents.FloorChanged, second.CheckId);
        await secondReceived.WaitForAsync(RestaurantRealtimeEvents.KitchenChanged, second.CheckId);
        await firstReceived.WaitForAsync(RestaurantRealtimeEvents.KitchenChanged, first.CheckId);
        Assert.All(secondReceived.Entries, entry => Assert.Equal(second.CheckId, entry.CheckId));
        Assert.All(firstReceived.Entries, entry => Assert.Equal(first.CheckId, entry.CheckId));
    }
}
