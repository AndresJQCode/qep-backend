using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Qep.Testing;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// La revisión de solicitudes por HTTP (spec 2026-12-14). El reloj queda el 2026-12-13 (domingo, 10:00 en Bogotá), la empleada
/// descansa sábado y domingo y los festivos son los de Colombia 2026: del 14 al 18 son 5 días hábiles y regresa el 21; del 14 al
/// 24 son 9 y regresa el 28; del 16 al 24 son 7. Alta 2025-06-13 deja 22,5 disponibles; alta 2026-06-13, 7,5.
/// </summary>
public sealed class PayrollLeaveReviewApiTests : IClassFixture<PayrollApiFixture>
{
    private const string Manage = "payroll.request.manage";

    private const string Own = "payroll.request.own";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollLeaveReviewApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private Task<LeaveScene> NewSceneAsync(string startDate = "2025-06-13") => NewLeaveSceneAsync(_fixture, startDate);

    private static HttpClient Reviewer(LeaveScene scene) => scene.Tenant.Client(Manage);

    private static string RequestsUrl(LeaveScene scene) => $"{scene.Tenant.Url}/requests";

    // Pide la empleada por su ruta y devuelve el id de la solicitud nueva.
    private static async Task<Guid> RequestAsync(LeaveScene scene, string startDate, string endDate, string? notes = null)
    {
        var response = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "Vacation", startDate, endDate, notes }, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var mine = await JsonOfAsync(response);
        return mine.GetProperty("requests").EnumerateArray()
            .Single(item => item.GetProperty("startDate").GetString() == startDate
                && item.GetProperty("status").GetString() == "Pending")
            .GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> InboxAsync(HttpClient reviewer, LeaveScene scene, string query = "") =>
        await OkAsync(await reviewer.GetAsync($"{RequestsUrl(scene)}{query}", Ct));

    private static void AssertCounts(JsonElement inbox, int pending, int approved, int rejected, int cancelled)
    {
        var counts = inbox.GetProperty("counts");
        Assert.Equal(pending, counts.GetProperty("pending").GetInt32());
        Assert.Equal(approved, counts.GetProperty("approved").GetInt32());
        Assert.Equal(rejected, counts.GetProperty("rejected").GetInt32());
        Assert.Equal(cancelled, counts.GetProperty("cancelled").GetInt32());
    }

    private static void AssertCan(JsonElement request, bool approve, bool reject, bool annul)
    {
        var can = request.GetProperty("can");
        Assert.Equal(approve, can.GetProperty("approve").GetBoolean());
        Assert.Equal(reject, can.GetProperty("reject").GetBoolean());
        Assert.Equal(annul, can.GetProperty("annul").GetBoolean());
    }

    // Cada solicitud nueva un minuto después: la bandeja ordena por la fecha en que se pidió.
    private void AdvanceOneMinute() => _fixture.Clock.UtcNow = _fixture.Clock.UtcNow.AddMinutes(1);

