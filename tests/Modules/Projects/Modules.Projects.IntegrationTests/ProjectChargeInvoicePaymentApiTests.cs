using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-22 (tarjeta 635), pasos 7 a 10: la factura hecha por fuera y el pago de un cobro por HTTP contra Postgres, sobre un
/// proyecto creado con <c>POST /from-quotation</c> y con <b>sólo</b> <c>projects.billing.manage</c>. Los esperados son los literales de la siembra
/// de <see cref="ApproveWithBillingAsync"/> (Anticipo 4000000, Entrega de Descubrimiento 5000000, acordado 12500000), la factura <c>FV-1024</c> del
/// 2026-12-20 y el pago del 2026-12-21. El reloj del tenant es fijo: 2026-12-22T15:00Z, que en Bogotá es el 22 de diciembre a las 10:00.</summary>
public sealed class ProjectChargeInvoicePaymentApiTests
{
    private static readonly DateTimeOffset Today = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static async Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory, MutableTenantClock Clock)> OpenWithClockAsync()
    {
        var clock = new MutableTenantClock(Today);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        return (database, factory, clock);
    }

    private static string InvoiceUrl(Guid projectId, Guid chargeId, string tenantId = TenantId) =>
        $"{ProjectsUrl(tenantId)}/{projectId}/charges/{chargeId}/invoice";

    private static string PaymentUrl(Guid projectId, Guid chargeId, string tenantId = TenantId) =>
        $"{ProjectsUrl(tenantId)}/{projectId}/charges/{chargeId}/payment";

    private static object Invoice(string number = "FV-1024", string issuedOn = "2026-12-20") => new { number, issuedOn };

    private static object Payment(string paidOn = "2026-12-21", string? note = "Transferencia") => new { paidOn, note };

    private static string IfMatch(long version) => $"\"{version}\"";

    /// <summary>Un proyecto con el Anticipo marcado (<c>Confirmed</c>, versión 1) y quien lo cobra: sólo <c>projects.billing.manage</c>.</summary>
    private sealed record Opened(Setup Setup, Guid ProjectId, Guid ChargeId, HttpClient Biller) : IDisposable
    {
        public void Dispose()
        {
            Biller.Dispose();
            Setup.Dispose();
        }
    }

    private static async Task<Opened> OpenChargeAsync(QepApiFactory factory, Guid? milestone = null)
    {
        var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        var biller = CreateBiller(factory, setup);
        var chargeId = (await ChargeAsync(biller, projectId, milestone ?? AdvanceMilestone)).GetProperty("id").GetGuid();
        return new Opened(setup, projectId, chargeId, biller);
    }

    private static string[] ActionsOf(JsonElement charge) =>
        [.. charge.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()!)];

    [Fact]
    public async Task AChargeIsInvoicedAndPaid()
    {
        var (database, factory, _) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenChargeAsync(factory);
        var url = (Invoice: InvoiceUrl(opened.ProjectId, opened.ChargeId), Payment: PaymentUrl(opened.ProjectId, opened.ChargeId));
        var boardVersion = await BoardVersionAsync(factory, opened.ProjectId);

        // El pago sólo se marca con el cobro facturado, también el del anticipo.
        using var early = await SendAsync(
            opened.Biller, HttpMethod.Put, url.Payment, Payment(), "projects_charge_payment_not_invoiced.json", IfMatch(1));
        using var invoicedResponse = await SendAsync(
            opened.Biller, HttpMethod.Put, url.Invoice, Invoice(), "projects_charge_invoice_set.json", IfMatch(1));
        var invoiced = await JsonOfAsync(invoicedResponse, HttpStatusCode.OK);
        using var paidResponse = await SendAsync(
            opened.Biller, HttpMethod.Put, url.Payment, Payment(), "projects_charge_payment_set.json", IfMatch(2));
        var paid = await JsonOfAsync(paidResponse, HttpStatusCode.OK);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, early.StatusCode);
        Assert.Equal("projects.charge.not_invoiced", (await ProblemOfAsync(early)).Code);
        Assert.Equal("Invoiced", invoiced.GetProperty("status").GetString());
        Assert.Equal("FV-1024", invoiced.GetProperty("invoice").GetProperty("number").GetString());
        Assert.Equal("2026-12-20", invoiced.GetProperty("invoice").GetProperty("issuedOn").GetString());
        Assert.Equal(JsonValueKind.Null, invoiced.GetProperty("payment").ValueKind);
        Assert.Equal(2, invoiced.GetProperty("version").GetInt64());
        Assert.Equal(["EditInvoice", "RemoveInvoice", "MarkPaid"], ActionsOf(invoiced));
        Assert.Equal("Paid", paid.GetProperty("status").GetString());
        Assert.Equal("2026-12-21", paid.GetProperty("payment").GetProperty("paidOn").GetString());
        Assert.Equal("Transferencia", paid.GetProperty("payment").GetProperty("note").GetString());
        Assert.Equal("FV-1024", paid.GetProperty("invoice").GetProperty("number").GetString());
        Assert.Equal(3, paid.GetProperty("version").GetInt64());
        Assert.Equal(["EditPayment", "RemovePayment"], ActionsOf(paid));
        var billing = await GetBillingAsync(opened.Biller, opened.ProjectId, "projects_billing_with_paid_charge.json");
        Assert.Equal(4000000m, billing.GetProperty("totals").GetProperty("charged").GetDecimal());
        Assert.Equal(4000000m, billing.GetProperty("totals").GetProperty("paid").GetDecimal());
        Assert.Equal(8500000m, billing.GetProperty("totals").GetProperty("pending").GetDecimal());
        Assert.Equal(12500000m, billing.GetProperty("totals").GetProperty("agreed").GetDecimal());
        // Una fila de auditoría por acción, y el tablero intacto.
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.charge.invoice_set", opened.ChargeId.ToString()));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.charge.payment_set", opened.ChargeId.ToString()));
        Assert.Equal(boardVersion, await BoardVersionAsync(factory, opened.ProjectId));
    }

    [Fact]
    public async Task InvalidInvoiceAndPaymentBodiesAre422InTheirField()
    {
        // 2026-12-23T03:00Z son las 22:00 del 22 de diciembre en Bogotá: para la empresa el 23 todavía es mañana, aunque en UTC ya sea hoy.
        var (database, factory, clock) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenChargeAsync(factory);
        clock.UtcNow = new DateTimeOffset(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);
        var invoiceUrl = InvoiceUrl(opened.ProjectId, opened.ChargeId);
        var paymentUrl = PaymentUrl(opened.ProjectId, opened.ChargeId);

        using var noNumber = await SendAsync(
            opened.Biller, HttpMethod.Put, invoiceUrl, Invoice(number: ""), "projects_charge_invoice_number_required.json", IfMatch(1));
        using var noDate = await SendAsync(opened.Biller, HttpMethod.Put, invoiceUrl, new { number = "FV-1024" }, ifMatch: IfMatch(1));
        using var invoiced = await SendAsync(opened.Biller, HttpMethod.Put, invoiceUrl, Invoice(), ifMatch: IfMatch(1));
        using var tomorrow = await SendAsync(
            opened.Biller, HttpMethod.Put, paymentUrl, Payment(paidOn: "2026-12-23"), "projects_charge_payment_future_date.json", IfMatch(2));
        using var noPaidOn = await SendAsync(opened.Biller, HttpMethod.Put, paymentUrl, new { note = "Transferencia" }, ifMatch: IfMatch(2));

        foreach (var (response, field) in new[] { (noNumber, "number"), (noDate, "issuedOn"), (tomorrow, "paidOn"), (noPaidOn, "paidOn") })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("validation.failed", code);
            Assert.True(errors.ContainsKey(field), $"errors.{field} is missing");
        }

        Assert.Equal(HttpStatusCode.OK, invoiced.StatusCode);
        // Nada se pagó: el cobro sigue facturado, con su versión.
        var billing = await GetBillingAsync(opened.Biller, opened.ProjectId);
        Assert.Equal("Invoiced", billing.GetProperty("charges")[0].GetProperty("status").GetString());
        Assert.Equal(2, billing.GetProperty("charges")[0].GetProperty("version").GetInt64());
        Assert.Equal(0m, billing.GetProperty("totals").GetProperty("paid").GetDecimal());
        // El día de hoy de la empresa sí pasa.
        using var today = await SendAsync(opened.Biller, HttpMethod.Put, paymentUrl, Payment(paidOn: "2026-12-22"), ifMatch: IfMatch(2));
        Assert.Equal(HttpStatusCode.OK, today.StatusCode);
    }
}
