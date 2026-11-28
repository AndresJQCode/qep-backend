namespace Modules.Wms.Infrastructure.Messaging;

/// <summary>
/// Spec 2026-11-28 §1: la curva de reintentos del consumidor de inventario. Un evento que falla vuelve tras 5 s, 30 s, 5 min, 15 min,
/// 30 min, 1 h, 2 h, 4 h y 8 h; en el intento 10 se detiene (son unas 16 horas desde la primera falla: alcanza para que alguien
/// arregle una causa pasajera sin que el documento amanezca frenado). Un intento más allá del tope sólo existe si el registro de la
/// detención no se pudo escribir y el reclamo venció: sigue siendo una detención.
/// </summary>
internal static class InventoryRetryCurve
{
    /// <summary>La espera tras la falla del intento 1, 2, 3... El último intento no tiene espera: se detiene.</summary>
    public static readonly IReadOnlyList<TimeSpan> Delays =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1),
        TimeSpan.FromHours(2),
        TimeSpan.FromHours(4),
        TimeSpan.FromHours(8),
    ];

    /// <summary>El intento en el que el mensaje se detiene.</summary>
    public static int MaxAttempts => Delays.Count + 1;

    public static bool ShouldStop(int attempt) => attempt >= MaxAttempts;

    /// <summary>Cuánto espera el mensaje tras fallar en <paramref name="attempt"/>, o <c>null</c> si ya no vuelve solo.</summary>
    public static TimeSpan? DelayAfter(int attempt) => attempt < 1 || ShouldStop(attempt) ? null : Delays[attempt - 1];
}
