namespace Modules.Payroll.Application;

/// <summary>
/// Colombian national holidays, always: payroll is Colombian law, so unlike the Agenda the tenant's country is never read. The adapter
/// lives in Bootstrapper, the composition root, and takes the days from <c>HolidayCalendar</c> in BuildingBlocks.Domain.
/// </summary>
public interface IPayrollHolidayCalendar
{
    Task<IReadOnlySet<DateOnly>> HolidaysAsync(DateOnly firstDay, DateOnly lastDay, CancellationToken cancellationToken);
}
