namespace Modules.Projects.Domain;

/// <summary>Por qué una hora reclamada por un borrador no se puede valorar (spec 2026-12-23, tarjeta 650). Viaja por nombre; una sola razón por
/// hora, en este orden.</summary>
public enum UnpriceableReason
{
    /// <summary>La persona no tiene rol en el equipo, o la configuración ya no conoce ese rol.</summary>
    NoRole,

    /// <summary>El rol no tiene tarifa en la moneda del proyecto (tarjeta 713).</summary>
    NoRate,

    /// <summary>La historia no tiene tipo de servicio, o la variante de ese tipo ya no está en el catálogo: no se sabe su IVA, y un 0 callado
    /// cobraría de menos.</summary>
    NoServiceType,
}

/// <summary>Una hora reclamada con lo que el cálculo necesita de su historia.</summary>
public sealed record ClaimedHour(
    Guid EntryId,
    Guid StoryId,
    int StoryNumber,
    string StoryTitle,
    Guid? EpicId,
    Guid MemberId,
    DateOnly Date,
    int Minutes,
    Guid? ServiceTypeId);

/// <summary>Un tipo de servicio cuya variante sigue en el catálogo, con la tasa de IVA de su producto (0 sin tasa).</summary>
public sealed record ChargeServiceType(Guid Id, string Name, int TaxPercentage);

/// <summary>Una fase del tablero con lo estimado y lo ya cobrado, en dinero antes de IVA. <c>EpicId</c> nulo es la fila de las horas sin épica.</summary>
public sealed record ChargePhaseInput(Guid? EpicId, string? Name, decimal? Estimated, decimal Billed);

public sealed record ChargeDraftLine(
    ClaimedHour Hour,
    Guid RoleId,
    string RoleName,
    decimal HourlyRate,
    ProjectRateSource RateSource,
    ChargeServiceType ServiceType,
    int TaxPercentage,
    decimal Value,
    bool Late,
    bool Included);

public sealed record UnpriceableHour(ClaimedHour Hour, UnpriceableReason Reason);

public sealed record ChargeDraftPhase(
    Guid? EpicId, string? Name, decimal? Estimated, decimal Billed, decimal ThisCharge, decimal? Percent, bool OverEstimate);

public sealed record ChargeDraftTax(int TaxPercentage, decimal Base, decimal TaxAmount);

/// <summary>Lo que un borrador de cobro dice hoy. No se guarda: se calcula en cada lectura (<see cref="ChargeDraftCalculator"/>).</summary>
public sealed record ProjectChargeDraft(
    IReadOnlyList<ChargeDraftLine> Lines,
    IReadOnlyList<UnpriceableHour> Unpriceable,
    IReadOnlyList<ChargeDraftPhase> Phases,
    IReadOnlyList<ChargeDraftTax> Taxes,
    ProjectChargeAmounts Amounts);

