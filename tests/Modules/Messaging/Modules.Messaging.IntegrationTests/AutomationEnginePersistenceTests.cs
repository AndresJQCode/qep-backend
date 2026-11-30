using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Npgsql;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-10-21 §4.2 contra Postgres: la autoría de chatbot en <c>messages</c>, el chatbot obligatorio de una conversación
/// con asistente y la clave de <c>automation_inbox</c>. Los CHECK se comprueban por nombre de constraint.</summary>
public sealed class AutomationEnginePersistenceTests
{
    private const string InsertMessage =
        """
        INSERT INTO messaging.messages (id, conversation_id, tenant_id, connection_id, occurred_at, direction, kind, status, text, sent_by_kind, sent_by_chatbot_id, sent_by_member_id, created_at)
        VALUES (@id, @conversationId, @tenantId, @connectionId, now(), 2, 1, 1, 'hola', @kind, @chatbotId, @memberId, now())
        """;

    private static async Task<(string ConnectionString, Guid ConversationId, Guid TenantId, Guid ConnectionId)> SeedAsync(TestDatabase database)
    {
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.CreateVersion7();
        var connectionId = Guid.CreateVersion7();
        var conversationId = await SeedConversationAsync(factory, tenantId, connectionId, "573001234567");
        return (connectionString, conversationId, tenantId, connectionId);
    }

    private static Task<int> InsertMessageAsync(
        string connectionString, Guid conversationId, Guid tenantId, Guid connectionId, short kind, Guid? chatbotId, Guid? memberId) =>
        ExecuteAsync(connectionString, InsertMessage,
            ("id", Guid.CreateVersion7()), ("conversationId", conversationId), ("tenantId", tenantId), ("connectionId", connectionId),
            ("kind", kind), ("chatbotId", (object?)chatbotId ?? DBNull.Value), ("memberId", (object?)memberId ?? DBNull.Value));

    private static Task<int> InsertInboxAsync(string connectionString, Guid messageId, Guid conversationId, Guid tenantId, Guid connectionId) =>
        ExecuteAsync(connectionString,
            "INSERT INTO messaging.automation_inbox (message_id, tenant_id, connection_id, conversation_id, opened, created_at, next_attempt_at) VALUES (@m, @t, @c, @v, true, now(), now())",
            ("m", messageId), ("t", tenantId), ("c", connectionId), ("v", conversationId));

    [Fact]
    public async Task AChatbotMessageWithoutChatbotIdIsRejected()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var (connectionString, conversationId, tenantId, connectionId) = await SeedAsync(database);

        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertMessageAsync(connectionString, conversationId, tenantId, connectionId, kind: 2, chatbotId: null, memberId: null));

        Assert.Equal("CK_messages_sent_by_chatbot", error.ConstraintName);
    }

    [Fact]
    public async Task AChatbotMessageCannotAlsoHaveAMember()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var (connectionString, conversationId, tenantId, connectionId) = await SeedAsync(database);

        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertMessageAsync(connectionString, conversationId, tenantId, connectionId, kind: 2, chatbotId: Guid.CreateVersion7(), memberId: Guid.CreateVersion7()));

        Assert.Equal("CK_messages_sent_by_one", error.ConstraintName);
    }

    [Fact]
    public async Task AnActiveConversationNeedsAChatbotId()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var (connectionString, conversationId, _, _) = await SeedAsync(database);

        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connectionString,
            "UPDATE messaging.conversations SET automation_status = 'Active', automation_started_at = now(), automation_chatbot_id = NULL WHERE id = @id",
            ("id", conversationId)));

        Assert.Equal("CK_conversations_automation_bot", error.ConstraintName);
    }

    [Fact]
    public async Task TheInboxKeysByMessageId()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var (connectionString, conversationId, tenantId, connectionId) = await SeedAsync(database);
        var messageId = Guid.CreateVersion7();
        await InsertInboxAsync(connectionString, messageId, conversationId, tenantId, connectionId);

        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertInboxAsync(connectionString, messageId, conversationId, tenantId, connectionId));

        Assert.Equal("23505", error.SqlState);
    }

    [Fact]
    public async Task ExistingMessagesDefaultToMemberKind()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var (connectionString, conversationId, tenantId, connectionId) = await SeedAsync(database);
        var messageId = await SeedOutboundAsync(connectionString, conversationId, tenantId, connectionId, "wamid.1");

        Assert.Equal(1, await ScalarAsync<short>(connectionString, "SELECT sent_by_kind FROM messaging.messages WHERE id = @id", ("id", messageId)));
    }

    [Fact]
    public async Task LinkCustomerFillsOnlyAnEmptyCustomerAndWritesTheEvent()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var (connectionString, conversationId, tenantId, _) = await SeedAsync(database);
        // El mismo host que ya sembró SeedAsync: un préstamo da uno solo (pedir otro con FactoryFor lanza).
        var factory = lease.Factory;
        // Clientes reales: colgar una conversación toma el candado del cliente y exige que exista (final review I-2a).
        var otherTenant = Guid.CreateVersion7();
        var first = await InsertCustomerAsync(connectionString, tenantId);
        var second = await InsertCustomerAsync(connectionString, tenantId);
        var foreign = await InsertCustomerAsync(connectionString, otherTenant);

        async Task<Guid?> LinkAsync(Guid tenant, Guid customer)
        {
            using var scope = factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IConversationRepository>()
                .LinkCustomerAsync(tenant, conversationId, customer, created: true, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        }

        Assert.Equal(first, await LinkAsync(tenantId, first));
        Assert.Equal(first, await ScalarAsync<Guid>(connectionString, "SELECT customer_id FROM messaging.conversations WHERE id = @id", ("id", conversationId)));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM messaging.messages WHERE direction = 3 AND details->>'type' = 'CustomerCreated'"));

        Assert.Equal(first, await LinkAsync(tenantId, second));
        Assert.Equal(first, await ScalarAsync<Guid>(connectionString, "SELECT customer_id FROM messaging.conversations WHERE id = @id", ("id", conversationId)));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 3"));

        // Otro tenant (con su propio cliente) no ve la conversación.
        Assert.Null(await LinkAsync(otherTenant, foreign));
    }

    private static async Task<Guid> InsertCustomerAsync(string connectionString, Guid tenantId)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(connectionString,
            """
            INSERT INTO customers.customers (id, tenant_id, name, is_active, with_retention, vat_surplus, version, created_at, updated_at, completeness)
            VALUES (@id, @tenant, 'Cliente de prueba', true, false, false, 1, now(), now(), 'Incomplete')
            """,
            ("id", id), ("tenant", tenantId));
        return id;
    }
}
