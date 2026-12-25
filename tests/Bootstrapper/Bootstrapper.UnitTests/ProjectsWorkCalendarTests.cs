namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-25 (card 782): the non working days of the project schedule are Saturdays, Sundays and, for a Colombian tenant, the
/// national holidays (same rule as <c>SupportBusinessCalendar</c>).
/// </summary>
public sealed class ProjectsWorkCalendarTests
{
    [Fact]
    public async Task NonWorkingDaysAreWeekendsAndColombianHolidays()
    {
        var tenant = Guid.CreateVersion7();
        var colombianDirectory = new RegionalTenantDirectory("CO");
        var colombia = new ProjectsWorkCalendar(colombianDirectory);
        var unitedStates = new ProjectsWorkCalendar(new RegionalTenantDirectory("US"));
        var from = new DateOnly(2026, 12, 4);
        var through = new DateOnly(2026, 12, 14);

        var inColombia = await colombia.ListNonWorkingDaysAsync(tenant, from, through, CancellationToken.None);
        var inUnitedStates = await unitedStates.ListNonWorkingDaysAsync(tenant, from, through, CancellationToken.None);

        Assert.Equal(
            [new(2026, 12, 5), new(2026, 12, 6), new(2026, 12, 8), new(2026, 12, 12), new DateOnly(2026, 12, 13)],
            inColombia);
        Assert.Equal(
            [new(2026, 12, 5), new(2026, 12, 6), new(2026, 12, 12), new DateOnly(2026, 12, 13)],
            inUnitedStates);
        Assert.Equal(1, colombianDirectory.Lookups);
    }

    [Fact]
    public async Task TheRangeIsInclusiveAndCrossesTheYear()
    {
        var colombia = new ProjectsWorkCalendar(new RegionalTenantDirectory("CO"));

        var days = await colombia.ListNonWorkingDaysAsync(
            Guid.CreateVersion7(), new DateOnly(2026, 12, 25), new DateOnly(2027, 1, 3), CancellationToken.None);

        Assert.Equal(
            [new(2026, 12, 25), new(2026, 12, 26), new(2026, 12, 27), new(2027, 1, 1), new(2027, 1, 2), new DateOnly(2027, 1, 3)],
            days);
    }

    [Fact]
    public async Task TheRangeCanEndOnTheLastDate()
    {
        var unitedStates = new ProjectsWorkCalendar(new RegionalTenantDirectory("US"));

        // Jueves y viernes, los dos últimos días que admite DateOnly.
        var days = await unitedStates.ListNonWorkingDaysAsync(
            Guid.CreateVersion7(), new DateOnly(9999, 12, 30), new DateOnly(9999, 12, 31), CancellationToken.None);

        Assert.Empty(days);
    }

    [Fact]
    public async Task ItFailsForATenantWithoutRegionalSettings()
    {
        var calendar = new ProjectsWorkCalendar(new RegionalTenantDirectory(null));

        await Assert.ThrowsAsync<InvalidOperationException>(() => calendar.ListNonWorkingDaysAsync(
            Guid.CreateVersion7(), new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2), CancellationToken.None));
    }
}
