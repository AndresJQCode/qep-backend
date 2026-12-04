using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Domain.Outbound;

/// <summary>Una parte de lo recibido que se puede cruzar: la variante, su lote (con su vencimiento) y cuánto.</summary>
public sealed record CrossDockPart(Guid VariantId, Guid? LotId, DateOnly? ExpirationDate, decimal Quantity);

/// <summary>Lo que el perfil de la variante manda en el reparto: su seguimiento y los decimales que admite su unidad base.</summary>
public sealed record CrossDockVariantRules(TrackingPolicy Tracking, int Precision);

/// <summary>Una línea corta de un pedido de salida y cuánto le falta.</summary>
public sealed record CrossDockOrderLine(Guid LineId, int Position, Guid VariantId, decimal QuantityShort);

/// <summary>Un pedido de salida corto, con lo que su orden necesita.</summary>
public sealed record CrossDockOrder(
    Guid OutboundOrderId, DateTimeOffset? DueAt, DateTimeOffset ReleasedAt, IReadOnlyList<CrossDockOrderLine> Lines);

/// <summary>Lo que una parte le da a una línea. <c>PartIndex</c> es su posición en las partes de entrada.</summary>
public sealed record CrossDockSlice(int PartIndex, Guid OutboundOrderId, Guid LineId, Guid VariantId, Guid? LotId, decimal Quantity);

/// <summary><c>Remaining</c> es lo que sobra de cada parte, por posición: eso va a <c>Putaway</c>.</summary>
public sealed record CrossDockPlan(IReadOnlyList<CrossDockSlice> Slices, IReadOnlyList<decimal> Remaining);

/// <summary>
/// El reparto de lo recibido entre los pedidos de salida cortos (spec T8 §5.2), puro. Por cada parte, en orden: los pedidos por vencimiento (sin
/// fecha al final), liberación e id (D-5) y, dentro de cada uno, sus líneas por posición. Sólo se cruza lo que el alocador apartaría (D-9): una
/// serie nunca; una variante de lotes sólo con lote y una sin lotes sólo sin lote; un lote vencido antes de <c>today</c> (la fecha de la empresa,
/// no UTC) no. La cantidad se trunca a los decimales de la variante: el ledger rechazaría una más fina y con ella la recepción entera.
/// <para><paramref name="splitBudget"/> es cuántas partes pueden quedar partidas (una parte cruzada a medias entra al ledger en dos
/// movimientos, <c>Available</c> y el resto en su estado). Con el cupo agotado, la parte que quedaría partida no se cruza y no le quita nada a
/// las líneas: así la recepción nunca pasa del tope de <see cref="LedgerBatch.MaxEntries"/> por encender el cruce.</para>
/// </summary>
public static class CrossDockPlanner
{
    public static CrossDockPlan Plan(
        IReadOnlyList<CrossDockPart> parts,
        IReadOnlyCollection<CrossDockOrder> orders,
        IReadOnlyDictionary<Guid, CrossDockVariantRules> rules,
        DateOnly today,
        int splitBudget = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(orders);
        ArgumentNullException.ThrowIfNull(rules);

        var lines = orders
            .OrderBy(order => order.DueAt is null)
            .ThenBy(order => order.DueAt)
            .ThenBy(order => order.ReleasedAt)
            .ThenBy(order => order.OutboundOrderId)
            .SelectMany(order => order.Lines.OrderBy(line => line.Position).Select(line => (order.OutboundOrderId, Line: line)))
            .ToList();
        var missing = lines.ToDictionary(entry => entry.Line.LineId, entry => entry.Line.QuantityShort);

        var slices = new List<CrossDockSlice>();
        var remaining = parts.Select(part => part.Quantity).ToArray();
        for (var index = 0; index < parts.Count; index++)
        {
            var part = parts[index];
            var rule = rules[part.VariantId];
            if (!IsAllocatable(part, rule.Tracking, today))
            {
                continue;
            }

            // Se arma la porción de la parte aparte: si queda partida sin cupo, se descarta entera sin tocar lo que falta.
            var partSlices = new List<CrossDockSlice>();
            var left = remaining[index];
            foreach (var (outboundOrderId, line) in lines.Where(entry => entry.Line.VariantId == part.VariantId))
            {
                var quantity = decimal.Round(Math.Min(left, missing[line.LineId]), rule.Precision, MidpointRounding.ToZero);
                if (quantity <= 0m)
                {
                    continue;
                }

                partSlices.Add(new CrossDockSlice(index, outboundOrderId, line.LineId, part.VariantId, part.LotId, quantity));
                left -= quantity;
            }

            if (partSlices.Count == 0)
            {
                continue;
            }

            if (left > 0m)
            {
                if (splitBudget <= 0)
                {
                    continue;
                }

                splitBudget--;
            }

            foreach (var slice in partSlices)
            {
                missing[slice.LineId] -= slice.Quantity;
            }

            slices.AddRange(partSlices);
            remaining[index] = left;
        }

        return new CrossDockPlan(slices, remaining);
    }

    private static bool IsAllocatable(CrossDockPart part, TrackingPolicy tracking, DateOnly today) =>
        (part.ExpirationDate is null || part.ExpirationDate >= today)
        && tracking switch
        {
            TrackingPolicy.Serial => false,
            TrackingPolicy.Lot => part.LotId is not null,
            _ => part.LotId is null,
        };
}
