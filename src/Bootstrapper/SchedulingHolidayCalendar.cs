using BuildingBlocks.Domain.Calendar;
using Modules.Scheduling.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// Los festivos de la Agenda (spec 2026-11-21, D-10). En un tenant de Colombia son los nacionales de <see cref="ColombianHolidays"/> (vía
/// <see cref="HolidayCalendar"/>, en BuildingBlocks.Domain); el adaptador está en Bootstrapper porque lee el país de Tenancy. En cualquier
/// otro país no se cierra nada. Mismo criterio que <c>SupportBusinessCalendar</c>.
/// </summary>
internal static class SchedulingHolidays
{
    public static IReadOnlySet<DateOnly> Between(string? country, DateOnly from, DateOnly to)
    {
        return HolidayCalendar.IsColombia(country) ? HolidayCalendar.Between(from, to) : new HashSet<DateOnly>();
    }
}

/// <summary>Lee el país de los ajustes regionales del tenant. Un tenant sin ajustes falla en vez de adivinar el país: sólo pasa con el
/// stub de desarrollo, y una agenda sin sus festivos cerraría mal sin avisar.</summary>
internal sealed class SchedulingHolidayCalendar(ITenantDirectory tenants) : ISchedulingHolidayCalendar
{
    public async Task<IReadOnlySet<DateOnly>> HolidaysAsync(
        Guid tenantId, DateOnly firstDay, DateOnly lastDay, CancellationToken cancellationToken)
    {
        var regional = await tenants.GetRegionalSettingsAsync(new TenantId(tenantId), cancellationToken)
            ?? throw new InvalidOperationException($"Tenant '{tenantId}' has no regional settings.");

        return SchedulingHolidays.Between(regional.Country, firstDay, lastDay);
    }
}
