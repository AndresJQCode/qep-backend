namespace Modules.Projects.Domain;

/// <summary>Lo cobrable o cobrado y lo pagado, antes de IVA, en una moneda (tarjeta 731).</summary>
public sealed record ProjectCurrencyTotals(string Currency, decimal Charged, decimal Paid);

/// <summary>Las dos sumas antes de IVA que comparten el plan de cobro y la rentabilidad (spec 2026-12-23, tarjeta 673): lo cobrable o cobrado y lo
/// acordado. La rentabilidad además lista con <see cref="BilledIn"/> los cobros que forman lo cobrado. Viven aquí para que no se escriban dos
/// veces.</summary>
public static class ProjectChargeTotals
{
    /// <summary>La base de los cobros <c>Confirmed</c>, <c>Invoiced</c> y <c>Paid</c> (<see cref="TimeEntryBilling.BilledStatuses"/>), de cualquier
    /// clase. Las bases ya vienen sin el anticipo descontado y la del anticipo es completa: sumarlas no lo cuenta dos veces.</summary>
    public static decimal Billed(IEnumerable<ProjectCharge> charges) =>
        charges.Where(IsBilled).Sum(charge => charge.Base);

    /// <summary>Los cobros que suman en <c>Charged</c> de <paramref name="currency"/>, por número.</summary>
    public static IReadOnlyList<ProjectCharge> BilledIn(IEnumerable<ProjectCharge> charges, string currency)
    {
        ArgumentNullException.ThrowIfNull(charges);
        return charges
            .Where(charge => string.Equals(charge.Currency, currency, StringComparison.Ordinal) && IsBilled(charge))
            .OrderBy(charge => charge.Number)
            .ToList();
    }

    private static bool IsBilled(ProjectCharge charge) => TimeEntryBilling.BilledStatuses.Contains(charge.Status);

    /// <summary>Los totales de <paramref name="currency"/> y, aparte, los de cada otra moneda que tenga algo cobrable o pagado, por código. Es el
    /// único sitio que agrupa los cobros por moneda (tarjeta 731): un monto de otra moneda no se suma ni se convierte.</summary>
    public static (ProjectCurrencyTotals Own, IReadOnlyList<ProjectCurrencyTotals> Others) ByCurrency(
        IEnumerable<ProjectCharge> charges, string currency)
    {
        ArgumentNullException.ThrowIfNull(charges);
        var byCurrency = charges.ToLookup(charge => charge.Currency, StringComparer.Ordinal);
        var others = byCurrency
            .Where(group => group.Key != currency)
            .Select(group => TotalsOf(group.Key, group))
            .Where(totals => totals.Charged != 0m || totals.Paid != 0m)
            .OrderBy(totals => totals.Currency, StringComparer.Ordinal)
            .ToList();
        return (TotalsOf(currency, byCurrency[currency]), others);
    }

    private static ProjectCurrencyTotals TotalsOf(string currency, IEnumerable<ProjectCharge> charges)
    {
        var list = charges.ToList();
        return new ProjectCurrencyTotals(
            currency, Billed(list), list.Where(charge => charge.Status == ProjectChargeStatus.Paid).Sum(charge => charge.Base));
    }

    /// <summary>La base de los hitos del plan más la del soporte.</summary>
    public static decimal Agreed(IEnumerable<decimal> milestoneBases, decimal? supportBase) => milestoneBases.Sum() + (supportBase ?? 0m);
}
