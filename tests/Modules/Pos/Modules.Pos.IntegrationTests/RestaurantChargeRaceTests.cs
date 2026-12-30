using System.Net;
using System.Net.Http.Json;
using Modules.Pos.Application;
using Modules.Pos.Infrastructure.Persistence;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantChargeScene;
using static Modules.Pos.IntegrationTests.RestaurantScene;
using static Modules.Pos.IntegrationTests.RestaurantTenant;

namespace Modules.Pos.IntegrationTests;

/// <summary>
/// Spec 911, «Concurrencia»: las carreras de cobrar. Ninguna depende del tiempo: la prueba retiene un candado, espera a ver en
/// Postgres a las peticiones haciendo fila y sólo entonces lo suelta.
/// </summary>
public sealed class RestaurantChargeRaceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<long> SalesWithIdAsync(PostgreSqlContainer database, Guid saleId) =>
        CountAsync(database, "SELECT count(*) FROM pos.sales WHERE id = @id", ("id", saleId));

    private static Task<long> CreatedEventsAsync(PostgreSqlContainer database, Guid saleId) =>
        CountAsync(
            database,
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'pos.sale.created.v1' AND payload->>'saleId' = @id",
            ("id", saleId.ToString()));

    private static Task<HttpResponseMessage> SellLemonadeAsync(
        HttpClient cashier, RestaurantChargeScene scene, Guid saleId, Guid sessionId) =>
        cashier.PostAsJsonAsync(
            $"{scene.PosUrl}/sales",
            new
            {
                id = saleId,
                cashSessionId = sessionId,
                lines = new[]
                {
                    new
                    {
                        variantId = scene.Scene.LemonadeId, quantity = 1m, discountPercentage = 0m,
                        expectedUnitPrice = 6_000m, expectedTaxPercentage = 0,
                    },
                },
                payments = new[] { new { method = "Card", amount = 6_000m } },
            },
            Ct);

    /// <summary>Otro cajero del tenant con su caja abierta.</summary>
    private static async Task<(HttpClient Client, Guid SessionId)> SecondCashierAsync(
        QepApiFactory factory, PostgreSqlContainer database, RestaurantChargeScene scene)
    {
        var invited = await InviteCashierAsync(factory, database, scene.Scene.Restaurant.Tenant, [.. AdminPosPermissions]);
        return (invited.Client, await OpenRegisterAsync(invited.Client, scene.TenantId));
    }

    [Fact]
    public async Task TheSameChargeTwiceAtOnceChargesOnce()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var saleId = Guid.CreateVersion7();

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldAsync(
            holder, "SELECT pg_advisory_xact_lock(@key)", ("key", PosSaleIdLock.KeyFor(scene.TenantId, saleId)));
        var first = scene.ChargeAsync(saleId);
        var retry = scene.ChargeAsync(saleId);
        await WaitUntilAsync(
            async () => await WaitingOnAsync(database, "pg_advisory_xact_lock") == 2,
            "both charges to be waiting on the sale id lock", first, retry);
        await held.RollbackAsync(Ct);

        var responses = await Task.WhenAll(first, retry);

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.Created],
            responses.Select(response => response.StatusCode).OrderBy(status => (int)status));
        Assert.Equal(1, await SalesWithIdAsync(database, saleId));
        Assert.Equal(1, await CreatedEventsAsync(database, saleId));
    }

    [Fact]
    public async Task TwoCashiersChargingAtOnceChargeOnce()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var (second, secondSession) = await SecondCashierAsync(factory, database, scene);
        var firstId = Guid.CreateVersion7();
        var secondId = Guid.CreateVersion7();

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene.Scene);
        var firstCharge = scene.ChargeAsync(firstId);
        await WaitForLockQueueAsync(database, 1, firstCharge);
        var secondCharge = scene.ChargeAsync(
            second,
            new
            {
                id = secondId, cashSessionId = secondSession, expectedTotal = RestaurantChargeScene.Total, tipAmount = 0m,
                payments = new[] { new { method = "Card", amount = RestaurantChargeScene.Total } },
            });
        await WaitForLockQueueAsync(database, 2, firstCharge, secondCharge);
        await held.RollbackAsync(Ct);

        await SaleAsync(await firstCharge, HttpStatusCode.Created);
        await ProblemAsync(await secondCharge, HttpStatusCode.UnprocessableEntity, "restaurant.check.closed");
        Assert.Equal(0, await SalesWithIdAsync(database, secondId));
    }

    [Theory]
    [InlineData("send", true)]
    [InlineData("send", false)]
    [InlineData("cancel", true)]
    [InlineData("cancel", false)]
    public async Task ChargingAndChangingTheCheckAreServedInOrder(string change, bool chargeFirst)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var itemId = (await scene.CheckAsync()).Rounds[0].Items[1].Id;
        var saleId = Guid.CreateVersion7();
        Task<HttpResponseMessage> Charge() => scene.ChargeAsync(saleId);
        Task<HttpResponseMessage> Change() => change == "send"
            ? SendAsync(scene.Url, scene.Scene.Manager, scene.CheckId, Guid.CreateVersion7(), Item(scene.Scene.LemonadeId))
            : CancelAsync(scene.Url, scene.Scene.Manager, itemId, "se cayó");

        // Con la fila retenida las dos peticiones hacen fila, y Postgres las atiende en orden de llegada.
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene.Scene);
        var first = chargeFirst ? Charge() : Change();
        await WaitForLockQueueAsync(database, 1, first);
        var second = chargeFirst ? Change() : Charge();
        await WaitForLockQueueAsync(database, 2, first, second);
        await held.RollbackAsync(Ct);

        var charged = await (chargeFirst ? first : second);
        var changed = await (chargeFirst ? second : first);
        if (chargeFirst)
        {
            await SaleAsync(charged, HttpStatusCode.Created);
            await ProblemAsync(changed, HttpStatusCode.UnprocessableEntity, "restaurant.check.closed");
        }
        else
        {
            Assert.Equal(change == "send" ? HttpStatusCode.Created : HttpStatusCode.OK, changed.StatusCode);
            await ProblemAsync(
                charged, HttpStatusCode.UnprocessableEntity,
                change == "send" ? "restaurant.check.pending_items" : "restaurant.check.total_changed");
        }

        Assert.Equal(chargeFirst ? "Charged" : "Open", (await scene.CheckAsync()).Status);
        Assert.Equal(chargeFirst ? 1 : 0, await SalesWithIdAsync(database, saleId));
    }

    // La caja se lee antes de esperar la cuenta y no se bloquea: si cambió en ese rato, lo dice su Version.
    [Theory]
    [InlineData("sell")]
    [InlineData("close")]
    public async Task ARegisterThatMovesMeanwhileRejectsTheCharge(string change)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var saleId = Guid.CreateVersion7();

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene.Scene);
        var charge = scene.ChargeAsync(saleId);
        await WaitForLockQueueAsync(database, 1, charge);
        if (change == "sell")
        {
            await SaleAsync(
                await SellLemonadeAsync(scene.Cashier, scene, Guid.CreateVersion7(), scene.SessionId), HttpStatusCode.Created);
        }
        else
        {
            var version = (await scene.RegisterAsync()).Session!.Version;
            using var close = new HttpRequestMessage(HttpMethod.Post, $"{scene.PosUrl}/sessions/{scene.SessionId}/close")
            {
                Content = JsonContent.Create(new { countedCash = 100_000m, note = "cuadra" }),
            };
            close.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
            Assert.Equal(HttpStatusCode.OK, (await scene.Cashier.SendAsync(close, Ct)).StatusCode);
        }

        await held.RollbackAsync(Ct);

        await ProblemAsync(await charge, HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        Assert.Equal("Open", (await scene.CheckAsync()).Status);
        Assert.Equal(0, await SalesWithIdAsync(database, saleId));
        Assert.Equal(0, await CreatedEventsAsync(database, saleId));
        if (change == "sell")
        {
            // La venta de mostrador tomó el 1: reintentar con el mismo id cobra con el 2, sin hueco.
            var retried = await SaleAsync(await scene.ChargeAsync(saleId), HttpStatusCode.Created);
            Assert.Equal("POS-000002", retried.SaleNumber);
        }
        else
        {
            var session = await OpenRegisterAsync(scene.Cashier, scene.TenantId);
            var sale = await SaleAsync(
                await SellLemonadeAsync(scene.Cashier, scene, Guid.CreateVersion7(), session), HttpStatusCode.Created);
            Assert.Equal("POS-000001", sale.SaleNumber);
        }
    }

    // Cobrar toma id, cuenta, consecutivo y caja: dos cajas distintas sólo se encuentran en el consecutivo.
    [Fact]
    public async Task ChargingAndSellingDoNotBlockEachOther()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var (second, secondSession) = await SecondCashierAsync(factory, database, scene);
        // La fila del consecutivo tiene que existir para poder retenerla.
        await SaleAsync(
            await SellLemonadeAsync(second, scene, Guid.CreateVersion7(), secondSession), HttpStatusCode.Created);

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldAsync(
            holder, "SELECT 1 FROM pos.sale_number_counters WHERE tenant_id = @tenantId FOR UPDATE",
            ("tenantId", scene.TenantId));
        var charge = scene.ChargeAsync(Guid.CreateVersion7());
        var sale = SellLemonadeAsync(second, scene, Guid.CreateVersion7(), secondSession);
        await WaitUntilAsync(
            async () => await WaitingOnAsync(database, "sale_number_counters") == 2,
            "both sales to be waiting on the sale number", charge, sale);
        await held.RollbackAsync(Ct);

        await SaleAsync(await charge, HttpStatusCode.Created);
        await SaleAsync(await sale, HttpStatusCode.Created);
    }
}
