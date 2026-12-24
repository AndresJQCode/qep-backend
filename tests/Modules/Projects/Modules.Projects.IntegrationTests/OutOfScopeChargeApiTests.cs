using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectChargeDraftsApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>El cobro de lo hecho fuera del alcance por HTTP contra Postgres (tarjeta 668): un proyecto de precio fijo en COP con «Desarrollo»
/// cotizado a 95.000, una historia nueva gravada al 19 % con 90 minutos y una cotizada con 60. Con 90 minutos son 142.500 de base y 27.075 de
/// IVA.</summary>
public sealed class OutOfScopeChargeApiTests
{
    private sealed record Fixed(Guid Project, Guid Story, Guid Entry, Guid Walter, Guid Epic, IDisposable Setup);

    private static async Task<Fixed> OpenFixedAsync(QepApiFactory factory)
    {
        var setup = await SetUpApprovedWithBillingAsync(
            factory, ProjectBillingMode.Fixed, rates: [new ProjectRoleRate(DevelopmentRole, "Desarrollo", 95_000m)], currency: "COP");
        await PutRolesWithDollarRatesAsync(factory);
        var taxed = await SeedTaxedServiceTypeAsync(factory, "Consultoría", "SRV-CON", taxed: true);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var board = await JsonOfAsync(created, HttpStatusCode.Created);
        var project = board.GetProperty("id").GetGuid();
        var quoted = board.GetProperty("stories").EnumerateArray()
            .Single(story => story.GetProperty("title").GetString() == "Talleres con el cliente");
        var quotedStory = quoted.GetProperty("id").GetGuid();
        var epic = quoted.GetProperty("epicId").GetGuid();
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_stories SET service_type_id = '{taxed}' WHERE id = '{quotedStory}'");
        var story = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_stories
                (id, tenant_id, project_id, epic_id, number, title, "column", out_of_scope, service_type_id, activity_count, created_at, updated_at)
            VALUES ('{story}', '{TenantId}', '{project}', '{epic}', 99, 'Filtro por sede', 'ToDo', true, '{taxed}', 0, now(), now())
            """);
        var walter = setup.Members.Worker.MembershipId;
        using var billing = CreateBillingReader(factory);
        using var team = await SendAsync(
            billing, HttpMethod.Put, $"{ProjectsUrl()}/{project}/team",
            new { members = new[] { new { memberId = walter, roleId = DevelopmentRole } } }, ifMatch: "\"0\"");
        Assert.Equal(HttpStatusCode.OK, team.StatusCode);
        var entry = await SeedEntryAsync(factory, project, story, walter, "2026-12-10", 90);
        await SeedEntryAsync(factory, project, quotedStory, walter, "2026-12-10", 60);
        return new Fixed(project, story, entry, walter, epic, setup);
    }

    private static string OutOfScopeUrl(Guid project, string tenantId = TenantId) =>
        $"{ProjectsUrl(tenantId)}/{project}/charges/out-of-scope";

    private static string ChargeUrl(Guid project, Guid charge, string suffix) =>
        $"{ProjectsUrl()}/{project}/charges/{charge}{suffix}";

    private static async Task<JsonElement> CreateAsync(HttpClient client, Guid project)
    {
        using var response = await SendAsync(
            client, HttpMethod.Post, OutOfScopeUrl(project), evidenceFile: "projects_charge_out_of_scope_created.json");
        var detail = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.EndsWith(
            $"/projects/{project}/charges/{detail.GetProperty("charge").GetProperty("id").GetGuid()}", response.Headers.Location!.ToString());
        return detail;
    }

    private static Guid ChargeId(JsonElement detail) => detail.GetProperty("charge").GetProperty("id").GetGuid();

    private static async Task<JsonElement> ConfirmAsync(HttpClient client, Guid project, Guid charge, long version)
    {
        using var response = await SendAsync(client, HttpMethod.Post, ChargeUrl(project, charge, "/confirm"), ifMatch: $"\"{version}\"");
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> SetLinesAsync(HttpClient client, Guid project, Guid charge, long version, object body)
    {
        using var response = await SendAsync(client, HttpMethod.Put, ChargeUrl(project, charge, "/lines"), body, ifMatch: $"\"{version}\"");
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> AcceptAsync(HttpClient client, Guid project, Guid charge, long version)
    {
        using var response = await SendAsync(
            client, HttpMethod.Post, ChargeUrl(project, charge, "/pre-invoice/respond"), new { answer = "Accepted", comment = (string?)null },
            ifMatch: $"\"{version}\"");
        return await JsonOfAsync(response);
    }

    private static Task<HttpResponseMessage> InvoiceAsync(HttpClient client, Guid project, Guid charge, long version) =>
        SendAsync(
            client, HttpMethod.Put, ChargeUrl(project, charge, "/invoice"), new { number = "FV-1024", issuedOn = "2026-12-20" },
            ifMatch: $"\"{version}\"");

    private static async Task<JsonElement> BillingAsync(HttpClient client, Guid project)
    {
        using var response = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{project}/billing");
        return await JsonOfAsync(response);
    }

    private static long VersionOf(JsonElement element) => element.GetProperty("version").GetInt64();

    private static string[] ActionsOf(JsonElement charge) =>
        [.. charge.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()!)];

    [Fact]
    public async Task TheDraftBringsOnlyWhatWasAskedOutsideTheScope()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await OpenFixedAsync(factory);
        using var ___ = project.Setup;
        using var client = CreateBillingClient(factory);
        Assert.Contains("CreateOutOfScopeCharge", ActionsOf(await BillingAsync(client, project.Project)));

        var detail = await CreateAsync(client, project.Project);

        var charge = detail.GetProperty("charge");
        Assert.Equal("OutOfScope", charge.GetProperty("kind").GetString());
        Assert.Equal("Draft", charge.GetProperty("status").GetString());
        Assert.Equal("Fuera del alcance cotizado", charge.GetProperty("concept").GetString());
        Assert.Equal(JsonValueKind.Null, charge.GetProperty("periodFrom").ValueKind);
        Assert.Equal(JsonValueKind.Null, charge.GetProperty("periodTo").ValueKind);
        Assert.Equal((142_500m, 27_075m, 169_575m), (Money(charge, "base"), Money(charge, "taxAmount"), Money(charge, "total")));
        Assert.Equal(project.Entry, Assert.Single(detail.GetProperty("lines").EnumerateArray().ToList()).GetProperty("timeEntryId").GetGuid());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("advance").ValueKind);
        var phase = detail.GetProperty("phases").EnumerateArray()
            .Single(row => row.GetProperty("epicId").ValueKind != JsonValueKind.Null && row.GetProperty("epicId").GetGuid() == project.Epic);
        Assert.Equal(JsonValueKind.Null, phase.GetProperty("estimated").ValueKind);
        Assert.Equal(JsonValueKind.Null, phase.GetProperty("percent").ValueKind);
        Assert.False(phase.GetProperty("overEstimate").GetBoolean());
        Assert.DoesNotContain("CreateOutOfScopeCharge", ActionsOf(await BillingAsync(client, project.Project)));
    }

    [Fact]
    public async Task WithoutThePermissionOrFromAnotherCompanyItIs403()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await OpenFixedAsync(factory);
        using var ___ = project.Setup;
        await SeedTenantAsync(factory, OtherTenantId);
        using var manager = CreateManager(factory);
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        using var withoutPermission = await SendAsync(manager, HttpMethod.Post, OutOfScopeUrl(project.Project));
        using var otherTenant = await SendAsync(outsider, HttpMethod.Post, OutOfScopeUrl(project.Project));

        Assert.Equal(HttpStatusCode.Forbidden, withoutPermission.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
    }

    [Fact]
    public async Task ConfirmingGeneratesItsPreInvoiceAndOnlyTheAcceptedOneIsInvoiced()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await OpenFixedAsync(factory);
        using var ___ = project.Setup;
        using var client = CreateBillingClient(factory);
        var id = ChargeId(await CreateAsync(client, project.Project));
        var noted = await SetLinesAsync(
            client, project.Project, id, 1, new { excludedEntryIds = Array.Empty<Guid>(), note = "  Filtro por sede  " });

        var confirmed = (await ConfirmAsync(client, project.Project, id, VersionOf(noted.GetProperty("charge")))).GetProperty("charge");
        using var rejected = await InvoiceAsync(client, project.Project, id, VersionOf(confirmed));
        var accepted = await AcceptAsync(client, project.Project, id, VersionOf(confirmed));
        using var invoiced = await InvoiceAsync(client, project.Project, id, VersionOf(accepted));

        Assert.Equal("Filtro por sede", confirmed.GetProperty("note").GetString());
        Assert.Equal("Generated", confirmed.GetProperty("preInvoice").GetProperty("status").GetString());
        Assert.DoesNotContain("Invoice", ActionsOf(confirmed));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("projects.charge.pre_invoice_not_accepted", (await ProblemOfAsync(rejected)).Code);
        Assert.Equal("Invoiced", (await JsonOfAsync(invoiced)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task WhatWasTakenOutCanComeBackOrGoesToTheNextOne()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await OpenFixedAsync(factory);
        using var ___ = project.Setup;
        var second = await SeedEntryAsync(factory, project.Project, project.Story, project.Walter, "2026-12-11", 30);
        using var client = CreateBillingClient(factory);
        var draft = await CreateAsync(client, project.Project);
        var id = ChargeId(draft);
        var total = Money(draft.GetProperty("charge"), "total");

        var without = await SetLinesAsync(client, project.Project, id, 1, new { excludedEntryIds = new[] { second } });
        var back = await SetLinesAsync(
            client, project.Project, id, VersionOf(without.GetProperty("charge")), new { excludedEntryIds = Array.Empty<Guid>() });
        var again = await SetLinesAsync(
            client, project.Project, id, VersionOf(back.GetProperty("charge")), new { excludedEntryIds = new[] { second } });
        await ConfirmAsync(client, project.Project, id, VersionOf(again.GetProperty("charge")));
        var next = await CreateAsync(client, project.Project);

        Assert.True(Money(without.GetProperty("charge"), "total") < total);
        Assert.Equal(total, Money(back.GetProperty("charge"), "total"));
        Assert.Equal([second], next.GetProperty("lines").EnumerateArray().Select(line => line.GetProperty("timeEntryId").GetGuid()));
    }

    [Fact]
    public async Task ThePaymentPlanDoesNotMove()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await OpenFixedAsync(factory);
        using var ___ = project.Setup;
        using var client = CreateBillingClient(factory);
        var before = await BillingAsync(client, project.Project);
        var id = ChargeId(await CreateAsync(client, project.Project));
        var confirmed = (await ConfirmAsync(client, project.Project, id, 1)).GetProperty("charge");
        var accepted = await AcceptAsync(client, project.Project, id, VersionOf(confirmed));
        using var invoiced = await InvoiceAsync(client, project.Project, id, VersionOf(accepted));
        await JsonOfAsync(invoiced);

        var after = await BillingAsync(client, project.Project);

        foreach (var property in new[] { "milestones", "support" })
        {
            Assert.Equal(before.GetProperty(property).GetRawText(), after.GetProperty(property).GetRawText());
        }

        var (totalsBefore, totalsAfter) = (before.GetProperty("totals"), after.GetProperty("totals"));
        Assert.Equal(Money(totalsBefore, "agreed"), Money(totalsAfter, "agreed"));
        Assert.Equal(Money(totalsBefore, "pending"), Money(totalsAfter, "pending"));
        Assert.Equal(Money(totalsBefore, "charged") + 142_500m, Money(totalsAfter, "charged"));
    }
}
