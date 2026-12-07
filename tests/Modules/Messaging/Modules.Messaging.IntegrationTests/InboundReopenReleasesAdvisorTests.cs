using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Domain;
using Modules.Messaging.Infrastructure.Persistence;
using Modules.Messaging.Infrastructure.Webhook;
using Npgsql;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Owner, 2026-12-02 (D-14 corregida del spec 2026-10-26): una conversación resuelta que un entrante en vivo reabre queda sin
/// asesor, y ese mismo mensaje se encola para el bot de la conexión. Lo que no cambia: una abierta con asesor, reabrir a mano, y un eco o
/// el historial importado, que no reabren.</summary>
// Host propio en toda la clase, fuera del pool: corre con Messaging:Automation:Enqueue prendido.
public sealed class InboundReopenReleasesAdvisorTests
{
    private const string WaId = "573001234567";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(
        QepApiFactory Factory, string ConnectionString, RegisteredTenant Tenant, Guid ConnectionId, HttpClient Anonymous, HttpClient Client) : IDisposable
    {
        public void Dispose()
        {
            Anonymous.Dispose();
            Client.Dispose();
            Factory.Dispose();
        }
    }

    /// <summary>Un bot ocupa la conexión y un entrante (<c>w1</c>) ya creó la conversación.</summary>
    private static async Task<Fixture> ArrangeAsync(TestDatabase database)
    {
        var connectionString = database.GetConnectionString();
        var factory = new QepApiFactory(connectionString, true);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Ventas", "111", "222");
        await OccupyAsync(connectionString, tenant.TenantId, connectionId, BotKind.Chatbot);
        var f = new Fixture(
            factory, connectionString, tenant, connectionId, factory.CreateClient(),
            CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions));
        await PostAsync(f, Text("w1", 0));
        return f;
    }

    private static Task<int> OccupyAsync(string connectionString, Guid tenantId, Guid connectionId, BotKind kind) =>
        ExecuteAsync(
            connectionString,
            "INSERT INTO messaging.connection_bots (connection_id, tenant_id, bot_kind, bot_id, bot_name, reserved_at) VALUES (@c, @t, @k, gen_random_uuid(), 'Bot', now())",
            ("c", connectionId), ("t", tenantId), ("k", (short)kind));

    private static long At(int second) => DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600 + second;

    private static string Text(string wamid, int second) => MetaPayloads.InboundText("111", WaId, wamid, At(second), "hola");

    private static async Task PostAsync(Fixture f, string json)
    {
        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(f.Anonymous, json)).StatusCode);
        await DrainDeliveriesAsync(f.Factory);
    }

    private static async Task ActAsync(Fixture f, string action)
    {
        var id = await ScalarAsync<Guid>(f.ConnectionString, "SELECT id FROM messaging.conversations");
        var version = await ScalarAsync<long>(f.ConnectionString, "SELECT version FROM messaging.conversations");
        var response = await SendAsync(f.Client, HttpMethod.Post, $"{ConversationUrl(f.Tenant.TenantId, id)}/{action}", ifMatch: $"\"{version}\"");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Estado, asesor y si <c>assigned_at</c> está vacío.</summary>
    private static Task<string> StateAsync(string connectionString) =>
        ScalarAsync<string>(connectionString,
            "SELECT status || '|' || coalesce(assigned_member_id::text, '') || '|' || (assigned_at IS NULL)::text FROM messaging.conversations");

    private static Task<string> EnqueuedAsync(string connectionString) =>
        ScalarAsync<string>(connectionString,
            """
            SELECT coalesce(string_agg(message.wamid || ':' || inbox.opened::text, ',' ORDER BY message.wamid), '')
              FROM messaging.automation_inbox AS inbox JOIN messaging.messages AS message ON message.id = inbox.message_id
            """);

    /// <summary>Los eventos sin actor que deja una reapertura por un entrante, en el orden del hilo.</summary>
    private static Task<string> ReopenEventsAsync(string connectionString) =>
        ScalarAsync<string>(connectionString,
            """
            SELECT coalesce(string_agg((details->>'type') || ':' || coalesce(details->>'previous', ''), ',' ORDER BY occurred_at), '')
              FROM messaging.messages
             WHERE direction = 3 AND details->>'type' IN ('Reopened', 'Released') AND details->>'actor' IS NULL
            """);

    [Fact]
    public async Task AnInboundThatReopensReleasesTheAdvisorAndIsEnqueuedOnce()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var owner = await OwnerMembershipIdAsync(f.ConnectionString, f.Tenant);
        await ActAsync(f, "take");
        await ActAsync(f, "resolve");
        Assert.Equal($"Resolved|{owner}|false", await StateAsync(f.ConnectionString));

        await PostAsync(f, Text("w2", 10));

        Assert.Equal("Open||true", await StateAsync(f.ConnectionString));
        Assert.Equal("w1:true,w2:true", await EnqueuedAsync(f.ConnectionString));
        Assert.Equal($"Reopened:,Released:{owner}", await ReopenEventsAsync(f.ConnectionString));
        // Los dos eventos van antes del mensaje que los causó, cada uno con su propia hora.
        Assert.Equal(2L, await CountAsync(f.ConnectionString,
            """
            SELECT count(DISTINCT event.occurred_at) FROM messaging.messages AS event
              JOIN messaging.messages AS cause ON cause.wamid = 'w2' AND event.occurred_at < cause.occurred_at
             WHERE event.details->>'type' IN ('Reopened', 'Released')
            """));
        // El hilo se lee con el evento sin actor.
        var id = await ScalarAsync<Guid>(f.ConnectionString, "SELECT id FROM messaging.conversations");
        var thread = await SendAsync(f.Client, HttpMethod.Get, $"{ConversationUrl(f.Tenant.TenantId, id)}/messages");
        Assert.Equal(HttpStatusCode.OK, thread.StatusCode);
        Assert.Contains("\"Released\"", await thread.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // Meta reenvía el mismo mensaje en otra entrega, con la conversación tomada y resuelta otra vez: no reabre, no libera ni encola.
        await ActAsync(f, "take");
        await ActAsync(f, "resolve");
        await PostAsync(f, Text("w2", 11));

        Assert.Equal($"Resolved|{owner}|false", await StateAsync(f.ConnectionString));
        Assert.Equal("w1:true,w2:true", await EnqueuedAsync(f.ConnectionString));
        Assert.Equal($"Reopened:,Released:{owner}", await ReopenEventsAsync(f.ConnectionString));
    }

    [Fact]
    public async Task AReopenedConversationWithoutAnAdvisorLeavesNoReleasedEvent()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        await ActAsync(f, "resolve");

        await PostAsync(f, Text("w2", 10));

        Assert.Equal("Open||true", await StateAsync(f.ConnectionString));
        Assert.Equal("Reopened:", await ReopenEventsAsync(f.ConnectionString));
    }

    [Fact]
    public async Task AnOpenConversationKeepsItsAdvisorAndStaysWithoutTheBot()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var owner = await OwnerMembershipIdAsync(f.ConnectionString, f.Tenant);
        await ActAsync(f, "take");

        await PostAsync(f, Text("w2", 10));

        Assert.Equal($"Open|{owner}|false", await StateAsync(f.ConnectionString));
        Assert.Equal("w1:true", await EnqueuedAsync(f.ConnectionString));
        Assert.Equal(string.Empty, await ReopenEventsAsync(f.ConnectionString));
    }

    [Fact]
    public async Task ReopeningByHandKeepsTheAdvisorAndTheNextInboundToo()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var owner = await OwnerMembershipIdAsync(f.ConnectionString, f.Tenant);
        await ActAsync(f, "take");
        await ActAsync(f, "resolve");

        await ActAsync(f, "reopen");
        Assert.Equal($"Open|{owner}|false", await StateAsync(f.ConnectionString));
        await PostAsync(f, Text("w2", 10));

        Assert.Equal($"Open|{owner}|false", await StateAsync(f.ConnectionString));
        Assert.Equal("w1:true", await EnqueuedAsync(f.ConnectionString));
        Assert.Equal(string.Empty, await ReopenEventsAsync(f.ConnectionString));
    }

    // Las dos ingestas insertan su mensaje y esperan la fila de la conversación: la segunda tiene que ver lo que dejó la primera, no la foto
    // con la que empezó su sentencia. Misma hora de Meta, para que ninguna llegue fuera de orden (esa no se encola).
    [Fact]
    public async Task TwoSimultaneousInboundsReleaseOnceAndBothAreEnqueued()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var owner = await OwnerMembershipIdAsync(f.ConnectionString, f.Tenant);
        await ActAsync(f, "take");
        await ActAsync(f, "resolve");
        var at = DateTimeOffset.FromUnixTimeSeconds(At(10));
        await using var blocker = new NpgsqlConnection(f.ConnectionString);
        await blocker.OpenAsync(Ct);
        await using var transaction = await blocker.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand("SELECT id FROM messaging.conversations FOR NO KEY UPDATE", blocker, transaction))
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }

        var ingestions = new[] { IngestAsync(f, "w2", at), IngestAsync(f, "w3", at) };
        var waiting = 0L;
        for (var attempt = 0; attempt < 100 && waiting < 2; attempt++)
        {
            await Task.Delay(100, Ct);
            waiting = await CountAsync(f.ConnectionString,
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'");
        }

        await transaction.CommitAsync(Ct);
        var ingested = await Task.WhenAll(ingestions);

        Assert.Equal(2L, waiting);
        Assert.All(ingested, result => Assert.Null(result!.AssignedMemberId));
        Assert.Single(ingested, result => result!.Opened);
        Assert.Equal("Open||true", await StateAsync(f.ConnectionString));
        Assert.Equal($"Reopened:,Released:{owner}", await ReopenEventsAsync(f.ConnectionString));
        Assert.Equal(3L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.automation_inbox WHERE kind = 'Engine'"));
    }

    private static async Task<IngestedInbound?> IngestAsync(Fixture f, string wamid, DateTimeOffset at)
    {
        using var scope = f.Factory.Services.CreateScope();
        return await InboundIngestion.IngestAsync(
            scope.ServiceProvider.GetRequiredService<MessagingDbContext>(), f.Tenant.TenantId, f.ConnectionId,
            new InboundMessage(wamid, MetaPayloads.UserIdFor(WaId), WaId, "Laura", null, null, at, MessageKind.Text, "hola", null, null, null, null),
            InboundContext.None, DateTimeOffset.UtcNow, enqueueAutomation: true, Ct);
    }

    // Un entrante que el bot no lee (acá una ubicación y una reacción) también reabre y también suelta al asesor: si lo conservara, el
    // siguiente texto del cliente encontraría una abierta con asesor y el bot no volvería a entrar. La reacción no se encola porque
    // reabre una resuelta: el asistente no estaba atendiendo y una reacción nunca arranca un flujo (owner, 2026-12-05).
    [Theory]
    [InlineData("location", 0L)]
    [InlineData("reaction", 1L)]
    public async Task AnInboundTheBotDoesNotReadAlsoReleasesAndTheNextTextIsEnqueued(string type, long reactions)
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        await ActAsync(f, "take");
        await ActAsync(f, "resolve");
        var value = MetaPayloads.LocationValue("111", WaId, "w2", At(10), 4.6, -74.1);
        if (type == "reaction")
        {
            value = value.Replace(
                "\"type\":\"location\"", "\"type\":\"reaction\",\"reaction\":{\"message_id\":\"w1\",\"emoji\":\"x\"}", StringComparison.Ordinal);
        }

        await PostAsync(f, MetaPayloads.Change("messages", value));

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE wamid = 'w2'"));
        Assert.Equal(reactions, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE wamid = 'w2' AND kind = 9"));
        Assert.Equal("Open||true", await StateAsync(f.ConnectionString));
        Assert.Equal("w1:true", await EnqueuedAsync(f.ConnectionString));

        await PostAsync(f, Text("w3", 20));

        Assert.Equal("w1:true,w3:false", await EnqueuedAsync(f.ConnectionString));
    }

    // El historial importado y el eco de la app no pasan por la reapertura de un entrante: ni reabren ni sueltan.
    [Fact]
    public async Task ImportedHistoryAndAppEchoesNeitherReopenNorRelease()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var owner = await OwnerMembershipIdAsync(f.ConnectionString, f.Tenant);
        await ActAsync(f, "take");
        await ActAsync(f, "resolve");

        await PostAsync(f, MetaPayloads.SmbEchoes("111", WaId, "echo1", "Desde el celular", At(10)));
        await PostAsync(f, MetaPayloads.History("111", 0, 1, 50, (WaId, [("old1", "Buenas", At(-5000), false)])));

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE wamid = 'echo1'"));
        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE wamid = 'old1'"));
        Assert.Equal($"Resolved|{owner}|false", await StateAsync(f.ConnectionString));
        Assert.Equal(string.Empty, await ReopenEventsAsync(f.ConnectionString));
    }

    /// <summary>Instagram comparte la ingesta: un DM reabre sin asesor y se encola si el bot de la cuenta es un agente de IA (D-M6).</summary>
    [Fact]
    public async Task AnInstagramDmThatReopensReleasesTheAdvisorAndIsEnqueuedForTheAgent()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString, true);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedInstagramConnectionAsync(factory, tenant.TenantId, "Instagram Ventas", InstagramPayloads.DefaultAccountId);
        await OccupyAsync(connectionString, tenant.TenantId, connectionId, BotKind.Agent);
        factory.MetaHandler.Respond($@"^/v24\.0/{InstagramPayloads.DefaultUserId}\?", HttpStatusCode.OK, """{"name":"Laura","username":"laura","id":"1234567890123456"}""");
        using var anonymous = factory.CreateClient();
        await PostInstagramWebhookAsync(anonymous, InstagramPayloads.Text("m1", At(0), "hola"));
        await DrainDeliveriesAsync(factory);
        var owner = await OwnerMembershipIdAsync(connectionString, tenant);
        await ExecuteAsync(
            connectionString,
            "UPDATE messaging.conversations SET status = 'Resolved', assigned_member_id = @m, assigned_at = now() WHERE connection_id = @c",
            ("m", owner), ("c", connectionId));

        await PostInstagramWebhookAsync(anonymous, InstagramPayloads.Text("m2", At(10), "hola otra vez"));
        await DrainDeliveriesAsync(factory);

        Assert.Equal("Open||true", await StateAsync(connectionString));
        Assert.Equal("m1:true,m2:true", await EnqueuedAsync(connectionString));
        Assert.Equal($"Reopened:,Released:{owner}", await ReopenEventsAsync(connectionString));
    }
}
