using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Qep.Testing;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollExportApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Dar de alta frente a la nómina congelada (spec 2026-12-13): un período <c>Approved</c> o <c>Closed</c> de la compañía del contrato
/// se pagó sin la persona, así que un contrato cuyos días lo alcanzan se rechaza. Reloj del harness: 2026-11-10, quincena
/// 2026-11-01..15; la escena trae dos empleados.
/// </summary>
public sealed class HireFrozenPayrollGuardApiTests : IClassFixture<PayrollApiFixture>
{
    private const string Blocked = "hr.contract.used_by_payroll";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public HireFrozenPayrollGuardApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private static async Task ApproveAsync(Scene scene)
    {
        await TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });
        await TransitionAsync(scene, "approve");
    }

    private static async Task<HttpResponseMessage> HireResponseAsync(
        Scene scene, Dictionary<string, object?> body, string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{scene.Tenant.HrBase}/employees")
        {
            Content = JsonContent.Create(body),
        };
        var response = await scene.Tenant.Payroll.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        return response;
    }

    private static Dictionary<string, object?> Body(
        Scene scene, string startDate, string documentNumber = "3003", string duration = "Indefinite", string? endDate = null) =>
        HireBody(scene.Setup, duration: duration, startDate: startDate, endDate: endDate, documentNumber: documentNumber);

    private static async Task AssertRejectedAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal(Blocked, CodeOf(await JsonOfAsync(response)));
    }

    private static async Task AssertCreatedAsync(HttpResponseMessage response) =>
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));

    private static async Task<int> EmployeeCountAsync(Scene scene)
    {
        var response = await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.HrBase}/employees", Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return (await JsonOfAsync(response)).GetProperty("items").GetArrayLength();
    }

    [Fact]
    public async Task AnApprovedPeriodBlocksHiringInsideIt()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);

        await AssertRejectedAsync(await HireResponseAsync(scene, Body(scene, "2026-11-12"), "hire_used_by_payroll_422.json"));

        Assert.Equal(2, await EmployeeCountAsync(scene));
    }

    [Fact]
    public async Task AnApprovedPeriodBlocksHiringAnOpenContractThatStartedBefore()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);

        await AssertRejectedAsync(await HireResponseAsync(scene, Body(scene, "2026-10-01")));
    }

    [Fact]
    public async Task AClosedPeriodBlocksHiring()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);
        await TransitionAsync(scene, "close");

        await AssertRejectedAsync(await HireResponseAsync(scene, Body(scene, "2026-11-12")));
    }

    [Fact]
    public async Task HiringAfterTheApprovedPeriodWorks()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);

        await AssertCreatedAsync(await HireResponseAsync(scene, Body(scene, "2026-11-16")));
    }

    [Fact]
    public async Task AFixedTermThatEndsBeforeTheApprovedPeriodWorks()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);

        await AssertCreatedAsync(await HireResponseAsync(
            scene, Body(scene, "2026-10-01", duration: "FixedTerm", endDate: "2026-10-31")));
    }

    [Fact]
    public async Task ALiquidatedOrReopenedPeriodDoesNotBlockHiring()
    {
        var scene = await NewSceneAsync(_fixture);
        await TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });
        await AssertCreatedAsync(await HireResponseAsync(scene, Body(scene, "2026-11-12")));

        // The hire changed Hr, so the quincena is liquidated again before approving.
        await ApproveAsync(scene);
        await TransitionAsync(scene, "reopen", new { reason = "Ingreso registrado tarde" });
        await AssertCreatedAsync(await HireResponseAsync(scene, Body(scene, "2026-11-12", documentNumber: "4004")));
    }

    [Fact]
    public async Task HiringInACompanyWithoutPeriodsWorks()
    {
        var scene = await NewSceneAsync(_fixture);
        var other = await SeedSecondCompanyAsync(scene.Tenant);
        await ApproveAsync(scene);

        var elsewhere = scene with
        {
            Setup = scene.Setup with { Company = other.Company, SiteId = other.SiteId, WorkplaceId = other.WorkplaceId },
        };
        await AssertCreatedAsync(await HireResponseAsync(elsewhere, Body(elsewhere, "2026-11-12")));
    }
}
