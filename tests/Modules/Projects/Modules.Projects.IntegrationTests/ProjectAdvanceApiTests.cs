using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-22 (tarjeta 638), pasos 8 a 11: el anticipo por HTTP contra Postgres, sobre un proyecto creado con
/// <c>POST /from-quotation</c> de una cotización que <b>exige</b> el anticipo. Los esperados son los literales de la siembra de
/// <see cref="ApproveWithBillingAsync"/>: en <c>Fixed</c>, Anticipo de 40 % y 4000000 de base; en <c>Executed</c>, de 20 % y 2000000. El reloj del
/// tenant es fijo: 2026-12-22T15:00Z, que en Bogotá es el 22 de diciembre a las 10:00.</summary>
public sealed class ProjectAdvanceApiTests
{
    /// <summary>El proyecto de una cotización que exige el anticipo, ya creado por <c>POST /from-quotation</c>, con las claves HU-n resueltas a ids.</summary>
    private static async Task<OpenedBoard> OpenAdvanceAsync(
        QepApiFactory factory, ProjectBillingMode mode = ProjectBillingMode.Fixed, bool advanceRequired = true)
    {
        var setup = await SetUpApprovedWithBillingAsync(factory, mode, advanceRequired: advanceRequired);
        return await OpenProjectOfAsync(factory, setup, setup.Quotation.Id);
    }

    private static async Task<OpenedBoard> OpenProjectOfAsync(QepApiFactory factory, Setup setup, Guid quotationId)
    {
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager,
            HttpMethod.Post,
            $"{ProjectsUrl()}/from-quotation",
            new { quotationId, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var board = await OpenedBoard.JsonOfAsync(created, HttpStatusCode.Created);
        return new OpenedBoard(
            setup,
            board.GetProperty("id").GetGuid(),
            Guid.Empty,
            board.GetProperty("stories").EnumerateArray().ToDictionary(story => story.GetProperty("key").GetString()!, story => story.GetProperty("id").GetGuid()),
            board.GetProperty("epics").EnumerateArray().ToDictionary(epic => epic.GetProperty("name").GetString()!, epic => epic.GetProperty("id").GetGuid()));
    }

    /// <summary>Quien mira el tablero con el dinero: «Lina Líder» con <c>projects.read</c> y <c>projects.billing.manage</c>.</summary>
    private static HttpClient CreateBillingReader(QepApiFactory factory, Setup setup) =>
        CreateClient(factory, setup.Members.Lead.UserId.ToString(), TenantId, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

    private static async Task<JsonElement> GetBoardAsync(HttpClient client, Guid projectId, string? evidenceFile = null)
    {
        using var response = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{projectId}", evidenceFile: evidenceFile);
        return await OpenedBoard.JsonOfAsync(response);
    }

    private static string MoveUrl(OpenedBoard opened, string key) => $"{opened.StoryUrl(key)}/move";

    /// <summary>Mueve la historia con la versión que el tablero tiene ahora (la que el cliente leyó).</summary>
    private static async Task<HttpResponseMessage> MoveAsync(
        QepApiFactory factory, HttpClient client, OpenedBoard opened, string key, string column, string? evidenceFile = null)
    {
        var version = await BoardVersionAsync(factory, opened.ProjectId);
        return await SendAsync(client, HttpMethod.Post, MoveUrl(opened, key), new { column }, evidenceFile, $"\"{version}\"");
    }

    private static string ColumnOf(JsonElement board, string key) =>
        board.GetProperty("stories").EnumerateArray()
            .Single(story => story.GetProperty("key").GetString() == key).GetProperty("column").GetString()!;

    [Fact]
    public async Task TheBoardShowsTheAdvanceHold()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenAdvanceAsync(factory);
        using var biller = CreateBillingReader(factory, opened.Setup);
        using var reader = CreateReader(factory);

        var withMoney = await GetBoardAsync(biller, opened.ProjectId, "project_board_advance_hold.json");
        var withoutMoney = await GetBoardAsync(reader, opened.ProjectId, "project_board_advance_hold_without_billing.json");

        Assert.Equal("Fixed", withMoney.GetProperty("billingMode").GetString());
        var hold = withMoney.GetProperty("advanceHold");
        Assert.Equal(40m, hold.GetProperty("percent").GetDecimal());
        Assert.Equal(4000000m, hold.GetProperty("amount").GetDecimal());
        Assert.True(hold.GetProperty("waivable").GetBoolean());
        // Esperar el anticipo no pausa el proyecto.
        Assert.Equal("Active", withMoney.GetProperty("status").GetString());
        Assert.Equal("Fixed", withoutMoney.GetProperty("billingMode").GetString());
        var holdWithoutMoney = withoutMoney.GetProperty("advanceHold");
        Assert.Equal(JsonValueKind.Null, holdWithoutMoney.GetProperty("percent").ValueKind);
        Assert.Equal(JsonValueKind.Null, holdWithoutMoney.GetProperty("amount").ValueKind);
        Assert.False(holdWithoutMoney.GetProperty("waivable").GetBoolean());
        Assert.Equal("Active", withoutMoney.GetProperty("status").GetString());
    }

    [Fact]
    public async Task MovingToInProgressIs422InColumnAndTheRestIsFree()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenAdvanceAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var manager = CreateManager(factory);

        using var blocked = await MoveAsync(factory, walter, opened, "HU-1", "InProgress", "project_story_move_advance_unpaid.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
        var (code, errors) = await ProblemOfAsync(blocked);
        Assert.Equal("projects.project.advance_unpaid", code);
        Assert.True(errors.ContainsKey("column"), "errors.column is missing");
        var untouched = await GetBoardAsync(manager, opened.ProjectId);
        Assert.Equal("ToDo", ColumnOf(untouched, "HU-1"));
        Assert.Equal(1, untouched.GetProperty("version").GetInt64());

        using var free = await MoveAsync(factory, walter, opened, "HU-1", "InReview", "project_story_move_other_column.json");

        var moved = await OpenedBoard.JsonOfAsync(free);
        Assert.Equal("InReview", moved.GetProperty("column").GetString());
        Assert.Equal(2, moved.GetProperty("version").GetInt64());
        // El movimiento bloqueado no dejó auditoría; el libre, una.
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.story.moved", opened.Stories["HU-1"].ToString()));
    }

    [Fact]
    public async Task AnExecutedProjectAlsoWaitsForItsAdvance()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenAdvanceAsync(factory, ProjectBillingMode.Executed);
        using var biller = CreateBillingReader(factory, opened.Setup);

        var board = await GetBoardAsync(biller, opened.ProjectId, "project_board_advance_hold_executed.json");

        Assert.Equal("Executed", board.GetProperty("billingMode").GetString());
        var hold = board.GetProperty("advanceHold");
        Assert.Equal(20m, hold.GetProperty("percent").GetDecimal());
        Assert.Equal(2000000m, hold.GetProperty("amount").GetDecimal());
        Assert.True(hold.GetProperty("waivable").GetBoolean());
    }

