using Modules.Messaging.Domain;

namespace Modules.Messaging.Application;

// BFF (CLAUDE.md): copia literal del contrato del frontend (spec 2026-10-09 §5.3). Enums por nombre
// (Inbound, Image, Read, Open). customerWindowExpiresAt viaja calculado para que la pantalla no sepa
// de las 24 h; connectionName y customer vienen resueltos por página para que la lista no pida nada
// aparte; MessageHit lleva conversationId, contact, customer y connectionName por lo mismo.

/// <summary>Spec 2026-10-10 §5.1: <c>userId</c> es <c>null</c> sólo en una conversación vieja sin entrante con BSUID;
/// <c>waId</c> es <c>null</c> cuando Meta no mandó el teléfono. Al menos uno viene (CK_conversations_identity).</summary>
public sealed record ContactDto(string? UserId, string? WaId, string? Username, string? ProfileName);

/// <summary>Spec 2026-11-10: la empresa del cliente de la conversación. <c>name</c> ya es la etiqueta (<c>BusinessName</c> o, si no hay,
/// <c>Name</c>); <c>isActive</c> deja que el hilo avise de una empresa desactivada.</summary>
public sealed record CustomerCompanyRefDto(Guid Id, string Name, bool IsComplete, bool IsActive);

/// <summary>Spec 2026-10-10 §5.1 (D-A8): <c>isComplete</c> viaja para que el encabezado del hilo ofrezca «Completar
/// ficha» sin otra llamada. Spec 2026-12-06: <c>identificationType</c> (el mismo valor de cable que
/// <c>CustomerDto.identificationType</c>: <c>NIT</c>, <c>CC</c>…) e <c>identificationNumber</c> viajan para que la ficha del
/// contacto en el hilo dibuje el documento sin otra llamada ni el permiso de Customers; los dos son <c>null</c> cuando el
/// cliente no tiene documento (p. ej. el incompleto que crea la ingesta) y siempre viajan, como <c>company</c>.</summary>
public sealed record CustomerRefDto(
    Guid Id,
    string Name,
    bool IsComplete,
    CustomerCompanyRefDto? Company = null,
    string? IdentificationType = null,
    string? IdentificationNumber = null)
{
    /// <summary>Spec qep-frontend 2026-10-15 (BFF): los chips de la fila de la bandeja. Siempre viaja, vacía si no tiene: la
    /// pantalla no sabe qué etiquetas tiene cada cliente sin otra llamada por fila.</summary>
    public IReadOnlyList<MessagingTagRef> Tags { get; init; } = [];
}

/// <summary>Spec 2026-10-26 §3.5: <c>blockedByName</c> llega resuelto (o «Miembro eliminado»); <c>null</c> sólo si no se registró quién bloqueó.</summary>
public sealed record ConversationBlockDto(DateTimeOffset BlockedAt, string? BlockedByName);

public sealed record LastMessageDto(string Direction, string Kind, string? Preview, string Status, DateTimeOffset At);

