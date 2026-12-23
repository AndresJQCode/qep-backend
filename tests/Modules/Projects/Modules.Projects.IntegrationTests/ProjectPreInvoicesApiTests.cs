using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using Npgsql;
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

        Assert.Equal(["Void", "SendPreInvoice", "RespondPreInvoice", "VoidPreInvoice"], Actions(advance));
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

    private static string PreInvoiceUrl(Guid projectId, Guid chargeId) => $"{ChargeUrl(projectId, chargeId)}/pre-invoice";

    private static Guid IdOf(JsonElement charge) => charge.GetProperty("id").GetGuid();

    private static long VersionOf(JsonElement charge) => charge.GetProperty("version").GetInt64();

    private static Task<HttpResponseMessage> GenerateAsync(HttpClient client, Guid projectId, JsonElement charge) =>
        SendAsync(client, HttpMethod.Post, PreInvoiceUrl(projectId, IdOf(charge)), ifMatch: IfMatch(VersionOf(charge)));

    private static async Task<JsonElement> GeneratedAsync(HttpClient client, Guid projectId, JsonElement charge)
    {
        using var response = await GenerateAsync(client, projectId, charge);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static Task<HttpResponseMessage> RespondAsync(
        HttpClient client, Guid projectId, JsonElement charge, string answer, string? comment = null) =>
        SendAsync(
            client, HttpMethod.Post, $"{PreInvoiceUrl(projectId, IdOf(charge))}/respond", new { answer, comment },
            ifMatch: IfMatch(VersionOf(charge)));

    private static async Task<JsonElement> RespondedAsync(
        HttpClient client, Guid projectId, JsonElement charge, string answer, string? comment = null)
    {
        using var response = await RespondAsync(client, projectId, charge, answer, comment);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static Task<HttpResponseMessage> InvoiceAsync(HttpClient client, Guid projectId, JsonElement charge) =>
        SendAsync(
            client, HttpMethod.Put, $"{ChargeUrl(projectId, IdOf(charge))}/invoice",
            new { number = "FV-1024", issuedOn = "2026-12-20" }, ifMatch: IfMatch(VersionOf(charge)));

    private static async Task<JsonElement> InvoicedAsync(HttpClient client, Guid projectId, JsonElement charge)
    {
        using var response = await InvoiceAsync(client, projectId, charge);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task<JsonElement> PaidAsync(HttpClient client, Guid projectId, JsonElement charge)
    {
        using var response = await SendAsync(
            client, HttpMethod.Put, $"{ChargeUrl(projectId, IdOf(charge))}/payment", new { paidOn = "2026-12-21", note = (string?)null },
            ifMatch: IfMatch(VersionOf(charge)));
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task<long> ScalarAsync(QepApiFactory factory, string sql)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task AcceptingOpensTheInvoice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await EnableAsync(biller, projectId);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);
        using var before = await InvoiceAsync(biller, projectId, charge);
        Assert.Equal("projects.charge.pre_invoice_not_accepted", (await ProblemOfAsync(before)).Code);

        var accepted = await RespondedAsync(biller, projectId, charge, "Accepted");

        var preInvoice = accepted.GetProperty("preInvoice");
        Assert.Equal("Accepted", preInvoice.GetProperty("status").GetString());
        Assert.Equal("Member", preInvoice.GetProperty("respondedBy").GetString());
        Assert.NotEqual(default, preInvoice.GetProperty("respondedAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, preInvoice.GetProperty("comment").ValueKind);
        Assert.Equal(["Void", "VoidPreInvoice", "Invoice"], Actions(accepted));
        // Quién fue queda en la auditoría: la persona que llamó.
        Assert.Equal(
            1,
            await ScalarAsync(
                factory,
                $"SELECT count(*) FROM audit.entries WHERE action = 'projects.pre_invoice.responded' AND actor_id = '{setup.Members.Lead.UserId}'"));
        var invoiced = await InvoicedAsync(biller, projectId, accepted);
        Assert.Equal("Invoiced", invoiced.GetProperty("status").GetString());
        using var late = await SendAsync(
            biller, HttpMethod.Post, $"{PreInvoiceUrl(projectId, IdOf(invoiced))}/void", Reason, ifMatch: IfMatch(VersionOf(invoiced)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, late.StatusCode);
        Assert.Equal("projects.pre_invoice.closed", (await ProblemOfAsync(late)).Code);
    }

    [Fact]
    public async Task AskingForChangesNeedsAnotherNumber()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        var other = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ApproveWithBillingAsync(factory, other.Id, ProjectBillingMode.Fixed);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = other.Id, name = "Tienda en línea", responsibleMemberId = setup.Members.Worker.MembershipId });
        var otherId = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var biller = CreateBiller(factory, setup);
        await EnableAsync(biller, projectId);
        await EnableAsync(biller, otherId);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);

        var changes = await RespondedAsync(biller, projectId, charge, "ChangesRequested", "Falta la orden de compra");

        Assert.Equal("ChangesRequested", changes.GetProperty("preInvoice").GetProperty("status").GetString());
        Assert.Equal("Falta la orden de compra", changes.GetProperty("preInvoice").GetProperty("comment").GetString());
        Assert.Equal(["Void", "GeneratePreInvoice"], Actions(changes));
        var again = await GeneratedAsync(biller, projectId, changes);
        Assert.Equal(2, again.GetProperty("preInvoice").GetProperty("number").GetInt64());
        Assert.Equal("Generated", again.GetProperty("preInvoice").GetProperty("status").GetString());
        var elsewhere = await ChargeAsync(biller, otherId, AdvanceMilestone);
        Assert.Equal(3, elsewhere.GetProperty("preInvoice").GetProperty("number").GetInt64());
    }

    [Fact]
    public async Task VoidingTheChargeVoidsItsPreInvoice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await EnableAsync(biller, projectId);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);

        using var response = await VoidChargeAsync(biller, projectId, IdOf(charge), Reason, IfMatch(VersionOf(charge)));

        var voided = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("Voided", voided.GetProperty("preInvoice").GetProperty("status").GetString());
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, "projects.pre_invoice.voided"));
        var marked = await ChargeAsync(biller, projectId, AdvanceMilestone);
        Assert.Equal(2, marked.GetProperty("preInvoice").GetProperty("number").GetInt64());
        Assert.Equal("Generated", marked.GetProperty("preInvoice").GetProperty("status").GetString());
    }

    [Fact]
    public async Task TurningTheOptionOnDoesNotTouchWhatWasThere()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var invoiced = await InvoicedAsync(biller, projectId, await ChargeAsync(biller, projectId, AdvanceMilestone));
        var paid = await PaidAsync(
            biller, projectId, await InvoicedAsync(biller, projectId, await ChargeAsync(biller, projectId, ClosingMilestone)));
        var ready = await MarkSupportAsync(biller, projectId);

        await EnableAsync(biller, projectId);

        var charges = (await GetBillingAsync(biller, projectId)).GetProperty("charges").EnumerateArray().ToList();
        JsonElement Now(JsonElement charge) => charges.Single(listed => IdOf(listed) == IdOf(charge));
        Assert.Equal(invoiced.GetRawText(), Now(invoiced).GetRawText());
        Assert.Equal(paid.GetRawText(), Now(paid).GetRawText());
        Assert.Equal(["Void", "GeneratePreInvoice"], Actions(Now(ready)));
        Assert.Equal("Paid", (await PaidAsync(biller, projectId, invoiced)).GetProperty("status").GetString());
        var generated = await GeneratedAsync(biller, projectId, Now(ready));
        Assert.Equal(1, generated.GetProperty("preInvoice").GetProperty("number").GetInt64());
    }

    [Fact]
    public async Task TurningTheOptionOffLetsItInvoice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await EnableAsync(biller, projectId);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);
        using var disabled = await SendAsync(
            biller, HttpMethod.Put, SettingsUrl(projectId),
            new { cutDay = (int?)null, billingCompanyId = (Guid?)null, billingAccount = (object?)null, preInvoiceEnabled = false },
            ifMatch: IfMatch(1));
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);

        var invoiced = await InvoicedAsync(biller, projectId, charge);

        Assert.Equal("Invoiced", invoiced.GetProperty("status").GetString());
        Assert.Equal("Generated", invoiced.GetProperty("preInvoice").GetProperty("status").GetString());
    }

    private static IEnumerable<(string Url, object? Body)> Routes(Guid projectId, Guid chargeId) =>
    [
        (PreInvoiceUrl(projectId, chargeId), null),
        ($"{PreInvoiceUrl(projectId, chargeId)}/respond", new { answer = "Accepted", comment = (string?)null }),
        ($"{PreInvoiceUrl(projectId, chargeId)}/void", Reason),
    ];

    [Fact]
    public async Task TheVersionOfTheChargeIsRequired()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await EnableAsync(biller, projectId);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);

        foreach (var (url, body) in Routes(projectId, IdOf(charge)))
        {
            using var missing = await SendAsync(biller, HttpMethod.Post, url, body);
            using var stale = await SendAsync(biller, HttpMethod.Post, url, body, ifMatch: IfMatch(9));
            Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }
    }

    [Fact]
    public async Task WithoutThePermissionOrFromAnotherCompanyItIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        var otherProject = await InsertBlankProjectAsync(factory, setup.Members.Lead.MembershipId);
        using var biller = CreateBiller(factory, setup);
        await EnableAsync(biller, projectId);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);
        using var manager = CreateManager(factory);
        using var stranger = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        foreach (var (url, body) in Routes(projectId, IdOf(charge)))
        {
            using var withoutPermission = await SendAsync(manager, HttpMethod.Post, url, body, ifMatch: IfMatch(2));
            using var otherTenant = await SendAsync(stranger, HttpMethod.Post, url, body, ifMatch: IfMatch(2));
            Assert.Equal(HttpStatusCode.Forbidden, withoutPermission.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        }

        foreach (var (url, body) in Routes(otherProject, IdOf(charge)))
        {
            using var notThere = await SendAsync(biller, HttpMethod.Post, url, body, ifMatch: IfMatch(2));
            Assert.Equal(HttpStatusCode.NotFound, notThere.StatusCode);
            Assert.Equal("projects.charge.not_found", (await ProblemOfAsync(notThere)).Code);
        }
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
