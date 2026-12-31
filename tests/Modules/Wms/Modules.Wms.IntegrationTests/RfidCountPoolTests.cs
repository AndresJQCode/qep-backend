using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Application;
using Modules.Wms.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.RfidCountTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>El conteo por RFID (tarjeta 974) y lo que contabiliza (991) con un pool más chico que las peticiones simultáneas de una
/// estantería.</summary>
public sealed class RfidCountPoolTests
{
    private const int PoolSize = 8;
    private const int Requests = 3 * PoolSize;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Quien tiene el candado no puede pedir otra conexión: el pool está lleno de envíos que esperan ese mismo candado.
    [Fact]
    public async Task CountsWaitingForTheRackDoNotStarveItsHolder()
    {
        // Host propio: necesita una cadena con el pool chico.
        await using var database = await StartDatabaseAsync();
        var capped = new NpgsqlConnectionStringBuilder(database.GetConnectionString())
        {
            MaxPoolSize = PoolSize,
            // Más que la espera de la cola con margen para drenar los 24 en una máquina cargada.
            Timeout = 30,
        }.ConnectionString;
        try
        {
            await using var factory = new QepApiFactory(capped, pooled: true);
            await SeedTenantAsync(factory);
            var plan = await ArrangePlanAsync(database, factory, withLayout: false);
            var s = plan.Setup;
            var product = await StockedAsync(factory, plan, "Cuido", 3, 3m, plan.Bin2A);
            // Además, un producto en dos slots (deja dos Count) y uno no esperado con su slot (propone su entrada).
            var split = await StockedAsync(factory, plan, "Repartido", 2, 1m, plan.Bin1A);
            await WmsLedgerSeeding.StockAsync(factory, s, plan.Bin2A, 1m, variant: split.Id);
            var unexpected = await ProductAsync(factory, plan, "No esperado", 1);
            var body = SubmitBody(
                plan.Rack,
                [.. product.Epcs.Take(2), split.Epcs[0], .. unexpected.Epcs],
                placements: [(unexpected.Id, plan.Bin1B)]);

            // El candado se toma con una conexión ajena al pool del host: con una suya, al soltarla sobraría una.
            await using var holder = new NpgsqlConnection(database.GetConnectionString());
            await holder.OpenAsync(Ct);
            await using var hold = await holder.BeginTransactionAsync(Ct);
            await using (var take = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@space, hashtext(@key))", holder, hold))
            {
                take.Parameters.AddWithValue("space", AdvisoryLockNamespaces.Wms);
                take.Parameters.AddWithValue("key", RfidCountLock.KeyFor(s.TenantId, plan.Rack));
                await take.ExecuteNonQueryAsync(Ct);
            }

            var requests = Task.WhenAll(Enumerable.Range(0, Requests)
                .Select(_ => SubmitRawAsync(s.Manager, s.WarehouseId, body))
                .ToArray());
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
            Assert.Equal(Requests, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.rfid_counts"));
            Assert.Equal(2L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.adjustments"));
            Assert.Equal(2L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks"));
        }
        finally
        {
            // TestDatabase sólo suelta el pool de su cadena, no el de la cadena con tope.
            await using var pooled = new NpgsqlConnection(capped);
            NpgsqlConnection.ClearPool(pooled);
        }
    }

    // La entrada de un no esperado toma el candado de la estantería: con él puesto, o esperándolo, no puede pedir otra conexión.
    [Fact]
    public async Task PostingTheEntriesOfARackDoesNotExhaustThePool()
    {
        // Host propio: necesita una cadena con el pool chico.
        await using var database = await StartDatabaseAsync();
        var capped = new NpgsqlConnectionStringBuilder(database.GetConnectionString())
        {
            MaxPoolSize = PoolSize,
            // Más que la espera de la cola con margen para drenar los 24 en una máquina cargada.
            Timeout = 30,
        }.ConnectionString;
        try
        {
            await using var factory = new QepApiFactory(capped, pooled: true);
            await SeedTenantAsync(factory);
            var plan = await ArrangePlanAsync(database, factory, withLayout: false);
            var s = plan.Setup;
            // Sin perfil logístico y con su slot: cada uno deja su ajuste y ninguno se ha movido nunca.
            List<Product> products = [];
            foreach (var number in Enumerable.Range(1, Requests))
            {
                products.Add(await ProductAsync(factory, plan, $"No esperado {number:D2}", 1));
            }

            await SubmitAsync(
                s.Manager, s.WarehouseId, plan.Rack, [.. products.SelectMany(product => product.Epcs)],
                placements: [.. products.Select(product => (product.Id, plan.Bin1B))]);
            using var approver = (await SeedMemberAsync(
                factory, "01900000-0000-7000-8000-000000000034", WmsPermissions.DocumentRead, WmsPermissions.AdjustmentApprove)).Client;
            var proposed = (await approver.GetFromJsonAsync<AdjustmentPageDto>($"{WmsUrl()}/adjustments?pageSize=50", Ct))!.Items;
            Assert.Equal(Requests, proposed.Count);
            List<AdjustmentDto> approved = [];
            foreach (var adjustment in proposed)
            {
                var response = await AdjustmentTestSupport.ActionRawAsync(
                    approver, adjustment.Id, "approve", new { version = adjustment.Version });
                Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
                approved.Add(await Tasks.TaskApiSupport.ReadAsync<AdjustmentDto>(response));
            }

            await using var holder = new NpgsqlConnection(database.GetConnectionString());
            await holder.OpenAsync(Ct);
            await using var hold = await holder.BeginTransactionAsync(Ct);
            await using (var take = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@space, hashtext(@key))", holder, hold))
            {
                take.Parameters.AddWithValue("space", AdvisoryLockNamespaces.Wms);
                take.Parameters.AddWithValue("key", RfidCountLock.KeyFor(s.TenantId, plan.Rack));
                await take.ExecuteNonQueryAsync(Ct);
            }

            var posts = Task.WhenAll(approved
                .Select(adjustment => AdjustmentTestSupport.PostRawAsync(approver, adjustment.Id, adjustment.Version))
                .ToArray());
            await AdvisoryLockQueue.WaitBehindAsync(holder, posts, TimeSpan.FromSeconds(20), PoolSize);
            await hold.RollbackAsync(Ct);
            var responses = await posts;

            List<string> failures = [];
            foreach (var response in responses.Where(response => response.StatusCode != HttpStatusCode.OK))
            {
                failures.Add($"{(int)response.StatusCode}: {await BodyAsync(response)}");
            }

            Assert.True(failures.Count == 0, $"{failures.Count} of {Requests} failed. {failures.FirstOrDefault()}");
            Assert.Equal(
                (decimal)Requests,
                await ScalarAsync<decimal>(
                    database,
                    "SELECT sum(b.on_hand) FROM wms.stock_balances b JOIN wms.locations l ON l.id = b.location_id WHERE l.kind = 'Bin'"));
        }
        finally
        {
            await using var pooled = new NpgsqlConnection(capped);
            NpgsqlConnection.ClearPool(pooled);
        }
    }
}