/// <summary><c>connectionName</c> llega resuelto (o «Conexión eliminada», D-M17) porque la fila de la
/// lista lo dibuja y la pantalla no tiene cómo pedirlo sin una llamada por conversación.
/// <c>customerWindowExpiresAt</c> = último entrante + 24 h, calculado acá: la regla de las 24 h es de
/// Meta y del backend, no de la pantalla.</summary>
public sealed record ConversationSummary(
    Guid Id,
    Guid ConnectionId,
    string ConnectionName,
    ContactDto Contact,
    CustomerRefDto? Customer,
    AssignedToDto? AssignedTo,
    string Status,
    int UnreadCount,
    LastMessageDto? LastMessage,
    DateTimeOffset? CustomerWindowExpiresAt,
    DateTimeOffset UpdatedAt,
    long Version,
    /// <summary>Spec 2026-10-14 §5.2 (BFF): viaja aunque se deduzca de <c>connectionId</c>, porque la fila dibuja el ícono del canal
    /// y el compositor decide qué ofrecer, y ninguno de los dos tiene la conexión a mano.</summary>
    string Channel = nameof(ConversationChannel.WhatsApp),
    /// <summary>Spec 2026-10-15 D-R7 (BFF): el motivo de la resolución vigente, sólo con <c>status = Resolved</c>. Viaja en el resumen
    /// aunque esté en el historial porque el encabezado del hilo dibuja «Resuelta · Venta cerrada» y la fila de resueltas puede mostrarlo
    /// sin pedir los mensajes. <c>null</c> si está abierta o se resolvió sin motivo.</summary>
    ResolutionReasonRefDto? ResolutionReason = null,
    /// <summary>Spec 2026-10-21 D-A10 (BFF): <c>null</c> cuando la conversación no tiene asistente (<c>None</c>): la bandeja no dibuja nada,
    /// y así la fila sin asistente no obliga a la pantalla a conocer el enum para saber que no hay qué mostrar.</summary>
    ConversationAutomationDto? Automation = null,
    /// <summary>Spec 2026-10-26 §3.5 (BFF): <c>null</c> si el contacto no está bloqueado. Viaja como <c>null</c> explícito: el frontend distingue
    /// «backend nuevo, sin bloqueo» de «backend viejo», que no manda la clave.</summary>
    ConversationBlockDto? Blocked = null,
    /// <summary>Decisión del owner del 2026-10-30 (BFF): <c>true</c> si la conversación nació de la importación del historial y el
    /// contacto todavía no ha escrito en vivo. Viaja calculado para que el compositor elija su aviso («Esta conversación viene del
    /// historial; para responder usa una plantilla.») sin saber de <c>imported</c>; con <c>customerWindowExpiresAt</c> en <c>null</c> no
    /// alcanza, porque una conversación que abrió QEP tampoco tiene ventana. No es <c>history_managed</c>: esa bandera se apaga cuando
    /// el asesor toma, transfiere o marca leída la conversación, o cuando llega un eco, y nada de eso abre la ventana: el aviso se
    /// iría mientras la respuesta sigue exigiendo plantilla.</summary>
    bool FromHistory = false,
    /// <summary>Spec 2026-10-29 §4.4 (BFF): el bot del asistente (chatbot o agente de IA) con su nombre; <c>null</c> sin asistente.</summary>
    AutomationBotDto? AutomationBot = null)
{
    /// <summary>Spec 2026-10-24 §4.1 (BFF): los otros clientes del tenant con el número de la conversación, sin el que ella muestra, por
    /// created_at, hasta 10; sin etiquetas. Viaja siempre. Se llena en toda respuesta de una sola conversación (detalle, PUT
    /// …/customer, tomar, transferir, liberar, resolver, reabrir, pausar y devolver el asistente, iniciar): el frontend escribe
    /// esas respuestas en la caché del detalle (patchConversationCaches) y una lista vacía apagaría la línea del encabezado
    /// hasta el siguiente GET. Vacía en el listado y en la búsqueda <b>a propósito</b> (D-D6: ninguna fila la dibuja); no la
    /// «arregles». Siempre vacía en Instagram y sin wa_id.</summary>
    public IReadOnlyList<CustomerRefDto> SharedPhoneCustomers { get; init; } = [];

    /// <summary>Spec 2026-10-31 D-13 (BFF): si el encabezado ofrece «Iniciar asistente» y, si no puede, por qué: <c>Available</c>,
    /// <c>WindowClosed</c> (se ve apagado con «Ya pasaron 24 horas desde el último mensaje del cliente») o <c>NoChatbot</c> («Esta
    /// conexión no tiene un chatbot activo»); <c>null</c> si no hay nada que ofrecer (asesor, resuelta, bloqueada, otro canal, el
    /// asistente ya atiende o un arranque ya está en cola). Lo decide Automations con la misma regla del motor: la pantalla no conoce
    /// el chatbot de la conexión ni debe reimplementar la ventana. Se llena sólo en las respuestas de una conversación; <c>null</c> en
    /// el listado y la búsqueda es a propósito (ninguna fila lo dibuja y la bandeja no paga la lectura). Es un estado, no un permiso.</summary>
    public string? AutomationStart { get; init; }

    /// <summary>Spec 2026-11-01 D-6 (BFF): con la conversación pausada y <see cref="AutomationStart"/> en <c>Available</c>, qué hace la
    /// primera opción del modal; la pantalla no conoce la corrida. <c>null</c> si no hay modal de dos opciones, también si falló la
    /// evaluación. Se llena donde <see cref="AutomationStart"/>: en las respuestas de una conversación, no en la bandeja.</summary>
    public AutomationContinueDto? AutomationContinue { get; init; }
}

