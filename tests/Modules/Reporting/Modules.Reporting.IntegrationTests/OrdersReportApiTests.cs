using Npgsql;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Modules.Quotations.Application;
using static Modules.Reporting.IntegrationTests.ReportingApiHarness;

namespace Modules.Reporting.IntegrationTests;

/// <summary>
/// Reporte 1: pedidos convertidos.
///
/// La siembra pasa por los endpoints reales de Customers, Catalog y Quotations, no por SQL: el
/// reporte cruza cuatro modulos, y una fila insertada a mano probaria la consulta pero no que el
/// pedido que el sistema produce tenga los datos que el reporte espera encontrar.
/// </summary>
public sealed class OrdersReportApiTests
{
    [Fact]
    public async Task ListReturnsTheConvertedOrderWithItsQuotationAdvisorAndClient()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, ManagerPermissions);
        using var client = tenant.Client;
        var customer = await CreateActiveCustomerAsync(client, tenant.TenantId);
        var productId = await CreateProductAsync(client, tenant.TenantId);
        var quotation = await CreateSentQuotationAsync(
            client, factory, tenant.TenantId, customer.Id, productId);
        var order = await ConvertToOrderAsync(client, factory, tenant.TenantId, quotation);

        var response = await client.GetAsync(
            $"{ReportsUrl(tenant.TenantId)}/orders", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(page);
        Assert.Equal(1, page.Total);
        Assert.Equal(1, page.Page);
        Assert.Equal(50, page.PageSize);

        var item = Assert.Single(page.Items);
        Assert.Equal(order.Id, item.OrderId);
        Assert.Equal(order.OrderNumber, item.OrderNumber);
        Assert.Equal(quotation.Id, item.QuotationId);
        Assert.Equal(quotation.QuotationNumber, item.QuotationNumber);
        // Todo pedido nace Open y el pago lo calcula el sistema (spec 2026-11-10): con un comprobante
        // por el total queda «Por verificar» hasta que otro rol lo marque pagado.
        Assert.Equal("Open", item.Status);
        Assert.Equal("PendingVerification", item.PaymentStatus);
        Assert.Equal(customer.Id, item.ClientId);
        Assert.Equal(customer.Cuc, item.ClientCuc);
        Assert.Equal("Verde Esencial S.A.S.", item.ClientName);
        // advisorName es el email: el nombre de la membresia llega al PDF y al listado de
        // cotizaciones, no a los reportes (spec 2026-09-11, D1). Ver la seccion del contrato al
        // respecto.
        Assert.Equal(tenant.OwnerEmail, item.AdvisorName);
        Assert.Equal("COP", item.Currency);
        Assert.Equal(quotation.Subtotal, item.Subtotal);
        Assert.Equal(quotation.TaxAmount, item.TaxAmount);
        Assert.Equal(quotation.Total, item.Total);
    }

    /// <summary>
    /// Spec 2026-12-08: el listado deja fuera un pedido cancelado, igual que
    /// <c>OrdersReportSummaryApiTests.SummaryLeavesOutACancelledOrder</c> en el resumen, para que la
    /// tabla y las cards cuenten lo mismo.
    /// </summary>
    [Fact]
    public async Task ListLeavesOutACancelledOrder()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(
            factory, [.. ManagerPermissions, OrdersPermissions.OrderCancel]);
        using var client = tenant.Client;
        var customer = await CreateActiveCustomerAsync(client, tenant.TenantId);
        var productId = await CreateProductAsync(client, tenant.TenantId);
        var quotation = await CreateSentQuotationAsync(
            client, factory, tenant.TenantId, customer.Id, productId);
        var kept = await ConvertToOrderAsync(client, factory, tenant.TenantId, quotation);
        var otherQuotation = await CreateSentQuotationAsync(
            client, factory, tenant.TenantId, customer.Id, productId);
        var cancelled = await ConvertToOrderAsync(client, factory, tenant.TenantId, otherQuotation);
        (await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.TenantId}/orders/{cancelled.Id}/cancel",
            new CancelOrderRequest("El cliente desistió"),
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var page = await client.GetFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            $"{ReportsUrl(tenant.TenantId)}/orders", TestContext.Current.CancellationToken);

        Assert.NotNull(page);
        Assert.Equal(1, page.Total);
        Assert.Equal(kept.Id, Assert.Single(page.Items).OrderId);
        Assert.DoesNotContain(page.Items, item => item.Status == "Cancelled");
    }

    // Tarjeta 606: un pedido eliminado no sale en el listado ni suma en el resumen. El pedido nace con comprobante, que la API no
    // deja eliminar, así que la marca se pone por SQL.
    [Fact]
    public async Task ADeletedOrderIsNotReported()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, ManagerPermissions);
        using var client = tenant.Client;
        var customer = await CreateActiveCustomerAsync(client, tenant.TenantId);
        var productId = await CreateProductAsync(client, tenant.TenantId);
        var quotation = await CreateSentQuotationAsync(
            client, factory, tenant.TenantId, customer.Id, productId);
        var kept = await ConvertToOrderAsync(client, factory, tenant.TenantId, quotation);
        var otherQuotation = await CreateSentQuotationAsync(
            client, factory, tenant.TenantId, customer.Id, productId);
        var gone = await ConvertToOrderAsync(client, factory, tenant.TenantId, otherQuotation);
        await using (var connection = new NpgsqlConnection(database.GetConnectionString()))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand(
                "UPDATE quotations.orders SET deleted_at = now() WHERE id = @id", connection);
            command.Parameters.AddWithValue("id", gone.Id);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
        }

        var page = await client.GetFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            $"{ReportsUrl(tenant.TenantId)}/orders", TestContext.Current.CancellationToken);
        var summary = await client.GetFromJsonAsync<OrdersReportSummary>(
            $"{ReportsUrl(tenant.TenantId)}/orders/summary", TestContext.Current.CancellationToken);

        Assert.Equal(1, page!.Total);
        Assert.Equal(kept.Id, Assert.Single(page.Items).OrderId);
        Assert.Equal(1, summary!.OrderCount);
        Assert.Equal([new MoneyAmount("COP", quotation.Total)], summary.Totals);
    }

    [Fact]
    public async Task ListReturnsAnEmptyPageWhenTheTenantHasNoOrders()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, ManagerPermissions);
        using var client = tenant.Client;

        var response = await client.GetAsync(
            $"{ReportsUrl(tenant.TenantId)}/orders", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(page);
        Assert.Empty(page.Items);
        Assert.Equal(0, page.Total);
    }

    /// <summary>403 y no 404: un 404 confirmaria que el tenant de la ruta existe.</summary>
    [Fact]
    public async Task ListRejectsAnotherTenantsReport()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, ManagerPermissions);
        using var client = tenant.Client;
        var otherTenantId = Guid.CreateVersion7();

        var response = await client.GetAsync(
            $"{ReportsUrl(otherTenantId)}/orders", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDto>(
            TestContext.Current.CancellationToken);
        Assert.Equal("authorization.denied", problem?.Code);
    }

    /// <summary>El 403 tiene que venir del permiso de reporting que falta, no de otro: por eso el
    /// cliente lleva todos los de siembra y ninguno de los cuatro de Reporting.</summary>
    [Fact]
    public async Task ListRejectsACallerWithoutTheReportingPermission()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, SeedOnlyPermissions);
        using var client = tenant.Client;

        var response = await client.GetAsync(
            $"{ReportsUrl(tenant.TenantId)}/orders", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ListRejectsAPaymentStatusThatDoesNotExist()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, ManagerPermissions);
        using var client = tenant.Client;

        var response = await client.GetAsync(
            $"{ReportsUrl(tenant.TenantId)}/orders?paymentStatus=Refunded",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDto>(
            TestContext.Current.CancellationToken);
        Assert.Equal("validation.failed", problem?.Code);
    }

    [Fact]
    public async Task ListFiltersByPaymentStatus()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, ManagerPermissions);
        using var client = tenant.Client;
        var customer = await CreateActiveCustomerAsync(client, tenant.TenantId);
        var productId = await CreateProductAsync(client, tenant.TenantId);
        var quotation = await CreateSentQuotationAsync(
            client, factory, tenant.TenantId, customer.Id, productId);
        await ConvertToOrderAsync(client, factory, tenant.TenantId, quotation);

        var matching = await client.GetFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            $"{ReportsUrl(tenant.TenantId)}/orders?paymentStatus=PendingVerification",
            TestContext.Current.CancellationToken);
        var other = await client.GetFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            $"{ReportsUrl(tenant.TenantId)}/orders?paymentStatus=PaymentPending",
            TestContext.Current.CancellationToken);

        Assert.Equal(1, matching?.Total);
        Assert.Equal(0, other?.Total);
    }

    // Spec 2026-09-17, punto 4: "hasta el 31" es el 31 del tenant. El pedido convertido el 31 a las
    // 23:00 de Bogotá —ya 2027 en UTC— está en el reporte de diciembre y no en el de enero.
    [Fact]
    public async Task TheDateRangeIsCutAtTheTenantsLocalMidnight()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        var tenant = await RegisterTenantAsync(factory, ManagerPermissions);
        using var client = tenant.Client;
        var customer = await CreateActiveCustomerAsync(client, tenant.TenantId);
        var productId = await CreateProductAsync(client, tenant.TenantId);
        var quotation = await CreateSentQuotationAsync(
            client, factory, tenant.TenantId, customer.Id, productId);
        var order = await ConvertToOrderAsync(client, factory, tenant.TenantId, quotation);

        var december = await client.GetFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            $"{ReportsUrl(tenant.TenantId)}/orders?from=2026-12-01&to=2026-12-31",
            TestContext.Current.CancellationToken);
        var january = await client.GetFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            $"{ReportsUrl(tenant.TenantId)}/orders?from=2027-01-01&to=2027-01-31",
            TestContext.Current.CancellationToken);

        Assert.NotNull(december);
        Assert.Equal(order.Id, Assert.Single(december.Items).OrderId);
        Assert.NotNull(january);
        Assert.Empty(january.Items);
    }

    /// <summary>
    /// Las cuatro exportaciones a Excel se retiraron: su único consumidor, <c>qep-frontend</c>,
    /// quitó la función (<c>99771b9</c>), y armaban el libro entero en memoria dentro de la
    /// petición. El llamador tiene los cuatro permisos de Reporting y un rango válido de un año,
    /// así que un 404 sólo puede venir de que la ruta ya no existe.
    /// </summary>
    [Fact]
    public async Task ExportRoutesNoLongerExist()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, ManagerPermissions);
        using var client = tenant.Client;
        var to = TodayInBogota();
        var range =
            $"from={to.AddYears(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            + $"&to={to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        string[] reports = ["orders", "quotations", "price-changes", "customers"];

        var answered = new List<string>();
        foreach (var report in reports)
        {
            var response = await client.GetAsync(
                $"{ReportsUrl(tenant.TenantId)}/{report}/export?{range}",
                TestContext.Current.CancellationToken);
            answered.Add($"{report}: {(int)response.StatusCode}");
        }

        Assert.Equal(reports.Select(report => $"{report}: 404"), answered);
    }

    // Spec 2026-10-15: el reporte lee del pedido, así que uno manual entra con su origen y sin cotización.
    [Fact]
    public async Task TheReportListsAManualOrderWithoutQuotation()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, ManagerPermissions);
        using var client = tenant.Client;
        var order = await CreateManualOrderAsync(client, tenant.TenantId);

        var page = await client.GetFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            $"{ReportsUrl(tenant.TenantId)}/orders", TestContext.Current.CancellationToken);

        var row = Assert.Single(page!.Items, item => item.OrderNumber == order.OrderNumber);
        Assert.Equal(("Manual", (Guid?)null, (string?)null), (row.Source, row.QuotationId, row.QuotationNumber));
        Assert.Equal((order.Subtotal, order.TaxAmount, order.Total), (row.Subtotal, row.TaxAmount, row.Total));
        Assert.True(row.Total > 0);
    }

    [Fact]
    public async Task ListFiltersBySource()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, ManagerPermissions);
        using var client = tenant.Client;
        var customer = await CreateActiveCustomerAsync(client, tenant.TenantId);
        var productId = await CreateProductAsync(client, tenant.TenantId);
        var quotation = await CreateSentQuotationAsync(
            client, factory, tenant.TenantId, customer.Id, productId);
        var order = await ConvertToOrderAsync(client, factory, tenant.TenantId, quotation);
        await CreateManualOrderAsync(client, tenant.TenantId);

        var page = await client.GetFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            $"{ReportsUrl(tenant.TenantId)}/orders?source=Quotation", TestContext.Current.CancellationToken);

        Assert.NotNull(page);
        Assert.Equal(1, page.Total);
        Assert.Equal(order.Id, Assert.Single(page.Items).OrderId);
    }
}
