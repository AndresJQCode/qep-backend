using System.Net;
using BuildingBlocks.Infrastructure;
using Qep.Testing;
using static Modules.Messaging.IntegrationTests.CustomerReferenceRaceRig;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Fusionar clientes (tarjeta 602): la fusión no borra al fusionado, lo deja con <c>is_active = false</c> y <c>merged_into_id</c>. Una
/// escritura de Mensajería que esperaba el candado del fusionado no puede dejar la conversación apuntando a él: al despertar sigue
/// <c>merged_into_id</c> y sostiene al cliente que queda, sin perder el mensaje. La fusión es la real (<c>POST …/merge</c>), puesta en
/// cola detrás del candado exclusivo del fusionado tomado a mano; la escritura de Mensajería queda detrás de ella (la cola se espera en
/// <c>pg_locks</c>, no con un tiempo fijo).
/// </summary>
public sealed class CustomerMergeRaceTests
{
    private static readonly string[] MergePermissions = ["customers.customer.read", "customers.customer.merge"];

    private sealed record Merge(Fixture F, Guid Survivor, Guid Merged, HttpClient Customers) : IDisposable
    {
        public void Dispose()
        {
            Customers.Dispose();
            F.Dispose();
        }
    }

    /// <summary>Un cliente que queda y uno que se fusiona; el fusionado tiene el teléfono de <see cref="WaId"/>.</summary>
    private static async Task<Merge> ArrangeMergeAsync(TestDatabase database)
    {
        var f = await ArrangeAsync(database);
        var customers = await CreateCustomersAsync(f.Factory, f.Tenant, ("ZIBA TIENDA", "301 222 3344"), ("LAURA GÓMEZ", "300 111 2233"));
        var client = CreateClient(f.Factory, f.Tenant.OwnerUserId, f.Tenant.TenantId, MergePermissions);
        return new Merge(f, customers[0], customers[1], client);
    }

    private static Task<Task<HttpResponseMessage>> SendMergeAsync(Merge m) =>
        CustomerMergeRequest.SendAsync(m.Customers, m.F.Tenant.TenantId, m.Survivor, m.Merged);

    private static async Task AssertMergedAsync(Task<HttpResponseMessage> merge)
    {
        using var response = await merge;
        Assert.True(response.StatusCode == HttpStatusCode.OK,
            $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>La fusión real sin carrera: manda, espera y comprueba el 200.</summary>
    private static async Task MergeNowAsync(Merge m) => await AssertMergedAsync(await SendMergeAsync(m));

    private static async Task AssertStoredOnTheSurvivorAsync(Merge m, string wamid)
    {
        Assert.Equal(1L, await CountAsync(m.F.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE wamid = @wamid", ("wamid", wamid)));
        Assert.Equal(m.Survivor, await ScalarAsync<Guid>(m.F.ConnectionString,
            """
            SELECT c.customer_id FROM messaging.messages m JOIN messaging.conversations c ON c.id = m.conversation_id
             WHERE m.wamid = @wamid
            """, ("wamid", wamid)));
        Assert.Equal(0L, await CountAsync(m.F.ConnectionString,
            "SELECT count(*) FROM messaging.conversations WHERE customer_id = @id", ("id", m.Merged)));
        Assert.Equal(0L, await CountAsync(m.F.ConnectionString, "SELECT count(*) FROM messaging.webhook_deliveries WHERE processed_at IS NULL"));
    }

    /// <summary>Pone en cola la fusión y, detrás de ella, la escritura de Mensajería (<paramref name="write"/>); suelta el candado
    /// exclusivo del fusionado y espera las dos.</summary>
    private static async Task RaceAsync(Merge m, Func<Task> write)
    {
        var (connection, transaction) = await HoldExclusiveAsync(m.F.ConnectionString, m.F.Tenant.TenantId, m.Merged);
        await using var _c = connection;
        await using var _t = transaction;
        var key = CustomerReferenceLock.KeyFor(m.F.Tenant.TenantId, m.Merged);

        var merge = await SendMergeAsync(m);
        await AdvisoryLockQueue.WaitAsync(m.F.ConnectionString, key, 1, merge);
        var task = Task.Run(write, Ct);
        await AdvisoryLockQueue.WaitAsync(m.F.ConnectionString, key, 2, task);
        await transaction.CommitAsync(Ct);

        await AssertMergedAsync(merge);
        await task;
    }

    private static string Inbound(string waId, string wamid, long at) =>
        MetaPayloads.Inbound(PhoneNumberId, MetaPayloads.UserIdFor(waId), waId, wamid, at, "¿Siguen abiertos?");

    /// <summary>La entrega que llega a mitad de la fusión: el webhook contesta 200 y el procesador la ingiere detrás de la fusión.</summary>
    private static async Task PostAndDrainDuringTheMergeAsync(Merge m, string wamid)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // Calentamiento del host: sin él la primera ingesta tardaría más que la cola y la espera sería por el arranque en frío.
        await PostAndDrainAsync(m.F, Inbound(WarmUpWaId, "wamid.warmup", now - 120));
        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(m.F.Webhook, Inbound(WaId, wamid, now - 60))).StatusCode);
        await RaceAsync(m, () => DrainDeliveriesAsync(m.F.Factory));
    }

    /// <summary>El contacto es nuevo para Mensajería: el cliente se resuelve afuera por su teléfono, el del fusionado, antes del candado.</summary>
    [Fact]
    public async Task AnInboundFromANewContactDuringTheMergeLandsOnTheSurvivor()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);

