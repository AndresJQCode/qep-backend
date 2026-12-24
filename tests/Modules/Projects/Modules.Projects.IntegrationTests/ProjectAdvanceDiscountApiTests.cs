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
    internal static async Task<Guid> InvoicedAdvanceAsync(HttpClient client, Guid project)
    {
        using var marked = await SendAsync(client, HttpMethod.Post, $"{ProjectsUrl()}/{project}/milestones/{AdvanceMilestone}/charge");
        var id = (await JsonOfAsync(marked, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await InvoiceAsync(client, project, id, 1);
        return id;
    }

    /// <summary>El anticipo marcado, facturado y pagado el 2026-12-21: queda en la versión 3.</summary>
    internal static async Task<Guid> PaidAdvanceAsync(HttpClient client, Guid project)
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

    private static (decimal Taxable, decimal Exempt) SplitOf(JsonElement body)
    {
        var advance = body.GetProperty("advance");
        return (Money(advance, "appliedHereTaxable"), Money(advance, "appliedHereExempt"));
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
        Assert.Equal((0m, 0m), SplitOf(unpaid));
        Assert.Equal((166_666.67m, 1_833_333.33m), SplitOf(paid));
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

    private static async Task<JsonElement> ConfirmAsync(HttpClient client, Guid project, Guid charge, long version = 1)
    {
        using var response = await SendAsync(
            client, HttpMethod.Post, $"{ChargeUrl(project, charge)}/confirm", ifMatch: IfMatch(version));
        return await JsonOfAsync(response);
    }

    [Fact]
    public async Task TheAdvanceRunsOutAcrossCharges()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        await LogThreeAsync(factory, quoted);
        using var client = CreateBillingClient(factory);
        await PaidAdvanceAsync(client, quoted.Project);
        var first = await DraftIdAsync(client, quoted.Project);

        var covered = await ConfirmAsync(client, quoted.Project, first);
        await InvoiceAsync(client, quoted.Project, first, 2);
        await PayAsync(client, quoted.Project, first, 3);
        await SeedEntryAsync(factory, quoted.Project, quoted.Map, quoted.Lina, "2026-12-09", 1_320);
        await SeedEntryAsync(factory, quoted.Project, quoted.Map, quoted.Lina, "2026-12-10", 1_320);
        await SeedEntryAsync(factory, quoted.Project, quoted.Map, quoted.Lina, "2026-12-11", 1_320);
        var second = await DraftIdAsync(client, quoted.Project);
        var rest = await ChargeAsync(client, quoted.Project, second);
        await ConfirmAsync(client, quoted.Project, second);
        await SeedEntryAsync(factory, quoted.Project, quoted.Map, quoted.Lina, "2026-12-14", 60);
        var third = await ChargeAsync(client, quoted.Project, await DraftIdAsync(client, quoted.Project));

        Assert.Equal((2_000_000m, "2026-12-21", 0m, 254_166.67m, 1_745_833.33m), AdvanceOf(covered));
        Assert.Equal("Confirmed", covered.GetProperty("charge").GetProperty("status").GetString());
        Assert.Equal((0m, 0m, 0m, 0m, 0m), AmountsOf(covered.GetProperty("charge")));
        Assert.Equal((2_000_000m, "2026-12-21", 254_166.67m, 1_745_833.33m, 0m), AdvanceOf(rest));
        Assert.Equal(3_534_166.67m, Money(rest.GetProperty("charge"), "base"));
        Assert.Equal((2_000_000m, "2026-12-21", 2_000_000m, 0m, 0m), AdvanceOf(third));
        Assert.Equal(80_000m, Money(third.GetProperty("charge"), "base"));
    }

    [Fact]
    public async Task TheTotalsCountTheAdvanceOnce()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        await LogBigHoursAsync(factory, quoted);
        using var client = CreateBillingClient(factory);
        await PaidAdvanceAsync(client, quoted.Project);
        var id = await DraftIdAsync(client, quoted.Project);

        await ConfirmAsync(client, quoted.Project, id);
        var billing = await BillingOfAsync(client, quoted.Project);
        var detail = await ChargeAsync(client, quoted.Project, id);

        Assert.Equal(5_760_000m, Money(billing.GetProperty("totals"), "charged"));
        Assert.Equal(2_000_000m, Money(billing.GetProperty("totals"), "paid"));
        Assert.Equal((2_000_000m, "2026-12-21", 2_000_000m, null, 0m), AdvanceOf(billing));
        Assert.Equal((2_000_000m, "2026-12-21", 0m, 2_000_000m, 0m), AdvanceOf(detail));
        Assert.Equal((166_666.67m, 1_833_333.33m), SplitOf(detail));
        var planAdvance = billing.GetProperty("advance");
        Assert.Equal(JsonValueKind.Null, planAdvance.GetProperty("appliedHereTaxable").ValueKind);
        Assert.Equal(JsonValueKind.Null, planAdvance.GetProperty("appliedHereExempt").ValueKind);
        var taxed = detail.GetProperty("taxes").EnumerateArray().Single(tax => tax.GetProperty("taxPercentage").GetInt32() == 19);
        Assert.Equal((313_333.33m, 59_533.33m), (Money(taxed, "base"), Money(taxed, "taxAmount")));
    }

    [Fact]
    public async Task AnAdvancePaidAfterConfirmingGoesToTheNextCharge()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        await LogThreeAsync(factory, quoted);
        using var client = CreateBillingClient(factory);
        var advance = await InvoicedAdvanceAsync(client, quoted.Project);
        var first = await DraftIdAsync(client, quoted.Project);
        var confirmed = await ConfirmAsync(client, quoted.Project, first);

        await PayAsync(client, quoted.Project, advance, 2);
        var after = await ChargeAsync(client, quoted.Project, first);
        await SeedEntryAsync(factory, quoted.Project, quoted.Map, quoted.Lina, "2026-12-14", 60);
        var next = await ChargeAsync(client, quoted.Project, await DraftIdAsync(client, quoted.Project));

        Assert.Equal(AmountsOf(confirmed.GetProperty("charge")), AmountsOf(after.GetProperty("charge")));
        Assert.Equal(254_166.67m, Money(after.GetProperty("charge"), "base"));
        Assert.Equal((2_000_000m, "2026-12-21", 0m, 0m, 2_000_000m), AdvanceOf(after));
        Assert.Equal((2_000_000m, "2026-12-21", 0m, 80_000m, 1_920_000m), AdvanceOf(next));
    }

    private static List<string> ActionsOf(JsonElement charge) =>
        [.. charge.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()!)];

    private static async Task VoidAsync(HttpClient client, Guid project, Guid charge, long version)
    {
        using var response = await SendAsync(
            client, HttpMethod.Post, $"{ChargeUrl(project, charge)}/void", new { reason = "Se marcó por error" }, ifMatch: IfMatch(version));
        await JsonOfAsync(response);
    }

    [Fact]
    public async Task VoidingACutGivesItsAdvanceBack()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        await LogBigHoursAsync(factory, quoted);
        using var client = CreateBillingClient(factory);
        await PaidAdvanceAsync(client, quoted.Project);
        var id = await DraftIdAsync(client, quoted.Project);
        var confirmed = await ConfirmAsync(client, quoted.Project, id);

        await VoidAsync(client, quoted.Project, id, confirmed.GetProperty("charge").GetProperty("version").GetInt64());
        var billing = await BillingOfAsync(client, quoted.Project);
        var voided = await ChargeAsync(client, quoted.Project, id);
        var next = await ChargeAsync(client, quoted.Project, await DraftIdAsync(client, quoted.Project));

        Assert.Equal((2_000_000m, "2026-12-21", 0m, null, 2_000_000m), AdvanceOf(billing));
        Assert.Equal(3_760_000m, Money(voided.GetProperty("charge"), "base"));
        Assert.Equal((2_000_000m, "2026-12-21", 0m, 2_000_000m, 2_000_000m), AdvanceOf(voided));
        Assert.Equal((166_666.67m, 1_833_333.33m), SplitOf(voided));
        Assert.Equal((2_000_000m, "2026-12-21", 0m, 2_000_000m, 0m), AdvanceOf(next));
    }

    [Fact]
    public async Task ThePaymentOfADiscountedAdvanceIsNotRemoved()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        await LogThreeAsync(factory, quoted);
        using var client = CreateBillingClient(factory);
        var advance = await PaidAdvanceAsync(client, quoted.Project);
        var id = await DraftIdAsync(client, quoted.Project);
        var confirmed = await ConfirmAsync(client, quoted.Project, id);
        var held = ListedOf(await BillingOfAsync(client, quoted.Project), advance);
        var heldVersion = held.GetProperty("version").GetInt64();

        using var refused = await SendAsync(
            client, HttpMethod.Delete, $"{ChargeUrl(quoted.Project, advance)}/payment", ifMatch: IfMatch(heldVersion));
        var kept = ListedOf(await BillingOfAsync(client, quoted.Project), advance);
        var corrected = await PayAsync(client, quoted.Project, advance, heldVersion, "Consignación");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal("projects.charge.advance_applied", (await ProblemOfAsync(refused)).Code);
        Assert.Equal("Paid", kept.GetProperty("status").GetString());
        Assert.Equal("2026-12-21", kept.GetProperty("payment").GetProperty("paidOn").GetString());
        Assert.Equal(["EditPayment"], ActionsOf(held));
        Assert.Equal("Consignación", corrected.GetProperty("payment").GetProperty("note").GetString());

        await VoidAsync(client, quoted.Project, id, confirmed.GetProperty("charge").GetProperty("version").GetInt64());
        var freed = ListedOf(await BillingOfAsync(client, quoted.Project), advance);
        using var removed = await SendAsync(
            client, HttpMethod.Delete, $"{ChargeUrl(quoted.Project, advance)}/payment",
            ifMatch: IfMatch(freed.GetProperty("version").GetInt64()));
        await JsonOfAsync(removed);
        var next = await ChargeAsync(client, quoted.Project, await DraftIdAsync(client, quoted.Project));

        Assert.Equal(["EditPayment", "RemovePayment"], ActionsOf(freed));
        Assert.Equal((0m, null, 0m, 0m, 0m), AdvanceOf(next));
    }
}
