using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Hr.Application;
using static Modules.Hr.IntegrationTests.HrApiHarness;
using static Modules.Hr.IntegrationTests.HrApiSeeds;

namespace Modules.Hr.IntegrationTests;

/// <summary>
/// Spec 950: la hoja de vida en la ficha del empleado. Sus propias rutas y permisos de empleado, porque las de <c>/files/*</c> exigen
/// permisos de contrato. El almacén es el de memoria del fixture.
/// </summary>
public sealed class EmployeeResumeApiTests : IClassFixture<HrApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HrApiFixture _fixture;

    public EmployeeResumeApiTests(HrApiFixture fixture) => _fixture = fixture;

    private static readonly object SessionBody = new { fileName = "hoja.pdf", mimeType = "application/pdf", sizeBytes = 2048 };

    private static HttpClient ReaderOf(HrTenant tenant) => tenant.Client(HrPermissions.EmployeeRead);

    private static HttpClient ManagerOf(HrTenant tenant) => tenant.Client(HrPermissions.EmployeeRead, HrPermissions.EmployeeManage);

    private static string SessionUrl(HrTenant tenant) => $"{tenant.Url}/employees/resume/upload-session";

    [Fact]
    public async Task TheManagerOpensAnUploadSession()
    {
        using var tenant = await NewTenantAsync(_fixture);
        using var manager = ManagerOf(tenant);

        var response = await manager.PostAsJsonAsync(SessionUrl(tenant), SessionBody, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await JsonOfAsync(response);
        Assert.NotEqual(Guid.Empty, session.GetProperty("fileId").GetGuid());
        Assert.StartsWith("https://", session.GetProperty("uploadUrl").GetString());
        Assert.Equal("application/pdf", session.GetProperty("headers").GetProperty("Content-Type").GetString());
    }

    [Theory]
    [InlineData("""{ "fileName": "hoja.docx", "mimeType": "application/pdf", "sizeBytes": 2048 }""")]
    [InlineData("""{ "fileName": "hoja.pdf", "mimeType": "image/png", "sizeBytes": 2048 }""")]
    [InlineData("""{ "fileName": "hoja.pdf", "mimeType": "application/pdf", "sizeBytes": 10485761 }""")]
    [InlineData("{}")]
    public async Task ANonPdfOrALargerFileIsFileInvalid(string body)
    {
        using var tenant = await NewTenantAsync(_fixture);
        using var manager = ManagerOf(tenant);

        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        var response = await manager.PostAsync(SessionUrl(tenant), content, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("hr.file.invalid", CodeOf(await JsonOfAsync(response)));
        Assert.DoesNotContain(_fixture.Documents.Opens, open => open.TenantId == tenant.Id);
    }

    [Fact]
    public async Task OpeningNeedsReadAndManage()
    {
        using var tenant = await NewTenantAsync(_fixture);
        using var reader = ReaderOf(tenant);
        using var onlyManage = tenant.Client(HrPermissions.EmployeeManage);

        var asReader = await reader.PostAsJsonAsync(SessionUrl(tenant), SessionBody, Ct);
        var asOnlyManage = await onlyManage.PostAsJsonAsync(SessionUrl(tenant), SessionBody, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, asReader.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asOnlyManage.StatusCode);
    }
}