/// <summary>Spec 2026-11-01 §5. <c>Mode</c>: <c>PendingStep</c> se retoma con <c>automation/continue</c>; <c>FlowStart</c> no tiene paso que
/// retomar y su opción llama a <c>automation/resume</c>. <c>CustomerWroteDuringPause</c> (D-10): el cliente escribió después de la pausa,
/// y esos mensajes el asistente no los lee.</summary>
public sealed record AutomationContinueDto(string Mode, bool CustomerWroteDuringPause);

/// <summary>Spec 2026-10-21 §4.5: el asistente de la conversación. <c>Status</c> ∈ Active|Paused, por nombre. <c>PausedAt</c>,
/// <c>PausedBy</c> y <c>PauseReason</c> sólo vienen pausada; <c>PausedBy</c> es <c>null</c> si lo pausó el sistema, y si la membresía
/// ya no está sale como «Miembro eliminado», como <c>AssignedTo</c>.</summary>
public sealed record ConversationAutomationDto(string Status, DateTimeOffset StartedAt, DateTimeOffset? PausedAt, MemberRefDto? PausedBy, string? PauseReason,
    Guid? ChatbotId = null, string? ChatbotName = null, string? StepTitle = null);

/// <summary><c>Open</c> = conversaciones abiertas del tenant; <c>Unread</c> = la suma de
/// <c>unread_count</c> del tenant (§5.4: la pantalla lo dibuja como «N sin leer»). Ninguno respeta la
/// búsqueda: son los números de las pestañas, no de la página. <c>Mine</c> y <c>Unassigned</c> cuentan sólo
/// abiertas (D-A10): son las pestañas de la cola de trabajo. <c>Automated</c> = abiertas con asistente (activo o pausado); es una
/// colección de tamaño fijo del BFF: viaja siempre, también en cero, para que la pestaña dibuje «0» sin lógica propia.
/// <c>AutomationActive</c> = abiertas con el asistente activo: el número del botón «Con asistente», que lista
/// <c>automation=active</c>; una pausada ya la atiende una persona y no entra.</summary>
public sealed record ConversationCountsDto(int Open, int Unread, int Mine, int Unassigned, int Automated, int AutomationActive);

/// <summary><c>Total</c> es exacto: la consulta infinita del frontend se detiene en
/// <c>page * pageSize &gt;= total</c>.</summary>
/// <summary>La bandeja se recorre con scroll infinito, no por número de página: <c>nextCursor</c> es la posición de la última
/// fila (o <c>null</c> si no hay más) y el cliente lo devuelve tal cual en <c>cursor</c>. Con OFFSET, una conversación que sube
/// al tope mientras se recorre la lista corre todas una posición y la del borde sale repetida en la página siguiente. No hay
/// <c>total</c>: la pantalla no lo dibuja (los números de las pestañas son <c>counts</c>) y sólo servía para saber si seguir.</summary>
public sealed record ConversationPageDto(IReadOnlyList<ConversationSummary> Items, string? NextCursor, ConversationCountsDto Counts);

/// <summary><c>SizeBytes</c> es el largo del archivo guardado (<c>message_media.size_bytes</c>). Existe para la burbuja de documento
/// «nombre · tipo · tamaño» de Android, que de otro modo tendría que descargar el archivo por cada burbuja sólo para leer el
/// <c>Content-Length</c>. <c>null</c> = tamaño desconocido, nunca <c>0</c>: un entrante todavía no copiado a R2 (o cuya copia se rindió)
/// no tiene tamaño, y la pantalla dibuja «nombre · tipo» sin él. El saliente siempre lo trae. Viaja siempre, también en <c>null</c>,
/// para que el cliente no tenga que distinguir un campo ausente de uno desconocido.</summary>
public sealed record MediaDto(string Url, string MimeType, string? FileName, string? Caption, long? SizeBytes);

public sealed record LocationDto(double Latitude, double Longitude, string? Name, string? Address);