/// <summary>
/// El cálculo de un borrador de cobro (spec 2026-12-23, tarjeta 650): función pura, el único sitio de estas sumas. Cada registro se valora y se
/// redondea por separado (<see cref="HourValue"/>); el IVA se calcula por tipo de servicio sobre la suma de sus líneas y el total suma esos
/// valores. Lo que no se puede valorar no entra al total, ni las líneas que la persona desmarcó (tarjeta 651): ésas salen con
/// <c>Included</c> en <c>false</c>.
/// </summary>
public static class ChargeDraftCalculator
{
    public static ProjectChargeDraft Compute(
        IReadOnlyList<ClaimedHour> hours,
        IReadOnlySet<Guid> excluded,
        ProjectMemberRates rates,
        IReadOnlyDictionary<Guid, ChargeServiceType> serviceTypes,
        bool itemizesVat,
        DateOnly periodFrom,
        IReadOnlyList<ChargePhaseInput> phases)
    {
        ArgumentNullException.ThrowIfNull(hours);
        ArgumentNullException.ThrowIfNull(excluded);
        ArgumentNullException.ThrowIfNull(rates);
        ArgumentNullException.ThrowIfNull(serviceTypes);
        ArgumentNullException.ThrowIfNull(phases);

        var lines = new List<ChargeDraftLine>();
        var unpriceable = new List<UnpriceableHour>();
        foreach (var hour in hours)
        {
            var role = rates.RoleOf(hour.MemberId);
            if (role is null)
            {
                unpriceable.Add(new UnpriceableHour(hour, UnpriceableReason.NoRole));
            }
            else if (role.HourlyRate is not { } rate)
            {
                unpriceable.Add(new UnpriceableHour(hour, UnpriceableReason.NoRate));
            }
            else if (hour.ServiceTypeId is not { } typeId || !serviceTypes.TryGetValue(typeId, out var type))
            {
                unpriceable.Add(new UnpriceableHour(hour, UnpriceableReason.NoServiceType));
            }
            else
            {
                lines.Add(new ChargeDraftLine(
                    hour,
                    role.RoleId,
                    role.Name,
                    rate,
                    role.Source,
                    type,
                    itemizesVat ? type.TaxPercentage : 0,
                    HourValue.Of(hour.Minutes, rate),
                    hour.Date < periodFrom,
                    !excluded.Contains(hour.EntryId)));
            }
        }

        var included = lines.Where(line => line.Included).ToList();
        var taxes = TaxesOf(included);
        var taxable = taxes.Where(tax => tax.TaxPercentage > 0).Sum(tax => tax.Base);
        var exempt = taxes.Where(tax => tax.TaxPercentage == 0).Sum(tax => tax.Base);
        var amounts = new ProjectChargeAmounts(taxable + exempt, taxable, exempt, taxes.Sum(tax => tax.TaxAmount));

        return new ProjectChargeDraft(lines, unpriceable, PhasesOf(phases, included), taxes, amounts);
    }

    /// <summary>El IVA de unas líneas ya incluidas: se calcula por tipo de servicio sobre la suma de sus valores y se agrupa por tasa. La
    /// usan el borrador y lo que se lee de un cobro confirmado.</summary>
    public static IReadOnlyList<ChargeDraftTax> TaxesOf(IEnumerable<ChargeDraftLine> includedLines)
    {
        ArgumentNullException.ThrowIfNull(includedLines);
        var byType = includedLines
            .GroupBy(line => line.ServiceType.Id)
            .Select(group =>
            {
                var percentage = group.First().TaxPercentage;
                var amount = group.Sum(line => line.Value);
                return new ChargeDraftTax(percentage, amount, Math.Round(amount * percentage / 100m, 2, MidpointRounding.AwayFromZero));
            })
            .ToList();
        return byType
            .GroupBy(tax => tax.TaxPercentage)
            .OrderBy(group => group.Key)
            .Select(group => new ChargeDraftTax(group.Key, group.Sum(tax => tax.Base), group.Sum(tax => tax.TaxAmount)))
            .ToList();
    }

    private static List<ChargeDraftPhase> PhasesOf(IReadOnlyList<ChargePhaseInput> phases, List<ChargeDraftLine> lines)
    {
        var thisCharge = lines
            .GroupBy(line => line.Hour.EpicId ?? Guid.Empty)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Value));
        var rows = phases.Where(phase => phase.EpicId is not null).ToList();
        var loose = phases.FirstOrDefault(phase => phase.EpicId is null) ?? new ChargePhaseInput(null, null, null, 0m);
        // La fila sin épica sólo sale si hay algo que mostrar.
        if (loose.Estimated is not null || loose.Billed != 0m || thisCharge.ContainsKey(Guid.Empty))
        {
            rows.Add(loose);
        }

        return rows
            .Select(phase =>
            {
                var current = thisCharge.GetValueOrDefault(phase.EpicId ?? Guid.Empty);
                var spent = phase.Billed + current;
                decimal? percent = phase.Estimated is { } estimated && estimated != 0m
                    ? Math.Round(spent / estimated * 100m, 2, MidpointRounding.AwayFromZero)
                    : null;
                return new ChargeDraftPhase(
                    phase.EpicId, phase.Name, phase.Estimated, phase.Billed, current, percent,
                    phase.Estimated is { } limit && spent > limit);
            })
            .ToList();
    }
}
