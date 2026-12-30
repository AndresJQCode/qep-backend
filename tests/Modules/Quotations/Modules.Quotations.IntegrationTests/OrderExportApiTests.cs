using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Geography.Domain;
using Modules.Geography.Infrastructure.Persistence;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Quotations.Infrastructure.Seed;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>La exportación de pedidos por correo: mismo contrato que cotizaciones, sobre el listado
/// de pedidos (SALE-01) y con `OrderRead`.</summary>
public sealed class OrderExportApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    [Fact]
    public async Task ExportIsAcceptedAndLeavesAPendingOrdersJob()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        await CreateOrderAsync(client, factory, tenantId);

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedDto>(TestContext.Current.CancellationToken);
        var job = await FindExportJobAsync(factory, accepted!.JobId);
        Assert.Equal(ExportJobKind.Orders, job.Kind);
        Assert.Equal(ExportJobStatus.Pending, job.Status);
        Assert.Equal(ownerUserId, job.RequestedBy);
    }

    // Spec 2026-11-10 §5: el archivo es «lo que estoy viendo». Sin estado no trae archivados, y el envío y la marca de
    // facturado filtran como en la tabla.
    [Fact]
    public async Task TheExportHonoursTheNewFiltersAndHidesArchived()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var archived = await CreateOrderAsync(client, factory, tenantId);
        var prepared = await CreateOrderAsync(client, factory, tenantId);
        await CreateOrderAsync(client, factory, tenantId);
        (await client.PostAsync(
            $"{OrdersUrl(tenantId)}/{archived.Id}/archive", content: null, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();
        (await client.PostAsync(
            $"{OrdersUrl(tenantId)}/{prepared.Id}/prepare", content: null, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();

        Assert.Equal(2, await ExportedRowsAsync(client, factory, tenantId, string.Empty));
        Assert.Equal(1, await ExportedRowsAsync(client, factory, tenantId, "&status=Archived"));
        Assert.Equal(1, await ExportedRowsAsync(client, factory, tenantId, "&fulfillmentStatus=Prepared"));
        Assert.Equal(2, await ExportedRowsAsync(client, factory, tenantId, "&invoiced=false"));

        var noneInvoiced = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}&invoiced=true", content: null, TestContext.Current.CancellationToken);
        var problem = await noneInvoiced.Content.ReadFromJsonAsync<ProblemDto>(TestContext.Current.CancellationToken);
        Assert.Equal("order.export.empty", problem?.Code);

        var invalid = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}&fulfillmentStatus=Shipped", content: null, TestContext.Current.CancellationToken);
        problem = await invalid.Content.ReadFromJsonAsync<ProblemDto>(TestContext.Current.CancellationToken);
        Assert.Equal("order.order.fulfillment_status_invalid", problem?.Code);
    }

    private static async Task<int?> ExportedRowsAsync(HttpClient client, QepApiFactory factory, Guid tenantId, string filters)
    {
        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}{filters}", content: null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(accepted);
        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(factory));
        return (await FindExportJobAsync(factory, accepted.JobId)).RowCount;
    }

    [Fact]
    public async Task ExportWithoutDatesIsUnprocessableWithTheFieldErrors()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDto>(TestContext.Current.CancellationToken);
        Assert.Equal("validation.failed", problem?.Code);
        Assert.Contains("convertedFrom", problem!.Errors!.Keys);
        Assert.Contains("convertedTo", problem.Errors.Keys);
    }

    // Por número de pedido no se piden fechas: el trabajo se encola sin rango y el procesador trae sólo ese pedido.
    // Corre el procesador, que reclama trabajos de toda la base: va en su propio host.
    [Fact]
    public async Task ExportByOrderNumberNeedsNoDates()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var wanted = await CreateOrderAsync(client, factory, tenantId);
        await CreateOrderAsync(client, factory, tenantId);

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?orderNumber={Uri.EscapeDataString(wanted.OrderNumber)}",
            content: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedDto>(TestContext.Current.CancellationToken);
        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(factory));
        Assert.Equal(1, (await FindExportJobAsync(factory, accepted!.JobId)).RowCount);
    }

    // Spec 934: con nombre no se piden fechas y el archivo trae los mismos pedidos que la lista con ese filtro.
    // Corre el procesador, que reclama trabajos de toda la base: va en su propio host.
    [Fact]
    public async Task ExportByClientNameNeedsNoDatesAndMatchesTheList()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var anaId = await CreateActiveCustomerAsync(client, tenantId, name: "Ana Pérez");
        var betoId = await CreateActiveCustomerAsync(client, tenantId, name: "Beto Gómez");
        foreach (var customerId in new[] { anaId, anaId, betoId })
        {
            var quotation = await CreateSentQuotationAsync(client, factory, tenantId, customerId, productId);
            await ConvertToOrderAsync(client, tenantId, quotation.Id);
        }

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?clientName=perez", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedDto>(TestContext.Current.CancellationToken);
        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(factory));
        var sheet = ExportWorkbookReader.Read(await factory.ObjectStorage.DownloadAsync(
            await ExportedFileKeyAsync(factory, accepted!.JobId), TestContext.Current.CancellationToken));
        var list = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?clientName=perez", TestContext.Current.CancellationToken);
        var column = sheet.Rows[0].ToList().IndexOf("Pedido");
        Assert.Equal(2, list!.Items.Count);
        Assert.Equal(
            list.Items.Select(item => item.OrderNumber).Order(StringComparer.Ordinal),
            sheet.Rows.Skip(1).Select(row => row[column]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ExportByAClientNameWithoutMatchesIsUnprocessable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        await CreateOrderAsync(client, factory, tenantId);

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?clientName=nadie", content: null, TestContext.Current.CancellationToken);

        var problem = await response.Content.ReadFromJsonAsync<ProblemDto>(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("order.export.empty", problem?.Code);
    }

    [Theory]
    [InlineData("clientName")]
    [InlineData("clientCuc")]
    [InlineData("orderNumber")]
    public async Task ExportByATextFilterWithANulCharacterIsUnprocessable(string filter)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        await CreateOrderAsync(client, factory, tenantId);

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{filter}=%00", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDto>(TestContext.Current.CancellationToken);
        Assert.Equal("order.export.empty", problem?.Code);
    }

    [Fact]
    public async Task ExportWithNoMatchingOrdersIsUnprocessable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}", content: null, TestContext.Current.CancellationToken);

        var problem = await response.Content.ReadFromJsonAsync<ProblemDto>(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("order.export.empty", problem?.Code);
    }

    // El cupo es por persona y cuenta los dos tipos: tres de cotizaciones frenan una de pedidos.
    [Fact]
    public async Task PendingQuotationExportsFillTheOrdersQuota()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        await CreateOrderAsync(client, factory, tenantId);
        var today = TodayInBogota();
        var quotationsExport =
            $"{QuotationsUrl(tenantId)}/export?createdFrom={Iso(today.AddDays(-7))}&createdTo={Iso(today.AddDays(1))}";
        for (var accepted = 0; accepted < 3; accepted++)
        {
            var ok = await client.PostAsync(quotationsExport, content: null, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
        }

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}", content: null, TestContext.Current.CancellationToken);

        var problem = await response.Content.ReadFromJsonAsync<ProblemDto>(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("order.export.pending_limit", problem?.Code);
    }

    [Fact]
    public async Task ExportWithoutTheOrderReadPermissionIsForbidden()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, QuotationsPermissions.QuotationRead);
        using var _ = client;

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ExportForAnotherTenantIsForbidden()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, owner) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = owner;
        var (_, _, otherOwner) = await RegisterTenantAsync(factory, OrdersPermissions.OrderRead);
        using var __ = otherOwner;

        var response = await otherOwner.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // De punta a punta: el POST encola, un tick arma el Excel del ERP contable (ajuste
    // 2026-09-20) con las columnas y el correo sale. Cada pedido de CreateOrderAsync tiene una
    // sola línea, así que filas de archivo y pedidos leídos coinciden.
    [Fact]
    public async Task TheWorkerTurnsTheRequestIntoTheOrdersWorkbookAndTheEmail()
    {
        // Host propio, fuera del pool: la prueba espera el correo que manda el worker de Notifications, y los hosts del pool no corren workers.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var today = TodayInBogota();
        await CreateOrderAsync(client, factory, tenantId);
        await CreateOrderAsync(client, factory, tenantId);

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}", content: null, TestContext.Current.CancellationToken);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(accepted);

        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(factory));

        var job = await FindExportJobAsync(factory, accepted.JobId);
        Assert.Equal(2, job.RowCount);
        Assert.Matches(@"^pedidos-\d{4}-\d{2}-\d{2}-\d{4}\.xlsx$", job.FileName);
        var ready = Assert.Single(await OutboxMessagesAsync(factory, "quotations.export-ready.v1"));
        using (var payload = JsonDocument.Parse(ready.PayloadJson))
        {
            Assert.Equal("Orders", payload.RootElement.GetProperty("kind").GetString());
        }

        var sheet = ExportWorkbookReader.Read(await factory.ObjectStorage.DownloadAsync(
            await ExportedFileKeyAsync(factory, accepted.JobId), TestContext.Current.CancellationToken));
        var list = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?{CurrentConvertedRange()}", TestContext.Current.CancellationToken);
        var items = list!.Items.ToArray();
        Assert.Equal("Pedidos", sheet.Name);
        Assert.Equal(
            [
                "EMPRESA", "Cod. Producto",
                "Cantidad", "Valor Unit", "IVA", "Descuento", "Nota Detalle",
                "Fecha Pago 1", "Fecha Pago 2", "Fecha Pago 3", "Fecha Pago 4", "Fecha Pago 5",
                "Ciudad", "Documento", "Pedido", "Direccion", "Observaciones", "Telefono", "Email",
                "Cod. Asesor", "Banco", "Cuenta",
                "V. Comprobante 1", "URL Comprobante 1", "V. Comprobante 2", "URL Comprobante 2",
                "V. Comprobante 3", "URL Comprobante 3", "V. Comprobante 4", "URL Comprobante 4",
                "V. Comprobante 5", "URL Comprobante 5",
                "Valor Unit sin IVA", "Fecha Pedido",
                "Banco y cuenta", "Total consignado", "Tasa IVA", "NIT Empresa", "Total facturado",
                "Retencion", "Valor Flete", "Cliente", "Documento de identidad",
            ],
            sheet.Rows[0]);
        Assert.Equal(items.Select(item => item.OrderNumber), sheet.Rows.Skip(1).Select(row => row[14]));
        var first = sheet.Rows[1];
        // CreateCompanyWithBankAccountAsync siempre da de alta la misma razón social.
        Assert.Equal("QEP Comercial S.A.S.", first[0]);
        // La única línea del pedido: cantidad 1 de un producto sin tasa de impuesto, en la
        // primera escala (1-9, sin descuento).
        Assert.NotEqual(string.Empty, first[1]);
        Assert.True(sheet.NumericCells[1][2]);
        Assert.Equal(1m, decimal.Parse(first[2], CultureInfo.InvariantCulture));
        Assert.True(sheet.NumericCells[1][3]);
        Assert.Equal(100_000m, decimal.Parse(first[3], CultureInfo.InvariantCulture));
        Assert.True(sheet.NumericCells[1][4]);
        Assert.Equal(0m, decimal.Parse(first[4], CultureInfo.InvariantCulture));
        Assert.True(sheet.NumericCells[1][5]);
        Assert.Equal(0m, decimal.Parse(first[5], CultureInfo.InvariantCulture));
        Assert.Equal(string.Empty, first[6]);
        // Sin comprobantes: las cinco fechas de pago quedan vacías.
        Assert.Equal(
            [string.Empty, string.Empty, string.Empty, string.Empty, string.Empty],
            first.Skip(7).Take(5));
        // Sin parte de entrega propia: "los mismos datos del cliente" (CreateActiveCustomerAsync).
        Assert.NotEqual(string.Empty, first[12]);
        Assert.NotEqual(string.Empty, first[13]);
        Assert.Equal(items[0].OrderNumber, first[14]);
        Assert.Equal("Calle 10 # 45-12", first[15]);
        Assert.Equal("310 935 2187", first[17]);
        Assert.Equal("compras@verde.co", first[18]);
        // El owner nace sin código (CreateActive): la celda sale vacía.
        Assert.Equal(string.Empty, first[19]);
        // Banco y Cuenta: la cuenta de facturación de CreateCompanyWithBankAccountAsync, siempre en
        // Bancolombia y con un número al azar.
        Assert.Equal("Bancolombia", first[20]);
        Assert.NotEqual(string.Empty, first[21]);
        // Sin comprobantes: los cinco pares de monto y enlace quedan vacíos.
        Assert.All(first.Skip(22).Take(10), cell => Assert.Equal(string.Empty, cell));
        // "Fecha Pedido" (2026-09-25): el pedido nació hoy en Bogotá — o mañana, si la prueba
        // cruzó la medianoche. Texto, no número.
        Assert.Contains(first[33], new[] { Iso(today), Iso(today.AddDays(1)) });
        Assert.False(sheet.NumericCells[1][33]);
        // "Cliente" y "Documento de identidad" salen al final desde la reorganización del 2026-10-28: la ficha
        // (CreateActiveCustomerAsync). El NIT es el al azar de la ficha, que no es el CUC de "Documento".
        Assert.Equal("Verde Esencial S.A.S.", first[41]);
        Assert.StartsWith("900.", first[42], StringComparison.Ordinal);
        Assert.NotEqual(first[13], first[42]);
        // "Banco y cuenta" (2026-09-26): "Banco" y "Cuenta" en una celda, con un espacio en medio.
        Assert.Equal($"{first[20]} {first[21]}", first[34]);
        // "Total consignado" (2026-09-26): sin comprobantes, vacía como "V. Comprobante N".
        Assert.Equal(string.Empty, first[35]);
        // "Tasa IVA" (2026-09-26): el producto de CreateProductWithScalesAsync no tiene tarifa, así
        // que la línea se tomó con 0 %. Número, no texto.
        Assert.Equal("0", first[36]);
        Assert.True(sheet.NumericCells[1][36]);
        // "NIT Empresa" (2026-09-26): el de la empresa de CreateCompanyWithBankAccountAsync. Sale
        // sin puntos ni espacios, pero conserva el guion y el dígito de verificación (D11), así
        // que es texto, no número.
        Assert.Matches(@"^901\d{6}-\d$", first[37]);
        Assert.False(sheet.NumericCells[1][37]);

        Assert.Equal("Sent", await WaitForEmailStatusAsync(
            database.GetConnectionString(), ownerUserId, "quotations.export-ready.v1"));
    }

    // Spec 2026-11-16 §5: «Fecha Pedido» es la fecha del pedido y el rango del archivo corta por ella. Un pedido de hoy
    // movido al 31 de octubre sale al exportar octubre, con esa fecha.
    [Fact]
    public async Task TheExportDateColumnIsTheOrderDate()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var moved = await CreateOrderAsync(client, factory, tenantId);
        await CreateOrderAsync(client, factory, tenantId);
        await MoveOrderDateAsync(client, tenantId, moved.Id, new DateOnly(2026, 10, 31));

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?convertedFrom=2026-10-01&convertedTo=2026-10-31", content: null,
            TestContext.Current.CancellationToken);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(accepted);
        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(factory));

        var sheet = ExportWorkbookReader.Read(await factory.ObjectStorage.DownloadAsync(
            await ExportedFileKeyAsync(factory, accepted.JobId), TestContext.Current.CancellationToken));
        var row = Assert.Single(sheet.Rows.Skip(1));
        Assert.Equal("Fecha Pedido", sheet.Rows[0][33]);
        Assert.Equal((moved.OrderNumber, "2026-10-31"), (row[14], row[33]));
    }

    // Keyset y no offset (D8, hallazgo 11), sobre el orden del listado de pedidos. Mismo diseño que
    // la de cotizaciones: de a una fila, un pedido convertido entre el lote 1 y el 2 (con offset,
    // se repetiría la del borde) y uno ya leído que sale del filtro entre el 2 y el 3 (con offset,
    // se saltaría una).
    [Fact]
    public async Task OrdersCreatedOrLeavingTheFilterBetweenBatchesNeitherRepeatNorSkip()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        for (var converted = 0; converted < 3; converted++)
        {
            await CreateOrderAsync(client, factory, tenantId);
        }

        var expected = (await ReadPendingBatchAsync(factory, tenantId, after: null, limit: 100))
            .Select(row => row.Id)
            .ToArray();
        Assert.Equal(3, expected.Length);

        var first = await ReadPendingBatchAsync(factory, tenantId, after: null, limit: 1);
        await CreateOrderAsync(client, factory, tenantId);
        var second = await ReadPendingBatchAsync(factory, tenantId, CursorOf(first), limit: 1);
        await SetOrderStatusAsync(factory, second.Single().Id, OrderStatus.Archived);
        var third = await ReadPendingBatchAsync(factory, tenantId, CursorOf(second), limit: 1);
        var fourth = await ReadPendingBatchAsync(factory, tenantId, CursorOf(third), limit: 1);

        Assert.Equal(expected, first.Concat(second).Concat(third).Select(row => row.Id));
        Assert.Empty(fourth);
    }

    // El repositorio real, contra Postgres. `Open` es el filtro que el pedido archivado abandona.
    private static async Task<IReadOnlyList<Order>> ReadPendingBatchAsync(
        QepApiFactory factory, Guid tenantId, OrderExportCursor? after, int limit)
    {
        // El repositorio recibe días de la fecha del pedido (spec 2026-11-16 §4): la ventana es amplia a propósito, lo que
        // se prueba es el keyset.
        var today = TodayInBogota();
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOrderRepository>().ListForExportAsync(
            tenantId,
            clientId: null,
            clientIds: null,
            advisorId: null,
            OrderStatus.Open,
            paymentStatus: null,
            fulfillmentStatus: null,
            invoiced: null,
            today.AddDays(-7),
            today.AddDays(2),
            orderNumber: null,
            source: null,
            after,
            limit,
            TestContext.Current.CancellationToken);
    }

    private static OrderExportCursor CursorOf(IReadOnlyList<Order> batch) =>
        new(batch[^1].OrderDate, batch[^1].ConvertedAt, batch[^1].OrderNumber);

    // Directo en la base: lo que se prueba es la lectura, no la aprobación.
    private static async Task SetOrderStatusAsync(QepApiFactory factory, OrderId orderId, OrderStatus status)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var updated = await dbContext.Orders
            .Where(order => order.Id == orderId)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(order => order.Status, status),
                TestContext.Current.CancellationToken);
        Assert.Equal(1, updated);
    }

    // El desempate del keyset (D8) sobre el orden de pedidos, contra Postgres: tres pedidos con el
    // mismo instante de conversión, leídos de a uno hasta que no queda nada. Si el corte no mirara
    // el número, o lo comparara con <= en vez de <, el lote siguiente saltaría las otras dos o
    // repetiría la misma.
    [Fact]
    public async Task OrdersThatShareTheConversionInstantComeOutOnceEachByNumber()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        for (var converted = 0; converted < 3; converted++)
        {
            await CreateOrderAsync(client, factory, tenantId);
        }

        await TieConversionInstantAsync(factory, tenantId, DateTimeOffset.UtcNow.AddHours(-1));
        var expected = (await ReadPendingBatchAsync(factory, tenantId, after: null, limit: 100))
            .Select(row => row.OrderNumber)
            .OrderDescending(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(3, expected.Length);

        var read = new List<string>();
        OrderExportCursor? after = null;
        // Con tope: un corte con <= devolvería la misma fila para siempre.
        for (var batch = 0; batch < 10; batch++)
        {
            var rows = await ReadPendingBatchAsync(factory, tenantId, after, limit: 1);
            if (rows.Count == 0)
            {
                break;
            }

            read.Add(rows.Single().OrderNumber);
            after = CursorOf(rows);
        }

        Assert.Equal(expected, read);
    }

    // Las tres del tenant al mismo instante, directo en la base: la conversión pone la fecha sola.
    private static async Task TieConversionInstantAsync(QepApiFactory factory, Guid tenantId, DateTimeOffset convertedAt)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var updated = await dbContext.Orders
            .Where(order => order.TenantId == tenantId)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(order => order.ConvertedAt, convertedAt),
                TestContext.Current.CancellationToken);
        Assert.Equal(3, updated);
    }

    // Spec 2026-09-24, D9, de punta a punta: el código se carga por PUT .../profile en Tenancy, el
    // adaptador de Bootstrapper lo resuelve desde la membresía, y sale como número en "Cod.
    // Asesor", después de Email. Ninguna prueba unitaria ve ese cruce.
    [Fact]
    public async Task TheOrdersWorkbookCarriesTheAdvisorsCodeAfterEmail()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        // X-Permissions reemplaza el set por defecto del stub, así que los de Tenancy para leer el
        // roster y editar el perfil se piden explícitos.
        var (tenantId, _, client) = await RegisterTenantAsync(
            factory, [.. ManagerPermissions, "advisorship.read", "advisorship.manage"]);
        using var _ = client;
        await CreateOrderAsync(client, factory, tenantId);
        await SetOwnerAdvisorCodeAsync(client, tenantId, 7);

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}", content: null, TestContext.Current.CancellationToken);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(accepted);
        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(factory));

        var sheet = ExportWorkbookReader.Read(await factory.ObjectStorage.DownloadAsync(
            await ExportedFileKeyAsync(factory, accepted.JobId), TestContext.Current.CancellationToken));
        Assert.Equal("Cod. Asesor", sheet.Rows[0][19]);
        Assert.Equal("7", sheet.Rows[1][19]);
        Assert.True(sheet.NumericCells[1][19]);
    }

    // La asesora de CreateOrderAsync es el owner, la única membresía del tenant recién registrado.
    // La versión se lee del roster en vez de suponerla: If-Match tiene que llevar la vigente.
    private static async Task SetOwnerAdvisorCodeAsync(HttpClient client, Guid tenantId, int advisorCode)
    {
        var roster = await client.GetFromJsonAsync<MembershipRosterPayload>(
            $"/api/v1/tenants/{tenantId}/memberships", TestContext.Current.CancellationToken);
        var owner = Assert.Single(roster!.Items, item => item.IsOwner);
        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/v1/tenants/{tenantId}/memberships/{owner.Id}/profile")
        {
            Content = JsonContent.Create(new { displayName = "Laura Gómez", advisorCode })
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{owner.Version}\"");
        using var updated = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
    }

    // Spec 2026-09-24 (homologación de columnas), de punta a punta: el PUT del layout guarda el
    // jsonb, el worker lo lee en su propio scope, y la hoja sale con la fija primero, "Email"
    // renombrada segunda, EMPRESA ausente y el resto del catálogo detrás, en cada fila.
    [Fact]
    public async Task TheOrdersWorkbookFollowsTheTenantsLayoutAfterThePut()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        // X-Permissions reemplaza el set por defecto del stub: los de settings se piden explícitos.
        var (tenantId, _, client) = await RegisterTenantAsync(
            factory, [.. ManagerPermissions, "tenancy.settings.read", "tenancy.settings.update"]);
        using var _ = client;
        await CreateOrderAsync(client, factory, tenantId);
        await SaveOrdersExportLayoutAsync(client, tenantId);

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}", content: null, TestContext.Current.CancellationToken);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(accepted);
        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(factory));

        var sheet = ExportWorkbookReader.Read(await factory.ObjectStorage.DownloadAsync(
            await ExportedFileKeyAsync(factory, accepted.JobId), TestContext.Current.CancellationToken));
        var header = sheet.Rows[0];
        // 54 del catálogo + 1 fija − 12 ocultas: EMPRESA, que oculta el PUT, y "Ciudad Coordinadora"
        // (ajuste 2026-10-02), las cinco "Forma de pago N" (ajuste 2026-10-03), "Transportadora"
        // (ajuste 2026-10-05) y cuatro del flete (2026-10-17: sin IVA, IVA, modo y contraentrega), que
        // nacen ocultas y el PUT devuelve tal como las recibió del GET. "Total facturado" (ajuste
        // 2026-10-05), "Retencion" (ajuste 2026-10-06) y "Valor Flete" (2026-10-17) nacen visibles.
        Assert.Equal(43, header.Count);
        Assert.Equal("Tipo Doc", header[0]);
        Assert.Equal("Correo", header[1]);
        Assert.Equal("Cod. Producto", header[2]);
        Assert.Equal("Cantidad", header[3]);
        Assert.DoesNotContain("EMPRESA", header);
        Assert.DoesNotContain("Email", header);
        Assert.DoesNotContain("Ciudad Coordinadora", header);
        Assert.DoesNotContain("Forma de pago 1", header);
        // Desde la reorganización del 2026-10-28, «Cliente» y «Documento de identidad» van detrás.
        Assert.Equal("Total facturado", header[^5]);
        Assert.Equal("Retencion", header[^4]);
        Assert.Equal("Valor Flete", header[^3]);
        Assert.Equal(["Cliente", "Documento de identidad"], header.TakeLast(2));
        var row = sheet.Rows[1];
        Assert.Equal(header.Count, row.Count);
        Assert.Equal("FV", row[0]);
        Assert.Equal("compras@verde.co", row[1]);
        Assert.NotEqual(string.Empty, row[2]);
        Assert.True(sheet.NumericCells[1][3]);
        Assert.Equal(1m, decimal.Parse(row[3], CultureInfo.InvariantCulture));
    }

    // Ajuste 2026-10-02, de punta a punta: "Ciudad Coordinadora" sale sólo si el layout la prende,
    // con el nombre que Geography guarda para la ciudad del cliente, por el adaptador real. El
    // cliente del harness vive en la primera ciudad del primer departamento (EL ENCANTO,
    // AMAZONAS), que Coordinadora no lista: primero la celda sale vacía —y no con el nombre del
    // DANE, que sí sale en "Ciudad"—; después se le pone nombre en la base y el siguiente archivo
    // lo lleva.
    [Fact]
    public async Task TheCoordinadoraCityComesOutOnlyWhenTheLayoutShowsItWithTheNameGeographyKeeps()
    {
        // Host propio, fuera del pool: edita filas sembradas de geography.cities, y la limpieza del pool no las restaura.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (tenantId, _, client) = await RegisterTenantAsync(
            factory, [.. ManagerPermissions, "tenancy.settings.read", "tenancy.settings.update"]);
        using var _ = client;
        await CreateOrderAsync(client, factory, tenantId);
        var customerCityId = await EnsureCityIdAsync(client);

        var hidden = await ExportOrdersSheetAsync(client, factory, tenantId);
        Assert.DoesNotContain("Ciudad Coordinadora", hidden.Rows[0]);

        await ShowCoordinadoraCityAsync(client, tenantId);
        var withoutName = await ExportOrdersSheetAsync(client, factory, tenantId);
        var headers = withoutName.Rows[0].ToList();
        var column = headers.IndexOf("Ciudad Coordinadora");
        var ciudad = headers.IndexOf("Ciudad");
        // En su lugar del catálogo, detrás de "NIT Empresa": desde el ajuste 2026-10-05 detrás van
        // "Total facturado" y, desde el 2026-10-06, "Retencion".
        Assert.Equal(headers.IndexOf("NIT Empresa") + 1, column);
        Assert.NotEqual(string.Empty, withoutName.Rows[1][ciudad]);
        Assert.Equal(string.Empty, withoutName.Rows[1][column]);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var geography = scope.ServiceProvider.GetRequiredService<GeographyDbContext>();
            var city = await geography.Cities.SingleAsync(
                value => value.Id == new CityId(customerCityId), TestContext.Current.CancellationToken);
            Assert.Null(city.CoordinadoraName);
            city.SetCoordinadoraName("EL ENCANTO (AMAZ)");
            await geography.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var withName = await ExportOrdersSheetAsync(client, factory, tenantId);
        Assert.Equal("EL ENCANTO (AMAZ)", withName.Rows[1][column]);
    }

    private static async Task<ExportWorkbookSheet> ExportOrdersSheetAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId)
    {
        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}", content: null, TestContext.Current.CancellationToken);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(accepted);
        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(factory));
        return ExportWorkbookReader.Read(await factory.ObjectStorage.DownloadAsync(
            await ExportedFileKeyAsync(factory, accepted.JobId), TestContext.Current.CancellationToken));
    }

    // Spec 2026-12-05 §7 (CA-11, D-10): la IP del navegador no entra al Excel. El catálogo de columnas no la conoce —ni visible
    // ni oculta— y el archivo de un pedido con IP no la contiene. Sumarla es una decisión del owner, no una columna más.
    [Fact]
    public async Task TheBrowserIpNeverComesOutInTheOrdersWorkbook()
    {
        const string browserIp = "203.0.113.77";
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var advisorId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().CreateAsync(
                new ExternalOrderDraft(
                    tenantId, OrderSource.Shopify, "#7001", clientId, advisorId, null, null, null,
                    new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                    [new ExternalOrderLine(productId, productId, 1m, 11_900m, 0m, 19)],
                    OrderPaymentStatus.PaymentPending, DateTimeOffset.UtcNow,
                    ExternalKey: "shop-1:7001", BrowserIp: browserIp),
                TestContext.Current.CancellationToken);
        }

        var sheet = await ExportOrdersSheetAsync(client, factory, tenantId);

        Assert.DoesNotContain(
            OrdersExportColumnCatalog.Columns,
            column => column.Key.Contains("browser", StringComparison.Ordinal)
                || column.Key.Split('_').Contains("ip")
                || column.DefaultHeader.Split(' ', '_', '.').Contains("IP", StringComparer.OrdinalIgnoreCase));
        Assert.Equal(2, sheet.Rows.Count);
        Assert.All(sheet.Rows, row => Assert.DoesNotContain(row, cell => cell.Contains(browserIp, StringComparison.Ordinal)));
    }

    // Ajuste 2026-10-05, de punta a punta: "Total facturado" sale por defecto, con el Total de la
    // cotización tal como lo lee la base —lo mismo que muestra el detalle del pedido—, como número.
    // Penúltima desde el ajuste 2026-10-06: "Retencion" va detrás.
    [Fact]
    public async Task TheOrderTotalComesOutLastAsTheQuotationsTotal()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);

        var sheet = await ExportOrdersSheetAsync(client, factory, tenantId);

        var headers = sheet.Rows[0].ToList();
        var column = headers.IndexOf("Total facturado");
        Assert.Equal(headers.Count - 5, column); // Detrás van "Retencion", "Valor Flete", "Cliente" y "Documento de identidad".
        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(tenantId)}/{order.Id}", TestContext.Current.CancellationToken);
        Assert.True(detail!.Order.Total > 0m);
        Assert.Equal(detail.Order.Total, decimal.Parse(sheet.Rows[1][column], CultureInfo.InvariantCulture));
        Assert.True(sheet.NumericCells[1][column]);
    }

    // Ajuste 2026-10-06, de punta a punta: "Retencion" sale por defecto, antes de "Valor Flete", con la retención
    // de la cotización tal como la lee la base —lo mismo que muestra el detalle del pedido—, como
    // número. Con ella y "Total facturado" el ERP cuadra lo facturado contra lo que se cobra.
    [Fact]
    public async Task TheRetentionComesOutLastAsTheQuotationsRetentionAmount()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId, withRetention: true);

        var sheet = await ExportOrdersSheetAsync(client, factory, tenantId);

        var headers = sheet.Rows[0].ToList();
        var column = headers.IndexOf("Retencion");
        Assert.Equal(headers.Count - 4, column); // Detrás van "Valor Flete", "Cliente" y "Documento de identidad".
        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(tenantId)}/{order.Id}", TestContext.Current.CancellationToken);
        Assert.True(detail!.Order.RetentionAmount > 0m);
        Assert.Equal(detail.Order.RetentionAmount, decimal.Parse(sheet.Rows[1][column], CultureInfo.InvariantCulture));
        Assert.True(sheet.NumericCells[1][column]);
    }

    // Spec 2026-10-17 flete §7: un pedido con transportadora y envío cobrado sale con "Transportadora" y
    // "Valor Flete" leídos de la base, no de la cotización.
    [Fact]
    public async Task AChargedFreightComesOutWithTheCarrierAndTheFreightValue()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
            var stored = await dbContext.Orders.SingleAsync(row => row.TenantId == tenantId, TestContext.Current.CancellationToken);
            stored.SetShipping(
                new ShippingDetails(null, "Servientrega", FreightChargeMode.Charged, 15_000m, 19),
                stored.AdvisorId,
                DateTimeOffset.UtcNow);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var sheet = await ExportOrdersSheetAsync(client, factory, tenantId);

        var headers = sheet.Rows[0].ToList();
        Assert.Equal("Valor Flete", headers[^3]);
        Assert.Equal(15_000m, decimal.Parse(sheet.Rows[1][^3], CultureInfo.InvariantCulture));
        Assert.True(sheet.NumericCells[1][^3]);
    }

    // El GET trae "coordinadora_city" oculta, al final; el PUT la devuelve visible y en su lugar.
    private static async Task ShowCoordinadoraCityAsync(HttpClient client, Guid tenantId)
    {
        var url = $"/api/v1/tenants/{tenantId}/orders-export-layout";
        var current = await client.GetFromJsonAsync<OrdersExportLayoutPayload>(url, TestContext.Current.CancellationToken);
        Assert.NotNull(current);
        var columns = current.Columns.ToList();
        var coordinadora = columns.Single(column => column.Key == "coordinadora_city");
        Assert.False(coordinadora.Visible);
        columns[columns.IndexOf(coordinadora)] = coordinadora with { Visible = true };

        using var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = JsonContent.Create(new { columns }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{current.Version}\"");
        using var saved = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    // Ajuste 2026-09-25, de punta a punta: el layout de la semilla (la hoja MIGRACION 1 del ERP del
    // tenant) produce exactamente sus 47 encabezados, con la fecha del pedido repetida bajo FECHA,
    // Bloq/act y Vencimiento, y las fijas con su texto en cada fila.
    [Fact]
    public async Task TheSeededLayoutProducesTheErpImportSheet()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var today = TodayInBogota();
        var taxRateId = await CreateTaxRateAsync(client, tenantId, "IVA 19", 19);
        var order = await CreateOrderAsync(
            client, factory, tenantId, identificationNumber: "900.555.123-4", taxRateId: taxRateId);
        await AddProofAsync(client, factory, tenantId, order.Id);
        await AddProofAsync(client, factory, tenantId, order.Id);
        await factory.Services.SeedOrdersExportLayoutAsync(tenantId, TestContext.Current.CancellationToken);

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}", content: null, TestContext.Current.CancellationToken);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(accepted);
        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(factory));

        var sheet = ExportWorkbookReader.Read(await factory.ObjectStorage.DownloadAsync(
            await ExportedFileKeyAsync(factory, accepted.JobId), TestContext.Current.CancellationToken));
        // Spec 2026-10-05, D7 y D8: la hoja ya sale con el nombre que busca el importador.
        Assert.Equal("MIGRACION 1", sheet.Name);
        Assert.Equal(QuotationsSeedTests.SeededLayoutHeaders, sheet.Rows[0]);
        var row = sheet.Rows[1];
        Assert.Equal(QuotationsSeedTests.SeededLayoutHeaders.Length, row.Count);
        Assert.Equal("QEP Comercial S.A.S.", row[0]);
        Assert.Equal(["FV", "PM", string.Empty], row.Skip(1).Take(3));
        Assert.Contains(row[4], new[] { Iso(today), Iso(today.AddDays(1)) });
        Assert.Equal(row[4], row[9]);
        Assert.Equal(row[4], row[26]);
        Assert.Equal("Verde Esencial S.A.S.", row[6]);
        // "Forma de pago 1" y "Forma de pago 2" (ajuste 2026-09-26): el banco y el número de cuenta de
        // CreateCompanyWithBankAccountAsync —siempre Bancolombia, número al azar— con un espacio. Las
        // dos llenas porque el pedido tiene dos comprobantes (ajuste 2026-10-03).
        Assert.Matches(@"^Bancolombia \S+$", row[10]);
        Assert.Equal(row[10], row[12]);
        // Dos comprobantes de AddProofAsync, de 5.000 cada uno: uno por "V. Consignacion N" y el
        // total en "V. Consignacion (P7)" (ajuste 2026-09-26), como número.
        Assert.Equal(5_000m, decimal.Parse(row[11], CultureInfo.InvariantCulture));
        Assert.Equal(5_000m, decimal.Parse(row[13], CultureInfo.InvariantCulture));
        Assert.Equal("V. Consignacion (P7)", sheet.Rows[0][36]);
        Assert.Equal(10_000m, decimal.Parse(row[36], CultureInfo.InvariantCulture));
        Assert.True(sheet.NumericCells[1][36]);
        Assert.Equal("Coordinadora", row[30]);
        // "Ciudad (P4)" (ajuste 2026-10-02): la ciudad como la escribe Coordinadora, nunca la del
        // DANE. El cliente del harness vive en EL ENCANTO (AMAZONAS), que Coordinadora no lista: la
        // celda sale vacía, no "EL ENCANTO".
        var ciudadP4 = sheet.Rows[0].ToList().IndexOf("Ciudad (P4)");
        Assert.Equal(32, ciudadP4);
        Assert.Equal(string.Empty, row[ciudadP4]);
        // "Documento (P5)" (ajuste 2026-09-26): el documento de identidad del cliente tal como lo
        // escribió en su ficha —Customers sólo lo recorta—, no el CUC.
        Assert.Equal("Documento (P5)", sheet.Rows[0][34]);
        Assert.Equal("900.555.123-4", row[34]);
        // "Nit" (ajuste 2026-09-26): el NIT de la empresa por la que se factura la cotización —la
        // misma de "EMPRESA"—, ya no un NIT escrito a mano. El de CreateCompanyWithBankAccountAsync
        // trae puntos y dígito de verificación, así que sale como texto.
        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(tenantId)}/{order.Id}", TestContext.Current.CancellationToken);
        // Ajuste 2026-10-03: "Valor Unit" es el precio por unidad con el descuento aplicado y sin
        // IVA —la base sin IVA de la línea entre la cantidad—, no el precio de catálogo con IVA.
        var line = Assert.Single(detail!.Items);
        Assert.Equal("Valor Unit", sheet.Rows[0][20]);
        Assert.Equal(
            Math.Round(line.Subtotal / line.Quantity, 2, MidpointRounding.AwayFromZero),
            decimal.Parse(row[20], CultureInfo.InvariantCulture));
        Assert.NotEqual(line.UnitPrice, decimal.Parse(row[20], CultureInfo.InvariantCulture));
        Assert.True(sheet.NumericCells[1][20]);
        Assert.Equal("Nit", sheet.Rows[0][46]);
        // El NIT guardado ("901.463.203-2") sale sin puntos ni espacios, con el guion y el dígito
        // de verificación (D11), y por eso como texto.
        var erpTaxId = detail.BillingAccount!.CompanyTaxId!.Replace(".", string.Empty).Replace(" ", string.Empty);
        Assert.Equal(erpTaxId, row[46]);
        Assert.False(sheet.NumericCells[1][46]);
        // Ajuste 2026-09-26: "IVA" es la tasa de la línea como fracción, y número —un Excel en
        // es-CO la muestra "0,19"—. Las fijas numéricas también salen como número; "FV" es fija de
        // texto, y Transportadora (carrier) sale de texto también.
        Assert.Equal("IVA", sheet.Rows[0][21]);
        Assert.Equal(0.19m, decimal.Parse(row[21], CultureInfo.InvariantCulture));
        Assert.True(sheet.NumericCells[1][21]);
        Assert.Equal("Tercero Externo", sheet.Rows[0][5]);
        Assert.Equal("9999", row[5]);
        Assert.True(sheet.NumericCells[1][5]);
        Assert.Equal("Verificado", sheet.Rows[0][14]);
        Assert.Equal("-1", row[14]);
        Assert.True(sheet.NumericCells[1][14]);
        Assert.False(sheet.NumericCells[1][1]);
        Assert.False(sheet.NumericCells[1][30]);
    }

    // D-R8 (spec 2026-10-23): la hoja del ERP es un contrato con el importador, no un documento para
    // una persona. Con el tenant en MM/dd/yyyy y 1,234.56 las fechas siguen en ISO y el total sigue
    // siendo número en cultura invariante.
    [Fact]
    public async Task TheErpSheetIgnoresTheTenantRegionalFormat()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        await AddProofAsync(client, factory, tenantId, order.Id);
        await AddProofAsync(client, factory, tenantId, order.Id);
        await factory.Services.SeedOrdersExportLayoutAsync(tenantId, TestContext.Current.CancellationToken);
        await SetTenantRegionalFormatAsync(factory, tenantId, "MM/dd/yyyy", "1,234.56");

        var sheet = await ExportOrdersSheetAsync(client, factory, tenantId);

        var row = sheet.Rows[1];
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", row[4]);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", row[9]);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", row[26]);
        Assert.Equal(10_000m, decimal.Parse(row[36], CultureInfo.InvariantCulture));
        Assert.True(sheet.NumericCells[1][36]);
    }

    // Ajuste 2026-10-03, de punta a punta: con el layout de la semilla, un pedido con un solo
    // comprobante deja vacía "Forma de pago 2", igual que "V. Consignacion 2". Antes las dos
    // formas de pago leían "bank_account", que es del pedido, y la 2 salía llena.
    [Fact]
    public async Task TheSeededLayoutLeavesFormaDePagoTwoEmptyWithASingleProof()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        await AddProofAsync(client, factory, tenantId, order.Id);
        await factory.Services.SeedOrdersExportLayoutAsync(tenantId, TestContext.Current.CancellationToken);

        var sheet = await ExportOrdersSheetAsync(client, factory, tenantId);

        var headers = sheet.Rows[0].ToList();
        var row = sheet.Rows[1];
        Assert.Matches(@"^Bancolombia \S+$", row[headers.IndexOf("Forma de pago 1")]);
        Assert.Equal(5_000m, decimal.Parse(row[headers.IndexOf("V. Consignacion 1")], CultureInfo.InvariantCulture));
        Assert.Equal(string.Empty, row[headers.IndexOf("Forma de pago 2")]);
        Assert.Equal(string.Empty, row[headers.IndexOf("V. Consignacion 2")]);
    }

    // Spec 2026-11-17 §4.2: un pedido de una empresa sin cuenta deja vacías las formas de pago aunque tenga comprobante; el
    // ERP no recibe una cuenta que no existe.
    [Fact]
    public async Task AnOrderWithoutBankAccountLeavesThePaymentMethodCellsEmpty()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        await AddProofAsync(client, factory, tenantId, order.Id);
        await ExecuteSqlAsync(
            factory,
            $"UPDATE quotations.orders SET billing_bank_name = NULL, billing_account_number = NULL WHERE id = '{order.Id}'");
        await factory.Services.SeedOrdersExportLayoutAsync(tenantId, TestContext.Current.CancellationToken);

        var sheet = await ExportOrdersSheetAsync(client, factory, tenantId);

        var headers = sheet.Rows[0].ToList();
        var row = sheet.Rows[1];
        Assert.Equal(string.Empty, row[headers.IndexOf("Forma de pago 1")]);
        Assert.Equal(5_000m, decimal.Parse(row[headers.IndexOf("V. Consignacion 1")], CultureInfo.InvariantCulture));
    }

    // Spec 2026-10-05 (recoger en tienda), de punta a punta: con el layout de la semilla,
    // "Transportadora (P2)" sale "Recoger en tienda" en el pedido cuya cotización es de recogida y
    // "Coordinadora" en el otro, en el mismo archivo (Review Focus 2). Aparte de
    // TheSeededLayoutProducesTheErpImportSheet porque ésa está roja desde 6f8aa75 por el formato del
    // NIT, y una regresión de esta columna quedaría escondida detrás de esa falla.
    [Fact]
    public async Task TheSeededLayoutSaysRecogerEnTiendaOnlyForTheStorePickupOrder()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var delivered = await CreateOrderAsync(client, factory, tenantId);
        var pickedUp = await CreateOrderAsync(client, factory, tenantId, isStorePickup: true);
        await factory.Services.SeedOrdersExportLayoutAsync(tenantId, TestContext.Current.CancellationToken);

        var sheet = await ExportOrdersSheetAsync(client, factory, tenantId);

        var headers = sheet.Rows[0].ToList();
        var carrier = headers.IndexOf("Transportadora (P2)");
        var orderNumber = headers.IndexOf("Pedido (P6)");
        Assert.Equal(30, carrier);
        Assert.Equal(
            new Dictionary<string, string>
            {
                [delivered.OrderNumber] = "Coordinadora",
                [pickedUp.OrderNumber] = "Recoger en tienda",
            },
            sheet.Rows.Skip(1).ToDictionary(row => row[orderNumber], row => row[carrier]));
        // Texto, como lo era la fija: el ERP no lo suma.
        Assert.All(
            Enumerable.Range(1, sheet.Rows.Count - 1),
            index => Assert.False(sheet.NumericCells[index][carrier]));
    }

    /// <summary>El layout de la prueba: una fija "Tipo Doc" = "FV" primero, "Email" renombrada
    /// "Correo" segunda, EMPRESA oculta, el resto del catálogo en su orden. La versión se lee del
    /// GET y no se supone: If-Match tiene que llevar la vigente.</summary>
    private static async Task SaveOrdersExportLayoutAsync(HttpClient client, Guid tenantId)
    {
        var url = $"/api/v1/tenants/{tenantId}/orders-export-layout";
        var current = await client.GetFromJsonAsync<OrdersExportLayoutPayload>(url, TestContext.Current.CancellationToken);
        Assert.NotNull(current);
        var columns = current.Columns.ToList();
        var email = columns.Single(column => column.Key == "email");
        columns.Remove(email);
        columns.Insert(0, email with { Header = "Correo" });
        columns.Insert(0, new OrdersExportColumnPayload("Fixed", null, "Tipo Doc", "FV", true));
        var company = columns.Single(column => column.Key == "company");
        columns[columns.IndexOf(company)] = company with { Visible = false };

        using var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = JsonContent.Create(new { columns }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{current.Version}\"");
        using var saved = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("\"2\"", saved.Headers.ETag?.Tag);
    }

    // De punta a punta (ajuste 2026-09-20): dos comprobantes de un mismo pedido llenan "Fecha Pago
    // 1" y "Fecha Pago 2" en el orden en que se subieron, y las tres columnas restantes quedan
    // vacías. Desde el 2026-09-24 también llenan "V. Comprobante N" y "URL Comprobante N", al final
    // de la hoja, en el mismo orden.
    [Fact]
    public async Task TheOrdersWorkbookFillsAPaymentDatePerProofInUploadOrder()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderWithProofsAsync(client, factory, tenantId, proofCount: 1);
        var withSecond = await AddProofAsync(client, factory, tenantId, order.Id);

        var response = await client.PostAsync(
            $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}", content: null, TestContext.Current.CancellationToken);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(accepted);
        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(factory));

        var sheet = ExportWorkbookReader.Read(await factory.ObjectStorage.DownloadAsync(
            await ExportedFileKeyAsync(factory, accepted.JobId), TestContext.Current.CancellationToken));
        Assert.Equal(
            ["Fecha Pago 1", "Fecha Pago 2", "Fecha Pago 3", "Fecha Pago 4", "Fecha Pago 5"],
            sheet.Rows[0].Skip(7).Take(5));
        var row = sheet.Rows[1];
        Assert.Equal(order.OrderNumber, row[14]);
        Assert.NotEqual(string.Empty, row[7]);
        Assert.NotEqual(string.Empty, row[8]);
        Assert.Equal([string.Empty, string.Empty, string.Empty], row.Skip(9).Take(3));
        // El segundo comprobante se subió después: su fecha no puede ser anterior a la del
        // primero. Comparables como texto porque el formato es "yyyy-MM-dd HH:mm".
        Assert.True(string.CompareOrdinal(row[7], row[8]) <= 0);
        Assert.NotEmpty(withSecond.PaymentProofs);
        // 2026-09-24: el monto de cada comprobante, en el mismo orden, como número. Con los enlaces
        // públicos apagados (el default de la factoría) los dos dicen «Sin enlace».
        Assert.Equal(
            ["V. Comprobante 1", "URL Comprobante 1", "V. Comprobante 2", "URL Comprobante 2"],
            sheet.Rows[0].Skip(22).Take(4));
        Assert.Equal(10_000m, decimal.Parse(row[22], CultureInfo.InvariantCulture));
        Assert.True(sheet.NumericCells[1][22]);
        Assert.Equal(OrdersExportProcessor.PrivateProofText, row[23]);
        Assert.Equal(5_000m, decimal.Parse(row[24], CultureInfo.InvariantCulture));
        Assert.Equal(OrdersExportProcessor.PrivateProofText, row[25]);
        Assert.All(row.Skip(26).Take(6), cell => Assert.Equal(string.Empty, cell));
    }

    // E6 contra Postgres: una sola lectura por lote, por pedido y en el orden de las columnas —fecha de
    // subida, y el id como desempate entre los que llegaron en el mismo request—, y sólo del tenant: la
    // tabla de comprobantes no tiene tenant y el filtro va por el join con `orders`. Un pedido sin
    // comprobantes no aparece.
    [Fact]
    public async Task PaymentProofsForTheExportComeInUploadOrderAndOnlyFromTheTenant()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        var (otherTenantId, _, otherClient) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        using var __ = otherClient;
        var order = await CreateOrderWithProofsAsync(client, factory, tenantId, proofCount: 2);
        var withThird = await AddProofAsync(client, factory, tenantId, order.Id);
        var withoutProofs = await CreateOrderAsync(client, factory, tenantId);
        var otherOrder = await CreateOrderWithProofsAsync(otherClient, factory, otherTenantId, proofCount: 1);

        await using var scope = factory.Services.CreateAsyncScope();
        var proofs = await scope.ServiceProvider.GetRequiredService<IOrderRepository>()
            .ListPaymentProofsForExportAsync(
                tenantId,
                [new OrderId(order.Id), new OrderId(withoutProofs.Id), new OrderId(otherOrder.Id)],
                TestContext.Current.CancellationToken);

        var read = Assert.Single(proofs);
        Assert.Equal(new OrderId(order.Id), read.Key);
        // Los dos de la conversión comparten la fecha de subida: los ordena el id, que Postgres
        // compara como el texto canónico del uuid.
        var sameRequest = order.PaymentProofs
            .Select(proof => proof.Id)
            .OrderBy(id => id.ToString("D", CultureInfo.InvariantCulture), StringComparer.Ordinal);
        var added = Assert.Single(
            withThird.PaymentProofs, proof => order.PaymentProofs.All(existing => existing.Id != proof.Id)).Id;
        Assert.Equal(sameRequest.Append(added), read.Value.Select(proof => proof.Id.Value));
    }

    /// <summary>Un pedido convertido hoy con <paramref name="proofCount"/> comprobantes (pago
    /// parcial), en un mismo request: comparten la fecha de subida.</summary>
    private static async Task<OrderResponse> CreateOrderWithProofsAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId, int proofCount)
    {
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, customerId, productId);
        var proofs = new List<OrderPaymentProofRequest>();
        for (var index = 0; index < proofCount; index++)
        {
            proofs.Add(new OrderPaymentProofRequest(
                await CreateAvailablePaymentProofFileAsync(client, factory, tenantId), 10_000m));
        }

        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/order",
            new ConvertQuotationToOrderRequest(null, proofs),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var order = await response.Content.ReadConvertedOrderAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(order);
        return order;
    }

    /// <summary>Suma un comprobante a un pedido pendiente: su fecha de subida es posterior a la de
    /// los que ya tenía.</summary>
    private static async Task<OrderResponse> AddProofAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId, Guid orderId)
    {
        var fileId = await CreateAvailablePaymentProofFileAsync(client, factory, tenantId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/orders/{orderId}/proofs",
            new AddOrderPaymentProofsRequest(
                [new OrderPaymentProofRequest(fileId, 5_000m)]),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var order = await response.Content.ReadFromJsonAsync<OrderResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(order);
        return order;
    }

    private sealed record AcceptedDto(Guid JobId, DateTimeOffset RequestedAt);

    private sealed record ProblemDto(string? Code, Dictionary<string, string[]>? Errors);

    private sealed record MembershipRosterPayload(IReadOnlyList<MembershipRosterRowPayload> Items);

    private sealed record MembershipRosterRowPayload(Guid Id, long Version, bool IsOwner);

    private sealed record OrdersExportLayoutPayload(IReadOnlyList<OrdersExportColumnPayload> Columns, long Version);

    // Sólo lo que el PUT lee; el GET trae además defaultHeader/defaultPosition/defaultVisible, que acá
    // no importan.
    private sealed record OrdersExportColumnPayload(string Kind, string? Key, string Header, string? Value, bool Visible);
}
