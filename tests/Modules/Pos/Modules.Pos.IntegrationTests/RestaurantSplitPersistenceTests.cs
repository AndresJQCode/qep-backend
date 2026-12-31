using Microsoft.Extensions.DependencyInjection;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantSeed;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 913, «Persistencia»: lo pagado de cada plato vuelve como se guardó y las filas viejas no deben nada.</summary>
public sealed class RestaurantSplitPersistenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<T> InScopeAsync<T>(QepApiFactory factory, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = factory.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    [Fact]
    public async Task APartialChargeComesBackAsSaved()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory);
        var company = await CreateCompanyAsync(tenant.Seeder, tenant.TenantId);
        var cashier = new MemberId(Guid.CreateVersion7());
        var session = CashSession.Open(
            CashSessionId.New(), tenant.TenantId, cashier, "Laura Gómez",
            new PosCompanySnapshot(company.Id, company.Name, company.TaxId, "NIT", null, null), "COP", 100_000m, Now);
        var floor = NewFloor(tenant.TenantId, Layout());
        var check = NewCheck(floor, cashier);
        check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), [Item("Hamburguesa", 2m, 18_500m)], "COP", TableCheck.FixedPrices,
            cashier, "Laura Gómez", Now);
        var item = check.ActiveItems()[0];
        check.MarkItemServed(item.Id, cashier, Now);
        var charges = check.SelectForCharge([new CheckItemSelection(item.Id, 1m)], "COP", 18_500m);
        var sale = PosSale.Create(
            PosSaleId.New(), new string('c', 64), session,
            [new PosSaleLineInput(
                item.VariantId, item.ProductId, item.ProductCode, item.ProductName, 1m, item.UnitPrice, 0m, 8,
                FixedLineTotal: 18_500m, CheckItemId: item.Id)],
            [new PosPaymentInput(PosPaymentMethod.Card, 18_500m, null, null)], Now, rounding: TableCheck.FixedPrices,
            tableCheckId: check.Id);
        sale.AssignNumber(1);
        session.RegisterSale(sale, Now);
        check.Charge(charges, cashier, Now);
        await InScopeAsync(factory, services =>
        {
            services.GetRequiredService<IFloorRepository>().Add(floor);
            services.GetRequiredService<ITableCheckRepository>().Add(check);
            services.GetRequiredService<ICashSessionRepository>().Add(session);
            services.GetRequiredService<IPosSaleRepository>().Add(sale);
            return services.GetRequiredService<IPosUnitOfWork>().SaveChangesAsync(Ct);
        });

        var saved = await InScopeAsync(
            factory, services => services.GetRequiredService<ITableCheckRepository>()
                .FindWithRoundsAsync(tenant.TenantId, check.Id, forUpdate: false, Ct));
        var savedSale = await InScopeAsync(
            factory, services => services.GetRequiredService<IPosSaleRepository>().FindAsync(tenant.TenantId, sale.Id, Ct));

        Assert.NotNull(saved);
        var savedItem = saved.ActiveItems()[0];
        Assert.Equal((1m, 18_500m), (savedItem.PaidQuantity, savedItem.PaidAmount));
        Assert.Equal((18_500m, 18_500m), (saved.PaidTotal, saved.RemainingTotal));
        Assert.NotNull(savedSale);
        Assert.Equal(item.Id, Assert.Single(savedSale.Lines).CheckItemId);
    }

    // Una cuenta cobrada antes de dividir la cuenta no tiene paid_*, y la venta que la cobró la pagó entera.
    [Fact]
    public async Task AnOldChargedCheckOwesNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var checkId = Guid.CreateVersion7();
        var roundId = Guid.CreateVersion7();
        var itemId = Guid.CreateVersion7();
        _ = factory.Services;
        await ExecuteSqlAsync(
            database,
            """
            SET session_replication_role = replica;
            INSERT INTO pos.table_checks (
                tenant_id, id, table_id, opened_table_id, table_name, guest_count, waiter_id, waiter_name, status,
                items_count, items_total, currency, opened_at, closed_at, closed_by)
            VALUES (
                @tenantId, @checkId, @checkId, @checkId, 'Mesa 1', 2, @checkId, 'Laura', 'Charged', 1, 37000, 'COP', now(), now(),
                @checkId);
            INSERT INTO pos.kitchen_rounds (tenant_id, id, check_id, position, waiter_id, waiter_name, sent_at)
            VALUES (@tenantId, @roundId, @checkId, 1, @checkId, 'Laura', now());
            INSERT INTO pos.check_items (
                tenant_id, id, round_id, position, variant_id, product_id, product_code, product_name, quantity, unit_price,
                tax_percentage, status)
            VALUES (@tenantId, @itemId, @roundId, 1, @checkId, @checkId, 'PLT-1', 'Hamburguesa', 2, 18500, 8, 'Served');
            RESET session_replication_role;
            """,
            ("tenantId", tenantId),
            ("checkId", checkId),
            ("roundId", roundId),
            ("itemId", itemId));

        var check = await InScopeAsync(
            factory, services => services.GetRequiredService<ITableCheckRepository>()
                .FindWithRoundsAsync(tenantId, new TableCheckId(checkId), forUpdate: false, Ct));

        Assert.NotNull(check);
        var item = Assert.Single(check.ActiveItems());
        Assert.Equal((37_000m, 0m), (check.Total, check.RemainingTotal));
        Assert.Equal((0m, 0m), (check.RemainingQuantityOf(item), check.RemainingAmountOf(item)));
    }
}
