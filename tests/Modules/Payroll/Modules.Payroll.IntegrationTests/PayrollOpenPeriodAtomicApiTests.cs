using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Npgsql;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Card 761: a 422 while opening periods leaves nothing saved. Own class and database: the legal table is global to the database and
/// the tests that load the 2027 values remove them in <c>finally</c>. The migrations seed 2025 and 2026, so moving the clock into
/// 2027 is enough to have a year without values.
/// </summary>
public sealed class PayrollOpenPeriodAtomicApiTests : IClassFixture<PayrollApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollOpenPeriodAtomicApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private static string PeriodsUrl(PayrollTenant tenant, Guid companyId) => $"{tenant.Url}/companies/{companyId}/periods";

    private static Task<HttpResponseMessage> EnsureAsync(PayrollTenant tenant, Guid companyId) =>
        tenant.Payroll.PostAsync($"{PeriodsUrl(tenant, companyId)}/ensure-current", null, Ct);

    private static Task<HttpResponseMessage> OpenNextAsync(PayrollTenant tenant, Guid companyId) =>
        tenant.Payroll.PostAsync($"{PeriodsUrl(tenant, companyId)}/open-next", null, Ct);

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> ListAsync(PayrollTenant tenant, Guid companyId) =>
        await OkAsync(await tenant.Payroll.GetAsync(PeriodsUrl(tenant, companyId), Ct));

    private static async Task AssertMissingLegalValuesAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == (HttpStatusCode)422, await BodyAsync(response));
        Assert.Equal("payroll.legal_parameter.missing", CodeOf(await JsonOfAsync(response)));
    }

    private static List<(Guid Id, string StartDate, long Version)> Periods(JsonElement list) =>
        list.GetProperty("items").EnumerateArray()
            .Select(item => (
                item.GetProperty("id").GetGuid(),
                item.GetProperty("startDate").GetString()!,
                item.GetProperty("version").GetInt64()))
            .ToList();

    private async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    private async Task<long> CreatedPeriodAuditsAsync(Guid tenantId)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM audit.entries WHERE tenant_id = @tenant AND action = @action", connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("action", PayrollAuditActions.PeriodCreated);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task EnsuringAYearWithoutLegalValuesSavesNothing()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var before = Periods(await OkAsync(await EnsureAsync(tenant, setup.Company.Id)));
        _fixture.Clock.UtcNow = new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.Zero);

        await AssertMissingLegalValuesAsync(await EnsureAsync(tenant, setup.Company.Id));

        Assert.Equal(before, Periods(await ListAsync(tenant, setup.Company.Id)));
        Assert.Equal(1, await CreatedPeriodAuditsAsync(tenant.Id));
    }

    [Fact]
    public async Task OpeningNextIntoAYearWithoutLegalValuesSavesNothingEvenTwice()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var before = await OpenDecemberAsync(tenant, setup.Company.Id);

        await AssertMissingLegalValuesAsync(await OpenNextAsync(tenant, setup.Company.Id));
        await AssertMissingLegalValuesAsync(await OpenNextAsync(tenant, setup.Company.Id));

        var after = await ListAsync(tenant, setup.Company.Id);
        Assert.Equal(before, Periods(after));
        Assert.Equal("2027-01-01", after.GetProperty("nextPeriodStartsOn").GetString());
    }

    // Both halves of December 2026 open and today in the second one.
    private async Task<List<(Guid Id, string StartDate, long Version)>> OpenDecemberAsync(PayrollTenant tenant, Guid companyId)
    {
        _fixture.Clock.UtcNow = new DateTimeOffset(2026, 12, 10, 15, 0, 0, TimeSpan.Zero);
        await OkAsync(await EnsureAsync(tenant, companyId));
        _fixture.Clock.UtcNow = new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
        var periods = Periods(await OkAsync(await EnsureAsync(tenant, companyId)));
        Assert.Equal(["2026-12-16", "2026-12-01"], periods.Select(period => period.StartDate));
        return periods;
    }
}
