using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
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

    private sealed record Merge(Fixture F, Guid Survivor, Guid Merged, Guid Other, HttpClient Customers) : IDisposable
    {
        public void Dispose()
        {
            Customers.Dispose();
            F.Dispose();
        }
    }

    /// <summary>Un cliente que queda, uno que se fusiona (con el teléfono de <see cref="WaId"/>) y uno ajeno a la fusión.</summary>
    private static async Task<Merge> ArrangeMergeAsync(TestDatabase database)
    {
        var f = await ArrangeAsync(database);
        var customers = await CreateCustomersAsync(f.Factory, f.Tenant, ("ZIBA TIENDA", "301 222 3344"), ("LAURA GÓMEZ", "300 111 2233"), ("CONSTRUCTORA SAS", "302 333 4455"));
        var client = CreateClient(f.Factory, f.Tenant.OwnerUserId, f.Tenant.TenantId, MergePermissions);
        return new Merge(f, customers[0], customers[1], customers[2], client);
    }

    private static Task<Task<HttpResponseMessage>> SendMergeAsync(Merge m, Guid survivor, Guid merged) =>
        CustomerMergeRequest.SendAsync(m.Customers, m.F.Tenant.TenantId, survivor, merged);

    private static Task<Task<HttpResponseMessage>> SendMergeAsync(Merge m) => SendMergeAsync(m, m.Survivor, m.Merged);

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

    /// <summary>Pone en cola la fusión de <paramref name="merged"/> en <paramref name="survivor"/> y, detrás de ella, la escritura de Mensajería
    /// (<paramref name="write"/>); suelta el candado exclusivo de <paramref name="merged"/> y espera las dos. Devuelve la escritura, ya
    /// terminada.</summary>
    private static async Task<TTask> RaceCoreAsync<TTask>(Merge m, Guid survivor, Guid merged, Func<TTask> write)
        where TTask : Task
    {
        var (connection, transaction) = await HoldExclusiveAsync(m.F.ConnectionString, m.F.Tenant.TenantId, merged);
        await using var _c = connection;
        await using var _t = transaction;
        var key = CustomerReferenceLock.KeyFor(m.F.Tenant.TenantId, merged);

        var merge = await SendMergeAsync(m, survivor, merged);
        await AdvisoryLockQueue.WaitAsync(m.F.ConnectionString, key, 1, merge);
        var task = write();
        await AdvisoryLockQueue.WaitAsync(m.F.ConnectionString, key, 2, task);
        await transaction.CommitAsync(Ct);

        await AssertMergedAsync(merge);
        await task;
        return task;
    }

    private static async Task RaceAsync(Merge m, Func<Task> write) => await RaceCoreAsync(m, m.Survivor, m.Merged, write);

    private static async Task<T> RaceAsync<T>(Merge m, Func<Task<T>> write) => await await RaceCoreAsync(m, m.Survivor, m.Merged, write);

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

        await PostEchoAndDrainDuringTheMergeAsync(m, "wamid.echo.race");

        await AssertStoredOnTheSurvivorAsync(m, "wamid.echo.race");
    }

    /// <summary>El eco de la app del negocio que llega a mitad de la fusión: el webhook contesta 200 y el procesador lo ingiere detrás de ella.</summary>
    private static async Task PostEchoAndDrainDuringTheMergeAsync(Merge m, string wamid)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // Calentamiento del host: sin él la primera ingesta tardaría más que la cola y la espera sería por el arranque en frío.
        await PostAndDrainAsync(m.F, MetaPayloads.SmbEchoes(PhoneNumberId, WarmUpWaId, "wamid.echo.warmup", "Hola", now - 120));
        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(
            m.F.Webhook, MetaPayloads.SmbEchoes(PhoneNumberId, WaId, wamid, "Respondido desde el celular", now - 60))).StatusCode);

        await RaceAsync(m, () => DrainDeliveriesAsync(m.F.Factory));
    }

    /// <summary>La conversación ya era del fusionado y la fusión la mueve mientras el eco espera el candado (el dueño se leyó antes, y era el
    /// fusionado): no es un borrado ni un reintento, el mensaje entra en la misma conversación, ya del que queda.</summary>
    [Fact]
    public async Task ACoexistenceEchoDuringTheMergeOfItsConversationCustomerIsStoredWithoutARetry()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        var conversationId = await SeedConversationAsync(m.F.Factory, m.F.Tenant.TenantId, m.F.ConnectionId, WaId);
        await ExecuteAsync(m.F.ConnectionString, "UPDATE messaging.conversations SET customer_id = @customerId WHERE id = @id",
            ("customerId", m.Merged), ("id", conversationId));

        await PostEchoAndDrainDuringTheMergeAsync(m, "wamid.echo.race");

        await AssertStoredOnTheSurvivorAsync(m, "wamid.echo.race");
        Assert.Equal(conversationId, await ScalarAsync<Guid>(m.F.ConnectionString,
            "SELECT conversation_id FROM messaging.messages WHERE wamid = 'wamid.echo.race'"));
    }

    /// <summary>Una conversación que una carrera vieja dejó en el fusionado: el próximo eco de la app del negocio, sobre esa misma conversación,
    /// la pasa al que queda y el mensaje entra en ella.</summary>
    [Fact]
    public async Task ACoexistenceEchoOnAConversationLeftOnAMergedCustomerMovesItToTheSurvivor()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        await MergeNowAsync(m);
        var conversationId = await SeedConversationAsync(m.F.Factory, m.F.Tenant.TenantId, m.F.ConnectionId, WaId);
        // Lo que dejaba la carrera de antes: la conversación apuntando al fusionado, que ya está fusionado.
        await ExecuteAsync(m.F.ConnectionString, "UPDATE messaging.conversations SET customer_id = @customerId WHERE id = @id",
            ("customerId", m.Merged), ("id", conversationId));

        await PostAndDrainAsync(m.F, MetaPayloads.SmbEchoes(
            PhoneNumberId, WaId, "wamid.echo.left", "Respondido desde el celular", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60));

        await AssertStoredOnTheSurvivorAsync(m, "wamid.echo.left");
        Assert.Equal(conversationId, await ScalarAsync<Guid>(m.F.ConnectionString,
            "SELECT conversation_id FROM messaging.messages WHERE wamid = 'wamid.echo.left'"));
    }

    private static async Task<string> ConversationCustomerOfAsync(Merge m, Guid conversationId) =>
        (await ScalarAsync<Guid>(m.F.ConnectionString, "SELECT customer_id FROM messaging.conversations WHERE id = @id", ("id", conversationId))).ToString();

    /// <summary>El cliente de la conversación pasa a la fusión mientras el asesor lo elegía: la conversación queda con el que queda y el
    /// cambio responde 200, como cuando la fusión terminó antes de leer.</summary>
    [Fact]
    public async Task ChangingTheConversationCustomerToOneBeingMergedAttachesTheSurvivor()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        var conversationId = await SeedBsuidConversationAsync(
            m.F.Factory, m.F.ConnectionString, m.F.Tenant.TenantId, m.F.ConnectionId, MetaPayloads.UserIdFor(WaId), WaId);
        await ExecuteAsync(m.F.ConnectionString, "UPDATE messaging.conversations SET customer_id = @customerId WHERE id = @id",
            ("customerId", m.Other), ("id", conversationId));
        using var client = CreateClient(m.F.Factory, m.F.Tenant.OwnerUserId, m.F.Tenant.TenantId, ManagePermissions);
        var url = ConversationUrl(m.F.Tenant.TenantId, conversationId);
        var detail = await (await client.GetAsync(url, Ct)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>(Ct);
        var version = detail.GetProperty("version").GetInt64();

        using var response = await RaceAsync(m, () => SendAsync(client, HttpMethod.Put, $"{url}/customer", new { customerId = m.Merged }, $"\"{version}\""));

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(m.Survivor.ToString(), await ConversationCustomerOfAsync(m, conversationId));
    }

    /// <summary>El asesor vuelve a elegir al mismo cliente que la conversación ya tiene y lo fusionan mientras esperaba el candado: sigue
    /// siendo «el mismo cliente» (200 sin evento, sin auditoría ni versión nueva); la fusión ya movió la conversación al que queda.</summary>
    [Fact]
    public async Task ChoosingAgainTheConversationCustomerThatIsMergedMidwayRecordsNoChange()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        var conversationId = await SeedBsuidConversationAsync(
            m.F.Factory, m.F.ConnectionString, m.F.Tenant.TenantId, m.F.ConnectionId, MetaPayloads.UserIdFor(WaId), WaId);
        await ExecuteAsync(m.F.ConnectionString, "UPDATE messaging.conversations SET customer_id = @customerId WHERE id = @id",
            ("customerId", m.Merged), ("id", conversationId));
        using var client = CreateClient(m.F.Factory, m.F.Tenant.OwnerUserId, m.F.Tenant.TenantId, ManagePermissions);
        var url = ConversationUrl(m.F.Tenant.TenantId, conversationId);
        var detail = await (await client.GetAsync(url, Ct)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>(Ct);
        var version = detail.GetProperty("version").GetInt64();
        var storedVersion = await ScalarAsync<long>(m.F.ConnectionString, "SELECT version FROM messaging.conversations WHERE id = @id", ("id", conversationId));

        using var response = await RaceAsync(m, () => SendAsync(client, HttpMethod.Put, $"{url}/customer", new { customerId = m.Merged }, $"\"{version}\""));

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(m.Survivor.ToString(), await ConversationCustomerOfAsync(m, conversationId));
        Assert.Equal(0L, await CountAsync(m.F.ConnectionString,
            "SELECT count(*) FROM messaging.messages WHERE conversation_id = @id AND direction = 3", ("id", conversationId)));
        Assert.Equal(storedVersion, await ScalarAsync<long>(m.F.ConnectionString, "SELECT version FROM messaging.conversations WHERE id = @id", ("id", conversationId)));
    }

    private static async Task<Guid?> LinkAsync(Merge m, Guid conversationId, Guid customerId)
    {
        await using var scope = m.F.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IConversationRepository>().LinkCustomerAsync(
            m.F.Tenant.TenantId, conversationId, customerId, created: true, DateTimeOffset.UtcNow, Ct);
    }

    /// <summary>El bot vincula a una conversación sin cliente al cliente que acaba de crear o encontrar, y lo fusionan en medio: devuelve y
    /// guarda al que queda, y el evento del hilo es un vínculo (no una creación: el que queda no lo creó este bot).</summary>
    [Fact]
    public async Task LinkingAConversationToACustomerBeingMergedLinksTheSurvivor()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        var conversationId = await SeedBsuidConversationAsync(
            m.F.Factory, m.F.ConnectionString, m.F.Tenant.TenantId, m.F.ConnectionId, MetaPayloads.UserIdFor(WaId), WaId);

        var linked = await RaceAsync(m, () => LinkAsync(m, conversationId, m.Merged));

        Assert.Equal(m.Survivor, linked);
        Assert.Equal(m.Survivor.ToString(), await ConversationCustomerOfAsync(m, conversationId));
        Assert.Equal(m.Survivor.ToString() + "|CustomerLinked", await ScalarAsync<string>(m.F.ConnectionString,
            """
            SELECT (details ->> 'customerId') || '|' || (details ->> 'type') FROM messaging.messages
             WHERE conversation_id = @id AND direction = 3
            """, ("id", conversationId)));
    }

    /// <summary>El envío de la cotización abre por teléfono con el cliente de la cotización, y lo fusionan en medio.</summary>
    [Fact]
    public async Task OpeningByPhoneForACustomerBeingMergedAttachesTheSurvivor()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);

        var opened = await RaceAsync(m, async () =>
        {
            await using var scope = m.F.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IConversationOpener>().OpenByPhoneAsync(
                m.F.Tenant.TenantId, m.F.ConnectionId, WaId, m.Merged, "Laura", DateTimeOffset.UtcNow, Ct);
        });

        Assert.True(opened.Created);
        Assert.Equal(m.Survivor.ToString(), await ConversationCustomerOfAsync(m, opened.ConversationId));
        Assert.Equal(0L, await CountAsync(m.F.ConnectionString,
            "SELECT count(*) FROM messaging.conversations WHERE customer_id = @id", ("id", m.Merged)));
    }

    /// <summary>El que queda también se fusiona mientras la escritura espera su candado: <c>Merged</c> ya estaba fusionado en <c>Survivor</c>, y
    /// la fusión real de <c>Survivor</c> en <c>Other</c> queda en cola detrás del exclusivo de <c>Survivor</c>. Quien abre por teléfono sigue los dos
    /// saltos y adjunta al último, <c>Other</c>.</summary>
    [Fact]
    public async Task OpeningByPhoneForACustomerWhoseSurvivorIsMergedMidwayAttachesTheLastSurvivor()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        await MergeNowAsync(m);

        var opened = await await RaceCoreAsync(m, survivor: m.Other, merged: m.Survivor, async () =>
        {
            await using var scope = m.F.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IConversationOpener>().OpenByPhoneAsync(
                m.F.Tenant.TenantId, m.F.ConnectionId, WaId, m.Merged, "Laura", DateTimeOffset.UtcNow, Ct);
        });

        Assert.True(opened.Created);
        Assert.Equal(m.Other.ToString(), await ConversationCustomerOfAsync(m, opened.ConversationId));
        Assert.Equal(0L, await CountAsync(m.F.ConnectionString,
            "SELECT count(*) FROM messaging.conversations WHERE customer_id = ANY(@ids)", ("ids", new[] { m.Merged, m.Survivor })));
    }

    /// <summary>El abridor de conversaciones (el de las campañas y de «iniciar conversación») con un cliente que se fusiona mientras espera el
    /// candado: el <c>INSERT</c> lleva al que queda.</summary>
    [Fact]
    public async Task OpeningAConversationForACustomerBeingMergedAttachesTheSurvivor()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        var contact = new MessagingCustomerContact(m.Merged, "Laura", $"+{WaId}", null, IsActive: true, MarketingOptOut: false);

        var opened = await RaceAsync(m, async () =>
        {
            await using var scope = m.F.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IConversationOpener>().OpenAsync(
                m.F.Tenant.TenantId, m.F.ConnectionId, contact, null, null, DateTimeOffset.UtcNow, Ct);
        });

        Assert.True(opened.Created);
        Assert.Equal(m.Survivor.ToString(), await ConversationCustomerOfAsync(m, opened.ConversationId));
        Assert.Equal(0L, await CountAsync(m.F.ConnectionString,
            "SELECT count(*) FROM messaging.conversations WHERE customer_id = @id", ("id", m.Merged)));
    }

    /// <summary>Un destinatario pendiente del fusionado en una campaña de la categoría dada, sembrado antes de que la fusión termine.</summary>
    private static async Task<Guid> SeedPendingRecipientAsync(Merge m, string category)
    {
        var campaignId = await LaunchCampaignAsync(m.F, m.Merged, category);
        var recipientId = Guid.CreateVersion7();
        await ExecuteAsync(m.F.ConnectionString,
            """
            INSERT INTO messaging.campaign_recipients (id, campaign_id, tenant_id, customer_id, customer_name, wa_id, status, attempts, next_attempt_at)
            VALUES (@id, @campaign, @tenant, @customer, 'Laura', @wa, 'Pending', 0, now() - interval '1 hour')
            """,
            ("id", recipientId), ("campaign", campaignId), ("tenant", m.F.Tenant.TenantId), ("customer", m.Merged), ("wa", WaId));
        return recipientId;
    }

    /// <summary>Sin carrera, con una plantilla de MARKETING: el destinatario conserva a propósito el id del fusionado (el historial de la
    /// campaña), pero el despacho lo descarta como inactivo antes de abrirle nada; no queda conversación del fusionado ni sale nada a Meta.</summary>
    [Fact]
    public async Task ACampaignRecipientMergedBeforeItsTurnIsSkippedAsInactive()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        var recipientId = await SeedPendingRecipientAsync(m, "MARKETING");
        await MergeNowAsync(m);

        await DrainCampaignsAsync(m.F.Factory);

        Assert.Equal("Skipped|inactive|" + m.Merged, await ScalarAsync<string>(m.F.ConnectionString,
            "SELECT status || '|' || coalesce(failure_code, '') || '|' || customer_id FROM messaging.campaign_recipients WHERE id = @id", ("id", recipientId)));
        Assert.Equal(0L, await CountAsync(m.F.ConnectionString, "SELECT count(*) FROM messaging.conversations"));
        Assert.DoesNotContain(m.F.Factory.MetaHandler.Requests, request => request.Uri!.AbsolutePath.EndsWith("/messages", StringComparison.Ordinal));
    }

    /// <summary>Sin carrera, con una plantilla de UTILITY (que no se salta por inactivo): el destinatario pendiente conserva el id del
    /// fusionado y llega al abridor, que abre la conversación del que queda; no queda ninguna del fusionado.</summary>
    [Fact]
    public async Task AUtilityCampaignRecipientMergedBeforeItsTurnOpensOnTheSurvivor()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        var recipientId = await SeedPendingRecipientAsync(m, "UTILITY");
        m.F.Factory.MetaHandler.Respond("/111/messages", HttpStatusCode.OK, """{"messaging_product":"whatsapp","messages":[{"id":"wamid.utility.1"}]}""");
        await MergeNowAsync(m);

        await DrainCampaignsAsync(m.F.Factory);

        Assert.Equal("Sent|" + m.Merged, await ScalarAsync<string>(m.F.ConnectionString,
            "SELECT status || '|' || customer_id FROM messaging.campaign_recipients WHERE id = @id", ("id", recipientId)));
        Assert.Equal(m.Survivor, await ScalarAsync<Guid>(m.F.ConnectionString,
            """
            SELECT c.customer_id FROM messaging.campaign_recipients r JOIN messaging.conversations c ON c.id = r.conversation_id
             WHERE r.id = @id
            """, ("id", recipientId)));
        Assert.Equal(0L, await CountAsync(m.F.ConnectionString,
            "SELECT count(*) FROM messaging.conversations WHERE customer_id = @id", ("id", m.Merged)));
    }

    /// <summary>Con una plantilla de UTILITY y la fusión en vuelo: el despacho ya reclamó al destinatario (activo, con el id del fusionado) y
    /// espera el candado dentro del abridor cuando la fusión confirma. Sale <c>Sent</c> conservando el id del fusionado en el destinatario, la
    /// conversación es del que queda y no queda ninguna del fusionado.</summary>
    [Fact]
    public async Task AUtilityCampaignRecipientMergedWhileOpeningOpensOnTheSurvivor()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        var recipientId = await SeedPendingRecipientAsync(m, "UTILITY");
        m.F.Factory.MetaHandler.Respond("/111/messages", HttpStatusCode.OK, """{"messaging_product":"whatsapp","messages":[{"id":"wamid.utility.live"}]}""");

        await RaceAsync(m, () => DrainCampaignsAsync(m.F.Factory));

        Assert.Equal("Sent|" + m.Merged, await ScalarAsync<string>(m.F.ConnectionString,
            "SELECT status || '|' || customer_id FROM messaging.campaign_recipients WHERE id = @id", ("id", recipientId)));
        Assert.Equal(m.Survivor, await ScalarAsync<Guid>(m.F.ConnectionString,
            """
            SELECT c.customer_id FROM messaging.campaign_recipients r JOIN messaging.conversations c ON c.id = r.conversation_id
             WHERE r.id = @id
            """, ("id", recipientId)));
        Assert.Equal(0L, await CountAsync(m.F.ConnectionString,
            "SELECT count(*) FROM messaging.conversations WHERE customer_id = @id", ("id", m.Merged)));
    }

    /// <summary>El reintento de un destinatario que ya tiene su mensaje y su conversación (la del fusionado) es el único candado que
    /// <c>CampaignDispatchStore</c> toma por su cuenta: la fusión confirma mientras espera, y el reintento sigue con el que queda. Sale
    /// <c>Sent</c> con el mismo mensaje y la misma conversación, ya del que queda, y un solo envío a Meta.</summary>
    [Fact]
    public async Task ARetriedCampaignRecipientMergedMidwayIsSentInTheSameConversation()
    {
        await using var lease = await RentAsync();
        using var m = await ArrangeMergeAsync(lease.Database);
        var (recipientId, conversationId, messageId) = await SeedRetriedRecipientAsync(m.F, m.Merged);
        m.F.Factory.MetaHandler.Respond("/111/messages", HttpStatusCode.OK, """{"messaging_product":"whatsapp","messages":[{"id":"wamid.retry.live"}]}""");

        await RaceAsync(m, () => DrainCampaignsAsync(m.F.Factory));

        Assert.Equal($"Sent|{messageId}|{conversationId}", await ScalarAsync<string>(m.F.ConnectionString,
            "SELECT status || '|' || message_id || '|' || conversation_id FROM messaging.campaign_recipients WHERE id = @id", ("id", recipientId)));
        Assert.Equal(m.Survivor.ToString(), await ConversationCustomerOfAsync(m, conversationId));
        Assert.Equal(0L, await CountAsync(m.F.ConnectionString,
            "SELECT count(*) FROM messaging.conversations WHERE customer_id = @id", ("id", m.Merged)));
        Assert.Single(m.F.Factory.MetaHandler.Requests, request => request.Uri!.AbsolutePath.EndsWith("/messages", StringComparison.Ordinal));
    }
}
