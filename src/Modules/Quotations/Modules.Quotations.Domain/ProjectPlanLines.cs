using BuildingBlocks.Domain.Catalog;

namespace Modules.Quotations.Domain;

/// <summary>Una línea del documento que sale del plan: una variante con la suma de sus valores antes de IVA y la tasa de su tipo
/// de servicio (la del producto: la efectiva la decide el documento).</summary>
public sealed record ProjectPlanLine(
    Guid VariantId,
    Guid ProductId,
    decimal Base,
    int TaxPercentage,
    ProductKind Kind,
    SalesUnit SalesUnit);

/// <summary>Un valor cotizado con la fase de la que sale, su tipo de servicio y la tasa de IVA del documento (0 si no lo discrimina),
/// tal como está: nadie lo suma (tarjeta 676).</summary>
public sealed record ProjectServiceValue(
    Guid? PhaseId,
    bool InOptionalPhase,
    bool IsSupport,
    Guid ServiceTypeId,
    string Name,
    Guid VariantId,
    bool IsService,
    int TaxPercentage,
    decimal Value);

/// <summary>Un valor del plan con el tipo de servicio que lo factura (<c>null</c> si no se resuelve) y la fase de la que sale
/// (<c>null</c> en un ítem suelto y en el soporte).</summary>
internal sealed record ProjectValuedEntry(
    Guid? PhaseId, bool InOptionalPhase, ProjectServiceTypeSnapshot? Type, decimal Value, bool IsSupport);

/// <summary>
/// Las líneas del documento de una cotización con plan (spec 2026-12-15 de precio, §2): una por variante usada, con la suma de los
/// valores de sus ítems —los de las fases no opcionales, los de las opcionales aceptadas y los sueltos— y del soporte con precio.
/// Dos tipos de servicio con la misma variante caen en la misma línea. Función pura: el agregado las convierte en
/// <see cref="QuotationItem"/>.
/// </summary>
public static class ProjectPlanLines
{
    public static IReadOnlyList<ProjectPlanLine> Build(
        ProjectPlan plan, ProjectPricing pricing, IReadOnlySet<Guid> acceptedOptionalPhaseIds)
    {
        var lines = new List<ProjectPlanLine>();
        foreach (var entry in Entries(plan, pricing, acceptedOptionalPhaseIds))
        {
            if (entry.Type is not { } type || entry.Value == 0m)
            {
                continue;
            }

            var position = lines.FindIndex(line => line.VariantId == type.VariantId);
            if (position < 0)
            {
                lines.Add(new ProjectPlanLine(
                    type.VariantId, type.ProductId, entry.Value, type.TaxPercentage, type.Kind, type.SalesUnit));
            }
            else
            {
                lines[position] = lines[position] with { Base = lines[position].Base + entry.Value };
            }
        }

        return lines;
    }

