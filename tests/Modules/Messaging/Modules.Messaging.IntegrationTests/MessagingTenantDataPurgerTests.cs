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
using Qep.Testing;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3 y §2.7: el purgador de Messaging deja sin filas lo de la empresa que se elimina, borra del bucket privado sus
/// medios copiados (<c>messaging/{t}/{messageId}</c>, por la clave guardada o, si no quedó, por la determinística) y los adjuntos de
/// sus programados (<c>messaging/scheduled/{t}/…</c>), y no toca nada de la otra. Se siembra por el webhook, los workers y las rutas
/// del módulo, con dos empresas en el mismo host.
/// </summary>
public sealed class MessagingTenantDataPurgerTests
{
    private const string Catalog = """
        {"data":[
          {"id":"1","name":"promo","language":"es","status":"APPROVED","category":"MARKETING",
           "components":[{"type":"BODY","text":"Hola {{1}}, tu código es {{2}}"}]}
        ]}
        """;

    private static readonly byte[] ImageBytes = Encoding.UTF8.GetBytes("imagen de prueba");

    private static readonly string[] Permissions =
    [
        MessagingPermissions.ConversationRead, MessagingPermissions.ConversationManage, MessagingPermissions.CampaignManage,
        MessagingPermissions.TemplateManage, MessagingPermissions.BusinessHoursManage, MessagingPermissions.TeamManage,
        MessagingPermissions.ResolutionReasonManage, MessagingPermissions.QuickReplyManage,
    ];

