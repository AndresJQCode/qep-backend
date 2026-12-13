using System.Net;
using System.Text.Json;
using Modules.Payroll.Application;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollExportApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// El archivo plano de Bancolombia de una quincena, de punta a punta. Una empresa de clase I con cinco cuentas (sólo dos pagan) y
/// empleados con 1 750 905 de salario desde 2025 (el ancla de <see cref="PayrollExportApiTests"/>: neto 929 965 cada uno): Ana en
/// Bancolombia, Carlos en otro banco y Elena con «Otro». Datos inventados. El reloj está en 2026-11-10 10:00 de Bogotá.
/// </summary>
public sealed class PayrollBankFileApiTests : IClassFixture<PayrollApiFixture>
{
    private const string CompanyName = "Comercializadora QEP S.A.S.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollBankFileApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private sealed record Hire(string FirstName, string LastName, string DocumentNumber, object? Payment, string DocumentType = "CC");

    private sealed record BankScene(PayrollTenant Tenant, SeededSetup Setup, IReadOnlyDictionary<string, Guid> Employees, Guid PeriodId)
    {
        public string PeriodUrl => $"{Tenant.Url}/periods/{PeriodId}";

        public Guid Id(string fullName) => Employees[fullName];
    }

    private static object Transfer(string bankCode, string accountType, string accountNumber) =>
        new { paymentMethod = "BankTransfer", bankCode, bankAccountType = accountType, bankAccountNumber = accountNumber };

    private static readonly Hire Ana = new("Ana", "Pérez", "1020304050", Transfer("1007", "Savings", "40512345678"));
    private static readonly Hire Carlos = new("Carlos", "Díaz", "79000111", Transfer("1051", "Checking", "998877665544"));
    private static readonly Hire Elena = new("Elena", "Ruiz", "52123456", new { paymentMethod = "Other" });

    private static object[] CompanyAccounts() =>
    [
        new { bankCode = "1007", accountType = "Savings", accountNumber = "12345678901", currency = "COP" },
        new { bankCode = "1007", accountType = "Checking", accountNumber = "123456789012", currency = "COP" },
        new { bankCode = "1007", accountNumber = "5550001", currency = "COP" },
        new { bankCode = "1007", accountType = "Savings", accountNumber = "5550002", currency = "USD" },
        new { bankCode = "1051", accountType = "Savings", accountNumber = "5550003", currency = "COP" },
    ];

    private async Task<BankScene> NewSceneAsync(string taxId = "900.123.456-7", params Hire[] hires)
    {
        var tenant = await NewTenantAsync(_fixture);
        var company = await SeedCompanyAsync(
            tenant, CompanyName, "Principal", "Bodega", riskClass: "I", taxId: taxId, bankAccounts: CompanyAccounts());
        var area = await CreatedAsync(tenant.Payroll, $"{tenant.HrBase}/areas", new { name = "Operaciones" });
        var position = await CreatedAsync(tenant.Payroll, $"{tenant.HrBase}/positions", new { name = "Analista" });
        var setup = new SeededSetup(
            company.Company, company.SiteId, company.WorkplaceId, area.GetProperty("id").GetGuid(), position.GetProperty("id").GetGuid());

        var employees = new Dictionary<string, Guid>();
        foreach (var hire in hires.Length == 0 ? [Ana, Carlos, Elena] : hires)
        {
            var body = HireBody(
                setup, startDate: "2025-01-01", amount: 1_750_905m, documentNumber: hire.DocumentNumber,
                firstName: hire.FirstName, lastName: hire.LastName);
            body["documentType"] = hire.DocumentType;
            body["payment"] = hire.Payment;
            employees[$"{hire.FirstName} {hire.LastName}"] = EmployeeIdOf(await HireAsync(tenant, body));
        }

        var ensured = await tenant.Payroll.PostAsync($"{tenant.Url}/companies/{setup.Company.Id}/periods/ensure-current", null, Ct);
        Assert.Equal(HttpStatusCode.OK, ensured.StatusCode);
        var periodId = (await JsonOfAsync(ensured)).GetProperty("items")[0].GetProperty("id").GetGuid();
        return new BankScene(tenant, setup, employees, periodId);
    }

    private static async Task TransitionAsync(BankScene scene, string action, object? body = null)
    {
        var response = await PostAsync(
            scene.Tenant.Payroll, $"{scene.PeriodUrl}/{action}", await VersionAsync(scene.Tenant.Payroll, scene.PeriodUrl), body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    private static Task LiquidateAsync(BankScene scene) => TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });

    private static async Task ApprovedAsync(BankScene scene)
    {
        await LiquidateAsync(scene);
        await TransitionAsync(scene, "approve");
    }

    private static async Task<bool> CanExportBankFileAsync(BankScene scene, HttpClient client)
    {
        var response = await client.GetAsync(scene.PeriodUrl, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOfAsync(response)).GetProperty("period").GetProperty("can").GetProperty("exportBankFile").GetBoolean();
    }

    [Fact]
    public async Task ExportBankFileFollowsTheStatusAndThePermission()
    {
        var scene = await NewSceneAsync();
        using var reader = scene.Tenant.Client(PayrollPermissions.PeriodRead);

        Assert.False(await CanExportBankFileAsync(scene, scene.Tenant.Payroll));
        await LiquidateAsync(scene);
        Assert.False(await CanExportBankFileAsync(scene, scene.Tenant.Payroll));

        await TransitionAsync(scene, "approve");
        Assert.True(await CanExportBankFileAsync(scene, scene.Tenant.Payroll));
        Assert.False(await CanExportBankFileAsync(scene, reader));

        await TransitionAsync(scene, "close");
        Assert.True(await CanExportBankFileAsync(scene, scene.Tenant.Payroll));

        await TransitionAsync(scene, "reopen", new { reason = "Corregir" });
        Assert.False(await CanExportBankFileAsync(scene, scene.Tenant.Payroll));
        scene.Tenant.Dispose();
    }
}
