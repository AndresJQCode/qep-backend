using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollInputsApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Borrar un empleado frente a lo que Payroll guarda de él (spec 2026-12-11): una vacación, un concepto recurrente, una novedad, una
/// nota o un resultado del período, en cualquier estado, lo deja huérfano con datos personales; no se borra y el <c>canDelete</c>
/// del detalle lo anuncia. Las ausencias ya lo frenaban (<c>PayrollAbsencesApiTests</c>).
/// </summary>
public sealed class EmployeeDeletionPayrollApiTests : IClassFixture<PayrollApiFixture>
{
    private static readonly Guid OtherIncomeId = Guid.Parse("00000000-0000-0000-0002-000000000004");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public EmployeeDeletionPayrollApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private static string EmployeeUrl(Scene scene) => $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}";

    private static string EmployeePayrollUrl(Scene scene) =>
        $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}";

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> CreateVacationAsync(Scene scene) =>
        (await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{EmployeePayrollUrl(scene)}/vacations",
            new { origin = "Qep", startDate = "2026-12-14", endDate = "2026-12-18", previousMonthIbc = (decimal?)null },
            Ct)))[0];

    private static async Task AssertNotDeletableAsync(Scene scene)
    {
        var before = await OkAsync(await scene.Tenant.Payroll.GetAsync(EmployeeUrl(scene), Ct));
        Assert.False(before.GetProperty("canDelete").GetBoolean());

        var rejected = await scene.Tenant.Payroll.DeleteAsync(EmployeeUrl(scene), Ct);

        Assert.True(rejected.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(rejected));
        Assert.Equal("hr.employee.not_deletable", CodeOf(await JsonOfAsync(rejected)));
        Assert.Equal(HttpStatusCode.OK, (await scene.Tenant.Payroll.GetAsync(EmployeeUrl(scene), Ct)).StatusCode);
    }

    [Fact]
    public async Task AnEmployeeWithAVacationCannotBeDeleted()
    {
        var scene = await NewSceneAsync(_fixture);
        await CreateVacationAsync(scene);

        await AssertNotDeletableAsync(scene);
    }

    [Fact]
    public async Task AnEmployeeWithAVacationBalanceCannotBeDeleted()
    {
        var scene = await NewSceneAsync(_fixture);
        await OkAsync(await PutAsync(
            scene.Tenant.Client("payroll.request.manage"),
            $"{scene.Tenant.Url}/employees/{scene.EmployeeId}/vacation-balance",
            new { companyId = scene.Setup.Company.Id, initialDays = 10m, asOfDate = "2026-06-13" },
            "\"0\""));

        await AssertNotDeletableAsync(scene);
    }

    // Una segunda ficha, vinculada y sin nada más en nómina: lo único que la retiene es su solicitud.
    [Fact]
    public async Task AnEmployeeWithALeaveRequestCannotBeDeleted()
    {
        var scene = await NewSceneAsync(_fixture);
        var linked = await HireLinkedAsync(scene.Tenant, HireBody(scene.Setup, documentNumber: "2020304050"));
        using var employee = CreateClient(_fixture.Factory, linked.SubjectId, scene.Tenant.IdText, "payroll.request.own");
        var requested = await employee.PostAsJsonAsync(
            $"{scene.Tenant.Url}/my/requests", new { type = "Vacation", startDate = "2026-12-14", endDate = "2026-12-15" }, Ct);
        Assert.True(requested.StatusCode == HttpStatusCode.Created, await BodyAsync(requested));

        await AssertNotDeletableAsync(scene with { EmployeeId = linked.EmployeeId });
    }

    [Fact]
    public async Task AnEmployeeWithARecurringConceptCannotBeDeleted()
    {
        var scene = await NewSceneAsync(_fixture);
        await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{EmployeePayrollUrl(scene)}/recurring-concepts",
            new { conceptId = OtherIncomeId, mode = "Fixed", amount = 100_000m, salaryConstitutive = false, cap = (decimal?)null },
            Ct));

        await AssertNotDeletableAsync(scene);
    }

    [Fact]
    public async Task AnEmployeeWithAResultInALiquidatedPeriodCannotBeDeleted()
    {
        var scene = await NewSceneAsync(_fixture);
        var liquidated = await PostAsync(
            scene.Tenant.Payroll,
            $"{scene.Tenant.Url}/periods/{scene.PeriodId}/liquidate",
            $"\"{await VersionOfAsync(scene)}\"",
            new { confirmNoAbsences = true });
        await OkAsync(liquidated);

        await AssertNotDeletableAsync(scene);
    }

    [Fact]
    public async Task AnEmployeeWithOnlyAPeriodInputCannotBeDeleted()
    {
        var scene = await NewSceneAsync(_fixture);
        await OkAsync(await PutInputsAsync(
            scene,
            InputsBody(incomes: [new { conceptId = Commissions, amount = 500_000m, salaryConstitutive = true }]),
            $"\"{await VersionOfAsync(scene)}\""));

        await AssertNotDeletableAsync(scene);
    }

    [Fact]
    public async Task AnEmployeeWithOnlyAPeriodNoteCannotBeDeleted()
    {
        var scene = await NewSceneAsync(_fixture);
        await OkAsync(await PutInputsAsync(
            scene,
            new { overtime = Array.Empty<object>(), incomes = Array.Empty<object>(), deductions = Array.Empty<object>(), notes = "Pendiente de confirmar" },
            $"\"{await VersionOfAsync(scene)}\""));

        await AssertNotDeletableAsync(scene);
    }

    [Fact]
    public async Task AnEmployeeIsDeletableAgainOnceItsVacationIsGone()
    {
        var scene = await NewSceneAsync(_fixture);
        var vacation = await CreateVacationAsync(scene);
        await AssertNotDeletableAsync(scene);

        using var removal = new HttpRequestMessage(HttpMethod.Delete, $"{EmployeePayrollUrl(scene)}/vacations/{vacation.GetProperty("id").GetGuid()}");
        removal.Headers.TryAddWithoutValidation("If-Match", $"\"{vacation.GetProperty("version").GetInt64()}\"");
        await OkAsync(await scene.Tenant.Payroll.SendAsync(removal, Ct));

        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync(EmployeeUrl(scene), Ct));
        var deleted = await scene.Tenant.Payroll.DeleteAsync(EmployeeUrl(scene), Ct);

        Assert.True(detail.GetProperty("canDelete").GetBoolean());
        Assert.True(deleted.StatusCode == HttpStatusCode.NoContent, await BodyAsync(deleted));
    }
}
