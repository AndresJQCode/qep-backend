using Microsoft.Extensions.Logging;

namespace Modules.Messaging.Application;

/// <summary>Spec 2026-12-11 §2: el aviso a la bandeja después del commit, compartido por tomar, transferir, liberar, marcar leída/no leída,
/// resolver y reabrir. Best effort: nunca lanza (salvo cancelación) porque el cambio ya quedó guardado y un <c>pg_notify</c> caído no debe
/// volverlo un 500; el fallo queda en el log. Se manda con <see cref="CancellationToken.None"/>: el cambio ya es de la base y el aviso no
/// depende de que el cliente siga esperando (igual que el de los mensajes programados).</summary>
public sealed partial class ConversationChangeNotice(IMessagingNotifier notifier, ILogger<ConversationChangeNotice> logger)
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The inbox notice for conversation {ConversationId} failed; the change is saved anyway.")]
    private static partial void LogNotifyFailed(ILogger logger, Guid conversationId, Exception exception);

    public async Task NotifyAsync(Guid tenantId, Guid conversationId)
    {
        try
        {
            await notifier.ConversationChangedAsync(tenantId, conversationId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogNotifyFailed(logger, conversationId, exception);
        }
    }
}
