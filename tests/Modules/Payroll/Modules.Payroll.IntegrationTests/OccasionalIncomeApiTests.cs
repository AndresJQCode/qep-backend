using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Domain.Engine;
using Npgsql;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollInputsApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Ingresos ocasionales y «ya pagado» (spec 2026-12-02): el ida y vuelta de las marcas, la pantalla vieja (D-2), el concepto con
/// sugerencia, los recurrentes (D-5) y lo que se liquidó con el motor anterior.
/// </summary>
public sealed class OccasionalIncomeApiTests : IClassFixture<PayrollApiFixture>
{
    private static readonly Guid OtherIncome = Guid.Parse("00000000-0000-0000-0002-000000000004");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public OccasionalIncomeApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private static object Marked(decimal amount, bool occasional, bool alreadyPaid, bool salaryConstitutive = false) =>
        new { conceptId = OtherIncome, amount, salaryConstitutive, occasional, alreadyPaid };

    // The body of the screen before this change: it only knows the concept, the amount and the classification.
    private static object Old(decimal amount) => new { conceptId = OtherIncome, amount, salaryConstitutive = false };

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<HttpResponseMessage> CaptureAsync(Scene scene, params object[] incomes) =>
        await PutInputsAsync(scene, InputsBody(incomes: incomes), $"\"{await VersionOfAsync(scene)}\"");

