using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Quotations.Domain;
using ProjectBillingMode = Modules.Quotations.Domain.ProjectBillingMode;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-22 (tarjeta 647), tareas 3 y 4: <c>GET …/time-entries</c> y <c>PUT …/time-entries/billable</c> contra Postgres. Los
/// esperados son literales de la siembra: «Desarrollo» vale 95 000 congelado en la cotización y Walter lo tiene como rol en el equipo; Lina no tiene
/// rol. Un cobro nunca lo escribe esta rama: el reclamo (<c>charge_id</c>) y el estado del cobro se ponen por SQL.</summary>
public sealed class ProjectTimeEntriesBillingApiTests
{
    private const decimal QuotedRate = 95_000m;

    private static string ListUrl(Guid projectId, string query = "", string tenantId = TenantId) =>
        $"{ProjectsUrl(tenantId)}/{projectId}/time-entries{query}";

    private static string BillableUrl(Guid projectId, string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/{projectId}/time-entries/billable";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static async Task<OpenedBoard> OpenQuotedAsync(QepApiFactory factory)
    {
        var setup = await SetUpApprovedWithBillingAsync(
            factory, ProjectBillingMode.Executed, rates: [new ProjectRoleRate(DevelopmentRole, "Desarrollo", QuotedRate)]);
        var developmentType = await SeedRoleAndServiceTypeAsync(factory);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var board = await JsonOfAsync(created, HttpStatusCode.Created);
        return new OpenedBoard(
            setup,
            board.GetProperty("id").GetGuid(),
            developmentType,
            board.GetProperty("stories").EnumerateArray().ToDictionary(story => story.GetProperty("key").GetString()!, story => story.GetProperty("id").GetGuid()),
            board.GetProperty("epics").EnumerateArray().ToDictionary(epic => epic.GetProperty("name").GetString()!, epic => epic.GetProperty("id").GetGuid()));
    }

    private static async Task<Guid> LogAsync(QepApiFactory factory, OpenedBoard opened, string key, string date, int minutes, bool byLina = false)
    {
        using var client = byLina
            ? CreateWorkerClient(factory, opened.Setup.Members.Lead)
            : CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var response = await LogTimeAsync(client, opened, key, new { date, minutes, note = (string?)null });
        var list = await JsonOfAsync(response, HttpStatusCode.Created);
        return list.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("date").GetString() == date && item.GetProperty("minutes").GetInt32() == minutes)
            .GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> ListAsync(HttpClient client, Guid projectId, string query = "", string? evidenceFile = null)
    {
        using var response = await SendAsync(client, HttpMethod.Get, ListUrl(projectId, query), evidenceFile: evidenceFile);
        return await JsonOfAsync(response);
    }

    private static Guid[] IdsOf(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];

    private static async Task SetBillableAsync(
        QepApiFactory factory, Guid projectId, bool billable, params Guid[] entryIds)
    {
        using var client = CreateBillingReader(factory);
        using var response = await SendAsync(client, HttpMethod.Put, BillableUrl(projectId), new { entryIds, billable });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task TheStateOfEveryChargeStatusIsTheSameInTheListAndInTheFilter()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var entries = new Dictionary<string, Guid>();
        var number = 0L;
        foreach (var status in Enum.GetValues<ProjectChargeStatus>())
        {
            var entry = await LogAsync(factory, opened, "HU-1", $"2026-12-0{(int)status + 1}", 30);
            await ClaimAsync(factory, entry, await SeedChargeAsync(factory, opened.ProjectId, ++number, status));
            entries[status.ToString()] = entry;
        }

        entries["Plain"] = await LogAsync(factory, opened, "HU-1", "2026-12-08", 30);
        entries["Apart"] = await LogAsync(factory, opened, "HU-2", "2026-12-09", 30);
        await SetBillableAsync(factory, opened.ProjectId, false, entries["Apart"]);
        using var client = CreateBillingReader(factory);

        var page = await ListAsync(client, opened.ProjectId, "?pageSize=100", evidenceFile: "projects_time_entries_billing_states.json");

        var byId = page.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetGuid());
        string StateOf(string key) => byId[entries[key]].GetProperty("state").GetString()!;
        // La regla en memoria (StateOf) y la de SQL (el filtro) coinciden en los cinco estados del cobro.
        Dictionary<ProjectChargeStatus, string> expectedStates = new()
        {
            [ProjectChargeStatus.Draft] = "InDraft",
            [ProjectChargeStatus.Confirmed] = "Billed",
            [ProjectChargeStatus.Invoiced] = "Billed",
            [ProjectChargeStatus.Paid] = "Billed",
            [ProjectChargeStatus.Voided] = "Unbilled",
        };
        Assert.Equal(Enum.GetValues<ProjectChargeStatus>().Order(), expectedStates.Keys.Order());
        foreach (var (status, expected) in expectedStates)
        {
            Assert.Equal(expected, StateOf(status.ToString()));
        }

        Assert.Equal("Unbilled", StateOf("Plain"));
        Assert.Equal("NonBillable", StateOf("Apart"));
        foreach (var state in Enum.GetValues<TimeEntryState>())
        {
            var filtered = await ListAsync(client, opened.ProjectId, $"?state={state}&pageSize=100");
            var expected = byId.Values
                .Where(item => item.GetProperty("state").GetString() == state.ToString())
                .Select(item => item.GetProperty("id").GetGuid())
                .Order();
            Assert.Equal(expected, IdsOf(filtered).Order());
            Assert.Equal(expected.Count(), filtered.GetProperty("total").GetInt32());
        }

        // chargeId viaja sólo con InDraft y Billed.
        foreach (var item in entries.Values.Select(id => byId[id]))
        {
            var state = item.GetProperty("state").GetString();
            Assert.Equal(state is "InDraft" or "Billed", item.GetProperty("chargeId").ValueKind == JsonValueKind.String);
        }
    }

