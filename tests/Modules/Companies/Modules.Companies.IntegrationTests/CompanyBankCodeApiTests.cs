using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Companies.Application;
using Qep.Testing;
using static Modules.Companies.IntegrationTests.CompaniesApiHarness;

namespace Modules.Companies.IntegrationTests;

/// <summary>Spec 2026-12-13 (catálogo de bancos): el código de compensación y el tipo de cuenta de cada cuenta.</summary>
public sealed class CompanyBankCodeApiTests
{
    private static object Body(Guid cityId, params object[] bankAccounts) => new
    {
        name = "Andes Logistica S.A.S.",
        bankAccounts,
        taxId = "900.111.222-3",
        country = "CO",
        documentType = "NIT",
        cityId,
    };

    private static object Account(string bankCode, string accountType, string accountNumber = "CTA-000123") =>
        new { bankCode, accountType, accountNumber, currency = "COP" };

    private static HttpRequestMessage PostRequest(object body) =>
        new(HttpMethod.Post, CompaniesUrl()) { Content = JsonContent.Create(body) };

    private static async Task<CompanyResponse> ReadCompanyAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<CompanyResponse>(TestContext.Current.CancellationToken))!;

    private static async Task<CompanyResponse> GetCompanyAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<CompanyResponse>($"{CompaniesUrl()}/{id}", TestContext.Current.CancellationToken))!;

    private static async Task<(string? Code, string[] Fields)> ProblemAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return (document.RootElement.GetProperty("code").GetString(), await ValidationFieldsAsync(response));
    }

    [Fact]
    public async Task CreateWithBankCodeAndAccountTypeStoresAndReturnsThem()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var body = Body(await EnsureCityIdAsync(client), Account("1007", "Savings"));
        using var request = PostRequest(body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Companies_post_con_bank_code_devuelve_201.json", request, body, response);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadCompanyAsync(response);
        var detail = await GetCompanyAsync(client, created.Id);
        foreach (var account in new[] { Assert.Single(created.BankAccounts), Assert.Single(detail.BankAccounts) })
        {
            Assert.Equal("1007", account.BankCode);
            Assert.Equal("Savings", account.AccountType);
            Assert.Equal("Bancolombia", account.BankName);
        }
    }

    [Fact]
    public async Task UpdateWithBankCodeAndAccountTypeStoresAndReturnsThem()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var company = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");
        var body = Body(await EnsureCityIdAsync(client), Account("1051", "Checking"));
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{CompaniesUrl()}/{company.Id}")
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{company.Version}\"");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Companies_put_con_bank_code_devuelve_200.json", request, body, response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var account = Assert.Single((await GetCompanyAsync(client, company.Id)).BankAccounts);
        Assert.Equal("1051", account.BankCode);
        Assert.Equal("Checking", account.AccountType);
        Assert.Equal("Banco Davivienda", account.BankName);
    }

    [Fact]
    public async Task CreateWithAnUnknownBankCodeReturns422OnItsField()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var body = Body(
            await EnsureCityIdAsync(client),
            Account("1007", "Savings", "CTA-1"),
            Account("9999", "Savings", "CTA-2"));
        using var request = PostRequest(body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Companies_post_bank_code_desconocido_devuelve_422.json", request, body, response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, fields) = await ProblemAsync(response);
        Assert.Equal("companies.company.bank_code_unknown", code);
        Assert.Equal("bankAccounts[1].bankCode", Assert.Single(fields));
    }

    [Fact]
    public async Task CreateWithAnInvalidAccountTypeReturns422OnItsField()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var body = Body(await EnsureCityIdAsync(client), Account("1007", "Ahorros"));
        using var request = PostRequest(body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Companies_post_account_type_invalido_devuelve_422.json", request, body, response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, fields) = await ProblemAsync(response);
        Assert.Equal("companies.company.account_type_invalid", code);
        Assert.Equal("bankAccounts[0].accountType", Assert.Single(fields));
    }

    // El frontend actual no manda los campos nuevos: el nombre libre sigue como hoy.
    [Fact]
    public async Task CreateWithoutTheNewFieldsStillWorks()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var body = Body(await EnsureCityIdAsync(client), BankAccount("CTA-000123"));
        using var request = PostRequest(body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Companies_post_sin_campos_nuevos_devuelve_201.json", request, body, response);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var created = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var account = Assert.Single(created.RootElement.GetProperty("bankAccounts").EnumerateArray().ToList());
        Assert.Equal("Bancolombia", account.GetProperty("bankName").GetString());
        Assert.Equal(JsonValueKind.Null, account.GetProperty("bankCode").ValueKind);
        Assert.Equal(JsonValueKind.Null, account.GetProperty("accountType").ValueKind);

        var list = await client.GetFromJsonAsync<JsonElement>(CompaniesUrl(), TestContext.Current.CancellationToken);
        var listed = Assert.Single(list.GetProperty("items").EnumerateArray().ToList())
            .GetProperty("bankAccounts")[0];
        Assert.Equal("Bancolombia", listed.GetProperty("bankName").GetString());
        Assert.Equal("CTA-000123", listed.GetProperty("accountNumber").GetString());
    }
}
