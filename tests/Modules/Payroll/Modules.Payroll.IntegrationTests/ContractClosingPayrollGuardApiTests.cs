using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Hr.Application;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollExportApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Cerrar un contrato (terminar, convertir, desactivar) frente a la nómina congelada (spec 2026-12-11): un período <c>Approved</c> o
/// <c>Closed</c> con resultado guardado del empleado bloquea el cierre cuyo primer día sin cubrir cae dentro o antes de su fin.
/// Reloj del harness: 2026-11-10, quincena 2026-11-01..15.
/// </summary>
public sealed class ContractClosingPayrollGuardApiTests : IClassFixture<PayrollApiFixture>
{
    private const string Blocked = "hr.contract.used_by_payroll";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public ContractClosingPayrollGuardApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private static async Task<JsonElement> DetailAsync(Scene scene, HttpClient? client = null)
    {
        var response = await (client ?? scene.Tenant.Payroll).GetAsync($"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}", Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<string> ContractUrlAsync(Scene scene) =>
        $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}/contracts/" +
        $"{(await DetailAsync(scene)).GetProperty("contract").GetProperty("id").GetGuid()}";

    private static Task<HttpResponseMessage> TerminateAsync(Scene scene, string contractUrl, string date) =>
        scene.Tenant.Payroll.PostAsJsonAsync(
            $"{contractUrl}/terminate", new { reason = "Resignation", date, notes = (string?)null }, Ct);

    private static Task<HttpResponseMessage> ConvertAsync(Scene scene, string contractUrl, string startDate) =>
        scene.Tenant.Payroll.PostAsJsonAsync(
            $"{contractUrl}/conversion", HireBody(scene.Setup, startDate: startDate)["contract"], Ct);

    private static Task<HttpResponseMessage> DeactivateAsync(Scene scene, string date) =>
        scene.Tenant.Payroll.PostAsJsonAsync($"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}/deactivate", new { date }, Ct);

    private static async Task AssertRejectedAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal(Blocked, CodeOf(await JsonOfAsync(response)));
    }

    private static async Task AssertOkAsync(HttpResponseMessage response) =>
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));

    private async Task<Scene> ApprovedSceneAsync()
    {
        var scene = await NewSceneAsync(_fixture);
        await TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });
        await TransitionAsync(scene, "approve");
        return scene;
    }

    [Fact]
    public async Task AnApprovedPeriodBlocksTerminatingInsideIt()
    {
        var scene = await ApprovedSceneAsync();
        var medical = CreateClient(
            _fixture.Factory, SubjectId, scene.Tenant.IdText, [.. AllPermissions, HrPermissions.MedicalRead]);

        await AssertRejectedAsync(await TerminateAsync(scene, await ContractUrlAsync(scene), "2026-11-10"));

        var detail = await DetailAsync(scene);
        Assert.Equal("Active", detail.GetProperty("contract").GetProperty("status").GetString());
        var exams = await medical.GetAsync($"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}/medical-exams", Ct);
        Assert.True(exams.StatusCode == HttpStatusCode.OK, await BodyAsync(exams));
        Assert.Equal(JsonValueKind.Null, (await JsonOfAsync(exams)).GetProperty("exitRequirement").ValueKind);
    }

    [Fact]
    public async Task AnApprovedPeriodBlocksAConversionStartingInsideIt()
    {
        var scene = await ApprovedSceneAsync();

        await AssertRejectedAsync(await ConvertAsync(scene, await ContractUrlAsync(scene), "2026-11-10"));

        Assert.Equal("Active", (await DetailAsync(scene)).GetProperty("contract").GetProperty("status").GetString());
    }

    [Fact]
    public async Task AnApprovedPeriodBlocksDeactivatingInsideIt()
    {
        var scene = await ApprovedSceneAsync();

        await AssertRejectedAsync(await DeactivateAsync(scene, "2026-11-10"));

        Assert.Equal("Active", (await DetailAsync(scene)).GetProperty("contract").GetProperty("status").GetString());
    }

    [Fact]
    public async Task ALiquidatedPeriodDoesNotBlockTerminating()
    {
        var scene = await NewSceneAsync(_fixture);
        await TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });

        await AssertOkAsync(await TerminateAsync(scene, await ContractUrlAsync(scene), "2026-11-10"));
    }

    [Fact]
    public async Task ADraftPeriodDoesNotBlockTerminating()
    {
        var scene = await NewSceneAsync(_fixture);

        await AssertOkAsync(await TerminateAsync(scene, await ContractUrlAsync(scene), "2026-11-10"));
    }

    [Fact]
    public async Task AReopenedPeriodDoesNotBlockTerminating()
    {
        var scene = await ApprovedSceneAsync();
        await TransitionAsync(scene, "reopen", new { reason = "Corregir" });

        await AssertOkAsync(await TerminateAsync(scene, await ContractUrlAsync(scene), "2026-11-10"));
    }

    [Fact]
    public async Task ConvertingAfterTheApprovedPeriodWorks()
    {
        var scene = await ApprovedSceneAsync();

        await AssertOkAsync(await ConvertAsync(scene, await ContractUrlAsync(scene), "2026-11-16"));
    }

    [Fact]
    public async Task DeactivatingAfterTheApprovedPeriodWorks()
    {
        var scene = await ApprovedSceneAsync();

        await AssertOkAsync(await DeactivateAsync(scene, "2026-11-15"));
    }

    [Fact]
    public async Task TerminatingAfterTheApprovedPeriodWorks()
    {
        var scene = await ApprovedSceneAsync();

        await AssertOkAsync(await TerminateAsync(scene, await ContractUrlAsync(scene), "2026-11-15"));
    }
}
