using System.Net;
using System.Text.Json;
using Modules.Wms.Application;
using Npgsql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Revisión del bloque B de T3a: el camino tardío del conteo espera el candado del documento, y el resumen no espera nada
/// mientras la recepción está apagada.</summary>
public sealed class ReceivingLateCountLockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(ReceivingFixture F, Guid Variant, InboundDocumentDto Document, ReceiptDto Receipt);

    private static async Task<Setup> ArrangeAsync(string code, decimal expected = 10)
    {
        var f = await CreateAsync();
        return await DisposeOnFailureAsync(f.DisposeAsync, async () =>
        {
            var variant = await f.VariantAsync(code);
            var line = Line(variant, expected);
            var document = await f.OpenDocumentAsync(f.ConfirmedOrder(line).Id);
            return new Setup(f, variant, document, await f.StartReceiptAsync(document.Id));
        });
    }

    // Spec 12 B3 y la revisión del bloque B: el camino tardío del conteo toma el candado bloqueante del documento antes de insertar la
    // novedad LateCount, para que cerrar no pase la comprobación de pending_incidents mientras se inserta. La prueba sostiene ese candado
    // desde afuera: el conteo tardío tiene que quedar esperándolo, y al soltarlo termina con su novedad.
    [Fact]
    public async Task ALateCountWaitsForTheDocumentLockBeforeInsertingTheLateCount()
    {
        var s = await ArrangeAsync("LK-1");
        await using var _ = s.F;
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 10));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        await using var holder = new NpgsqlConnection(s.F.Database.GetConnectionString());
        await holder.OpenAsync(Ct);
        await using var hold = await holder.BeginTransactionAsync(Ct);
        await using (var take = new NpgsqlCommand("SELECT pg_advisory_xact_lock(7401, hashtext(@d))", holder, hold))
        {
            take.Parameters.AddWithValue("d", s.Document.Id.ToString());
            await take.ExecuteNonQueryAsync(Ct);
        }

        var late = Task.Run(() => s.F.CountRawAsync(s.Receipt.Id, CountBody(s.Variant, 2)), Ct);
        await WaitForAnAdvisoryWaiterAsync(s.F, s.Document.Id);
        Assert.False(late.IsCompleted);
        Assert.Empty(await s.F.IncidentsOfAsync(s.Document.Id, "LateCount"));
        await hold.RollbackAsync(Ct);
        var response = await late;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(await s.F.IncidentsOfAsync(s.Document.Id, "LateCount"));
    }

    // Sólo cuenta quien espera la clave de este documento (primera clave 7401, segunda hashtext del id): otra sesión de la base esperando
    // otro candado no sirve de prueba. En pg_locks las dos claves de un advisory lock salen como classid y objid (sin signo).
    private static async Task WaitForAnAdvisoryWaiterAsync(ReceivingFixture f, Guid documentId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            var waiting = await ScalarAsync<long>(
                f.Database,
                """
                SELECT count(*) FROM pg_locks
                WHERE locktype = 'advisory' AND NOT granted AND objsubid = 2
                  AND classid::bigint = 7401
                  AND objid::bigint = (hashtext(@d)::bigint & 4294967295)
                  AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """,
                ("d", documentId.ToString()));
            if (waiting >= 1)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("The late count did not wait for the document lock.");
    }

    // Revisión del bloque B: con la recepción apagada el resumen no promete lo que no se puede recibir.
    [Fact]
    public async Task TheSummaryExpectsNothingWhileReceivingIsOff()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("SU-1");
        await f.OpenDocumentAsync(f.ConfirmedOrder(Line(variant, 8)).Id);

        using var on = JsonDocument.Parse(await f.Manager.GetStringAsync($"{f.Url}/stock/summary?variantId={variant}", Ct));
        await f.SetReceivingAsync(false);
        using var off = JsonDocument.Parse(await f.Manager.GetStringAsync($"{f.Url}/stock/summary?variantId={variant}", Ct));

        Assert.Equal(8m, on.RootElement.GetProperty("expected").GetDecimal());
        Assert.Equal(0m, off.RootElement.GetProperty("expected").GetDecimal());
    }
}
