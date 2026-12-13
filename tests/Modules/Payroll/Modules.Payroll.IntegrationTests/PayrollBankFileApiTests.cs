using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Payroll.Application;
using Qep.Testing;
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

    private sealed record Hire(string FirstName, string LastName, string DocumentNumber, object? Payment, string DocumentType = "CC", string? Country = null);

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
            body["country"] = hire.Country;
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

    private static async Task<(HttpRequestMessage Request, HttpResponseMessage Response)> SendAsync(
        HttpClient client, HttpMethod method, string url, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return (request, await client.SendAsync(request, Ct));
    }

    private static Task<(HttpRequestMessage Request, HttpResponseMessage Response)> PreviewAsync(
        BankScene scene, HttpClient? client = null) =>
        SendAsync(client ?? scene.Tenant.Payroll, HttpMethod.Get, $"{scene.PeriodUrl}/bank-file/preview");

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, await BodyAsync(response));
        Assert.Equal(code, CodeOf(await JsonOfAsync(response)));
    }

    private static (Guid EmployeeId, string FullName, string Reason)[] EntriesOf(JsonElement list) =>
        list.EnumerateArray()
            .Select(entry => (
                entry.GetProperty("employeeId").GetGuid(),
                entry.GetProperty("fullName").GetString()!,
                entry.GetProperty("reason").GetString()!))
            .ToArray();

    private static readonly Hire[] WithMissingData =
    [
        Ana, Carlos, Elena,
        new("Diego", "Mora", "80111222", null),
        new("Fabián", "Gil", "80333444", new
        {
            paymentMethod = "BankTransfer",
            bankName = "Banco de mi pueblo",
            bankAccountType = "Savings",
            bankAccountNumber = "123456",
        }),
        new("Gloria", "Vega", "AB123456", Transfer("1007", "Savings", "40599999999"), "PA", "VE"),
    ];

    [Fact]
    public async Task ThePreviewListsThePayingAccountsAndWhoIsPaid()
    {
        var scene = await NewSceneAsync();
        await ApprovedAsync(scene);

        var (request, response) = await PreviewAsync(scene);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await ApiEvidence.WriteAsync("Payroll_bank_file_preview_devuelve_200.json", request, null, response);
        var preview = await JsonOfAsync(response);
        Assert.Equal(
            [("12345678901", "Bancolombia", "Savings"), ("123456789012", "Bancolombia", "Checking")],
            preview.GetProperty("accounts").EnumerateArray()
                .Select(account => (
                    account.GetProperty("accountNumber").GetString()!,
                    account.GetProperty("bankName").GetString()!,
                    account.GetProperty("accountType").GetString()!))
                .ToArray());
        Assert.Equal(2, preview.GetProperty("paidCount").GetInt32());
        Assert.Equal(1_859_930m, preview.GetProperty("total").GetDecimal());
        Assert.Equal([(scene.Id("Elena Ruiz"), "Elena Ruiz", "PaymentOther")], EntriesOf(preview.GetProperty("excluded")));
        Assert.Empty(EntriesOf(preview.GetProperty("missing")));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ThePreviewNamesTheMissingData()
    {
        var scene = await NewSceneAsync(hires: WithMissingData);
        await ApprovedAsync(scene);

        var (_, response) = await PreviewAsync(scene);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var missing = (await JsonOfAsync(response)).GetProperty("missing");
        Assert.Equal(
            [
                (scene.Id("Diego Mora"), "Diego Mora", "PaymentMethodMissing"),
                (scene.Id("Fabián Gil"), "Fabián Gil", "BankCodeMissing"),
                (scene.Id("Gloria Vega"), "Gloria Vega", "DocumentNotNumeric"),
            ],
            EntriesOf(missing));
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ThePreviewOfAnUnapprovedPeriodIs422()
    {
        var scene = await NewSceneAsync();

        await AssertProblemAsync((await PreviewAsync(scene)).Response, (HttpStatusCode)422, "payroll.bank_file.period_not_approved");

        await LiquidateAsync(scene);
        var (request, liquidated) = await PreviewAsync(scene);
        await AssertProblemAsync(liquidated, (HttpStatusCode)422, "payroll.bank_file.period_not_approved");
        await ApiEvidence.WriteAsync("Payroll_bank_file_preview_sin_aprobar_devuelve_422.json", request, null, liquidated);

        await TransitionAsync(scene, "approve");
        await TransitionAsync(scene, "reopen", new { reason = "Corregir" });
        await AssertProblemAsync((await PreviewAsync(scene)).Response, (HttpStatusCode)422, "payroll.bank_file.period_not_approved");
        scene.Tenant.Dispose();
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
