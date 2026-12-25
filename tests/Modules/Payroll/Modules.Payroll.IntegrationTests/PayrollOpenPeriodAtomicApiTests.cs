using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Hr.Application;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;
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

    [Fact]
    public async Task AfterLoadingTheValuesEnsuringOpensWhatItWouldHaveOpened()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await OkAsync(await EnsureAsync(tenant, setup.Company.Id));
        _fixture.Clock.UtcNow = new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.Zero);
        await AssertMissingLegalValuesAsync(await EnsureAsync(tenant, setup.Company.Id));

        try
        {
            await LoadValuesOf2027Async();

            var list = await OkAsync(await EnsureAsync(tenant, setup.Company.Id));

            Assert.Equal(
                ["2027-01-01", "2026-12-16", "2026-12-01", "2026-11-16", "2026-11-01"],
                Periods(list).Select(period => period.StartDate));
        }
        finally
        {
            await RemoveValuesOf2027Async();
        }
    }

    [Fact]
    public async Task AfterLoadingTheValuesOpeningNextOpensOnlyTheNextOne()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await OpenDecemberAsync(tenant, setup.Company.Id);
        await AssertMissingLegalValuesAsync(await OpenNextAsync(tenant, setup.Company.Id));
        await AssertMissingLegalValuesAsync(await OpenNextAsync(tenant, setup.Company.Id));

        try
        {
            await LoadValuesOf2027Async();

            var list = await OkAsync(await OpenNextAsync(tenant, setup.Company.Id));

            Assert.Equal(["2027-01-01", "2026-12-16", "2026-12-01"], Periods(list).Select(period => period.StartDate));
        }
        finally
        {
            await RemoveValuesOf2027Async();
        }
    }

    [Fact]
    public async Task EnsuringWhileAnotherRequestOpensTheSamePeriodAnswersWithTheOneThatStayed()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IPayrollUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        var other = await FlushCurrentPeriodAsync(scope.ServiceProvider, tenant.Id, setup.Company.Id);

        var pending = EnsureAsync(tenant, setup.Company.Id);
        await WaitUntilAnInsertWaitsOnTheOtherTransactionAsync(pending);
        await unitOfWork.SaveChangesAsync(Ct);

        var period = Assert.Single(Periods(await OkAsync(await pending)));
        Assert.Equal(other, period.Id);
        Assert.Equal(0, await CreatedPeriodAuditsAsync(tenant.Id));
    }

    [Fact]
    public async Task EnsuringWhileAnotherRequestRollsBackOpensThePeriod()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IPayrollUnitOfWork>();
        Guid other;
        Task<HttpResponseMessage> pending;
        await using (await unitOfWork.BeginTransactionAsync(Ct))
        {
            other = await FlushCurrentPeriodAsync(scope.ServiceProvider, tenant.Id, setup.Company.Id);
            pending = EnsureAsync(tenant, setup.Company.Id);
            await WaitUntilAnInsertWaitsOnTheOtherTransactionAsync(pending);
        }

        var period = Assert.Single(Periods(await OkAsync(await pending)));
        Assert.NotEqual(other, period.Id);
        Assert.Equal("2026-11-01", period.StartDate);
        Assert.Equal(1, await CreatedPeriodAuditsAsync(tenant.Id));
    }

    // Unchanged by card 761: a period saved for a year without values still makes the whole list answer 422.
    [Fact]
    public async Task ListingWithASavedPeriodOfAYearWithoutLegalValuesIs422()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        _fixture.Clock.UtcNow = new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.Zero);
        try
        {
            await LoadValuesOf2027Async();
            await OkAsync(await EnsureAsync(tenant, setup.Company.Id));
            await RemoveValuesOf2027Async();

            await AssertMissingLegalValuesAsync(await tenant.Payroll.GetAsync(PeriodsUrl(tenant, setup.Company.Id), Ct));

            await LoadValuesOf2027Async();
            var period = Assert.Single(Periods(await ListAsync(tenant, setup.Company.Id)));
            Assert.Equal("2027-01-01", period.StartDate);
        }
        finally
        {
            await RemoveValuesOf2027Async();
        }
    }

    // What another request has in flight: the current period sent to its open transaction, not committed yet.
    private static async Task<Guid> FlushCurrentPeriodAsync(IServiceProvider provider, Guid tenantId, Guid companyId)
    {
        var period = PayrollPeriod.Open(
            PayrollPeriodId.New(), tenantId, companyId,
            (new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 15), PayrollHalf.First),
            new PayrollActor(Guid.Parse(SubjectId), "Ana Gómez"), PayrollApiFixture.DefaultNow);
        provider.GetRequiredService<IPayrollPeriodRepository>().Add(period);
        await provider.GetRequiredService<IPayrollUnitOfWork>().FlushAsync(Ct);
        return period.Id.Value;
    }

    // The request's INSERT waits on the unique index for the other transaction; if it finishes first, there was no race to test.
    private async Task WaitUntilAnInsertWaitsOnTheOtherTransactionAsync(Task pending)
    {
        await using var probe = await OpenConnectionAsync();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            Assert.False(pending.IsCompleted, "The request finished without waiting for the other transaction.");
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_locks WHERE locktype = 'transactionid' AND NOT granted", probe);
            if ((long)(await command.ExecuteScalarAsync(Ct))! > 0)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("The request never waited on the other transaction.");
    }

    // The 2027 values are a copy of the ones in force from 2026-01-01.
    private Task LoadValuesOf2027Async() => ChangeLegalValuesAsync(
        """
        INSERT INTO hr.legal_parameters (key, effective_from, value)
        SELECT key, DATE '2027-01-01', value FROM hr.legal_parameters WHERE effective_from = DATE '2026-01-01';
        INSERT INTO hr.legal_parameter_brackets (key, effective_from, lower_bound, upper_bound, rate)
        SELECT key, DATE '2027-01-01', lower_bound, upper_bound, rate
        FROM hr.legal_parameter_brackets WHERE effective_from = DATE '2026-01-01';
        """);

    private Task RemoveValuesOf2027Async() => ChangeLegalValuesAsync(
        """
        DELETE FROM hr.legal_parameters WHERE effective_from = DATE '2027-01-01';
        DELETE FROM hr.legal_parameter_brackets WHERE effective_from = DATE '2027-01-01';
        """);

    private async Task ChangeLegalValuesAsync(string sql)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
        // The pod's cache (area off, 60 s) does not see rows written by hand.
        await _fixture.Factory.Services.GetRequiredService<ILegalParameterCacheVersion>().BumpAsync(Ct);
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
