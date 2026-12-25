using FluentValidation;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

public sealed record ProjectItemDto(Guid Id, string Text);

public sealed record ProjectPhaseDto(Guid Id, string Name, decimal? Price, IReadOnlyList<ProjectItemDto> Items);

/// <summary>
/// El alcance y el precio de un documento de proyecto como sale (spec 2026-11-26 §6.3). Viaja así en la respuesta HTTP.
/// BFF: <paramref name="Total"/> lo calcula el backend —la pantalla nunca suma precios de fase— y
/// <paramref name="PricesCurrency"/> es la moneda del documento, la que la pantalla manda de vuelta con los precios.
/// </summary>
public sealed record ProjectScopeDto(
    Guid? ServiceVariantId,
    string PricingMode,
    decimal? GlobalPrice,
    IReadOnlyList<ProjectPhaseDto> Phases,
    IReadOnlyList<ProjectItemDto> Items,
    string PricesCurrency,
    decimal? Total)
{
    /// <summary><c>null</c> en un documento <c>Standard</c>.</summary>
    public static ProjectScopeDto? From(ProjectScope? scope, string currency) =>
        scope is null
            ? null
            : new(
                scope.ServiceVariantId,
                scope.PricingMode.ToString(),
                scope.GlobalPrice,
                [
                    .. scope.Phases.Select(phase => new ProjectPhaseDto(
                        phase.Id, phase.Name, phase.Price, ToItemDtos(phase.Items))),
                ],
                ToItemDtos(scope.Items),
                currency,
                scope.Total);

    private static ProjectItemDto[] ToItemDtos(IReadOnlyList<ProjectItem> items) =>
        [.. items.Select(item => new ProjectItemDto(item.Id, item.Text))];
}