    [Fact]
    public async Task TheInboxListsPendingRequestsWithTheirMarks()
    {
        using var scene = await NewSceneAsync(startDate: "2026-06-13");
        using var reviewer = Reviewer(scene);
        var first = await RequestAsync(scene, "2026-12-14", "2026-12-15");
        AdvanceOneMinute();
        var second = await RequestAsync(scene, "2026-12-16", "2026-12-24");

        var response = await reviewer.GetAsync(RequestsUrl(scene), Ct);

        var inbox = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveReview_bandeja_pendientes.json", response.RequestMessage!, null, response);
        var items = inbox.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([first, second], items.Select(item => item.GetProperty("id").GetGuid()));
        Assert.Equal([2, 7], items.Select(item => item.GetProperty("days").GetInt32()));
        Assert.Equal([false, true], items.Select(item => item.GetProperty("exceedsBalance").GetBoolean()));
        var item = items[0];
        Assert.Equal("Vacation", item.GetProperty("type").GetString());
        Assert.Equal("Pending", item.GetProperty("status").GetString());
        Assert.Equal(scene.EmployeeId, item.GetProperty("employeeId").GetGuid());
        Assert.Equal("Ana Pérez", item.GetProperty("employeeName").GetString());
        Assert.Equal(scene.Setup.Company.Id, item.GetProperty("companyId").GetGuid());
        Assert.Equal("Comercializadora QEP S.A.S.", item.GetProperty("companyName").GetString());
        Assert.Equal("2026-12-14", item.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-15", item.GetProperty("endDate").GetString());
        Assert.Equal(ThirteenthOfDecember, item.GetProperty("createdAt").GetDateTimeOffset());
        Assert.False(item.GetProperty("hasAttachment").GetBoolean());
        Assert.Equal(1, item.GetProperty("version").GetInt64());
        AssertCan(item, approve: true, reject: true, annul: false);
        Assert.Equal(2, inbox.GetProperty("total").GetInt32());
        Assert.Equal(1, inbox.GetProperty("page").GetInt32());
        Assert.Equal(25, inbox.GetProperty("pageSize").GetInt32());
        AssertCounts(inbox, pending: 2, approved: 0, rejected: 0, cancelled: 0);
    }

    [Fact]
    public async Task TheInboxPagesAndCountsEveryView()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        await RequestAsync(scene, "2026-12-14", "2026-12-15");
        AdvanceOneMinute();
        await RequestAsync(scene, "2026-12-16", "2026-12-17");
        AdvanceOneMinute();
        var third = await RequestAsync(scene, "2026-12-21", "2026-12-22");

        var inbox = await InboxAsync(reviewer, scene, "?page=2&pageSize=2");

        Assert.Equal(third, Assert.Single(inbox.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(3, inbox.GetProperty("total").GetInt32());
        Assert.Equal(2, inbox.GetProperty("page").GetInt32());
        Assert.Equal(2, inbox.GetProperty("pageSize").GetInt32());
        AssertCounts(inbox, pending: 3, approved: 0, rejected: 0, cancelled: 0);
    }

    [Fact]
    public async Task APageBeyondTheLastIsEmptyEvenWhenHuge()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        await RequestAsync(scene, "2026-12-14", "2026-12-15");

        // Con pageSize par el salto en int da negativo; con el 25 por defecto da la vuelta a un positivo y no falla.
        var inbox = await InboxAsync(reviewer, scene, $"?page={int.MaxValue}&pageSize=2");

        Assert.Empty(inbox.GetProperty("items").EnumerateArray());
        Assert.Equal(1, inbox.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task AnUnknownViewIs422OnView()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);

        var problem = await ProblemAsync(
            await reviewer.GetAsync($"{RequestsUrl(scene)}?view=Todas", Ct), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "view"), problem.GetRawText());
    }

