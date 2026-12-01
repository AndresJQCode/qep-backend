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
}
