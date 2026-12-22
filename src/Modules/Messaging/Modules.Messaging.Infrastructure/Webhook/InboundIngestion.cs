using Microsoft.EntityFrameworkCore;
using Modules.Messaging.Domain;
using Modules.Messaging.Infrastructure.Persistence;
using Npgsql;

namespace Modules.Messaging.Infrastructure.Webhook;

/// <summary>Spec 2026-10-09 §7.5, literal: tres sentencias en una transacción, sin pasar por el agregado,
/// para que dos pods sobre la misma conversación sumen bien sin reintentos.</summary>
internal static class InboundIngestion
{
    public const int PreviewMaxLength = Conversation.PreviewMaxLength;

    /// <summary>§9.5 (P5): la adopción de una fila vieja choca con una conversación que otro pod creó con el mismo BSUID
    /// entre el SELECT y el UPDATE. Se reintenta una vez: la segunda vuelta encuentra la nueva por BSUID.</summary>
    private const string ConnectionUserIndex = "IX_conversations_connection_user";

    /// <returns>El mensaje insertado con su conversación y su asignado (spec 2026-10-14: a quién le suena), o <c>null</c> si
    /// Meta lo reenvió (ya estaba).</returns>
    /// <param name="enqueueAutomation">Spec 2026-10-21 D-M1: deja el entrante en <c>automation_inbox</c>, en esta misma transacción, si
    /// quedó sin asesor, con la automatización en None o Active y de un tipo que el motor entiende. Instagram pasa <c>false</c> (D-M6).</param>
    /// <param name="channel">Spec 2026-10-14 decisión 4: lo escribe la conversación al nacer; después no cambia.</param>
    /// <param name="position">Spec 2026-10-21 D-M1: la posición del mensaje dentro de su change. Sólo corre el <c>created_at</c> y el
    /// <c>next_attempt_at</c> de la fila de <c>automation_inbox</c> (un microsegundo por posición); el mensaje, la conversación, los eventos y
    /// el medio se quedan con el <c>now</c> de verdad.</param>
    /// <param name="onlyBotKind">Spec 2026-10-29 §6.1: si viene, la fila sólo se encola cuando el bot que le toca es de ese tipo. Instagram
    /// pasa <see cref="BotKind.Agent"/>: el motor de chatbots sigue sin Instagram (D-M6).</param>
    public static async Task<IngestedInbound?> IngestAsync(
        MessagingDbContext dbContext, Guid tenantId, Guid connectionId, InboundMessage message, InboundContext context, DateTimeOffset now,
        bool enqueueAutomation, CancellationToken cancellationToken, ConversationChannel channel = ConversationChannel.WhatsApp, int position = 0,
        BotKind? onlyBotKind = null)
    {
        try
        {
            return await IngestOnceAsync(dbContext, tenantId, connectionId, message, context, now, channel, enqueueAutomation, onlyBotKind, position, cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation && exception.ConstraintName == ConnectionUserIndex)
        {
            return await IngestOnceAsync(dbContext, tenantId, connectionId, message, context, now, channel, enqueueAutomation, onlyBotKind, position, cancellationToken);
        }
    }

    /// <summary>
    /// Spec 2026-10-14 D-I3: un <c>is_echo</c> de Instagram es un saliente que el negocio mandó desde la app (o desde QEP, que ya lo
    /// guardó con su <c>mid</c>: el <c>ON CONFLICT</c> lo deja pasar). Entra como <c>Outbound</c>, <c>Sent</c>, sin autor ni
    /// <c>client_id</c>; mueve la foto de la lista y la actividad, pero no el contador ni la ventana: no es un entrante. Si la
    /// conversación no existe (el negocio escribió primero desde la app) se crea con el contexto resuelto afuera. Devuelve lo
    /// commiteado, para avisar que la conversación cambió (spec 2026-10-14, tiempo real); <c>null</c> si el <c>mid</c> ya estaba.
    /// </summary>
    public static async Task<IngestedInbound?> IngestEchoAsync(
        MessagingDbContext dbContext, Guid tenantId, Guid connectionId, InboundMessage message, InboundContext context, DateTimeOffset now,
        ConversationChannel channel, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var resolved = await ResolveHoldingCustomerAsync(dbContext, tenantId, connectionId, message, context, now, channel, cancellationToken);
        var conversationId = resolved.Id;
        // El cliente que quedó sostenido: si fusionaron al resuelto afuera, es el que queda.
        context = resolved.Context;
        var messageId = Guid.CreateVersion7();
        var kind = MessageColumnCodes.ToCode(message.Kind);
        var inserted = await dbContext.Database.SqlQuery<Guid>(
            $"""
            INSERT INTO messaging.messages (id, conversation_id, tenant_id, connection_id, occurred_at, direction, kind, status, text, caption, details, wamid, reply_to_wamid, reply_to_message_id, created_at)
            VALUES ({messageId}, {conversationId}, {tenantId}, {connectionId}, {message.OccurredAt}, 2, {kind}, 1, {message.Text}, {message.Caption}, {message.DetailsJson}::jsonb, {message.Wamid}, {message.QuotedWamid},
                    (SELECT id FROM messaging.messages WHERE connection_id = {connectionId} AND wamid = {message.QuotedWamid}), {now})
            ON CONFLICT (connection_id, wamid) WHERE wamid IS NOT NULL DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(cancellationToken);
        if (inserted.Count == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        var preview = Preview(message);
        var echoState = (await dbContext.Database.SqlQuery<EchoState>(
            $"""
            UPDATE messaging.conversations SET
                customer_id            = COALESCE(customer_id, {context.CustomerId}),
                last_activity_at       = GREATEST(last_activity_at, {message.OccurredAt}),
                last_message_id        = CASE WHEN last_message_at IS NULL OR {message.OccurredAt} >= last_message_at THEN {messageId} ELSE last_message_id END,
                last_message_direction = CASE WHEN last_message_at IS NULL OR {message.OccurredAt} >= last_message_at THEN 2 ELSE last_message_direction END,
                last_message_kind      = CASE WHEN last_message_at IS NULL OR {message.OccurredAt} >= last_message_at THEN {kind} ELSE last_message_kind END,
                last_message_preview   = CASE WHEN last_message_at IS NULL OR {message.OccurredAt} >= last_message_at THEN {preview} ELSE last_message_preview END,
                last_message_status    = CASE WHEN last_message_at IS NULL OR {message.OccurredAt} >= last_message_at THEN 1 ELSE last_message_status END,
                last_message_at        = GREATEST(last_message_at, {message.OccurredAt}),
                updated_at             = {now},
                version                = version + 1
            WHERE id = {conversationId}
            RETURNING assigned_member_id AS "AssignedMemberId", automation_status AS "AutomationStatus"
            """).ToListAsync(cancellationToken)).Single();

        if (message.Media is { } media)
        {
            await InsertMediaAsync(dbContext, messageId, media, now, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        // Un eco nunca encola: no es un entrante, y Opened sólo tiene sentido para uno.
        return new IngestedInbound(messageId, conversationId, echoState.AssignedMemberId, echoState.AutomationStatus, Opened: false);
    }

    private static async Task<IngestedInbound?> IngestOnceAsync(
        MessagingDbContext dbContext, Guid tenantId, Guid connectionId, InboundMessage message, InboundContext context, DateTimeOffset now,
        ConversationChannel channel, bool enqueueAutomation, BotKind? onlyBotKind, int position, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 1. La conversación (spec 2026-10-10 §8.1), con el candado de su cliente tomado (A-12 y P4).
        var conversation = await ResolveHoldingCustomerAsync(dbContext, tenantId, connectionId, message, context, now, channel, cancellationToken);
        var conversationId = conversation.Id;
        // El cliente que quedó sostenido: si fusionaron al resuelto afuera, es el que queda, y de él salen el COALESCE y el evento.
        context = conversation.Context;

        // 2. El mensaje; un reenvío no inserta nada. reply_to_wamid guarda la cita tal cual y reply_to_message_id la
        // resuelve contra un mensaje de la misma conexión (IX_messages_connection_wamid); sin cita, o si no está, NULL.
        var messageId = Guid.CreateVersion7();
        var kind = MessageColumnCodes.ToCode(message.Kind);
        var insertedMessage = await dbContext.Database.SqlQuery<Guid>(
            $"""
            INSERT INTO messaging.messages (id, conversation_id, tenant_id, connection_id, occurred_at, direction, kind, status, text, caption, details, wamid, reply_to_wamid, reply_to_message_id, created_at)
            VALUES ({messageId}, {conversationId}, {tenantId}, {connectionId}, {message.OccurredAt}, 1, {kind}, 2, {message.Text}, {message.Caption}, {message.DetailsJson}::jsonb, {message.Wamid}, {message.QuotedWamid},
                    (SELECT id FROM messaging.messages WHERE connection_id = {connectionId} AND wamid = {message.QuotedWamid}), {now})
            ON CONFLICT (connection_id, wamid) WHERE wamid IS NOT NULL DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(cancellationToken);
        if (insertedMessage.Count == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        // 3. Contadores, reapertura, ventana, foto y cliente. Las expresiones del SET leen los valores viejos; el CTE
        // bloquea la fila y devuelve el estado y el cliente de antes, que deciden los eventos. FOR NO KEY UPDATE y no
        // FOR UPDATE: el INSERT de la sentencia 2 ya tiene FOR KEY SHARE sobre la fila (la FK), y FOR UPDATE choca con
        // ese candado; dos entregas de la misma conversación quedaban en deadlock (WebhookLoadTests lo mostró).
        // Spec 2026-10-15 §3.6: reabrir limpia el motivo vigente; el del evento `Resolved` viejo queda en su `details`.
        // Spec 2026-10-29: un entrante en vivo saca la conversación de la regla de la importación (history_managed): desde acá su
        // estado y sus no leídos los lleva el flujo en vivo, y una parte del historial que llegue después no los toca.
        // Owner, 2026-12-02 (D-14 corregida del spec 2026-10-26): el entrante que reabre una resuelta suelta a su asesor, para que el bot la
        // atienda. Va acá y no en Conversation.Resolve para que valga también para las ya resueltas, y reabrir a mano lo conserve. El
        // RETURNING lee el asesor nuevo: de él salen ShouldEnqueue y a quién le suena el mensaje.
        var preview = Preview(message);
        var before = (await dbContext.Database.SqlQuery<PreviousState>(
            $"""
            WITH old AS (
                SELECT status AS old_status, customer_id AS old_customer_id, last_inbound_at AS old_last_inbound_at,
                       assigned_member_id AS old_assigned_member_id
                FROM messaging.conversations WHERE id = {conversationId} FOR NO KEY UPDATE)
            UPDATE messaging.conversations SET
                unread_count       = unread_count + 1,
                status             = 'Open',
                assigned_member_id = CASE WHEN old.old_status = 'Resolved' THEN NULL ELSE assigned_member_id END,
                assigned_at        = CASE WHEN old.old_status = 'Resolved' THEN NULL ELSE assigned_at END,
                resolution_reason_id = NULL,
                history_managed    = false,
                profile_name       = COALESCE({message.ProfileName}, profile_name),
                wa_id              = COALESCE({message.WaId}, wa_id),
                username           = COALESCE({message.Username}, username),
                parent_user_id     = COALESCE({message.ParentUserId}, parent_user_id),
                customer_id        = COALESCE(customer_id, {context.CustomerId}),
                last_inbound_wamid = CASE WHEN last_inbound_at IS NULL OR {message.OccurredAt} >= last_inbound_at THEN {message.Wamid} ELSE last_inbound_wamid END,
                last_inbound_at    = GREATEST(last_inbound_at, {message.OccurredAt}),
                last_activity_at   = GREATEST(last_activity_at, {message.OccurredAt}),
                last_message_id        = CASE WHEN last_message_at IS NULL OR {message.OccurredAt} >= last_message_at THEN {messageId} ELSE last_message_id END,
                last_message_direction = CASE WHEN last_message_at IS NULL OR {message.OccurredAt} >= last_message_at THEN 1 ELSE last_message_direction END,
                last_message_kind      = CASE WHEN last_message_at IS NULL OR {message.OccurredAt} >= last_message_at THEN {kind} ELSE last_message_kind END,
                last_message_preview   = CASE WHEN last_message_at IS NULL OR {message.OccurredAt} >= last_message_at THEN {preview} ELSE last_message_preview END,
                last_message_status    = CASE WHEN last_message_at IS NULL OR {message.OccurredAt} >= last_message_at THEN 2 ELSE last_message_status END,
                last_message_at        = GREATEST(last_message_at, {message.OccurredAt}),
                updated_at         = {now},
                version            = version + 1
            FROM old
            WHERE id = {conversationId}
            RETURNING old.old_status AS "OldStatus", old.old_customer_id AS "OldCustomerId", assigned_member_id AS "AssignedMemberId",
                      automation_status AS "AutomationStatus", automation_pause_reason AS "AutomationPauseReason",
                      old.old_last_inbound_at AS "OldLastInboundAt", automation_bot_kind AS "AutomationBotKind",
                      old.old_assigned_member_id AS "OldAssignedMemberId"
            """).ToListAsync(cancellationToken)).Single();

        if (message.Media is { } media)
        {
            await InsertMediaAsync(dbContext, messageId, media, now, cancellationToken);
        }

        // Spec 2026-10-21 D-M1/D-M16: después del dedupe por wamid (un reenvío ya salió con null arriba) y en la misma transacción que
        // el UPDATE de la conversación; la PK por message_id es la red por si aun así se repitiera. «Abrió» incluye la conversación recién
        // creada: nace Open, así que su estado «de antes» no la delata.
        var opened = conversation.Created || before.OldStatus == nameof(ConversationStatus.Resolved);
        var automationQueued = false;
        if (enqueueAutomation && ShouldEnqueue(message, before, channel)
            && !await IsSupportSurveyTapAsync(dbContext, tenantId, connectionId, message, cancellationToken)
            && await BotKindForAsync(dbContext, connectionId, before, cancellationToken) is { } botKind
            && (onlyBotKind is null || botKind == onlyBotKind))
        {
            // El corrimiento vive sólo en la cola, que es la única que ordena por created_at: correr también el mensaje o los eventos
            // movería timestamps que se ven en el hilo y en la auditoría.
            var enqueuedAt = now.AddTicks(position * TimeSpan.TicksPerMicrosecond);
            var kindCode = (short)botKind;
            automationQueued = await dbContext.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO messaging.automation_inbox (message_id, tenant_id, connection_id, conversation_id, opened, created_at, attempts, next_attempt_at, bot_kind)
                VALUES ({messageId}, {tenantId}, {connectionId}, {conversationId}, {opened}, {enqueuedAt}, 0, {enqueuedAt}, {kindCode})
                ON CONFLICT (message_id) DO NOTHING
                """, cancellationToken) == 1;
        }

        // Spec 2026-10-10 §8.7: justo antes del mensaje que los causó, cada uno con su propio milisegundo para que el
        // orden del hilo (IX_messages_thread) no dependa de dos UUID v7 del mismo milisegundo. Orden fijo: la
        // conversación se reabre (-3 ms), queda atada a su cliente (-2 ms) y hereda el asignado de ese cliente (-1 ms).
        // Sólo se llega acá si la sentencia 2 insertó: un reenvío no repite eventos.
        var reopenedAt = message.OccurredAt.AddMilliseconds(-3);
        var customerEventAt = message.OccurredAt.AddMilliseconds(-2);
        var inheritedAt = message.OccurredAt.AddMilliseconds(-1);
        if (before.OldStatus == nameof(ConversationStatus.Resolved))
        {
            await ConversationEventRows.InsertAsync(dbContext, tenantId, connectionId, conversationId,
                new ConversationEvent(ConversationEventType.Reopened), reopenedAt, now, cancellationToken);
            if (before.OldAssignedMemberId is { } released)
            {
                // Sin actor: lo hizo el sistema. Un microsegundo después de Reopened, antes del evento de cliente.
                await ConversationEventRows.InsertAsync(dbContext, tenantId, connectionId, conversationId,
                    new ConversationEvent(ConversationEventType.Released, Previous: released), reopenedAt.AddMicroseconds(1), now, cancellationToken);
            }
        }

        // §8.2: el evento lo decide la transición de customer_id de NULL a un valor. En una conversación recién creada el
        // INSERT ya lo puso, así que «antes» es la creación misma.
        var linkedNow = context.CustomerId is not null && (conversation.Created || before.OldCustomerId is null);
        if (linkedNow)
        {
            await ConversationEventRows.InsertAsync(dbContext, tenantId, connectionId, conversationId,
                new ConversationEvent(context.CustomerCreated ? ConversationEventType.CustomerCreated : ConversationEventType.CustomerLinked, CustomerId: context.CustomerId),
                customerEventAt, now, cancellationToken);
        }

        if (conversation.Created && context.InheritedMemberId is { } heir)
        {
            await ConversationEventRows.InsertAsync(dbContext, tenantId, connectionId, conversationId,
                new ConversationEvent(ConversationEventType.Inherited, Target: heir), inheritedAt, now, cancellationToken);
        }

        // Spec 2026-12-04 (push de mensaje entrante) §2.1: el aviso durable del entrante, en esta transacción y después del encolado al bot.
        // Sólo se llega acá si la sentencia 2 insertó: un reenvío de Meta no lo repite. El asesor es el de después de la sentencia 3 (un
        // entrante que reabre una resuelta ya lo soltó). El eco y el historial de coexistencia no pasan por acá.
        await InboundMessageOutbox.InsertAsync(
            dbContext, tenantId, connectionId, conversationId, messageId, before.AssignedMemberId, automationQueued, message.OccurredAt, now,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return new IngestedInbound(messageId, conversationId, before.AssignedMemberId, before.AutomationStatus, opened);
    }

    /// <summary>
    /// Spec 2026-10-21 §5.1: los tipos que el motor puede leer. Los stickers también encolan (tarjeta uFOT8PQV: el bot callaba ante ellos). Una reacción sólo encola si
    /// es de WhatsApp, trae emoji (sin emoji es el contacto quitando la suya) y el asistente ya estaba atendiendo la conversación
    /// (<c>Active</c>, sin reabrir una resuelta): nunca arranca un flujo. Un 👍 a la despedida de una conversación resuelta, a la encuesta
    /// de Soporte o a una plantilla de aviso no debe iniciar el bot, y un ❤️ en Instagram no debe despertar al agente de IA (decisión del
    /// owner, 2026-12-05). Las ubicaciones y los contactos tampoco encolan. Ni un
    /// entrante anterior al último que la conversación ya tenía: Meta reintenta una entrega fallida hasta horas después, y la cola
    /// ordena por llegada, no por <c>occurred_at</c>. Precedente 2026-10-22: un «hola» de las 21:42 llegó a las 22:01, detrás de uno de
    /// las 21:56 que el bot ya había contestado, y el bot lo contestó de nuevo sin que el cliente escribiera. El mismo segundo sí encola:
    /// el timestamp de Meta no tiene más resolución.
    /// </summary>
    private static bool ShouldEnqueue(InboundMessage message, PreviousState state, ConversationChannel channel) =>
        state.AssignedMemberId is null
        // Spec 2026-10-26 D-3b: una pausa que puso el trabajo de un asesor (la tomó y la liberó) no frena al bot; Manual y Handoff sí.
        && (state.AutomationStatus is "None" or "Active"
            || state.AutomationStatus == "Paused" && state.AutomationPauseReason is "AdvisorTook" or "AdvisorReplied" or "AdvisorTransferred")
        && (state.OldLastInboundAt is null || message.OccurredAt >= state.OldLastInboundAt)
        && (message.Kind is MessageKind.Text or MessageKind.Interactive or MessageKind.Image or MessageKind.Document
                or MessageKind.Video or MessageKind.Audio or MessageKind.Unsupported or MessageKind.Sticker
            // Reacción: sólo con emoji, en WhatsApp y con el asistente ya atendiendo (no arranca flujos ni reabre).
            || message.Kind == MessageKind.Reaction && !string.IsNullOrWhiteSpace(message.Text)
                && channel == ConversationChannel.WhatsApp && state.AutomationStatus == "Active"
                && state.OldStatus != nameof(ConversationStatus.Resolved));

    /// <summary>
    /// Spec 2026-10-29 §6.1: qué procesador recibe la fila. Una conversación con el asistente <c>Active</c> termina con el bot con que empezó
    /// (<c>automation_bot_kind</c>; una fila de antes de esa columna es de chatbot); si no, el que hoy ocupa la conexión en
    /// <c>connection_bots</c>. <c>null</c> = sin ocupante: no se encola (antes se encolaba y el motor la marcaba <c>skipped</c>).
    /// </summary>
    private static async Task<BotKind?> BotKindForAsync(
        MessagingDbContext dbContext, Guid connectionId, PreviousState state, CancellationToken cancellationToken)
    {
        if (state.AutomationStatus == nameof(ConversationAutomationStatus.Active))
        {
            return state.AutomationBotKind is { } kind ? (BotKind)kind : BotKind.Chatbot;
        }

        var occupant = await dbContext.Database.SqlQuery<short>(
            $"""SELECT bot_kind AS "Value" FROM messaging.connection_bots WHERE connection_id = {connectionId}""")
            .ToListAsync(cancellationToken);
        return occupant.Count == 1 ? (BotKind)occupant[0] : null;
    }

    /// <summary>
    /// Owner, 2026-11-16: el toque de un botón de la encuesta de Soporte no despierta al bot. Es un <c>Interactive</c> que cita un saliente
    /// mandado con una plantilla de tipo <c>SupportSurvey</c>: el mensaje no guarda el tipo, así que se une su <c>details.template</c>
    /// (nombre e idioma, <see cref="Modules.Messaging.Application.TemplateDetailsJson"/>) con la fila de <c>message_templates</c> de la misma
    /// conexión. El toque entra, cita y suma no leídos como cualquier entrante (Soporte lo lee del hilo); sólo no se encola. Va aparte de
    /// <see cref="ShouldEnqueue"/> y después de él, para que la consulta corra sólo cuando el resto ya encolaría. Límites aceptados: el
    /// comentario libre que sigue al toque sí despierta al bot, y si la fila de la plantilla se borró, el toque de una encuesta vieja se
    /// encola como cualquier otro.
    /// </summary>
    private static async Task<bool> IsSupportSurveyTapAsync(
        MessagingDbContext dbContext, Guid tenantId, Guid connectionId, InboundMessage message, CancellationToken cancellationToken)
    {
        if (message.Kind is not MessageKind.Interactive || message.QuotedWamid is null)
        {
            return false;
        }

        var survey = nameof(MessageTemplateKind.SupportSurvey);
        return await dbContext.Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (
                SELECT 1
                  FROM messaging.messages AS quoted
                  JOIN messaging.message_templates AS template
                    ON template.tenant_id = quoted.tenant_id
                   AND template.connection_id = quoted.connection_id
                   AND template.name = quoted.details -> 'template' ->> 'name'
                   AND template.language = quoted.details -> 'template' ->> 'language'
                 WHERE quoted.connection_id = {connectionId}
                   AND quoted.tenant_id = {tenantId}
                   AND quoted.wamid = {message.QuotedWamid}
                   AND quoted.direction = 2
                   AND template.kind = {survey}) AS "Value"
            """).SingleAsync(cancellationToken);
    }

    /// <summary>§8.6: un id que no cabe en la columna haría fallar el INSERT y con él el mensaje entero. El mensaje entra; el medio
    /// queda rendido de una vez, con el motivo, y el worker nunca lo reclama. Spec 2026-10-14 §6.2: un adjunto de Instagram no tiene
    /// id; viene con <c>source_url</c>, y con eso alcanza para copiarlo.</summary>
    internal static Task<int> InsertMediaAsync(MessagingDbContext dbContext, Guid messageId, InboundMedia media, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var valid = media.SourceUrl is not null || Media.MediaTransfer.IsValidMetaMediaId(media.MetaMediaId);
        var metaMediaId = valid ? media.MetaMediaId : string.Empty;
        var nextAttemptAt = valid ? now : Media.MediaCopyProcessor.GiveUpAt;
        var lastError = valid ? null : "invalid_media_id";
        return dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO messaging.message_media (message_id, mime_type, file_name, meta_media_id, sha256, attempts, next_attempt_at, last_error, source_url)
            VALUES ({messageId}, {media.MimeType}, {media.FileName}, {metaMediaId}, {media.Sha256}, 0, {nextAttemptAt}, {lastError}, {media.SourceUrl})
            """, cancellationToken);
    }

    /// <summary>
    /// Borrar clientes (A-12 y P4): la conversación con el candado compartido de su cliente tomado y el cliente comprobado, en la
    /// transacción de la ingesta y antes de escribir nada que lo referencie (el <c>INSERT</c> de la conversación nueva, la adopción, el
    /// <c>COALESCE(customer_id, …)</c> y el mensaje que cuelga de ella). Primero se lee, sin candados, la conversación que el mensaje va a
    /// tocar; después se toma el candado de un solo cliente (<see cref="MessagingCustomerReferenceLock.EnsureAttachedIsHeld"/>), antes de
    /// cualquier fila; y recién entonces se resuelve la conversación. Si el borrado ganó la carrera,
    /// <see cref="CustomerVanishedException"/> deshace la transacción entera y la entrega se reintenta: el reintento ya no encuentra ni la
    /// conversación ni el cliente, y crea los nuevos (D-4).
    /// </summary>
    private static async Task<ResolvedConversation> ResolveHoldingCustomerAsync(
        MessagingDbContext dbContext, Guid tenantId, Guid connectionId, InboundMessage message, InboundContext context, DateTimeOffset now,
        ConversationChannel channel, CancellationToken cancellationToken)
    {
        var candidate = await FindCandidateAsync(dbContext, connectionId, message, cancellationToken);
        var held = candidate?.CustomerId ?? context.CustomerId;
        if (held is { } customerId)
        {
            // Tarjeta 602: si fusionaron al cliente mientras esto esperaba el candado, se sigue con el que queda. Si era el dueño de la
            // conversación, ésta pasa a él antes de resolverla (la adopción de una fila vieja compara customer_id); si lo resolvió el
            // contexto de afuera, el contexto pasa a él.
            var survivor = await MessagingCustomerReferenceLock.HoldOrVanishAsync(dbContext, tenantId, customerId, cancellationToken);
            if (survivor != customerId)
            {
                held = survivor;
                if (candidate?.CustomerId is not null)
                {
                    await MessagingCustomerReferenceLock.RepointMergedAsync(dbContext, tenantId, candidate.Id, customerId, survivor, cancellationToken);
                    candidate = candidate with { CustomerId = survivor };
                }
                else
                {
                    context = context with { CustomerId = survivor, CustomerCreated = false };
                }
            }
        }

        var conversation = await ResolveConversationAsync(dbContext, tenantId, connectionId, message, context, candidate, now, channel, cancellationToken);
        // Sin cliente resuelto afuera es porque la conversación ya tenía uno (InboundContext.None). Si aun así se acaba de crear, la de
        // antes desapareció entre la preparación y esta transacción (el borrado se la llevó con su cliente): se reintenta, y la
        // preparación de la próxima vuelta resuelve el cliente que corresponde, en vez de dejar una conversación sin cliente.
        if (conversation.Created && context.CustomerId is null)
        {
            throw new CustomerVanishedException("The conversation that already had a customer was deleted before the inbound was ingested.");
        }

        var attached = conversation.Created
            ? context.CustomerId
            : await MessagingCustomerReferenceLock.OwnerOfAsync(dbContext, conversation.Id, cancellationToken) ?? context.CustomerId;
        MessagingCustomerReferenceLock.EnsureAttachedIsHeld(attached, held);
        return new ResolvedConversation(conversation.Id, conversation.Created, context);
    }

    /// <summary>La conversación y el contexto con el cliente que quedó sostenido (el resuelto afuera, o el que queda si lo fusionaron).</summary>
    private sealed record ResolvedConversation(Guid Id, bool Created, InboundContext Context);

    /// <summary>La conversación que el mensaje va a tocar, leída sin candados: la del BSUID o, si no hay, la fila vieja del teléfono que
    /// adoptaría (paso 1a). <c>null</c> si va a crear una.</summary>
    private static async Task<ConversationCandidate?> FindCandidateAsync(
        MessagingDbContext dbContext, Guid connectionId, InboundMessage message, CancellationToken cancellationToken)
    {
        var known = await dbContext.Database.SqlQuery<ConversationCandidate>(
            $"""SELECT id AS "Id", customer_id AS "CustomerId", false AS "Legacy" FROM messaging.conversations WHERE connection_id = {connectionId} AND user_id = {message.UserId}""")
            .ToListAsync(cancellationToken);
        if (known is [var byUser])
        {
            return byUser;
        }

        if (message.WaId is not { } waId)
        {
            return null;
        }

        var legacy = await dbContext.Database.SqlQuery<ConversationCandidate>(
            $"""SELECT id AS "Id", customer_id AS "CustomerId", true AS "Legacy" FROM messaging.conversations WHERE connection_id = {connectionId} AND user_id IS NULL AND wa_id = {waId}""")
            .ToListAsync(cancellationToken);
        return legacy is [var row] ? row : null;
    }

    private sealed record ConversationCandidate(Guid Id, Guid? CustomerId, bool Legacy);

    /// <summary>Spec 2026-10-10 §8.1, sentencia 1: por BSUID; si no, adopción de la fila vieja por teléfono; si no, crear
    /// con el cliente y el asignado heredado ya resueltos. <c>Created</c> sólo si esta llamada la insertó.</summary>
    private static async Task<(Guid Id, bool Created)> ResolveConversationAsync(
        MessagingDbContext dbContext, Guid tenantId, Guid connectionId, InboundMessage message, InboundContext context,
        ConversationCandidate? candidate, DateTimeOffset now, ConversationChannel channel, CancellationToken cancellationToken)
    {
        var channelName = channel.ToString();
        var known = await dbContext.Database.SqlQuery<Guid>(
            $"""SELECT id AS "Value" FROM messaging.conversations WHERE connection_id = {connectionId} AND user_id = {message.UserId}""")
            .ToListAsync(cancellationToken);
        if (known.Count == 1)
        {
            return (known[0], false);
        }

        if (candidate is { Legacy: true } legacy)
        {
            // 1a. La conversación vieja (sin BSUID) con ese teléfono pasa a ser la de este BSUID (IX_conversations_connection_wa_legacy).
            // Sólo la fila leída antes del candado y sólo si su cliente sigue siendo el del candado (A-12 y P4): la fila se toma recién
            // aquí, después del candado, para que el FOR UPDATE del borrado (P5) nunca espere a una ingesta que espera el candado.
            var adopted = await dbContext.Database.SqlQuery<Guid>(
                $"""
                UPDATE messaging.conversations SET user_id = {message.UserId}
                WHERE id = {legacy.Id} AND connection_id = {connectionId} AND user_id IS NULL
                  AND customer_id IS NOT DISTINCT FROM {legacy.CustomerId}::uuid
                RETURNING id AS "Value"
                """).ToListAsync(cancellationToken);
            if (adopted.Count == 1)
            {
                return (adopted[0], false);
            }

            // Otra entrega del mismo BSUID la adoptó entre la lectura y el UPDATE: el UPDATE esperó su candado y, al commitearse, la fila
            // ya no estaba sin BSUID. No es un borrado: la conversación es esa, y este SELECT (sentencia aparte, READ COMMITTED) ya la ve.
            // Si su cliente no es el del candado, EnsureAttachedIsHeld lo detecta afuera y la entrega se reintenta. Antes se reintentaba
            // siempre, y el mensaje quedaba fuera hasta que venciera el lease (InboundRaceTests, P5).
            var adoptedElsewhere = await dbContext.Database.SqlQuery<Guid>(
                $"""SELECT id AS "Value" FROM messaging.conversations WHERE connection_id = {connectionId} AND user_id = {message.UserId}""")
                .ToListAsync(cancellationToken);
            if (adoptedElsewhere.Count == 1)
            {
                return (adoptedElsewhere[0], false);
            }

            // La cambió de cliente o el borrado se la llevó entre la lectura y el UPDATE: se reintenta la entrega, y la próxima vuelta lee
            // lo que quedó.
            throw new CustomerVanishedException("The legacy conversation changed before the inbound could adopt it.");
        }

        // 1b. Crear por la clave nueva. DO NOTHING + SELECT aparte, como antes: un DO UPDATE reabriría una resuelta.
        // El SELECT va en una sentencia aparte: así ve la fila que otro pod acaba de commitear.
        var newConversationId = Guid.CreateVersion7();
        var inserted = await dbContext.Database.SqlQuery<Guid>(
            $"""
            INSERT INTO messaging.conversations (id, tenant_id, connection_id, channel, user_id, wa_id, username, parent_user_id, profile_name,
                                                 customer_id, assigned_member_id, assigned_at,
                                                 status, unread_count, last_activity_at, created_at, updated_at, version)
            VALUES ({newConversationId}, {tenantId}, {connectionId}, {channelName}, {message.UserId}, {message.WaId}, {message.Username}, {message.ParentUserId},
                    {message.ProfileName}, {context.CustomerId}, {context.InheritedMemberId},
                    CASE WHEN {context.InheritedMemberId}::uuid IS NULL THEN NULL ELSE {now} END,
                    'Open', 0, {message.OccurredAt}, {now}, {now}, 1)
            ON CONFLICT (connection_id, user_id) WHERE user_id IS NOT NULL DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(cancellationToken);
        return inserted.Count == 1
            ? (inserted[0], true)
            : (await dbContext.Database.SqlQuery<Guid>(
                $"""SELECT id AS "Value" FROM messaging.conversations WHERE connection_id = {connectionId} AND user_id = {message.UserId}""")
                .SingleAsync(cancellationToken), false);
    }

    /// <summary>§8.7: el texto, o la leyenda de un medio; <c>null</c> si no hay. Recortado al ancho de la columna.</summary>
    public static string? Preview(InboundMessage message)
    {
        var source = message.Text ?? message.Caption;
        return source is null ? null : source.Length <= PreviewMaxLength ? source : source[..PreviewMaxLength];
    }

    private sealed record PreviousState(
        string OldStatus, Guid? OldCustomerId, Guid? AssignedMemberId, string AutomationStatus, string? AutomationPauseReason, DateTimeOffset? OldLastInboundAt,
        short? AutomationBotKind, Guid? OldAssignedMemberId);

    private sealed record EchoState(Guid? AssignedMemberId, string AutomationStatus);
}

/// <summary>Lo que la ingesta dejó commiteado, para el aviso en tiempo real (spec 2026-10-14).</summary>
internal sealed record IngestedInbound(Guid MessageId, Guid ConversationId, Guid? AssignedMemberId, string AutomationStatus, bool Opened);