    [Fact]
    public async Task TheInboxOfAnotherTenantIs403()
    {
        using var scene = await NewSceneAsync();
        using var other = await NewSceneAsync();
        using var reviewer = Reviewer(scene);

        var response = await reviewer.GetAsync(RequestsUrl(other), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static Task<HttpResponseMessage> DetailAsync(HttpClient reviewer, LeaveScene scene, Guid requestId) =>
        reviewer.GetAsync($"{RequestsUrl(scene)}/{requestId}", Ct);

    [Fact]
    public async Task TheDetailGivesWhatTheReviewNeeds()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18", "Viaje familiar");

        var response = await DetailAsync(reviewer, scene, requestId);

        var detail = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveReview_detalle_solicitud.json", response.RequestMessage!, null, response);
        Assert.Equal(requestId, detail.GetProperty("id").GetGuid());
        Assert.Equal("Vacation", detail.GetProperty("type").GetString());
        Assert.Equal("Pending", detail.GetProperty("status").GetString());
        Assert.Equal(scene.EmployeeId, detail.GetProperty("employeeId").GetGuid());
        Assert.Equal("Ana Pérez", detail.GetProperty("employeeName").GetString());
        Assert.Equal("Comercializadora QEP S.A.S.", detail.GetProperty("companyName").GetString());
        Assert.Equal("2026-12-14", detail.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-18", detail.GetProperty("endDate").GetString());
        Assert.Equal(5, detail.GetProperty("days").GetInt32());
        Assert.Equal(1, detail.GetProperty("version").GetInt64());
        AssertCan(detail, approve: true, reject: true, annul: false);
        Assert.Equal("Viaje familiar", detail.GetProperty("notes").GetString());
        Assert.Equal("2026-12-21", detail.GetProperty("returnDate").GetString());
        Assert.Equal(22.5m, detail.GetProperty("availableDays").GetDecimal());
        Assert.Equal(17.5m, detail.GetProperty("availableAfterDays").GetDecimal());
        foreach (var empty in (string[])["rejectionReason", "reviewedBy", "reviewedAt", "annulledBy", "annulledAt"])
        {
            Assert.Equal(JsonValueKind.Null, detail.GetProperty(empty).ValueKind);
        }
    }

    [Fact]
    public async Task TheDetailOfAnExceedingRequestGoesNegative()
    {
        using var scene = await NewSceneAsync(startDate: "2026-06-13");
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-24");

        var detail = await OkAsync(await DetailAsync(reviewer, scene, requestId));

        Assert.Equal(7.5m, detail.GetProperty("availableDays").GetDecimal());
        Assert.Equal(-1.5m, detail.GetProperty("availableAfterDays").GetDecimal());
        Assert.Equal("2026-12-28", detail.GetProperty("returnDate").GetString());
        Assert.True(detail.GetProperty("exceedsBalance").GetBoolean());
    }

    [Fact]
    public async Task TheDetailHasNoReturnDateOnceHrNoLongerHasTheEmployeeForThoseDays()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        await TerminateContractAsync(scene, "2026-12-13");

        var detail = await OkAsync(await DetailAsync(reviewer, scene, requestId));

        Assert.Equal(JsonValueKind.Null, detail.GetProperty("returnDate").ValueKind);
    }

    private static Task<HttpResponseMessage> ApproveAsync(HttpClient reviewer, LeaveScene scene, Guid requestId, string? ifMatch) =>
        PostAsync(reviewer, $"{RequestsUrl(scene)}/{requestId}/approve", ifMatch);

    // Un revisor con membresía propia: su nombre es el que queda en «quién aprobó».
    private async Task<(HttpClient Client, string SubjectId)> NamedReviewerAsync(LeaveScene scene)
    {
        var (_, subjectId) = await SeedEmployeeMemberAsync(_fixture, scene.Tenant, "revisora", "Rosa Gómez");
        return (CreateClient(_fixture.Factory, subjectId, scene.Tenant.IdText, Manage), subjectId);
    }

    private static string CompanyUrl(LeaveScene scene) => $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}";

    private static string VacationsUrl(LeaveScene scene) => $"{CompanyUrl(scene)}/employees/{scene.EmployeeId}/vacations";

    private static async Task<List<JsonElement>> VacationsOfAsync(LeaveScene scene) =>
        (await OkAsync(await scene.Tenant.Payroll.GetAsync(VacationsUrl(scene), Ct))).EnumerateArray().ToList();

    private static async Task<JsonElement> MineAsync(LeaveScene scene) =>
        await OkAsync(await scene.Employee.GetAsync(scene.Url, Ct));

    private static JsonElement BalanceOf(JsonElement mine, Guid companyId) =>
        Assert.Single(
            mine.GetProperty("balances").EnumerateArray(), item => item.GetProperty("companyId").GetGuid() == companyId);

    // La quincena del 1 al 15 de diciembre, la que paga lo de estas fechas.
    private static async Task<string> OpenQuincenaAsync(LeaveScene scene)
    {
        var ensured = await OkAsync(
            await scene.Tenant.Payroll.PostAsync($"{CompanyUrl(scene)}/periods/ensure-current", null, Ct));
        return $"{scene.Tenant.Url}/periods/{ensured.GetProperty("items")[0].GetProperty("id").GetGuid()}";
    }

    private static async Task<JsonElement> PeriodOfAsync(LeaveScene scene, string periodUrl) =>
        (await OkAsync(await scene.Tenant.Payroll.GetAsync(periodUrl, Ct))).GetProperty("period");

    private static async Task TransitionAsync(LeaveScene scene, string periodUrl, string action, object? body = null)
    {
        var version = (await PeriodOfAsync(scene, periodUrl)).GetProperty("version").GetInt64();
        await OkAsync(await PostAsync(scene.Tenant.Payroll, $"{periodUrl}/{action}", $"\"{version}\"", body));
    }

    private static async Task<string> LiquidateTheQuincenaAsync(LeaveScene scene)
    {
        var periodUrl = await OpenQuincenaAsync(scene);
        await TransitionAsync(scene, periodUrl, "liquidate", new { confirmNoAbsences = true });
        return periodUrl;
    }

    private static async Task LiquidateAndApproveTheQuincenaAsync(LeaveScene scene) =>
        await TransitionAsync(scene, await LiquidateTheQuincenaAsync(scene), "approve");

