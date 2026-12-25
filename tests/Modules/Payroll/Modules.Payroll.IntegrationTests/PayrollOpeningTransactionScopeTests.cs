using System.Net;
using System.Text.Json;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Card 763: the transaction that opens a period composes only what it opens, so it does not grow with the saved periods. Own class
/// and database: the host counts the commands of the transaction and one test loads and removes the 2027 legal values.
/// </summary>
public sealed class PayrollOpeningTransactionScopeTests : IClassFixture<OpeningTransactionFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly OpeningTransactionFixture _fixture;

    public PayrollOpeningTransactionScopeTests(OpeningTransactionFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task TheOpeningTransactionDoesNotGrowWithTheSavedPeriods()
    {
        var withOne = await CommandsOfOpeningTheSecondHalfOfNovemberAsync(1, new DateOnly(2026, 11, 10));
        var withThree = await CommandsOfOpeningTheSecondHalfOfNovemberAsync(
            3, new DateOnly(2026, 10, 5), new DateOnly(2026, 11, 10));

        Assert.Equal(withOne, withThree);
    }

    // The 422 comes from a period already saved: nothing new may be left behind.
    [Fact]
    public async Task EnsuringWithASavedPeriodWithoutLegalValuesSavesNothing()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        _fixture.Clock.UtcNow = At(new DateOnly(2027, 1, 10));
        try
        {
            await LoadValuesOf2027Async();
            await EnsureOkAsync(tenant, setup.Company.Id);
            await RemoveValuesOf2027Async();
            _fixture.Clock.UtcNow = At(new DateOnly(2027, 1, 20));

            var response = await EnsureAsync(tenant, setup.Company.Id);

            Assert.True(response.StatusCode == (HttpStatusCode)422, await BodyAsync(response));
            Assert.Equal("payroll.legal_parameter.missing", CodeOf(await JsonOfAsync(response)));
            await LoadValuesOf2027Async();
            Assert.Equal(["2027-01-01"], StartDates(await ListOkAsync(tenant, setup.Company.Id)));
        }
        finally
        {
            await RemoveValuesOf2027Async();
        }
    }

    // A company with the periods that ensuring on those days leaves, plus the opening that is measured.
    private async Task<int> CommandsOfOpeningTheSecondHalfOfNovemberAsync(int saved, params DateOnly[] previousDays)
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await HireAsync(tenant, setup);
        foreach (var day in previousDays)
        {
            _fixture.Clock.UtcNow = At(day);
            await EnsureOkAsync(tenant, setup.Company.Id);
        }

        _fixture.Clock.UtcNow = At(new DateOnly(2026, 11, 20));
        // Leaves the legal values cached, so both openings start the same.
        Assert.Equal(saved, StartDates(await ListOkAsync(tenant, setup.Company.Id)).Count);
        _fixture.Probe.Reset();

        var opened = StartDates(await EnsureOkAsync(tenant, setup.Company.Id));

        Assert.Equal(saved + 1, opened.Count);
        Assert.Equal("2026-11-16", opened[0]);
        Assert.Equal(1, _fixture.Probe.Committed);
        return _fixture.Probe.Commands;
    }

    private static DateTimeOffset At(DateOnly day) => new(day.Year, day.Month, day.Day, 15, 0, 0, TimeSpan.Zero);

    private static string PeriodsUrl(PayrollTenant tenant, Guid companyId) => $"{tenant.Url}/companies/{companyId}/periods";

    private static Task<HttpResponseMessage> EnsureAsync(PayrollTenant tenant, Guid companyId) =>
        tenant.Payroll.PostAsync($"{PeriodsUrl(tenant, companyId)}/ensure-current", null, Ct);

    private static async Task<JsonElement> EnsureOkAsync(PayrollTenant tenant, Guid companyId) =>
        await OkAsync(await EnsureAsync(tenant, companyId));

    private static async Task<JsonElement> ListOkAsync(PayrollTenant tenant, Guid companyId) =>
        await OkAsync(await tenant.Payroll.GetAsync(PeriodsUrl(tenant, companyId), Ct));

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static List<string> StartDates(JsonElement list) =>
        list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("startDate").GetString()!).ToList();

    // The 2027 values are a copy of the ones in force from 2026-01-01.
    private Task LoadValuesOf2027Async() => ChangeLegalValuesAsync(
        _fixture,
        """
        INSERT INTO hr.legal_parameters (key, effective_from, value)
        SELECT key, DATE '2027-01-01', value FROM hr.legal_parameters WHERE effective_from = DATE '2026-01-01';
        INSERT INTO hr.legal_parameter_brackets (key, effective_from, lower_bound, upper_bound, rate)
        SELECT key, DATE '2027-01-01', lower_bound, upper_bound, rate
        FROM hr.legal_parameter_brackets WHERE effective_from = DATE '2026-01-01';
        """);

    private Task RemoveValuesOf2027Async() => ChangeLegalValuesAsync(
        _fixture,
        """
        DELETE FROM hr.legal_parameters WHERE effective_from = DATE '2027-01-01';
        DELETE FROM hr.legal_parameter_brackets WHERE effective_from = DATE '2027-01-01';
        """);
}
