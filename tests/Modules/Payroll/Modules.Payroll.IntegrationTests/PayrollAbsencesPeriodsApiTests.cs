using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using Modules.Payroll.Infrastructure.Persistence;
using Qep.Testing;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Lo que una ausencia le hace a los períodos (spec 2026-12-03, «Períodos»): la liquidación de los tipos abiertos, el freno de los
/// cerrados (nunca se liquida a medias), desactualizar Liquidadas y Reabiertas, rechazar en Aprobadas y Cerradas lo que la quincena
/// lee, y las ausencias en los dos detalles. El CRUD está en <see cref="PayrollAbsencesApiTests"/>. Datos inventados.
/// </summary>
public sealed class PayrollAbsencesPeriodsApiTests : IClassFixture<PayrollApiFixture>
{
    private static readonly DateTimeOffset SecondOfDecember = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset TwentiethOfDecember = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollAbsencesPeriodsApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private sealed record Scene(PayrollTenant Tenant, SeededSetup Setup, Guid EmployeeId, Guid PeriodId, Guid ContractId)
    {
        public string PeriodUrl => $"{Tenant.Url}/periods/{PeriodId}";
    }

    private async Task<Scene> NewSceneAsync(string salaryType = "Monthly", decimal amount = 3_000_000m)
    {
        var tenant = await NewTenantAsync(_fixture);
        await SeedIllnessRatesAsync(_fixture);
        var company = await SeedCompanyAsync(tenant, "Comercializadora QEP S.A.S.", "Principal", "Bodega", riskClass: "I");
        var area = await CreatedAsync(tenant.Payroll, $"{tenant.HrBase}/areas", new { name = "Operaciones" });
        var position = await CreatedAsync(tenant.Payroll, $"{tenant.HrBase}/positions", new { name = "Analista" });
        var setup = new SeededSetup(
            company.Company, company.SiteId, company.WorkplaceId, area.GetProperty("id").GetGuid(), position.GetProperty("id").GetGuid());
        var employee = await HireAsync(
            tenant, HireBody(setup, startDate: "2025-01-01", salaryType: salaryType, amount: amount, restDays: ["Saturday", "Sunday"]));

        _fixture.Clock.UtcNow = SecondOfDecember;
        var ensured = await tenant.Payroll.PostAsync($"{tenant.Url}/companies/{setup.Company.Id}/periods/ensure-current", null, Ct);
        Assert.True(ensured.StatusCode == HttpStatusCode.OK, await BodyAsync(ensured));
        var periodId = (await JsonOfAsync(ensured)).GetProperty("items")[0].GetProperty("id").GetGuid();
        return new Scene(tenant, setup, EmployeeIdOf(employee), periodId, employee.GetProperty("contract").GetProperty("id").GetGuid());
    }

    private static string AbsencesUrl(Scene scene) =>
        $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/absences";

    private static object Body(string start, string end, string type = "GeneralIllness", Guid? extensionOf = null, string? notes = null) =>
        new { type, startDate = start, endDate = end, extensionOf, previousMonthIbc = (decimal?)null, notes };

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> CreateAsync(Scene scene, object body)
    {
        var response = await scene.Tenant.Payroll.PostAsJsonAsync(AbsencesUrl(scene), body, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static Task<HttpResponseMessage> UpdateAsync(Scene scene, JsonElement absence, object body) =>
        PutAsync(scene.Tenant.Payroll, $"{AbsencesUrl(scene)}/{absence.GetProperty("id").GetGuid()}", body, Etag(absence));

    private static async Task<HttpResponseMessage> DeleteAsync(Scene scene, JsonElement absence)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"{AbsencesUrl(scene)}/{absence.GetProperty("id").GetGuid()}");
        request.Headers.TryAddWithoutValidation("If-Match", Etag(absence));
        return await scene.Tenant.Payroll.SendAsync(request, Ct);
    }

    private static string Etag(JsonElement absence) => $"\"{absence.GetProperty("version").GetInt64()}\"";

    private static async Task<JsonElement> ListAsync(Scene scene) => await OkAsync(await scene.Tenant.Payroll.GetAsync(AbsencesUrl(scene), Ct));

    private static JsonElement Single(JsonElement list) => Assert.Single(list.EnumerateArray());

