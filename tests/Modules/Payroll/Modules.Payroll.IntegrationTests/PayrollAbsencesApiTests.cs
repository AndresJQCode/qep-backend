using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using Npgsql;
using Qep.Testing;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Las ausencias de un empleado por HTTP (R1 del spec 2026-12-03): leer, previsualizar, registrar, editar, borrar, la cadena de prórrogas,
/// los solapes y el aislamiento. Diciembre de 2026 con el reloj el día 2, como las vacaciones. El efecto sobre los períodos (el freno)
/// está en <see cref="PayrollAbsencesPeriodsApiTests"/>. Los datos son inventados.
/// </summary>
public sealed class PayrollAbsencesApiTests : IClassFixture<PayrollApiFixture>
{
    private static readonly DateTimeOffset SecondOfDecember = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollAbsencesApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private sealed record Scene(PayrollTenant Tenant, SeededSetup Setup, Guid EmployeeId, Guid PeriodId, Guid ContractId);

    private async Task<Scene> NewSceneAsync(string startDate = "2025-01-01", string salaryType = "Monthly", decimal amount = 3_000_000m)
    {
        var tenant = await NewTenantAsync(_fixture);
        await SeedIllnessRatesAsync(_fixture);
        var company = await SeedCompanyAsync(tenant, "Comercializadora QEP S.A.S.", "Principal", "Bodega", riskClass: "I");
        var area = await CreatedAsync(tenant.Payroll, $"{tenant.HrBase}/areas", new { name = "Operaciones" });
        var position = await CreatedAsync(tenant.Payroll, $"{tenant.HrBase}/positions", new { name = "Analista" });
        var setup = new SeededSetup(
            company.Company, company.SiteId, company.WorkplaceId, area.GetProperty("id").GetGuid(), position.GetProperty("id").GetGuid());
        var employee = await HireAsync(
            tenant, HireBody(setup, startDate: startDate, salaryType: salaryType, amount: amount, restDays: ["Saturday", "Sunday"]));

        _fixture.Clock.UtcNow = SecondOfDecember;
        var ensured = await tenant.Payroll.PostAsync($"{tenant.Url}/companies/{setup.Company.Id}/periods/ensure-current", null, Ct);
        Assert.True(ensured.StatusCode == HttpStatusCode.OK, await BodyAsync(ensured));
        var periodId = (await JsonOfAsync(ensured)).GetProperty("items")[0].GetProperty("id").GetGuid();
        return new Scene(tenant, setup, EmployeeIdOf(employee), periodId, employee.GetProperty("contract").GetProperty("id").GetGuid());
    }

