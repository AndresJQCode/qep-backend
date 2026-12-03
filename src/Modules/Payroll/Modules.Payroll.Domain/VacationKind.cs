namespace Modules.Payroll.Domain;

/// <summary>
/// Enjoyed: a range of rest days (CST art. 186). Compensated: a payment in money instead of the rest (CST art. 189), saved as a single
/// day, the payment date, that takes no days from anything.
/// </summary>
public enum VacationKind
{
    Enjoyed,
    Compensated,
}
