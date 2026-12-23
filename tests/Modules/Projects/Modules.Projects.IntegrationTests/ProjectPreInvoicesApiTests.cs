using System.Net;
using System.Text.Json;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>La prefactura de un cobro por HTTP contra Postgres (spec 2026-12-23, tarjeta 658), sobre el proyecto de precio fijo de la siembra
/// (cuenta <c>Bancolombia</c>, <c>100-USD</c>, <c>USD</c>).</summary>
public sealed class ProjectPreInvoicesApiTests
{
    private const string Generated = "projects.pre_invoice.generated";

    private static string SettingsUrl(Guid projectId) => $"{ProjectsUrl()}/{projectId}/billing/settings";

    private static string SupportUrl(Guid projectId) => $"{ProjectsUrl()}/{projectId}/support/charge";

    private static string ChargeUrl(Guid projectId, Guid chargeId) => $"{ProjectsUrl()}/{projectId}/charges/{chargeId}";

    private static string IfMatch(long version) => $"\"{version}\"";

    /// <summary>Activa la opción en un proyecto cuyos ajustes nadie ha guardado.</summary>
    internal static async Task EnableAsync(HttpClient client, Guid projectId, long version = 0)
    {
        using var saved = await SendAsync(
            client, HttpMethod.Put, SettingsUrl(projectId),
            new { cutDay = (int?)null, billingCompanyId = (Guid?)null, billingAccount = (object?)null, preInvoiceEnabled = true },
            ifMatch: IfMatch(version));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    private static async Task<JsonElement> MarkSupportAsync(HttpClient client, Guid projectId)
    {
        using var response = await SendAsync(client, HttpMethod.Post, SupportUrl(projectId));
        return await JsonOfAsync(response, HttpStatusCode.Created);
    }

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static IEnumerable<string?> Actions(JsonElement charge) =>
        charge.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString());

    [Fact]
    public async Task MarkingAMilestoneOrTheSupportGeneratesItsPreInvoice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await EnableAsync(biller, projectId);

        var advance = await ChargeAsync(biller, projectId, AdvanceMilestone);
        var support = await MarkSupportAsync(biller, projectId);

        var preInvoice = advance.GetProperty("preInvoice");
        Assert.Equal(1, preInvoice.GetProperty("number").GetInt64());
        Assert.Equal("Generated", preInvoice.GetProperty("status").GetString());
        var account = preInvoice.GetProperty("billingAccount");
        Assert.Equal("Bancolombia", account.GetProperty("bankName").GetString());
        Assert.Equal("100-USD", account.GetProperty("accountNumber").GetString());
        Assert.Equal("USD", account.GetProperty("currency").GetString());
        foreach (var name in new[] { "sentAt", "respondedAt", "respondedBy", "comment" })
        {
            Assert.Equal(JsonValueKind.Null, preInvoice.GetProperty(name).ValueKind);
        }

