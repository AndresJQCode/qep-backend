using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Modules.Messaging.Infrastructure.Persistence;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-10-21 §4 y §6: pausar y devolver al asistente con If-Match, sus eventos y auditoría, y la pausa que
/// causan tomar, transferir y responder.</summary>
[Collection(MessagingLoadGroup.Name)]
public sealed class ConversationAutomationApiTests
{
    private const string MetaSendOk = """{"messaging_product":"whatsapp","contacts":[{"input":"CO.1","user_id":"CO.1"}],"messages":[{"id":"wamid.out"}]}""";

    private sealed record Fixture(QepApiFactory Factory, string ConnectionString, RegisteredTenant Tenant, Guid ConversationId, Guid Owner, Guid Beatriz, Guid BeatrizUser, HttpClient Client);

    private static async Task<Fixture> ArrangeAsync(TestDatabase database)
    {
        var connectionString = database.GetConnectionString();
        var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Ventas", "111", "222");
        using (var anonymous = factory.CreateClient())
        {
            await PostWebhookAsync(anonymous, MetaPayloads.Inbound("111", "CO.1", null, "wamid.1", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60, "hola"));
            await DrainDeliveriesAsync(factory);
        }

        var (beatriz, beatrizUser) = await SeedMemberAsync(connectionString, tenant.TenantId, "Beatriz", "advisor");
        var conversationId = await ScalarAsync<Guid>(connectionString, "SELECT id FROM messaging.conversations");
        await ActivateAutomationAsync(connectionString, conversationId, Guid.CreateVersion7());
        return new Fixture(factory, connectionString, tenant, conversationId, await OwnerMembershipIdAsync(connectionString, tenant), beatriz, beatrizUser,
            CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions));
    }

    private static string ActionUrl(Fixture f, string action) => $"{ConversationUrl(f.Tenant.TenantId, f.ConversationId)}/{action}";

    private static Task<long> VersionAsync(Fixture f) => ScalarAsync<long>(f.ConnectionString, "SELECT version FROM messaging.conversations");

    private static Task<HttpResponseMessage> ActAsync(Fixture f, HttpClient client, string action, long version, object? body = null) =>
        SendAsync(client, HttpMethod.Post, ActionUrl(f, action), body, $"\"{version}\"");

    private static Task<long> AuditAsync(Fixture f, string action) =>
        CountAsync(f.ConnectionString, "SELECT count(*) FROM audit.entries WHERE action = @a", ("a", action));

    private static Task<long> EventsAsync(Fixture f, string type) =>
        CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.messages WHERE direction = 3 AND details->>'type' = @t", ("t", type));

    // Orden del hilo: dos eventos del mismo cambio deben leerse en el orden en que ocurrieron.
    private static Task<string> EventTypesAsync(Fixture f) =>
        ScalarAsync<string>(f.ConnectionString, "SELECT string_agg(details->>'type', ',' ORDER BY occurred_at, id) FROM messaging.messages WHERE direction = 3 AND details->>'type' <> 'CustomerCreated'");

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

    [Fact]
    public async Task TheSummaryCarriesChatbotAndStep()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var chatbotId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT automation_chatbot_id FROM messaging.conversations WHERE id = @id", ("id", f.ConversationId));
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET automation_step = 'Número de documento' WHERE id = @id", ("id", f.ConversationId));

        var response = await SendAsync(f.Client, HttpMethod.Get, ConversationUrl(f.Tenant.TenantId, f.ConversationId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var automation = (await ReadAsync(response)).GetProperty("automation");
        Assert.Equal(chatbotId, automation.GetProperty("chatbotId").GetGuid());
        Assert.Equal("Número de documento", automation.GetProperty("stepTitle").GetString());
        Assert.Equal("Chatbot", automation.GetProperty("chatbotName").GetString());
    }

    [Fact]
    public async Task RecordBySystemWritesASystemActor()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        await using (var scope = f.Factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IMessagingAuditRecorder>()
                .RecordBySystem(f.Tenant.TenantId, "messaging.conversation.automation_ended", f.ConversationId, DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<MessagingDbContext>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(1L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM audit.entries WHERE action = 'messaging.conversation.automation_ended' AND resource_id = @id AND actor_type = 'System' AND actor_id = @empty",
            ("id", f.ConversationId.ToString()), ("empty", Guid.Empty)));
    }

    [Fact]
    public async Task WithoutIfMatchIs428AndAStaleVersionIs412()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        var missing = await SendAsync(f.Client, HttpMethod.Post, ActionUrl(f, "automation/pause"));
        var stale = await ActAsync(f, f.Client, "automation/resume", await VersionAsync(f) - 1);

        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
    }

    [Fact]
    public async Task PausingManuallyRecordsTheEventTheAuditAndTheActor()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        var response = await ActAsync(f, f.Client, "automation/pause", await VersionAsync(f));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var automation = (await ReadAsync(response)).GetProperty("automation");
        Assert.Equal(("Paused", "Manual"), (automation.GetProperty("status").GetString(), automation.GetProperty("pauseReason").GetString()));
        Assert.Equal(f.Owner, automation.GetProperty("pausedBy").GetProperty("memberId").GetGuid());
        var messages = await SendAsync(f.Client, HttpMethod.Get, MessagesUrl(f.Tenant.TenantId, f.ConversationId));
        Assert.Contains("AutomationPaused", await messages.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Manual", await ScalarAsync<string>(f.ConnectionString,
            "SELECT details->>'pauseReason' FROM messaging.messages WHERE details->>'type' = 'AutomationPaused'"));
        Assert.Equal(1L, await AuditAsync(f, "messaging.conversation.automation_paused"));
    }

    [Fact]
    public async Task PausingTwiceIsAlreadyPausedAndANoneConversationIsNotAvailable()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        await ActAsync(f, f.Client, "automation/pause", await VersionAsync(f));
        var twice = await ActAsync(f, f.Client, "automation/pause", await VersionAsync(f));
        await ExecuteAsync(f.ConnectionString,
            "UPDATE messaging.conversations SET automation_status='None', automation_started_at=NULL, automation_paused_at=NULL, automation_paused_by_member_id=NULL, automation_pause_reason=NULL, version=version+1 WHERE id = @id",
            ("id", f.ConversationId));
        var none = await ActAsync(f, f.Client, "automation/pause", await VersionAsync(f));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, twice.StatusCode);
        Assert.Equal("messaging.automation.already_paused", (await ProblemAsync(twice)).Code);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.StatusCode);
        Assert.Equal("messaging.automation.not_available", (await ProblemAsync(none)).Code);
    }

    [Fact]
    public async Task TakingPausesWithAdvisorTookAndReleasingKeepsItPaused()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        var taken = await ActAsync(f, f.Client, "take", await VersionAsync(f));
        var automation = (await ReadAsync(taken)).GetProperty("automation");
        var released = await ActAsync(f, f.Client, "release", await VersionAsync(f));

        Assert.Equal(("Paused", "AdvisorTook"), (automation.GetProperty("status").GetString(), automation.GetProperty("pauseReason").GetString()));
        Assert.Equal("Taken,AutomationPaused,Released", await EventTypesAsync(f));
        Assert.Equal("Paused", (await ReadAsync(released)).GetProperty("automation").GetProperty("status").GetString());
        Assert.Equal(1L, await AuditAsync(f, "messaging.conversation.taken"));
        Assert.Equal(1L, await AuditAsync(f, "messaging.conversation.automation_paused"));
    }

    [Fact]
    public async Task ResumingWithAnAssigneeReleasesAndReactivates()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await ActAsync(f, f.Client, "take", await VersionAsync(f));

        var response = await ActAsync(f, f.Client, "automation/resume", await VersionAsync(f));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadAsync(response);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("assignedTo").ValueKind);
        Assert.Equal("Active", body.GetProperty("automation").GetProperty("status").GetString());
        Assert.Equal("Taken,AutomationPaused,Released,AutomationResumed", await EventTypesAsync(f));
        Assert.Equal(1L, await AuditAsync(f, "messaging.conversation.automation_resumed"));
        Assert.Equal(1L, await AuditAsync(f, "messaging.conversation.released"));
    }

    [Fact]
    public async Task ResumingAResolvedConversationIsNotOpen()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await ActAsync(f, f.Client, "automation/pause", await VersionAsync(f));
        await ActAsync(f, f.Client, "resolve", await VersionAsync(f));

        var response = await ActAsync(f, f.Client, "automation/resume", await VersionAsync(f));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("messaging.conversation.not_open", (await ProblemAsync(response)).Code);
    }

    [Fact]
    public async Task PausingAResolvedConversationIsNotOpen()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await ActAsync(f, f.Client, "resolve", await VersionAsync(f));

        var response = await ActAsync(f, f.Client, "automation/pause", await VersionAsync(f));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("messaging.conversation.not_open", (await ProblemAsync(response)).Code);
    }

    [Fact]
    public async Task ResumingAnActiveConversationIsAlreadyActive()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        var response = await ActAsync(f, f.Client, "automation/resume", await VersionAsync(f));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("messaging.automation.already_active", (await ProblemAsync(response)).Code);
    }

    [Fact]
    public async Task ResolvingClearsTheAutomation()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        var resolved = await ActAsync(f, f.Client, "resolve", await VersionAsync(f));
        var reopened = await ActAsync(f, f.Client, "reopen", await VersionAsync(f));

        Assert.Equal(JsonValueKind.Null, (await ReadAsync(resolved)).GetProperty("automation").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(reopened)).GetProperty("automation").ValueKind);
    }

    // Review Focus 1: autoasignar sin pausar viola CK_conversations_automation_assignment (500).
    [Fact]
    public async Task SendingInAnActiveConversationAutoAssignsAndPausesIt()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        f.Factory.MetaHandler.Respond("/111/messages", HttpStatusCode.OK, MetaSendOk);

        var sent = await SendAsync(f.Client, HttpMethod.Post, MessagesUrl(f.Tenant.TenantId, f.ConversationId), new { clientId = Guid.CreateVersion7(), text = "hola" });

        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var summary = await ReadAsync(await SendAsync(f.Client, HttpMethod.Get, ConversationUrl(f.Tenant.TenantId, f.ConversationId)));
        Assert.Equal(f.Owner, summary.GetProperty("assignedTo").GetProperty("memberId").GetGuid());
        var automation = summary.GetProperty("automation");
        Assert.Equal(("Paused", "AdvisorReplied"), (automation.GetProperty("status").GetString(), automation.GetProperty("pauseReason").GetString()));
        Assert.Equal("AutoTaken,AutomationPaused", await EventTypesAsync(f));
        Assert.Equal(1L, await AuditAsync(f, "messaging.conversation.automation_paused"));
        Assert.Equal(1L, await AuditAsync(f, "messaging.conversation.auto_taken"));
    }

    [Fact]
    public async Task SendingAsTheAssigneeDoesNotWriteASecondPause()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        f.Factory.MetaHandler.Respond("/111/messages", HttpStatusCode.OK, MetaSendOk);
        await ActAsync(f, f.Client, "take", await VersionAsync(f));

        var sent = await SendAsync(f.Client, HttpMethod.Post, MessagesUrl(f.Tenant.TenantId, f.ConversationId), new { clientId = Guid.CreateVersion7(), text = "hola" });

        Assert.True(sent.IsSuccessStatusCode);
        Assert.Equal(1L, await EventsAsync(f, "AutomationPaused"));
    }

    // Spec 2026-11-03 D-6: una persona que toma, transfiere, resuelve, devuelve al asistente o responde sobre una conversación con asistente
    // deja una señal ReleaseRun en la misma transacción; el worker de Automations cierra con ella la corrida viva.
    private static Task<long> ReleaseRowsAsync(Fixture f) =>
        CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.automation_inbox WHERE kind = 'ReleaseRun' AND conversation_id = @id", ("id", f.ConversationId));

    private static async Task ClearAssistantAsync(Fixture f) =>
        await ExecuteAsync(f.ConnectionString,
            "UPDATE messaging.conversations SET automation_status='None', automation_started_at=NULL, automation_paused_at=NULL, automation_paused_by_member_id=NULL, automation_pause_reason=NULL, version=version+1 WHERE id = @id",
            ("id", f.ConversationId));

    [Fact]
    public async Task ResolvingAnAssistedConversationQueuesTheSignal()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        var response = await ActAsync(f, f.Client, "resolve", await VersionAsync(f));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await ReleaseRowsAsync(f));
        Assert.Equal(1L, await CountAsync(f.ConnectionString,
            """
            SELECT count(*) FROM messaging.automation_inbox AS inbox
             JOIN messaging.messages AS event ON event.direction = 3 AND event.details->>'type' = 'Resolved'
             WHERE inbox.kind = 'ReleaseRun' AND inbox.created_at = event.occurred_at
            """));
    }

    // Revisión final de agentes de IA, hallazgo 5: la señal de una conversación de un agente va a la cola de los agentes (bot_kind = 2), que
    // es la que cierra su sesión; con el default la reclamaba el motor de chatbots. Resolver borra el bot, así que se lee antes del cambio.
    private static async Task HandToAnAgentAsync(Fixture f) =>
        Assert.Equal(1, await ExecuteAsync(
            f.ConnectionString,
            "UPDATE messaging.conversations SET automation_chatbot_id = NULL, automation_bot_kind = 2, automation_agent_id = @agent, version = version + 1 WHERE id = @id",
            ("id", f.ConversationId), ("agent", Guid.CreateVersion7())));

    private static Task<string> ReleaseBotKindsAsync(Fixture f) =>
        ScalarAsync<string>(f.ConnectionString,
            "SELECT string_agg(bot_kind::text, ',') FROM messaging.automation_inbox WHERE kind = 'ReleaseRun' AND conversation_id = @id",
            ("id", f.ConversationId));

    [Theory]
    [InlineData("take")]
    [InlineData("resolve")]
    public async Task TheSignalOfAnAgentConversationGoesToTheAgentQueue(string action)
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await HandToAnAgentAsync(f);

        var response = await ActAsync(f, f.Client, action, await VersionAsync(f));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("2", await ReleaseBotKindsAsync(f));
    }

    [Fact]
    public async Task TheSignalOfAChatbotConversationStaysInTheChatbotQueue()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        await ActAsync(f, f.Client, "take", await VersionAsync(f));

        Assert.Equal("1", await ReleaseBotKindsAsync(f));
    }

    /// <summary>Spec 2026-11-17 (agente IA en chatbots): la conversación como la deja el chatbot al delegar en un agente (Mensajería, §5.3).</summary>
    private static async Task<Guid> DelegateToAnAgentAsync(Fixture f)
    {
        var delegationId = Guid.CreateVersion7();
        var chatbotId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT automation_chatbot_id FROM messaging.conversations WHERE id = @id", ("id", f.ConversationId));
        await ExecuteAsync(f.ConnectionString,
            """
            INSERT INTO messaging.bot_delegations (id, tenant_id, conversation_id, connection_id, chatbot_id, run_id, node_id, agent_id, brief, status, started_at)
            SELECT @d, tenant_id, id, connection_id, @chatbot, gen_random_uuid(), 'ai-agent-1', gen_random_uuid(), '{"objective":"x"}', 'Live', now()
              FROM messaging.conversations WHERE id = @id
            """,
            ("d", delegationId), ("chatbot", chatbotId), ("id", f.ConversationId));
        Assert.Equal(1, await ExecuteAsync(
            f.ConnectionString,
            "UPDATE messaging.conversations SET automation_chatbot_id = NULL, automation_bot_kind = 2, automation_agent_id = @agent, automation_delegation_id = @d, version = version + 1 WHERE id = @id",
            ("id", f.ConversationId), ("agent", Guid.CreateVersion7()), ("d", delegationId)));
        return delegationId;
    }

    // Spec 2026-11-17 §6.4: con una delegación viva la toma avisa a los dos bots (el agente cierra la sesión, el chatbot la corrida que espera en
    // el bloque), limpia la delegación de la conversación (o CK_conversations_delegation fallaría) y la interrumpe en el mismo guardado. Pausar
    // a mano no suelta la corrida sin delegación (D-6a); con ella, sí.
    [Theory]
    [InlineData("take")]
    [InlineData("resolve")]
    [InlineData("automation/pause")]
    public async Task TakingADelegatedConversationSignalsTheAgentAndTheChatbot(string action)
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var delegationId = await DelegateToAnAgentAsync(f);

        var response = await ActAsync(f, f.Client, action, await VersionAsync(f));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("1,2", await ScalarAsync<string>(f.ConnectionString,
            "SELECT string_agg(bot_kind::text, ',' ORDER BY bot_kind) FROM messaging.automation_inbox WHERE kind = 'ReleaseRun' AND conversation_id = @id",
            ("id", f.ConversationId)));
        Assert.Equal(0L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM messaging.conversations WHERE automation_delegation_id IS NOT NULL"));
        Assert.Equal("Interrupted", await ScalarAsync<string>(f.ConnectionString,
            "SELECT status FROM messaging.bot_delegations WHERE id = @d", ("d", delegationId)));
    }

    // Spec 2026-11-17 §7: el chip dice «Agente IA · desde el chatbot X». Un chatbot que ya no existe sale con el nombre de borrado.
    [Fact]
    public async Task ADelegatedConversationShowsTheChatbotThatDelegated()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        var chatbotId = await ScalarAsync<Guid>(f.ConnectionString, "SELECT automation_chatbot_id FROM messaging.conversations WHERE id = @id", ("id", f.ConversationId));
        await DelegateToAnAgentAsync(f);

        var response = await SendAsync(f.Client, HttpMethod.Get, ConversationUrl(f.Tenant.TenantId, f.ConversationId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bot = (await ReadAsync(response)).GetProperty("automationBot");
        Assert.Equal("agent", bot.GetProperty("kind").GetString());
        Assert.Equal(chatbotId, bot.GetProperty("delegatedBy").GetProperty("chatbotId").GetGuid());
        Assert.Equal("Chatbot", bot.GetProperty("delegatedBy").GetProperty("name").GetString());

        // Sin delegación (un agente que atiende la conexión por su cuenta) no hay «desde».
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET automation_delegation_id = NULL WHERE id = @id", ("id", f.ConversationId));
        var plain = await SendAsync(f.Client, HttpMethod.Get, ConversationUrl(f.Tenant.TenantId, f.ConversationId));
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(plain)).GetProperty("automationBot").GetProperty("delegatedBy").ValueKind);
    }

    [Fact]
    public async Task TakingQueuesTheSignalAndTakingAgainDoesNot()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        await ActAsync(f, f.Client, "take", await VersionAsync(f));
        var again = await ActAsync(f, f.Client, "take", await VersionAsync(f));

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1L, await ReleaseRowsAsync(f));
    }

    [Fact]
    public async Task TransferringQueuesTheSignal()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        var response = await ActAsync(f, f.Client, "transfer", await VersionAsync(f), new { memberId = f.Beatriz });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await ReleaseRowsAsync(f));
    }

    [Fact]
    public async Task ResumingQueuesTheSignal()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await ActAsync(f, f.Client, "take", await VersionAsync(f));

        var response = await ActAsync(f, f.Client, "automation/resume", await VersionAsync(f));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2L, await ReleaseRowsAsync(f));
    }

    // D-6a: pausar a mano no suelta la corrida; la pausa ya la deja esperando y el motor no la toca.
    [Fact]
    public async Task PausingDoesNotQueueTheReleaseSignal()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;

        await ActAsync(f, f.Client, "automation/pause", await VersionAsync(f));

        Assert.Equal(0L, await ReleaseRowsAsync(f));
    }

    [Fact]
    public async Task TakingAManuallyPausedConversationQueuesTheSignal()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await ActAsync(f, f.Client, "automation/pause", await VersionAsync(f));

        await ActAsync(f, f.Client, "take", await VersionAsync(f));

        Assert.Equal(1L, await ReleaseRowsAsync(f));
    }

    [Fact]
    public async Task ActionsWithoutAssistantQueueNothing()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        await ClearAssistantAsync(f);

        await ActAsync(f, f.Client, "take", await VersionAsync(f));
        await ActAsync(f, f.Client, "release", await VersionAsync(f));
        await ActAsync(f, f.Client, "transfer", await VersionAsync(f), new { memberId = f.Beatriz });
        var resolved = await ActAsync(f, f.Client, "resolve", await VersionAsync(f));

        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        Assert.Equal(0L, await ReleaseRowsAsync(f));
    }

    [Fact]
    public async Task AutoAssigningQueuesTheSignalInItsTransaction()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        f.Factory.MetaHandler.Respond("/111/messages", HttpStatusCode.OK, MetaSendOk);

        var sent = await SendAsync(f.Client, HttpMethod.Post, MessagesUrl(f.Tenant.TenantId, f.ConversationId), new { clientId = Guid.CreateVersion7(), text = "hola" });

        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1L, await ReleaseRowsAsync(f));
    }

    // Review Focus 4: el asistente pausado a mano sigue siendo un asistente; responder la autoasigna y debe soltar la corrida.
    [Fact]
    public async Task AutoAssigningAManuallyPausedConversationQueuesTheSignal()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        f.Factory.MetaHandler.Respond("/111/messages", HttpStatusCode.OK, MetaSendOk);
        await ActAsync(f, f.Client, "automation/pause", await VersionAsync(f));

        var sent = await SendAsync(f.Client, HttpMethod.Post, MessagesUrl(f.Tenant.TenantId, f.ConversationId), new { clientId = Guid.CreateVersion7(), text = "hola" });

        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1L, await ReleaseRowsAsync(f));
    }

    [Fact]
    public async Task AutoAssigningWithoutAssistantQueuesNothing()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var f = await ArrangeAsync(database);
        using var _ = f.Factory;
        f.Factory.MetaHandler.Respond("/111/messages", HttpStatusCode.OK, MetaSendOk);
        await ClearAssistantAsync(f);

        var sent = await SendAsync(f.Client, HttpMethod.Post, MessagesUrl(f.Tenant.TenantId, f.ConversationId), new { clientId = Guid.CreateVersion7(), text = "hola" });

        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0L, await ReleaseRowsAsync(f));
    }
}
