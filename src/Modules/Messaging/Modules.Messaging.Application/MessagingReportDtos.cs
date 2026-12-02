using Modules.Messaging.Domain;

namespace Modules.Messaging.Application;

/// <summary>Spec 2026-10-28: cómo se agrupa la serie del reporte. Llega como texto (<c>day|week|month</c>) para que un valor inválido sea 422 y no 400.</summary>
public enum ReportGrouping
{
    Day,
    Week,
    Month,
}

/// <summary>La ventana de un periodo: días locales del tenant y los instantes UTC que los acotan (fin exclusivo).</summary>
public sealed record ReportWindow(DateOnly From, DateOnly To, DateTimeOffset StartUtc, DateTimeOffset EndExclusiveUtc);

/// <summary>
/// Una sesión (spec 2026-10-28 S1): el primer arranque de una conversación o un <c>Reopened</c>. <c>StartInboundAt</c> es el primer
/// entrante de la sesión (<c>null</c> = sin reloj de respuesta, S3); <c>FirstAnyOutboundAt</c> el primer saliente que cuenta (chatbot
/// incluido); <c>FirstMemberOutboundAt</c> el primero de un miembro con autor. Todo en <c>created_at</c>, nunca <c>occurred_at</c>.
/// <c>FirstInboundEverAt</c> es el primer entrante de toda la conversación.
/// </summary>
public sealed record ReportSessionRow(
    Guid ConversationId,
    Guid ConnectionId,
    ConversationChannel Channel,
    Guid? AssignedMemberId,
    DateTimeOffset SessionStart,
    DateTimeOffset? StartInboundAt,
    DateTimeOffset? FirstAnyOutboundAt,
    DateTimeOffset? FirstMemberOutboundAt,
    Guid? FirstMemberId,
    DateTimeOffset? FirstInboundEverAt);

/// <summary>Una conversación cuyo primer entrante cayó en el periodo (spec 2026-10-28 D-4).</summary>
public sealed record NewContactRow(Guid ConversationId, ConversationChannel Channel, DateTimeOffset FirstInboundAt);

public sealed record ReportData(IReadOnlyList<ReportSessionRow> Sessions, IReadOnlyList<NewContactRow> NewContacts);

/// <summary>Cuántos eventos <c>Resolved</c> hubo en el periodo por canal y autor. <c>ChatbotId</c> <c>null</c> = los resolvió un miembro.</summary>
public sealed record ReportResolutionRow(ConversationChannel Channel, Guid? ChatbotId, int Resolved);

/// <summary>
/// Los dos relojes de espera (spec 2026-12-02 esperas D-3). Son independientes: una respuesta de chatbot, IA o eco cierra
/// <c>AnyReply</c> y deja corriendo <c>AdvisorReply</c>.
/// </summary>
public enum ReportWaitClock
{
    AnyReply,
    AdvisorReply,
}

/// <summary>Cómo va una espera hoy, no al cierre del periodo. <c>ResolvedWithoutReply</c> va aparte de <c>Pending</c> (D-4).</summary>
public enum ReportWaitOutcome
{
    Pending,
    Answered,
    ResolvedWithoutReply,
}

/// <summary>
/// Una espera del cliente en uno de los relojes (spec 2026-12-02 esperas § 3): empieza en el primer entrante que nadie ha contestado y
/// termina en la respuesta o en el cierre. <c>StartedAt</c> y <c>EndedAt</c> son <c>created_at</c>; <c>EndedAt</c> es <c>null</c> si sigue
/// pendiente y puede caer después del periodo. <c>AssignedMemberId</c> es el asignado de hoy; <c>AnsweredByMemberId</c>, el autor de la
/// respuesta (<c>null</c> si contestó un chatbot, una IA o un eco, o si nadie contestó).
/// </summary>
public sealed record ReportWaitRow(
    ReportWaitClock Clock,
    Guid ConnectionId,
    Guid? AssignedMemberId,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    ReportWaitOutcome Outcome,
    Guid? AnsweredByMemberId);

public sealed record MessagingReportPeriodDto(DateOnly From, DateOnly To, string GroupBy, string TimeZone);

public sealed record MessagingReportPreviousDto(DateOnly From, DateOnly To);

public sealed record NewContactsByChannelDto(int WhatsApp, int Instagram);

public sealed record MessagingReportTotalsDto(int Conversations, int NewContacts, int ReturningContacts, NewContactsByChannelDto NewContactsByChannel);

