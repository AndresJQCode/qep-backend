using System.Net.Http.Json;
using Modules.Projects.Domain;
using Qep.Testing;
using static Modules.Reporting.IntegrationTests.OrdersReportPosApiTests;
using static Modules.Reporting.IntegrationTests.ReportingApiHarness;

namespace Modules.Reporting.IntegrationTests;

/// <summary>
/// Los cobros facturados de un proyecto dentro del informe de ventas (spec 2026-12-22, tarjeta 666): <c>OrdersReportSource</c> lee
/// <c>projects.project_charges</c> y <c>projects.projects</c> por nombre de tabla y de columna, como ya hace con pedidos y ventas POS. Estas
/// pruebas son lo que amarra ese SQL al esquema migrado: renombrar una columna de Proyectos compila y deja <c>/reports/orders</c> en 500.
///
/// Los cobros se siembran por el dominio y los repositorios reales de Proyectos (un proyecto en blanco no tiene hitos que marcar por HTTP), y
/// se facturan, pagan, anulan y se les quita la factura por las rutas de Proyectos, con <b>sólo</b> <c>projects.billing.manage</c>. El reloj
/// es el del 31 de diciembre de 2026 a las 23:00 en Bogotá. Los esperados son literales: el cobro A es de 4000000 de base (3000000 gravada y
/// 1000000 exenta) con IVA de 570000, y el B, de 5000000 con 950000; juntos, 9000000, 1520000 y 10520000.
/// </summary>
public sealed class OrdersReportProjectApiTests
{
    private static readonly ProjectChargeAmounts AmountsOfA = new(4_000_000m, 3_000_000m, 1_000_000m, 570_000m);

    /// <summary>Un tenant con <c>pos</c> y <c>projects</c> prendidos (una caja abierta del dueño, para sembrar ventas), y quien factura.</summary>
    private sealed record ProjectWorld(PosWorld Pos, HttpClient Biller, SeededCustomer Customer, QepApiFactory Factory) : IDisposable
    {
        public Guid TenantId => Pos.TenantId;

        public HttpClient Client => Pos.Client;

        public void Dispose() => Biller.Dispose();

        /// <summary>Un proyecto del cliente de la siembra, a cargo de <paramref name="responsibleMemberId"/> (el dueño, por defecto).</summary>
        public Task<Guid> SeedProjectAsync(Guid? responsibleMemberId = null) =>
            ReportingApiHarness.SeedProjectAsync(
                Factory, TenantId, responsibleMemberId ?? Pos.OwnerMembershipId, Customer.Id, "Verde Esencial S.A.S.");

        /// <summary>Un cobro <c>Confirmed</c> de un proyecto nuevo, con el número y los montos dados.</summary>
        public async Task<SeededCharge> SeedChargeAsync(
            long number, ProjectChargeAmounts amounts, Guid? responsibleMemberId = null, string currency = "COP")
        {
            var projectId = await SeedProjectAsync(responsibleMemberId);
            var chargeId = await ReportingApiHarness.SeedChargeAsync(Factory, TenantId, projectId, number, amounts, currency);
            return new SeededCharge(projectId, chargeId);
        }

        public Task<long> InvoiceAsync(SeededCharge charge, long version, string issuedOn = "2026-12-15", string number = "FV-1024") =>
            InvoiceChargeAsync(Biller, TenantId, charge.ProjectId, charge.ChargeId, version, number, issuedOn);

        public Task<long> PayAsync(SeededCharge charge, long version, string paidOn = "2026-12-31") =>
            PayChargeAsync(Biller, TenantId, charge.ProjectId, charge.ChargeId, version, paidOn);

        public Task<long> RemoveInvoiceAsync(SeededCharge charge, long version) =>
            RemoveChargeInvoiceAsync(Biller, TenantId, charge.ProjectId, charge.ChargeId, version);

        public Task<long> VoidAsync(SeededCharge charge, long version) =>
            VoidChargeAsync(Biller, TenantId, charge.ProjectId, charge.ChargeId, version);
    }

    private sealed record SeededCharge(Guid ProjectId, Guid ChargeId);

