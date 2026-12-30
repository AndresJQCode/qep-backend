using Microsoft.Extensions.Logging;
using Modules.Quotations.Infrastructure.Persistence;

namespace Modules.Quotations.Infrastructure.Messaging;

/// <summary>
/// Spec 917 (CA-5): la política de reintento de los procesadores de Quotations: la curva, desde qué intento una falla es un
/// <c>Error</c> y los avisos de un mensaje del outbox que falla.
/// </summary>
internal static partial class QuotationsRetryPolicy
{
    /// <summary>Desde qué intento una falla se loguea en Error: el primero que deja la espera de 5 minutos por delante.</summary>
    internal const int ErrorAfterAttempts = 3;

    internal static readonly IReadOnlyList<TimeSpan> Delays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    internal static LogLevel LevelFor(int attempt) => attempt >= ErrorAfterAttempts ? LogLevel.Error : LogLevel.Warning;

    /// <summary>El aviso de un mensaje del outbox que falló. Sin intento (<c>null</c>) falló el reclamo mismo: no se contó nada y
    /// el mensaje vuelve en el tick siguiente.</summary>
    /// <param name="consequence">Lo que queda sin hacer mientras el mensaje falle, en inglés y sin punto final.</param>
    internal static void LogOutboxFailure(
        ILogger logger, Exception exception, QuotationsOutboxMessage record, int? attempts, string consequence)
    {
        if (attempts is not { } attempt)
        {
            LogClaimFailed(logger, exception, record.Id);
            return;
        }

        var level = LevelFor(attempt);
        LogMessageFailed(logger, level, exception, record.Id, record.EventName, attempt, consequence);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Quotations could not claim outbox message {MessageId}; it is retried on the next tick.")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception, Guid messageId);

    [LoggerMessage(Message = "Quotations failed to handle outbox message {MessageId} ({EventName}) on attempt {Attempt}; it is retried. While it fails, {Consequence}.")]
    private static partial void LogMessageFailed(
        ILogger logger, LogLevel level, Exception exception, Guid messageId, string eventName, int attempt, string consequence);
}
