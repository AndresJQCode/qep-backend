using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.5 y §2.6, criterio 2: un webhook de Meta o un trabajo en cola de una empresa con la eliminación pedida
/// (<c>Running</c>) o terminada (<c>Completed</c>) no escribe ninguna fila de esa empresa, en ningún módulo, ni siquiera con la ruta
/// todavía en la caché de 60 s. La eliminación entra por el agregado <c>TenantDeletion</c>, y el host no corre el worker de la
/// eliminación: la tomaría por detrás y purgaría lo que la prueba compara.
/// </summary>
public sealed class TenantDeletionIntakeTests
{
    private const string PhoneNumberId = "111";
    private const string WabaId = "222";
    private const string FirstWaId = "573001110001";

    private const string Listing = """
        {"data":[{"id":"1407","name":"promo","language":"es","status":"PENDING","category":"MARKETING","parameter_format":"POSITIONAL",
                  "components":[{"type":"BODY","text":"Hola {{1}}"}]}]}
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static long NowSeconds => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    [Fact]
    public async Task AWhatsAppInboundOfATenantBeingDeletedCreatesNoRow()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(f.Host.Services, f.TenantId);
        var before = await FingerprintAsync(f, f.TenantId);

        await PostAndDrainAsync(f, MetaPayloads.InboundText(PhoneNumberId, "573001110002", "wamid.2", NowSeconds, "hola"));

        Assert.Equal(2L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.webhook_deliveries WHERE processed_at IS NOT NULL"));
        Assert.Equal(0L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM messaging.conversations WHERE tenant_id = @t AND wa_id = '573001110002'", ("t", f.TenantId)));
        Assert.Equal(0L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM customers.customers WHERE tenant_id = @t AND phone_e164 = '+573001110002'", ("t", f.TenantId)));
        Assert.Equal(1L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM messaging.automation_inbox WHERE tenant_id = @t", ("t", f.TenantId)));
        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.Contains((1L, "whatsapp", "tenant_deleted"), f.Recorder.Measurements);
    }

    /// <summary>Hoy los estados, el historial, los ecos, los contactos y los cambios de usuario se aplican aunque la conexión esté
    /// pausada o el módulo apagado; con la eliminación pedida, ninguno escribe. La huella compara cada fila, no sólo el conteo: un
    /// estado o una cuenta deshabilitada actualizan sin insertar.</summary>
    [Theory]
    [InlineData("status")]
    [InlineData("history")]
    [InlineData("echo")]
    [InlineData("contacts")]
    [InlineData("user_id_update")]
    [InlineData("account_update")]
    [InlineData("template_status")]
    public async Task EveryWhatsAppChangeOfATenantBeingDeletedWritesNothing(string change)
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        var payload = await PrepareChangeAsync(f, change);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(f.Host.Services, f.TenantId);
        var before = await FingerprintAsync(f, f.TenantId);

        await PostAndDrainAsync(f, payload);

        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.Contains(f.Recorder.Measurements, measurement => measurement is { Provider: "whatsapp", Reason: "tenant_deleted" });
    }

    [Fact]
    public async Task AnInstagramInboundOfATenantBeingDeletedCreatesNoRow()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var f = await ArrangeAsync(connectionString);
        await SeedInstagramConnectionAsync(f.Host, f.TenantId, "Instagram Ventas", InstagramPayloads.DefaultAccountId);
        f.Factory.MetaHandler.Respond(@"^/v24\.0/\d+\?", HttpStatusCode.OK, """{"name":"Laura Pérez","username":"laura.perez","id":"1"}""");
        await PostInstagramAndDrainAsync(f, InstagramPayloads.Text("m1", NowSeconds, "hola"));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId)));
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(f.Host.Services, f.TenantId);
        var before = await FingerprintAsync(f, f.TenantId);

        await PostInstagramAndDrainAsync(f, InstagramPayloads.Text("m2", NowSeconds, "hola", userId: "6543210987654321"));

        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId)));
        Assert.Equal(2L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.webhook_deliveries WHERE processed_at IS NOT NULL"));
        Assert.Contains((1L, "instagram", "tenant_deleted"), f.Recorder.Measurements);
    }

    /// <summary>La ruta sigue en la caché de <c>WebhookRouting</c> hasta 60 s después de que el purgador de Integrations borró la
    /// conexión: sin la guarda, el entrante abriría otra vez la conversación de una empresa que ya no existe.</summary>
    [Fact]
    public async Task AWebhookAfterTheDeletionCompletedCreatesNoRow()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        using (var scope = f.Host.Services.CreateScope())
        {
            foreach (var purger in scope.ServiceProvider.GetServices<ITenantDataPurger>()
                .Where(purger => purger.Source is "integrations" or "messaging"))
            {
                await purger.PurgeAsync(f.TenantId, Ct);
            }
        }

        await TenantDeletionTestSupport.RequestTenantDeletionAsync(f.Host.Services, f.TenantId, completed: true);
        var before = await FingerprintAsync(f, f.TenantId);

        await PostAndDrainAsync(f, MetaPayloads.InboundText(PhoneNumberId, FirstWaId, "wamid.after", NowSeconds, "¿siguen ahí?"));

        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId)));
        Assert.Contains((1L, "whatsapp", "tenant_deleted"), f.Recorder.Measurements);
    }

    // Q5: una campaña lanzada antes de la solicitud no congela su audiencia ni manda nada.
    [Fact]
    public async Task ACampaignOfATenantBeingDeletedSendsNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        f.Factory.MetaHandler.Respond($"/{WabaId}/message_templates", HttpStatusCode.OK, CampaignCatalog);
        f.Factory.MetaHandler.Respond($"/{PhoneNumberId}/messages", HttpStatusCode.OK, """{"messaging_product":"whatsapp","messages":[{"id":"wamid.campaign"}]}""");
        var customerId = await ScalarAsync<Guid>(
            f.ConnectionString, "SELECT customer_id FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId));
        using (var client = CreateClient(f.Host, f.Tenant.OwnerUserId, f.TenantId, [.. CampaignPermissions, .. ReadPermissions]))
        {
            var campaignsUrl = $"/api/v1/tenants/{f.TenantId}/messaging/campaigns";
            var created = await client.PostAsJsonAsync(campaignsUrl, new
            {
                name = "Promo",
                connectionId = f.ConnectionId,
                template = new { name = "promo", language = "es" },
                parameters = new Dictionary<string, object> { ["1"] = new { source = "customerName" } },
                audience = new { tagIds = Array.Empty<Guid>(), customerIds = new[] { customerId } },
            }, Ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var campaignId = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"{campaignsUrl}/{campaignId}/launch", new { expectedVersion = 1 }, Ct)).StatusCode);
        }

        await TenantDeletionTestSupport.RequestTenantDeletionAsync(f.Host.Services, f.TenantId);
        var before = await FingerprintAsync(f, f.TenantId);

        await DrainCampaignsAsync(f.Host);

        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.campaign_recipients"));
        Assert.Equal(0, MetaSends(f));
    }

    [Fact]
    public async Task AScheduledMessageOfATenantBeingDeletedIsNotSent()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        f.Factory.MetaHandler.Respond($"/{PhoneNumberId}/messages", HttpStatusCode.OK, """{"messaging_product":"whatsapp","messages":[{"id":"wamid.scheduled"}]}""");
        var conversationId = await ScalarAsync<Guid>(
            f.ConnectionString, "SELECT id FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId));
        var memberId = await OwnerMembershipIdAsync(f.ConnectionString, f.Tenant);
        var now = DateTimeOffset.UtcNow;
        // Un texto ya vencido, guardado por el repositorio como lo deja el POST (ScheduledMessageWorkerTests.SeedDueTextAsync).
        using (var scope = f.Host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IScheduledMessageRepository>().AddAsync(
                ScheduledMessage.CreateText(
                    Guid.CreateVersion7(), f.TenantId, conversationId, Guid.CreateVersion7(), "Te escribo como quedamos", now.AddSeconds(-5), memberId,
                    now.AddMinutes(-10)),
                Ct);
        }

        await TenantDeletionTestSupport.RequestTenantDeletionAsync(f.Host.Services, f.TenantId);
        var before = await FingerprintAsync(f, f.TenantId);

        await DrainScheduledMessagesAsync(f.Host);

        // El reclamo de la cola lo deja Sending con su lease (es como la cola suelta un trabajo); no sale nada ni se escribe el mensaje.
        Assert.Equal(["messaging.scheduled_messages.tenant_id"], TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.Equal("Sending", await ScalarAsync<string>(
            f.ConnectionString, "SELECT status FROM messaging.scheduled_messages WHERE tenant_id = @t", ("t", f.TenantId)));
        Assert.Equal(0, MetaSends(f));
    }

    [Fact]
    public async Task AMediaCopyOfATenantBeingDeletedUploadsNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        var bytes = Encoding.UTF8.GetBytes("imagen de prueba");
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        f.Factory.MetaHandler.Respond("/media-1", HttpStatusCode.OK, $$"""{"url":"https://lookaside.test/m/1","mime_type":"image/jpeg","sha256":"{{sha}}","file_size":{{bytes.Length}},"id":"media-1"}""");
        f.Factory.MetaHandler.RespondWith("^/m/1$", _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        await PostAndDrainAsync(f, MetaPayloads.InboundMedia(PhoneNumberId, FirstWaId, "wamid.media", NowSeconds - 30, "image", "media-1", "image/jpeg", caption: "foto"));
        var messageId = await ScalarAsync<Guid>(
            f.ConnectionString,
            "SELECT m.id FROM messaging.messages m JOIN messaging.message_media media ON media.message_id = m.id WHERE m.tenant_id = @t",
            ("t", f.TenantId));
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(f.Host.Services, f.TenantId);
        var before = await FingerprintAsync(f, f.TenantId);

        await DrainMediaAsync(f.Host);

        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.DoesNotContain(MessagingMediaKeys.For(f.TenantId, messageId), f.Bucket.Objects.Keys);
        Assert.Equal(1L, await CountAsync(
            f.ConnectionString, "SELECT count(*) FROM messaging.message_media WHERE message_id = @id AND storage_key IS NULL", ("id", messageId)));
    }

    // La fila del historial la deja el evento de coexistencia, como en producción; después de la solicitud no se le pide nada a Meta.
    [Fact]
    public async Task AHistorySyncRequestOfATenantBeingDeletedAsksNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        await InsertCoexistenceEventAsync(f);
        await DrainCoexistenceEventsAsync(f.Host);
        Assert.Equal(1L, await CountAsync(
            f.ConnectionString, "SELECT count(*) FROM messaging.history_syncs WHERE tenant_id = @t", ("t", f.TenantId)));
        f.Factory.MetaHandler.Respond($"/{PhoneNumberId}/smb_app_data", HttpStatusCode.OK, """{"request_id":"R-1"}""");
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(f.Host.Services, f.TenantId);
        var before = await FingerprintAsync(f, f.TenantId);

        await DrainHistorySyncRequestsAsync(f.Host);

        Assert.DoesNotContain(
            f.Factory.MetaHandler.Requests, request => request.Uri?.AbsolutePath.EndsWith("/smb_app_data", StringComparison.Ordinal) == true);
        // El reclamo de la cola suma su intento y su lease (es como la cola suelta un trabajo); nada más de la fila cambia.
        Assert.Equal(
            "Pending|Pending|-|-",
            await ScalarAsync<string>(
                f.ConnectionString,
                """
                SELECT contacts_state || '|' || history_state || '|' || coalesce(contacts_request_id, '-') || '|' || coalesce(history_request_id, '-')
                  FROM messaging.history_syncs WHERE tenant_id = @t
                """,
                ("t", f.TenantId)));
        Assert.Equal(["messaging.history_syncs.tenant_id"], TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
    }

    // Tarjeta 623: el módulo apagado lo frena la resolución del remitente (IntegrationConnections), sin guarda propia en el procesador.
    [Fact]
    public async Task AHistorySyncRequestWithMessagingOffAsksNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        await InsertCoexistenceEventAsync(f);
        await DrainCoexistenceEventsAsync(f.Host);
        f.Factory.MetaHandler.Respond($"/{PhoneNumberId}/smb_app_data", HttpStatusCode.OK, """{"request_id":"R-1"}""");
        await ExecuteAsync(
            f.ConnectionString, "UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = @t AND module_key = 'messaging'", ("t", f.TenantId));
        await using (var scope = f.Host.Services.CreateAsyncScope())
        {
            var modules = await scope.ServiceProvider.GetRequiredService<ITenantModules>().FindAsync(f.TenantId, Ct);
            Assert.False(modules!.IsEnabled(TenantModuleKeys.Messaging));
        }

        await DrainHistorySyncRequestsAsync(f.Host);

        Assert.DoesNotContain(
            f.Factory.MetaHandler.Requests, request => request.Uri?.AbsolutePath.EndsWith("/smb_app_data", StringComparison.Ordinal) == true);
        Assert.Equal(
            "Pending|connection_unavailable|Pending|connection_unavailable",
            await ScalarAsync<string>(
                f.ConnectionString,
                """
                SELECT contacts_state || '|' || coalesce(contacts_error_code, '-') || '|' || history_state || '|' || coalesce(history_error_code, '-')
                  FROM messaging.history_syncs WHERE tenant_id = @t
                """,
                ("t", f.TenantId)));
    }

    // El evento de una conexión por coexistencia que seguía en el outbox no abre la importación del historial.
    [Fact]
    public async Task ACoexistenceEventOfATenantBeingDeletedOpensNoHistorySync()
    {
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeWhatsAppAsync(database.GetConnectionString());
        await InsertCoexistenceEventAsync(f);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(f.Host.Services, f.TenantId);
        var before = await FingerprintAsync(f, f.TenantId);

        await DrainCoexistenceEventsAsync(f.Host);

        Assert.Empty(TenantDataPurgerRows.Changed(before, await FingerprintAsync(f, f.TenantId)));
        Assert.Equal(1L, await CountAsync(
            f.ConnectionString, "SELECT count(*) FROM messaging.inbox_messages WHERE consumer = 'messaging.coexistence-events' AND processed_at IS NOT NULL"));
    }

    private const string CampaignCatalog = """
        {"data":[
          {"id":"1","name":"promo","language":"es","status":"APPROVED","category":"MARKETING",
           "components":[{"type":"BODY","text":"Hola {{1}}"}]}
        ]}
        """;

    /// <summary>Los envíos a Meta del número, sin los acuses de leído.</summary>
    private static int MetaSends(Fixture f) =>
        f.Factory.MetaHandler.Requests.Count(request =>
            request.Uri?.AbsolutePath.EndsWith($"/{PhoneNumberId}/messages", StringComparison.Ordinal) == true && !IsReadReceipt(request));

    /// <summary>La fila que escribe <c>IntegrationsEventPublisher</c> al conectar por coexistencia, con el literal del contrato
    /// (<c>CoexistenceEventsTests</c>).</summary>
    private static async Task InsertCoexistenceEventAsync(Fixture f) =>
        Assert.Equal(1, await ExecuteAsync(
            f.ConnectionString,
            """
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, processed_at, attempts)
            VALUES (@id, 'integrations.whatsapp-coexistence-connected.v1', @payload::jsonb, 'tenant-deletion-intake', now(), now(), 0)
            """,
            ("id", Guid.NewGuid()),
            ("payload", JsonSerializer.Serialize(new
            {
                tenantId = f.TenantId, connectionId = f.ConnectionId, providerKey = "whatsapp", occurredAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            }))));

    /// <summary>El host propio de cada prueba. <c>Host</c> es la fábrica sin el worker de la eliminación: todo request y todo worker van
    /// por él.</summary>
    private sealed record Fixture(
        QepApiFactory Factory, WebApplicationFactory<Program> Host, string ConnectionString, RegisteredTenant Tenant,
        WebhookDiscardRecorder Recorder, FakeMessagingBucket Bucket) : IDisposable
    {
        public Guid TenantId => Tenant.TenantId;

        public Guid ConnectionId { get; init; }

        public void Dispose()
        {
            Recorder.Dispose();
            Factory.Dispose();
        }
    }

    /// <summary>Una empresa con Messaging y la cola del motor prendida, sin conexión. El bucket es <see cref="FakeMessagingBucket"/>.</summary>
    private static async Task<Fixture> ArrangeAsync(string connectionString)
    {
        var factory = new QepApiFactory(connectionString, enqueueAutomation: true);
        var bucket = new FakeMessagingBucket();
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IMessagingMediaStore>(bucket);
            services.AddSingleton<IMessagingUploadStaging>(bucket);
            TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
        }));
        var tenant = await RegisterTenantAsync(host);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        return new Fixture(
            factory, host, connectionString, tenant, new WebhookDiscardRecorder(host.Services.GetRequiredService<IMeterFactory>()), bucket);
    }

    /// <summary>La conexión de WhatsApp ocupada por un bot (así la ingesta encola en <c>automation_inbox</c>, como
    /// <c>AutomationInboxTests</c>) y un primer entrante, aceptado, que deja la ruta en la caché de 60 s.</summary>
    private static async Task<Fixture> ArrangeWhatsAppAsync(string connectionString)
    {
        var f = await ArrangeAsync(connectionString);
        var connectionId = await SeedWhatsAppConnectionAsync(f.Host, f.TenantId, "Ventas", PhoneNumberId, WabaId);
        await ExecuteAsync(
            connectionString,
            "INSERT INTO messaging.connection_bots (connection_id, tenant_id, bot_kind, bot_id, bot_name, reserved_at) VALUES (@c, @t, 1, gen_random_uuid(), 'Bot', now())",
            ("c", connectionId), ("t", f.TenantId));
        f = f with { ConnectionId = connectionId };
        await PostAndDrainAsync(f, MetaPayloads.InboundText(PhoneNumberId, FirstWaId, "wamid.1", NowSeconds - 60, "hola"));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId)));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.automation_inbox WHERE tenant_id = @t", ("t", f.TenantId)));
        return f;
    }

    /// <summary>Lo que cada cambio necesita para escribir algo si la guarda faltara, y su cuerpo.</summary>
    private static async Task<string> PrepareChangeAsync(Fixture f, string change)
    {
        var now = NowSeconds;
        switch (change)
        {
            case "status":
                var conversationId = await ScalarAsync<Guid>(f.ConnectionString,
                    "SELECT id FROM messaging.conversations WHERE tenant_id = @t", ("t", f.TenantId));
                await SeedOutboundAsync(f.ConnectionString, conversationId, f.TenantId, f.ConnectionId, "wamid.out", occurredAtUnix: now - 30);
                return MetaPayloads.Status(PhoneNumberId, "wamid.out", "delivered", now);
            case "history":
                return MetaPayloads.History(PhoneNumberId, 0, 1, 100, ("573001110003", [("wamid.h1", "hola", now - 600, false)]));
            case "echo":
                return MetaPayloads.SmbEchoes(PhoneNumberId, "573001110004", "wamid.e1", "te escribo desde la app", now);
            case "contacts":
                return MetaPayloads.ContactsSync(PhoneNumberId, "+573001110005", "Ana Pérez", "Ana");
            case "user_id_update":
                return MetaPayloads.UserIdUpdate(MetaPayloads.UserIdFor(FirstWaId), "CO.9999999999999999", PhoneNumberId, WabaId);
            case "account_update":
                return MetaPayloads.AccountUpdate(WabaId, "DISABLED_UPDATE", "DISABLE");
            case "template_status":
                f.Factory.MetaHandler.Respond($"/{WabaId}/message_templates", HttpStatusCode.OK, Listing);
                using (var admin = CreateClient(f.Host, f.Tenant.OwnerUserId, f.TenantId, TemplatePermissions))
                {
                    Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(TemplateManagementUrl(f.TenantId, f.ConnectionId), Ct)).StatusCode);
                }

                Assert.Equal(1L, await CountAsync(f.ConnectionString,
                    "SELECT count(*) FROM messaging.message_templates WHERE tenant_id = @t", ("t", f.TenantId)));
                return MetaPayloads.TemplateStatusUpdate(WabaId, 1407L, "promo", "es", "APPROVED", "NONE");
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, null);
        }
    }

    private static async Task PostAndDrainAsync(Fixture f, string body)
    {
        using var anonymous = f.Host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(anonymous, body)).StatusCode);
        await DrainDeliveriesAsync(f.Host);
    }

    private static async Task PostInstagramAndDrainAsync(Fixture f, string body)
    {
        using var anonymous = f.Host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await PostInstagramWebhookAsync(anonymous, body)).StatusCode);
        await DrainDeliveriesAsync(f.Host);
    }

    /// <summary>Las filas de la empresa en todas las columnas de todos los purgadores del host (<see cref="TenantDataPurgerRows"/>).</summary>
    private static async Task<Dictionary<string, string>> FingerprintAsync(Fixture f, Guid tenantId)
    {
        using var scope = f.Host.Services.CreateScope();
        return await TenantDataPurgerRows.FingerprintAsync(
            f.ConnectionString, scope.ServiceProvider.GetServices<ITenantDataPurger>(), tenantId);
    }
}