/// <summary>Una membresía con nombre: <c>sentBy</c> y los <c>actor</c>/<c>target</c>/<c>previous</c> de un evento (P11).
/// <c>DisplayName</c> nunca es <c>null</c>: la que ya no está viaja como «Miembro eliminado» (D-M20).</summary>
public sealed record MemberRefDto(Guid MemberId, string DisplayName);

/// <summary>Spec 2026-10-10 §5.1 y D-A13. BFF: <c>isMe</c> lo calcula el servidor porque la SPA no conoce su
/// <c>memberId</c> (<c>/auth/me</c> y <c>/authorization/me</c> sólo dan el <c>userId</c>); sin él, la pantalla no sabe
/// si mostrar el compositor o «La tiene X — Tomar».</summary>
public sealed record AssignedToDto(Guid MemberId, string DisplayName, bool IsMe);

/// <summary>Spec 2026-10-15 §3.5: un motivo de resolución con su nombre ya resuelto, incluido el de uno archivado (D-R5).</summary>
public sealed record ResolutionReasonRefDto(Guid Id, string Name);

/// <summary>Spec 2026-10-10 §5.1: lo que la burbuja dibuja del citado. Sin nombre de quien lo envió: la pantalla dice
/// «Cliente» o «Equipo» por <c>direction</c> (P21).</summary>
public sealed record ReplyToDto(Guid Id, string Direction, string Kind, string? Preview);

/// <summary>Spec 2026-10-24 §4.2 (BFF): un cliente nombrado por un evento, resuelto al leer para que el hilo diga «cambió el cliente
/// de X a Y» sin otra consulta. null si el cliente ya no está en el tenant.</summary>
public sealed record EventCustomerRefDto(Guid Id, string Name);

/// <summary>§5.1 y §6.1.5: <c>actor</c> es null cuando lo hizo el sistema. Los dos campos de cliente son nuevos y opcionales, y en
/// <c>CustomerChanged</c> Previous y Target viajan null (Actor sí: es la membresía que hizo el cambio). Por qué no se reusan
/// Previous/Target: son MemberRefDto y el parser del frontend exige memberId en ellos —uno sin memberId lanza y rompe el hilo
/// entero—, y MemberIdsOf los resuelve como membresías. Con campos aparte, un frontend viejo ignora los nuevos y dibuja
/// CustomerChanged como evento desconocido, sin romperse. <c>handoff</c> sólo en un <c>AutomationPaused</c> con
/// <c>pauseReason = Handoff</c> (spec 2026-10-24 §6); ausente en eventos viejos. <c>chatbot</c> sólo en un <c>Resolved</c> hecho
/// por el bot (bloque «Resolver»), con <c>actor</c> null: el hilo dice «El asistente «X» resolvió la conversación» en vez de
/// «Alguien»; resuelto al leer como <c>SentByChatbot</c>, con «Chatbot» si ya no existe. <c>ticketId</c> y <c>ticketNumber</c> sólo en
/// <c>TicketOpened</c>/<c>TicketClosed</c> (Soporte fase 2): el número (<c>SOP-000127</c>) se resuelve al leer para que el hilo diga
/// «Se abrió el ticket SOP-000127» sin otra consulta; <c>null</c> si el ticket ya no está, y el hilo dibuja el evento sin número.
/// <c>AutomationDelegated</c>/<c>AutomationReturned</c> (spec 2026-11-17, adenda D-5) traen <c>chatbot</c> y <c>agent</c> con la foto del
/// nombre del momento (si falta, el de hoy, o «Chatbot» / «Agente IA»), y el de retorno <c>output</c> (<c>done</c>, <c>human</c>,
/// <c>noAnswer</c>, <c>idle</c>, <c>error</c>; <c>null</c> si volvió sin salida): el hilo dice quién pasó la conversación a quién sin otra
/// consulta.</summary>
public sealed record MessageEventDto(
    string Type, MemberRefDto? Actor, MemberRefDto? Target, MemberRefDto? Previous, ResolutionReasonRefDto? Reason = null, string? PauseReason = null,
    EventCustomerRefDto? TargetCustomer = null, EventCustomerRefDto? PreviousCustomer = null, AutomationHandoffDto? Handoff = null,
    ChatbotRefDto? Chatbot = null, Guid? TicketId = null, string? TicketNumber = null, AgentRefDto? Agent = null, string? Output = null);

