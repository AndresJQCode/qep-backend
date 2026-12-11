using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Hr.Application;
using Qep.Testing;
using static Modules.Hr.IntegrationTests.HrApiHarness;
using static Modules.Hr.IntegrationTests.HrApiSeeds;

namespace Modules.Hr.IntegrationTests;

/// <summary>
/// <c>GET /hr/files/{fileId}</c> exige el permiso del tipo de documento (spec 2026-12-11): la ruta pide <c>hr.contract.read</c>, pero el
/// certificado de un examen médico pide también <c>hr.employee.read</c> y <c>hr.medical.read</c>. La clasificación es la real
/// (<c>HrDocumentUsage</c> sobre el esquema migrado); sólo Storage es el doble del fixture.
/// </summary>
public sealed class HrFileDownloadPermissionApiTests : IClassFixture<HrApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HrApiFixture _fixture;

    public HrFileDownloadPermissionApiTests(HrApiFixture fixture) => _fixture = fixture;

    private async Task<(HrTenant Tenant, Guid ContractFile, Guid ExamFile)> SeedAsync()
    {
        var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var contractFile = _fixture.Documents.Seed();
        var examFile = _fixture.Documents.Seed();
        var detail = await HireAsync(tenant, HireBody(setup, documentFileId: contractFile));
        var exams = await tenant.Hr.PostAsJsonAsync(
            $"{EmployeeUrl(tenant, detail)}/medical-exams",
            new { type = "Periodic", examDate = "2026-11-10", provider = (string?)null, restrictions = (string?)null, recommendations = (string?)null, restrictionsUntil = (string?)null },
            Ct);
        Assert.Equal(HttpStatusCode.OK, exams.StatusCode);
        var examId = (await JsonOfAsync(exams)).GetProperty("exams")[0].GetProperty("id").GetGuid();
        var attached = await tenant.Hr.PutAsJsonAsync(
            $"{EmployeeUrl(tenant, detail)}/medical-exams/{examId}/document", new { fileId = examFile }, Ct);
        Assert.Equal(HttpStatusCode.OK, attached.StatusCode);
        return (tenant, contractFile, examFile);
    }

    private static HttpRequestMessage Get(HrTenant tenant, Guid fileId) => new(HttpMethod.Get, $"{tenant.Url}/files/{fileId}");

    [Fact]
    public async Task AMedicalExamFileWithOnlyContractReadIs403()
    {
        var (tenant, _, examFile) = await SeedAsync();
        using var _ = tenant;
        using var client = tenant.Client(HrPermissions.ContractRead);

        using var request = Get(tenant, examFile);
        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", CodeOf(await JsonOfAsync(response)));
        await ApiEvidence.WriteAsync("HrFiles_examen_medico_solo_contract_read_403.json", request, null, response);
    }

    [Fact]
    public async Task AMedicalExamFileWithMedicalReadIsSigned()
    {
        var (tenant, _, examFile) = await SeedAsync();
        using var _ = tenant;
        using var client = tenant.Client(HrPermissions.ContractRead, HrPermissions.EmployeeRead, HrPermissions.MedicalRead);

        var response = await client.GetAsync($"{tenant.Url}/files/{examFile}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal($"https://files.test/{examFile}", (await JsonOfAsync(response)).GetProperty("url").GetString());
    }

    [Fact]
    public async Task AContractFileWithContractReadIsSigned()
    {
        var (tenant, contractFile, _) = await SeedAsync();
        using var _ = tenant;
        using var client = tenant.Client(HrPermissions.ContractRead);

        using var request = Get(tenant, contractFile);
        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal($"https://files.test/{contractFile}", (await JsonOfAsync(response)).GetProperty("url").GetString());
        await ApiEvidence.WriteAsync("HrFiles_contrato_contract_read_200.json", request, null, response);
    }

    [Fact]
    public async Task AnAvailableFileNamedByNoRecordIs404()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var orphan = _fixture.Documents.Seed();
        using var client = tenant.Client(HrPermissions.ContractRead);

        var response = await client.GetAsync($"{tenant.Url}/files/{orphan}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("hr.file.not_found", CodeOf(await JsonOfAsync(response)));
    }
}
