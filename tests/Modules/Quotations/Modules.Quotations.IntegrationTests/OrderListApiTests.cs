using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// SALE-01: el listado operativo de pedidos. Ruta propia del modulo y no una vista del reporte:
/// Reporting es lectura analitica --agrega, exporta y no filtra por estado de pedido ni por
/// numero-- mientras que esta es la pantalla desde la que se trabaja.
///
/// Cliente, asesora, moneda y totales viven en la cotizacion de origen y el pedido no los repite,
/// asi que cada fila los trae ya resueltos: sin eso, quien pinta la tabla hace un GET por fila.
/// </summary>
public sealed class OrderListApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    // Spec 2026-10-15 §6.1: el filtro por cliente y el de origen aplican sobre columnas del pedido.
    [Fact]
    public async Task ListFiltersByClientAndSourceOnTheOrderItself()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var otherClientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var first = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        await ConvertToOrderAsync(client, tenantId, first.Id);
        var second = await CreateSentQuotationAsync(client, factory, tenantId, otherClientId, productId);
        await ConvertToOrderAsync(client, tenantId, second.Id);

        var page = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?clientId={clientId}&source=Quotation", TestContext.Current.CancellationToken);

        var row = Assert.Single(page!.Items);
        Assert.Equal((clientId, "Quotation", first.QuotationNumber), (row.ClientId, row.Source, row.QuotationNumber));
        Assert.Null(row.ExternalReference);

        var none = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?source=Manual", TestContext.Current.CancellationToken);
        Assert.Empty(none!.Items);

        var invalid = await client.GetAsync($"{OrdersUrl(tenantId)}?source=Telegram", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
    }

    [Fact]
    public async Task ListReturnsTheOrderWithItsClientAdvisorAndTotalsResolved()
    {
        await using var database = await StartDatabaseAsync();
        // Reloj fijo: el número del pedido lleva el año del tenant (spec 2026-09-17, punto 2b).
        using var factory = new QepApiFactory(database.GetConnectionString(), utcNow: NewYearsEveInBogota);
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        await ConvertToOrderAsync(client, tenantId, quotation.Id);

        var page = await client.GetFromJsonAsync<OrdersPageResponse>(
            OrdersUrl(tenantId), TestContext.Current.CancellationToken);

        Assert.NotNull(page);
        Assert.Equal(1, page.Total);
        var row = Assert.Single(page.Items);
        Assert.StartsWith("PED-2026-", row.OrderNumber, StringComparison.Ordinal);
        Assert.Equal(quotation.Id, row.QuotationId);
        Assert.Equal(quotation.QuotationNumber, row.QuotationNumber);
        Assert.Equal(clientId, row.ClientId);
        Assert.Equal("Verde Esencial S.A.S.", row.ClientName);
        // El owner nace sin nombre (CreateActive): la fila trae su correo como respaldo. El nombre
        // y el respaldo se recorren punta a punta en QuotationAdvisorNameApiTests (spec 2026-09-11,
        // D1, nota del 2026-09-15).
        Assert.NotNull(row.AdvisorName);
        Assert.Equal("Open", row.Status);
        Assert.Equal("PaymentPending", row.PaymentStatus);
        Assert.Equal(quotation.Currency, row.Currency);
        Assert.Equal(quotation.Total, row.Total);
    }

    // El listado es del tenant, no de la cotizacion: dos pedidos de dos cotizaciones distintas
    // viajan en la misma pagina, la mas reciente primero.
    [Fact]
    public async Task ListReturnsEveryOrderOfTheTenantNewestFirst()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var first = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        await ConvertToOrderAsync(client, tenantId, first.Id);
        var second = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        await ConvertToOrderAsync(client, tenantId, second.Id);

        var page = await client.GetFromJsonAsync<OrdersPageResponse>(
            OrdersUrl(tenantId), TestContext.Current.CancellationToken);

        Assert.NotNull(page);
        Assert.Equal(2, page.Total);
        Assert.Equal(
            [second.Id, first.Id],
            page.Items.Select(row => row.QuotationId).ToArray());
    }

    [Fact]
    public async Task ListFiltersByOrderNumberAsPartialText()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var first = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        var firstOrder = await ConvertToOrderAsync(client, tenantId, first.Id);
        var second = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        await ConvertToOrderAsync(client, tenantId, second.Id);

        var page = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?orderNumber={firstOrder.OrderNumber}",
            TestContext.Current.CancellationToken);

        Assert.NotNull(page);
        Assert.Equal(firstOrder.OrderNumber, Assert.Single(page.Items).OrderNumber);
    }

    // El CUC no vive en el pedido ni en la cotizacion: el handler lo resuelve a ids contra
    // Customers antes de filtrar, mismo camino que el filtro por NIT del listado de cotizaciones.
    [Fact]
    public async Task ListFiltersByClientCuc()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var wantedId = await CreateActiveCustomerAsync(client, tenantId);
        var otherId = await CreateActiveCustomerAsync(client, tenantId);
        var wantedCuc = await ReadCucAsync(client, tenantId, wantedId);
        var wanted = await CreateSentQuotationAsync(client, factory, tenantId, wantedId, productId);
        await ConvertToOrderAsync(client, tenantId, wanted.Id);
        var other = await CreateSentQuotationAsync(client, factory, tenantId, otherId, productId);
        await ConvertToOrderAsync(client, tenantId, other.Id);

        var page = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?clientCuc={wantedCuc}", TestContext.Current.CancellationToken);

        Assert.NotNull(page);
        Assert.Equal(wantedId, Assert.Single(page.Items).ClientId);
    }

    // Spec 934: el nombre no vive en el pedido; se resuelve a ids contra Customers, sin distinguir mayúsculas ni tildes.
    [Fact]
    public async Task ListFiltersByClientNameIgnoringAccents()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var anaId = await CreateActiveCustomerAsync(client, tenantId, name: "Ana Pérez");
        var carlaId = await CreateActiveCustomerAsync(client, tenantId, name: "Carla Ruiz", businessName: "Lulo SAS");
        var ana = await CreateSentQuotationAsync(client, factory, tenantId, anaId, productId);
        await ConvertToOrderAsync(client, tenantId, ana.Id);
        var carla = await CreateSentQuotationAsync(client, factory, tenantId, carlaId, productId);
        await ConvertToOrderAsync(client, tenantId, carla.Id);

        var byName = await ListAsync(client, tenantId, "clientName=perez");
        var byBusinessName = await ListAsync(client, tenantId, "clientName=Lulo");
        var nobody = await ListAsync(client, tenantId, "clientName=nadie");

        Assert.Equal((anaId, 1), (Assert.Single(byName.Items).ClientId, byName.Total));
        Assert.Equal(carlaId, Assert.Single(byBusinessName.Items).ClientId);
        Assert.Empty(nobody.Items);
        Assert.Equal(0, nobody.Total);
    }

    [Fact]
    public async Task ListCombinesClientNameAndCuc()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var firstId = await CreateActiveCustomerAsync(client, tenantId, name: "Ana Pérez");
        var secondId = await CreateActiveCustomerAsync(client, tenantId, name: "Ana Perez");
        var thirdId = await CreateActiveCustomerAsync(client, tenantId, name: "Beto Gómez");
        foreach (var customerId in new[] { firstId, secondId, thirdId })
        {
            var quotation = await CreateSentQuotationAsync(client, factory, tenantId, customerId, productId);
            await ConvertToOrderAsync(client, tenantId, quotation.Id);
        }

        var secondCuc = await ReadCucAsync(client, tenantId, secondId);
        var thirdCuc = await ReadCucAsync(client, tenantId, thirdId);

        var both = await ListAsync(client, tenantId, $"clientName=perez&clientCuc={secondCuc}");
        var neither = await ListAsync(client, tenantId, $"clientName=perez&clientCuc={thirdCuc}");

        Assert.Equal(secondId, Assert.Single(both.Items).ClientId);
        Assert.Empty(neither.Items);
    }

    [Fact]
    public async Task ListByClientNameCountsOnlyItsPendingWholesaleApprovals()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var anaId = await CreateActiveCustomerAsync(client, tenantId, name: "Ana Pérez");
        var betoId = await CreateActiveCustomerAsync(client, tenantId, name: "Beto Gómez");
        await CreateWholesaleOrderAsync(client, factory, tenantId, ownerUserId, anaId);
        await CreateWholesaleOrderAsync(client, factory, tenantId, ownerUserId, betoId);

        var filtered = await ListAsync(client, tenantId, "clientName=perez");
        var all = await ListAsync(client, tenantId, string.Empty);

        Assert.Equal(1, filtered.PendingWholesaleApprovals);
        Assert.Equal(2, all.PendingWholesaleApprovals);
    }

    [Fact]
    public async Task ListByClientNameStaysInsideTheTenant()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (otherTenantId, _, otherClient) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var __ = otherClient;
        var ownId = await CreateActiveCustomerAsync(client, tenantId, name: "Ana Pérez");
        var own = await CreateSentQuotationAsync(
            client, factory, tenantId, ownId, await CreateProductWithScalesAsync(client, tenantId));
        await ConvertToOrderAsync(client, tenantId, own.Id);
        var foreignId = await CreateActiveCustomerAsync(otherClient, otherTenantId, name: "Ana Pérez");
        var foreign = await CreateSentQuotationAsync(
            otherClient, factory, otherTenantId, foreignId, await CreateProductWithScalesAsync(otherClient, otherTenantId));
        await ConvertToOrderAsync(otherClient, otherTenantId, foreign.Id);

        var page = await ListAsync(client, tenantId, "clientName=perez");

        Assert.Equal(ownId, Assert.Single(page.Items).ClientId);
        Assert.Equal(1, page.Total);
    }

    // Postgres no puede guardar el carácter NUL, así que ningún pedido lo tiene: no es un error, es «sin coincidencias».
    [Theory]
    [InlineData("clientName")]
    [InlineData("clientCuc")]
    [InlineData("orderNumber")]
    public async Task ListByATextFilterWithANulCharacterFindsNothing(string filter)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        await CreateWholesaleOrderAsync(client, factory, tenantId, ownerUserId);
        var unfiltered = await ListAsync(client, tenantId, string.Empty);
        Assert.Equal(1, unfiltered.Total);
        Assert.Equal(1, unfiltered.PendingWholesaleApprovals);

        var response = await client.GetAsync(
            $"{OrdersUrl(tenantId)}?{filter}=%00", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<OrdersPageResponse>(TestContext.Current.CancellationToken);
        Assert.Empty(page!.Items);
        Assert.Equal(0, page.Total);
        Assert.Equal(0, page.PendingWholesaleApprovals);
    }

    private static async Task<OrdersPageResponse> ListAsync(HttpClient client, Guid tenantId, string query)
    {
        var page = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?{query}", TestContext.Current.CancellationToken);
        Assert.NotNull(page);
        return page;
    }

    [Fact]
    public async Task ListFiltersByStatus()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ApproverPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var archived = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        var archivedOrder = await ConvertToOrderAsync(client, tenantId, archived.Id);
        (await client.PostAsync(
            $"{OrdersUrl(tenantId)}/{archivedOrder.Id}/archive",
            null,
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        var open = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        await ConvertToOrderAsync(client, tenantId, open.Id);

        var page = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?status=Open", TestContext.Current.CancellationToken);

        Assert.NotNull(page);
        Assert.Equal(open.Id, Assert.Single(page.Items).QuotationId);
    }

    // Un estado que no existe es un 422 con codigo de dominio, no un filtro que en silencio no
    // devuelve nada -- mismo criterio que `quotation.quotation.status_invalid`.
    [Fact]
    public async Task ListRejectsAnUnknownStatus()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;

        var response = await client.GetAsync(
            $"{OrdersUrl(tenantId)}?status=NotAStatus", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemPayload>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(problem);
        Assert.Equal("order.order.status_invalid", problem.Code);
    }

    [Fact]
    public async Task ListRequiresThePermissionToReadOrders()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(
            factory, [QuotationsPermissions.QuotationRead]);
        using var _ = client;

        var response = await client.GetAsync(
            OrdersUrl(tenantId), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // SALE-04: el detalle se direcciona por el pedido, no por su cotizacion. La respuesta trae las
    // dos --el pedido no guarda cliente, productos ni totales, los lee de ella-- para que la
    // pantalla se dibuje con una sola consulta en vez de encadenar dos.
    [Fact]
    public async Task GetReturnsTheOrderWithItsQuotationComposed()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        var order = await ConvertToOrderAsync(client, tenantId, quotation.Id);

        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(tenantId)}/{order.Id}", TestContext.Current.CancellationToken);

        Assert.NotNull(detail);
        Assert.Equal(order.Id, detail.Order.Id);
        Assert.Equal(order.OrderNumber, detail.Order.OrderNumber);
        Assert.Equal("Open", detail.Order.Status);
        // El detalle llega compuesto (spec 2026-10-15 §6.2): cliente resuelto, líneas con el nombre
        // del producto y la cotización de origen sólo como referencia.
        Assert.Equal(quotation.Id, detail.SourceQuotation?.Id);
        Assert.NotNull(detail.Client);
        Assert.Equal("Verde Esencial S.A.S.", detail.Client.Name);
        var item = Assert.Single(detail.Items);
        Assert.False(string.IsNullOrWhiteSpace(item.ProductName));
        Assert.Equal(quotation.Total, detail.Order.Total);
    }

    [Fact]
    public async Task GetAnUnknownOrderIsNotFound()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;

        var response = await client.GetAsync(
            $"{OrdersUrl(tenantId)}/{Guid.CreateVersion7()}",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Spec 2026-09-17, punto 3: el pedido convertido el 31 a las 23:00 de Bogotá —ya 2027 en UTC—
    // entra en el día 31 del tenant y no en el 1 de enero.
    [Fact]
    public async Task ListFiltersTheConversionRangeByTheTenantsLocalDay()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), utcNow: NewYearsEveInBogota);
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        await ConvertToOrderAsync(client, tenantId, quotation.Id);

        var lastDay = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?convertedFrom=2026-12-31&convertedTo=2026-12-31",
            TestContext.Current.CancellationToken);
        var nextDay = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?convertedFrom=2027-01-01&convertedTo=2027-01-01",
            TestContext.Current.CancellationToken);

        Assert.NotNull(lastDay);
        Assert.Equal(quotation.Id, Assert.Single(lastDay.Items).QuotationId);
        Assert.Equal(1, lastDay.Total);
        Assert.NotNull(nextDay);
        Assert.Empty(nextDay.Items);
        Assert.Equal(0, nextDay.Total);
    }

    // Convertido a la 01:00 del 15 en Madrid (23:00 UTC del 14, todavía el 14 en Bogotá). Desde el spec 2026-11-16 §4 el
    // filtro corta por la fecha del pedido, que es un día del tenant: la zona de quien filtra ya no lo mueve (antes, desde
    // Madrid, entraba en el 15). La zona se sigue validando.
    [Fact]
    public async Task ListFiltersByTheOrderDateWhateverTheZoneOfWhoeverFilters()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(
            database.GetConnectionString(), utcNow: new DateTimeOffset(2026, 10, 14, 23, 0, 0, TimeSpan.Zero));
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        await ConvertToOrderAsync(client, tenantId, quotation.Id);

        var fifteenInMadrid = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?convertedFrom=2026-10-15&convertedTo=2026-10-15&timeZone=Europe%2FMadrid",
            TestContext.Current.CancellationToken);
        var fourteenInMadrid = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?convertedFrom=2026-10-14&convertedTo=2026-10-14&timeZone=Europe%2FMadrid",
            TestContext.Current.CancellationToken);
        var notAZone = await client.GetAsync(
            $"{OrdersUrl(tenantId)}?convertedFrom=2026-10-15&convertedTo=2026-10-15&timeZone=Marte",
            TestContext.Current.CancellationToken);

        Assert.NotNull(fifteenInMadrid);
        Assert.Empty(fifteenInMadrid.Items);
        Assert.NotNull(fourteenInMadrid);
        Assert.Equal(quotation.Id, Assert.Single(fourteenInMadrid.Items).QuotationId);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, notAZone.StatusCode);
        Assert.Contains("order.time_zone_invalid", await notAZone.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    // Spec 2026-11-16 §4: convertedFrom/convertedTo conservan el nombre pero cortan por la fecha del pedido, inclusive en
    // las dos puntas. Un pedido creado hoy y movido al 31 de octubre entra en octubre; el otro, de hoy, no.
    [Fact]
    public async Task TheDateFilterUsesTheOrderDate()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var moved = await ConvertToOrderAsync(
            client, tenantId, (await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId)).Id);
        await ConvertToOrderAsync(
            client, tenantId, (await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId)).Id);
        await MoveOrderDateAsync(client, tenantId, moved.Id, new DateOnly(2026, 10, 31));

        var october = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?convertedFrom=2026-10-01&convertedTo=2026-10-31", TestContext.Current.CancellationToken);

        var row = Assert.Single(october!.Items);
        Assert.Equal((moved.Id, new DateOnly(2026, 10, 31)), (row.Id, row.OrderDate));
        Assert.Equal(1, october.Total);
    }

    // Spec 2026-11-16 §5: la lista ordena por la fecha del pedido y, dentro del mismo día, por el instante de creación. El
    // segundo pedido se creó después, pero movido al 31 de octubre queda detrás del primero.
    [Fact]
    public async Task TheListIsSortedByOrderDate()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var first = await ConvertToOrderAsync(
            client, tenantId, (await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId)).Id);
        var second = await ConvertToOrderAsync(
            client, tenantId, (await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId)).Id);
        await MoveOrderDateAsync(client, tenantId, second.Id, new DateOnly(2026, 10, 31));

        var page = await client.GetFromJsonAsync<OrdersPageResponse>(OrdersUrl(tenantId), TestContext.Current.CancellationToken);

        Assert.Equal([first.Id, second.Id], page!.Items.Select(row => row.Id).ToArray());
    }

    // Spec 2026-11-10 §5, como Shopify: sin filtro de estado el listado no trae archivados; filtrarlos los muestra.
    [Fact]
    public async Task TheDefaultListHidesArchivedOrders()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var archived = await ConvertToOrderAsync(
            client, tenantId, (await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId)).Id);
        var open = await ConvertToOrderAsync(
            client, tenantId, (await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId)).Id);
        await PostActionAsync(client, tenantId, archived.Id, "archive");

        var page = await client.GetFromJsonAsync<OrdersPageResponse>(OrdersUrl(tenantId), TestContext.Current.CancellationToken);
        var archivedPage = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?status=Archived", TestContext.Current.CancellationToken);

        Assert.Equal((1, open.Id), (page!.Total, Assert.Single(page.Items).Id));
        Assert.Equal(archived.Id, Assert.Single(archivedPage!.Items).Id);
    }

    [Fact]
    public async Task FilteringByFulfillmentAndInvoiced()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, [.. ApproverPermissions, OrdersPermissions.OrderInvoice]);
        using var _ = client;
        var prepared = await CreatePaidOrderAsync(client, factory, tenantId);
        var invoiced = await CreatePaidOrderAsync(client, factory, tenantId);
        await CreatePaidOrderAsync(client, factory, tenantId);
        await PostActionAsync(client, tenantId, prepared.Id, "prepare");
        await PostActionAsync(client, tenantId, invoiced.Id, "invoice");

        var preparedPage = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?fulfillmentStatus=Prepared", TestContext.Current.CancellationToken);
        var invoicedPage = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?invoiced=true", TestContext.Current.CancellationToken);
        var notInvoicedPage = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?invoiced=false", TestContext.Current.CancellationToken);

        var preparedRow = Assert.Single(preparedPage!.Items);
        Assert.Equal((prepared.Id, "Prepared"), (preparedRow.Id, preparedRow.FulfillmentStatus));
        var invoicedRow = Assert.Single(invoicedPage!.Items);
        Assert.Equal((invoiced.Id, true), (invoicedRow.Id, invoicedRow.Invoiced));
        Assert.Equal(2, notInvoicedPage!.Total);
        Assert.DoesNotContain(notInvoicedPage.Items, row => row.Id == invoiced.Id);
    }

    // Anti-meta §2: archivar no borra la marca de facturado; el archivado se sigue encontrando por ella.
    [Fact]
    public async Task AnInvoicedArchivedOrderStillReadsAsInvoiced()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, [.. ApproverPermissions, OrdersPermissions.OrderInvoice]);
        using var _ = client;
        var order = await CreatePaidOrderAsync(client, factory, tenantId);
        await CreatePaidOrderAsync(client, factory, tenantId);
        await PostActionAsync(client, tenantId, order.Id, "invoice");
        await PostActionAsync(client, tenantId, order.Id, "archive");

        var page = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?status=Archived&invoiced=true", TestContext.Current.CancellationToken);

        var row = Assert.Single(page!.Items);
        Assert.Equal((order.Id, "Archived", true), (row.Id, row.Status, row.Invoiced));
    }

    [Fact]
    public async Task AnUnknownFulfillmentOrInvoicedFilterIs422()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;

        var fulfillment = await client.GetAsync(
            $"{OrdersUrl(tenantId)}?fulfillmentStatus=Shipped", TestContext.Current.CancellationToken);
        var invoiced = await client.GetAsync($"{OrdersUrl(tenantId)}?invoiced=yes", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, fulfillment.StatusCode);
        Assert.Equal(
            "order.order.fulfillment_status_invalid",
            (await fulfillment.Content.ReadFromJsonAsync<ProblemPayload>(TestContext.Current.CancellationToken))!.Code);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invoiced.StatusCode);
        Assert.Equal(
            "order.order.invoiced_invalid",
            (await invoiced.Content.ReadFromJsonAsync<ProblemPayload>(TestContext.Current.CancellationToken))!.Code);
    }

    [Fact]
    public async Task TheListRowCarriesFulfillmentAndInvoiced()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        await ConvertToOrderAsync(
            client, tenantId, (await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId)).Id);

        var page = await client.GetFromJsonAsync<OrdersPageResponse>(OrdersUrl(tenantId), TestContext.Current.CancellationToken);

        var row = Assert.Single(page!.Items);
        Assert.Equal(("Open", "NotPrepared", false), (row.Status, row.FulfillmentStatus, row.Invoiced));
    }

    // Spec 2026-12-05 §2.1 (CA-9, CA-10): la fila trae el título del envío de la tienda dentro de shipping y el modo de pago, con
    // los mismos valores que el detalle; shipping ya no trae cashOnDelivery (fase 2). CA-8: un pedido manual responde storeName null.
    // El storeName real de un pedido de Shopify lo prueba el adaptador de Bootstrapper (Bloque B).
    [Fact]
    public async Task TheListRowCarriesTheShippingTitleAndThePaymentModeLikeTheDetail()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var account = new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency);
        var advisorId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        ExternalOrderResult shopify;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            shopify = await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().CreateAsync(
                new ExternalOrderDraft(
                    tenantId, OrderSource.Shopify, "#5001", clientId, advisorId, "Cash on Delivery (COD)", null, null, account,
                    [new ExternalOrderLine(productId, productId, 1m, 11_900m, 0m, 19)],
                    OrderPaymentStatus.PaymentPending, DateTimeOffset.UtcNow,
                    ShippingDetails.None,
                    ExternalKey: "shop-1:5001", ExternalShippingTitle: "Envío estándar", PaymentMode: PaymentMode.CashOnDelivery),
                TestContext.Current.CancellationToken);
        }

        var created = await client.PostAsJsonAsync(
            OrdersUrl(tenantId),
            new CreateOrderRequest(
                clientId, "Transferencia", null, false, null, null, account, [new OrderEditItemRequest(productId, 1m)], []),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var manual = (await created.Content.ReadFromJsonAsync<OrderDetailResponse>(TestContext.Current.CancellationToken))!;

        var page = await client.GetFromJsonAsync<OrdersPageResponse>(OrdersUrl(tenantId), TestContext.Current.CancellationToken);
        var shopifyDetail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(tenantId)}/{shopify.OrderId}", TestContext.Current.CancellationToken);

        var shopifyRow = Assert.Single(page!.Items, row => row.Id == shopify.OrderId);
        Assert.Equal(
            ("Envío estándar", "CashOnDelivery"),
            (shopifyRow.Shipping.ExternalShippingTitle, shopifyRow.PaymentMode));
        Assert.Equal(
            (shopifyDetail!.Order.Shipping.ExternalShippingTitle, shopifyDetail.Order.PaymentMode),
            (shopifyRow.Shipping.ExternalShippingTitle, shopifyRow.PaymentMode));
        Assert.Equal("Cash on Delivery (COD)", shopifyRow.PaymentMethod);
        var manualRow = Assert.Single(page.Items, row => row.Id == manual.Order.Id);
        Assert.Equal(
            ((string?)null, "Prepaid", (string?)null),
            (manualRow.Shipping.ExternalShippingTitle, manualRow.PaymentMode, manualRow.StoreName));
        Assert.Equal("Prepaid", manual.Order.PaymentMode);
    }

    /// <summary>Un pedido con un comprobante por el neto, marcado como pagado: facturar exige pago completo por defecto.</summary>
    private static async Task<OrderResponse> CreatePaidOrderAsync(HttpClient client, QepApiFactory factory, Guid tenantId)
    {
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        var fileId = await CreateAvailablePaymentProofFileAsync(client, factory, tenantId);
        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/order",
            new ConvertQuotationToOrderRequest(null, [new OrderPaymentProofRequest(fileId, quotation.NetTotal)]),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var order = await response.Content.ReadConvertedOrderAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(order);
        return await PostActionAsync(client, tenantId, order.Id, "mark-paid");
    }

    private static async Task<OrderResponse> PostActionAsync(HttpClient client, Guid tenantId, Guid orderId, string action)
    {
        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/{orderId}/{action}", content: null, TestContext.Current.CancellationToken);
        Assert.True(
            response.IsSuccessStatusCode,
            $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        var order = await response.Content.ReadFromJsonAsync<OrderResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(order);
        return order;
    }

    private static async Task<string> ReadCucAsync(
        HttpClient client, Guid tenantId, Guid customerId)
    {
        var customer = await client.GetFromJsonAsync<CustomerCucDto>(
            $"/api/v1/tenants/{tenantId}/customers/{customerId}",
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        return customer.Cuc;
    }

    private sealed record CustomerCucDto(string Cuc);

    private sealed record ProblemPayload(string Code);
}
