using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Cuándo vence un hito por fecha (spec 2026-12-22, tarjeta 640). «Hoy» es el 2027-03-31 y las fechas son literales: el <c>&lt;=</c>
/// es lo que recupera los días en que el proceso estuvo apagado.</summary>
public sealed class ProjectDateMilestoneTests
{
    private static readonly DateOnly Today = new(2027, 3, 31);

    [Theory]
    [InlineData(ProjectMilestoneTrigger.Date, 2027, 3, 30, true)]
    [InlineData(ProjectMilestoneTrigger.Date, 2027, 3, 31, true)]
    [InlineData(ProjectMilestoneTrigger.Date, 2027, 4, 1, false)]
    [InlineData(ProjectMilestoneTrigger.Approval, 2027, 3, 30, false)]
    [InlineData(ProjectMilestoneTrigger.PhaseDelivery, 2027, 3, 30, false)]
    [InlineData(ProjectMilestoneTrigger.Closing, 2027, 3, 31, false)]
    public void OnlyADateMilestoneOfTodayOrEarlierIsDue(ProjectMilestoneTrigger trigger, int year, int month, int day, bool expected) =>
        Assert.Equal(expected, ProjectDateMilestone.IsDue(trigger, new DateOnly(year, month, day), Today));

    [Fact]
    public void ADateMilestoneWithoutADateIsNotDue() =>
        Assert.False(ProjectDateMilestone.IsDue(ProjectMilestoneTrigger.Date, null, Today));
}
