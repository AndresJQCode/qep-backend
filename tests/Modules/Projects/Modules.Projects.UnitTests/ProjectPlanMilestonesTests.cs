using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Qué hitos del plan cobra un hecho: la entrega de una fase (tarjeta 802) o el cierre (tarjeta 804).</summary>
public sealed class ProjectPlanMilestonesTests
{
    private static readonly Guid PhaseA = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid PhaseB = Guid.Parse("01900000-0000-7000-8000-000000000c02");

    private static ProjectsBillingMilestone Milestone(
        string name, ProjectMilestoneTrigger trigger, Guid? phaseId = null, Guid? id = null) =>
        new(id ?? Guid.CreateVersion7(), name, trigger, phaseId, null, null, new ProjectsBillingAmounts(1000m, 1000m, 0m, 190m, null));

    private static ProjectsBillingPlan Plan(params ProjectsBillingMilestone[] milestones) =>
        new(ProjectBillingMode.Fixed, "COP", false, milestones, null, [], null, null, 0);

    private static List<string> NamesOf(ProjectsBillingPlan plan, Guid phaseId) =>
        ProjectPlanMilestones.OfPhase(plan, phaseId).Select(milestone => milestone.Name).ToList();

    [Fact]
    public void OnlyTheDeliveryMilestonesOfThePhaseAreTaken()
    {
        var plan = Plan(
            Milestone("Anticipo", ProjectMilestoneTrigger.Approval),
            Milestone("Entrega 1", ProjectMilestoneTrigger.PhaseDelivery, PhaseA),
            Milestone("Cierre", ProjectMilestoneTrigger.Closing),
            Milestone("Corte", ProjectMilestoneTrigger.Date),
            Milestone("Entrega de otra", ProjectMilestoneTrigger.PhaseDelivery, PhaseB),
            Milestone("Entrega sin fase", ProjectMilestoneTrigger.PhaseDelivery),
            Milestone("Entrega 2", ProjectMilestoneTrigger.PhaseDelivery, PhaseA));

        Assert.Equal(["Entrega 1", "Entrega 2"], NamesOf(plan, PhaseA));
    }

    // Marcar a mano toma el primero de un id repetido: la entrega cobra el mismo, no otro que comparta id.
    [Fact]
    public void ARepeatedIdIsTheFirstOfThePlan()
    {
        var repeated = Guid.CreateVersion7();
        var plan = Plan(
            Milestone("Del líder", ProjectMilestoneTrigger.PhaseDelivery, PhaseA, repeated),
            Milestone("De la fase B", ProjectMilestoneTrigger.PhaseDelivery, PhaseB, repeated));

        Assert.Equal(["Del líder"], NamesOf(plan, PhaseA));
        Assert.Empty(NamesOf(plan, PhaseB));
    }

    [Fact]
    public void OnlyTheClosingMilestonesAreTaken()
    {
        var repeated = Guid.CreateVersion7();
        var plan = Plan(
            Milestone("Anticipo", ProjectMilestoneTrigger.Approval, id: repeated),
            Milestone("Saldo", ProjectMilestoneTrigger.Closing),
            Milestone("Corte", ProjectMilestoneTrigger.Date),
            Milestone("Entrega", ProjectMilestoneTrigger.PhaseDelivery, PhaseA),
            Milestone("Retenido", ProjectMilestoneTrigger.Closing),
            // Comparte id con el anticipo: marcar a mano toma el primero del plan, así que éste no es de cierre.
            Milestone("Del líder", ProjectMilestoneTrigger.Closing, id: repeated));

        Assert.Equal(["Saldo", "Retenido"], ProjectPlanMilestones.OfClosing(plan).Select(milestone => milestone.Name));
    }

    [Fact]
    public void AnAddedOptionalPhaseBringsItsMilestone()
    {
        var added = ProjectAddedMilestone.Create(
            Guid.CreateVersion7(), Guid.CreateVersion7(), PhaseB, "Capacitación", OptionalPhasePaymentPlan.FixedAmount,
            new ProjectChargeAmounts(2000m, 2000m, 0m, 380m), new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero));
        var plan = ProjectAddedMilestonePlan.Merge(
            Plan(Milestone("Entrega 1", ProjectMilestoneTrigger.PhaseDelivery, PhaseA)), [added]);

        var milestone = Assert.Single(ProjectPlanMilestones.OfPhase(plan, PhaseB));

        Assert.Equal(added.Id, milestone.Id);
        Assert.Equal("Capacitación", milestone.Name);
    }
}
