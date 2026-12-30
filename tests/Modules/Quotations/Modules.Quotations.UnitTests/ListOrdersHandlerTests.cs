using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// SALE-01. El pedido no repite cliente, asesora ni totales —los lee de su cotización—, así que lo
/// que estas pruebas fijan es que la fila los traiga ya resueltos y que resolverlos cueste una
/// ida por página, no una por fila.
/// </summary>
public sealed class ListOrdersHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly Guid OtherClientId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 9, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ListPutsTheClientAndTheQuotationTotalsOnEachRow()
    {
        var customers = NewCustomerLookup();
        var handler = NewHandler(customers, NewRow("PED-2026-0001", ClientId));

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        var row = Assert.Single(page.Items);
        Assert.Equal("PED-2026-0001", row.OrderNumber);
        Assert.Equal("Ferretería El Tornillo", row.ClientName);
        Assert.Equal("Asesora Uno", row.AdvisorName);
        // Nace pendiente de revisión: quien convierte y quien aprueba son roles distintos.
        Assert.Equal("Open", row.Status);
        Assert.Equal("COP", row.Currency);
    }

    // La fila de pedidos presenta a la asesora por su nombre, igual que la de cotizaciones (spec
    // 2026-09-11, D1, nota del 2026-09-15).
    [Fact]
    public async Task ListCarriesTheAdvisorNameWhenTheMemberHasOne()
    {
        var handler = NewHandler(NewCustomerLookup(), NewRow("PED-2026-0001", ClientId));

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        Assert.Equal("Asesora Uno", Assert.Single(page.Items).AdvisorName);
    }

    // El owner y los miembros sembrados nacen con CreateActive, sin nombre: la fila cae al correo
    // en vez de viajar vacía, así que la pantalla no tiene que conocer dos campos para elegir.
    [Fact]
    public async Task ListFallsBackToTheAdvisorEmailWhenTheMemberHasNoName()
    {
        var handler = NewHandler(
            NewCustomerLookup(),
            new StubQuotationAdvisorLookup("asesora@qcode.co"),
            NewRow("PED-2026-0001", ClientId));

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        Assert.Equal("asesora@qcode.co", Assert.Single(page.Items).AdvisorName);
    }

    // La asesora es una referencia blanda, igual que el cliente: si la membresía no resuelve, la
    // fila viaja igual y sin etiqueta. Un pedido histórico tiene que poder leerse.
    [Fact]
    public async Task ListLeavesTheAdvisorNameNullWhenTheMemberDoesNotResolve()
    {
        var handler = NewHandler(
            NewCustomerLookup(),
            new StubQuotationAdvisorLookup("asesora@qcode.co", "Asesora Uno", resolves: false),
            NewRow("PED-2026-0001", ClientId));

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(page.Items).AdvisorName);
    }

    // La alternativa —una consulta por fila— es el N+1 que estos campos existen para evitar.
    [Fact]
    public async Task ListResolvesEveryClientNameInASingleLookup()
    {
        var customers = NewCustomerLookup();
        customers.Names[OtherClientId] = "Distribuidora del Sur";
        var handler = NewHandler(
            customers,
            NewRow("PED-2026-0001", ClientId),
            NewRow("PED-2026-0002", ClientId),
            NewRow("PED-2026-0003", OtherClientId));

        await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        Assert.Equal(1, customers.FindNamesCalls);
        Assert.Equal(2, customers.LastRequestedIds.Count);
    }

    // El cliente es una referencia blanda entre módulos: si no resuelve, la fila viaja igual y
    // quien la muestra decide el respaldo. Un pedido histórico tiene que poder leerse.
    [Fact]
    public async Task ListLeavesTheClientNameNullWhenTheCustomerDoesNotResolve()
    {
        var handler = NewHandler(NewCustomerLookup(), NewRow("PED-2026-0002", OtherClientId));

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(page.Items).ClientName);
    }

    // El CUC no vive en el pedido ni en la cotización: se resuelve a ids contra Customers y recién
    // entonces se filtra. Sin término no se consulta nada.
    [Fact]
    public async Task ListResolvesTheCucFilterToClientIdsBeforeSearching()
    {
        var customers = NewCustomerLookup();
        customers.IdsByCuc.Add(ClientId);
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001", ClientId));
        var handler = NewHandler(customers, repository);

        await handler.HandleAsync(
            NewQuery() with { ClientCuc = "CUC-001" }, TestContext.Current.CancellationToken);

        Assert.Equal("CUC-001", customers.LastCucTerm);
        Assert.Equal([ClientId], repository.LastClientIds);
    }

    [Fact]
    public async Task ListDoesNotTouchCustomersWhenThereIsNoCucFilter()
    {
        var customers = NewCustomerLookup();
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001", ClientId));
        var handler = NewHandler(customers, repository);

        await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        Assert.Null(customers.LastCucTerm);
        Assert.Null(repository.LastClientIds);
    }

    [Fact]
    public async Task ListResolvesTheNameFilterToClientIdsBeforeSearching()
    {
        var customers = NewCustomerLookup();
        customers.IdsByNameOrBusinessName.Add(ClientId);
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001", ClientId));
        var handler = NewHandler(customers, repository);

        await handler.HandleAsync(
            NewQuery() with { ClientName = "perez" }, TestContext.Current.CancellationToken);

        Assert.Equal("perez", customers.LastNameOrBusinessNameTerm);
        Assert.Equal([ClientId], repository.LastClientIds);
    }

    [Fact]
    public async Task ListWithCucAndNameKeepsOnlyTheClientsThatMeetBoth()
    {
        var cucOnly = Guid.CreateVersion7();
        var nameOnly = Guid.CreateVersion7();
        var customers = NewCustomerLookup();
        customers.IdsByCuc.UnionWith([cucOnly, ClientId]);
        customers.IdsByNameOrBusinessName.UnionWith([ClientId, nameOnly]);
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001", ClientId));
        var handler = NewHandler(customers, repository);

        await handler.HandleAsync(
            NewQuery() with { ClientCuc = "CUC-001", ClientName = "perez" }, TestContext.Current.CancellationToken);

        Assert.Equal([ClientId], repository.LastClientIds);
    }

    // Vacío no es «sin filtro»: si llegara null, un nombre que no existe traería todos los pedidos.
    [Fact]
    public async Task ListWithANameThatMatchesNoCustomerSearchesForNoClient()
    {
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001", ClientId));
        var handler = NewHandler(NewCustomerLookup(), repository);

        await handler.HandleAsync(
            NewQuery() with { ClientName = "nadie" }, TestContext.Current.CancellationToken);

        Assert.NotNull(repository.LastClientIds);
        Assert.Empty(repository.LastClientIds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task ABlankNameDoesNotFilterNorTouchCustomers(string? clientName)
    {
        var customers = NewCustomerLookup();
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001", ClientId));
        var handler = NewHandler(customers, repository);

        await handler.HandleAsync(
            NewQuery() with { ClientName = clientName }, TestContext.Current.CancellationToken);

        Assert.Null(customers.LastNameOrBusinessNameTerm);
        Assert.Null(repository.LastClientIds);
    }

    [Fact]
    public async Task PendingWholesaleApprovalsUseTheSameClients()
    {
        var customers = NewCustomerLookup();
        customers.IdsByNameOrBusinessName.Add(ClientId);
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001", ClientId));
        var handler = NewHandler(customers, repository);

        await handler.HandleAsync(
            NewQuery() with { ClientName = "perez" }, TestContext.Current.CancellationToken);

        Assert.Equal([ClientId], repository.LastAwaitingClientIds);
    }

    // Texto libre por query string: un estado que no existe es un 422 con código de dominio, no
    // un filtro que en silencio no devuelve nada.
    [Theory]
    [InlineData("NotAStatus", "order.order.status_invalid")]
    public async Task ListRejectsAnUnknownStatus(string status, string code)
    {
        var handler = NewHandler(NewCustomerLookup(), NewRow("PED-2026-0001", ClientId));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(
                NewQuery() with { Status = status }, TestContext.Current.CancellationToken));

        Assert.Equal(code, error.Code);
    }

    [Fact]
    public async Task ListRejectsAnUnknownPaymentStatus()
    {
        var handler = NewHandler(NewCustomerLookup(), NewRow("PED-2026-0001", ClientId));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(
                NewQuery() with { PaymentStatus = "Whatever" },
                TestContext.Current.CancellationToken));

        Assert.Equal("order.order.payment_status_invalid", error.Code);
    }

    // Spec 2026-11-16 §4: convertedFrom/convertedTo cortan por la fecha del pedido, que ya es un día del tenant. Los días
    // llegan tal cual al repositorio, con o sin la zona de quien filtra.
    [Theory]
    [InlineData("Europe/Madrid")]
    [InlineData(null)]
    public async Task ListPassesTheDaysStraightToTheOrderDateFilter(string? timeZone)
    {
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001", ClientId));
        var handler = NewHandler(NewCustomerLookup(), repository);
        var from = new DateOnly(2026, 10, 1);
        var to = new DateOnly(2026, 10, 31);

        await handler.HandleAsync(
            NewQuery() with { ConvertedFrom = from, ConvertedTo = to, TimeZone = timeZone },
            TestContext.Current.CancellationToken);

        Assert.Equal(((DateOnly?)from, (DateOnly?)to), repository.LastSearchRange);
    }

    [Theory]
    [InlineData("Marte/Olympus")]
    [InlineData("SA Pacific Standard Time")]
    public async Task ListRejectsATimeZoneThatIsNotIana(string timeZone)
    {
        var handler = NewHandler(NewCustomerLookup(), NewRow("PED-2026-0001", ClientId));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(
                NewQuery() with { ConvertedFrom = new DateOnly(2026, 10, 15), TimeZone = timeZone },
                TestContext.Current.CancellationToken));

        Assert.Equal("order.time_zone_invalid", error.Code);
    }

    // Como antes del spec 2026-11-16: sin rango de fechas la zona no se mira, así que una lista sin filtro de fecha no
    // responde 422 por una zona que el navegador no supo nombrar.
    [Fact]
    public async Task ListWithoutADateRangeIgnoresAnUnknownTimeZone()
    {
        var handler = NewHandler(NewCustomerLookup(), NewRow("PED-2026-0001", ClientId));

        var page = await handler.HandleAsync(
            NewQuery() with { TimeZone = "Marte/Olympus" },
            TestContext.Current.CancellationToken);

        Assert.Single(page.Items);
    }

    // Spec 2026-10-15 §6.1: cliente, asesor y totales salen del pedido; un pedido manual no tiene
    // cotización y la fila lo dice con `Source` y los dos campos de cotización en null.
    [Fact]
    public async Task ListReadsClientAdvisorAndTotalsFromTheOrder()
    {
        var handler = NewHandler(NewCustomerLookup(), NewRow("PED-2026-0001", ClientId, total: 23_800m));

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        var row = Assert.Single(page.Items);
        Assert.Equal(("Ferretería El Tornillo", "Asesora Uno", "COP", 23_800m, "Manual", (Guid?)null, (string?)null),
            (row.ClientName, row.AdvisorName, row.Currency, row.Total, row.Source, row.QuotationId, row.QuotationNumber));
    }

    [Fact]
    public async Task ListRejectsAnUnknownSource()
    {
        var handler = NewHandler(NewCustomerLookup());

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(NewQuery() with { Source = "Telegram" }, TestContext.Current.CancellationToken));

        Assert.Equal("order.order.source_invalid", error.Code);
    }

    [Fact]
    public async Task ListPassesTheParsedSourceToTheRepository()
    {
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001", ClientId));
        var handler = NewHandler(NewCustomerLookup(), repository);

        await handler.HandleAsync(NewQuery() with { Source = "manual" }, TestContext.Current.CancellationToken);

        Assert.Equal(OrderSource.Manual, repository.LastSource);
    }

    // Spec 2026-11-10 §5: el envío y la marca de facturado filtran como el pago, sin distinguir mayúsculas.
    [Fact]
    public async Task ListPassesTheParsedFulfillmentAndInvoicedToTheRepository()
    {
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001", ClientId));
        var handler = NewHandler(NewCustomerLookup(), repository);

        await handler.HandleAsync(
            NewQuery() with { FulfillmentStatus = "prepared", Invoiced = "TRUE" }, TestContext.Current.CancellationToken);

        Assert.Equal((OrderFulfillmentStatus.Prepared, true), (repository.LastFulfillmentStatus, repository.LastInvoiced));
    }

    [Fact]
    public async Task ListWithoutTheNewFiltersPassesNull()
    {
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001", ClientId));
        var handler = NewHandler(NewCustomerLookup(), repository);

        await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        Assert.Equal(((OrderFulfillmentStatus?)null, (bool?)null), (repository.LastFulfillmentStatus, repository.LastInvoiced));
    }

    [Fact]
    public async Task ListRejectsAnUnknownFulfillmentStatus()
    {
        var handler = NewHandler(NewCustomerLookup(), NewRow("PED-2026-0001", ClientId));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(NewQuery() with { FulfillmentStatus = "Shipped" }, TestContext.Current.CancellationToken));

        Assert.Equal("order.order.fulfillment_status_invalid", error.Code);
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    public async Task ListRejectsAnInvoicedThatIsNotTrueOrFalse(string invoiced)
    {
        var handler = NewHandler(NewCustomerLookup(), NewRow("PED-2026-0001", ClientId));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(NewQuery() with { Invoiced = invoiced }, TestContext.Current.CancellationToken));

        Assert.Equal("order.order.invoiced_invalid", error.Code);
    }

    [Fact]
    public async Task TheRowCarriesFulfillmentAndInvoiced()
    {
        var handler = NewHandler(NewCustomerLookup(), NewRow("PED-2026-0001", ClientId));

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        var row = Assert.Single(page.Items);
        Assert.Equal(("NotPrepared", false), (row.FulfillmentStatus, row.Invoiced));
    }

    // Fase 3 (Task 5): «Por aprobar» es la marca, no un estado (D-1). Pending y Approved filtran por ella; otro valor es 422 con
    // el campo, como cualquier filtro mal escrito.
    [Theory]
    [InlineData("Pending", false)]
    [InlineData("approved", true)]
    [InlineData(null, null)]
    public async Task ListFiltersByWholesaleApproval(string? approval, bool? approved)
    {
        var repository = new StubOrderListRepository();
        var handler = NewHandler(NewCustomerLookup(), repository);

        await handler.HandleAsync(NewQuery() with { Source = "Wholesale", WholesaleApproval = approval }, TestContext.Current.CancellationToken);

        Assert.Equal(approved, repository.LastWholesaleApproved);
    }

    [Fact]
    public async Task AnInvalidWholesaleApprovalIsAValidationError()
    {
        var handler = NewHandler(NewCustomerLookup(), new StubOrderListRepository());

        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => handler.HandleAsync(
            NewQuery() with { WholesaleApproval = "Maybe" }, TestContext.Current.CancellationToken));

        Assert.Equal("WholesaleApproval", Assert.Single(error.Errors).PropertyName);
    }

    // Adenda del contrato: el aviso «N pedidos de distribuidores esperan tu aprobación» cuenta con los filtros vigentes salvo el
    // de estado, y la fila mayorista dice su número de orden y su aprobación.
    [Fact]
    public async Task ListCountsPendingWholesaleApprovalsAndDescribesTheRow()
    {
        var pending = WholesaleOrderFixtures.Wholesale(WholesaleOrderFixtures.Line(Guid.CreateVersion7(), 1m, 8_500m));
        var approved = WholesaleOrderFixtures.Wholesale(
            Guid.CreateVersion7(), Guid.CreateVersion7(), WholesaleOrderFixtures.Line(Guid.CreateVersion7(), 1m, 8_500m));
        approved.ApproveWholesale(AdvisorId, Now);
        var repository = new StubOrderListRepository(pending, approved);
        var handler = NewHandler(NewCustomerLookup(), repository);

        var page = await handler.HandleAsync(NewQuery() with { Status = "Archived" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, page.PendingWholesaleApprovals);
        Assert.Equal(
            [("OC-0007", "Pending"), ("OC-0007", "Approved")],
            page.Items.Select(item => (item.Wholesale!.PurchaseOrderNumber, item.Wholesale.Approval)));
    }

    // Spec 2026-12-05 §2.3 (CA-6): el conteo por IP se pide una vez por página y sólo con las filas que tienen IP.
    [Fact]
    public async Task ListCountsTheBrowserIpOncePerPageWithOnlyTheRowsThatHaveIt()
    {
        var first = NewShopifyRow("PED-2026-0001", "shop-1:1001", browserIp: "203.0.113.7");
        var second = NewShopifyRow("PED-2026-0002", "shop-1:1002", browserIp: "203.0.113.7");
        var manual = NewRow("PED-2026-0003", ClientId);
        var repository = new StubOrderListRepository(first, second, manual);
        var handler = NewHandler(NewCustomerLookup(), repository);

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        var request = Assert.Single(repository.BrowserIpCountRequests);
        Assert.Equal(
            new[] { first.Id.Value, second.Id.Value }.Order(), request.Select(id => id.Value).Order());
        Assert.Equal(
            [("PED-2026-0001", "203.0.113.7", 2), ("PED-2026-0002", "203.0.113.7", 2), ("PED-2026-0003", null, null)],
            page.Items.Select(item => (item.OrderNumber, item.BrowserIp, item.BrowserIpOrderCount)));
    }

    [Fact]
    public async Task ListDoesNotCountTheBrowserIpWhenNoRowHasIt()
    {
        var repository = new StubOrderListRepository(
            NewRow("PED-2026-0001", ClientId), NewShopifyRow("PED-2026-0002", "shop-1:1002", browserIp: null));
        var handler = NewHandler(NewCustomerLookup(), repository);

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        Assert.Empty(repository.BrowserIpCountRequests);
        Assert.All(page.Items, item => Assert.Equal((null, null), (item.BrowserIp, item.BrowserIpOrderCount)));
    }

    // Spec 2026-12-05 §3.4 (CA-8): el nombre de la tienda se resuelve una vez por página y sólo con las claves de Shopify;
    // otro origen y una clave sin tienda responden null.
    [Fact]
    public async Task ListResolvesTheStoreNamesOncePerPageWithOnlyTheShopifyKeys()
    {
        var stores = new StubOrderStoreNameLookup();
        stores.Names["shop-1:1001"] = "Mi Tienda";
        var repository = new StubOrderListRepository(
            NewShopifyRow("PED-2026-0001", "shop-1:1001"),
            NewShopifyRow("PED-2026-0002", "shop-9:1002"),
            NewRow("PED-2026-0003", ClientId));
        var handler = NewHandler(NewCustomerLookup(), repository, storeNames: stores);

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        var (source, keys) = Assert.Single(stores.Requests);
        Assert.Equal(OrderSource.Shopify, source);
        Assert.Equal(["shop-1:1001", "shop-9:1002"], keys.Order(StringComparer.Ordinal));
        Assert.Equal(
            [("PED-2026-0001", "Mi Tienda"), ("PED-2026-0002", null), ("PED-2026-0003", null)],
            page.Items.Select(item => (item.OrderNumber, item.StoreName)));
    }

    [Fact]
    public async Task ListDoesNotLookUpStoreNamesWithoutShopifyRows()
    {
        var stores = new StubOrderStoreNameLookup();
        var handler = NewHandler(
            NewCustomerLookup(), new StubOrderListRepository(NewRow("PED-2026-0001", ClientId)), storeNames: stores);

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        Assert.Empty(stores.Requests);
        Assert.Null(Assert.Single(page.Items).StoreName);
    }

    // Spec 2026-12-05 §2.1 (CA-9 y CA-10): el título del envío de la tienda y el modo de pago viajan en la fila.
    [Fact]
    public async Task ListCarriesTheExternalShippingTitleAndThePaymentMode()
    {
        var cashOnDelivery = NewShopifyRow(
            "PED-2026-0001", "shop-1:1001", externalShippingTitle: "Envío estándar",
            paymentMode: PaymentMode.CashOnDelivery);
        var handler = NewHandler(NewCustomerLookup(), cashOnDelivery, NewRow("PED-2026-0002", ClientId));

        var page = await handler.HandleAsync(NewQuery(), TestContext.Current.CancellationToken);

        Assert.Equal(
            [("PED-2026-0001", "Envío estándar", "CashOnDelivery"), ("PED-2026-0002", null, "Prepaid")],
            page.Items.Select(item =>
                (item.OrderNumber, item.ExternalShippingTitle, item.PaymentMode)));
    }

    private static ListOrdersQuery NewQuery() =>
        new(TenantId, null, null, null, null, null, null, null, null, Source: null, Page: 1, PageSize: 10);

    private static StubQuotationCustomerLookup NewCustomerLookup() =>
        new(new QuotationCustomerRef(
            ClientId, TenantId, "CUC-001", IsActive: true, "Ferretería El Tornillo",
            "3001234567", "Calle 1 # 2-3", WithRetention: false, VatSurplus: false));

    private static ListOrdersHandler NewHandler(
        StubQuotationCustomerLookup customers, params Order[] rows) =>
        NewHandler(customers, new StubOrderListRepository(rows));

    private static ListOrdersHandler NewHandler(
        StubQuotationCustomerLookup customers,
        StubQuotationAdvisorLookup advisors,
        params Order[] rows) =>
        NewHandler(customers, new StubOrderListRepository(rows), advisors);

    private static ListOrdersHandler NewHandler(
        StubQuotationCustomerLookup customers,
        StubOrderListRepository repository,
        StubQuotationAdvisorLookup? advisors = null,
        StubOrderStoreNameLookup? storeNames = null) =>
        new(
            repository,
            new StubQuotationRepository(AnyQuotation()),
            customers,
            advisors ?? new StubQuotationAdvisorLookup("asesora@qcode.co", "Asesora Uno"),
            new StubExecutionContext(SubjectId, TenantId),
            storeNames ?? new StubOrderStoreNameLookup());

    // Un pedido de Shopify con su clave externa, del mismo cliente y la misma fecha que NewRow.
    private static Order NewShopifyRow(
        string orderNumber,
        string externalKey,
        string? browserIp = null,
        ShippingDetails? shipping = null,
        string? externalShippingTitle = null,
        PaymentMode paymentMode = PaymentMode.Prepaid) =>
        Order.CreateExternal(
            OrderId.New(),
            TenantId,
            orderNumber,
            new OrderHeader(ClientId, AdvisorId, "COP", null, IsRetail: false, null, false, []),
            QuotationParties.Empty,
            new QuotationBillingAccount
            {
                CompanyId = Guid.CreateVersion7(),
                BankName = "Bancolombia",
                AccountNumber = "7542",
                Currency = "COP",
            },
            [new OrderLineInput(Guid.CreateVersion7(), Guid.CreateVersion7(), 2m, 11_900m, 0m, 19)],
            OrderPaymentStatus.PaymentPending,
            notes: null,
            AdvisorId,
            [],
            Now,
            DateOnly.FromDateTime(Now.UtcDateTime),
            OrderSource.Shopify,
            "#" + orderNumber[^4..],
            shipping ?? ShippingDetails.None,
            externalKey,
            externalShippingTitle,
            OrderLineCosts.None,
            paymentMode: paymentMode,
            browserIp: browserIp);

    // Una cotización cualquiera: el doble de IQuotationRepository exige una, y los pedidos de estas
    // pruebas son manuales, así que nunca se consulta su número.
    private static Quotation AnyQuotation() =>
        Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0001", ClientId, AdvisorId, new DateOnly(2026, 10, 30),
            paymentMethod: null, notes: null, QuotationParties.Empty, billingAccount: null, defaultCurrency: "COP",
            customerVatSurplus: false, customerWithholdings: [], MunicipalContext.None, AdvisorId, Now);

    // Un pedido manual con una línea cuyo precio con IVA da el total pedido: 2 unidades a total/2.
    private static Order NewRow(string orderNumber, Guid clientId, decimal total = 23_800m) =>
        Order.CreateManual(
            OrderId.New(),
            TenantId,
            orderNumber,
            new OrderHeader(clientId, AdvisorId, "COP", null, IsRetail: false, null, false, []),
            QuotationParties.Empty,
            new QuotationBillingAccount
            {
                CompanyId = Guid.CreateVersion7(),
                BankName = "Bancolombia",
                AccountNumber = "7542",
                Currency = "COP",
            },
            ShippingDetails.None,
            [new OrderLineInput(Guid.CreateVersion7(), Guid.CreateVersion7(), 2m, total / 2m, 0m, 19)],
            notes: null,
            AdvisorId,
            [],
            Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime));
}
