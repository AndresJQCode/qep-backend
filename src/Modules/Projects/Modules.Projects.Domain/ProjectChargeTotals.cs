namespace Modules.Projects.Domain;

/// <summary>Las dos sumas antes de IVA que comparten el plan de cobro y la rentabilidad (spec 2026-12-23, tarjeta 673): lo cobrable o cobrado y lo
/// acordado. Viven aquí para que no se escriban dos veces.</summary>
public static class ProjectChargeTotals
{
    /// <summary>La base de los cobros <c>Confirmed</c>, <c>Invoiced</c> y <c>Paid</c> (<see cref="TimeEntryBilling.BilledStatuses"/>), de cualquier
    /// clase. Las bases ya vienen sin el anticipo descontado y la del anticipo es completa: sumarlas no lo cuenta dos veces.</summary>
    public static decimal Billed(IEnumerable<ProjectCharge> charges) =>
        charges.Where(charge => TimeEntryBilling.BilledStatuses.Contains(charge.Status)).Sum(charge => charge.Base);

    /// <summary>La base de los hitos del plan más la del soporte.</summary>
    public static decimal Agreed(IEnumerable<decimal> milestoneBases, decimal? supportBase) => milestoneBases.Sum() + (supportBase ?? 0m);
}
