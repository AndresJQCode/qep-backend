using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using static Modules.Projects.IntegrationTests.ProjectChargeDraftsApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Editar y confirmar el borrador de cobro por horas, borrarlo y anularlo, contra Postgres (spec 2026-12-23, tarjeta 651).</summary>
public sealed class ProjectChargeConfirmationApiTests
{
    private static string ChargeUrl(Guid projectId, Guid chargeId, string tenantId = TenantId) =>
        $"{ProjectsUrl(tenantId)}/{projectId}/charges/{chargeId}";

    private static string IfMatch(long version) => $"\"{version}\"";

    private static async Task<JsonElement> SetLinesAsync(HttpClient client, Guid project, Guid charge, long version, params Guid[] excluded)
    {
        using var response = await SendAsync(
            client, HttpMethod.Put, $"{ChargeUrl(project, charge)}/lines", new { excludedEntryIds = excluded }, ifMatch: IfMatch(version));
        return await JsonOfAsync(response);
    }

    private static List<(Guid Entry, bool Included)> IncludedOf(JsonElement detail) =>
        [.. detail.GetProperty("lines").EnumerateArray()
            .Select(line => (line.GetProperty("timeEntryId").GetGuid(), line.GetProperty("included").GetBoolean()))];

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Guid project, Guid charge, long version = 1) =>
        SendAsync(client, HttpMethod.Post, $"{ChargeUrl(project, charge)}/confirm", ifMatch: IfMatch(version));

    private static async Task<JsonElement> ConfirmedAsync(HttpClient client, Guid project, Guid charge, long version = 1)
    {
        using var response = await ConfirmAsync(client, project, charge, version);
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> BillingOfAsync(HttpClient client, Guid project)
    {
        using var response = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{project}/billing");
        return await JsonOfAsync(response);
    }

    private static List<Guid> EntriesOf(JsonElement detail, string list) =>
        [.. detail.GetProperty(list).EnumerateArray().Select(row => row.GetProperty("timeEntryId").GetGuid())];

    [Fact]
    public async Task WhatWasUnmarkedOrUnpriceableComesInTheNextDraft()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        var (late, exempt, taxed) = await LogThreeAsync(factory, quoted);
        var stranger = (await SeedMemberAsync(factory, "Iván Invitado", "ivan@example.com", "Active", "board_worker")).MembershipId;
        var noRole = await SeedEntryAsync(factory, quoted.Project, quoted.Workshops, stranger, "2026-12-12", 60);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, quoted.Project);
        await SetLinesAsync(client, quoted.Project, id, 1, exempt);

        var confirmed = await ConfirmedAsync(client, quoted.Project, id, version: 2);
        var next = await ChargeAsync(client, quoted.Project, await DraftIdAsync(client, quoted.Project));

        Assert.Equal("Confirmed", confirmed.GetProperty("charge").GetProperty("status").GetString());
        Assert.Equal([late, taxed], EntriesOf(confirmed, "lines"));
        Assert.Empty(confirmed.GetProperty("unpriceable").EnumerateArray());
        Assert.Equal([exempt], EntriesOf(next, "lines"));
        Assert.Equal([noRole], EntriesOf(next, "unpriceable"));
        Assert.Equal(174_166.67m, Money(next.GetProperty("phases")[0], "billed"));
    }

    [Fact]
    public async Task AnExcludedHourThatLosesItsRateStaysExcluded()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await PriceTheBlankHourAsync(factory, ready);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, ready.Project);
        await SetLinesAsync(client, ready.Project, id, 1, ready.Entry);

        using var manager = CreateManager(factory);
        using var rates = await SendAsync(manager, HttpMethod.Put, $"{ProjectsUrl()}/roles", new
        {
            roles = new[]
            {
                new { id = DevelopmentRole, name = "Desarrollo", archived = false, rates = new[] { new { currency = "USD", hourlyRate = 35m } } },
                new { id = DesignRole, name = "Diseño", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 80_000m }, new { currency = "USD", hourlyRate = 28m } } },
                new { id = SupportRole, name = "Soporte", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 60_000m } } },
            },
        });
        Assert.Equal(HttpStatusCode.OK, rates.StatusCode);
        var withoutRate = await ChargeAsync(client, ready.Project, id);

        Assert.Empty(withoutRate.GetProperty("lines").EnumerateArray());
        var unpriceable = Assert.Single(withoutRate.GetProperty("unpriceable").EnumerateArray());
        Assert.Equal(ready.Entry, unpriceable.GetProperty("timeEntryId").GetGuid());
        Assert.Equal("NoRate", unpriceable.GetProperty("reason").GetString());
        Assert.True(unpriceable.GetProperty("excluded").GetBoolean());

        // La pantalla reenvía la lista completa, con la hora sin precio que venía desmarcada: la misma lista no cambia nada.
        var saved = await SetLinesAsync(client, ready.Project, id, 2, ready.Entry);
        Assert.Equal(2, saved.GetProperty("charge").GetProperty("version").GetInt64());

        await PutRolesWithDollarRatesAsync(factory);
        var priced = await ChargeAsync(client, ready.Project, id);

        Assert.Equal([(ready.Entry, false)], IncludedOf(priced));
        Assert.Empty(priced.GetProperty("unpriceable").EnumerateArray());
    }

    [Fact]
    public async Task ChangingRatesRolesServiceTypesOrTheCompanyDoesNotMoveAConfirmedCharge()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await PriceTheBlankHourAsync(factory, ready);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, ready.Project);
        var confirmed = await ConfirmedAsync(client, ready.Project, id);
        var billingBefore = await BillingOfAsync(client, ready.Project);
        Assert.Equal(142_800m, Money(confirmed.GetProperty("charge"), "total"));

        var exemptType = await SeedTaxedServiceTypeAsync(factory, "Capacitación", "SRV-CAP", taxed: false);
        using var manager = CreateManager(factory);
        using var rates = await SendAsync(manager, HttpMethod.Put, $"{ProjectsUrl()}/roles", new
        {
            roles = new[]
            {
                new { id = DevelopmentRole, name = "Ingeniería", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 200_000m } } },
                new { id = DesignRole, name = "Diseño", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 80_000m } } },
                new { id = SupportRole, name = "Soporte", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 60_000m } } },
            },
        });
        Assert.Equal(HttpStatusCode.OK, rates.StatusCode);
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_team_members SET role_id = '{DesignRole}' WHERE project_id = '{ready.Project}'");
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_stories SET service_type_id = '{exemptType}' WHERE id = '{ready.Story}'");
        await ExecuteSqlAsync(factory, $"UPDATE companies.companies SET charges_vat = false WHERE id = '{ready.Company}'");

        var after = await ChargeAsync(client, ready.Project, id);
        var billingAfter = await BillingOfAsync(client, ready.Project);

        Assert.Equal(confirmed.GetRawText(), after.GetRawText());
        Assert.Equal(billingBefore.GetProperty("charges").GetRawText(), billingAfter.GetProperty("charges").GetRawText());
        Assert.Equal(billingBefore.GetProperty("totals").GetRawText(), billingAfter.GetProperty("totals").GetRawText());
        await SeedEntryAsync(factory, ready.Project, ready.Story, ready.Worker.MembershipId, "2026-12-21", 30);
        var next = await ChargeAsync(client, ready.Project, await DraftIdAsync(client, ready.Project));
        Assert.Equal(120_000m, Money(Assert.Single(next.GetProperty("phases").EnumerateArray()), "billed"));
    }

    [Fact]
    public async Task PassingTheEstimateWarnsAndLetsConfirm()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        await SeedEntryAsync(factory, quoted.Project, quoted.Workshops, quoted.Walter, "2026-12-10", 1_000);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, quoted.Project);
        var before = (await ChargeAsync(client, quoted.Project, id)).GetProperty("phases")[0];

        var after = (await ConfirmedAsync(client, quoted.Project, id)).GetProperty("phases")[0];

        foreach (var phase in new[] { before, after })
        {
            Assert.Equal(104.17m, Money(phase, "percent"));
            Assert.True(phase.GetProperty("overEstimate").GetBoolean());
        }
    }

    [Fact]
    public async Task ADraftWithEverythingUnmarkedIsEmpty()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await PriceTheBlankHourAsync(factory, ready);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, ready.Project);
        await SetLinesAsync(client, ready.Project, id, 1, ready.Entry);

        using var response = await ConfirmAsync(client, ready.Project, id, version: 2);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("projects.charge.empty", (await ProblemOfAsync(response)).Code);
        Assert.Equal("Draft", (await ChargeAsync(client, ready.Project, id)).GetProperty("charge").GetProperty("status").GetString());
    }

    [Fact]
    public async Task TwoConfirmationsAtOnceLeaveOne()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await PriceTheBlankHourAsync(factory, ready);
        using var first = CreateBillingClient(factory);
        using var second = CreateBillingClient(factory);
        var id = await DraftIdAsync(first, ready.Project);

        var responses = await Task.WhenAll(ConfirmAsync(first, ready.Project, id), ConfirmAsync(second, ready.Project, id));

        await AssertRaceStatusesAsync(factory, [HttpStatusCode.OK, HttpStatusCode.PreconditionFailed], responses);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.charge.confirmed", id.ToString()));
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    private static async Task<List<string?>> HourStatesAsync(HttpClient reader, Guid project)
    {
        using var hours = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}/{project}/time-entries");
        return [.. (await JsonOfAsync(hours)).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("state").GetString())];
    }

    [Fact]
    public async Task DeletingTheDraftReleasesItsHours()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await PriceTheBlankHourAsync(factory, ready);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, ready.Project);

        using var response = await SendAsync(client, HttpMethod.Delete, ChargeUrl(ready.Project, id), ifMatch: IfMatch(1));
        var billing = await JsonOfAsync(response);

        Assert.Empty(billing.GetProperty("charges").EnumerateArray());
        Assert.Contains("CreateChargeDraft", billing.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
        using var reader = CreateBillingReader(factory);
        Assert.Equal(["Unbilled"], await HourStatesAsync(reader, ready.Project));
        var next = await ChargeAsync(client, ready.Project, await DraftIdAsync(client, ready.Project));
        Assert.Equal([ready.Entry], EntriesOf(next, "lines"));
    }

    [Fact]
    public async Task VoidingReleasesTheHoursAndKeepsTheLines()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await PriceTheBlankHourAsync(factory, ready);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, ready.Project);
        await ConfirmedAsync(client, ready.Project, id);

        using var response = await SendAsync(
            client, HttpMethod.Post, $"{ChargeUrl(ready.Project, id)}/void", new { reason = "No va" }, ifMatch: IfMatch(2));

        Assert.Equal("Voided", (await JsonOfAsync(response)).GetProperty("status").GetString());
        using var reader = CreateBillingReader(factory);
        Assert.Equal(["Unbilled"], await HourStatesAsync(reader, ready.Project));
        using var worker = CreateWorkerClient(factory, ready.Worker);
        var entryUrl = $"{ProjectsUrl()}/{ready.Project}/stories/{ready.Story}/time-entries/{ready.Entry}";
        using var edited = await SendAsync(worker, HttpMethod.Put, entryUrl, new { date = "2026-12-20", minutes = 30 });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        using var deleted = await SendAsync(worker, HttpMethod.Delete, entryUrl);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var voided = await ChargeAsync(client, ready.Project, id);
        Assert.Equal([ready.Entry], EntriesOf(voided, "lines"));
        Assert.Equal(142_800m, Money(voided.GetProperty("charge"), "total"));
    }

    private static List<string?> ActionsOf(JsonElement charge) =>
        [.. charge.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString())];

    [Fact]
    public async Task ADraftOffersEditLinesConfirmAndDelete()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        using var client = CreateBillingClient(factory);

        var detail = await ChargeAsync(client, ready.Project, await DraftIdAsync(client, ready.Project));

        Assert.Equal(["EditLines", "Confirm", "Delete"], ActionsOf(detail.GetProperty("charge")));
    }

    [Fact]
    public async Task AConfirmedChargeIsInvoicedAndPaid()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await PriceTheBlankHourAsync(factory, ready);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, ready.Project);
        var confirmed = (await ConfirmedAsync(client, ready.Project, id)).GetProperty("charge");

        using var invoiced = await SendAsync(
            client, HttpMethod.Put, $"{ChargeUrl(ready.Project, id)}/invoice", new { number = "FV-100", issuedOn = "2026-12-22" },
            ifMatch: IfMatch(2));
        var afterInvoice = await JsonOfAsync(invoiced);
        using var paid = await SendAsync(
            client, HttpMethod.Put, $"{ChargeUrl(ready.Project, id)}/payment", new { paidOn = "2026-12-22" }, ifMatch: IfMatch(3));
        var afterPayment = await JsonOfAsync(paid);

        Assert.Equal(["Void", "Invoice"], ActionsOf(confirmed));
        Assert.Equal(["EditInvoice", "RemoveInvoice", "MarkPaid"], ActionsOf(afterInvoice));
        Assert.Equal(["EditPayment", "RemovePayment"], ActionsOf(afterPayment));
        Assert.Equal("Paid", afterPayment.GetProperty("status").GetString());
        var totals = (await BillingOfAsync(client, ready.Project)).GetProperty("totals");
        Assert.Equal(120_000m, Money(totals, "charged"));
        Assert.Equal(120_000m, Money(totals, "paid"));
        var detail = await ChargeAsync(client, ready.Project, id);
        Assert.Equal([ready.Entry], EntriesOf(detail, "lines"));
    }

    [Fact]
    public async Task AConfirmedHourIsBilled()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await PriceTheBlankHourAsync(factory, ready);
        using var client = CreateBillingClient(factory);
        await ConfirmedAsync(client, ready.Project, await DraftIdAsync(client, ready.Project));
        using var worker = CreateWorkerClient(factory, ready.Worker);

        using var edited = await SendAsync(
            worker, HttpMethod.Put, $"{ProjectsUrl()}/{ready.Project}/stories/{ready.Story}/time-entries/{ready.Entry}",
            new { date = "2026-12-20", minutes = 30 });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, edited.StatusCode);
        Assert.Equal("projects.time_entry.billed", (await ProblemOfAsync(edited)).Code);
    }

    [Theory]
    [InlineData("PUT", "/lines")]
    [InlineData("POST", "/confirm")]
    [InlineData("DELETE", "")]
    public async Task TheDraftRoutesRejectWhoMayNotAndStaleOrMissingVersions(string method, string suffix)
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var ready = await ReadyBlankAsync(factory);
        using var client = CreateBillingClient(factory);
        using var manager = CreateManager(factory);
        using var stranger = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);
        var id = await DraftIdAsync(client, ready.Project);
        var url = ChargeUrl(ready.Project, id) + suffix;
        object? body = method == "PUT" ? new { excludedEntryIds = Array.Empty<Guid>() } : null;
        var verb = new HttpMethod(method);

        using var withoutPermission = await SendAsync(manager, verb, url, body, ifMatch: IfMatch(1));
        using var otherTenant = await SendAsync(stranger, verb, url, body, ifMatch: IfMatch(1));
        using var missing = await SendAsync(client, verb, ChargeUrl(ready.Project, Guid.CreateVersion7()) + suffix, body, ifMatch: IfMatch(1));
        using var stale = await SendAsync(client, verb, url, body, ifMatch: IfMatch(9));
        using var unversioned = await SendAsync(client, verb, url, body);

        Assert.Equal(HttpStatusCode.Forbidden, withoutPermission.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionRequired, unversioned.StatusCode);
    }

    [Fact]
    public async Task UnmarkingALineTakesItOutOfTheTotal()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        var (late, exempt, taxed) = await LogThreeAsync(factory, quoted);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, quoted.Project);

        var without = await SetLinesAsync(client, quoted.Project, id, 1, exempt);

        Assert.Equal(207_258.34m, Money(without.GetProperty("charge"), "total"));
        Assert.Equal(0m, Money(without.GetProperty("charge"), "exemptBase"));
        Assert.Equal([(late, true), (taxed, true), (exempt, false)], IncludedOf(without));
        Assert.Equal(174_166.67m, Money(without.GetProperty("phases")[0], "thisCharge"));

        var back = await SetLinesAsync(client, quoted.Project, id, 2);

        Assert.Equal(287_258.34m, Money(back.GetProperty("charge"), "total"));
        Assert.All(IncludedOf(back), line => Assert.True(line.Included));
        Assert.Equal(3, back.GetProperty("charge").GetProperty("version").GetInt64());
    }
}
