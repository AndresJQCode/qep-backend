using System.Net;
using BuildingBlocks.Application;
using Modules.Wms.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Wms.IntegrationTests.RfidTagTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Las etiquetas RFID (spec 971) con un pool más chico que las peticiones simultáneas de una empresa.</summary>
public sealed class RfidTagPoolTests
{
    private const int PoolSize = 8;
    private const int Requests = 3 * PoolSize;
    private const string Epc = "E28011700000021902C74370";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Quien tiene el candado no puede pedir otra conexión: el pool está lleno de peticiones que esperan ese mismo candado.
    [Fact]
    public async Task RequestsWaitingForTheLockDoNotStarveItsHolder()
    {
        // Host propio: necesita una cadena con el pool chico.
        await using var database = await StartDatabaseAsync();
        var capped = new NpgsqlConnectionStringBuilder(database.GetConnectionString())
        {
            MaxPoolSize = PoolSize,
            // Más que la espera de la cola (10 s) con margen para drenar las 24 en una máquina cargada.
            Timeout = 30,
        }.ConnectionString;
        try
        {
            await using var factory = new QepApiFactory(capped, pooled: true);
            await SeedTenantAsync(factory);
            var s = await ArrangeTagsAsync(factory);
            await AssignAsync(s.Manager, s.Food, [Epc]);
            var receipts = await ReceiptsAsync(database);

            // El candado se toma con una conexión ajena al pool del host: con una suya, al soltarla sobraría una.
            await using var holder = new NpgsqlConnection(database.GetConnectionString());
            await holder.OpenAsync(Ct);
            await using var hold = await holder.BeginTransactionAsync(Ct);
            await using (var take = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@space, hashtext(@key))", holder, hold))
            {
                take.Parameters.AddWithValue("space", AdvisoryLockNamespaces.Wms);
                take.Parameters.AddWithValue("key", RfidTagLock.KeyFor(Guid.Parse(TenantId)));
                await take.ExecuteNonQueryAsync(Ct);
            }

            var requests = Task.WhenAll(
                Enumerable.Range(0, Requests).Select(_ => AssignRawAsync(s.Manager, s.Sand, [Epc])).ToArray());
            // El pool entero en cola detrás del candado: las demás peticiones esperan una conexión.
            await AdvisoryLockQueue.WaitBehindAsync(holder, requests, TimeSpan.FromSeconds(10), PoolSize);
            await hold.RollbackAsync(Ct);
            var responses = await requests;

            List<string> failures = [];
            foreach (var response in responses.Where(response => response.StatusCode != HttpStatusCode.OK))
            {
                failures.Add($"{(int)response.StatusCode}: {await BodyAsync(response)}");
            }

            Assert.True(failures.Count == 0, $"{failures.Count} of {Requests} failed. {failures.FirstOrDefault()}");
            foreach (var response in responses)
            {
                var assignment = await ReadAsync<RfidTagAssignmentDto>(response);
                Assert.Equal(0, assignment.Assigned);
                Assert.Equal(s.Food, Assert.Single(assignment.Conflicts).VariantId);
            }

            Assert.Equal(receipts + Requests, await ReceiptsAsync(database));
        }
        finally
        {
            // TestDatabase sólo suelta el pool de su cadena, no el de la cadena con tope.
            await using var pooled = new NpgsqlConnection(capped);
            NpgsqlConnection.ClearPool(pooled);
        }
    }

    private static Task<long> ReceiptsAsync(TestDatabase database) =>
        ScalarAsync<long>(database, "SELECT count(*) FROM wms.operation_receipts");
}
