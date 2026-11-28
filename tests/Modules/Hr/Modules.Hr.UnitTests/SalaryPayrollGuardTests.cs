using Modules.Hr.Application;
using Modules.Hr.Domain;
using static Modules.Hr.UnitTests.HrTestData;

namespace Modules.Hr.UnitTests;

/// <summary>
/// La regla de nómina aplicada a salarios y a las altas fechadas (spec 2026-11-28). Contrato del 2026-01-15 al 2026-07-14, con
/// salarios 01-15 y 04-01.
/// </summary>
public sealed class SalaryPayrollGuardTests
{
    private static readonly DateTimeOffset Later = Now.AddMinutes(5);

    private static (Employee Employee, SalaryRecord First, SalaryRecord Second) Scene(NewContract? contract = null)
    {
        var employee = Hire(contract);
        var id = SalaryRecordId.New();
        employee.AddSalary(
            employee.ActiveContract!.Id, id, new SalaryEntry(new DateOnly(2026, 4, 1), 2_800_000m, false, false), Floor2026, null, Later);
        var salaries = employee.ActiveContract.Salaries;
        return (employee, salaries.Single(record => record.Id != id), salaries.Single(record => record.Id == id));
    }

    private static FrozenPayrollPeriod Period(DateOnly start, DateOnly end, Guid? companyId = null) =>
        new(companyId ?? CompanyId, start, end);

    [Fact]
    public void ASalaryRulesUntilTheDayBeforeTheNext()
    {
        var (employee, first, second) = Scene();
        var contract = employee.ActiveContract!;

        Assert.Equal((new DateOnly(2026, 1, 15), (DateOnly?)new DateOnly(2026, 3, 31)), AssignmentPayrollGuard.RangeOf(contract, first));
        Assert.Equal((new DateOnly(2026, 4, 1), (DateOnly?)new DateOnly(2026, 7, 14)), AssignmentPayrollGuard.RangeOf(contract, second));
    }

    [Fact]
    public void TheLastSalaryOfAnOpenContractReachesEveryLaterPeriod()
    {
        var (employee, _, second) = Scene(Contract(Terms(duration: ContractDuration.Indefinite)));

        var range = AssignmentPayrollGuard.RangeOf(employee.ActiveContract!, second);

        Assert.Null(range.To);
        Assert.True(AssignmentPayrollGuard.Reaches(
            [Period(new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 15))], CompanyId, range.From, range.To));
    }

    [Fact]
    public void RewritingASalaryUsedByAFrozenPeriodIsRejectedWithTheSalaryCode()
    {
        var (employee, first, _) = Scene();
        var range = AssignmentPayrollGuard.RangeOf(employee.ActiveContract!, first);

        var exception = Rejects(() => AssignmentPayrollGuard.EnsureFree(
            [Period(new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 15))], CompanyId, range, HrErrorCodes.SalaryUsedByPayroll));

        Assert.Equal("hr.salary.used_by_payroll", exception.Code);
    }

    [Fact]
    public void RewritingASalaryWhoseDaysNoPeriodUsedIsAllowed()
    {
        var (employee, first, _) = Scene();
        var range = AssignmentPayrollGuard.RangeOf(employee.ActiveContract!, first);

        AssignmentPayrollGuard.EnsureFree(
            [Period(new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 15)), Period(new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 15), OtherCompanyId)],
            CompanyId,
            range,
            HrErrorCodes.SalaryUsedByPayroll);
    }

    // Un alta rige desde su fecha hasta el día anterior al siguiente, o hasta el fin del contrato: no basta mirar su día.
    [Fact]
    public void ASalaryAddedBeforeAFrozenPeriodWithNoRecordInBetweenIsRejected()
    {
        var (employee, _, second) = Scene();

        var exception = Rejects(() => AssignmentPayrollGuard.EnsureAddedFree(
            [Period(new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 15))], employee.ActiveContract!, second));

        Assert.Equal("hr.salary.used_by_payroll", exception.Code);
    }

    [Fact]
    public void AnAssignmentAddedBeforeAFrozenPeriodWithNoRecordInBetweenIsRejected()
    {
        var employee = Hire();
        var id = AssignmentRecordId.New();
        employee.AddAssignment(
            employee.ActiveContract!.Id,
            id,
            new AssignmentEntry(new DateOnly(2026, 4, 1), ManagerId, null, Warehouse.SiteId, Warehouse.Id),
            null,
            Later);
        var added = employee.ActiveContract.Assignments.Single(record => record.Id == id);

        var exception = Rejects(() => AssignmentPayrollGuard.EnsureAddedFree(
            [Period(new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 15))], employee.ActiveContract, added));

        Assert.Equal("hr.assignment.used_by_payroll", exception.Code);
    }

    [Fact]
    public void ASalaryAddedAfterTheLastFrozenPeriodPasses()
    {
        var (employee, _, second) = Scene();

        AssignmentPayrollGuard.EnsureAddedFree(
            [Period(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 15))], employee.ActiveContract!, second);
    }

    [Fact]
    public void ASalaryAddedWhileOnlyAnotherCompanyHasAFrozenPeriodPasses()
    {
        var (employee, _, second) = Scene();

        AssignmentPayrollGuard.EnsureAddedFree(
            [Period(new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 15), OtherCompanyId)], employee.ActiveContract!, second);
    }

    [Fact]
    public void ASalaryCanBeEditedOnlyInAnActiveContractWhoseDaysNoPeriodUsed()
    {
        var (employee, first, second) = Scene();
        var contract = employee.ActiveContract!;
        IReadOnlyList<FrozenPayrollPeriod> frozen = [Period(new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 15))];

        Assert.False(AssignmentPayrollGuard.CanEdit(contract, frozen, AssignmentPayrollGuard.RangeOf(contract, first)));
        Assert.True(AssignmentPayrollGuard.CanEdit(contract, frozen, AssignmentPayrollGuard.RangeOf(contract, second)));
        Assert.False(AssignmentPayrollGuard.CanEdit(contract, null, AssignmentPayrollGuard.RangeOf(contract, second)));
    }
}
