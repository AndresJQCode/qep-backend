using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Decisión del owner, 2026-12-02 (corrige P16 del spec 2026-10-10 §8.2): una conversación nueva hereda el asesor sólo de una
/// conversación del cliente que NO esté <c>Resolved</c>. Si la más reciente con asesor está resuelta y hay otra abierta con asesor, hereda
/// de la abierta; sin ninguna abierta con asesor nace sin asesor y el entrante se encola para el bot como cualquier conversación sin asesor.
/// Cubre WhatsApp y Instagram (las dos ingestas eligen el heredero).</summary>
public sealed class InboundAdvisorInheritanceTests
{
    private const string InstagramUserId = InstagramPayloads.DefaultUserId;
    private const string InstagramAccountA = "17841400000000001";
    private const string InstagramAccountB = "17841400000000002";
    private const string InstagramAccountC = "17841400000000003";

    private sealed record Fixture(QepApiFactory Factory, WebApplicationFactory<Program> Host, string ConnectionString, RegisteredTenant Tenant, HttpClient Client);

    private static async Task<Fixture> ArrangeAsync(TestDatabase database)
    {
        var connectionString = database.GetConnectionString();
        var factory = new QepApiFactory(connectionString, enqueueAutomation: true);
        var host = factory.WithWebHostBuilder(_ => { });
        var tenant = await RegisterTenantAsync(host);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        factory.MetaHandler.Respond($@"^/v24\.0/{InstagramUserId}\?", HttpStatusCode.OK, """{"name":"Laura Pérez","username":"laura.perez","id":"1234567890123456"}""");
        return new Fixture(factory, host, connectionString, tenant, host.CreateClient());
    }

    /// <summary>Quien atiende la conexión: sin ocupante la ingesta no encola. WhatsApp usa el chatbot (1); Instagram, el agente (2).</summary>
    private static async Task SeedOccupantAsync(Fixture f, Guid connectionId, short kind) =>
        await ExecuteAsync(
            f.ConnectionString,
            "INSERT INTO messaging.connection_bots (connection_id, tenant_id, bot_kind, bot_id, bot_name, reserved_at) VALUES (@c, @t, @k, gen_random_uuid(), 'Bot', now())",
            ("c", connectionId), ("t", f.Tenant.TenantId), ("k", kind));

    private static async Task<Guid> WhatsAppConnectionAsync(Fixture f, string name, string phoneNumberId)
    {
        var id = await SeedWhatsAppConnectionAsync(f.Host, f.Tenant.TenantId, name, phoneNumberId, "222");
        await SeedOccupantAsync(f, id, 1);
        return id;
    }

    private static async Task<Guid> InstagramConnectionAsync(Fixture f, string name, string accountId)
    {
        var id = await SeedInstagramConnectionAsync(f.Host, f.Tenant.TenantId, name, accountId);
        await SeedOccupantAsync(f, id, 2);
        return id;
    }

    private static async Task WhatsAppInboundAsync(Fixture f, string phoneNumberId, string wamid)
    {
        await PostWebhookAsync(f.Client, MetaPayloads.Inbound(phoneNumberId, "CO.1", null, wamid, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600, "hola"));
        await DrainDeliveriesAsync(f.Host);
    }

    private static async Task InstagramInboundAsync(Fixture f, string accountId, string mid)
    {
        Assert.Equal(HttpStatusCode.OK, (await PostInstagramWebhookAsync(
            f.Client, InstagramPayloads.Text(mid, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600, "hola", accountId: accountId))).StatusCode);
        await DrainDeliveriesAsync(f.Host);
    }

    /// <summary>Deja la conversación de esa conexión asignada y con la actividad en <paramref name="minutesAgo"/> (mayor = más vieja).</summary>
    private static async Task AssignAsync(Fixture f, Guid connectionId, Guid member, bool resolved, int minutesAgo) =>
        await ExecuteAsync(
            f.ConnectionString,
            "UPDATE messaging.conversations SET assigned_member_id = @m, assigned_at = now(), status = @s, last_activity_at = now() - make_interval(mins => @a) WHERE connection_id = @c",
            ("m", member), ("s", resolved ? "Resolved" : "Open"), ("a", minutesAgo), ("c", connectionId));

    private static Task<string> AssigneeOfAsync(Fixture f, Guid connectionId) =>
        ScalarAsync<string>(f.ConnectionString, "SELECT coalesce(assigned_member_id::text, '') FROM messaging.conversations WHERE connection_id = @c", ("c", connectionId));

    private static Task<long> InheritedEventsAsync(Fixture f, Guid connectionId) =>
        CountAsync(f.ConnectionString,
            "SELECT count(*) FROM messaging.messages m JOIN messaging.conversations c ON c.id = m.conversation_id WHERE c.connection_id = @c AND m.details->>'type' = 'Inherited'",
            ("c", connectionId));

    private static Task<long> EnqueuedAsync(Fixture f, Guid connectionId) =>
        CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.automation_inbox WHERE connection_id = @c", ("c", connectionId));

