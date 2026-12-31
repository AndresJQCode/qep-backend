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
