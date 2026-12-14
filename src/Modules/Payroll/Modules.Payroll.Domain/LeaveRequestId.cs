namespace Modules.Payroll.Domain;

public readonly record struct LeaveRequestId(Guid Value)
{
    public static LeaveRequestId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
