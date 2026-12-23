using System.Net;
using System.Text.Json;
using Modules.Projects.Domain;
using static Modules.Projects.IntegrationTests.ProjectChargeDraftsApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>El descuento del anticipo en los cobros por horas, de punta a punta contra Postgres (tarjeta 655). El proyecto es el cotizado en COP,
/// con un anticipo de 2.000.000 más 380.000 de IVA que se marca, factura y paga por sus rutas. «Las horas grandes» son de Lina a 80.000: 360
/// minutos gravados al 19 % (480.000) y 3.960 exentos (5.280.000).</summary>
public sealed class ProjectAdvanceDiscountApiTests
{
    private static string ChargeUrl(Guid projectId, Guid chargeId) => $"{ProjectsUrl()}/{projectId}/charges/{chargeId}";

    private static string IfMatch(long version) => $"\"{version}\"";

    private static async Task<JsonElement> BillingOfAsync(HttpClient client, Guid project)
    {
        using var response = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{project}/billing");
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> InvoiceAsync(HttpClient client, Guid project, Guid charge, long version)
    {
        using var response = await SendAsync(
            client, HttpMethod.Put, $"{ChargeUrl(project, charge)}/invoice",
            new { number = "FV-1024", issuedOn = "2026-12-20" }, ifMatch: IfMatch(version));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> PayAsync(
        HttpClient client, Guid project, Guid charge, long version, string note = "Transferencia")
    {
        using var response = await SendAsync(
            client, HttpMethod.Put, $"{ChargeUrl(project, charge)}/payment", new { paidOn = "2026-12-21", note }, ifMatch: IfMatch(version));
        return await JsonOfAsync(response);
    }

    /// <summary>Marca el cobro del anticipo y lo factura: queda en la versión 2.</summary>
    private static async Task<Guid> InvoicedAdvanceAsync(HttpClient client, Guid project)
    {
        using var marked = await SendAsync(client, HttpMethod.Post, $"{ProjectsUrl()}/{project}/milestones/{AdvanceMilestone}/charge");
        var id = (await JsonOfAsync(marked, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await InvoiceAsync(client, project, id, 1);
        return id;
    }

    /// <summary>El anticipo marcado, facturado y pagado el 2026-12-21: queda en la versión 3.</summary>
    private static async Task<Guid> PaidAdvanceAsync(HttpClient client, Guid project)
    {
        var id = await InvoicedAdvanceAsync(client, project);
        await PayAsync(client, project, id, 2);
        return id;
    }

    /// <summary>Las horas grandes de Lina; los minutos exentos van partidos en tres días.</summary>
    private static async Task<IReadOnlyList<Guid>> LogBigHoursAsync(QepApiFactory factory, Quoted quoted)
    {
        await SeedEntryAsync(factory, quoted.Project, quoted.Workshops, quoted.Lina, "2026-12-09", 360);
        return await LogBigExemptHoursAsync(factory, quoted);
    }

    private static async Task<IReadOnlyList<Guid>> LogBigExemptHoursAsync(QepApiFactory factory, Quoted quoted) =>
    [
        await SeedEntryAsync(factory, quoted.Project, quoted.Map, quoted.Lina, "2026-12-10", 1_320),
        await SeedEntryAsync(factory, quoted.Project, quoted.Map, quoted.Lina, "2026-12-11", 1_320),
        await SeedEntryAsync(factory, quoted.Project, quoted.Map, quoted.Lina, "2026-12-14", 1_320),
    ];

    private static (decimal Received, string? ReceivedOn, decimal Applied, decimal? AppliedHere, decimal Balance) AdvanceOf(JsonElement body)
    {
        var advance = body.GetProperty("advance");
        return (
            Money(advance, "received"),
            advance.GetProperty("receivedOn").GetString(),
            Money(advance, "applied"),
            advance.GetProperty("appliedHere").ValueKind == JsonValueKind.Null ? null : Money(advance, "appliedHere"),
            Money(advance, "balance"));
    }

    private static (decimal Base, decimal TaxableBase, decimal ExemptBase, decimal TaxAmount, decimal Total) AmountsOf(JsonElement charge) =>
        (Money(charge, "base"), Money(charge, "taxableBase"), Money(charge, "exemptBase"), Money(charge, "taxAmount"), Money(charge, "total"));

    private static JsonElement ListedOf(JsonElement billing, Guid charge) =>
        billing.GetProperty("charges").EnumerateArray().Single(listed => listed.GetProperty("id").GetGuid() == charge);

    [Fact]
    public async Task OnlyAPaidAdvanceIsDiscounted()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        await LogBigHoursAsync(factory, quoted);
        using var client = CreateBillingClient(factory);
        var advance = await InvoicedAdvanceAsync(client, quoted.Project);
        var id = await DraftIdAsync(client, quoted.Project);

        var unpaid = await ChargeAsync(client, quoted.Project, id);
        await PayAsync(client, quoted.Project, advance, 2);
        var paid = await ChargeAsync(client, quoted.Project, id);
        var listed = ListedOf(await BillingOfAsync(client, quoted.Project), id);

        Assert.Equal((0m, null, 0m, 0m, 0m), AdvanceOf(unpaid));
        Assert.Equal(5_851_200m, Money(unpaid.GetProperty("charge"), "total"));
        Assert.Equal((2_000_000m, "2026-12-21", 0m, 2_000_000m, 0m), AdvanceOf(paid));
        var expected = (3_760_000m, 313_333.33m, 3_446_666.67m, 59_533.33m, 3_819_533.33m);
        Assert.Equal(expected, AmountsOf(paid.GetProperty("charge")));
        Assert.Equal(expected, AmountsOf(listed));
        Assert.Equal(5_760_000m, paid.GetProperty("phases").EnumerateArray().Sum(phase => Money(phase, "thisCharge")));
    }

    [Fact]
    public async Task UnmarkingHoursGivesTheAdvanceBack()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        var exempt = await LogBigHoursAsync(factory, quoted);
        using var client = CreateBillingClient(factory);
        await PaidAdvanceAsync(client, quoted.Project);
        var id = await DraftIdAsync(client, quoted.Project);

        using var response = await SendAsync(
            client, HttpMethod.Put, $"{ChargeUrl(quoted.Project, id)}/lines", new { excludedEntryIds = exempt }, ifMatch: IfMatch(1));
        var detail = await JsonOfAsync(response);

        Assert.Equal((2_000_000m, "2026-12-21", 0m, 480_000m, 1_520_000m), AdvanceOf(detail));
        Assert.Equal(0m, Money(detail.GetProperty("charge"), "total"));
    }
}
