using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Spec 2026-12-05 §2.3: <c>browserIpOrderCount</c> de la fila de <c>GET /orders</c>. Cuenta los pedidos del mismo tenant con
/// la misma IP y fecha entre 30 días antes y la del pedido, él incluido, sin filtro de estado; null sin IP. Se calcula al leer, en
/// una consulta por página. Los pedidos entran por el camino externo con su IP y la fecha se fija por <c>ExecuteUpdate</c>
/// (la del alta sale del reloj).
/// </summary>
public sealed class OrderListBrowserIpApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string Ip = "203.0.113.7";
    private static readonly DateOnly Day = new(2026, 11, 30);

    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    // CA-2: el día 30 cuenta.
    [Fact]
    public async Task ThePeerThirtyDaysBeforeCounts()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateOrderAsync(factory, setup, "#1", Ip, Day);
        await CreateOrderAsync(factory, setup, "#2", Ip, Day.AddDays(-30));

        var row = await RowAsync(setup, order);

        Assert.Equal((Ip, 2), (row.BrowserIp, row.BrowserIpOrderCount));
    }

    // CA-2: el día 31 no.
    [Fact]
    public async Task ThePeerThirtyOneDaysBeforeDoesNot()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateOrderAsync(factory, setup, "#1", Ip, Day);
        await CreateOrderAsync(factory, setup, "#2", Ip, Day.AddDays(-31));

        var row = await RowAsync(setup, order);

        Assert.Equal(1, row.BrowserIpOrderCount);
    }

    // CA-2: el pedido se cuenta a sí mismo; sólo él da 1, nunca 0.
    [Fact]
    public async Task AnOrderAloneCountsOne()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateOrderAsync(factory, setup, "#1", Ip, Day);

        var row = await RowAsync(setup, order);

        Assert.Equal((Ip, 1), (row.BrowserIp, row.BrowserIpOrderCount));
    }

    // CA-3: la misma IP en otro tenant, dentro de la ventana, no suma.
    [Fact]
    public async Task AnotherTenantWithTheSameIpNeverCounts()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var other = await ArrangeAsync(factory);
        using var __ = other.Client;
        var order = await CreateOrderAsync(factory, setup, "#1", Ip, Day);
        var foreign = await CreateOrderAsync(factory, other, "#1", Ip, Day);
        await CreateOrderAsync(factory, other, "#2", Ip, Day.AddDays(-1));

        var row = await RowAsync(setup, order);
        var page = await PageAsync(setup);

        Assert.Equal(1, row.BrowserIpOrderCount);
        Assert.DoesNotContain(page.Items, item => item.Id == foreign);
        Assert.Equal(2, (await RowAsync(other, foreign)).BrowserIpOrderCount);
    }

    // CA-4: sin IP, la fila responde null en los dos campos.
    [Fact]
    public async Task AnOrderWithoutIpHasNullIpAndNullCount()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateOrderAsync(factory, setup, "#1", browserIp: null, Day);

        var row = await RowAsync(setup, order);

        Assert.Equal((null, null), (row.BrowserIp, row.BrowserIpOrderCount));
    }

    // CA-4: un pedido sin IP del mismo día no suma al conteo de los que sí la tienen.
    [Fact]
    public async Task OrdersWithoutIpDoNotAddToTheCount()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateOrderAsync(factory, setup, "#1", Ip, Day);
        await CreateOrderAsync(factory, setup, "#2", browserIp: null, Day);
        await CreateOrderAsync(factory, setup, "#3", "203.0.113.8", Day);

        var row = await RowAsync(setup, order);

        Assert.Equal(1, row.BrowserIpOrderCount);
    }

    // CA-5: sin filtro de estado. Un anulado y un archivado de la misma IP dentro de la ventana cuentan, aunque la lista por
    // defecto no muestre el archivado.
    [Fact]
    public async Task CancelledAndArchivedPeersCount()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateOrderAsync(factory, setup, "#1", Ip, Day);
        var cancelled = await CreateOrderAsync(factory, setup, "#2", Ip, Day.AddDays(-1));
        var archived = await CreateOrderAsync(factory, setup, "#3", Ip, Day.AddDays(-2));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().CancelAsync(
                setup.TenantId, cancelled, setup.AdvisorId, "Cancelado en Shopify", TestContext.Current.CancellationToken);
        }

        await PostOrderActionAsync(setup, archived, "prepare");
        await PostOrderActionAsync(setup, archived, "archive");

        var page = await PageAsync(setup);

        Assert.DoesNotContain(page.Items, item => item.Id == archived);
        Assert.Equal(3, Assert.Single(page.Items, item => item.Id == order).BrowserIpOrderCount);
    }

    // §2.3: un pedido con fecha posterior cuenta para sí mismo, no para el anterior.
    [Fact]
    public async Task ALaterDatedPeerDoesNotCountForTheEarlierOrder()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var earlier = await CreateOrderAsync(factory, setup, "#1", Ip, Day.AddDays(-5));
        var later = await CreateOrderAsync(factory, setup, "#2", Ip, Day);

        var page = await PageAsync(setup);

        Assert.Equal(1, Assert.Single(page.Items, item => item.Id == earlier).BrowserIpOrderCount);
        Assert.Equal(2, Assert.Single(page.Items, item => item.Id == later).BrowserIpOrderCount);
    }

    // CA-14: la consulta, el total y los filtros no cambian, y el conteo mira todo el tenant, no la página: filtrando por el
    // número de un pedido, su par que quedó fuera de la página sigue contando.
    [Fact]
    public async Task TheTotalAndTheFiltersDoNotChange()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateOrderAsync(factory, setup, "#1", Ip, Day);
        await CreateOrderAsync(factory, setup, "#2", Ip, Day.AddDays(-3));
        await CreateOrderAsync(factory, setup, "#3", browserIp: null, Day);
        var orderNumber = (await RowAsync(setup, order)).OrderNumber;

        var all = await PageAsync(setup);
        var filtered = await setup.Client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(setup.TenantId)}?orderNumber={orderNumber}&source=Shopify", TestContext.Current.CancellationToken);
        var onePerPage = await setup.Client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(setup.TenantId)}?pageSize=1", TestContext.Current.CancellationToken);

        Assert.Equal((3, 3), (all.Total, all.Items.Count));
        var row = Assert.Single(filtered!.Items);
        Assert.Equal((1, order, 2), (filtered.Total, row.Id, row.BrowserIpOrderCount));
        Assert.Equal((3, 1), (onePerPage!.Total, onePerPage.Items.Count));
    }

    // CA-6: una sola consulta de conteo para una página de varias filas con IP, y ninguna si ninguna fila tiene IP.
    [Fact]
    public async Task TheCountIsOneQueryPerPageAndNoneWithoutIp()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        await CreateOrderAsync(factory, setup, "#1", Ip, Day);
        await CreateOrderAsync(factory, setup, "#2", Ip, Day.AddDays(-1));
        await CreateOrderAsync(factory, setup, "#3", "203.0.113.8", Day);
        var withoutIp = await ArrangeAsync(factory);
        using var __ = withoutIp.Client;
        await CreateOrderAsync(factory, withoutIp, "#1", browserIp: null, Day);
        await CreateOrderAsync(factory, withoutIp, "#2", browserIp: null, Day);

        var statements = await StatementsOfAsync(
            setup.Client, new HttpRequestMessage(HttpMethod.Get, OrdersUrl(setup.TenantId)));
        var statementsWithoutIp = await StatementsOfAsync(
            withoutIp.Client, new HttpRequestMessage(HttpMethod.Get, OrdersUrl(withoutIp.TenantId)));

        Assert.Single(statements, IsBrowserIpCount);
        Assert.DoesNotContain(statementsWithoutIp, IsBrowserIpCount);
    }

    // La sentencia del conteo es la única que cuenta (count) mirando la IP: la búsqueda lee la columna, pero no cuenta por ella.
    private static bool IsBrowserIpCount(string statement) =>
        statement.Contains("browser_ip", StringComparison.Ordinal)
        && statement.Contains("count(", StringComparison.OrdinalIgnoreCase);

    private sealed record Setup(
        Guid TenantId, HttpClient Client, Guid ClientId, Guid ProductId, Guid AdvisorId, QuotationBillingAccountRequest Billing);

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

    private static async Task<Guid> CreateOrderAsync(
        QepApiFactory factory, Setup setup, string reference, string? browserIp, DateOnly orderDate)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().CreateAsync(
            new ExternalOrderDraft(
                setup.TenantId, OrderSource.Shopify, reference, setup.ClientId, setup.AdvisorId, null, null, null,
                setup.Billing, [new ExternalOrderLine(setup.ProductId, setup.ProductId, 1m, 11_900m, 0m, 19)],
                OrderPaymentStatus.PaymentPending, DateTimeOffset.UtcNow,
                ExternalKey: $"shop-1:{reference}", BrowserIp: browserIp),
            TestContext.Current.CancellationToken);
        var id = new OrderId(result.OrderId);
        await scope.ServiceProvider.GetRequiredService<QuotationsDbContext>().Orders
            .Where(order => order.Id == id)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(order => order.OrderDate, orderDate), TestContext.Current.CancellationToken);
        return result.OrderId;
    }

    private static async Task<OrdersPageResponse> PageAsync(Setup setup)
    {
        var page = await setup.Client.GetFromJsonAsync<OrdersPageResponse>(
            OrdersUrl(setup.TenantId), TestContext.Current.CancellationToken);
        Assert.NotNull(page);
        return page;
    }

    private static async Task<OrderListItemResponse> RowAsync(Setup setup, Guid orderId) =>
        Assert.Single((await PageAsync(setup)).Items, item => item.Id == orderId);

    private static async Task PostOrderActionAsync(Setup setup, Guid orderId, string action)
    {
        var response = await setup.Client.PostAsync(
            $"{OrdersUrl(setup.TenantId)}/{orderId}/{action}", content: null, TestContext.Current.CancellationToken);
        Assert.True(
            response.IsSuccessStatusCode,
            $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
    }
}
