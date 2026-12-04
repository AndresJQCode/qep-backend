namespace Modules.Payroll.Domain;

public readonly record struct AbsenceId(Guid Value)
{
    public static AbsenceId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
