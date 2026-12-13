using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Qep.Testing;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollExportApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Extender un contrato (renovar, convertir a indefinido, reincorporar, o convertir de tipo cuando agrega días) frente a la nómina congelada (spec 2026-12-12): un período
/// <c>Approved</c> o <c>Closed</c> de la compañía, con o sin resultado guardado del empleado (spec 2026-12-13), bloquea la extensión
/// cuyos días agregados caen dentro de su rango o antes de su fin. Reloj del harness: 2026-11-10, quincena 2026-11-01..15.
/// </summary>
public sealed class ContractExtensionPayrollGuardApiTests : IClassFixture<PayrollApiFixture>
{
    private const string Blocked = "hr.contract.used_by_payroll";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public ContractExtensionPayrollGuardApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    /// <summary>Un empleado a término fijo que termina el 2026-11-10, dentro de la quincena 2026-11-01..15.</summary>
    private async Task<Scene> FixedTermSceneAsync()
    {
        var tenant = await NewTenantAsync(_fixture);
        var company = await SeedCompanyAsync(tenant, "Comercializadora QEP S.A.S.", "Principal", "Bodega", riskClass: "I");
        var area = await CreatedAsync(tenant.Payroll, $"{tenant.HrBase}/areas", new { name = "Operaciones" });
        var position = await CreatedAsync(tenant.Payroll, $"{tenant.HrBase}/positions", new { name = "Analista" });
        var setup = new SeededSetup(
            company.Company, company.SiteId, company.WorkplaceId, area.GetProperty("id").GetGuid(), position.GetProperty("id").GetGuid());
        var employee = await HireAsync(
            tenant,
            HireBody(setup, duration: "FixedTerm", startDate: "2025-11-11", endDate: "2026-11-10", amount: 1_750_905m));
        return await WithPeriodAsync(tenant, setup, EmployeeIdOf(employee));
    }

    /// <summary>Un empleado indefinido contratado desde 2025-01-01.</summary>
    private async Task<Scene> IndefiniteSceneAsync()
    {
        var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var employee = await HireAsync(tenant, HireBody(setup, startDate: "2025-01-01", amount: 1_750_905m));
        return await WithPeriodAsync(tenant, setup, EmployeeIdOf(employee));
    }

    /// <summary>
    /// Un empleado liquidable indefinido y otro a término fijo integral hasta el 2026-11-10, que la liquidación excluye: la quincena
    /// queda aprobada sin un resultado suyo. <c>EmployeeId</c> es el excluido.
    /// </summary>
    private async Task<Scene> ExcludedFixedTermSceneAsync()
    {
        var scene = await IndefiniteSceneAsync();
        var excluded = await HireAsync(
            scene.Tenant,
            HireBody(
                scene.Setup,
                duration: "FixedTerm",
                salaryType: "Integral",
                startDate: "2025-11-11",
                endDate: "2026-11-10",
                amount: 25_000_000m,
                documentNumber: "1002"));
        return scene with { EmployeeId = EmployeeIdOf(excluded) };
    }

    private static async Task<Scene> WithPeriodAsync(PayrollTenant tenant, SeededSetup setup, Guid employeeId)
    {
        var ensured = await tenant.Payroll.PostAsync($"{tenant.Url}/companies/{setup.Company.Id}/periods/ensure-current", null, Ct);
        Assert.Equal(HttpStatusCode.OK, ensured.StatusCode);
        var periodId = (await JsonOfAsync(ensured)).GetProperty("items")[0].GetProperty("id").GetGuid();
        return new Scene(tenant, setup, employeeId, Guid.Empty, periodId);
    }

