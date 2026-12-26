using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Los totales de los cobros por moneda (tarjeta 731): cada moneda se suma por su lado. Las cifras están hechas a mano.</summary>
public sealed class ProjectChargeTotalsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);

    private static ProjectCharge Charge(string currency, decimal @base, ProjectChargeStatus status, long number = 1)
    {
        if (status == ProjectChargeStatus.Draft)
        {
            return ProjectCharge.StartOutOfScopeDraft(
                Guid.CreateVersion7(), Guid.CreateVersion7(), number, "Fuera del alcance cotizado", currency, null, Now);
        }

        var charge = ProjectCharge.Mark(
            Guid.CreateVersion7(), Guid.CreateVersion7(), number, ProjectChargeKind.Milestone, "Anticipo", currency,
            new ProjectChargeAmounts(@base, 0m, @base, 0m), Guid.CreateVersion7(), null, Now);
        if (status is ProjectChargeStatus.Invoiced or ProjectChargeStatus.Paid)
        {
            charge.SetInvoice("FV-1", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Now);
        }

        if (status == ProjectChargeStatus.Paid)
        {
            charge.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 23), Now);
        }

        if (status == ProjectChargeStatus.Voided)
        {
            charge.Void("Se marcó por error", InvoiceGates.Of(), Now);
        }

        return charge;
    }

    [Fact]
    public void EachCurrencyIsAddedOnItsOwn()
    {
        var (own, others) = ProjectChargeTotals.ByCurrency(
            [
                Charge("COP", 1_000_000m, ProjectChargeStatus.Paid),
                Charge("COP", 500_000m, ProjectChargeStatus.Invoiced),
                Charge("USD", 300m, ProjectChargeStatus.Paid),
                Charge("USD", 200m, ProjectChargeStatus.Confirmed),
                Charge("EUR", 50m, ProjectChargeStatus.Voided),
            ],
            "COP");

        Assert.Equal(new ProjectCurrencyTotals("COP", 1_500_000m, 1_000_000m), own);
        Assert.Equal([new ProjectCurrencyTotals("USD", 500m, 300m)], others);
    }

    [Fact]
    public void TheBilledChargesOfACurrencyAddUpToItsTotal()
    {
        ProjectCharge[] charges =
        [
            Charge("COP", 1_000_000m, ProjectChargeStatus.Paid, number: 5),
            Charge("COP", 500_000m, ProjectChargeStatus.Confirmed, number: 4),
            Charge("USD", 300m, ProjectChargeStatus.Paid, number: 3),
            Charge("COP", 70_000m, ProjectChargeStatus.Voided, number: 2),
            Charge("COP", 0m, ProjectChargeStatus.Draft, number: 1),
        ];

        var billed = ProjectChargeTotals.BilledIn(charges, "COP");

        Assert.Equal([4L, 5L], billed.Select(charge => charge.Number));
        Assert.Equal(1_500_000m, billed.Sum(charge => charge.Base));
        Assert.Equal(1_500_000m, ProjectChargeTotals.ByCurrency(charges, "COP").Own.Charged);
    }
}
