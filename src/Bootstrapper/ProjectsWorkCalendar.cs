using Modules.Projects.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// The non working days of the project schedule (spec 2026-12-25, card 782). It reuses <see cref="SupportBusinessCalendar"/> instead of
/// copying the rule, and does not depend on the tenant having Hr or Support enabled. The country is read once per call. A tenant without
/// regional settings fails instead of guessing it, like <see cref="HrBusinessCalendarSource"/>.
/// </summary>
internal sealed class ProjectsWorkCalendar(ITenantDirectory tenants) : IProjectsWorkCalendar
{
    public async Task<IReadOnlyList<DateOnly>> ListNonWorkingDaysAsync(
        Guid tenantId, DateOnly from, DateOnly through, CancellationToken cancellationToken)
    {
        var regional = await tenants.GetRegionalSettingsAsync(new TenantId(tenantId), cancellationToken)
            ?? throw new InvalidOperationException($"Tenant '{tenantId}' has no regional settings.");
        var calendar = SupportBusinessCalendar.From(regional.Country);

        var days = new List<DateOnly>();
        // Por número de día: AddDays lanzaría al pasar del último día de DateOnly.
        for (var number = from.DayNumber; number <= through.DayNumber; number++)
        {
            var day = DateOnly.FromDayNumber(number);
            if (!calendar.IsBusinessDay(day))
            {
                days.Add(day);
            }
        }

        return days;
    }
}
