using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qep.Testing;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Spec 2026-12-10 §2.3 (rebanada 4, tarea 1): el purgador de nómina deja sin filas lo de la empresa que se elimina y no toca nada de
/// la otra. Cada empresa tiene, sembrado por las API de Empresas, Hr y Nómina: los ajustes de nómina de su empresa, un concepto propio,
/// un concepto recurrente, la quincena de noviembre con novedad, nota y liquidación, unas vacaciones, una solicitud del empleado, una
/// ausencia con su prórroga y una incapacidad reportada y aprobada.
/// </summary>
public sealed class PayrollTenantDataPurgerTests : IClassFixture<PayrollApiFixture>
{
    private static readonly Guid OtherIncome = Guid.Parse("00000000-0000-0000-0002-000000000004");
    private static readonly DateTimeOffset SecondOfDecember = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LateNovember = new(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollTenantDataPurgerTests(PayrollApiFixture fixture) => _fixture = fixture;

    private string ConnectionString =>
        _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;

    [Fact]
    public async Task ThePurgeLeavesNoPayrollRowOfTheTenantAndKeepsTheOtherOne()
    {
        using var tenant = await SeedAsync();
        using var witness = await SeedAsync();
        using var scope = _fixture.Factory.Services.CreateScope();
        var purger = Purger(scope, "payroll");
        var witnessBefore = await TenantDataPurgerRows.OfAsync(ConnectionString, purger, witness.Id);
        var before = await TenantDataPurgerRows.OfAsync(ConnectionString, purger, tenant.Id);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(before, row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));
        Assert.Equal(3L, before["absences"]);

        var purged = await purger.PurgeAsync(tenant.Id, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(ConnectionString, purger, tenant.Id), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(ConnectionString, purger, witness.Id));
        Assert.Equal(0, await purger.PurgeAsync(tenant.Id, Ct));
    }

    [Fact]
    public async Task TheCountIsTheTenantPayrollPeriods()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await HireAsync(tenant, setup);
        await EnsureCurrentAsync(tenant, setup.Company.Id);
        _fixture.Clock.UtcNow = LateNovember;
        await EnsureCurrentAsync(tenant, setup.Company.Id);
        using var scope = _fixture.Factory.Services.CreateScope();

        var counts = await Purger(scope, "payroll").CountAsync(tenant.Id, Ct);

