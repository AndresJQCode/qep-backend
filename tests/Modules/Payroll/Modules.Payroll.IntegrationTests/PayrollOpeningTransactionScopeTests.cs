using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;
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

    private static readonly (DateOnly Start, DateOnly End, PayrollHalf Half) SecondHalfOfNovember =
        (new DateOnly(2026, 11, 16), new DateOnly(2026, 11, 30), PayrollHalf.Second);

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
            await LoadValuesOf2027Async(_fixture);
            await EnsureOkAsync(tenant, setup.Company.Id);
            await RemoveValuesOf2027Async(_fixture);
            _fixture.Clock.UtcNow = At(new DateOnly(2027, 1, 20));

            var response = await EnsureAsync(tenant, setup.Company.Id);

            Assert.True(response.StatusCode == (HttpStatusCode)422, await BodyAsync(response));
            Assert.Equal("payroll.legal_parameter.missing", CodeOf(await JsonOfAsync(response)));
            await LoadValuesOf2027Async(_fixture);
            Assert.Equal(["2027-01-01"], StartDates(await ListOkAsync(tenant, setup.Company.Id)));
        }
        finally
        {
            await RemoveValuesOf2027Async(_fixture);
        }
    }

    // Card 763: the race again, with a period already saved, which is composed before the transaction.
    [Fact]
    public async Task EnsuringWithASavedPeriodWhileAnotherRequestOpensTheNextOneAnswersTheWholeList()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var saved = await SaveTheFirstHalfOfNovemberAsync(tenant, setup.Company.Id);
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IPayrollUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        var other = await FlushPeriodAsync(scope.ServiceProvider, tenant.Id, setup.Company.Id, SecondHalfOfNovember);

        var pending = EnsureAsync(tenant, setup.Company.Id);
        await WaitUntilAnInsertWaitsOnTheOtherTransactionAsync(_fixture, pending);
        await unitOfWork.SaveChangesAsync(Ct);

        var list = await OkAsync(await pending);
        Assert.Equal(["2026-11-16", "2026-11-01"], StartDates(list));
        Assert.Equal([other, saved], Ids(list));
    }

    [Fact]
    public async Task EnsuringWithASavedPeriodWhileAnotherRequestRollsBackOpensTheNextOne()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var saved = await SaveTheFirstHalfOfNovemberAsync(tenant, setup.Company.Id);
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IPayrollUnitOfWork>();
        Guid other;
        Task<HttpResponseMessage> pending;
        await using (await unitOfWork.BeginTransactionAsync(Ct))
        {
            other = await FlushPeriodAsync(scope.ServiceProvider, tenant.Id, setup.Company.Id, SecondHalfOfNovember);
            pending = EnsureAsync(tenant, setup.Company.Id);
            await WaitUntilAnInsertWaitsOnTheOtherTransactionAsync(_fixture, pending);
        }

        var list = await OkAsync(await pending);
        Assert.Equal(["2026-11-16", "2026-11-01"], StartDates(list));
        Assert.NotEqual(other, Ids(list)[0]);
        Assert.Equal(saved, Ids(list)[1]);
    }

    // Leaves one period saved and today in the second half of November, so ensuring has the next one to open.
    private async Task<Guid> SaveTheFirstHalfOfNovemberAsync(PayrollTenant tenant, Guid companyId)
    {
        var saved = Assert.Single(Ids(await EnsureOkAsync(tenant, companyId)));
        _fixture.Clock.UtcNow = At(new DateOnly(2026, 11, 20));
        return saved;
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

    private static List<Guid> Ids(JsonElement list) =>
        list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();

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
}
