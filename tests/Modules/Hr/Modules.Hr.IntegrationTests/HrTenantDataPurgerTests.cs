using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Hr.Application;
using Modules.Hr.Application.BirthdayNotices;
using Modules.Hr.Application.MedicalExams;
using Modules.Hr.Domain;
using Npgsql;
using Qep.Testing;
using static Modules.Hr.IntegrationTests.HrApiHarness;
using static Modules.Hr.IntegrationTests.HrApiSeeds;

namespace Modules.Hr.IntegrationTests;

/// <summary>
/// Spec 2026-12-10 §2.3 (rebanada 4, tarea 2): el purgador de RRHH deja sin filas lo de la empresa que se elimina y no toca nada de la
/// otra. Cada empresa tiene, sembrado por la API y los procesadores de Hr: área, cargo, sede con lugar de trabajo; una empleada con su
/// contrato con PDF, renovación y examen periódico; un empleado cuyo contrato se convirtió en otro (que sigue al primero) y se terminó
/// (requisito de examen de egreso); otra empleada sin examen; los ajustes de cumpleaños y las corridas de los avisos de cumpleaños y de
/// exámenes.
/// </summary>
public sealed class HrTenantDataPurgerTests : IClassFixture<HrApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HrApiFixture _fixture;

    public HrTenantDataPurgerTests(HrApiFixture fixture) => _fixture = fixture;

    private string ConnectionString =>
        _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;

    [Fact]
    public async Task ThePurgeLeavesNoHrRowOfTheTenantAndKeepsTheOtherOne()
    {
        using var tenant = await SeedAsync();
        using var witness = await SeedAsync();
        using var scope = _fixture.Factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "hr");
        var witnessBefore = await TenantDataPurgerRows.OfAsync(ConnectionString, purger, witness.Id);
        var before = await TenantDataPurgerRows.OfAsync(ConnectionString, purger, tenant.Id);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(before, row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));
        // Las tablas hijas sin tenant_id también tienen filas, y la cascada las tiene que llevar.
        Assert.Equal(1L, await ScalarAsync(
            "SELECT count(*) FROM hr.employment_contracts c JOIN hr.employees e ON e.id = c.employee_id WHERE e.tenant_id = @tenant AND c.previous_contract_id IS NOT NULL",
            tenant.Id));
        Assert.True(await ScalarAsync(
            "SELECT count(*) FROM hr.contract_renewals r JOIN hr.employment_contracts c ON c.id = r.contract_id JOIN hr.employees e ON e.id = c.employee_id WHERE e.tenant_id = @tenant",
            tenant.Id) > 0);

        var purged = await purger.PurgeAsync(tenant.Id, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(ConnectionString, purger, tenant.Id), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(ConnectionString, purger, witness.Id));
        Assert.Equal(0, await purger.PurgeAsync(tenant.Id, Ct));
    }

    private async Task<HrTenant> SeedAsync()
    {
        var tenant = await NewTenantAsync(_fixture);
        await using (var seeding = _fixture.Factory.Services.CreateAsyncScope())
        {
            await seeding.ServiceProvider.GetRequiredService<ITenantRoleSeeder>().SeedAsync(tenant.Id, Ct);
        }

        await SeedCallerMembershipAsync(_fixture.Factory, "Quien configura", tenantId: tenant.IdText);
        var manager = await SeedMemberAsync(_fixture.Factory, $"m-{tenant.Id:N}@example.com", "Gerente", "admin", tenantId: tenant.IdText);
        var setup = await SeedSetupAsync(tenant);
        await SeedReportingPositionAsync(tenant, setup.PositionId);

        // Ana: contrato con PDF, renovado, examen periódico; cumple años hoy (2026-11-20 en el reloj de la clase).
        var anaBody = HireBody(setup, documentNumber: "6300000001", documentFileId: _fixture.Documents.Seed());
        anaBody["birthDate"] = "1990-11-20";
        var ana = await HireAsync(tenant, anaBody);
        await OkAsync(await tenant.Hr.PostAsJsonAsync($"{ContractUrl(tenant, ana)}/renewals", new { newEndDate = "2027-12-14" }, Ct));
        await OkAsync(await tenant.Hr.PostAsJsonAsync(
            $"{EmployeeUrl(tenant, ana)}/medical-exams",
            new { type = "Periodic", examDate = "2026-11-10", provider = (string?)null, restrictions = (string?)null, recommendations = (string?)null, restrictionsUntil = (string?)null },
            Ct));

        // Luis: su contrato se convierte en otro (previous_contract_id) y ese se termina (requisito de examen de egreso).
        var luis = await HireAsync(tenant, HireBody(setup, documentNumber: "6300000002", firstName: "Luis", lastName: "Gómez"));
        var converted = await OkAsync(await tenant.Hr.PostAsJsonAsync(
            $"{ContractUrl(tenant, luis)}/conversion", NewContractBody(setup, "2026-11-01"), Ct));
        await OkAsync(await tenant.Hr.PostAsJsonAsync(
            $"{ContractUrl(tenant, converted)}/terminate", new { reason = "Resignation", date = "2026-11-19", notes = (string?)null }, Ct));

        // Carla, sin examen: deja algo pendiente para el resumen diario de exámenes.
        await HireAsync(tenant, HireBody(setup, documentNumber: "6300000003", firstName: "Carla", lastName: "Ruiz"));

        var saved = await PutAsync(
            tenant.Hr,
            $"{tenant.Url}/birthday-notices",
            new { managerMemberIds = new[] { manager }, leadDays = 1, whatsAppEnabled = false, whatsAppConnectionId = (Guid?)null, emailEnabled = true },
            ifMatch: null);
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await BodyAsync(saved));

        await using (var running = _fixture.Factory.Services.CreateAsyncScope())
        {
            await running.ServiceProvider.GetRequiredService<IHrBirthdayNoticesProcessor>().ProcessTenantAsync(tenant.Id, Ct);
            await running.ServiceProvider.GetRequiredService<IHrMedicalExamsReminderProcessor>().ProcessTenantAsync(tenant.Id, Ct);
        }

        return tenant;
    }

    // Un cargo que reporta a «Analista»: los cargos se apuntan entre sí con RESTRICT y la purga tiene que poder borrarlos.
    private async Task SeedReportingPositionAsync(HrTenant tenant, Guid bossId)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IHrSettingsRepository>();
        settings.Add(Position.Create(PositionId.New(), tenant.Id, "Auxiliar", DateTimeOffset.UtcNow, new PositionId(bossId)));
        await scope.ServiceProvider.GetRequiredService<IHrUnitOfWork>().SaveChangesAsync(Ct);
    }

    private static string ContractUrl(HrTenant tenant, JsonElement detail) =>
        $"{EmployeeUrl(tenant, detail)}/contracts/{detail.GetProperty("contract").GetProperty("id").GetGuid()}";

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        return await JsonOfAsync(response);
    }

    private async Task<long> ScalarAsync(string sql, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