    private static readonly string[] SeededTables =
    [
        "automation_inbox", "business_hours_schedules", "campaign_recipients", "campaigns", "connection_bots",
        "connection_business_hours", "conversations", "message_template_retired_header_images", "message_templates", "messages",
        "quick_replies", "quick_reply_orders", "resolution_reasons", "scheduled_messages", "team_members", "teams",
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoMessagingRowOfTheTenantAndKeepsTheOtherOne()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var (factory, host, _) = Arrange(connectionString);
        using var _factory = factory;
        using var _host = host;
        var tenant = await SeedConversationsAsync(factory, host, connectionString, "111", "222");
        var witness = await SeedConversationsAsync(factory, host, connectionString, "333", "444");
        await DrainMediaAsync(host);
        await SeedTheRestAsync(factory, host, connectionString, tenant);
        await SeedTheRestAsync(factory, host, connectionString, witness);
        await DrainCampaignsAsync(host);
        using var scope = host.Services.CreateScope();
        var purger = PurgerOf(scope);
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness.TenantId);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant.TenantId);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        foreach (var seeded in SeededTables)
        {
            Assert.True(before[seeded] > 0, $"{seeded} was not seeded");
        }

        var purged = await purger.PurgeAsync(tenant.TenantId, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant.TenantId), row => Assert.Equal(0, row.Value));
        // message_media no tiene tenant_id: se fue en cascada con sus mensajes.
        Assert.Equal(0L, await CountAsync(connectionString,
            "SELECT count(*) FROM messaging.message_media WHERE message_id = @id", ("id", tenant.MediaMessageId)));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness.TenantId));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM messaging.message_media WHERE message_id = @id", ("id", witness.MediaMessageId)));
        Assert.Equal(0, await purger.PurgeAsync(tenant.TenantId, Ct));
    }

    [Fact]
    public async Task TheMediaObjectsLeaveTheBucket()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var (factory, host, bucket) = Arrange(connectionString);
        using var _factory = factory;
        using var _host = host;
        var tenant = await SeedConversationsAsync(factory, host, connectionString, "111", "222");
        var witness = await SeedConversationsAsync(factory, host, connectionString, "333", "444");
        await DrainMediaAsync(host);
        var mediaKey = MessagingMediaKeys.For(tenant.TenantId, tenant.MediaMessageId);
        var scheduledKey = await ScheduledKeyAsync(connectionString, tenant.TenantId);
        Assert.Contains(mediaKey, bucket.Objects.Keys);
        Assert.StartsWith($"messaging/scheduled/{tenant.TenantId}/", scheduledKey, StringComparison.Ordinal);
        Assert.Contains(scheduledKey, bucket.Objects.Keys);
        var witnessKeys = KeysOf(bucket, witness.TenantId);
        Assert.Equal(2, witnessKeys.Length);
        using var scope = host.Services.CreateScope();

        await PurgerOf(scope).PurgeAsync(tenant.TenantId, Ct);

        Assert.Empty(KeysOf(bucket, tenant.TenantId));
        Assert.Equal(witnessKeys, KeysOf(bucket, witness.TenantId));
    }

    // Lo que deja MediaCopyProcessor si cae entre la subida y el UPDATE que guarda la clave.
    [Fact]
    public async Task ADeterministicKeyWithoutStorageKeyIsAlsoDeleted()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var (factory, host, bucket) = Arrange(connectionString);
        using var _factory = factory;
        using var _host = host;
        var tenant = await SeedConversationsAsync(factory, host, connectionString, "111", "222");
        await DrainMediaAsync(host);
        var mediaKey = MessagingMediaKeys.For(tenant.TenantId, tenant.MediaMessageId);
        Assert.Equal(1, await ExecuteAsync(connectionString,
            "UPDATE messaging.message_media SET storage_key = NULL WHERE message_id = @id", ("id", tenant.MediaMessageId)));
        Assert.Contains(mediaKey, bucket.Objects.Keys);
        using var scope = host.Services.CreateScope();

        await PurgerOf(scope).PurgeAsync(tenant.TenantId, Ct);

        Assert.DoesNotContain(mediaKey, bucket.Objects.Keys);
    }

    [Fact]
    public async Task AnR2FailureKeepsTheRows()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var (factory, host, bucket) = Arrange(connectionString);
        using var _factory = factory;
        using var _host = host;
        var tenant = await SeedConversationsAsync(factory, host, connectionString, "111", "222");
        await DrainMediaAsync(host);
        using var scope = host.Services.CreateScope();
        var purger = PurgerOf(scope);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant.TenantId);
        bucket.FailDeletes = true;

        await Assert.ThrowsAsync<HttpRequestException>(() => purger.PurgeAsync(tenant.TenantId, Ct));

        Assert.Equal(before, await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant.TenantId));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM messaging.conversations WHERE id = @id", ("id", tenant.MediaConversationId)));

        // El reintento, con R2 de vuelta, borra todo.
        bucket.FailDeletes = false;
        await purger.PurgeAsync(tenant.TenantId, Ct);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant.TenantId), row => Assert.Equal(0, row.Value));
        Assert.Empty(KeysOf(bucket, tenant.TenantId));
    }

    [Fact]
    public async Task TheCountIsTheTenantConversations()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var (factory, host, _) = Arrange(connectionString);
        using var _factory = factory;
        using var _host = host;
        var tenant = await SeedConversationsAsync(factory, host, connectionString, "111", "222");
        await SeedConversationsAsync(factory, host, connectionString, "333", "444");
        using var scope = host.Services.CreateScope();

        var counts = await PurgerOf(scope).CountAsync(tenant.TenantId, Ct);

        Assert.Equal(TenantDataCounts.Zero with { Conversations = 2 }, counts);
    }

    internal sealed record Seeded(
        RegisteredTenant Tenant, Guid ConnectionId, string PhoneNumberId, string WabaId, Guid MediaConversationId, Guid MediaMessageId,
        Guid ScheduleConversationId)
    {
        public Guid TenantId => Tenant.TenantId;
    }

    private static ITenantDataPurger PurgerOf(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "messaging");

    // Host propio, fuera del pool: la prueba deriva el host (el bucket en memoria), y la fábrica del pool guardaría ese host derivado todo
    // el ensamblado. Con la cola del motor prendida, para que la ingesta deje su fila en automation_inbox. La punta a punta de la
    // eliminación (TenantDeletionMessagingApiTests) lo reusa con el operador y sin el worker de la eliminación (configure).
    internal static (QepApiFactory Factory, WebApplicationFactory<Program> Host, SwitchableBucket Bucket) Arrange(
        string connectionString, Guid? operatorTenantId = null, Action<IServiceCollection>? configure = null)
    {
        var factory = new QepApiFactory(connectionString, enqueueAutomation: true, operatorTenantId: operatorTenantId);
        var bucket = new SwitchableBucket();
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IMessagingMediaStore>(bucket);
            services.AddSingleton<IMessagingUploadStaging>(bucket);
            configure?.Invoke(services);
        }));
        var sha = Convert.ToHexStringLower(SHA256.HashData(ImageBytes));
        factory.MetaHandler.Respond("/media-1", HttpStatusCode.OK, $$"""{"url":"https://lookaside.test/m/1","mime_type":"image/jpeg","sha256":"{{sha}}","file_size":{{ImageBytes.Length}},"id":"media-1"}""");
        factory.MetaHandler.RespondWith("^/m/1$", _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ImageBytes) });
        return (factory, host, bucket);
    }

    /// <summary>Una empresa con su conexión ocupada por un bot (como <c>AutomationInboxTests</c>), un entrante con imagen en una
    /// conversación y un entrante de texto en otra, con un documento programado. La copia del medio la hace <c>DrainMediaAsync</c>.</summary>
    internal static async Task<Seeded> SeedConversationsAsync(
        QepApiFactory factory, WebApplicationFactory<Program> host, string connectionString, string phoneNumberId, string wabaId)
    {
        var tenant = await RegisterTenantAsync(host);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var connectionId = await SeedWhatsAppConnectionAsync(host, tenant.TenantId, "Ventas", phoneNumberId, wabaId);
        await ExecuteAsync(
            connectionString,
            "INSERT INTO messaging.connection_bots (connection_id, tenant_id, bot_kind, bot_id, bot_name, reserved_at) VALUES (@c, @t, 1, gen_random_uuid(), 'Bot', now())",
            ("c", connectionId), ("t", tenant.TenantId));
        var mediaWaId = $"5730{phoneNumberId}0001";
        var textWaId = $"5730{phoneNumberId}0002";
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using (var anonymous = host.CreateClient())
        {
            await PostWebhookAsync(anonymous, MetaPayloads.InboundMedia(phoneNumberId, mediaWaId, $"wamid.{phoneNumberId}.media", now - 120, "image", "media-1", "image/jpeg", caption: "foto"));
            await PostWebhookAsync(anonymous, MetaPayloads.InboundText(phoneNumberId, textWaId, $"wamid.{phoneNumberId}.text", now - 60, "hola"));
        }

        await DrainDeliveriesAsync(host);
        var mediaConversationId = await ConversationOfAsync(connectionString, tenant.TenantId, mediaWaId);
        var scheduleConversationId = await ConversationOfAsync(connectionString, tenant.TenantId, textWaId);
        var mediaMessageId = await ScalarAsync<Guid>(
            connectionString,
            "SELECT m.id FROM messaging.messages m JOIN messaging.message_media media ON media.message_id = m.id WHERE m.tenant_id = @t",
            ("t", tenant.TenantId));

        // Un documento programado por el mismo camino del asesor (ScheduledFixture.CreateDocumentAsync): el archivo ya subido al staging.
        var memberId = await OwnerMembershipIdAsync(connectionString, tenant);
        var uploadId = Guid.CreateVersion7();
        var bucket = (SwitchableBucket)host.Services.GetRequiredService<IMessagingMediaStore>();
        await bucket.UploadAsync(
            MessagingMediaKeys.Staging(tenant.TenantId, scheduleConversationId, memberId, uploadId, ".pdf"),
            new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF\n")), 15, "application/pdf", Ct);
        using var client = CreateClient(host, tenant.OwnerUserId, tenant.TenantId, Permissions);
        var scheduled = await SendAsync(client, HttpMethod.Post, ConversationUrl(tenant.TenantId, scheduleConversationId) + "/scheduled-messages", new
        {
            clientId = Guid.CreateVersion7(),
            scheduledAt = DateTimeOffset.UtcNow.AddHours(2),
            uploadId,
            fileName = "contrato.pdf",
            caption = "El contrato",
        });
        Assert.Equal(HttpStatusCode.Created, scheduled.StatusCode);
        factory.MetaHandler.Respond($"/{wabaId}/message_templates", HttpStatusCode.OK, Catalog);
        return new Seeded(tenant, connectionId, phoneNumberId, wabaId, mediaConversationId, mediaMessageId, scheduleConversationId);
    }

    /// <summary>Lo demás de la empresa, por las rutas del módulo: una respuesta rápida con su orden, un equipo con un miembro, un
    /// horario con su conexión, un motivo de resolución usado por la conversación del medio, una campaña lanzada a la otra (los
    /// destinatarios los congela <c>DrainCampaignsAsync</c>) y una plantilla con una imagen de encabezado retirada.</summary>
    private static async Task SeedTheRestAsync(
        QepApiFactory factory, WebApplicationFactory<Program> host, string connectionString, Seeded seeded)
    {
        var tenantId = seeded.TenantId;
        using var client = CreateClient(host, seeded.Tenant.OwnerUserId, tenantId, Permissions);
        var quickRepliesUrl = $"/api/v1/tenants/{tenantId}/messaging/quick-replies";
        var quickReply = await CreatedAsync(await SendAsync(client, HttpMethod.Post, quickRepliesUrl, new { shortcut = "horarios", body = "Abrimos a las 8" }));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Put, $"{quickRepliesUrl}/order", new { quickReplyIds = new[] { quickReply.GetProperty("id").GetGuid() } })).StatusCode);

        var ownerMemberId = await OwnerMembershipIdAsync(connectionString, seeded.Tenant);
        await CreatedAsync(await SendAsync(client, HttpMethod.Post, TeamsUrl(tenantId), new { name = "Ventas", memberIds = new[] { ownerMemberId } }));

        object[] week =
        [
            Day(1, 480, 1080), Day(2, 480, 1080), Day(3, 480, 1080), Day(4, 480, 1080), Day(5, 480, 1080),
            new { day = 6, ranges = Array.Empty<object>() }, new { day = 7, ranges = Array.Empty<object>() },
        ];
        await CreatedAsync(await SendAsync(client, HttpMethod.Post, BusinessHoursUrl(tenantId), new
        {
            name = "Oficina", weekly = week, exceptions = Array.Empty<object>(), holidayCountry = "CO", connectionIds = new[] { seeded.ConnectionId },
        }));

        var version = await ScalarAsync<long>(
            connectionString, "SELECT version FROM messaging.conversations WHERE id = @id", ("id", seeded.MediaConversationId));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(
            client, HttpMethod.Post, $"{ConversationUrl(tenantId, seeded.MediaConversationId)}/resolve", new { reasonName = "Venta cerrada" },
            ifMatch: $"\"{version}\"")).StatusCode);

        var customerId = await ScalarAsync<Guid>(
            connectionString, "SELECT customer_id FROM messaging.conversations WHERE id = @id", ("id", seeded.ScheduleConversationId));
        var counter = 0;
        factory.MetaHandler.RespondWith($"/{seeded.PhoneNumberId}/messages", _ => FakeMetaGraphHandler.Json(
            HttpStatusCode.OK,
            $$"""{"messaging_product":"whatsapp","messages":[{"id":"wamid.{{seeded.PhoneNumberId}}.c{{Interlocked.Increment(ref counter)}}"}]}"""));
        var campaignsUrl = $"/api/v1/tenants/{tenantId}/messaging/campaigns";
        var campaign = await CreatedAsync(await SendAsync(client, HttpMethod.Post, campaignsUrl, new
        {
            name = "Promo",
            connectionId = seeded.ConnectionId,
            template = new { name = "promo", language = "es" },
            parameters = new Dictionary<string, object> { ["1"] = new { source = "customerName" }, ["2"] = new { source = "text", value = "A1234" } },
            audience = new { tagIds = Array.Empty<Guid>(), customerIds = new[] { customerId } },
        }));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(
            client, HttpMethod.Post, $"{campaignsUrl}/{campaign.GetProperty("id").GetGuid()}/launch", new { expectedVersion = 1 })).StatusCode);

        // La plantilla entra por el repositorio, como en TemplateHeaderImageApiTests; el cambio de imagen, por la ruta.
        var now = DateTimeOffset.UtcNow;
        var template = MessageTemplate.Pending(
            tenantId, seeded.ConnectionId, $"9{seeded.PhoneNumberId}", "promo_imagen", "es", "MARKETING", "NAMED", "APPROVED",
            """[{"type":"HEADER","format":"IMAGE","example":{"header_handle":["https://scontent.whatsapp.net/x"]}},{"type":"BODY","text":"Hola"}]""",
            MessageTemplateKind.Free, null, now);
        var original = Guid.CreateVersion7();
        template.AttachHeaderImage(original, $"https://public.test/{original}.png", now);
        using (var scope = host.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IMessageTemplateRepository>().Add(template);
            await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
        }

        var replacement = factory.TemplateImages.Seed(tenantId, [1, 2, 3]);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(
            client, HttpMethod.Put, $"{TemplateManagementUrl(tenantId, seeded.ConnectionId)}/templates/{template.Id}/header-image",
            new { headerImageFileId = replacement })).StatusCode);
    }

    private static object Day(int day, int from, int to) => new { day, ranges = new[] { new { from, to } } };

    private static async Task<JsonElement> CreatedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static Task<Guid> ConversationOfAsync(string connectionString, Guid tenantId, string waId) =>
        ScalarAsync<Guid>(
            connectionString, "SELECT id FROM messaging.conversations WHERE tenant_id = @t AND wa_id = @w", ("t", tenantId), ("w", waId));

    private static Task<string> ScheduledKeyAsync(string connectionString, Guid tenantId) =>
        ScalarAsync<string>(
            connectionString,
            "SELECT media_storage_key FROM messaging.scheduled_messages WHERE tenant_id = @t AND media_storage_key IS NOT NULL",
            ("t", tenantId));

    /// <summary>Las claves del bucket bajo los dos prefijos de medios de un mensaje de la empresa (los de <c>MessagingMediaKeys.For</c> y
    /// <c>Scheduled</c>); el staging queda al ciclo de vida de R2.</summary>
    internal static string[] KeysOf(SwitchableBucket bucket, Guid tenantId) =>
        bucket.Objects.Keys
            .Where(key => key.StartsWith($"messaging/{tenantId}/", StringComparison.Ordinal)
                || key.StartsWith($"messaging/scheduled/{tenantId}/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>El bucket en memoria del proyecto con un interruptor para que R2 no responda al borrar.</summary>
    internal sealed class SwitchableBucket : IMessagingMediaStore, IMessagingUploadStaging
    {
        private readonly FakeMessagingBucket inner = new();

        public bool FailDeletes { get; set; }

        public Dictionary<string, (byte[] Bytes, string ContentType)> Objects => inner.Objects;

        public Task<MessagingUploadUrl> CreateUploadUrlAsync(string key, string contentType, CancellationToken cancellationToken) =>
            inner.CreateUploadUrlAsync(key, contentType, cancellationToken);

        public Task<StagedUpload?> StatAsync(string key, CancellationToken cancellationToken) => inner.StatAsync(key, cancellationToken);

        public Task PromoteAsync(string stagingKey, string finalKey, string eTag, CancellationToken cancellationToken) =>
            inner.PromoteAsync(stagingKey, finalKey, eTag, cancellationToken);

        public Task UploadAsync(string key, Stream content, long contentLength, string contentType, CancellationToken cancellationToken) =>
            inner.UploadAsync(key, content, contentLength, contentType, cancellationToken);

        public Task<MediaStreamDto?> OpenReadAsync(string key, CancellationToken cancellationToken) => inner.OpenReadAsync(key, cancellationToken);

        public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
            FailDeletes ? throw new HttpRequestException("R2 no responde.") : inner.DeleteAsync(key, cancellationToken);

        public Task<Uri> CreateDownloadUrlAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken) =>
            inner.CreateDownloadUrlAsync(key, lifetime, cancellationToken);
    }
}
