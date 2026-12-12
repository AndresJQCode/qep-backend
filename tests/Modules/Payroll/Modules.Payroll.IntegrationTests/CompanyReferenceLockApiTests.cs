using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollExportApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Borrar compañías (spec 2026-12-12): crear un concepto o un concepto recurrente de nómina toma el candado compartido de la
/// compañía y comprueba que exista dentro de su transacción. Aquí el borrado se simula con el candado exclusivo tomado a mano y la
/// fila de <c>companies.companies</c> ya borrada, sin confirmar: la escritura tiene que esperar y, al despertar, ver la compañía
/// borrada. La escena tiene empleados y períodos que sí tienen llave foránea contra la compañía; el borrado simulado las salta
/// (<c>session_replication_role = replica</c>) porque lo que se prueba es la referencia sin llave foránea, no esas.
/// </summary>
public sealed class CompanyReferenceLockApiTests : IClassFixture<PayrollApiFixture>
{
    private static readonly Guid OtherIncomeId = Guid.Parse("00000000-0000-0000-0002-000000000004");

    private static readonly TimeSpan NoAnswerWindow = TimeSpan.FromMilliseconds(500);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public CompanyReferenceLockApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private string ConnectionString =>
        _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;

    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> DeleteHoldingExclusiveAsync(
        string connectionString, Guid tenantId, Guid companyId)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        var key = CompanyReferenceLock.Protocol.KeyFor(tenantId, companyId);
        await using (var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction))
        {
            command.Parameters.AddWithValue("key", key);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using (var replica = new NpgsqlCommand("SET LOCAL session_replication_role = replica", connection, transaction))
        {
            await replica.ExecuteNonQueryAsync(Ct);
        }

        await using var delete = new NpgsqlCommand("DELETE FROM companies.companies WHERE id = @id", connection, transaction);
        delete.Parameters.AddWithValue("id", companyId);
        await delete.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    private async Task<long> CountAsync(string table, Guid companyId)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table} WHERE company_id = @id", connection);
        command.Parameters.AddWithValue("id", companyId);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static string ConceptsUrl(Scene scene) => $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/concepts";

    private static string RecurringUrl(Scene scene) =>
        $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/recurring-concepts";

    private static object NewConcept() => new { kind = "Income", name = "Bono de prueba", defaultSalaryConstitutive = false };

    private static object NewRecurring() =>
        new { conceptId = OtherIncomeId, mode = "Fixed", amount = 100_000m, salaryConstitutive = false, cap = (decimal?)null };

    private static async Task AssertCompanyGoneAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("payroll.company.not_found", CodeOf(await JsonOfAsync(response)));
    }

    [Fact]
    public async Task CreatingAConceptWaitsForTheDeletionAndThenFails()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        // Calentamiento: la primera petición arma el modelo de EF; sin esto la escritura podría "esperar" por arranque en frío.
        (await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/settings", Ct)).EnsureSuccessStatusCode();
        var (connection, transaction) = await DeleteHoldingExclusiveAsync(ConnectionString, scene.Tenant.Id, scene.Setup.Company.Id);
        await using var _c = connection;
        await using var _t = transaction;

        var post = scene.Tenant.Payroll.PostAsJsonAsync(ConceptsUrl(scene), NewConcept(), Ct);

        Assert.NotSame(post, await Task.WhenAny(post, Task.Delay(NoAnswerWindow, Ct)));
        await transaction.CommitAsync(Ct);

        await AssertCompanyGoneAsync(await post);
        Assert.Equal(0, await CountAsync("payroll.concepts", scene.Setup.Company.Id));
    }

    [Fact]
    public async Task CreatingARecurringConceptWaitsForTheDeletionAndThenFails()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        (await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/settings", Ct)).EnsureSuccessStatusCode();
        var (connection, transaction) = await DeleteHoldingExclusiveAsync(ConnectionString, scene.Tenant.Id, scene.Setup.Company.Id);
        await using var _c = connection;
        await using var _t = transaction;

        var post = scene.Tenant.Payroll.PostAsJsonAsync(RecurringUrl(scene), NewRecurring(), Ct);

        Assert.NotSame(post, await Task.WhenAny(post, Task.Delay(NoAnswerWindow, Ct)));
        await transaction.CommitAsync(Ct);

        await AssertCompanyGoneAsync(await post);
        Assert.Equal(0, await CountAsync("payroll.recurring_concepts", scene.Setup.Company.Id));
    }

    [Fact]
    public async Task WithoutADeletionNothingChanges()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        var concept = await scene.Tenant.Payroll.PostAsJsonAsync(ConceptsUrl(scene), NewConcept(), Ct);
        var recurring = await scene.Tenant.Payroll.PostAsJsonAsync(RecurringUrl(scene), NewRecurring(), Ct);

        Assert.True(concept.StatusCode == HttpStatusCode.Created, await BodyAsync(concept));
        Assert.True(recurring.IsSuccessStatusCode, await BodyAsync(recurring));
        Assert.Equal(1, await CountAsync("payroll.concepts", scene.Setup.Company.Id));
        Assert.Equal(1, await CountAsync("payroll.recurring_concepts", scene.Setup.Company.Id));
    }
}
