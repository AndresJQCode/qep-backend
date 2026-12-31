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

    private static string ResumeUrl(HrTenant tenant, JsonElement detail) => $"{EmployeeUrl(tenant, detail)}/resume";

    private static Task<HttpResponseMessage> SetResumeAsync(HttpClient client, HrTenant tenant, JsonElement detail, Guid? fileId) =>
        client.PutAsJsonAsync(ResumeUrl(tenant, detail), new { fileId }, Ct);

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {response.StatusCode}: {await BodyAsync(response)}");
        return await JsonOfAsync(response);
    }

    private static JsonElement ResumeOf(JsonElement detail) => detail.GetProperty("employee").GetProperty("resume");

    private static long VersionOf(JsonElement detail) => detail.GetProperty("employee").GetProperty("version").GetInt64();

    private static void AssertResume(Guid fileId, string fileName, JsonElement detail)
    {
        Assert.Equal(fileId, ResumeOf(detail).GetProperty("fileId").GetGuid());
        Assert.Equal(fileName, ResumeOf(detail).GetProperty("fileName").GetString());
    }

    private static async Task<List<JsonElement>> ActivityAsync(HttpClient client, HrTenant tenant, JsonElement detail)
    {
        var page = await OkAsync(await client.GetAsync($"{EmployeeUrl(tenant, detail)}/activity?pageSize=100", Ct));
        return [.. page.GetProperty("items").EnumerateArray()];
    }

    private async Task<(HrTenant Tenant, SeededSetup Setup, JsonElement Detail)> HiredAsync()
    {
        var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        return (tenant, setup, await HireAsync(tenant, setup));
    }

    [Fact]
    public async Task AttachingAnswersTheWholeRecordAndBumpsTheVersion()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;
        using var manager = ManagerOf(tenant);
        using var reader = ReaderOf(tenant);
        var fileId = _fixture.Documents.Seed(fileName: "hoja.pdf");

        var saved = await OkAsync(await SetResumeAsync(manager, tenant, detail, fileId));

        AssertResume(fileId, "hoja.pdf", saved);
        Assert.Equal(2, VersionOf(saved));
        AssertResume(fileId, "hoja.pdf", await GetEmployeeAsync(tenant, detail));
        AssertResume(fileId, "hoja.pdf", await GetEmployeeAsync(tenant, detail, reader));
    }

    [Fact]
    public async Task AnEmployeeWithoutAResumeAnswersNull()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;

        var read = await GetEmployeeAsync(tenant, detail);

        Assert.Equal(JsonValueKind.Null, ResumeOf(detail).ValueKind);
        Assert.Equal(JsonValueKind.Null, ResumeOf(read).ValueKind);
    }

    [Fact]
    public async Task RemovingLeavesItNull()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;
        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, _fixture.Documents.Seed()));

        var removed = await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, null));

        Assert.Equal(JsonValueKind.Null, ResumeOf(removed).ValueKind);
        Assert.Equal(JsonValueKind.Null, ResumeOf(await GetEmployeeAsync(tenant, detail)).ValueKind);
    }

    [Theory]
    [InlineData(HrDocumentState.NotFound, "hr.file.not_found")]
    [InlineData(HrDocumentState.NotUploaded, "hr.file.not_found")]
    [InlineData(HrDocumentState.Rejected, "hr.file.rejected")]
    public async Task AnInvalidFileIs422AndKeepsThePreviousOne(HrDocumentState state, string code)
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;
        var previous = _fixture.Documents.Seed(fileName: "hoja.pdf");
        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, previous));
        var activityBefore = await ActivityAsync(tenant.Hr, tenant, detail);

        var response = await SetResumeAsync(tenant.Hr, tenant, detail, _fixture.Documents.Seed(state));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, CodeOf(await JsonOfAsync(response)));
        var read = await GetEmployeeAsync(tenant, detail);
        AssertResume(previous, "hoja.pdf", read);
        Assert.Equal(2, VersionOf(read));
        Assert.Equal(activityBefore.Count, (await ActivityAsync(tenant.Hr, tenant, detail)).Count);
    }

    [Theory]
    [InlineData("contract")]
    [InlineData("exam")]
    [InlineData("resume")]
    public async Task AFileOfAnotherRecordIs422(string record)
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var file = _fixture.Documents.Seed();
        var detail = await HireAsync(tenant, HireBody(setup, documentFileId: record == "contract" ? file : null));
        if (record == "exam")
        {
            await AttachToAnExamAsync(tenant, detail, file);
        }
        else if (record == "resume")
        {
            var other = await HireAsync(tenant, setup, "99887766");
            await OkAsync(await SetResumeAsync(tenant.Hr, tenant, other, file));
        }

        using var manager = ManagerOf(tenant);
        var response = await SetResumeAsync(manager, tenant, detail, file);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("hr.file.not_found", CodeOf(await JsonOfAsync(response)));
        Assert.Equal(JsonValueKind.Null, ResumeOf(await GetEmployeeAsync(tenant, detail)).ValueKind);
    }

    private static Dictionary<string, object?> HireWithResumeBody(
        SeededSetup setup, Guid? resumeFileId, Guid? contractFileId = null)
    {
        var body = HireBody(setup, documentFileId: contractFileId);
        body["resumeFileId"] = resumeFileId;
        return body;
    }

    private static async Task<int> TotalEmployeesAsync(HrTenant tenant) =>
        (await OkAsync(await tenant.Hr.GetAsync($"{tenant.Url}/employees", Ct))).GetProperty("total").GetInt32();

    private static async Task AssertResumeErrorAsync(HttpResponseMessage response, string code)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        var problem = await JsonOfAsync(response);
        Assert.Equal(code, CodeOf(problem));
        var error = Assert.Single(problem.GetProperty("errors").EnumerateObject());
        Assert.Equal("resumeFileId", error.Name);
        Assert.Equal(
            code == "hr.file.rejected"
                ? "El archivo no pasó la revisión de seguridad. Adjunta otro."
                : "No encontramos el PDF. Vuelve a adjuntarlo.",
            Assert.Single(error.Value.EnumerateArray()).GetString());
    }

    // El texto va escrito aquí a propósito: el archivo ajeno y el inexistente tienen que responder lo mismo.
    private static async Task AssertFileNotFoundDetailAsync(HttpResponseMessage response, Guid fileId) =>
        Assert.Equal(
            $"File '{fileId}' was not found or was not uploaded.",
            (await JsonOfAsync(response)).GetProperty("detail").GetString());

    [Fact]
    public async Task HiringWithAResumeAnswersItAtVersionOne()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        using var reader = ReaderOf(tenant);
        var fileId = _fixture.Documents.Seed(fileName: "hoja.pdf");

        var detail = await HireAsync(tenant, HireWithResumeBody(setup, fileId));

        AssertResume(fileId, "hoja.pdf", detail);
        Assert.Equal(1, VersionOf(detail));
        AssertResume(fileId, "hoja.pdf", await GetEmployeeAsync(tenant, detail));
        AssertResume(fileId, "hoja.pdf", await GetEmployeeAsync(tenant, detail, reader));
    }

    [Fact]
    public async Task HiringWithANullResumeAnswersNull()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);

        var detail = await HireAsync(tenant, HireWithResumeBody(setup, null));

        Assert.Equal(JsonValueKind.Null, ResumeOf(detail).ValueKind);
        Assert.Equal(JsonValueKind.Null, ResumeOf(await GetEmployeeAsync(tenant, detail)).ValueKind);
    }

    [Theory]
    [InlineData("missing", "hr.file.not_found")]
    [InlineData("not uploaded", "hr.file.not_found")]
    [InlineData("rejected", "hr.file.rejected")]
    [InlineData("empty id", "hr.file.not_found")]
    public async Task HiringWithAnInvalidResumeIs422OnItsFieldAndCreatesNothing(string file, string code)
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var fileId = file switch
        {
            "missing" => _fixture.Documents.Seed(HrDocumentState.NotFound),
            "not uploaded" => _fixture.Documents.Seed(HrDocumentState.NotUploaded),
            "rejected" => _fixture.Documents.Seed(HrDocumentState.Rejected),
            _ => Guid.Empty,
        };

        var response = await PostEmployeeAsync(tenant, HireWithResumeBody(setup, fileId));

        await AssertResumeErrorAsync(response, code);
        if (code == "hr.file.not_found")
        {
            await AssertFileNotFoundDetailAsync(response, fileId);
        }

        Assert.Equal(0, await TotalEmployeesAsync(tenant));
        // El documento no quedó tomado: el mismo alta sin el archivo entra.
        await HireAsync(tenant, HireBody(setup));
    }

    [Theory]
    [InlineData("contract")]
    [InlineData("exam")]
    [InlineData("resume")]
    public async Task HiringWithAFileOfAnotherRecordIs422OnItsField(string record)
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var file = _fixture.Documents.Seed();
        var other = await HireAsync(
            tenant, HireBody(setup, documentNumber: "99887766", documentFileId: record == "contract" ? file : null));
        if (record == "exam")
        {
            await AttachToAnExamAsync(tenant, other, file);
        }
        else if (record == "resume")
        {
            await OkAsync(await SetResumeAsync(tenant.Hr, tenant, other, file));
        }

        var response = await PostEmployeeAsync(tenant, HireWithResumeBody(setup, file));

        await AssertResumeErrorAsync(response, "hr.file.not_found");
        await AssertFileNotFoundDetailAsync(response, file);
        Assert.Equal(1, await TotalEmployeesAsync(tenant));
    }

    [Fact]
    public async Task HiringWithTheContractFileAsTheResumeIs422OnItsField()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var file = _fixture.Documents.Seed();

        var response = await PostEmployeeAsync(tenant, HireWithResumeBody(setup, file, contractFileId: file));

        await AssertResumeErrorAsync(response, "hr.file.not_found");
        await AssertFileNotFoundDetailAsync(response, file);
        Assert.Equal(0, await TotalEmployeesAsync(tenant));
    }

    [Fact]
    public async Task AResumeTakenWhileHiringIs422OnItsField()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var other = await HireAsync(tenant, setup, "99887766");
        var file = _fixture.Documents.Seed(fileName: "hoja.pdf");
        // Otra escritura se queda con el archivo entre la consulta de «ya usado» y el guardado del alta.
        _fixture.Documents.BeforeCompleting(file, async () => await OkAsync(await SetResumeAsync(tenant.Hr, tenant, other, file)));

        var response = await PostEmployeeAsync(tenant, HireWithResumeBody(setup, file));

        await AssertResumeErrorAsync(response, "hr.file.not_found");
        Assert.Equal(1, await TotalEmployeesAsync(tenant));
        AssertResume(file, "hoja.pdf", await GetEmployeeAsync(tenant, other));
    }

    [Theory]
    [InlineData(HrDocumentState.NotFound, "hr.file.not_found", HrDocumentState.Available)]
    [InlineData(HrDocumentState.NotFound, "hr.file.not_found", HrDocumentState.NotFound)]
    [InlineData(HrDocumentState.Rejected, "hr.file.rejected", HrDocumentState.Available)]
    [InlineData(HrDocumentState.Rejected, "hr.file.rejected", HrDocumentState.NotFound)]
    public async Task AContractFileErrorDoesNotUseTheResumeKey(HrDocumentState contract, string code, HrDocumentState resume)
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var body = HireWithResumeBody(
            setup, _fixture.Documents.Seed(resume, "hoja.pdf"), contractFileId: _fixture.Documents.Seed(contract));

        var response = await PostEmployeeAsync(tenant, body);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await JsonOfAsync(response);
        Assert.Equal(code, CodeOf(problem));
        Assert.False(problem.TryGetProperty("errors", out _));
        Assert.Equal(0, await TotalEmployeesAsync(tenant));
    }

    [Fact]
    public async Task TheCreationActivityShowsTheResumeWithoutContractPermissions()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        using var reader = ReaderOf(tenant);

        var detail = await HireAsync(tenant, HireWithResumeBody(setup, _fixture.Documents.Seed(fileName: "hoja.pdf")));

        var entry = Assert.Single(await ActivityAsync(reader, tenant, detail));
        Assert.Equal("EmployeeCreated", entry.GetProperty("action").GetString());
        var change = Assert.Single(
            entry.GetProperty("changes").EnumerateArray(), item => item.GetProperty("field").GetString() == "resume");
        Assert.Equal(JsonValueKind.Null, change.GetProperty("before").ValueKind);
        Assert.Equal("hoja.pdf", change.GetProperty("after").GetString());
    }

    private static async Task AttachToAnExamAsync(HrTenant tenant, JsonElement detail, Guid fileId)
    {
        var url = $"{EmployeeUrl(tenant, detail)}/medical-exams";
        var exams = await OkAsync(await tenant.Hr.PostAsJsonAsync(
            url,
            new { type = "Periodic", examDate = "2026-11-10", provider = (string?)null, restrictions = (string?)null, recommendations = (string?)null, restrictionsUntil = (string?)null },
            Ct));
        var examId = exams.GetProperty("exams")[0].GetProperty("id").GetGuid();
        await OkAsync(await tenant.Hr.PutAsJsonAsync($"{url}/{examId}/document", new { fileId }, Ct));
    }

    [Fact]
    public async Task ResendingTheSameFileChangesNothingElse()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;
        var fileId = _fixture.Documents.Seed(fileName: "hoja.pdf");
        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, fileId));
        var activityBefore = await ActivityAsync(tenant.Hr, tenant, detail);

        var again = await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, fileId));

        AssertResume(fileId, "hoja.pdf", again);
        Assert.Equal(3, VersionOf(again));
        Assert.Equal(activityBefore.Count, (await ActivityAsync(tenant.Hr, tenant, detail)).Count);
    }

    [Theory]
    [InlineData("Retired")]
    [InlineData("Deactivated")]
    public async Task ARetiredOrDeactivatedEmployeeAcceptsIt(string status)
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;
        using var manager = ManagerOf(tenant);
        var contractId = detail.GetProperty("contract").GetProperty("id").GetGuid();
        var left = status == "Retired"
            ? await OkAsync(await tenant.Hr.PostAsJsonAsync(
                $"{EmployeeUrl(tenant, detail)}/contracts/{contractId}/terminate",
                new { reason = "Resignation", date = "2026-11-30", notes = (string?)null }, Ct))
            : await OkAsync(await tenant.Hr.PostAsJsonAsync($"{EmployeeUrl(tenant, detail)}/deactivate", new { date = "2026-11-30" }, Ct));
        Assert.Equal(status, left.GetProperty("employee").GetProperty("status").GetString());
        var fileId = _fixture.Documents.Seed(fileName: "hoja.pdf");

        var attached = await OkAsync(await SetResumeAsync(manager, tenant, detail, fileId));
        var removed = await OkAsync(await SetResumeAsync(manager, tenant, detail, null));

        AssertResume(fileId, "hoja.pdf", attached);
        Assert.Equal(JsonValueKind.Null, ResumeOf(removed).ValueKind);
        Assert.Equal(status, removed.GetProperty("employee").GetProperty("status").GetString());
    }

    [Fact]
    public async Task WritingNeedsReadAndManage()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;
        using var reader = ReaderOf(tenant);
        using var onlyManage = tenant.Client(HrPermissions.EmployeeManage);
        var previous = _fixture.Documents.Seed(fileName: "hoja.pdf");
        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, previous));

        foreach (var client in new[] { reader, onlyManage })
        {
            var attach = await SetResumeAsync(client, tenant, detail, _fixture.Documents.Seed());
            var remove = await SetResumeAsync(client, tenant, detail, null);

            Assert.Equal(HttpStatusCode.Forbidden, attach.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode);
        }

        AssertResume(previous, "hoja.pdf", await GetEmployeeAsync(tenant, detail));
    }

    [Fact]
    public async Task AnotherTenantInTheRouteIs403()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;
        using var other = await NewTenantAsync(_fixture);
        var employeeId = detail.GetProperty("employee").GetProperty("id").GetGuid();

        var foreign = await other.Hr.PutAsJsonAsync(ResumeUrl(tenant, detail), new { fileId = (Guid?)null }, Ct);
        var missing = await tenant.Hr.PutAsJsonAsync($"{tenant.Url}/employees/{Guid.NewGuid()}/resume", new { fileId = (Guid?)null }, Ct);
        var elsewhere = await other.Hr.PutAsJsonAsync($"{other.Url}/employees/{employeeId}/resume", new { fileId = (Guid?)null }, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal("authorization.denied", CodeOf(await JsonOfAsync(foreign)));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("hr.employee.not_found", CodeOf(await JsonOfAsync(missing)));
        Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
    }

    [Fact]
    public async Task TheManagerGetsAMaskedAnswer()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var payment = new { paymentMethod = "Other", bankName = (string?)null, bankAccountType = (string?)null, bankAccountNumber = (string?)null };
        var detail = await HireAsync(tenant, HireBody(setup, payment: payment));
        using var manager = ManagerOf(tenant);

        var saved = await OkAsync(await SetResumeAsync(manager, tenant, detail, _fixture.Documents.Seed()));

        Assert.Equal(JsonValueKind.Null, saved.GetProperty("contract").ValueKind);
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("employee").GetProperty("payment").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, ResumeOf(saved).ValueKind);
    }

    [Fact]
    public async Task TheActivityShowsItWithoutContractPermissions()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;
        using var reader = ReaderOf(tenant);
        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, _fixture.Documents.Seed(fileName: "hoja-1.pdf")));
        _fixture.Clock.UtcNow = HrApiFixture.DefaultNow.AddMinutes(1);
        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, _fixture.Documents.Seed(fileName: "hoja-2.pdf")));

        var entries = (await ActivityAsync(reader, tenant, detail))
            .Where(item => item.GetProperty("action").GetString() == "ResumeUpdated")
            .ToList();

        Assert.Equal(2, entries.Count);
        var latest = entries[0];
        Assert.Equal("Personal", latest.GetProperty("category").GetString());
        var change = Assert.Single(latest.GetProperty("changes").EnumerateArray());
        Assert.Equal("resume", change.GetProperty("field").GetString());
        Assert.Equal("hoja-1.pdf", change.GetProperty("before").GetString());
        Assert.Equal("hoja-2.pdf", change.GetProperty("after").GetString());
    }

    [Fact]
    public async Task TheWriteIsAudited()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;

        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, _fixture.Documents.Seed()));

        var employeeId = detail.GetProperty("employee").GetProperty("id").GetGuid().ToString();
        Assert.Equal(1, await CountAuditEntriesAsync(_fixture.Factory, "hr.employee.resume_updated", employeeId));
    }

    [Fact]
    public async Task TheReaderGetsTheSignedUrl()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;
        using var reader = ReaderOf(tenant);
        var fileId = _fixture.Documents.Seed();
        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, fileId));

        var response = await reader.GetAsync(ResumeUrl(tenant, detail), Ct);

        Assert.Equal($"https://files.test/{fileId}", (await OkAsync(response)).GetProperty("url").GetString());
    }

    [Fact]
    public async Task WithoutAResumeTheDownloadIs404()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;

        var never = await tenant.Hr.GetAsync(ResumeUrl(tenant, detail), Ct);
        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, _fixture.Documents.Seed()));
        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, null));
        var removed = await tenant.Hr.GetAsync(ResumeUrl(tenant, detail), Ct);
        var missing = await tenant.Hr.GetAsync($"{tenant.Url}/employees/{Guid.NewGuid()}/resume", Ct);

        foreach (var response in new[] { never, removed })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("hr.file.not_found", CodeOf(await JsonOfAsync(response)));
        }

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("hr.employee.not_found", CodeOf(await JsonOfAsync(missing)));
    }

    [Fact]
    public async Task AResumeTheStoreNoLongerHasIs404()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;
        var fileId = _fixture.Documents.Seed();
        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, fileId));
        _fixture.Documents.Seed(fileId, HrDocumentState.NotFound);

        var response = await tenant.Hr.GetAsync(ResumeUrl(tenant, detail), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("hr.file.not_found", CodeOf(await JsonOfAsync(response)));
    }

    [Fact]
    public async Task TheDownloadNeedsEmployeeRead()
    {
        var (tenant, _, detail) = await HiredAsync();
        using var owned = tenant;
        using var other = await NewTenantAsync(_fixture);
        using var onlyContracts = tenant.Client(HrPermissions.ContractRead);
        await OkAsync(await SetResumeAsync(tenant.Hr, tenant, detail, _fixture.Documents.Seed()));

        var denied = await onlyContracts.GetAsync(ResumeUrl(tenant, detail), Ct);
        var foreign = await other.Hr.GetAsync(ResumeUrl(tenant, detail), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal("authorization.denied", CodeOf(await JsonOfAsync(foreign)));
    }
}