        Assert.Equal(TenantDataCounts.Zero with { PayrollPeriods = 2 }, counts);
    }

    // Spec §2.4: las sedes y contratos de Hr y los ajustes y periodos de nómina apuntan a companies.companies con RESTRICT. Hr y
    // Nómina corren en Default y Companies en AfterReferrers: en el orden del procesador de la eliminación el motor no rechaza nada.
    [Fact]
    public async Task HrAndPayrollPurgersRunBeforeTheCompaniesOne()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await HireAsync(tenant, setup);
        var saved = await PutAsync(tenant.Payroll, $"{tenant.Url}/companies/{setup.Company.Id}/settings", SettingsBody(), "\"0\"");
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await BodyAsync(saved));
        await EnsureCurrentAsync(tenant, setup.Company.Id);
        foreach (var referrer in new[] { "hr.sites", "hr.employment_contracts", "payroll.company_settings", "payroll.periods" })
        {
            Assert.True(
                await ScalarAsync($"SELECT count(*) FROM {referrer} WHERE company_id = @company", tenant.Id, setup.Company.Id) > 0,
                $"{referrer} does not point to the company");
        }

        using var scope = _fixture.Factory.Services.CreateScope();
        var purgers = scope.ServiceProvider.GetServices<ITenantDataPurger>()
            .Where(purger => purger.Source is "hr" or "payroll" or "companies")
            .OrderBy(purger => purger.Stage)
            .ToList();
        Assert.Equal(3, purgers.Count);

        foreach (var purger in purgers)
        {
            await purger.PurgeAsync(tenant.Id, Ct);
        }

        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM hr.sites WHERE tenant_id = @tenant", tenant.Id));
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM payroll.periods WHERE tenant_id = @tenant", tenant.Id));
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM companies.companies WHERE tenant_id = @tenant", tenant.Id));
    }

    private static ITenantDataPurger Purger(IServiceScope scope, string source) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == source);

    private static object SettingsBody() => new
    {
        transportFrequency = "Biweekly",
        transportCapBase = "SalaryOnly",
        overtimeBase = "SalaryOnly",
        exonerated = true,
        dualControl = false,
    };

    private static async Task<Guid> EnsureCurrentAsync(PayrollTenant tenant, Guid companyId)
    {
        var ensured = await tenant.Payroll.PostAsync($"{tenant.Url}/companies/{companyId}/periods/ensure-current", null, Ct);
        Assert.True(ensured.StatusCode == HttpStatusCode.OK, await BodyAsync(ensured));
        return (await JsonOfAsync(ensured)).GetProperty("items")[0].GetProperty("id").GetGuid();
    }

    private async Task<PayrollTenant> SeedAsync()
    {
        var tenant = await NewTenantAsync(_fixture);
        await SeedIllnessRatesAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var linked = await HireLinkedAsync(tenant, HireBody(setup, startDate: "2025-01-01", restDays: ["Saturday", "Sunday"]));
        var employeeId = linked.EmployeeId;
        var companyUrl = $"{tenant.Url}/companies/{setup.Company.Id}";

        // Ajustes de la empresa y un concepto propio.
        var saved = await PutAsync(tenant.Payroll, $"{companyUrl}/settings", SettingsBody(), "\"0\"");
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await BodyAsync(saved));
        await CreatedAsync(
            tenant.Payroll,
            $"{companyUrl}/concepts",
            new { kind = "Income", name = "Bono de permanencia", defaultSalaryConstitutive = (bool?)false, multiplier = (decimal?)null });

        // Concepto recurrente del empleado.
        await CreatedAsync(
            tenant.Payroll,
            $"{companyUrl}/employees/{employeeId}/recurring-concepts",
            new { conceptId = OtherIncome, mode = "Fixed", amount = 100_000m, salaryConstitutive = (bool?)false, cap = (decimal?)1_200_000m });

        // La quincena: novedad con nota y liquidación (resultados por empleado y evento del periodo).
        var periodId = await EnsureCurrentAsync(tenant, setup.Company.Id);
        var periodUrl = $"{tenant.Url}/periods/{periodId}";
        var captured = await PutAsync(
            tenant.Payroll,
            $"{periodUrl}/employees/{employeeId}/inputs",
            new
            {
                overtime = Array.Empty<object>(),
                incomes = new[] { new { conceptId = OtherIncome, amount = 50_000m, salaryConstitutive = false } },
                deductions = Array.Empty<object>(),
                notes = "Bono de cierre de mes",
            },
            await PeriodVersionAsync(tenant, periodUrl));
        Assert.True(captured.StatusCode == HttpStatusCode.OK, await BodyAsync(captured));
        var liquidated = await PostAsync(
            tenant.Payroll, $"{periodUrl}/liquidate", await PeriodVersionAsync(tenant, periodUrl), new { confirmNoAbsences = true });
        Assert.True(liquidated.StatusCode == HttpStatusCode.OK, await BodyAsync(liquidated));

        // Diciembre: una incapacidad con su prórroga y unas vacaciones después.
        _fixture.Clock.UtcNow = SecondOfDecember;
        var absencesUrl = $"{companyUrl}/employees/{employeeId}/absences";
        var first = await CreatedAsync(
            tenant.Payroll,
            absencesUrl,
            new { type = "GeneralIllness", startDate = "2026-12-02", endDate = "2026-12-04", extensionOf = (Guid?)null, previousMonthIbc = (decimal?)null, notes = (string?)null });
        var firstId = first.EnumerateArray().Single().GetProperty("id").GetGuid();
        await CreatedAsync(
            tenant.Payroll,
            absencesUrl,
            new { type = "GeneralIllness", startDate = "2026-12-05", endDate = "2026-12-08", extensionOf = (Guid?)firstId, previousMonthIbc = (decimal?)null, notes = (string?)null });
        var vacation = await tenant.Payroll.PostAsJsonAsync(
            $"{companyUrl}/employees/{employeeId}/vacations", new { origin = "Qep", startDate = "2026-12-14", endDate = "2026-12-15" }, Ct);
        Assert.True(vacation.StatusCode == HttpStatusCode.Created, await BodyAsync(vacation));

        // Una solicitud del empleado, en días que no chocan con esas vacaciones.
        using var employee = CreateClient(_fixture.Factory, linked.SubjectId, tenant.IdText, "payroll.request.own");
        var requested = await employee.PostAsJsonAsync(
            $"{tenant.Url}/my/requests", new { type = "Vacation", startDate = "2026-12-16", endDate = "2026-12-17" }, Ct);
        Assert.True(requested.StatusCode == HttpStatusCode.Created, await BodyAsync(requested));

        // Aprobada: la solicitud queda apuntando a sus vacaciones (FK interna con SET NULL).
        var requestId = (await JsonOfAsync(requested)).GetProperty("requests")[0].GetProperty("id").GetGuid();
        var approved = await PostAsync(
            tenant.Client("payroll.request.manage"), $"{tenant.Url}/requests/{requestId}/approve", "\"1\"");
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await BodyAsync(approved));

        // Una incapacidad con su soporte, aprobada: la solicitud apunta a su ausencia (FK interna con SET NULL).
        var fileId = _fixture.Attachments.Seed(tenant.Id, employeeId, _fixture.Clock.UtcNow);
        var reported = await employee.PostAsJsonAsync(
            $"{tenant.Url}/my/requests",
            new { type = "GeneralIllness", startDate = "2026-12-21", endDate = "2026-12-22", fileId }, Ct);
        Assert.True(reported.StatusCode == HttpStatusCode.Created, await BodyAsync(reported));
        var illnessId = (await JsonOfAsync(reported)).GetProperty("requests").EnumerateArray()
            .Single(item => item.GetProperty("type").GetString() == "GeneralIllness")
            .GetProperty("id").GetGuid();
        var illnessApproved = await PostAsync(
            tenant.Client("payroll.request.manage"), $"{tenant.Url}/requests/{illnessId}/approve", "\"1\"");
        Assert.True(illnessApproved.StatusCode == HttpStatusCode.OK, await BodyAsync(illnessApproved));

        // Saldo inicial de vacaciones.
        var balance = await PutAsync(
            tenant.Client("payroll.request.manage"),
            $"{tenant.Url}/employees/{employeeId}/vacation-balance",
            new { companyId = setup.Company.Id, initialDays = 10m, asOfDate = "2025-06-13" },
            "\"0\"");
        Assert.True(balance.StatusCode == HttpStatusCode.OK, await BodyAsync(balance));
        return tenant;
    }

    private static async Task<string> PeriodVersionAsync(PayrollTenant tenant, string periodUrl)
    {
        var response = await tenant.Payroll.GetAsync(periodUrl, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return $"\"{(await JsonOfAsync(response)).GetProperty("period").GetProperty("version").GetInt64()}\"";
    }

    private async Task<long> ScalarAsync(string sql, Guid tenantId, Guid? companyId = null)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        if (companyId is { } company)
        {
            command.Parameters.AddWithValue("company", company);
        }

        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
