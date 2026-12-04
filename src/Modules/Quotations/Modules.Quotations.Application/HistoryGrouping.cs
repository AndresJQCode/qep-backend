namespace Modules.Quotations.Application;

/// <summary>
/// Une en una entrada los cambios de productos que un mismo guardado dejó como una fila por línea (spec 2026-12-03,
/// cronología agrupada). Las filas de un guardado comparten tipo, miembro e instante exacto: esa es la clave, y no
/// hace falta una ventana de tiempo. Sólo se agrupa el tipo que indica el llamador (<c>Edited</c> en cotizaciones,
/// <c>ItemsChanged</c> en pedidos) y sólo con miembro: una integración sin miembro toma su hora del borrador y no
/// garantiza que dos ediciones distintas no coincidan. Lo demás sale una fila por entrada, como antes.
/// </summary>
internal static class HistoryGrouping
{
    private const string CreatedEventType = "Created";

    /// <summary>Una fila del historial sin el tipo de cada módulo. Una entrada unida lleva el menor de los ids del grupo.</summary>
    internal sealed record Row(Guid Id, string EventType, DateTimeOffset EventAt, Guid? MemberId, string? Details);

    /// <summary>
    /// Devuelve las entradas de la más nueva a la más vieja. Con el mismo instante, <c>Created</c> va de última (D-7).
    /// Agrupa por clave y no por adyacencia, porque las filas de un guardado pueden venir intercaladas con otras.
    /// </summary>
    public static IReadOnlyList<Row> Merge(IEnumerable<Row> rows, string groupableEventType)
    {
        var groups = new List<List<Row>>();
        var byKey = new Dictionary<(Guid MemberId, DateTimeOffset EventAt), List<Row>>();
        foreach (var row in rows)
        {
            if (row.MemberId is not { } memberId || row.EventType != groupableEventType)
            {
                groups.Add([row]);
                continue;
            }

            var key = (memberId, row.EventAt);
            if (!byKey.TryGetValue(key, out var group))
            {
                group = [];
                byKey[key] = group;
                groups.Add(group);
            }

            group.Add(row);
        }

        return groups
            .Select(Collapse)
            .OrderByDescending(entry => entry.EventAt)
            .ThenBy(entry => entry.EventType == CreatedEventType ? 1 : 0)
            .ToArray();
    }

    // Los textos no nulos van en orden ordinal (D-6), unidos con un salto de línea y sin recorte. Un grupo de una
    // sola fila sale igual que estaba.
    private static Row Collapse(List<Row> group)
    {
        if (group.Count == 1)
        {
            return group[0];
        }

        var first = group[0];
        var details = group
            .Select(row => row.Details)
            .Where(text => text is not null)
            .Select(text => text!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return new Row(
            group.Min(row => row.Id),
            first.EventType,
            first.EventAt,
            first.MemberId,
            details.Length == 0 ? null : string.Join('\n', details));
    }
}