    [Fact]
    public async Task WhatsAppANewConversationDoesNotInheritFromAResolvedOneAndTheBotGetsTheInbound()
    {
        // Host propio, fuera del pool: la prueba deriva el host (WithWebHostBuilder) y enciende el encolado del bot.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var sales = await WhatsAppConnectionAsync(f, "Ventas", "111");
        var support = await WhatsAppConnectionAsync(f, "Soporte", "333");
        var (member, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Beatriz", "advisor");
        await WhatsAppInboundAsync(f, "111", "wamid.1");
        await AssignAsync(f, sales, member, resolved: true, minutesAgo: 10);

        await WhatsAppInboundAsync(f, "333", "wamid.2");

        Assert.Equal(string.Empty, await AssigneeOfAsync(f, support));
        Assert.Equal(0L, await InheritedEventsAsync(f, support));
        Assert.Equal(1L, await EnqueuedAsync(f, support));
    }

    [Fact]
    public async Task WhatsAppANewConversationInheritsFromAnOpenOneAndSkipsTheBot()
    {
        // Host propio, fuera del pool: la prueba deriva el host (WithWebHostBuilder) y enciende el encolado del bot.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var sales = await WhatsAppConnectionAsync(f, "Ventas", "111");
        var support = await WhatsAppConnectionAsync(f, "Soporte", "333");
        var (member, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Beatriz", "advisor");
        await WhatsAppInboundAsync(f, "111", "wamid.1");
        await AssignAsync(f, sales, member, resolved: false, minutesAgo: 10);

        await WhatsAppInboundAsync(f, "333", "wamid.2");

        Assert.Equal(member.ToString(), await AssigneeOfAsync(f, support));
        Assert.Equal(1L, await InheritedEventsAsync(f, support));
        Assert.Equal(0L, await EnqueuedAsync(f, support));
    }

    [Fact]
    public async Task WhatsAppTheMostRecentResolvedOneLosesToAnOlderOpenOne()
    {
        // Host propio, fuera del pool: la prueba deriva el host (WithWebHostBuilder) y enciende el encolado del bot.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var sales = await WhatsAppConnectionAsync(f, "Ventas", "111");
        var billing = await WhatsAppConnectionAsync(f, "Cartera", "444");
        var support = await WhatsAppConnectionAsync(f, "Soporte", "333");
        var (resolvedOwner, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Beatriz", "advisor");
        var (openOwner, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Camilo", "advisor");
        await WhatsAppInboundAsync(f, "111", "wamid.1");
        await WhatsAppInboundAsync(f, "444", "wamid.2");
        await AssignAsync(f, sales, resolvedOwner, resolved: true, minutesAgo: 1);
        await AssignAsync(f, billing, openOwner, resolved: false, minutesAgo: 30);

        await WhatsAppInboundAsync(f, "333", "wamid.3");

        Assert.Equal(openOwner.ToString(), await AssigneeOfAsync(f, support));
        Assert.Equal(1L, await InheritedEventsAsync(f, support));
        Assert.Equal(0L, await EnqueuedAsync(f, support));
    }

    [Fact]
    public async Task InstagramANewConversationDoesNotInheritFromAResolvedOneAndTheAgentGetsTheInbound()
    {
        // Host propio, fuera del pool: la prueba deriva el host (WithWebHostBuilder) y enciende el encolado del bot.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var first = await InstagramConnectionAsync(f, "Instagram Ventas", InstagramAccountA);
        var second = await InstagramConnectionAsync(f, "Instagram Soporte", InstagramAccountB);
        var (member, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Beatriz", "advisor");
        await InstagramInboundAsync(f, InstagramAccountA, "m1");
        await AssignAsync(f, first, member, resolved: true, minutesAgo: 10);

        await InstagramInboundAsync(f, InstagramAccountB, "m2");

        Assert.Equal(string.Empty, await AssigneeOfAsync(f, second));
        Assert.Equal(0L, await InheritedEventsAsync(f, second));
        Assert.Equal(1L, await EnqueuedAsync(f, second));
    }

    [Fact]
    public async Task InstagramANewConversationInheritsFromAnOpenOneAndSkipsTheAgent()
    {
        // Host propio, fuera del pool: la prueba deriva el host (WithWebHostBuilder) y enciende el encolado del bot.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var first = await InstagramConnectionAsync(f, "Instagram Ventas", InstagramAccountA);
        var second = await InstagramConnectionAsync(f, "Instagram Soporte", InstagramAccountB);
        var (member, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Beatriz", "advisor");
        await InstagramInboundAsync(f, InstagramAccountA, "m1");
        await AssignAsync(f, first, member, resolved: false, minutesAgo: 10);

        await InstagramInboundAsync(f, InstagramAccountB, "m2");

        Assert.Equal(member.ToString(), await AssigneeOfAsync(f, second));
        Assert.Equal(1L, await InheritedEventsAsync(f, second));
        Assert.Equal(0L, await EnqueuedAsync(f, second));
    }

    [Fact]
    public async Task InstagramTheMostRecentResolvedOneLosesToAnOlderOpenOne()
    {
        // Host propio, fuera del pool: la prueba deriva el host (WithWebHostBuilder) y enciende el encolado del bot.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var first = await InstagramConnectionAsync(f, "Instagram Ventas", InstagramAccountA);
        var third = await InstagramConnectionAsync(f, "Instagram Cartera", InstagramAccountC);
        var second = await InstagramConnectionAsync(f, "Instagram Soporte", InstagramAccountB);
        var (resolvedOwner, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Beatriz", "advisor");
        var (openOwner, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Camilo", "advisor");
        await InstagramInboundAsync(f, InstagramAccountA, "m1");
        await InstagramInboundAsync(f, InstagramAccountC, "m2");
        await AssignAsync(f, first, resolvedOwner, resolved: true, minutesAgo: 1);
        await AssignAsync(f, third, openOwner, resolved: false, minutesAgo: 30);

        await InstagramInboundAsync(f, InstagramAccountB, "m3");

        Assert.Equal(openOwner.ToString(), await AssigneeOfAsync(f, second));
        Assert.Equal(1L, await InheritedEventsAsync(f, second));
        Assert.Equal(0L, await EnqueuedAsync(f, second));
    }
}
