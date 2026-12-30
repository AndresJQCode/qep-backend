using FluentValidation;

namespace Modules.Quotations.Application;

/// <summary>Las reglas del cuerpo de un pedido que comparten sus validadores (tarjeta 947).</summary>
internal static class OrderRequestRules
{
    public const string EmptyLineMessage = "Una línea del pedido viene vacía.";

    public const string EmptyGiftMessage = "Un regalo del pedido viene vacío.";

    public const string EmptyProofMessage = "Un comprobante viene vacío.";

    public const string EmptyWithholdingPercentageMessage = "Un porcentaje de retención viene vacío.";

    /// <summary>Si una variante se repite. Los nulos no cuentan: los rechaza NotNull en su posición.</summary>
    public static bool HasRepeatedVariant(IEnumerable<OrderItemAddition> lines) =>
        HasDuplicates(lines.Where(line => line is not null).Select(line => line.VariantId));

    public static bool HasDuplicates<TValue>(IEnumerable<TValue> values)
    {
        var seen = new HashSet<TValue>();
        return values.Any(value => !seen.Add(value));
    }

    /// <summary>PostgreSQL no guarda el NUL en un texto: un texto con uno salía 500.</summary>
    public static bool IsStorableText(string? text) => text is null || !text.Contains('\0', StringComparison.Ordinal);

    public static IRuleBuilderOptions<T, string?> IsStorableNote<T>(this IRuleBuilder<T, string?> rule) =>
        rule
            .Must(IsStorableText)
            .WithMessage("La nota tiene un carácter no permitido.");
}