    private static async Task AssertStillPendingAsync(HttpClient reviewer, LeaveScene scene, Guid requestId)
    {
        var detail = await OkAsync(await DetailAsync(reviewer, scene, requestId));
        Assert.Equal("Pending", detail.GetProperty("status").GetString());
        Assert.Equal(1, detail.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task ApprovingRegistersTheVacationAndLowersTheBalance()
    {
        using var scene = await NewSceneAsync();
        var (reviewer, reviewerId) = await NamedReviewerAsync(scene);
        using var client = reviewer;
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");

        var response = await ApproveAsync(reviewer, scene, requestId, "\"1\"");

        var detail = await OkAsync(response);
        await ApiEvidence.WriteAsync(
            "PayrollLeaveReview_aprueba_registra_vacaciones.json", response.RequestMessage!, null, response);
        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        Assert.Equal(2, detail.GetProperty("version").GetInt64());
        var reviewedBy = detail.GetProperty("reviewedBy");
        Assert.Equal(reviewerId, reviewedBy.GetProperty("subjectId").GetString());
        Assert.Equal("Rosa Gómez", reviewedBy.GetProperty("displayName").GetString());
        Assert.Equal(ThirteenthOfDecember, detail.GetProperty("reviewedAt").GetDateTimeOffset());
        AssertCan(detail, approve: false, reject: false, annul: true);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("availableAfterDays").ValueKind);
        Assert.Equal(17.5m, detail.GetProperty("availableDays").GetDecimal());
        Assert.Equal("2026-12-21", detail.GetProperty("returnDate").GetString());

        var vacation = Assert.Single(await VacationsOfAsync(scene));
        Assert.Equal("Qep", vacation.GetProperty("origin").GetString());
        Assert.Equal("Enjoyed", vacation.GetProperty("kind").GetString());
        Assert.Equal("2026-12-14", vacation.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-18", vacation.GetProperty("endDate").GetString());
        Assert.Equal(5, vacation.GetProperty("businessDays").GetInt32());
        Assert.Equal("2026-12-21", vacation.GetProperty("returnDate").GetString());

        var mine = await MineAsync(scene);
        var own = Assert.Single(mine.GetProperty("requests").EnumerateArray());
        Assert.Equal("Approved", own.GetProperty("status").GetString());
        Assert.False(own.GetProperty("can").GetProperty("cancel").GetBoolean());
        var balance = BalanceOf(mine, scene.Setup.Company.Id);
        Assert.Equal(5m, balance.GetProperty("takenDays").GetDecimal());
        Assert.Equal(17.5m, balance.GetProperty("availableDays").GetDecimal());
        Assert.Equal(0m, balance.GetProperty("pendingDays").GetDecimal());

        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.approved", requestId.ToString()));
        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.vacation.created", vacation.GetProperty("id").GetGuid().ToString()));
    }

    [Fact]
    public async Task ApprovingInAnApprovedQuincenaIs422AndStaysPending()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        await LiquidateAndApproveTheQuincenaAsync(scene);

        var response = await ApproveAsync(reviewer, scene, requestId, "\"1\"");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        await ApiEvidence.WriteAsync(
            "PayrollLeaveReview_aprobar_quincena_aprobada_422.json", response.RequestMessage!, null, response);
        Assert.Equal("payroll.period.not_editable", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
        Assert.Empty(await VacationsOfAsync(scene));
    }

    [Fact]
    public async Task ApprovingOverARegisteredVacationIs409AndStaysPending()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        await OpenQuincenaAsync(scene);
        await CreatedAsync(
            scene.Tenant.Payroll, VacationsUrl(scene),
            new { origin = "Qep", startDate = "2026-12-16", endDate = "2026-12-17" });

        var response = await ApproveAsync(reviewer, scene, requestId, "\"1\"");

        var problem = await ProblemAsync(response, HttpStatusCode.Conflict);
        await ApiEvidence.WriteAsync("PayrollLeaveReview_aprobar_cruce_409.json", response.RequestMessage!, null, response);
        Assert.Equal("payroll.vacation.overlap", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
        Assert.Equal("2026-12-16", Assert.Single(await VacationsOfAsync(scene)).GetProperty("startDate").GetString());
    }

    [Fact]
    public async Task ApprovingAfterHrEndedTheContractIs422OutsideContract()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        await TerminateContractAsync(scene, "2026-12-16");

        var problem = await ProblemAsync(
            await ApproveAsync(reviewer, scene, requestId, "\"1\""), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.vacation.outside_contract", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
        Assert.Empty(await VacationsOfAsync(scene));
    }

    [Fact]
    public async Task ApprovingYourOwnRequestIs422SelfApproval()
    {
        using var scene = await NewSceneAsync();
        var subjectId = scene.Employee.DefaultRequestHeaders.GetValues("X-Subject-Id").Single();
        using var ownReviewer = CreateClient(_fixture.Factory, subjectId, scene.Tenant.IdText, Own, Manage);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        var seen = await OkAsync(await DetailAsync(ownReviewer, scene, requestId));
        AssertCan(seen, approve: false, reject: true, annul: false);

        var response = await ApproveAsync(ownReviewer, scene, requestId, "\"1\"");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        await ApiEvidence.WriteAsync("PayrollLeaveReview_aprobar_propia_422.json", response.RequestMessage!, null, response);
        Assert.Equal("payroll.request.self_approval", CodeOf(problem));
        await AssertStillPendingAsync(ownReviewer, scene, requestId);
        Assert.Empty(await VacationsOfAsync(scene));
    }

    [Fact]
    public async Task ApprovingTwiceIs422NotPending()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        await OkAsync(await ApproveAsync(reviewer, scene, requestId, "\"1\""));

        var problem = await ProblemAsync(
            await ApproveAsync(reviewer, scene, requestId, "\"2\""), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.request.not_pending", CodeOf(problem));
        Assert.Single(await VacationsOfAsync(scene));
    }

    [Fact]
    public async Task ApprovingOutdatesALiquidatedQuincenaItReaches()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        var periodUrl = await LiquidateTheQuincenaAsync(scene);

        await OkAsync(await ApproveAsync(reviewer, scene, requestId, "\"1\""));

        Assert.True((await PeriodOfAsync(scene, periodUrl)).GetProperty("outdated").GetBoolean());
    }

    [Fact]
    public async Task ApprovingAnExceedingRequestIsAllowed()
    {
        using var scene = await NewSceneAsync(startDate: "2026-06-13");
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-24");

        var detail = await OkAsync(await ApproveAsync(reviewer, scene, requestId, "\"1\""));

        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        var balance = BalanceOf(await MineAsync(scene), scene.Setup.Company.Id);
        Assert.Equal(-1.5m, balance.GetProperty("availableDays").GetDecimal());
    }

    [Fact]
    public async Task ApprovingWithAStaleVersionIs412()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");

        var problem = await ProblemAsync(
            await ApproveAsync(reviewer, scene, requestId, "\"7\""), HttpStatusCode.PreconditionFailed);

        Assert.Equal("concurrency.conflict", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
    }

    [Fact]
    public async Task ApprovingWithoutIfMatchIs428()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");

        var problem = await ProblemAsync(
            await ApproveAsync(reviewer, scene, requestId, null), HttpStatusCode.PreconditionRequired);

        Assert.Equal("precondition.if_match_required", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
    }

    // El cuerpo nulo manda la petición sin contenido.
    private static Task<HttpResponseMessage> RejectAsync(
        HttpClient reviewer, LeaveScene scene, Guid requestId, object? body, string? ifMatch = "\"1\"") =>
        PostAsync(reviewer, $"{RequestsUrl(scene)}/{requestId}/reject", ifMatch, body);

    [Fact]
    public async Task RejectingWithoutReasonIs422()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        var emptyBody = new { };

        var response = await RejectAsync(reviewer, scene, requestId, emptyBody);
        var blank = await RejectAsync(reviewer, scene, requestId, new { rejectionReason = "   " });
        var noBody = await RejectAsync(reviewer, scene, requestId, body: null);

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        await ApiEvidence.WriteAsync(
            "PayrollLeaveReview_rechazar_sin_motivo_422.json", response.RequestMessage!, emptyBody, response);
        foreach (var rejected in new[]
        {
            problem,
            await ProblemAsync(blank, HttpStatusCode.UnprocessableEntity),
            await ProblemAsync(noBody, HttpStatusCode.UnprocessableEntity),
        })
        {
            Assert.Equal("validation.failed", CodeOf(rejected));
            Assert.True(HasError(rejected, "rejectionReason"), rejected.GetRawText());
        }

        await AssertStillPendingAsync(reviewer, scene, requestId);
    }

