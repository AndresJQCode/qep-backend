using BuildingBlocks.Domain.Calendar;
using Modules.Payroll.Application;

namespace Bootstrapper;

/// <summary>
/// The holidays of Payroll: always the Colombian national ones (<see cref="ColombianHolidays"/>, shared in BuildingBlocks.Domain through
/// <see cref="HolidayCalendar"/>). Unlike <c>SchedulingHolidays</c> it skips the country check: payroll is Colombian law whatever the tenant says.
/// </summary>
internal sealed class PayrollHolidayCalendar : IPayrollHolidayCalendar
{
    public Task<IReadOnlySet<DateOnly>> HolidaysAsync(DateOnly firstDay, DateOnly lastDay, CancellationToken cancellationToken) =>
        Task.FromResult(Between(firstDay, lastDay));

    internal static IReadOnlySet<DateOnly> Between(DateOnly from, DateOnly to) => HolidayCalendar.Between(from, to);
}
