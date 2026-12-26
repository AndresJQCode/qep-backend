using BuildingBlocks.Domain.Pricing;

namespace Modules.Quotations.Domain;

/// <summary>Una tasa gravada y la base que le toca (tarjeta 731).</summary>
public sealed record ProjectRateBase(int TaxPercentage, decimal Base);

/// <summary>Lo que cobra un hito: su base antes de IVA partida en la parte gravada y la exenta, y el IVA. <paramref name="Id"/> es el
/// del hito; <c>null</c> en el del soporte, y el de la fase en el hito de una fase opcional aceptada. <paramref name="TaxedBases"/> es la base
/// de cada tasa gravada, de mayor a menor, y suma <paramref name="TaxableBase"/>: con ella la factura de un hito que junta tres o más tasas
/// cuadra (tarjeta 731). <c>null</c> en el del soporte, que tiene una sola tasa. La igualdad es por valor de la lista.</summary>
public sealed record ProjectMilestoneAmount(
    Guid? Id,
    decimal Base,
    decimal TaxableBase,
    decimal ExemptBase,
    decimal TaxAmount,
    IReadOnlyList<ProjectRateBase>? TaxedBases)
{
    public bool Equals(ProjectMilestoneAmount? other) =>
        other is not null
        && Id == other.Id
        && Base == other.Base
        && TaxableBase == other.TaxableBase
        && ExemptBase == other.ExemptBase
        && TaxAmount == other.TaxAmount
        && SameBases(TaxedBases, other.TaxedBases);

    public override int GetHashCode() => HashCode.Combine(Id, Base, TaxableBase, ExemptBase, TaxAmount, TaxedBases?.Count);

    internal static bool SameBases(IReadOnlyList<ProjectRateBase>? left, IReadOnlyList<ProjectRateBase>? right) =>
        left is null ? right is null : right is not null && left.SequenceEqual(right);
}

/// <summary>El resultado de repartir el documento en su plan de pagos: un monto por hito, en el orden en que el líder los escribió y
/// con los de las fases opcionales aceptadas al final, y el del soporte aparte.</summary>
public sealed record ProjectMilestoneAmounts(IReadOnlyList<ProjectMilestoneAmount> Milestones, ProjectMilestoneAmount? Support);

/// <summary>
/// La base y el IVA de cada hito del plan de pagos (spec 2026-12-15 de precio, §2; spec base §5). Función pura. La base de un hito
/// sale de lo que falta por asignar:
/// <list type="number">
/// <item>los hitos por monto atados a una fase toman la mezcla de tasas de los ítems de esa fase, hasta agotar su base (lo que se
/// pase sale de la mezcla de lo que queda);</item>
/// <item>los demás por monto, y después los de porcentaje, en orden, toman la mezcla de lo que queda;</item>
/// <item>el último toma todo el resto de la base.</item>
/// </list>
/// El IVA del documento sin opcionales se reparte en centavos, por mayor residuo (<see cref="CentDistribution.Distribute"/>), entre
/// los hitos y el soporte con precio, en proporción a su IVA sin redondear: ninguna parte es negativa y la suma es exactamente el IVA
/// del documento. Una fase opcional aceptada agrega su propio hito con lo que el documento suma de más al aceptarla, sin mover los
/// demás. Con <see cref="ProjectBillingMode.Executed"/> el anticipo toma sólo su parte y su IVA es el de esa parte: no hay reparto.
/// </summary>
public static class ProjectMilestoneAllocation
{
    public static ProjectMilestoneAmounts Allocate(
        ProjectPlan plan, ProjectPricing pricing, IReadOnlySet<Guid> acceptedOptionalPhaseIds, bool itemizesVat)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(pricing);
        ArgumentNullException.ThrowIfNull(acceptedOptionalPhaseIds);
        var none = new HashSet<Guid>();
        int RateOf(ProjectValuedEntry entry) => ProjectMilestoneAllocation.RateOf(entry, itemizesVat);

