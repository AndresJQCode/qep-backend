namespace Modules.Projects.Domain;

/// <summary>Una hora registrada con lo que la rentabilidad necesita de ella.</summary>
public sealed record CostedHour(Guid StoryId, Guid MemberId, DateOnly Date, int Minutes, bool Billable);

/// <summary>El estado de una fase por sus historias dentro del alcance, o <c>Delivered</c> si su épica tiene la entrega registrada (tarjeta
/// 802), aunque después se reabra una historia. Viaja por nombre.</summary>
public enum ProjectPhaseStatus
{
    NotStarted,
    InProgress,
    Done,
    Delivered,
}

public sealed record CurrencyRevenue(string Currency, decimal Value);

/// <summary>Un cobro de los que suman en <c>Revenue</c>. <c>Value</c> es su base, antes de IVA.</summary>
public sealed record RevenueCharge(Guid ChargeId, long Number, ProjectChargeKind Kind, string Concept, decimal Value);

/// <summary>Una fila por épica, o la suelta (<c>EpicId</c> y <c>Name</c> nulos). <c>Margin</c> sólo con la fase hecha o entregada, con valor y sin
/// minutos sin costo. <c>MarginPercent</c> es el margen sobre el valor; <c>MinutesOverEstimate</c>, cuánto pasan sus minutos del estimado (<c>null</c> sin
/// estimado).</summary>
public sealed record PhaseProfitability(
    Guid? EpicId,
    string? Name,
    int Minutes,
    int? EstimatedMinutes,
    decimal? Value,
    decimal Cost,
    decimal? Margin,
    ProjectPhaseStatus Status,
    int MinutesWithoutCost,
    decimal? MarginPercent,
    int? MinutesOverEstimate);

/// <summary>Las historias fuera del alcance, de cualquier épica. Sin margen ni estimado: no hay contra qué. <c>ChargeStatus</c> es el de su cobro
/// no anulado más reciente, o <c>null</c> si no tiene.</summary>
public sealed record OutOfScopeProfitability(
    int Minutes, decimal? Value, decimal Cost, int MinutesWithoutCost, ProjectChargeStatus? ChargeStatus);

/// <summary>Las horas de una persona. <c>ValueAtRate</c> son todas sus horas por la tarifa de su rol: no es lo facturado.</summary>
public sealed record MemberProfitability(
    Guid MemberId,
    string? RoleName,
    int Minutes,
    decimal? ValueAtRate,
    decimal Cost,
    decimal? Margin,
    int MinutesWithoutCost);

/// <summary>Los totales de «Por persona»: la suma de sus filas, o <c>null</c> si a alguna le falta ese dato. El margen compara la tarifa con el
/// costo; no es el del proyecto.</summary>
public sealed record MemberTotals(decimal? ValueAtRate, decimal? Margin);

public sealed record ProjectProfitability(
    string Currency,
    decimal? Agreed,
    decimal Revenue,
    IReadOnlyList<CurrencyRevenue> OtherCurrencyRevenue,
    decimal Cost,
    decimal Margin,
    decimal? MarginPercent,
    int Minutes,
    int MinutesWithoutCost,
    IReadOnlyList<PhaseProfitability> Phases,
    OutOfScopeProfitability OutOfScope,
    IReadOnlyList<MemberProfitability> Members,
    IReadOnlyList<RevenueCharge> RevenueCharges,
    MemberTotals MemberTotals);

/// <summary>
/// Todas las sumas y reglas de la rentabilidad de un proyecto (spec 2026-12-23, tarjeta 673). Función pura y único sitio que la calcula. Cada hora
/// se valora una vez: su costo es <see cref="ProjectRoleCosts.InForce"/> del rol que la persona tiene hoy, en la moneda del proyecto y en su fecha,
/// redondeado por registro; sin costo, sus minutos van a <c>MinutesWithoutCost</c> y no suman como cero. Los totales suman esos valores ya
/// redondeados, así que minutos, costo y minutos sin costo cuadran exactamente por fase más fuera del alcance y por persona. Los márgenes no
/// cuadran entre sí y no deben: el total compara lo cobrado, la fase su valor y la persona su tarifa. Los montos van antes de IVA.
/// </summary>
public static class ProjectProfitabilityCalculator
{
    /// <summary>El valor cotizado por fase (<see cref="Guid.Empty"/> para los ítems sueltos): la suma del de sus ítems, o <c>null</c> si alguno no
    /// tiene.</summary>
    public static IReadOnlyDictionary<Guid, decimal?> ValuesByPhase(IEnumerable<(Guid? PhaseId, decimal? Value)> items) =>
        items.GroupBy(item => item.PhaseId ?? Guid.Empty)
            .ToDictionary(
                group => group.Key,
                group => SumOrNull(group.Select(item => item.Value)));

