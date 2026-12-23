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

    private static readonly DateTimeOffset Today = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static string InvoiceUrl(Guid projectId, Guid chargeId) => $"{ProjectsUrl()}/{projectId}/charges/{chargeId}/invoice";

    private static string PaymentUrl(Guid projectId, Guid chargeId) => $"{ProjectsUrl()}/{projectId}/charges/{chargeId}/payment";

    private static Task<HttpResponseMessage> PayAdvanceAsync(HttpClient biller, Guid projectId, Guid chargeId) =>
        SendAsync(
            biller, HttpMethod.Put, PaymentUrl(projectId, chargeId), new { paidOn = "2026-12-21", note = "Transferencia" }, ifMatch: "\"2\"");

    private static Task<HttpResponseMessage> UnpayAdvanceAsync(HttpClient biller, Guid projectId, Guid chargeId) =>
        SendAsync(biller, HttpMethod.Delete, PaymentUrl(projectId, chargeId), ifMatch: "\"3\"");

    private static string WaiveUrl(Guid projectId, string tenantId = TenantId) =>
        $"{ProjectsUrl(tenantId)}/{projectId}/advance-requirement/waive";

    private static readonly object WaiveBody = new { reason = "El cliente paga contra la primera entrega" };

    [Fact]
    public async Task WaivingTheRequirementUnblocksTheBoard()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenAdvanceAsync(factory);
        // Quien quita la exigencia tiene sólo projects.billing.manage: no necesita leer ni gestionar proyectos.
        using var biller = CreateBiller(factory, opened.Setup);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var reader = CreateReader(factory);
        var version = await BoardVersionAsync(factory, opened.ProjectId);

        using var waived = await SendAsync(
            biller, HttpMethod.Post, WaiveUrl(opened.ProjectId), WaiveBody, "project_advance_waived.json");
        var board = await GetBoardAsync(reader, opened.ProjectId);
        using var moved = await MoveAsync(factory, walter, opened, "HU-1", "InProgress");
        using var again = await SendAsync(
            biller, HttpMethod.Post, WaiveUrl(opened.ProjectId), WaiveBody, "project_advance_waive_not_pending.json");

        Assert.Equal(HttpStatusCode.NoContent, waived.StatusCode);
        Assert.Equal(string.Empty, await BodyAsync(waived));
        Assert.Equal(JsonValueKind.Null, board.GetProperty("advanceHold").ValueKind);
        // Quitar la exigencia no sube la versión del tablero: cobrar no choca con quien mueve historias.
        Assert.Equal(version, board.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.project.advance_waived", opened.ProjectId.ToString()));
        // Un segundo intento ya no encuentra nada pendiente, ni deja otra fila.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
        var (code, errors) = await ProblemOfAsync(again);
        Assert.Equal("projects.project.advance_not_pending", code);
        Assert.Empty(errors);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.project.advance_waived", opened.ProjectId.ToString()));
    }

    [Fact]
    public async Task WaivingWithoutAReasonIs422InReason()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenAdvanceAsync(factory);
        using var biller = CreateBiller(factory, opened.Setup);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);

        using var blank = await SendAsync(
            biller, HttpMethod.Post, WaiveUrl(opened.ProjectId), new { reason = "  " }, "project_advance_waive_reason_required.json");
        using var missing = await SendAsync(biller, HttpMethod.Post, WaiveUrl(opened.ProjectId), new { });

        foreach (var response in new[] { blank, missing })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("validation.failed", code);
            Assert.True(errors.ContainsKey("reason"), "errors.reason is missing");
        }

        // Sigue bloqueado y sin auditoría.
        using var stillBlocked = await MoveAsync(factory, walter, opened, "HU-1", "InProgress");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stillBlocked.StatusCode);
        Assert.Equal("projects.project.advance_unpaid", (await ProblemOfAsync(stillBlocked)).Code);
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "projects.project.advance_waived", opened.ProjectId.ToString()));
    }

    [Fact]
    public async Task TwoWaivesAtOnceLeaveOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenAdvanceAsync(factory);
        using var biller = CreateBiller(factory, opened.Setup);

        var responses = await Task.WhenAll(
            SendAsync(biller, HttpMethod.Post, WaiveUrl(opened.ProjectId), WaiveBody),
            SendAsync(biller, HttpMethod.Post, WaiveUrl(opened.ProjectId), WaiveBody));
        try
        {
            Assert.Equal(
                [HttpStatusCode.NoContent, HttpStatusCode.UnprocessableEntity],
                responses.Select(response => response.StatusCode).Order());
            var loser = responses.Single(response => response.StatusCode == HttpStatusCode.UnprocessableEntity);
            Assert.Equal("projects.project.advance_not_pending", (await ProblemOfAsync(loser)).Code);
            Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.project.advance_waived", opened.ProjectId.ToString()));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task WithoutBillingManageWaivingIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenAdvanceAsync(factory);
        // Con todo lo demás de Proyectos, pero sin el permiso del dinero.
        using var client = CreateClient(
            factory, SubjectId, TenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage, ProjectsPermissions.Work);

        using var response = await SendAsync(
            client, HttpMethod.Post, WaiveUrl(opened.ProjectId), WaiveBody, "project_advance_waive_forbidden.json");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "projects.project.advance_waived", opened.ProjectId.ToString()));
    }

    [Fact]
    public async Task AnotherTenantInTheRouteIs403Never404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        // Quien opera en el otro tenant, con el permiso, y apunta a la ruta de éste: 403, nunca 404.
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        using var response = await SendAsync(
            outsider, HttpMethod.Post, WaiveUrl(Guid.CreateVersion7()), WaiveBody, "project_advance_waive_other_tenant_forbidden.json");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemOfAsync(response)).Code);
    }

    [Fact]
    public async Task AnUnknownProjectIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var biller = CreateBillingClient(factory);

        using var response = await SendAsync(
            biller, HttpMethod.Post, WaiveUrl(Guid.CreateVersion7()), WaiveBody, "project_advance_waive_project_not_found.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(response)).Code);
    }

    [Fact]
    public async Task TimeIsLoggedWhileTheProjectWaits()
    {
        var clock = new MutableTenantClock(Today);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenAdvanceAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var reader = CreateReader(factory);

        using var started = await SendAsync(
            walter, HttpMethod.Post, StartTimerUrl(opened, "HU-1"), evidenceFile: "project_timer_start_while_waiting_advance.json");
        clock.UtcNow = Today.AddMinutes(10);
        using var stopped = await SendAsync(walter, HttpMethod.Post, StopTimerUrl);
        using var logged = await LogTimeAsync(
            walter, opened, "HU-2", new { date = "2026-12-21", minutes = 30, note = "Taller con el cliente" },
            "project_time_entry_while_waiting_advance.json");

        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Equal(10, (await OpenedBoard.JsonOfAsync(stopped)).GetProperty("minutes").GetInt32());
        var list = await OpenedBoard.JsonOfAsync(logged, HttpStatusCode.Created);
        Assert.Equal(30, Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("minutes").GetInt32());
        // Mientras tanto el proyecto sigue esperando el anticipo y no se pausó.
        var board = await GetBoardAsync(reader, opened.ProjectId);
        Assert.Equal("Active", board.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Object, board.GetProperty("advanceHold").ValueKind);
    }

    [Fact]
    public async Task PayingTheAdvanceUnblocksAndRemovingThePaymentBlocksAgain()
    {
        var clock = new MutableTenantClock(Today);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenAdvanceAsync(factory);
        using var walter = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        using var biller = CreateBiller(factory, opened.Setup);
        using var billReader = CreateBillingReader(factory, opened.Setup);

        // Marcar el hito y facturarlo no desbloquea: sólo el pago.
        var chargeId = (await ChargeAsync(biller, opened.ProjectId, AdvanceMilestone)).GetProperty("id").GetGuid();
        using var whenMarked = await MoveAsync(factory, walter, opened, "HU-1", "InProgress");
        using var invoiced = await SendAsync(
            biller, HttpMethod.Put, InvoiceUrl(opened.ProjectId, chargeId), new { number = "FV-1024", issuedOn = "2026-12-20" }, ifMatch: "\"1\"");
        using var whenInvoiced = await MoveAsync(factory, walter, opened, "HU-1", "InProgress");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, whenMarked.StatusCode);
        Assert.Equal(HttpStatusCode.OK, invoiced.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, whenInvoiced.StatusCode);

        // Pagar quita el bloqueo sin otro paso.
        using var paid = await PayAdvanceAsync(biller, opened.ProjectId, chargeId);
        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        var unblocked = await GetBoardAsync(billReader, opened.ProjectId, "project_board_advance_paid.json");
        using var moved = await MoveAsync(factory, walter, opened, "HU-1", "InProgress", "project_story_move_after_advance_paid.json");
        Assert.Equal(JsonValueKind.Null, unblocked.GetProperty("advanceHold").ValueKind);
        Assert.Equal("InProgress", (await OpenedBoard.JsonOfAsync(moved)).GetProperty("column").GetString());

        // Quitar el pago lo vuelve a bloquear; la historia que ya estaba en «En progreso» se queda ahí y el proyecto sigue activo.
        using var unpaid = await UnpayAdvanceAsync(biller, opened.ProjectId, chargeId);
        Assert.Equal(HttpStatusCode.OK, unpaid.StatusCode);
        var blockedAgain = await GetBoardAsync(billReader, opened.ProjectId, "project_board_advance_payment_removed.json");
        using var second = await MoveAsync(factory, walter, opened, "HU-2", "InProgress");
        Assert.Equal(4000000m, blockedAgain.GetProperty("advanceHold").GetProperty("amount").GetDecimal());
        Assert.Equal("InProgress", ColumnOf(blockedAgain, "HU-1"));
        Assert.Equal("Active", blockedAgain.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.StatusCode);
        Assert.Equal("projects.project.advance_unpaid", (await ProblemOfAsync(second)).Code);
    }

    /// <summary>Dos proyectos de dos cotizaciones aprobadas con los mismos ids de hito (la siembra los repite); al primero se le paga el anticipo por
    /// las rutas reales. Devuelve el pagado y el que sigue esperando.</summary>
    private static async Task<(OpenedBoard Paid, OpenedBoard Waiting)> OpenOnePaidAndOneWaitingAsync(QepApiFactory factory)
    {
        var paid = await OpenAdvanceAsync(factory);
        var secondQuotation = await CreateQuotationWithPlanAsync(factory, paid.Setup.Lead, paid.Setup.Members, paid.Setup.CustomerId);
        await ApproveWithBillingAsync(factory, secondQuotation.Id, ProjectBillingMode.Fixed, advanceRequired: true);
        var waiting = await OpenProjectOfAsync(factory, paid.Setup, secondQuotation.Id);
        using var biller = CreateBiller(factory, paid.Setup);
        var chargeId = (await ChargeAsync(biller, paid.ProjectId, AdvanceMilestone)).GetProperty("id").GetGuid();
        using var invoiced = await SendAsync(
            biller, HttpMethod.Put, InvoiceUrl(paid.ProjectId, chargeId), new { number = "FV-1024", issuedOn = "2026-12-20" }, ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.OK, invoiced.StatusCode);
        using var payment = await PayAdvanceAsync(biller, paid.ProjectId, chargeId);
        Assert.Equal(HttpStatusCode.OK, payment.StatusCode);
        return (paid, waiting);
    }

    private static async Task<Dictionary<Guid, bool>> WaitingOfAsync(
        HttpClient client, string query = "", string? evidenceFile = null)
    {
        using var response = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}{query}", evidenceFile: evidenceFile);
        var list = await OpenedBoard.JsonOfAsync(response);
        return list.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetGuid(), item => item.GetProperty("waitingAdvance").GetBoolean());
    }

    [Fact]
    public async Task TheListShowsAndFiltersTheWaitingProjects()
    {
        var clock = new MutableTenantClock(Today);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        var (paid, waiting) = await OpenOnePaidAndOneWaitingAsync(factory);
        using var reader = CreateReader(factory);

        var all = await WaitingOfAsync(reader, evidenceFile: "projects_list_waiting_advance.json");
        var onlyWaiting = await WaitingOfAsync(reader, "?waitingAdvance=true", "projects_list_waiting_advance_filtered.json");
        var onlyNotWaiting = await WaitingOfAsync(reader, "?waitingAdvance=false");
        var upperCase = await WaitingOfAsync(reader, "?waitingAdvance=TRUE");
        var emptyFilter = await WaitingOfAsync(reader, "?waitingAdvance=");

        // Pagar el anticipo de uno no desmarca al otro, aunque compartan el id del hito.
        Assert.Equal(2, all.Count);
        Assert.False(all[paid.ProjectId]);
        Assert.True(all[waiting.ProjectId]);
        Assert.Equal([waiting.ProjectId], onlyWaiting.Keys);
        Assert.True(onlyWaiting[waiting.ProjectId]);
        Assert.Equal([paid.ProjectId], onlyNotWaiting.Keys);
        Assert.False(onlyNotWaiting[paid.ProjectId]);
        Assert.Equal([waiting.ProjectId], upperCase.Keys);
        Assert.Equal(all, emptyFilter);
        paid.Dispose();
    }

    [Fact]
    public async Task AnUnreadablePlanDoesNotBreakTheListButItsOwnBillingFails()
    {
        var clock = new MutableTenantClock(Today);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var broken = await OpenAdvanceAsync(factory);
        var secondQuotation = await CreateQuotationWithPlanAsync(factory, broken.Setup.Lead, broken.Setup.Members, broken.Setup.CustomerId);
        await ApproveWithBillingAsync(factory, secondQuotation.Id, ProjectBillingMode.Fixed, advanceRequired: true);
        var healthy = await OpenProjectOfAsync(factory, broken.Setup, secondQuotation.Id);
        using var reader = CreateReader(factory);
        using var biller = CreateBillingClient(factory);
        await ExecuteSqlAsync(
            factory,
            $$$"""
            UPDATE quotations.quotations SET project_plan_pricing = jsonb_set(project_plan_pricing, '{{billingMode}}', '"Weekly"')
            WHERE id = '{{{broken.Setup.Quotation.Id}}}'
            """);

        var all = await WaitingOfAsync(reader);
        using var billing = await SendAsync(biller, HttpMethod.Get, $"{ProjectsUrl()}/{broken.ProjectId}/billing");

        // La fila del proyecto roto sale sin anticipo pendiente; su propio plan de cobro no se disfraza.
        Assert.Equal(2, all.Count);
        Assert.False(all[broken.ProjectId]);
        Assert.True(all[healthy.ProjectId]);
        Assert.Equal(HttpStatusCode.InternalServerError, billing.StatusCode);
    }

    [Fact]
    public async Task AnInvalidWaitingAdvanceIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateReader(factory);

        using var response = await SendAsync(
            reader, HttpMethod.Get, $"{ProjectsUrl()}?waitingAdvance=quizas", evidenceFile: "projects_list_waiting_advance_invalid.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("validation.failed", code);
        Assert.True(errors.ContainsKey("waitingAdvance"), "errors.waitingAdvance is missing");
    }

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
        Assert.Equal("USD", hold.GetProperty("currency").GetString());
        Assert.True(hold.GetProperty("waivable").GetBoolean());
        // Esperar el anticipo no pausa el proyecto.
        Assert.Equal("Active", withMoney.GetProperty("status").GetString());
        Assert.Equal("Fixed", withoutMoney.GetProperty("billingMode").GetString());
        var holdWithoutMoney = withoutMoney.GetProperty("advanceHold");
        Assert.Equal(JsonValueKind.Null, holdWithoutMoney.GetProperty("percent").ValueKind);
        Assert.Equal(JsonValueKind.Null, holdWithoutMoney.GetProperty("amount").ValueKind);
        Assert.Equal(JsonValueKind.Null, holdWithoutMoney.GetProperty("currency").ValueKind);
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
        var serviceType = await SeedServiceTypeAsync(factory, "Desarrollo", "Desarrollo a la medida", "SRV-DEV");
        using var lina = CreateManagerMemberClient(factory, withoutRequirement.Setup.Members.Lead);
        using var story = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{blankId}/stories", new { title = "Primera historia", serviceTypeId = serviceType }, ifMatch: "\"1\"");
        var storyId = (await OpenedBoard.JsonOfAsync(story, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var blankBoard = await GetBoardAsync(reader, blankId, "project_board_blank_without_hold.json");
        using var blankMove = await SendAsync(
            walter, HttpMethod.Post, $"{ProjectsUrl()}/{blankId}/stories/{storyId}/move", new { column = "InProgress" }, ifMatch: "\"2\"");

        Assert.Equal(JsonValueKind.Null, blankBoard.GetProperty("advanceHold").ValueKind);
        Assert.Equal("Executed", blankBoard.GetProperty("billingMode").GetString());
        Assert.Equal(HttpStatusCode.OK, blankMove.StatusCode);
    }
}
