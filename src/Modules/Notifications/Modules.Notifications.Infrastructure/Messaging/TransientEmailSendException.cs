namespace Modules.Notifications.Infrastructure.Messaging;

/// <summary>
/// Señal interna de «reintentar este mensaje» (spec 2026-12-11, D-2): un fallo transitorio del envío en un intento que no
/// es el último. Sube por <c>DeliverAsync</c> y <c>ProcessAsync</c> antes del guardado, así que no deja notificación ni
/// <c>processed_at</c>, y el reclamo queda vivo hasta que vence su lease. La excepción original viaja como
/// <see cref="Exception.InnerException"/>.
/// </summary>
internal sealed class TransientEmailSendException(int attempt, Exception inner)
    : Exception($"Transient email send failure on attempt {attempt}: {inner.Message}", inner)
{
    /// <summary>El intento que falló, para el log.</summary>
    public int Attempt { get; } = attempt;
}
