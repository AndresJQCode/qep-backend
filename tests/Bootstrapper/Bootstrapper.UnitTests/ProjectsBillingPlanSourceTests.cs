using ProjectsTrigger = Modules.Projects.Domain.ProjectMilestoneTrigger;
using QuotationsTrigger = Modules.Quotations.Domain.ProjectMilestoneTrigger;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Tarjeta 681: el adaptador del plan de cobro traduce el disparador de un hito de Quotations al de Projects por nombre. El esperado de cada
/// valor está escrito a mano; un valor nuevo de Quotations deja roja <see cref="EveryQuotationTriggerIsCoveredByTheTable"/> hasta que alguien
/// decida a cuál de Projects va, y un renombre no compila en el <c>switch</c> del adaptador.
/// </summary>
public sealed class ProjectsBillingPlanSourceTests
{
    public static TheoryData<QuotationsTrigger, ProjectsTrigger> Expected => new()
    {
        { QuotationsTrigger.Approval, ProjectsTrigger.Approval },
        { QuotationsTrigger.PhaseDelivery, ProjectsTrigger.PhaseDelivery },
        { QuotationsTrigger.Closing, ProjectsTrigger.Closing },
        { QuotationsTrigger.Date, ProjectsTrigger.Date },
    };

    [Fact]
    public void EveryQuotationTriggerIsCoveredByTheTable() =>
        Assert.Equal(
            [.. Enum.GetValues<QuotationsTrigger>().Order()],
            [.. Expected.Select(row => row.Data.Item1).Order()]);

    [Theory]
    [MemberData(nameof(Expected))]
    public void EveryQuotationTriggerMapsToItsOwn(QuotationsTrigger trigger, ProjectsTrigger expected) =>
        Assert.Equal(expected, ProjectsBillingPlanSource.TriggerOf(trigger));

    [Fact]
    public void AnUnknownTriggerFailsLoudly() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ProjectsBillingPlanSource.TriggerOf((QuotationsTrigger)99));
}