    private static async Task<ProjectWorld> ArrangeWorldAsync(QepApiFactory factory, Testcontainers.PostgreSql.PostgreSqlContainer database)
    {
        var pos = await ArrangeAsync(factory, database);
        await EnableProjectsAsync(database, pos.TenantId);
        var customer = await CreateActiveCustomerAsync(pos.Client, pos.TenantId);
        var biller = CreateClient(
            factory, pos.Tenant.OwnerUserId.ToString(), pos.TenantId.ToString(), ProjectBillingPermissions);
        return new ProjectWorld(pos, biller, customer, factory);
    }

    private static async Task<ReportPageDto<OrdersReportItem>> ListAsync(ProjectWorld world, string query = "")
    {
        var page = await world.Client.GetFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            $"{ReportsUrl(world.TenantId)}/orders?{query}", TestContext.Current.CancellationToken);
        Assert.NotNull(page);
        return page;
    }

    [Fact]
    public async Task AnInvoicedChargeIsARowOnTheDateOfItsInvoice()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var a = await world.SeedChargeAsync(1, AmountsOfA);

        // Marcado, sin facturar, no es una venta (CA-3).
        Assert.Empty((await ListAsync(world)).Items);

        await world.InvoiceAsync(a, version: 1);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ReportsUrl(world.TenantId)}/orders");
        using var response = await world.Client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("reports_orders_with_project_charge.json", request, null, response);
        var page = await response.Content.ReadFromJsonAsync<ReportPageDto<OrdersReportItem>>(TestContext.Current.CancellationToken);

        Assert.NotNull(page);
        Assert.Equal(1, page.Total);
        var row = Assert.Single(page.Items);
        Assert.Equal(a.ChargeId, row.OrderId);
        Assert.Equal("1", row.OrderNumber);
        Assert.Equal("Project", row.Source);
        Assert.Null(row.QuotationId);
        Assert.Null(row.QuotationNumber);
        // El 15 de diciembre a las 00:00 en Bogotá (UTC−5).
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 5, 0, 0, TimeSpan.Zero), row.ConvertedAt);
        Assert.Equal(world.Pos.OwnerMembershipId, row.AdvisorId);
        Assert.Equal(world.Pos.OwnerEmail, row.AdvisorName);
        Assert.Equal(world.Customer.Id, row.ClientId);
        Assert.Equal("Verde Esencial S.A.S.", row.ClientName);
        Assert.Equal(world.Customer.Cuc, row.ClientCuc);
        Assert.Equal("Invoiced", row.Status);
        Assert.Equal("PaymentPending", row.PaymentStatus);
        Assert.Equal("COP", row.Currency);
        Assert.Equal(4_000_000m, row.Subtotal);
        Assert.Equal(570_000m, row.TaxAmount);
        Assert.Equal(0m, row.FreightSubtotal);
        Assert.Equal(0m, row.FreightTaxAmount);
        Assert.Equal(4_570_000m, row.Total);

        // La venta cuenta en el día de su factura, inclusivo en las dos puntas.
        Assert.Equal(a.ChargeId, Assert.Single((await ListAsync(world, "from=2026-12-15&to=2026-12-15")).Items).OrderId);
        Assert.Empty((await ListAsync(world, "from=2026-12-14&to=2026-12-14")).Items);
        Assert.Empty((await ListAsync(world, "from=2026-12-16&to=2026-12-16")).Items);
    }

    [Fact]
    public async Task PayingAChargeDoesNotCountItTwiceNorMoveItsDate()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var a = await world.SeedChargeAsync(1, AmountsOfA);
        var invoiced = await world.InvoiceAsync(a, version: 1);

        await world.PayAsync(a, invoiced, paidOn: "2026-12-31");

        var row = Assert.Single((await ListAsync(world)).Items);
        Assert.Equal(a.ChargeId, row.OrderId);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 5, 0, 0, TimeSpan.Zero), row.ConvertedAt);
        Assert.Equal("Paid", row.Status);
        Assert.Equal("FullPaymentReceived", row.PaymentStatus);
        // El día del pago no es el de la venta: con el período en el 31 no sale.
        Assert.Empty((await ListAsync(world, "from=2026-12-31&to=2026-12-31")).Items);
        Assert.Equal(a.ChargeId, Assert.Single((await ListAsync(world, "from=2026-12-15&to=2026-12-15")).Items).OrderId);
    }
}
