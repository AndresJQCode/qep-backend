using BuildingBlocks.Domain.Pricing;

namespace Modules.Quotations.Domain;

/// <summary>
/// Baja el cuerpo de un guardado de precio al alcance del plan (spec 2026-12-15 de precio, D-5 y D-6): el líder cambia si una
/// fase es opcional, su precio y el tipo y el valor de cada ítem, y el agregado reparte lo que venga sin valor. El 422 de cada campo
/// lo da antes la aplicación; esto es la red del dominio y por eso lanza <see cref="ArgumentException"/>.
/// </summary>
public static class ProjectPlanPricer
{
    public static ProjectPlanScope Price(ProjectPlanScope scope, ProjectPricingEdit edit)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(edit);
        if (!Enum.IsDefined(edit.Mode) || !Enum.IsDefined(edit.BillingMode))
        {
            throw new ArgumentException("Unknown project pricing mode or billing mode.", nameof(edit));
        }

        var phaseEdits = edit.Phases.ToDictionary(phase => phase.Id);
        var itemEdits = edit.Items.ToDictionary(item => item.Id);
        var scopeItems = scope.Phases.SelectMany(phase => phase.Items).Concat(scope.Items).ToList();
        if (phaseEdits.Count != edit.Phases.Count
            || itemEdits.Count != edit.Items.Count
            || phaseEdits.Count != scope.Phases.Count
            || itemEdits.Count != scopeItems.Count
            || scope.Phases.Any(phase => !phaseEdits.ContainsKey(phase.Id))
            || scopeItems.Any(item => !itemEdits.ContainsKey(item.Id)))
        {
            throw new ArgumentException("The pricing names exactly the phases and the items of the scope.", nameof(edit));
        }

        var perPhase = edit.Mode == ProjectPricingMode.PerPhase;
        if (perPhase && scope.Items.Count > 0)
        {
            throw new ArgumentException("A project priced per phase has no items outside its phases.", nameof(edit));
        }

        if (!perPhase && edit.Phases.Any(phase => phase.Optional))
        {
            throw new ArgumentException("A project with a global price has no optional phases.", nameof(edit));
        }

        var rates = edit.Rates.ToDictionary(rate => rate.RoleId, rate => rate.HourlyRate);
        var values = itemEdits.ToDictionary(pair => pair.Key, pair => pair.Value.Value);
        if (perPhase)
        {
            foreach (var phase in scope.Phases)
            {
                Spread(phaseEdits[phase.Id].Price, phase.Items, values, rates);
            }
        }
        else
        {
            Spread(edit.GlobalPrice, [.. scope.Phases.SelectMany(phase => phase.Items), .. scope.Items], values, rates);
        }

        ProjectPlanItem Priced(ProjectPlanItem item) =>
            item with { ServiceTypeId = itemEdits[item.Id].ServiceTypeId, Value = values[item.Id] };

        return ProjectPlanScope.Create(
            [
                .. scope.Phases.Select(phase => phase with
                {
                    Optional = phaseEdits[phase.Id].Optional,
                    Price = perPhase ? phaseEdits[phase.Id].Price : null,
                    Items = [.. phase.Items.Select(Priced)]
                })
            ],
            [.. scope.Items.Select(Priced)],
            scope.Assumptions,
            scope.Exclusions);
    }

    // El precio manda y el valor de los ítems lo reparte: todos sin valor se reparten en proporción al sugerido; todos con valor
    // tienen que sumar el precio; una mezcla no se sabe repartir.
    private static void Spread(
        decimal? price,
        IReadOnlyList<ProjectPlanItem> items,
        Dictionary<Guid, decimal?> values,
        IReadOnlyDictionary<Guid, decimal> rates)
    {
        if (price is null || items.Count == 0)
        {
            return;
        }

        var withoutValue = items.Count(item => values[item.Id] is null);
        if (withoutValue == items.Count)
        {
            var parts = CentDistribution.Distribute(price.Value, [.. items.Select(item => ProjectPricingMath.SuggestedOf(item, rates))]);
            for (var index = 0; index < items.Count; index++)
            {
                values[items[index].Id] = parts[index];
            }

            return;
        }

        if (withoutValue > 0 || items.Sum(item => values[item.Id] ?? 0m) != price)
        {
            throw new ArgumentException("The item values add up to the price, or none is written.", nameof(items));
        }
    }
}
