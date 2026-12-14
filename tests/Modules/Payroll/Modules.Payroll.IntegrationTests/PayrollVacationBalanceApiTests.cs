using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// El saldo de vacaciones por HTTP (spec 2026-12-13): RRHH lo carga y lo lee por empleado, y el empleado vinculado ve el suyo en
/// <c>/my/requests</c>. El reloj queda el 2026-12-13 (10:00 en Bogotá).
/// </summary>
public sealed class PayrollVacationBalanceApiTests : IClassFixture<PayrollApiFixture>
{
    private static readonly DateTimeOffset ThirteenthOfDecember = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);

    private const string Manage = "payroll.request.manage";

    private const string Own = "payroll.request.own";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollVacationBalanceApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private sealed record Scene(PayrollTenant Tenant, SeededSetup Setup, Guid EmployeeId, Guid ContractId, string MemberSubjectId)
    {
        public string BalanceUrl(Guid? employeeId = null) => $"{Tenant.Url}/employees/{employeeId ?? EmployeeId}/vacation-balance";

        public string MyRequestsUrl => $"{Tenant.Url}/my/requests";
    }

    // Una empleada vinculada a su membresía, contratada en la compañía del setup.
    private async Task<Scene> NewSceneAsync(string startDate = "2025-06-13", string contractType = "Employee", string[]? restDays = null)
    {
        var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        _fixture.Clock.UtcNow = ThirteenthOfDecember;
        var (memberId, subjectId) = await SeedEmployeeMemberAsync(tenant, "empleada");
        var body = HireBody(setup, contractType: contractType, startDate: startDate, restDays: restDays);
        body["memberId"] = memberId;
        var hired = await HireAsync(tenant, body);
        return new Scene(tenant, setup, EmployeeIdOf(hired), hired.GetProperty("contract").GetProperty("id").GetGuid(), subjectId);
    }

    private async Task<(Guid MemberId, string SubjectId)> SeedEmployeeMemberAsync(PayrollTenant tenant, string alias)
    {
        var memberId = await SeedMemberAsync(
            _fixture.Factory, $"{alias}-{tenant.IdText[^12..]}@example.com", "Ana Pérez", "admin", tenantId: tenant.IdText);
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var userId = await tenancy.Memberships
            .Where(membership => membership.Id == new MembershipId(memberId))
            .Select(membership => membership.UserId)
            .SingleAsync(Ct);
        return (memberId, userId.ToString());
    }

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        return await JsonOfAsync(response);
    }

    private static JsonElement Single(JsonElement list) => Assert.Single(list.GetProperty("balances").EnumerateArray());

    [Fact]
    public async Task ReadingTheBalanceOfAnEmployeeWithoutInitialGivesTheContractAccrual()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;

        var body = await OkAsync(await scene.Tenant.Client(Manage).GetAsync(scene.BalanceUrl(), Ct));

        Assert.Equal(scene.EmployeeId, body.GetProperty("employeeId").GetGuid());
        var balance = Single(body);
        Assert.Equal(scene.Setup.Company.Id, balance.GetProperty("companyId").GetGuid());
        Assert.Equal("Comercializadora QEP S.A.S.", balance.GetProperty("companyName").GetString());
        Assert.Equal(JsonValueKind.Null, balance.GetProperty("initialDays").ValueKind);
        Assert.Equal(JsonValueKind.Null, balance.GetProperty("asOfDate").ValueKind);
        Assert.Equal(0, balance.GetProperty("version").GetInt64());
        Assert.Equal(22.5m, balance.GetProperty("accruedDays").GetDecimal());
        Assert.Equal(0m, balance.GetProperty("takenDays").GetDecimal());
        Assert.Equal(22.5m, balance.GetProperty("availableDays").GetDecimal());
        Assert.Equal("2026-12-13", balance.GetProperty("calculatedOn").GetString());
    }

    [Fact]
    public async Task WithoutRequestManageReadingIs403()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;

        var response = await scene.Tenant.Client(Own).GetAsync(scene.BalanceUrl(), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ReadingFromAnotherTenantIs403()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;
        using var other = await NewTenantAsync(_fixture);

        var response = await other.Client(Manage).GetAsync(scene.BalanceUrl(), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AnUnknownEmployeeIs404EmployeeNotFound()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;

        var problem = await ProblemAsync(
            await scene.Tenant.Client(Manage).GetAsync(scene.BalanceUrl(Guid.CreateVersion7()), Ct), HttpStatusCode.NotFound);

        Assert.Equal("payroll.employee.not_found", CodeOf(problem));
    }

    [Fact]
    public async Task AContractorHasNoBalances()
    {
        var scene = await NewSceneAsync(contractType: "Contractor");
        using var _ = scene.Tenant;

        var body = await OkAsync(await scene.Tenant.Client(Manage).GetAsync(scene.BalanceUrl(), Ct));

        Assert.Empty(body.GetProperty("balances").EnumerateArray());
    }
}
