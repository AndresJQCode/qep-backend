using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantChargeScene;
using static Modules.Pos.IntegrationTests.RestaurantTenant;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 911, «Contrato HTTP»: cobrar y pedir la cuenta, y lo que la propina deja en la caja.</summary>
public sealed class RestaurantChargeApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly PosPaymentTotalResponse[] CashTip =
        [new("Cash", 4_300m), new("Card", 0m), new("Transfer", 0m)];

    [Fact]
    public async Task ChargingFreesTheTable()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var saleId = Guid.CreateVersion7();

        var response = await scene.ChargeAsync(saleId);

        var sale = await SaleAsync(response, HttpStatusCode.Created);
        Assert.Equal($"/api/v1/tenants/{scene.TenantId}/pos/sales/{saleId}", response.Headers.Location!.ToString());
        Assert.Equal((saleId, 43_000m, 4_300m, 2_700m), (sale.Id, sale.Total, sale.TipAmount, sale.ChangeAmount));
        Assert.Equal(47_300m, Assert.Single(sale.Payments).Amount);
        var repeat = await SaleAsync(await scene.ChargeAsync(saleId), HttpStatusCode.OK);
        Assert.Equal(sale.SaleNumber, repeat.SaleNumber);

        var table = Assert.Single((await scene.Scene.Restaurant.GetAsync()).Tables);
        Assert.Equal(("Free", (TableCheckSummaryDto?)null), (table.Status, table.Check));
        var session = (await scene.RegisterAsync()).Session!;
        Assert.Equal((147_300m, 43_000m, 1), (session.ExpectedCash, session.SalesTotal, session.SalesCount));
        Assert.Equal(CashTip, session.TipTotals);
        Assert.Equal("Charged", (await scene.CheckAsync()).Status);
        var reopened = await scene.Scene.Manager.PostAsJsonAsync(
            $"{scene.Url}/checks", new { id = Guid.CreateVersion7(), tableId = RestaurantScene.TableId, guestCount = 2 }, Ct);
        Assert.Equal(HttpStatusCode.Created, reopened.StatusCode);
    }

    [Fact]
    public async Task WithoutARegisterTheCheckStaysOpen()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database, openRegister: false);

        var response = await scene.ChargeAsync(Guid.CreateVersion7());

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "pos.session.not_open");
        Assert.Equal("Open", (await scene.CheckAsync()).Status);
    }

    // El inventario consume pos.sale.created.v1: una sola fila por la venta, sin la propina.
    [Fact]
    public async Task TheInventoryEventIsPublishedOnce()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var saleId = Guid.CreateVersion7();

        await SaleAsync(await scene.ChargeAsync(saleId), HttpStatusCode.Created);
        await SaleAsync(await scene.ChargeAsync(saleId), HttpStatusCode.OK);

        Assert.Equal(
            1,
            await CountAsync(
                database,
                "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'pos.sale.created.v1' AND payload->>'saleId' = @id",
                ("id", saleId.ToString())));
        Assert.Equal(
            0,
            await CountAsync(
                database,
                "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'pos.sale.created.v1' AND lower(payload::text) LIKE '%tip%'"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VoidingDoesNotReopenTheTable(bool closed)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var sale = await SaleAsync(await scene.ChargeAsync(Guid.CreateVersion7()), HttpStatusCode.Created);
        if (closed)
        {
            var version = (await scene.RegisterAsync()).Session!.Version;
            using var close = new HttpRequestMessage(HttpMethod.Post, $"{scene.PosUrl}/sessions/{scene.SessionId}/close")
            {
                Content = JsonContent.Create(new { countedCash = 147_300m, note = "cuadra" }),
            };
            close.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
            Assert.Equal(HttpStatusCode.OK, (await scene.Cashier.SendAsync(close, Ct)).StatusCode);
        }

        var voided = await scene.Cashier.PostAsJsonAsync(
            $"{scene.PosUrl}/sales/{sale.Id}/void", new { reason = "Se cobró la mesa equivocada" }, Ct);

        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        var summary = await scene.Cashier.GetFromJsonAsync<PosSessionSummaryResponse>(
            $"{scene.PosUrl}/sessions/{scene.SessionId}", Ct);
        if (closed)
        {
            Assert.Equal((147_300m, 43_000m), (summary!.ExpectedCash, summary.VoidedAfterCloseTotal));
            Assert.Equal(CashTip, summary.VoidedAfterCloseTipTotals);
            Assert.Equal(CashTip, summary.TipTotals);
        }
        else
        {
            Assert.Equal((100_000m, 0m), (summary!.ExpectedCash, summary.SalesTotal));
            Assert.All(summary.TipTotals, total => Assert.Equal(0m, total.Amount));
        }

        Assert.Equal("Charged", (await scene.CheckAsync()).Status);
        Assert.Equal("Free", Assert.Single((await scene.Scene.Restaurant.GetAsync()).Tables).Status);
    }

    [Fact]
    public async Task ADeactivatedProductIsStillCharged()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        await ExecuteSqlAsync(
            database, "UPDATE catalog.products SET is_active = false WHERE tenant_id = @tenantId",
            ("tenantId", scene.TenantId));

        var sale = await SaleAsync(await scene.ChargeAsync(Guid.CreateVersion7()), HttpStatusCode.Created);

        Assert.Equal((43_000m, 2), (sale.Total, sale.Lines.Count));
    }

    [Fact]
    public async Task ACounterSaleCarriesNoTip()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);

        var response = await scene.Cashier.PostAsJsonAsync(
            $"{scene.PosUrl}/sales",
            new
            {
                id = Guid.CreateVersion7(),
                cashSessionId = scene.SessionId,
                lines = new[]
                {
                    new
                    {
                        variantId = scene.Scene.LemonadeId, quantity = 1m, discountPercentage = 0m, expectedUnitPrice = 6_000m,
                        expectedTaxPercentage = 0,
                    },
                },
                payments = new[] { new { method = "Card", amount = 6_000m } },
            },
            Ct);

        var sale = await SaleAsync(response, HttpStatusCode.Created);
        Assert.Equal((0m, 6_000m), (sale.TipAmount, Assert.Single(sale.Payments).Amount));
        Assert.All((await scene.RegisterAsync()).Session!.TipTotals, total => Assert.Equal(0m, total.Amount));
    }

    [Fact]
    public async Task AWaiterRequestsTheBillButCannotCharge()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        var waiter = CreateClient(factory, scene.Scene.Restaurant.Tenant.OwnerUserId, scene.TenantId, WaiterPermissions);

        var requested = await waiter.PostAsync($"{scene.Url}/checks/{scene.CheckId}/request-bill", content: null, Ct);

        Assert.Equal(HttpStatusCode.OK, requested.StatusCode);
        Assert.True((await requested.Content.ReadFromJsonAsync<TableCheckDto>(Ct))!.BillRequested);
        var detail = await scene.CheckAsync();
        Assert.Equal((true, 10m, 4_300m), (detail.BillRequested, detail.SuggestedTipPercentage, detail.SuggestedTipAmount));
        Assert.True(Assert.Single((await scene.Scene.Restaurant.GetAsync()).Tables).Check!.BillRequested);
        var charge = await scene.ChargeAsync(waiter, scene.Body(Guid.CreateVersion7()));
        Assert.Equal(HttpStatusCode.Forbidden, charge.StatusCode);
    }

    [Fact]
    public async Task AnotherTenantIsForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var mine = await ArrangeChargeAsync(factory, database);
        var theirs = await ArrangeChargeAsync(factory, database);

        var foreignRoute = await theirs.ChargeAsync(mine.Cashier, theirs.Body(Guid.CreateVersion7()));
        var foreignBill = await mine.Cashier.PostAsync(
            $"{theirs.Url}/checks/{theirs.CheckId}/request-bill", content: null, Ct);
        var foreignCheck = await mine.ChargeAsync(mine.Cashier, mine.Body(Guid.CreateVersion7()), theirs.CheckId);
        var foreignCheckBill = await mine.Cashier.PostAsync(
            $"{mine.Url}/checks/{theirs.CheckId}/request-bill", content: null, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, foreignRoute.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreignBill.StatusCode);
        await ProblemAsync(foreignCheck, HttpStatusCode.NotFound, "restaurant.check.not_found");
        await ProblemAsync(foreignCheckBill, HttpStatusCode.NotFound, "restaurant.check.not_found");
        Assert.Equal("Open", (await theirs.CheckAsync()).Status);
    }

    [Fact]
    public async Task WithRestaurantOffTheRoutesAreForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);
        await DisableModuleAsync(database, scene.TenantId, "restaurant");

        var charge = await scene.ChargeAsync(Guid.CreateVersion7());
        var bill = await scene.Cashier.PostAsync($"{scene.Url}/checks/{scene.CheckId}/request-bill", content: null, Ct);

        await ProblemAsync(charge, HttpStatusCode.Forbidden, "tenancy.module_not_enabled");
        Assert.Equal(HttpStatusCode.Forbidden, bill.StatusCode);
    }

    // Los errores de la propina marcan el campo, y la ausente no es 0.
    [Fact]
    public async Task AnInvalidOrMissingTipMarksTheField()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeChargeAsync(factory, database);

        var invalid = await ProblemAsync(
            await scene.ChargeAsync(scene.Cashier, scene.Body(Guid.CreateVersion7(), tip: -1m)),
            HttpStatusCode.UnprocessableEntity, "restaurant.tip.invalid");
        var missing = await ProblemAsync(
            await scene.ChargeAsync(
                scene.Cashier,
                new
                {
                    id = Guid.CreateVersion7(), cashSessionId = scene.SessionId, expectedTotal = 43_000m,
                    payments = new[] { new { method = "Card", amount = 43_000m } },
                }),
            HttpStatusCode.UnprocessableEntity, "validation.failed");

        Assert.True(invalid.GetProperty("errors").TryGetProperty("tipAmount", out _));
        Assert.True(missing.GetProperty("errors").TryGetProperty("tipAmount", out _));
        Assert.Equal("Open", (await scene.CheckAsync()).Status);
    }
}
