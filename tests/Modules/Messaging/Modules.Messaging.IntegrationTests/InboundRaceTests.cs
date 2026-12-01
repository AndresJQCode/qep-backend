using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-10-10 §9.4 (RF9): varias entregas del mismo BSUID nuevo procesadas a la vez por dos pasadas del
/// worker → un cliente, una conversación, todos los mensajes, cero errores.</summary>
[Collection(MessagingLoadGroup.Name)]
public sealed class InboundRaceTests
{
    [Fact]
    public async Task ConcurrentDeliveriesOfANewBsuidCreateOneCustomerAndOneConversation()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Ventas", "111", "222");
        using var anonymous = factory.CreateClient();
        const int Deliveries = 8;
        for (var index = 0; index < Deliveries; index++)
        {
            await PostWebhookAsync(anonymous, MetaPayloads.Inbound("111", "CO.RACE", null, $"wamid.{index}", 1760000000 + index, $"mensaje {index}"));
        }

        await Task.WhenAll(DrainDeliveriesAsync(factory), DrainDeliveriesAsync(factory), DrainDeliveriesAsync(factory));

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM customers.customers WHERE whatsapp_user_id = 'CO.RACE'"));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.conversations"));
        Assert.Equal((long)Deliveries, await CountAsync(connectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 1"));
        Assert.Equal((long)Deliveries, await CountAsync(connectionString, "SELECT count(*) FROM messaging.webhook_deliveries WHERE processed_at IS NOT NULL AND last_error IS NULL"));
        // Un solo evento de cliente. Su etiqueta puede ser CustomerLinked si la entrega que encontró el cliente ya creado
        // gana el INSERT de la conversación (decisión del controlador: cosmético, aceptado).
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.messages WHERE details->>'type' IN ('CustomerCreated', 'CustomerLinked')"));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM customers.customers"));
    }

    // Spec 2026-10-10 §9.5 (P5): una fila vieja (sin BSUID) con el teléfono, y entregas del mismo BSUID nuevo que llegan
    // unas con teléfono (adoptan la vieja) y otras sin él (crean por BSUID). Si la creación gana, la adopción choca con
    // IX_conversations_connection_user y se reintenta una vez: la segunda vuelta encuentra la nueva por BSUID.
    [Fact]
    public async Task AdoptionOfALegacyRowRacingCreationByBsuidEndsInOneConversationForTheBsuid()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Ventas", "111", "222");
        await SeedConversationAsync(factory, tenant.TenantId, connectionId, "573001234567");
        using var anonymous = factory.CreateClient();
        const int Deliveries = 8;
        for (var index = 0; index < Deliveries; index++)
        {
            var waId = index % 2 == 0 ? "573001234567" : null;
            await PostWebhookAsync(anonymous, MetaPayloads.Inbound("111", "CO.LEGACY", waId, $"wamid.{index}", 1760000000 + index, $"mensaje {index}"));
        }

        await Task.WhenAll(DrainDeliveriesAsync(factory), DrainDeliveriesAsync(factory), DrainDeliveriesAsync(factory));

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.conversations WHERE user_id = 'CO.LEGACY'"));
        Assert.Equal((long)Deliveries, await CountAsync(connectionString,
            "SELECT count(*) FROM messaging.messages m JOIN messaging.conversations c ON c.id = m.conversation_id WHERE m.direction = 1 AND c.user_id = 'CO.LEGACY'"));
        Assert.Equal((long)Deliveries, await CountAsync(connectionString, "SELECT count(*) FROM messaging.webhook_deliveries WHERE processed_at IS NOT NULL AND last_error IS NULL"));
    }

    // §9.5 (P5), la carrera de arriba con el orden forzado: otra entrega crea la conversación del BSUID (sin commitear) justo
    // después de que esta leyó la fila vieja; el UPDATE de la adopción espera ese INSERT y, al commitearse, choca con
    // IX_conversations_connection_user. El mensaje tiene que caer en la conversación nueva, en esta misma pasada.
    [Fact]
    public async Task AdoptionWaitingOnACreationByBsuidLandsInTheCreatedConversation()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Ventas", "111", "222");
        await SeedConversationAsync(factory, tenant.TenantId, connectionId, "573001234567");
        using var anonymous = factory.CreateClient();
        await PostWebhookAsync(anonymous, MetaPayloads.Inbound("111", "CO.LEGACY", "573001234567", "wamid.0", 1760000000, "mensaje 0"));

        var createdId = Guid.CreateVersion7();
        await RaceAgainstRivalAsync(factory, connectionString,
            """
            INSERT INTO messaging.conversations (id, tenant_id, connection_id, channel, user_id, status, unread_count, last_activity_at, created_at, updated_at, version)
            VALUES (@id, @tenant, @connection, 'WhatsApp', 'CO.LEGACY', 'Open', 0, now(), now(), now(), 1)
            """,
            ("id", createdId), ("tenant", tenant.TenantId), ("connection", connectionId));

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.conversations WHERE user_id = 'CO.LEGACY'"));
        Assert.Equal(1L, await CountAsync(connectionString,
            $"SELECT count(*) FROM messaging.messages WHERE direction = 1 AND conversation_id = '{createdId}'"));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.webhook_deliveries WHERE processed_at IS NOT NULL AND last_error IS NULL"));
    }

    // §9.5 (P5), entre dos adopciones: otra entrega con teléfono adopta la fila vieja (sin commitear) justo después de que esta la
    // leyó. El UPDATE de esta espera el candado de la fila y, al commitearse la otra, ya no la encuentra sin BSUID. No hubo borrado:
    // el mensaje tiene que caer en la conversación adoptada, en esta misma pasada, no esperar al reintento de la entrega.
    [Fact]
    public async Task AdoptionThatLosesTheLegacyRowToAnotherAdoptionLandsInTheAdoptedConversation()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Ventas", "111", "222");
        var legacyId = await SeedConversationAsync(factory, tenant.TenantId, connectionId, "573001234567");
        using var anonymous = factory.CreateClient();
        await PostWebhookAsync(anonymous, MetaPayloads.Inbound("111", "CO.LEGACY", "573001234567", "wamid.0", 1760000000, "mensaje 0"));

        await RaceAgainstRivalAsync(factory, connectionString,
            "UPDATE messaging.conversations SET user_id = 'CO.LEGACY' WHERE id = @id AND user_id IS NULL", ("id", legacyId));

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.conversations WHERE user_id = 'CO.LEGACY'"));
        Assert.Equal(1L, await CountAsync(connectionString,
            $"SELECT count(*) FROM messaging.messages WHERE direction = 1 AND conversation_id = '{legacyId}'"));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.webhook_deliveries WHERE processed_at IS NOT NULL AND last_error IS NULL"));
    }

    /// <summary>La otra pasada, en una transacción abierta: escribe, deja que el worker lea la fila vieja y se quede esperando el
    /// candado que esa escritura tiene, y recién entonces commitea. Así el orden de la carrera no depende de la carga.</summary>
    private static async Task RaceAgainstRivalAsync(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory, string connectionString, string rivalSql, params (string Name, object Value)[] parameters)
    {
        await using var rival = new Npgsql.NpgsqlConnection(connectionString);
        await rival.OpenAsync(Ct);
        await using var transaction = await rival.BeginTransactionAsync(Ct);
        await using (var command = new Npgsql.NpgsqlCommand(rivalSql, rival, transaction))
        {
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        var drain = DrainDeliveriesAsync(factory);
        await WaitForABlockedBackendAsync(connectionString);
        await transaction.CommitAsync(Ct);
        await drain;
    }

    private static async Task WaitForABlockedBackendAsync(string connectionString)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await CountAsync(connectionString, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") > 0)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("La adopción nunca quedó esperando el candado de la otra pasada.");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
