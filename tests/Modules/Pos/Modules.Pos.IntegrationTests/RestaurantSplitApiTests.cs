using System.Net;
using System.Net.Http.Json;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantChargeScene;
using static Modules.Pos.IntegrationTests.RestaurantScene;
using static Modules.Pos.IntegrationTests.RestaurantTenant;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 913, «Contrato HTTP»: dividir la cuenta por platos o en partes iguales, y lo que deja.</summary>
public sealed class RestaurantSplitApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<TableCheckSummaryDto?> OpenCheckOfTableAsync(RestaurantChargeScene scene) =>
        Assert.Single((await scene.Scene.Restaurant.GetAsync()).Tables).Check;

    private static Task<HttpResponseMessage> SplitAsync(HttpClient client, string url, Guid checkId, string parts) =>
        client.GetAsync($"{url}/checks/{checkId}/split?parts={parts}", Ct);

    // E8.
    [Fact]
    public async Task PayingByItemsFreesTheTableWithTheLastOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);

        var first = await SaleAsync(
            await scene.ChargeAsync(
                scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 18_500m, [await scene.ItemAsync(0, 1m)])),
            HttpStatusCode.Created);

        Assert.Equal((18_500m, 1m), (first.Total, Assert.Single(first.Lines).Quantity));
        var occupied = await OpenCheckOfTableAsync(scene);
        Assert.NotNull(occupied);
        Assert.Equal((18_500m, 24_500m), (occupied.PaidTotal, occupied.RemainingTotal));
        var detail = await scene.CheckAsync();
        Assert.Equal(("Open", 18_500m, 24_500m), (detail.Status, detail.PaidTotal, detail.RemainingTotal));
        await ProblemAsync(
            await ReleaseAsync(scene.Scene), HttpStatusCode.UnprocessableEntity, "restaurant.check.has_items");

        var second = await SaleAsync(
            await scene.ChargeAsync(scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 24_500m)),
            HttpStatusCode.Created);

        Assert.NotEqual(first.SaleNumber, second.SaleNumber);
        Assert.Null(await OpenCheckOfTableAsync(scene));
        Assert.Equal("Charged", (await scene.CheckAsync()).Status);
        var session = (await scene.RegisterAsync()).Session!;
        Assert.Equal((2, 43_000m), (session.SalesCount, session.SalesTotal));
        const string events =
            "FROM platform.outbox_messages, jsonb_array_elements(payload->'lines') AS line "
            + "WHERE event_name = 'pos.sale.created.v1' AND payload->>'tenantId' = @tenantId";
        var tenantId = ("tenantId", (object)scene.TenantId.ToString());
        Assert.Equal(2, await CountAsync(database, $"SELECT count(DISTINCT payload->>'saleId') {events}", tenantId));
        Assert.Equal(3, await CountAsync(database, $"SELECT sum((line->>'quantity')::numeric)::bigint {events}", tenantId));
    }

    // Una cortesía que queda al final no puede dejar la mesa atascada para un cajero sin pos.sale.discount.
    [Fact]
    public async Task ACashierWithoutDiscountClosesAPaidCheckWithAFreeItemLeft()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var tenant = scene.Scene.Restaurant.Tenant;
        await CreateProductAsync(tenant.Seeder, tenant.TenantId, "COR-1", "Cortesia", 0m, null);
        var courtesy = await VariantOfAsync(scene.Scene.Restaurant, "Cortesia");
        var sent = await DetailAsync(
            await SendAsync(scene.Url, scene.Scene.Manager, scene.CheckId, Guid.CreateVersion7(), Item(courtesy)),
            HttpStatusCode.Created);
        var served = await scene.Scene.Manager.PostAsync(
            $"{scene.Url}/items/{sent.Rounds[1].Items[0].Id}/served", content: null, Ct);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        var cashier = CreateClient(
            factory, tenant.OwnerUserId, scene.TenantId,
            [.. AdminPosPermissions.Where(permission => permission != PosPermissions.SaleDiscount)]);
        await SaleAsync(
            await scene.ChargeAsync(
                cashier,
                scene.CardBody(
                    Guid.CreateVersion7(), 43_000m, [await scene.ItemAsync(0, 2m), await scene.ItemAsync(1, 1m)])),
            HttpStatusCode.Created);

        var rest = await SaleAsync(
            await scene.ChargeAsync(
                cashier,
                scene.Body(Guid.CreateVersion7(), tip: 0m, payments: [new { method = "Cash", tendered = 0m }], total: 0m)),
            HttpStatusCode.Created);

        Assert.Equal((0m, 1m), (rest.Total, Assert.Single(rest.Lines).Quantity));
        Assert.Null(await OpenCheckOfTableAsync(scene));
    }

    [Fact]
    public async Task OneOfTwoCanBePaidAndNotAgain()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var one = await scene.ItemAsync(0, 1m);
        await SaleAsync(
            await scene.ChargeAsync(scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 18_500m, [one])),
            HttpStatusCode.Created);

        var both = await scene.ChargeAsync(
            scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 37_000m, [await scene.ItemAsync(0, 2m)]));
        var empty = await scene.ChargeAsync(scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 24_500m, []));

        var problem = await ProblemAsync(
            both, HttpStatusCode.UnprocessableEntity, "restaurant.split.item_already_paid");
        Assert.True(problem.GetProperty("errors").TryGetProperty("items[0].quantity", out _));
        var invalid = await ProblemAsync(empty, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(invalid.GetProperty("errors").TryGetProperty("items", out _));
        Assert.Equal(1, (await scene.RegisterAsync()).Session!.SalesCount);
    }

    // E9: partes iguales es una sola venta con varios pagos.
    [Fact]
    public async Task AnEvenSplitIsOneSaleWithItsPayments()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);

        var split = await (await SplitAsync(scene.Cashier, scene.Url, scene.CheckId, "3"))
            .Content.ReadFromJsonAsync<TableCheckSplitDto>(Ct);

        Assert.NotNull(split);
        Assert.Equal((43_000m, "COP"), (split.Total, split.Currency));
        Assert.Equal([14_334m, 14_333m, 14_333m], split.Parts.Select(part => part.Amount));
        var sale = await SaleAsync(
            await scene.ChargeAsync(
                scene.Cashier,
                scene.Body(
                    Guid.CreateVersion7(), tip: 0m,
                    payments:
                    [
                        new { method = "Card", amount = split.Parts[0].Amount },
                        new { method = "Card", amount = split.Parts[1].Amount },
                        new { method = "Cash", tendered = split.Parts[2].Amount },
                    ])),
            HttpStatusCode.Created);
        Assert.Equal((43_000m, 3, 0m), (sale.Total, sale.Payments.Count, sale.ChangeAmount));
        Assert.Null(await OpenCheckOfTableAsync(scene));
        Assert.Equal(1, (await scene.RegisterAsync()).Session!.SalesCount);

        await ProblemAsync(
            await SplitAsync(scene.Cashier, scene.Url, scene.CheckId, "3"),
            HttpStatusCode.UnprocessableEntity, "restaurant.check.closed");
    }

    [Fact]
    public async Task VoidingAPartialSaleOwesItsItemsAgain()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var sale = await SaleAsync(
            await scene.ChargeAsync(
                scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 18_500m, [await scene.ItemAsync(0, 1m)])),
            HttpStatusCode.Created);

        var voided = await scene.Cashier.PostAsJsonAsync(
            $"{scene.PosUrl}/sales/{sale.Id}/void", new { reason = "Se cobró la persona equivocada" }, Ct);

        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        var owed = await OpenCheckOfTableAsync(scene);
        Assert.NotNull(owed);
        Assert.Equal((0m, 43_000m), (owed.PaidTotal, owed.RemainingTotal));
        var all = await SaleAsync(
            await scene.ChargeAsync(scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 43_000m)),
            HttpStatusCode.Created);
        Assert.Equal(43_000m, all.Total);
        Assert.Null(await OpenCheckOfTableAsync(scene));
    }

    [Fact]
    public async Task CancellingTheLastUnpaidItemFreesTheTable()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        await SaleAsync(
            await scene.ChargeAsync(
                scene.Cashier, scene.CardBody(Guid.CreateVersion7(), 37_000m, [await scene.ItemAsync(0, 2m)])),
            HttpStatusCode.Created);
        var items = (await scene.CheckAsync()).Rounds[0].Items;

        var rejected = await CancelAsync(scene.Url, scene.Scene.Manager, items[0].Id, "tarde");
        var cancelled = await DetailAsync(
            await CancelAsync(scene.Url, scene.Scene.Manager, items[1].Id, "se cayó"), HttpStatusCode.OK);

        await ProblemAsync(rejected, HttpStatusCode.UnprocessableEntity, "restaurant.split.item_already_paid");
        Assert.Equal(("Charged", 37_000m, 0m), (cancelled.Status, cancelled.PaidTotal, cancelled.RemainingTotal));
        Assert.Null(await OpenCheckOfTableAsync(scene));
        // El cobro parcial y el cierre al cancelar.
        Assert.Equal(2, await AuditCountAsync(database, scene.TenantId, "restaurant.check.charged"));
    }

    [Fact]
    public async Task SplitIsForbiddenOutsideTheRegister()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var mine = await ArrangeChargeAsync(factory, database);
        var theirs = await ArrangeChargeAsync(factory, database);
        var waiter = CreateClient(factory, mine.Scene.Restaurant.Tenant.OwnerUserId, mine.TenantId, WaiterPermissions);

        var asWaiter = await SplitAsync(waiter, mine.Url, mine.CheckId, "2");
        var otherTenant = await SplitAsync(mine.Cashier, theirs.Url, theirs.CheckId, "2");
        var foreignCheck = await SplitAsync(mine.Cashier, mine.Url, theirs.CheckId, "2");
        var invalid = await SplitAsync(mine.Cashier, mine.Url, mine.CheckId, "1");
        var notAnInteger = await SplitAsync(mine.Cashier, mine.Url, mine.CheckId, "2.5");
        await DisableModuleAsync(database, mine.TenantId, "restaurant");
        var moduleOff = await SplitAsync(mine.Cashier, mine.Url, mine.CheckId, "2");

        Assert.Equal(HttpStatusCode.Forbidden, asWaiter.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        await ProblemAsync(foreignCheck, HttpStatusCode.NotFound, "restaurant.check.not_found");
        var problem = await ProblemAsync(invalid, HttpStatusCode.UnprocessableEntity, "restaurant.split.parts_invalid");
        Assert.True(problem.GetProperty("errors").TryGetProperty("parts", out _));
        Assert.Equal(HttpStatusCode.BadRequest, notAnInteger.StatusCode);
        await ProblemAsync(moduleOff, HttpStatusCode.Forbidden, "tenancy.module_not_enabled");
    }
}