    [Fact]
    public async Task RejectingStoresTheReasonAndFreesTheDays()
    {
        using var scene = await NewSceneAsync();
        var (reviewer, reviewerId) = await NamedReviewerAsync(scene);
        using var client = reviewer;
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        var body = new { rejectionReason = "Cierre de inventario" };

        var response = await RejectAsync(reviewer, scene, requestId, body);

        var detail = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveReview_rechaza_con_motivo.json", response.RequestMessage!, body, response);
        Assert.Equal("Rejected", detail.GetProperty("status").GetString());
        Assert.Equal(2, detail.GetProperty("version").GetInt64());
        Assert.Equal("Cierre de inventario", detail.GetProperty("rejectionReason").GetString());
        Assert.Equal(reviewerId, detail.GetProperty("reviewedBy").GetProperty("subjectId").GetString());
        Assert.Equal("Rosa Gómez", detail.GetProperty("reviewedBy").GetProperty("displayName").GetString());
        Assert.Equal(ThirteenthOfDecember, detail.GetProperty("reviewedAt").GetDateTimeOffset());
        AssertCan(detail, approve: false, reject: false, annul: false);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("availableAfterDays").ValueKind);

        var mine = await MineAsync(scene);
        var own = Assert.Single(mine.GetProperty("requests").EnumerateArray());
        Assert.Equal("Rejected", own.GetProperty("status").GetString());
        Assert.Equal("Cierre de inventario", own.GetProperty("rejectionReason").GetString());
        Assert.Equal(0m, BalanceOf(mine, scene.Setup.Company.Id).GetProperty("pendingDays").GetDecimal());
        Assert.Empty(await VacationsOfAsync(scene));
        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.rejected", requestId.ToString()));