        // La mezcla de tasas de lo que se reparte en hitos: los ítems de las fases no opcionales y los sueltos, sin soporte ni
        // opcionales. Cada fase guarda la suya para los hitos atados a ella.
        var remaining = new Bag();
        var byPhase = new Dictionary<Guid, Bag>();
        foreach (var entry in ProjectPlanLines.Entries(plan, pricing, none).Where(entry => !entry.IsSupport))
        {
            remaining.Add(RateOf(entry), entry.Value);
            if (entry.PhaseId is { } phaseId)
            {
                if (!byPhase.TryGetValue(phaseId, out var bag))
                {
                    byPhase[phaseId] = bag = new Bag();
                }

                bag.Add(RateOf(entry), entry.Value);
            }
        }

        var total = remaining.Sum;

        // El IVA del documento sin opcionales: lo que se reparte entre los hitos y el soporte.
        var documentTax = ProjectPlanLines.DocumentTax(ProjectPlanLines.Build(plan, pricing, none), itemizesVat);

        var (support, supportWeight) = SupportOf(plan, pricing, itemizesVat);
        var (optional, optionalWeights) = OptionalOf(plan, pricing, acceptedOptionalPhaseIds, RateOf);

        var milestones = pricing.Milestones;
        var executed = pricing.BillingMode == ProjectBillingMode.Executed;
        var results = new ProjectMilestoneAmount?[milestones.Count];
        var weights = new decimal[milestones.Count];
        var order = ProcessingOrder(milestones);
        for (var position = 0; position < order.Count; position++)
        {
            var index = order[position];
            var milestone = milestones[index];
            var isLast = !executed && position == order.Count - 1;
            Dictionary<int, decimal> parts;
            if (isLast)
            {
                parts = remaining.Snapshot();
            }
            else
            {
                var requested = milestone.Unit == ProjectMilestoneUnit.Amount
                    ? milestone.Amount
                    : Math.Round(milestone.Amount * total / 100m, 2, MidpointRounding.AwayFromZero);
                parts = Take(requested, milestone, remaining, byPhase);
            }

            var taxable = parts.Where(pair => pair.Key > 0).Sum(pair => pair.Value);
            var exempt = parts.GetValueOrDefault(0);
            // El IVA de «lo que cobra» el hito, en su forma de anticipo: lo que sale de redondear cada tasa. En cobro fijo con hitos
            // se reemplaza abajo por su parte del IVA del documento.
            results[index] = new ProjectMilestoneAmount(
                milestone.Id, taxable + exempt, taxable, exempt, TaxOf(parts), TaxedBasesOf(parts));
            weights[index] = WeightOf(parts);
        }

        // En cobro fijo con hitos, el IVA del documento se reparte en centavos entre los hitos (en el orden del líder) y el soporte con
        // precio (al final), en proporción a su IVA sin redondear: ninguna parte es negativa, la suma es exactamente el IVA del
        // documento y, con montos redondos, cada parte es la de siempre.
        if (!executed && milestones.Count > 0)
        {
            var toShare = new List<decimal>(weights);
            if (support is not null)
            {
                toShare.Add(supportWeight);
            }

            var shares = CentDistribution.Distribute(documentTax, toShare);
            for (var index = 0; index < results.Length; index++)
            {
                results[index] = results[index]! with { TaxAmount = shares[index] };
            }

            if (support is not null)
            {
                support = support with { TaxAmount = shares[^1] };
            }
        }

        // Las opcionales aceptadas se llevan lo que el documento con ellas suma de más (nunca baja al crecer la base), repartido
        // entre ellas: así una opcional aceptada no mueve los hitos ni el soporte.
        if (optional.Count > 0)
        {
            var optionalTax = ProjectPlanLines.DocumentTax(
                ProjectPlanLines.Build(plan, pricing, acceptedOptionalPhaseIds), itemizesVat) - documentTax;
            var shares = CentDistribution.Distribute(optionalTax, optionalWeights);
            for (var index = 0; index < optional.Count; index++)
            {
                optional[index] = optional[index] with { TaxAmount = shares[index] };
            }
        }

