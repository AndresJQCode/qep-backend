using FluentValidation;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Las reglas de validador de lo que entra en una columna del documento (tarjeta 753). El dominio vuelve a comprobarlo y da
/// el código; el validador da el campo que pinta el formulario.
/// </summary>
internal static class DocumentAmountRules
{
    public static IRuleBuilderOptions<T, decimal> IsLineQuantity<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.IsPositiveUpTo(DocumentAmountLimits.MaxQuantity);

    public static IRuleBuilderOptions<T, decimal> IsPaymentProofAmount<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.IsPositiveUpTo(DocumentAmountLimits.MaxAmount);

    private static IRuleBuilderOptions<T, decimal> IsPositiveUpTo<T>(this IRuleBuilder<T, decimal> rule, decimal maximum) =>
        rule.GreaterThan(0m).LessThanOrEqualTo(maximum);
}
