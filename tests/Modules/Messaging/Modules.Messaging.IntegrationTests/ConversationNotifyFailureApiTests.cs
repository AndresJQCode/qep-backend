using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-12-11 CA-2, caminos de marcar leída, no leída y no leída desde un mensaje: con el <c>pg_notify</c> caído después del
/// commit responden 204, el cambio queda guardado (se lee en la base y por la API) y, al marcar leída, el acuse a Meta sale igual.
/// Integración y no unitaria: esos caminos escriben por SQL atómico del repositorio, y simularlo sería inventar un doble de una pieza propia.</summary>
public sealed class ConversationNotifyFailureApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>El notificador que falla sólo cuando se le pide: la ingesta de la preparación usa el aviso de entrantes.</summary>
    private sealed class FailingNotifier : IMessagingNotifier
    {
        public volatile bool Fail;

        public int Attempts;

        public Task ConversationChangedAsync(Guid tenantId, Guid conversationId, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                Interlocked.Increment(ref Attempts);
                throw new InvalidOperationException("pg_notify caído");
            }

            return Task.CompletedTask;
        }

        public Task InboundMessageAsync(Guid tenantId, Guid conversationId, Guid messageId, Guid? assignedMemberId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed record Arranged(
        QepApiFactory Factory, string ConnectionString, RegisteredTenant Tenant, Guid ConversationId, long Version, HttpClient Client, FailingNotifier Notifier);

    private static async Task<Arranged> ArrangeAsync(TestDatabase database)
    {
        var connectionString = database.GetConnectionString();
        var factory = new QepApiFactory(connectionString);
        var notifier = new FailingNotifier();
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMessagingNotifier>(notifier)));
        var tenant = await RegisterTenantAsync(host);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        await SeedWhatsAppConnectionAsync(host, tenant.TenantId, "Ventas", "111", "222");
        using var anonymous = host.CreateClient();
        await PostWebhookAsync(anonymous, MetaPayloads.InboundText("111", "573001234567", "wamid.in", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60, "hola"));
        await DrainDeliveriesAsync(host);
        var client = CreateClient(host, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        var item = (await client.GetFromJsonAsync<JsonElement>(ConversationsUrl(tenant.TenantId), Ct)).GetProperty("items")[0];
        notifier.Fail = true;
        return new Arranged(factory, connectionString, tenant, item.GetProperty("id").GetGuid(), item.GetProperty("version").GetInt64(), client, notifier);
    }

    [Fact]
    public async Task MarkingReadIs204AndStillAcknowledgesToMetaWhenTheNotifierFails()
    {
        // Host propio, fuera del pool: la prueba deriva el host para sustituir el notificador (ConfigureTestServices), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        f.Factory.MetaHandler.Respond("/111/messages", HttpStatusCode.OK, """{"success":true}""");

        var response = await SendAsync(f.Client, HttpMethod.Post, $"{ConversationUrl(f.Tenant.TenantId, f.ConversationId)}/read");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, f.Notifier.Attempts);
        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT unread_count::bigint FROM messaging.conversations"));
        var page = await f.Client.GetFromJsonAsync<JsonElement>(ConversationsUrl(f.Tenant.TenantId), Ct);
        Assert.Equal(0, page.GetProperty("items")[0].GetProperty("unreadCount").GetInt32());
        var ack = Assert.Single(f.Factory.MetaHandler.Requests, request => request.Uri!.AbsolutePath.EndsWith("/111/messages", StringComparison.Ordinal));
        Assert.Contains("\"message_id\":\"wamid.in\"", ack.Body, StringComparison.Ordinal);
    }

    // Resolver necesita el repositorio de motivos, que no se simula en las unitarias (spec §7): va acá con el resto del grupo.
    [Fact]
    public async Task ResolvingIs200AndKeepsTheResolutionWhenTheNotifierFails()
    {
        // Host propio, fuera del pool: la prueba deriva el host para sustituir el notificador (ConfigureTestServices), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        f.Factory.MetaHandler.Respond("/111/messages", HttpStatusCode.OK, """{"success":true}""");

        var response = await SendAsync(f.Client, HttpMethod.Post, $"{ConversationUrl(f.Tenant.TenantId, f.ConversationId)}/resolve", ifMatch: $"\"{f.Version}\"");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, f.Notifier.Attempts);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Resolved", body.RootElement.GetProperty("status").GetString());
        // Guardado: la versión subió y el evento de resolución quedó en el hilo.
        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.conversations WHERE version > @v", ("v", f.Version)));
        var thread = await f.Client.GetFromJsonAsync<JsonElement>(MessagesUrl(f.Tenant.TenantId, f.ConversationId), Ct);
        Assert.Contains(
            thread.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "Event" && item.GetProperty("event").GetProperty("type").GetString() == "Resolved");
    }

    [Fact]
    public async Task MarkingUnreadIs204AndKeepsTheMarkWhenTheNotifierFails()
    {
        // Host propio, fuera del pool: la prueba deriva el host para sustituir el notificador (ConfigureTestServices), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET unread_count = 0");

        var response = await SendAsync(f.Client, HttpMethod.Post, $"{ConversationUrl(f.Tenant.TenantId, f.ConversationId)}/unread");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, f.Notifier.Attempts);
        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT unread_count::bigint FROM messaging.conversations"));
        var page = await f.Client.GetFromJsonAsync<JsonElement>(ConversationsUrl(f.Tenant.TenantId), Ct);
        Assert.Equal(1, page.GetProperty("items")[0].GetProperty("unreadCount").GetInt32());
    }

    [Fact]
    public async Task MarkingUnreadFromAMessageIs204AndKeepsTheMarkWhenTheNotifierFails()
    {
        // Host propio, fuera del pool: la prueba deriva el host para sustituir el notificador (ConfigureTestServices), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET unread_count = 0");
        var messageId = (await f.Client.GetFromJsonAsync<JsonElement>(MessagesUrl(f.Tenant.TenantId, f.ConversationId), Ct)).GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("direction").GetString() == "Inbound").GetProperty("id").GetGuid();

        var response = await SendAsync(f.Client, HttpMethod.Post, $"{ConversationUrl(f.Tenant.TenantId, f.ConversationId)}/messages/{messageId}/unread");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, f.Notifier.Attempts);
        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT unread_count::bigint FROM messaging.conversations"));
        var page = await f.Client.GetFromJsonAsync<JsonElement>(ConversationsUrl(f.Tenant.TenantId), Ct);
        Assert.Equal(1, page.GetProperty("items")[0].GetProperty("unreadCount").GetInt32());
    }
}
