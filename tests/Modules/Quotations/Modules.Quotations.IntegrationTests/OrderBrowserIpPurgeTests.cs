using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Quotations.Infrastructure.Retention;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Spec 2026-12-05 §5 (D-10, CA-12): la purga borra la IP del navegador de los pedidos que entraron (<c>converted_at</c>) hace
/// más de 180 días y conserva la de los más recientes, sin subir <c>version</c> ni <c>updated_at</c>. Llama al procesador directo,
/// como <see cref="QuotationExpirationApiTests"/>: lo que importa es la sentencia, no el temporizador. Préstamo propio por prueba
/// (<c>RentAsync</c>): la purga es SQL sin tenant sobre toda la base.
/// </summary>
public sealed class OrderBrowserIpPurgeTests
{
    private const string Ip = "203.0.113.7";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // CA-12: 181 días → NULL; 179 → se conserva. La fila limpiada no cambia de versión ni de fecha de actualización: la purga no
    // es una edición del pedido y no puede darle un 412 a quien lo tenga abierto.
    [Fact]
    public async Task ItClearsTheIpOfOrdersOlderThan180DaysAndKeepsTheRecentOnes()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var now = Now(factory);
        var old = await CreateOrderAsync(factory, setup, "#1", now.AddDays(-181));
        var recent = await CreateOrderAsync(factory, setup, "#2", now.AddDays(-179));
        var before = await RowAsync(factory, old);

        var cleared = await PurgeAsync(factory);

        Assert.Equal(1, cleared);
        var after = await RowAsync(factory, old);
        Assert.Null(after.BrowserIp);
        Assert.Equal((before.Version, before.UpdatedAt), (after.Version, after.UpdatedAt));
        Assert.Equal(Ip, (await RowAsync(factory, recent)).BrowserIp);
    }

    // Dos réplicas (o dos pasadas seguidas) dan lo mismo: la segunda no encuentra nada.
    [Fact]
    public async Task ASecondPassFindsNothingToClear()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var now = Now(factory);
        var old = await CreateOrderAsync(factory, setup, "#1", now.AddDays(-200));
        var recent = await CreateOrderAsync(factory, setup, "#2", now.AddDays(-10));

        var first = await PurgeAsync(factory);
        var second = await PurgeAsync(factory);

        Assert.Equal((1, 0), (first, second));
        Assert.Null((await RowAsync(factory, old)).BrowserIp);
        Assert.Equal(Ip, (await RowAsync(factory, recent)).BrowserIp);
    }

    // Más de un lote (1000) se limpia en una sola pasada: el barrido repite hasta que un lote sale incompleto.
    [Fact]
    public async Task MoreThanOneBatchIsClearedInOnePass()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var old = await CreateOrderAsync(factory, setup, "#1", Now(factory).AddDays(-365));
        const int Copies = 1_050;
        await CloneAsync(factory, old, Copies);

        var cleared = await PurgeAsync(factory);

        Assert.Equal(Copies + 1, cleared);
        Assert.Equal(0, await CountWithIpAsync(factory, setup.TenantId));
    }

    private sealed record Setup(
        Guid TenantId, HttpClient Client, Guid ClientId, Guid ProductId, Guid AdvisorId, QuotationBillingAccountRequest Billing);

    private sealed record Row(string? BrowserIp, long Version, DateTimeOffset UpdatedAt);

    private static async Task<Setup> ArrangeAsync(QepApiFactory factory)
    {
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var advisorId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        return new Setup(
            tenantId, client, clientId, productId, advisorId,
            new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency));
    }

    private static DateTimeOffset Now(QepApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
    }

    /// <summary>Un pedido con IP por el camino externo; <c>converted_at</c> se fija por <c>ExecuteUpdate</c> (el alta la toma del
    /// reloj).</summary>
    private static async Task<Guid> CreateOrderAsync(QepApiFactory factory, Setup setup, string reference, DateTimeOffset convertedAt)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().CreateAsync(
            new ExternalOrderDraft(
                setup.TenantId, OrderSource.Shopify, reference, setup.ClientId, setup.AdvisorId, null, null, null,
                setup.Billing, [new ExternalOrderLine(setup.ProductId, setup.ProductId, 1m, 11_900m, 0m, 19)],
                OrderPaymentStatus.PaymentPending, DateTimeOffset.UtcNow,
                ExternalKey: $"shop-1:{reference}", BrowserIp: Ip),
            Ct);
        var id = new OrderId(result.OrderId);
        await scope.ServiceProvider.GetRequiredService<QuotationsDbContext>().Orders
            .Where(order => order.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(order => order.ConvertedAt, convertedAt), Ct);
        return result.OrderId;
    }

    /// <summary>
    /// Copias de un pedido por SQL, para pasar de un lote sin crear mil pedidos por el puerto. Copia todas las columnas de la fila
    /// (las propias incluidas, regla de <c>quotations-pos-catalog</c>) y cambia sólo las que tienen índice único: el id, el número
    /// y la clave externa. Sin líneas ni partes: la purga no las mira.
    /// </summary>
    private static async Task CloneAsync(QepApiFactory factory, Guid orderId, int copies)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var columns = await dbContext.Database
            .SqlQuery<string>(
                $"""
                SELECT column_name AS "Value" FROM information_schema.columns
                WHERE table_schema = 'quotations' AND table_name = 'orders' AND is_generated = 'NEVER'
                ORDER BY ordinal_position
                """)
            .ToListAsync(Ct);
        var target = string.Join(", ", columns.Select(column => $"\"{column}\""));
        var source = string.Join(", ", columns.Select(column => column switch
        {
            "id" => "gen_random_uuid()",
            "order_number" => "'BULK-' || g",
            "external_key" => "o.external_key || '-' || g",
            _ => $"o.\"{column}\"",
        }));
#pragma warning disable EF1002 // Las columnas salen del catálogo de la base, no de una entrada.
        await dbContext.Database.ExecuteSqlRawAsync(
            $"INSERT INTO quotations.orders ({target}) SELECT {source} FROM quotations.orders o, generate_series(1, {copies}) g WHERE o.id = '{orderId}'",
            Ct);
#pragma warning restore EF1002
    }

    private static async Task<int> PurgeAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOrderBrowserIpPurgeProcessor>().PurgeAsync(Ct);
    }

    private static async Task<Row> RowAsync(QepApiFactory factory, Guid orderId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var id = new OrderId(orderId);
        return await scope.ServiceProvider.GetRequiredService<QuotationsDbContext>().Orders
            .AsNoTracking()
            .Where(order => order.Id == id)
            .Select(order => new Row(order.BrowserIp, order.Version, order.UpdatedAt))
            .SingleAsync(Ct);
    }

    private static async Task<int> CountWithIpAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<QuotationsDbContext>().Orders
            .CountAsync(order => order.TenantId == tenantId && order.BrowserIp != null, Ct);
    }
}