        await PostAndDrainDuringTheMergeAsync(m, "wamid.race");

        await AssertStoredOnTheSurvivorAsync(m, "wamid.race");
    }

    /// <summary>La conversación ya era del fusionado y la fusión la mueve antes de que la ingesta escriba: no es un borrado ni un
    /// reintento, el mensaje entra en la misma conversación, ya del que queda.</summary>
    [Fact]
    public async Task AnInboundDuringTheMergeOfItsConversationCustomerIsStoredWithoutARetry()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        var conversationId = await SeedBsuidConversationAsync(
            m.F.Factory, m.F.ConnectionString, m.F.Tenant.TenantId, m.F.ConnectionId, MetaPayloads.UserIdFor(WaId), WaId);
        await ExecuteAsync(m.F.ConnectionString, "UPDATE messaging.conversations SET customer_id = @customerId WHERE id = @id",
            ("customerId", m.Merged), ("id", conversationId));

        await PostAndDrainDuringTheMergeAsync(m, "wamid.race");

        await AssertStoredOnTheSurvivorAsync(m, "wamid.race");
        Assert.Equal(conversationId, await ScalarAsync<Guid>(m.F.ConnectionString,
            "SELECT conversation_id FROM messaging.messages WHERE wamid = 'wamid.race'"));
    }

    /// <summary>Una conversación que una carrera vieja dejó en el fusionado: su próximo mensaje la pasa al que queda. Con BSUID y como fila
    /// vieja sin BSUID (la que adopta el teléfono).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnInboundOnAConversationLeftOnAMergedCustomerMovesItToTheSurvivor(bool withBsuid)
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        await MergeNowAsync(m);
        var conversationId = withBsuid
            ? await SeedBsuidConversationAsync(
                m.F.Factory, m.F.ConnectionString, m.F.Tenant.TenantId, m.F.ConnectionId, MetaPayloads.UserIdFor(WaId), WaId)
            : await SeedConversationAsync(m.F.Factory, m.F.Tenant.TenantId, m.F.ConnectionId, WaId);
        // Lo que dejaba la carrera de antes: la conversación apuntando al fusionado, que ya está fusionado.
        await ExecuteAsync(m.F.ConnectionString, "UPDATE messaging.conversations SET customer_id = @customerId WHERE id = @id",
            ("customerId", m.Merged), ("id", conversationId));

        await PostAndDrainAsync(m.F, Inbound(WaId, "wamid.left", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60));

        await AssertStoredOnTheSurvivorAsync(m, "wamid.left");
        Assert.Equal(conversationId, await ScalarAsync<Guid>(m.F.ConnectionString,
            "SELECT conversation_id FROM messaging.messages WHERE wamid = 'wamid.left'"));
    }

    /// <summary>Un eco de la app del negocio a un número sin conversación: el cliente se resuelve afuera por el teléfono, el del fusionado, y
    /// la conversación que crea el hilo de coexistencia es la del que queda.</summary>
    [Fact]
    public async Task ACoexistenceEchoDuringTheMergeLandsOnTheSurvivor()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await PostAndDrainAsync(m.F, MetaPayloads.SmbEchoes(PhoneNumberId, WarmUpWaId, "wamid.echo.warmup", "Hola", now - 120));
        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(
            m.F.Webhook, MetaPayloads.SmbEchoes(PhoneNumberId, WaId, "wamid.echo.race", "Respondido desde el celular", now - 60))).StatusCode);

        await RaceAsync(m, () => DrainDeliveriesAsync(m.F.Factory));

        await AssertStoredOnTheSurvivorAsync(m, "wamid.echo.race");
    }
}
