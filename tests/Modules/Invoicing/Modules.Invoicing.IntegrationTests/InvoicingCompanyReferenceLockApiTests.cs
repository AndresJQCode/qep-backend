using System.Net;
using BuildingBlocks.Infrastructure;
using Npgsql;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// Borrar empresas (spec 2026-12-12) y spec 2026-12-15 §3: asignar un proveedor toma el candado compartido de la empresa y comprueba que
/// exista dentro de su transacción. El borrado se simula con el candado exclusivo tomado a mano y la fila ya borrada sin confirmar: la
/// escritura tiene que esperar y, al despertar, ver la empresa borrada.
/// </summary>
public sealed class InvoicingCompanyReferenceLockApiTests
{
    private static readonly TimeSpan NoAnswerWindow = TimeSpan.FromMilliseconds(500);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AssigningWaitsForACompanyBeingDeleted()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        // Calentamiento: sin esto la escritura podría "esperar" por arranque en frío y la prueba pasaría aunque el candado no existiera.
        (await world.Client.GetAsync(world.CompaniesRoute, Ct)).EnsureSuccessStatusCode();
        await using var connection = new NpgsqlConnection(world.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction))
        {
            command.Parameters.AddWithValue("key", CompanyReferenceLock.Protocol.KeyFor(world.TenantId, world.CafeCompany));
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using (var delete = new NpgsqlCommand("DELETE FROM companies.companies WHERE id = @id", connection, transaction))
        {
            delete.Parameters.AddWithValue("id", world.CafeCompany);
            await delete.ExecuteNonQueryAsync(Ct);
        }

        var put = world.PutProviderAsync(world.CafeCompany, world.MainConnection, "0");

        Assert.NotSame(put, await Task.WhenAny(put, Task.Delay(NoAnswerWindow, Ct)));
        await transaction.CommitAsync(Ct);

        var (request, response) = await put;
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("invoicing.assignment.company_invalid", (await InvoicingWorld.ReadAsync(response)).GetProperty("code").GetString());
        }

        Assert.Equal(
            0L,
            await InvoicingApiHarness.ScalarAsync<long>(
                world.ConnectionString,
                "SELECT count(*) FROM invoicing.company_providers WHERE company_id = @id",
                ("id", world.CafeCompany)));
    }
}