    private static async Task ApproveAsync(Scene scene)
    {
        await TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });
        await TransitionAsync(scene, "approve");
    }

    private static async Task<JsonElement> DetailAsync(Scene scene)
    {
        var response = await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}", Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<string> ContractUrlAsync(Scene scene) =>
        $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}/contracts/" +
        $"{(await DetailAsync(scene)).GetProperty("contract").GetProperty("id").GetGuid()}";

    private static async Task<HttpResponseMessage> SendAsync(Scene scene, string url, object? body, string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await scene.Tenant.Payroll.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        return response;
    }

    private static Task<HttpResponseMessage> RenewAsync(Scene scene, string contractUrl, string newEndDate, string? evidence = null) =>
        SendAsync(scene, $"{contractUrl}/renewals", new { newEndDate, documentFileId = (Guid?)null }, evidence);

    private static Task<HttpResponseMessage> ConvertToIndefiniteAsync(Scene scene, string contractUrl, string? evidence = null) =>
        SendAsync(scene, $"{contractUrl}/convert-to-indefinite", null, evidence);

    private static Task<HttpResponseMessage> TerminateAsync(Scene scene, string contractUrl, string date) =>
        SendAsync(scene, $"{contractUrl}/terminate", new { reason = "Resignation", date, notes = (string?)null });

    private static Task<HttpResponseMessage> ReincorporateAsync(Scene scene, string startDate, string? evidence = null) =>
        SendAsync(
            scene,
            $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}/reincorporate",
            HireBody(scene.Setup, startDate: startDate, amount: 1_750_905m)["contract"],
            evidence);

    private static Task<HttpResponseMessage> ChangeTypeAsync(
        Scene scene, string contractUrl, string startDate, string duration = "Indefinite", string? endDate = null) =>
        SendAsync(
            scene,
            $"{contractUrl}/conversion",
            HireBody(scene.Setup, duration: duration, startDate: startDate, endDate: endDate, amount: 1_750_905m)["contract"]);

    private static async Task AssertRejectedAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal(Blocked, CodeOf(await JsonOfAsync(response)));
    }

    private static async Task AssertOkAsync(HttpResponseMessage response) =>
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));

    [Fact]
    public async Task AnApprovedPeriodBlocksRenewingAContractThatEndsInsideIt()
    {
        var scene = await FixedTermSceneAsync();
        await ApproveAsync(scene);

        await AssertRejectedAsync(await RenewAsync(
            scene, await ContractUrlAsync(scene), "2026-11-30", "renew_contract_used_by_payroll_422.json"));

        var contract = (await DetailAsync(scene)).GetProperty("contract");
        Assert.Equal("2026-11-10", contract.GetProperty("endDate").GetString());
        Assert.Equal(0, contract.GetProperty("renewals").GetArrayLength());
    }

    [Fact]
    public async Task AnApprovedPeriodBlocksConvertingToIndefiniteAContractThatEndsInsideIt()
    {
        var scene = await FixedTermSceneAsync();
        await ApproveAsync(scene);

        await AssertRejectedAsync(await ConvertToIndefiniteAsync(
            scene, await ContractUrlAsync(scene), "convert_to_indefinite_used_by_payroll_422.json"));

        var contract = (await DetailAsync(scene)).GetProperty("contract");
        Assert.Equal("FixedTerm", contract.GetProperty("duration").GetString());
        Assert.Equal("2026-11-10", contract.GetProperty("endDate").GetString());
    }

    [Fact]
    public async Task AnApprovedPeriodBlocksReincorporatingInsideIt()
    {
        var scene = await IndefiniteSceneAsync();
        await AssertOkAsync(await TerminateAsync(scene, await ContractUrlAsync(scene), "2026-11-05"));
        await ApproveAsync(scene);

        await AssertRejectedAsync(await ReincorporateAsync(scene, "2026-11-12", "reincorporate_used_by_payroll_422.json"));

        Assert.Equal(JsonValueKind.Null, (await DetailAsync(scene)).GetProperty("contract").ValueKind);
    }

    [Fact]
    public async Task ALiquidatedPeriodDoesNotBlockRenewing()
    {
        var scene = await FixedTermSceneAsync();
        await TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });

        await AssertOkAsync(await RenewAsync(scene, await ContractUrlAsync(scene), "2026-11-30"));
    }

    [Fact]
    public async Task RenewingAContractThatEndsAfterTheApprovedPeriodWorks()
    {
        var scene = await FixedTermSceneAsync();
        await AssertOkAsync(await RenewAsync(scene, await ContractUrlAsync(scene), "2026-11-30"));
        await ApproveAsync(scene);

        await AssertOkAsync(await RenewAsync(scene, await ContractUrlAsync(scene), "2026-12-31"));
    }

    [Fact]
    public async Task ReincorporatingAfterTheApprovedPeriodWorks()
    {
        var scene = await IndefiniteSceneAsync();
        await AssertOkAsync(await TerminateAsync(scene, await ContractUrlAsync(scene), "2026-11-05"));
        await ApproveAsync(scene);

        await AssertOkAsync(await ReincorporateAsync(scene, "2026-11-16"));
    }

    [Fact]
    public async Task AnApprovedPeriodWithoutTheEmployeeBlocksRenewing()
    {
        var scene = await ExcludedFixedTermSceneAsync();
        await ApproveAsync(scene);

        await AssertRejectedAsync(await RenewAsync(
            scene, await ContractUrlAsync(scene), "2026-11-30", "renew_without_result_used_by_payroll_422.json"));

        var contract = (await DetailAsync(scene)).GetProperty("contract");
        Assert.Equal("2026-11-10", contract.GetProperty("endDate").GetString());
        Assert.Equal(0, contract.GetProperty("renewals").GetArrayLength());
    }

    [Fact]
    public async Task AnApprovedPeriodWithoutTheEmployeeBlocksConvertingToIndefinite()
    {
        var scene = await ExcludedFixedTermSceneAsync();
        await ApproveAsync(scene);

        await AssertRejectedAsync(await ConvertToIndefiniteAsync(scene, await ContractUrlAsync(scene)));

        var contract = (await DetailAsync(scene)).GetProperty("contract");
        Assert.Equal("FixedTerm", contract.GetProperty("duration").GetString());
        Assert.Equal("2026-11-10", contract.GetProperty("endDate").GetString());
    }

    [Fact]
    public async Task AnApprovedPeriodWithoutTheEmployeeBlocksReincorporating()
    {
        var scene = await IndefiniteSceneAsync();
        await HireAsync(scene.Tenant, scene.Setup, "1002");
        await AssertOkAsync(await TerminateAsync(scene, await ContractUrlAsync(scene), "2026-10-31"));
        await ApproveAsync(scene);

        await AssertRejectedAsync(await ReincorporateAsync(
            scene, "2026-11-12", "reincorporate_without_result_used_by_payroll_422.json"));

        Assert.Equal(JsonValueKind.Null, (await DetailAsync(scene)).GetProperty("contract").ValueKind);
    }

    [Fact]
    public async Task ReincorporatingInACompanyWithoutPeriodsWorks()
    {
        var scene = await IndefiniteSceneAsync();
        var other = await SeedSecondCompanyAsync(scene.Tenant);
        await HireAsync(scene.Tenant, scene.Setup, "1002");
        await AssertOkAsync(await TerminateAsync(scene, await ContractUrlAsync(scene), "2026-10-31"));
        await ApproveAsync(scene);

        var elsewhere = scene with
        {
            Setup = scene.Setup with { Company = other.Company, SiteId = other.SiteId, WorkplaceId = other.WorkplaceId },
        };
        await AssertOkAsync(await ReincorporateAsync(elsewhere, "2026-11-12"));
    }

    // Cambiar de tipo también agrega días cuando el contrato nuevo pasa del fin del vigente (revisión de la rama).
    [Fact]
    public async Task AnApprovedPeriodWithoutTheEmployeeBlocksChangingTypePastTheCurrentEnd()
    {
        var scene = await ExcludedFixedTermSceneAsync();
        await ApproveAsync(scene);

        await AssertRejectedAsync(await ChangeTypeAsync(scene, await ContractUrlAsync(scene), "2026-11-11"));

        var contract = (await DetailAsync(scene)).GetProperty("contract");
        Assert.Equal("Active", contract.GetProperty("status").GetString());
        Assert.Equal("2026-11-10", contract.GetProperty("endDate").GetString());
    }

    [Fact]
    public async Task ChangingTypeWithoutAddingDaysWorks()
    {
        var scene = await ExcludedFixedTermSceneAsync();
        await ApproveAsync(scene);

        await AssertOkAsync(await ChangeTypeAsync(
            scene, await ContractUrlAsync(scene), "2026-11-05", duration: "FixedTerm", endDate: "2026-11-10"));
    }
}
