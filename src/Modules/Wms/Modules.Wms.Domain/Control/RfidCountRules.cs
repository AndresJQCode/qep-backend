using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Domain.Control;

/// <summary>Lo que se sabe de un producto al contar una estantería: cuántas etiquetas RFID distintas se leyeron, si tiene alguna
/// registrada en la empresa, la cantidad escrita a mano y sus saldos con existencias bajo la estantería.</summary>
public sealed record RfidCountFacts(
    Guid VariantId, int TagsRead, bool HasTags, bool IsSerial, decimal? ManualQty, IReadOnlyList<StockOnHand> Balances);

/// <summary><see cref="AdjustableKey"/> es la única clave sobre la que se puede proponer un ajuste; nula si no se propone.</summary>
public sealed record RfidCountResult(
    Guid VariantId,
    int TagsRead,
    decimal? ManualQty,
    decimal CountedQty,
    decimal ExpectedQty,
    RfidCountStatus Status,
    StockKey? AdjustableKey);

public static class RfidCountRules
{
    /// <summary>La cantidad escrita reemplaza a lo leído; cada etiqueta RFID vale 1 unidad. Sólo hay clave ajustable cuando no cuadra y
    /// todo lo del producto es una sola fila de saldo suelta: un ajuste es de un dueño, un slot, un lote y un estado, y no conoce
    /// placas. Un saldo negativo (lo deja el inventario básico) tampoco: una novedad no admite cantidades negativas.</summary>
    public static RfidCountResult Evaluate(RfidCountFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var expected = facts.Balances.Sum(balance => balance.OnHand);
        var counted = facts.ManualQty ?? facts.TagsRead;
        var status = StatusOf(facts, counted, expected);
        StockKey? adjustable = status == RfidCountStatus.Differs
            && facts.Balances is [{ OnHand: >= 0m, Key.HandlingUnitId: null } only]
            ? only.Key
            : null;
        return new RfidCountResult(facts.VariantId, facts.TagsRead, facts.ManualQty, counted, expected, status, adjustable);
    }

    /// <summary>Las claves de saldo que hay que contar a ciegas cuando un producto no cuadra y la diferencia no cabe en una sola clave
    /// (tarjeta 976): una por dueño, ubicación, lote y estado, en orden de <see cref="StockKeyComparer"/>. Se dejan fuera las
    /// ubicaciones donde el producto está en placa (un <c>Count</c> sólo compara lo suelto) y las claves con suma negativa (una novedad
    /// no admite un esperado negativo). En un muelle de recepción, <c>Available</c> y <c>Received</c> son una sola clave
    /// (<see cref="BlindCount.CountKeyStatus"/>). Vacío si el producto cuadra o tiene clave ajustable.</summary>
    /// <param name="balances">Los saldos del producto bajo la estantería.</param>
    /// <param name="isReceiving">Si una ubicación es el muelle de recepción de su bodega.</param>
    public static IReadOnlyList<StockKey> SlotsToCount(
        RfidCountResult result, IReadOnlyList<StockOnHand> balances, Func<Guid, bool> isReceiving)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(balances);
        ArgumentNullException.ThrowIfNull(isReceiving);
        if (result is not { Status: RfidCountStatus.Differs, AdjustableKey: null })
        {
            return [];
        }

        var onHandlingUnit = balances
            .Where(balance => balance.Key.HandlingUnitId is not null)
            .Select(balance => balance.Key.LocationId)
            .ToHashSet();

        return
        [
            .. balances
                .Where(balance => !onHandlingUnit.Contains(balance.Key.LocationId))
                .GroupBy(balance => balance.Key with
                {
                    Status = BlindCount.CountKeyStatus(balance.Key.Status, isReceiving(balance.Key.LocationId)),
                })
                .Where(group => group.Sum(balance => balance.OnHand) >= 0m)
                .Select(group => group.Key with { Status = group.Min(balance => balance.Key.Status) })
                .Order(StockKeyComparer.Instance),
        ];
    }

    /// <summary>A cuáles de las claves sin <c>Count</c> abierto pedirles conteo cuando no caben todas (tarjeta 991): primero las que
    /// nunca se pidieron y después las de último <c>Count</c> más viejo, con desempate por <see cref="StockKeyComparer"/>. Lo elegido
    /// pasa al final de la fila en cuanto se pide, así que envíos sucesivos llegan a todas.
    /// <para>Una clave sin lote cuenta como pedida si hubo un <c>Count</c> suyo con cualquier lote, porque al cerrar la línea guarda el
    /// lote escaneado. En un muelle de recepción <c>Available</c> y <c>Received</c> comparten historia.</para></summary>
    /// <param name="isReceiving">Si una ubicación es el muelle de recepción de su bodega.</param>
    public static IReadOnlySet<StockKey> NextToCount(
        IReadOnlyList<StockKey> keys, IReadOnlyList<AskedCount> history, Func<Guid, bool> isReceiving, int max)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(isReceiving);

        StockKey AnyLot(StockKey key) =>
            key with { LotId = null, Status = BlindCount.CountKeyStatus(key.Status, isReceiving(key.LocationId)) };
        var asked = history.ToLookup(item => AnyLot(item.Key));
        DateTimeOffset? LastAsked(StockKey key) => asked[AnyLot(key)]
            .Where(item => key.LotId is null || item.Key.LotId == key.LotId)
            .Max(item => (DateTimeOffset?)item.LastAskedAt);

        // Nulo ordena primero: lo que nunca se pidió.
        return keys.OrderBy(LastAsked).ThenBy(key => key, StockKeyComparer.Instance).Take(max).ToHashSet();
    }

    // El orden importa: por serie gana a todo, y «no debería estar aquí» a «sin etiquetar».
    private static RfidCountStatus StatusOf(RfidCountFacts facts, decimal counted, decimal expected)
    {
        if (facts.IsSerial)
        {
            return RfidCountStatus.SerialTracked;
        }

        if (facts.Balances.Count == 0)
        {
            return facts.TagsRead > 0 || facts.ManualQty > 0 ? RfidCountStatus.Unexpected : RfidCountStatus.Matches;
        }

        if (facts.ManualQty is null && !facts.HasTags)
        {
            return RfidCountStatus.Untagged;
        }

        return counted == expected ? RfidCountStatus.Matches : RfidCountStatus.Differs;
    }
}