/// <summary>Spec 2026-10-24 (BFF): la causa del traspaso, en códigos; el texto lo arma el frontend, que es dueño del diccionario
/// (D-T3). <c>Kind</c> viaja por nombre (<c>Block</c>, <c>InvalidReply</c>, <c>SendFailed</c>, <c>FlowFailed</c>, <c>AttemptsExhausted</c>, <c>DataConsentRejected</c>, <c>DataConsentUnavailable</c>): uno desconocido
/// lo pinta con el texto genérico. <c>AssignedTo</c> (spec 2026-10-25 D-8): a quién quedó asignada la conversación; <c>null</c> = sin asignar.
/// Ningún campo trae texto de una API externa: sólo títulos de bloques y nombres de conexiones.
/// <c>Provider</c> (plan 2026-11-12): sólo en el traspaso de un agente de IA, el proveedor de su modelo (<c>anthropic</c>, <c>openai</c>);
/// los kinds de agente son <c>AgentRequested</c>, <c>AgentLimitReached</c>, <c>AgentFailed</c>, <c>ProviderFailed</c>, <c>ModuleDisabled</c>
/// y <c>WindowClosed</c>. Spec 2026-11-17 adenda D-6: <c>AgentBlockOutputUnhandled</c> es el bloque «Agente IA» que volvió por una salida sin
/// conectar; <c>Code</c> es esa salida (<c>human</c>, <c>noAnswer</c>, <c>error</c>) y <c>ChatbotName</c>/<c>AgentName</c> la foto de los
/// nombres del momento, para que la bandeja diga qué chatbot y qué agente sin otra consulta (sólo en ese kind; si no, <c>null</c>).</summary>
public sealed record AutomationHandoffDto(
    string Kind, string? Code, string? NodeId, string? NodeTitle, string? ConnectionName, string? ConnectionReason,
    AutomationHandoffHttpDto? Http, MemberRefDto? AssignedTo = null, string? Provider = null, string? ChatbotName = null, string? AgentName = null);

/// <summary>Spec 2026-10-24 §6: el bloque HTTP fallido que arrancó el paso del traspaso. <c>Status</c> sólo si la API respondió.</summary>
public sealed record AutomationHandoffHttpDto(
    string? NodeId, string? NodeTitle, string? Outcome, string? ErrorCode, int? Status, string? ConnectionName);

/// <param name="UnsupportedReason">Sólo en un <c>Unsupported</c> cuyo error de Meta tiene texto (<c>131060</c>, <c>131051</c>) o que es
/// un <c>revoke</c> (el contacto borró un mensaje: «Se eliminó este mensaje.»); si no, <c>null</c> y la burbuja dibuja la etiqueta del kind. BFF: viaja en español, como <c>failureReason</c>, porque
/// «Mensaje no compatible» no le dice al asesor que el cliente sí escribió y que hay que pedirle que reenvíe; el
/// frontend no tendría con qué saberlo sin conocer los códigos de Meta.</param>
public sealed record MessageDto(
    Guid Id,
    string Direction,
    string Kind,
    string? Text,
    MediaDto? Media,
    LocationDto? Location,
    string Status,
    string? FailureReason,
    DateTimeOffset At,
    MemberRefDto? SentBy,
    Guid? ClientId,
    ReplyToDto? ReplyTo,
    MessageEventDto? Event,
    MessageTemplateRefDto? Template = null,
    string? UnsupportedReason = null,
    /// <summary>Spec 2026-10-14 §5.2: la persona borró el mensaje en Instagram (<c>is_deleted</c>). El texto se conserva; la burbuja
    /// lo tacha.</summary>
    bool Deleted = false,
    /// <summary>Spec 2026-10-21 D-I3: el chatbot que escribió el saliente; excluyente con <c>SentBy</c>.</summary>
    ChatbotRefDto? SentByChatbot = null,
    /// <summary>Spec 2026-10-21 D-I2: los botones, la lista o el enlace de un interactivo saliente, para que el hilo los pinte.
    /// <c>null</c> en todo lo demás, incluido el interactivo entrante (su respuesta ya va resumida en <c>text</c>).</summary>
    InteractiveDto? Interactive = null,
    /// <summary>Spec 2026-10-29 §1: de un <c>media_placeholder</c> del historial, <c>Pending</c> (el archivo puede llegar) o
    /// <c>Unavailable</c> (Meta ya no lo guarda); <c>null</c> en todo lo demás. Cuando viaja, <c>UnsupportedReason</c> es <c>null</c>:
    /// la burbuja dibuja el estado del medio y no «mensaje no compatible».</summary>
    string? MediaState = null,
    /// <summary>Spec 2026-10-30 §4.4: la clave de API que envió el saliente, con el nombre que tenía al enviar; excluyente con <c>SentBy</c> y
    /// <c>SentByChatbot</c>.</summary>
    ApiKeyRefDto? SentByApiKey = null,
    /// <summary>Spec 2026-11-09 D8b: un <c>Failed</c> descartado desde «Programados»; el SPA oculta «Reintentar». Un backend viejo no lo manda.</summary>
    bool RetryDisabled = false,
    /// <summary>Las tarjetas de un <c>Contacts</c> (la persona compartió contactos de su agenda); <c>null</c> en todo otro kind o si el
    /// <c>details</c> guardado no se puede leer.</summary>
    IReadOnlyList<SharedContactDto>? Contacts = null,
    /// <summary>Spec 2026-10-29 §4.4: el agente de IA que escribió el saliente; excluyente con <c>SentBy</c>, <c>SentByChatbot</c> y
    /// <c>SentByApiKey</c>.</summary>
    AgentRefDto? SentByAgent = null);

