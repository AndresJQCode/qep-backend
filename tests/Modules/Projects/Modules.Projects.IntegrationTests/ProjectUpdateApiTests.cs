using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Tenancy.Domain;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Cambiar el nombre y el responsable por HTTP (tarjeta 800). El proyecto es el del seed: «Portal de pacientes», con Walter de
/// responsable.</summary>
public sealed class ProjectUpdateApiTests
{
    private const string NewName = "Portal de pacientes 2027";
    private const string UpdatedAction = "projects.project.updated";
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static async Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory)> OpenWithClockAsync()
    {
        var clock = new MutableTenantClock(Now);
        return await OpenAsync(configureServices: clock.Replace());
    }

    private static object Body(string? name, Guid? responsibleMemberId) => new { name, responsibleMemberId };

    private static Task<HttpResponseMessage> UpdateAsync(
        HttpClient client, OpenedBoard opened, object body, long version, string? evidenceFile = null) =>
        SendAsync(client, HttpMethod.Put, opened.BoardUrl, body, evidenceFile, $"\"{version}\"");

    private static async Task LogAsync(HttpClient client, OpenedBoard opened, string key, int minutes)
    {
        using var response = await SendAsync(
            client, HttpMethod.Post, $"{opened.StoryUrl(key)}/time-entries",
            new { date = "2026-12-19", minutes, note = (string?)null });
        await JsonOfAsync(response, HttpStatusCode.Created);
    }

    private static async Task<long> VersionOfAsync(HttpClient client, OpenedBoard opened) =>
        (await opened.GetBoardAsync(client)).GetProperty("version").GetInt64();

    private static List<string> ActionsOf(JsonElement board) =>
        [.. board.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()!)];

    private static async Task<(Guid ActorId, string[] ChangedFields)> UpdateAuditAsync(QepApiFactory factory, Guid projectId)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var query = new NpgsqlCommand(
            "SELECT actor_id::text, changed_fields::text FROM audit.entries WHERE action = @action AND resource_id = @resourceId",
            connection);
        query.Parameters.AddWithValue("action", UpdatedAction);
        query.Parameters.AddWithValue("resourceId", projectId.ToString());
        await using var reader = await query.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
        return (Guid.Parse(reader.GetString(0)), JsonSerializer.Deserialize<string[]>(reader.GetString(1))!);
    }

    [Fact]
    public async Task TheProjectIsRenamedAndHandedOverAndTheQuotationKeepsItsName()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        var walterId = opened.Setup.Members.Worker.MembershipId;
        var linaId = opened.Setup.Members.Lead.MembershipId;
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var reader = CreateReader(factory);
        using var assigned = await SendAsync(
            walter, HttpMethod.Put, opened.StoryUrl("HU-1"),
            new
            {
                title = "Talleres con el cliente",
                description = (string?)null,
                assigneeMemberId = walterId,
                epicId = opened.Epics["Descubrimiento"],
                dueDate = (string?)null,
                criteria = Array.Empty<object>(),
            },
            ifMatch: "\"1\"");
        await JsonOfAsync(assigned);
        await LogAsync(walter, opened, "HU-1", 60);
        var version = await VersionOfAsync(reader, opened);

        using var response = await UpdateAsync(lina, opened, Body(NewName, linaId), version, "projects_project_updated.json");

        var board = await JsonOfAsync(response);
        Assert.Equal(version + 1, board.GetProperty("version").GetInt64());
        Assert.Equal(NewName, board.GetProperty("name").GetString());
        Assert.Equal("Lina Líder", board.GetProperty("responsibleName").GetString());
        var story = board.GetProperty("stories").EnumerateArray()
            .Single(candidate => candidate.GetProperty("key").GetString() == "HU-1");
        Assert.Equal(walterId, story.GetProperty("assigneeMemberId").GetGuid());
        Assert.Equal(60, story.GetProperty("loggedMinutes").GetInt32());
        using var list = await SendAsync(reader, HttpMethod.Get, ProjectsUrl());
        var listed = Assert.Single((await JsonOfAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal(NewName, listed.GetProperty("name").GetString());
        Assert.Equal("Lina Líder", listed.GetProperty("responsibleName").GetString());
        using var quotation = await SendAsync(
            opened.Setup.Lead, HttpMethod.Get, $"{ProjectsUrl()}/quotations/{opened.Setup.Quotation.Id}");
        Assert.Equal("Portal de pacientes", (await JsonOfAsync(quotation)).GetProperty("name").GetString());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, UpdatedAction, opened.ProjectId.ToString()));
        var (actorId, changedFields) = await UpdateAuditAsync(factory, opened.ProjectId);
        Assert.Equal(opened.Setup.Members.Lead.UserId, actorId);
        Assert.Equal(["name", "responsibleMemberId"], changedFields);
    }

    [Fact]
    public async Task SavingTheSameValuesKeepsTheVersionAndLeavesNoAudit()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);

        using var response = await UpdateAsync(
            lina, opened, Body("  Portal de pacientes  ", opened.Setup.Members.Worker.MembershipId), 1,
            "projects_project_update_unchanged.json");

        Assert.Equal(1, (await JsonOfAsync(response)).GetProperty("version").GetInt64());
        Assert.Equal(0, await CountAuditEntriesAsync(factory, UpdatedAction, opened.ProjectId.ToString()));
    }

    [Fact]
    public async Task ThePausedProjectOffersUpdateAndAcceptsIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var paused = await SendAsync(lina, HttpMethod.Post, $"{opened.BoardUrl}/pause", ifMatch: "\"1\"");
        Assert.Equal(["Update", "Resume", "Close", "Cancel"], ActionsOf(await JsonOfAsync(paused)));

        using var response = await UpdateAsync(lina, opened, Body(NewName, opened.Setup.Members.Lead.MembershipId), 2);

        var board = await JsonOfAsync(response);
        Assert.Equal("Paused", board.GetProperty("status").GetString());
        Assert.Equal(NewName, board.GetProperty("name").GetString());
        Assert.Equal(3, board.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task TheErrorsOfTheContract()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var walterId = opened.Setup.Members.Worker.MembershipId;

        using var empty = await UpdateAsync(lina, opened, Body("", walterId), 1, "projects_project_update_validation_failed.json");
        using var tooLong = await UpdateAsync(lina, opened, Body(new string('a', 201), walterId), 1);
        using var nothing = await UpdateAsync(lina, opened, new { }, 1);

        foreach (var (response, keys) in new (HttpResponseMessage, string[])[]
        {
            (empty, ["name"]),
            (tooLong, ["name"]),
            (nothing, ["name", "responsibleMemberId"]),
        })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("validation.failed", code);
            Assert.Equal(keys, errors.Keys.Order(StringComparer.Ordinal));
        }

        foreach (var member in new[] { opened.Setup.Members.Advisor, opened.Setup.Members.Suspended })
        {
            using var notEligible = await UpdateAsync(lina, opened, Body(NewName, member.MembershipId), 1);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, notEligible.StatusCode);
            var (code, errors) = await ProblemOfAsync(notEligible);
            Assert.Equal("projects.project.responsible_not_eligible", code);
            Assert.Equal(["responsibleMemberId"], errors.Keys);
        }

        using var unknown = await SendAsync(
            lina, HttpMethod.Put, $"{ProjectsUrl()}/{Guid.CreateVersion7()}", Body(NewName, walterId),
            "projects_project_update_not_found.json", "\"1\"");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(unknown)).Code);
        using var stale = await UpdateAsync(lina, opened, Body(NewName, walterId), 9);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        using var withoutHeader = await SendAsync(lina, HttpMethod.Put, opened.BoardUrl, Body(NewName, walterId));
        Assert.Equal((HttpStatusCode)428, withoutHeader.StatusCode);
        Assert.Equal("precondition.if_match_required", (await ProblemOfAsync(withoutHeader)).Code);

        var board = await opened.GetBoardAsync(lina);
        Assert.Equal("Portal de pacientes", board.GetProperty("name").GetString());
        Assert.Equal(1, board.GetProperty("version").GetInt64());
        Assert.Equal(0, await CountAuditEntriesAsync(factory, UpdatedAction, opened.ProjectId.ToString()));
    }

    [Fact]
    public async Task RenamingWorksWhenTheResponsibleLostTheirMembership()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        var walterId = opened.Setup.Members.Worker.MembershipId;
        await ExecuteSqlAsync(factory, $"UPDATE tenancy.memberships SET state = 'Suspended' WHERE id = '{walterId}'");

        using var response = await UpdateAsync(lina, opened, Body(NewName, walterId), 1);

        var board = await JsonOfAsync(response);
        Assert.Equal(NewName, board.GetProperty("name").GetString());
        Assert.Equal(walterId, board.GetProperty("responsibleMemberId").GetGuid());
    }

    [Fact]
    public async Task OnlyAManagerOfTheCompanyUpdatesIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        var body = Body(NewName, opened.Setup.Members.Lead.MembershipId);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var reader = CreateReader(factory);
        await SeedTenantAsync(factory, OtherTenantId);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage);

        using var asWorker = await UpdateAsync(walter, opened, body, 1);
        using var asReader = await UpdateAsync(reader, opened, body, 1);
        using var asOther = await UpdateAsync(other, opened, body, 1);

        Assert.Equal(HttpStatusCode.Forbidden, asWorker.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asReader.StatusCode);
        // En la ruta de otra empresa, 403 y nunca 404: un 404 confirmaría que el proyecto existe en otra empresa.
        Assert.Equal(HttpStatusCode.Forbidden, asOther.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemOfAsync(asOther)).Code);
    }

    [Fact]
    public async Task WithTheModuleOffTheUpdateIs403ModuleNotEnabled()
    {
        var (database, factory) = await OpenAsync(TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Projects));
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);

        using var response = await SendAsync(
            manager, HttpMethod.Put, $"{ProjectsUrl()}/{Guid.CreateVersion7()}", Body(NewName, Guid.CreateVersion7()), ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", (await ProblemOfAsync(response)).Code);
    }

    [Fact]
    public async Task TheNextNoticeReachesTheNewResponsible()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        var linaId = opened.Setup.Members.Lead.MembershipId;
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var updated = await UpdateAsync(lina, opened, Body(NewName, linaId), 1);
        await JsonOfAsync(updated);

        await LogAsync(walter, opened, "HU-1", 1440);

        var payload = Assert.Single(
            await ProjectsWorkerTestSupport.OutboxPayloadsAsync(factory, ProjectsEventNames.HoursThresholdReached));
        Assert.Equal(linaId, payload.GetProperty("responsibleMemberId").GetGuid());
        Assert.Equal(NewName, payload.GetProperty("projectName").GetString());
    }
}
