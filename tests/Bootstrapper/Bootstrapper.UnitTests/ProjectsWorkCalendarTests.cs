using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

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
        var colombianDirectory = new Directory("CO");
        var colombia = new ProjectsWorkCalendar(colombianDirectory);
        var unitedStates = new ProjectsWorkCalendar(new Directory("US"));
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
        var colombia = new ProjectsWorkCalendar(new Directory("CO"));

        var days = await colombia.ListNonWorkingDaysAsync(
            Guid.CreateVersion7(), new DateOnly(2026, 12, 25), new DateOnly(2027, 1, 3), CancellationToken.None);

        Assert.Equal(
            [new(2026, 12, 25), new(2026, 12, 26), new(2026, 12, 27), new(2027, 1, 1), new(2027, 1, 2), new DateOnly(2027, 1, 3)],
            days);
    }

    [Fact]
    public async Task TheRangeCanEndOnTheLastDate()
    {
        var unitedStates = new ProjectsWorkCalendar(new Directory("US"));

        // Jueves y viernes, los dos últimos días que admite DateOnly.
        var days = await unitedStates.ListNonWorkingDaysAsync(
            Guid.CreateVersion7(), new DateOnly(9999, 12, 30), new DateOnly(9999, 12, 31), CancellationToken.None);

        Assert.Empty(days);
    }

    [Fact]
    public async Task ItFailsForATenantWithoutRegionalSettings()
    {
        var calendar = new ProjectsWorkCalendar(new Directory(null));

        await Assert.ThrowsAsync<InvalidOperationException>(() => calendar.ListNonWorkingDaysAsync(
            Guid.CreateVersion7(), new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2), CancellationToken.None));
    }

    private sealed class Directory(string? country) : ITenantDirectory
    {
        public int Lookups { get; private set; }

        public Task<TenantRegionalSettings?> GetRegionalSettingsAsync(TenantId tenantId, CancellationToken cancellationToken)
        {
            Lookups++;
            return Task.FromResult<TenantRegionalSettings?>(country is null
                ? null
                : new TenantRegionalSettings("America/Bogota", "dd/MM/yyyy", "COP", "es-CO", country));
        }

        public Task<string?> GetSlugAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetDisplayNameAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetTimeZoneAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetDefaultCurrencyAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Guid?> GetLogoFileIdAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TenantStatus?> GetStatusAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
