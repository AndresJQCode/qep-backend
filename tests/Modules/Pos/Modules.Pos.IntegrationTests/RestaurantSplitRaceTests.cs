using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantChargeScene;
using static Modules.Pos.IntegrationTests.RestaurantScene;
using static Modules.Pos.IntegrationTests.RestaurantTenant;

namespace Modules.Pos.IntegrationTests;

/// <summary>
/// Spec 913, «Concurrencia»: las carreras de dividir la cuenta. Ninguna depende del tiempo: la prueba retiene la cuenta, espera a
/// ver en Postgres a las peticiones haciendo fila y sólo entonces la suelta.
/// </summary>
public sealed class RestaurantSplitRaceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<long> SalesOfAsync(PostgreSqlContainer database, Guid tenantId) =>
        CountAsync(database, "SELECT count(*) FROM pos.sales WHERE tenant_id = @tenantId", ("tenantId", tenantId));

    private static Task<long> CreatedEventsAsync(PostgreSqlContainer database, Guid tenantId) =>
        CountAsync(
            database,
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'pos.sale.created.v1' AND payload->>'tenantId' = @id",
            ("id", tenantId.ToString()));

    private static Task<HttpResponseMessage> VoidAsync(RestaurantChargeScene scene, Guid saleId) =>
        scene.Cashier.PostAsJsonAsync($"{scene.PosUrl}/sales/{saleId}/void", new { reason = "Se cobró mal" }, Ct);

    [Fact]
    public async Task TwoRegistersChargingTheSameItemChargeItOnce()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var (second, secondSession) = await scene.SecondCashierAsync(factory, database);
        var burgers = await scene.ItemAsync(0, 2m);

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene.Scene);
        var first = scene.ChargeAsync(scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 37_000m, [burgers]));
        await WaitForLockQueueAsync(database, 1, first);
        var other = scene.ChargeAsync(
            second, scene.CardBody(Guid.CreateVersion7(), 37_000m, [burgers], secondSession));
        await WaitForLockQueueAsync(database, 2, first, other);
        await held.RollbackAsync(Ct);

        await SaleAsync(await first, HttpStatusCode.Created);
        await ProblemAsync(await other, HttpStatusCode.UnprocessableEntity, "restaurant.split.item_already_paid");
        Assert.Equal(1, await SalesOfAsync(database, scene.TenantId));
        Assert.Equal(1, await CreatedEventsAsync(database, scene.TenantId));
        Assert.Equal(6_000m, (await scene.CheckAsync()).RemainingTotal);
    }

    [Fact]
    public async Task TwoRegistersChargingDifferentItemsBothCharge()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var (second, secondSession) = await scene.SecondCashierAsync(factory, database);
        var burgers = await scene.ItemAsync(0, 2m);
        var lemonade = await scene.ItemAsync(1, 1m);

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene.Scene);
        var first = scene.ChargeAsync(scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 37_000m, [burgers]));
        await WaitForLockQueueAsync(database, 1, first);
        var other = scene.ChargeAsync(second, scene.CardBody(Guid.CreateVersion7(), 6_000m, [lemonade], secondSession));
        await WaitForLockQueueAsync(database, 2, first, other);
        await held.RollbackAsync(Ct);

        await SaleAsync(await first, HttpStatusCode.Created);
        await SaleAsync(await other, HttpStatusCode.Created);
        var check = await scene.CheckAsync();
        Assert.Equal(("Charged", 43_000m), (check.Status, check.PaidTotal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellingAndChargingTheSameItemAreServedInOrder(bool chargeFirst)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var lemonadeId = (await scene.CheckAsync()).Rounds[0].Items[1].Id;
        var lemonade = await scene.ItemAsync(1, 1m);
        Task<HttpResponseMessage> Charge() =>
            scene.ChargeAsync(scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 6_000m, [lemonade]));
        Task<HttpResponseMessage> Cancel() => CancelAsync(scene.Url, scene.Scene.Manager, lemonadeId, "se cayó");

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene.Scene);
        var first = chargeFirst ? Charge() : Cancel();
        await WaitForLockQueueAsync(database, 1, first);
        var second = chargeFirst ? Cancel() : Charge();
        await WaitForLockQueueAsync(database, 2, first, second);
        await held.RollbackAsync(Ct);

        var charged = await (chargeFirst ? first : second);
        var cancelled = await (chargeFirst ? second : first);
        if (chargeFirst)
        {
            await SaleAsync(charged, HttpStatusCode.Created);
            await ProblemAsync(cancelled, HttpStatusCode.UnprocessableEntity, "restaurant.split.item_already_paid");
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
            await ProblemAsync(charged, HttpStatusCode.UnprocessableEntity, "restaurant.item.already_cancelled");
        }

        Assert.Equal(chargeFirst ? 1 : 0, await SalesOfAsync(database, scene.TenantId));
    }

    // El cobro va por la caja del segundo cajero: con la misma, la versión de la caja diría 412 antes que la cuenta.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VoidingAndChargingTheRestAreServedInOrder(bool voidFirst)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var (second, secondSession) = await scene.SecondCashierAsync(factory, database);
        var burger = await scene.ItemAsync(0, 1m);
        var lemonade = await scene.ItemAsync(1, 1m);
        var sale = await SaleAsync(
            await scene.ChargeAsync(scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 18_500m, [burger])),
            HttpStatusCode.Created);
        Task<HttpResponseMessage> Charge() => scene.ChargeAsync(
            second, scene.CardBody(Guid.CreateVersion7(), 24_500m, [burger, lemonade], secondSession));

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene.Scene);
        var first = voidFirst ? VoidAsync(scene, sale.Id) : Charge();
        await WaitForLockQueueAsync(database, 1, first);
        var next = voidFirst ? Charge() : VoidAsync(scene, sale.Id);
        await WaitForLockQueueAsync(database, 2, first, next);
        await held.RollbackAsync(Ct);

        var voided = await (voidFirst ? first : next);
        var charged = await (voidFirst ? next : first);
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        await SaleAsync(charged, HttpStatusCode.Created);
        var check = await scene.CheckAsync();
        Assert.Equal(
            voidFirst ? ("Open", 24_500m, 18_500m) : ("Charged", 43_000m, 0m),
            (check.Status, check.PaidTotal, check.RemainingTotal));
    }

    [Fact]
    public async Task VoidingTwiceAtOnceReturnsTheItemsOnce()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var sale = await SaleAsync(
            await scene.ChargeAsync(
                scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 18_500m, [await scene.ItemAsync(0, 1m)])),
            HttpStatusCode.Created);

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene.Scene);
        var first = VoidAsync(scene, sale.Id);
        await WaitForLockQueueAsync(database, 1, first);
        var again = VoidAsync(scene, sale.Id);
        await WaitForLockQueueAsync(database, 2, first, again);
        await held.RollbackAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, (await first).StatusCode);
        await ProblemAsync(await again, HttpStatusCode.UnprocessableEntity, "pos.sale.already_voided");
        var check = await scene.CheckAsync();
        Assert.Equal((0m, 43_000m), (check.PaidTotal, check.RemainingTotal));
        Assert.Equal(2m, check.Rounds[0].Items[0].RemainingQuantity);
        var session = (await scene.RegisterAsync()).Session!;
        Assert.Equal((0m, 100_000m), (session.SalesTotal, session.ExpectedCash));
    }
}