        Assert.NotEqual(requestId, await RequestAsync(scene, "2026-12-14", "2026-12-18"));
    }

    [Fact]
    public async Task ARejectionReasonOver500Is422()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");

        var problem = await ProblemAsync(
            await RejectAsync(reviewer, scene, requestId, new { rejectionReason = new string('a', 501) }),
            HttpStatusCode.UnprocessableEntity);

        Assert.True(HasError(problem, "rejectionReason"), problem.GetRawText());
        await AssertStillPendingAsync(reviewer, scene, requestId);
    }

    [Fact]
    public async Task RejectingANonPendingIs422NotPending()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        await OkAsync(await ApproveAsync(reviewer, scene, requestId, "\"1\""));

        var problem = await ProblemAsync(
            await RejectAsync(reviewer, scene, requestId, new { rejectionReason = "Tarde" }, "\"2\""),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.request.not_pending", CodeOf(problem));
        var detail = await OkAsync(await DetailAsync(reviewer, scene, requestId));
        Assert.Equal("Approved", detail.GetProperty("status").GetString());
    }

    [Fact]
    public async Task RejectingWithAStaleVersionIs412()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");

        var problem = await ProblemAsync(
            await RejectAsync(reviewer, scene, requestId, new { rejectionReason = "Tarde" }, "\"7\""),
            HttpStatusCode.PreconditionFailed);

        Assert.Equal("concurrency.conflict", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
    }

    private static Task<HttpResponseMessage> AnnulAsync(HttpClient reviewer, LeaveScene scene, Guid requestId, string? ifMatch) =>
        PostAsync(reviewer, $"{RequestsUrl(scene)}/{requestId}/annul", ifMatch);

    // Pide del 14 al 18 y la aprueba: queda en la versión 2, con sus vacaciones en nómina.
    private static async Task<Guid> ApprovedRequestAsync(HttpClient reviewer, LeaveScene scene)
    {
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        await OkAsync(await ApproveAsync(reviewer, scene, requestId, "\"1\""));
        return requestId;
    }

    [Fact]
    public async Task AnnullingRemovesTheVacationAndLeavesItAnnulled()
    {
        using var scene = await NewSceneAsync();
        var (reviewer, reviewerId) = await NamedReviewerAsync(scene);
        using var client = reviewer;
        var requestId = await ApprovedRequestAsync(reviewer, scene);
        var vacationId = Assert.Single(await VacationsOfAsync(scene)).GetProperty("id").GetGuid().ToString();

        var response = await AnnulAsync(reviewer, scene, requestId, "\"2\"");

        var detail = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveReview_anula_aprobada.json", response.RequestMessage!, null, response);
        Assert.Equal("Annulled", detail.GetProperty("status").GetString());
        Assert.Equal(3, detail.GetProperty("version").GetInt64());
        Assert.Equal(reviewerId, detail.GetProperty("annulledBy").GetProperty("subjectId").GetString());
        Assert.Equal("Rosa Gómez", detail.GetProperty("annulledBy").GetProperty("displayName").GetString());
        Assert.Equal(ThirteenthOfDecember, detail.GetProperty("annulledAt").GetDateTimeOffset());
        Assert.Equal(reviewerId, detail.GetProperty("reviewedBy").GetProperty("subjectId").GetString());
        Assert.Equal(ThirteenthOfDecember, detail.GetProperty("reviewedAt").GetDateTimeOffset());
        AssertCan(detail, approve: false, reject: false, annul: false);

        Assert.Empty(await VacationsOfAsync(scene));
        var balance = BalanceOf(await MineAsync(scene), scene.Setup.Company.Id);
        Assert.Equal(0m, balance.GetProperty("takenDays").GetDecimal());
        Assert.Equal(22.5m, balance.GetProperty("availableDays").GetDecimal());
        Assert.Equal(0m, balance.GetProperty("pendingDays").GetDecimal());
        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.annulled", requestId.ToString()));
        Assert.Equal(1, await CountAuditEntriesAsync(_fixture.Factory, "payroll.vacation.deleted", vacationId));

        var inbox = await InboxAsync(reviewer, scene, "?view=Cancelled");
        var listed = Assert.Single(inbox.GetProperty("items").EnumerateArray());
        Assert.Equal("Annulled", listed.GetProperty("status").GetString());
        AssertCounts(inbox, pending: 0, approved: 0, rejected: 0, cancelled: 1);
        Assert.NotEqual(requestId, await RequestAsync(scene, "2026-12-14", "2026-12-18"));
    }

    [Fact]
    public async Task AnnullingInAnApprovedQuincenaIs422AndChangesNothing()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ApprovedRequestAsync(reviewer, scene);
        await LiquidateAndApproveTheQuincenaAsync(scene);

        var response = await AnnulAsync(reviewer, scene, requestId, "\"2\"");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        await ApiEvidence.WriteAsync(
            "PayrollLeaveReview_anular_quincena_aprobada_422.json", response.RequestMessage!, null, response);
        Assert.Equal("payroll.period.not_editable", CodeOf(problem));
        var detail = await OkAsync(await DetailAsync(reviewer, scene, requestId));
        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        Assert.Equal(2, detail.GetProperty("version").GetInt64());
        Assert.Equal("2026-12-14", Assert.Single(await VacationsOfAsync(scene)).GetProperty("startDate").GetString());
        Assert.Equal(0, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.annulled", requestId.ToString()));
    }

    [Fact]
    public async Task AnnullingAPendingRequestIs422NotApproved()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");

        var problem = await ProblemAsync(
            await AnnulAsync(reviewer, scene, requestId, "\"1\""), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.request.not_approved", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
    }

    [Fact]
    public async Task AnnullingAfterHrDeletedTheVacationOnlyAnnuls()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ApprovedRequestAsync(reviewer, scene);
        var vacation = Assert.Single(await VacationsOfAsync(scene));
        var vacationId = vacation.GetProperty("id").GetGuid().ToString();
        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"{VacationsUrl(scene)}/{vacationId}");
        delete.Headers.TryAddWithoutValidation("If-Match", $"\"{vacation.GetProperty("version").GetInt64()}\"");
        await OkAsync(await scene.Tenant.Payroll.SendAsync(delete, Ct));
        var stillApproved = await OkAsync(await DetailAsync(reviewer, scene, requestId));
        Assert.Equal("Approved", stillApproved.GetProperty("status").GetString());

        var detail = await OkAsync(await AnnulAsync(reviewer, scene, requestId, "\"2\""));

        Assert.Equal("Annulled", detail.GetProperty("status").GetString());
        // La única es la del borrado de RRHH: anular no escribe otra.
        Assert.Equal(1, await CountAuditEntriesAsync(_fixture.Factory, "payroll.vacation.deleted", vacationId));
    }

    [Fact]
    public async Task TheViewsSeparateEachDecision()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var approved = await ApprovedRequestAsync(reviewer, scene);
        var rejected = await RequestAsync(scene, "2026-12-21", "2026-12-22");
        await OkAsync(await RejectAsync(reviewer, scene, rejected, new { rejectionReason = "Cierre de inventario" }));
        var cancelled = await RequestAsync(scene, "2026-12-23", "2026-12-24");
        await OkAsync(await PostAsync(scene.Employee, $"{scene.Url}/{cancelled}/cancel", "\"1\""));
        var annulled = await RequestAsync(scene, "2026-12-28", "2026-12-29");
        await OkAsync(await ApproveAsync(reviewer, scene, annulled, "\"1\""));
        await OkAsync(await AnnulAsync(reviewer, scene, annulled, "\"2\""));

        var approvedView = await InboxAsync(reviewer, scene, "?view=Approved");
        var rejectedView = await InboxAsync(reviewer, scene, "?view=Rejected");
        var cancelledView = await InboxAsync(reviewer, scene, "?view=Cancelled");

        Assert.Equal([approved], IdsOf(approvedView));
        Assert.Equal([rejected], IdsOf(rejectedView));
        Assert.Equal(new[] { cancelled, annulled }.Order(), IdsOf(cancelledView).Order());
        Assert.Equal(
            ["Annulled", "Cancelled"],
            cancelledView.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("status").GetString()!)
                .Order(StringComparer.Ordinal));
        AssertCounts(cancelledView, pending: 0, approved: 1, rejected: 1, cancelled: 2);
    }

    private static Guid[] IdsOf(JsonElement inbox) =>
        inbox.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToArray();

    [Fact]
    public async Task AnnullingWithAStaleVersionIs412()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ApprovedRequestAsync(reviewer, scene);

        var problem = await ProblemAsync(
            await AnnulAsync(reviewer, scene, requestId, "\"1\""), HttpStatusCode.PreconditionFailed);

        Assert.Equal("concurrency.conflict", CodeOf(problem));
        Assert.Single(await VacationsOfAsync(scene));
    }

    [Fact]
    public async Task AnnullingWithoutIfMatchIs428()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ApprovedRequestAsync(reviewer, scene);

        var problem = await ProblemAsync(
            await AnnulAsync(reviewer, scene, requestId, null), HttpStatusCode.PreconditionRequired);

        Assert.Equal("precondition.if_match_required", CodeOf(problem));
        Assert.Single(await VacationsOfAsync(scene));
    }

    private static async Task TerminateContractAsync(LeaveScene scene, string date)
    {
        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}/contracts/{scene.ContractId}/terminate",
            new { reason = "Resignation", date, notes = (string?)null },
            Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, LeaveScene scene, string method, string path, Guid requestId, string? body)
    {
        using var request = new HttpRequestMessage(
            new HttpMethod(method), RequestsUrl(scene) + path.Replace("{id}", requestId.ToString(), StringComparison.Ordinal));
        request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        if (body is not null)
        {
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request, Ct);
    }

    [Theory]
    [InlineData("GET", "/{id}", null)]
    [InlineData("POST", "/{id}/approve", null)]
    [InlineData("POST", "/{id}/reject", """{ "rejectionReason": "Cierre de inventario" }""")]
    [InlineData("POST", "/{id}/annul", null)]
    public async Task AnUnknownRequestIs404NotFound(string method, string path, string? body)
    {
        using var scene = await NewSceneAsync();
        using var other = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var foreignId = await RequestAsync(other, "2026-12-14", "2026-12-18");

        var unknown = await ProblemAsync(
            await SendAsync(reviewer, scene, method, path, Guid.CreateVersion7(), body), HttpStatusCode.NotFound);
        var foreign = await ProblemAsync(
            await SendAsync(reviewer, scene, method, path, foreignId, body), HttpStatusCode.NotFound);

        Assert.Equal("payroll.request.not_found", CodeOf(unknown));
        Assert.Equal("payroll.request.not_found", CodeOf(foreign));
    }

    [Theory]
    [InlineData("GET", "")]
    [InlineData("GET", "/{id}")]
    [InlineData("POST", "/{id}/approve")]
    [InlineData("POST", "/{id}/reject")]
    [InlineData("POST", "/{id}/annul")]
    public async Task WithoutRequestManageIs403(string method, string path)
    {
        using var scene = await NewSceneAsync();
        var requestId = await RequestAsync(scene, "2026-12-14", "2026-12-18");
        using var client = scene.Tenant.Client(Own);

        var response = await SendAsync(client, scene, method, path, requestId, body: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