/// <summary>Spec 2026-10-29 §4.4: el agente de IA autor de un mensaje o que atiende una conversación, con el nombre que hoy tiene; uno
/// borrado firma «Agente IA».</summary>
public sealed record AgentRefDto(Guid Id, string Name);

/// <summary>Spec 2026-10-29 §4.4 (BFF): el bot que atiende o atendió la conversación, para que el chip distinga «Agente IA» de «Chatbot» sin
/// cruzar con otra pantalla. <c>Kind</c> es <c>chatbot</c> o <c>agent</c>. Spec 2026-11-17 §7: <c>DelegatedBy</c> es el chatbot que le
/// pasó la conversación al agente por un bloque del flujo, para que el chip diga «Agente IA · desde el chatbot X»; <c>null</c> si el agente
/// atiende la conexión por su cuenta o el bot es un chatbot.</summary>
public sealed record AutomationBotDto(string Kind, Guid Id, string Name, AutomationDelegatedByDto? DelegatedBy = null);

/// <summary>Spec 2026-11-17 §7: el chatbot que delegó, con «Chatbot» si ya no existe.</summary>
public sealed record AutomationDelegatedByDto(Guid ChatbotId, string Name);

/// <summary>Un contacto que el cliente compartió desde su agenda (<c>messages[].contacts</c> de Meta). BFF: la burbuja del asesor
/// necesita los números y correos para llamar o escribir; antes de esto sólo se veía el nombre, que viaja en <c>text</c>.
/// <c>Phones</c> y <c>Emails</c> viajan siempre, vacíos si no hay: la burbuja no tiene que distinguir ausente de vacío.</summary>
public sealed record SharedContactDto(
    string? Name, string? Organization, IReadOnlyList<SharedContactPhoneDto> Phones, IReadOnlyList<SharedContactEmailDto> Emails);

/// <summary>Un teléfono de la tarjeta. Meta puede mandar <c>phone</c> sin <c>wa_id</c> (el número no tiene WhatsApp) o al revés;
/// uno sin ninguno de los dos no se manda. <c>Type</c> es el de Meta (<c>CELL</c>, <c>HOME</c>, <c>WORK</c>…), tal cual.
/// Spec 2026-11-10, BFF: la tarjeta tiene que saber si el número ya es un cliente (<c>Customer</c>, por la regla de
/// <c>ResolveSharedPhonesAsync</c>: activo y no fusionado) para ofrecer «Escribirle» o «Agregar como contacto», y el formulario de cliente
/// pide el país y el número nacional por separado (<c>Country</c> y <c>NationalNumber</c>; su campo sólo acepta dígitos). Prellenar el
/// <c>waId</c> entero con país <c>CO</c> deja <c>PhoneE164</c> en <c>null</c> y <c>StartConversation</c> falla con
/// <c>422 messaging.customer.unreachable</c>. Los tres son <c>null</c> sin <c>waId</c> o si el número no es válido.</summary>
public sealed record SharedContactPhoneDto(
    string? Phone, string? WaId, string? Type, CustomerRefDto? Customer = null, string? Country = null, string? NationalNumber = null);