        Assert.Equal(["Void", "RespondPreInvoice", "VoidPreInvoice"], Actions(advance));
        Assert.Equal(2, support.GetProperty("preInvoice").GetProperty("number").GetInt64());
        Assert.Equal(2, await CountAuditEntriesByActionAsync(factory, Generated));
    }

    [Fact]
    public async Task WithTheOptionOffNothingIsGenerated()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);

        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);

        Assert.Equal(JsonValueKind.Null, charge.GetProperty("preInvoice").ValueKind);
        Assert.Equal(["Void", "Invoice"], Actions(charge));
        Assert.Equal(0, await CountAuditEntriesByActionAsync(factory, Generated));
    }

    [Fact]
    public async Task WithoutAnAccountThePreInvoiceSaysSo()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        await ExecuteSqlAsync(
            factory,
            $"UPDATE quotations.quotations SET billing_bank_name = NULL, billing_account_number = NULL WHERE id = '{setup.Quotation.Id}'");
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await EnableAsync(biller, projectId);

        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);

        var preInvoice = charge.GetProperty("preInvoice");
        Assert.Equal("Generated", preInvoice.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, preInvoice.GetProperty("billingAccount").ValueKind);
    }

    private static Task<HttpResponseMessage> ChooseAccountAsync(
        HttpClient client, Guid projectId, string bankName, string accountNumber, long version) =>
        SendAsync(
            client, HttpMethod.Put, SettingsUrl(projectId),
            new
            {
                cutDay = (int?)null,
                billingCompanyId = (Guid?)null,
                billingAccount = new { bankName, accountNumber, currency = "USD" },
            },
            ifMatch: IfMatch(version));

    [Fact]
    public async Task ChoosingTheAccountCompletesTheOnesThatLackedIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        await ExecuteSqlAsync(
            factory,
            $"UPDATE quotations.quotations SET billing_bank_name = NULL, billing_account_number = NULL WHERE id = '{setup.Quotation.Id}'");
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await EnableAsync(biller, projectId);
        var advance = await ChargeAsync(biller, projectId, AdvanceMilestone);
        var support = await MarkSupportAsync(biller, projectId);
        await ExecuteSqlAsync(
            factory,
            $"UPDATE projects.project_pre_invoices SET status = 'Accepted', responded_at = now(), responded_by = 'Member' WHERE charge_id = '{advance.GetProperty("id").GetGuid()}'");

        using var chosen = await ChooseAccountAsync(biller, projectId, "Bancolombia", "100-USD", 1);

        Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        var (accepted, generated) = await PreInvoicesAsync(biller, projectId, advance, support);
        Assert.Equal(2, generated.GetProperty("number").GetInt64());
        Assert.Equal("100-USD", generated.GetProperty("billingAccount").GetProperty("accountNumber").GetString());
        Assert.Equal(JsonValueKind.Null, accepted.GetProperty("billingAccount").ValueKind);
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, "projects.pre_invoice.account_set"));

        // Cambiar después la cuenta de los ajustes no mueve la que ya quedó.
        await ExecuteSqlAsync(
            factory,
            """
            INSERT INTO companies.company_bank_accounts (company_id, ordinal, bank_name, account_number, currency)
            SELECT id, 2, 'Davivienda', '200-USD', 'USD' FROM companies.companies
            """);
        using var changed = await ChooseAccountAsync(biller, projectId, "Davivienda", "200-USD", 2);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var (_, kept) = await PreInvoicesAsync(biller, projectId, advance, support);
        Assert.Equal("100-USD", kept.GetProperty("billingAccount").GetProperty("accountNumber").GetString());
    }

    private static async Task<(JsonElement First, JsonElement Second)> PreInvoicesAsync(
        HttpClient client, Guid projectId, JsonElement first, JsonElement second)
    {
        var charges = (await GetBillingAsync(client, projectId)).GetProperty("charges").EnumerateArray().ToList();
        JsonElement Of(JsonElement charge) => charges
            .Single(listed => listed.GetProperty("id").GetGuid() == charge.GetProperty("id").GetGuid()).GetProperty("preInvoice");
        return (Of(first), Of(second));
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string url)
    {
        using var response = await SendAsync(client, HttpMethod.Get, url);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    /// <summary>El proyecto por horas de <see cref="ProjectChargeDraftsApiTests"/> con la opción activa, sus tres horas y el borrador
    /// abierto. Devuelve el id del borrador.</summary>
    private static async Task<Guid> DraftWithThreeHoursAsync(
        QepApiFactory factory, HttpClient client, ProjectChargeDraftsApiTests.Quoted quoted)
    {
        await ProjectChargeDraftsApiTests.LogThreeAsync(factory, quoted);
        var billing = await GetAsync(client, $"{ProjectsUrl()}/{quoted.Project}/billing");
        await EnableAsync(client, quoted.Project, billing.GetProperty("version").GetInt64());
        using var created = await ProjectChargeDraftsApiTests.CreateDraftAsync(client, quoted.Project);
        return (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("charge").GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Guid projectId, Guid chargeId, long version) =>
        SendAsync(client, HttpMethod.Post, $"{ChargeUrl(projectId, chargeId)}/confirm", ifMatch: IfMatch(version));

    [Fact]
    public async Task ConfirmingHoursGeneratesItsPreInvoice()
    {
        var (database, factory) = await ProjectChargeDraftsApiTests.OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await ProjectChargeDraftsApiTests.OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        using var client = CreateBillingClient(factory);
        var id = await DraftWithThreeHoursAsync(factory, client, quoted);
        var draft = await GetAsync(client, ChargeUrl(quoted.Project, id));

        using var response = await ConfirmAsync(client, quoted.Project, id, 1);
        var confirmed = (await JsonOfAsync(response, HttpStatusCode.OK)).GetProperty("charge");

        Assert.Equal(JsonValueKind.Null, draft.GetProperty("charge").GetProperty("preInvoice").ValueKind);
        var preInvoice = confirmed.GetProperty("preInvoice");
        Assert.Equal(1, preInvoice.GetProperty("number").GetInt64());
        Assert.Equal("Generated", preInvoice.GetProperty("status").GetString());
        Assert.Equal("100-COP", preInvoice.GetProperty("billingAccount").GetProperty("accountNumber").GetString());
        Assert.Equal(287_258.34m, confirmed.GetProperty("total").GetDecimal());
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, Generated));
    }

    [Fact]
    public async Task ARejectedConfirmationSpendsNoNumber()
    {
        var (database, factory) = await ProjectChargeDraftsApiTests.OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await ProjectChargeDraftsApiTests.OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        using var client = CreateBillingClient(factory);
        var id = await DraftWithThreeHoursAsync(factory, client, quoted);
        var entries = (await GetAsync(client, ChargeUrl(quoted.Project, id))).GetProperty("lines").EnumerateArray()
            .Select(line => line.GetProperty("timeEntryId").GetGuid()).ToList();
        using var unmarked = await SendAsync(
            client, HttpMethod.Put, $"{ChargeUrl(quoted.Project, id)}/lines", new { excludedEntryIds = entries }, ifMatch: IfMatch(1));
        Assert.Equal(HttpStatusCode.OK, unmarked.StatusCode);
        using var rejected = await ConfirmAsync(client, quoted.Project, id, 2);
        Assert.Equal("projects.charge.empty", (await ProblemOfAsync(rejected)).Code);
        using var marked = await SendAsync(
            client, HttpMethod.Put, $"{ChargeUrl(quoted.Project, id)}/lines", new { excludedEntryIds = Array.Empty<Guid>() }, ifMatch: IfMatch(2));
        Assert.Equal(HttpStatusCode.OK, marked.StatusCode);

        using var response = await ConfirmAsync(client, quoted.Project, id, 3);

        var confirmed = (await JsonOfAsync(response, HttpStatusCode.OK)).GetProperty("charge");
        Assert.Equal(1, confirmed.GetProperty("preInvoice").GetProperty("number").GetInt64());
    }

    [Fact]
    public async Task WithoutAnAcceptanceItIsNotInvoiced()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await EnableAsync(biller, projectId);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);

        using var rejected = await SendAsync(
            biller, HttpMethod.Put, $"{ChargeUrl(projectId, charge.GetProperty("id").GetGuid())}/invoice",
            new { number = "FV-1024", issuedOn = "2026-12-20" }, ifMatch: IfMatch(charge.GetProperty("version").GetInt64()));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("projects.charge.pre_invoice_not_accepted", (await ProblemOfAsync(rejected)).Code);
    }
}
