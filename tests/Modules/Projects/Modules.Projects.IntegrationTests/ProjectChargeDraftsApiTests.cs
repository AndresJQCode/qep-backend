using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Las rutas del borrador de cobro por horas contra Postgres (spec 2026-12-23, tarjeta 650).</summary>
public sealed class ProjectChargeDraftsApiTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static string DraftsUrl(Guid projectId, string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/{projectId}/charges/drafts";

    // Los ayudantes internos también los usa ProjectChargeConfirmationApiTests (tarjeta 651).
    internal static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    internal static Task<HttpResponseMessage> CreateDraftAsync(HttpClient client, Guid projectId, string through = "2026-12-22") =>
        SendAsync(client, HttpMethod.Post, DraftsUrl(projectId), new { through });

    /// <summary>Un proyecto en blanco con su empresa que factura y una hora sin cobrar de 60 minutos.</summary>
    internal sealed record Ready(Guid Project, Guid Company, Guid Entry, Guid Story, Member Worker);

    internal static async Task<Ready> ReadyBlankAsync(QepApiFactory factory, string date = "2026-12-20", bool chargesVat = true)
    {
        var members = await SeedMembersAsync(factory);
        var project = await InsertBlankProjectAsync(factory, members.Lead.MembershipId);
        var company = await SeedCompanyAsync(factory, Tenant, chargesVat);
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_billing_settings (project_id, tenant_id, version, billing_company_id, created_at, updated_at)
            VALUES ('{project}', '{TenantId}', 1, '{company}', now(), now())
            """);
        var story = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_stories (id, tenant_id, project_id, number, title, "column", out_of_scope, activity_count, created_at, updated_at)
            VALUES ('{story}', '{TenantId}', '{project}', 1, 'Reporte', 'ToDo', false, 0, now(), now())
            """);
        var entry = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_time_entries (id, tenant_id, project_id, story_id, member_id, date, minutes, source, version, created_at, updated_at)
            VALUES ('{entry}', '{TenantId}', '{project}', '{story}', '{members.Worker.MembershipId}', '{date}', 60, 'Manual', 1, now(), now())
            """);
        return new Ready(project, company, entry, story, members.Worker);
    }

    internal static async Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory)> OpenWithClockAsync()
    {
        var clock = new MutableTenantClock(Now);
        return await OpenAsync(configureServices: clock.Replace());
    }

    [Fact]
    public async Task TwoDraftsAtOnceLeaveOne()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        using var first = CreateBillingClient(factory);
        using var second = CreateBillingClient(factory);

        var responses = await Task.WhenAll(CreateDraftAsync(first, ready.Project), CreateDraftAsync(second, ready.Project));

        await AssertRaceStatusesAsync(factory, [HttpStatusCode.Created, HttpStatusCode.Conflict], responses);
        var winner = await JsonOfAsync(responses.Single(response => response.StatusCode == HttpStatusCode.Created), HttpStatusCode.Created);
        var loser = responses.Single(response => response.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("projects.charge.draft_open", (await ProblemOfAsync(loser)).Code);
        Assert.Equal(winner.GetProperty("charge").GetProperty("id").GetGuid(), (await ProblemExtensionAsync(loser, "chargeId")).GetGuid());
        using var listed = await SendAsync(first, HttpMethod.Get, $"{ProjectsUrl()}/{ready.Project}/billing");
        Assert.Single((await JsonOfAsync(listed)).GetProperty("charges").EnumerateArray());
        using var reader = CreateBillingReader(factory);
        using var hours = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}/{ready.Project}/time-entries");
        Assert.Equal("InDraft", (await JsonOfAsync(hours)).GetProperty("items")[0].GetProperty("state").GetString());
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task ADraftCanBeCreatedOnAPausedProject()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await ExecuteSqlAsync(factory, $"UPDATE projects.projects SET status = 'Paused', paused_at = now() WHERE id = '{ready.Project}'");
        using var client = CreateBillingClient(factory);

        using var response = await CreateDraftAsync(client, ready.Project);

        var body = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.EndsWith(
            $"/projects/{ready.Project}/charges/{body.GetProperty("charge").GetProperty("id").GetGuid()}", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task CreatingADraftWithoutThePermissionOrFromAnotherCompanyIs403()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var ready = await ReadyBlankAsync(factory);
        using var manager = CreateManager(factory);
        using var stranger = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        using var withoutPermission = await CreateDraftAsync(manager, ready.Project);
        using var otherTenant = await CreateDraftAsync(stranger, ready.Project);
        var chargeUrl = $"{ProjectsUrl()}/{ready.Project}/charges/{Guid.CreateVersion7()}";
        using var readWithoutPermission = await SendAsync(manager, HttpMethod.Get, chargeUrl);
        using var readFromOtherTenant = await SendAsync(stranger, HttpMethod.Get, chargeUrl);

        Assert.Equal(HttpStatusCode.Forbidden, withoutPermission.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, readWithoutPermission.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, readFromOtherTenant.StatusCode);
    }

    // Tarjeta 725: las cuatro respuestas que traen el detalle del cobro llevan el mismo corte que el plan de cobro.
    [Fact]
    public async Task EveryAnswerWithTheDetailCarriesTheCutOfThePlan()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await PriceTheBlankHourAsync(factory, ready);
        using var client = CreateBillingClient(factory);
        using var saved = await SendAsync(
            client, HttpMethod.Put, $"{ProjectsUrl()}/{ready.Project}/billing/settings",
            new { cutDay = 10, billingCompanyId = ready.Company, billingAccount = (object?)null }, ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using var created = await CreateDraftAsync(client, ready.Project);
        var draft = await JsonOfAsync(created, HttpStatusCode.Created);
        var charge = draft.GetProperty("charge").GetProperty("id").GetGuid();
        var url = $"{ProjectsUrl()}/{ready.Project}/charges/{charge}";
        using var lines = await SendAsync(
            client, HttpMethod.Put, $"{url}/lines", new { excludedEntryIds = Array.Empty<Guid>() }, ifMatch: "\"1\"");
        var set = await JsonOfAsync(lines);
        using var read = await SendAsync(client, HttpMethod.Get, url);
        var detail = await JsonOfAsync(read);
        using var confirm = await SendAsync(
            client, HttpMethod.Post, $"{url}/confirm", ifMatch: $"\"{detail.GetProperty("charge").GetProperty("version").GetInt64()}\"");
        var confirmed = await JsonOfAsync(confirm);
        using var listed = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{ready.Project}/billing");
        var billing = await JsonOfAsync(listed);

        Assert.Equal((10, "2027-01-10"), (billing.GetProperty("cutDay").GetInt32(), billing.GetProperty("nextCutOn").GetString()));
        foreach (var answer in new[] { draft, set, detail, confirmed })
        {
            Assert.Equal((10, "2027-01-10"), (answer.GetProperty("cutDay").GetInt32(), answer.GetProperty("nextCutOn").GetString()));
        }
    }

    internal static async Task<Guid> SeedTaxedServiceTypeAsync(QepApiFactory factory, string name, string code, bool taxed)
    {
        using var catalog = CreateCatalogManager(factory);
        Guid? rate = taxed ? await CreateTaxRateAsync(catalog) : null;
        var product = await CreateCatalogProductAsync(catalog, $"{name} por hora", code, "Service", rate);
        using var type = await SendAsync(
            catalog, HttpMethod.Post, $"{ProjectsUrl()}/service-types",
            new { name, variantId = product.Variants[0].Id, isDefault = false });
        return (await JsonOfAsync(type, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    internal static async Task<Guid> SeedEntryAsync(
        QepApiFactory factory, Guid project, Guid story, Guid member, string date, int minutes)
    {
        var id = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_time_entries (id, tenant_id, project_id, story_id, member_id, date, minutes, source, version, created_at, updated_at)
            VALUES ('{id}', '{TenantId}', '{project}', '{story}', '{member}', '{date}', {minutes}, 'Manual', 1, now(), now())
            """);
        return id;
    }

    internal static async Task<JsonElement> ChargeAsync(HttpClient client, Guid project, Guid charge)
    {
        using var response = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{project}/charges/{charge}");
        return await JsonOfAsync(response);
    }

    internal static async Task<Guid> DraftIdAsync(HttpClient client, Guid project)
    {
        using var response = await CreateDraftAsync(client, project);
        return (await JsonOfAsync(response, HttpStatusCode.Created)).GetProperty("charge").GetProperty("id").GetGuid();
    }

    internal static decimal Money(JsonElement element, string name) => element.GetProperty(name).GetDecimal();

    /// <summary>El proyecto cotizado en COP: «Desarrollo» cotizado a 95.000, «Diseño» de la configuración a 80.000, «Talleres» gravado al 19 % y
    /// «Mapa de procesos» exento.</summary>
    internal sealed record Quoted(Guid Project, Guid Workshops, Guid Map, Guid Walter, Guid Lina, IDisposable Setup);

    internal static async Task<Quoted> OpenQuotedAsync(QepApiFactory factory)
    {
        var setup = await SetUpApprovedWithBillingAsync(
            factory, ProjectBillingMode.Executed, rates: [new ProjectRoleRate(DevelopmentRole, "Desarrollo", 95_000m)], currency: "COP");
        await PutRolesWithDollarRatesAsync(factory);
        var taxed = await SeedTaxedServiceTypeAsync(factory, "Consultoría", "SRV-CON", taxed: true);
        var exempt = await SeedTaxedServiceTypeAsync(factory, "Capacitación", "SRV-CAP", taxed: false);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var board = await JsonOfAsync(created, HttpStatusCode.Created);
        var project = board.GetProperty("id").GetGuid();
        Guid StoryOf(string title) => board.GetProperty("stories").EnumerateArray()
            .Single(story => story.GetProperty("title").GetString() == title).GetProperty("id").GetGuid();
        var workshops = StoryOf("Talleres con el cliente");
        var map = StoryOf("Mapa de procesos");
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_stories SET service_type_id = '{taxed}' WHERE id = '{workshops}'");
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_stories SET service_type_id = '{exempt}' WHERE id = '{map}'");
        var walter = setup.Members.Worker.MembershipId;
        var lina = setup.Members.Lead.MembershipId;
        using var billing = CreateBillingReader(factory);
        using var team = await SendAsync(
            billing, HttpMethod.Put, $"{ProjectsUrl()}/{project}/team",
            new { members = new[] { new { memberId = walter, roleId = DevelopmentRole }, new { memberId = lina, roleId = DesignRole } } },
            ifMatch: "\"0\"");
        Assert.Equal(HttpStatusCode.OK, team.StatusCode);
        return new Quoted(project, workshops, map, walter, lina, setup);
    }

    internal static async Task<(Guid Late, Guid Exempt, Guid Taxed)> LogThreeAsync(QepApiFactory factory, Quoted quoted) =>
    (
        await SeedEntryAsync(factory, quoted.Project, quoted.Workshops, quoted.Walter, "2026-11-20", 20),
        await SeedEntryAsync(factory, quoted.Project, quoted.Map, quoted.Lina, "2026-12-11", 60),
        await SeedEntryAsync(factory, quoted.Project, quoted.Workshops, quoted.Walter, "2026-12-10", 90)
    );

    [Fact]
    public async Task TheDraftShowsItsLinesPhasesAndTotals()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        var (late, exempt, taxed) = await LogThreeAsync(factory, quoted);
        using var client = CreateBillingClient(factory);

        var id = await DraftIdAsync(client, quoted.Project);
        var detail = await ChargeAsync(client, quoted.Project, id);

        var charge = detail.GetProperty("charge");
        Assert.Equal("Draft", charge.GetProperty("status").GetString());
        Assert.Equal("2026-12-01", charge.GetProperty("periodFrom").GetString());
        Assert.Equal("2026-12-22", charge.GetProperty("periodTo").GetString());
        Assert.Equal(254_166.67m, Money(charge, "base"));
        Assert.Equal(174_166.67m, Money(charge, "taxableBase"));
        Assert.Equal(80_000m, Money(charge, "exemptBase"));
        Assert.Equal(33_091.67m, Money(charge, "taxAmount"));
        Assert.Equal(287_258.34m, Money(charge, "total"));
        Assert.Equal("COP", detail.GetProperty("currency").GetString());
        Assert.True(detail.GetProperty("billingCompany").GetProperty("chargesVat").GetBoolean());

        var lines = detail.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal([late, taxed, exempt], lines.Select(line => line.GetProperty("timeEntryId").GetGuid()));
        Assert.Equal([true, false, false], lines.Select(line => line.GetProperty("late").GetBoolean()));
        Assert.All(lines, line => Assert.True(line.GetProperty("included").GetBoolean()));
        Assert.Equal(["Quoted", "Quoted", "Settings"], lines.Select(line => line.GetProperty("rateSource").GetString()));
        Assert.Equal([95_000m, 95_000m, 80_000m], lines.Select(line => Money(line, "hourlyRate")));
        Assert.Equal([19, 19, 0], lines.Select(line => line.GetProperty("taxPercentage").GetInt32()));
        Assert.Equal("HU-1", lines[0].GetProperty("storyKey").GetString());
        Assert.Equal("Descubrimiento", lines[0].GetProperty("phaseName").GetString());
        Assert.Equal("Walter Trabajador", lines[0].GetProperty("memberName").GetString());
        Assert.Equal("Desarrollo", lines[0].GetProperty("roleName").GetString());
        Assert.Equal("Consultoría", lines[0].GetProperty("serviceTypeName").GetString());
        Assert.Empty(detail.GetProperty("unpriceable").EnumerateArray());

        var phases = detail.GetProperty("phases").EnumerateArray().ToList();
        Assert.Equal(2, phases.Count);
        // Descubrimiento: 16 horas estimadas a 95.000 = 1.520.000.
        Assert.Equal(1_520_000m, Money(phases[0], "estimated"));
        Assert.Equal(254_166.67m, Money(phases[0], "thisCharge"));
        Assert.Equal(16.72m, Money(phases[0], "percent"));
        Assert.False(phases[0].GetProperty("overEstimate").GetBoolean());
        // El ítem suelto va a la fila sin épica: 8 horas a 95.000.
        Assert.Equal(JsonValueKind.Null, phases[1].GetProperty("epicId").ValueKind);
        Assert.Equal(760_000m, Money(phases[1], "estimated"));
        Assert.Equal(
            [(0, 80_000m, 0m), (19, 174_166.67m, 33_091.67m)],
            detail.GetProperty("taxes").EnumerateArray()
                .Select(tax => (tax.GetProperty("taxPercentage").GetInt32(), Money(tax, "base"), Money(tax, "taxAmount"))));
    }

    [Fact]
    public async Task TheDraftFollowsItsHours()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        var (late, exempt, taxed) = await LogThreeAsync(factory, quoted);
        var stranger = (await SeedMembersOfAsync(factory, "Iván Invitado", "ivan@example.com")).MembershipId;
        var noRole = await SeedEntryAsync(factory, quoted.Project, quoted.Workshops, stranger, "2026-12-12", 60);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, quoted.Project);
        var before = await ChargeAsync(client, quoted.Project, id);
        var missing = Assert.Single(before.GetProperty("unpriceable").EnumerateArray());
        Assert.Equal("NoRole", missing.GetProperty("reason").GetString());
        Assert.Equal(noRole, missing.GetProperty("timeEntryId").GetGuid());

        await ExecuteSqlAsync(factory, $"UPDATE projects.project_time_entries SET minutes = 30 WHERE id = '{taxed}'");
        using var setAside = await SendAsync(
            client, HttpMethod.Put, $"{ProjectsUrl()}/{quoted.Project}/time-entries/billable",
            new { entryIds = new[] { exempt }, billable = false });
        Assert.Equal(HttpStatusCode.NoContent, setAside.StatusCode);
        await ExecuteSqlAsync(factory, $"DELETE FROM projects.project_time_entries WHERE id = '{late}'");
        using var team = await SendAsync(
            client, HttpMethod.Put, $"{ProjectsUrl()}/{quoted.Project}/team",
            new
            {
                members = new[]
                {
                    new { memberId = quoted.Walter, roleId = DevelopmentRole },
                    new { memberId = stranger, roleId = DevelopmentRole },
                },
            },
            ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.OK, team.StatusCode);
        var after = await ChargeAsync(client, quoted.Project, id);

        // 30 y 60 minutos a 95.000, gravados.
        Assert.Equal(142_500m, Money(after.GetProperty("charge"), "base"));
        Assert.Equal([taxed, noRole], after.GetProperty("lines").EnumerateArray().Select(line => line.GetProperty("timeEntryId").GetGuid()));
        Assert.Empty(after.GetProperty("unpriceable").EnumerateArray());
        Assert.Equal(before.GetProperty("charge").GetProperty("version").GetInt64(), after.GetProperty("charge").GetProperty("version").GetInt64());
    }

    private static Task<Member> SeedMembersOfAsync(QepApiFactory factory, string name, string email) =>
        SeedMemberAsync(factory, name, email, "Active", "board_worker");

    [Fact]
    public async Task TheDraftOfABlankProjectWhoseCompanyDoesNotChargeVatHasNoTax()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory, chargesVat: false);
        await PriceTheBlankHourAsync(factory, ready);
        using var client = CreateBillingClient(factory);

        var detail = await ChargeAsync(client, ready.Project, await DraftIdAsync(client, ready.Project));

        Assert.False(detail.GetProperty("billingCompany").GetProperty("chargesVat").GetBoolean());
        Assert.Equal(0, Assert.Single(detail.GetProperty("lines").EnumerateArray()).GetProperty("taxPercentage").GetInt32());
        Assert.Equal(0m, Money(detail.GetProperty("charge"), "taxAmount"));
        Assert.Equal(120_000m, Money(detail.GetProperty("charge"), "total"));
    }

    [Fact]
    public async Task ADraftInTheBillingPlanCarriesItsCurrentTotal()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await PriceTheBlankHourAsync(factory, ready);
        using var client = CreateBillingClient(factory);
        await DraftIdAsync(client, ready.Project);
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_time_entries SET minutes = 30 WHERE id = '{ready.Entry}'");

        using var response = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{ready.Project}/billing");
        var billing = await JsonOfAsync(response);

        // 30 minutos a 120.000 más 19 % de IVA.
        var draft = Assert.Single(billing.GetProperty("charges").EnumerateArray());
        Assert.Equal(60_000m, Money(draft, "base"));
        Assert.Equal(71_400m, Money(draft, "total"));
        Assert.Equal("2026-12-22", draft.GetProperty("periodTo").GetString());
        Assert.Equal(0m, billing.GetProperty("totals").GetProperty("charged").GetDecimal());
        Assert.DoesNotContain(
            "CreateChargeDraft", billing.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
    }

    [Fact]
    public async Task ADraftKeepsItsCurrencyWhenTheCompanyChangesItsDefault()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await PriceTheBlankHourAsync(factory, ready);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, ready.Project);

        await ExecuteSqlAsync(factory, $"UPDATE tenancy.tenants SET default_currency = 'USD' WHERE id = '{TenantId}'");
        var detail = await ChargeAsync(client, ready.Project, id);
        using var response = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{ready.Project}/billing");

        // La hora de «Desarrollo» sigue a 120.000 COP, no a la tarifa de 35 USD.
        Assert.Equal("COP", detail.GetProperty("currency").GetString());
        Assert.Equal(120_000m, Money(Assert.Single(detail.GetProperty("lines").EnumerateArray()), "hourlyRate"));
        Assert.Equal(120_000m, Money(detail.GetProperty("charge"), "base"));
        Assert.Equal(120_000m, Money(Assert.Single((await JsonOfAsync(response)).GetProperty("charges").EnumerateArray()), "base"));
    }

    [Fact]
    public async Task AMilestoneChargeComesWithoutLines()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        var charge = await SeedChargeAsync(factory, ready.Project, 9, Modules.Projects.Domain.ProjectChargeStatus.Confirmed);
        using var client = CreateBillingClient(factory);

        var detail = await ChargeAsync(client, ready.Project, charge);
        using var missing = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{ready.Project}/charges/{Guid.CreateVersion7()}");

        Assert.Equal(4_570_000m, Money(detail.GetProperty("charge"), "total"));
        foreach (var list in new[] { "lines", "unpriceable", "phases", "taxes" })
        {
            Assert.Empty(detail.GetProperty(list).EnumerateArray());
        }

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("projects.charge.not_found", (await ProblemOfAsync(missing)).Code);
    }

    [Fact]
    public async Task VoidingADraftIs422()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, ready.Project);

        using var response = await SendAsync(
            client, HttpMethod.Post, $"{ProjectsUrl()}/{ready.Project}/charges/{id}/void", new { reason = "No va" }, ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("projects.charge.not_confirmed", (await ProblemOfAsync(response)).Code);
    }

    /// <summary>Deja valorable la hora del proyecto en blanco: rol «Desarrollo» (120.000) y un tipo de servicio gravado al 19 %.</summary>
    internal static async Task PriceTheBlankHourAsync(QepApiFactory factory, Ready ready)
    {
        await PutRolesWithDollarRatesAsync(factory);
        var type = await SeedTaxedServiceTypeAsync(factory, "Consultoría", "SRV-CON", taxed: true);
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_stories SET service_type_id = '{type}' WHERE id = '{ready.Story}'");
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_team_members (project_id, member_id, tenant_id, role_id)
            SELECT '{ready.Project}', member_id, tenant_id, '{DevelopmentRole}' FROM projects.project_time_entries WHERE id = '{ready.Entry}'
            """);
    }
}