/// <summary>Un correo de la tarjeta; <c>Type</c> es el de Meta (<c>HOME</c>, <c>WORK</c>), tal cual.</summary>
public sealed record SharedContactEmailDto(string Email, string? Type);

/// <summary>Spec 2026-10-30 §4.4: la clave de API autora de un mensaje.</summary>
public sealed record ApiKeyRefDto(Guid Id, string Name);

/// <summary>Spec 2026-10-21 D-I3: el chatbot autor de un mensaje, con el nombre que hoy tiene.</summary>
public sealed record ChatbotRefDto(Guid ChatbotId, string Name);

/// <summary>Spec 2026-10-21 D-I2 y §6: lo que el hilo necesita para dibujar un interactivo que mandó el bot. <c>Type</c> es el de
/// Meta (<c>button</c> | <c>list</c> | <c>cta_url</c>) y sólo viaja la pieza de ese tipo; el cuerpo ya es el <c>text</c> del mensaje.</summary>
public sealed record InteractiveDto(string Type, IReadOnlyList<InteractiveButtonDto>? Buttons, InteractiveListDto? List, InteractiveCtaDto? Cta);

public sealed record InteractiveButtonDto(string Id, string Title);

public sealed record InteractiveListDto(string ButtonLabel, IReadOnlyList<InteractiveListSectionDto> Sections);

public sealed record InteractiveListSectionDto(string? Title, IReadOnlyList<InteractiveListRowDto> Rows);

public sealed record InteractiveListRowDto(string Id, string Title, string? Description);

public sealed record InteractiveCtaDto(string DisplayText, string Url);

/// <summary>Spec 2026-10-11 §5.2: con qué plantilla salió un mensaje <c>Template</c>. El texto ya trae las variables
/// sustituidas; esto sólo deja a la burbuja rotularlo («Plantilla · nombre»). Spec 2026-11-13: <c>Header</c> es el encabezado multimedia
/// que mandó la API externa por enlace, para que la burbuja lo muestre; <c>null</c> si no lo hubo.</summary>
public sealed record MessageTemplateRefDto(string Name, string Language, MessageTemplateHeaderDto? Header = null);

/// <summary>Spec 2026-11-13: <c>Type</c> es <c>image</c>, <c>video</c> o <c>document</c>; <c>Link</c> la URL https que se entregó a Meta.</summary>
public sealed record MessageTemplateHeaderDto(string Type, string Link, string? Filename);

public sealed record MessagePageDto(IReadOnlyList<MessageDto> Items, bool HasMore);

/// <summary>Un <c>Message</c> (§8.7) más su conversación, contacto, cliente y conexión (§8.8). BFF: la lista
/// de resultados dibuja de quién es cada mensaje y abre su conversación sin pedir nada aparte; por eso estos
/// cuatro viajan resueltos por página y no como un <c>conversationId</c> pelado que obligaría a una llamada
/// por resultado.</summary>
public sealed record MessageHitDto(
    Guid Id,
    string Direction,
    string Kind,
    string? Text,
    MediaDto? Media,
    LocationDto? Location,
    string Status,
    string? FailureReason,
    DateTimeOffset At,
    MemberRefDto? SentBy,
    Guid? ClientId,
    Guid ConversationId,
    ContactDto Contact,
    CustomerRefDto? Customer,
    string ConnectionName,
    ReplyToDto? ReplyTo,
    MessageEventDto? Event);

public sealed record SearchPageDto(IReadOnlyList<MessageHitDto> Items, bool HasMore);

/// <param name="Range">Spec 2026-10-20 D10: el tramo servido cuando el request trajo un <c>Range</c> que se entendió; <c>null</c> = el
/// archivo entero (200).</param>
public sealed record MediaStreamDto(Stream Content, string ContentType, long Length, string? FileName, MediaRangeDto? Range = null);