    [Fact]
    public async Task EachHourIsValuedByTheRoleOfItsPersonAndWithoutBillingManageNoValueTravels()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        await PutTeamAsync(factory, opened.ProjectId, opened.Setup.Members.Worker.MembershipId);
        var walter = await LogAsync(factory, opened, "HU-1", "2026-12-19", 90);
        var lina = await LogAsync(factory, opened, "HU-1", "2026-12-18", 60, byLina: true);
        using var billing = CreateBillingReader(factory);
        using var reader = CreateReader(factory);

        var withValue = await ListAsync(billing, opened.ProjectId, evidenceFile: "projects_time_entries_with_value.json");
        using var withoutResponse = await SendAsync(reader, HttpMethod.Get, ListUrl(opened.ProjectId), evidenceFile: "projects_time_entries_without_billing.json");
        var without = await JsonOfAsync(withoutResponse);

        var items = withValue.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetGuid());
        Assert.Equal(142_500m, items[walter].GetProperty("value").GetDecimal());
        Assert.Equal(JsonValueKind.Null, items[lina].GetProperty("value").ValueKind);
        Assert.Equal("Walter Trabajador", items[walter].GetProperty("memberName").GetString());
        Assert.Equal("HU-1", items[walter].GetProperty("storyKey").GetString());
        Assert.Equal(JsonValueKind.String, withValue.GetProperty("currency").ValueKind);
        // A-4: sin projects.billing.manage ningún valor viaja.
        Assert.All(without.GetProperty("items").EnumerateArray(), item => Assert.Equal(JsonValueKind.Null, item.GetProperty("value").ValueKind));
        Assert.Equal(JsonValueKind.Null, without.GetProperty("currency").ValueKind);
        Assert.DoesNotContain("142500", await BodyAsync(withoutResponse), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheListIsNewestFirstFilteredByDatesAndPersonAndPagedWithTheTotalOfTheWholeFilter()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var ids = new List<Guid>();
        for (var day = 1; day <= 7; day++)
        {
            ids.Add(await LogAsync(factory, opened, "HU-1", $"2026-12-0{day}", 10 * day));
        }

        var other = await LogAsync(factory, opened, "HU-2", "2026-12-04", 5, byLina: true);
        using var client = CreateReader(factory);

        var all = await ListAsync(client, opened.ProjectId);
        var window = await ListAsync(client, opened.ProjectId, "?from=2026-12-02&to=2026-12-04");
        var second = await ListAsync(client, opened.ProjectId, "?pageSize=3&page=2");
        var lina = await ListAsync(client, opened.ProjectId, $"?memberId={opened.Setup.Members.Lead.MembershipId}");
        var clamped = await ListAsync(client, opened.ProjectId, "?pageSize=5000&page=0");

        Assert.Equal(8, all.GetProperty("total").GetInt32());
        Assert.Equal(25, all.GetProperty("pageSize").GetInt32());
        Assert.Equal("2026-12-07", all.GetProperty("items")[0].GetProperty("date").GetString());
        Assert.Equal(4, window.GetProperty("total").GetInt32());
        Assert.Equal(4, window.GetProperty("items").GetArrayLength());
        Assert.Contains(other, IdsOf(window));
        Assert.Equal(3, second.GetProperty("items").GetArrayLength());
        Assert.Equal(8, second.GetProperty("total").GetInt32());
        Assert.Equal(2, second.GetProperty("page").GetInt32());
        Assert.Equal([other], IdsOf(lina));
        Assert.Equal(100, clamped.GetProperty("pageSize").GetInt32());
        Assert.Equal(1, clamped.GetProperty("page").GetInt32());
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public async Task TheListAnswers403WithoutReadOrFromAnotherTenant404ForAnUnknownProjectAnd422ForABadState()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        using var noPermission = CreateClient(factory, SubjectId, TenantId, ProjectsPermissions.Work);
        using var reader = CreateReader(factory);

        using var forbidden = await SendAsync(noPermission, HttpMethod.Get, ListUrl(opened.ProjectId));
        using var foreign = await SendAsync(reader, HttpMethod.Get, ListUrl(opened.ProjectId, tenantId: OtherTenantId));
        using var missing = await SendAsync(reader, HttpMethod.Get, ListUrl(Guid.CreateVersion7()));
        using var badState = await SendAsync(reader, HttpMethod.Get, ListUrl(opened.ProjectId, "?state=Everything"));
        using var badRange = await SendAsync(reader, HttpMethod.Get, ListUrl(opened.ProjectId, "?from=2026-12-05&to=2026-12-04"));

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal((HttpStatusCode)422, badState.StatusCode);
        Assert.Contains("state", (await ProblemOfAsync(badState)).Errors.Keys);
        Assert.Equal((HttpStatusCode)422, badRange.StatusCode);
        Assert.Contains("to", (await ProblemOfAsync(badRange)).Errors.Keys);
    }

    [Fact]
    public async Task SettingAsideTakesTheHoursOutOfTheChargeAndCanBeReverted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var first = await LogAsync(factory, opened, "HU-1", "2026-12-19", 30);
        var second = await LogAsync(factory, opened, "HU-1", "2026-12-18", 45);
        using var client = CreateBillingReader(factory);

        using var apart = await SendAsync(
            client, HttpMethod.Put, BillableUrl(opened.ProjectId), new { entryIds = new[] { first, second, first }, billable = false },
            evidenceFile: "projects_time_entries_billable_set_aside.json");
        var afterApart = await ListAsync(client, opened.ProjectId, "?state=NonBillable");
        using var back = await SendAsync(client, HttpMethod.Put, BillableUrl(opened.ProjectId), new { entryIds = new[] { first }, billable = true });
        var afterBack = await ListAsync(client, opened.ProjectId, "?state=Unbilled");

        Assert.Equal(HttpStatusCode.NoContent, apart.StatusCode);
        Assert.Equal(new[] { first, second }.Order(), IdsOf(afterApart).Order());
        Assert.Equal(HttpStatusCode.NoContent, back.StatusCode);
        Assert.Equal([first], IdsOf(afterBack));
        // Una auditoría por registro que cambió (dos al apartar, una al volver) y la versión del registro sube una vez por cambio.
        Assert.Equal(3, await CountAuditEntriesByActionAsync(factory, "projects.time_entry.updated"));
        Assert.Equal(2, await CountAuditEntriesAsync(factory, "projects.time_entry.updated", first.ToString()));
    }

    [Fact]
    public async Task OneBilledEntryChangesNoneOfTheListAndTheNotFoundGoesBeforeTheBilledOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var free = await LogAsync(factory, opened, "HU-1", "2026-12-19", 30);
        var billed = await LogAsync(factory, opened, "HU-1", "2026-12-18", 45);
        await ClaimAsync(factory, billed, await SeedChargeAsync(factory, opened.ProjectId, 1, ProjectChargeStatus.Invoiced));
        using var client = CreateBillingReader(factory);

        using var rejected = await SendAsync(
            client, HttpMethod.Put, BillableUrl(opened.ProjectId), new { entryIds = new[] { free, billed }, billable = false },
            evidenceFile: "projects_time_entries_billable_billed_422.json");
        using var notFoundFirst = await SendAsync(
            client, HttpMethod.Put, BillableUrl(opened.ProjectId), new { entryIds = new[] { billed, Guid.CreateVersion7() }, billable = false });
        var stillBillable = await ListAsync(client, opened.ProjectId, "?state=NonBillable");

        Assert.Equal((HttpStatusCode)422, rejected.StatusCode);
        Assert.Equal("projects.time_entry.billed", (await ProblemOfAsync(rejected)).Code);
        Assert.Equal(HttpStatusCode.NotFound, notFoundFirst.StatusCode);
        Assert.Equal("projects.time_entry.not_found", (await ProblemOfAsync(notFoundFirst)).Code);
        Assert.Empty(IdsOf(stillBillable));
        Assert.Equal(0, await CountAuditEntriesByActionAsync(factory, "projects.time_entry.updated"));
    }

    [Fact]
    public async Task AnEntryInADraftIsReleasedWhenItIsSetAside()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var entry = await LogAsync(factory, opened, "HU-1", "2026-12-19", 30);
        await ClaimAsync(factory, entry, await SeedChargeAsync(factory, opened.ProjectId, 1, ProjectChargeStatus.Draft));
        using var client = CreateBillingReader(factory);
        Assert.Equal([entry], IdsOf(await ListAsync(client, opened.ProjectId, "?state=InDraft")));

        await SetBillableAsync(factory, opened.ProjectId, false, entry);

        var apart = (await ListAsync(client, opened.ProjectId, "?state=NonBillable")).GetProperty("items")[0];
        Assert.Equal(entry, apart.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, apart.GetProperty("chargeId").ValueKind);
        Assert.Equal(1, await ExecuteScalarAsync(factory, $"SELECT count(*) FROM projects.project_time_entries WHERE id = '{entry}' AND charge_id IS NULL"));
    }

    [Fact]
    public async Task SettingAsideWorksOnAPausedProjectAndNeedsBillingManageNotManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var entry = await LogAsync(factory, opened, "HU-1", "2026-12-19", 30);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var paused = await SendAsync(lina, HttpMethod.Post, $"{opened.BoardUrl}/pause", ifMatch: "\"1\"");
        await JsonOfAsync(paused);
        using var withManage = CreateClient(
            factory, SubjectId, TenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage, ProjectsPermissions.Work);

        using var denied = await SendAsync(withManage, HttpMethod.Put, BillableUrl(opened.ProjectId), new { entryIds = new[] { entry }, billable = false });
        using var foreign = await SendAsync(
            CreateBillingReader(factory), HttpMethod.Put, BillableUrl(opened.ProjectId, OtherTenantId), new { entryIds = new[] { entry }, billable = false });
        await SetBillableAsync(factory, opened.ProjectId, false, entry);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal([entry], IdsOf(await ListAsync(CreateReader(factory), opened.ProjectId, "?state=NonBillable")));
    }

    [Fact]
    public async Task TheBodyIsValidatedBeforeAnythingIsRead()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        using var client = CreateBillingReader(factory);

        using var empty = await SendAsync(client, HttpMethod.Put, BillableUrl(opened.ProjectId), new { entryIds = Array.Empty<Guid>(), billable = true });
        using var noValue = await SendAsync(client, HttpMethod.Put, BillableUrl(opened.ProjectId), new { entryIds = new[] { Guid.CreateVersion7() } });
        using var unknown = await SendAsync(client, HttpMethod.Put, BillableUrl(Guid.CreateVersion7()), new { entryIds = new[] { Guid.CreateVersion7() }, billable = true });

        Assert.Equal((HttpStatusCode)422, empty.StatusCode);
        Assert.Contains("entryIds", (await ProblemOfAsync(empty)).Errors.Keys);
        Assert.Equal((HttpStatusCode)422, noValue.StatusCode);
        Assert.Contains("billable", (await ProblemOfAsync(noValue)).Errors.Keys);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task ABilledEntryIsNotEditedNorDeletedAndTheStoryListFlagsIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var billed = await LogAsync(factory, opened, "HU-1", "2026-12-19", 30);
        var free = await LogAsync(factory, opened, "HU-1", "2026-12-18", 45);
        await ClaimAsync(factory, billed, await SeedChargeAsync(factory, opened.ProjectId, 1, ProjectChargeStatus.Paid));
        await SetBillableAsync(factory, opened.ProjectId, false, free);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        var entriesUrl = $"{opened.StoryUrl("HU-1")}/time-entries";

        using var edit = await SendAsync(
            walter, HttpMethod.Put, $"{entriesUrl}/{billed}", new { date = "2026-12-19", minutes = 60, note = (string?)null },
            evidenceFile: "projects_time_entry_update_billed_422.json");
        using var delete = await SendAsync(walter, HttpMethod.Delete, $"{entriesUrl}/{billed}");
        var list = await JsonOfAsync(await SendAsync(walter, HttpMethod.Get, entriesUrl));

        Assert.Equal((HttpStatusCode)422, edit.StatusCode);
        Assert.Equal("projects.time_entry.billed", (await ProblemOfAsync(edit)).Code);
        Assert.Equal((HttpStatusCode)422, delete.StatusCode);
        Assert.Equal("projects.time_entry.billed", (await ProblemOfAsync(delete)).Code);
        var items = list.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetGuid());
        Assert.True(items[billed].GetProperty("billed").GetBoolean());
        Assert.False(items[billed].GetProperty("canEdit").GetBoolean());
        Assert.False(items[free].GetProperty("billable").GetBoolean());
        Assert.True(items[free].GetProperty("canEdit").GetBoolean());
        Assert.False(items[free].GetProperty("billed").GetBoolean());
        // Un registro no facturable se edita y se borra como cualquier otro.
        using var editFree = await SendAsync(walter, HttpMethod.Put, $"{entriesUrl}/{free}", new { date = "2026-12-18", minutes = 50, note = (string?)null });
        Assert.Equal(HttpStatusCode.OK, editFree.StatusCode);
    }

    [Fact]
    public async Task ABilledEntryOfSomeoneElseIsNotEditedNorDeletedEvenWithManage()
    {
        // A-3: «tampoco con projects.manage». La hora es de Walter y quien llama gestiona proyectos sin ser el autor.
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        var billed = await LogAsync(factory, opened, "HU-1", "2026-12-19", 30);
        await ClaimAsync(factory, billed, await SeedChargeAsync(factory, opened.ProjectId, 1, ProjectChargeStatus.Confirmed));
        using var manager = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var entriesUrl = $"{opened.StoryUrl("HU-1")}/time-entries";

        using var edit = await SendAsync(manager, HttpMethod.Put, $"{entriesUrl}/{billed}", new { date = "2026-12-19", minutes = 60, note = (string?)null });
        using var delete = await SendAsync(manager, HttpMethod.Delete, $"{entriesUrl}/{billed}");
        var list = await JsonOfAsync(await SendAsync(manager, HttpMethod.Get, entriesUrl));

        Assert.Equal("projects.time_entry.billed", (await ProblemOfAsync(edit)).Code);
        Assert.Equal("projects.time_entry.billed", (await ProblemOfAsync(delete)).Code);
        var item = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(30, item.GetProperty("minutes").GetInt32());
        Assert.False(item.GetProperty("canEdit").GetBoolean());
    }

    [Fact]
    public async Task APageFarBeyondTheEndIsEmptyAndTheTotalIsStillRight()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        await LogAsync(factory, opened, "HU-1", "2026-12-19", 30);
        await LogAsync(factory, opened, "HU-1", "2026-12-18", 45);
        using var client = CreateReader(factory);

        // El salto (page - 1) * pageSize desbordaba el entero y respondía 500.
        var page = await ListAsync(client, opened.ProjectId, "?page=2147483647&pageSize=100");

        Assert.Equal(0, page.GetProperty("items").GetArrayLength());
        Assert.Equal(2, page.GetProperty("total").GetInt32());
    }

    private static async Task<int> ExecuteScalarAsync(QepApiFactory factory, string sql)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<Modules.Projects.Infrastructure.Persistence.ProjectsDbContext>();
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task PutRolesWithDollarRatesAsync(QepApiFactory factory)
    {
        using var manager = CreateManager(factory);
        var support = Guid.Parse("01900000-0000-7000-8000-000000000a03");
        var design = Guid.Parse("01900000-0000-7000-8000-000000000a02");
        using var response = await SendAsync(manager, HttpMethod.Put, $"{ProjectsUrl()}/roles", new
        {
            roles = new[]
            {
                new { id = DevelopmentRole, name = "Desarrollo", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 120_000m }, new { currency = "USD", hourlyRate = 35m } } },
                new { id = design, name = "Diseño", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 80_000m }, new { currency = "USD", hourlyRate = 28m } } },
                new { id = support, name = "Soporte", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 60_000m } } },
            },
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task PutTeamRolesAsync(QepApiFactory factory, Guid projectId, long version, params (Guid MemberId, Guid RoleId)[] team)
    {
        using var client = CreateBillingReader(factory);
        using var saved = await SendAsync(
            client, HttpMethod.Put, $"{ProjectsUrl()}/{projectId}/team",
            new { members = team.Select(row => new { memberId = row.MemberId, roleId = (Guid?)row.RoleId }).ToArray() }, ifMatch: $"\"{version}\"");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    // A-1 y A-5 (tarjeta 713): la cotización está en dólares y la empresa en pesos. La hora de un rol que no se cotizó vale con su tarifa en dólares (28 por
    // hora), la del cotizado con la congelada (95 000, no los 35 de la configuración) y nunca con una cifra en pesos.
    [Fact]
    public async Task HoursOfADollarProjectAreValuedWithTheDollarRateOfTheRoleOrTheFrozenOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        await PutRolesWithDollarRatesAsync(factory);
        var walter = opened.Setup.Members.Worker.MembershipId;
        var lina = opened.Setup.Members.Lead.MembershipId;
        await PutTeamRolesAsync(factory, opened.ProjectId, 0, (walter, DevelopmentRole), (lina, Guid.Parse("01900000-0000-7000-8000-000000000a02")));
        var walterEntry = await LogAsync(factory, opened, "HU-1", "2026-12-19", 90);
        var linaEntry = await LogAsync(factory, opened, "HU-1", "2026-12-18", 60, byLina: true);
        using var billing = CreateBillingReader(factory);

        var page = await ListAsync(billing, opened.ProjectId);

        var items = page.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetGuid());
        Assert.Equal(142_500m, items[walterEntry].GetProperty("value").GetDecimal());
        Assert.Equal(28m, items[linaEntry].GetProperty("value").GetDecimal());
        Assert.Equal("USD", page.GetProperty("currency").GetString());
    }

    // A-2: un rol que no se cotizó y no tiene tarifa en dólares no se valora, ni en la lista de horas ni en las horas sin cobrar, y no se rellena con pesos.
    [Fact]
    public async Task HoursOfARoleWithoutADollarRateAreNotValuedInTheListNorInTheUnbilledTime()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenQuotedAsync(factory);
        await PutRolesWithDollarRatesAsync(factory);
        var walter = opened.Setup.Members.Worker.MembershipId;
        var lina = opened.Setup.Members.Lead.MembershipId;
        await PutTeamRolesAsync(factory, opened.ProjectId, 0, (walter, DevelopmentRole), (lina, Guid.Parse("01900000-0000-7000-8000-000000000a03")));
        var walterEntry = await LogAsync(factory, opened, "HU-1", "2026-12-19", 90);
        var linaEntry = await LogAsync(factory, opened, "HU-1", "2026-12-18", 60, byLina: true);
        using var billing = CreateBillingReader(factory);

        var page = await ListAsync(billing, opened.ProjectId);
        using var unbilled = await SendAsync(CreateBillingClient(factory), HttpMethod.Get, $"{ProjectsUrl()}/unbilled-time");
        var view = await JsonOfAsync(unbilled);

        var items = page.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetGuid());
        Assert.Equal(142_500m, items[walterEntry].GetProperty("value").GetDecimal());
        Assert.Equal(JsonValueKind.Null, items[linaEntry].GetProperty("value").ValueKind);
        var totals = view.GetProperty("totals");
        Assert.Equal(150, totals.GetProperty("minutes").GetInt32());
        Assert.Equal(60, totals.GetProperty("unpricedMinutes").GetInt32());
        var values = totals.GetProperty("values").EnumerateArray().Select(value => (value.GetProperty("currency").GetString(), value.GetProperty("value").GetDecimal())).ToArray();
        Assert.Equal([("USD", 142_500m)], values);
    }
}
