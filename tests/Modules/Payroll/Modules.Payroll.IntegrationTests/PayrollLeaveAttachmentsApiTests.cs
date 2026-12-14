using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Incapacidades y licencias con Soporte por HTTP (spec 2026-12-14). El reloj queda el 2026-12-13 (domingo, 10:00 en Bogotá): del
/// 14 al 16 de diciembre son 3 días calendario; del 9 al 11, 3; del 7 al 11, 5.
/// </summary>
public sealed class PayrollLeaveAttachmentsApiTests : IClassFixture<PayrollApiFixture>
{
    private const string Manage = "payroll.request.manage";

    private const string Own = "payroll.request.own";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollLeaveAttachmentsApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private Task<LeaveScene> NewSceneAsync() => NewLeaveSceneAsync(_fixture);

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

    private static object UploadBody(string fileName, string mimeType) => new { fileName, mimeType, sizeBytes = 182_044 };

    private static Task<HttpResponseMessage> UploadSessionAsync(HttpClient client, LeaveScene scene, object body) =>
        client.PostAsJsonAsync($"{scene.Url}/upload-session", body, Ct);

    private IEnumerable<(Guid TenantId, Guid EmployeeId, string FileName, string MimeType, long SizeBytes)> OpensOf(
        LeaveScene scene) => _fixture.Attachments.Opens.Where(open => open.TenantId == scene.Tenant.Id);

    private Guid SeedFile(
        LeaveScene scene, string fileName = "incapacidad-eps.pdf", Guid? employeeId = null, DateTimeOffset? uploadedAt = null,
        LeaveAttachmentState state = LeaveAttachmentState.Available) =>
        _fixture.Attachments.Seed(
            scene.Tenant.Id, employeeId ?? scene.EmployeeId, uploadedAt ?? ThirteenthOfDecember, fileName, state);

    private static object ReportBody(
        string type, string startDate, string endDate, Guid? fileId = null, bool isExtension = false, string? notes = null) =>
        new { type, startDate, endDate, isExtension, fileId, notes };

    private static Task<HttpResponseMessage> ReportAsync(LeaveScene scene, object body) =>
        scene.Employee.PostAsJsonAsync(scene.Url, body, Ct);

    private static async Task<JsonElement> CreatedMineAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> MineAsync(LeaveScene scene) =>
        await OkAsync(await scene.Employee.GetAsync(scene.Url, Ct));

    private static List<JsonElement> RequestsOf(JsonElement mine) => mine.GetProperty("requests").EnumerateArray().ToList();

    private static decimal PendingDaysOf(JsonElement mine) =>
        Assert.Single(mine.GetProperty("balances").EnumerateArray()).GetProperty("pendingDays").GetDecimal();

    private static string AbsencesUrl(LeaveScene scene) =>
        $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/absences";

    private static async Task<List<JsonElement>> AbsencesOfAsync(LeaveScene scene) =>
        (await OkAsync(await scene.Tenant.Payroll.GetAsync(AbsencesUrl(scene), Ct))).EnumerateArray().ToList();

