namespace Modules.Notifications.Infrastructure.Messaging;

/// <summary>
/// Clasifica el fallo de un envío de correo (spec 2026-12-11): transitorio se reintenta con la curva del lease, permanente
/// cierra el mensaje como fallido. Se apoya en lo que <c>InfobipEmailChannel</c> ya lanza: <c>EnsureSuccessStatusCode</c>
/// da un <see cref="HttpRequestException"/> con <c>StatusCode</c>, y el timeout del HttpClient un
/// <see cref="TaskCanceledException"/>. Mismo estilo que <c>FcmErrorMapper</c>.
/// </summary>
internal static class EmailSendFailures
{
    /// <summary>Transitorio: timeout del HttpClient, red sin respuesta, 408, 429 o 5xx. Todo lo demás es permanente.</summary>
    internal static bool IsTransient(Exception exception) => exception switch
    {
        // El apagado ya lo filtró quien llama, así que una cancelación que llega acá es el timeout.
        OperationCanceledException => true,
        // DNS, conexión rechazada o cortada.
        HttpRequestException { StatusCode: null } => true,
        HttpRequestException { StatusCode: { } status } => (int)status is 408 or 429 or >= 500,
        _ => false,
    };
}