    private static async Task<JsonElement> PeriodAsync(Scene scene, Guid? periodId = null) =>
        (await OkAsync(await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.Url}/periods/{periodId ?? scene.PeriodId}", Ct))).GetProperty("period");

    private static async Task<HttpResponseMessage> ActionAsync(Scene scene, string action, object? body = null, Guid? periodId = null)
    {
        var version = (await PeriodAsync(scene, periodId)).GetProperty("version").GetInt64();
        return await PostAsync(scene.Tenant.Payroll, $"{scene.Tenant.Url}/periods/{periodId ?? scene.PeriodId}/{action}", $"\"{version}\"", body);
    }

    private static Task<HttpResponseMessage> TryLiquidateAsync(Scene scene, Guid? periodId = null) =>
        ActionAsync(scene, "liquidate", new { confirmNoAbsences = true }, periodId);

    private static async Task LiquidatedAsync(Scene scene, Guid? periodId = null) => await OkAsync(await TryLiquidateAsync(scene, periodId));

    private static async Task ApprovedAsync(Scene scene) => await OkAsync(await ActionAsync(scene, "approve"));

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, await BodyAsync(response));
        var problem = await JsonOfAsync(response);
        Assert.Equal(code, CodeOf(problem));
        return problem;
    }

    // A row written straight through the repository: the way to have an absence the handler would not accept (over an approved quincena,
    // over a vacation).
    private async Task<AbsenceId> SaveRowAsync(Scene scene, string start, string end, AbsenceType type = AbsenceType.GeneralIllness, AbsenceId? extensionOf = null)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var id = AbsenceId.New();
        scope.ServiceProvider.GetRequiredService<IAbsenceRepository>().Add(Absence.Create(
            id, scene.Tenant.Id, scene.Setup.Company.Id, scene.EmployeeId, type, DateOnly.Parse(start, CultureInfo.InvariantCulture), DateOnly.Parse(end, CultureInfo.InvariantCulture), extensionOf, null, null,
            PayrollApiFixture.DefaultNow));
        await scope.ServiceProvider.GetRequiredService<IPayrollUnitOfWork>().SaveChangesAsync(Ct);
        return id;
    }

    private static IEnumerable<string> BlockedReasons(JsonElement detail) =>
        detail.GetProperty("blocked").EnumerateArray().SelectMany(item => item.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString()!));

    // --- The brake ---

    private static async Task<JsonElement> EmployeeAsync(Scene scene, Guid? periodId = null) =>
        await OkAsync(await scene.Tenant.Payroll.GetAsync(
            $"{scene.Tenant.Url}/periods/{periodId ?? scene.PeriodId}/employees/{scene.EmployeeId}", Ct));

    private static decimal AbsenceAmount(JsonElement employee) => employee
        .GetProperty("result").GetProperty("lines").EnumerateArray()
        .Where(line => line.GetProperty("code").GetString()!.StartsWith("absence:", StringComparison.Ordinal))
        .Sum(line => line.GetProperty("amount").GetDecimal());

    private async Task<Guid> OpenSecondHalfAsync(Scene scene)
    {
        _fixture.Clock.UtcNow = TwentiethOfDecember;
        var ensured = await OkAsync(await scene.Tenant.Payroll.PostAsync(
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/periods/ensure-current", null, Ct));
        return ensured.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("startDate").GetString() == "2026-12-16").GetProperty("id").GetGuid();
    }

    // 3,000,000 and nothing liquidated before: the base is the salary. One day is 3,000,000 × 66.67 % ÷ 30 = 66,670, above the floor of
    // 1,750,905 ÷ 30. First half, 14 and 15 December: 133,340. Second half, 16 to 18 December: 5 days 333,350 − 133,340 = 200,010.
    [Fact]
    public async Task AGeneralIllnessIsLiquidatedInItsTwoQuincenas()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-14", "2026-12-18", notes: "Texto reservado"));

        Assert.Equal(JsonValueKind.Null, (await EmployeeAsync(scene)).GetProperty("employee").GetProperty("absenceDays").ValueKind);
        await LiquidatedAsync(scene);
        var first = await EmployeeAsync(scene);
        Assert.Equal(
            (2, 133_340m, 133_340m),
            (first.GetProperty("employee").GetProperty("absenceDays").GetInt32(),
                first.GetProperty("employee").GetProperty("summary").GetProperty("absencePay").GetDecimal(),
                (await PeriodAsync(scene)).GetProperty("totals").GetProperty("absencePay").GetDecimal()));
        await ApprovedAsync(scene);
        Assert.Equal(2, (await EmployeeAsync(scene)).GetProperty("employee").GetProperty("absenceDays").GetInt32());
        var second = await OpenSecondHalfAsync(scene);
        await LiquidatedAsync(scene, second);
        var last = await EmployeeAsync(scene, second);

        Assert.Equal((133_340m, 13), (AbsenceAmount(first), first.GetProperty("result").GetProperty("workedDays").GetInt32()));
        Assert.Equal((200_010m, 12), (AbsenceAmount(last), last.GetProperty("result").GetProperty("workedDays").GetInt32()));
        // The result and its trace never carry the notes, and what was liquidated is still what the sources say.
        Assert.DoesNotContain("Texto reservado", last.GetProperty("result").GetRawText(), StringComparison.Ordinal);
        Assert.False((await PeriodAsync(scene)).GetProperty("sourceChanged").GetBoolean());
        Assert.False((await PeriodAsync(scene, second)).GetProperty("sourceChanged").GetBoolean());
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

    private static List<JsonElement> ComplementLines(JsonElement employee) => employee
        .GetProperty("result").GetProperty("lines").EnumerateArray()
        .Where(line => line.GetProperty("code").GetString()!.StartsWith("absence_complement:", StringComparison.Ordinal))
        .ToList();

    // 14 to 18 December: the first quincena has days 1 and 2. Saving the setting writes nothing on the period; the fingerprint says it
    // changed, and liquidating again pays the top-up: 2 × 100,000 − 133,340 = 66,660 (spec 2026-12-13).
    [Fact]
    public async Task TheTopUpOutdatesALiquidatedQuincenaWithDaysOneAndTwo()
    {
        var scene = await NewSceneAsync();
        var absence = Single(await CreateAsync(scene, Body("2026-12-14", "2026-12-18")));
        await LiquidatedAsync(scene);
        Assert.False((await PeriodAsync(scene)).GetProperty("sourceChanged").GetBoolean());

        await SaveTopUpAsync(scene);

        var changed = await PeriodAsync(scene);
        Assert.Equal(
            ("Liquidated", false, true),
            (changed.GetProperty("status").GetString(), changed.GetProperty("outdated").GetBoolean(),
                changed.GetProperty("sourceChanged").GetBoolean()));

        await LiquidatedAsync(scene);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{scene.PeriodUrl}/employees/{scene.EmployeeId}");
        var response = await scene.Tenant.Payroll.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("PayrollLiquidation_top_up_line.json", request, null, response);
        var employee = await OkAsync(response);
        var period = await PeriodAsync(scene);
        var line = Assert.Single(ComplementLines(employee));
        Assert.False(period.GetProperty("sourceChanged").GetBoolean());
        Assert.Equal($"absence_complement:{absence.GetProperty("id").GetGuid()}", line.GetProperty("code").GetString());
        Assert.Equal((133_340m, 66_660m), (AbsenceAmount(employee), line.GetProperty("amount").GetDecimal()));
        Assert.Equal(
            (200_000m, 200_000m),
            (employee.GetProperty("employee").GetProperty("summary").GetProperty("absencePay").GetDecimal(),
                period.GetProperty("totals").GetProperty("absencePay").GetDecimal()));
        scene.Tenant.Dispose();
    }

    private const string TopUpReason = "Política interna de prueba";

    private static object TopUpBody(string start, string end, string? choice, string? reason, Guid? extensionOf = null) => new
    {
        type = "GeneralIllness",
        startDate = start,
        endDate = end,
        extensionOf,
        previousMonthIbc = (decimal?)null,
        notes = (string?)null,
        topUpChoice = choice,
        topUpReason = reason,
    };

    private static JsonElement ByStart(JsonElement list, string start) =>
        list.EnumerateArray().Single(item => item.GetProperty("startDate").GetString() == start);

    // Spec 2026-12-14. Company without top-up, one absence that chooses days 1 and 2: 2 × 100,000 − 133,340 = 66,660.
    [Fact]
    public async Task ACompanyWithoutTopUpCompletesDaysOneAndTwoWhenTheAbsenceChoosesIt()
    {
        var scene = await NewSceneAsync();
        var absence = Single(await CreateAsync(scene, TopUpBody("2026-12-14", "2026-12-18", "FirstTwoDays", TopUpReason)));
        await LiquidatedAsync(scene);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{scene.PeriodUrl}/employees/{scene.EmployeeId}");
        var response = await scene.Tenant.Payroll.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("PayrollLiquidation_top_up_choice_line.json", request, null, response);
        var employee = await OkAsync(response);
        var period = await PeriodAsync(scene);

        var line = Assert.Single(ComplementLines(employee));
        Assert.Equal($"absence_complement:{absence.GetProperty("id").GetGuid()}", line.GetProperty("code").GetString());
        Assert.Equal((133_340m, 66_660m), (AbsenceAmount(employee), line.GetProperty("amount").GetDecimal()));
        Assert.Equal(200_000m, employee.GetProperty("employee").GetProperty("summary").GetProperty("absencePay").GetDecimal());
        Assert.False(period.GetProperty("sourceChanged").GetBoolean());
        scene.Tenant.Dispose();
    }

    // Company with the top-up, absence that chooses none: the legal subsidy only, 2 × 66,670.
    [Fact]
    public async Task ACompanyWithTopUpPaysNoComplementWhenTheAbsenceChoosesNone()
    {
        var scene = await NewSceneAsync();
        await SaveTopUpAsync(scene);
        await CreateAsync(scene, TopUpBody("2026-12-14", "2026-12-18", "None", TopUpReason));

        await LiquidatedAsync(scene);

        var employee = await EmployeeAsync(scene);
        Assert.Empty(ComplementLines(employee));
        Assert.Equal(133_340m, employee.GetProperty("employee").GetProperty("summary").GetProperty("absencePay").GetDecimal());
        scene.Tenant.Dispose();
    }

    // The initial lasts one day (15 December: 66,670, completed with 33,330); day 2 is the first of its extension (16 to 18: 200,010) and
    // follows the choice of the initial: 100,000 − 66,670 = 33,330.
    [Fact]
    public async Task AOneDayInitialsChoicePaysDayTwoInItsExtension()
    {
        var scene = await NewSceneAsync();
        var initial = Single(await CreateAsync(scene, TopUpBody("2026-12-15", "2026-12-15", "FirstTwoDays", TopUpReason)));
        var initialId = initial.GetProperty("id").GetGuid();
        var list = await CreateAsync(scene, Body("2026-12-16", "2026-12-18", extensionOf: initialId));
        var extensionId = ByStart(list, "2026-12-16").GetProperty("id").GetGuid();

        await LiquidatedAsync(scene);
        var first = await EmployeeAsync(scene);
        var firstLine = Assert.Single(ComplementLines(first));
        Assert.Equal(($"absence_complement:{initialId}", 33_330m), (firstLine.GetProperty("code").GetString(), firstLine.GetProperty("amount").GetDecimal()));

        await ApprovedAsync(scene);
        var second = await OpenSecondHalfAsync(scene);
        await LiquidatedAsync(scene, second);
        var last = await EmployeeAsync(scene, second);
        var lastLine = Assert.Single(ComplementLines(last));
        Assert.Equal(($"absence_complement:{extensionId}", 33_330m), (lastLine.GetProperty("code").GetString(), lastLine.GetProperty("amount").GetDecimal()));
        Assert.Equal(200_010m, AbsenceAmount(last));
        scene.Tenant.Dispose();
    }

    // Changing the choice outdates the quincena that reads days 1 and 2 (14 and 15), not the one of the extension (16 to 18).
    [Fact]
    public async Task ChangingTheChoiceOutdatesOnlyTheLiquidatedQuincenaThatReadsDaysOneAndTwo()
    {
        var scene = await NewSceneAsync();
        var initial = Single(await CreateAsync(scene, Body("2026-12-14", "2026-12-15")));
        await CreateAsync(scene, Body("2026-12-16", "2026-12-18", extensionOf: initial.GetProperty("id").GetGuid()));
        await LiquidatedAsync(scene);
        var second = await OpenSecondHalfAsync(scene);
        await LiquidatedAsync(scene, second);
        Assert.False((await PeriodAsync(scene)).GetProperty("sourceChanged").GetBoolean());
        Assert.False((await PeriodAsync(scene, second)).GetProperty("sourceChanged").GetBoolean());

        await OkAsync(await UpdateAsync(scene, initial, TopUpBody("2026-12-14", "2026-12-15", "FirstTwoDays", TopUpReason)));

        var firstHalf = await PeriodAsync(scene);
        var secondHalf = await PeriodAsync(scene, second);
        Assert.Equal((true, true), (firstHalf.GetProperty("outdated").GetBoolean(), firstHalf.GetProperty("sourceChanged").GetBoolean()));
        Assert.Equal((false, false), (secondHalf.GetProperty("outdated").GetBoolean(), secondHalf.GetProperty("sourceChanged").GetBoolean()));

        await LiquidatedAsync(scene);
        var line = Assert.Single(ComplementLines(await EmployeeAsync(scene)));
        Assert.Equal($"absence_complement:{initial.GetProperty("id").GetGuid()}", line.GetProperty("code").GetString());
        Assert.Equal(66_660m, line.GetProperty("amount").GetDecimal());
        scene.Tenant.Dispose();
    }

    // The first quincena is approved or closed and the absence has days 1 and 2 in it: the choice cannot move, the notes can.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangingTheChoiceWithDayOneInAFrozenQuincenaIsNotEditable(bool close)
    {
        var scene = await ApprovedSceneAsync();
        await SaveRowAsync(scene, "2026-12-14", "2026-12-18");
        if (close)
        {
            await OkAsync(await ActionAsync(scene, "close"));
        }

        var absence = Single(await ListAsync(scene));
        var body = TopUpBody("2026-12-14", "2026-12-18", "FirstTwoDays", TopUpReason);
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{AbsencesUrl(scene)}/{absence.GetProperty("id").GetGuid()}") { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", Etag(absence));
        var response = await scene.Tenant.Payroll.SendAsync(request, Ct);
        if (!close)
        {
            await ApiEvidence.WriteAsync("PayrollAbsences_put_top_up_frozen_quincena_422.json", request, body, response);
        }

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.period.not_editable");
        var still = Single(await ListAsync(scene));
        Assert.Equal("CompanyPolicy", still.GetProperty("topUp").GetProperty("choice").GetString());
        var notes = await UpdateAsync(scene, still, Body("2026-12-14", "2026-12-18", notes: "Solo texto"));
        Assert.Equal(HttpStatusCode.OK, notes.StatusCode);
        scene.Tenant.Dispose();
    }

    // The first quincena is approved, the second one only has the extension (days 3 to 5): neither is touched by the setting.
    [Fact]
    public async Task TheTopUpLeavesAnApprovedQuincenaAndAnExtensionsQuincenaAlone()
    {
        var scene = await NewSceneAsync();
        var head = Single(await CreateAsync(scene, Body("2026-12-14", "2026-12-15")));
        await CreateAsync(scene, Body("2026-12-16", "2026-12-18", extensionOf: head.GetProperty("id").GetGuid()));
        await LiquidatedAsync(scene);
        await ApprovedAsync(scene);
        var second = await OpenSecondHalfAsync(scene);
        await LiquidatedAsync(scene, second);
        var approvedTotals = (await PeriodAsync(scene)).GetProperty("totals").GetRawText();

        await SaveTopUpAsync(scene);

        var approved = await PeriodAsync(scene);
        Assert.False(approved.GetProperty("sourceChanged").GetBoolean());
        Assert.Equal(approvedTotals, approved.GetProperty("totals").GetRawText());
        Assert.False((await PeriodAsync(scene, second)).GetProperty("sourceChanged").GetBoolean());

        await LiquidatedAsync(scene, second);

        Assert.Empty(ComplementLines(await EmployeeAsync(scene, second)));
        scene.Tenant.Dispose();
    }

    // R-5 (b): the first half was liquidated and approved without the employee (Hr corrected the start of the contract afterwards), so
    // nobody paid the absence days it has there. The detail shows the reason before liquidating.
    [Fact]
    public async Task AnAbsenceInAFirstHalfWithoutAResultOfTheEmployeeBlocksTheSecondOne()
    {
        var scene = await NewSceneAsync();
        await HireAsync(scene.Tenant, HireBody(scene.Setup, startDate: "2025-01-01", amount: 3_000_000m, documentNumber: "1002"));
        await LiquidatedAsync(scene);
        await using (var scope = _fixture.Factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<PayrollDbContext>();
            await context.Database.ExecuteSqlAsync(
                $"DELETE FROM payroll.employee_results WHERE period_id = {scene.PeriodId} AND employee_id = {scene.EmployeeId}", Ct);
        }

        await SaveRowAsync(scene, "2026-12-14", "2026-12-18");
        var second = await OpenSecondHalfAsync(scene);

        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.Url}/periods/{second}", Ct));
        Assert.Equal(["AbsenceNotSupported"], BlockedReasons(detail));
        await ProblemAsync(await TryLiquidateAsync(scene, second), HttpStatusCode.UnprocessableEntity, "payroll.liquidation.blocked");
        scene.Tenant.Dispose();
    }

    // While the first half is a draft nobody has a result: the second one waits for it, and the employee is not shown as blocked.
    [Fact]
    public async Task ADraftFirstHalfDoesNotBlockTheEmployeesOfTheSecondOne()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-14", "2026-12-18"));
        var second = await OpenSecondHalfAsync(scene);

        Assert.Empty(BlockedReasons(await OkAsync(await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.Url}/periods/{second}", Ct))));
        await ProblemAsync(
            await TryLiquidateAsync(scene, second), HttpStatusCode.UnprocessableEntity, "payroll.period.first_half_not_liquidated");
        scene.Tenant.Dispose();
    }

    // The ordinal comes from the whole chain, which starts months before the window the quincena reads.
    [Fact]
    public async Task AnExtensionThatReachesDay181Blocks()
    {
        var scene = await NewSceneAsync();
        var head = await SaveRowAsync(scene, "2026-05-15", "2026-11-09");
        await SaveRowAsync(scene, "2026-12-02", "2026-12-02", extensionOf: head);
        Assert.Empty(BlockedReasons(await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct))));

        // 15 May to 9 November are 179 days: 2 December is day 180 and 3 December is day 181.
        var link = (await ListAsync(scene)).EnumerateArray().Single(item => item.GetProperty("startDate").GetString() == "2026-12-02");
        await OkAsync(await UpdateAsync(scene, link, Body("2026-12-02", "2026-12-03", extensionOf: head.Value)));

        Assert.Equal(["AbsenceNotSupported"], BlockedReasons(await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct))));
        await ProblemAsync(await TryLiquidateAsync(scene), HttpStatusCode.UnprocessableEntity, "payroll.liquidation.blocked");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task LiquidatingWithAnAbsenceOfAClosedTypeIsBlocked()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-02", "2026-12-04", type: "UnpaidLeave"));

        var response = await TryLiquidateAsync(scene);

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.liquidation.blocked");
        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct));
        Assert.Equal(["AbsenceNotSupported"], BlockedReasons(detail));
        Assert.Equal("Draft", detail.GetProperty("period").GetProperty("status").GetString());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnAbsenceThatStartsAfterTheQuincenaDoesNotBlockIt()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-20", "2026-12-22"));

        // The first quincena only reads up to the 15th: an absence that starts later does not block it.
        var response = await TryLiquidateAsync(scene);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task WithoutAnAbsenceTheLiquidationIsUnchanged()
    {
        var scene = await NewSceneAsync();

        var response = await TryLiquidateAsync(scene);

        var liquidated = await OkAsync(response);
        Assert.Equal("Liquidated", liquidated.GetProperty("period").GetProperty("status").GetString());
        Assert.Empty(BlockedReasons(liquidated));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task DeletingTheAbsenceFreesTheLiquidation()
    {
        var scene = await NewSceneAsync();
        var created = Single(await CreateAsync(scene, Body("2026-12-02", "2026-12-04", type: "UnpaidLeave")));
        await ProblemAsync(await TryLiquidateAsync(scene), HttpStatusCode.UnprocessableEntity, "payroll.liquidation.blocked");

        await OkAsync(await DeleteAsync(scene, created));

        Assert.Equal(HttpStatusCode.OK, (await TryLiquidateAsync(scene)).StatusCode);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnAbsenceThatLeavesTheContractAfterTerminationAddsOutsideContract()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-10", "2026-12-20"));

        // Hr ends the contract in the middle of the absence: the absence no longer fits it.
        var terminate = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}/contracts/{scene.ContractId}/terminate",
            new { reason = "Resignation", date = "2026-12-15", notes = (string?)null },
            Ct);
        Assert.True(terminate.StatusCode == HttpStatusCode.OK, await BodyAsync(terminate));

        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct));
        Assert.Equal(["AbsenceOutsideContract"], BlockedReasons(detail));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnAbsenceAfterTheNewEndOfTheContractBlocksWithOutsideContract()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-20", "2026-12-25"));
        _fixture.Clock.UtcNow = TwentiethOfDecember;
        var ensured = await OkAsync(await scene.Tenant.Payroll.PostAsync(
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/periods/ensure-current", null, Ct));
        var second = ensured.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("startDate").GetString() == "2026-12-16").GetProperty("id").GetGuid();

        // Hr ends the contract on the 17th: the absence of the 20th to the 25th lies entirely after it.
        var terminate = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}/contracts/{scene.ContractId}/terminate",
            new { reason = "Resignation", date = "2026-12-17", notes = (string?)null },
            Ct);
        Assert.True(terminate.StatusCode == HttpStatusCode.OK, await BodyAsync(terminate));

        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.Url}/periods/{second}", Ct));
        Assert.Equal(["AbsenceOutsideContract"], BlockedReasons(detail));
        // The first quincena (up to the 15th) is not touched by that absence.
        Assert.Empty(BlockedReasons(await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct))));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnAbsenceSharingADayWithAVacationAddsOverlapsVacation()
    {
        var scene = await NewSceneAsync();
        var vacation = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/vacations",
            new { origin = "Qep", startDate = "2026-12-09", endDate = "2026-12-10" },
            Ct);
        Assert.Equal(HttpStatusCode.Created, vacation.StatusCode);

        // Written behind the handler (the EXCLUDE does not cover two tables): the quincena reads both and blocks.
        await SaveRowAsync(scene, "2026-12-09", "2026-12-12");

        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct));
        Assert.Equal(["AbsenceOverlapsVacation"], BlockedReasons(detail));
        await ProblemAsync(await TryLiquidateAsync(scene), HttpStatusCode.UnprocessableEntity, "payroll.liquidation.blocked");
        scene.Tenant.Dispose();
    }

    // --- Outdating ---

    [Fact]
    public async Task ALiquidatedQuincenaThatGainsAnAbsenceGetsOutdatedAndSourceChanged()
    {
        var scene = await NewSceneAsync();
        await LiquidatedAsync(scene);
        var before = (await PeriodAsync(scene)).GetProperty("version").GetInt64();

        await CreateAsync(scene, Body("2026-12-02", "2026-12-04"));

        var period = await PeriodAsync(scene);
        Assert.True(period.GetProperty("outdated").GetBoolean());
        Assert.True(period.GetProperty("sourceChanged").GetBoolean());
        Assert.Equal(before + 1, period.GetProperty("version").GetInt64());
        Assert.Equal("Liquidated", period.GetProperty("status").GetString());
        // Liquidating again pays the absence and brings the quincena up to date.
        await LiquidatedAsync(scene);
        Assert.False((await PeriodAsync(scene)).GetProperty("outdated").GetBoolean());
        Assert.Equal(200_010m, AbsenceAmount(await EmployeeAsync(scene)));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AReopenedQuincenaThatGainsAnAbsenceGetsOutdated()
    {
        var scene = await NewSceneAsync();
        await LiquidatedAsync(scene);
        await ApprovedAsync(scene);
        await OkAsync(await ActionAsync(scene, "reopen", new { reason = "Corregir" }));

        await CreateAsync(scene, Body("2026-12-02", "2026-12-04"));

        var period = await PeriodAsync(scene);
        Assert.Equal("Reopened", period.GetProperty("status").GetString());
        Assert.True(period.GetProperty("outdated").GetBoolean());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ADraftQuincenaIsLeftAlone()
    {
        var scene = await NewSceneAsync();
        var before = (await PeriodAsync(scene)).GetProperty("version").GetInt64();

        await CreateAsync(scene, Body("2026-12-02", "2026-12-04"));

        var period = await PeriodAsync(scene);
        Assert.False(period.GetProperty("outdated").GetBoolean());
        Assert.Equal(before, period.GetProperty("version").GetInt64());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task OnlyTheNotesChangeNothingInALiquidatedQuincena()
    {
        var scene = await NewSceneAsync();
        // Liquidated first and the absence written behind the handler afterwards: the order the brake would otherwise forbid.
        await LiquidatedAsync(scene);
        await SaveRowAsync(scene, "2026-12-02", "2026-12-04");
        var before = await PeriodAsync(scene);

        await OkAsync(await UpdateAsync(scene, Single(await ListAsync(scene)), Body("2026-12-02", "2026-12-04", notes: "Otro")));

        var after = await PeriodAsync(scene);
        Assert.Equal(before.GetProperty("version").GetInt64(), after.GetProperty("version").GetInt64());
        Assert.False(after.GetProperty("outdated").GetBoolean());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task EditingAnOldLinkOutdatesTheQuincenasItsExtensionReaches()
    {
        var scene = await NewSceneAsync();
        await LiquidatedAsync(scene);
        _fixture.Clock.UtcNow = TwentiethOfDecember;
        var ensured = await OkAsync(await scene.Tenant.Payroll.PostAsync(
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/periods/ensure-current", null, Ct));
        var second = ensured.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("startDate").GetString() == "2026-12-16").GetProperty("id").GetGuid();
        await LiquidatedAsync(scene, second);
        var first = await SaveRowAsync(scene, "2026-12-02", "2026-12-04");
        await SaveRowAsync(scene, "2026-12-20", "2026-12-22", extensionOf: first);

        var list = await ListAsync(scene);
        var link = list.EnumerateArray().Single(item => item.GetProperty("startDate").GetString() == "2026-12-02");
        await OkAsync(await UpdateAsync(scene, link, Body("2026-12-02", "2026-12-05")));

        Assert.True((await PeriodAsync(scene, second)).GetProperty("outdated").GetBoolean());
        Assert.True((await PeriodAsync(scene)).GetProperty("outdated").GetBoolean());
        scene.Tenant.Dispose();
    }

    // --- Approved and Closed ---

    private async Task<Scene> ApprovedSceneAsync()
    {
        var scene = await NewSceneAsync();
        await LiquidatedAsync(scene);
        await ApprovedAsync(scene);
        return scene;
    }

    [Fact]
    public async Task CreatingInsideAnApprovedQuincenaIsNotEditable()
    {
        var scene = await ApprovedSceneAsync();

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(AbsencesUrl(scene), Body("2026-12-02", "2026-12-04"), Ct);

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "payroll.period.not_editable");
        Assert.Equal(0, (await ListAsync(scene)).GetArrayLength());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AClosedQuincenaAlsoRejectsWhatItReads()
    {
        var scene = await ApprovedSceneAsync();
        await SaveRowAsync(scene, "2026-12-10", "2026-12-15");
        await OkAsync(await ActionAsync(scene, "close"));
        Assert.Equal("Closed", (await PeriodAsync(scene)).GetProperty("status").GetString());

        var create = await scene.Tenant.Payroll.PostAsJsonAsync(AbsencesUrl(scene), Body("2026-12-02", "2026-12-04"), Ct);
        var moved = await UpdateAsync(scene, Single(await ListAsync(scene)), Body("2026-12-11", "2026-12-15"));
        var deleted = await DeleteAsync(scene, Single(await ListAsync(scene)));
        var notes = await UpdateAsync(scene, Single(await ListAsync(scene)), Body("2026-12-10", "2026-12-15", notes: "Solo texto"));

        await ProblemAsync(create, HttpStatusCode.UnprocessableEntity, "payroll.period.not_editable");
        await ProblemAsync(moved, HttpStatusCode.UnprocessableEntity, "payroll.period.not_editable");
        await ProblemAsync(deleted, HttpStatusCode.UnprocessableEntity, "payroll.period.not_editable");
        Assert.Equal(HttpStatusCode.OK, notes.StatusCode);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task OnlyTheNotesOfAnAbsenceInAnApprovedQuincenaCanChange()
    {
        var scene = await ApprovedSceneAsync();
        await SaveRowAsync(scene, "2026-12-10", "2026-12-15");
        var absence = Single(await ListAsync(scene));

        var notes = await UpdateAsync(scene, absence, Body("2026-12-10", "2026-12-15", notes: "Solo texto"));
        var moved = await UpdateAsync(scene, Single(await ListAsync(scene)), Body("2026-12-11", "2026-12-15"));
        var retyped = await UpdateAsync(scene, Single(await ListAsync(scene)), Body("2026-12-10", "2026-12-15", type: "PaidLeave"));
        var deleted = await DeleteAsync(scene, Single(await ListAsync(scene)));

        Assert.Equal(HttpStatusCode.OK, notes.StatusCode);
        await ProblemAsync(moved, HttpStatusCode.UnprocessableEntity, "payroll.period.not_editable");
        await ProblemAsync(retyped, HttpStatusCode.UnprocessableEntity, "payroll.period.not_editable");
        await ProblemAsync(deleted, HttpStatusCode.UnprocessableEntity, "payroll.period.not_editable");
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ExtendingPastTheEndOfAnApprovedQuincenaPasses()
    {
        var scene = await ApprovedSceneAsync();
        await SaveRowAsync(scene, "2026-12-10", "2026-12-15");

        // The quincena reads the absence only up to the 15th: a longer end past it changes nothing it read.
        var response = await UpdateAsync(scene, Single(await ListAsync(scene)), Body("2026-12-10", "2026-12-20"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ALaterExtensionOfAnAbsenceInAnApprovedQuincenaPasses()
    {
        var scene = await ApprovedSceneAsync();
        await SaveRowAsync(scene, "2026-12-10", "2026-12-15");
        var previous = Single(await ListAsync(scene)).GetProperty("id").GetGuid();

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            AbsencesUrl(scene), Body("2026-12-20", "2026-12-22", extensionOf: previous), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task CanIsFalseWhenAnApprovedQuincenaIsReached()
    {
        var scene = await ApprovedSceneAsync();
        await SaveRowAsync(scene, "2026-12-10", "2026-12-15");

        var absence = Single(await ListAsync(scene));

        Assert.False(absence.GetProperty("can").GetProperty("update").GetBoolean());
        Assert.False(absence.GetProperty("can").GetProperty("delete").GetBoolean());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ReopeningTheQuincenaGivesTheEditBack()
    {
        var scene = await ApprovedSceneAsync();
        await SaveRowAsync(scene, "2026-12-10", "2026-12-15");
        await OkAsync(await ActionAsync(scene, "reopen", new { reason = "Corregir" }));

        var response = await UpdateAsync(scene, Single(await ListAsync(scene)), Body("2026-12-11", "2026-12-15"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(Single(await ListAsync(scene)).GetProperty("can").GetProperty("update").GetBoolean());
        scene.Tenant.Dispose();
    }

    // --- The absences in the details ---

    [Fact]
    public async Task ThePeriodDetailListsTheAbsencesWithoutTheNotes()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-10", "2026-12-20", notes: "Texto reservado"));

        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct));

        var absence = Single(detail.GetProperty("absences"));
        Assert.Equal(scene.EmployeeId, absence.GetProperty("employeeId").GetGuid());
        Assert.Equal("Ana Pérez", absence.GetProperty("fullName").GetString());
        Assert.Equal(("GeneralIllness", "2026-12-10", "2026-12-20", 6), (
            absence.GetProperty("type").GetString(), absence.GetProperty("startDate").GetString(),
            absence.GetProperty("endDate").GetString(), absence.GetProperty("days").GetInt32()));
        Assert.False(absence.TryGetProperty("notes", out _));
        Assert.DoesNotContain("Texto reservado", detail.GetRawText(), StringComparison.Ordinal);
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ThePeriodDetailWithoutAbsencesHasAnEmptyList()
    {
        var scene = await NewSceneAsync();

        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct));

        Assert.Equal(0, detail.GetProperty("absences").GetArrayLength());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task TheEmployeeDetailCarriesTheAbsencesThatTouchTheQuincena()
    {
        var scene = await NewSceneAsync();
        await CreateAsync(scene, Body("2026-12-10", "2026-12-20", notes: "Para el detalle"));
        await CreateAsync(scene, Body("2027-03-01", "2027-03-05"));

        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync($"{scene.PeriodUrl}/employees/{scene.EmployeeId}", Ct));

        var absence = Single(detail.GetProperty("absences"));
        Assert.Equal(("2026-12-10", "2026-12-20", "Para el detalle"), (
            absence.GetProperty("startDate").GetString(), absence.GetProperty("endDate").GetString(), absence.GetProperty("notes").GetString()));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnExcludedEmployeeStillShowsItsAbsences()
    {
        var scene = await NewSceneAsync(salaryType: "Integral", amount: 25_000_000m);
        await SaveRowAsync(scene, "2026-12-02", "2026-12-04");

        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct));
        var employee = await OkAsync(await scene.Tenant.Payroll.GetAsync($"{scene.PeriodUrl}/employees/{scene.EmployeeId}", Ct));

        Assert.Equal(1, detail.GetProperty("excluded").GetArrayLength());
        Assert.Equal(("Ana Pérez", 3), (
            Single(detail.GetProperty("absences")).GetProperty("fullName").GetString(),
            Single(detail.GetProperty("absences")).GetProperty("days").GetInt32()));
        Assert.Equal(1, employee.GetProperty("absences").GetArrayLength());
        // An excluded employee is not blocked by the absence: the exclusion is what the quincena says.
        Assert.Empty(BlockedReasons(detail));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task AnApprovedPeriodStillShowsItsAbsences()
    {
        var scene = await ApprovedSceneAsync();
        await SaveRowAsync(scene, "2026-12-10", "2026-12-15");

        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct));

        Assert.Equal(6, Single(detail.GetProperty("absences")).GetProperty("days").GetInt32());
        scene.Tenant.Dispose();
    }
}
