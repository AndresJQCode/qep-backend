using System.Text.Json;

namespace Modules.Messaging.Application;

/// <summary>
/// Tarjeta as2US1vM (spec 2026-12-03): los textos que Soporte manda solo por el hilo, con un miembro de autor. No son plantilla, así que
/// el reporte no los puede reconocer por <c>message_templates</c>: el mensaje guarda su tipo en <c>details</c>
/// (<see cref="OutboundAutomaticJson"/>) y <c>MessagingReportSource.AutomaticOutbound</c> lo lee. Mensajería no ve los tipos de Soporte:
/// el adaptador de Bootstrapper traduce el propósito del envío a este enum.
/// </summary>
public enum OutboundAutomaticKind
{
    /// <summary>El texto de apertura del ticket con el PIN (<c>SupportOpeningSender</c>).</summary>
    SupportOpening,

    /// <summary>El mensaje que pide el comentario después de tocar la encuesta (<c>SupportSurveyAnswers</c>).</summary>
    SupportSurveyPrompt,
}

/// <summary>
/// El <c>details</c> de un texto automático: <c>{ "automatic": "&lt;nombre del enum&gt;" }</c>. Es la única forma de escribirlo; el reporte
/// lee la clave <c>automatic</c> por nombre en SQL crudo. Un <c>UPDATE</c> que reescriba el <c>details</c> de un saliente de texto borra la
/// marca sin error (R-1).
/// </summary>
public static class OutboundAutomaticJson
{
    public const string Key = "automatic";

    public static string? Serialize(OutboundAutomaticKind? kind) =>
        kind is { } value ? JsonSerializer.Serialize(new Dictionary<string, string> { [Key] = value.ToString() }) : null;
}
