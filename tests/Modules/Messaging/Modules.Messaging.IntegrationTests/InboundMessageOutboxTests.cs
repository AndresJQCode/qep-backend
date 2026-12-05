using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using Modules.Messaging.Infrastructure.Persistence;
using Modules.Messaging.Infrastructure.Webhook;
using Npgsql;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-12-04 (push de mensaje entrante) §2.1 y §4.2: la ingesta en vivo de un entrante del cliente escribe
/// <c>messaging.message.received.v1</c> en <c>platform.outbox_messages</c>, en la misma transacción que el mensaje, sólo con ids y banderas.
/// Ni el eco, ni el historial de coexistencia, ni un reenvío de Meta lo escriben.</summary>
public sealed class InboundMessageOutboxTests
{
    private const string WaId = "573001234567";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(QepApiFactory Factory, string ConnectionString, RegisteredTenant Tenant, Guid ConnectionId, HttpClient Anonymous);

    private static async Task<Fixture> ArrangeAsync(TestDatabase database, QepApiFactory? factory = null)
    {
        var connectionString = database.GetConnectionString();
        factory ??= FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Ventas", "111", "222");
        return new Fixture(factory, connectionString, tenant, connectionId, factory.CreateClient());
    }

    private static long At(int second) => DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600 + second;