    private static async Task<JsonElement> EmployeeAsync(Scene scene) =>
        await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.EmployeeUrl(), Ct));

    private static async Task<JsonElement> TransitionAsync(Scene scene, string action, object? body = null, Guid? periodId = null)
    {
        var target = scene with { PeriodId = periodId ?? scene.PeriodId };
        return await OkAsync(await PostAsync(
            scene.Tenant.Payroll, $"{scene.Tenant.Url}/periods/{target.PeriodId}/{action}", $"\"{await VersionOfAsync(target)}\"", body));
    }

    private static Task<JsonElement> LiquidateAsync(Scene scene, Guid? periodId = null) =>
        TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true }, periodId);

    private async Task<object?> SqlAsync(string sql, Guid id)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static (bool Occasional, bool AlreadyPaid) MarksOf(JsonElement line) =>
        (line.GetProperty("occasional").GetBoolean(), line.GetProperty("alreadyPaid").GetBoolean());

    private static string ErrorOf(JsonElement problem, string key) => problem.GetProperty("errors").GetProperty(key)[0].GetString()!;

    [Fact]
    public async Task TheMarksRoundTrip()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        var answer = await OkAsync(await PutInputsAsync(
            scene,
            InputsBody(
                overtime: [new { conceptId = ExtraDay, hours = 2m }],
                incomes: [Marked(1_000m, true, false), Marked(2_000m, false, true), Marked(3_000m, true, true), Marked(4_000m, false, true, salaryConstitutive: true)],
                deductions: [new { conceptId = OtherDeduction, amount = 500m }]),
            $"\"{await VersionOfAsync(scene)}\""));

        foreach (var inputs in new[] { answer.GetProperty("inputs"), (await EmployeeAsync(scene)).GetProperty("inputs") })
        {
            Assert.Equal(
                [(true, false), (false, true), (true, true), (false, true)],
                inputs.GetProperty("incomes").EnumerateArray().Select(MarksOf));
            Assert.Equal((false, false), MarksOf(inputs.GetProperty("overtime")[0]));
            Assert.Equal((false, false), MarksOf(inputs.GetProperty("deductions")[0]));
        }
    }

    [Fact]
    public async Task ABodyWithoutTheNewFieldsWorksAsToday()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        await OkAsync(await CaptureAsync(scene, Old(1_000m)));
        var again = await OkAsync(await CaptureAsync(scene, Old(1_000m), Old(2_000m)));

        var incomes = again.GetProperty("inputs").GetProperty("incomes").EnumerateArray().ToList();
        Assert.Equal([1_000m, 2_000m], incomes.Select(line => line.GetProperty("amount").GetDecimal()));
        Assert.All(incomes, line => Assert.Equal((false, false), MarksOf(line)));
        Assert.All(incomes, line => Assert.False(line.GetProperty("salaryConstitutive").GetBoolean()));
    }

    [Fact]
    public async Task AnOccasionalSalaryIncomeIs422OnItsField()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        var response = await CaptureAsync(scene, Marked(1_000m, true, false, salaryConstitutive: true));

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        var problem = await JsonOfAsync(response);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.Equal("Un ingreso ocasional no constituye salario.", ErrorOf(problem, "incomes[0].occasional"));
    }

    // D-2.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AnOldScreenCannotEraseTheMarks(bool occasional, bool alreadyPaid)
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        await OkAsync(await CaptureAsync(scene, Marked(1_000m, occasional, alreadyPaid)));
        var version = await VersionOfAsync(scene);

        var response = await CaptureAsync(scene, Old(9_999m));

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        var problem = await JsonOfAsync(response);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.Equal(
            "Hay ingresos marcados como ocasionales o ya pagados y esta pantalla no los conoce. Recarga la página.",
            ErrorOf(problem, "incomes"));
        Assert.Equal(version, await VersionOfAsync(scene));
        var kept = Assert.Single((await EmployeeAsync(scene)).GetProperty("inputs").GetProperty("incomes").EnumerateArray());
        Assert.Equal(1_000m, kept.GetProperty("amount").GetDecimal());
        Assert.Equal((occasional, alreadyPaid), MarksOf(kept));

        // An empty list is an explicit deletion.
        var emptied = await OkAsync(await CaptureAsync(scene));
        Assert.Equal(0, emptied.GetProperty("inputs").GetProperty("incomes").GetArrayLength());
    }

    [Fact]
    public async Task AlreadyPaidChangesNoLineNoTotalAndNoFingerprint()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        const string fingerprint = "SELECT fingerprint FROM payroll.employee_results WHERE period_id = @id";

        await OkAsync(await CaptureAsync(scene, Marked(5_000_000m, true, false), Marked(100_000m, false, false)));
        var firstPeriod = await LiquidateAsync(scene);
        var first = (await EmployeeAsync(scene)).GetProperty("result");
        var firstFingerprint = await SqlAsync(fingerprint, scene.PeriodId);

        await OkAsync(await CaptureAsync(scene, Marked(5_000_000m, true, true), Marked(100_000m, false, true)));
        // D-3: a save always outdates, even when only this mark changed.
        Assert.True((await EmployeeAsync(scene)).GetProperty("period").GetProperty("outdated").GetBoolean());
        var secondPeriod = await LiquidateAsync(scene);
        var second = (await EmployeeAsync(scene)).GetProperty("result");

        Assert.Equal(first.GetRawText(), second.GetRawText());
        Assert.Equal(
            firstPeriod.GetProperty("period").GetProperty("totals").GetRawText(),
            secondPeriod.GetProperty("period").GetProperty("totals").GetRawText());
        Assert.NotNull(firstFingerprint);
        Assert.Equal(firstFingerprint, await SqlAsync(fingerprint, scene.PeriodId));

        // The occasional 5 000 000 reached the engine: the base is only the salary of the half.
        var ibc = second.GetProperty("lines").EnumerateArray().Single(line => line.GetProperty("code").GetString() == "ibc");
        Assert.Equal(1_250_000m, ibc.GetProperty("amount").GetDecimal());
        Assert.Equal(5_100_000m, second.GetProperty("summary").GetProperty("nonSalaryIncome").GetDecimal());
    }

    private static string ConceptsUrl(Scene scene) => $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/concepts";

    private static Task<JsonElement> NewConceptAsync(Scene scene, string name, bool? defaultOccasional) => defaultOccasional is null
        ? CreatedAsync(scene.Tenant.Payroll, ConceptsUrl(scene), new { kind = "Income", name, defaultSalaryConstitutive = false })
        : CreatedAsync(scene.Tenant.Payroll, ConceptsUrl(scene), new { kind = "Income", name, defaultSalaryConstitutive = false, defaultOccasional });

    private static async Task<JsonElement> PutConceptAsync(Scene scene, JsonElement concept, object body) =>
        await OkAsync(await PutAsync(
            scene.Tenant.Payroll,
            $"{ConceptsUrl(scene)}/{concept.GetProperty("id").GetGuid()}",
            body,
            $"\"{concept.GetProperty("version").GetInt64()}\""));

    [Fact]
    public async Task AConceptPutWithoutTheFieldKeepsTheSuggestionWhileItIsNonSalary()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        Assert.False((await NewConceptAsync(scene, "Auxilio", null)).GetProperty("defaultOccasional").GetBoolean());
        var gift = await NewConceptAsync(scene, "Regalo", true);
        Assert.True(gift.GetProperty("defaultOccasional").GetBoolean());

        var renamed = await PutConceptAsync(scene, gift, new { kind = "Income", name = "Regalo de fin de año", defaultSalaryConstitutive = false });
        Assert.True(renamed.GetProperty("defaultOccasional").GetBoolean());

        var salary = await PutConceptAsync(scene, renamed, new { kind = "Income", name = "Regalo", defaultSalaryConstitutive = true });
        Assert.False(salary.GetProperty("defaultOccasional").GetBoolean());

        // It was turned off, not hidden: going back to non-salary does not bring it back.
        var back = await PutConceptAsync(scene, salary, new { kind = "Income", name = "Regalo", defaultSalaryConstitutive = false });
        Assert.False(back.GetProperty("defaultOccasional").GetBoolean());

        var on = await PutConceptAsync(scene, back, new { kind = "Income", name = "Regalo", defaultSalaryConstitutive = false, defaultOccasional = true });
        Assert.True(on.GetProperty("defaultOccasional").GetBoolean());
        var changed = await SqlAsync(
            "SELECT count(*) FROM audit.entries WHERE resource_id = CAST(@id AS text) AND changed_fields::text LIKE '%\"defaultOccasional\"%'",
            gift.GetProperty("id").GetGuid());
        // Created with it, turned off with the classification, turned on again: the rename is not one of them.
        Assert.Equal(3L, changed);
    }

    [Fact]
    public async Task ASuggestionThatAnOldPodLeftInvalidDoesNotComeBackByItself()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var gift = await NewConceptAsync(scene, "Regalo", true);
        // The pod of the previous version: it changes the classification and does not know the column.
        await SqlAsync("UPDATE payroll.concepts SET default_salary_constitutive = true WHERE id = @id", gift.GetProperty("id").GetGuid());

        var back = await PutConceptAsync(scene, gift, new { kind = "Income", name = "Regalo", defaultSalaryConstitutive = false });

        Assert.False(back.GetProperty("defaultOccasional").GetBoolean());
    }

    // D-5.
    [Fact]
    public async Task AnOccasionalConceptCannotBeANewRecurringButTheExistingOnesStayEditable()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var url = $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/recurring-concepts";
        var concept = await NewConceptAsync(scene, "Regalo", false);
        object Body(decimal amount) =>
            new { conceptId = concept.GetProperty("id").GetGuid(), mode = "Fixed", amount, salaryConstitutive = false, cap = (decimal?)null };
        var existing = (await CreatedAsync(scene.Tenant.Payroll, url, Body(10_000m)))[0];
        await PutConceptAsync(scene, concept, new { kind = "Income", name = "Regalo", defaultSalaryConstitutive = false, defaultOccasional = true });

        var rejected = await scene.Tenant.Payroll.PostAsJsonAsync(url, Body(20_000m), Ct);
        var edited = await PutAsync(
            scene.Tenant.Payroll, $"{url}/{existing.GetProperty("id").GetGuid()}", Body(30_000m), $"\"{existing.GetProperty("version").GetInt64()}\"");

        Assert.Equal((HttpStatusCode)422, rejected.StatusCode);
        var problem = await JsonOfAsync(rejected);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.Equal("Un concepto ocasional no puede ser recurrente.", ErrorOf(problem, "conceptId"));
        var item = Assert.Single((await OkAsync(edited)).EnumerateArray());
        Assert.Equal(30_000m, item.GetProperty("amount").GetDecimal());
        Assert.False(item.GetProperty("salaryConstitutive").GetBoolean());
    }

    // The rows as the previous engine left them: its version and a month without occasionalIncome.
    private Task<object?> MakeItOfThePreviousEngineAsync(Guid periodId) => SqlAsync(
        """
        UPDATE payroll.employee_results SET engine_version = '2026.11.5', month = month - 'occasionalIncome' WHERE period_id = @id;
        UPDATE payroll.periods SET engine_version = '2026.11.5' WHERE id = @id;
        """,
        periodId);

    [Fact]
    public async Task AnApprovedPeriodOfThePreviousEngineIsReadTheSameAndFeedsTheSecondHalf()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        await OkAsync(await CaptureAsync(scene, Old(300_000m)));
        await LiquidateAsync(scene);
        await MakeItOfThePreviousEngineAsync(scene.PeriodId);

        // Liquidated: the new engine version is not a source change, so it can still be approved.
        var liquidated = (await EmployeeAsync(scene)).GetProperty("period");
        Assert.False(liquidated.GetProperty("sourceChanged").GetBoolean());
        Assert.False(liquidated.GetProperty("outdated").GetBoolean());
        var before = (await EmployeeAsync(scene)).GetProperty("result").GetRawText();
        await TransitionAsync(scene, "approve");

        var approved = await EmployeeAsync(scene);
        Assert.Equal(before, approved.GetProperty("result").GetRawText());
        Assert.Equal("2026.11.5", approved.GetProperty("result").GetProperty("engineVersion").GetString());
        Assert.Equal("2026.11.5", approved.GetProperty("period").GetProperty("engineVersion").GetString());

        var refused = await CaptureAsync(scene, Marked(300_000m, false, true));
        Assert.Equal((HttpStatusCode)422, refused.StatusCode);
        Assert.Equal("payroll.period.not_editable", CodeOf(await JsonOfAsync(refused)));

        _fixture.Clock.UtcNow = new DateTimeOffset(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);
        var list = await OkAsync(await scene.Tenant.Payroll.PostAsync(
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/periods/ensure-current", null, Ct));
        var secondHalf = list.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("half").GetString() == "Second").GetProperty("id").GetGuid();
        var second = await LiquidateAsync(scene, secondHalf);

        Assert.Equal(PayrollEngine.Version, second.GetProperty("period").GetProperty("engineVersion").GetString());
        Assert.False(second.GetProperty("period").GetProperty("sourceChanged").GetBoolean());
        var stored = await SqlAsync("SELECT (month->>'occasionalIncome')::numeric FROM payroll.employee_results WHERE period_id = @id", secondHalf);
        Assert.Equal(0m, stored);
    }
}