    /// <param name="quotedValues">El valor cotizado por fase (<see cref="ValuesByPhase"/>); <c>null</c> cuando el proyecto se cobra por lo
    /// ejecutado, y entonces cada fase vale sus horas facturables a tarifa.</param>
    public static ProjectProfitability Compute(
        Project project,
        string currency,
        decimal? agreed,
        IReadOnlyCollection<ProjectCharge> charges,
        IReadOnlyList<CostedHour> hours,
        ProjectMemberRates rates,
        ProjectRoleCosts costs,
        IReadOnlyDictionary<Guid, decimal?>? quotedValues)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(charges);
        ArgumentNullException.ThrowIfNull(hours);
        ArgumentNullException.ThrowIfNull(rates);
        ArgumentNullException.ThrowIfNull(costs);

        var stories = project.Stories.ToDictionary(story => story.Id);
        // Una hora cuya historia ya no está se descarta antes de sumar, para que todo siga cuadrando.
        var valued = hours
            .Where(hour => stories.ContainsKey(hour.StoryId))
            .Select(hour => Value(hour, stories[hour.StoryId], rates, costs, currency))
            .ToList();

        var (own, others) = ProjectChargeTotals.ByCurrency(charges, currency);
        var revenue = own.Charged;
        var otherCurrency = others
            .Where(totals => totals.Charged != 0m)
            .Select(totals => new CurrencyRevenue(totals.Currency, totals.Charged))
            .ToList();
        var cost = valued.Sum(hour => hour.Cost);
        var margin = revenue - cost;
        var members = MembersOf(valued, rates);

