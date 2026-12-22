using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure;
using Npgsql;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// El montaje común de las carreras de Mensajería contra el candado de un cliente (borrado y fusión): un host con una conexión de
/// WhatsApp, el candado exclusivo del cliente tomado a mano, el calentamiento y el reintento de lo que quedó pendiente.
/// </summary>
internal static class CustomerReferenceRaceRig
{
    public const string PhoneNumberId = "111";
    public const string WaId = "573001112233";
    public const string WarmUpWaId = "573009998877";
    public static readonly TimeSpan NoAnswerWindow = TimeSpan.FromMilliseconds(500);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public sealed record Fixture(QepApiFactory Factory, string ConnectionString, RegisteredTenant Tenant, Guid ConnectionId, HttpClient Webhook)
        : IDisposable
    {
        public void Dispose()
        {
            Webhook.Dispose();
            Factory.Dispose();
        }
    }

    public static async Task<Fixture> ArrangeAsync(TestDatabase database)
    {
        var connectionString = database.GetConnectionString();
        var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Ventas", PhoneNumberId, "222");
        return new Fixture(factory, connectionString, tenant, connectionId, factory.CreateClient());
    }

    public static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> HoldExclusiveAsync(
        string connectionString, Guid tenantId, Guid customerId)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction);
        command.Parameters.AddWithValue("key", CustomerReferenceLock.KeyFor(tenantId, customerId));
        await command.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    public static async Task PostAndDrainAsync(Fixture f, string json)
    {
        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(f.Webhook, json)).StatusCode);
        await DrainDeliveriesAsync(f.Factory);
    }

    /// <summary>Lo que quedó para reintento vuelve a estar disponible ya, sin esperar el lease.</summary>
    public static async Task RetryNowAsync(Fixture f)
    {
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.webhook_deliveries SET claimed_until = NULL WHERE processed_at IS NULL");
        await DrainDeliveriesAsync(f.Factory);
    }

    public static string CampaignCatalog(string category) => $$$"""
        {"data":[
          {"id":"1","name":"promo","language":"es","status":"APPROVED","category":"{{{category}}}",
           "components":[{"type":"BODY","text":"Hola {{1}}"}]}
        ]}
        """;

    /// <summary>Crea y lanza una campaña de plantilla para el cliente, con la audiencia congelada a mano para que el worker no la vuelva
    /// a congelar; devuelve su id. El catálogo de plantillas de Meta queda respondido con la categoría pedida (MARKETING por defecto).</summary>
    public static async Task<Guid> LaunchCampaignAsync(Fixture f, Guid customerId, string category = "MARKETING")
    {
        f.Factory.MetaHandler.Respond("/222/message_templates", HttpStatusCode.OK, CampaignCatalog(category));
        using var client = CreateClient(f.Factory, f.Tenant.OwnerUserId, f.Tenant.TenantId, CampaignPermissions);
        var url = $"/api/v1/tenants/{f.Tenant.TenantId}/messaging/campaigns";
        var created = await SendAsync(client, HttpMethod.Post, url, new
        {
            name = "Promo",
            connectionId = f.ConnectionId,
            template = new { name = "promo", language = "es" },
            parameters = new Dictionary<string, object> { ["1"] = new { source = "customerName" } },
            audience = new { tagIds = Array.Empty<Guid>(), customerIds = new[] { customerId } },
            scheduledAt = (string?)null,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var campaignId = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Post, $"{url}/{campaignId}/launch", new { expectedVersion = 1 })).StatusCode);
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.campaigns SET audience_frozen_at = now() WHERE id = @id", ("id", campaignId));
        return campaignId;
    }

    /// <summary>Un destinatario en reintento: su conversación y su mensaje.</summary>
    public sealed record RetriedRecipient(Guid RecipientId, Guid ConversationId, Guid MessageId);

    /// <summary>Una conversación del teléfono de <see cref="WaId"/> que ya es del cliente dado (la que una carrera vieja dejó en él).</summary>
    public static async Task<Guid> SeedConversationOfAsync(Fixture f, Guid customerId)
    {
        var conversationId = await SeedConversationAsync(f.Factory, f.Tenant.TenantId, f.ConnectionId, WaId);
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET customer_id = @customerId WHERE id = @id",
            ("customerId", customerId), ("id", conversationId));
        return conversationId;
    }

    /// <summary>Un destinatario de campaña que ya tiene su mensaje y su conversación (Meta no lo entregó la primera vez) y está <c>Pending</c> otra
    /// vez, para que el despacho lo reenvíe por el camino que reusa los dos. La conversación es del cliente y el mensaje quedó <c>Failed</c>, sin
    /// confirmar.</summary>
    public static async Task<RetriedRecipient> SeedRetriedRecipientAsync(Fixture f, Guid customerId)
    {
        var conversationId = await SeedConversationOfAsync(f, customerId);
        var campaignId = await LaunchCampaignAsync(f, customerId);
        var recipientId = Guid.CreateVersion7();
        var messageId = Guid.CreateVersion7();
        await ExecuteAsync(f.ConnectionString,
            """
            INSERT INTO messaging.messages (id, conversation_id, tenant_id, connection_id, occurred_at, direction, kind, status, client_id, created_at)
            VALUES (@message, @conversation, @tenant, @connection, now(), 2, 1, 4, @recipient, now());
            INSERT INTO messaging.campaign_recipients (id, campaign_id, tenant_id, customer_id, customer_name, wa_id, status, attempts, next_attempt_at,
                message_id, conversation_id)
            VALUES (@recipient, @campaign, @tenant, @customer, 'Laura', @wa, 'Pending', 1, now() - interval '1 hour', @message, @conversation);
            """,
            ("message", messageId), ("conversation", conversationId), ("tenant", f.Tenant.TenantId), ("connection", f.ConnectionId),
            ("recipient", recipientId), ("campaign", campaignId), ("customer", customerId), ("wa", WaId));
        return new RetriedRecipient(recipientId, conversationId, messageId);
    }
}
