using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Quotations.Domain;
using ProjectBillingMode = Modules.Quotations.Domain.ProjectBillingMode;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// Spec 2026-12-22 (tarjeta 648): <c>GET /projects/unbilled-time</c> contra Postgres. El reloj de la empresa es fijo (22 de diciembre de 2026, así que el
/// último corte sin día de corte es el 30 de noviembre). La siembra: «Portal de pacientes» (por lo ejecutado, cotizado en USD, «Desarrollo» a 95 000),
/// «Proyecto en blanco» (COP, «Desarrollo» a 120 000 de la configuración) y «Portal por cotización» (<c>Fixed</c>). Walter tiene rol «Desarrollo» en los dos
/// primeros; Lina no tiene rol. Un cobro nunca lo escribe esta rama: el reclamo y el estado del cobro se ponen por SQL.
/// </summary>
public sealed class ProjectUnbilledTimeApiTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private sealed record World(Setup Setup, Guid Executed, Guid ExecutedStory, string ExecutedKey, Guid Blank, Guid BlankStory, Guid Fixed, Guid FixedStory)
        : IDisposable
    {
        public Guid Walter => Setup.Members.Worker.MembershipId;

        public Guid Lina => Setup.Members.Lead.MembershipId;

        public void Dispose() => Setup.Dispose();
    }

    private static string UnbilledUrl(string query = "", string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/unbilled-time{query}";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static HttpClient CreateBillingReader(QepApiFactory factory) =>
        CreateClient(factory, SubjectId, TenantId, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

    private static async Task<(Guid ProjectId, Guid StoryId, string StoryKey)> OpenQuotedAsync(QepApiFactory factory, Setup setup, Guid quotationId)
    {
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var board = await JsonOfAsync(created, HttpStatusCode.Created);
        var first = board.GetProperty("stories").EnumerateArray().First();
        return (board.GetProperty("id").GetGuid(), first.GetProperty("id").GetGuid(), first.GetProperty("key").GetString()!);
    }

    private static async Task PutTeamAsync(QepApiFactory factory, Guid projectId, Guid memberId)
    {
        using var client = CreateBillingReader(factory);
        using var saved = await SendAsync(
            client, HttpMethod.Put, $"{ProjectsUrl()}/{projectId}/team",
            new { members = new[] { new { memberId, roleId = (Guid?)DevelopmentRole } } }, ifMatch: "\"0\"");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    private static async Task<World> OpenWorldAsync(QepApiFactory factory, bool withOtherProjects = true)
    {
        var setup = await SetUpApprovedWithBillingAsync(
            factory, ProjectBillingMode.Executed, rates: [new ProjectRoleRate(DevelopmentRole, "Desarrollo", 95_000m)]);
        var serviceType = await SeedRoleAndServiceTypeAsync(factory);
        var executed = await OpenQuotedAsync(factory, setup, setup.Quotation.Id);
        await PutTeamAsync(factory, executed.ProjectId, setup.Members.Worker.MembershipId);
        if (!withOtherProjects)
        {
            return new World(setup, executed.ProjectId, executed.StoryId, executed.StoryKey, Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty);
        }

        var blank = await InsertBlankProjectAsync(factory, setup.Members.Worker.MembershipId);
        using var lead = CreateManagerMemberClient(factory, setup.Members.Lead);
        using var story = await SendAsync(
            lead, HttpMethod.Post, $"{ProjectsUrl()}/{blank}/stories", new { title = "Corregir el reporte", serviceTypeId = serviceType }, ifMatch: "\"1\"");
        var blankStory = (await JsonOfAsync(story, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await PutTeamAsync(factory, blank, setup.Members.Worker.MembershipId);

        var secondQuotation = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ApproveWithBillingAsync(factory, secondQuotation.Id, ProjectBillingMode.Fixed);
        var fixedProject = await OpenQuotedAsync(factory, setup, secondQuotation.Id);
        return new World(
            setup, executed.ProjectId, executed.StoryId, executed.StoryKey, blank, blankStory, fixedProject.ProjectId, fixedProject.StoryId);
    }

    private static async Task<Guid> LogAsync(
        QepApiFactory factory, World world, Guid projectId, Guid storyId, bool byLina, string date, int minutes)
    {
        using var client = CreateWorkerClient(factory, byLina ? world.Setup.Members.Lead : world.Setup.Members.Worker);
        using var response = await SendAsync(
            client, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/stories/{storyId}/time-entries", new { date, minutes, note = (string?)null });
        var list = await JsonOfAsync(response, HttpStatusCode.Created);
        return list.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("date").GetString() == date && item.GetProperty("minutes").GetInt32() == minutes)
            .GetProperty("id").GetGuid();
    }

    private static async Task<Guid> SeedChargeAsync(QepApiFactory factory, Guid projectId, long number, ProjectChargeStatus status)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var charge = ProjectCharge.Mark(
            Guid.Parse(TenantId), projectId, number, ProjectChargeKind.Milestone, "Anticipo", "USD",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), Guid.CreateVersion7(), null, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().Add(charge);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_charges SET status = '{status}' WHERE id = '{charge.Id}'");
        return charge.Id;
    }

    private static async Task ClaimAsync(QepApiFactory factory, Guid entryId, Guid chargeId) =>
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_time_entries SET charge_id = '{chargeId}' WHERE id = '{entryId}'");

    private static async Task<JsonElement> ViewAsync(QepApiFactory factory, string query = "", string? evidenceFile = null)
    {
        using var client = CreateBillingClient(factory);
        using var response = await SendAsync(client, HttpMethod.Get, UnbilledUrl(query), evidenceFile: evidenceFile);
        return await JsonOfAsync(response);
    }

    private static JsonElement RowOf(JsonElement view, Guid memberId) =>
        view.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("memberId").GetGuid() == memberId);

    private static (string Currency, decimal Value)[] ValuesOf(JsonElement element) =>
        [.. element.GetProperty("values").EnumerateArray().Select(value => (value.GetProperty("currency").GetString()!, value.GetProperty("value").GetDecimal()))];

    private static string[] NamesOf(JsonElement array) =>
        [.. array.EnumerateArray().Select(option => option.GetProperty("name").GetString()!)];

    [Fact]
    public async Task TheViewAddsUpTheBlankAndTheExecutedProjectsInTheirOwnCurrencyAndLeavesTheFixedOneOut()
    {
        var clock = new MutableTenantClock(Now);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var world = await OpenWorldAsync(factory);
        await LogAsync(factory, world, world.Executed, world.ExecutedStory, false, "2026-12-10", 90);
        await LogAsync(factory, world, world.Executed, world.ExecutedStory, false, "2026-12-11", 30);
        await LogAsync(factory, world, world.Executed, world.ExecutedStory, true, "2026-12-09", 45);
        await LogAsync(factory, world, world.Blank, world.BlankStory, false, "2026-12-12", 60);
        // El de la cotización cerrada es más viejo y más grande que todo: si entrara en algo, se notaría.
        await LogAsync(factory, world, world.Fixed, world.FixedStory, false, "2026-10-01", 600);

        var view = await ViewAsync(factory, evidenceFile: "projects_unbilled_time.json");

        var totals = view.GetProperty("totals");
        Assert.Equal(225, totals.GetProperty("minutes").GetInt32());
        Assert.Equal([("COP", 120_000m), ("USD", 190_000m)], ValuesOf(totals));
        Assert.Equal(45, totals.GetProperty("unpricedMinutes").GetInt32());
        Assert.Equal(0, totals.GetProperty("nonBillableMinutes").GetInt32());
        var oldest = totals.GetProperty("oldest");
        Assert.Equal("2026-12-09", oldest.GetProperty("date").GetString());
        Assert.Equal(world.Lina, oldest.GetProperty("memberId").GetGuid());
        Assert.Equal("Lina Líder", oldest.GetProperty("memberName").GetString());
        Assert.Equal(world.Executed, oldest.GetProperty("projectId").GetGuid());
        Assert.Equal(world.ExecutedStory, oldest.GetProperty("storyId").GetGuid());
        Assert.Equal(world.ExecutedKey, oldest.GetProperty("storyKey").GetString());

        // Una fila por persona, por nombre. Lina no tiene rol: sus minutos cuentan y no suman valor (B-4).
        Assert.Equal(["Lina Líder", "Walter Trabajador"], view.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("memberName").GetString()));
        var lina = RowOf(view, world.Lina);
        Assert.Equal(45, lina.GetProperty("minutes").GetInt32());
        Assert.Equal(45, lina.GetProperty("unpricedMinutes").GetInt32());
        Assert.Empty(ValuesOf(lina));
        Assert.Equal("2026-12-09", lina.GetProperty("oldestDate").GetString());
        var walter = RowOf(view, world.Walter);
        Assert.Equal(180, walter.GetProperty("minutes").GetInt32());
        Assert.Equal([("COP", 120_000m), ("USD", 190_000m)], ValuesOf(walter));
        Assert.Equal(0, walter.GetProperty("unpricedMinutes").GetInt32());
        Assert.Equal("2026-12-10", walter.GetProperty("oldestDate").GetString());
        Assert.Equal(["Portal de pacientes", "Proyecto en blanco"], NamesOf(walter.GetProperty("projects")));
        Assert.False(walter.GetProperty("overdue").GetBoolean());

        // Las opciones: los proyectos por lo ejecutado (no el cerrado por cotización) y las personas con algo sin cobrar.
        Assert.Equal(["Portal de pacientes", "Proyecto en blanco"], NamesOf(view.GetProperty("projectOptions")));
        Assert.Equal(["Lina Líder", "Walter Trabajador"], NamesOf(view.GetProperty("memberOptions")));
    }

    [Fact]
    public async Task AnHourInADraftOrWithAVoidedChargeIsUnbilledAndAConfirmedInvoicedOrPaidOneIsNotAndNonBillableGoesApart()
    {
        var clock = new MutableTenantClock(Now);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var world = await OpenWorldAsync(factory, withOtherProjects: false);
        var number = 0L;
        var expectedUnbilled = 0;
        foreach (var status in Enum.GetValues<ProjectChargeStatus>())
        {
            var minutes = 10 + (int)status;
            var entry = await LogAsync(factory, world, world.Executed, world.ExecutedStory, false, $"2026-12-0{(int)status + 1}", minutes);
            await ClaimAsync(factory, entry, await SeedChargeAsync(factory, world.Executed, ++number, status));
            // La misma regla del estado de la lista de horas: sin cobrar es Unbilled o InDraft.
            if (TimeEntryBilling.StateOf(true, status) is TimeEntryState.Unbilled or TimeEntryState.InDraft)
            {
                expectedUnbilled += minutes;
            }
        }

        await LogAsync(factory, world, world.Executed, world.ExecutedStory, false, "2026-12-08", 7);
        var apart = await LogAsync(factory, world, world.Executed, world.ExecutedStory, false, "2026-12-09", 5);
        using (var billing = CreateBillingReader(factory))
        {
            using var set = await SendAsync(
                billing, HttpMethod.Put, $"{ProjectsUrl()}/{world.Executed}/time-entries/billable", new { entryIds = new[] { apart }, billable = false });
            Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        }

        var view = await ViewAsync(factory);

        // Sin cobrar es lo libre, el borrador y el cobro anulado; el esperado sale de la misma regla del estado de la lista de horas.
        Assert.Equal(expectedUnbilled + 7, view.GetProperty("totals").GetProperty("minutes").GetInt32());
        Assert.Equal(5, view.GetProperty("totals").GetProperty("nonBillableMinutes").GetInt32());
        var row = RowOf(view, world.Walter);
        Assert.Equal(5, row.GetProperty("nonBillableMinutes").GetInt32());
        // Lo confirmado, facturado y pagado quedó fuera: el más viejo sin cobrar es el borrador, o lo anulado, o lo libre, nunca ellos.
        Assert.Equal(
            Enum.GetValues<ProjectChargeStatus>()
                .Where(status => TimeEntryBilling.StateOf(true, status) is TimeEntryState.Unbilled or TimeEntryState.InDraft)
                .Select(status => $"2026-12-0{(int)status + 1}")
                .Concat(["2026-12-08"])
                .Min(),
            row.GetProperty("oldestDate").GetString());
    }

    [Fact]
    public async Task AnHourOnOrBeforeTheLastCutOfItsProjectIsOverdue()
    {
        var clock = new MutableTenantClock(Now);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var world = await OpenWorldAsync(factory, withOtherProjects: false);
        // Hoy es 22 de diciembre y el proyecto corta el último día del mes: el último corte es el 30 de noviembre, inclusive.
        await LogAsync(factory, world, world.Executed, world.ExecutedStory, false, "2026-11-30", 60);
        await LogAsync(factory, world, world.Executed, world.ExecutedStory, true, "2026-12-01", 60);

        var view = await ViewAsync(factory);

        Assert.True(RowOf(view, world.Walter).GetProperty("overdue").GetBoolean());
        Assert.False(RowOf(view, world.Lina).GetProperty("overdue").GetBoolean());
    }

    [Fact]
    public async Task TheCutDayOfTheQuotationDecidesWhatIsOverdue()
    {
        var clock = new MutableTenantClock(Now);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        var setup = await SetUpApprovedWithBillingAsync(
            factory, ProjectBillingMode.Executed, rates: [new ProjectRoleRate(DevelopmentRole, "Desarrollo", 95_000m)], cutDay: 15);
        await SeedRoleAndServiceTypeAsync(factory);
        var project = await OpenQuotedAsync(factory, setup, setup.Quotation.Id);
        using var world = new World(setup, project.ProjectId, project.StoryId, project.StoryKey, Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty);
        // El corte es el día 15 y hoy es 22: el último es el 15 de diciembre, inclusive.
        await LogAsync(factory, world, world.Executed, world.ExecutedStory, false, "2026-12-15", 60);
        await LogAsync(factory, world, world.Executed, world.ExecutedStory, true, "2026-12-16", 60);

        var view = await ViewAsync(factory);

        Assert.True(RowOf(view, world.Walter).GetProperty("overdue").GetBoolean());
        Assert.False(RowOf(view, world.Lina).GetProperty("overdue").GetBoolean());
    }

    [Fact]
    public async Task TheFiltersNarrowTheRowsAndTheTotalsButNotTheOptions()
    {
        var clock = new MutableTenantClock(Now);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var world = await OpenWorldAsync(factory);
        await LogAsync(factory, world, world.Executed, world.ExecutedStory, false, "2026-12-10", 90);
        await LogAsync(factory, world, world.Executed, world.ExecutedStory, true, "2026-12-09", 45);
        await LogAsync(factory, world, world.Blank, world.BlankStory, false, "2026-12-12", 60);

        var byProject = await ViewAsync(factory, $"?projectId={world.Blank}");
        var byMember = await ViewAsync(factory, $"?memberId={world.Lina}");
        var through = await ViewAsync(factory, "?through=2026-12-10");
        var throughExact = await ViewAsync(factory, "?through=2026-12-09");

        // B-5: los totales son de todo el filtro.
        Assert.Equal(60, byProject.GetProperty("totals").GetProperty("minutes").GetInt32());
        Assert.Equal([("COP", 120_000m)], ValuesOf(byProject.GetProperty("totals")));
        Assert.Equal([world.Walter], byProject.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("memberId").GetGuid()));
        Assert.Equal(45, byMember.GetProperty("totals").GetProperty("minutes").GetInt32());
        Assert.Equal(135, through.GetProperty("totals").GetProperty("minutes").GetInt32());
        Assert.Equal(45, throughExact.GetProperty("totals").GetProperty("minutes").GetInt32());
        Assert.Equal(world.Lina, throughExact.GetProperty("totals").GetProperty("oldest").GetProperty("memberId").GetGuid());
        // Las opciones no cambian con ningún filtro.
        foreach (var view in new[] { byProject, byMember, through, throughExact })
        {
            Assert.Equal(["Portal de pacientes", "Proyecto en blanco"], NamesOf(view.GetProperty("projectOptions")));
            Assert.Equal(["Lina Líder", "Walter Trabajador"], NamesOf(view.GetProperty("memberOptions")));
        }
    }

    [Fact]
    public async Task AFilterWithoutMatchesGivesTheEmptyViewNeverA404AndAProjectOfAnotherTenantIsNotFound()
    {
        var clock = new MutableTenantClock(Now);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var world = await OpenWorldAsync(factory);
        await LogAsync(factory, world, world.Executed, world.ExecutedStory, false, "2026-12-10", 90);
        await LogAsync(factory, world, world.Fixed, world.FixedStory, false, "2026-12-10", 30);
        await SeedTenantAsync(factory, OtherTenantId);
        var foreignProject = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.projects
                (id, tenant_id, name, status, customer_id, customer_name, quotation_id, quotation_number, responsible_member_id,
                 quoted_scope, version, created_at, updated_at)
            VALUES
                ('{foreignProject}', '{OtherTenantId}', 'Proyecto ajeno', 'Active', '{Guid.CreateVersion7()}', 'Otra S.A.S.', NULL, NULL,
                 '{Guid.CreateVersion7()}', NULL, 1, now(), now())
            """);

        foreach (var query in new[] { $"?projectId={foreignProject}", $"?projectId={world.Fixed}", $"?memberId={Guid.CreateVersion7()}", "?through=2026-01-01" })
        {
            var view = await ViewAsync(factory, query);

            Assert.Equal(0, view.GetProperty("totals").GetProperty("minutes").GetInt32());
            Assert.Equal(JsonValueKind.Null, view.GetProperty("totals").GetProperty("oldest").ValueKind);
            Assert.Equal(0, view.GetProperty("items").GetArrayLength());
            Assert.Equal(["Portal de pacientes", "Proyecto en blanco"], NamesOf(view.GetProperty("projectOptions")));
        }
    }

    [Fact]
    public async Task WithoutBillingManageOrFromAnotherTenantItIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        using var withoutPermission = CreateClient(
            factory, SubjectId, TenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage, ProjectsPermissions.Work);
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        using var denied = await SendAsync(withoutPermission, HttpMethod.Get, UnbilledUrl(), evidenceFile: "projects_unbilled_time_forbidden.json");
        using var foreign = await SendAsync(outsider, HttpMethod.Get, UnbilledUrl(), evidenceFile: "projects_unbilled_time_other_tenant_forbidden.json");

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemOfAsync(foreign)).Code);
    }
}
