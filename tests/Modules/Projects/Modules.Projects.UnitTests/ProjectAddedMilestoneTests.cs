using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El hito de una fase opcional agregada después y cómo se une al plan (spec 2026-12-23, tarjeta 670). Los montos y porcentajes son los
/// literales de la tarjeta (5, 5 y 2), escritos a mano.</summary>
public sealed class ProjectAddedMilestoneTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Project = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid Phase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    private static ProjectsBillingMilestone Approved(string name, decimal? percent, decimal amount, ProjectMilestoneTrigger trigger) =>
        new(Guid.CreateVersion7(), name, trigger, null, null, percent, new ProjectsBillingAmounts(amount, amount, 0m, amount * 19m / 100m, null));

    private static ProjectsBillingPlan Plan(params ProjectsBillingMilestone[] milestones) =>
        new(ProjectBillingMode.Fixed, "COP", true, milestones, null, [], null, null, 0);

    private static ProjectsBillingPlan FiveAndFive() => Plan(
        Approved("Anticipo", 50m, 5m, ProjectMilestoneTrigger.Approval),
        Approved("Cierre", 50m, 5m, ProjectMilestoneTrigger.Closing));

    private static ProjectAddedMilestone Added(decimal amount, OptionalPhasePaymentPlan paymentPlan, int minutes = 0) =>
        ProjectAddedMilestone.Create(
            Tenant, Project, Phase, "Integraciones", paymentPlan, new ProjectChargeAmounts(amount, amount, 0m, amount * 19m / 100m),
            Now.AddMinutes(minutes));

    private static IEnumerable<decimal> Bases(ProjectsBillingPlan plan) => plan.Milestones.Select(milestone => milestone.Amounts.Base);

    private static IEnumerable<decimal?> Percents(ProjectsBillingPlan plan) => plan.Milestones.Select(milestone => milestone.Percent);

    [Fact]
    public void AFixedAmountIsAppendedAndKeepsTheAgreedPercents()
    {
        var merged = ProjectAddedMilestonePlan.Merge(FiveAndFive(), [Added(2m, OptionalPhasePaymentPlan.FixedAmount)]);

        Assert.Equal([5m, 5m, 2m], Bases(merged));
        Assert.Equal([50m, 50m, null], Percents(merged));
    }

    [Fact]
    public void RecalculatingOnlyChangesThePercentsAndTheyAddUpTo100()
    {
        var plan = FiveAndFive();

        var merged = ProjectAddedMilestonePlan.Merge(plan, [Added(2m, OptionalPhasePaymentPlan.RecalculatePercentages)]);

        Assert.Equal([41.66m, 41.67m, 16.67m], Percents(merged));
        Assert.Equal(100m, Percents(merged).Sum());
        Assert.Equal(plan.Milestones.Select(milestone => milestone.Amounts), merged.Milestones.Take(2).Select(milestone => milestone.Amounts));
        Assert.Equal(new ProjectsBillingAmounts(2m, 2m, 0m, 0.38m, null), merged.Milestones[2].Amounts);
    }

    [Fact]
    public void RecalculatingAlsoShowsThePercentOfAnApprovedAmount()
    {
        var plan = Plan(
            Approved("Por monto", null, 5m, ProjectMilestoneTrigger.Approval),
            Approved("Cierre", 50m, 5m, ProjectMilestoneTrigger.Closing));

        var merged = ProjectAddedMilestonePlan.Merge(plan, [Added(2m, OptionalPhasePaymentPlan.RecalculatePercentages)]);

        Assert.Equal([41.66m, 41.67m, 16.67m], Percents(merged));
    }

    // Un hito del líder puede traer el id de una fase opcional aceptada, que también nombra el suyo: la API lo admite y la vista no se cae.
    [Fact]
    public void TwoApprovedMilestonesWithTheSameIdAreSharedByPosition()
    {
        var leader = Approved("Anticipo", 50m, 5m, ProjectMilestoneTrigger.Approval);
        var plan = Plan(leader, Approved("Integraciones opcionales", 50m, 5m, ProjectMilestoneTrigger.Closing) with { Id = leader.Id });

        var merged = ProjectAddedMilestonePlan.Merge(plan, [Added(2m, OptionalPhasePaymentPlan.RecalculatePercentages)]);

        Assert.Equal([41.66m, 41.67m, 16.67m], Percents(merged));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void AFixedAmountStaysOutOfAnotherPhaseRecalculation(int minutes)
    {
        var recalculated = Added(2m, OptionalPhasePaymentPlan.RecalculatePercentages);
        var fixedAmount = Added(3m, OptionalPhasePaymentPlan.FixedAmount, minutes);
        ProjectAddedMilestone[] added = minutes < 0 ? [fixedAmount, recalculated] : [recalculated, fixedAmount];

        var merged = ProjectAddedMilestonePlan.Merge(FiveAndFive(), added);

        var percents = merged.Milestones.ToDictionary(milestone => milestone.Id, milestone => milestone.Percent);
        Assert.Equal([41.66m, 41.67m], Percents(merged).Take(2));
        Assert.Equal(16.67m, percents[recalculated.Id]);
        Assert.Null(percents[fixedAmount.Id]);
    }

    [Fact]
    public void TheAddedMilestoneIsNeitherAnAdvanceNorDated()
    {
        var added = Added(2m, OptionalPhasePaymentPlan.FixedAmount);

        var merged = ProjectAddedMilestonePlan.Merge(FiveAndFive(), [added]);

        var milestone = merged.Milestones[2];
        Assert.Equal((added.Id, "Integraciones"), (milestone.Id, milestone.Name));
        Assert.NotEqual(Phase, milestone.Id);
        Assert.Equal(ProjectMilestoneTrigger.PhaseDelivery, milestone.Trigger);
        Assert.Equal(Phase, milestone.PhaseId);
        Assert.Null(milestone.Date);
        Assert.Equal(["Anticipo"], merged.AdvanceMilestones.Select(advance => advance.Name));
    }

    [Theory]
    [InlineData("Integraciones", 10, 6, 3)]
    [InlineData("Integraciones", -1, -1, 0)]
    [InlineData("  ", 10, 10, 0)]
    public void InvalidAmountsAreRejected(string name, int amount, int taxable, int exempt) =>
        Assert.ThrowsAny<ArgumentException>(() => ProjectAddedMilestone.Create(
            Tenant, Project, Phase, name, OptionalPhasePaymentPlan.FixedAmount,
            new ProjectChargeAmounts(amount, taxable, exempt, 0m), Now));
}
