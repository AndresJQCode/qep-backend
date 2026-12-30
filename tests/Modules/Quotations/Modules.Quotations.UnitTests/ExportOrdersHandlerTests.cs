using System.Text.Json;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>La solicitud de exportación de pedidos: mismo orden de D4 que cotizaciones, con el permiso
/// de pedidos y los códigos `order.export.*`. El límite de pendientes cuenta los dos tipos.</summary>
public sealed class ExportOrdersHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 9, 12, 15, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly From = new(2026, 9, 1);
    private static readonly DateOnly To = new(2026, 9, 12);

    [Fact]
    public async Task ExportForAnotherTenantIsForbiddenAndReadsNothing()
    {
        var repository = new StubOrderListRepository(NewRow());
        var handler = NewHandler(
            repository, executionContext: new StubExecutionContext(SubjectId, Guid.CreateVersion7()));

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal(0, repository.AnyCalls);
    }

    // Poder ver cotizaciones no es poder ver pedidos: sin OrderRead no se exporta.
    [Fact]
    public async Task ExportWithoutTheOrderReadPermissionIsForbidden()
    {
        var repository = new StubOrderListRepository(NewRow());
        var handler = NewHandler(
            repository,
            executionContext: new StubExecutionContext(SubjectId, TenantId, OrdersPermissions.OrderRead));

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal(0, repository.AnyCalls);
    }

    // El CUC que sí resuelve: los ids de esos clientes —y no "sin filtro"— son los que llegan a la
    // pregunta por filas, igual que en el listado.
    [Fact]
    public async Task ExportWithAClientCucAsksForRowsOfTheClientsItResolvesTo()
    {
        var repository = new StubOrderListRepository(NewRow());
        var customers = NewCustomerLookup();
        customers.IdsByCuc.Add(ClientId);
        var handler = NewHandler(repository, customerLookup: customers);

        await handler.HandleAsync(NewCommand(From, To, clientCuc: "CUC-001"), TestContext.Current.CancellationToken);

        Assert.Equal("CUC-001", customers.LastCucTerm);
        Assert.Equal(1, repository.AnyCalls);
        Assert.Equal([ClientId], repository.LastExportSearch!.ClientIds!);
    }

    // Con nombre no hacen falta fechas: el trabajo guarda el texto, no los ids, y la pregunta por filas usa los del nombre.
    [Fact]
    public async Task ExportByClientNameStoresTheTermAndAsksForItsClients()
    {
        var queue = new InMemoryExportJobQueue();
        var repository = new StubOrderListRepository(NewRow());
        var customers = NewCustomerLookup();
        customers.IdsByNameOrBusinessName.Add(ClientId);
        var handler = NewHandler(repository, queue, customerLookup: customers);

        await handler.HandleAsync(
            NewCommand(null, null) with { ClientName = "perez" }, TestContext.Current.CancellationToken);

        Assert.Equal("perez", customers.LastNameOrBusinessNameTerm);
        Assert.Equal([ClientId], repository.LastExportSearch!.ClientIds!);
        Assert.Equal(
            "perez",
            JsonSerializer.Deserialize<OrdersExportFilters>(Assert.Single(queue.Jobs).Filters)!.ClientName);
    }

    [Fact]
    public async Task ExportWithANameThatMatchesNoCustomerIsRejectedAsEmpty()
    {
        var queue = new InMemoryExportJobQueue();
        var repository = new StubOrderListRepository(NewRow());
        var handler = NewHandler(repository, queue);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(
                NewCommand(From, To) with { ClientName = "nadie" }, TestContext.Current.CancellationToken));

        Assert.Equal("order.export.empty", error.Code);
        Assert.Empty(repository.LastExportSearch!.ClientIds!);
        Assert.Empty(queue.Jobs);
    }

    [Fact]
    public async Task ExportWithARangeLongerThanOneYearIsRejectedBeforeReading()
    {
        var repository = new StubOrderListRepository(NewRow());
        var handler = NewHandler(repository);

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            handler.HandleAsync(
                NewCommand(new DateOnly(2025, 1, 1), new DateOnly(2026, 1, 2)),
                TestContext.Current.CancellationToken));

        Assert.Contains(error.Errors, failure => failure.PropertyName == "ConvertedTo");
        Assert.Equal(0, repository.AnyCalls);
    }

    [Theory]
    [InlineData("NotAStatus", null, "order.order.status_invalid")]
    [InlineData(null, "NotAPaymentStatus", "order.order.payment_status_invalid")]
    public async Task ExportWithAnInvalidStatusFailsLikeTheList(
        string? status, string? paymentStatus, string expectedCode)
    {
        var handler = NewHandler(new StubOrderListRepository(NewRow()));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(NewCommand(From, To, status, paymentStatus), TestContext.Current.CancellationToken));

        Assert.Equal(expectedCode, error.Code);
    }

    [Theory]
    [InlineData("Shipped", null, "order.order.fulfillment_status_invalid")]
    [InlineData(null, "yes", "order.order.invoiced_invalid")]
    public async Task ExportWithAnInvalidFulfillmentOrInvoicedFailsLikeTheList(
        string? fulfillmentStatus, string? invoiced, string expectedCode)
    {
        var queue = new InMemoryExportJobQueue();
        var handler = NewHandler(new StubOrderListRepository(NewRow()), queue);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(
                NewCommand() with { FulfillmentStatus = fulfillmentStatus, Invoiced = invoiced },
                TestContext.Current.CancellationToken));

        Assert.Equal(expectedCode, error.Code);
        Assert.Empty(queue.Jobs);
    }

    // Un trabajo encolado antes de los filtros nuevos se sigue leyendo: los dos quedan en null.
    [Fact]
    public void AJobSerializedBeforeTheNewFiltersStillReads()
    {
        const string legacy =
            """{"ClientId":null,"AdvisorId":null,"Status":"Open","PaymentStatus":null,"ConvertedFrom":"2026-09-01","ConvertedTo":"2026-09-12","ClientCuc":null,"OrderNumber":null,"Source":null,"TimeZone":null}""";

        var filters = JsonSerializer.Deserialize<OrdersExportFilters>(legacy);

        Assert.NotNull(filters);
        Assert.Equal("Open", filters.Status);
        Assert.Equal(((string?)null, (string?)null), (filters.FulfillmentStatus, filters.Invoiced));
        Assert.Null(filters.ClientName);
    }

    [Fact]
    public async Task ExportWithNoMatchingOrdersIsRejectedAndEnqueuesNothing()
    {
        var queue = new InMemoryExportJobQueue();
        var handler = NewHandler(new StubOrderListRepository(), queue);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("order.export.empty", error.Code);
        Assert.Empty(queue.Jobs);
    }

    // El CUC no vive en el pedido: si no resuelve a ningún cliente, "ninguna fila".
    [Fact]
    public async Task ExportWithAClientCucThatMatchesNoCustomerIsRejectedAsEmpty()
    {
        var repository = new StubOrderListRepository(NewRow());
        var handler = NewHandler(repository);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(NewCommand(From, To, clientCuc: "CUC-NO-EXISTE"), TestContext.Current.CancellationToken));

        Assert.Equal("order.export.empty", error.Code);
        Assert.Empty(repository.LastExportSearch!.ClientIds!);
    }

    // Tres exportaciones de cotizaciones pendientes también llenan el cupo de pedidos (D4).
    [Fact]
    public async Task PendingQuotationExportsCountTowardsTheLimit()
    {
        var queue = new InMemoryExportJobQueue();
        for (var index = 0; index < 3; index++)
        {
            queue.Add(ExportJob.Enqueue(Guid.CreateVersion7(), TenantId, SubjectId, ExportJobKind.Quotations, "{}", Now));
        }

        var handler = NewHandler(new StubOrderListRepository(NewRow()), queue);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("order.export.pending_limit", error.Code);
        Assert.Equal(3, queue.Jobs.Count);
    }

    [Fact]
    public async Task ExportEnqueuesAOrdersJobWithTheValidatedFilters()
    {
        var queue = new InMemoryExportJobQueue();
        var unitOfWork = new CountingQuotationsUnitOfWork();
        var repository = new StubOrderListRepository(NewRow());
        var handler = NewHandler(repository, queue, unitOfWork);

        var accepted = await handler.HandleAsync(
            new ExportOrdersCommand(
                TenantId, ClientId, AdvisorId.Value, "open", "paymentpending", From, To, null, "PED-2026",
                FulfillmentStatus: "prepared", Invoiced: "false"),
            TestContext.Current.CancellationToken);

        var job = Assert.Single(queue.Jobs);
        Assert.Equal(new ExportJobAccepted(job.Id, Now), accepted);
        Assert.Equal(ExportJobKind.Orders, job.Kind);
        Assert.Equal(SubjectId, job.RequestedBy);
        Assert.Equal(
            new OrdersExportFilters(
                ClientId, AdvisorId.Value, "open", "paymentpending", From, To, null, "PED-2026",
                FulfillmentStatus: "prepared", Invoiced: "false"),
            JsonSerializer.Deserialize<OrdersExportFilters>(job.Filters));
        Assert.Equal(
            new RecordedOrderExportSearch(
                ClientId, null, AdvisorId, OrderStatus.Open, OrderPaymentStatus.PaymentPending, From, To, "PED-2026",
                FulfillmentStatus: OrderFulfillmentStatus.Prepared, Invoiced: false),
            repository.LastExportSearch);
        Assert.Equal(1, unitOfWork.Saves);
    }

    // Por número de pedido no hacen falta fechas: el trabajo viaja sin rango y el repositorio no corta por fecha.
    [Fact]
    public async Task ExportByOrderNumberWithoutDatesEnqueuesAJobWithoutRange()
    {
        var queue = new InMemoryExportJobQueue();
        var repository = new StubOrderListRepository(NewRow());
        var handler = NewHandler(repository, queue);

        await handler.HandleAsync(
            NewCommand(null, null) with { OrderNumber = "PED-2026" }, TestContext.Current.CancellationToken);

        Assert.Equal(((DateOnly?)null, (DateOnly?)null), (repository.LastExportSearch!.OrderDateFrom, repository.LastExportSearch.OrderDateTo));
        Assert.Equal(
            new OrdersExportFilters(null, null, null, null, null, null, null, "PED-2026"),
            JsonSerializer.Deserialize<OrdersExportFilters>(Assert.Single(queue.Jobs).Filters));
    }

    // Spec 2026-11-16 §4: el rango corta por la fecha del pedido, así que los días llegan tal cual aunque venga la zona de
    // quien pide. La zona se sigue guardando con los filtros: es parte del contrato del trabajo.
    [Fact]
    public async Task ExportFiltersByTheOrderDateAndStillStoresTheTimeZone()
    {
        var queue = new InMemoryExportJobQueue();
        var repository = new StubOrderListRepository(NewRow());
        var handler = NewHandler(repository, queue);

        await handler.HandleAsync(NewCommand() with { TimeZone = "Europe/Madrid" }, TestContext.Current.CancellationToken);

        Assert.Equal(((DateOnly?)From, (DateOnly?)To), (repository.LastExportSearch!.OrderDateFrom, repository.LastExportSearch.OrderDateTo));
        Assert.Equal("Europe/Madrid", JsonSerializer.Deserialize<OrdersExportFilters>(Assert.Single(queue.Jobs).Filters)!.TimeZone);
    }

    [Fact]
    public async Task ExportRejectsATimeZoneThatIsNotIana()
    {
        var queue = new InMemoryExportJobQueue();
        var handler = NewHandler(new StubOrderListRepository(NewRow()), queue);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            handler.HandleAsync(NewCommand() with { TimeZone = "Marte/Olympus" }, TestContext.Current.CancellationToken));

        Assert.Equal("order.time_zone_invalid", error.Code);
        Assert.Empty(queue.Jobs);
    }

    private static ExportOrdersCommand NewCommand() => NewCommand(From, To);

    private static ExportOrdersCommand NewCommand(
        DateOnly? convertedFrom,
        DateOnly? convertedTo,
        string? status = null,
        string? paymentStatus = null,
        string? clientCuc = null) =>
        new(TenantId, null, null, status, paymentStatus, convertedFrom, convertedTo, clientCuc, null);

    private static Order NewRow() => OrderBuilders.Pending(TenantId, AdvisorId, Now, ClientId);

    private static StubQuotationCustomerLookup NewCustomerLookup() =>
        new(new QuotationCustomerRef(
            ClientId, TenantId, "CUC-001", IsActive: true, "Ferretería El Tornillo",
            "3001234567", "Calle 1 # 2-3", WithRetention: false, VatSurplus: false));

    private static ExportOrdersHandler NewHandler(
        StubOrderListRepository repository,
        InMemoryExportJobQueue? queue = null,
        CountingQuotationsUnitOfWork? unitOfWork = null,
        IExecutionContext? executionContext = null,
        StubQuotationCustomerLookup? customerLookup = null) =>
        new(repository,
            customerLookup ?? NewCustomerLookup(),
            queue ?? new InMemoryExportJobQueue(),
            unitOfWork ?? new CountingQuotationsUnitOfWork(),
            new ExportOrdersValidator(),
            executionContext ?? new StubExecutionContext(SubjectId, TenantId),
            new FixedTenantClock(Now));
}
