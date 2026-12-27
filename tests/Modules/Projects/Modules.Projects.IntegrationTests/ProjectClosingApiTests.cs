using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Infrastructure;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;
using static Modules.Projects.IntegrationTests.ProjectsWorkerTestSupport;
using QuotationBillingMode = Modules.Quotations.Domain.ProjectBillingMode;
using QuotationTrigger = Modules.Quotations.Domain.ProjectMilestoneTrigger;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-26 (tarjeta 804), paso 13: cerrar, cancelar y reabrir por HTTP contra Postgres, y sus carreras. Los esperados son los
/// literales de la siembra de cobro fijo con el hito «Cierre» al cerrar (<see cref="ProjectsQuotationSeed.ApproveWithBillingAsync"/>): 1.000.000
/// exento.</summary>
public sealed class ProjectClosingApiTests
{
    private const string DueEvent = "projects.milestone.due.v1";

    private const string SupportEvent = "projects.support.ending.v1";

    private const string ClosedOn = "2026-01-15";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly object Closing = new { closedOn = ClosedOn, note = "Entregado y firmado" };

    private static readonly object Cancelling = new { reason = "El cliente no sigue" };

    private sealed record Opened(
        QepApiFactory Factory, Setup Setup, Guid ProjectId, HttpClient Lina, HttpClient Walter, HttpClient Biller,
        IAsyncDisposable Database)
        : IAsyncDisposable
    {
        public string Board => $"{ProjectsUrl()}/{ProjectId}";

        public async ValueTask DisposeAsync()
        {
            Lina.Dispose();
            Walter.Dispose();
            Biller.Dispose();
            Setup.Dispose();
            Factory.Dispose();
            await Database.DisposeAsync();
        }
    }

    // Un proyecto de cobro fijo cuyo hito «Cierre» se cobra al cerrar; el tablero queda en la versión 1 con cuatro historias sin hacer.
    private static async Task<Opened> OpenProjectAsync(int supportDays = 0)
    {
        var (database, factory) = await ProjectsApiHarness.OpenAsync();
        var setup = await SetUpApprovedWithBillingAsync(
            factory, QuotationBillingMode.Fixed, QuotationTrigger.Closing, supportDays: supportDays);
        var projectId = await CreateProjectAsync(factory, setup);
        return new Opened(
            factory, setup, projectId, CreateManagerMemberClient(factory, setup.Members.Lead),
            CreateWorkerClient(factory, setup.Members.Worker), CreateBiller(factory, setup), database);
    }

    // Por SQL: deja las historias hechas sin mover la versión del proyecto, que es la que las pruebas mandan en If-Match.
    private static Task<int> FinishStoriesAsync(Opened opened) =>
        ExecuteSqlAsync(
            opened.Factory, $"UPDATE projects.project_stories SET \"column\" = 'Done' WHERE project_id = '{opened.ProjectId}'");

    private static async Task<JsonElement> GetBoardAsync(Opened opened, HttpClient? client = null)
    {
        using var response = await SendAsync(client ?? opened.Lina, HttpMethod.Get, opened.Board);
        return await OpenedBoard.JsonOfAsync(response);
    }

    private static Task<HttpResponseMessage> CloseAsync(Opened opened, long version, object? body = null) =>
        SendAsync(opened.Lina, HttpMethod.Post, $"{opened.Board}/close", body ?? Closing, ifMatch: $"\"{version}\"");

    private static Task<HttpResponseMessage> CancelAsync(Opened opened, long version) =>
        SendAsync(opened.Lina, HttpMethod.Post, $"{opened.Board}/cancel", Cancelling, ifMatch: $"\"{version}\"");

    private static Task<HttpResponseMessage> ReopenAsync(Opened opened, long version) =>
        SendAsync(opened.Lina, HttpMethod.Post, $"{opened.Board}/reopen", ifMatch: $"\"{version}\"");

