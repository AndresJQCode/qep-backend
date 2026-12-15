namespace Modules.Payroll.Domain;

public readonly record struct VacationBalanceId(Guid Value)
{
    public static VacationBalanceId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
