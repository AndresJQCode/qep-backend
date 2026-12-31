using System.Net;
using System.Net.Http.Json;
using Npgsql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Carrera entre apagar la recepción (<c>PUT /settings/receiving</c>) y abrir un documento de entrada: las dos operaciones
/// se serializan por un candado del tenant, así que nunca queda un documento <c>Open</c> con la recepción apagada.</summary>
public sealed class ReceivingToggleRaceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Lo mismo que WmsUnitOfWork.LockAsync: lock de dos claves (7401, hashtext(clave)).
    private const int WmsLockNamespace = 7401;

    [Fact]
    public async Task TurningOffWhileADocumentIsBeingOpenedNeverLeavesAnOpenDocumentWithReceivingOff()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: true);
        var variant = await f.VariantAsync("V-1");
        var order = f.ConfirmedOrder(ReceivingFixture.Line(variant, 10));

        // Quien abre ya pasó la compuerta (encendida) y espera el candado de la orden, que tiene esta conexión: es el instante exacto de la
        // carrera, sin depender de tiempos.
        await using var blocker = new NpgsqlConnection(f.Database.GetConnectionString());
        await blocker.OpenAsync(Ct);
        await using var transaction = await blocker.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(@ns, hashtext(@key))", blocker, transaction))
        {
            hold.Parameters.AddWithValue("ns", WmsLockNamespace);
            hold.Parameters.AddWithValue("key", $"inbound-source:PurchaseOrder:{order.Id:N}");
            await hold.ExecuteNonQueryAsync(Ct);
        }

        var opening = f.OpenRawAsync(order.Id);
        await WaitUntilSomeoneWaitsForAnAdvisoryLockAsync(f);

        // Apagar ahora: no hay ningún documento abierto todavía, así que el PUT pasa (200).
        var turnOff = await f.Manager.PutAsJsonAsync(
            $"{f.Url}/settings/receiving", new { receivingEnabled = false, version = 1 }, Ct);
        await transaction.CommitAsync(Ct);
        var opened = await opening;

        var receivingEnabled = await ScalarAsync<bool>(
            f.Database, "SELECT receiving_enabled FROM wms.settings WHERE tenant_id = @t", ("t", ReceivingFixture.Tenant));
        var openDocuments = await ScalarAsync<long>(
            f.Database, "SELECT count(*) FROM wms.inbound_documents WHERE tenant_id = @t AND status = 'Open'", ("t", ReceivingFixture.Tenant));
        Assert.False(receivingEnabled && turnOff.StatusCode != HttpStatusCode.OK);
        Assert.True(
            receivingEnabled || openDocuments == 0,
            $"Quedó {openDocuments} documento(s) Open con la recepción apagada (PUT {(int)turnOff.StatusCode}, POST {(int)opened.StatusCode}).");
    }

    // Espera (con tope) a que alguna sesión esté bloqueada pidiendo un candado advisory.
    private static async Task WaitUntilSomeoneWaitsForAnAdvisoryLockAsync(ReceivingFixture f)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (await ScalarAsync<long>(f.Database, "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())") > 0)
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Fail("Nadie quedó esperando el candado de la orden.");
    }
}
