using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Las solicitudes de vacaciones del empleado por HTTP (spec 2026-12-14). El reloj queda el 2026-12-13 (domingo, 10:00 en Bogotá),
/// la empleada descansa sábado y domingo y los festivos son los de Colombia 2026: del 14 al 18 de diciembre son 5 días hábiles.
/// </summary>
public sealed class PayrollLeaveRequestsApiTests : IClassFixture<PayrollApiFixture>
{
    private static readonly DateTimeOffset ThirteenthOfDecember = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);

    private const string Manage = "payroll.request.manage";

    private const string Own = "payroll.request.own";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollLeaveRequestsApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private sealed record Scene(PayrollTenant Tenant, SeededSetup Setup, Guid EmployeeId, Guid ContractId, HttpClient Employee)
        : IDisposable
    {
        public string Url => $"{Tenant.Url}/my/requests";

        public void Dispose()
        {
            Employee.Dispose();
            Tenant.Dispose();
        }
    }

    // Una empleada vinculada a su membresía, contratada en la compañía del setup.
    private async Task<Scene> NewSceneAsync(string startDate = "2025-06-13", string contractType = "Employee")
    {
        var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        _fixture.Clock.UtcNow = ThirteenthOfDecember;
        var linked = await HireLinkedAsync(
            tenant,
            HireBody(setup, contractType: contractType, startDate: startDate, restDays: ["Saturday", "Sunday"]));
        return new Scene(
            tenant, setup, linked.EmployeeId, linked.ContractId, ClientOf(tenant, linked.SubjectId));
    }

    private HttpClient ClientOf(PayrollTenant tenant, string subjectId) =>
        CreateClient(_fixture.Factory, subjectId, tenant.IdText, Own);

    // Cierra el contrato en la compañía del setup el 2025-06-12 y reincorpora a la empleada en otra el día siguiente.
    private static async Task<SeededCompany> MoveToASecondCompanyAsync(Scene scene)
    {
        var second = await SeedSecondCompanyAsync(scene.Tenant);
        var employeeUrl = $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}";
        var terminated = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{employeeUrl}/contracts/{scene.ContractId}/terminate",
            new { reason = "Resignation", date = "2025-06-12", notes = (string?)null },
            Ct);
        Assert.True(terminated.StatusCode == HttpStatusCode.OK, await BodyAsync(terminated));
        var back = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{employeeUrl}/reincorporate",
            HireBody(scene.Setup, companyId: second.Company.Id, startDate: "2025-06-13", workplaceId: second.WorkplaceId)["contract"],
            Ct);
        Assert.True(back.IsSuccessStatusCode, await BodyAsync(back));
        return second;
    }

    private static object Request(
        string? startDate, string? endDate, Guid? companyId = null, string? notes = null, string? type = "Vacation") =>
        new { type, companyId, startDate, endDate, notes };

    private static Task<HttpResponseMessage> RequestAsync(Scene scene, object body) =>
        scene.Employee.PostAsJsonAsync(scene.Url, body, Ct);

    private static object Preview(string startDate, string endDate, Guid? companyId = null) =>
        new { type = "Vacation", companyId, startDate, endDate };

    private static Task<HttpResponseMessage> PreviewAsync(Scene scene, object body) =>
        scene.Employee.PostAsJsonAsync($"{scene.Url}/preview", body, Ct);

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> AcceptedRequestAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        return await JsonOfAsync(response);
    }

    private static JsonElement OnlyRequest(JsonElement mine) => Assert.Single(mine.GetProperty("requests").EnumerateArray());

    private static JsonElement BalanceOf(JsonElement mine, Guid companyId) =>
        Assert.Single(
            mine.GetProperty("balances").EnumerateArray(), item => item.GetProperty("companyId").GetGuid() == companyId);

    [Fact]
    public async Task ARequestStaysPendingAndRegistersNoVacation()
    {
        using var scene = await NewSceneAsync();
        var companyId = scene.Setup.Company.Id;
        var request = Request("2026-12-14", "2026-12-18", notes: "Viaje familiar");

        var response = await RequestAsync(scene, request);

        var mine = await AcceptedRequestAsync(response);
        await ApiEvidence.WriteAsync(
            "PayrollLeaveRequests_pide_vacaciones_queda_pendiente.json", response.RequestMessage!, request, response);
        Assert.Equal($"/api/v1/tenants/{scene.Tenant.IdText}/payroll/my/requests", response.Headers.Location!.OriginalString);
        Assert.Equal(scene.EmployeeId, mine.GetProperty("employeeId").GetGuid());
        var created = OnlyRequest(mine);
        Assert.Equal("Vacation", created.GetProperty("type").GetString());
        Assert.Equal("Pending", created.GetProperty("status").GetString());
        Assert.Equal(companyId, created.GetProperty("companyId").GetGuid());
        Assert.Equal("Comercializadora QEP S.A.S.", created.GetProperty("companyName").GetString());
        Assert.Equal("2026-12-14", created.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-18", created.GetProperty("endDate").GetString());
        Assert.Equal(5, created.GetProperty("days").GetInt32());
        Assert.Equal("Viaje familiar", created.GetProperty("notes").GetString());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("rejectionReason").ValueKind);
        Assert.False(created.GetProperty("hasAttachment").GetBoolean());
        Assert.False(created.GetProperty("exceedsBalance").GetBoolean());
        Assert.Equal(1, created.GetProperty("version").GetInt64());
        Assert.True(created.GetProperty("can").GetProperty("cancel").GetBoolean());
        var balance = BalanceOf(mine, companyId);
        Assert.Equal(5m, balance.GetProperty("pendingDays").GetDecimal());
        Assert.Equal(0m, balance.GetProperty("takenDays").GetDecimal());
        Assert.Equal(22.5m, balance.GetProperty("availableDays").GetDecimal());

        var vacations = await OkAsync(await scene.Tenant.Payroll.GetAsync(
            $"{scene.Tenant.Url}/companies/{companyId}/employees/{scene.EmployeeId}/vacations", Ct));
        Assert.Empty(vacations.EnumerateArray());
        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.created", created.GetProperty("id").GetGuid().ToString()));
    }

    [Fact]
    public async Task TheListShowsTheLatestStartFirst()
    {
        using var scene = await NewSceneAsync();
        await AcceptedRequestAsync(await RequestAsync(scene, Request("2026-12-14", "2026-12-15")));
        await AcceptedRequestAsync(await RequestAsync(scene, Request("2026-12-21", "2026-12-22")));
        await AcceptedRequestAsync(await RequestAsync(scene, Request("2026-12-16", "2026-12-17")));

        var mine = await OkAsync(await scene.Employee.GetAsync(scene.Url, Ct));

        Assert.Equal(
            ["2026-12-21", "2026-12-16", "2026-12-14"],
            mine.GetProperty("requests").EnumerateArray().Select(item => item.GetProperty("startDate").GetString()));
        Assert.Equal(6m, BalanceOf(mine, scene.Setup.Company.Id).GetProperty("pendingDays").GetDecimal());
    }

    [Fact]
    public async Task RequestingMoreDaysThanTheBalanceIsAcceptedAndMarked()
    {
        using var scene = await NewSceneAsync(startDate: "2026-06-13");
        var request = Request("2026-12-14", "2026-12-24");

        var response = await RequestAsync(scene, request);

        var mine = await AcceptedRequestAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveRequests_supera_el_saldo.json", response.RequestMessage!, request, response);
        var created = OnlyRequest(mine);
        Assert.Equal(9, created.GetProperty("days").GetInt32());
        Assert.True(created.GetProperty("exceedsBalance").GetBoolean());
        Assert.Equal("Pending", created.GetProperty("status").GetString());
        var balance = BalanceOf(mine, scene.Setup.Company.Id);
        Assert.Equal(7.5m, balance.GetProperty("availableDays").GetDecimal());
        Assert.Equal(9m, balance.GetProperty("pendingDays").GetDecimal());
    }

    [Fact]
    public async Task WithContractsInTwoCompaniesTheCompanyIsRequired()
    {
        using var scene = await NewSceneAsync(startDate: "2024-01-01");
        var second = await MoveToASecondCompanyAsync(scene);
        var withoutCompany = Request("2026-12-14", "2026-12-18");

        var response = await RequestAsync(scene, withoutCompany);

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        await ApiEvidence.WriteAsync(
            "PayrollLeaveRequests_dos_companias_exige_compania.json", response.RequestMessage!, withoutCompany, response);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "companyId"), problem.GetRawText());

        var mine = await AcceptedRequestAsync(
            await RequestAsync(scene, Request("2026-12-14", "2026-12-18", second.Company.Id)));
        Assert.Equal(second.Company.Id, OnlyRequest(mine).GetProperty("companyId").GetGuid());
        Assert.Equal(5m, BalanceOf(mine, second.Company.Id).GetProperty("pendingDays").GetDecimal());
        Assert.Equal(0m, BalanceOf(mine, scene.Setup.Company.Id).GetProperty("pendingDays").GetDecimal());

        var terminated = await ProblemAsync(
            await RequestAsync(scene, Request("2026-12-21", "2026-12-22", scene.Setup.Company.Id)),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("payroll.vacation.outside_contract", CodeOf(terminated));
    }

    [Fact]
    public async Task ACompanyWithoutContractIs422OnCompanyId()
    {
        using var scene = await NewSceneAsync();
        var second = await SeedSecondCompanyAsync(scene.Tenant);

        var problem = await ProblemAsync(
            await RequestAsync(scene, Request("2026-12-14", "2026-12-18", second.Company.Id)),
            HttpStatusCode.UnprocessableEntity);

        Assert.True(HasError(problem, "companyId"), problem.GetRawText());
    }

    [Fact]
    public async Task AContractorCannotRequestVacations()
    {
        using var scene = await NewSceneAsync(contractType: "Contractor");

        var problem = await ProblemAsync(
            await RequestAsync(scene, Request("2026-12-14", "2026-12-18")), HttpStatusCode.UnprocessableEntity);

        Assert.True(HasError(problem, "companyId"), problem.GetRawText());
    }

    [Fact]
    public async Task AStartBeforeTodayIs422OnStartDate()
    {
        using var scene = await NewSceneAsync();

        var problem = await ProblemAsync(
            await RequestAsync(scene, Request("2026-12-11", "2026-12-15")), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "startDate"), problem.GetRawText());
    }

    [Fact]
    public async Task AStartOnARestDayIs422()
    {
        using var scene = await NewSceneAsync();

        var problem = await ProblemAsync(
            await RequestAsync(scene, Request("2026-12-19", "2026-12-23")), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.vacation.starts_on_rest_day", CodeOf(problem));
    }

    [Fact]
    public async Task AnInactiveCompanyIs422CompanyInactive()
    {
        using var scene = await NewSceneAsync();
        await DeactivateCompanyAsync(scene.Tenant.Admin, scene.Tenant.Id, scene.Setup.Company.Id);

        var problem = await ProblemAsync(
            await RequestAsync(scene, Request("2026-12-14", "2026-12-18")), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.company.inactive", CodeOf(problem));
    }

    [Fact]
    public async Task OverlappingARegisteredVacationIs409()
    {
        using var scene = await NewSceneAsync();
        var companyUrl = $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}";
        // Registrar vacaciones por la API de nómina exige la quincena abierta.
        var ensured = await scene.Tenant.Payroll.PostAsync($"{companyUrl}/periods/ensure-current", null, Ct);
        Assert.True(ensured.StatusCode == HttpStatusCode.OK, await BodyAsync(ensured));
        await CreatedAsync(
            scene.Tenant.Payroll,
            $"{companyUrl}/employees/{scene.EmployeeId}/vacations",
            new { origin = "Qep", startDate = "2026-12-14", endDate = "2026-12-18" });

        var problem = await ProblemAsync(
            await RequestAsync(scene, Request("2026-12-16", "2026-12-17")), HttpStatusCode.Conflict);

        Assert.Equal("payroll.vacation.overlap", CodeOf(problem));
    }

    [Fact]
    public async Task OverlappingAPendingRequestIs409()
    {
        using var scene = await NewSceneAsync();
        await AcceptedRequestAsync(await RequestAsync(scene, Request("2026-12-14", "2026-12-18")));

        var problem = await ProblemAsync(
            await RequestAsync(scene, Request("2026-12-18", "2026-12-22")), HttpStatusCode.Conflict);

        Assert.Equal("payroll.vacation.overlap", CodeOf(problem));
    }

    [Theory]
    [InlineData(null, "2026-12-14", "2026-12-18", 0, "type")]
    [InlineData("Illness", "2026-12-14", "2026-12-18", 0, "type")]
    [InlineData("vacation", "2026-12-14", "2026-12-18", 0, "type")]
    [InlineData("Vacation", null, "2026-12-18", 0, "startDate")]
    [InlineData("Vacation", "2026-12-14", null, 0, "endDate")]
    [InlineData("Vacation", "2026-12-18", "2026-12-14", 0, "endDate")]
    [InlineData("Vacation", "2026-12-14", "2027-12-15", 0, "endDate")]
    [InlineData("Vacation", "2026-12-14", "2026-12-18", 501, "notes")]
    public async Task AnInvalidBodyIs422WithEachField(string? type, string? startDate, string? endDate, int notes, string field)
    {
        using var scene = await NewSceneAsync();
        var request = Request(startDate, endDate, notes: notes == 0 ? null : new string('a', notes), type: type);

        var problem = await ProblemAsync(await RequestAsync(scene, request), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, field), problem.GetRawText());
    }

    [Fact]
    public async Task ThePreviewGivesBusinessDaysReturnDateAndAvailable()
    {
        using var scene = await NewSceneAsync();
        var request = Preview("2026-12-14", "2026-12-18");

        var response = await PreviewAsync(scene, request);

        var preview = await OkAsync(response);
        await ApiEvidence.WriteAsync(
            "PayrollLeaveRequests_preview_dias_y_regreso.json", response.RequestMessage!, request, response);
        Assert.Equal(scene.Setup.Company.Id, preview.GetProperty("companyId").GetGuid());
        Assert.Equal(5, preview.GetProperty("businessDays").GetInt32());
        Assert.Equal("2026-12-21", preview.GetProperty("returnDate").GetString());
        Assert.Equal(22.5m, preview.GetProperty("availableDays").GetDecimal());
        Assert.Equal(0m, preview.GetProperty("pendingDays").GetDecimal());
        Assert.False(preview.GetProperty("exceedsBalance").GetBoolean());

        var mine = await OkAsync(await scene.Employee.GetAsync(scene.Url, Ct));
        Assert.Empty(mine.GetProperty("requests").EnumerateArray());
    }

    [Fact]
    public async Task ThePreviewWarnsWhenTheDaysExceedTheBalance()
    {
        using var scene = await NewSceneAsync(startDate: "2026-06-13");

        var preview = await OkAsync(await PreviewAsync(scene, Preview("2026-12-14", "2026-12-24")));

        Assert.Equal(9, preview.GetProperty("businessDays").GetInt32());
        Assert.Equal("2026-12-28", preview.GetProperty("returnDate").GetString());
        Assert.Equal(7.5m, preview.GetProperty("availableDays").GetDecimal());
        Assert.True(preview.GetProperty("exceedsBalance").GetBoolean());
    }

    [Fact]
    public async Task ThePreviewCountsOtherPendingRequests()
    {
        using var scene = await NewSceneAsync();
        await AcceptedRequestAsync(await RequestAsync(scene, Request("2026-12-14", "2026-12-18")));

        var preview = await OkAsync(await PreviewAsync(scene, Preview("2026-12-21", "2026-12-28")));

        Assert.Equal(5, preview.GetProperty("businessDays").GetInt32());
        Assert.Equal(5m, preview.GetProperty("pendingDays").GetDecimal());
        Assert.Equal(22.5m, preview.GetProperty("availableDays").GetDecimal());
    }

    [Fact]
    public async Task ThePreviewRequiresTheCompanyWithTwoCompanies()
    {
        using var scene = await NewSceneAsync(startDate: "2024-01-01");
        await MoveToASecondCompanyAsync(scene);

        var problem = await ProblemAsync(
            await PreviewAsync(scene, Preview("2026-12-14", "2026-12-18")), HttpStatusCode.UnprocessableEntity);

        Assert.True(HasError(problem, "companyId"), problem.GetRawText());
    }

    [Fact]
    public async Task ThePreviewOfARestDayIs422()
    {
        using var scene = await NewSceneAsync();

        var problem = await ProblemAsync(
            await PreviewAsync(scene, Preview("2026-12-19", "2026-12-23")), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.vacation.starts_on_rest_day", CodeOf(problem));
    }

    [Fact]
    public async Task ThePreviewOfAnInvalidBodyIs422WithEachField()
    {
        using var scene = await NewSceneAsync();

        var problem = await ProblemAsync(
            await PreviewAsync(scene, new { type = "Illness", startDate = (string?)null, endDate = (string?)null }),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "type"), problem.GetRawText());
        Assert.True(HasError(problem, "startDate"), problem.GetRawText());
        Assert.True(HasError(problem, "endDate"), problem.GetRawText());
    }

    // Pide del 14 al 18 y devuelve el id de la solicitud.
    private static async Task<Guid> PendingRequestAsync(Scene scene)
    {
        var mine = await AcceptedRequestAsync(await RequestAsync(scene, Request("2026-12-14", "2026-12-18")));
        return OnlyRequest(mine).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> CancelAsync(Scene scene, Guid requestId, string? ifMatch, HttpClient? client = null) =>
        PostAsync(client ?? scene.Employee, $"{scene.Url}/{requestId}/cancel", ifMatch);

    [Fact]
    public async Task CancellingAPendingRequestCancelsIt()
    {
        using var scene = await NewSceneAsync();
        var requestId = await PendingRequestAsync(scene);

        var response = await CancelAsync(scene, requestId, "\"1\"");

        var mine = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveRequests_cancela_pendiente.json", response.RequestMessage!, null, response);
        var cancelled = OnlyRequest(mine);
        Assert.Equal(requestId, cancelled.GetProperty("id").GetGuid());
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.Equal(2, cancelled.GetProperty("version").GetInt64());
        Assert.False(cancelled.GetProperty("can").GetProperty("cancel").GetBoolean());
        Assert.Equal(0m, BalanceOf(mine, scene.Setup.Company.Id).GetProperty("pendingDays").GetDecimal());
        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.cancelled", requestId.ToString()));
    }

    [Fact]
    public async Task CancellingARequestThatIsNotPendingIs422()
    {
        using var scene = await NewSceneAsync();
        var requestId = await PendingRequestAsync(scene);
        await OkAsync(await CancelAsync(scene, requestId, "\"1\""));

        var response = await CancelAsync(scene, requestId, "\"2\"");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        await ApiEvidence.WriteAsync(
            "PayrollLeaveRequests_cancelar_no_pendiente_422.json", response.RequestMessage!, null, response);
        Assert.Equal("payroll.request.not_pending", CodeOf(problem));
    }

    [Fact]
    public async Task TheEmployeeOnlySeesAndCancelsTheirOwn()
    {
        using var scene = await NewSceneAsync();
        var requestId = await PendingRequestAsync(scene);
        var other = await HireLinkedAsync(
            scene.Tenant,
            HireBody(scene.Setup, documentNumber: "2020304050", restDays: ["Saturday", "Sunday"]),
            "otra");
        using var otherClient = ClientOf(scene.Tenant, other.SubjectId);

        var seen = await OkAsync(await otherClient.GetAsync(scene.Url, Ct));
        var response = await CancelAsync(scene, requestId, "\"1\"", otherClient);

        Assert.Empty(seen.GetProperty("requests").EnumerateArray());
        var problem = await ProblemAsync(response, HttpStatusCode.NotFound);
        await ApiEvidence.WriteAsync("PayrollLeaveRequests_cancelar_ajena_404.json", response.RequestMessage!, null, response);
        Assert.Equal("payroll.request.not_found", CodeOf(problem));
        var mine = await OkAsync(await scene.Employee.GetAsync(scene.Url, Ct));
        Assert.Equal("Pending", OnlyRequest(mine).GetProperty("status").GetString());
    }

    [Fact]
    public async Task AnUnknownRequestIs404NotFound()
    {
        using var scene = await NewSceneAsync();

        var problem = await ProblemAsync(
            await CancelAsync(scene, Guid.CreateVersion7(), "\"1\""), HttpStatusCode.NotFound);

        Assert.Equal("payroll.request.not_found", CodeOf(problem));
    }

    // La solicitud de otro tenant pedida por la ruta del propio responde como un id inventado, y la ruta ajena es 403.
    [Fact]
    public async Task ARequestOfAnotherTenantCannotBeReached()
    {
        using var scene = await NewSceneAsync();
        using var other = await NewSceneAsync();
        var requestId = await PendingRequestAsync(other);

        var problem = await ProblemAsync(await CancelAsync(scene, requestId, "\"1\""), HttpStatusCode.NotFound);
        var foreignRoute = await CancelAsync(other, requestId, "\"1\"", scene.Employee);

        Assert.Equal("payroll.request.not_found", CodeOf(problem));
        Assert.Equal(HttpStatusCode.Forbidden, foreignRoute.StatusCode);
    }

    [Fact]
    public async Task ACancelledRequestFreesItsDays()
    {
        using var scene = await NewSceneAsync();
        var requestId = await PendingRequestAsync(scene);
        await OkAsync(await CancelAsync(scene, requestId, "\"1\""));

        var mine = await AcceptedRequestAsync(await RequestAsync(scene, Request("2026-12-14", "2026-12-18")));

        Assert.Equal(
            ["Cancelled", "Pending"],
            mine.GetProperty("requests").EnumerateArray()
                .Select(item => item.GetProperty("status").GetString()!)
                .Order(StringComparer.Ordinal));
        Assert.Equal(5m, BalanceOf(mine, scene.Setup.Company.Id).GetProperty("pendingDays").GetDecimal());
    }

    [Fact]
    public async Task AStaleIfMatchIs412()
    {
        using var scene = await NewSceneAsync();
        var requestId = await PendingRequestAsync(scene);

        var problem = await ProblemAsync(await CancelAsync(scene, requestId, "\"7\""), HttpStatusCode.PreconditionFailed);

        Assert.Equal("concurrency.conflict", CodeOf(problem));
    }

    [Fact]
    public async Task WithoutIfMatchIs428()
    {
        using var scene = await NewSceneAsync();
        var requestId = await PendingRequestAsync(scene);

        var problem = await ProblemAsync(await CancelAsync(scene, requestId, null), HttpStatusCode.PreconditionRequired);

        Assert.Equal("precondition.if_match_required", CodeOf(problem));
    }

    [Fact]
    public async Task CancellingWithoutRequestOwnIs403()
    {
        using var scene = await NewSceneAsync();
        var requestId = await PendingRequestAsync(scene);
        using var client = scene.Tenant.Client(Manage);

        var response = await CancelAsync(scene, requestId, "\"1\"", client);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task WithoutALinkedFileIs404EmployeeNotLinked()
    {
        using var scene = await NewSceneAsync();
        var (_, subjectId) = await SeedEmployeeMemberAsync(_fixture, scene.Tenant, "sin-ficha");
        using var member = ClientOf(scene.Tenant, subjectId);

        var request = await ProblemAsync(
            await member.PostAsJsonAsync(scene.Url, Request("2026-12-14", "2026-12-18"), Ct), HttpStatusCode.NotFound);
        var preview = await ProblemAsync(
            await member.PostAsJsonAsync($"{scene.Url}/preview", Preview("2026-12-14", "2026-12-18"), Ct),
            HttpStatusCode.NotFound);
        var cancel = await ProblemAsync(
            await CancelAsync(scene, Guid.CreateVersion7(), "\"1\"", member), HttpStatusCode.NotFound);

        Assert.Equal("payroll.request.employee_not_linked", CodeOf(request));
        Assert.Equal("payroll.request.employee_not_linked", CodeOf(preview));
        Assert.Equal("payroll.request.employee_not_linked", CodeOf(cancel));
    }

    [Fact]
    public async Task WithoutRequestOwnIs403()
    {
        using var scene = await NewSceneAsync();
        using var client = scene.Tenant.Client(Manage);

        var response = await client.PostAsJsonAsync(scene.Url, Request("2026-12-14", "2026-12-18"), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task WithPayrollOffIs403()
    {
        using var tenant = await NewTenantAsync(_fixture, TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Payroll));
        using var client = tenant.Client(Own);

        var response = await client.PostAsJsonAsync($"{tenant.Url}/my/requests", Request("2026-12-14", "2026-12-18"), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
