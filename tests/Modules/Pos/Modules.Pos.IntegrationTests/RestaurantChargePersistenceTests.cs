using BuildingBlocks.Domain.Pricing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantSeed;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 911, «Persistencia»: la propina, la cuenta cobrada y el porcentaje vuelven como se guardaron.</summary>
public sealed class RestaurantChargePersistenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<T> InScopeAsync<T>(QepApiFactory factory, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = factory.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private static Task<int> SaveAsync(QepApiFactory factory, Action<IServiceProvider> add) =>
        InScopeAsync(factory, services =>
        {
            add(services);
            return services.GetRequiredService<IPosUnitOfWork>().SaveChangesAsync(Ct);
        });

    [Fact]
    public async Task AChargeComesBackAsSaved()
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
            new KitchenRoundId(Guid.CreateVersion7()), [Item("Limonada", 1m, 6_000m)], "COP",
            PriceRounding.LegacyFor("COP"), cashier, "Laura Gómez", Now);
        check.MarkItemServed(check.ActiveItems()[0].Id, cashier, Now);
        check.RequestBill(Now.AddMinutes(1));
        var item = Guid.CreateVersion7();
        var sale = PosSale.Create(
            PosSaleId.New(), new string('c', 64), session,
            [new PosSaleLineInput(item, item, "LIM-1", "Limonada", 1m, 6_000m, 0m, 8)],
            [new PosPaymentInput(PosPaymentMethod.Card, 5_000m, null, null),
                new PosPaymentInput(PosPaymentMethod.Cash, null, 2_000m, null)],
            Now, rounding: TableCheck.FixedPrices, tipAmount: 600m, tableCheckId: check.Id);
        sale.AssignNumber(1);
        session.RegisterSale(sale, Now);
        check.Charge(check.SelectForCharge(null, check.Currency!, check.Total), cashier, Now.AddMinutes(2));
        await SaveAsync(factory, services =>
        {
            services.GetRequiredService<IFloorRepository>().Add(floor);
            services.GetRequiredService<ITableCheckRepository>().Add(check);
            services.GetRequiredService<ICashSessionRepository>().Add(session);
            services.GetRequiredService<IPosSaleRepository>().Add(sale);
        });

        var saved = await InScopeAsync(
            factory, services => services.GetRequiredService<IPosSaleRepository>().FindAsync(tenant.TenantId, sale.Id, Ct));
        var register = await InScopeAsync(
            factory, services => services.GetRequiredService<ICashSessionRepository>()
                .FindAsync(tenant.TenantId, session.Id, Ct));
        var charged = await InScopeAsync(
            factory, services => services.GetRequiredService<ITableCheckRepository>()
                .FindAsync(tenant.TenantId, check.Id, forUpdate: false, Ct));

        Assert.NotNull(saved);
        Assert.Equal((600m, (TableCheckId?)check.Id, 6_000m), (saved.TipAmount, saved.TableCheckId, saved.Total));
        Assert.Equal(
            [(5_000m, 0m), (1_000m, 600m)],
            saved.Payments.OrderBy(payment => payment.Position).Select(payment => (payment.Amount, payment.TipAmount)));
        Assert.NotNull(register);
        Assert.Equal(
            (600m, 0m, 0m, 101_600m),
            (register.CashTipTotal, register.CardTipTotal, register.TransferTipTotal, register.LiveExpectedCash));
        Assert.NotNull(charged);
        Assert.Equal(
            (TableCheckStatus.Charged, (DateTimeOffset?)Now.AddMinutes(1), (DateTimeOffset?)Now.AddMinutes(2)),
            (charged.Status, charged.BillRequestedAt, charged.ClosedAt));
    }

    // Sin el sentinel EF omite el 0 del INSERT y la base guarda 10: quien quita la sugerencia en su primer guardado la vería volver.
    [Fact]
    public async Task ASuggestedTipOfZeroIsSavedOnTheFirstInsert()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var settings = RestaurantSettings.CreateDefault(tenantId);
        settings.ChangeSuggestedTip(0m, Now);
        await SaveAsync(factory, services => services.GetRequiredService<IRestaurantSettingsRepository>().Add(settings));

        var saved = await InScopeAsync(
            factory,
            services => services.GetRequiredService<IRestaurantSettingsRepository>().FindAsync(tenantId, forUpdate: false, Ct));

        Assert.NotNull(saved);
        Assert.Equal(0m, saved.SuggestedTipPercentage);
    }

    // Un pod viejo inserta ventas, pagos, cajas y configuración sin nombrar las columnas nuevas (rollout).
    [Fact]
    public async Task RowsOfAnOldPodHaveNoTip()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var sessionId = Guid.CreateVersion7();
        var saleId = Guid.CreateVersion7();
        _ = factory.Services;
        await ExecuteSqlAsync(
            database,
            """
            SET session_replication_role = replica;
            INSERT INTO pos.cash_sessions (
                id, tenant_id, cashier_id, cashier_name, company_id, company_name, company_tax_id, company_document_type,
                status, opening_float, opened_at, sales_count, voided_count, sales_total, cash_total, card_total,
                transfer_total, version, created_at, updated_at, currency)
            VALUES (
                @sessionId, @tenantId, @sessionId, 'Laura', @sessionId, 'Empresa', '900123456-1', 'NIT', 'Open', 0, now(), 1, 0,
                1000, 1000, 0, 0, 1, now(), now(), 'COP');
            INSERT INTO pos.sales (
                id, request_fingerprint, tenant_id, cash_session_id, cashier_id, sale_number, customer_name, currency,
                subtotal, tax_amount, discount_amount, total, change_amount, status, created_at)
            VALUES (
                @saleId, repeat('a', 64), @tenantId, @sessionId, @sessionId, 'POS-000001', 'Consumidor final', 'COP',
                1000, 0, 0, 1000, 0, 'Completed', now());
            INSERT INTO pos.sale_payments (id, sale_id, position, method, amount, tendered)
            VALUES (@saleId, @saleId, 1, 'Cash', 1000, 1000);
            INSERT INTO pos.restaurant_settings (tenant_id, kitchen_excluded_category_ids, updated_at)
            VALUES (@tenantId, '{}', now());
            RESET session_replication_role;
            """,
            ("tenantId", tenantId),
            ("sessionId", sessionId),
            ("saleId", saleId));

        var sale = await InScopeAsync(
            factory,
            services => services.GetRequiredService<IPosSaleRepository>().FindAsync(tenantId, new PosSaleId(saleId), Ct));
        var session = await InScopeAsync(
            factory,
            services => services.GetRequiredService<ICashSessionRepository>()
                .FindAsync(tenantId, new CashSessionId(sessionId), Ct));
        var settings = await InScopeAsync(
            factory,
            services => services.GetRequiredService<IRestaurantSettingsRepository>().FindAsync(tenantId, forUpdate: false, Ct));

        Assert.NotNull(sale);
        Assert.Equal((0m, null), (sale.TipAmount, sale.TableCheckId));
        Assert.Equal(0m, Assert.Single(sale.Payments).TipAmount);
        Assert.NotNull(session);
        Assert.Equal(
            (0m, 0m, 0m, 0m),
            (session.CashTipTotal, session.CardTipTotal, session.TransferTipTotal,
                session.VoidedAfterCloseCashTipTotal));
        Assert.NotNull(settings);
        Assert.Equal(10m, settings.SuggestedTipPercentage);
    }
}
