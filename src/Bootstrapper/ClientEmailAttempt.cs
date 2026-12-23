using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;

namespace Bootstrapper;

/// <summary>
/// Lo que comparten los correos con enlace al cliente: intentar el envío y, si falla, registrar sólo qué correo era y el tipo de la excepción.
/// Nunca la dirección, el enlace, el contenido ni el mensaje del proveedor: el mensaje puede traer la dirección y el cuerpo trae el token.
/// </summary>
internal static partial class ClientEmailAttempt
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "{EmailKind} email failed with {ExceptionType}; it is reported as failed.")]
    private static partial void LogSendFailed(ILogger logger, string emailKind, string exceptionType);

    /// <summary><c>false</c> si el canal (o armar el mensaje) falló. Sólo la cancelación del llamador se propaga.</summary>
    public static async Task<bool> TrySendAsync(
        IEmailChannel channel, Func<EmailMessage> render, string emailKind, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            await channel.SendAsync(render(), cancellationToken);
            return true;
        }
        // El timeout del HttpClient del proveedor llega como TaskCanceledException: es un fallo del envío, no una cancelación del
        // cliente. Sólo ésta se propaga.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogSendFailed(logger, emailKind, exception.GetType().Name);
            return false;
        }
    }
}
