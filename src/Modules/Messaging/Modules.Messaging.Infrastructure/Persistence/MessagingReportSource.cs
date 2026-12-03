using System.Runtime.CompilerServices;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using Npgsql;

namespace Modules.Messaging.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-10-28 «Computation»: extrae las sesiones del periodo y los contactos nuevos con SQL; el tiempo de atención y los percentiles
/// los hace C#. Todo en <c>created_at</c> (hora de llegada a QEP), nunca <c>occurred_at</c>: Meta reenvía tarde.
/// <list type="bullet">
/// <item>Una sesión empieza en <c>conversations.created_at</c> o en un evento <c>Reopened</c> (<c>direction = 3, kind = 13</c>) y termina en el
/// siguiente <c>Reopened</c> de la misma conversación.</item>
/// <item>El entrante de arranque es el primer <c>direction = 1</c> de la sesión que no es una reacción (spec 2026-12-02 DP-4: un 👍 no
/// espera respuesta); sin él no hay reloj (S3).</item>
/// <item>Qué cuenta como respuesta y como respuesta humana lo dicen <see cref="Reply"/> y <see cref="HumanReply"/>, una sola vez para todo
/// el SQL. Una clave de API (<c>sent_by_kind = 4</c>) no responde, pero su conversación sí cuenta como sesión. Un agente de IA
/// (<c>sent_by_kind = 3</c>) responde como un chatbot: cuenta en «primera respuesta» y nunca como asesor.</item>
/// <item>El historial importado por coexistencia (<c>imported</c>, decisión del owner del 2026-10-30) no es actividad del periodo: su
/// <c>created_at</c> es la hora de la importación. Una conversación importada no arranca sesión al crearse: la arranca su primer entrante
/// en vivo, salvo que ya la haya arrancado un <c>Reopened</c>. Un mensaje importado nunca es el entrante de arranque ni una respuesta.
/// Para «primer entrante» (contacto nuevo o que vuelve) sí cuenta, con su <c>occurred_at</c>, que es la única hora real que tiene: un
/// contacto con historial no es nuevo por escribir en vivo después de la conexión.</item>
/// <item>Una conversación que nació de un eco (<c>started_by_echo</c>) tampoco arranca sesión al crearse: nace cerrada, y la arranca el
/// <c>Reopened</c> del contacto. Una que abre un asesor desde QEP sí cuenta desde su creación, aunque no tenga entrante (S3): nace
/// abierta y nadie la reabre. Por eso el filtro es por origen y no por «tiene entrante». La que abre una campaña o un aviso automático
/// no cuenta al crearse (spec 2026-12-02 DP-12): la arranca su primer entrante, como a la importada (<see cref="SessionStarts"/>).</item>
/// <item>Una resolución es un evento <c>Resolved</c> (<c>direction = 3, kind = 13</c>), no una conversación: la que el bot resuelve, se reabre y
/// resuelve un asesor cuenta dos. <c>details-&gt;&gt;'chatbotId'</c> dice qué chatbot la cerró (sin él, un miembro). El barrido entra por
/// <c>IX_messages_events_reopened</c>, que pese al nombre filtra todos los eventos. Sólo periodo actual: no hay comparación con el anterior.</item>
/// <item>Una espera (spec 2026-12-02 esperas) no es una sesión: es cada vez que el cliente se quedó esperando, también dentro de una
/// conversación que sigue abierta. La sirve <see cref="WaitsAsync"/> para su propia ruta; las sesiones no la usan.</item>
/// </list>
/// Las consultas leen <c>imported</c> y <c>started_by_echo</c> por nombre: renombrarlas compila y deja el reporte en 500; lo amarra
/// <c>CoexistenceReportTests</c>, que corre contra el esquema migrado. La clave <c>chatbotId</c> del evento también va por nombre, pero
/// renombrarla no da error: el reporte se queda sin chatbots. Lo amarra <c>MessagingReportApiTests</c>, que siembra con el serializador real.
/// </summary>
internal sealed class MessagingReportSource(MessagingDbContext dbContext) : IMessagingReportSource
{
    /// <summary>
    /// Spec 2026-12-03 D-5: el tiempo de espera del cliente, explícito y por debajo de los 240 s del ingress; sin él regía el de la cadena de
    /// conexión (30 s de Npgsql). Npgsql lo aplica a cada lectura del socket, no al total: el tope real de cada sentencia es
    /// <see cref="StatementTimeoutSeconds"/>, que vence antes. Éste queda por si Postgres no contesta, y ahí sí sale 500 <c>server.unexpected</c>.
    /// </summary>
    internal const int CommandTimeoutSeconds = 120;

    /// <summary>Spec 2026-12-03 E-3: el tope de cada sentencia en el servidor. Por sentencia, no por reporte: una petición manda varias.</summary>
    private const int StatementTimeoutSeconds = 45;

