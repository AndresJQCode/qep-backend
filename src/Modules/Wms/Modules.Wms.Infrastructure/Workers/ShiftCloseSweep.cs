using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Workers;

/// <summary>
/// Spec 2026-12-01 §5.1 y §5.3 paso 1: el segundo paso de <see cref="OperatorSignalSweeper"/>, sin hosting. Lista sin candados los turnos
/// abiertos que ya llegaron a su cierre (por <c>IX_operator_shifts_due</c>: no recorre bodegas ni horarios) y dice cuándo vence el siguiente.
/// Cada cierre lo aplica <see cref="ShiftCloser"/> en su propio scope y transacción, bajo el candado del operario. Con
/// <see cref="WmsShiftOptions.AutoCloseEnabled"/> apagado (el default) no lista nada ni pide despertar.
/// </summary>
internal sealed class ShiftCloseSweep(IOperatorShiftRepository shifts, WmsShiftOptions options)
{
    public const int BatchSize = 100;

    /// <summary>La espera mínima tras una pasada que dejó turnos vencidos sin cerrar (el cierre lanzó o la revalidación los sacó): siguen
    /// vencidos, y sin este piso el próximo vencimiento sería cero y <c>DoorbellPolling</c> repetiría sin esperar. Es la red de la cola
    /// <c>wms_assignment</c>.</summary>
    public static readonly TimeSpan RetryPause = TimeSpan.FromSeconds(15);

    public bool Enabled => options.AutoCloseEnabled;

    public Task<IReadOnlyList<DueOperatorShift>> ListDueAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        Enabled ? shifts.ListDueAsync(now, BatchSize, cancellationToken) : Task.FromResult<IReadOnlyList<DueOperatorShift>>([]);

    /// <summary>Cuánto falta para el siguiente cierre (cero si ya venció); <c>null</c> si no hay turnos abiertos o el cierre está apagado.</summary>
    public async Task<TimeSpan?> NextDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!Enabled)
        {
            return null;
        }

        var due = await shifts.NextDueAsync(cancellationToken);
        return due is { } next ? (next > now ? next - now : TimeSpan.Zero) : null;
    }

    /// <summary>El próximo vencimiento con el piso de <see cref="RetryPause"/> si la pasada dejó algo vencido sin cerrar
    /// (<paramref name="stuck"/>); si no, el vencimiento tal cual.</summary>
    public static TimeSpan? Pace(TimeSpan? next, bool stuck) =>
        !stuck ? next : next is { } known && known > RetryPause ? known : RetryPause;
}
