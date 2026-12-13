using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Qep.Testing;
using static Modules.Hr.IntegrationTests.HrApiSeeds;

namespace Modules.Hr.IntegrationTests;

/// <summary>
/// El banco del catálogo en el pago del empleado (spec 2026-12-13): se guarda el código, el nombre lo pone el catálogo y el
/// texto libre del frontend actual sigue entrando. Los números de cuenta son inventados.
/// </summary>
public sealed class EmployeeBankCodeApiTests : IClassFixture<HrApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HrApiFixture _fixture;

    public EmployeeBankCodeApiTests(HrApiFixture fixture) => _fixture = fixture;

    private static JsonElement PaymentOf(JsonElement detail) => detail.GetProperty("employee").GetProperty("payment");

    private static void AssertBank(JsonElement detail, string? code, string name)
    {
        var payment = PaymentOf(detail);
        var bankCode = payment.GetProperty("bankCode");
        Assert.Equal(code, bankCode.ValueKind == JsonValueKind.Null ? null : bankCode.GetString());
        Assert.Equal(name, payment.GetProperty("bankName").GetString());
    }

    private static object Payment(string? bankCode = null, string? bankName = null, string accountType = "Savings") =>
        new
        {
            paymentMethod = "BankTransfer",
            bankName,
            bankCode,
            bankAccountType = accountType,
            bankAccountNumber = "12345678901",
        };

    [Fact]
    public async Task HireWithABankCodeStoresAndReturnsIt()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var body = HireBody(setup, payment: new
        {
            paymentMethod = "BankTransfer",
            bankCode = "1007",
            bankAccountType = "Savings",
            bankAccountNumber = "12345678901",
        });

        var response = await PostEmployeeAsync(tenant, body);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await JsonOfAsync(response);
        AssertBank(created, "1007", "Bancolombia");
        AssertBank(await GetEmployeeAsync(tenant, created), "1007", "Bancolombia");
        await ApiEvidence.WriteAsync("Employees_post_con_bank_code_devuelve_201.json", response.RequestMessage!, body, response);
    }

    [Fact]
    public async Task UpdatingThePaymentWithABankCodeStoresAndReturnsIt()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);
        var body = new
        {
            paymentMethod = "BankTransfer",
            bankCode = "1051",
            bankAccountType = "Checking",
            bankAccountNumber = "12345678901",
        };

        var response = await PutAsync(tenant.Hr, $"{EmployeeUrl(tenant, detail)}/payment", body, Version(detail));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertBank(await JsonOfAsync(response), "1051", "Banco Davivienda");
        AssertBank(await GetEmployeeAsync(tenant, detail), "1051", "Banco Davivienda");
        await ApiEvidence.WriteAsync("Employees_put_payment_con_bank_code_devuelve_200.json", response.RequestMessage!, body, response);
    }

    [Fact]
    public async Task AnUnknownBankCodeIs422OnItsField()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);
        var body = Payment(bankCode: "9999");

        var updated = await PutAsync(tenant.Hr, $"{EmployeeUrl(tenant, detail)}/payment", body, Version(detail));
        var hired = await PostEmployeeAsync(tenant, HireBody(setup, documentNumber: "2030405060", payment: body));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, updated.StatusCode);
        var problem = await JsonOfAsync(updated);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "bankCode"), problem.GetRawText());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, hired.StatusCode);
        var hireProblem = await JsonOfAsync(hired);
        Assert.True(HasError(hireProblem, "payment.bankCode"), hireProblem.GetRawText());
        await ApiEvidence.WriteAsync(
            "Employees_put_payment_bank_code_desconocido_devuelve_422.json", updated.RequestMessage!, body, updated);
    }

    [Fact]
    public async Task ABankNameAloneIsLinkedWhenItMatchesExactly()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);
        // El cuerpo del frontend actual: no conoce `bankCode`.
        var body = new
        {
            paymentMethod = "BankTransfer",
            bankName = " bancolombia ",
            bankAccountType = "Savings",
            bankAccountNumber = "12345678901",
        };

        var response = await PutAsync(tenant.Hr, $"{EmployeeUrl(tenant, detail)}/payment", body, Version(detail));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertBank(await JsonOfAsync(response), "1007", "Bancolombia");
        await ApiEvidence.WriteAsync("Employees_put_payment_solo_bank_name_enlaza_200.json", response.RequestMessage!, body, response);
    }

    [Fact]
    public async Task AFreeBankNameStaysUnlinked()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup);

        var response = await PutAsync(
            tenant.Hr, $"{EmployeeUrl(tenant, detail)}/payment", Payment(bankName: "Banco de mi pueblo"), Version(detail));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertBank(await JsonOfAsync(response), null, "Banco de mi pueblo");
        AssertBank(await GetEmployeeAsync(tenant, detail), null, "Banco de mi pueblo");
    }
}