    private static readonly string SessionSettingsSql =
        $"SET TRANSACTION READ ONLY; SET LOCAL jit = off; SET LOCAL statement_timeout = '{StatementTimeoutSeconds}s'";

    private const string TimeoutMessage = "El reporte tardó demasiado. Elige un rango de fechas más corto e intenta de nuevo.";

    /// <summary>
    /// Spec 2026-12-03 D-4 y E-3: corre <paramref name="query"/> en una transacción de solo lectura con <c>SET LOCAL jit = off</c>,
    /// <see cref="StatementTimeoutSeconds"/> y <see cref="CommandTimeoutSeconds"/>. El <c>57014</c> es 422 en <c>from</c>, como en
    /// <see cref="MessageSearch"/> (F-2); si el que canceló fue el cliente, sale <see cref="OperationCanceledException"/>. El costo estimado
    /// de estas consultas pasa <c>jit_above_cost</c> y compilar costaba segundos en cada una (3,7 s en la de sesiones, medido);
    /// <c>SET LOCAL</c> lo apaga sólo aquí, sin tocar el resto del backend. El tiempo de espera del <c>DbContext</c> vuelve a como estaba al
    /// salir. Internal para que la prueba mire la sesión por este mismo camino.
    /// </summary>
    internal async Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var database = dbContext.Database;
        var previousTimeout = database.GetCommandTimeout();
        database.SetCommandTimeout(CommandTimeoutSeconds);
        try
        {
            await using var transaction = await database.BeginTransactionAsync(cancellationToken);
            await database.ExecuteSqlRawAsync(SessionSettingsSql, cancellationToken);
            var result = await query(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (PostgresException exception) when (
            exception.SqlState == PostgresErrorCodes.QueryCanceled && !cancellationToken.IsCancellationRequested)
        {
            throw new ValidationException([new ValidationFailure("from", TimeoutMessage)]);
        }
        finally
        {
            database.SetCommandTimeout(previousTimeout);
        }
    }

    /// <summary>
    /// Spec 2026-12-02 DP-2: las plantillas que salen solas aunque lleven un miembro de autor (cobro, aviso de Mayorista, factura de Siigo,
    /// recordatorio de cita, aviso de tarea, cumpleaños). La encuesta de Soporte también: la manda un worker con el creador o el asignado
    /// del ticket de autor (decisión del owner, 2026-12-02). La cotización, el pedido, las respuestas de Soporte y las plantillas libres o
    /// externas las manda una persona.
    /// </summary>
    internal static readonly MessageTemplateKind[] AutomaticTemplateKinds =
    [
        MessageTemplateKind.BillingReminder, MessageTemplateKind.BillingOverdue, MessageTemplateKind.WholesaleInvitationNotice,
        MessageTemplateKind.Invoice, MessageTemplateKind.AppointmentReminder, MessageTemplateKind.TaskNotice, MessageTemplateKind.HrBirthdayNotice,
        MessageTemplateKind.SupportSurvey,
    ];

    private static readonly string AutomaticKindList = string.Join(", ", AutomaticTemplateKinds.Select(kind => $"'{kind}'"));

    /// <summary>
    /// Un saliente que no es atención aunque llegue al contacto: de una campaña (<c>campaign_recipients.message_id</c>, D-12), un mensaje
    /// programado (<c>scheduled_messages.sent_message_id</c>: sale cuando toca, no cuando alguien responde) o una plantilla automática
    /// (DP-2), reconocida como en <c>InboundIngestion</c>: el <c>details.template</c> del mensaje casa por nombre e idioma con la fila de
    /// <c>message_templates</c> de su conexión, y su <c>kind</c> dice qué es: la plantilla no guarda el tipo. Los textos automáticos de
    /// Soporte (apertura con PIN y pedido del comentario de la encuesta, tarjeta as2US1vM) sí lo guardan: son texto normal con un miembro de
    /// autor, y los reconoce la clave <c>automatic</c> de su <c>details</c> (<see cref="OutboundAutomaticJson"/>), leída por nombre. Un
    /// <c>UPDATE</c> que reescriba el <c>details</c> de un saliente de texto borra la marca sin error.
    /// </summary>
    private static string AutomaticOutbound(string m) => $"""
        ({m}.details ->> '{OutboundAutomaticJson.Key}' IS NOT NULL
         OR EXISTS (SELECT 1 FROM messaging.campaign_recipients cr WHERE cr.message_id = {m}.id)
         OR EXISTS (SELECT 1 FROM messaging.scheduled_messages sm WHERE sm.conversation_id = {m}.conversation_id AND sm.sent_message_id = {m}.id)
         OR ({m}.kind = {(int)MessageKind.Template} AND EXISTS (
             SELECT 1 FROM messaging.message_templates mt
             WHERE mt.tenant_id = {m}.tenant_id AND mt.connection_id = {m}.connection_id
               AND mt.name = {m}.details -> 'template' ->> 'name' AND mt.language = {m}.details -> 'template' ->> 'language'
               AND mt.kind IN ({AutomaticKindList}))))
        """;

    /// <summary>
    /// La única definición de «respuesta» del reporte (primera respuesta): un saliente que llegó (no fallido, D-6), en vivo (no importado),
    /// que no es de una clave de API (spec 2026-10-30 D13) ni un envío automático. Chatbot, agente de IA y eco cuentan.
    /// </summary>
    private static string Reply(string m) =>
        $"({m}.direction = 2 AND {m}.status <> 4 AND NOT {m}.imported AND {m}.sent_by_kind <> 4 AND NOT {AutomaticOutbound(m)})";

    /// <summary>
    /// La única definición de «respuesta humana» (spec 2026-12-02 § A): una respuesta con un miembro de autor. Fuera chatbot, IA y el eco de
    /// la app del teléfono, que no tiene autor (DP-11). La usan el tiempo de asesor y los usuarios atendidos.
    /// </summary>
    private static string HumanReply(string m) => $"({Reply(m)} AND {HumanAuthor(m)})";

    /// <summary>La mitad de autor de <see cref="HumanReply"/>: las esperas evalúan <see cref="Reply"/> una sola vez para los dos relojes.</summary>
    private static string HumanAuthor(string m) => $"({m}.sent_by_kind = 1 AND {m}.sent_by_member_id IS NOT NULL)";

    /// <summary>
    /// Un entrante que deja al cliente esperando (spec 2026-12-02 esperas § 3.1): en vivo, que no es una reacción ni el toque de un botón de
    /// la encuesta de Soporte (D-6). El toque se reconoce como en <c>InboundIngestion.IsSupportSurveyTapAsync</c>: un <c>Interactive</c> que
    /// cita un saliente de la misma conexión mandado con la plantilla <c>SupportSurvey</c>. El comentario libre que sigue sí espera.
    /// Es un <c>COALESCE((SELECT … LIMIT 1), false)</c> y no un <c>EXISTS</c> a propósito: en el barrido, Postgres convierte el <c>EXISTS</c> en
    /// una tabla hash y para armarla lee <c>messages</c> entera, de todos los tenants; el escalar entra por <c>IX_messages_connection_wamid</c>.
    /// </summary>
    private static string WaitInbound(string m) => $"""
        ({m}.direction = 1 AND NOT {m}.imported AND {m}.kind <> {(int)MessageKind.Reaction}
         AND NOT ({m}.kind = {(int)MessageKind.Interactive} AND {m}.reply_to_wamid IS NOT NULL AND COALESCE((
             SELECT true FROM messaging.messages quoted
             JOIN messaging.message_templates survey
               ON survey.tenant_id = quoted.tenant_id AND survey.connection_id = quoted.connection_id
              AND survey.name = quoted.details -> 'template' ->> 'name' AND survey.language = quoted.details -> 'template' ->> 'language'
             WHERE quoted.connection_id = {m}.connection_id AND quoted.tenant_id = {m}.tenant_id AND quoted.wamid = {m}.reply_to_wamid
               AND quoted.direction = 2 AND survey.kind = '{MessageTemplateKind.SupportSurvey}' LIMIT 1), false)))
        """;

    /// <summary>
    /// Lo que cierra una espera sin responderla (D-4): <c>Resolved</c>, y <c>Reopened</c> de respaldo para la conversación que quedó resuelta
    /// sin evento. Tomar, transferir, liberar y los demás eventos no cierran nada.
    /// </summary>
    private static string WaitBoundary(string m) =>
        $"({m}.direction = 3 AND {m}.kind = {(int)MessageKind.Event} AND NOT {m}.imported AND {m}.details->>'type' IN ('Resolved', 'Reopened'))";

    /// <summary>
    /// Las esperas de un reloj a partir del barrido <c>w</c> (spec 2026-12-02 esperas § 5). De las filas que le importan al reloj sólo quedan
    /// los cambios de estado: el entrante que no encuentra otro pendiente, y la respuesta o el cierre que lo siguen.
    /// <para>
    /// El orden es <c>(created_at, direction DESC, id)</c> y no <c>(created_at, id)</c>: la ingesta escribe el entrante y su <c>Reopened</c> con
    /// el mismo <c>created_at</c> y el mensaje primero (id menor), así que por id la reapertura cerraría la espera que acaba de abrir.
    /// </para>
    /// <para>
    /// Los dos <c>LATERAL</c> miran fuera de la ventana sólo en los bordes: si la conversación ya venía esperando, la espera es de antes; y si
    /// nada la cerró dentro, se busca lo primero que vino después. La condición va dentro del <c>WHERE</c>, para que no corran de más.
    /// </para>
    /// </summary>
    private static string WaitsOf(ReportWaitClock clock)
    {
        var human = clock is ReportWaitClock.AdvisorReply;
        var reply = human ? "(w.is_reply AND w.by_human)" : "w.is_reply";
        string ReplyOf(string m) => human ? HumanReply(m) : Reply(m);

        return $$"""
            SELECT {{(int)clock}} AS "Clock", t.connection_id AS "ConnectionId", t.assigned_member_id AS "AssignedMemberId",
                   t.created_at AS "StartedAt", COALESCE(t.end_at, after.created_at) AS "EndedAt",
                   COALESCE(t.end_direction, after.direction) AS "EndDirection",
                   CASE WHEN t.end_at IS NULL THEN after.sent_by_member_id ELSE t.end_member END AS "EndMemberId"
            FROM (
                SELECT h.*, lead(h.created_at) OVER o AS end_at, lead(h.direction) OVER o AS end_direction,
                       lead(h.sent_by_member_id) OVER o AS end_member
                FROM (
                    SELECT w.*, lag(w.is_in) OVER (PARTITION BY w.conversation_id ORDER BY w.created_at, w.direction DESC, w.id) AS prev_in
                    FROM w WHERE w.is_in OR w.is_close OR {{reply}}
                ) h
                WHERE h.is_in IS DISTINCT FROM h.prev_in
                WINDOW o AS (PARTITION BY h.conversation_id ORDER BY h.created_at, h.direction DESC, h.id)
            ) t
            LEFT JOIN LATERAL (
                SELECT {{WaitInbound("p")}} AS is_in FROM messaging.messages p
                WHERE t.is_in AND t.prev_in IS NULL AND p.conversation_id = t.conversation_id AND p.tenant_id = {0} AND p.created_at < {1}
                  AND ({{WaitInbound("p")}} OR {{WaitBoundary("p")}} OR {{ReplyOf("p")}})
                ORDER BY p.created_at DESC, p.direction, p.id DESC LIMIT 1
            ) before ON true
            LEFT JOIN LATERAL (
                SELECT n.created_at, n.direction, n.sent_by_member_id FROM messaging.messages n
                WHERE t.is_in AND t.end_at IS NULL AND n.conversation_id = t.conversation_id AND n.tenant_id = {0} AND n.created_at >= {2}
                  AND ({{WaitBoundary("n")}} OR {{ReplyOf("n")}})
                ORDER BY n.created_at, n.direction DESC, n.id LIMIT 1
            ) after ON true
            WHERE t.is_in AND before.is_in IS NOT TRUE
            """;
    }

    /// <summary>
    /// <c>{0}</c> = tenant, <c>{1}</c> = inicio, <c>{2}</c> = fin exclusivo, <c>{3}</c> = canal o <c>null</c>. Un solo barrido del tenant para
    /// los dos relojes: <c>MATERIALIZED</c> evalúa <see cref="AutomaticOutbound"/> una vez por saliente. Internal para medir este mismo texto.
    /// </summary>
    internal static string WaitsSql => $$"""
        WITH w AS MATERIALIZED (
            SELECT m.conversation_id, m.id, m.created_at, m.direction, m.sent_by_member_id, c.connection_id, c.assigned_member_id,
                   {{WaitInbound("m")}} AS is_in, {{WaitBoundary("m")}} AS is_close, {{Reply("m")}} AS is_reply, {{HumanAuthor("m")}} AS by_human
            FROM messaging.messages m
            JOIN messaging.conversations c ON c.id = m.conversation_id
            WHERE m.tenant_id = {0} AND m.created_at >= {1} AND m.created_at < {2} AND ({3}::text IS NULL OR c.channel = {3}::text)
        )
        {{WaitsOf(ReportWaitClock.AnyReply)}}
        UNION ALL
        {{WaitsOf(ReportWaitClock.AdvisorReply)}}
        """;

    /// <summary>
    /// Spec 2026-12-02 DP-12: la conversación la abrió un envío automático (campaña o plantilla automática) y no una persona: su primer
    /// mensaje (entrante o saliente; los eventos no cuentan) es un <see cref="AutomaticOutbound"/>.
    /// </summary>
    private static string OpenedByAutomation(string c) => $"""
        EXISTS (
            SELECT 1 FROM (
                SELECT op.* FROM messaging.messages op
                WHERE op.conversation_id = {c}.id AND op.direction IN (1, 2)
                ORDER BY op.created_at, op.id LIMIT 1
            ) op
            WHERE op.direction = 2 AND {AutomaticOutbound("op")})
        """;

    /// <summary>
    /// Los arranques de sesión del periodo, con <c>{0}</c> = tenant, <c>{1}</c> = inicio y <c>{2}</c> = fin exclusivo. Una sola definición
    /// para <see cref="LoadAsync"/> y <see cref="ChannelsWithDataAsync"/>:
    /// <list type="number">
    /// <item>la creación de una conversación en vivo que abrió el contacto o una persona (no importada, no por eco, no por un envío
    /// automático);</item>
    /// <item>cada <c>Reopened</c>;</item>
    /// <item>el primer entrante en vivo de una conversación importada, si no la arrancó antes un <c>Reopened</c>;</item>
    /// <item>el primer entrante de una conversación que abrió una campaña o un aviso automático (DP-12), con la misma regla. Entra por los
    /// entrantes del periodo (<c>IX_messages_tenant_created</c>) y no por las conversaciones: con el <c>OR</c> sobre la rama importada, el
    /// <c>LATERAL</c> correría para todas las conversaciones del tenant.</item>
    /// </list>
    /// </summary>
    private static string SessionStarts => $$"""
        SELECT c.id AS conversation_id, c.connection_id, c.channel, c.assigned_member_id, c.created_at AS session_start
        FROM messaging.conversations c
        WHERE c.tenant_id = {0} AND c.created_at >= {1} AND c.created_at < {2} AND NOT c.imported AND NOT c.started_by_echo
          AND NOT {{OpenedByAutomation("c")}}
        UNION ALL
        SELECT m.conversation_id, c.connection_id, c.channel, c.assigned_member_id, m.created_at
        FROM messaging.messages m
        JOIN messaging.conversations c ON c.id = m.conversation_id
        WHERE m.tenant_id = {0} AND m.direction = 3 AND m.kind = 13 AND m.details->>'type' = 'Reopened'
          AND m.created_at >= {1} AND m.created_at < {2}
        UNION ALL
        SELECT c.id, c.connection_id, c.channel, c.assigned_member_id, fl.at
        FROM messaging.conversations c
        JOIN LATERAL (
            SELECT min(l.created_at) AS at FROM messaging.messages l
            WHERE l.conversation_id = c.id AND l.direction = 1 AND NOT l.imported
        ) fl ON true
        WHERE c.tenant_id = {0} AND c.imported AND fl.at >= {1} AND fl.at < {2}
          AND NOT EXISTS (
              SELECT 1 FROM messaging.messages r
              WHERE r.conversation_id = c.id AND r.direction = 3 AND r.kind = 13 AND r.details->>'type' = 'Reopened'
                AND r.created_at <= fl.at)
        UNION ALL
        SELECT c.id, c.connection_id, c.channel, c.assigned_member_id, fl.at
        FROM (
            SELECT DISTINCT w.conversation_id FROM messaging.messages w
            WHERE w.tenant_id = {0} AND w.direction = 1 AND NOT w.imported AND w.created_at >= {1} AND w.created_at < {2}
        ) w
        JOIN messaging.conversations c ON c.id = w.conversation_id
        JOIN LATERAL (
            SELECT min(l.created_at) AS at FROM messaging.messages l
            WHERE l.conversation_id = c.id AND l.direction = 1 AND NOT l.imported
        ) fl ON true
        WHERE NOT c.imported AND NOT c.started_by_echo AND fl.at >= {1} AND fl.at < {2} AND {{OpenedByAutomation("c")}}
          AND NOT EXISTS (
              SELECT 1 FROM messaging.messages r
              WHERE r.conversation_id = c.id AND r.direction = 3 AND r.kind = 13 AND r.details->>'type' = 'Reopened'
                AND r.created_at <= fl.at)
        """;

    public async Task<ReportData> LoadAsync(
        Guid tenantId, ReportWindow window, ConversationChannel? channel, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        _ = nowUtc;
        var channelName = channel?.ToString();
        var start = window.StartUtc;
        var end = window.EndExclusiveUtc;

        var (sessions, newContacts) = await ReadAsync(
            async token => (await SessionsAsync(tenantId, start, end, channelName, token), await NewContactsAsync(tenantId, start, end, channelName, token)),
            cancellationToken);

        return new ReportData(
            [.. sessions.Select(row => new ReportSessionRow(
                row.ConversationId, row.ConnectionId, Enum.Parse<ConversationChannel>(row.Channel), row.AssignedMemberId, row.SessionStart,
                row.StartInboundAt, row.FirstAnyOutboundAt, row.FirstMemberOutboundAt, row.FirstMemberId, row.FirstInboundEverAt))],
            [.. newContacts.Select(row => new NewContactRow(row.ConversationId, Enum.Parse<ConversationChannel>(row.Channel), row.FirstInboundAt))]);
    }

    /// <summary>
    /// Las sesiones del periodo con sus relojes. Los <c>LATERAL</c> de cada sesión (fin, entrante de arranque, primera respuesta y primera
    /// respuesta humana) leen sólo el tramo de su sesión por <c>created_at</c>. El primer entrante de la conversación (<c>firsts</c>) no depende
    /// de la sesión y se calcula una vez por conversación (spec 2026-12-03 C-1): antes corría por sesión y leía el hilo entero cada vez, así
    /// que la conversación que se reabre 900 veces leía su hilo 900 veces.
    /// <para>
    /// El fin de sesión (el primer <c>Reopened</c> con <c>created_at</c> estrictamente posterior al arranque) ya no se busca sesión por sesión:
    /// era un barrido del resto del hilo por cada una, el 70 % del tiempo a 24 meses. Se leen una vez los <c>Reopened</c> del tenant desde el
    /// inicio del periodo (todo arranque es posterior a él) por <c>IX_messages_events_reopened</c>, sin filtrarlos por las conversaciones con
    /// sesión (con ese filtro el planificador los buscaba hilo por hilo y costaba más que antes), numerados por conversación en orden de <c>created_at</c> (<c>rn</c>), y a cada
    /// arranque se le cuentan los que tienen <c>created_at &lt;= arranque</c> (<c>seg</c>, la ventana incluye los empates): esos son justo los
    /// primeros <c>seg</c>, así que el fin es el número <c>seg + 1</c>. Un <c>Reopened</c> en el mismo instante que el arranque no lo termina,
    /// como antes. Y el primer entrante, que era <c>min(CASE WHEN imported THEN occurred_at ELSE created_at END)</c>, es el menor de dos: el primer entrante en
    /// vivo por <c>created_at</c> y el primer importado por <c>occurred_at</c> (<c>IX_messages_thread</c>), y éste sólo se busca antes del primero,
    /// porque uno posterior no ganaría el <c>LEAST</c>. Una conversación sin historial no lee más que el comienzo de su hilo.
    /// </para>
    /// Lo amarran <c>MessagingReportSessionRowsTests</c> y la comparación fila a fila de <c>MessagingReportSummaryMeasurement</c>.
    /// </summary>
    private Task<List<SessionRow>> SessionsAsync(
        Guid tenantId, DateTimeOffset start, DateTimeOffset end, string? channelName, CancellationToken cancellationToken) =>
        // Posicional ({0}…{3}) y no interpolado: la definición de respuesta (Reply/HumanReply) es texto SQL fijo que se compone aquí, y
        // un hueco interpolado lo volvería parámetro. Los valores siguen viajando como parámetros.
        dbContext.Database.SqlQuery<SessionRow>(FormattableStringFactory.Create(SessionsSql, tenantId, start, end, channelName))
            .ToListAsync(cancellationToken);

    /// <summary><c>{0}</c> = tenant, <c>{1}</c> = inicio, <c>{2}</c> = fin exclusivo, <c>{3}</c> = canal o <c>null</c>. Internal para medir este mismo texto.</summary>
    internal static string SessionsSql => $$"""
            WITH starts AS ({{SessionStarts}}),
            filtered AS MATERIALIZED (
                SELECT st.*, row_number() OVER () AS sess_no FROM starts st WHERE {3}::text IS NULL OR st.channel = {3}::text
            ),
            reopens AS MATERIALIZED (
                SELECT r.conversation_id, r.created_at, row_number() OVER (PARTITION BY r.conversation_id ORDER BY r.created_at) AS rn
                FROM messaging.messages r
                WHERE r.tenant_id = {0} AND r.direction = 3 AND r.kind = 13 AND r.details->>'type' = 'Reopened' AND r.created_at >= {1}
            ),
            counted AS (
                SELECT t.sess_no, t.is_reopen,
                       count(*) FILTER (WHERE t.is_reopen)
                           OVER (PARTITION BY t.conversation_id ORDER BY t.at RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS seg
                FROM (
                    SELECT f.conversation_id, f.session_start AS at, f.sess_no, false AS is_reopen FROM filtered f
                    UNION ALL
                    SELECT r.conversation_id, r.created_at, NULL, true FROM reopens r
                ) t
            ),
            sessions AS MATERIALIZED (
                SELECT f.*, next_reopen.created_at AS session_end
                FROM filtered f
                JOIN counted k ON k.sess_no = f.sess_no AND NOT k.is_reopen
                LEFT JOIN reopens next_reopen ON next_reopen.conversation_id = f.conversation_id AND next_reopen.rn = k.seg + 1
            ),
            firsts AS (
                SELECT c.conversation_id, LEAST(live.at, history.at) AS at
                FROM (SELECT DISTINCT conversation_id FROM sessions) c
                LEFT JOIN LATERAL (
                    SELECT l.created_at AS at FROM messaging.messages l
                    WHERE l.conversation_id = c.conversation_id AND l.direction = 1 AND NOT l.imported
                    ORDER BY l.created_at LIMIT 1
                ) live ON true
                LEFT JOIN LATERAL (
                    SELECT h.occurred_at AS at FROM messaging.messages h
                    WHERE h.conversation_id = c.conversation_id AND h.direction = 1 AND h.imported
                      AND h.occurred_at < COALESCE(live.at, 'infinity'::timestamptz)
                    ORDER BY h.occurred_at LIMIT 1
                ) history ON true
            )
            SELECT s.conversation_id AS "ConversationId", s.connection_id AS "ConnectionId", s.channel AS "Channel",
                   s.assigned_member_id AS "AssignedMemberId", s.session_start AS "SessionStart",
                   si.at AS "StartInboundAt", fo.at AS "FirstAnyOutboundAt", fm.at AS "FirstMemberOutboundAt",
                   fm.member_id AS "FirstMemberId", fe.at AS "FirstInboundEverAt"
            FROM sessions s
            LEFT JOIN firsts fe ON fe.conversation_id = s.conversation_id
            LEFT JOIN LATERAL (
                SELECT min(i.created_at) AS at FROM messaging.messages i
                WHERE i.conversation_id = s.conversation_id AND i.direction = 1 AND NOT i.imported AND i.kind <> {{(int)MessageKind.Reaction}}
                  AND i.created_at >= s.session_start AND (s.session_end IS NULL OR i.created_at < s.session_end)
            ) si ON true
            LEFT JOIN LATERAL (
                SELECT min(o.created_at) AS at FROM messaging.messages o
                WHERE si.at IS NOT NULL AND o.conversation_id = s.conversation_id AND {{Reply("o")}}
                  AND o.created_at > si.at AND (s.session_end IS NULL OR o.created_at < s.session_end)
            ) fo ON true
            LEFT JOIN LATERAL (
                SELECT o.created_at AS at, o.sent_by_member_id AS member_id FROM messaging.messages o
                WHERE si.at IS NOT NULL AND o.conversation_id = s.conversation_id AND {{HumanReply("o")}}
                  AND o.created_at > si.at AND (s.session_end IS NULL OR o.created_at < s.session_end)
                ORDER BY o.created_at, o.id LIMIT 1
            ) fm ON true
            """;

    /// <summary>Un contacto nuevo necesita un entrante en vivo en el periodo; su primer entrante cuenta también el importado, con su occurred_at.</summary>
    private Task<List<NewContactSql>> NewContactsAsync(
        Guid tenantId, DateTimeOffset start, DateTimeOffset end, string? channelName, CancellationToken cancellationToken) =>
        dbContext.Database.SqlQuery<NewContactSql>(
            $"""
            SELECT c.id AS "ConversationId", c.channel AS "Channel", f.at AS "FirstInboundAt"
            FROM (
                SELECT DISTINCT m.conversation_id FROM messaging.messages m
                WHERE m.tenant_id = {tenantId} AND m.direction = 1 AND NOT m.imported AND m.created_at >= {start} AND m.created_at < {end}
            ) w
            JOIN messaging.conversations c ON c.id = w.conversation_id
            JOIN LATERAL (
                SELECT min(CASE WHEN i.imported THEN i.occurred_at ELSE i.created_at END) AS at
                FROM messaging.messages i WHERE i.conversation_id = c.id AND i.direction = 1
            ) f ON true
            WHERE f.at >= {start} AND f.at < {end}
              AND ({channelName}::text IS NULL OR c.channel = {channelName}::text)
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ConversationChannel>> ChannelsWithDataAsync(
        Guid tenantId, DateTimeOffset startUtc, DateTimeOffset endExclusiveUtc, CancellationToken cancellationToken)
    {
        // Las mismas fuentes de sesión que LoadAsync (el mismo fragmento) y el mismo created_at, sin el filtro de canal.
        var names = await ReadAsync(token => dbContext.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $$"""
            WITH starts AS ({{SessionStarts}})
            SELECT DISTINCT s.channel AS "Value" FROM starts s
            """, tenantId, startUtc, endExclusiveUtc)).ToListAsync(token), cancellationToken);
        return [.. names.Select(Enum.Parse<ConversationChannel>)];
    }

    public async Task<IReadOnlyList<ReportResolutionRow>> ResolutionsAsync(
        Guid tenantId, ReportWindow window, ConversationChannel? channel, CancellationToken cancellationToken)
    {
        var channelName = channel?.ToString();
        var start = window.StartUtc;
        var end = window.EndExclusiveUtc;

        var rows = await ReadAsync(token => dbContext.Database.SqlQuery<ResolutionSql>(
            $"""
            SELECT c.channel AS "Channel", (m.details->>'chatbotId')::uuid AS "ChatbotId", count(*)::int AS "Resolved"
            FROM messaging.messages m
            JOIN messaging.conversations c ON c.id = m.conversation_id
            WHERE m.tenant_id = {tenantId} AND m.direction = 3 AND m.kind = 13 AND m.details->>'type' = 'Resolved'
              AND NOT m.imported AND m.created_at >= {start} AND m.created_at < {end}
              AND ({channelName}::text IS NULL OR c.channel = {channelName}::text)
            GROUP BY c.channel, (m.details->>'chatbotId')::uuid
            """).ToListAsync(token), cancellationToken);

        return [.. rows.Select(row => new ReportResolutionRow(Enum.Parse<ConversationChannel>(row.Channel), row.ChatbotId, row.Resolved))];
    }

    public async Task<AttendedContactCounts> AttendedContactsAsync(
        Guid tenantId, AttendedContactsWindows windows, ConversationChannel? channel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(windows);
        var channelName = channel?.ToString();

        // El día 31 el mes empieza antes que los últimos 30 días: el barrido arranca en el menor de los dos inicios. Entra por
        // IX_messages_tenant_created; la respuesta humana es la misma definición que el tiempo de asesor (HumanReply).
        var scanStart = windows.Last30DaysStartUtc < windows.ThisMonthStartUtc ? windows.Last30DaysStartUtc : windows.ThisMonthStartUtc;
        var row = await ReadAsync(token => dbContext.Database.SqlQuery<AttendedSql>(FormattableStringFactory.Create(
            $$"""
            SELECT count(DISTINCT m.conversation_id) FILTER (WHERE m.created_at >= {3})::int AS "Today",
                   count(DISTINCT m.conversation_id) FILTER (WHERE m.created_at >= {4})::int AS "Last7Days",
                   count(DISTINCT m.conversation_id) FILTER (WHERE m.created_at >= {5})::int AS "Last30Days",
                   count(DISTINCT m.conversation_id) FILTER (WHERE m.created_at >= {6})::int AS "ThisMonth"
            FROM messaging.messages m
            JOIN messaging.conversations c ON c.id = m.conversation_id
            WHERE m.tenant_id = {0} AND m.created_at >= {1} AND m.created_at < {2} AND {{HumanReply("m")}}
              AND ({7}::text IS NULL OR c.channel = {7}::text)
            """,
            tenantId, scanStart, windows.EndExclusiveUtc, windows.TodayStartUtc, windows.Last7DaysStartUtc, windows.Last30DaysStartUtc,
            windows.ThisMonthStartUtc, channelName)).SingleAsync(token), cancellationToken);

        return new AttendedContactCounts(row.Today, row.Last7Days, row.Last30Days, row.ThisMonth);
    }

    public async Task<IReadOnlyList<ReportWaitRow>> WaitsAsync(
        Guid tenantId, DateTimeOffset startUtc, DateTimeOffset endExclusiveUtc, ConversationChannel? channel, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(token => dbContext.Database.SqlQuery<WaitSql>(FormattableStringFactory.Create(
            WaitsSql, tenantId, startUtc, endExclusiveUtc, channel?.ToString())).ToListAsync(token), cancellationToken);

        return [.. rows.Select(row =>
        {
            // Lo que termina una espera es un saliente (2) o un evento de cierre (3); sin ninguno sigue pendiente.
            var outcome = row.EndDirection switch
            {
                null => ReportWaitOutcome.Pending,
                2 => ReportWaitOutcome.Answered,
                _ => ReportWaitOutcome.ResolvedWithoutReply,
            };
            return new ReportWaitRow(
                (ReportWaitClock)row.Clock, row.ConnectionId, row.AssignedMemberId, row.StartedAt, row.EndedAt, outcome,
                outcome is ReportWaitOutcome.Answered ? row.EndMemberId : null);
        })];
    }

    // EF materializa estos tipos por nombre de columna (alias entre comillas).
    private sealed class WaitSql
    {
        public int Clock { get; set; }
        public Guid ConnectionId { get; set; }
        public Guid? AssignedMemberId { get; set; }
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset? EndedAt { get; set; }
        public short? EndDirection { get; set; }
        public Guid? EndMemberId { get; set; }
    }

    private sealed class AttendedSql
    {
        public int Today { get; set; }
        public int Last7Days { get; set; }
        public int Last30Days { get; set; }
        public int ThisMonth { get; set; }
    }

    private sealed class SessionRow
    {
        public Guid ConversationId { get; set; }
        public Guid ConnectionId { get; set; }
        public string Channel { get; set; } = string.Empty;
        public Guid? AssignedMemberId { get; set; }
        public DateTimeOffset SessionStart { get; set; }
        public DateTimeOffset? StartInboundAt { get; set; }
        public DateTimeOffset? FirstAnyOutboundAt { get; set; }
        public DateTimeOffset? FirstMemberOutboundAt { get; set; }
        public Guid? FirstMemberId { get; set; }
        public DateTimeOffset? FirstInboundEverAt { get; set; }
    }

    private sealed class NewContactSql
    {
        public Guid ConversationId { get; set; }
        public string Channel { get; set; } = string.Empty;
        public DateTimeOffset FirstInboundAt { get; set; }
    }

    private sealed class ResolutionSql
    {
        public string Channel { get; set; } = string.Empty;
        public Guid? ChatbotId { get; set; }
        public int Resolved { get; set; }
    }
}
