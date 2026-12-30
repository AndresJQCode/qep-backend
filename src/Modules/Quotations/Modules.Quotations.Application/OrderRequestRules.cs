namespace Modules.Quotations.Application;

/// <summary>Las reglas del cuerpo de un pedido que comparten sus validadores (tarjeta 947).</summary>
internal static class OrderRequestRules
{
    public const string EmptyLineMessage = "Una línea del pedido viene vacía.";

    public const string EmptyGiftMessage = "Un regalo del pedido viene vacío.";

    /// <summary>Si una variante se repite. Los nulos no cuentan: los rechaza NotNull en su posición.</summary>
    public static bool HasRepeatedVariant(IEnumerable<OrderItemAddition> lines)
    {
        var seen = new HashSet<Guid>();
        return lines.Where(line => line is not null).Any(line => !seen.Add(line.VariantId));
    }
}