        return new ProjectMilestoneAmounts([.. results.Select(result => result!), .. optional], support);
    }

    /// <summary>
    /// Lo que cobra una fase opcional sola, sin el resto del documento (spec 2026-12-23, tarjeta 670): la suma de los valores de sus ítems,
    /// cada uno con la tasa de su tipo de servicio, y el IVA redondeado al centavo una vez por tasa. <see cref="ProjectMilestoneAmount.Id"/> es
    /// el de la fase. <see cref="ArgumentException"/> si la fase no existe o no es opcional.
    /// </summary>
    public static ProjectMilestoneAmount OptionalPhase(ProjectPlan plan, ProjectPricing pricing, Guid phaseId, bool itemizesVat)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(pricing);
        if (!plan.Scope.Phases.Any(phase => phase.Id == phaseId && phase.Optional))
        {
            throw new ArgumentException("Only an optional phase of the plan can be priced on its own.", nameof(phaseId));
        }

        return PhaseAmountOf(plan, pricing, phaseId, entry => RateOf(entry, itemizesVat)).Amount;
    }

    /// <summary>
    /// Lo que está mal del plan de pagos, por campo: lo que no suma el total sin opcionales ni soporte (el último porcentaje
    /// absorbe una diferencia que no pase de 0,01 % del total por cada hito de porcentaje), un hito de entrega de una fase opcional
    /// o que no existe, y en <see cref="ProjectBillingMode.Executed"/> más de un hito o uno que no es <see cref="ProjectMilestoneTrigger.Approval"/>.
    /// Sin hitos no hay nada que validar: «lista» pide que existan, no el guardado.
    /// </summary>
    public static IReadOnlyList<(string Field, string Message)> Validate(ProjectPlan plan, ProjectPricing pricing)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(pricing);
        var problems = new List<(string Field, string Message)>();
        var milestones = pricing.Milestones;
        if (milestones.Count == 0)
        {
            return problems;
        }

        var phases = plan.Scope.Phases.ToDictionary(phase => phase.Id);
        for (var index = 0; index < milestones.Count; index++)
        {
            if (milestones[index].Trigger == ProjectMilestoneTrigger.PhaseDelivery
                && (milestones[index].PhaseId is not { } phaseId
                    || !phases.TryGetValue(phaseId, out var phase)
                    || phase.Optional))
            {
                problems.Add((
                    $"Milestones[{index}].PhaseId",
                    "El hito de entrega tiene que apuntar a una fase del alcance que no sea opcional."));
            }
        }

        if (pricing.BillingMode == ProjectBillingMode.Executed)
        {
            if (milestones.Count > 1 || milestones.Any(milestone => milestone.Trigger != ProjectMilestoneTrigger.Approval))
            {
                problems.Add((
                    "Milestones",
                    "Con cobro por lo ejecutado sólo cabe un anticipo, que se cobra al aprobar."));
            }

            return problems;
        }

        var total = plan.Scope.Phases
            .Where(phase => !phase.Optional)
            .SelectMany(phase => phase.Items)
            .Concat(plan.Scope.Items)
            .Sum(item => item.Value ?? 0m);
        var amounts = milestones.Where(milestone => milestone.Unit == ProjectMilestoneUnit.Amount).Sum(milestone => milestone.Amount);
        var percents = milestones.Where(milestone => milestone.Unit == ProjectMilestoneUnit.Percent).ToList();
        var difference = Math.Abs(total - amounts - percents.Sum(milestone => milestone.Amount) * total / 100m);
        var tolerance = percents.Count * ProjectPricingLimits.PercentTolerancePerMilestone * total / 100m;
        if (difference > tolerance)
        {
            problems.Add((
                "Milestones",
                "Los hitos tienen que sumar el total del proyecto antes de IVA, sin opcionales ni soporte."));
        }

        return problems;
    }

    // Sólo un hito de entrega de una fase, por monto, se ata a ella: un phaseId en otro disparador no cuenta.
    private static bool IsPhaseBound(ProjectMilestone milestone) =>
        milestone.Unit == ProjectMilestoneUnit.Amount
        && milestone.Trigger == ProjectMilestoneTrigger.PhaseDelivery
        && milestone.PhaseId is not null;

    // Los atados a una fase primero, después el resto de los de monto y al final los de porcentaje, cada grupo en el orden en que
    // se escribieron.
    private static List<int> ProcessingOrder(IReadOnlyList<ProjectMilestone> milestones)
    {
        static int Group(ProjectMilestone milestone) =>
            milestone.Unit == ProjectMilestoneUnit.Percent ? 2 : IsPhaseBound(milestone) ? 0 : 1;

        return [.. Enumerable.Range(0, milestones.Count).OrderBy(index => Group(milestones[index])).ThenBy(index => index)];
    }

    // Un monto atado a una fase se toma primero de la mezcla de esa fase; lo que se pase, y todo lo demás, de la de lo que queda.
    private static Dictionary<int, decimal> Take(
        decimal requested, ProjectMilestone milestone, Bag remaining, Dictionary<Guid, Bag> byPhase)
    {
        var parts = new Dictionary<int, decimal>();
        if (IsPhaseBound(milestone)
            && milestone.PhaseId is { } phaseId
            && byPhase.TryGetValue(phaseId, out var phaseBag))
        {
            var first = phaseBag.Take(requested);
            foreach (var (rate, value) in first)
            {
                remaining.Subtract(rate, value);
                parts[rate] = parts.GetValueOrDefault(rate) + value;
            }

            requested -= first.Values.Sum();
        }

        foreach (var (rate, value) in remaining.Take(requested))
        {
            parts[rate] = parts.GetValueOrDefault(rate) + value;
        }

        return parts;
    }

    private static decimal TaxOf(Dictionary<int, decimal> parts) =>
        parts.Where(pair => pair.Key > 0).Sum(pair => Math.Round(pair.Value * pair.Key / 100m, 2, MidpointRounding.AwayFromZero));

    private static List<ProjectRateBase> TaxedBasesOf(Dictionary<int, decimal> parts) =>
        [.. parts.Where(pair => pair.Key > 0 && pair.Value > 0m).OrderByDescending(pair => pair.Key)
            .Select(pair => new ProjectRateBase(pair.Key, pair.Value))];

    // El IVA de una parte sin redondear: el peso con el que se reparte el IVA del documento en centavos.
    private static decimal WeightOf(Dictionary<int, decimal> parts) =>
        parts.Where(pair => pair.Key > 0).Sum(pair => pair.Value * pair.Key / 100m);

    // El soporte con precio, con su IVA redondeado por si no hay reparto (anticipo o cobro fijo sin hitos), y su peso.
    private static (ProjectMilestoneAmount? Amount, decimal Weight) SupportOf(
        ProjectPlan plan, ProjectPricing pricing, bool itemizesVat)
    {
        var entry = ProjectPlanLines.Entries(plan, pricing, new HashSet<Guid>()).SingleOrDefault(entry => entry.IsSupport);
        if (entry is null)
        {
            return (null, 0m);
        }

        var rate = itemizesVat && entry.Type is { } type ? type.TaxPercentage : 0;
        var tax = Math.Round(entry.Value * rate / 100m, 2, MidpointRounding.AwayFromZero);
        return (
            new ProjectMilestoneAmount(null, entry.Value, rate > 0 ? entry.Value : 0m, rate > 0 ? 0m : entry.Value, tax, null),
            entry.Value * rate / 100m);
    }

    // Un hito por fase opcional aceptada, con el IVA redondeado de su mezcla (se reemplaza por su parte del reparto) y su peso.
    private static (List<ProjectMilestoneAmount> Amounts, List<decimal> Weights) OptionalOf(
        ProjectPlan plan,
        ProjectPricing pricing,
        IReadOnlySet<Guid> accepted,
        Func<ProjectValuedEntry, int> rateOf)
    {
        var result = new List<ProjectMilestoneAmount>();
        var weights = new List<decimal>();
        foreach (var phase in plan.Scope.Phases.Where(phase => phase.Optional && accepted.Contains(phase.Id)))
        {
            var (amount, weight) = PhaseAmountOf(plan, pricing, phase.Id, rateOf);
            result.Add(amount);
            weights.Add(weight);
        }

        return (result, weights);
    }

    // La mezcla de los ítems de una fase opcional: su hito, con el IVA redondeado una vez por tasa, y su peso para el reparto.
    private static (ProjectMilestoneAmount Amount, decimal Weight) PhaseAmountOf(
        ProjectPlan plan, ProjectPricing pricing, Guid phaseId, Func<ProjectValuedEntry, int> rateOf)
    {
        var bag = new Bag();
        foreach (var entry in ProjectPlanLines.OptionalEntries(plan, pricing).Where(entry => entry.PhaseId == phaseId))
        {
            bag.Add(rateOf(entry), entry.Value);
        }

        var parts = bag.Snapshot();
        var taxable = parts.Where(pair => pair.Key > 0).Sum(pair => pair.Value);
        return (
            new ProjectMilestoneAmount(phaseId, bag.Sum, taxable, parts.GetValueOrDefault(0), TaxOf(parts), TaxedBasesOf(parts)),
            WeightOf(parts));
    }

    private static int RateOf(ProjectValuedEntry entry, bool itemizesVat) =>
        itemizesVat && entry.Type is { } type ? type.TaxPercentage : 0;

    /// <summary>Una mezcla de bases por tasa. Se parte de a poco, en proporción, con la tasa exenta de última para que lo exento
    /// sea lo que sobra y lo gravado salga redondeado.</summary>
    private sealed class Bag
    {
        private readonly Dictionary<int, decimal> _byRate = [];

        public decimal Sum => _byRate.Values.Sum();

        public void Add(int rate, decimal value) => _byRate[rate] = _byRate.GetValueOrDefault(rate) + value;

        public void Subtract(int rate, decimal value) =>
            _byRate[rate] = Math.Max(0m, _byRate.GetValueOrDefault(rate) - value);

        public Dictionary<int, decimal> Snapshot() => _byRate.Where(pair => pair.Value > 0m).ToDictionary(pair => pair.Key, pair => pair.Value);

        /// <summary>Toma <paramref name="requested"/> en proporción (nunca más de lo que hay), y lo descuenta de la mezcla.</summary>
        public Dictionary<int, decimal> Take(decimal requested)
        {
            var parts = new Dictionary<int, decimal>();
            var available = Sum;
            if (requested <= 0m || available <= 0m)
            {
                return parts;
            }

            var amount = Math.Min(requested, available);
            var rates = _byRate.Where(pair => pair.Value > 0m).Select(pair => pair.Key).OrderBy(rate => rate == 0 ? 1 : 0)
                .ThenByDescending(rate => rate).ToList();
            var taken = 0m;
            for (var position = 0; position < rates.Count; position++)
            {
                var rate = rates[position];
                var part = position == rates.Count - 1
                    ? amount - taken
                    : Math.Round(amount * _byRate[rate] / available, 2, MidpointRounding.AwayFromZero);
                part = Math.Clamp(part, 0m, _byRate[rate]);
                parts[rate] = part;
                taken += part;
            }

            foreach (var (rate, part) in parts)
            {
                Subtract(rate, part);
            }

            return parts;
        }
    }
}
