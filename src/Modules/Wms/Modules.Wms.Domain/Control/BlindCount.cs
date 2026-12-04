using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Domain.Control;

/// <summary>La parte de la diferencia de un conteo que le toca a un estado del bin.</summary>
public sealed record BlindCountShare(StockStatus Status, decimal Delta);

/// <summary>
/// Qué ve un conteo ciego y cómo se reparte lo que encuentra (riesgo T8 #3, opción A del owner, 2026-12-04).
/// <para>En el muelle conviven, en el mismo bin, variante y lote, lo cruzado (<c>Available</c>, T8 D-2) y el sobrante de la misma recepción
/// (<c>Received</c>). El operario cuenta todo lo físico sin saber el estado, así que un conteo de cualquiera de las dos claves las cuenta a las dos:
/// lo esperado es la suma de sus saldos. Fuera del muelle no hay <c>Received</c> (lo recoge el <c>Putaway</c>) y la suma no cambia nada. Los otros
/// estados (cuarentena, dañado, bloqueado, en tránsito) se cuentan solos, como siempre.</para>
/// <para><b>La regla de reparto</b>, si cuentas menos de lo esperado: el faltante sale primero de la clave que el conteo verifica (su línea: en el
/// faltante de un <c>CrossDock</c>, lo <c>Available</c>, que es lo que esperaba encontrar), hasta su saldo, y lo que sobre sale de la otra. Así un
/// faltante de lo cruzado no se come el sobrante que espera su <c>Putaway</c>, y el de un <c>Putaway</c> (<c>Received</c>) no toca lo cruzado mientras
/// alcance. Si cuentas más, el sobrante va a <c>Received</c>: es mercancía que llegó al muelle y nadie almacenó. Lo que ningún saldo alcanza a absorber
/// (un saldo negativo que dejó el ledger) se queda en la clave verificada, para no perder diferencia.</para>
/// <para>La usan quien propone el ajuste (<c>CountVerificationHook</c>) y quien lo revisa antes de contabilizar (<c>CountVarianceFreshness</c>): las dos
/// tienen que mirar los mismos estados, o un ajuste recién propuesto saldría viejo.</para>
/// </summary>
public static class BlindCount
{
    /// <summary>Los estados que un conteo de <paramref name="status"/> ve juntos en el bin, empezando por el que verifica.</summary>
    public static IReadOnlyList<StockStatus> StatusesCountedWith(StockStatus status) => status switch
    {
        StockStatus.Available => [StockStatus.Available, StockStatus.Received],
        StockStatus.Received => [StockStatus.Received, StockStatus.Available],
        _ => [status],
    };

    /// <summary>Reparte <paramref name="delta"/> (contado − esperado) entre los estados que se contaron, con su saldo en
    /// <paramref name="onHand"/> (un estado que falta vale cero). Devuelve sólo las partes distintas de cero, en el orden del enum.</summary>
    public static IReadOnlyList<BlindCountShare> Split(
        StockStatus verified, IReadOnlyDictionary<StockStatus, decimal> onHand, decimal delta)
    {
        ArgumentNullException.ThrowIfNull(onHand);
        var statuses = StatusesCountedWith(verified);
        var shares = new Dictionary<StockStatus, decimal>();
        if (delta > 0m)
        {
            shares[statuses.Contains(StockStatus.Received) ? StockStatus.Received : verified] = delta;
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
