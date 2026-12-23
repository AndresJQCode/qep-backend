using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure;
using Modules.Loans.Domain;
using Npgsql;
using static Modules.Loans.IntegrationTests.LoansApiHarness;

namespace Modules.Loans.IntegrationTests;

/// <summary>
/// Borrar clientes (P1/P2): quien escribe una referencia a un cliente toma el candado compartido y comprueba que el
/// cliente exista dentro de su transacción. Aquí el borrado se simula con el candado exclusivo tomado a mano: la
/// escritura tiene que esperar, y al despertar ver el cliente ya borrado. Igual con la fusión (spec 2026-12-21), que no borra al fusionado sino
/// que lo deja inactivo.
/// </summary>
public sealed class CustomerReferenceLockApiTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly TimeSpan NoAnswerWindow = TimeSpan.FromMilliseconds(500);

    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> HoldExclusiveAsync(
        string connectionString, Guid tenantId, Guid customerId)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var key = CustomerReferenceLock.KeyFor(tenantId, customerId);
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction);
        command.Parameters.AddWithValue("key", key);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return (connection, transaction);
    }

    private static async Task DeleteCustomerAndCommitAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid customerId)
    {
        await using (var delete = new NpgsqlCommand(
            "DELETE FROM customers.customers WHERE id = @id", connection, transaction))
        {
            delete.Parameters.AddWithValue("id", customerId);
            await delete.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await transaction.CommitAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Lo que la fusión le hace al fusionado, en la transacción que tiene el candado exclusivo.</summary>
    private static async Task MergeCustomerAndCommitAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid customerId, Guid survivorId)
    {
        await using (var merge = new NpgsqlCommand(
            "UPDATE customers.customers SET is_active = false, merged_into_id = @survivor WHERE id = @id", connection, transaction))
        {
            merge.Parameters.AddWithValue("id", customerId);
            merge.Parameters.AddWithValue("survivor", survivorId);
            Assert.Equal(1, await merge.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
        }

        await transaction.CommitAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<long> CountAsync(string connectionString, string sql, Guid customerId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", customerId);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static async Task<string> CodeOfAsync(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return problem.GetProperty("code").GetString()!;
    }

    private static Dictionary<string, object?> LoanBody(Guid customerId) => new()
    {
        ["customerId"] = customerId,
        ["name"] = "Novasteel",
        ["principalAmount"] = 100_000_000m,
        ["currency"] = null,
        ["monthlyRatePercent"] = 1.5m,
        ["disbursedOn"] = "2026-10-01",
        ["cutoffRule"] = "EndOfMonth",
        ["assigneeMemberId"] = null,
        ["note"] = null,
    };

    /// <summary>La carrera de un préstamo contra lo que le pase a su cliente: el alta espera el candado exclusivo que tiene
    /// <paramref name="finish"/> (borrar o fusionar al cliente y confirmar) y, al despertar, no puede apuntar a él. Recibe la conexión y
    /// la transacción que tienen el candado, el cliente del préstamo y otro cliente que queda, sembrado también. El 422 es el mismo para
    /// los dos: el candado sólo dice sí o no.</summary>
    private static async Task AssertCreatingALoanFailsAfterAsync(
        Func<NpgsqlConnection, NpgsqlTransaction, Guid, Guid, Task> finish)
    {
        var (database, factory) = await OpenAsync();
        await using var _d = database;
        using var _f = factory;
        var connectionString = database.GetConnectionString();
        using var manager = CreateManager(factory);
        var customerId = await SeedCustomerAsync(factory, Tenant, "Novasteel", "+573001112233", "pagos@novasteel.test");
        var otherId = await SeedCustomerAsync(factory, Tenant, "Novasteel SAS");
        // Calentamiento: la primera petición de una fábrica nueva tarda más que la ventana de espera, y sin él la prueba
        // pasaría aunque el candado no existiera (la escritura "esperaría" por arranque en frío, no por el candado).
        (await manager.GetAsync(LoansUrl(), TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        var (connection, transaction) = await HoldExclusiveAsync(connectionString, Tenant, customerId);
        await using var _c = connection;
        await using var _t = transaction;

        var post = manager.PostAsJsonAsync(LoansUrl(), LoanBody(customerId), TestContext.Current.CancellationToken);

        Assert.NotSame(post, await Task.WhenAny(post, Task.Delay(NoAnswerWindow, TestContext.Current.CancellationToken)));
        await finish(connection, transaction, customerId, otherId);

        var response = await post;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(LoansErrorCodes.CustomerNotFound, await CodeOfAsync(response));
        Assert.Equal(0, await CountAsync(
            connectionString, "SELECT count(*) FROM loans.loans WHERE customer_id = @id", customerId));
    }

    [Fact]
    public Task CreatingALoanWaitsForTheDeletionAndThenFails() =>
        AssertCreatingALoanFailsAfterAsync((connection, transaction, customerId, _) =>
            DeleteCustomerAndCommitAsync(connection, transaction, customerId));

    [Fact]
    public Task CreatingALoanWaitsForTheMergeAndThenFails() =>
        AssertCreatingALoanFailsAfterAsync((connection, transaction, mergedId, survivorId) =>
            MergeCustomerAndCommitAsync(connection, transaction, mergedId, survivorId));

    [Fact]
    public async Task WithoutADeletionNothingChanges()
    {
        var (database, factory) = await OpenAsync();
        await using var _d = database;
        using var _f = factory;
        using var manager = CreateManager(factory);
        var customerId = await SeedCustomerAsync(factory, Tenant, "Novasteel SAS", "+573001112233", "pagos@novasteel.test");

        var response = await manager.PostAsJsonAsync(
            LoansUrl(), LoanBody(customerId), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }
}