    [Fact]
    public async Task ABlankProjectAndOneWithoutTheRequirementAreNeverBlocked()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        // Una cotización que no exige el anticipo, aunque tenga el hito.
        using var withoutRequirement = await OpenAdvanceAsync(factory, advanceRequired: false);
        using var walter = CreateWorkerClient(factory, withoutRequirement.Setup.Members.Worker);
        using var reader = CreateReader(factory);

        var quotedBoard = await GetBoardAsync(reader, withoutRequirement.ProjectId);
        using var quotedMove = await MoveAsync(factory, walter, withoutRequirement, "HU-1", "InProgress");

        Assert.Equal(JsonValueKind.Null, quotedBoard.GetProperty("advanceHold").ValueKind);
        Assert.Equal(HttpStatusCode.OK, quotedMove.StatusCode);

        // Un proyecto en blanco: sin cotización detrás no hay anticipo.
        var blankId = await InsertBlankProjectAsync(factory, withoutRequirement.Setup.Members.Worker.MembershipId);
        using var lina = CreateManagerMemberClient(factory, withoutRequirement.Setup.Members.Lead);
        using var story = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{blankId}/stories", new { title = "Primera historia" }, ifMatch: "\"1\"");
        var storyId = (await OpenedBoard.JsonOfAsync(story, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var blankBoard = await GetBoardAsync(reader, blankId, "project_board_blank_without_hold.json");
        using var blankMove = await SendAsync(
            walter, HttpMethod.Post, $"{ProjectsUrl()}/{blankId}/stories/{storyId}/move", new { column = "InProgress" }, ifMatch: "\"2\"");

        Assert.Equal(JsonValueKind.Null, blankBoard.GetProperty("advanceHold").ValueKind);
        Assert.Equal("Executed", blankBoard.GetProperty("billingMode").GetString());
        Assert.Equal(HttpStatusCode.OK, blankMove.StatusCode);
    }
}
