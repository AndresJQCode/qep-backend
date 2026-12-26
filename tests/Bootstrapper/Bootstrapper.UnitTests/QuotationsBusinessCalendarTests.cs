namespace Bootstrapper.UnitTests;

/// <summary>
/// Los días hábiles del aviso de «sin respuesta» (spec 796, R2): la misma regla que Soporte y RRHH, lunes a viernes sin los festivos
/// cuando el país de la empresa es Colombia.
/// </summary>
public sealed class QuotationsBusinessCalendarTests
{
    // 2026-12-04 es viernes; el 8 de diciembre es festivo en Colombia.
    private static readonly DateOnly Friday = new(2026, 12, 4);

    [Fact]
    public async Task FiveBusinessDaysSkipWeekendsAndColombianHolidays()
    {
        var tenant = Guid.CreateVersion7();
        var colombia = new QuotationsBusinessCalendar(new RegionalTenantDirectory("CO"));
        var unitedStates = new QuotationsBusinessCalendar(new RegionalTenantDirectory("US"));

        var inColombia = await colombia.AddBusinessDaysAsync(tenant, [Friday], 5, CancellationToken.None);
        var inUnitedStates = await unitedStates.AddBusinessDaysAsync(tenant, [Friday], 5, CancellationToken.None);

        Assert.Equal(new DateOnly(2026, 12, 14), inColombia[Friday]);
        Assert.Equal(new DateOnly(2026, 12, 11), inUnitedStates[Friday]);
    }

    [Fact]
    public async Task SeveralDatesReadTheCountryOnce()
    {
        var directory = new RegionalTenantDirectory("CO");
        var calendar = new QuotationsBusinessCalendar(directory);

        var due = await calendar.AddBusinessDaysAsync(
            Guid.CreateVersion7(), [Friday, Friday.AddDays(3), Friday], 1, CancellationToken.None);

        Assert.Equal(1, directory.Lookups);
        Assert.Equal(2, due.Count);
        Assert.Equal(new DateOnly(2026, 12, 7), due[Friday]);
        Assert.Equal(new DateOnly(2026, 12, 9), due[Friday.AddDays(3)]);
    }

    [Fact]
    public async Task ItFailsForATenantWithoutRegionalSettings()
    {
        var calendar = new QuotationsBusinessCalendar(new RegionalTenantDirectory(null));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            calendar.AddBusinessDaysAsync(Guid.CreateVersion7(), [Friday], 5, CancellationToken.None));
    }
}