    private static async Task PostAsync(Fixture f, string json)
    {
        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(f.Anonymous, json)).StatusCode);
        await DrainDeliveriesAsync(f.Factory);
    }

    private static Task<long> ReceivedEventsAsync(string connectionString) =>
        CountAsync(connectionString, "SELECT count(*) FROM platform.outbox_messages WHERE event_name = @name",
            ("name", MessagingIntegrationEvents.InboundMessageReceived));

    /// <summary>El payload del evento del mensaje con <paramref name="wamid"/>, como lo guardó la base.</summary>
    private static Task<string> PayloadOfAsync(string connectionString, string wamid) =>
        ScalarAsync<string>(
            connectionString,
            """
            SELECT outbox.payload::text
              FROM platform.outbox_messages AS outbox
              JOIN messaging.messages AS message ON message.id = (outbox.payload->>'messageId')::uuid
             WHERE outbox.event_name = @name AND message.wamid = @wamid
            """,
            ("name", MessagingIntegrationEvents.InboundMessageReceived), ("wamid", wamid));

    /// <summary>El asesor que viaja en el evento del mensaje con <paramref name="wamid"/>; vacío si viaja <c>null</c>.</summary>
    private static async Task<string> AssigneeOfAsync(string connectionString, string wamid)
    {
        using var payload = JsonDocument.Parse(await PayloadOfAsync(connectionString, wamid));
        var assignee = payload.RootElement.GetProperty("assignedMemberId");
        return assignee.ValueKind == JsonValueKind.Null ? string.Empty : assignee.GetGuid().ToString();
    }

    private static async Task<bool> QueuedOfAsync(string connectionString, string wamid)
    {
        using var payload = JsonDocument.Parse(await PayloadOfAsync(connectionString, wamid));
        return payload.RootElement.GetProperty("automationQueued").GetBoolean();
    }

    /// <summary>La ingesta llamada directo, como hace el procesador de webhooks, sobre una conversación que ya existe.</summary>
    private static async Task<IngestedInbound?> IngestAsync(
        WebApplicationFactory<Program> host, Fixture f, string wamid, int second, bool enqueueAutomation, string waId = WaId)
    {
        using var scope = host.Services.CreateScope();
        return await InboundIngestion.IngestAsync(
            scope.ServiceProvider.GetRequiredService<MessagingDbContext>(), f.Tenant.TenantId, f.ConnectionId,
            new InboundMessage(wamid, MetaPayloads.UserIdFor(waId), waId, "Laura", null, null, DateTimeOffset.FromUnixTimeSeconds(At(second)),
                MessageKind.Text, "hola", null, null, null, null),
            InboundContext.None, DateTimeOffset.UtcNow, enqueueAutomation, Ct);
    }

    [Fact]
    public async Task ANewInboundWritesOneReceivedEvent()
    {
        await using var lease = await RentAsync();
        var f = await ArrangeAsync(lease.Database);
        var sentAt = At(0);

        await PostAsync(f, MetaPayloads.InboundText("111", WaId, "w1", sentAt, "hola"));

        Assert.Equal(1L, await ReceivedEventsAsync(f.ConnectionString));
        var conversationId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT id FROM messaging.conversations");
        var messageId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT id FROM messaging.messages WHERE wamid = 'w1'");
        var json = await PayloadOfAsync(f.ConnectionString, "w1");
        TestContext.Current.TestOutputHelper?.WriteLine(json);
        using var payload = JsonDocument.Parse(json);
        var root = payload.RootElement;
        Assert.Equal(
            ["assignedMemberId", "automationQueued", "connectionId", "conversationId", "messageId", "occurredAt", "tenantId"],
            root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(f.Tenant.TenantId, root.GetProperty("tenantId").GetGuid());
        Assert.Equal(conversationId, root.GetProperty("conversationId").GetGuid());
        Assert.Equal(messageId, root.GetProperty("messageId").GetGuid());
        Assert.Equal(f.ConnectionId, root.GetProperty("connectionId").GetGuid());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("assignedMemberId").ValueKind);
        Assert.False(root.GetProperty("automationQueued").GetBoolean());
        // occurredAt es la hora del mensaje (la de Meta); la fila del outbox lleva la hora de la escritura (MaxEventAge mira esa).
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(sentAt), root.GetProperty("occurredAt").GetDateTimeOffset());
        Assert.Equal(
            $"{conversationId:D}|True",
            await ScalarAsync<string>(
                f.ConnectionString,
                """
                SELECT correlation_id || '|' || CASE WHEN now() - occurred_at < interval '5 minutes' THEN 'True' ELSE 'False' END
                  FROM platform.outbox_messages WHERE event_name = @name
                """,
                ("name", MessagingIntegrationEvents.InboundMessageReceived)));
    }

    [Fact]
    public async Task ARedeliveredInboundWritesNoSecondEvent()
    {
        await using var lease = await RentAsync();
        var f = await ArrangeAsync(lease.Database);

        await PostAsync(f, MetaPayloads.InboundText("111", WaId, "w1", At(0), "hola"));
        await PostAsync(f, MetaPayloads.InboundText("111", WaId, "w1", At(1), "hola"));

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE wamid = 'w1'"));
        Assert.Equal(1L, await ReceivedEventsAsync(f.ConnectionString));
    }

    // Un is_echo de Instagram pasa por IngestEchoAsync: es un saliente del negocio, no avisa.
    [Fact]
    public async Task AnEchoWritesNoEvent()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        await SeedInstagramConnectionAsync(factory, tenant.TenantId, "Instagram Ventas", InstagramPayloads.DefaultAccountId);
        factory.MetaHandler.Respond($@"^/v24\.0/{InstagramPayloads.DefaultUserId}\?", HttpStatusCode.OK, """{"name":"Laura","username":"laura","id":"1234567890123456"}""");
        using var anonymous = factory.CreateClient();

        await PostInstagramWebhookAsync(anonymous, InstagramPayloads.Echo("e1", At(0), "Te escribo desde la app"));
        await DrainDeliveriesAsync(factory);

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.messages WHERE wamid = 'e1' AND direction = 2"));
        Assert.Equal(0L, await ReceivedEventsAsync(connectionString));
    }

    // Coexistencia: ni el historial importado ni el eco de la app de WhatsApp Business pasan por IngestOnceAsync.
    [Fact]
    public async Task HistoryImportWritesNoEvent()
    {
        await using var lease = await RentAsync();
        var f = await ArrangeAsync(lease.Database);

        await PostAsync(f, MetaPayloads.History("111", 0, 1, 50, (WaId, [("old1", "Buenas", At(-5000), false), ("old2", "Hola", At(-4000), true)])));
        await PostAsync(f, MetaPayloads.SmbEchoes("111", WaId, "echo1", "Desde el celular", At(10)));

        Assert.Equal(3L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE wamid IN ('old1', 'old2', 'echo1')"));
        Assert.Equal(0L, await ReceivedEventsAsync(f.ConnectionString));
    }

    [Fact]
    public async Task AnInstagramInboundWritesTheEvent()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedInstagramConnectionAsync(factory, tenant.TenantId, "Instagram Ventas", InstagramPayloads.DefaultAccountId);
        factory.MetaHandler.Respond($@"^/v24\.0/{InstagramPayloads.DefaultUserId}\?", HttpStatusCode.OK, """{"name":"Laura","username":"laura","id":"1234567890123456"}""");
        using var anonymous = factory.CreateClient();

        await PostInstagramWebhookAsync(anonymous, InstagramPayloads.Text("m1", At(0), "hola"));
        await DrainDeliveriesAsync(factory);

        Assert.Equal(1L, await ReceivedEventsAsync(connectionString));
        Assert.Equal(
            $"{tenant.TenantId}|{connectionId}",
            await ScalarAsync<string>(
                connectionString,
                "SELECT (payload->>'tenantId') || '|' || (payload->>'connectionId') FROM platform.outbox_messages WHERE event_name = @name",
                ("name", MessagingIntegrationEvents.InboundMessageReceived)));
    }

    // Owner, 2026-12-02: el entrante que reabre una resuelta suelta a su asesor. El evento lleva el asesor de después de esa sentencia.
    [Fact]
    public async Task TheEventCarriesTheAssigneeAfterAReopenReleasedIt()
    {
        await using var lease = await RentAsync();
        var f = await ArrangeAsync(lease.Database);
        var owner = await OwnerMembershipIdAsync(f.ConnectionString, f.Tenant);
        await PostAsync(f, MetaPayloads.InboundText("111", WaId, "w1", At(0), "hola"));
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET assigned_member_id = @m, assigned_at = now()", ("m", owner));

        await PostAsync(f, MetaPayloads.InboundText("111", WaId, "w2", At(10), "sigo acá"));
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET status = 'Resolved'");
        await PostAsync(f, MetaPayloads.InboundText("111", WaId, "w3", At(20), "otra vez yo"));

        Assert.Equal(string.Empty, await AssigneeOfAsync(f.ConnectionString, "w1"));
        Assert.Equal(owner.ToString(), await AssigneeOfAsync(f.ConnectionString, "w2"));
        Assert.Equal(string.Empty, await AssigneeOfAsync(f.ConnectionString, "w3"));
        Assert.Equal(string.Empty, await ScalarAsync<string>(f.ConnectionString, "SELECT coalesce(assigned_member_id::text, '') FROM messaging.conversations"));
    }

    // automationQueued = esta transacción insertó en messaging.automation_inbox. Las llamadas directas encolan como el webhook con
    // Messaging:Automation:Enqueue prendido, sin sacar la prueba del pool.
    [Fact]
    public async Task TheEventSaysWhetherTheBotTookIt()
    {
        await using var lease = await RentAsync();
        var f = await ArrangeAsync(lease.Database);
        await PostAsync(f, MetaPayloads.InboundText("111", WaId, "w1", At(0), "hola"));
        await ExecuteAsync(
            f.ConnectionString,
            "INSERT INTO messaging.connection_bots (connection_id, tenant_id, bot_kind, bot_id, bot_name, reserved_at) VALUES (@c, @t, @k, gen_random_uuid(), 'Bot', now())",
            ("c", f.ConnectionId), ("t", f.Tenant.TenantId), ("k", (short)BotKind.Chatbot));

        await IngestAsync(f.Factory, f, "w2", 10, enqueueAutomation: true);
        var owner = await OwnerMembershipIdAsync(f.ConnectionString, f.Tenant);
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET assigned_member_id = @m, assigned_at = now()", ("m", owner));
        await IngestAsync(f.Factory, f, "w3", 20, enqueueAutomation: true);

        Assert.False(await QueuedOfAsync(f.ConnectionString, "w1"));
        Assert.True(await QueuedOfAsync(f.ConnectionString, "w2"));
        Assert.False(await QueuedOfAsync(f.ConnectionString, "w3"));
        Assert.Equal(
            "w2",
            await ScalarAsync<string>(
                f.ConnectionString,
                "SELECT string_agg(message.wamid, ',') FROM messaging.automation_inbox AS inbox JOIN messaging.messages AS message ON message.id = inbox.message_id"));
    }

    [Fact]
    public async Task TheEventNeverCarriesTheText()
    {
        await using var lease = await RentAsync();
        var f = await ArrangeAsync(lease.Database);

        await PostAsync(f, MetaPayloads.InboundText("111", WaId, "w1", At(0), "texto-secreto-del-cliente", profileName: "Nombre Privado"));
        await PostAsync(f, MetaPayloads.InboundMedia("111", WaId, "w2", At(10), "image", "media-1", "image/jpeg", caption: "leyenda-secreta"));

        Assert.Equal(2L, await ReceivedEventsAsync(f.ConnectionString));
        foreach (var wamid in new[] { "w1", "w2" })
        {
            var payload = await PayloadOfAsync(f.ConnectionString, wamid);
            Assert.DoesNotContain("texto-secreto", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("leyenda-secreta", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("Nombre Privado", payload, StringComparison.Ordinal);
            Assert.DoesNotContain(WaId, payload, StringComparison.Ordinal);
        }
    }

    // Host propio, fuera del pool: la prueba crea un trigger y una función (DDL), y la limpieza del pool no deshace DDL.
    [Fact]
    public async Task ARolledBackIngestionWritesNoEvent()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var f = await ArrangeAsync(database, factory);
        await PostAsync(f, MetaPayloads.InboundText("111", WaId, "w1", At(0), "hola"));
        Assert.Equal(1L, await ReceivedEventsAsync(f.ConnectionString));

        // CustomerVanishedException: la conversación nace sin cliente (la de antes «se borró») y la ingesta se deshace entera.
        await Assert.ThrowsAsync<CustomerVanishedException>(() => IngestAsync(factory, f, "v1", 5, enqueueAutomation: false, waId: "573009998888"));

        // Una falla al confirmar, después de escribir el evento: un trigger diferido rechaza el mensaje en el COMMIT.
        await ExecuteAsync(
            f.ConnectionString,
            """
            CREATE FUNCTION messaging.reject_boom() RETURNS trigger AS $$
            BEGIN
                IF NEW.wamid = 'boom' THEN
                    RAISE EXCEPTION 'forced failure at commit';
                END IF;
                RETURN NULL;
            END $$ LANGUAGE plpgsql;
            CREATE CONSTRAINT TRIGGER reject_boom AFTER INSERT ON messaging.messages
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION messaging.reject_boom();
            """);
        await Assert.ThrowsAsync<PostgresException>(() => IngestAsync(factory, f, "boom", 10, enqueueAutomation: false));

        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE wamid IN ('v1', 'boom')"));
        Assert.Equal(1L, await ReceivedEventsAsync(f.ConnectionString));
    }
}
