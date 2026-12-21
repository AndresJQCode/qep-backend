using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Npgsql;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Spec 2026-12-18 (maestros por defecto), CA-3: dos provisiones de la lista base sobre el mismo espacio de trabajo dejan a lo
/// sumo una lista. La provisión toma el candado por tenant y vuelve a leer después de tomarlo.
/// </summary>
public sealed class BasePriceListProvisioningLockTests
{
    private static readonly TimeSpan LockWaitTimeout = TimeSpan.FromSeconds(15);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EnsureWaitsForTheTenantLockAndSeesTheListCreatedMeanwhile()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var tenantId = Guid.CreateVersion7();

        // La «otra petición»: toma el candado del tenant e inserta una lista sin confirmar todavía.
        await using var holder = new NpgsqlConnection(connectionString);
        await holder.OpenAsync(Ct);
        await using var holderTransaction = await holder.BeginTransactionAsync(Ct);
        await using (var lockCommand = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(@namespace, hashtext(@tenant))", holder, holderTransaction))
        {
            lockCommand.Parameters.AddWithValue("namespace", PriceListProvisioningLock.Namespace);
            lockCommand.Parameters.AddWithValue("tenant", tenantId.ToString("D"));
            await lockCommand.ExecuteNonQueryAsync(Ct);
        }

        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO catalog.price_lists
                (id, tenant_id, name, adjustment_percent, visibility, category_ids, excluded_category_ids,
                 excluded_product_ids, show_prices, version, created_at, updated_at)
            VALUES (gen_random_uuid(), @tenant, 'Mayoristas', 0, 'AllActive', '{}'::uuid[], '{}'::uuid[], '{}'::uuid[],
                    true, 1, now(), now())
            """,
            holder,
            holderTransaction))
        {
            insert.Parameters.AddWithValue("tenant", tenantId);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await using var scope = lease.Factory.Services.CreateAsyncScope();
        var provisioning = scope.ServiceProvider.GetRequiredService<IBasePriceListProvisioning>();
        var ensuring = provisioning.EnsureBaseListAsync(tenantId, Ct);

        await WaitUntilAProvisionWaitsForTheLockAsync(connectionString, ensuring);
        await holderTransaction.CommitAsync(Ct);

        Assert.Null(await ensuring);
        Assert.Equal(["Mayoristas"], await ListNamesAsync(connectionString, tenantId));
    }

    // Sondeo con tope: la provisión tiene que estar esperando el candado, no sólo demorada. Si termina sin esperar, la prueba
    // falla diciendo eso.
    private static async Task WaitUntilAProvisionWaitsForTheLockAsync(string connectionString, Task ensuring)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < LockWaitTimeout)
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT count(*) FROM pg_locks
                WHERE locktype = 'advisory' AND NOT granted AND classid = @namespace::oid
                  AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """,
                connection);
            command.Parameters.AddWithValue("namespace", PriceListProvisioningLock.Namespace);
            if ((long)(await command.ExecuteScalarAsync(Ct))! > 0)
            {
                return;
            }

            Assert.False(ensuring.IsCompleted, "The provision finished without waiting for the tenant lock.");
            await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
        }

        Assert.Fail("The provision never waited for the tenant lock.");
    }

    private static async Task<IReadOnlyList<string>> ListNamesAsync(string connectionString, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT name FROM catalog.price_lists WHERE tenant_id = @tenant ORDER BY name", connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var names = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }
}