    private static async Task<JsonElement> OkAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        return await OpenedBoard.JsonOfAsync(response);
    }

    private static List<string?> StringsOf(JsonElement body, string name) =>
        [.. body.GetProperty(name).EnumerateArray().Select(value => value.GetString())];

    private static async Task<List<JsonElement>> ChargesAsync(Opened opened) =>
        [.. (await GetBillingAsync(opened.Biller, opened.ProjectId)).GetProperty("charges").EnumerateArray()];

    private static Guid StoryIdOf(JsonElement board, string key) =>
        board.GetProperty("stories").EnumerateArray()
            .Single(story => story.GetProperty("key").GetString() == key)
            .GetProperty("id").GetGuid();

    private static Guid EpicIdOf(JsonElement board, string name) =>
        board.GetProperty("epics").EnumerateArray()
            .Single(epic => epic.GetProperty("name").GetString() == name)
            .GetProperty("id").GetGuid();

    [Fact]
    public async Task ClosingChargesTheMilestoneAndNotifies()
    {
        await using var opened = await OpenProjectAsync();
        await FinishStoriesAsync(opened);
        Assert.Equal(["Cierre"], StringsOf(await GetBoardAsync(opened), "closingMilestones"));

        var board = await OkAsync(CloseAsync(opened, 1));

        Assert.Equal(
            [
                "advanceHold", "allowedActions", "availableOptionalPhases", "billingMode", "cancelReason", "cancelledAt", "closedOn",
                "closingMilestones", "closingNote", "customerId", "customerName", "epics", "estimatedMinutes", "hoursStatus", "id",
                "loggedMinutes", "myRunningTimer", "name", "outOfScopeCount", "pausedActions", "pausedAt", "pausedByName",
                "quotationId", "quotationNumber", "responsibleMemberId", "responsibleName", "status", "stories", "storiesDone",
                "storiesTotal", "support", "version",
            ],
            board.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Closed", board.GetProperty("status").GetString());
        Assert.Equal(2, board.GetProperty("version").GetInt64());
        Assert.Equal(ClosedOn, board.GetProperty("closedOn").GetString());
        Assert.Equal("Entregado y firmado", board.GetProperty("closingNote").GetString());
        Assert.Equal(JsonValueKind.Null, board.GetProperty("cancelledAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, board.GetProperty("cancelReason").ValueKind);
        Assert.Equal(["Reopen"], StringsOf(board, "allowedActions"));
        Assert.Empty(StringsOf(board, "closingMilestones"));
        Assert.Equal(board.GetRawText(), (await GetBoardAsync(opened)).GetRawText());

        var charge = Assert.Single(await ChargesAsync(opened));
        Assert.Equal("Milestone", charge.GetProperty("kind").GetString());
        Assert.Equal("Confirmed", charge.GetProperty("status").GetString());
        Assert.Equal(ClosingMilestone, charge.GetProperty("milestoneId").GetGuid());
        Assert.Equal("Cierre", charge.GetProperty("concept").GetString());
        Assert.Equal(1000000m, charge.GetProperty("base").GetDecimal());
        Assert.Equal(0m, charge.GetProperty("taxAmount").GetDecimal());
        Assert.Equal("Lina Líder", charge.GetProperty("createdByName").GetString());

        var chargeId = charge.GetProperty("id").GetGuid();
        var notice = Assert.Single(await OutboxPayloadsAsync(opened.Factory, DueEvent));
        Assert.Equal(chargeId, notice.GetProperty("chargeId").GetGuid());
        Assert.Equal(ClosingMilestone, notice.GetProperty("milestoneId").GetGuid());
        Assert.Equal(ClosedOn, notice.GetProperty("dueOn").GetString());
        Assert.Equal(1, await CountAuditEntriesAsync(opened.Factory, "projects.charge.created", chargeId.ToString()));
        Assert.Equal(1, await CountAuditEntriesAsync(opened.Factory, "projects.project.closed", opened.ProjectId.ToString()));
    }

    // Tarjeta 806: un plazo de siete días o menos lo avisa el propio cierre, y el barrido de después no lo repite. La fecha de cierre es la de
    // hoy en Bogotá (UTC−5, sin horario de verano): con una pasada el plazo ya habría vencido.
    [Fact]
    public async Task ClosingWithAShortTermNotifiesInTheSameRequest()
    {
        await using var opened = await OpenProjectAsync(supportDays: 7);
        await FinishStoriesAsync(opened);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-5));
        var endsOn = today.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var board = await OkAsync(CloseAsync(
            opened, 1, new { closedOn = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), note = (string?)null }));

        var support = board.GetProperty("support");
        Assert.Equal(7, support.GetProperty("days").GetInt32());
        Assert.Equal(endsOn, support.GetProperty("endsOn").GetString());
        Assert.Equal("Active", support.GetProperty("status").GetString());
        var notice = Assert.Single(await OutboxPayloadsAsync(opened.Factory, SupportEvent));
        Assert.Equal(opened.ProjectId, notice.GetProperty("projectId").GetGuid());
        Assert.Equal(opened.Setup.Members.Worker.MembershipId, notice.GetProperty("responsibleMemberId").GetGuid());
        Assert.Equal(endsOn, notice.GetProperty("endsOn").GetString());
        // El único cobro es el del hito de cierre: el soporte no se cobra solo.
        Assert.Single(await ChargesAsync(opened));

        var sweep = ActivatorUtilities.CreateInstance<ProjectsSupportEndingWorker>(opened.Factory.Services);
        Assert.Equal(0, await sweep.RunOnceAsync(DateTimeOffset.UtcNow, Ct));
        Assert.Single(await OutboxPayloadsAsync(opened.Factory, SupportEvent));
    }

    [Fact]
    public async Task ReopeningAndClosingAgainLeavesOneCharge()
    {
        await using var opened = await OpenProjectAsync();
        await FinishStoriesAsync(opened);
        await OkAsync(CloseAsync(opened, 1));

        var reopened = await OkAsync(ReopenAsync(opened, 2));
        var closed = await OkAsync(CloseAsync(opened, 3));

        Assert.Equal("Active", reopened.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, reopened.GetProperty("closedOn").ValueKind);
        Assert.Equal(JsonValueKind.Null, reopened.GetProperty("closingNote").ValueKind);
        // El cierre ya se cobró: no se ofrece como pendiente.
        Assert.Empty(StringsOf(reopened, "closingMilestones"));
        Assert.Equal("Closed", closed.GetProperty("status").GetString());
        Assert.Equal(4, closed.GetProperty("version").GetInt64());
        Assert.Single(await ChargesAsync(opened));
        Assert.Single(await OutboxPayloadsAsync(opened.Factory, DueEvent));
        Assert.Equal(1, await CountAuditEntriesAsync(opened.Factory, "projects.project.reopened", opened.ProjectId.ToString()));
    }

    [Fact]
    public async Task EveryWriteOnAFinishedProjectIs409Finished()
    {
        await using var opened = await OpenProjectAsync();
        var serviceTypeId = await SeedRoleAndServiceTypeAsync(opened.Factory);
        var before = await GetBoardAsync(opened);
        var storyId = StoryIdOf(before, "HU-1");
        var otherStoryId = StoryIdOf(before, "HU-2");
        var epicId = EpicIdOf(before, "Descubrimiento");
        var storyUrl = $"{opened.Board}/stories/{storyId}";
        var entriesUrl = $"{storyUrl}/time-entries";
        using var logged = await SendAsync(
            opened.Walter, HttpMethod.Post, entriesUrl, new { date = ClosedOn, minutes = 30, note = (string?)null });
        var entryId = (await OpenedBoard.JsonOfAsync(logged, HttpStatusCode.Created))
            .GetProperty("items")[0].GetProperty("id").GetGuid();
        await FinishStoriesAsync(opened);
        await OkAsync(CloseAsync(opened, 1));
        const string IfMatch = "\"2\"";
        var epicDelivery = $"{opened.Board}/epics/{epicId}/delivery";

        (HttpClient Client, HttpMethod Method, string Url, object? Body, string? IfMatch)[] writes =
        [
            (opened.Lina, HttpMethod.Post, $"{opened.Board}/stories", new { title = "Otra historia", serviceTypeId }, IfMatch),
            (opened.Walter, HttpMethod.Put, storyUrl,
                new { title = "Talleres", description = (string?)null, assigneeMemberId = (Guid?)null, epicId, dueDate = (string?)null, criteria = Array.Empty<object>() },
                IfMatch),
            (opened.Walter, HttpMethod.Post, $"{storyUrl}/move", new { column = "InProgress" }, IfMatch),
            (opened.Lina, HttpMethod.Delete, storyUrl, null, IfMatch),
            (opened.Lina, HttpMethod.Post, $"{opened.Board}/epics", new { name = "Soporte" }, IfMatch),
            (opened.Lina, HttpMethod.Put, $"{opened.Board}/epics/{epicId}", new { name = "Hallazgos" }, IfMatch),
            (opened.Lina, HttpMethod.Post, $"{opened.Board}/optional-phases/{IntegrationsPhase}", null, IfMatch),
            (opened.Lina, HttpMethod.Post, epicDelivery, new { acceptedOn = ClosedOn, acceptedByName = "Marta Ruiz" }, IfMatch),
            (opened.Lina, HttpMethod.Delete, epicDelivery, null, IfMatch),
            (opened.Lina, HttpMethod.Put, $"{opened.Board}/schedule",
                new { changes = new[] { new { storyId, startDate = "2027-03-01", dueDate = "2027-03-05" } } }, IfMatch),
            (opened.Lina, HttpMethod.Post, $"{opened.Board}/schedule/baseline", null, IfMatch),
            (opened.Lina, HttpMethod.Put, $"{storyUrl}/dependencies", new { dependsOnStoryIds = new[] { otherStoryId } }, IfMatch),
            (opened.Walter, HttpMethod.Post, $"{storyUrl}/timer/start", null, null),
            (opened.Walter, HttpMethod.Post, entriesUrl, new { date = ClosedOn, minutes = 15, note = (string?)null }, null),
            (opened.Walter, HttpMethod.Put, $"{entriesUrl}/{entryId}", new { date = ClosedOn, minutes = 45, note = (string?)null }, null),
            (opened.Walter, HttpMethod.Delete, $"{entriesUrl}/{entryId}", null, null),
            (opened.Lina, HttpMethod.Put, opened.Board,
                new { name = "Otro nombre", responsibleMemberId = opened.Setup.Members.Worker.MembershipId }, IfMatch),
        ];

        foreach (var write in writes)
        {
            using var response = await SendAsync(write.Client, write.Method, write.Url, write.Body, ifMatch: write.IfMatch);

            Assert.True(
                response.StatusCode == HttpStatusCode.Conflict,
                $"{write.Method} {write.Url}: {(int)response.StatusCode} {await BodyAsync(response)}");
            Assert.Equal("projects.project.finished", (await ProblemOfAsync(response)).Code);
        }

        // Los pasos de estado responden con su propio código.
        foreach (var step in new[] { "pause", "resume" })
        {
            using var response = await SendAsync(opened.Lina, HttpMethod.Post, $"{opened.Board}/{step}", ifMatch: IfMatch);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("projects.project.invalid_transition", (await ProblemOfAsync(response)).Code);
        }

        Assert.Equal(2, (await GetBoardAsync(opened)).GetProperty("version").GetInt64());
        // El dinero sigue: se lee el plan y la rentabilidad, y se marca un hito a mano.
        using var billing = await SendAsync(opened.Biller, HttpMethod.Get, $"{opened.Board}/billing");
        using var profitability = await SendAsync(opened.Biller, HttpMethod.Get, $"{opened.Board}/profitability");
        using var marked = await SendAsync(opened.Biller, HttpMethod.Post, MilestoneChargeUrl(opened.ProjectId, AdvanceMilestone));
        Assert.Equal(HttpStatusCode.OK, billing.StatusCode);
        Assert.Equal(HttpStatusCode.OK, profitability.StatusCode);
        Assert.Equal(HttpStatusCode.Created, marked.StatusCode);
    }

    [Fact]
    public async Task AStartInFlightHoldsTheClosing()
    {
        await using var opened = await OpenProjectAsync();
        var storyId = StoryIdOf(await GetBoardAsync(opened), "HU-1");
        await FinishStoriesAsync(opened);

        // Un arranque a medias: retiene la fila del proyecto para compartir y tiene su cronómetro sin confirmar.
        await using var scope = opened.Factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        await unitOfWork.HoldStatusAsync(Guid.Parse(TenantId), opened.ProjectId, Ct);
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Guid.Parse(TenantId), opened.ProjectId, Ct);
        scope.ServiceProvider.GetRequiredService<IStoryTimerRepository>()
            .Add(project!.StartTimer(storyId, opened.Setup.Members.Worker.MembershipId, DateTimeOffset.UtcNow));
        await unitOfWork.SaveChangesAsync(Ct);

        var closing = CloseAsync(opened, 1);
        await WaitUntilWaitingAsync(opened.Factory, closing, "FOR NO KEY UPDATE");
        await transaction.CommitAsync(Ct);
        using var closed = await closing;

        Assert.True(closed.StatusCode == HttpStatusCode.UnprocessableEntity, await DescribeRaceAsync(opened.Factory, closed));
        Assert.Equal("projects.project.timer_running", (await ProblemOfAsync(closed)).Code);
        Assert.Equal("Active", (await GetBoardAsync(opened)).GetProperty("status").GetString());
        Assert.Empty(await ChargesAsync(opened));
    }

    [Fact]
    public async Task AStartThatWaitsForTheClosingIs409()
    {
        await using var opened = await OpenProjectAsync();
        var storyId = StoryIdOf(await GetBoardAsync(opened), "HU-1");
        await FinishStoriesAsync(opened);

        // Un cierre a medias: retiene la fila del proyecto para cambiar su estado y no ha confirmado.
        await using var scope = opened.Factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        await unitOfWork.LockStatusAsync(Guid.Parse(TenantId), opened.ProjectId, Ct);
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Guid.Parse(TenantId), opened.ProjectId, Ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        project!.Close(today, null, null, hasRunningTimer: false, today, DateTimeOffset.UtcNow);
        await unitOfWork.SaveChangesAsync(Ct);

        var starting = SendAsync(opened.Walter, HttpMethod.Post, $"{opened.Board}/stories/{storyId}/timer/start");
        await WaitUntilWaitingAsync(opened.Factory, starting, "FOR SHARE");
        await transaction.CommitAsync(Ct);
        using var started = await starting;

        Assert.True(started.StatusCode == HttpStatusCode.Conflict, await DescribeRaceAsync(opened.Factory, started));
        Assert.Equal("projects.project.finished", (await ProblemOfAsync(started)).Code);
        using var current = await SendAsync(opened.Walter, HttpMethod.Get, $"{ProjectsUrl()}/timer");
        Assert.Equal(HttpStatusCode.NoContent, current.StatusCode);
    }

    // Sin esta espera la petición podría terminar antes de chocar con la fila retenida, y la prueba pasaría sin candado.
    private static async Task WaitUntilWaitingAsync(QepApiFactory factory, Task<HttpResponseMessage> request, string lockClause)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            if (request.IsCompleted)
            {
                var response = await request;
                Assert.Fail($"The request answered without waiting for the project row: {(int)response.StatusCode} {await BodyAsync(response)}");
            }

            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(Ct);
            await using var count = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' " +
                "AND query LIKE '%FROM projects.projects%' AND query LIKE @clause",
                connection);
            count.Parameters.AddWithValue("clause", $"%{lockClause}%");
            if ((long)(await count.ExecuteScalarAsync(Ct))! > 0)
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, "The request never waited for the project row.");
            await Task.Delay(100, Ct);
        }
    }

    [Fact]
    public async Task TwoClosingsAtOnceLeaveOneCharge()
    {
        await using var opened = await OpenProjectAsync();
        await FinishStoriesAsync(opened);

        var responses = await Task.WhenAll(CloseAsync(opened, 1), CloseAsync(opened, 1));
        using var one = responses[0];
        using var two = responses[1];

        // La que pierde es 412 (la versión), o 409 si alcanzó a leer el proyecto ya cerrado con esa versión.
        var loser = responses.SingleOrDefault(response => response.StatusCode != HttpStatusCode.OK);
        Assert.True(
            loser is { StatusCode: HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict },
            await DescribeRaceAsync(opened.Factory, responses));
        Assert.Single(await ChargesAsync(opened));
        Assert.Single(await OutboxPayloadsAsync(opened.Factory, DueEvent));
        Assert.Equal(1, await CountAuditEntriesByActionAsync(opened.Factory, "projects.charge.created"));
        Assert.Equal(1, await CountAuditEntriesByActionAsync(opened.Factory, "projects.project.closed"));
    }

    [Fact]
    public async Task CancellingStopsTheTimersOfEveryone()
    {
        await using var opened = await OpenProjectAsync();
        var board = await GetBoardAsync(opened);
        var lead = opened.Setup.Members.Lead;
        using var linaWorking = CreateClient(
            opened.Factory, lead.UserId.ToString(), TenantId, ProjectsPermissions.Read, ProjectsPermissions.Work);
        using var walterStarted = await SendAsync(
            opened.Walter, HttpMethod.Post, $"{opened.Board}/stories/{StoryIdOf(board, "HU-1")}/timer/start");
        using var linaStarted = await SendAsync(
            linaWorking, HttpMethod.Post, $"{opened.Board}/stories/{StoryIdOf(board, "HU-2")}/timer/start");
        Assert.Equal(HttpStatusCode.OK, walterStarted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, linaStarted.StatusCode);

        var cancelled = await OkAsync(CancelAsync(opened, 1));

        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.Equal("El cliente no sigue", cancelled.GetProperty("cancelReason").GetString());
        Assert.Equal(JsonValueKind.String, cancelled.GetProperty("cancelledAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("closedOn").ValueKind);
        Assert.Equal(["Reopen"], StringsOf(cancelled, "allowedActions"));
        foreach (var client in new[] { opened.Walter, linaWorking })
        {
            using var current = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/timer");
            Assert.Equal(HttpStatusCode.NoContent, current.StatusCode);
        }

        Assert.Equal(2, await CountAuditEntriesByActionAsync(opened.Factory, "projects.timer.stopped"));
        Assert.Equal(2, await CountAuditEntriesByActionAsync(opened.Factory, "projects.time_entry.created"));
        Assert.Equal(1, await CountAuditEntriesAsync(opened.Factory, "projects.project.cancelled", opened.ProjectId.ToString()));
        Assert.Empty(await ChargesAsync(opened));
    }

    [Fact]
    public async Task TheHeadersAndTheBodyAreChecked()
    {
        await using var opened = await OpenProjectAsync();

        using var open = await CloseAsync(opened, 1);
        await FinishStoriesAsync(opened);
        using var closeWithoutHeader = await SendAsync(opened.Lina, HttpMethod.Post, $"{opened.Board}/close", Closing);
        using var cancelWithoutHeader = await SendAsync(opened.Lina, HttpMethod.Post, $"{opened.Board}/cancel", Cancelling);
        using var reopenWithoutHeader = await SendAsync(opened.Lina, HttpMethod.Post, $"{opened.Board}/reopen");
        using var stale = await CloseAsync(opened, 9);
        using var reopenActive = await ReopenAsync(opened, 1);
        using var empty = await CloseAsync(opened, 1, new { });
        using var tooLong = await CloseAsync(opened, 1, new { closedOn = ClosedOn, note = new string('a', 2001) });
        using var future = await CloseAsync(opened, 1, new { closedOn = "2099-01-01" });
        using var noReason = await SendAsync(
            opened.Lina, HttpMethod.Post, $"{opened.Board}/cancel", new { reason = "   " }, ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, open.StatusCode);
        Assert.Equal("projects.project.stories_open", (await ProblemOfAsync(open)).Code);
        foreach (var response in new[] { closeWithoutHeader, cancelWithoutHeader, reopenWithoutHeader })
        {
            Assert.Equal((HttpStatusCode)428, response.StatusCode);
            Assert.Equal("precondition.if_match_required", (await ProblemOfAsync(response)).Code);
        }

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal(HttpStatusCode.Conflict, reopenActive.StatusCode);
        Assert.Equal("projects.project.invalid_transition", (await ProblemOfAsync(reopenActive)).Code);
        foreach (var (response, fields) in new[]
                 {
                     (empty, new[] { "closedOn" }),
                     (tooLong, ["note"]),
                     (future, ["closedOn"]),
                     (noReason, ["reason"]),
                 })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("validation.failed", code);
            Assert.Equal(fields, errors.Keys);
        }

        Assert.Equal(1, (await GetBoardAsync(opened)).GetProperty("version").GetInt64());
        Assert.Empty(await ChargesAsync(opened));
    }
}