        return new ProjectProfitability(
            currency,
            agreed,
            revenue,
            otherCurrency,
            cost,
            margin,
            PercentOf(margin, revenue),
            valued.Sum(hour => hour.Hour.Minutes),
            valued.Sum(hour => hour.MinutesWithoutCost),
            PhasesOf(project, valued, quotedValues),
            OutOfScopeOf(valued.Where(hour => hour.Story.OutOfScope).ToList(), charges),
            members,
            RevenueChargesOf(charges, currency),
            TotalsOf(members));
    }

    private static List<RevenueCharge> RevenueChargesOf(IReadOnlyCollection<ProjectCharge> charges, string currency) =>
        ProjectChargeTotals.BilledIn(charges, currency)
            .Select(charge => new RevenueCharge(charge.Id, charge.Number, charge.Kind, charge.Concept, charge.Base))
            .ToList();

    // Sin margen o sin nada contra qué compararlo no hay porcentaje.
    private static decimal? PercentOf(decimal? margin, decimal? basis) =>
        margin is { } earned && basis is { } total && total != 0m
            ? Math.Round(earned / total * 100m, 2, MidpointRounding.AwayFromZero)
            : null;

    private static MemberTotals TotalsOf(IReadOnlyCollection<MemberProfitability> members) =>
        new(SumOrNull(members.Select(member => member.ValueAtRate)), SumOrNull(members.Select(member => member.Margin)));

    // La suma, o null si falta algún valor: un total a medias engaña, y Sum se saltaría los nulos sin avisar.
    private static decimal? SumOrNull(IEnumerable<decimal?> values)
    {
        var list = values.ToList();
        return list.Any(value => value is null) ? null : list.Sum();
    }

    // Una hora ya valorada: su costo, o sus minutos sin costo, y lo que vale a la tarifa de la persona (null sin tarifa).
    private sealed record ValuedHour(CostedHour Hour, ProjectStory Story, decimal Cost, int MinutesWithoutCost, decimal? RateValue);

    private static ValuedHour Value(
        CostedHour hour, ProjectStory story, ProjectMemberRates rates, ProjectRoleCosts costs, string currency)
    {
        var role = rates.RoleOf(hour.MemberId);
        var inForce = role is null ? null : costs.InForce(role.RoleId, currency, hour.Date);
        return new ValuedHour(
            hour,
            story,
            inForce is null ? 0m : HourValue.Of(hour.Minutes, inForce.HourlyCost),
            inForce is null ? hour.Minutes : 0,
            rates.ValueOf(hour.MemberId, hour.Minutes));
    }

    // Las horas facturables a tarifa; null si a alguna le falta.
    private static decimal? BillableValue(IReadOnlyCollection<ValuedHour> hours) =>
        SumOrNull(hours.Where(hour => hour.Hour.Billable).Select(hour => hour.RateValue));

    // Una fila por épica, en el orden del tablero, y la suelta sólo si hay historias dentro del alcance sin épica o ítems cotizados sueltos.
    private static List<PhaseProfitability> PhasesOf(
        Project project, IReadOnlyList<ValuedHour> valued, IReadOnlyDictionary<Guid, decimal?>? quotedValues)
    {
        var scope = project.QuotedScope;
        var inScope = project.Stories.Where(story => !story.OutOfScope).ToList();
        var rows = project.Epics
            .OrderBy(epic => epic.Position)
            .Select(epic =>
            {
                var phase = epic.SourcePhaseId is { } source ? scope?.FindPhase(source) : null;
                return PhaseOf(
                    epic.Id,
                    epic.Name,
                    inScope.Where(story => story.EpicId == epic.Id).ToList(),
                    valued,
                    phase is null ? null : QuotedItem.MinutesOf(phase.Items),
                    quotedValues,
                    epic.SourcePhaseId,
                    epic.IsDelivered);
            })
            .ToList();

        var loose = inScope.Where(story => story.EpicId is null).ToList();
        var looseItems = scope?.Items ?? [];
        if (loose.Count > 0 || looseItems.Count > 0)
        {
            rows.Add(PhaseOf(
                null, null, loose, valued, looseItems.Count > 0 ? QuotedItem.MinutesOf(looseItems) : null, quotedValues, Guid.Empty,
                delivered: false));
        }

        return rows;
    }

    private static PhaseProfitability PhaseOf(
        Guid? epicId,
        string? name,
        IReadOnlyList<ProjectStory> stories,
        IReadOnlyList<ValuedHour> valued,
        int? estimatedMinutes,
        IReadOnlyDictionary<Guid, decimal?>? quotedValues,
        Guid? quotedPhaseId,
        bool delivered)
    {
        var ids = stories.Select(story => story.Id).ToHashSet();
        var hours = valued.Where(hour => ids.Contains(hour.Story.Id)).ToList();
        var status = StatusOf(stories, hours.Count > 0, delivered);
        var value = quotedValues is null
            ? BillableValue(hours)
            : quotedPhaseId is { } phaseId && quotedValues.TryGetValue(phaseId, out var quoted) ? quoted : null;
        var cost = hours.Sum(hour => hour.Cost);
        var withoutCost = hours.Sum(hour => hour.MinutesWithoutCost);
        var minutes = hours.Sum(hour => hour.Hour.Minutes);
        var finished = status is ProjectPhaseStatus.Done or ProjectPhaseStatus.Delivered;
        var margin = finished && withoutCost == 0 && value is { } worth ? worth - cost : (decimal?)null;
        return new PhaseProfitability(
            epicId,
            name,
            minutes,
            estimatedMinutes,
            value,
            cost,
            margin,
            status,
            withoutCost,
            PercentOf(margin, value),
            estimatedMinutes is { } estimate ? Math.Max(0, minutes - estimate) : null);
    }

    private static ProjectPhaseStatus StatusOf(IReadOnlyList<ProjectStory> stories, bool hasTime, bool delivered)
    {
        if (delivered)
        {
            return ProjectPhaseStatus.Delivered;
        }

        if (stories.Count == 0 || (!hasTime && stories.All(story => story.Column == StoryColumn.ToDo)))
        {
            return ProjectPhaseStatus.NotStarted;
        }

        return stories.All(story => story.Column == StoryColumn.Done) ? ProjectPhaseStatus.Done : ProjectPhaseStatus.InProgress;
    }

    private static OutOfScopeProfitability OutOfScopeOf(IReadOnlyList<ValuedHour> hours, IReadOnlyCollection<ProjectCharge> charges) =>
        new(
            hours.Sum(hour => hour.Hour.Minutes),
            BillableValue(hours),
            hours.Sum(hour => hour.Cost),
            hours.Sum(hour => hour.MinutesWithoutCost),
            // Un anulado soltó sus horas; el número, no el orden de la consulta, dice cuál es el más reciente.
            charges.Where(charge => charge.Kind == ProjectChargeKind.OutOfScope && charge.Status != ProjectChargeStatus.Voided)
                .MaxBy(charge => charge.Number)?.Status);

    private static List<MemberProfitability> MembersOf(IReadOnlyList<ValuedHour> valued, ProjectMemberRates rates) =>
        valued
            .GroupBy(hour => hour.Hour.MemberId)
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                var valueAtRate = SumOrNull(group.Select(hour => hour.RateValue));
                var cost = group.Sum(hour => hour.Cost);
                var withoutCost = group.Sum(hour => hour.MinutesWithoutCost);
                return new MemberProfitability(
                    group.Key,
                    rates.RoleOf(group.Key)?.Name,
                    group.Sum(hour => hour.Hour.Minutes),
                    valueAtRate,
                    cost,
                    withoutCost == 0 && valueAtRate is { } worth ? worth - cost : null,
                    withoutCost);
            })
            .ToList();
}