public sealed record MessagingReportTotalsPairDto(MessagingReportTotalsDto Current, MessagingReportTotalsDto Previous);

/// <summary>
/// Un bucket de la serie. Spec 2026-12-02 § A, decisiones de BFF: los tiempos por bucket los calcula el servidor porque la mediana de un
/// bucket no se saca de las medianas de sus días. <c>Conversations</c> va por la fecha local del arranque de la sesión; los tres campos de
/// tiempo, por la del entrante de arranque (una conversación del 30 respondida el 1.º queda en el 30), así que una sesión que abrió un
/// asesor el último día y el contacto contestó después del periodo no aparece en ningún bucket de tiempo aunque sí en los totales.
/// <c>AdvisorMedianSeconds</c> es <c>null</c> con <c>AdvisorAnsweredSessions = 0</c> y <c>FirstMedianSeconds</c> es <c>null</c> sin
/// respondidas: «sin datos» nunca viaja como 0.
/// </summary>
public sealed record MessagingReportPointDto(
    DateOnly Start,
    int Conversations,
    int NewContacts,
    int AdvisorAnsweredSessions,
    long? AdvisorMedianSeconds,
    long? FirstMedianSeconds);

public sealed record ResponseBucketDto(string Key, int Count);

/// <summary>La comparación con el periodo anterior; <c>AverageSeconds</c> con la misma regla que en <see cref="ResponseTimeDto"/>.</summary>
public sealed record ResponsePreviousDto(long? MedianSeconds, long? P90Seconds, long? AverageSeconds);

/// <summary>
/// Un tiempo de respuesta. <c>null</c> en mediana, p90 y promedio cuando no hay sesiones respondidas (nunca 0). Spec 2026-12-02 DP-3:
/// <c>AverageSeconds</c> es el promedio redondeado al segundo (mitades hacia arriba); viaja junto a la mediana y no la reemplaza, porque
/// una sola conversación olvidada lo dispara.
/// </summary>
public sealed record ResponseTimeDto(
    int AnsweredSessions,
    int UnansweredSessions,
    long? MedianSeconds,
    long? P90Seconds,
    long? AverageSeconds,
    ResponsePreviousDto Previous,
    IReadOnlyList<ResponseBucketDto> Buckets);

public sealed record MessagingReportAdvisorDto(
    Guid? MemberId,
    string DisplayName,
    int SessionsAttended,
    long? MedianAdvisorResponseSeconds,
    double? AnsweredUnder15mRatio,
    int UnansweredAssigned);

/// <summary>
/// Una barra de un chatbot en un canal. Decisión de BFF: <c>ResolvedTotal</c> cuenta todas las resoluciones del canal (miembros y cualquier
/// chatbot), que la pantalla no puede sumar porque nunca recibe las de los miembros, y por eso viaja en cada barra. <c>Ratio</c> (0..1) ya
/// viene dividido para que el cliente no repita la cuenta ni tenga que cuidar el cero: una barra existe sólo si hubo resoluciones.
/// </summary>
public sealed record MessagingReportChatbotChannelDto(string Channel, int ResolvedByChatbot, int ResolvedTotal, double Ratio);

/// <summary>
/// Lo que resolvió un chatbot. Sólo trae los canales donde resolvió al menos una: un canal ausente es «no resolvió ahí», sin barras en cero.
/// Decisión de BFF: los chatbots se borran físicamente y el backend es el único que sabe cuáles ya no existen, así que llegan fundidos en
/// una sola fila final con <c>ChatbotId</c> <c>null</c>; sin esto la pantalla tendría que agruparlos y ordenarlos.
/// </summary>
public sealed record MessagingReportChatbotDto(Guid? ChatbotId, string DisplayName, IReadOnlyList<MessagingReportChatbotChannelDto> Channels);

/// <summary>
/// Spec 2026-12-02 § B: usuarios atendidos en una ventana. Usuario = conversación (contacto en una conexión, DP-8); atendido = al menos
/// una respuesta humana con <c>created_at</c> en la ventana, contada por mensajes y no por sesiones, para no perder a quien escribe en una
/// conversación que sigue abierta (DP-9). Decisiones de BFF: las cuatro ventanas viajan siempre, en orden y aun en 0 (si una faltara la
/// pantalla tendría que conocer las ventanas); <c>Window</c> va por nombre (<c>Today</c>, <c>Last7Days</c>, <c>Last30Days</c>,
/// <c>ThisMonth</c>) porque el texto es del frontend; <c>From</c>/<c>To</c> llegan calculados en días del tenant para que la pantalla no
/// haga calendario ni zona horaria. Los conteos no se suman entre sí: un usuario está en varias ventanas.
/// </summary>
public sealed record MessagingAttendedContactsDto(string Window, DateOnly From, DateOnly To, int Contacts);

