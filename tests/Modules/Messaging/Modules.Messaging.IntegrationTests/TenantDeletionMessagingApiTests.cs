using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Automations.Api;
using Modules.Automations.Application;
using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Modules.Messaging.Application;
using Modules.Support.Application;
using Modules.Tenancy.Infrastructure;
using Qep.Testing;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;
using Seeded = Modules.Messaging.IntegrationTests.MessagingTenantDataPurgerTests.Seeded;
using SwitchableBucket = Modules.Messaging.IntegrationTests.MessagingTenantDataPurgerTests.SwitchableBucket;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 (mensajería), criterios 1, 2 y 3 de punta a punta: una empresa con conversaciones (un medio copiado y un documento
/// programado), un chatbot y un agente de IA conectados, una conexión de Siigo y un ticket de soporte se elimina por la consola del operador
/// sin <c>deletion_unsupported_data</c>, con sus archivos de <c>messaging/…</c>, y la testigo queda igual. Después, el mismo número de
/// WhatsApp (todavía en la caché de rutas) no vuelve a crear nada de esa empresa.
/// </summary>
public sealed class TenantDeletionMessagingApiTests
{
    private static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000c0de");

    private static readonly string[] OperatorPermissions =
        ["operator.tenants.read", "operator.tenants.manage", "operator.tenants.delete"];

    private const string Flow = """
        { "schema": 1, "start": { "firstNodeId": "n1" }, "variables": [],
          "nodes": [
            { "id": "n1", "kind": "message", "title": "Bienvenida", "text": "Hola, bienvenido.", "outputs": { "next": "n2" } },
            { "id": "n2", "kind": "resolve", "title": "Listo" }
          ] }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ATenantWithConversationsBotsIntegrationsAndTicketsIsDeletedWithItsFiles()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var (factory, host, bucket) = Arrange(connectionString);
        using var _factory = factory;
        using var _host = host;
        var tenant = await SeedAsync(factory, host, connectionString, "111", "222", "113", "224");
        var witness = await SeedAsync(factory, host, connectionString, "333", "444", "335", "446");
        Assert.NotEmpty(MessagingTenantDataPurgerTests.KeysOf(bucket, tenant.TenantId));
        var witnessKeys = MessagingTenantDataPurgerTests.KeysOf(bucket, witness.TenantId);
        var witnessRows = await FingerprintAsync(host, connectionString, witness.TenantId);

        await DeleteTenantAsync(host, connectionString, tenant.TenantId);

        Assert.Equal("Completed", await ScalarAsync<string>(
            connectionString, "SELECT status FROM tenancy.tenant_deletions WHERE tenant_id = @t", ("t", tenant.TenantId)));
        using (var scope = host.Services.CreateScope())
        {
            foreach (var purger in scope.ServiceProvider.GetServices<ITenantDataPurger>())
            {
                Assert.All(
                    await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant.TenantId, keyWithColumn: true),
                    row => Assert.True(row.Value == 0, $"{purger.Source}: {row.Key} kept {row.Value}"));
            }
        }

        Assert.Empty(MessagingTenantDataPurgerTests.KeysOf(bucket, tenant.TenantId));
        Assert.Equal(witnessKeys, MessagingTenantDataPurgerTests.KeysOf(bucket, witness.TenantId));
        Assert.Empty(TenantDataPurgerRows.Changed(witnessRows, await FingerprintAsync(host, connectionString, witness.TenantId)));
        Assert.Equal(1L, await CountAsync(
            connectionString,
            "SELECT count(*) FROM audit.entries WHERE tenant_id = @t AND action = 'tenancy.tenant.deleted'",
            ("t", tenant.TenantId)));
    }

    /// <summary>Spec 2026-12-10, criterios 1, 2 y 3 de punta a punta: la empresa tiene su línea en la WABA 222 y el bot en la 224, que
    /// la testigo también usa. Meta rechaza la baja de la 222 con un 500; la empresa se elimina igual, el registro dice qué WABA no se
    /// pudo dar de baja y la compartida no se toca.</summary>
    [Fact]
    public async Task ATenantIsDeletedEvenWhenMetaRefusesAndTheRecordSaysWhich()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var (factory, host, _) = Arrange(connectionString);
        using var _factory = factory;
        using var _host = host;
        var tenant = await SeedAsync(factory, host, connectionString, "111", "222", "113", "224");
        var witness = await SeedAsync(factory, host, connectionString, "333", "444", "335", "224");
        var witnessConnections = await CountAsync(
            connectionString, "SELECT count(*) FROM integrations.connections WHERE tenant_id = @t", ("t", witness.TenantId));
        var witnessRoutes = await CountAsync(
            connectionString, "SELECT count(*) FROM integrations.connection_routes WHERE tenant_id = @t", ("t", witness.TenantId));
        factory.MetaHandler.RespondWith("/222/subscribed_apps", request => request.Method == HttpMethod.Delete
            ? FakeMetaGraphHandler.Json(HttpStatusCode.InternalServerError, "{}")
            : FakeMetaGraphHandler.Json(HttpStatusCode.OK, """{"success":true}"""));

        await DeleteTenantAsync(host, connectionString, tenant.TenantId);

        Assert.Equal("Completed", await ScalarAsync<string>(
            connectionString, "SELECT status FROM tenancy.tenant_deletions WHERE tenant_id = @t", ("t", tenant.TenantId)));
        using (var record = JsonDocument.Parse(await ScalarAsync<string>(
            connectionString,
            "SELECT provider_offboarding::text FROM tenancy.tenant_deletions WHERE tenant_id = @t",
            ("t", tenant.TenantId))))
        {
            Assert.Equal(
                [("whatsapp-cloud", "222", "Failed", "http_500"), ("whatsapp-cloud", "224", "KeptShared", (string?)null)],
                record.RootElement.EnumerateArray().Select(entry => (
                    entry.GetProperty("Provider").GetString(),
                    entry.GetProperty("Account").GetString(),
                    entry.GetProperty("Outcome").GetString(),
                    entry.GetProperty("Reason").GetString())));
        }

        var unsubscribe = Assert.Single(factory.MetaHandler.Requests, request => request.Method == HttpMethod.Delete);
        Assert.EndsWith("/222/subscribed_apps", unsubscribe.Uri!.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal(0L, await CountAsync(
            connectionString, "SELECT count(*) FROM integrations.connections WHERE tenant_id = @t", ("t", tenant.TenantId)));
        Assert.Equal(witnessConnections, await CountAsync(
            connectionString, "SELECT count(*) FROM integrations.connections WHERE tenant_id = @t", ("t", witness.TenantId)));
        Assert.Equal(witnessRoutes, await CountAsync(
            connectionString, "SELECT count(*) FROM integrations.connection_routes WHERE tenant_id = @t", ("t", witness.TenantId)));
    }

    [Fact]
    public async Task ThePreviewCountsTheConversations()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var (factory, host, _) = Arrange(connectionString);
        using var _factory = factory;
        using var _host = host;
        var tenant = await SeedAsync(factory, host, connectionString, "111", "222", "113", "224");
        await SeedAsync(factory, host, connectionString, "333", "444", "335", "446");
        using var client = CreateClient(host, Guid.CreateVersion7(), OperatorTenantId, OperatorPermissions);

        var preview = await client.GetFromJsonAsync<JsonElement>(OperatorUrl($"tenants/{tenant.TenantId}/deletion-preview"), Ct);

        // La siembra abre dos conversaciones (el medio y el texto del programado); la de la testigo no cuenta.
        Assert.Equal(2, preview.GetProperty("conversations").GetInt32());
        Assert.Equal(0, preview.GetProperty("payrollPeriods").GetInt32());
    }

    /// <summary>La ruta del número sigue en la caché de 60 s del webhook después de que el purgador de Integrations borró la conexión: el
    /// entrante se descarta con <c>tenant_deleted</c> y no vuelve a abrir la conversación ni el cliente.</summary>
    [Fact]
    public async Task AWebhookAfterTheTenantWasDeletedCreatesNothing()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var (factory, host, _) = Arrange(connectionString);
        using var _factory = factory;
        using var _host = host;
        var tenant = await SeedAsync(factory, host, connectionString, "111", "222", "113", "224");
        await DeleteTenantAsync(host, connectionString, tenant.TenantId);

        using (var anonymous = host.CreateClient())
        {
            Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(anonymous, MetaPayloads.InboundText(
                "111", "573011100002", "wamid.after", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "¿siguen ahí?"))).StatusCode);
        }

        await DrainDeliveriesAsync(host);

        Assert.All(
            await FingerprintAsync(host, connectionString, tenant.TenantId), row => Assert.True(row.Value == "0:", $"{row.Key} has {row.Value}"));
        Assert.Equal(0L, await CountAsync(
            connectionString, "SELECT count(*) FROM customers.customers WHERE tenant_id = @t", ("t", tenant.TenantId)));
    }

    // El host de MessagingTenantDataPurgerTests (el bucket en memoria y el medio de Meta), con el operador y sin el worker de la
    // eliminación: la prueba decide cuándo pasa (DrainAsync).
    private static (QepApiFactory Factory, WebApplicationFactory<Program> Host, SwitchableBucket Bucket) Arrange(string connectionString) =>
        MessagingTenantDataPurgerTests.Arrange(
            connectionString,
            OperatorTenantId,
            services => services.Remove(services.Single(descriptor => descriptor.ImplementationType == typeof(TenantDeletionWorker))));

    /// <summary>
    /// Una empresa con lo de esta rebanada, cada cosa por la entrada de su módulo: las dos conversaciones de
    /// <see cref="MessagingTenantDataPurgerTests"/> (el medio copiado y el documento programado), un chatbot publicado en un segundo
    /// número, un agente de IA (por el repositorio de Ai, como <c>AutomationsApiHarness.SeedAgentAsync</c>), una conexión de Siigo y un ticket
    /// de soporte abierto desde la conversación del medio.
    /// </summary>
    private static async Task<Seeded> SeedAsync(
        QepApiFactory factory, WebApplicationFactory<Program> host, string connectionString, string phoneNumberId, string wabaId,
        string botPhoneNumberId, string botWabaId)
    {
        var seeded = await MessagingTenantDataPurgerTests.SeedConversationsAsync(factory, host, connectionString, phoneNumberId, wabaId);
        await DrainMediaAsync(host);
        var tenant = seeded.Tenant;
        foreach (var module in new[] { "automations", "ai", "support" })
        {
            await EnableModuleAsync(connectionString, tenant.TenantId, module);
        }

        var botConnection = await SeedWhatsAppConnectionAsync(host, tenant.TenantId, "Servicio", botPhoneNumberId, botWabaId);
        using (var client = CreateClient(
            host, tenant.OwnerUserId, tenant.TenantId, AutomationsPermissions.ChatbotRead, AutomationsPermissions.ChatbotManage))
        {
            await PublishChatbotAsync(client, tenant.TenantId, botConnection);
        }

        await SeedAgentAsync(host, tenant);
        await SeedSiigoConnectionAsync(host, tenant.TenantId);
        await OpenTicketAsync(host, connectionString, seeded);
        return seeded;
    }

    private static Task<int> EnableModuleAsync(string connectionString, Guid tenantId, string moduleKey) =>
        ExecuteAsync(
            connectionString,
            """
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
            VALUES (@tenantId, @key, now(), 'manual')
            ON CONFLICT (tenant_id, module_key) DO UPDATE SET status = 'active', status_changed_at = now()
            """,
            ("tenantId", tenantId), ("key", moduleKey));

    /// <summary>Crear, guardar el borrador y publicar, cada paso por la API de Automations con su <c>If-Match</c>, como
    /// <c>AutomationsApiHarness.PublishChatbotAsync</c>.</summary>
    private static async Task PublishChatbotAsync(HttpClient client, Guid tenantId, Guid connectionId)
    {
        var chatbots = $"/api/v1/tenants/{tenantId}/automations/chatbots";
        var created = await client.PostAsJsonAsync(
            chatbots,
            new CreateChatbotRequest("Servicio", "Atiende la línea de servicio.", "NewConversation", [], [connectionId], new ChatbotSourceRequest("blank", null, null, null)),
            Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var editor = (await created.Content.ReadFromJsonAsync<ChatbotEditorDto>(Ct))!;
        using var draft = new HttpRequestMessage(HttpMethod.Put, $"{chatbots}/{editor.Chatbot.Id}/draft")
        {
            Content = JsonContent.Create(new SaveDraftRequest(JsonDocument.Parse(Flow).RootElement, JsonDocument.Parse("{}").RootElement)),
        };
        draft.Headers.TryAddWithoutValidation("If-Match", $"\"{editor.Chatbot.Version}\"");
        var saved = await client.SendAsync(draft, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var version = (await saved.Content.ReadFromJsonAsync<DraftSavedDto>(Ct))!.Version;
        using var publish = new HttpRequestMessage(HttpMethod.Post, $"{chatbots}/{editor.Chatbot.Id}/publish");
        publish.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(publish, Ct)).StatusCode);
    }

    private static async Task SeedAgentAsync(WebApplicationFactory<Program> host, RegisteredTenant tenant)
    {
        using var scope = host.Services.CreateScope();
        var now = DateTimeOffset.UtcNow;
        var agent = Modules.Ai.Domain.Agent.Create(
            tenant.TenantId, "Ventas",
            Modules.Ai.Domain.AgentConfig.Default(new Modules.Ai.Domain.AgentModelRef("anthropic", "claude-sonnet-5-5")) with { Instructions = "Atiende." },
            tenant.OwnerUserId, now);
        agent.Publish([], tenant.OwnerUserId, now);
        scope.ServiceProvider.GetRequiredService<Modules.Ai.Application.IAgentRepository>().Add(agent);
        await scope.ServiceProvider.GetRequiredService<Modules.Ai.Application.IAiUnitOfWork>().SaveChangesAsync(Ct);
    }

    /// <summary>Una conexión de Siigo sin red, escrita por el repositorio de Integrations (como <c>IntegrationsTenantDataPurgerTests</c>).</summary>
    private static async Task SeedSiigoConnectionAsync(WebApplicationFactory<Program> host, Guid tenantId)
    {
        using var scope = host.Services.CreateScope();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        var connection = IntegrationConnection.Create(
            IntegrationProviders.Siigo,
            tenantId,
            "Siigo principal",
            new Dictionary<string, string> { [SiigoFieldKeys.Username] = "api@siigo-test.example.co" },
            new Dictionary<string, string> { [SiigoFieldKeys.AccessKey] = "siigo-access-key-sentinel" },
            protector.Protect,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(Ct);
    }

    /// <summary>El ticket que abre el asesor desde la conversación del medio (<c>POST /conversations/{id}/tickets</c>), con un tipo de los que
    /// provisiona Soporte.</summary>
    private static async Task OpenTicketAsync(WebApplicationFactory<Program> host, string connectionString, Seeded seeded)
    {
        var tenantId = seeded.TenantId;
        using (var scope = host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISupportProvisioner>().EnsureAsync(tenantId, Ct);
        }

        var typeId = await ScalarAsync<Guid>(
            connectionString, "SELECT id FROM support.ticket_types WHERE tenant_id = @t ORDER BY id LIMIT 1", ("t", tenantId));
        using var client = CreateClient(
            host, seeded.Tenant.OwnerUserId, tenantId, SupportPermissions.Read, SupportPermissions.Manage, MessagingPermissions.ConversationRead);
        var created = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/support/conversations/{seeded.MediaConversationId}/tickets",
            new CreateTicketFromConversationRequest(typeId, "Pedido sin llegar", "No ha llegado el pedido.", null),
            Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
    }

    private static string OperatorUrl(string path) => $"/api/v1/tenants/{OperatorTenantId}/operator/{path}";

    /// <summary>Lo que hace el operador (como <c>TenantDeletionLinkedApiTests.DeleteTenantAsync</c>): inactivar la empresa, pedir su
    /// eliminación y una pasada del worker. Falla si la solicitud responde otra cosa que 202 (por ejemplo
    /// <c>deletion_unsupported_data</c>) o si la empresa sigue en pie.</summary>
    private static async Task DeleteTenantAsync(WebApplicationFactory<Program> host, string connectionString, Guid tenantId)
    {
        using var operatorClient = CreateClient(host, Guid.CreateVersion7(), OperatorTenantId, OperatorPermissions);
        var detail = await operatorClient.GetFromJsonAsync<JsonElement>(OperatorUrl($"tenants/{tenantId}"), Ct);
        using var suspend = new HttpRequestMessage(HttpMethod.Post, OperatorUrl($"tenants/{tenantId}/status"))
        {
            Content = JsonContent.Create(new { status = "inactive", reason = "cancellation", note = (string?)null }),
        };
        suspend.Headers.TryAddWithoutValidation("If-Match", $"\"{detail.GetProperty("version").GetInt64()}\"");
        var suspended = await operatorClient.SendAsync(suspend, Ct);
        Assert.True(suspended.StatusCode == HttpStatusCode.OK, await suspended.Content.ReadAsStringAsync(Ct));
        var inactive = await suspended.Content.ReadFromJsonAsync<JsonElement>(Ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, OperatorUrl($"tenants/{tenantId}/deletion"))
        {
            Content = JsonContent.Create(new { confirmationSlug = inactive.GetProperty("slug").GetString(), note = "Empresa de pruebas" }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{inactive.GetProperty("version").GetInt64()}\"");
        var accepted = await operatorClient.SendAsync(request, Ct);
        Assert.True(accepted.StatusCode == HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync(Ct));

        await ActivatorUtilities.CreateInstance<TenantDeletionWorker>(host.Services).DrainAsync(Ct);

        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM tenancy.tenants WHERE id = @t", ("t", tenantId)));
    }

    /// <summary>Las filas de la empresa en todas las columnas de todos los purgadores del host (<see cref="TenantDataPurgerRows"/>).</summary>
    private static async Task<Dictionary<string, string>> FingerprintAsync(
        WebApplicationFactory<Program> host, string connectionString, Guid tenantId)
    {
        using var scope = host.Services.CreateScope();
        return await TenantDataPurgerRows.FingerprintAsync(
            connectionString, scope.ServiceProvider.GetServices<ITenantDataPurger>(), tenantId);
    }
}
