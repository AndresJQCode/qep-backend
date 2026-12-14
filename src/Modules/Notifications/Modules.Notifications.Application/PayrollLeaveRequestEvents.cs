namespace Modules.Notifications.Application;

/// <summary>
/// The two events Payroll writes to the outbox for a leave request (spec Payroll 2026-12-14). Notifications does not reference Payroll, so
/// the names are kept here once, for the bell and for the two email workers.
/// </summary>
public static class PayrollLeaveRequestEvents
{
    public const string Submitted = "payroll.leave-request.submitted.v1";

    public const string Reviewed = "payroll.leave-request.reviewed.v1";
}
