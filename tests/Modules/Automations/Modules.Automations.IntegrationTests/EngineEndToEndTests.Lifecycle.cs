using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Modules.Automations.Api;
using Modules.Automations.Application;
using Modules.Automations.Infrastructure.Engine;
using static Modules.Automations.IntegrationTests.AutomationsApiHarness;

namespace Modules.Automations.IntegrationTests;

/// <summary>
/// La vida de una corrida de punta a punta (tarea 7): el orden de los entrantes de una conversación (§5.2, uno por unidad), la ventana
/// cerrada a mitad de corrida (D-M9, D-M14), la palabra de reinicio y los intentos agotados (D-C7, D-M7), el abandono a las 24 h y la purga
/// del inbox (D-M13, P2-R7), la reapertura (D-M16), el chatbot que dejó de atender (D-M15) y el rechazo de Graph (D-M14).
/// </summary>
public sealed partial class EngineEndToEndTests
{
    private static Task<string> RunsAsync(Fixture f) =>
        ScalarAsync<string>(f.ConnectionString, "SELECT string_agg(status, ',' ORDER BY started_at) FROM automations.conversation_runs");

    private static async Task<HttpResponseMessage> ChatbotActionAsync(Fixture f, string action)
    {
        using var admin = CreateClient(f.Host, f.Tenant.OwnerUserId, f.Tenant.TenantId, ManagePermissions);
        var url = $"{AutomationsUrl(f.Tenant.TenantId)}/chatbots/{f.ChatbotId}";
        var editor = (await admin.GetFromJsonAsync<ChatbotEditorDto>(url, Ct))!;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{url}/{action}");
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{editor.Chatbot.Version}\"");
        return await admin.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> DeleteChatbotAsync(Fixture f)
    {
        using var admin = CreateClient(f.Host, f.Tenant.OwnerUserId, f.Tenant.TenantId, ManagePermissions);
        var url = $"{AutomationsUrl(f.Tenant.TenantId)}/chatbots/{f.ChatbotId}";
        var editor = (await admin.GetFromJsonAsync<ChatbotEditorDto>(url, Ct))!;
        using var request = new HttpRequestMessage(HttpMethod.Delete, url);
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{editor.Chatbot.Version}\"");
        return await admin.SendAsync(request, Ct);
    }

    /// <summary>Spec 2026-11-03 D-7: con el bot atendiendo (conversación abierta, sin asesor, asistente activo) borrar es 409, aunque el
    /// chatbot esté pausado.</summary>
    [Fact]
    public async Task DeletingWhileTheBotAttendsIs409()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        Assert.Equal("Waiting", await RunAsync(f, "status"));
        Assert.Equal(HttpStatusCode.OK, (await ChatbotActionAsync(f, "pause")).StatusCode);

        var response = await DeleteChatbotAsync(f);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("automations.chatbot.has_live_runs", (await ProblemAsync(response)).Code);
    }

    /// <summary>Spec 2026-11-18 («Lifecycle»), plan Task 12: un borrado que el 409 rechaza no escribe el aviso de liberación: los archivos del
    /// chatbot siguen en uso, y el aviso sale en la misma transacción que el borrado o no sale.</summary>
    [Fact]
    public async Task ADeleteRefusedForLiveRunsWritesNothing()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        Assert.Equal("Waiting", await RunAsync(f, "status"));
        Assert.Equal(HttpStatusCode.OK, (await ChatbotActionAsync(f, "pause")).StatusCode);
        Assert.Equal(1, await ExecuteAsync(f.ConnectionString,
            "UPDATE automations.chatbots SET draft_flow = @flow::jsonb WHERE id = @id",
            ("flow", ChatbotMediaReferencesTests.MediaFlow(Guid.CreateVersion7())), ("id", f.ChatbotId)));

        var response = await DeleteChatbotAsync(f);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM automations.chatbots WHERE id = @id", ("id", f.ChatbotId)));
        Assert.Equal(0L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = @event", ("event", ChatbotsApiTests.MediaReleasedEvent)));
    }

    /// <summary>D-7: la decisión no depende de la señal. Un asesor tomó la conversación y el worker todavía no cerró la corrida
    /// (sigue <c>Waiting</c>): ya no hay a quién dejar hablando solo, así que se puede borrar.</summary>
    [Fact]
    public async Task DeletingAfterAnAdvisorTookItIs204()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        Assert.Equal(HttpStatusCode.OK, (await ChatbotActionAsync(f, "pause")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ConversationActionAsync(f, "take")).StatusCode);

        var response = await DeleteChatbotAsync(f);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM automations.chatbots WHERE id = @id", ("id", f.ChatbotId)));
    }

    /// <summary>El incidente: un asesor resuelve la conversación mientras la corrida espera y el cliente no vuelve a escribir. La señal
    /// <c>ReleaseRun</c> cierra la corrida sin un entrante, el bot no manda nada y el chatbot se puede borrar.</summary>
    [Fact]
    public async Task AnAdvisorResolvingReleasesTheBotWithoutTheCustomerWriting()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        Assert.Equal("Waiting", await RunAsync(f, "status"));
        var sendsBefore = f.Meta.Sends().Count;

        Assert.Equal(HttpStatusCode.OK, (await ConversationActionAsync(f, "resolve")).StatusCode);
        await DrainAutomationsAsync(f.Host);

        Assert.Equal("Interrupted", await RunAsync(f, "status"));
        Assert.Equal("interrupted", await ScalarAsync<string>(f.ConnectionString, "SELECT outcome FROM messaging.automation_inbox WHERE kind = 'ReleaseRun'"));
        Assert.Equal(1L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM automations.run_units u JOIN messaging.automation_inbox i ON i.message_id = u.inbound_message_id WHERE u.trigger = 'Closed' AND u.closed_reason = 'human_took_over' AND i.kind = 'ReleaseRun'"));
        Assert.Equal(sendsBefore, f.Meta.Sends().Count);
        Assert.Equal(HttpStatusCode.OK, (await ChatbotActionAsync(f, "pause")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteChatbotAsync(f)).StatusCode);
    }

    /// <summary>D-6a y D-7: pausar el asistente a mano no encola nada y deja la corrida <c>Waiting</c>, pero nadie la atiende: se puede borrar.</summary>
    [Fact]
    public async Task DeletingWithAManualPauseIs204()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        Assert.Equal(HttpStatusCode.OK, (await ChatbotActionAsync(f, "pause")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ConversationActionAsync(f, "automation/pause")).StatusCode);

        var response = await DeleteChatbotAsync(f);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("Waiting", await RunAsync(f, "status"));
    }

    /// <summary>§5.2: con una fila por pasada se ve que el segundo entrante espera al primero; al revés, la cédula caería en los botones
    /// como intento inválido y el toque dejaría la corrida esperando la pregunta.</summary>
    [Fact]
    public async Task TwoInboundsAreProcessedInOrderOnePerPass()
    {
        // Host propio, fuera del pool: otra configuración del host (Automations:Workers:InboxBatchSize).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database, inboxBatchSize: 1);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);

        await TapAsync(f, "w2", "tech", "Servicio técnico");
        await InboundAsync(f, "w3", "10203");
        await DrainAutomationsAsync(f.Host);

        Assert.Equal("Waiting|n3|0|", await RunAsync(f, "status || '|' || current_node_id || '|' || attempts || '|' || coalesce(variables->>'cedula', '')"));
        Assert.Equal("started,advanced,-", await OutcomesAsync(f));

        await DrainAutomationsAsync(f.Host);

        Assert.Equal("Resolved|10203", await RunAsync(f, "status || '|' || (variables->>'cedula')"));
        Assert.Equal("started,advanced,ended", await OutcomesAsync(f));
    }

    /// <summary>D-M9 y D-M14: la respuesta llega pero la ventana ya se cerró (un HTTP lento, en la práctica): el bot no envía, la corrida
    /// termina <c>WindowClosed</c> y la conversación vuelve a None sin pasar a un asesor.</summary>
    [Fact]
    public async Task AClosedWindowEndsWindowClosedAndReturnsToNone()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        await TapAsync(f, "w2", "tech", "Servicio técnico");
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET last_inbound_at = now() - interval '25 hours'");

        await DrainAutomationsAsync(f.Host);

        Assert.Equal("WindowClosed|", await RunAsync(f, "status || '|' || coalesce(failure_code, '')"));
        Assert.Equal("Open|None|", await ConversationAsync(f, "status || '|' || automation_status || '|' || coalesce(automation_pause_reason, '')"));
        Assert.Equal("started,ended", await OutcomesAsync(f));
        Assert.Equal(2, f.Meta.Sends().Count);
        Assert.Equal(0L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM messaging.messages WHERE kind = 13 AND details->>'type' = 'AutomationPaused'"));
        Assert.Equal(0L, await AuditAsync(f, "automations.run.failed"));
    }

    /// <summary>D-C7: la palabra de reinicio, escrita en una pregunta, vuelve a la bienvenida y olvida lo capturado.</summary>
    [Fact]
    public async Task TheRestartKeywordRestartsTheRun()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        await TapAsync(f, "w2", "tech", "Servicio técnico");
        await DrainAutomationsAsync(f.Host);

        await InboundAsync(f, "w3", "Reiniciar");
        await DrainAutomationsAsync(f.Host);

        var sends = f.Meta.Sends();
        Assert.Equal(5, sends.Count);
        Assert.Equal(sends[..2], sends[3..]);
        Assert.Equal("Waiting|n2|0|false|false|Laura", await RunAsync(f,
            "status || '|' || current_node_id || '|' || attempts || '|' || (variables ? 'cedula')::text || '|' || (variables ? 'motivo')::text || '|' || (variables->>'nombre_contacto')"));
        Assert.Equal("started,advanced,advanced", await OutcomesAsync(f));
        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM automations.conversation_runs"));
    }

    /// <summary>D-M7: tres respuestas inválidas con «no válido» sin conectar reinician la corrida desde el primer bloque.</summary>
    [Fact]
    public async Task ThreeInvalidAnswersRestart()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        await TapAsync(f, "w2", "tech", "Servicio técnico");
        await DrainAutomationsAsync(f.Host);

        foreach (var wamid in new[] { "w3", "w4", "w5" })
        {
            await InboundAsync(f, wamid, "abc");
            await DrainAutomationsAsync(f.Host);
        }

        var sends = f.Meta.Sends();
        // Bienvenida y botones, la pregunta y sus dos repeticiones, y otra vez bienvenida y botones.
        Assert.Equal(7, sends.Count);
        Assert.Equal(new[] { sends[2], sends[2] }, sends[3..5]);
        Assert.Equal(sends[..2], sends[5..]);
        Assert.Equal("Waiting|n2|0|false", await RunAsync(f, "status || '|' || current_node_id || '|' || attempts || '|' || (variables ? 'motivo')::text"));
    }

    /// <summary>D-M13: una corrida en espera más de 24 h sin entrante termina <c>Abandoned</c> y suelta la conversación (D-M14); el siguiente
    /// entrante arranca otra. Una que espera desde hace menos no se toca.</summary>
    [Fact]
    public async Task AWaitingRunOlderThanADayIsAbandoned()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database, trigger: "Keyword", keywords: ["hola"]);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);

        await SweepAutomationsAsync(f.Host, DateTimeOffset.UtcNow);
        Assert.Equal("Waiting", await RunAsync(f, "status"));

        await ExecuteAsync(f.ConnectionString, "UPDATE automations.conversation_runs SET updated_at = now() - interval '25 hours'");
        await SweepAutomationsAsync(f.Host, DateTimeOffset.UtcNow);

        Assert.Equal("Abandoned||true", await RunAsync(f, "status || '|' || coalesce(failure_code, '') || '|' || (ended_at IS NOT NULL)::text"));
        Assert.Equal("Open|None", await ConversationAsync(f, "status || '|' || automation_status"));
        Assert.Equal(1L, await AuditAsync(f, "automations.run.abandoned"));

        await InboundAsync(f, "w2", "hola");
        await DrainAutomationsAsync(f.Host);

        Assert.Equal("Abandoned,Waiting", await RunsAsync(f));
        Assert.Equal("started,started", await OutcomesAsync(f));
        Assert.Equal(4, f.Meta.Sends().Count);
    }

    /// <summary>D-M15, P2-R25: tomar, atender más de 24 h y devolver al asistente deja la corrida vieja en espera. El barrido la termina
    /// <c>Interrupted</c> (una persona intervino), no la abandona ni suelta la conversación: sigue <c>Active</c> y el siguiente entrante
    /// arranca otra corrida desde el primer nodo, sin el disparador.</summary>
    [Fact]
    public async Task TheSweepDoesNotUndoAHumanResume()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        Assert.Equal(HttpStatusCode.OK, (await ConversationActionAsync(f, "take")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ConversationActionAsync(f, "automation/resume")).StatusCode);
        await ExecuteAsync(f.ConnectionString, "UPDATE automations.conversation_runs SET updated_at = now() - interval '25 hours'");

        await SweepAutomationsAsync(f.Host, DateTimeOffset.UtcNow);

        Assert.Equal("Interrupted", await RunAsync(f, "status"));
        Assert.Equal("Open|Active", await ConversationAsync(f, "status || '|' || automation_status"));
        Assert.Equal(0L, await AuditAsync(f, "automations.run.abandoned"));

        await InboundAsync(f, "w2", "Ya volví");
        await DrainAutomationsAsync(f.Host);

        Assert.Equal("Interrupted,Waiting", await ScalarAsync<string>(f.ConnectionString,
            "SELECT string_agg(status, ',' ORDER BY started_at) FROM automations.conversation_runs"));
        Assert.Equal("started,started", await OutcomesAsync(f));
        var sends = f.Meta.Sends();
        Assert.Equal(4, sends.Count);
        Assert.Equal(sends[0], sends[2]);
    }

    /// <summary>P2-R7: el barrido purga las filas del inbox procesadas hace más de <c>InboxRetentionDays</c>; las recientes y las pendientes
    /// quedan.</summary>
    [Fact]
    public async Task TheSweepPurgesProcessedInboxRowsPastTheRetention()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        await InboundAsync(f, "w2", "no sé");
        await DrainAutomationsAsync(f.Host);
        await ExecuteAsync(f.ConnectionString,
            """
            UPDATE messaging.automation_inbox AS inbox SET processed_at = now() - interval '8 days'
              FROM messaging.messages AS message WHERE message.id = inbox.message_id AND message.wamid = 'w1'
            """);
        await InboundAsync(f, "w3", "tampoco");

        await SweepAutomationsAsync(f.Host, DateTimeOffset.UtcNow);

        Assert.Equal("advanced,-", await OutcomesAsync(f));
    }

    /// <summary>D-M16: el bot resolvió la conversación; el cliente vuelve a escribir, el entrante la reabre (<c>opened</c>) y el disparador
    /// <c>NewConversation</c> arranca otra corrida.</summary>
    [Fact]
    public async Task AResolvedConversationReopenedByTheCustomerStartsAgain()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        await TapAsync(f, "w2", "tech", "Servicio técnico");
        await DrainAutomationsAsync(f.Host);
        await InboundAsync(f, "w3", "10203");
        await DrainAutomationsAsync(f.Host);
        Assert.Equal("Resolved|None", await ConversationAsync(f, "status || '|' || automation_status"));

        await InboundAsync(f, "w4", "Hola otra vez");
        await DrainAutomationsAsync(f.Host);

        Assert.Equal("true,false,false,true", await ScalarAsync<string>(f.ConnectionString,
            "SELECT string_agg(opened::text, ',' ORDER BY created_at, message_id) FROM messaging.automation_inbox WHERE kind = 'Engine'"));
        Assert.Equal("Resolved,Waiting", await RunsAsync(f));
        Assert.Equal("started,advanced,ended,started", await OutcomesAsync(f));
        Assert.Equal($"Open|Active|{f.ChatbotId}", await ConversationAsync(f, "status || '|' || automation_status || '|' || automation_chatbot_id"));
        Assert.Equal(6, f.Meta.Sends().Count);
    }

    /// <summary>Review Focus 3 (spec 2026-11-03 D-6): el bot resuelve con <c>Conversation.Resolve</c> y se pasa a un asesor por su propio
    /// camino; ninguna de las dos rutas pasa por un handler de Mensajería, así que ninguna deja una señal <c>ReleaseRun</c>.</summary>
    [Fact]
    public async Task TheBotResolvingOrHandingOffQueuesNoReleaseRow()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        await TapAsync(f, "w2", "tech", "Servicio técnico");
        await DrainAutomationsAsync(f.Host);
        await InboundAsync(f, "w3", "10203");
        await DrainAutomationsAsync(f.Host);
        Assert.Equal("Resolved|None", await ConversationAsync(f, "status || '|' || automation_status"));

        Assert.Equal(0L, await ReleaseRowsAsync(f));
    }

    // Spec 2026-10-23 D-X7: lo que el chatbot viejo ya atiende termina con él; lo nuevo lo arranca el nuevo.
    [Fact]
    public async Task ALiveRunOfTheFormerChatbotFinishesWithItAfterATakeOver()
    {
        const string secondWaId = "573009998877";
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        Assert.Equal("Waiting|n2", await RunAsync(f, "status || '|' || current_node_id"));

        // «Ventas» (mismo flujo) pide la conexión y la toma al publicar con takeOverConnectionIds, como lo hace la pantalla al confirmar.
        using var admin = CreateClient(f.Host, f.Tenant.OwnerUserId, f.Tenant.TenantId, ManagePermissions);
        var chatbots = $"{AutomationsUrl(f.Tenant.TenantId)}/chatbots";
        var created = await admin.PostAsJsonAsync(
            chatbots,
            new CreateChatbotRequest("Ventas", "Atiende ventas.", "NewConversation", [], [f.ConnectionId], new ChatbotSourceRequest("blank", null, null, null)),
            Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var editor = (await created.Content.ReadFromJsonAsync<ChatbotEditorDto>(Ct))!;
        var ventasId = editor.Chatbot.Id;
        using var draft = new HttpRequestMessage(HttpMethod.Put, $"{chatbots}/{ventasId}/draft")
        {
            Content = JsonContent.Create(new SaveDraftRequest(JsonDocument.Parse(FlowJson).RootElement, JsonDocument.Parse("{}").RootElement)),
        };
        draft.Headers.TryAddWithoutValidation("If-Match", $"\"{editor.Chatbot.Version}\"");
        var saved = await admin.SendAsync(draft, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var version = (await saved.Content.ReadFromJsonAsync<DraftSavedDto>(Ct))!.Version;
        using var publish = new HttpRequestMessage(HttpMethod.Post, $"{chatbots}/{ventasId}/publish")
        {
            Content = JsonContent.Create(new { takeOverConnectionIds = new[] { f.ConnectionId } }),
        };
        publish.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        Assert.Equal(HttpStatusCode.OK, (await admin.SendAsync(publish, Ct)).StatusCode);

        await TapAsync(f, "w2", "tech", "Servicio técnico");
        await DrainAutomationsAsync(f.Host);
        var response = await PostWebhookAsync(f.Anonymous, Payloads.InboundText(PhoneNumberId, secondWaId, "w3", Timestamp("w3"), "Hola"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await DrainDeliveriesAsync(f.Host);
        await DrainAutomationsAsync(f.Host);

        Assert.Equal($"{f.ChatbotId}|Waiting|n3", await ScalarAsync<string>(f.ConnectionString,
            """
            SELECT string_agg(r.chatbot_id::text || '|' || r.status || '|' || r.current_node_id, ',')
            FROM automations.conversation_runs r JOIN messaging.conversations c ON c.id = r.conversation_id WHERE c.wa_id = @wa
            """, ("wa", WaId)));
        Assert.Equal($"{ventasId}|Waiting|n2", await ScalarAsync<string>(f.ConnectionString,
            """
            SELECT string_agg(r.chatbot_id::text || '|' || r.status || '|' || r.current_node_id, ',')
            FROM automations.conversation_runs r JOIN messaging.conversations c ON c.id = r.conversation_id WHERE c.wa_id = @wa
            """, ("wa", secondWaId)));
    }

    /// <summary>§5.2 paso 3 y D-M14: devuelta al asistente (Active sin corrida) con el chatbot de la conexión en pausa, la conversación
    /// vuelve a None y la fila queda <c>skipped</c>.</summary>
    [Fact]
    public async Task AnUnpublishedChatbotOnAnActiveConversationEndsIt()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database, trigger: "Keyword", keywords: ["hola"]);
        await InboundAsync(f, "w1", "buenas tardes");
        await DrainAutomationsAsync(f.Host);
        await ExecuteAsync(f.ConnectionString,
            "UPDATE messaging.conversations SET automation_status = 'Active', automation_started_at = now(), automation_chatbot_id = @c, automation_bot_kind = 1, version = version + 1",
            ("c", f.ChatbotId));
        Assert.Equal(HttpStatusCode.OK, (await ChatbotActionAsync(f, "pause")).StatusCode);

        await InboundAsync(f, "w2", "hola");
        await DrainAutomationsAsync(f.Host);

        Assert.Equal("None", await ConversationAsync(f, "automation_status"));
        Assert.Equal("skipped,skipped", await OutcomesAsync(f));
        Assert.Empty(f.Meta.Sends());
        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM automations.conversation_runs"));
    }

    /// <summary>D-M14 y P2-R21 a mitad de corrida: Graph rechaza la pregunta (131026, el número no recibe), la corrida termina
    /// <c>Failed</c> con el código de Mensajería y la conversación pasa a un asesor.</summary>
    [Fact]
    public async Task AGraphRejectionFailsTheRunAndHandsOff()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        f.Meta.RejectFrom = 3;
        f.Meta.RejectCode = 131026;

        await TapAsync(f, "w2", "tech", "Servicio técnico");
        await DrainAutomationsAsync(f.Host);

        Assert.Equal("Failed|messaging.message.rejected|tech", await RunAsync(f, "status || '|' || failure_code || '|' || (variables->'motivo'->>'id')"));
        Assert.Equal("Open|Paused|Handoff", await ConversationAsync(f, "status || '|' || automation_status || '|' || automation_pause_reason"));
        Assert.Equal("started,run_failed", await OutcomesAsync(f));
        Assert.Equal(0L, await ReleaseRowsAsync(f));
        Assert.Equal(1L, await AuditAsync(f, "automations.run.failed"));
        Assert.Equal(1L, await CountAsync(f.ConnectionString,
            "SELECT count(*) FROM messaging.messages WHERE kind = 13 AND details->>'type' = 'AutomationPaused'"));
    }

    /// <summary>Ruling P2-R42: la ingesta sólo mira <c>messaging</c>, así que con <c>automations</c> apagado la fila igual llega; el motor la
    /// cierra <c>skipped</c> sin contestar ni arrancar nada.</summary>
    [Fact]
    public async Task WithTheModuleOffTheBotStaysSilent()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        Assert.Equal(1, await DisableModuleAsync(f.ConnectionString, f.Tenant.TenantId, "automations"));

        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);

        Assert.Empty(f.Meta.Sends());
        Assert.Equal("Open|None", await ConversationAsync(f, "status || '|' || automation_status"));
        Assert.Equal("skipped", await OutcomesAsync(f));
        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM automations.conversation_runs"));
    }

    /// <summary>P2-R42: apagarlo con una corrida esperando. El siguiente entrante la termina <c>Interrupted</c>, devuelve la conversación
    /// a None (la bandeja deja de mostrarla atendida por el bot) y no manda nada. La caché del módulo (60 s) se vacía a mano: es lo que
    /// pasa solo al minuto.</summary>
    [Fact]
    public async Task TurningTheModuleOffInterruptsALiveRun()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        Assert.Equal("Waiting|Active", await RunAsync(f, "status || '|' || (SELECT automation_status FROM messaging.conversations)"));

        await DisableModuleAsync(f.ConnectionString, f.Tenant.TenantId, "automations");
        f.Host.Services.GetRequiredService<IMemoryCache>().Remove(AutomationsModuleStatus.CacheKey(f.Tenant.TenantId));
        await TapAsync(f, "w2", "tech", "Servicio técnico");
        await DrainAutomationsAsync(f.Host);

        Assert.Equal(2, f.Meta.Sends().Count);
        Assert.Equal("Interrupted", await RunAsync(f, "status"));
        Assert.Equal("Open|None|", await ConversationAsync(f, "status || '|' || automation_status || '|' || coalesce(automation_step, '')"));
        Assert.Equal("started,skipped", await OutcomesAsync(f));
    }
}
