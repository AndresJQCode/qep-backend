using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Hr.Application;
using Npgsql;
using static Modules.Hr.IntegrationTests.HrApiHarness;
using static Modules.Hr.IntegrationTests.HrApiSeeds;

namespace Modules.Hr.IntegrationTests;

/// <summary>
/// Spec 2026-11-28 («Diseño propuesto», 1): los caminos que sueltan un PDF de Hr avisan a Storage con
/// <c>hr.employee.documents-released.v1</c> en el mismo <c>SaveChanges</c> del cambio. Se lee del outbox de la plataforma: Storage decide
/// si purga (esa mitad la prueban <c>HrDocumentReleaseTests</c> y <c>HrDocumentOrphanSweepTests</c> de Storage). Un camino que no
/// suelta nada no escribe nada.
/// </summary>
public sealed class HrDocumentReleaseApiTests : IClassFixture<HrApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HrApiFixture _fixture;

    public HrDocumentReleaseApiTests(HrApiFixture fixture) => _fixture = fixture;

    private static string ContractUrl(HrTenant tenant, JsonElement detail) =>
        $"{EmployeeUrl(tenant, detail)}/contracts/{detail.GetProperty("contract").GetProperty("id").GetGuid()}";

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {response.StatusCode}: {await BodyAsync(response)}");
        return await JsonOfAsync(response);
    }

    private static Task<HttpResponseMessage> PutDocumentAsync(HrTenant tenant, string url, Guid? fileId) =>
        tenant.Hr.PutAsJsonAsync(url, new { fileId }, Ct);

    private static async Task<JsonElement> RecordPeriodicExamAsync(HrTenant tenant, string medicalUrl) =>
        await OkAsync(await tenant.Hr.PostAsJsonAsync(
            medicalUrl,
            new { type = "Periodic", examDate = "2026-11-10", provider = (string?)null, restrictions = (string?)null, recommendations = (string?)null, restrictionsUntil = (string?)null },
            Ct));

    private static async Task<JsonElement> DeleteExamAsync(HrTenant tenant, string medicalUrl, JsonElement exam)
    {
        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"{medicalUrl}/{exam.GetProperty("id").GetGuid()}");
        delete.Headers.TryAddWithoutValidation("If-Match", $"\"{exam.GetProperty("version").GetInt64()}\"");
        return await OkAsync(await tenant.Hr.SendAsync(delete, Ct));
    }

    /// <summary>Los ids de cada aviso de liberación del tenant, en el orden en que se escribieron.</summary>
    private async Task<List<Guid[]>> ReleasesAsync(HrTenant tenant)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT payload::text FROM platform.outbox_messages
            WHERE event_name = 'hr.employee.documents-released.v1' AND payload->>'tenantId' = @tenant
            ORDER BY occurred_at, id
            """,
            connection);
        command.Parameters.AddWithValue("tenant", tenant.Id.ToString());
        var rows = new List<Guid[]>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            using var payload = JsonDocument.Parse(reader.GetString(0));
            rows.Add([.. payload.RootElement.GetProperty("fileIds").EnumerateArray().Select(id => id.GetGuid())]);
        }

        return rows;
    }

    [Fact]
    public async Task ReplacingASalaryPdfReleasesTheOldOneAndNotTheNewOne()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);
        var salaryId = detail.GetProperty("contract").GetProperty("salaries")[0].GetProperty("id").GetGuid();
        var url = $"{ContractUrl(tenant, detail)}/salaries/{salaryId}/document";
        var first = _fixture.Documents.Seed();
        var second = _fixture.Documents.Seed();

        await OkAsync(await PutDocumentAsync(tenant, url, first));
        Assert.Empty(await ReleasesAsync(tenant));

        await OkAsync(await PutDocumentAsync(tenant, url, second));

        Assert.Equal([first], Assert.Single(await ReleasesAsync(tenant)));
    }

    [Fact]
    public async Task RemovingTheContractPdfReleasesIt()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var file = _fixture.Documents.Seed();
        var detail = await HireAsync(tenant, HireBody(setup, documentFileId: file));
        var url = $"{ContractUrl(tenant, detail)}/document";

        await OkAsync(await PutDocumentAsync(tenant, url, null));
        // Quitar de nuevo lo que ya no hay no suelta nada.
        await OkAsync(await PutDocumentAsync(tenant, url, null));

        Assert.Equal([file], Assert.Single(await ReleasesAsync(tenant)));
    }

    [Fact]
    public async Task ReplacingAnExamCertificateAndDeletingTheExamReleaseTheirFiles()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);
        var medicalUrl = $"{EmployeeUrl(tenant, detail)}/medical-exams";
        var exams = await RecordPeriodicExamAsync(tenant, medicalUrl);
        var examId = exams.GetProperty("exams")[0].GetProperty("id").GetGuid();
        var documentUrl = $"{medicalUrl}/{examId}/document";
        var first = _fixture.Documents.Seed();
        var second = _fixture.Documents.Seed();

        await OkAsync(await PutDocumentAsync(tenant, documentUrl, first));
        var withSecond = await OkAsync(await PutDocumentAsync(tenant, documentUrl, second));
        await DeleteExamAsync(tenant, medicalUrl, withSecond.GetProperty("exams")[0]);

        var releases = await ReleasesAsync(tenant);
        Assert.Equal(2, releases.Count);
        Assert.Equal([first], releases[0]);
        Assert.Equal([second], releases[1]);
    }

    [Fact]
    public async Task ReplacingAndRemovingTheResumeReleaseThePreviousFile()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);
        var url = $"{EmployeeUrl(tenant, detail)}/resume";
        var first = _fixture.Documents.Seed();
        var second = _fixture.Documents.Seed();

        await OkAsync(await PutDocumentAsync(tenant, url, first));
        Assert.Empty(await ReleasesAsync(tenant));

        await OkAsync(await PutDocumentAsync(tenant, url, second));
        await OkAsync(await PutDocumentAsync(tenant, url, null));
        // Quitar de nuevo lo que ya no hay no suelta nada.
        await OkAsync(await PutDocumentAsync(tenant, url, null));

        var releases = await ReleasesAsync(tenant);
        Assert.Equal(2, releases.Count);
        Assert.Equal([first], releases[0]);
        Assert.Equal([second], releases[1]);
    }

    [Fact]
    public async Task DeletingANewHireReleasesItsResume()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);
        var file = _fixture.Documents.Seed();
        await OkAsync(await PutDocumentAsync(tenant, $"{EmployeeUrl(tenant, detail)}/resume", file));

        var deleted = await tenant.Hr.DeleteAsync(EmployeeUrl(tenant, detail), Ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal([file], Assert.Single(await ReleasesAsync(tenant)));
    }

    [Fact]
    public async Task ARejectedResumeReleasesNothing()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);
        var url = $"{EmployeeUrl(tenant, detail)}/resume";
        await OkAsync(await PutDocumentAsync(tenant, url, _fixture.Documents.Seed()));

        var response = await PutDocumentAsync(tenant, url, _fixture.Documents.Seed(HrDocumentState.Rejected));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty(await ReleasesAsync(tenant));
    }

    [Fact]
    public async Task AResumeWriteThatLosesTheRaceChangesAndReleasesNothing()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);
        var url = $"{EmployeeUrl(tenant, detail)}/resume";
        var previous = _fixture.Documents.Seed();
        var winning = _fixture.Documents.Seed();
        var losing = _fixture.Documents.Seed();
        await OkAsync(await PutDocumentAsync(tenant, url, previous));
        // La perdedora ya cargó la ficha cuando completa su archivo: ahí se guarda la ganadora, antes de que ella guarde.
        _fixture.Documents.BeforeCompleting(losing, async () => await OkAsync(await PutDocumentAsync(tenant, url, winning)));

        var response = await PutDocumentAsync(tenant, url, losing);

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal("concurrency.conflict", CodeOf(await JsonOfAsync(response)));
        var read = await GetEmployeeAsync(tenant, detail);
        Assert.Equal(winning, read.GetProperty("employee").GetProperty("resume").GetProperty("fileId").GetGuid());
        // Sólo el aviso de la ganadora: el de la perdedora se iba en el mismo SaveChanges que no se confirmó.
        Assert.Equal([previous], Assert.Single(await ReleasesAsync(tenant)));
    }

    [Fact]
    public async Task DeletingAnExamWithoutPdfReleasesNothing()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);
        var medicalUrl = $"{EmployeeUrl(tenant, detail)}/medical-exams";
        var exams = await RecordPeriodicExamAsync(tenant, medicalUrl);

        await DeleteExamAsync(tenant, medicalUrl, exams.GetProperty("exams")[0]);

        Assert.Empty(await ReleasesAsync(tenant));
    }

    [Fact]
    public async Task DeletingAnEmployeeReleasesEveryFileInOneEvent()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var contractFile = _fixture.Documents.Seed();
        var salaryFile = _fixture.Documents.Seed();
        var examFile = _fixture.Documents.Seed();
        var detail = await HireAsync(tenant, HireBody(setup, documentFileId: contractFile));
        var salaryId = detail.GetProperty("contract").GetProperty("salaries")[0].GetProperty("id").GetGuid();
        await OkAsync(await PutDocumentAsync(tenant, $"{ContractUrl(tenant, detail)}/salaries/{salaryId}/document", salaryFile));
        var medicalUrl = $"{EmployeeUrl(tenant, detail)}/medical-exams";
        var exams = await RecordPeriodicExamAsync(tenant, medicalUrl);
        var examId = exams.GetProperty("exams")[0].GetProperty("id").GetGuid();
        await OkAsync(await PutDocumentAsync(tenant, $"{medicalUrl}/{examId}/document", examFile));

        var deleted = await tenant.Hr.DeleteAsync(EmployeeUrl(tenant, detail), Ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var released = Assert.Single(await ReleasesAsync(tenant));
        Assert.Equal(new[] { contractFile, salaryFile, examFile }.OrderBy(id => id), released.OrderBy(id => id));
    }

    [Fact]
    public async Task DeletingAnEmployeeWithoutFilesReleasesNothing()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);

        var deleted = await tenant.Hr.DeleteAsync(EmployeeUrl(tenant, detail), Ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await ReleasesAsync(tenant));
    }
}