    private static async Task TerminateAsync(Scene scene, string date)
    {
        var terminate = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}/contracts/{scene.ContractId}/terminate",
            new { reason = "Resignation", date, notes = (string?)null },
            Ct);
        Assert.True(terminate.StatusCode == HttpStatusCode.OK, await BodyAsync(terminate));
    }

    private static string AbsencesUrl(Scene scene, Guid? employeeId = null, Guid? companyId = null) =>
        $"{scene.Tenant.Url}/companies/{companyId ?? scene.Setup.Company.Id}/employees/{employeeId ?? scene.EmployeeId}/absences";

    private static object Body(
        string start, string end, string type = "GeneralIllness", Guid? extensionOf = null, decimal? ibc = null, string? notes = null, Guid? absenceId = null) =>
        new { type, startDate = start, endDate = end, extensionOf, previousMonthIbc = ibc, notes, absenceId };

    private static async Task<JsonElement> CreateAsync(Scene scene, object body, Guid? employeeId = null)
    {
        var response = await scene.Tenant.Payroll.PostAsJsonAsync(AbsencesUrl(scene, employeeId), body, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static Task<HttpResponseMessage> CreateRawAsync(Scene scene, object body) =>
        scene.Tenant.Payroll.PostAsJsonAsync(AbsencesUrl(scene), body, Ct);

    private static Task<HttpResponseMessage> UpdateAsync(Scene scene, Guid id, object body, string? ifMatch, Guid? employeeId = null) =>
        PutAsync(scene.Tenant.Payroll, $"{AbsencesUrl(scene, employeeId)}/{id}", body, ifMatch);

    private static async Task<HttpResponseMessage> DeleteAsync(Scene scene, Guid id, string? ifMatch, Guid? employeeId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"{AbsencesUrl(scene, employeeId)}/{id}");
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await scene.Tenant.Payroll.SendAsync(request, Ct);
    }

    private static string Etag(JsonElement absence) => $"\"{absence.GetProperty("version").GetInt64()}\"";

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static JsonElement Single(JsonElement list) => Assert.Single(list.EnumerateArray());

    private static JsonElement ByStart(JsonElement list, string start) =>
        list.EnumerateArray().Single(item => item.GetProperty("startDate").GetString() == start);

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, await BodyAsync(response));
        var problem = await JsonOfAsync(response);
        Assert.Equal(code, CodeOf(problem));
        return problem;
    }

    private static IEnumerable<(string Payer, int Days)> PaidBy(JsonElement absence) =>
        absence.GetProperty("paidBy").EnumerateArray().Select(item => (item.GetProperty("payer").GetString()!, item.GetProperty("days").GetInt32()));

    private static (decimal Ibc, int Days, string Source) BaseOf(JsonElement preview)
    {
        var value = preview.GetProperty("base");
        return (value.GetProperty("ibc").GetDecimal(), value.GetProperty("days").GetInt32(), value.GetProperty("source").GetString()!);
    }

    // --- Reading and preview ---

    [Fact]
    public async Task ListIsEmptyAtFirst()
    {
        var scene = await NewSceneAsync();

        var response = await scene.Tenant.Payroll.GetAsync(AbsencesUrl(scene), Ct);

        Assert.Equal(0, (await OkAsync(response)).GetArrayLength());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ListLeavesOutThoseOfAnotherCompanyOfTheTenant()
    {
        var scene = await NewSceneAsync();
        var other = await SeedSecondCompanyAsync(scene.Tenant);
        await SaveRowAsync(scene.Tenant.Id, other.Company.Id, scene.EmployeeId, AbsenceType.GeneralIllness, "2026-12-02", "2026-12-04");

        var response = await scene.Tenant.Payroll.GetAsync(AbsencesUrl(scene), Ct);

        Assert.Equal(0, (await OkAsync(response)).GetArrayLength());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ReadingNeedsPeriodRead()
    {
        var scene = await NewSceneAsync();
        using var manager = scene.Tenant.Client(PayrollPermissions.PeriodManage);

        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync(AbsencesUrl(scene), Ct)).StatusCode);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task WritingAndPreviewingNeedReadAndManage()
    {
        var scene = await NewSceneAsync();
        using var reader = scene.Tenant.Client(PayrollPermissions.PeriodRead);
        using var manager = scene.Tenant.Client(PayrollPermissions.PeriodManage);
        var body = Body("2026-12-02", "2026-12-04");

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(AbsencesUrl(scene), body, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync(AbsencesUrl(scene), body, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"{AbsencesUrl(scene)}/preview", body, Ct)).StatusCode);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnotherTenantsEmployeeIs404()
    {
        var scene = await NewSceneAsync();
        var foreign = await NewSceneAsync();

        var list = await scene.Tenant.Payroll.GetAsync(AbsencesUrl(scene, employeeId: foreign.EmployeeId), Ct);
        var create = await scene.Tenant.Payroll.PostAsJsonAsync(
            AbsencesUrl(scene, employeeId: foreign.EmployeeId), Body("2026-12-02", "2026-12-04"), Ct);

        await ProblemAsync(list, HttpStatusCode.NotFound, "payroll.employee.not_found");
        await ProblemAsync(create, HttpStatusCode.NotFound, "payroll.employee.not_found");
        scene.Tenant.Dispose();
        foreign.Tenant.Dispose();
    }

    [Fact]
    public async Task ARouteOfAnotherTenantIs403InEveryVerb()
    {
        var scene = await NewSceneAsync();
        var foreign = await NewSceneAsync();
        var foreignUrl = AbsencesUrl(foreign);
        var theirs = Single(await CreateAsync(foreign, Body("2026-12-02", "2026-12-04")));
        var theirsId = theirs.GetProperty("id").GetGuid();

        var list = await scene.Tenant.Payroll.GetAsync(foreignUrl, Ct);
        var preview = await scene.Tenant.Payroll.PostAsJsonAsync($"{foreignUrl}/preview", Body("2026-12-02", "2026-12-04"), Ct);
        var create = await scene.Tenant.Payroll.PostAsJsonAsync(foreignUrl, Body("2026-12-08", "2026-12-09"), Ct);
        var update = await PutAsync(scene.Tenant.Payroll, $"{foreignUrl}/{theirsId}", Body("2026-12-02", "2026-12-05"), Etag(theirs));
        using var deleteRequest = new HttpRequestMessage(HttpMethod.Delete, $"{foreignUrl}/{theirsId}");
        deleteRequest.Headers.TryAddWithoutValidation("If-Match", Etag(theirs));
        var delete = await scene.Tenant.Payroll.SendAsync(deleteRequest, Ct);

        Assert.All(
            new[] { list, preview, create, update, delete },
            response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        scene.Tenant.Dispose();
        foreign.Tenant.Dispose();
    }

    [Fact]
    public async Task PreviewCountsThePayrollDaysAndWhoPays()
    {
        var scene = await NewSceneAsync();

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("2026-12-10", "2026-12-20", notes: "ignored"), Ct);

        var preview = await OkAsync(response);
        Assert.Equal(
            [("2026-12-01", "2026-12-15", 6), ("2026-12-16", "2026-12-31", 5)],
            preview.GetProperty("quincenas").EnumerateArray().Select(item => (
                item.GetProperty("startDate").GetString()!, item.GetProperty("endDate").GetString()!, item.GetProperty("days").GetInt32())));
        Assert.Equal([("Employer", 2), ("Eps", 9)], PaidBy(preview));
        Assert.Equal(1, preview.GetProperty("firstDayNumber").GetInt32());
        // The base is the salary: 11 days of 3,000,000 × 66.67 % ÷ 30 = 66,670 each.
        Assert.Equal(733_370m, preview.GetProperty("estimatedAmount").GetDecimal());
        Assert.Equal(0, (await OkAsync(await scene.Tenant.Payroll.GetAsync(AbsencesUrl(scene), Ct))).GetArrayLength());
        scene.Tenant.Dispose();
    }

    // The defaults of the company except the top-up: the only thing the save changes (spec 2026-12-13).
    private static async Task SaveTopUpAsync(Scene scene)
    {
        var response = await PutAsync(
            scene.Tenant.Payroll,
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/settings",
            new
            {
                transportFrequency = "Biweekly",
                transportCapBase = "SalaryAndSalaryIncome",
                overtimeBase = "SalaryOnly",
                exonerated = true,
                dualControl = false,
                generalIllnessTopUp = "FirstTwoDays",
            },
            "\"0\"");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    // 14 to 18 December is 133,340 + 200,010 of legal subsidy; days 1 and 2 (14 and 15) are completed up to 2 × 100,000: 66,660 more.
    [Fact]
    public async Task ThePreviewIncludesTheTopUp()
    {
        var scene = await NewSceneAsync();
        async Task<decimal> EstimateAsync() => (await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("2026-12-14", "2026-12-18"), Ct))).GetProperty("estimatedAmount").GetDecimal();

        var without = await EstimateAsync();
        await SaveTopUpAsync(scene);
        var with = await EstimateAsync();

        Assert.Equal((333_350m, 400_010m), (without, with));
        scene.Tenant.Dispose();
    }

    // --- The top-up exception (spec 2026-12-14) ---

    private const string TopUpReason = "Política interna de prueba";

    private static object TopUpBody(
        string start, string end, string? choice, string? reason, string type = "GeneralIllness", Guid? extensionOf = null) =>
        new { type, startDate = start, endDate = end, extensionOf, previousMonthIbc = (decimal?)null, notes = (string?)null, topUpChoice = choice, topUpReason = reason };

    private static JsonElement ById(JsonElement list, Guid id) =>
        list.EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == id);

    private static JsonElement TopUpOf(JsonElement absence) => absence.GetProperty("topUp");

    [Fact]
    public async Task TheTopUpFollowsTheCompanyUntilChosenAndIsNullWhereItDoesNotApply()
    {
        var scene = await NewSceneAsync();
        var illness = ByStart(await CreateAsync(scene, Body("2026-12-14", "2026-12-18")), "2026-12-14");
        var accident = ByStart(await CreateAsync(scene, Body("2026-12-02", "2026-12-04", type: "WorkAccident")), "2026-12-02");
        var list = await CreateAsync(scene, Body("2026-12-21", "2026-12-22", type: "WorkAccident", extensionOf: accident.GetProperty("id").GetGuid()));

        var topUp = TopUpOf(illness);
        Assert.Equal(("CompanyPolicy", JsonValueKind.Null, "None"), (
            topUp.GetProperty("choice").GetString(), topUp.GetProperty("reason").ValueKind, topUp.GetProperty("companySetting").GetString()));
        Assert.Equal(JsonValueKind.Null, TopUpOf(ByStart(list, "2026-12-02")).ValueKind);
        Assert.Equal(JsonValueKind.Null, TopUpOf(ByStart(list, "2026-12-21")).ValueKind);

        await SaveTopUpAsync(scene);
        var after = await OkAsync(await scene.Tenant.Payroll.GetAsync(AbsencesUrl(scene), Ct));
        Assert.Equal("FirstTwoDays", TopUpOf(ByStart(after, "2026-12-14")).GetProperty("companySetting").GetString());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ThePutSavesAnExplicitChoiceThatSurvivesTheCompanyPolicy()
    {
        var scene = await NewSceneAsync();
        var absence = Single(await CreateAsync(scene, Body("2026-12-14", "2026-12-18")));
        var id = absence.GetProperty("id").GetGuid();
        var body = TopUpBody("2026-12-14", "2026-12-18", "None", TopUpReason);

        using var request = new HttpRequestMessage(HttpMethod.Put, $"{AbsencesUrl(scene)}/{id}") { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", Etag(absence));
        var response = await scene.Tenant.Payroll.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("PayrollAbsences_put_top_up_choice.json", request, body, response);
        var saved = Single(await OkAsync(response));

        Assert.Equal(("None", TopUpReason, 2L), (
            TopUpOf(saved).GetProperty("choice").GetString(), TopUpOf(saved).GetProperty("reason").GetString(), saved.GetProperty("version").GetInt64()));

        await SaveTopUpAsync(scene);
        var after = Single(await OkAsync(await scene.Tenant.Payroll.GetAsync(AbsencesUrl(scene), Ct)));
        Assert.Equal(("None", "FirstTwoDays"), (
            TopUpOf(after).GetProperty("choice").GetString(), TopUpOf(after).GetProperty("companySetting").GetString()));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task APutWithoutTheFieldsKeepsTheChoiceAndChangingTypeOrChainClearsIt()
    {
        var scene = await NewSceneAsync();
        var created = Single(await CreateAsync(scene, TopUpBody("2026-12-14", "2026-12-18", "FirstTwoDays", TopUpReason)));
        var id = created.GetProperty("id").GetGuid();

        var longer = Single(await OkAsync(await UpdateAsync(scene, id, Body("2026-12-14", "2026-12-19"), Etag(created))));
        Assert.Equal(("FirstTwoDays", TopUpReason), (TopUpOf(longer).GetProperty("choice").GetString(), TopUpOf(longer).GetProperty("reason").GetString()));

        var accident = Single(await OkAsync(await UpdateAsync(scene, id, Body("2026-12-14", "2026-12-19", type: "WorkAccident"), Etag(longer))));
        Assert.Equal(JsonValueKind.Null, TopUpOf(accident).ValueKind);

        var back = Single(await OkAsync(await UpdateAsync(scene, id, Body("2026-12-14", "2026-12-19"), Etag(accident))));
        Assert.Equal(("CompanyPolicy", JsonValueKind.Null), (TopUpOf(back).GetProperty("choice").GetString(), TopUpOf(back).GetProperty("reason").ValueKind));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task APutThatMakesTheAbsenceAnExtensionClearsTheChoice()
    {
        var scene = await NewSceneAsync();
        var first = ByStart(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")), "2026-12-02");
        var second = ByStart(await CreateAsync(scene, TopUpBody("2026-12-08", "2026-12-09", "FirstTwoDays", TopUpReason)), "2026-12-08");
        var secondId = second.GetProperty("id").GetGuid();

        var extension = ById(
            await OkAsync(await UpdateAsync(
                scene, secondId, Body("2026-12-08", "2026-12-09", extensionOf: first.GetProperty("id").GetGuid()), Etag(second))),
            secondId);
        Assert.Equal(JsonValueKind.Null, TopUpOf(extension).ValueKind);

        var initial = ById(await OkAsync(await UpdateAsync(scene, secondId, Body("2026-12-08", "2026-12-09"), Etag(extension))), secondId);
        Assert.Equal("CompanyPolicy", TopUpOf(initial).GetProperty("choice").GetString());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AWrongChoiceOrReasonIs422OnItsField()
    {
        var scene = await NewSceneAsync();
        var absence = Single(await CreateAsync(scene, Body("2026-12-14", "2026-12-18")));
        var first = ByStart(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")), "2026-12-02");

        var body = TopUpBody("2026-12-14", "2026-12-18", "FirstTwoDays", null);
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{AbsencesUrl(scene)}/{absence.GetProperty("id").GetGuid()}") { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", Etag(absence));
        var withoutReason = await scene.Tenant.Payroll.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("PayrollAbsences_put_top_up_without_reason_422.json", request, body, withoutReason);
        Assert.True(HasError(await ProblemAsync(withoutReason, HttpStatusCode.UnprocessableEntity, "validation.failed"), "topUpReason"));

        var tooLong = await ProblemAsync(
            await CreateRawAsync(scene, TopUpBody("2026-12-21", "2026-12-22", "FirstTwoDays", new string('x', 201))),
            HttpStatusCode.UnprocessableEntity, "validation.failed");
        var unknown = await ProblemAsync(
            await CreateRawAsync(scene, TopUpBody("2026-12-21", "2026-12-22", "Always", TopUpReason)),
            HttpStatusCode.UnprocessableEntity, "validation.failed");
        var accident = await ProblemAsync(
            await CreateRawAsync(scene, TopUpBody("2026-12-21", "2026-12-22", "FirstTwoDays", TopUpReason, type: "WorkAccident")),
            HttpStatusCode.UnprocessableEntity, "validation.failed");
        var extension = await ProblemAsync(
            await CreateRawAsync(scene, TopUpBody("2026-12-08", "2026-12-09", "FirstTwoDays", TopUpReason, extensionOf: first.GetProperty("id").GetGuid())),
            HttpStatusCode.UnprocessableEntity, "validation.failed");

        Assert.True(HasError(tooLong, "topUpReason"));
        Assert.True(HasError(unknown, "topUpChoice"));
        Assert.True(HasError(accident, "topUpChoice"));
        Assert.True(HasError(extension, "topUpChoice"));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task TheAuditNamesTheChoiceButNeverTheReason()
    {
        var scene = await NewSceneAsync();
        var created = Single(await CreateAsync(scene, TopUpBody("2026-12-02", "2026-12-04", "FirstTwoDays", "Motivo reservado de prueba")));
        var id = created.GetProperty("id").GetGuid();
        await OkAsync(await UpdateAsync(scene, id, TopUpBody("2026-12-02", "2026-12-04", "None", "Otro motivo de prueba"), Etag(created)));

        var fields = await AuditFieldsAsync(id);

        Assert.Equal(2, fields.Count);
        Assert.All(fields, text =>
        {
            Assert.Contains("topUpChoice", text, StringComparison.Ordinal);
            Assert.Contains("topUpReason", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Motivo reservado", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Otro motivo", text, StringComparison.Ordinal);
            Assert.DoesNotContain("FirstTwoDays", text, StringComparison.Ordinal);
            Assert.DoesNotContain("None", text, StringComparison.Ordinal);
        });
        scene.Tenant.Dispose();
    }

    private static object PreviewBody(
        string start, string end, string? choice = null, Guid? absenceId = null, string type = "GeneralIllness", Guid? extensionOf = null) =>
        new { type, startDate = start, endDate = end, extensionOf, previousMonthIbc = (decimal?)null, notes = (string?)null, absenceId, topUpChoice = choice };

    private static async Task<JsonElement> PreviewAsync(Scene scene, object body) =>
        await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync($"{AbsencesUrl(scene)}/preview", body, Ct));

    // Company without top-up: 133,340 + 200,010 of legal subsidy, plus 66,660 of days 1 and 2 only when the choice completes them.
    [Fact]
    public async Task ThePreviewFollowsTheChoice()
    {
        var scene = await NewSceneAsync();
        var chosen = PreviewBody("2026-12-14", "2026-12-18", "FirstTwoDays");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{AbsencesUrl(scene)}/preview") { Content = JsonContent.Create(chosen) };
        var response = await scene.Tenant.Payroll.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("PayrollAbsences_preview_top_up_choice.json", request, chosen, response);
        var first = await OkAsync(response);
        Assert.Equal((400_010m, "None"), (first.GetProperty("estimatedAmount").GetDecimal(), first.GetProperty("companyTopUp").GetString()));

        await SaveTopUpAsync(scene);
        var none = await PreviewAsync(scene, PreviewBody("2026-12-14", "2026-12-18", "None"));
        Assert.Equal((333_350m, "FirstTwoDays"), (none.GetProperty("estimatedAmount").GetDecimal(), none.GetProperty("companyTopUp").GetString()));
        var absent = await PreviewAsync(scene, PreviewBody("2026-12-14", "2026-12-18"));
        Assert.Equal(400_010m, absent.GetProperty("estimatedAmount").GetDecimal());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ThePreviewOfASavedAbsenceKeepsItsChoiceWhenTheFieldIsAbsent()
    {
        var scene = await NewSceneAsync();
        var saved = Single(await CreateAsync(scene, TopUpBody("2026-12-14", "2026-12-18", "FirstTwoDays", TopUpReason)));

        var preview = await PreviewAsync(scene, PreviewBody("2026-12-14", "2026-12-18", absenceId: saved.GetProperty("id").GetGuid()));

        Assert.Equal(400_010m, preview.GetProperty("estimatedAmount").GetDecimal());
        scene.Tenant.Dispose();
    }

    // The one-day initial (15 December) pays 66,670 and completes 33,330; its extension (16 to 18) pays 3 × 66,670 and day 2 completes 33,330.
    [Fact]
    public async Task ThePreviewOfAnExtensionFollowsItsInitial()
    {
        var scene = await NewSceneAsync();
        var initial = ByStart(await CreateAsync(scene, TopUpBody("2026-12-15", "2026-12-15", "FirstTwoDays", TopUpReason)), "2026-12-15");
        var initialId = initial.GetProperty("id").GetGuid();

        var preview = await PreviewAsync(scene, PreviewBody("2026-12-16", "2026-12-18", extensionOf: initialId));
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("companyTopUp").ValueKind);
        Assert.Equal(233_340m, preview.GetProperty("estimatedAmount").GetDecimal());

        var rejected = await ProblemAsync(
            await scene.Tenant.Payroll.PostAsJsonAsync(
                $"{AbsencesUrl(scene)}/preview", PreviewBody("2026-12-16", "2026-12-18", "None", extensionOf: initialId), Ct),
            HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(HasError(rejected, "topUpChoice"));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task PreviewOfAnExtensionContinuesTheDayNumber()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("2026-12-05", "2026-12-08", extensionOf: first.GetProperty("id").GetGuid()), Ct);

        var preview = await OkAsync(response);
        Assert.Equal(4, preview.GetProperty("firstDayNumber").GetInt32());
        Assert.Equal([("Eps", 4)], PaidBy(preview));
        scene.Tenant.Dispose();
    }

    // Editing the first of a chain: its own dates overlap the candidate, so it leaves the set and its extension would be orphaned.
    [Fact]
    public async Task PreviewWithTheIdOfASavedAbsenceKeepsItsExtensionsChained()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));
        var firstId = first.GetProperty("id").GetGuid();
        await CreateAsync(scene, Body("2026-12-05", "2026-12-08", extensionOf: firstId));

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("2026-12-02", "2026-12-03", absenceId: firstId), Ct);

        var preview = await OkAsync(response);
        Assert.Equal([("Employer", 2)], PaidBy(preview));
        Assert.Equal(1, preview.GetProperty("firstDayNumber").GetInt32());
        scene.Tenant.Dispose();
    }

    // Editing moves the saved absence to dates it does not overlap: it must not stay in the set next to its own candidate.
    [Fact]
    public async Task PreviewWithTheIdOfASavedAbsenceMovedElsewhereReplacesIt()
    {
        var scene = await NewSceneAsync();
        var saved = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));

        var preview = await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview",
            Body("2026-12-10", "2026-12-12", absenceId: saved.GetProperty("id").GetGuid()),
            Ct));

        Assert.Equal([("Employer", 2), ("Eps", 1)], PaidBy(preview));
        Assert.Equal(1, preview.GetProperty("firstDayNumber").GetInt32());
        Assert.Equal(1, (await OkAsync(await scene.Tenant.Payroll.GetAsync(AbsencesUrl(scene), Ct))).GetArrayLength());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task PreviewWithTheIdOfAChainedAbsenceKeepsTheChain()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));
        var firstId = first.GetProperty("id").GetGuid();
        var second = (await CreateAsync(scene, Body("2026-12-05", "2026-12-08", extensionOf: firstId)))
            .EnumerateArray().Single(item => item.GetProperty("id").GetGuid() != firstId);

        // Shortening the extension: its ordinal still continues the first one's days.
        var preview = await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview",
            Body("2026-12-05", "2026-12-06", extensionOf: firstId, absenceId: second.GetProperty("id").GetGuid()),
            Ct));

        Assert.Equal(4, preview.GetProperty("firstDayNumber").GetInt32());
        Assert.Equal([("Eps", 2)], PaidBy(preview));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task PreviewWithAnAbsenceIdThatIsNotTheEmployeesIs404()
    {
        var scene = await NewSceneAsync();
        var other = await NewSceneAsync();
        var theirs = Single(await CreateAsync(other, Body("2026-12-02", "2026-12-04"))).GetProperty("id").GetGuid();

        var inexistent = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("2026-12-10", "2026-12-12", absenceId: Guid.NewGuid()), Ct);
        var ofAnotherEmployee = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("2026-12-10", "2026-12-12", absenceId: theirs), Ct);

        await ProblemAsync(inexistent, HttpStatusCode.NotFound, "payroll.absence.not_found");
        await ProblemAsync(ofAnotherEmployee, HttpStatusCode.NotFound, "payroll.absence.not_found");
        scene.Tenant.Dispose();
        other.Tenant.Dispose();
    }

    [Fact]
    public async Task PreviewRejectsAnExtensionThatDoesNotFit()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview",
            Body("2026-12-05", "2026-12-08", type: "WorkAccident", extensionOf: first.GetProperty("id").GetGuid()),
            Ct);

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.absence.extension_invalid");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task PreviewOfAnUnpaidLeaveHasNoPayer()
    {
        var scene = await NewSceneAsync();

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("2026-12-02", "2026-12-04", type: "UnpaidLeave"), Ct);

        var preview = await OkAsync(response);
        Assert.Equal(0, preview.GetProperty("paidBy").GetArrayLength());
        Assert.Equal(3, preview.GetProperty("quincenas")[0].GetProperty("days").GetInt32());
        // A closed type has no amount to estimate.
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("estimatedAmount").ValueKind);
        scene.Tenant.Dispose();
    }

    // The estimate is what the quincenas would pay: the floor of three days of the minimum wage is 175,090.5 and a typed base of
    // 2,400,000 pays 2,400,000 × 66.67 % × 3 ÷ 30 = 160,008, under the floor. Day 181 leaves it without an estimate.
    [Theory]
    [InlineData("2026-12-02", "2026-12-04", "GeneralIllness", "2400000", "175091")]
    [InlineData("2026-12-02", "2026-12-04", "WorkAccident", "2400000", "240000")]
    [InlineData("2026-12-14", "2026-12-17", "PaidLeave", null, "400000")]
    [InlineData("2026-12-02", "2027-05-31", "GeneralIllness", null, null)]
    // Day 181 on 31 December, which the payroll month does not pay: the quincena is blocked anyway, so there is nothing to estimate.
    [InlineData("2026-07-04", "2026-12-31", "GeneralIllness", null, null)]
    public async Task PreviewEstimatesWhatTheQuincenasWouldPay(string start, string end, string type, string? ibc, string? expected)
    {
        var scene = await NewSceneAsync();

        var preview = await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview",
            Body(start, end, type: type, ibc: ibc is null ? null : decimal.Parse(ibc, CultureInfo.InvariantCulture)),
            Ct));

        var amount = preview.GetProperty("estimatedAmount");
        Assert.Equal(
            expected is null ? (decimal?)null : decimal.Parse(expected, CultureInfo.InvariantCulture),
            amount.ValueKind == JsonValueKind.Null ? (decimal?)null : amount.GetDecimal());
        scene.Tenant.Dispose();
    }

    // Without a typed IBC nor a month settled in QEP, the base is the salary of the scene, 3,000,000.
    [Theory]
    [InlineData("2026-12-10", "2026-12-20", "GeneralIllness", null, "3000000", "Salary")]
    [InlineData("2026-12-02", "2026-12-04", "GeneralIllness", "2400000", "2400000", "Typed")]
    [InlineData("2026-12-02", "2026-12-04", "WorkAccident", "2400000", "2400000", "Typed")]
    [InlineData("2026-12-14", "2026-12-17", "PaidLeave", "2400000", "2400000", "Typed")]
    public async Task PreviewReturnsTheBaseItUses(
        string start, string end, string type, string? ibc, string expectedIbc, string expectedSource)
    {
        var scene = await NewSceneAsync();

        var preview = await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview",
            Body(start, end, type: type, ibc: ibc is null ? null : decimal.Parse(ibc, CultureInfo.InvariantCulture)),
            Ct));

        Assert.Equal((decimal.Parse(expectedIbc, CultureInfo.InvariantCulture), 30, expectedSource), BaseOf(preview));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task PreviewOfAnAbsenceShowsItsBase()
    {
        var scene = await NewSceneAsync();
        var body = Body("2026-12-10", "2026-12-20");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{AbsencesUrl(scene)}/preview") { Content = JsonContent.Create(body) };
        var response = await scene.Tenant.Payroll.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("payroll_absence_preview_base.json", request, body, response);
        var preview = await OkAsync(response);

        Assert.Equal((3_000_000m, 30, "Salary"), BaseOf(preview));
        Assert.Equal(733_370m, preview.GetProperty("estimatedAmount").GetDecimal());
        scene.Tenant.Dispose();
    }

    // The base belongs to the first link of the chain: what the extension types does not count.
    [Fact]
    public async Task PreviewOfAnExtensionShowsTheBaseOfItsChain()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04", ibc: 2_400_000m)));

        var preview = await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview",
            Body("2026-12-05", "2026-12-08", extensionOf: first.GetProperty("id").GetGuid(), ibc: 9_000_000m),
            Ct));

        Assert.Equal((2_400_000m, 30, "Typed"), BaseOf(preview));
        scene.Tenant.Dispose();
    }

    // 25 × 1,750,905 = 43,772,625. Three days of a work accident pay 100 % of it: 43,772,625 × 3 ÷ 30 = 4,377,262.5, to the peso.
    [Fact]
    public async Task PreviewShowsTheBaseCappedAtTwentyFiveSmmlv()
    {
        var scene = await NewSceneAsync();

        var preview = await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("2026-12-02", "2026-12-04", type: "WorkAccident", ibc: 60_000_000m), Ct));

        Assert.Equal((43_772_625m, 30, "Typed"), BaseOf(preview));
        Assert.Equal(4_377_263m, preview.GetProperty("estimatedAmount").GetDecimal());
        scene.Tenant.Dispose();
    }

    [Theory]
    [InlineData("UnpaidLeave")]
    [InlineData("Maternity")]
    [InlineData("Paternity")]
    public async Task PreviewOfATypeThePayrollDoesNotLiquidateHasNoBase(string type)
    {
        var scene = await NewSceneAsync();

        var preview = await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("2026-12-02", "2026-12-04", type: type), Ct));

        Assert.Equal(JsonValueKind.Null, preview.GetProperty("base").ValueKind);
        scene.Tenant.Dispose();
    }

    // Days 1 to 180 are liquidated with that base, even if day 181 leaves the whole absence without an estimate.
    [Fact]
    public async Task PreviewOfAnIllnessThatReachesDay181KeepsItsBase()
    {
        var scene = await NewSceneAsync();

        var preview = await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("2026-12-02", "2027-05-31"), Ct));

        Assert.Equal(JsonValueKind.Null, preview.GetProperty("estimatedAmount").ValueKind);
        Assert.Equal((3_000_000m, 30, "Salary"), BaseOf(preview));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task PreviewInAYearWithoutLegalValuesHasNoBase()
    {
        var scene = await NewSceneAsync();

        var preview = await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("2031-03-01", "2031-03-05"), Ct));

        Assert.Equal(JsonValueKind.Null, preview.GetProperty("base").ValueKind);
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("estimatedAmount").ValueKind);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task PreviewOfAnAbsenceAtTheEndOfTimeDoesNotFail500()
    {
        var scene = await NewSceneAsync();

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{AbsencesUrl(scene)}/preview", Body("9999-12-31", "9999-12-31"), Ct);

        Assert.True((int)response.StatusCode < 500, await BodyAsync(response));
        scene.Tenant.Dispose();
    }

    // --- Validation and rules of the dates ---

    [Fact]
    public async Task AnInvalidBodyIs422WithTheFields()
    {
        var scene = await NewSceneAsync();

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(AbsencesUrl(scene), new { type = "Flu", startDate = "2026-12-04" }, Ct);

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(HasError(problem, "type"));
        Assert.True(HasError(problem, "endDate"));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ABadRangeNotesOrIbcAre422WithTheField()
    {
        var scene = await NewSceneAsync();

        var backwards = await ProblemAsync(
            await CreateRawAsync(scene, Body("2026-12-08", "2026-12-04")), HttpStatusCode.UnprocessableEntity, "validation.failed");
        var tooLong = await ProblemAsync(
            await CreateRawAsync(scene, Body("2026-12-04", "9999-12-31")), HttpStatusCode.UnprocessableEntity, "validation.failed");
        var longNotes = await ProblemAsync(
            await CreateRawAsync(scene, Body("2026-12-02", "2026-12-04", notes: new string('x', 501))),
            HttpStatusCode.UnprocessableEntity,
            "validation.failed");
        var zeroIbc = await ProblemAsync(
            await CreateRawAsync(scene, Body("2026-12-02", "2026-12-04", ibc: 0m)), HttpStatusCode.UnprocessableEntity, "validation.failed");

        Assert.True(HasError(backwards, "endDate"));
        Assert.True(HasError(tooLong, "endDate"));
        Assert.True(HasError(longNotes, "notes"));
        Assert.True(HasError(zeroIbc, "previousMonthIbc"));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnIbcOutOfRangeOrWithThreeDecimalsIs422WithTheField()
    {
        var scene = await NewSceneAsync();

        var huge = await ProblemAsync(
            await CreateRawAsync(scene, Body("2026-12-02", "2026-12-04", ibc: 100_000_000_000_000_000m)),
            HttpStatusCode.UnprocessableEntity,
            "validation.failed");
        var decimals = await ProblemAsync(
            await CreateRawAsync(scene, Body("2026-12-02", "2026-12-04", ibc: 2_800_000.123m)),
            HttpStatusCode.UnprocessableEntity,
            "validation.failed");

        Assert.True(HasError(huge, "previousMonthIbc"));
        Assert.True(HasError(decimals, "previousMonthIbc"));
        Assert.Equal(0, (await OkAsync(await scene.Tenant.Payroll.GetAsync(AbsencesUrl(scene), Ct))).GetArrayLength());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task EditingOnlyTheNotesDoesNotRevalidateTheContract()
    {
        var scene = await NewSceneAsync();
        var absence = Single(await CreateAsync(scene, Body("2026-12-10", "2026-12-20")));
        var id = absence.GetProperty("id").GetGuid();
        // Hr ends the contract in the middle of the absence: the dates no longer fit, but the notes can still be corrected.
        await TerminateAsync(scene, "2026-12-15");

        var notes = await UpdateAsync(scene, id, Body("2026-12-10", "2026-12-20", notes: "Corregida"), Etag(absence));
        var dates = await UpdateAsync(scene, id, Body("2026-12-10", "2026-12-21", notes: "Corregida"), "\"2\"");

        var list = await OkAsync(notes);
        Assert.Equal("Corregida", Single(list).GetProperty("notes").GetString());
        await ProblemAsync(dates, HttpStatusCode.UnprocessableEntity, "payroll.absence.outside_contract");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task EditingOnlyTheNotesOfAnInactiveCompanyIsStillRejected()
    {
        var scene = await NewSceneAsync();
        var absence = Single(await CreateAsync(scene, Body("2026-12-10", "2026-12-12")));
        await DeactivateCompanyAsync(scene.Tenant.Admin, scene.Tenant.Id, scene.Setup.Company.Id);

        var response = await UpdateAsync(scene, absence.GetProperty("id").GetGuid(), Body("2026-12-10", "2026-12-12", notes: "x"), Etag(absence));

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.company.inactive");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnAbsenceOverAVacationIs409WithTheAbsenceCode()
    {
        var scene = await NewSceneAsync();
        var vacationsUrl = $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/vacations";
        var vacation = await scene.Tenant.Payroll.PostAsJsonAsync(
            vacationsUrl, new { origin = "Qep", startDate = "2026-12-09", endDate = "2026-12-10" }, Ct);
        Assert.Equal(HttpStatusCode.Created, vacation.StatusCode);
        var beside = Single(await CreateAsync(scene, Body("2026-12-16", "2026-12-18")));

        var post = await CreateRawAsync(scene, Body("2026-12-10", "2026-12-12"));
        var put = await UpdateAsync(scene, beside.GetProperty("id").GetGuid(), Body("2026-12-10", "2026-12-18"), Etag(beside));

        await ProblemAsync(post, HttpStatusCode.Conflict, "payroll.absence.overlap");
        await ProblemAsync(put, HttpStatusCode.Conflict, "payroll.absence.overlap");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AVacationOverAnAbsenceSaysAbsenceInItsMessage()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-16", "2026-12-18"));

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/vacations",
            new { origin = "Qep", startDate = "2026-12-14", endDate = "2026-12-17" },
            Ct);

        var problem = await ProblemAsync(response, HttpStatusCode.Conflict, "payroll.vacation.overlap");
        Assert.Contains("absence", problem.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task CanDeleteIsFalseWhenTheAbsenceHasAnExtension()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));

        var list = await CreateAsync(scene, Body("2026-12-05", "2026-12-08", extensionOf: first.GetProperty("id").GetGuid()));

        var previous = ByStart(list, "2026-12-02");
        var extension = ByStart(list, "2026-12-05");
        Assert.False(previous.GetProperty("can").GetProperty("delete").GetBoolean());
        Assert.True(previous.GetProperty("can").GetProperty("update").GetBoolean());
        Assert.True(extension.GetProperty("can").GetProperty("delete").GetBoolean());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnAbsenceOutsideTheContractIs422()
    {
        var scene = await NewSceneAsync();
        await TerminateAsync(scene, "2026-12-31");

        var response = await CreateRawAsync(scene, Body("2026-12-28", "2027-01-03"));

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.absence.outside_contract");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnAbsenceBeforeTheContractIs422()
    {
        var scene = await NewSceneAsync(startDate: "2026-12-10");

        var response = await CreateRawAsync(scene, Body("2026-12-05", "2026-12-12"));

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.absence.outside_contract");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnEmployeeThePeriodExcludesCannotRegister()
    {
        var scene = await NewSceneAsync(salaryType: "Integral", amount: 25_000_000m);

        var response = await CreateRawAsync(scene, Body("2026-12-02", "2026-12-04"));

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.employee.not_liquidable");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnInactiveCompanyCannotRegister()
    {
        var scene = await NewSceneAsync();
        await DeactivateCompanyAsync(scene.Tenant.Admin, scene.Tenant.Id, scene.Setup.Company.Id);

        var response = await CreateRawAsync(scene, Body("2026-12-02", "2026-12-04"));

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.company.inactive");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnAbsenceInAYearWithoutLegalValuesIsAllowed()
    {
        var scene = await NewSceneAsync();
        // The precondition: there are no legal values for that date, so the exclusion by minimum wage cannot be evaluated.
        await using (var scope = _fixture.Factory.Services.CreateAsyncScope())
        {
            var missing = await Assert.ThrowsAsync<PayrollDomainException>(() => scope.ServiceProvider
                .GetRequiredService<IPayrollLegalValues>().ResolveAsync(new DateOnly(2031, 3, 1), Ct));
            Assert.Equal(PayrollErrorCodes.LegalParameterMissing, missing.Code);
        }

        var list = await CreateAsync(scene, Body("2031-03-01", "2031-03-05"));

        Assert.Equal("2031-03-01", Single(list).GetProperty("startDate").GetString());
        scene.Tenant.Dispose();
    }

    // --- Writing ---

    [Fact]
    public async Task CreateAnswersTheWholeList()
    {
        var scene = await NewSceneAsync();

        var list = await CreateAsync(scene, Body("2026-12-02", "2026-12-04", ibc: 2_900_000m, notes: "Reposo indicado"));

        var absence = Single(list);
        Assert.Equal(("GeneralIllness", "2026-12-02", "2026-12-04"), (
            absence.GetProperty("type").GetString(), absence.GetProperty("startDate").GetString(), absence.GetProperty("endDate").GetString()));
        Assert.Equal(scene.EmployeeId, absence.GetProperty("employeeId").GetGuid());
        Assert.Equal(JsonValueKind.Null, absence.GetProperty("extensionOf").ValueKind);
        Assert.Equal(2_900_000m, absence.GetProperty("previousMonthIbc").GetDecimal());
        Assert.Equal("Reposo indicado", absence.GetProperty("notes").GetString());
        Assert.Equal(
            [("2026-12-01", "2026-12-15", 3)],
            absence.GetProperty("quincenas").EnumerateArray().Select(item => (
                item.GetProperty("startDate").GetString()!, item.GetProperty("endDate").GetString()!, item.GetProperty("days").GetInt32())));
        Assert.Equal([("Employer", 2), ("Eps", 1)], PaidBy(absence));
        Assert.True(absence.GetProperty("can").GetProperty("update").GetBoolean());
        Assert.True(absence.GetProperty("can").GetProperty("delete").GetBoolean());
        Assert.Equal(1, absence.GetProperty("version").GetInt64());
        Assert.Equal(1, await CountAuditEntriesAsync(_fixture.Factory, PayrollAuditActions.AbsenceCreated, absence.GetProperty("id").GetString()!));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task TheListComesMostRecentFirst()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-02", "2026-12-04"));

        var list = await CreateAsync(scene, Body("2026-12-14", "2026-12-18", type: "PaidLeave"));

        Assert.Equal(["2026-12-14", "2026-12-02"], list.EnumerateArray().Select(item => item.GetProperty("startDate").GetString()));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task TheAuditNamesFieldsButNeverTheTypeOrTheNotes()
    {
        var scene = await NewSceneAsync();
        var created = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04", ibc: 2_900_000m, notes: "Diagnostico reservado")));
        var id = created.GetProperty("id").GetGuid();
        await OkAsync(await UpdateAsync(
            scene, id, Body("2026-12-02", "2026-12-06", type: "WorkAccident", ibc: 3_000_000m, notes: "Otro texto"), Etag(created)));

        var fields = await AuditFieldsAsync(id);

        Assert.Equal(2, fields.Count);
        Assert.DoesNotContain(fields, text =>
            text.Contains("type", StringComparison.OrdinalIgnoreCase)
            || text.Contains("notes", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Diagnostico", StringComparison.Ordinal)
            || text.Contains("Otro texto", StringComparison.Ordinal)
            || text.Contains("WorkAccident", StringComparison.Ordinal));
        Assert.Contains(fields, text => text.Contains("endDate", StringComparison.Ordinal));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task UpdateNeedsIfMatchAndAFreshVersion()
    {
        var scene = await NewSceneAsync();
        var absence = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));
        var id = absence.GetProperty("id").GetGuid();

        var missing = await UpdateAsync(scene, id, Body("2026-12-02", "2026-12-05"), ifMatch: null);
        var stale = await UpdateAsync(scene, id, Body("2026-12-02", "2026-12-05"), "\"7\"");

        Assert.Equal((HttpStatusCode)428, missing.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task UpdateChangesTheAbsenceAndAnswersTheList()
    {
        var scene = await NewSceneAsync();
        var absence = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));
        var id = absence.GetProperty("id").GetGuid();

        var list = await OkAsync(await UpdateAsync(
            scene, id, Body("2026-12-02", "2026-12-08", type: "WorkAccident", ibc: 2_900_000m), Etag(absence)));

        var updated = Single(list);
        Assert.Equal(("WorkAccident", "2026-12-08", 2L, 2_900_000m), (
            updated.GetProperty("type").GetString(), updated.GetProperty("endDate").GetString(),
            updated.GetProperty("version").GetInt64(), updated.GetProperty("previousMonthIbc").GetDecimal()));
        Assert.Equal([("Arl", 7)], PaidBy(updated));
        Assert.Equal(1, await CountAuditEntriesAsync(_fixture.Factory, PayrollAuditActions.AbsenceUpdated, id.ToString()));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task UpdateWithoutNotesClearsThem()
    {
        var scene = await NewSceneAsync();
        var absence = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04", notes: "Con texto")));

        var list = await OkAsync(await UpdateAsync(
            scene, absence.GetProperty("id").GetGuid(), Body("2026-12-02", "2026-12-04"), Etag(absence)));

        Assert.Equal(JsonValueKind.Null, Single(list).GetProperty("notes").ValueKind);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task UpdateOfAnotherEmployeesAbsenceIs404()
    {
        var scene = await NewSceneAsync();
        var other = EmployeeIdOf(await HireAsync(
            scene.Tenant, HireBody(scene.Setup, documentNumber: "2020304050", firstName: "Luis", restDays: ["Sunday"])));
        var theirs = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04"), employeeId: other));
        var id = theirs.GetProperty("id").GetGuid();

        var update = await UpdateAsync(scene, id, Body("2026-12-02", "2026-12-05"), Etag(theirs));
        var delete = await DeleteAsync(scene, id, Etag(theirs));

        await ProblemAsync(update, HttpStatusCode.NotFound, "payroll.absence.not_found");
        await ProblemAsync(delete, HttpStatusCode.NotFound, "payroll.absence.not_found");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task UpdateOfAnotherCompanysAbsenceIs404()
    {
        var scene = await NewSceneAsync();
        var otherCompany = await SeedSecondCompanyAsync(scene.Tenant);
        var id = await SaveRowAsync(
            scene.Tenant.Id, otherCompany.Company.Id, scene.EmployeeId, AbsenceType.GeneralIllness, "2026-12-02", "2026-12-04");

        var update = await UpdateAsync(scene, id.Value, Body("2026-12-02", "2026-12-05"), "\"1\"");
        var delete = await DeleteAsync(scene, id.Value, "\"1\"");

        await ProblemAsync(update, HttpStatusCode.NotFound, "payroll.absence.not_found");
        await ProblemAsync(delete, HttpStatusCode.NotFound, "payroll.absence.not_found");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task DeleteAnswersTheRemainingList()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-02", "2026-12-04"));
        var both = await CreateAsync(scene, Body("2026-12-14", "2026-12-18"));
        var first = ByStart(both, "2026-12-02");

        var rest = await OkAsync(await DeleteAsync(scene, first.GetProperty("id").GetGuid(), Etag(first)));

        Assert.Equal("2026-12-14", Single(rest).GetProperty("startDate").GetString());
        Assert.Equal(1, await CountAuditEntriesAsync(_fixture.Factory, PayrollAuditActions.AbsenceDeleted, first.GetProperty("id").GetString()!));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task DeleteNeedsIfMatch()
    {
        var scene = await NewSceneAsync();
        var absence = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));

        var response = await DeleteAsync(scene, absence.GetProperty("id").GetGuid(), ifMatch: null);

        Assert.Equal((HttpStatusCode)428, response.StatusCode);
        scene.Tenant.Dispose();
    }

    // --- Deleting the employee (A-5, owner 2026-12-03): an absence would be left orphan with its type and notes, health data ---

    [Fact]
    public async Task AnEmployeeWithAnAbsenceCannotBeDeletedUntilItIsGone()
    {
        var scene = await NewSceneAsync();
        var absence = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));
        var employeeUrl = $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}";

        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync(employeeUrl, Ct));
        var rejected = await scene.Tenant.Payroll.DeleteAsync(employeeUrl, Ct);

        Assert.False(detail.GetProperty("canDelete").GetBoolean());
        await ProblemAsync(rejected, HttpStatusCode.UnprocessableEntity, "hr.employee.not_deletable");

        await OkAsync(await DeleteAsync(scene, absence.GetProperty("id").GetGuid(), Etag(absence)));
        var detailAfter = await OkAsync(await scene.Tenant.Payroll.GetAsync(employeeUrl, Ct));
        var deleted = await scene.Tenant.Payroll.DeleteAsync(employeeUrl, Ct);

        Assert.True(detailAfter.GetProperty("canDelete").GetBoolean());
        Assert.True(deleted.StatusCode == HttpStatusCode.NoContent, await BodyAsync(deleted));
        scene.Tenant.Dispose();
    }

    // --- Overlaps ---

    [Fact]
    public async Task OverlappingAbsencesAre409()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-02", "2026-12-08"));

        var response = await CreateRawAsync(scene, Body("2026-12-08", "2026-12-10", type: "PaidLeave"));

        await ProblemAsync(response, HttpStatusCode.Conflict, "payroll.absence.overlap");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task UpdateIntoAnotherAbsenceIs409ButOverItsOwnDaysIsFine()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-02", "2026-12-04"));
        var list = await CreateAsync(scene, Body("2026-12-10", "2026-12-12", type: "PaidLeave"));
        var second = ByStart(list, "2026-12-10");
        var id = second.GetProperty("id").GetGuid();

        var overlapping = await UpdateAsync(scene, id, Body("2026-12-04", "2026-12-12", type: "PaidLeave"), Etag(second));
        var onItsOwn = await UpdateAsync(scene, id, Body("2026-12-09", "2026-12-13", type: "PaidLeave"), Etag(second));

        await ProblemAsync(overlapping, HttpStatusCode.Conflict, "payroll.absence.overlap");
        Assert.Equal(HttpStatusCode.OK, onItsOwn.StatusCode);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AVacationOverAnAbsenceIs409WithTheVacationCode()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-16", "2026-12-18"));

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/vacations",
            new { origin = "Qep", startDate = "2026-12-14", endDate = "2026-12-17" },
            Ct);

        await ProblemAsync(response, HttpStatusCode.Conflict, "payroll.vacation.overlap");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task EditingAVacationOverAnAbsenceIs409WithTheVacationCode()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-16", "2026-12-18"));
        var vacationsUrl = $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/vacations";
        var created = await scene.Tenant.Payroll.PostAsJsonAsync(
            vacationsUrl, new { origin = "Qep", startDate = "2026-12-09", endDate = "2026-12-10" }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var vacation = Single(await JsonOfAsync(created));

        var response = await PutAsync(
            scene.Tenant.Payroll,
            $"{vacationsUrl}/{vacation.GetProperty("id").GetGuid()}",
            new { origin = "Qep", startDate = "2026-12-09", endDate = "2026-12-17" },
            Etag(vacation));

        await ProblemAsync(response, HttpStatusCode.Conflict, "payroll.vacation.overlap");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AVacationBesideAnAbsenceIsAllowed()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-16", "2026-12-18"));

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/vacations",
            new { origin = "Qep", startDate = "2026-12-09", endDate = "2026-12-10" },
            Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        scene.Tenant.Dispose();
    }

    // Spec 2026-12-03: a compensated vacation is a payment, it takes no days. The absence keeps all of its own.
    [Fact]
    public async Task AbsenceOnCompensatedPaymentDayIsAccepted()
    {
        var scene = await NewSceneAsync();
        var compensated = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/vacations",
            new { kind = "Compensated", origin = "Qep", startDate = "2026-12-09", compensatedDays = 4m },
            Ct);
        Assert.True(compensated.StatusCode == HttpStatusCode.Created, await BodyAsync(compensated));

        var absence = Single(await CreateAsync(scene, Body("2026-12-08", "2026-12-10")));

        Assert.Equal([3], absence.GetProperty("quincenas").EnumerateArray().Select(item => item.GetProperty("days").GetInt32()));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task TheDatabaseRejectsAnOverlapEvenWhenTheHandlerCheckIsSkipped()
    {
        var scene = await NewSceneAsync();
        await SaveRowAsync(scene.Tenant.Id, scene.Setup.Company.Id, scene.EmployeeId, AbsenceType.GeneralIllness, "2026-12-02", "2026-12-08");

        var failure = await Assert.ThrowsAsync<ResourceConflictException>(() =>
            SaveRowAsync(scene.Tenant.Id, scene.Setup.Company.Id, scene.EmployeeId, AbsenceType.PaidLeave, "2026-12-08", "2026-12-10"));

        Assert.Equal("payroll.absence.overlap", failure.Code);
        scene.Tenant.Dispose();
    }

    // --- Chain of extensions ---

    [Fact]
    public async Task AnExtensionCarriesItsPreviousAndContinuesTheDays()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));

        var list = await CreateAsync(scene, Body("2026-12-05", "2026-12-08", extensionOf: first.GetProperty("id").GetGuid()));

        var extension = ByStart(list, "2026-12-05");
        Assert.Equal(first.GetProperty("id").GetGuid(), extension.GetProperty("extensionOf").GetGuid());
        Assert.Equal([("Eps", 4)], PaidBy(extension));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnExtensionThatDoesNotFollowItsPreviousIs422()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));
        var id = first.GetProperty("id").GetGuid();

        var otherType = await CreateRawAsync(scene, Body("2026-12-05", "2026-12-08", type: "WorkAccident", extensionOf: id));
        var maternity = await CreateRawAsync(scene, Body("2026-12-05", "2026-12-08", type: "Maternity", extensionOf: id));
        var tooFar = await CreateRawAsync(scene, Body("2027-01-10", "2027-01-12", extensionOf: id));
        var unknown = await CreateRawAsync(scene, Body("2026-12-05", "2026-12-08", extensionOf: Guid.NewGuid()));

        foreach (var response in new[] { otherType, maternity, tooFar, unknown })
        {
            await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.absence.extension_invalid");
        }

        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnInterruptionOfExactly30DaysStillExtends()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));

        // 30 calendar days of interruption (December 5 to January 3), the new one starting on January 4.
        var response = await CreateRawAsync(scene, Body("2027-01-04", "2027-01-06", extensionOf: first.GetProperty("id").GetGuid()));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task APreviousCannotHaveTwoExtensions()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));
        var id = first.GetProperty("id").GetGuid();
        await CreateAsync(scene, Body("2026-12-05", "2026-12-08", extensionOf: id));

        var response = await CreateRawAsync(scene, Body("2026-12-20", "2026-12-22", extensionOf: id));

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.absence.extension_invalid");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnAbsenceCannotExtendItself()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));
        var id = first.GetProperty("id").GetGuid();

        var response = await UpdateAsync(scene, id, Body("2026-12-02", "2026-12-04", extensionOf: id), Etag(first));

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.absence.extension_invalid");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AbsenceThatHasAnExtensionCannotBeDeleted()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));
        await CreateAsync(scene, Body("2026-12-05", "2026-12-08", extensionOf: first.GetProperty("id").GetGuid()));

        var response = await DeleteAsync(scene, first.GetProperty("id").GetGuid(), Etag(first));

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.absence.extension_invalid");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task EditingAPreviousSoThatTheChainBreaksIsRejected()
    {
        var scene = await NewSceneAsync();
        var first = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04")));
        var id = first.GetProperty("id").GetGuid();
        await CreateAsync(scene, Body("2026-12-05", "2026-12-08", extensionOf: id));

        // Ending on the 6th would overlap the extension, and another type would break «same type».
        var overlapping = await UpdateAsync(scene, id, Body("2026-12-02", "2026-12-06"), Etag(first));
        var otherType = await UpdateAsync(scene, id, Body("2026-12-02", "2026-12-04", type: "PaidLeave"), Etag(first));

        Assert.True(overlapping.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, await BodyAsync(overlapping));
        await ProblemAsync(otherType, HttpStatusCode.UnprocessableEntity, "payroll.absence.extension_invalid");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task TheDatabaseRejectsASecondExtensionOfTheSameAbsence()
    {
        var scene = await NewSceneAsync();
        var first = await SaveRowAsync(
            scene.Tenant.Id, scene.Setup.Company.Id, scene.EmployeeId, AbsenceType.GeneralIllness, "2026-12-02", "2026-12-04");
        await SaveRowAsync(
            scene.Tenant.Id, scene.Setup.Company.Id, scene.EmployeeId, AbsenceType.GeneralIllness, "2026-12-05", "2026-12-08", first);

        var failure = await Assert.ThrowsAsync<PayrollDomainException>(() =>
            SaveRowAsync(
                scene.Tenant.Id, scene.Setup.Company.Id, scene.EmployeeId, AbsenceType.GeneralIllness, "2026-12-20", "2026-12-22", first));

        Assert.Equal("payroll.absence.extension_invalid", failure.Code);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task TheDatabaseStopsDeletingAnAbsenceThatAnotherExtends()
    {
        var scene = await NewSceneAsync();
        var first = await SaveRowAsync(
            scene.Tenant.Id, scene.Setup.Company.Id, scene.EmployeeId, AbsenceType.GeneralIllness, "2026-12-02", "2026-12-04");
        await SaveRowAsync(
            scene.Tenant.Id, scene.Setup.Company.Id, scene.EmployeeId, AbsenceType.GeneralIllness, "2026-12-05", "2026-12-08", first);

        // Straight through the repository, skipping the handler's own check: the 23001 of the RESTRICT is what stops it.
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IAbsenceRepository>();
        repository.Remove((await repository.FindAsync(scene.Tenant.Id, first, Ct))!);
        var failure = await Assert.ThrowsAsync<PayrollDomainException>(() =>
            scope.ServiceProvider.GetRequiredService<IPayrollUnitOfWork>().SaveChangesAsync(Ct));

        Assert.Equal("payroll.absence.extension_invalid", failure.Code);
        scene.Tenant.Dispose();
    }

    // A row written straight through the repository: an absence of another company, or two that the handler would not let through.
    private async Task<AbsenceId> SaveRowAsync(
        Guid tenantId, Guid companyId, Guid employeeId, AbsenceType type, string start, string end, AbsenceId? extensionOf = null)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var id = AbsenceId.New();
        scope.ServiceProvider.GetRequiredService<IAbsenceRepository>().Add(Absence.Create(
            id, tenantId, companyId, employeeId, type, DateOnly.Parse(start, CultureInfo.InvariantCulture), DateOnly.Parse(end, CultureInfo.InvariantCulture), extensionOf, null, null,
            PayrollApiFixture.DefaultNow));
        await scope.ServiceProvider.GetRequiredService<IPayrollUnitOfWork>().SaveChangesAsync(Ct);
        return id;
    }

    private async Task<List<string>> AuditFieldsAsync(Guid absenceId)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT changed_fields::text FROM audit.entries WHERE resource_id = @id AND action LIKE 'payroll.absence.%'", connection);
        command.Parameters.AddWithValue("id", absenceId.ToString());
        var fields = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            fields.Add(reader.GetString(0));
        }

        return fields;
    }
}
