using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qep.Testing;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Las vacaciones compensadas en dinero por HTTP (spec 2026-12-14). El reloj queda el 2026-12-13 (domingo, 10:00 en Bogotá), la
/// empleada tiene alta 2025-06-13 y 22,5 días disponibles: la mitad, la que puede compensar, es 11,25. Una compensada no lleva
/// fechas: se registra el día en que se aprueba, en la quincena del 1 al 15 de diciembre.
/// </summary>
public sealed class PayrollCompensatedVacationApiTests : IClassFixture<PayrollApiFixture>
{
    private const string Manage = "payroll.request.manage";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollCompensatedVacationApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private Task<LeaveScene> NewSceneAsync() => NewLeaveSceneAsync(_fixture);

    private static HttpClient Reviewer(LeaveScene scene) => scene.Tenant.Client(Manage);

    private static string RequestsUrl(LeaveScene scene) => $"{scene.Tenant.Url}/requests";

    private static string CompanyUrl(LeaveScene scene) => $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}";

    private static string VacationsUrl(LeaveScene scene) => $"{CompanyUrl(scene)}/employees/{scene.EmployeeId}/vacations";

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

    private static object CompensationBody(decimal days, string? notes = null) =>
        new { type = "CompensatedVacation", compensatedDays = days, notes };

    // Pide la empleada por su ruta, siempre por el POST: nunca se siembra por SQL.
    private static Task<HttpResponseMessage> CompensateAsync(LeaveScene scene, decimal days, string? notes = null) =>
        scene.Employee.PostAsJsonAsync(scene.Url, CompensationBody(days, notes), Ct);

    private static async Task<Guid> RequestedAsync(LeaveScene scene, decimal days, string? notes = null)
    {
        var response = await CompensateAsync(scene, days, notes);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return IdOfNewestCompensation(await JsonOfAsync(response));
    }

    private static Guid IdOfNewestCompensation(JsonElement mine) =>
        mine.GetProperty("requests").EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() == "CompensatedVacation"
                && item.GetProperty("status").GetString() == "Pending")
            .OrderByDescending(item => item.GetProperty("createdAt").GetDateTimeOffset())
            .First()
            .GetProperty("id").GetGuid();

    private static async Task<List<JsonElement>> VacationsOfAsync(LeaveScene scene) =>
        (await OkAsync(await scene.Tenant.Payroll.GetAsync(VacationsUrl(scene), Ct))).EnumerateArray().ToList();

    private static async Task TerminateContractAsync(LeaveScene scene, string date)
    {
        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}/contracts/{scene.ContractId}/terminate",
            new { reason = "Resignation", date, notes = (string?)null },
            Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    private static async Task<JsonElement> MineAsync(LeaveScene scene) =>
        await OkAsync(await scene.Employee.GetAsync(scene.Url, Ct));

    private static JsonElement BalanceOf(JsonElement mine, Guid companyId) =>
        Assert.Single(
            mine.GetProperty("balances").EnumerateArray(), item => item.GetProperty("companyId").GetGuid() == companyId);

    [Fact]
    public async Task TheBalanceSaysHowManyDaysCanBeCompensated()
    {
        using var scene = await NewSceneAsync();

        var response = await scene.Employee.GetAsync(scene.Url, Ct);

        var mine = await OkAsync(response);
        await ApiEvidence.WriteAsync(
            "PayrollCompensatedVacation_saldo_con_maximo.json", response.RequestMessage!, null, response);
        var balance = BalanceOf(mine, scene.Setup.Company.Id);
        Assert.Equal(22.5m, balance.GetProperty("availableDays").GetDecimal());
        Assert.Equal(0m, balance.GetProperty("pendingDays").GetDecimal());
        Assert.Equal(11.25m, balance.GetProperty("compensableDays").GetDecimal());
    }

    [Fact]
    public async Task RequestingUpToHalfCreatesAPendingCompensation()
    {
        using var scene = await NewSceneAsync();
        var body = CompensationBody(11.25m, "Viaje familiar");

        var response = await scene.Employee.PostAsJsonAsync(scene.Url, body, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var mine = await JsonOfAsync(response);
        await ApiEvidence.WriteAsync(
            "PayrollCompensatedVacation_pide_hasta_la_mitad.json", response.RequestMessage!, body, response);
        var request = Assert.Single(mine.GetProperty("requests").EnumerateArray());
        Assert.Equal("CompensatedVacation", request.GetProperty("type").GetString());
        Assert.Equal("Pending", request.GetProperty("status").GetString());
        Assert.Equal(11.25m, request.GetProperty("compensatedDays").GetDecimal());
        Assert.Equal(0, request.GetProperty("days").GetInt32());
        Assert.Equal("2026-12-13", request.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-13", request.GetProperty("endDate").GetString());
        Assert.Equal("Viaje familiar", request.GetProperty("notes").GetString());
        Assert.False(request.GetProperty("exceedsBalance").GetBoolean());
        Assert.False(request.GetProperty("hasAttachment").GetBoolean());
        Assert.Equal(1, request.GetProperty("version").GetInt64());
        var balance = BalanceOf(mine, scene.Setup.Company.Id);
        Assert.Equal(11.25m, balance.GetProperty("pendingDays").GetDecimal());
        Assert.Equal(0m, balance.GetProperty("compensableDays").GetDecimal());
        Assert.Equal(22.5m, balance.GetProperty("availableDays").GetDecimal());
        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.created", request.GetProperty("id").GetGuid().ToString()));
        Assert.Empty(await VacationsOfAsync(scene));
    }

    [Fact]
    public async Task RequestingMoreThanHalfIs422OnCompensatedDays()
    {
        using var scene = await NewSceneAsync();
        var body = CompensationBody(11.26m);

        var response = await scene.Employee.PostAsJsonAsync(scene.Url, body, Ct);

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        await ApiEvidence.WriteAsync(
            "PayrollCompensatedVacation_excede_la_mitad_422.json", response.RequestMessage!, body, response);
        Assert.Equal("payroll.request.compensation_exceeds_half", CodeOf(problem));
        Assert.True(HasError(problem, "compensatedDays"), problem.ToString());
        Assert.Empty((await MineAsync(scene)).GetProperty("requests").EnumerateArray());
    }

    [Fact]
    public async Task APendingCompensationLowersTheNextMaximum()
    {
        using var scene = await NewSceneAsync();
        await RequestedAsync(scene, 6m);
        var afterFirst = BalanceOf(await MineAsync(scene), scene.Setup.Company.Id);
        Assert.Equal(5.25m, afterFirst.GetProperty("compensableDays").GetDecimal());

        var tooMuch = await ProblemAsync(await CompensateAsync(scene, 5.26m), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("payroll.request.compensation_exceeds_half", CodeOf(tooMuch));
        Assert.True(HasError(tooMuch, "compensatedDays"), tooMuch.ToString());

        await RequestedAsync(scene, 5.25m);
        var balance = BalanceOf(await MineAsync(scene), scene.Setup.Company.Id);
        Assert.Equal(0m, balance.GetProperty("compensableDays").GetDecimal());
        Assert.Equal(11.25m, balance.GetProperty("pendingDays").GetDecimal());
    }

    [Fact]
    public async Task APendingVacationCapsTheCompensableDays()
    {
        using var scene = await NewSceneAsync();
        var vacation = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "Vacation", startDate = "2026-12-14", endDate = "2026-12-31" }, Ct);
        Assert.True(vacation.StatusCode == HttpStatusCode.Created, await BodyAsync(vacation));
        var created = await JsonOfAsync(vacation);
        // 13 días hábiles disfrutados pendientes dejan 22,5 - 13 = 9,5, por debajo de la mitad (11,25).
        Assert.Equal(13, Assert.Single(created.GetProperty("requests").EnumerateArray()).GetProperty("days").GetInt32());

        var balance = BalanceOf(await MineAsync(scene), scene.Setup.Company.Id);
        Assert.Equal(13m, balance.GetProperty("pendingDays").GetDecimal());
        Assert.Equal(9.5m, balance.GetProperty("compensableDays").GetDecimal());

        var body = CompensationBody(9.51m);
        var tooMuch = await scene.Employee.PostAsJsonAsync(scene.Url, body, Ct);
        var problem = await ProblemAsync(tooMuch, HttpStatusCode.UnprocessableEntity);
        await ApiEvidence.WriteAsync(
            "PayrollCompensatedVacation_tope_por_disfrutadas.json", tooMuch.RequestMessage!, body, tooMuch);
        Assert.Equal("payroll.request.compensation_exceeds_half", CodeOf(problem));
        Assert.True(HasError(problem, "compensatedDays"), problem.ToString());
        Assert.Single((await MineAsync(scene)).GetProperty("requests").EnumerateArray());

        var exact = await CompensateAsync(scene, 9.5m);
        Assert.True(exact.StatusCode == HttpStatusCode.Created, await BodyAsync(exact));
        var after = BalanceOf(await JsonOfAsync(exact), scene.Setup.Company.Id);
        Assert.Equal(0m, after.GetProperty("compensableDays").GetDecimal());
    }

    [Fact]
    public async Task TwoSimultaneousCompensationsCannotAddUpPastHalf()
    {
        using var scene = await NewSceneAsync();

        // Dos altas de 6 con máximo 11,25: juntas pasan de la mitad, así que sólo una puede quedar.
        var responses = await Task.WhenAll(
            Task.Run(() => CompensateAsync(scene, 6m), Ct), Task.Run(() => CompensateAsync(scene, 6m), Ct));

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.UnprocessableEntity],
            responses.Select(response => response.StatusCode).Order());
        var rejected = responses.Single(response => response.StatusCode == HttpStatusCode.UnprocessableEntity);
        Assert.Equal("payroll.request.compensation_exceeds_half", CodeOf(await JsonOfAsync(rejected)));
        var mine = await MineAsync(scene);
        var request = Assert.Single(mine.GetProperty("requests").EnumerateArray());
        Assert.Equal(6m, request.GetProperty("compensatedDays").GetDecimal());
        Assert.Equal(5.25m, BalanceOf(mine, scene.Setup.Company.Id).GetProperty("compensableDays").GetDecimal());
    }

    [Fact]
    public async Task ACompensationDoesNotClashWithAVacationRequestOfToday()
    {
        using var scene = await NewSceneAsync();
        var vacation = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "Vacation", startDate = "2026-12-14", endDate = "2026-12-18" }, Ct);
        Assert.True(vacation.StatusCode == HttpStatusCode.Created, await BodyAsync(vacation));

        var compensation = await CompensateAsync(scene, 2m);

        Assert.True(compensation.StatusCode == HttpStatusCode.Created, await BodyAsync(compensation));
        var balance = BalanceOf(await JsonOfAsync(compensation), scene.Setup.Company.Id);
        Assert.Equal(7m, balance.GetProperty("pendingDays").GetDecimal());
    }

    [Fact]
    public async Task ACompensationWithDatesIs422OnStartDate()
    {
        using var scene = await NewSceneAsync();

        var response = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "CompensatedVacation", compensatedDays = 2m, startDate = "2026-12-14" }, Ct);

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "startDate"), problem.ToString());
        Assert.Empty((await MineAsync(scene)).GetProperty("requests").EnumerateArray());
    }

    [Fact]
    public async Task ACompensationWithAnAttachmentIs422OnFileId()
    {
        using var scene = await NewSceneAsync();

        var response = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "CompensatedVacation", compensatedDays = 2m, fileId = Guid.NewGuid() }, Ct);

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "fileId"), problem.ToString());
        Assert.Empty((await MineAsync(scene)).GetProperty("requests").EnumerateArray());
    }

    [Fact]
    public async Task AnEndedContractCannotRequestACompensation()
    {
        using var scene = await NewSceneAsync();
        await TerminateContractAsync(scene, "2026-12-10");

        var problem = await ProblemAsync(await CompensateAsync(scene, 2m), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.vacation.outside_contract", CodeOf(problem));
        Assert.Empty((await MineAsync(scene)).GetProperty("requests").EnumerateArray());
    }

    [Fact]
    public async Task TheReviewSeesTheCompensation()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestedAsync(scene, 6m);
        var vacation = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "Vacation", startDate = "2026-12-14", endDate = "2026-12-18" }, Ct);
        Assert.True(vacation.StatusCode == HttpStatusCode.Created, await BodyAsync(vacation));

        var inboxResponse = await reviewer.GetAsync(RequestsUrl(scene), Ct);

        var inbox = await OkAsync(inboxResponse);
        await ApiEvidence.WriteAsync(
            "PayrollCompensatedVacation_bandeja.json", inboxResponse.RequestMessage!, null, inboxResponse);
        var items = inbox.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        var compensation = Assert.Single(items, item => item.GetProperty("type").GetString() == "CompensatedVacation");
        Assert.Equal(requestId, compensation.GetProperty("id").GetGuid());
        Assert.Equal(6m, compensation.GetProperty("compensatedDays").GetDecimal());
        Assert.Equal(0, compensation.GetProperty("days").GetInt32());
        Assert.Equal("Pending", compensation.GetProperty("status").GetString());
        var enjoyed = Assert.Single(items, item => item.GetProperty("type").GetString() == "Vacation");
        Assert.Equal(JsonValueKind.Null, enjoyed.GetProperty("compensatedDays").ValueKind);
        Assert.Equal(5, enjoyed.GetProperty("days").GetInt32());

        var detailResponse = await reviewer.GetAsync($"{RequestsUrl(scene)}/{requestId}", Ct);

        var detail = await OkAsync(detailResponse);
        await ApiEvidence.WriteAsync(
            "PayrollCompensatedVacation_detalle.json", detailResponse.RequestMessage!, null, detailResponse);
        Assert.Equal("CompensatedVacation", detail.GetProperty("type").GetString());
        Assert.Equal(6m, detail.GetProperty("compensatedDays").GetDecimal());
        Assert.Equal(0, detail.GetProperty("days").GetInt32());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("returnDate").ValueKind);
        Assert.Equal(22.5m, detail.GetProperty("availableDays").GetDecimal());
        Assert.Equal(16.5m, detail.GetProperty("availableAfterDays").GetDecimal());
    }

    private static Task<HttpResponseMessage> ApproveAsync(
        HttpClient reviewer, LeaveScene scene, Guid requestId, string? ifMatch, object? body = null) =>
        PostAsync(reviewer, $"{RequestsUrl(scene)}/{requestId}/approve", ifMatch, body);

    private static async Task<JsonElement> DetailAsync(HttpClient reviewer, LeaveScene scene, Guid requestId) =>
        await OkAsync(await reviewer.GetAsync($"{RequestsUrl(scene)}/{requestId}", Ct));

    private static async Task AssertStillPendingAsync(HttpClient reviewer, LeaveScene scene, Guid requestId)
    {
        var detail = await DetailAsync(reviewer, scene, requestId);
        Assert.Equal("Pending", detail.GetProperty("status").GetString());
        Assert.Equal(1, detail.GetProperty("version").GetInt64());
    }

    // La quincena del 1 al 15 de diciembre, la que paga lo que se aprueba hoy.
    private static async Task<string> LiquidateAndApproveTheQuincenaAsync(LeaveScene scene)
    {
        var ensured = await OkAsync(
            await scene.Tenant.Payroll.PostAsync($"{CompanyUrl(scene)}/periods/ensure-current", null, Ct));
        var periodUrl = $"{scene.Tenant.Url}/periods/{ensured.GetProperty("items")[0].GetProperty("id").GetGuid()}";
        await TransitionAsync(scene, periodUrl, "liquidate", new { confirmNoAbsences = true });
        await TransitionAsync(scene, periodUrl, "approve");
        return periodUrl;
    }

    private static async Task TransitionAsync(LeaveScene scene, string periodUrl, string action, object? body = null)
    {
        var period = (await OkAsync(await scene.Tenant.Payroll.GetAsync(periodUrl, Ct))).GetProperty("period");
        var version = period.GetProperty("version").GetInt64();
        await OkAsync(await PostAsync(scene.Tenant.Payroll, $"{periodUrl}/{action}", $"\"{version}\"", body));
    }

    [Fact]
    public async Task ApprovingRegistersTheCompensationAndLowersTheBalance()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestedAsync(scene, 11.25m);

        var response = await ApproveAsync(reviewer, scene, requestId, "\"1\"");

        var detail = await OkAsync(response);
        await ApiEvidence.WriteAsync(
            "PayrollCompensatedVacation_aprueba.json", response.RequestMessage!, null, response);
        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        Assert.Equal(2, detail.GetProperty("version").GetInt64());
        Assert.True(detail.GetProperty("can").GetProperty("annul").GetBoolean());

        var vacation = Assert.Single(await VacationsOfAsync(scene));
        Assert.Equal("Compensated", vacation.GetProperty("kind").GetString());
        Assert.Equal("Qep", vacation.GetProperty("origin").GetString());
        Assert.Equal("2026-12-13", vacation.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-13", vacation.GetProperty("endDate").GetString());
        Assert.Equal(11.25m, vacation.GetProperty("compensatedDays").GetDecimal());

        var balance = BalanceOf(await MineAsync(scene), scene.Setup.Company.Id);
        Assert.Equal(11.25m, balance.GetProperty("takenDays").GetDecimal());
        Assert.Equal(11.25m, balance.GetProperty("availableDays").GetDecimal());
        Assert.Equal(0m, balance.GetProperty("pendingDays").GetDecimal());
        Assert.Equal(5.62m, balance.GetProperty("compensableDays").GetDecimal());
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
        var requestId = await RequestedAsync(scene, 6m);
        await LiquidateAndApproveTheQuincenaAsync(scene);

        var problem = await ProblemAsync(
            await ApproveAsync(reviewer, scene, requestId, "\"1\""), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.period.not_editable", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
        Assert.Empty(await VacationsOfAsync(scene));
    }

    [Fact]
    public async Task ApprovingAfterHrEndedTheContractIs422OutsideContract()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestedAsync(scene, 6m);
        await TerminateContractAsync(scene, "2026-12-10");

        var problem = await ProblemAsync(
            await ApproveAsync(reviewer, scene, requestId, "\"1\""), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.vacation.outside_contract", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
        Assert.Empty(await VacationsOfAsync(scene));
    }

    [Fact]
    public async Task ApprovingACompensationWithExtensionOfIs422OnExtensionOf()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestedAsync(scene, 6m);

        var problem = await ProblemAsync(
            await ApproveAsync(reviewer, scene, requestId, "\"1\"", new { extensionOf = Guid.NewGuid() }),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "extensionOf"), problem.ToString());
        await AssertStillPendingAsync(reviewer, scene, requestId);
        Assert.Empty(await VacationsOfAsync(scene));
    }

    [Fact]
    public async Task ApprovingYourOwnCompensationIs422SelfApproval()
    {
        using var scene = await NewSceneAsync();
        var subjectId = scene.Employee.DefaultRequestHeaders.GetValues("X-Subject-Id").Single();
        using var ownReviewer = CreateClient(
            _fixture.Factory, subjectId, scene.Tenant.IdText, "payroll.request.own", Manage);
        var requestId = await RequestedAsync(scene, 6m);

        var problem = await ProblemAsync(
            await ApproveAsync(ownReviewer, scene, requestId, "\"1\""), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.request.self_approval", CodeOf(problem));
        await AssertStillPendingAsync(ownReviewer, scene, requestId);
        Assert.Empty(await VacationsOfAsync(scene));
    }

    // Disfrutadas largas: más días que el saldo de 22,5 (salen con exceedsBalance y se aceptan, criterio 2 de la rebanada 3).
    private static async Task<(Guid Id, JsonElement Item)> RequestedLongEnjoyedAsync(LeaveScene scene)
    {
        var response = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "Vacation", startDate = "2026-12-14", endDate = "2027-01-29" }, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var item = (await JsonOfAsync(response)).GetProperty("requests").EnumerateArray()
            .Single(request => request.GetProperty("type").GetString() == "Vacation");
        return (item.GetProperty("id").GetGuid(), item);
    }

    [Fact]
    public async Task ApprovingACompensationAfterTheEnjoyedOnesIs422AndStaysPending()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var compensationId = await RequestedAsync(scene, 11.25m);
        var (enjoyedId, enjoyed) = await RequestedLongEnjoyedAsync(scene);
        Assert.Equal(32, enjoyed.GetProperty("days").GetInt32());
        await OkAsync(await ApproveAsync(reviewer, scene, enjoyedId, "\"1\""));

        var response = await ApproveAsync(reviewer, scene, compensationId, "\"1\"");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        await ApiEvidence.WriteAsync(
            "PayrollCompensatedVacation_aprobar_sin_saldo_422.json", response.RequestMessage!, null, response);
        Assert.Equal("payroll.request.compensation_exceeds_half", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, compensationId);
        var vacation = Assert.Single(await VacationsOfAsync(scene));
        Assert.Equal("Enjoyed", vacation.GetProperty("kind").GetString());
        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.approved", enjoyedId.ToString()));
        Assert.Equal(0, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.approved", compensationId.ToString()));
    }

    [Fact]
    public async Task ApprovingYourOwnCompensationThatNoLongerFitsIs422SelfApprovalNotExceedsHalf()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var subjectId = scene.Employee.DefaultRequestHeaders.GetValues("X-Subject-Id").Single();
        using var ownReviewer = CreateClient(
            _fixture.Factory, subjectId, scene.Tenant.IdText, "payroll.request.own", Manage);
        var compensationId = await RequestedAsync(scene, 11.25m);
        var (enjoyedId, _) = await RequestedLongEnjoyedAsync(scene);
        await OkAsync(await ApproveAsync(reviewer, scene, enjoyedId, "\"1\""));

        var problem = await ProblemAsync(
            await ApproveAsync(ownReviewer, scene, compensationId, "\"1\""), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.request.self_approval", CodeOf(problem));
        await AssertStillPendingAsync(ownReviewer, scene, compensationId);
    }

    [Fact]
    public async Task ApprovingAnEnjoyedVacationOverTheBalanceStillWorks()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var (enjoyedId, enjoyed) = await RequestedLongEnjoyedAsync(scene);
        Assert.True(enjoyed.GetProperty("exceedsBalance").GetBoolean());

        var detail = await OkAsync(await ApproveAsync(reviewer, scene, enjoyedId, "\"1\""));

        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        Assert.Equal("Enjoyed", Assert.Single(await VacationsOfAsync(scene)).GetProperty("kind").GetString());
    }

    // El candado del empleado, tomado a mano con la misma clave que PayrollUnitOfWork.LockCompensationRequestsAsync, en su propia
    // conexión y transacción. Mientras la prueba lo tiene, una aprobación que gasta saldo tiene que esperar; si el handler no lo
    // pidiera, terminaría sin esperar y la prueba falla.
    private async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> HoldTheEmployeeLockAsync(LeaveScene scene)
    {
        var connectionString =
            _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(@namespace, hashtext(@key))", connection, transaction);
        command.Parameters.AddWithValue("namespace", AdvisoryLockNamespaces.PayrollCompensationRequest);
        command.Parameters.AddWithValue("key", $"{scene.Tenant.Id}:{scene.Setup.Company.Id}:{scene.EmployeeId}");
        await command.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    // La aprobación está en vuelo cuando algún backend espera ese candado; si termina antes, no lo pidió y la prueba lo dice.
    private async Task WaitUntilApprovalWaitsOnTheEmployeeLockAsync(Task pending)
    {
        var connectionString =
            _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var probe = new NpgsqlConnection(connectionString);
        await probe.OpenAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            Assert.False(pending.IsCompleted, "The approval finished without waiting for the employee lock.");
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND classid::bigint = @namespace", probe);
            command.Parameters.AddWithValue("namespace", (long)AdvisoryLockNamespaces.PayrollCompensationRequest);
            if ((long)(await command.ExecuteScalarAsync(Ct))! > 0)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("The approval never waited on the employee lock.");
    }

    [Fact]
    public async Task ApprovingACompensationWaitsForTheEmployeeLock()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestedAsync(scene, 11.25m);
        // Calentamiento: la primera petición arma el modelo de EF; sin esto la aprobación podría tardar por arranque en frío.
        await DetailAsync(reviewer, scene, requestId);
        var (connection, transaction) = await HoldTheEmployeeLockAsync(scene);
        await using var _c = connection;
        await using var _t = transaction;

        var approval = ApproveAsync(reviewer, scene, requestId, "\"1\"");

        await WaitUntilApprovalWaitsOnTheEmployeeLockAsync(approval);
        await transaction.RollbackAsync(Ct);
        var detail = await OkAsync(await approval);
        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        Assert.Equal("Compensated", Assert.Single(await VacationsOfAsync(scene)).GetProperty("kind").GetString());
    }

    [Fact]
    public async Task ApprovingAnEnjoyedVacationWaitsForTheEmployeeLock()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var response = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "Vacation", startDate = "2026-12-14", endDate = "2026-12-18" }, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var requestId = (await JsonOfAsync(response)).GetProperty("requests")[0].GetProperty("id").GetGuid();
        await DetailAsync(reviewer, scene, requestId);
        var (connection, transaction) = await HoldTheEmployeeLockAsync(scene);
        await using var _c = connection;
        await using var _t = transaction;

        var approval = ApproveAsync(reviewer, scene, requestId, "\"1\"");

        await WaitUntilApprovalWaitsOnTheEmployeeLockAsync(approval);
        await transaction.RollbackAsync(Ct);
        var detail = await OkAsync(await approval);
        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        Assert.Equal("Enjoyed", Assert.Single(await VacationsOfAsync(scene)).GetProperty("kind").GetString());
    }

    [Fact]
    public async Task ApprovingAnEnjoyedVacationStillRegistersItEnjoyed()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var response = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "Vacation", startDate = "2026-12-14", endDate = "2026-12-18" }, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var requestId = (await JsonOfAsync(response)).GetProperty("requests")[0].GetProperty("id").GetGuid();

        await OkAsync(await ApproveAsync(reviewer, scene, requestId, "\"1\""));

        var vacation = Assert.Single(await VacationsOfAsync(scene));
        Assert.Equal("Enjoyed", vacation.GetProperty("kind").GetString());
        Assert.Equal("2026-12-14", vacation.GetProperty("startDate").GetString());
        Assert.Equal(5, vacation.GetProperty("businessDays").GetInt32());
        Assert.Equal(JsonValueKind.Null, vacation.GetProperty("compensatedDays").ValueKind);
    }

    [Fact]
    public async Task AnnullingAnApprovedCompensationRemovesItAndRestoresTheBalance()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await RequestedAsync(scene, 11.25m);
        await OkAsync(await ApproveAsync(reviewer, scene, requestId, "\"1\""));
        var vacationId = Assert.Single(await VacationsOfAsync(scene)).GetProperty("id").GetGuid().ToString();

        var response = await PostAsync(reviewer, $"{RequestsUrl(scene)}/{requestId}/annul", "\"2\"");

        var detail = await OkAsync(response);
        await ApiEvidence.WriteAsync(
            "PayrollCompensatedVacation_anula.json", response.RequestMessage!, null, response);
        Assert.Equal("Annulled", detail.GetProperty("status").GetString());
        Assert.Equal(3, detail.GetProperty("version").GetInt64());
        Assert.Empty(await VacationsOfAsync(scene));
        var balance = BalanceOf(await MineAsync(scene), scene.Setup.Company.Id);
        Assert.Equal(0m, balance.GetProperty("takenDays").GetDecimal());
        Assert.Equal(22.5m, balance.GetProperty("availableDays").GetDecimal());
        Assert.Equal(11.25m, balance.GetProperty("compensableDays").GetDecimal());
        Assert.Equal(1, await CountAuditEntriesAsync(_fixture.Factory, "payroll.vacation.deleted", vacationId));
    }

    [Fact]
    public async Task ThePreviewOfACompensationIs422OnType()
    {
        using var scene = await NewSceneAsync();

        var response = await scene.Employee.PostAsJsonAsync(
            $"{scene.Url}/preview", new { type = "CompensatedVacation", startDate = (string?)null, endDate = (string?)null }, Ct);

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "type"), problem.ToString());
    }
}
