using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-10-28: <c>GET /messaging/reports/summary</c> contra Postgres. El escenario siembra por SQL con <c>occurred_at</c> a propósito
/// dos días antes de <c>created_at</c>: si el reporte leyera <c>occurred_at</c>, nada caería donde se afirma. «Ahora» es el 28 de octubre
/// de 2026, 15:00 en Bogotá; el periodo del escenario es del 5 al 11 de octubre (día).
/// </summary>
public sealed class MessagingReportApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset NowUtc = new(2026, 10, 28, 20, 0, 0, TimeSpan.Zero);

    // Los ayudantes de siembra son internal: los reutiliza MessagingReportWaitsTests.
    internal static DateTimeOffset Bog(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, TimeSpan.FromHours(-5));

    internal sealed record Fixture(
        QepApiFactory Base, WebApplicationFactory<Program> Factory, string ConnectionString, RegisteredTenant Tenant, Guid Connection, Guid InstagramConnection, HttpClient Client)
        : IDisposable
    {
        public string Url(string query) => $"/api/v1/tenants/{Tenant.TenantId}/messaging/reports/summary?{query}";

        public void Dispose()
        {
            Client.Dispose();
            Factory.Dispose();
            Base.Dispose();
        }
    }

    internal static async Task<Fixture> ArrangeAsync(TestDatabase database, bool enableMessaging = true, string[]? permissions = null, int line = 1)
    {
        var connectionString = database.GetConnectionString();
        var baseFactory = FactoryFor(connectionString);
        var factory = baseFactory.WithTestClock(new TestClock { UtcNow = NowUtc });
        var tenant = await RegisterTenantAsync(factory);
        if (enableMessaging)
        {
            await EnableMessagingAsync(connectionString, tenant.TenantId);
        }

        var whatsApp = await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Ventas", $"111{line}", $"222{line}");
        var instagram = await SeedInstagramConnectionAsync(factory, tenant.TenantId, "Instagram", $"1784140000000000{line}");
        var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, permissions ?? ReadPermissions);
        return new Fixture(baseFactory, factory, connectionString, tenant, whatsApp, instagram, client);
    }

    internal static async Task<Guid> ConversationAsync(
        Fixture f, string key, DateTimeOffset createdAt, bool instagram = false, Guid? assigned = null)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(f.ConnectionString,
            """
            INSERT INTO messaging.conversations (id, tenant_id, connection_id, channel, user_id, wa_id, profile_name, status, unread_count,
                                                 last_activity_at, created_at, updated_at, version, assigned_member_id, assigned_at)
            VALUES (@id, @t, @c, @channel, @user, @wa, @key, 'Open', 0, @at, @at, @at, 1, @m, CASE WHEN @m::uuid IS NULL THEN NULL ELSE @at END)
            """,
            ("id", id), ("t", f.Tenant.TenantId), ("c", instagram ? f.InstagramConnection : f.Connection),
            ("channel", instagram ? "Instagram" : "WhatsApp"),
            ("user", instagram ? key : DBNull.Value), ("wa", instagram ? DBNull.Value : key), ("key", key),
            ("at", createdAt.ToUniversalTime()), ("m", (object?)assigned ?? DBNull.Value));
        return id;
    }

    internal static async Task<Guid> MessageAsync(
        Fixture f, Guid conversationId, DateTimeOffset at, short direction, short kind = 1, short sentByKind = 1,
        Guid? member = null, short status = 1, string? details = null, bool instagram = false)
    {
        var id = Guid.CreateVersion7();
        var apiKey = sentByKind == 4;
        var chatbot = sentByKind == 2 ? Guid.CreateVersion7() : (object)DBNull.Value;
        var agent = sentByKind == 3 ? Guid.CreateVersion7() : (object)DBNull.Value;
        await ExecuteAsync(f.ConnectionString,
            """
            INSERT INTO messaging.messages (id, conversation_id, tenant_id, connection_id, occurred_at, direction, kind, status, text, details,
                                            sent_by_member_id, sent_by_kind, sent_by_chatbot_id, sent_by_agent_id, created_at, sent_by_api_key_id, sent_by_api_key_name)
            VALUES (@id, @conv, @t, @c, @occurred, @direction, @kind, @status, 'hola', @details::jsonb, @member, @sentByKind, @chatbot, @agent, @at, @keyId, @keyName)
            """,
            ("id", id), ("conv", conversationId), ("t", f.Tenant.TenantId), ("c", instagram ? f.InstagramConnection : f.Connection),
            ("occurred", at.AddDays(-2).ToUniversalTime()), ("direction", direction), ("kind", kind), ("status", status),
            ("details", (object?)details ?? DBNull.Value), ("member", (object?)member ?? DBNull.Value),
            ("sentByKind", sentByKind), ("chatbot", chatbot), ("agent", agent), ("at", at.ToUniversalTime()),
            ("keyId", apiKey ? (object)Guid.CreateVersion7() : DBNull.Value), ("keyName", apiKey ? (object)"ERP" : DBNull.Value));
        return id;
    }

    internal static async Task InboundAsync(Fixture f, Guid conversationId, DateTimeOffset at, bool instagram = false) =>
        await MessageAsync(f, conversationId, at, direction: 1, instagram: instagram);

    internal static async Task ReopenedAsync(Fixture f, Guid conversationId, DateTimeOffset at) =>
        await MessageAsync(f, conversationId, at, direction: 3, kind: 13, status: 2, details: """{"type":"Reopened"}""");

    /// <summary>El <c>details</c> sale del serializador real: la consulta lee <c>chatbotId</c> por nombre, y un literal aquí no se enteraría de un renombre.</summary>
    internal static async Task<Guid> ResolvedAsync(Fixture f, Guid conversationId, DateTimeOffset at, Guid? chatbot = null, Guid? member = null, bool instagram = false) =>
        await MessageAsync(
            f, conversationId, at, direction: 3, kind: 13, status: 2,
            details: ConversationEventJson.Serialize(new ConversationEvent(ConversationEventType.Resolved, Actor: member, ChatbotId: chatbot)),
            instagram: instagram);

    internal static async Task MarkImportedAsync(Fixture f, Guid messageId) =>
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.messages SET imported = true WHERE id = @id", ("id", messageId));

    private static async Task<Guid> ChatbotAsync(Fixture f, string name)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(f.ConnectionString,
            """
            INSERT INTO automations.chatbots (id, tenant_id, name, draft_flow, draft_updated_at, draft_updated_by, created_at, created_by, updated_at)
            VALUES (@id, @t, @name, '{}'::jsonb, now(), @by, now(), @by, now())
            """,
            ("id", id), ("t", f.Tenant.TenantId), ("name", name), ("by", Guid.CreateVersion7()));
        return id;
    }

    /// <summary>Cada barra como <c>Nombre:Canal:resueltas/total</c>, en el orden del contrato.</summary>
    private static string[] ChatbotBars(JsonElement report) =>
        [.. report.GetProperty("chatbots").EnumerateArray().SelectMany(chatbot => chatbot.GetProperty("channels").EnumerateArray().Select(bar =>
            $"{chatbot.GetProperty("displayName").GetString()}:{bar.GetProperty("channel").GetString()}:{bar.GetProperty("resolvedByChatbot").GetInt32()}/{bar.GetProperty("resolvedTotal").GetInt32()}"))];

    internal static async Task<Guid> CampaignAsync(Fixture f, Guid createdBy)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(f.ConnectionString,
            """
            INSERT INTO messaging.campaigns (id, tenant_id, connection_id, name, template_name, template_language, template_category, parameters,
                audience_tag_ids, audience_customer_ids, status, created_by_member_id, created_at, updated_at, version)
            VALUES (@id, @t, @c, 'Promo', 'promo', 'es', 'MARKETING', '{}'::jsonb, ARRAY[@tag]::uuid[], ARRAY[]::uuid[], 'Completed', @member, now(), now(), 1)
            """,
            ("id", id), ("t", f.Tenant.TenantId), ("c", f.Connection), ("tag", Guid.CreateVersion7()), ("member", createdBy));
        return id;
    }

    internal static async Task RecipientAsync(Fixture f, Guid campaignId, Guid conversationId, Guid messageId) =>
        await ExecuteAsync(f.ConnectionString,
            """
            INSERT INTO messaging.campaign_recipients (id, campaign_id, tenant_id, customer_id, customer_name, wa_id, status, message_id, conversation_id,
                                                       attempts, next_attempt_at, retry_count)
            VALUES (@id, @campaign, @t, @customer, 'Cliente', '573000000000', 'Sent', @message, @conv, 0, now(), 0)
            """,
            ("id", Guid.CreateVersion7()), ("campaign", campaignId), ("t", f.Tenant.TenantId), ("customer", Guid.CreateVersion7()),
            ("message", messageId), ("conv", conversationId));

    /// <summary>Una plantilla de la conexión de WhatsApp con su <c>kind</c>: el reporte la casa por nombre e idioma con el <c>details</c> del mensaje.</summary>
    internal static async Task TemplateAsync(Fixture f, string name, string kind) =>
        await ExecuteAsync(f.ConnectionString,
            """
            INSERT INTO messaging.message_templates (id, tenant_id, connection_id, meta_template_id, name, language, category, parameter_format, status, components, kind, created_at, updated_at)
            VALUES (@id, @t, @c, @name, @name, 'es', 'UTILITY', 'NAMED', 'APPROVED', '[]'::jsonb, @kind, now(), now())
            """,
            ("id", Guid.CreateVersion7()), ("t", f.Tenant.TenantId), ("c", f.Connection), ("name", name), ("kind", kind));

    /// <summary>Un envío de plantilla de un miembro, con el <c>details</c> que escribe <see cref="TemplateDetailsJson.Serialize"/>.</summary>
    internal static async Task<Guid> TemplateSendAsync(Fixture f, Guid conversationId, DateTimeOffset at, Guid member, string name) =>
        await MessageAsync(
            f, conversationId, at, 2, kind: 11, member: member,
            details: TemplateDetailsJson.Serialize(name, "es", "UTILITY", new Dictionary<string, string>(), null));

    /// <summary>Un mensaje programado que ya salió: la fila de <c>scheduled_messages</c> apunta al mensaje por <c>sent_message_id</c>.</summary>
    internal static async Task<Guid> ScheduledSendAsync(Fixture f, Guid conversationId, DateTimeOffset at, Guid member)
    {
        var messageId = await MessageAsync(f, conversationId, at, 2, member: member);
        await ExecuteAsync(f.ConnectionString,
            """
            INSERT INTO messaging.scheduled_messages (id, tenant_id, conversation_id, client_id, kind, is_voice_note, text, scheduled_at, status,
                                                      author_member_id, created_by_member_id, created_at, attempts, version, sent_message_id)
            VALUES (@id, @t, @conv, @client, 'Text', false, 'hola', @at, 'Sent', @member, @member, @at, 1, 1, @message)
            """,
            ("id", Guid.CreateVersion7()), ("t", f.Tenant.TenantId), ("conv", conversationId), ("client", Guid.CreateVersion7()),
            ("at", at.ToUniversalTime()), ("member", member), ("message", messageId));
        return messageId;
    }

    private static async Task<JsonElement> GetOkAsync(Fixture f, string query)
    {
        var response = await f.Client.GetAsync(f.Url(query), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    [Fact]
    public async Task TheScenarioProducesTheSpecNumbers()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        var campaign = await CampaignAsync(f, laura);

        // A: dos sesiones. 1.ª: respuesta de Laura a los 2 min. 2.ª (Reopened): el bot a 1 min, Laura (plantilla de un miembro) a 30 min.
        var a = await ConversationAsync(f, "573000000001", Bog(10, 5, 9));
        await InboundAsync(f, a, Bog(10, 5, 9));
        await MessageAsync(f, a, Bog(10, 5, 9, 2), 2, member: laura);
        await ReopenedAsync(f, a, Bog(10, 7, 9));
        await InboundAsync(f, a, Bog(10, 7, 9));
        await MessageAsync(f, a, Bog(10, 7, 9, 1), 2, sentByKind: 2);
        await MessageAsync(f, a, Bog(10, 7, 9, 30), 2, kind: 11, member: laura);

        // B: asignada a Laura; sólo un envío de campaña y un saliente fallido: sin respuesta que cuente.
        var b = await ConversationAsync(f, "573000000002", Bog(10, 5, 10), assigned: laura);
        await InboundAsync(f, b, Bog(10, 5, 10));
        var campaignMessage = await MessageAsync(f, b, Bog(10, 5, 10, 1), 2, kind: 11, member: laura);
        await RecipientAsync(f, campaign, b, campaignMessage);
        await MessageAsync(f, b, Bog(10, 5, 10, 2), 2, member: laura, status: 4);

        // C: Instagram sin asignar; un eco (saliente sin autor) a los 5 min cuenta como primera respuesta pero no como de asesor.
        var c = await ConversationAsync(f, "17841400000000099", Bog(10, 6, 11), instagram: true);
        await InboundAsync(f, c, Bog(10, 6, 11), instagram: true);
        await MessageAsync(f, c, Bog(10, 6, 11, 5), 2, instagram: true);

        // D: el negocio escribió primero (campaña) y el contacto no ha contestado: no es conversación hasta que escriba (spec 2026-12-02 DP-12).
        var d = await ConversationAsync(f, "573000000004", Bog(10, 6, 8));
        var outboundFirst = await MessageAsync(f, d, Bog(10, 6, 8), 2, kind: 11, member: laura);
        await RecipientAsync(f, campaign, d, outboundFirst);

        // E y F: a ambos lados de la medianoche de Bogotá del 11 al 12 (04:59Z y 05:00Z del 12).
        var e = await ConversationAsync(f, "573000000005", new DateTimeOffset(2026, 10, 12, 4, 59, 0, TimeSpan.Zero));
        await InboundAsync(f, e, new DateTimeOffset(2026, 10, 12, 4, 59, 0, TimeSpan.Zero));
        var outside = await ConversationAsync(f, "573000000006", new DateTimeOffset(2026, 10, 12, 5, 0, 0, TimeSpan.Zero));
        await InboundAsync(f, outside, new DateTimeOffset(2026, 10, 12, 5, 0, 0, TimeSpan.Zero));

        // G: contacto de septiembre que vuelve el 8 de octubre y la atiende Laura a los 10 min.
        var g = await ConversationAsync(f, "573000000007", Bog(9, 20, 9));
        await InboundAsync(f, g, Bog(9, 20, 9));
        await ReopenedAsync(f, g, Bog(10, 8, 9));
        await InboundAsync(f, g, Bog(10, 8, 9));
        await MessageAsync(f, g, Bog(10, 8, 9, 10), 2, member: laura);

        // H: periodo anterior (28 de septiembre al 4 de octubre), respondida a los 3 min.
        var h = await ConversationAsync(f, "573000000008", Bog(10, 1, 9));
        await InboundAsync(f, h, Bog(10, 1, 9));
        await MessageAsync(f, h, Bog(10, 1, 9, 3), 2, member: laura);

        var report = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day");

        Assert.Equal("day", report.GetProperty("period").GetProperty("groupBy").GetString());
        Assert.Equal("America/Bogota", report.GetProperty("period").GetProperty("timeZone").GetString());
        Assert.Equal("2026-09-28", report.GetProperty("previous").GetProperty("from").GetString());
        Assert.Equal("2026-10-04", report.GetProperty("previous").GetProperty("to").GetString());
        Assert.False(report.GetProperty("businessHoursApplied").GetBoolean());

        var current = report.GetProperty("totals").GetProperty("current");
        Assert.Equal(6, current.GetProperty("conversations").GetInt32());
        Assert.Equal(4, current.GetProperty("newContacts").GetInt32());
        Assert.Equal(3, current.GetProperty("newContactsByChannel").GetProperty("whatsApp").GetInt32());
        Assert.Equal(1, current.GetProperty("newContactsByChannel").GetProperty("instagram").GetInt32());
        Assert.Equal(1, current.GetProperty("returningContacts").GetInt32());
        var previous = report.GetProperty("totals").GetProperty("previous");
        Assert.Equal(1, previous.GetProperty("conversations").GetInt32());
        Assert.Equal(1, previous.GetProperty("newContacts").GetInt32());

        var series = report.GetProperty("series").EnumerateArray().ToArray();
        Assert.Equal(7, series.Length);
        Assert.Equal(["2026-10-05", "2026-10-06", "2026-10-07", "2026-10-08", "2026-10-09", "2026-10-10", "2026-10-11"],
            series.Select(p => p.GetProperty("start").GetString()));
        Assert.Equal([2, 1, 1, 1, 0, 0, 1], series.Select(p => p.GetProperty("conversations").GetInt32()));
        Assert.Equal([2, 1, 0, 0, 0, 0, 1], series.Select(p => p.GetProperty("newContacts").GetInt32()));

        var first = report.GetProperty("firstResponse");
        Assert.Equal(4, first.GetProperty("answeredSessions").GetInt32());
        Assert.Equal(2, first.GetProperty("unansweredSessions").GetInt32());
        Assert.Equal(120, first.GetProperty("medianSeconds").GetInt64());
        Assert.Equal(600, first.GetProperty("p90Seconds").GetInt64());
        Assert.Equal(180, first.GetProperty("previous").GetProperty("medianSeconds").GetInt64());
        Assert.Equal([2, 2, 0, 0, 0], first.GetProperty("buckets").EnumerateArray().Select(x => x.GetProperty("count").GetInt32()));

        var advisor = report.GetProperty("advisorResponse");
        Assert.Equal(3, advisor.GetProperty("answeredSessions").GetInt32());
        Assert.Equal(3, advisor.GetProperty("unansweredSessions").GetInt32());
        Assert.Equal(600, advisor.GetProperty("medianSeconds").GetInt64());
        Assert.Equal(1800, advisor.GetProperty("p90Seconds").GetInt64());
        Assert.Equal([1, 1, 1, 0, 0], advisor.GetProperty("buckets").EnumerateArray().Select(x => x.GetProperty("count").GetInt32()));

        var advisors = report.GetProperty("advisors").EnumerateArray().ToArray();
        Assert.Equal(2, advisors.Length);
        Assert.Equal(laura.ToString(), advisors[0].GetProperty("memberId").GetString());
        Assert.Equal("Laura Gómez", advisors[0].GetProperty("displayName").GetString());
        Assert.Equal(3, advisors[0].GetProperty("sessionsAttended").GetInt32());
        Assert.Equal(600, advisors[0].GetProperty("medianAdvisorResponseSeconds").GetInt64());
        Assert.Equal(2.0 / 3.0, advisors[0].GetProperty("answeredUnder15mRatio").GetDouble(), 6);
        Assert.Equal(1, advisors[0].GetProperty("unansweredAssigned").GetInt32());
        Assert.Equal(JsonValueKind.Null, advisors[1].GetProperty("memberId").ValueKind);
        Assert.Equal("Sin asignar", advisors[1].GetProperty("displayName").GetString());
        Assert.Equal(2, advisors[1].GetProperty("unansweredAssigned").GetInt32());

        var instagramOnly = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day&channel=Instagram");
        Assert.Equal(1, instagramOnly.GetProperty("totals").GetProperty("current").GetProperty("conversations").GetInt32());

        var weekly = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=week");
        Assert.Equal(1, weekly.GetProperty("series").GetArrayLength());
        Assert.Equal(6, weekly.GetProperty("series")[0].GetProperty("conversations").GetInt32());
    }

    [Fact]
    public async Task AnApiMessageIsNotAFirstResponseButItsConversationIsASession()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");

        // A: entrante, mensaje de una clave a 1 min y respuesta de Laura a 10 min: la primera respuesta es la de Laura.
        var a = await ConversationAsync(f, "573000000001", Bog(10, 5, 9));
        await InboundAsync(f, a, Bog(10, 5, 9));
        await MessageAsync(f, a, Bog(10, 5, 9, 1), 2, sentByKind: 4);
        await MessageAsync(f, a, Bog(10, 5, 9, 10), 2, member: laura);

        // B: sólo un mensaje de una clave, sin entrante: es una sesión (D13) sin reloj.
        var b = await ConversationAsync(f, "573000000002", Bog(10, 5, 10));
        await MessageAsync(f, b, Bog(10, 5, 10, 1), 2, sentByKind: 4);

        var report = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day");

        Assert.Equal(2, report.GetProperty("totals").GetProperty("current").GetProperty("conversations").GetInt32());
        var first = report.GetProperty("firstResponse");
        Assert.Equal(1, first.GetProperty("answeredSessions").GetInt32());
        Assert.Equal(600, first.GetProperty("medianSeconds").GetInt64());
    }

    [Fact]
    public async Task AutomaticTemplatesAndScheduledSendsAreNotResponses()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        await TemplateAsync(f, "qep_cobro", "BillingReminder");
        await TemplateAsync(f, "qep_cita", "AppointmentReminder");
        await TemplateAsync(f, "qep_cotizacion", "Quotation");
        await TemplateAsync(f, "qep_encuesta", "SupportSurvey");

        // A: el cobro sale con Laura de autor al minuto y no cuenta; la respuesta real de Laura a los 20 min sí (en los dos tiempos).
        var a = await ConversationAsync(f, "573000000051", Bog(10, 5, 9));
        await InboundAsync(f, a, Bog(10, 5, 9));
        await TemplateSendAsync(f, a, Bog(10, 5, 9, 1), laura, "qep_cobro");
        await MessageAsync(f, a, Bog(10, 5, 9, 20), 2, member: laura);

        // B: sólo el recordatorio de cita: sin respuesta.
        var b = await ConversationAsync(f, "573000000052", Bog(10, 5, 10));
        await InboundAsync(f, b, Bog(10, 5, 10));
        await TemplateSendAsync(f, b, Bog(10, 5, 10, 1), laura, "qep_cita");

        // C: sólo un mensaje programado que salió con Laura de autor: sin respuesta.
        var c = await ConversationAsync(f, "573000000053", Bog(10, 6, 9));
        await InboundAsync(f, c, Bog(10, 6, 9));
        await ScheduledSendAsync(f, c, Bog(10, 6, 9, 2), laura);

        // D: la cotización que manda Laura a los 5 min es atención (S5).
        var d = await ConversationAsync(f, "573000000054", Bog(10, 6, 10));
        await InboundAsync(f, d, Bog(10, 6, 10));
        await TemplateSendAsync(f, d, Bog(10, 6, 10, 5), laura, "qep_cotizacion");

        // E: la encuesta de Soporte la manda un worker con un miembro de autor: no es atención (decisión del owner, 2026-12-02).
        var e = await ConversationAsync(f, "573000000055", Bog(10, 7, 9));
        await InboundAsync(f, e, Bog(10, 7, 9));
        await TemplateSendAsync(f, e, Bog(10, 7, 9, 3), laura, "qep_encuesta");

        var report = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day");

        var advisor = report.GetProperty("advisorResponse");
        Assert.Equal(2, advisor.GetProperty("answeredSessions").GetInt32());
        Assert.Equal(3, advisor.GetProperty("unansweredSessions").GetInt32());
        Assert.Equal(300, advisor.GetProperty("medianSeconds").GetInt64());
        Assert.Equal(750, advisor.GetProperty("averageSeconds").GetInt64());
        var first = report.GetProperty("firstResponse");
        Assert.Equal(2, first.GetProperty("answeredSessions").GetInt32());
        Assert.Equal(3, first.GetProperty("unansweredSessions").GetInt32());
        Assert.Equal(750, first.GetProperty("averageSeconds").GetInt64());
    }

    [Fact]
    public async Task AnAutomaticSupportTextIsNotAReply()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        // Tarjeta as2US1vM: el cliente escribe a las 10:50 y nadie contesta; a las 11:01 sale un texto automático de Soporte con Laura de autor.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");

        // A: el mensaje que pide el comentario de la encuesta. B: el texto de apertura del ticket con el PIN.
        var survey = await ConversationAsync(f, "573000000121", Bog(10, 28, 10, 50));
        await InboundAsync(f, survey, Bog(10, 28, 10, 50));
        await MessageAsync(f, survey, Bog(10, 28, 11, 1), 2, member: laura, details: """{"automatic":"SupportSurveyPrompt"}""");
        var opening = await ConversationAsync(f, "573000000122", Bog(10, 28, 10, 50));
        await InboundAsync(f, opening, Bog(10, 28, 10, 50));
        await MessageAsync(f, opening, Bog(10, 28, 11, 1), 2, member: laura, details: """{"automatic":"SupportOpening"}""");

        var onlyAutomatic = await GetOkAsync(f, "from=2026-10-28&to=2026-10-28&groupBy=day");

        Assert.Equal(2, onlyAutomatic.GetProperty("totals").GetProperty("current").GetProperty("conversations").GetInt32());
        Assert.Equal(0, onlyAutomatic.GetProperty("firstResponse").GetProperty("answeredSessions").GetInt32());
        Assert.Equal(2, onlyAutomatic.GetProperty("firstResponse").GetProperty("unansweredSessions").GetInt32());
        Assert.Equal(0, onlyAutomatic.GetProperty("advisorResponse").GetProperty("answeredSessions").GetInt32());
        Assert.Equal(2, onlyAutomatic.GetProperty("advisorResponse").GetProperty("unansweredSessions").GetInt32());
        Assert.Equal(
            [
                "Today:2026-10-28..2026-10-28=0", "Last7Days:2026-10-22..2026-10-28=0",
                "Last30Days:2026-09-29..2026-10-28=0", "ThisMonth:2026-10-01..2026-10-28=0",
            ],
            Attended(onlyAutomatic));

        // Control: el mismo texto sin marca, en otra conversación, sí es respuesta de Laura (lo que cambia es la marca).
        var control = await ConversationAsync(f, "573000000123", Bog(10, 28, 10, 50));
        await InboundAsync(f, control, Bog(10, 28, 10, 50));
        await MessageAsync(f, control, Bog(10, 28, 11, 1), 2, member: laura);

        var report = await GetOkAsync(f, "from=2026-10-28&to=2026-10-28&groupBy=day");

        var first = report.GetProperty("firstResponse");
        Assert.Equal(1, first.GetProperty("answeredSessions").GetInt32());
        Assert.Equal(2, first.GetProperty("unansweredSessions").GetInt32());
        Assert.Equal(660, first.GetProperty("medianSeconds").GetInt64());
        var advisor = report.GetProperty("advisorResponse");
        Assert.Equal(1, advisor.GetProperty("answeredSessions").GetInt32());
        Assert.Equal(2, advisor.GetProperty("unansweredSessions").GetInt32());
        Assert.Equal(660, advisor.GetProperty("medianSeconds").GetInt64());
        Assert.Equal(
            [
                "Today:2026-10-28..2026-10-28=1", "Last7Days:2026-10-22..2026-10-28=1",
                "Last30Days:2026-09-29..2026-10-28=1", "ThisMonth:2026-10-01..2026-10-28=1",
            ],
            Attended(report));
    }

    [Fact]
    public async Task ACampaignOrNoticeConversationCountsFromTheContactsFirstInbound()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        var campaign = await CampaignAsync(f, laura);
        await TemplateAsync(f, "qep_cita", "AppointmentReminder");

        // E: una campaña abre la conversación el 5 y el contacto nunca contesta: no es conversación ni da canal con datos.
        var e = await ConversationAsync(f, "573000000075", Bog(10, 5, 8));
        await RecipientAsync(f, campaign, e, await MessageAsync(f, e, Bog(10, 5, 8), 2, kind: 11, member: laura));

        var onlyCampaign = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day");
        Assert.Equal(0, onlyCampaign.GetProperty("totals").GetProperty("current").GetProperty("conversations").GetInt32());
        Assert.Empty(Channels(onlyCampaign));

        // A: campaña el 5; el contacto escribe el 7 a las 10:00 y Laura responde a las 10:05: cuenta el 7, con su reloj.
        var a = await ConversationAsync(f, "573000000071", Bog(10, 5, 9));
        await RecipientAsync(f, campaign, a, await MessageAsync(f, a, Bog(10, 5, 9), 2, kind: 11, member: laura));
        await InboundAsync(f, a, Bog(10, 7, 10));
        await MessageAsync(f, a, Bog(10, 7, 10, 5), 2, member: laura);

        // B: el recordatorio de cita abre la conversación el 6 y el contacto no escribe: no cuenta.
        var b = await ConversationAsync(f, "573000000072", Bog(10, 6, 9));
        await TemplateSendAsync(f, b, Bog(10, 6, 9), laura, "qep_cita");

        // C: un asesor abre la conversación a mano el 6 y el contacto no escribe: cuenta (S3).
        var c = await ConversationAsync(f, "573000000073", Bog(10, 6, 10));
        await MessageAsync(f, c, Bog(10, 6, 10), 2, member: laura);

        // D: campaña en el periodo anterior (el 4) y el contacto escribe el 8: cuenta el 8, no en el anterior.
        var d = await ConversationAsync(f, "573000000074", Bog(10, 4, 9));
        await RecipientAsync(f, campaign, d, await MessageAsync(f, d, Bog(10, 4, 9), 2, kind: 11, member: laura));
        await InboundAsync(f, d, Bog(10, 8, 9));

        var report = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day");

        Assert.Equal(3, report.GetProperty("totals").GetProperty("current").GetProperty("conversations").GetInt32());
        Assert.Equal(0, report.GetProperty("totals").GetProperty("previous").GetProperty("conversations").GetInt32());
        Assert.Equal(2, report.GetProperty("totals").GetProperty("current").GetProperty("newContacts").GetInt32());
        Assert.Equal([0, 1, 1, 1, 0, 0, 0], report.GetProperty("series").EnumerateArray().Select(p => p.GetProperty("conversations").GetInt32()));
        var advisor = report.GetProperty("advisorResponse");
        Assert.Equal(1, advisor.GetProperty("answeredSessions").GetInt32());
        Assert.Equal(300, advisor.GetProperty("medianSeconds").GetInt64());
        Assert.Equal(1, advisor.GetProperty("unansweredSessions").GetInt32());
    }

    [Fact]
    public async Task AReactionDoesNotStartTheResponseClock()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");

        // A: atendida y resuelta en el periodo anterior; el 6 el contacto reacciona con un 👍, que la reabre: es conversación, sin reloj.
        var a = await ConversationAsync(f, "573000000061", Bog(10, 1, 9));
        await InboundAsync(f, a, Bog(10, 1, 9));
        await MessageAsync(f, a, Bog(10, 1, 9, 5), 2, member: laura);
        await ResolvedAsync(f, a, Bog(10, 2, 9), member: laura);
        await ReopenedAsync(f, a, Bog(10, 6, 9));
        await MessageAsync(f, a, Bog(10, 6, 9), direction: 1, kind: 9);

        // B: reacciona a las 9:00 y escribe a las 9:10; Laura responde a las 9:15: el reloj corre desde el texto (5 min, no 15).
        var b = await ConversationAsync(f, "573000000062", Bog(10, 7, 9));
        await MessageAsync(f, b, Bog(10, 7, 9), direction: 1, kind: 9);
        await InboundAsync(f, b, Bog(10, 7, 9, 10));
        await MessageAsync(f, b, Bog(10, 7, 9, 15), 2, member: laura);

        var report = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day");

        Assert.Equal(2, report.GetProperty("totals").GetProperty("current").GetProperty("conversations").GetInt32());
        var advisor = report.GetProperty("advisorResponse");
        Assert.Equal(1, advisor.GetProperty("answeredSessions").GetInt32());
        Assert.Equal(0, advisor.GetProperty("unansweredSessions").GetInt32());
        Assert.Equal(300, advisor.GetProperty("medianSeconds").GetInt64());
        Assert.Equal(0, report.GetProperty("firstResponse").GetProperty("unansweredSessions").GetInt32());
    }

    /// <summary>Cada ventana como <c>Ventana:desde..hasta=contactos</c>, en el orden del contrato.</summary>
    private static string[] Attended(JsonElement report) =>
        [.. report.GetProperty("attendedContacts").EnumerateArray().Select(w =>
            $"{w.GetProperty("window").GetString()}:{w.GetProperty("from").GetString()}..{w.GetProperty("to").GetString()}={w.GetProperty("contacts").GetInt32()}")];

    [Fact]
    public async Task AttendedContactsCountConversationsWithAHumanReplyInEachWindow()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        // Hoy es el 28 de octubre en Bogotá: hoy = 28; 7 días = 22–28; 30 días = 29 sep–28; este mes = 1–28.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        var campaign = await CampaignAsync(f, laura);
        await TemplateAsync(f, "qep_cobro", "BillingReminder");

        // A y B: a ambos lados de la medianoche de Bogotá del 27 al 28 (04:59Z y 05:00Z del 28): A es de hoy, B de ayer.
        var a = await ConversationAsync(f, "573000000081", Bog(10, 20, 9));
        await MessageAsync(f, a, new DateTimeOffset(2026, 10, 28, 5, 0, 0, TimeSpan.Zero), 2, member: laura);
        var b = await ConversationAsync(f, "573000000082", Bog(10, 20, 9));
        await MessageAsync(f, b, new DateTimeOffset(2026, 10, 28, 4, 59, 0, TimeSpan.Zero), 2, member: laura);

        // C: abierta hace 40 días y nunca resuelta; el contacto escribe hoy y Laura le responde tres veces: cuenta una.
        var c = await ConversationAsync(f, "573000000083", Bog(9, 18, 9));
        await InboundAsync(f, c, Bog(9, 18, 9));
        await InboundAsync(f, c, Bog(10, 28, 10));
        await MessageAsync(f, c, Bog(10, 28, 10, 5), 2, member: laura);
        await MessageAsync(f, c, Bog(10, 28, 10, 6), 2, member: laura);
        await MessageAsync(f, c, Bog(10, 28, 10, 7), 2, member: laura);

        // D: la misma persona por WhatsApp y por Instagram el 25: son dos conversaciones, dos usuarios.
        var dWhatsApp = await ConversationAsync(f, "573000000084", Bog(10, 25, 9));
        await MessageAsync(f, dWhatsApp, Bog(10, 25, 9), 2, member: laura);
        var dInstagram = await ConversationAsync(f, "17841400000000084", Bog(10, 25, 9), instagram: true);
        await MessageAsync(f, dInstagram, Bog(10, 25, 9), 2, member: laura, instagram: true);

        // E (5 de octubre): 30 días y este mes. F (30 de septiembre): sólo 30 días. G (28 de septiembre): ninguna.
        var e = await ConversationAsync(f, "573000000085", Bog(10, 5, 9));
        await MessageAsync(f, e, Bog(10, 5, 9), 2, member: laura);
        var fConversation = await ConversationAsync(f, "573000000086", Bog(9, 30, 9));
        await MessageAsync(f, fConversation, Bog(9, 30, 9), 2, member: laura);
        var g = await ConversationAsync(f, "573000000087", Bog(9, 28, 9));
        await MessageAsync(f, g, Bog(9, 28, 9), 2, member: laura);

        // Hoy, nada de esto es atención: importado, campaña, fallido, clave de API, cobro automático, programado, eco y sólo entrante.
        var imported = await ConversationAsync(f, "573000000088", Bog(10, 28, 9));
        await MarkImportedAsync(f, await MessageAsync(f, imported, Bog(10, 28, 9), 2, member: laura));
        var campaigned = await ConversationAsync(f, "573000000089", Bog(10, 28, 9));
        await RecipientAsync(f, campaign, campaigned, await MessageAsync(f, campaigned, Bog(10, 28, 9), 2, kind: 11, member: laura));
        var failed = await ConversationAsync(f, "573000000090", Bog(10, 28, 9));
        await MessageAsync(f, failed, Bog(10, 28, 9), 2, member: laura, status: 4);
        var apiKey = await ConversationAsync(f, "573000000091", Bog(10, 28, 9));
        await MessageAsync(f, apiKey, Bog(10, 28, 9), 2, sentByKind: 4);
        var billing = await ConversationAsync(f, "573000000092", Bog(10, 28, 9));
        await InboundAsync(f, billing, Bog(10, 28, 8));
        await TemplateSendAsync(f, billing, Bog(10, 28, 9), laura, "qep_cobro");
        var scheduled = await ConversationAsync(f, "573000000093", Bog(10, 28, 9));
        await InboundAsync(f, scheduled, Bog(10, 28, 8));
        await ScheduledSendAsync(f, scheduled, Bog(10, 28, 9), laura);
        var echo = await ConversationAsync(f, "573000000094", Bog(10, 28, 9));
        await InboundAsync(f, echo, Bog(10, 28, 8));
        await MessageAsync(f, echo, Bog(10, 28, 9), 2);
        var onlyInbound = await ConversationAsync(f, "573000000095", Bog(10, 28, 9));
        await InboundAsync(f, onlyInbound, Bog(10, 28, 9));

        // El 20, una conversación la responde sólo el chatbot y otra sólo un agente de IA: primera respuesta, nunca asesor ni atención.
        var bot = await ConversationAsync(f, "573000000096", Bog(10, 20, 9));
        await InboundAsync(f, bot, Bog(10, 20, 9));
        await MessageAsync(f, bot, Bog(10, 20, 9, 1), 2, sentByKind: 2);
        var agent = await ConversationAsync(f, "573000000097", Bog(10, 20, 10));
        await InboundAsync(f, agent, Bog(10, 20, 10));
        await MessageAsync(f, agent, Bog(10, 20, 10, 2), 2, sentByKind: 3);

        string[] both =
        [
            "Today:2026-10-28..2026-10-28=2", "Last7Days:2026-10-22..2026-10-28=5",
            "Last30Days:2026-09-29..2026-10-28=7", "ThisMonth:2026-10-01..2026-10-28=6",
        ];
        Assert.Equal(both, Attended(await GetOkAsync(f, "from=2026-10-28&to=2026-10-28&groupBy=day")));
        // Independientes del periodo y de la agrupación.
        Assert.Equal(both, Attended(await GetOkAsync(f, "from=2026-08-01&to=2026-08-31&groupBy=week")));

        Assert.Equal(
            [
                "Today:2026-10-28..2026-10-28=0", "Last7Days:2026-10-22..2026-10-28=1",
                "Last30Days:2026-09-29..2026-10-28=1", "ThisMonth:2026-10-01..2026-10-28=1",
            ],
            Attended(await GetOkAsync(f, "from=2026-10-28&to=2026-10-28&groupBy=day&channel=Instagram")));
        Assert.Equal(
            [
                "Today:2026-10-28..2026-10-28=2", "Last7Days:2026-10-22..2026-10-28=4",
                "Last30Days:2026-09-29..2026-10-28=6", "ThisMonth:2026-10-01..2026-10-28=5",
            ],
            Attended(await GetOkAsync(f, "from=2026-10-28&to=2026-10-28&groupBy=day&channel=WhatsApp")));

        var botDay = await GetOkAsync(f, "from=2026-10-20&to=2026-10-20&groupBy=day");
        var first = botDay.GetProperty("firstResponse");
        Assert.Equal(2, first.GetProperty("answeredSessions").GetInt32());
        Assert.Equal(90, first.GetProperty("averageSeconds").GetInt64());
        var advisor = botDay.GetProperty("advisorResponse");
        Assert.Equal(0, advisor.GetProperty("answeredSessions").GetInt32());
        Assert.Equal(2, advisor.GetProperty("unansweredSessions").GetInt32());
    }

    [Fact]
    public async Task AttendedContactsAreFourZeroWindowsWithoutDataAndDoNotLeakAcrossTenants()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var mine = await ArrangeAsync(database);
        using var other = await ArrangeAsync(database, line: 2);
        var (ajeno, _) = await SeedMemberAsync(other.ConnectionString, other.Tenant.TenantId, "Asesor Ajeno", "advisor");
        var conversation = await ConversationAsync(other, "573000000098", Bog(10, 28, 9));
        await MessageAsync(other, conversation, Bog(10, 28, 9), 2, member: ajeno);

        Assert.Equal(
            [
                "Today:2026-10-28..2026-10-28=0", "Last7Days:2026-10-22..2026-10-28=0",
                "Last30Days:2026-09-29..2026-10-28=0", "ThisMonth:2026-10-01..2026-10-28=0",
            ],
            Attended(await GetOkAsync(mine, "from=2026-10-05&to=2026-10-11&groupBy=day")));
        Assert.Equal(
            [
                "Today:2026-10-28..2026-10-28=1", "Last7Days:2026-10-22..2026-10-28=1",
                "Last30Days:2026-09-29..2026-10-28=1", "ThisMonth:2026-10-01..2026-10-28=1",
            ],
            Attended(await GetOkAsync(other, "from=2026-10-05&to=2026-10-11&groupBy=day")));
    }

    [Fact]
    public async Task ChatbotsShowTheirShareOfTheResolutionsOfEachChannelInThePeriod()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        var ventas = await ChatbotAsync(f, "Ventas");
        var soporte = await ChatbotAsync(f, "Soporte");

        // WhatsApp, 5 resoluciones. B la resuelve el bot, el contacto vuelve y la resuelve Laura: las dos cuentan.
        var a = await ConversationAsync(f, "573000000031", Bog(10, 5, 9));
        await ResolvedAsync(f, a, Bog(10, 5, 10), chatbot: ventas);
        var b = await ConversationAsync(f, "573000000032", Bog(10, 5, 11));
        await ResolvedAsync(f, b, Bog(10, 5, 12), chatbot: ventas);
        await ReopenedAsync(f, b, Bog(10, 6, 9));
        await ResolvedAsync(f, b, Bog(10, 6, 10), member: laura);
        var c = await ConversationAsync(f, "573000000033", Bog(10, 7, 9));
        await ResolvedAsync(f, c, Bog(10, 7, 10), chatbot: soporte);

        // El último instante del periodo en Bogotá (23:59 del 11) entra; es la quinta.
        var d = await ConversationAsync(f, "573000000034", Bog(10, 7, 11));
        await ResolvedAsync(f, d, Bog(10, 11, 23, 59), member: laura);

        // Instagram, 2 resoluciones: el denominador es por canal.
        var e = await ConversationAsync(f, "ig-1", Bog(10, 8, 9), instagram: true);
        await ResolvedAsync(f, e, Bog(10, 8, 10), chatbot: ventas, instagram: true);
        var g = await ConversationAsync(f, "ig-2", Bog(10, 8, 11), instagram: true);
        await ResolvedAsync(f, g, Bog(10, 8, 12), member: laura, instagram: true);

        // Fuera del periodo, a ambos lados (04 de octubre y 05:00Z del 12): ni numerador ni denominador.
        var outside = await ConversationAsync(f, "573000000035", Bog(10, 1, 9));
        await ResolvedAsync(f, outside, Bog(10, 4, 23, 59), chatbot: ventas);
        await ResolvedAsync(f, outside, new DateTimeOffset(2026, 10, 12, 5, 0, 0, TimeSpan.Zero), member: laura);

        // Importadas: created_at es la hora de la importación, no una resolución del periodo.
        var imported = await ConversationAsync(f, "573000000036", Bog(10, 9, 9));
        await MarkImportedAsync(f, await ResolvedAsync(f, imported, Bog(10, 9, 10), chatbot: ventas));
        await MarkImportedAsync(f, await ResolvedAsync(f, imported, Bog(10, 9, 11), member: laura));

        var report = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day");

        Assert.Equal(["Ventas:WhatsApp:2/5", "Ventas:Instagram:1/2", "Soporte:WhatsApp:1/5"], ChatbotBars(report));
        var first = report.GetProperty("chatbots")[0];
        Assert.Equal(ventas.ToString(), first.GetProperty("chatbotId").GetString());
        Assert.Equal(0.4, first.GetProperty("channels")[0].GetProperty("ratio").GetDouble(), 6);
        Assert.Equal(0.5, first.GetProperty("channels")[1].GetProperty("ratio").GetDouble(), 6);

        var instagramOnly = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day&channel=Instagram");
        Assert.Equal(["Ventas:Instagram:1/2"], ChatbotBars(instagramOnly));
    }

    [Fact]
    public async Task ChatbotsAreEmptyWhenOnlyMembersResolvedAndAMemberOnlyChannelHasNoRow()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");

        var report = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day");
        Assert.Equal(JsonValueKind.Array, report.GetProperty("chatbots").ValueKind);
        Assert.Empty(ChatbotBars(report));

        var instagram = await ConversationAsync(f, "ig-3", Bog(10, 8, 9), instagram: true);
        await ResolvedAsync(f, instagram, Bog(10, 8, 10), member: laura, instagram: true);
        Assert.Empty(ChatbotBars(await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day")));

        var ventas = await ChatbotAsync(f, "Ventas");
        var whatsApp = await ConversationAsync(f, "573000000037", Bog(10, 8, 11));
        await ResolvedAsync(f, whatsApp, Bog(10, 8, 12), chatbot: ventas);
        Assert.Equal(["Ventas:WhatsApp:1/1"], ChatbotBars(await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day")));
    }

    [Fact]
    public async Task DeletedChatbotsMergeIntoTheLastRow()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var ventas = await ChatbotAsync(f, "Ventas");

        // Los ids sin fila en automations.chatbots son chatbots borrados: el borrado es físico.
        var conversation = await ConversationAsync(f, "573000000038", Bog(10, 5, 9));
        await ResolvedAsync(f, conversation, Bog(10, 5, 10), chatbot: Guid.CreateVersion7());
        await ResolvedAsync(f, conversation, Bog(10, 5, 11), chatbot: Guid.CreateVersion7());
        await ResolvedAsync(f, conversation, Bog(10, 5, 12), chatbot: ventas);

        var report = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day");

        Assert.Equal(["Ventas:WhatsApp:1/3", "Chatbot eliminado:WhatsApp:2/3"], ChatbotBars(report));
        Assert.Equal(JsonValueKind.Null, report.GetProperty("chatbots")[1].GetProperty("chatbotId").ValueKind);
    }

    [Fact]
    public async Task ChatbotResolutionsDoNotLeakAcrossTenants()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var mine = await ArrangeAsync(database);
        using var other = await ArrangeAsync(database, line: 2);
        var ventas = await ChatbotAsync(mine, "Ventas");
        var ajeno = await ChatbotAsync(other, "Ajeno");

        await ResolvedAsync(mine, await ConversationAsync(mine, "573000000039", Bog(10, 5, 9)), Bog(10, 5, 10), chatbot: ventas);
        await ResolvedAsync(other, await ConversationAsync(other, "573000000040", Bog(10, 5, 9)), Bog(10, 5, 10), chatbot: ajeno);
        await ResolvedAsync(other, await ConversationAsync(other, "573000000041", Bog(10, 5, 11)), Bog(10, 5, 12));

        Assert.Equal(["Ventas:WhatsApp:1/1"], ChatbotBars(await GetOkAsync(mine, "from=2026-10-05&to=2026-10-11&groupBy=day")));
        Assert.Equal(["Ajeno:WhatsApp:1/2"], ChatbotBars(await GetOkAsync(other, "from=2026-10-05&to=2026-10-11&groupBy=day")));
    }

    private static string[] Channels(JsonElement report) =>
        [.. report.GetProperty("channelsWithData").EnumerateArray().Select(e => e.GetString()!)];

    [Fact]
    public async Task ChannelsWithDataHasOnlyWhatsAppWhenThatIsAllThereIs()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        await ConversationAsync(f, "573000000021", Bog(10, 5, 9));

        Assert.Equal(["WhatsApp"], Channels(await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day")));
    }

    [Fact]
    public async Task ChannelsWithDataCountsInstagramFoundOnlyInThePreviousPeriod()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        await ConversationAsync(f, "573000000022", Bog(10, 6, 9));
        await ConversationAsync(f, "ig-prev", Bog(9, 30, 9), instagram: true);

        Assert.Equal(["WhatsApp", "Instagram"], Channels(await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day")));
    }

    [Fact]
    public async Task ChannelsWithDataIgnoresTheChannelFilter()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        await ConversationAsync(f, "573000000023", Bog(10, 6, 9));
        await ConversationAsync(f, "ig-now", Bog(10, 7, 9), instagram: true);

        var report = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day&channel=WhatsApp");

        Assert.Equal(["WhatsApp", "Instagram"], Channels(report));
        Assert.Equal(1, report.GetProperty("totals").GetProperty("current").GetProperty("conversations").GetInt32());
    }

    [Fact]
    public async Task ChannelsWithDataCountsAReopenedSessionOfAnOlderConversation()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var old = await ConversationAsync(f, "ig-old", Bog(8, 1, 9), instagram: true);
        await ReopenedAsync(f, old, Bog(10, 8, 9));

        Assert.Equal(["Instagram"], Channels(await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day")));
    }

    [Fact]
    public async Task ChannelsWithDataIsEmptyWithoutData()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        await ConversationAsync(f, "573000000024", Bog(8, 1, 9));

        Assert.Empty(Channels(await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day")));
    }

    [Fact]
    public async Task ChannelsWithDataDoesNotLeakAcrossTenants()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var mine = await ArrangeAsync(database);
        using var other = await ArrangeAsync(database, line: 2);
        await ConversationAsync(other, "ig-other", Bog(10, 6, 9), instagram: true);
        await ConversationAsync(mine, "573000000025", Bog(10, 6, 9));

        Assert.Equal(["WhatsApp"], Channels(await GetOkAsync(mine, "from=2026-10-05&to=2026-10-11&groupBy=day")));
        Assert.Equal(["Instagram"], Channels(await GetOkAsync(other, "from=2026-10-05&to=2026-10-11&groupBy=day")));
    }

    [Fact]
    public async Task WithADefaultScheduleTheTimesCountOnlyBusinessHours()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");

        // Lunes 5 de octubre: el contacto escribe a las 07:00 (cerrado) y se le responde a las 08:10 (abierto desde las 08:00).
        var conversation = await ConversationAsync(f, "573000000010", Bog(10, 5, 7));
        await InboundAsync(f, conversation, Bog(10, 5, 7));
        await MessageAsync(f, conversation, Bog(10, 5, 8, 10), 2, member: laura);

        var without = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day");
        Assert.False(without.GetProperty("businessHoursApplied").GetBoolean());
        Assert.Equal(4200, without.GetProperty("firstResponse").GetProperty("medianSeconds").GetInt64());

        using (var scope = f.Factory.Services.CreateScope())
        {
            var weekly = Enumerable.Range(1, 7).Select(day => new WeekdayHours(day, day <= 5 ? [new TimeRange(480, 1080)] : [])).ToList();
            var schedule = BusinessHoursSchedule.Create(Guid.CreateVersion7(), f.Tenant.TenantId, "Oficina", weekly, [], null, new DateOnly(2026, 10, 1), NowUtc);
            schedule.MakeDefault(NowUtc);
            scope.ServiceProvider.GetRequiredService<IBusinessHoursRepository>().Add(schedule);
            await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
        }

        var with = await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=day");
        Assert.True(with.GetProperty("businessHoursApplied").GetBoolean());
        Assert.Equal(600, with.GetProperty("firstResponse").GetProperty("medianSeconds").GetInt64());
        Assert.Equal(600, with.GetProperty("advisorResponse").GetProperty("medianSeconds").GetInt64());
    }

    [Fact]
    public async Task WithoutThePermissionItIsForbiddenAndBadRangesAreUnprocessable()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        using var noPermission = CreateClient(f.Factory, f.Tenant.OwnerUserId, f.Tenant.TenantId);

        var forbidden = await noPermission.GetAsync(f.Url("from=2026-10-05&to=2026-10-11&groupBy=day"), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var tooLong = await f.Client.GetAsync(f.Url("from=2026-01-01&to=2026-04-03&groupBy=day"), Ct);
        Assert.True(tooLong.StatusCode == HttpStatusCode.UnprocessableEntity, await tooLong.Content.ReadAsStringAsync(Ct));
        Assert.Equal("messaging.report.range_too_large", (await ProblemAsync(tooLong)).Code);

        var justEnough = await f.Client.GetAsync(f.Url("from=2026-01-01&to=2026-04-02&groupBy=day"), Ct);
        Assert.Equal(HttpStatusCode.OK, justEnough.StatusCode);

        var badGrouping = await f.Client.GetAsync(f.Url("from=2026-10-05&to=2026-10-11&groupBy=year"), Ct);
        Assert.True(badGrouping.StatusCode == HttpStatusCode.UnprocessableEntity, "grouping: " + await badGrouping.Content.ReadAsStringAsync(Ct));
        Assert.Contains("groupBy", (await ProblemAsync(badGrouping)).ErrorKeys);

        var missingFrom = await f.Client.GetAsync(f.Url("to=2026-10-11&groupBy=day"), Ct);
        Assert.True(missingFrom.StatusCode == HttpStatusCode.UnprocessableEntity, "from: " + await missingFrom.Content.ReadAsStringAsync(Ct));
        Assert.Contains("from", (await ProblemAsync(missingFrom)).ErrorKeys);
    }

    [Fact]
    public async Task WithTheMessagingModuleOffItIsForbiddenWithTheModuleCode()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database, enableMessaging: false);

        var response = await f.Client.GetAsync(f.Url("from=2026-10-05&to=2026-10-11&groupBy=day"), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", (await ProblemAsync(response)).Code);
    }
}
