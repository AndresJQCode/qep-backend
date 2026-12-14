using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Domain;
using Modules.Payroll.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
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

    private HttpClient EmployeeClient(Scene scene) =>
        CreateClient(_fixture.Factory, scene.MemberSubjectId, scene.Tenant.IdText, Own);

    private static object Body(Guid? companyId, decimal? initialDays, string? asOfDate) => new { companyId, initialDays, asOfDate };

    private static Task<HttpResponseMessage> SaveAsync(Scene scene, object body, string? ifMatch) =>
        PutAsync(scene.Tenant.Client(Manage), scene.BalanceUrl(), body, ifMatch);

    private async Task<List<string>> AuditedFieldsAsync(Guid tenantId)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT changed_fields::text FROM audit.entries WHERE action = 'payroll.vacation_balance.updated' AND tenant_id = @tenant",
            connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    [Fact]
    public async Task AnInactiveCompanyKeepsItsBalanceReadableButNotEditable()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;
        await DeactivateCompanyAsync(scene.Tenant.Admin, scene.Tenant.Id, scene.Setup.Company.Id);

        var problem = await ProblemAsync(
            await SaveAsync(scene, Body(scene.Setup.Company.Id, 10m, "2026-06-13"), "\"0\""), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("payroll.company.inactive", CodeOf(problem));
        var balance = Single(await OkAsync(await scene.Tenant.Client(Manage).GetAsync(scene.BalanceUrl(), Ct)));
        Assert.Equal(0, balance.GetProperty("version").GetInt64());
    }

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

    [Fact]
    public async Task HrSavesTheInitialBalanceAndTheEmployeeSeesTheSameAvailable()
    {
        var scene = await NewSceneAsync(startDate: "2020-01-15");
        using var _ = scene.Tenant;
        var request = Body(scene.Setup.Company.Id, 10m, "2026-06-13");

        var response = await SaveAsync(scene, request, "\"0\"");

        var saved = Single(await OkAsync(response));
        await ApiEvidence.WriteAsync(
            "PayrollVacationBalance_rrhh_guarda_saldo_inicial.json", response.RequestMessage!, request, response);
        Assert.Equal(10m, saved.GetProperty("initialDays").GetDecimal());
        Assert.Equal("2026-06-13", saved.GetProperty("asOfDate").GetString());
        Assert.Equal(7.5m, saved.GetProperty("accruedDays").GetDecimal());
        Assert.Equal(17.5m, saved.GetProperty("availableDays").GetDecimal());
        Assert.Equal(1, saved.GetProperty("version").GetInt64());

        using var employee = EmployeeClient(scene);
        var mine = await employee.GetAsync(scene.MyRequestsUrl, Ct);

        var seen = Single(await OkAsync(mine));
        await ApiEvidence.WriteAsync(
            "PayrollVacationBalance_empleado_ve_el_mismo_disponible.json", mine.RequestMessage!, null, mine);
        Assert.Equal(17.5m, seen.GetProperty("availableDays").GetDecimal());
        Assert.Equal(10m, seen.GetProperty("initialDays").GetDecimal());
    }

    [Fact]
    public async Task ASecondSaveWithTheLoadedVersionUpdatesIt()
    {
        var scene = await NewSceneAsync(startDate: "2020-01-15");
        using var _ = scene.Tenant;
        await OkAsync(await SaveAsync(scene, Body(scene.Setup.Company.Id, 10m, "2026-06-13"), "\"0\""));

        var updated = Single(await OkAsync(await SaveAsync(scene, Body(scene.Setup.Company.Id, 12m, "2026-06-13"), "\"1\"")));

        Assert.Equal(2, updated.GetProperty("version").GetInt64());
        Assert.Equal(19.5m, updated.GetProperty("availableDays").GetDecimal());
        var audited = await AuditedFieldsAsync(scene.Tenant.Id);
        Assert.Equal(2, audited.Count);
        Assert.Contains(audited, fields => fields.Contains("initialDays", StringComparison.Ordinal)
            && !fields.Contains("asOfDate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AStaleIfMatchIs412()
    {
        var scene = await NewSceneAsync(startDate: "2020-01-15");
        using var _ = scene.Tenant;
        await OkAsync(await SaveAsync(scene, Body(scene.Setup.Company.Id, 10m, "2026-06-13"), "\"0\""));

        var problem = await ProblemAsync(
            await SaveAsync(scene, Body(scene.Setup.Company.Id, 12m, "2026-06-13"), "\"0\""), HttpStatusCode.PreconditionFailed);

        Assert.Equal("concurrency.conflict", CodeOf(problem));
    }

    [Fact]
    public async Task WithoutIfMatchIs428()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;

        var problem = await ProblemAsync(
            await SaveAsync(scene, Body(scene.Setup.Company.Id, 10m, "2026-06-13"), ifMatch: null),
            HttpStatusCode.PreconditionRequired);

        Assert.Equal("precondition.if_match_required", CodeOf(problem));
    }

    [Theory]
    [InlineData(false, "10", "2026-06-13", "companyId")]
    [InlineData(true, null, "2026-06-13", "initialDays")]
    [InlineData(true, "-1", "2026-06-13", "initialDays")]
    [InlineData(true, "360.01", "2026-06-13", "initialDays")]
    [InlineData(true, "1.234", "2026-06-13", "initialDays")]
    [InlineData(true, "10", null, "asOfDate")]
    public async Task AnInvalidBodyIs422WithEachField(bool withCompany, string? days, string? asOfDate, string field)
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;
        var request = Body(
            withCompany ? scene.Setup.Company.Id : null,
            days is null ? null : decimal.Parse(days, CultureInfo.InvariantCulture),
            asOfDate);

        var problem = await ProblemAsync(await SaveAsync(scene, request, "\"0\""), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, field), problem.GetRawText());
    }

    [Fact]
    public async Task ACompanyWithoutContractIs422OnCompanyId()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;
        var second = await SeedSecondCompanyAsync(scene.Tenant);

        var problem = await ProblemAsync(
            await SaveAsync(scene, Body(second.Company.Id, 10m, "2026-06-13"), "\"0\""), HttpStatusCode.UnprocessableEntity);

        Assert.True(HasError(problem, "companyId"), problem.GetRawText());
    }

    [Fact]
    public async Task AFutureAsOfDateIs422OnAsOfDate()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;

        var problem = await ProblemAsync(
            await SaveAsync(scene, Body(scene.Setup.Company.Id, 10m, "2026-12-14"), "\"0\""), HttpStatusCode.UnprocessableEntity);

        Assert.True(HasError(problem, "asOfDate"), problem.GetRawText());
    }

    [Fact]
    public async Task AnAsOfDateBeforeTheContractIs422OnAsOfDate()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;

        var problem = await ProblemAsync(
            await SaveAsync(scene, Body(scene.Setup.Company.Id, 10m, "2025-06-12"), "\"0\""), HttpStatusCode.UnprocessableEntity);

        Assert.True(HasError(problem, "asOfDate"), problem.GetRawText());
    }

    [Fact]
    public async Task WithoutRequestManageSavingIs403()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;

        var response = await PutAsync(
            scene.Tenant.Client(Own), scene.BalanceUrl(), Body(scene.Setup.Company.Id, 10m, "2026-06-13"), "\"0\"");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task SavingFromAnotherTenantIs403()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;
        using var other = await NewTenantAsync(_fixture);

        var response = await PutAsync(
            other.Client(Manage), scene.BalanceUrl(), Body(scene.Setup.Company.Id, 10m, "2026-06-13"), "\"0\"");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Con un contrato la FK de Hr ya frena el borrado: el saldo se escribe directo para que sea lo único que apunta a la compañía.
    [Fact]
    public async Task ACompanyWithBalancesCannotBeDeleted()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var company = await CreateCompanyAsync(tenant.Admin, tenant.Id);
        await using (var scope = _fixture.Factory.Services.CreateAsyncScope())
        {
            var payroll = scope.ServiceProvider.GetRequiredService<PayrollDbContext>();
            payroll.VacationBalances.Add(VacationBalance.Create(
                VacationBalanceId.New(), tenant.Id, company.Id, Guid.CreateVersion7(), 10m, new DateOnly(2026, 6, 13),
                ThirteenthOfDecember));
            await payroll.SaveChangesAsync(Ct);
        }

        var problem = await ProblemAsync(
            await tenant.Admin.DeleteAsync($"/api/v1/tenants/{tenant.IdText}/companies/{company.Id}", Ct),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("companies.company.in_use", CodeOf(problem));
    }

    [Fact]
    public async Task OneYearAndAHalfWithoutInitialNorVacationsSeesTwentyTwoAndAHalfDays()
    {
        var scene = await NewSceneAsync(startDate: "2025-06-13");
        using var _ = scene.Tenant;
        using var employee = EmployeeClient(scene);

        var response = await employee.GetAsync(scene.MyRequestsUrl, Ct);

        var body = await OkAsync(response);
        await ApiEvidence.WriteAsync("PayrollVacationBalance_anio_y_medio_22_5.json", response.RequestMessage!, null, response);
        Assert.Equal(scene.EmployeeId, body.GetProperty("employeeId").GetGuid());
        var balance = Single(body);
        Assert.Equal(22.5m, balance.GetProperty("availableDays").GetDecimal());
        Assert.Equal(0m, balance.GetProperty("pendingDays").GetDecimal());
        Assert.Equal(0m, balance.GetProperty("enjoyedThisYearDays").GetDecimal());
    }

    // Registrar vacaciones por la API de nómina exige la quincena abierta, como en PayrollVacationsApiTests.
    private static async Task RegisterVacationAsync(Scene scene, object vacation)
    {
        var companyUrl = $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}";
        var ensured = await scene.Tenant.Payroll.PostAsync($"{companyUrl}/periods/ensure-current", null, Ct);
        Assert.True(ensured.StatusCode == HttpStatusCode.OK, await BodyAsync(ensured));

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{companyUrl}/employees/{scene.EmployeeId}/vacations", vacation, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
    }

    [Fact]
    public async Task AVacationRegisteredInPayrollIsSubtracted()
    {
        var scene = await NewSceneAsync(restDays: ["Saturday", "Sunday"]);
        using var _ = scene.Tenant;
        await RegisterVacationAsync(scene, new { origin = "Qep", startDate = "2026-12-14", endDate = "2026-12-18" });
        using var employee = EmployeeClient(scene);

        var response = await employee.GetAsync(scene.MyRequestsUrl, Ct);

        var balance = Single(await OkAsync(response));
        await ApiEvidence.WriteAsync("PayrollVacationBalance_vacaciones_descuentan.json", response.RequestMessage!, null, response);
        Assert.Equal(5m, balance.GetProperty("takenDays").GetDecimal());
        Assert.Equal(17.5m, balance.GetProperty("availableDays").GetDecimal());
    }

    [Fact]
    public async Task ACompensatedVacationIsSubtracted()
    {
        var scene = await NewSceneAsync(restDays: ["Saturday", "Sunday"]);
        using var _ = scene.Tenant;
        await RegisterVacationAsync(
            scene,
            new { kind = "Compensated", origin = "Qep", startDate = "2026-12-14", endDate = (string?)null, compensatedDays = 2.5m });
        using var employee = EmployeeClient(scene);

        var balance = Single(await OkAsync(await employee.GetAsync(scene.MyRequestsUrl, Ct)));

        Assert.Equal(20.0m, balance.GetProperty("availableDays").GetDecimal());
    }

    [Fact]
    public async Task TheEmployeeCannotReadAnotherEmployeesBalance()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;
        var other = EmployeeIdOf(await HireAsync(scene.Tenant, scene.Setup, documentNumber: "2020304050"));
        using var employee = EmployeeClient(scene);

        var mine = await OkAsync(await employee.GetAsync(scene.MyRequestsUrl, Ct));
        var response = await employee.GetAsync(scene.BalanceUrl(other), Ct);

        Assert.Equal(scene.EmployeeId, mine.GetProperty("employeeId").GetGuid());
        await ApiEvidence.WriteAsync("PayrollVacationBalance_saldo_ajeno_403.json", response.RequestMessage!, null, response);
        // La política de la ruta lo frena antes del handler: un 403 sin cuerpo, sin nada del otro empleado.
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await BodyAsync(response));
    }

    [Fact]
    public async Task WithoutALinkedFileIs404EmployeeNotLinked()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;
        var (_, subjectId) = await SeedEmployeeMemberAsync(scene.Tenant, "sin-ficha");
        using var member = CreateClient(_fixture.Factory, subjectId, scene.Tenant.IdText, Own);

        var problem = await ProblemAsync(await member.GetAsync(scene.MyRequestsUrl, Ct), HttpStatusCode.NotFound);

        Assert.Equal("payroll.request.employee_not_linked", CodeOf(problem));
    }

    [Fact]
    public async Task AStrangerToTheTenantIs404EmployeeNotLinked()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;
        using var stranger = CreateClient(_fixture.Factory, Guid.CreateVersion7().ToString(), scene.Tenant.IdText, Own);

        var problem = await ProblemAsync(await stranger.GetAsync(scene.MyRequestsUrl, Ct), HttpStatusCode.NotFound);

        Assert.Equal("payroll.request.employee_not_linked", CodeOf(problem));
    }

    [Fact]
    public async Task WithoutRequestOwnIs403()
    {
        var scene = await NewSceneAsync();
        using var _ = scene.Tenant;
        using var client = CreateClient(_fixture.Factory, scene.MemberSubjectId, scene.Tenant.IdText, Manage);

        var response = await client.GetAsync(scene.MyRequestsUrl, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task WithPayrollOffIs403()
    {
        using var tenant = await NewTenantAsync(_fixture, TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Payroll));
        using var client = tenant.Client(Own);

        var response = await client.GetAsync($"{tenant.Url}/my/requests", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ASecondCompanyAfterReincorporationIsItsOwnEntry()
    {
        var scene = await NewSceneAsync(startDate: "2024-01-01");
        using var _ = scene.Tenant;
        var second = await SeedSecondCompanyAsync(scene.Tenant);
        var employeeUrl = $"{scene.Tenant.HrBase}/employees/{scene.EmployeeId}";
        var terminated = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{employeeUrl}/contracts/{scene.ContractId}/terminate",
            new { reason = "Resignation", date = "2025-06-12", notes = (string?)null },
            Ct);
        Assert.True(terminated.StatusCode == HttpStatusCode.OK, await BodyAsync(terminated));
        var back = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{employeeUrl}/reincorporate",
            HireBody(scene.Setup, companyId: second.Company.Id, startDate: "2025-06-13", workplaceId: second.WorkplaceId)["contract"],
            Ct);
        Assert.True(back.IsSuccessStatusCode, await BodyAsync(back));
        using var employee = EmployeeClient(scene);

        var balances = (await OkAsync(await employee.GetAsync(scene.MyRequestsUrl, Ct))).GetProperty("balances");

        // A: del 2024-01-01 al 2025-06-12 son 522 días comerciales (21,75); B: del 2025-06-13 a hoy, 540 (22,5).
        Assert.Equal(
            [(scene.Setup.Company.Id, 21.75m), (second.Company.Id, 22.5m)],
            balances.EnumerateArray().Select(item => (item.GetProperty("companyId").GetGuid(), item.GetProperty("availableDays").GetDecimal())));
    }
}
