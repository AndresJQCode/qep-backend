using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Domain.Control;

/// <summary>La parte de la diferencia de un conteo que le toca a un estado del bin.</summary>
public sealed record BlindCountShare(StockStatus Status, decimal Delta);

/// <summary>
/// Qué ve un conteo ciego y cómo se reparte lo que encuentra (riesgo T8 #3, opción A del owner, 2026-12-04).
/// <para>Sólo aplica en el <b>muelle de recepción</b> (<c>receiving_dock_id</c> o rol <c>Receiving</c>, <c>Warehouse.IsReceiving</c>): ahí conviven,
/// en el mismo bin, variante y lote, lo cruzado (<c>Available</c>, T8 D-2) y el sobrante de la misma recepción (<c>Received</c>). El operario cuenta
/// todo lo físico sin saber el estado, así que un conteo de cualquiera de las dos claves las cuenta a las dos: lo esperado es la suma de sus saldos.
/// Fuera del muelle, y para los otros estados (cuarentena, dañado, bloqueado, en tránsito), el conteo ve sólo su clave, como siempre: un sobrante en
/// un bin de almacenamiento se queda en su clave (revisión G1), porque mandarlo a <c>Received</c> lo dejaría sin pickear y sin <c>Putaway</c>.</para>
/// <para><b>La regla de reparto</b> en el muelle, si cuentas menos de lo esperado: el faltante sale primero de la clave que el conteo verifica (su
/// línea: en el faltante de un <c>CrossDock</c>, lo <c>Available</c>, que es lo que esperaba encontrar), hasta su saldo, y lo que sobre sale de la
/// otra. Así un faltante de lo cruzado no se come el sobrante que espera su <c>Putaway</c>, y el de un <c>Putaway</c> (<c>Received</c>) no toca lo
/// cruzado mientras alcance. Si cuentas más, el sobrante va a <c>Received</c>: es mercancía que llegó al muelle y nadie almacenó. Lo que ningún
/// saldo alcanza a absorber (un saldo negativo que dejó el ledger) se queda en la clave verificada, para no perder diferencia.</para>
/// <para>Como el muelle cuenta el bin entero, también tiene <b>un solo <c>Count</c> abierto por bin</b> (revisión M2): el <c>count-key</c> y la
/// búsqueda del conteo abierto usan <see cref="CountKeyStatus"/>, y un faltante de lo cruzado y un <c>QtyMismatch</c> del sobrante enlazan el mismo.</para>
/// <para>La usan quien propone el ajuste (<c>CountVerificationHook</c>), quien lo revisa antes de contabilizar (<c>CountVarianceFreshness</c>) y
/// quien enlaza la novedad a su conteo (<c>TaskIncidentRecorder</c>): las tres tienen que mirar los mismos estados, o un ajuste recién propuesto
/// saldría viejo.</para>
/// </summary>
public static class BlindCount
{
    /// <summary>Los estados que un conteo de <paramref name="status"/> ve juntos en el bin, empezando por el que verifica.</summary>
    public static IReadOnlyList<StockStatus> StatusesCountedWith(StockStatus status, bool atReceivingDock) => (status, atReceivingDock) switch
    {
        (StockStatus.Available, true) => [StockStatus.Available, StockStatus.Received],
        (StockStatus.Received, true) => [StockStatus.Received, StockStatus.Available],
        _ => [status],
    };

    /// <summary>El estado con que se arma el <c>count-key</c> y se busca el <c>Count</c> abierto: en el muelle, <c>Available</c> y
    /// <c>Received</c> son una sola clave (<c>Available</c>); fuera, cada estado es el suyo.</summary>
    public static StockStatus CountKeyStatus(StockStatus status, bool atReceivingDock) =>
        StatusesCountedWith(status, atReceivingDock).Count > 1 ? StockStatus.Available : status;

    /// <summary>Reparte <paramref name="delta"/> (contado − esperado) entre los estados que se contaron, con su saldo en
    /// <paramref name="onHand"/> (un estado que falta vale cero). Devuelve sólo las partes distintas de cero, en el orden del enum.</summary>
    public static IReadOnlyList<BlindCountShare> Split(
        StockStatus verified, bool atReceivingDock, IReadOnlyDictionary<StockStatus, decimal> onHand, decimal delta)
    {
        ArgumentNullException.ThrowIfNull(onHand);
        var statuses = StatusesCountedWith(verified, atReceivingDock);
        var shares = new Dictionary<StockStatus, decimal>();
        if (delta > 0m)
        {
            // Sólo en el muelle (donde se cuentan los dos) el sobrante va a Received; fuera se queda en la clave verificada.
            shares[statuses.Count > 1 ? StockStatus.Received : verified] = delta;
        }
        else if (delta < 0m)
        {
            var missing = -delta;
            foreach (var status in statuses)
            {
                var taken = Math.Min(missing, Math.Max(0m, onHand.GetValueOrDefault(status)));
                if (taken > 0m)
                {
                    shares[status] = -taken;
                    missing -= taken;
                }
            }

            if (missing > 0m)
            {
                shares[verified] = shares.GetValueOrDefault(verified) - missing;
            }
        }

        return [.. shares.OrderBy(pair => pair.Key).Select(pair => new BlindCountShare(pair.Key, pair.Value))];
    }
}
