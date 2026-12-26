using FluentValidation;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// La regla de <c>kind</c> en el alta y su vista previa (spec 2026-12-24, 756): por <c>/quotations</c> sólo se crean las
/// <c>Standard</c>. Una cotización de proyecto se crea desde Proyectos; el guardado no recibe el tipo, porque no cambia.
/// Por nombre y no con <c>Enum.TryParse</c>, que aceptaría «1».
/// </summary>
internal static class QuotationKindRules
{
    public static IRuleBuilderOptions<T, string?> IsStandardQuotationKind<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(kind => kind is null || Is(kind, QuotationKind.Standard))
            .WithMessage((_, kind) => Is(kind, QuotationKind.Project)
                ? "Las cotizaciones de proyecto se crean desde Proyectos."
                : "El tipo de cotización debe ser Standard.");

    private static bool Is(string? kind, QuotationKind expected) =>
        string.Equals(kind, expected.ToString(), StringComparison.OrdinalIgnoreCase);
}