/// <summary>
/// Un reloj de espera del periodo (spec 2026-12-02 esperas § 4.2). Los tiempos son sólo de las respondidas y <c>null</c> sin ninguna, nunca 0.
/// <c>ResolvedWithoutReply</c> va aparte de <c>Pending</c> (D-4): lo común es un «gracias» que se cierra sin contestar, y sumarlo a las
/// pendientes las infla. <c>Buckets</c> viaja completo, con las mismas claves que <see cref="ResponseTimeDto"/>.
/// </summary>
public sealed record WaitTimeDto(
    int Answered,
    int Pending,
    int ResolvedWithoutReply,
    long? MedianSeconds,
    long? P90Seconds,
    long? AverageSeconds,
    ResponsePreviousDto Previous,
    IReadOnlyList<ResponseBucketDto> Buckets);

/// <summary>
/// Un bucket de la serie de esperas, por la fecha local en que empieza la espera (no la sesión). Decisión de BFF: las medianas llegan
/// calculadas porque la de un bucket no sale de las de sus días, y la serie viaja completa, con <c>null</c> donde no hubo respondidas.
/// </summary>
public sealed record WaitPointDto(DateOnly Start, int AdvisorAnswered, long? AdvisorMedianSeconds, long? AnyMedianSeconds);

/// <summary>
/// Las esperas de un asesor, en el reloj de asesor: las respondidas son de quien respondió; <c>Pending</c> y <c>ResolvedWithoutReply</c>, del
/// asignado de hoy (D-5). <c>MemberId</c> <c>null</c> es «Sin asignar», al final y sólo si tiene algo.
/// </summary>
public sealed record WaitAdvisorDto(
    Guid? MemberId,
    string DisplayName,
    int Answered,
    long? MedianSeconds,
    double? AnsweredUnder15mRatio,
    int Pending,
    int ResolvedWithoutReply);

/// <summary>
/// Spec 2026-12-02 (esperas): el contrato de <c>GET /messaging/reports/waits/summary</c>. Cuenta cada vez que el cliente esperó, no la primera
/// respuesta de la conversación, y por eso no cuadra con <see cref="MessagingReportSummaryDto"/> a propósito. Va en su propia ruta (D-8) para que su
/// costo no frene al reporte. Decisión de BFF: <c>Period</c> y <c>Previous</c> viajan para que la pantalla, que hace dos peticiones, no mezcle
/// esta respuesta con un <c>summary</c> de otro rango. <c>BusinessHoursApplied</c> sigue la regla de <c>summary</c>: alguna espera del periodo
/// es de una conexión con horario.
/// </summary>
public sealed record MessagingWaitsReportDto(
    MessagingReportPeriodDto Period,
    MessagingReportPreviousDto Previous,
    bool BusinessHoursApplied,
    WaitTimeDto AnyReply,
    WaitTimeDto AdvisorReply,
    IReadOnlyList<WaitPointDto> Series,
    IReadOnlyList<WaitAdvisorDto> Advisors);

/// <summary>
/// Spec 2026-10-28: el contrato de <c>GET /messaging/reports/summary</c>. <c>AttendedContacts</c> (spec 2026-12-02) no depende de
/// <c>from</c>/<c>to</c> ni de <c>groupBy</c>: está anclado en el hoy del tenant; sí respeta <c>channel</c> (DP-10).
/// </summary>
public sealed record MessagingReportSummaryDto(
    MessagingReportPeriodDto Period,
    MessagingReportPreviousDto Previous,
    bool BusinessHoursApplied,
    MessagingReportTotalsPairDto Totals,
    IReadOnlyList<MessagingReportPointDto> Series,
    ResponseTimeDto FirstResponse,
    ResponseTimeDto AdvisorResponse,
    IReadOnlyList<MessagingReportAdvisorDto> Advisors,
    IReadOnlyList<string> ChannelsWithData,
    IReadOnlyList<MessagingReportChatbotDto> Chatbots,
    IReadOnlyList<MessagingAttendedContactsDto> AttendedContacts);
