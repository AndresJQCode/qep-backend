using System.Net;
using BuildingBlocks.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Modules.Siigo.IntegrationTests;
using Npgsql;
using Qep.Testing;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-4 (spec 2026-12-15 cambiar de proveedor): pasar la empresa de Siigo a otro proveedor mientras se emite no deja una factura abierta por
/// el proveedor anterior sin que el cambio la vea. Las dos mitades de la carrera, con el candado de la asignación.
/// </summary>
public sealed class ProviderSwitchConcurrencyApiTests
{
    private static readonly TimeSpan LockWindow = TimeSpan.FromSeconds(20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AMoveToAnotherProviderDuringAnIssueSeesTheOpenInvoiceAndIsRefused()
    {
        using var entered = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        await using var setup = await Setup.CreateAsync();
        var world = setup.World;
        setup.Siigo.OnRequest("/v1/customers", call =>
        {
            if (call.Method == HttpMethod.Get)
            {
                return FakeSiigoApi.Respond(HttpStatusCode.OK, """{"pagination":{"page":1,"page_size":25,"total_results":0},"results":[]}""");
            }

            entered.Set();
            gate.Wait(TimeSpan.FromSeconds(30));
            return FakeSiigoApi.Respond(HttpStatusCode.Created, """{"id":"c-1","identification":"900555444","active":true}""");
        });
        // Siigo no contesta la factura: queda por confirmar, que es la que el cambio de proveedor tiene que ver.
        setup.Siigo.On("/v1/invoices", HttpStatusCode.ServiceUnavailable, "{}");
        await setup.CreateBatchAsync();

        var issue = Task.Run(setup.DrainAsync, Ct);
        Assert.True(await Task.Run(() => entered.Wait(LockWindow, Ct), Ct), "The issue never reached Siigo.");
        var put = world.PutProviderAsync(world.CafeCompany, setup.Fake.ConnectionId, "\"1\"");
        var key = InvoicingAssignmentLock.KeyFor(world.TenantId, world.CafeCompany);
        Assert.True(
            await WaitUntilAsync(async () => await UngrantedAdvisoryLocksAsync(world.ConnectionString, key) > 0),
            "The move never queued behind the issue.");
        Assert.False(put.IsCompleted, "The move did not wait for the issue.");
        gate.Set();
        await issue;
        var (request, response) = await put;
        using (request)
        using (response)
        {
            await ApiEvidence.WriteAsync(
                "provider_switch_during_issue.json", request, new { connectionId = setup.Fake.ConnectionId }, response);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var problem = await InvoicingWorld.ReadAsync(response);
            Assert.Equal("invoicing.assignment.open_invoices", problem.GetProperty("code").GetString());
        }

        Assert.Equal(
            world.MainConnection,
            await InvoicingApiHarness.ScalarAsync<Guid>(
                world.ConnectionString,
                "SELECT connection_id FROM invoicing.company_providers WHERE company_id = @company",
                ("company", world.CafeCompany)));
        Assert.Equal(
            1L,
            await InvoicingApiHarness.ScalarAsync<long>(
                world.ConnectionString,
                "SELECT count(*) FROM invoicing.invoices WHERE status IN ('Pending', 'Unknown') AND connection_id = @connection",
                ("connection", world.MainConnection)));
        Assert.Empty(setup.Fake.Sent);
    }

    [Fact]
    public async Task AnIssueThatStartsDuringAMoveToAnotherProviderGoesOutThroughTheNewOne()
    {
        await using var setup = await Setup.CreateAsync();
        var world = setup.World;
        await setup.CreateBatchAsync();
        // El cambio queda en fila detrás de un candado de la empresa que la prueba sostiene, ya con el de la asignación tomado.
        var (holder, holding) = await HoldExclusiveAsync(
            world.ConnectionString, CompanyReferenceLock.Protocol.KeyFor(world.TenantId, world.CafeCompany));
        await using var _c = holder;
        await using var _t = holding;

        var put = world.PutProviderAsync(world.CafeCompany, setup.Fake.ConnectionId, "\"1\"");
        Assert.True(
            await WaitUntilAsync(async () => await UngrantedAdvisoryLocksAsync(world.ConnectionString) > 0),
            "The move never queued behind the company lock.");
        var issue = Task.Run(setup.DrainAsync, Ct);
        // Con el candado de la asignación la emisión también queda en fila (dos esperas); sin él termina sola, y es lo que se mira.
        await WaitUntilAsync(async () => issue.IsCompleted || await UngrantedAdvisoryLocksAsync(world.ConnectionString) > 1);
        await holding.CommitAsync(Ct);

        var (request, response) = await put;
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await issue;
        Assert.Equal(
            "fake|" + setup.Fake.ConnectionId,
            await InvoicingApiHarness.ScalarAsync<string>(
                world.ConnectionString, "SELECT provider_key || '|' || connection_id FROM invoicing.invoices"));
        Assert.Single(setup.Fake.Sent);
        Assert.Equal(0, setup.Siigo.CallsTo("/v1/invoices"));
    }

    // Los candados advisory sin conceder de la base de ESTA prueba (pg_locks es de todo el servidor). Con «key», sólo los de esa clave.
    private static Task<long> UngrantedAdvisoryLocksAsync(string connectionString, string? key = null) =>
        key is null
            ? InvoicingApiHarness.ScalarAsync<long>(
                connectionString,
                """
                SELECT count(*) FROM pg_locks l
                WHERE l.locktype = 'advisory' AND NOT l.granted
                  AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """)
            : InvoicingApiHarness.ScalarAsync<long>(
                connectionString,
                """
                SELECT count(*) FROM pg_locks l
                WHERE l.locktype = 'advisory' AND NOT l.granted
                  AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database())
                  AND ((l.classid::bigint << 32) | l.objid::bigint) = hashtextextended(@key, 0)
                """,
                ("key", key));

    /// <summary>Toma el candado exclusivo de la clave en una transacción aparte y lo sostiene hasta que la prueba la confirme.</summary>
    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> HoldExclusiveAsync(
        string connectionString, string key)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction);
        command.Parameters.AddWithValue("key", key);
        await command.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    /// <summary>Espera, sin dormir a ciegas, a que la condición se cumpla; falso si pasa el plazo.</summary>
    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + LockWindow;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(50, Ct);
        }

        return await condition();
    }

    /// <summary>El café facturando con «Siigo principal» ya configurada, un pedido pagado y el proveedor de pruebas registrado.</summary>
    private sealed record Setup(InvoicingWorld World, FakeSiigoApi Siigo, FakeInvoicingProvider Fake, PaidOrder Order, HttpClient Client)
        : InvoicingHttpSetup(World, Client, TimeProvider.System, AssertNeutral: null)
    {
        public static async Task<Setup> CreateAsync()
        {
            var siigo = new FakeSiigoApi();
            var fake = new FakeInvoicingProvider();
            var world = await InvoicingWorld.CreateAsync(configureServices: services =>
            {
                services.AddSingleton<IInvoicingProvider>(fake);
                // El mismo nombre que SiigoApiClient.HttpClientName, que es interno: el cliente real queda, la red es de mentira.
                services.AddHttpClient("siigo").ConfigurePrimaryHttpMessageHandler(siigo.CreateHandler);
            });
            await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
            var order = await world.SeedPaidOrderAsync();
            siigo.AddProduct("p-100", InvoicingOrderSeed.ProductCode, "Aceite esencial Siigo");
            await world.ConfigureSiigoAsync(world.MainConnection, order);
            siigo.OnRequest("/v1/customers", call => call.Method == HttpMethod.Get
                ? FakeSiigoApi.Respond(HttpStatusCode.OK, """{"pagination":{"page":1,"page_size":25,"total_results":0},"results":[]}""")
                : FakeSiigoApi.Respond(HttpStatusCode.Created, """{"id":"c-1","identification":"900555444","active":true}"""));
            return new Setup(world, siigo, fake, order, world.ClientWith(InvoicingPermissions.InvoiceIssue));
        }

        /// <summary>La tanda del pedido por la ruta; la emisión ocurre en la pasada del worker.</summary>
        public async Task CreateBatchAsync()
        {
            var created = await SendAsync(HttpMethod.Post, Batches(), new { orderIds = new[] { Order.OrderId } });
            Assert.Equal(HttpStatusCode.Accepted, created.Status);
        }
    }
}