    /// <summary>Lo cotizado de todo el plan, también de las fases opcionales que no se aceptaron (su hito puede agregarse después, tarjeta
    /// 670): una entrada por ítem y el soporte con precio. Lo que no tiene tipo de servicio o vale 0 no factura nada y no sale.</summary>
    public static IReadOnlyList<ProjectServiceValue> ServiceValues(ProjectPlan plan, ProjectPricing pricing, bool itemizesVat)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var everyPhase = plan.Scope.Phases.Select(phase => phase.Id).ToHashSet();
        return Entries(plan, pricing, everyPhase)
            .Where(entry => entry.Type is not null && entry.Value != 0m)
            .Select(entry => new ProjectServiceValue(
                entry.PhaseId,
                entry.InOptionalPhase,
                entry.IsSupport,
                entry.Type!.Id,
                entry.Type.Name,
                entry.Type.VariantId,
                entry.Type.Kind == ProductKind.Service,
                itemizesVat ? entry.Type.TaxPercentage : 0,
                entry.Value))
            .ToList();
    }

    /// <summary>
    /// El precio con IVA incluido que deja la base exacta (D-4): <c>Round(base × (100 + tasa) / 100, 2)</c>. Con la tasa efectiva de
    /// la línea (0 si la empresa no cobra IVA o la moneda no es la de su país), que es la que el documento usa para sacar el IVA
    /// contenido: <c>Subtotal</c> da otra vez la base.
    /// </summary>
    public static decimal PriceWithVat(decimal @base, int effectiveTaxPercentage) =>
        Math.Round(@base * (100 + effectiveTaxPercentage) / 100m, 2, MidpointRounding.AwayFromZero);

    /// <summary>El IVA contenido en <see cref="PriceWithVat"/>, con la misma fórmula de <c>VatIncludedLine</c>.</summary>
    public static decimal TaxOf(decimal @base, int effectiveTaxPercentage) =>
        Math.Round(
            PriceWithVat(@base, effectiveTaxPercentage) * effectiveTaxPercentage / (100m + effectiveTaxPercentage),
            2,
            MidpointRounding.AwayFromZero);

    /// <summary>El IVA del documento de esas líneas: la suma del IVA contenido de cada una con su tasa efectiva (0 si el documento no
    /// discrimina IVA). Es el único lugar que lo suma: los totales del precio y el reparto de los hitos lo llaman.</summary>
    public static decimal DocumentTax(IEnumerable<ProjectPlanLine> lines, bool itemizesVat)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.Sum(line => TaxOf(line.Base, itemizesVat ? line.TaxPercentage : 0));
    }

    /// <summary>Cada valor del plan con su tipo, en el orden del alcance (fases y después sueltos) y el soporte al final. Las fases
    /// opcionales entran sólo si están aceptadas (<paramref name="acceptedOptionalPhaseIds"/>).</summary>
    internal static IEnumerable<ProjectValuedEntry> Entries(
        ProjectPlan plan, ProjectPricing pricing, IReadOnlySet<Guid> acceptedOptionalPhaseIds)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(pricing);
        ArgumentNullException.ThrowIfNull(acceptedOptionalPhaseIds);
        foreach (var phase in plan.Scope.Phases)
        {
            if (phase.Optional && !acceptedOptionalPhaseIds.Contains(phase.Id))
            {
                continue;
            }

            foreach (var item in phase.Items)
            {
                yield return Entry(pricing, phase.Id, phase.Optional, item.ServiceTypeId, item.Value ?? 0m, isSupport: false);
            }
        }

        foreach (var item in plan.Scope.Items)
        {
            yield return Entry(pricing, null, false, item.ServiceTypeId, item.Value ?? 0m, isSupport: false);
        }

        if (pricing.Support.Price is { } price && price > 0m)
        {
            yield return Entry(pricing, null, false, pricing.Support.ServiceTypeId, price, isSupport: true);
        }
    }

    /// <summary>Todo valor de las fases opcionales, aceptadas o no, con su tipo: lo que suma <c>totalWithOptional</c>.</summary>
    internal static IEnumerable<ProjectValuedEntry> OptionalEntries(ProjectPlan plan, ProjectPricing pricing) =>
        plan.Scope.Phases
            .Where(phase => phase.Optional)
            .SelectMany(phase => phase.Items.Select(
                item => Entry(pricing, phase.Id, true, item.ServiceTypeId, item.Value ?? 0m, isSupport: false)));

    private static ProjectValuedEntry Entry(
        ProjectPricing pricing, Guid? phaseId, bool optional, Guid? serviceTypeId, decimal value, bool isSupport)
    {
        var typeId = serviceTypeId ?? pricing.DefaultServiceTypeId;
        var type = typeId is { } id ? pricing.ServiceTypes.FirstOrDefault(snapshot => snapshot.Id == id) : null;
        return new ProjectValuedEntry(phaseId, optional, type, value, isSupport);
    }
}
