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
    private const decimal PosPrice = 30_000m;

    private static readonly ProjectChargeAmounts AmountsOfA = new(4_000_000m, 3_000_000m, 1_000_000m, 570_000m);

    private static readonly ProjectChargeAmounts AmountsOfB = new(5_000_000m, 5_000_000m, 0m, 950_000m);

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

    /// <summary>Cada filtro del informe vale también para los cobros: una tabla de casos dice qué filas salen con un pedido, una venta POS, un
    /// cobro pagado (A) y uno facturado (B). Un cobro no tiene pago parcial ni por verificar, y nunca coincide con el cliente de un pedido.</summary>
    [Fact]
    public async Task TheFiltersApplyToProjectCharges()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var order = await world.Pos.CreateQuotationOrderAsync(factory);
        var sale = await CreatePosSaleAsync(world.Client, world.TenantId, world.Pos.SessionId, world.Pos.PosProductId, PosPrice);
        var a = await world.SeedChargeAsync(1, AmountsOfA);
        var b = await world.SeedChargeAsync(2, AmountsOfB);
        await world.PayAsync(a, await world.InvoiceAsync(a, version: 1));
        await world.InvoiceAsync(b, version: 1, number: "FV-1025");

        (string Query, bool HasA, bool HasB)[] cases =
        [
            ("source=Project", true, true),
            ("source=Pos", false, false),
            ("source=Quotation", false, false),
            ("paymentStatus=FullPaymentReceived", true, false),
            ("paymentStatus=PaymentPending", false, true),
            ("paymentStatus=PartialPaymentReceived", false, false),
            ("paymentStatus=PendingVerification", false, false),
            ($"clientId={world.Customer.Id}", true, true),
            ($"clientId={order.ClientId}", false, false),
            ("from=2026-12-15&to=2026-12-15", true, true),
        ];

        foreach (var (query, hasA, hasB) in cases)
        {
            var page = await ListAsync(world, query);
            Assert.True(hasA == page.Items.Any(item => item.OrderId == a.ChargeId), $"{query}: expected charge A {(hasA ? "in" : "out")}.");
            Assert.True(hasB == page.Items.Any(item => item.OrderId == b.ChargeId), $"{query}: expected charge B {(hasB ? "in" : "out")}.");
            Assert.Equal(page.Items.Count, page.Total);
        }

        // source=Project deja sólo los cobros: ni el pedido ni la venta, que son de las otras dos ramas.
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ReportsUrl(world.TenantId)}/orders?source=Project");
        using var response = await world.Client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("reports_orders_source_project.json", request, null, response);
        var onlyProjects = await response.Content.ReadFromJsonAsync<ReportPageDto<OrdersReportItem>>(TestContext.Current.CancellationToken);
        Assert.NotNull(onlyProjects);
        Assert.Equal(2, onlyProjects.Total);
        Assert.All(onlyProjects.Items, item => Assert.Equal("Project", item.Source));
        Assert.DoesNotContain(onlyProjects.Items, item => item.OrderId == order.Id || item.OrderId == sale.Id);
    }

    /// <summary>El vendedor de un cobro es el responsable de su proyecto (CA-5): el filtro por asesor lo encuentra, y quien no tiene
    /// <c>reporting.all_advisors.read</c> ve sólo los suyos, en el listado y en el resumen, aunque pida el asesor del dueño.</summary>
    [Fact]
    public async Task TheAdvisorFilterFindsTheChargesOfTheProjectResponsible()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var advisor = await InviteActiveAdvisorAsync(factory, database, world.Pos.Tenant, OwnAdvisorPermissions);
        using var advisorClient = advisor.Client;
        var a = await world.SeedChargeAsync(1, AmountsOfA, responsibleMemberId: advisor.MembershipId);
        var b = await world.SeedChargeAsync(2, AmountsOfB);
        await world.InvoiceAsync(a, version: 1);
        await world.InvoiceAsync(b, version: 1, number: "FV-1025");

        var ofTheAdvisor = await ListAsync(world, $"advisorId={advisor.MembershipId}");
        var ofTheOwner = await ListAsync(world, $"advisorId={world.Pos.OwnerMembershipId}");
        var scopedList = await advisorClient.GetFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            $"{ReportsUrl(world.TenantId)}/orders?advisorId={world.Pos.OwnerMembershipId}", TestContext.Current.CancellationToken);
        var scopedSummary = await advisorClient.GetFromJsonAsync<OrdersReportSummary>(
            $"{ReportsUrl(world.TenantId)}/orders/summary?advisorId={world.Pos.OwnerMembershipId}", TestContext.Current.CancellationToken);

        var row = Assert.Single(ofTheAdvisor.Items);
        Assert.Equal((a.ChargeId, advisor.MembershipId, advisor.Email), (row.OrderId, row.AdvisorId, row.AdvisorName));
        Assert.Equal(b.ChargeId, Assert.Single(ofTheOwner.Items).OrderId);
        Assert.NotNull(scopedList);
        Assert.Equal(a.ChargeId, Assert.Single(scopedList.Items).OrderId);
        Assert.NotNull(scopedSummary);
        Assert.Equal(1, scopedSummary.OrderCount);
        Assert.Equal([new MoneyAmount("COP", 4_570_000m)], scopedSummary.Totals);
    }

    [Fact]
    public async Task ChargesOfAnotherTenantAreNeverListed()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        using var other = await ArrangeWorldAsync(factory, database);
        var foreign = await other.SeedChargeAsync(1, AmountsOfA);
        await other.InvoiceAsync(foreign, version: 1);

        var page = await ListAsync(world);
        var summary = await world.Client.GetFromJsonAsync<OrdersReportSummary>(
            $"{ReportsUrl(world.TenantId)}/orders/summary", TestContext.Current.CancellationToken);
        using var denied = await world.Client.GetAsync(
            $"{ReportsUrl(other.TenantId)}/orders", TestContext.Current.CancellationToken);

        Assert.Empty(page.Items);
        Assert.Equal(0, page.Total);
        Assert.NotNull(summary);
        Assert.Equal(0, summary.OrderCount);
        Assert.Empty(summary.Totals);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, denied.StatusCode);
        var problem = await denied.Content.ReadFromJsonAsync<ProblemDto>(TestContext.Current.CancellationToken);
        Assert.Equal("authorization.denied", problem?.Code);
    }
}