    // RRHH registra por su ruta y devuelve el id de la ausencia nueva.
    private static async Task<Guid> RegisterHrAbsenceAsync(
        LeaveScene scene, string type, string startDate, string endDate, Guid? extensionOf = null)
    {
        var created = await CreatedAsync(
            scene.Tenant.Payroll, AbsencesUrl(scene), new { type, startDate, endDate, extensionOf });
        return created.EnumerateArray()
            .Single(item => item.GetProperty("startDate").GetString() == startDate)
            .GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task ReportingAnIllnessWithItsAttachmentCreatesAPendingRequest()
    {
        using var scene = await NewSceneAsync();
        var fileId = SeedFile(scene);
        var body = ReportBody("GeneralIllness", "2026-12-14", "2026-12-16", fileId);

        var response = await ReportAsync(scene, body);

        var mine = await CreatedMineAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveAttachments_reporta_incapacidad.json", response.RequestMessage!, body, response);
        var created = Assert.Single(RequestsOf(mine));
        Assert.Equal("GeneralIllness", created.GetProperty("type").GetString());
        Assert.Equal("Pending", created.GetProperty("status").GetString());
        Assert.Equal(3, created.GetProperty("days").GetInt32());
        Assert.True(created.GetProperty("hasAttachment").GetBoolean());
        Assert.Equal("incapacidad-eps.pdf", created.GetProperty("attachmentFileName").GetString());
        Assert.False(created.GetProperty("isExtension").GetBoolean());
        Assert.False(created.GetProperty("exceedsBalance").GetBoolean());
        Assert.Equal(1, created.GetProperty("version").GetInt64());
        Assert.Equal(0m, PendingDaysOf(mine));
        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.created", created.GetProperty("id").GetGuid().ToString()));
    }

    [Fact]
    public async Task APendingIllnessDoesNotCountAsPendingVacation()
    {
        using var scene = await NewSceneAsync();
        await CreatedMineAsync(await ReportAsync(scene, ReportBody("Vacation", "2026-12-21", "2026-12-22")));

        var mine = await CreatedMineAsync(
            await ReportAsync(scene, ReportBody("GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene))));

        Assert.Equal(2, RequestsOf(mine).Count);
        Assert.Equal(2m, PendingDaysOf(mine));
    }

    [Theory]
    [InlineData("GeneralIllness")]
    [InlineData("WorkAccident")]
    [InlineData("Maternity")]
    [InlineData("Paternity")]
    public async Task AnIllnessWithoutAttachmentIs422AttachmentRequired(string type)
    {
        using var scene = await NewSceneAsync();
        var body = ReportBody(type, "2026-12-14", "2026-12-16");

        var response = await ReportAsync(scene, body);

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        if (type == "GeneralIllness")
        {
            await ApiEvidence.WriteAsync(
                "PayrollLeaveAttachments_incapacidad_sin_soporte_422.json", response.RequestMessage!, body, response);
        }

        Assert.Equal("payroll.request.attachment_required", CodeOf(problem));
        Assert.True(HasError(problem, "fileId"), problem.GetRawText());
        Assert.Empty(RequestsOf(await MineAsync(scene)));
    }

    [Theory]
    [InlineData("PaidLeave")]
    [InlineData("UnpaidLeave")]
    public async Task ALeaveWithoutAttachmentIsAccepted(string type)
    {
        using var scene = await NewSceneAsync();
        var body = ReportBody(type, "2027-01-11", "2027-01-12");

        var response = await ReportAsync(scene, body);

        var mine = await CreatedMineAsync(response);
        if (type == "PaidLeave")
        {
            await ApiEvidence.WriteAsync(
                "PayrollLeaveAttachments_licencia_sin_soporte.json", response.RequestMessage!, body, response);
        }

        var created = Assert.Single(RequestsOf(mine));
        Assert.Equal(type, created.GetProperty("type").GetString());
        Assert.Equal(2, created.GetProperty("days").GetInt32());
        Assert.False(created.GetProperty("hasAttachment").GetBoolean());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("attachmentFileName").ValueKind);
    }

    [Fact]
    public async Task APaidLeaveWithAnImageAttachmentKeepsIt()
    {
        using var scene = await NewSceneAsync();
        var fileId = SeedFile(scene, "licencia.jpg");

        var mine = await CreatedMineAsync(
            await ReportAsync(scene, ReportBody("PaidLeave", "2026-12-14", "2026-12-14", fileId)));

        var created = Assert.Single(RequestsOf(mine));
        Assert.True(created.GetProperty("hasAttachment").GetBoolean());
        Assert.Equal("licencia.jpg", created.GetProperty("attachmentFileName").GetString());
    }

    [Fact]
    public async Task AnIllnessCanStartBeforeToday()
    {
        using var scene = await NewSceneAsync();
        var fileId = SeedFile(scene);

        var mine = await CreatedMineAsync(
            await ReportAsync(scene, ReportBody("GeneralIllness", "2026-12-09", "2026-12-11", fileId)));

        var created = Assert.Single(RequestsOf(mine));
        Assert.Equal("2026-12-09", created.GetProperty("startDate").GetString());
        Assert.Equal(3, created.GetProperty("days").GetInt32());
    }

    private static async Task AssertFileIdIsRejectedAsync(LeaveScene scene, Guid fileId)
    {
        var problem = await ProblemAsync(
            await ReportAsync(scene, ReportBody("GeneralIllness", "2026-12-14", "2026-12-16", fileId)),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "fileId"), problem.GetRawText());
        Assert.Empty(RequestsOf(await MineAsync(scene)));
    }

    [Fact]
    public async Task AnAttachmentOfAnotherEmployeeIs422OnFileId()
    {
        using var scene = await NewSceneAsync();

        await AssertFileIdIsRejectedAsync(scene, SeedFile(scene, employeeId: Guid.CreateVersion7()));
    }

    [Fact]
    public async Task ARejectedAttachmentIs422OnFileId()
    {
        using var scene = await NewSceneAsync();

        await AssertFileIdIsRejectedAsync(scene, SeedFile(scene, state: LeaveAttachmentState.Rejected));
    }

    [Fact]
    public async Task AnAttachmentUploadedMoreThanTwelveHoursAgoIs422OnFileId()
    {
        using var scene = await NewSceneAsync();

        await AssertFileIdIsRejectedAsync(scene, SeedFile(scene, uploadedAt: ThirteenthOfDecember.AddHours(-13)));
    }

    [Fact]
    public async Task AnIllnessOverARegisteredAbsenceIs409()
    {
        using var scene = await NewSceneAsync();
        await RegisterHrAbsenceAsync(scene, "PaidLeave", "2026-12-15", "2026-12-15");

        var problem = await ProblemAsync(
            await ReportAsync(scene, ReportBody("GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene))),
            HttpStatusCode.Conflict);

        Assert.Equal("payroll.absence.overlap", CodeOf(problem));
        Assert.Empty(RequestsOf(await MineAsync(scene)));
    }

    [Fact]
    public async Task AnIllnessOverAPendingRequestIs409()
    {
        using var scene = await NewSceneAsync();
        await CreatedMineAsync(await ReportAsync(scene, ReportBody("PaidLeave", "2026-12-15", "2026-12-15")));

        var problem = await ProblemAsync(
            await ReportAsync(scene, ReportBody("GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene))),
            HttpStatusCode.Conflict);

        Assert.Equal("payroll.absence.overlap", CodeOf(problem));
        Assert.Single(RequestsOf(await MineAsync(scene)));
    }

    [Fact]
    public async Task AnIllnessOutsideTheContractIs422()
    {
        using var scene = await NewSceneAsync();

        var problem = await ProblemAsync(
            await ReportAsync(scene, ReportBody("GeneralIllness", "2024-12-14", "2024-12-16", SeedFile(scene))),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.absence.outside_contract", CodeOf(problem));
        Assert.Empty(RequestsOf(await MineAsync(scene)));
    }

    [Fact]
    public async Task AnExtensionOfAPaidLeaveIs422OnIsExtension()
    {
        using var scene = await NewSceneAsync();

        var problem = await ProblemAsync(
            await ReportAsync(scene, ReportBody("PaidLeave", "2026-12-14", "2026-12-14", isExtension: true)),
            HttpStatusCode.UnprocessableEntity);

        Assert.True(HasError(problem, "isExtension"), problem.GetRawText());
        Assert.Empty(RequestsOf(await MineAsync(scene)));
    }

    // Reporta por la API y devuelve el id de la solicitud nueva.
    private static async Task<Guid> ReportedAsync(
        LeaveScene scene, string type, string startDate, string endDate, Guid? fileId = null, bool isExtension = false,
        string? notes = null)
    {
        var mine = await CreatedMineAsync(
            await ReportAsync(scene, ReportBody(type, startDate, endDate, fileId, isExtension, notes)));
        return RequestsOf(mine)
            .Single(item => item.GetProperty("startDate").GetString() == startDate
                && item.GetProperty("status").GetString() == "Pending")
            .GetProperty("id").GetGuid();
    }

    private static HttpClient Reviewer(LeaveScene scene) => scene.Tenant.Client(Manage);

    private static string ReviewUrl(LeaveScene scene, Guid requestId) => $"{scene.Tenant.Url}/requests/{requestId}";

    private static string OwnAttachmentUrl(LeaveScene scene, Guid requestId) => $"{scene.Url}/{requestId}/attachment";

    [Fact]
    public async Task TheOwnerDownloadsTheAttachment()
    {
        using var scene = await NewSceneAsync();
        var fileId = SeedFile(scene);
        var requestId = await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", fileId);

        var response = await scene.Employee.GetAsync(OwnAttachmentUrl(scene, requestId), Ct);

        var download = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveAttachments_descarga_empleado.json", response.RequestMessage!, null, response);
        Assert.Equal($"https://files.test/{fileId}", download.GetProperty("url").GetString());
    }

    [Fact]
    public async Task TheReviewerDownloadsTheAttachment()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var fileId = SeedFile(scene);
        var requestId = await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", fileId);

        var response = await reviewer.GetAsync($"{ReviewUrl(scene, requestId)}/attachment", Ct);

        var download = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveAttachments_descarga_revisor.json", response.RequestMessage!, null, response);
        Assert.Equal($"https://files.test/{fileId}", download.GetProperty("url").GetString());
    }

    [Fact]
    public async Task AnotherEmployeeCannotDownloadIt()
    {
        using var scene = await NewSceneAsync();
        var requestId = await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene));
        var other = await HireLinkedAsync(
            scene.Tenant,
            HireBody(scene.Setup, documentNumber: "1020304051", firstName: "Luis", startDate: "2025-06-13"),
            alias: "otro");
        using var colleague = CreateClient(_fixture.Factory, other.SubjectId, scene.Tenant.IdText, Own);

        var response = await colleague.GetAsync(OwnAttachmentUrl(scene, requestId), Ct);

        var problem = await ProblemAsync(response, HttpStatusCode.NotFound);
        await ApiEvidence.WriteAsync(
            "PayrollLeaveAttachments_descarga_otro_miembro_404.json", response.RequestMessage!, null, response);
        Assert.Equal("payroll.request.not_found", CodeOf(problem));
    }

    [Fact]
    public async Task AMemberWithoutTheReviewPermissionCannotUseTheReviewRoute()
    {
        using var scene = await NewSceneAsync();
        var requestId = await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene));

        var response = await scene.Employee.GetAsync($"{ReviewUrl(scene, requestId)}/attachment", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AnotherTenantIs403()
    {
        using var scene = await NewSceneAsync();
        using var other = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ReportedAsync(other, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(other));

        var review = await reviewer.GetAsync($"{ReviewUrl(other, requestId)}/attachment", Ct);
        var own = await scene.Employee.GetAsync(OwnAttachmentUrl(other, requestId), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, review.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode);
    }

    [Theory]
    [InlineData("PaidLeave")]
    [InlineData("Vacation")]
    public async Task ARequestWithoutAttachmentIs404AttachmentNotFound(string type)
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ReportedAsync(scene, type, "2026-12-14", "2026-12-15");

        var own = await ProblemAsync(
            await scene.Employee.GetAsync(OwnAttachmentUrl(scene, requestId), Ct), HttpStatusCode.NotFound);
        var review = await ProblemAsync(
            await reviewer.GetAsync($"{ReviewUrl(scene, requestId)}/attachment", Ct), HttpStatusCode.NotFound);

        Assert.Equal("payroll.request.attachment_not_found", CodeOf(own));
        Assert.Equal("payroll.request.attachment_not_found", CodeOf(review));
    }

    [Fact]
    public async Task AnAttachmentNoLongerAvailableIs404AttachmentNotFound()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var fileId = SeedFile(scene);
        var requestId = await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", fileId);
        _fixture.Attachments.Forget(fileId);

        var own = await ProblemAsync(
            await scene.Employee.GetAsync(OwnAttachmentUrl(scene, requestId), Ct), HttpStatusCode.NotFound);
        var review = await ProblemAsync(
            await reviewer.GetAsync($"{ReviewUrl(scene, requestId)}/attachment", Ct), HttpStatusCode.NotFound);

        Assert.Equal("payroll.request.attachment_not_found", CodeOf(own));
        Assert.Equal("payroll.request.attachment_not_found", CodeOf(review));
    }

    private static async Task<JsonElement> DetailAsync(HttpClient reviewer, LeaveScene scene, Guid requestId) =>
        await OkAsync(await reviewer.GetAsync(ReviewUrl(scene, requestId), Ct));

    private static Guid[] CandidateIdsOf(JsonElement detail) =>
        detail.GetProperty("extensionCandidates").EnumerateArray()
            .Select(candidate => candidate.GetProperty("absenceId").GetGuid())
            .ToArray();

    [Fact]
    public async Task TheDetailShowsTheAttachmentAndTheExtensionCandidates()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var previous = await RegisterHrAbsenceAsync(scene, "GeneralIllness", "2026-12-07", "2026-12-11");
        var requestId = await ReportedAsync(
            scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene), isExtension: true);

        var response = await reviewer.GetAsync(ReviewUrl(scene, requestId), Ct);

        var detail = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveAttachments_detalle_con_soporte.json", response.RequestMessage!, null, response);
        Assert.True(detail.GetProperty("isExtension").GetBoolean());
        Assert.True(detail.GetProperty("hasAttachment").GetBoolean());
        Assert.Equal("incapacidad-eps.pdf", detail.GetProperty("attachmentFileName").GetString());
        var candidate = Assert.Single(detail.GetProperty("extensionCandidates").EnumerateArray());
        Assert.Equal(previous, candidate.GetProperty("absenceId").GetGuid());
        Assert.Equal("2026-12-07", candidate.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-11", candidate.GetProperty("endDate").GetString());
        Assert.Equal(5, candidate.GetProperty("days").GetInt32());
        foreach (var empty in (string[])["returnDate", "availableDays", "availableAfterDays"])
        {
            Assert.Equal(JsonValueKind.Null, detail.GetProperty(empty).ValueKind);
        }

        Assert.Equal(3, detail.GetProperty("days").GetInt32());
    }

    [Fact]
    public async Task TheInboxMarksTheAttachment()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene), isExtension: true);

        var inbox = await OkAsync(await reviewer.GetAsync($"{scene.Tenant.Url}/requests", Ct));

        var item = Assert.Single(inbox.GetProperty("items").EnumerateArray());
        Assert.True(item.GetProperty("hasAttachment").GetBoolean());
        Assert.True(item.GetProperty("isExtension").GetBoolean());
    }

    [Fact]
    public async Task ANonExtensionHasNoCandidates()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        await RegisterHrAbsenceAsync(scene, "GeneralIllness", "2026-12-07", "2026-12-11");
        var requestId = await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene));

        var detail = await DetailAsync(reviewer, scene, requestId);

        Assert.Empty(CandidateIdsOf(detail));
    }

    [Fact]
    public async Task ACandidateAlreadyExtendedOrOfAnotherTypeIsLeftOut()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var first = await RegisterHrAbsenceAsync(scene, "GeneralIllness", "2026-12-01", "2026-12-02");
        await RegisterHrAbsenceAsync(scene, "WorkAccident", "2026-12-07", "2026-12-08");
        var second = await RegisterHrAbsenceAsync(scene, "GeneralIllness", "2026-12-09", "2026-12-10", extensionOf: first);
        var requestId = await ReportedAsync(
            scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene), isExtension: true);

        var detail = await DetailAsync(reviewer, scene, requestId);

        Assert.Equal([second], CandidateIdsOf(detail));
    }

    private static Task<HttpResponseMessage> ApproveAsync(
        HttpClient reviewer, LeaveScene scene, Guid requestId, Guid? extensionOf = null) =>
        PostAsync(
            reviewer, $"{ReviewUrl(scene, requestId)}/approve", "\"1\"",
            extensionOf is null ? null : new { extensionOf });

    private static string CompanyUrl(LeaveScene scene) => $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}";

    // La quincena del 1 al 15 de diciembre, liquidada y aprobada por RRHH.
    private static async Task LiquidateAndApproveTheQuincenaAsync(LeaveScene scene)
    {
        var ensured = await OkAsync(
            await scene.Tenant.Payroll.PostAsync($"{CompanyUrl(scene)}/periods/ensure-current", null, Ct));
        var periodUrl = $"{scene.Tenant.Url}/periods/{ensured.GetProperty("items")[0].GetProperty("id").GetGuid()}";
        foreach (var (action, body) in new (string, object?)[] { ("liquidate", new { confirmNoAbsences = true }), ("approve", null) })
        {
            var period = (await OkAsync(await scene.Tenant.Payroll.GetAsync(periodUrl, Ct))).GetProperty("period");
            var version = period.GetProperty("version").GetInt64();
            await OkAsync(await PostAsync(scene.Tenant.Payroll, $"{periodUrl}/{action}", $"\"{version}\"", body));
        }
    }

    private static async Task AssertStillPendingAsync(HttpClient reviewer, LeaveScene scene, Guid requestId)
    {
        var detail = await DetailAsync(reviewer, scene, requestId);
        Assert.Equal("Pending", detail.GetProperty("status").GetString());
        Assert.Equal(1, detail.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task ApprovingAnIllnessRegistersTheAbsence()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ReportedAsync(
            scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene), notes: "Reposo indicado");

        var response = await ApproveAsync(reviewer, scene, requestId);

        var detail = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveAttachments_aprueba_incapacidad.json", response.RequestMessage!, null, response);
        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        Assert.Equal(2, detail.GetProperty("version").GetInt64());
        Assert.True(detail.GetProperty("can").GetProperty("annul").GetBoolean());
        var absence = Assert.Single(await AbsencesOfAsync(scene));
        Assert.Equal("GeneralIllness", absence.GetProperty("type").GetString());
        Assert.Equal("2026-12-14", absence.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-16", absence.GetProperty("endDate").GetString());
        Assert.Equal(JsonValueKind.Null, absence.GetProperty("extensionOf").ValueKind);
        Assert.Equal(JsonValueKind.Null, absence.GetProperty("notes").ValueKind);
        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.approved", requestId.ToString()));
        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.absence.created", absence.GetProperty("id").GetGuid().ToString()));
    }

    [Fact]
    public async Task ApprovingAnExtensionChainsItToTheChosenIllness()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var previous = await RegisterHrAbsenceAsync(scene, "GeneralIllness", "2026-12-07", "2026-12-11");
        var requestId = await ReportedAsync(
            scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene), isExtension: true);
        var body = new { extensionOf = previous };

        var response = await ApproveAsync(reviewer, scene, requestId, previous);

        var detail = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveAttachments_aprueba_prorroga.json", response.RequestMessage!, body, response);
        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        var created = Assert.Single(
            await AbsencesOfAsync(scene), absence => absence.GetProperty("startDate").GetString() == "2026-12-14");
        Assert.Equal(previous, created.GetProperty("extensionOf").GetGuid());
    }

    private static async Task AssertExtensionOfIsRejectedAsync(HttpResponseMessage response)
    {
        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "extensionOf"), problem.GetRawText());
    }

    [Fact]
    public async Task ApprovingAnExtensionWithoutChoosingIs422OnExtensionOf()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        await RegisterHrAbsenceAsync(scene, "GeneralIllness", "2026-12-07", "2026-12-11");
        var requestId = await ReportedAsync(
            scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene), isExtension: true);

        await AssertExtensionOfIsRejectedAsync(await ApproveAsync(reviewer, scene, requestId));

        await AssertStillPendingAsync(reviewer, scene, requestId);
        Assert.Single(await AbsencesOfAsync(scene));
    }

    [Theory]
    [InlineData("GeneralIllness")]
    [InlineData("Vacation")]
    public async Task ChoosingAnExtensionForANonExtensionIs422OnExtensionOf(string type)
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var previous = await RegisterHrAbsenceAsync(scene, "GeneralIllness", "2026-12-07", "2026-12-11");
        var fileId = type == "Vacation" ? (Guid?)null : SeedFile(scene);
        var requestId = await ReportedAsync(scene, type, "2026-12-14", "2026-12-16", fileId);

        await AssertExtensionOfIsRejectedAsync(await ApproveAsync(reviewer, scene, requestId, previous));

        await AssertStillPendingAsync(reviewer, scene, requestId);
        Assert.Single(await AbsencesOfAsync(scene));
    }

    [Fact]
    public async Task ApprovingAnExtensionOfAnIllnessTooFarAwayIs422ExtensionInvalid()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var previous = await RegisterHrAbsenceAsync(scene, "GeneralIllness", "2026-10-01", "2026-10-02");
        var requestId = await ReportedAsync(
            scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene), isExtension: true);

        var problem = await ProblemAsync(
            await ApproveAsync(reviewer, scene, requestId, previous), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.absence.extension_invalid", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
        Assert.Single(await AbsencesOfAsync(scene));
    }

    [Fact]
    public async Task ApprovingOverARegisteredAbsenceIs409AndStaysPending()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene));
        await RegisterHrAbsenceAsync(scene, "PaidLeave", "2026-12-15", "2026-12-15");

        var problem = await ProblemAsync(await ApproveAsync(reviewer, scene, requestId), HttpStatusCode.Conflict);

        Assert.Equal("payroll.absence.overlap", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
        Assert.Equal("PaidLeave", Assert.Single(await AbsencesOfAsync(scene)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task ApprovingInAnApprovedQuincenaIs422AndStaysPending()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene));
        await LiquidateAndApproveTheQuincenaAsync(scene);

        var problem = await ProblemAsync(
            await ApproveAsync(reviewer, scene, requestId), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.period.not_editable", CodeOf(problem));
        await AssertStillPendingAsync(reviewer, scene, requestId);
        Assert.Empty(await AbsencesOfAsync(scene));
    }

    [Fact]
    public async Task ApprovingYourOwnIllnessIs422SelfApproval()
    {
        using var scene = await NewSceneAsync();
        var subjectId = scene.Employee.DefaultRequestHeaders.GetValues("X-Subject-Id").Single();
        using var ownReviewer = CreateClient(_fixture.Factory, subjectId, scene.Tenant.IdText, Own, Manage);
        var requestId = await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene));

        var problem = await ProblemAsync(
            await ApproveAsync(ownReviewer, scene, requestId), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.request.self_approval", CodeOf(problem));
        await AssertStillPendingAsync(ownReviewer, scene, requestId);
        Assert.Empty(await AbsencesOfAsync(scene));
    }

    [Fact]
    public async Task ApprovingAVacationStillRegistersTheVacation()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ReportedAsync(scene, "Vacation", "2026-12-14", "2026-12-18");

        var detail = await OkAsync(await ApproveAsync(reviewer, scene, requestId));

        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        var vacations = await OkAsync(await scene.Tenant.Payroll.GetAsync(
            $"{CompanyUrl(scene)}/employees/{scene.EmployeeId}/vacations", Ct));
        Assert.Equal("2026-12-14", Assert.Single(vacations.EnumerateArray()).GetProperty("startDate").GetString());
        Assert.Empty(await AbsencesOfAsync(scene));
    }

    private static Task<HttpResponseMessage> AnnulAsync(HttpClient reviewer, LeaveScene scene, Guid requestId) =>
        PostAsync(reviewer, $"{ReviewUrl(scene, requestId)}/annul", "\"2\"");

    // Reporta una incapacidad del 14 al 16 y la aprueba: queda en la versión 2, con su ausencia en nómina.
    private async Task<Guid> ApprovedIllnessAsync(HttpClient reviewer, LeaveScene scene)
    {
        var requestId = await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene));
        await OkAsync(await ApproveAsync(reviewer, scene, requestId));
        return requestId;
    }

    private static async Task AssertStillApprovedAsync(HttpClient reviewer, LeaveScene scene, Guid requestId)
    {
        var detail = await DetailAsync(reviewer, scene, requestId);
        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        Assert.Equal(2, detail.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task AnnullingAnApprovedIllnessRemovesTheAbsence()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ApprovedIllnessAsync(reviewer, scene);
        var absenceId = Assert.Single(await AbsencesOfAsync(scene)).GetProperty("id").GetGuid().ToString();

        var response = await AnnulAsync(reviewer, scene, requestId);

        var detail = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveAttachments_anula_incapacidad.json", response.RequestMessage!, null, response);
        Assert.Equal("Annulled", detail.GetProperty("status").GetString());
        Assert.Equal(3, detail.GetProperty("version").GetInt64());
        Assert.Empty(await AbsencesOfAsync(scene));
        Assert.Equal(1, await CountAuditEntriesAsync(_fixture.Factory, "payroll.absence.deleted", absenceId));
        Assert.Equal(1, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.annulled", requestId.ToString()));
    }

    [Fact]
    public async Task AnnullingAnIllnessThatAnotherExtendsIs422ExtensionInvalid()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ApprovedIllnessAsync(reviewer, scene);
        var absenceId = Assert.Single(await AbsencesOfAsync(scene)).GetProperty("id").GetGuid();
        await RegisterHrAbsenceAsync(scene, "GeneralIllness", "2026-12-21", "2026-12-22", extensionOf: absenceId);

        var problem = await ProblemAsync(
            await AnnulAsync(reviewer, scene, requestId), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.absence.extension_invalid", CodeOf(problem));
        await AssertStillApprovedAsync(reviewer, scene, requestId);
        Assert.Equal(2, (await AbsencesOfAsync(scene)).Count);
    }

    [Fact]
    public async Task AnnullingInAnApprovedQuincenaIs422AndChangesNothing()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ApprovedIllnessAsync(reviewer, scene);
        await SeedIllnessRatesAsync(_fixture);
        await LiquidateAndApproveTheQuincenaAsync(scene);

        var problem = await ProblemAsync(
            await AnnulAsync(reviewer, scene, requestId), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.period.not_editable", CodeOf(problem));
        await AssertStillApprovedAsync(reviewer, scene, requestId);
        Assert.Single(await AbsencesOfAsync(scene));
        Assert.Equal(0, await CountAuditEntriesAsync(
            _fixture.Factory, "payroll.leave_request.annulled", requestId.ToString()));
    }

    [Fact]
    public async Task AnnullingAfterHrDeletedTheAbsenceOnlyAnnuls()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ApprovedIllnessAsync(reviewer, scene);
        var absence = Assert.Single(await AbsencesOfAsync(scene));
        var absenceId = absence.GetProperty("id").GetGuid().ToString();
        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"{AbsencesUrl(scene)}/{absenceId}");
        delete.Headers.TryAddWithoutValidation("If-Match", $"\"{absence.GetProperty("version").GetInt64()}\"");
        await OkAsync(await scene.Tenant.Payroll.SendAsync(delete, Ct));
        await AssertStillApprovedAsync(reviewer, scene, requestId);

        var detail = await OkAsync(await AnnulAsync(reviewer, scene, requestId));

        Assert.Equal("Annulled", detail.GetProperty("status").GetString());
        // La única es la del borrado de RRHH: anular no escribe otra.
        Assert.Equal(1, await CountAuditEntriesAsync(_fixture.Factory, "payroll.absence.deleted", absenceId));
    }

    private async Task<List<string>> TenantTextsAsync(string sql, Guid tenantId)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        var texts = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            texts.Add(reader.GetString(0));
        }

        return texts;
    }

    // The reviewer's absence follows the company; a choice made afterwards keeps its reason out of "Mis solicitudes", the audit and the failures.
    [Fact]
    public async Task TheReasonNeverReachesMyRequestsTheAuditNorTheFailures()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ReportedAsync(scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene));
        await OkAsync(await ApproveAsync(reviewer, scene, requestId));
        var absence = Assert.Single(await AbsencesOfAsync(scene));
        Assert.Equal("CompanyPolicy", absence.GetProperty("topUp").GetProperty("choice").GetString());

        var url = $"{AbsencesUrl(scene)}/{absence.GetProperty("id").GetGuid()}";
        object Body(string reason) => new
        {
            type = "GeneralIllness",
            startDate = "2026-12-14",
            endDate = "2026-12-16",
            extensionOf = (Guid?)null,
            previousMonthIbc = (decimal?)null,
            notes = (string?)null,
            topUpChoice = "FirstTwoDays",
            topUpReason = reason,
        };
        var saved = await PutAsync(scene.Tenant.Payroll, url, Body("Motivo reservado de prueba"), "\"1\"");
        var rejected = await PutAsync(scene.Tenant.Payroll, url, Body("Motivo reservado de prueba" + new string('x', 200)), "\"2\"");

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        var mine = (await scene.Employee.GetAsync(scene.Url, Ct)).Content.ReadAsStringAsync(Ct);
        var audit = await TenantTextsAsync(
            "SELECT changed_fields::text || ' ' || outcome FROM audit.entries WHERE tenant_id = @tenant", scene.Tenant.Id);
        var failures = await TenantTextsAsync(
            "SELECT row_to_json(f)::text FROM platform.request_failures f WHERE tenant_id = @tenant", scene.Tenant.Id);

        Assert.NotEmpty(audit);
        Assert.NotEmpty(failures);
        Assert.DoesNotContain("Motivo reservado", await mine, StringComparison.Ordinal);
        Assert.All(audit.Concat(failures), text => Assert.DoesNotContain("Motivo reservado", text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheAuditAndTheFailuresNeverCarryTheTypeTheNotesOrTheFile()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = Reviewer(scene);
        var requestId = await ReportedAsync(
            scene, "GeneralIllness", "2026-12-14", "2026-12-16", SeedFile(scene), notes: "Reposo indicado");
        var missing = await ProblemAsync(
            await ReportAsync(scene, ReportBody("Maternity", "2026-12-21", "2026-12-23", notes: "Reposo indicado")),
            HttpStatusCode.UnprocessableEntity);
        var overlapping = await ProblemAsync(
            await ReportAsync(
                scene, ReportBody("GeneralIllness", "2026-12-15", "2026-12-15", SeedFile(scene), notes: "Reposo indicado")),
            HttpStatusCode.Conflict);
        await OkAsync(await ApproveAsync(reviewer, scene, requestId));

        var audit = await TenantTextsAsync(
            "SELECT changed_fields::text || ' ' || outcome FROM audit.entries WHERE tenant_id = @tenant", scene.Tenant.Id);
        var failures = await TenantTextsAsync(
            "SELECT row_to_json(f)::text FROM platform.request_failures f WHERE tenant_id = @tenant", scene.Tenant.Id);

        Assert.NotEmpty(audit);
        Assert.Equal(2, failures.Count);
        string[] secrets = ["GeneralIllness", "Maternity", "Reposo indicado", "incapacidad-eps.pdf"];
        string[] fields = ["\"type\"", "\"notes\"", "\"isExtension\"", "\"fileId\""];
        var written = audit.Concat(failures).Append(missing.GetProperty("detail").GetString()!)
            .Append(overlapping.GetProperty("detail").GetString()!).ToList();
        foreach (var text in written)
        {
            foreach (var secret in secrets.Concat(fields))
            {
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task OpensAnUploadSessionForTheLinkedEmployee()
    {
        using var scene = await NewSceneAsync();
        var body = UploadBody("incapacidad-eps.pdf", "application/pdf");

        var response = await UploadSessionAsync(scene.Employee, scene, body);

        var session = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollLeaveAttachments_sesion_de_subida.json", response.RequestMessage!, body, response);
        Assert.NotEqual(Guid.Empty, session.GetProperty("fileId").GetGuid());
        Assert.StartsWith("https://r2.test/staging/", session.GetProperty("uploadUrl").GetString(), StringComparison.Ordinal);
        Assert.Equal("application/pdf", session.GetProperty("headers").GetProperty("Content-Type").GetString());
        var opened = Assert.Single(OpensOf(scene));
        Assert.Equal(scene.EmployeeId, opened.EmployeeId);
        Assert.Equal("incapacidad-eps.pdf", opened.FileName);
        Assert.Equal(182_044, opened.SizeBytes);
    }

    [Fact]
    public async Task AWordFileIs422OnFileName()
    {
        using var scene = await NewSceneAsync();

        var response = await UploadSessionAsync(
            scene.Employee, scene,
            UploadBody("incapacidad.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document"));

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "fileName"), problem.GetRawText());
        Assert.Empty(OpensOf(scene));
    }

    [Fact]
    public async Task WithoutALinkedFileTheSessionIs404()
    {
        using var scene = await NewSceneAsync();
        using var unlinked = scene.Tenant.Client(Own);

        var response = await UploadSessionAsync(unlinked, scene, UploadBody("incapacidad-eps.pdf", "application/pdf"));

        var problem = await ProblemAsync(response, HttpStatusCode.NotFound);
        Assert.Equal("payroll.request.employee_not_linked", CodeOf(problem));
        Assert.Empty(OpensOf(scene));
    }

    [Fact]
    public async Task WithoutRequestOwnTheSessionIs403()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = scene.Tenant.Client(Manage);

        var response = await UploadSessionAsync(reviewer, scene, UploadBody("incapacidad-eps.pdf", "application/pdf"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(OpensOf(scene));
    }
}
