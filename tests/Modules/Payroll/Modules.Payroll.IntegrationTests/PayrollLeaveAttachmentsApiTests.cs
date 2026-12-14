using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
