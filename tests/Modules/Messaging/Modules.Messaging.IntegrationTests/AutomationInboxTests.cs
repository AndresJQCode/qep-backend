using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-10-21 D-M1 y D-M16: la ingesta deja una fila en <c>messaging.automation_inbox</c> en su misma transacción,
/// sólo con el flag prendido, sin asesor y con la automatización en None o Active; el puerto la reclama en orden por conversación,
/// con lease escalonado, y lee el entrante que el motor va a procesar.</summary>
public sealed class AutomationInboxTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(QepApiFactory Factory, WebApplicationFactory<Program> Host, string ConnectionString, RegisteredTenant Tenant, HttpClient Client);

    /// <param name="occupant">Spec 2026-10-29 §6.1: quién atiende la conexión en <c>connection_bots</c> (1 chatbot, 2 agente); sin ocupante
    /// la ingesta no encola.</param>
    private static async Task<Fixture> ArrangeAsync(TestDatabase database, bool enqueue = true, short? occupant = 1)
    {
        var connectionString = database.GetConnectionString();
        var factory = new QepApiFactory(connectionString, enqueue);
        // Un almacén y un Graph falsos para la copia de medios de ReadInboundReportsWhetherMediaIsStored.
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMessagingMediaStore>(new MemoryMediaStore())));
        var tenant = await RegisterTenantAsync(host);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedWhatsAppConnectionAsync(host, tenant.TenantId, "Ventas", "111", "222");
        if (occupant is { } kind)
        {
            await ExecuteAsync(
                connectionString,
                "INSERT INTO messaging.connection_bots (connection_id, tenant_id, bot_kind, bot_id, bot_name, reserved_at) VALUES (@c, @t, @k, gen_random_uuid(), 'Bot', now())",
                ("c", connectionId), ("t", tenant.TenantId), ("k", kind));
        }

        return new Fixture(factory, host, connectionString, tenant, host.CreateClient());
    }

    [Fact]
    public async Task WithoutAnOccupantTheInboundIsNotEnqueued()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database, occupant: null);

        await PostTextAsync(f, "wamid.no-bot");

        Assert.Equal(0, await InboxCountAsync(f));
    }

    [Fact]
    public async Task AnAgentOccupantRoutesTheRowToTheAgentAndTheChatbotEngineDoesNotClaimIt()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database, occupant: 2);

        await PostTextAsync(f, "wamid.agent");

        Assert.Equal(1, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.automation_inbox WHERE bot_kind = 2"));
        var later = DateTimeOffset.UtcNow.AddMinutes(5);
        Assert.Empty(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Chatbot, Ct)));
        Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Agent, Ct)));
    }

    private sealed class MemoryMediaStore : IMessagingMediaStore
    {
        private readonly Dictionary<string, byte[]> objects = new(StringComparer.Ordinal);

        public async Task UploadAsync(string key, Stream content, long contentLength, string contentType, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            objects[key] = buffer.ToArray();
        }

        public Task<MediaStreamDto?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(objects.TryGetValue(key, out var bytes) ? new MediaStreamDto(new MemoryStream(bytes), "image/jpeg", bytes.Length, null) : null);

        public Task DeleteAsync(string key, CancellationToken cancellationToken)
        {
            objects.Remove(key);
            return Task.CompletedTask;
        }

        public Task<Uri> CreateDownloadUrlAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken) =>
            Task.FromResult(new Uri($"https://r2.test/{key}?signed=1", UriKind.Absolute));
    }

    private static async Task PostAsync(Fixture f, string json)
    {
        await PostWebhookAsync(f.Client, json);
        await DrainDeliveriesAsync(f.Host);
    }

    private static Task PostTextAsync(Fixture f, string wamid, long timestamp = 0) =>
        PostAsync(f, MetaPayloads.InboundText("111", "573001234567", wamid, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600 + timestamp, "hola"));

    private static Task<long> InboxCountAsync(Fixture f) => CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.automation_inbox");

    private static async Task<T> WithInboxAsync<T>(Fixture f, Func<IAutomationInbox, Task<T>> action)
    {
        using var scope = f.Host.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<IAutomationInbox>());
    }

    [Fact]
    public async Task AnInboundToAnUnassignedConversationIsEnqueuedAsOpened()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        await PostTextAsync(f, "w1");

        Assert.Equal("true|0|false", await ScalarAsync<string>(f.ConnectionString,
            "SELECT opened::text || '|' || attempts || '|' || (processed_at IS NOT NULL)::text FROM messaging.automation_inbox"));
        Assert.Equal(1L, await InboxCountAsync(f));
    }

    [Fact]
    public async Task ASecondInboundIsEnqueuedAsNotOpened()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        await PostTextAsync(f, "w1");
        await PostTextAsync(f, "w2", 10);

        Assert.Equal("true,false", await ScalarAsync<string>(f.ConnectionString,
            "SELECT string_agg(opened::text, ',' ORDER BY created_at, message_id) FROM messaging.automation_inbox"));
    }

    [Fact]
    public async Task AReopeningInboundIsEnqueuedAsOpened()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET status = 'Resolved'");

        await PostTextAsync(f, "w2", 10);

        Assert.Equal("true,true", await ScalarAsync<string>(f.ConnectionString,
            "SELECT string_agg(opened::text, ',' ORDER BY created_at, message_id) FROM messaging.automation_inbox"));
    }

    [Fact]
    public async Task AnInboundToAnAssignedConversationIsNotEnqueued()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        var owner = await OwnerMembershipIdAsync(f.ConnectionString, f.Tenant);
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET assigned_member_id = @m, assigned_at = now()", ("m", owner));

        await PostTextAsync(f, "w2", 10);

        Assert.Equal(1L, await InboxCountAsync(f));
    }

    [Fact]
    public async Task AnInboundToAPausedAutomationIsNotEnqueued()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        await ExecuteAsync(f.ConnectionString,
            "UPDATE messaging.conversations SET automation_status = 'Paused', automation_started_at = now(), automation_chatbot_id = @c, automation_bot_kind = 1, automation_paused_at = now(), automation_pause_reason = 'Manual'",
            ("c", Guid.CreateVersion7()));

        await PostTextAsync(f, "w2", 10);

        Assert.Equal(1L, await InboxCountAsync(f));
    }

    [Fact]
    public async Task MetaRedeliveryDoesNotEnqueueTwice()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600;

        await PostAsync(f, MetaPayloads.InboundText("111", "573001234567", "w1", at, "hola"));
        // Mismo wamid con otra hora (bytes distintos): otra entrega, el mismo mensaje.
        await PostAsync(f, MetaPayloads.InboundText("111", "573001234567", "w1", at + 1, "hola"));

        Assert.Equal(1L, await InboxCountAsync(f));
    }

    /// <summary>Meta reintenta una entrega fallida hasta horas después (precedente 2026-10-22: un «hola» de las 21:42 llegó a las 22:01,
    /// detrás de otro de las 21:56 que el bot ya había contestado, y el bot lo contestó otra vez). Un entrante anterior al último que la
    /// conversación ya tiene entra al hilo en su lugar, pero no le toca al bot.</summary>
    [Fact]
    public async Task ALateInboundOlderThanTheLastOneIsNotEnqueued()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        await PostTextAsync(f, "w-new", 10);
        await PostTextAsync(f, "w-old");

        Assert.Equal(2L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 1"));
        Assert.Equal(1L, await InboxCountAsync(f));
        Assert.Equal("w-new", await ScalarAsync<string>(f.ConnectionString,
            "SELECT message.wamid FROM messaging.automation_inbox AS inbox JOIN messaging.messages AS message ON message.id = inbox.message_id"));
    }

    /// <summary>El timestamp de Meta tiene resolución de segundos: dos entrantes del mismo segundo no están fuera de orden.</summary>
    [Fact]
    public async Task AnInboundInTheSameSecondAsTheLastOneIsEnqueued()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        await PostTextAsync(f, "w1", 10);
        await PostTextAsync(f, "w2", 10);

        Assert.Equal(2L, await InboxCountAsync(f));
    }

    [Fact]
    public async Task WithTheFlagOffNothingIsEnqueued()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database, enqueue: false);
        using var _ = f.Factory;

        await PostTextAsync(f, "w1");

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 1"));
        Assert.Equal(0L, await InboxCountAsync(f));
    }

    [Fact]
    public async Task ClaimReturnsOnlyTheOldestPendingPerConversation()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        await PostTextAsync(f, "w2", 10);
        var first = await ScalarAsync<Guid>(f.ConnectionString, "SELECT message_id FROM messaging.automation_inbox ORDER BY created_at, message_id LIMIT 1");
        var later = DateTimeOffset.UtcNow.AddMinutes(5);

        var claimed = await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Chatbot, Ct));

        var item = Assert.Single(claimed);
        Assert.Equal(first, item.MessageId);
        Assert.Equal(f.Tenant.TenantId, item.TenantId);
        Assert.True(item.Opened);
        Assert.Equal(1, item.Attempts);
        // Mientras la primera sigue pendiente (aunque esté en lease) la segunda espera.
        Assert.Empty(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later.AddSeconds(5), 10, BotKind.Chatbot, Ct)));

        Assert.True(await WithInboxAsync(f, inbox => inbox.CompleteAsync(f.Tenant.TenantId, first, item.Attempts, "handled", Ct)));
        var next = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Chatbot, Ct)));

        Assert.NotEqual(first, next.MessageId);
        Assert.False(next.Opened);
        Assert.Equal("handled", await ScalarAsync<string>(f.ConnectionString, "SELECT outcome FROM messaging.automation_inbox WHERE message_id = @id", ("id", first)));
    }

    /// <summary>Spec 2026-10-31: la fila del arranque manual no respalda a ningún mensaje. Se reclama en el orden de su conversación,
    /// detrás del entrante anterior, y el motor no la lee como entrante (<c>Opened = false</c>, <c>ReadInboundAsync</c> responde <c>null</c>).</summary>
    [Fact]
    public async Task AManualStartRowIsClaimedInOrderAndIsNoInbound()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        var inboundId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT message_id FROM messaging.automation_inbox");
        var conversationId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT id FROM messaging.conversations");
        var connectionId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT connection_id FROM messaging.conversations");
        var later = DateTimeOffset.UtcNow.AddMinutes(5);
        await EnqueueManualStartAsync(f, connectionId, conversationId, later.AddMinutes(-1));

        // Mientras el entrante anterior siga pendiente, la manual espera.
        var first = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Chatbot, Ct)));
        Assert.Equal(inboundId, first.MessageId);
        Assert.Empty(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later.AddSeconds(5), 10, BotKind.Chatbot, Ct)));
        Assert.True(await WithInboxAsync(f, inbox => inbox.CompleteAsync(f.Tenant.TenantId, first.MessageId, first.Attempts, "handled", Ct)));

        var manual = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Chatbot, Ct)));

        Assert.NotEqual(inboundId, manual.MessageId);
        Assert.False(manual.Opened);
        Assert.Equal(conversationId, manual.ConversationId);
        Assert.Equal(f.Tenant.TenantId, manual.TenantId);
        Assert.Equal(connectionId, manual.ConnectionId);
        Assert.Null(await WithInboxAsync(f, inbox => inbox.ReadInboundAsync(f.Tenant.TenantId, manual.MessageId, Ct)));
    }

    [Fact]
    public async Task PendingManualStartIgnoresInboundRowsAndClosedRows()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        var conversationId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT id FROM messaging.conversations");
        var connectionId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT connection_id FROM messaging.conversations");

        // Sólo hay un entrante pendiente: no es una fila manual.
        Assert.False(await WithInboxAsync(f, inbox => inbox.HasPendingManualStartAsync(f.Tenant.TenantId, conversationId, Ct)));

        await EnqueueManualStartAsync(f, connectionId, conversationId, DateTimeOffset.UtcNow);

        Assert.True(await WithInboxAsync(f, inbox => inbox.HasPendingManualStartAsync(f.Tenant.TenantId, conversationId, Ct)));
        // Otro tenant no la ve.
        Assert.False(await WithInboxAsync(f, inbox => inbox.HasPendingManualStartAsync(Guid.CreateVersion7(), conversationId, Ct)));

        var manualId = await ScalarAsync<Guid>(f.ConnectionString,
            "SELECT message_id FROM messaging.automation_inbox WHERE message_id NOT IN (SELECT id FROM messaging.messages)");
        Assert.True(await WithInboxAsync(f, inbox => inbox.CompleteAsync(f.Tenant.TenantId, manualId, 0, "handled", Ct)));

        Assert.False(await WithInboxAsync(f, inbox => inbox.HasPendingManualStartAsync(f.Tenant.TenantId, conversationId, Ct)));
    }

    /// <summary>Spec 2026-11-03: el reclamo devuelve el tipo de cada fila, para que el motor distinga el entrante, el arranque manual y la señal de soltar.</summary>
    [Fact]
    public async Task ClaimCarriesTheKind()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        var connectionId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT connection_id FROM messaging.conversations");
        var start = DateTimeOffset.UtcNow.AddMinutes(1);
        await EnqueueManualStartAsync(f, connectionId, Guid.CreateVersion7(), start);
        await EnqueueReleaseRunAsync(f, connectionId, Guid.CreateVersion7(), start.AddSeconds(1));

        var claimed = await WithInboxAsync(f, inbox => inbox.ClaimAsync(start.AddMinutes(5), 10, BotKind.Chatbot, Ct));

        Assert.Equal(["Engine", "Engine", "ReleaseRun"], claimed.OrderBy(item => item.CreatedAt).Select(item => item.Kind));
    }

    [Fact]
    public async Task PendingManualStartIgnoresReleaseRows()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var conversationId = Guid.CreateVersion7();
        await EnqueueReleaseRunAsync(f, Guid.CreateVersion7(), conversationId, DateTimeOffset.UtcNow);

        Assert.False(await WithInboxAsync(f, inbox => inbox.HasPendingManualStartAsync(f.Tenant.TenantId, conversationId, Ct)));
    }

    [Fact]
    public async Task AReleaseRowHoldsBackALaterInboundOfItsConversation()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var conversationId = Guid.CreateVersion7();
        var connectionId = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow.AddMinutes(1);
        await EnqueueReleaseRunAsync(f, connectionId, conversationId, now);
        // Un entrante posterior de la misma conversación: una fila Engine más nueva.
        await EnqueueManualStartAsync(f, connectionId, conversationId, now.AddSeconds(1));

        var first = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(now.AddMinutes(5), 10, BotKind.Chatbot, Ct)));
        Assert.Equal(AutomationInboxKinds.ReleaseRun, first.Kind);
        Assert.True(await WithInboxAsync(f, inbox => inbox.CompleteAsync(f.Tenant.TenantId, first.MessageId, first.Attempts, "skipped", Ct)));

        var second = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(now.AddMinutes(5), 10, BotKind.Chatbot, Ct)));
        Assert.Equal(AutomationInboxKinds.Engine, second.Kind);
    }

    [Fact]
    public async Task OldRowsAreEngineAndTheCheckRejectsAnUnknownKind()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var connectionId = Guid.CreateVersion7();
        await EnqueueManualStartAsync(f, connectionId, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        var manualId = await ScalarAsync<Guid>(f.ConnectionString,
            "SELECT message_id FROM messaging.automation_inbox WHERE message_id NOT IN (SELECT id FROM messaging.messages)");

        Assert.Equal("Engine", await ScalarAsync<string>(f.ConnectionString, "SELECT kind FROM messaging.automation_inbox WHERE message_id = @id", ("id", manualId)));
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => ExecuteAsync(f.ConnectionString,
            "UPDATE messaging.automation_inbox SET kind = 'Other' WHERE message_id = @id", ("id", manualId)));
        Assert.Equal("23514", error.SqlState);
    }

    /// <summary>Spec 2026-11-17 (agente IA en chatbots) §5.3: la fila <c>Delegated</c> la reclama sólo el procesador de agentes y la
    /// <c>AgentReturned</c> sólo el motor de chatbots, las dos con su delegación y sin mensaje; las dos van en el orden de su conversación.</summary>
    [Fact]
    public async Task ADelegatedRowGoesToTheAgentQueueAndAReturnedRowToTheChatbotQueue()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var connectionId = Guid.CreateVersion7();
        var conversationId = Guid.CreateVersion7();
        var delegationId = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        using (var scope = f.Host.Services.CreateScope())
        {
            var inbox = scope.ServiceProvider.GetRequiredService<IAutomationInbox>();
            inbox.EnqueueDelegated(f.Tenant.TenantId, connectionId, conversationId, delegationId, now);
            inbox.EnqueueAgentReturned(f.Tenant.TenantId, connectionId, conversationId, delegationId, now.AddSeconds(1));
            await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
        }

        var later = now.AddMinutes(5);
        // El motor de chatbots no ve la Delegated, y la AgentReturned espera detrás de ella (la más vieja de la conversación).
        Assert.Empty(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Chatbot, Ct)));
        var delegated = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Agent, Ct)));
        Assert.Equal(AutomationInboxKinds.Delegated, delegated.Kind);
        Assert.Equal(delegationId, delegated.DelegationId);
        Assert.NotEqual(delegationId, delegated.MessageId);
        Assert.Null(await WithInboxAsync(f, inbox => inbox.ReadInboundAsync(f.Tenant.TenantId, delegated.MessageId, Ct)));
        Assert.True(await WithInboxAsync(f, inbox => inbox.CompleteAsync(f.Tenant.TenantId, delegated.MessageId, delegated.Attempts, "opened", Ct)));

        Assert.Empty(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Agent, Ct)));
        var returned = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Chatbot, Ct)));
        Assert.Equal(AutomationInboxKinds.AgentReturned, returned.Kind);
        Assert.Equal(delegationId, returned.DelegationId);
        // Una fila de arranque manual no es una de delegación.
        Assert.False(await WithInboxAsync(f, inbox => inbox.HasPendingManualStartAsync(f.Tenant.TenantId, conversationId, Ct)));
    }

    [Fact]
    public async Task TheDelegationColumnIsOnlyForDelegationRowsAndOnePerKind()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var delegationId = Guid.CreateVersion7();
        await EnqueueManualStartAsync(f, Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        var manualId = await ScalarAsync<Guid>(f.ConnectionString,
            "SELECT message_id FROM messaging.automation_inbox WHERE message_id NOT IN (SELECT id FROM messaging.messages)");

        var onEngine = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => ExecuteAsync(f.ConnectionString,
            "UPDATE messaging.automation_inbox SET delegation_id = @d WHERE message_id = @id", ("id", manualId), ("d", delegationId)));
        Assert.Equal("CK_automation_inbox_delegation", onEngine.ConstraintName);

        using (var scope = f.Host.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IAutomationInbox>()
                .EnqueueDelegated(f.Tenant.TenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), delegationId, DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
        }

        using (var scope = f.Host.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IAutomationInbox>()
                .EnqueueDelegated(f.Tenant.TenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), delegationId, DateTimeOffset.UtcNow);
            await Assert.ThrowsAnyAsync<Exception>(() => scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct));
        }

        Assert.Equal(1L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM messaging.automation_inbox WHERE delegation_id = @d", ("d", delegationId)));
    }

    /// <summary>Revisión de la rama, hallazgos 1 y 6: al cambiar de bot, los entrantes pendientes del otro bot pasan al nuevo, menos la fila que
    /// procesa quien cambia. Las señales y las filas de delegación no son entrantes: se quedan donde están.</summary>
    [Fact]
    public async Task ReassigningMovesThePendingEngineRowsOfTheOtherBotExceptTheOneInProcess()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var connectionId = Guid.CreateVersion7();
        var conversationId = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        await EnqueueManualStartAsync(f, connectionId, conversationId, now);
        await EnqueueManualStartAsync(f, connectionId, conversationId, now.AddSeconds(1));
        await EnqueueReleaseRunAsync(f, connectionId, conversationId, now.AddSeconds(2));
        var inProcess = await ScalarAsync<Guid>(f.ConnectionString,
            "SELECT message_id FROM messaging.automation_inbox WHERE conversation_id = @c ORDER BY created_at LIMIT 1", ("c", conversationId));

        var oldest = await WithInboxAsync(f, inbox =>
            inbox.ReassignPendingEngineAsync(f.Tenant.TenantId, conversationId, BotKind.Agent, inProcess, Ct));

        Assert.NotNull(oldest);
        Assert.Equal(now.AddSeconds(1), oldest.Value, TimeSpan.FromMilliseconds(1));
        Assert.Equal("Engine:1,Engine:2,ReleaseRun:1", await ScalarAsync<string>(f.ConnectionString,
            "SELECT string_agg(kind || ':' || bot_kind, ',' ORDER BY created_at) FROM messaging.automation_inbox WHERE conversation_id = @c",
            ("c", conversationId)));
        // Otro tenant no mueve nada, y lo que ya está en la cola pedida tampoco.
        Assert.Null(await WithInboxAsync(f, inbox =>
            inbox.ReassignPendingEngineAsync(Guid.CreateVersion7(), conversationId, BotKind.Chatbot, null, Ct)));
        Assert.Null(await WithInboxAsync(f, inbox =>
            inbox.ReassignPendingEngineAsync(f.Tenant.TenantId, conversationId, BotKind.Agent, inProcess, Ct)));
    }

    /// <summary>Hallazgo 6: al volver del agente, la fila AgentReturned se encola un microsegundo antes del entrante más viejo que pasó al
    /// chatbot, así que el motor la reclama primero y la corrida sale del bloque antes de leer el entrante.</summary>
    [Fact]
    public async Task AnAgentReturnedRowQueuedBeforeTheMovedRowsIsClaimedFirst()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var connectionId = Guid.CreateVersion7();
        var conversationId = Guid.CreateVersion7();
        var delegationId = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        await EnqueueManualStartAsync(f, connectionId, conversationId, now);
        await WithInboxAsync(f, inbox => inbox.ReassignPendingEngineAsync(f.Tenant.TenantId, conversationId, BotKind.Agent, null, Ct));

        using (var scope = f.Host.Services.CreateScope())
        {
            var inbox = scope.ServiceProvider.GetRequiredService<IAutomationInbox>();
            var oldest = await inbox.ReassignPendingEngineAsync(f.Tenant.TenantId, conversationId, BotKind.Chatbot, null, Ct);
            Assert.NotNull(oldest);
            inbox.EnqueueAgentReturned(f.Tenant.TenantId, connectionId, conversationId, delegationId, oldest.Value.AddTicks(-10));
            await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
        }

        var claimed = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(now.AddMinutes(5), 10, BotKind.Chatbot, Ct)));
        Assert.Equal((AutomationInboxKinds.AgentReturned, (Guid?)delegationId), (claimed.Kind, claimed.DelegationId));
    }

    private static async Task EnqueueReleaseRunAsync(
        Fixture f, Guid connectionId, Guid conversationId, DateTimeOffset now, BotKind botKind = BotKind.Chatbot)
    {
        using var scope = f.Host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAutomationInbox>().EnqueueReleaseRun(f.Tenant.TenantId, connectionId, conversationId, botKind, now);
        await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
    }

    private static async Task EnqueueManualStartAsync(Fixture f, Guid connectionId, Guid conversationId, DateTimeOffset now)
    {
        using var scope = f.Host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAutomationInbox>().EnqueueManualStart(f.Tenant.TenantId, connectionId, conversationId, now);
        await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task ClaimLeasesAndRetryLaterFailsAtFiveAttempts()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        var id = await ScalarAsync<Guid>(f.ConnectionString, "SELECT message_id FROM messaging.automation_inbox");
        var now = DateTimeOffset.UtcNow.AddMinutes(5);

        // El primer reclamo toma un lease de 30 s: antes de que venza, nadie más lo ve.
        Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(now, 10, BotKind.Chatbot, Ct)));
        Assert.Empty(await WithInboxAsync(f, inbox => inbox.ClaimAsync(now.AddSeconds(20), 10, BotKind.Chatbot, Ct)));
        var claimed = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(now.AddSeconds(31), 10, BotKind.Chatbot, Ct)));
        // El segundo es de 2 min.
        Assert.Empty(await WithInboxAsync(f, inbox => inbox.ClaimAsync(now.AddSeconds(31).AddSeconds(100), 10, BotKind.Chatbot, Ct)));

        for (var attempt = 3; attempt <= 5; attempt++)
        {
            var token = claimed.Attempts;
            Assert.True(await WithInboxAsync(f, inbox => inbox.RetryLaterAsync(f.Tenant.TenantId, id, token, TimeSpan.FromSeconds(1), Ct)));
            Assert.Equal("false", await ScalarAsync<string>(f.ConnectionString, "SELECT (processed_at IS NOT NULL)::text FROM messaging.automation_inbox"));
            var at = now.AddHours(attempt);
            claimed = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(at, 10, BotKind.Chatbot, Ct)));
        }

        Assert.Equal(5, claimed.Attempts);
        Assert.True(await WithInboxAsync(f, inbox => inbox.RetryLaterAsync(f.Tenant.TenantId, id, claimed.Attempts, TimeSpan.FromSeconds(1), Ct)));

        Assert.Equal("failed|true", await ScalarAsync<string>(f.ConnectionString, "SELECT outcome || '|' || (processed_at IS NOT NULL)::text FROM messaging.automation_inbox"));
        Assert.Empty(await WithInboxAsync(f, inbox => inbox.ClaimAsync(now.AddDays(1), 10, BotKind.Chatbot, Ct)));
    }

    /// <summary>M4: un worker que se pasó de su lease no cierra ni reprograma la fila que otra réplica ya volvió a reclamar.</summary>
    [Fact]
    public async Task AWorkerWhoseLeaseWasReclaimedCannotCloseOrRescheduleTheRow()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        var item = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(DateTimeOffset.UtcNow.AddMinutes(5), 10, BotKind.Chatbot, Ct)));
        Assert.Equal(1, item.Attempts);
        // Otra réplica la reclamó tras vencer el lease: attempts avanzó y el testigo del primer worker quedó viejo.
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.automation_inbox SET attempts = 2");

        Assert.False(await WithInboxAsync(f, inbox => inbox.CompleteAsync(f.Tenant.TenantId, item.MessageId, item.Attempts, "handled", Ct)));
        Assert.False(await WithInboxAsync(f, inbox => inbox.RetryLaterAsync(f.Tenant.TenantId, item.MessageId, item.Attempts, TimeSpan.FromDays(1), Ct)));
        // Tampoco cierra desde otro tenant, aun con el testigo vigente.
        Assert.False(await WithInboxAsync(f, inbox => inbox.CompleteAsync(Guid.CreateVersion7(), item.MessageId, 2, "handled", Ct)));

        Assert.Equal("true", await ScalarAsync<string>(f.ConnectionString,
            "SELECT (processed_at IS NULL AND outcome IS NULL AND next_attempt_at < now() + interval '1 hour')::text FROM messaging.automation_inbox"));
    }

    [Fact]
    public async Task ReadInboundExtractsTheReplyId()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostAsync(f, MetaPayloads.InboundButtonReply("111", "573001234567", "w1", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600, "tech", "Soporte técnico"));
        var id = await ScalarAsync<Guid>(f.ConnectionString, "SELECT message_id FROM messaging.automation_inbox");

        var inbound = await WithInboxAsync(f, inbox => inbox.ReadInboundAsync(f.Tenant.TenantId, id, Ct));

        Assert.NotNull(inbound);
        Assert.Equal(MessageKind.Interactive, inbound.Kind);
        Assert.Equal("tech", inbound.ReplyId);
        Assert.Equal("Soporte técnico", inbound.Text);
        Assert.Null(inbound.Media);
        // Otro tenant no lee el mensaje.
        Assert.Null(await WithInboxAsync(f, inbox => inbox.ReadInboundAsync(Guid.CreateVersion7(), id, Ct)));
    }

    [Fact]
    public async Task ReadInboundCarriesTheWamid()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "wamid.ABC");
        var id = await ScalarAsync<Guid>(f.ConnectionString, "SELECT message_id FROM messaging.automation_inbox");

        var inbound = await WithInboxAsync(f, inbox => inbox.ReadInboundAsync(f.Tenant.TenantId, id, Ct));

        Assert.NotNull(inbound);
        Assert.Equal("wamid.ABC", inbound.Wamid);
    }

    /// <summary>Final review F1 y F2 (spec 2026-10-26 D-5): el mensaje que cita el entrante, como id de QEP (<c>reply_to_message_id</c>,
    /// no el wamid), y su conversación, para que Política de datos ate la respuesta a su pregunta y a su conversación.</summary>
    [Fact]
    public async Task ReadInboundCarriesTheQuotedMessageAndTheConversation()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "wamid.Q1");
        var quoted = await ScalarAsync<Guid>(f.ConnectionString, "SELECT id FROM messaging.messages WHERE wamid = 'wamid.Q1'");
        await PostAsync(f, MetaPayloads.Inbound(
            "111", MetaPayloads.UserIdFor("573001234567"), "573001234567", "wamid.Q2", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 590, "sí",
            quotedWamid: "wamid.Q1"));
        var reply = await ScalarAsync<Guid>(f.ConnectionString, "SELECT id FROM messaging.messages WHERE wamid = 'wamid.Q2'");
        var conversationId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT conversation_id FROM messaging.messages WHERE id = @id", ("id", reply));

        var quoting = await WithInboxAsync(f, inbox => inbox.ReadInboundAsync(f.Tenant.TenantId, reply, Ct));
        var unquoted = await WithInboxAsync(f, inbox => inbox.ReadInboundAsync(f.Tenant.TenantId, quoted, Ct));

        Assert.Equal(quoted, quoting!.ReplyToMessageId);
        Assert.Equal(conversationId, quoting.ConversationId);
        Assert.Null(unquoted!.ReplyToMessageId);
        Assert.Equal(conversationId, unquoted.ConversationId);
    }

    [Fact]
    public async Task ReadInboundReportsWhetherMediaIsStored()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var bytes = Encoding.UTF8.GetBytes("imagen de prueba");
        f.Factory.MetaHandler.Respond("/media-1", System.Net.HttpStatusCode.OK,
            $$"""{"url":"https://lookaside.test/m/1","mime_type":"image/jpeg","sha256":"{{Convert.ToHexStringLower(SHA256.HashData(bytes))}}","file_size":{{bytes.Length}},"id":"media-1"}""");
        f.Factory.MetaHandler.RespondWith("^/m/1$", _ => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        await PostAsync(f, MetaPayloads.InboundMedia("111", "573001234567", "w1", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "image", "media-1", "image/jpeg", caption: "leyenda"));
        var id = await ScalarAsync<Guid>(f.ConnectionString, "SELECT message_id FROM messaging.automation_inbox");

        var before = await WithInboxAsync(f, inbox => inbox.ReadInboundAsync(f.Tenant.TenantId, id, Ct));
        await DrainMediaAsync(f.Host);
        var after = await WithInboxAsync(f, inbox => inbox.ReadInboundAsync(f.Tenant.TenantId, id, Ct));

        Assert.Equal(MessageKind.Image, before!.Kind);
        Assert.Equal(new InboundMediaForAutomation("image/jpeg", null, false), before.Media);
        Assert.Equal(new InboundMediaForAutomation("image/jpeg", null, true), after!.Media);
        // P2-R4: sin texto, el motor lee la leyenda (una palabra clave también se dispara con la de una foto, D-C6).
        Assert.Equal("leyenda", before.Text);
    }

    [Fact]
    public async Task FindLastInboundIdIgnoresOutboundsAndEvents()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        await PostTextAsync(f, "w2", 10);
        var conversationId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT id FROM messaging.conversations");
        var last = await ScalarAsync<Guid>(f.ConnectionString, "SELECT id FROM messaging.messages WHERE wamid = 'w2'");
        // Un saliente y un evento más nuevos no cuentan: el aviso del traspaso suena como el último entrante (D-M5).
        await ExecuteAsync(f.ConnectionString,
            """
            INSERT INTO messaging.messages (id, conversation_id, tenant_id, connection_id, occurred_at, direction, kind, status, text, details, created_at)
            SELECT gen_random_uuid(), c.id, c.tenant_id, c.connection_id, now() + make_interval(mins => n), d, k, 2, t, j::jsonb, now()
              FROM messaging.conversations AS c,
                   (VALUES (1, 2, 1, 'x', NULL), (2, 3, 13, NULL, '{"type":"Released"}')) AS v(n, d, k, t, j)
            """);

        Assert.Equal(last, await WithInboxAsync(f, inbox => inbox.FindLastInboundIdAsync(f.Tenant.TenantId, conversationId, Ct)));
        Assert.Null(await WithInboxAsync(f, inbox => inbox.FindLastInboundIdAsync(Guid.CreateVersion7(), conversationId, Ct)));
    }

    [Fact]
    public async Task TwoMessagesOfOneChangeAreClaimedInTheOrderMetaSentThem()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostAsync(f, MetaPayloads.InboundTwoTexts("111", "573001234567", ("w1", "primero"), ("w2", "segundo"), DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600));
        var later = DateTimeOffset.UtcNow.AddMinutes(5);

        var first = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Chatbot, Ct)));
        Assert.Equal("primero", (await WithInboxAsync(f, inbox => inbox.ReadInboundAsync(f.Tenant.TenantId, first.MessageId, Ct)))!.Text);
        await WithInboxAsync(f, inbox => inbox.CompleteAsync(f.Tenant.TenantId, first.MessageId, first.Attempts, "handled", Ct));

        var second = Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(later, 10, BotKind.Chatbot, Ct)));
        Assert.Equal("segundo", (await WithInboxAsync(f, inbox => inbox.ReadInboundAsync(f.Tenant.TenantId, second.MessageId, Ct)))!.Text);
        // M5: el microsegundo por posición sólo corre la cola; los dos mensajes guardan el mismo instante de ingesta.
        Assert.Equal(1L, await ScalarAsync<long>(f.ConnectionString, "SELECT count(DISTINCT created_at) FROM messaging.messages WHERE direction = 1"));
        Assert.Equal(2L, await ScalarAsync<long>(f.ConnectionString, "SELECT count(DISTINCT created_at) FROM messaging.automation_inbox"));
    }

    [Fact]
    public async Task APoisonRowIsClosedAsFailedAfterFiveClaimsWithoutRetryLater()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        var now = DateTimeOffset.UtcNow.AddMinutes(5);

        // El worker se cuelga: reclama, nunca llama a Complete ni a RetryLater, y el lease vence.
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            Assert.Single(await WithInboxAsync(f, inbox => inbox.ClaimAsync(now.AddHours(attempt), 10, BotKind.Chatbot, Ct)));
        }

        Assert.Empty(await WithInboxAsync(f, inbox => inbox.ClaimAsync(now.AddHours(6), 10, BotKind.Chatbot, Ct)));
        Assert.Equal("failed|true", await ScalarAsync<string>(f.ConnectionString, "SELECT outcome || '|' || (processed_at IS NOT NULL)::text FROM messaging.automation_inbox"));
    }

    /// <summary>Ruling P2-R7: la purga borra por lotes sólo lo procesado antes del corte; lo reciente y lo pendiente (aunque sea viejo)
    /// quedan.</summary>
    [Fact]
    public async Task PurgeProcessedBeforeDeletesOnlyOldProcessedRowsInBatches()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        await PostTextAsync(f, "w2", 10);
        await PostTextAsync(f, "w3", 20);
        await PostTextAsync(f, "w4", 30);
        await ExecuteAsync(f.ConnectionString,
            """
            UPDATE messaging.automation_inbox AS inbox
               SET processed_at = CASE message.wamid WHEN 'w3' THEN now() - interval '6 days' ELSE now() - interval '8 days' END,
                   outcome = 'handled'
              FROM messaging.messages AS message WHERE message.id = inbox.message_id AND message.wamid IN ('w1', 'w2', 'w3')
            """);
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.automation_inbox SET created_at = now() - interval '30 days'");
        var cutoff = DateTimeOffset.UtcNow.AddDays(-7);

        Assert.Equal(1, await WithInboxAsync(f, inbox => inbox.PurgeProcessedBeforeAsync(cutoff, 1, Ct)));
        Assert.Equal(1, await WithInboxAsync(f, inbox => inbox.PurgeProcessedBeforeAsync(cutoff, 1000, Ct)));
        Assert.Equal(0, await WithInboxAsync(f, inbox => inbox.PurgeProcessedBeforeAsync(cutoff, 1000, Ct)));

        Assert.Equal("w3:handled,w4:-", await ScalarAsync<string>(f.ConnectionString,
            """
            SELECT string_agg(message.wamid || ':' || coalesce(inbox.outcome, '-'), ',' ORDER BY message.wamid)
              FROM messaging.automation_inbox AS inbox JOIN messaging.messages AS message ON message.id = inbox.message_id
            """));
    }

    [Fact]
    public async Task KindsTheEngineDoesNotReadAreNotEnqueued()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        await PostAsync(f, MetaPayloads.Change("messages", MetaPayloads.LocationValue("111", "573001234567", "w1", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600, 4.6, -74.1, "Casa", "Calle 1")));

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 1"));
        Assert.Equal(0L, await InboxCountAsync(f));
    }

    // Tarjeta uFOT8PQV: un sticker o una reacción con emoji son un mensaje del contacto y el bot los lee (el emoji escrito ya se encolaba).
    [Fact]
    public async Task AStickerIsEnqueued()
    {
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        await PostAsync(f, MetaPayloads.InboundSticker("111", "573001234567", "w1", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600, "sticker-1"));

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 1 AND kind = 6"));
        Assert.Equal(1L, await InboxCountAsync(f));
    }

    [Fact]
    public async Task AReactionWithAnEmojiIsEnqueued()
    {
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        // Owner, 2026-12-05: una reacción sólo se encola si el asistente ya atendía la conversación.
        await PostTextAsync(f, "w1");
        await SetAttendingAsync(f);
        await PostAsync(f, MetaPayloads.InboundReaction("111", "573001234567", "w2", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 590, "wamid.AAA", "❤️"));

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 1 AND kind = 9"));
        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.automation_inbox AS i JOIN messaging.messages AS m ON m.id = i.message_id WHERE m.wamid = 'w2'"));
    }

    [Fact]
    public async Task AReactionWithoutAnAttendingBotIsNotEnqueued()
    {
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        // Conversación abierta, sin asesor y con el asistente en None: la reacción no arranca un flujo.
        await PostTextAsync(f, "w1");
        await PostAsync(f, MetaPayloads.InboundReaction("111", "573001234567", "w2", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 590, "wamid.AAA", "❤️"));

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 1 AND kind = 9"));
        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.automation_inbox AS i JOIN messaging.messages AS m ON m.id = i.message_id WHERE m.wamid = 'w2'"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task AReactionWithoutEmojiIsNotEnqueued(string? emoji)
    {
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        // Sin emoji (ausente o vacío): Meta avisa que el contacto quitó su reacción. El mensaje se guarda como siempre; sólo no despierta
        // al bot, aunque esté atendiendo.
        await PostTextAsync(f, "w1");
        await SetAttendingAsync(f);
        await PostAsync(f, MetaPayloads.InboundReaction("111", "573001234567", "w2", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 590, "wamid.AAA", emoji));

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 1 AND kind = 9"));
        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.automation_inbox AS i JOIN messaging.messages AS m ON m.id = i.message_id WHERE m.wamid = 'w2'"));
    }

    // Owner, 2026-12-05: en Instagram ninguna reacción se encola, ni con el agente de IA atendiendo (un ❤️ no lo despierta).
    [Fact]
    public async Task AnInstagramReactionIsNotEnqueuedEvenWithTheAgentAttending()
    {
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var connectionId = await SeedInstagramConnectionAsync(f.Host, f.Tenant.TenantId, "Instagram Ventas", InstagramPayloads.DefaultAccountId);
        await ExecuteAsync(f.ConnectionString,
            "INSERT INTO messaging.connection_bots (connection_id, tenant_id, bot_kind, bot_id, bot_name, reserved_at) VALUES (@c, @t, 2, gen_random_uuid(), 'Agente', now())",
            ("c", connectionId), ("t", f.Tenant.TenantId));
        f.Factory.MetaHandler.Respond($@"^/v24\.0/{InstagramPayloads.DefaultUserId}\?", System.Net.HttpStatusCode.OK, """{"name":"Laura","username":"laura","id":"1234567890123456"}""");
        var sent = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600;

        await PostInstagramWebhookAsync(f.Client, InstagramPayloads.Text("m1", sent, "hola"));
        await DrainDeliveriesAsync(f.Host);
        await ExecuteAsync(f.ConnectionString,
            "UPDATE messaging.conversations SET automation_status = 'Active', automation_started_at = now(), automation_bot_kind = 2, automation_agent_id = gen_random_uuid()");
        await PostInstagramWebhookAsync(f.Client, InstagramPayloads.Reaction("m_react", sent + 10, "❤️"));
        await DrainDeliveriesAsync(f.Host);

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 1 AND kind = 9"));
        Assert.Equal(1L, await InboxCountAsync(f));
    }

    private static async Task SetAttendingAsync(Fixture f) =>
        await ExecuteAsync(f.ConnectionString,
            "UPDATE messaging.conversations SET automation_status = 'Active', automation_started_at = now(), automation_chatbot_id = @c, automation_bot_kind = 1",
            ("c", Guid.CreateVersion7()));

    // Owner, 2026-11-16: el toque de un botón de la encuesta de Soporte no despierta al bot. Entra y cita a la plantilla como siempre
    // (Soporte lo lee del hilo); sólo no se encola. El toque de cualquier otra plantilla sí se encola. La plantilla se reconoce por el
    // tipo de su fila (SupportSurvey), unida por el nombre y el idioma que guarda el details del mensaje saliente.
    [Fact]
    public async Task ATapOnTheSurveyTemplateIsNotEnqueuedButATapOnAnotherTemplateIs()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await PostTextAsync(f, "w1");
        await ExecuteAsync(f.ConnectionString,
            """
            INSERT INTO messaging.message_templates (id, tenant_id, connection_id, meta_template_id, name, language, category, parameter_format, status, components, kind, created_at, updated_at)
            SELECT gen_random_uuid(), c.tenant_id, c.connection_id, v.meta, v.name, 'es', 'UTILITY', 'NAMED', 'APPROVED', '[]'::jsonb, v.kind, now(), now()
              FROM messaging.conversations AS c,
                   (VALUES ('91', 'qep_soporte_encuesta', 'SupportSurvey'), ('92', 'qep_cotizacion', 'Quotation')) AS v(meta, name, kind);
            INSERT INTO messaging.messages (id, conversation_id, tenant_id, connection_id, occurred_at, direction, kind, status, text, details, wamid, created_at)
            SELECT gen_random_uuid(), c.id, c.tenant_id, c.connection_id, now() - interval '595 seconds', 2, 11, 2, 'x',
                   jsonb_build_object('template', jsonb_build_object('name', v.name, 'language', 'es', 'category', 'UTILITY', 'parameters', '{}'::jsonb)),
                   v.wamid, now()
              FROM messaging.conversations AS c,
                   (VALUES ('out.survey', 'qep_soporte_encuesta'), ('out.quote', 'qep_cotizacion')) AS v(wamid, name);
            """);
        var start = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600;

        await PostAsync(f, MetaPayloads.InboundTemplateButtonTap("111", "573001234567", "w2", start + 10, "out.survey", "Buena"));
        await PostAsync(f, MetaPayloads.InboundTemplateButtonTap("111", "573001234567", "w3", start + 20, "out.quote", "Ver"));

        Assert.Equal("w2:out.survey,w3:out.quote", await ScalarAsync<string>(f.ConnectionString,
            """
            SELECT string_agg(message.wamid || ':' || quoted.wamid, ',' ORDER BY message.wamid)
              FROM messaging.messages AS message JOIN messaging.messages AS quoted ON quoted.id = message.reply_to_message_id
             WHERE message.direction = 1
            """));
        Assert.Equal("w1,w3", await ScalarAsync<string>(f.ConnectionString,
            """
            SELECT string_agg(message.wamid, ',' ORDER BY message.wamid)
              FROM messaging.automation_inbox AS inbox JOIN messaging.messages AS message ON message.id = inbox.message_id
            """));
    }

    [Fact]
    public async Task AnInstagramDirectMessageIsNotEnqueued()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await SeedInstagramConnectionAsync(f.Host, f.Tenant.TenantId, "Instagram Ventas", InstagramPayloads.DefaultAccountId);
        f.Factory.MetaHandler.Respond($@"^/v24\.0/{InstagramPayloads.DefaultUserId}\?", System.Net.HttpStatusCode.OK, """{"name":"Laura","username":"laura","id":"1234567890123456"}""");

        await PostInstagramWebhookAsync(f.Client, InstagramPayloads.Text("m1", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600, "hola"));
        await DrainDeliveriesAsync(f.Host);

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 1"));
        Assert.Equal(0L, await InboxCountAsync(f));
    }

    // Revisión final de agentes de IA, hallazgo 6 (D-M1): dos DM de la misma entrega de Instagram para un agente se encolan con su posición,
    // un microsegundo aparte y en el orden de la entrega, como en WhatsApp. Con el reloj quieto, sin la posición empataban en created_at.
    [Fact]
    public async Task TwoInstagramMessagesOfOneDeliveryAreEnqueuedInOrderOneMicrosecondApart()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var clock = new TestClock { UtcNow = DateTimeOffset.UtcNow };
        using var factory = new QepApiFactory(connectionString, true);
        using var host = factory.WithTestClock(clock);
        var tenant = await RegisterTenantAsync(host);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedInstagramConnectionAsync(host, tenant.TenantId, "Instagram Ventas", InstagramPayloads.DefaultAccountId);
        await ExecuteAsync(
            connectionString,
            "INSERT INTO messaging.connection_bots (connection_id, tenant_id, bot_kind, bot_id, bot_name, reserved_at) VALUES (@c, @t, 2, gen_random_uuid(), 'Agente', now())",
            ("c", connectionId), ("t", tenant.TenantId));
        factory.MetaHandler.Respond($@"^/v24\.0/{InstagramPayloads.DefaultUserId}\?", System.Net.HttpStatusCode.OK, """{"name":"Laura","username":"laura","id":"1234567890123456"}""");
        var sent = clock.UtcNow.ToUnixTimeSeconds() - 600;
        using var client = host.CreateClient();

        await PostInstagramWebhookAsync(client, InstagramPayloads.Many(
            InstagramPayloads.DefaultAccountId,
            InstagramPayloads.Event(InstagramPayloads.DefaultUserId, InstagramPayloads.DefaultAccountId, sent, "message",
                new System.Text.Json.Nodes.JsonObject { ["mid"] = "m1", ["text"] = "hola" }),
            InstagramPayloads.Event(InstagramPayloads.DefaultUserId, InstagramPayloads.DefaultAccountId, sent + 1, "message",
                new System.Text.Json.Nodes.JsonObject { ["mid"] = "m2", ["text"] = "¿precio?" })));
        await DrainDeliveriesAsync(host);

        Assert.Equal("hola,¿precio?", await ScalarAsync<string>(connectionString,
            """
            SELECT string_agg(message.text, ',' ORDER BY inbox.created_at, inbox.message_id)
              FROM messaging.automation_inbox AS inbox JOIN messaging.messages AS message ON message.id = inbox.message_id
             WHERE inbox.bot_kind = 2
            """));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT round(extract(epoch FROM max(created_at) - min(created_at)) * 1000000)::bigint FROM messaging.automation_inbox WHERE bot_kind = 2"));
    }
}
