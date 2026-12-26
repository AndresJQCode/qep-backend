using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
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

        /// <summary>Un cobro <c>Confirmed</c> más de un proyecto que ya existe.</summary>
        public async Task<SeededCharge> SeedChargeOfAsync(Guid projectId, long number, ProjectChargeAmounts amounts) =>
            new(projectId, await ReportingApiHarness.SeedChargeAsync(Factory, TenantId, projectId, number, amounts));

        /// <summary>Cambia al responsable como lo hace la edición del proyecto (tarjeta 800), por el agregado y la unidad de trabajo reales.</summary>
        public async Task ChangeResponsibleAsync(Guid projectId, Guid responsibleMemberId)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
                .FindAsync(TenantId, projectId, TestContext.Current.CancellationToken);
            Assert.NotNull(project);
            project.Update(project.Name, responsibleMemberId, DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>()
                .SaveChangesAsync(TestContext.Current.CancellationToken);
        }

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

        public Task<long> RemovePaymentAsync(SeededCharge charge, long version) =>
            RemoveChargePaymentAsync(Biller, TenantId, charge.ProjectId, charge.ChargeId, version);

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

    // Tarjeta 668: un cobro de lo fuera del alcance es una venta del proyecto como cualquier otro; el SQL no filtra por tipo.
    [Fact]
    public async Task AnOutOfScopeChargeIsASaleOfTheProject()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var charge = await world.SeedChargeAsync(1, AmountsOfA);
        // Se factura antes de cambiarle el tipo: facturar uno fuera del alcance pide su prefactura aceptada, que no es lo que se prueba aquí.
        await world.InvoiceAsync(charge, version: 1);
        await using (var connection = new Npgsql.NpgsqlConnection(database.GetConnectionString()))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new Npgsql.NpgsqlCommand(
                "UPDATE projects.project_charges SET kind = 'OutOfScope', milestone_id = NULL WHERE id = @id", connection);
            command.Parameters.AddWithValue("id", charge.ChargeId);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var row = Assert.Single((await ListAsync(world)).Items);

        Assert.Equal(("Project", charge.ProjectId), (row.Source, row.ProjectId));
        Assert.Equal((4_000_000m, 570_000m, 4_570_000m), (row.Subtotal, row.TaxAmount, row.Total));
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
        Assert.Equal(a.ProjectId, row.ProjectId);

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

    /// <summary>Tarjeta 714: la fila de un cobro trae el id de su proyecto y las demás lo mandan en <c>null</c>. Se lee el JSON crudo porque el
    /// record no distingue un campo ausente de uno nulo.</summary>
    [Fact]
    public async Task OnlyProjectChargesCarryTheProjectId()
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

        using var body = System.Text.Json.JsonDocument.Parse(await RawAsync(world, "orders"));
        var rows = body.RootElement.GetProperty("items").EnumerateArray().ToDictionary(row => row.GetProperty("orderId").GetGuid());

        Assert.Equal(4, rows.Count);
        Assert.Equal(a.ProjectId, rows[a.ChargeId].GetProperty("projectId").GetGuid());
        Assert.Equal(b.ProjectId, rows[b.ChargeId].GetProperty("projectId").GetGuid());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, rows[order.Id].GetProperty("projectId").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, rows[sale.Id].GetProperty("projectId").ValueKind);
        // Cruzar las columnas quotation_id y project_id llenaría quotationId en los cobros y lo vaciaría en el pedido.
        Assert.Equal(System.Text.Json.JsonValueKind.Null, rows[a.ChargeId].GetProperty("quotationId").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, rows[b.ChargeId].GetProperty("quotationId").ValueKind);
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, rows[order.Id].GetProperty("quotationId").ValueKind);

        string[] fields =
        [
            "orderId", "orderNumber", "source", "quotationId", "quotationNumber", "convertedAt", "advisorId", "advisorName", "clientId",
            "clientName", "clientCuc", "status", "paymentStatus", "currency", "subtotal", "taxAmount", "freightSubtotal",
            "freightTaxAmount", "total", "projectId",
        ];
        Assert.All(
            rows.Values,
            row => Assert.Equal(
                fields.Order(StringComparer.Ordinal),
                row.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)));
    }

    /// <summary>El vendedor de un cobro es quien era responsable de su proyecto al facturarlo (CA-5): el filtro por asesor lo encuentra, y quien no tiene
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

    // Tarjeta 817: la venta es de quien era responsable al facturar. Cambiar al responsable no mueve lo facturado (CA-1).
    [Fact]
    public async Task ChangingTheResponsibleKeepsWhatWasInvoicedAndMovesOnlyWhatComesAfter()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var advisor = await InviteActiveAdvisorAsync(factory, database, world.Pos.Tenant, OwnAdvisorPermissions);
        using var advisorClient = advisor.Client;
        var projectId = await world.SeedProjectAsync(advisor.MembershipId);
        var a = await world.SeedChargeOfAsync(projectId, 1, AmountsOfA);
        var b = await world.SeedChargeOfAsync(projectId, 2, AmountsOfB);

        await world.InvoiceAsync(a, version: 1);
        await world.ChangeResponsibleAsync(projectId, world.Pos.OwnerMembershipId);
        await world.InvoiceAsync(b, version: 1, number: "FV-1025");

        var ofTheAdvisor = Assert.Single((await ListAsync(world, $"advisorId={advisor.MembershipId}")).Items);
        Assert.Equal((a.ChargeId, advisor.MembershipId, advisor.Email), (ofTheAdvisor.OrderId, ofTheAdvisor.AdvisorId, ofTheAdvisor.AdvisorName));
        var ofTheOwner = Assert.Single((await ListAsync(world, $"advisorId={world.Pos.OwnerMembershipId}")).Items);
        Assert.Equal((b.ChargeId, world.Pos.OwnerMembershipId), (ofTheOwner.OrderId, ofTheOwner.AdvisorId));
        var byAdvisor = (await SummaryAsync(world)).ByAdvisor.ToDictionary(entry => entry.Id!.Value);
        Assert.Equal(2, byAdvisor.Count);
        Assert.Equal(1, byAdvisor[advisor.MembershipId].Count);
        Assert.Equal([new MoneyAmount("COP", 4_570_000m)], byAdvisor[advisor.MembershipId].Totals);
        Assert.Equal(1, byAdvisor[world.Pos.OwnerMembershipId].Count);
        Assert.Equal([new MoneyAmount("COP", 5_950_000m)], byAdvisor[world.Pos.OwnerMembershipId].Totals);
    }

    // Sin reporting.all_advisors.read se sigue viendo lo facturado siendo responsable, y quedar de responsable no muestra lo anterior (CA-2).
    [Fact]
    public async Task WhoSeesOnlyTheirOwnKeepsWhatTheyInvoicedAndGainsNothingOld()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var advisor = await InviteActiveAdvisorAsync(factory, database, world.Pos.Tenant, OwnAdvisorPermissions);
        using var advisorClient = advisor.Client;
        var a = await world.SeedChargeAsync(1, AmountsOfA, responsibleMemberId: advisor.MembershipId);
        var b = await world.SeedChargeAsync(2, AmountsOfB);

        await world.InvoiceAsync(a, version: 1);
        await world.ChangeResponsibleAsync(a.ProjectId, world.Pos.OwnerMembershipId);
        await world.InvoiceAsync(b, version: 1, number: "FV-1025");
        await world.ChangeResponsibleAsync(b.ProjectId, advisor.MembershipId);

        var list = await advisorClient.GetFromJsonAsync<ReportPageDto<OrdersReportItem>>(
            $"{ReportsUrl(world.TenantId)}/orders", TestContext.Current.CancellationToken);
        var summary = await advisorClient.GetFromJsonAsync<OrdersReportSummary>(
            $"{ReportsUrl(world.TenantId)}/orders/summary", TestContext.Current.CancellationToken);

        Assert.NotNull(list);
        Assert.Equal(a.ChargeId, Assert.Single(list.Items).OrderId);
        Assert.NotNull(summary);
        Assert.Equal(1, summary.OrderCount);
        Assert.Equal([new MoneyAmount("COP", 4_570_000m)], summary.Totals);
    }

    // Corregir el número o la fecha de la factura, pagar y quitar el pago no cambian de quién es la venta (CA-3 y CA-4).
    [Fact]
    public async Task PayingOrCorrectingTheInvoiceKeepsWhoseSaleItIs()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var advisor = await InviteActiveAdvisorAsync(factory, database, world.Pos.Tenant, OwnAdvisorPermissions);
        using var advisorClient = advisor.Client;
        var a = await world.SeedChargeAsync(1, AmountsOfA, responsibleMemberId: advisor.MembershipId);
        var version = await world.InvoiceAsync(a, version: 1);
        await world.ChangeResponsibleAsync(a.ProjectId, world.Pos.OwnerMembershipId);

        async Task AssertStillOfTheAdvisorAsync(string step)
        {
            var row = Assert.Single((await ListAsync(world)).Items);
            Assert.True(advisor.MembershipId == row.AdvisorId, $"{step}: the sale moved to another advisor.");
        }

        version = await world.InvoiceAsync(a, version, number: "FV-2000");
        await AssertStillOfTheAdvisorAsync("correcting the number");
        version = await world.InvoiceAsync(a, version, issuedOn: "2026-12-14", number: "FV-2000");
        await AssertStillOfTheAdvisorAsync("correcting the date");
        version = await world.PayAsync(a, version);
        await AssertStillOfTheAdvisorAsync("paying");
        await world.RemovePaymentAsync(a, version);
        await AssertStillOfTheAdvisorAsync("removing the payment");
    }

    // Sin factura se suelta: facturar otra vez le cuenta la venta al responsable de ese momento, una sola vez.
    [Fact]
    public async Task InvoicingAgainCountsForTheResponsibleOfThatMoment()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var advisor = await InviteActiveAdvisorAsync(factory, database, world.Pos.Tenant, OwnAdvisorPermissions);
        using var advisorClient = advisor.Client;
        var a = await world.SeedChargeAsync(1, AmountsOfA, responsibleMemberId: advisor.MembershipId);
        var version = await world.InvoiceAsync(a, version: 1);
        await world.ChangeResponsibleAsync(a.ProjectId, world.Pos.OwnerMembershipId);

        version = await world.RemoveInvoiceAsync(a, version);
        Assert.Empty((await ListAsync(world)).Items);
        await world.InvoiceAsync(a, version, number: "FV-2000");

        var row = Assert.Single((await ListAsync(world)).Items);
        Assert.Equal((a.ChargeId, world.Pos.OwnerMembershipId), (row.OrderId, row.AdvisorId));
    }

    // Un pod viejo puede facturar durante el despliegue sin escribir la columna: esa venta no se esconde, sigue al responsable vigente (CA-5).
    [Fact]
    public async Task AnInvoicedChargeWithoutAFrozenResponsibleFollowsTheProject()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var advisor = await InviteActiveAdvisorAsync(factory, database, world.Pos.Tenant, OwnAdvisorPermissions);
        using var advisorClient = advisor.Client;
        var a = await world.SeedChargeAsync(1, AmountsOfA, responsibleMemberId: advisor.MembershipId);
        var version = await world.InvoiceAsync(a, version: 1);
        await using (var connection = new Npgsql.NpgsqlConnection(database.GetConnectionString()))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new Npgsql.NpgsqlCommand(
                "UPDATE projects.project_charges SET invoiced_responsible_member_id = NULL WHERE id = @id", connection);
            command.Parameters.AddWithValue("id", a.ChargeId);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        async Task AssertSaleOfAsync(Guid advisorId)
        {
            Assert.Equal(advisorId, Assert.Single((await ListAsync(world)).Items).AdvisorId);
            Assert.Equal(a.ChargeId, Assert.Single((await ListAsync(world, $"advisorId={advisorId}")).Items).OrderId);
            Assert.Equal(advisorId, Assert.Single((await SummaryAsync(world)).ByAdvisor).Id);
        }

        await AssertSaleOfAsync(advisor.MembershipId);
        await world.InvoiceAsync(a, version, number: "FV-2000");
        await AssertSaleOfAsync(advisor.MembershipId);
        await world.ChangeResponsibleAsync(a.ProjectId, world.Pos.OwnerMembershipId);
        await AssertSaleOfAsync(world.Pos.OwnerMembershipId);
    }

    private static async Task<OrdersReportSummary> SummaryAsync(ProjectWorld world, string query = "")
    {
        var summary = await world.Client.GetFromJsonAsync<OrdersReportSummary>(
            $"{ReportsUrl(world.TenantId)}/orders/summary?{query}", TestContext.Current.CancellationToken);
        Assert.NotNull(summary);
        return summary;
    }

    private static async Task<string> RawAsync(ProjectWorld world, string path) =>
        await world.Client.GetStringAsync($"{ReportsUrl(world.TenantId)}/{path}", TestContext.Current.CancellationToken);

    /// <summary>El resumen y el listado cuentan lo mismo (CA-6): con un pedido, una venta y dos cobros, las filas leídas en páginas de dos
    /// suman lo que dicen los totales, y cada desglose cierra contra el conteo.</summary>
    [Fact]
    public async Task TheSummaryAndTheListAgreeWithProjectCharges()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var order = await world.Pos.CreateQuotationOrderAsync(factory);
        var sale = await CreatePosSaleAsync(world.Client, world.TenantId, world.Pos.SessionId, world.Pos.PosProductId, PosPrice);
        var a = await world.SeedChargeAsync(1, AmountsOfA);
        var b = await world.SeedChargeAsync(2, AmountsOfB);
        await world.InvoiceAsync(a, version: 1);
        await world.InvoiceAsync(b, version: 1, number: "FV-1025");

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ReportsUrl(world.TenantId)}/orders/summary");
        using var response = await world.Client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("reports_orders_summary_with_project_charge.json", request, null, response);
        var summary = await response.Content.ReadFromJsonAsync<OrdersReportSummary>(TestContext.Current.CancellationToken);
        Assert.NotNull(summary);

        var rows = new List<OrdersReportItem>();
        var total = 0;
        for (var pageNumber = 1; pageNumber <= 2; pageNumber++)
        {
            var page = await ListAsync(world, $"page={pageNumber}&pageSize=2");
            total = page.Total;
            rows.AddRange(page.Items);
        }

        Assert.Equal(4, summary.OrderCount);
        Assert.Equal(summary.OrderCount, total);
        Assert.Equal(new[] { order.Id, sale.Id, a.ChargeId, b.ChargeId }.Order(), rows.Select(row => row.OrderId).Order());
        Assert.Equal([new MoneyAmount("COP", rows.Sum(row => row.Subtotal))], summary.Subtotals);
        Assert.Equal([new MoneyAmount("COP", rows.Sum(row => row.TaxAmount))], summary.TaxAmounts);
        Assert.Equal([new MoneyAmount("COP", rows.Sum(row => row.Total))], summary.Totals);
        Assert.Equal(["Quotation", "Manual", "Shopify", "Pos", "Store", "Wholesale", "Project"], summary.BySource.Select(slice => slice.Source));
        var projects = summary.BySource[^1];
        Assert.Equal(2, projects.Count);
        Assert.Equal([new MoneyAmount("COP", 10_520_000m)], projects.Totals);
        var month = Assert.Single(summary.Monthly);
        Assert.Equal((2026, 12, 4), (month.Year, month.Month, month.Count));
        Assert.Equal(4, Assert.Single(summary.ByAdvisor).Count);
        Assert.Equal(1, summary.WithoutClient.Count);
        Assert.Equal(summary.OrderCount, summary.ByClient.Sum(entry => entry.Count) + summary.WithoutClient.Count);
        var totalAmount = summary.Totals.Single().Amount;
        Assert.Equal(totalAmount, summary.ByAdvisor.Sum(entry => entry.Totals.Single().Amount));
        Assert.Equal(
            totalAmount,
            summary.ByClient.Sum(entry => entry.Totals.Single().Amount) + summary.WithoutClient.Totals.Single().Amount);

        var next = await SummaryAsync(world, "from=2027-01-01&to=2027-01-31");
        Assert.Equal(0, next.OrderCount);
        Assert.NotNull(next.Previous);
        Assert.Equal(4, next.Previous.Count);
    }

    /// <summary>CA-4: con los mismos datos, lo que ya existía no se mueve. El cuerpo crudo del listado y del resumen de pedidos y de POS es el
    /// mismo antes y después de facturar un cobro, y el total general sube exactamente lo que vale el cobro.</summary>
    [Fact]
    public async Task ProjectChargesDoNotChangeTheFiguresOfOrdersAndPos()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var order = await world.Pos.CreateQuotationOrderAsync(factory);
        var sale = await CreatePosSaleAsync(world.Client, world.TenantId, world.Pos.SessionId, world.Pos.PosProductId, PosPrice);
        var a = await world.SeedChargeAsync(1, AmountsOfA);
        string[] paths = ["orders?source=Quotation", "orders/summary?source=Quotation", "orders?source=Pos", "orders/summary?source=Pos"];
        var before = new List<string>();
        foreach (var path in paths)
        {
            before.Add(await RawAsync(world, path));
        }

        var summaryBefore = await SummaryAsync(world);
        await world.InvoiceAsync(a, version: 1);

        for (var index = 0; index < paths.Length; index++)
        {
            Assert.Equal(before[index], await RawAsync(world, paths[index]));
        }

        var summaryAfter = await SummaryAsync(world);
        foreach (var index in new[] { 0, 3 })
        {
            Assert.Equal(summaryBefore.BySource[index].Count, summaryAfter.BySource[index].Count);
            Assert.Equal(summaryBefore.BySource[index].Totals, summaryAfter.BySource[index].Totals);
        }

        Assert.Equal(1, summaryAfter.BySource[0].Count);
        Assert.Equal([new MoneyAmount("COP", order.Total)], summaryAfter.BySource[0].Totals);
        Assert.Equal(1, summaryAfter.BySource[3].Count);
        Assert.Equal([new MoneyAmount("COP", sale.Total)], summaryAfter.BySource[3].Totals);
        Assert.Equal(summaryBefore.OrderCount + 1, summaryAfter.OrderCount);
        Assert.Equal(
            [new MoneyAmount("COP", summaryBefore.Totals.Single().Amount + 4_570_000m)], summaryAfter.Totals);
    }

    [Fact]
    public async Task ProjectChargesInTwoCurrenciesAreNeverAdded()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var cop = await world.SeedChargeAsync(1, AmountsOfA);
        var usd = await world.SeedChargeAsync(2, AmountsOfB, currency: "USD");
        await world.InvoiceAsync(cop, version: 1);
        await world.InvoiceAsync(usd, version: 1, number: "FV-1025");

        var summary = await SummaryAsync(world);

        Assert.Equal(2, summary.OrderCount);
        Assert.Equal(
            [new MoneyAmount("COP", 4_570_000m), new MoneyAmount("USD", 5_950_000m)],
            summary.Totals.OrderBy(amount => amount.Currency));
        Assert.Equal(
            [new MoneyAmount("COP", 4_570_000m), new MoneyAmount("USD", 5_950_000m)],
            summary.BySource[^1].Totals.OrderBy(amount => amount.Currency));
    }

    /// <summary>CA-2: quitar la factura o anular el cobro lo saca del informe, y facturarlo de nuevo lo devuelve una sola vez, en la fecha nueva.</summary>
    [Fact]
    public async Task RemovingTheInvoiceOrVoidingTakesTheChargeOut()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var a = await world.SeedChargeAsync(1, AmountsOfA);
        var b = await world.SeedChargeAsync(2, AmountsOfB);
        var c = await world.SeedChargeAsync(3, AmountsOfA);
        var aVersion = await world.InvoiceAsync(a, version: 1);
        var bVersion = await world.InvoiceAsync(b, version: 1, number: "FV-1025");

        aVersion = await world.RemoveInvoiceAsync(a, aVersion);
        var afterRemoving = await SummaryAsync(world);
        var listAfterRemoving = Assert.Single((await ListAsync(world)).Items);
        Assert.Equal(b.ChargeId, listAfterRemoving.OrderId);
        Assert.Equal(5_950_000m, listAfterRemoving.Total);
        await world.VoidAsync(a, aVersion);
        var afterVoiding = await SummaryAsync(world);

        Assert.Equal(1, afterRemoving.OrderCount);
        Assert.Equal([new MoneyAmount("COP", 5_950_000m)], afterRemoving.Totals);
        Assert.Equal(afterRemoving.Totals, afterVoiding.Totals);
        Assert.Equal(b.ChargeId, Assert.Single((await ListAsync(world)).Items).OrderId);

        bVersion = await world.RemoveInvoiceAsync(b, bVersion);
        await world.VoidAsync(b, bVersion);
        var empty = await SummaryAsync(world);
        Assert.Equal(0, (await ListAsync(world)).Total);
        Assert.Equal(0, empty.OrderCount);
        Assert.Empty(empty.Totals);
        Assert.Equal(7, empty.BySource.Count);
        Assert.All(empty.BySource, slice => Assert.Equal((0, 0), (slice.Count, slice.Totals.Count)));

        var cVersion = await world.InvoiceAsync(c, version: 1, issuedOn: "2026-12-10");
        cVersion = await world.RemoveInvoiceAsync(c, cVersion);
        await world.InvoiceAsync(c, cVersion, issuedOn: "2026-12-12", number: "FV-2000");
        var again = Assert.Single((await ListAsync(world)).Items);
        Assert.Equal(c.ChargeId, again.OrderId);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 5, 0, 0, TimeSpan.Zero), again.ConvertedAt);
        Assert.Equal(1, (await SummaryAsync(world)).OrderCount);
    }

    // Tarjeta 677, CA-4: la marca de la factura electrónica entra al informe como cualquier factura, una sola vez aunque se repita o se pague, y
    // al soltar la factura anulada el cobro sale.
    [Fact]
    public async Task AnElectronicInvoiceIsOneSale()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), NewYearsEveInBogota);
        using var world = await ArrangeWorldAsync(factory, database);
        var charge = await world.SeedChargeAsync(1, AmountsOfA);
        var issuedOn = new DateOnly(2026, 12, 15);

        // Por el agregado, como lo hace el puerto de Facturación electrónica: el informe no tiene un proveedor de facturación simulado.
        async Task<bool> ChangeAsync(Func<ProjectCharge, bool> change)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
            var stored = await charges.FindAsync(world.TenantId, charge.ProjectId, charge.ChargeId, TestContext.Current.CancellationToken);
            var changed = change(stored!);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>()
                .SaveChangesAsync(TestContext.Current.CancellationToken);
            return changed;
        }

        async Task AssertOneSaleAsync(string status)
        {
            var row = Assert.Single((await ListAsync(world)).Items);
            Assert.Equal((charge.ChargeId, "Project", status, 4_570_000m), (row.OrderId, row.Source, row.Status, row.Total));
            // El 15 de diciembre a las 00:00 en Bogotá (UTC−5): el día de la factura.
            Assert.Equal(new DateTimeOffset(2026, 12, 15, 5, 0, 0, TimeSpan.Zero), row.ConvertedAt);
            Assert.Equal(1, (await SummaryAsync(world)).OrderCount);
        }

        Assert.True(await ChangeAsync(value => value.MarkInvoicedElectronically("FV-1-123", issuedOn, Guid.CreateVersion7(), DateTimeOffset.UtcNow)));
        Assert.False(await ChangeAsync(value => value.MarkInvoicedElectronically("FV-1-123", issuedOn, Guid.CreateVersion7(), DateTimeOffset.UtcNow)));
        await AssertOneSaleAsync("Invoiced");

        await ChangeAsync(value => value.SetPayment(new DateOnly(2026, 12, 31), null, new DateOnly(2026, 12, 31), DateTimeOffset.UtcNow));
        await AssertOneSaleAsync("Paid");

        await ChangeAsync(value => value.RemovePayment(advanceInUse: false, DateTimeOffset.UtcNow));
        Assert.True(await ChangeAsync(value => value.ReleaseElectronicInvoice("FV-1-123", DateTimeOffset.UtcNow)));
        Assert.Empty((await ListAsync(world)).Items);
        Assert.Equal(0, (await SummaryAsync(world)).OrderCount);
    }

    /// <summary>D-9: margen comparte el enum de origen y sigue rechazando <c>Project</c>, en el listado y en el resumen.</summary>
    [Fact]
    public async Task TheMarginReportStillRejectsTheProjectSource()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, MarginPermissions);
        using var client = tenant.Client;

        using var listRequest = new HttpRequestMessage(HttpMethod.Get, $"{ReportsUrl(tenant.TenantId)}/margin?source=Project");
        using var list = await client.SendAsync(listRequest, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("reports_margin_source_project_rejected.json", listRequest, null, list);
        using var summary = await client.GetAsync(
            $"{ReportsUrl(tenant.TenantId)}/margin/summary?source=Project", TestContext.Current.CancellationToken);

        foreach (var response in new[] { list, summary })
        {
            Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, response.StatusCode);
            using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal("validation.failed", body.RootElement.GetProperty("code").GetString());
            Assert.Contains(body.RootElement.GetProperty("errors").EnumerateObject(), error => string.Equals(error.Name, "source", StringComparison.OrdinalIgnoreCase));
        }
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
