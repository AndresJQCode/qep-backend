namespace Modules.Automations.Domain.Engine;

/// <summary>
/// Lo que hace avanzar una corrida (spec 2026-10-21 §4.3): el arranque, un mensaje del cliente o el resultado de un efecto externo que el
/// motor pidió (<see cref="Effect.CallHttp"/>, <see cref="Effect.CheckBusinessHours"/>). Un resultado trae el <c>NodeId</c> del bloque que
/// lo pidió para que el motor descarte uno que ya no corresponde.
/// </summary>
public abstract record EngineInput
{
    private EngineInput()
    {
    }

    public sealed record Start : EngineInput;

    /// <summary><see cref="Kind"/> es uno de <c>Text | Interactive | Image | Document | Video | Audio | Unsupported</c> (los kinds que
    /// encola <c>automation_inbox</c>, §5.1); <see cref="ReplyId"/> es el id del botón o de la fila que el cliente tocó.
    /// <see cref="ReplyToMessageId"/> (final review F1 de la spec 2026-10-26): el mensaje de QEP que cita el entrante —el del botón tocado—,
    /// o <c>null</c> si no cita ninguno o Mensajería no lo encontró. <see cref="MessageId"/> (spec 2026-10-25 D-E9, plan D-P3) es el
    /// mensaje entrante, para que el registro del paso que lo consumió lo cite.</summary>
    public sealed record CustomerMessage(string Kind, string? Text, string? ReplyId, AttachmentInput? Attachment, Guid? ReplyToMessageId = null,
        Guid? MessageId = null)
        : EngineInput;

    /// <summary><see cref="Mapped"/> son las variables que escribe el mapeo del bloque (D-H4); el motor sólo las mezcla si <see cref="Ok"/>.
    /// <see cref="Outcome"/> y <see cref="ConnectionName"/> (spec 2026-10-24 §4.2) el motor no los lee, como tampoco <see cref="Status"/> ni
    /// <see cref="ErrorCode"/>: viajan para que el bucle de efectos explique un traspaso que vino de este resultado.</summary>
    public sealed record HttpResult(
        string NodeId, bool Ok, int? Status, RunVariables Mapped, string? ErrorCode, string? Outcome = null, string? ConnectionName = null)
        : EngineInput;

    public sealed record BusinessHours(string NodeId, bool IsOpen) : EngineInput;

    /// <summary>Spec 2026-11-19 (chatbot CRM action): the answer to <see cref="Effect.CrmAction"/>. <see cref="Code"/> is one of
    /// <c>CrmResultCodes</c>; the engine stores it in <c>{saveTo}.result</c> and leaves by the output it maps to.</summary>
    public sealed record CrmResult(string NodeId, string Code) : EngineInput;

    /// <summary>Spec 2026-10-26 D-2 y D-7: la respuesta a <see cref="Effect.CheckDataConsent"/>. <see cref="Accepted"/> dice si el cliente
    /// tiene hoy una aceptación vigente; <see cref="CanRecord"/> es <c>false</c> si no hay cliente al que registrarle la respuesta.</summary>
    public sealed record DataConsent(string NodeId, bool Accepted, bool CanRecord = true) : EngineInput;

    /// <summary>Spec 2026-11-17 (agente IA en chatbots) §6.3 y D-B4: el agente devolvió la conversación. <see cref="Output"/> es una de las
    /// cinco salidas del bloque, o <c>null</c> si volvió sin salida (ventana cerrada, contacto bloqueado: §6.4). <see cref="Reason"/> es el
    /// motivo cerrado de §6.3; <see cref="Summary"/> y <see cref="QuotationNumber"/>, lo que el motor guarda en <c>{saveTo}</c>.
    /// <see cref="AssignToMemberId"/> (D-B13) es la asesora del borrador de cotización, a quien va la conversación si <c>human</c> no está
    /// conectada. <see cref="DelegationId"/> no lo lee el motor: viaja para que el registro de la unidad lo cite.</summary>
    public sealed record AgentResult(
        string NodeId, Guid? DelegationId, string? Output, string? Reason, string? Summary = null, string? QuotationNumber = null,
        Guid? AssignToMemberId = null)
        : EngineInput;
}

/// <summary>El adjunto de un <see cref="EngineInput.CustomerMessage"/>; <see cref="Stored"/> dice si Messaging ya lo tiene guardado.
/// <see cref="Url"/> es el enlace firmado por 15 min (D-M8) que el procesador arma antes del paso cuando la corrida espera en un Pedir
/// adjunto y el archivo ya está en R2: va dentro de la entrada y no se completa después porque el mismo recorrido puede seguir hasta un
/// bloque que lee <c>{saveTo.url}</c>.</summary>
public sealed record AttachmentInput(Guid MessageId, string? FileName, string MimeType, bool Stored, string? Url = null);

/// <summary>Los <see cref="EngineInput.CustomerMessage.Kind"/> que encola <c>automation_inbox</c> (§5.1): los nombres del
/// <c>MessageKind</c> de Messaging, que Automations no referencia.</summary>
public static class CustomerMessageKinds
{
    public const string Text = "Text";
    public const string Interactive = "Interactive";
    public const string Image = "Image";
    public const string Document = "Document";
    public const string Video = "Video";
    public const string Audio = "Audio";
    public const string Unsupported = "Unsupported";
    public const string Sticker = "Sticker";

    /// <summary>La reacción con emoji (<c>Text</c> trae el emoji); la que quita la reacción no se encola.</summary>
    public const string Reaction = "Reaction";
}
