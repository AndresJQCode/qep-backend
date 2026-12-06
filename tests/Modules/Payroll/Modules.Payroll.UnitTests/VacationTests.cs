using Modules.Payroll.Domain;

namespace Modules.Payroll.UnitTests;

public sealed class VacationTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    private static readonly Guid Employee = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddHours(2);

    private static readonly DateOnly Start = new(2026, 12, 14);
    private static readonly DateOnly End = new(2027, 1, 5);

    private static Vacation Qep() => Vacation.Create(
        VacationId.New(), Tenant, Company, Employee, VacationOrigin.Qep, Start, End, 15, new DateOnly(2027, 1, 6), null, [], T0);

    [Fact]
    public void CreateKeepsWhatItWasGiven()
    {
        var id = VacationId.New();
        var months = new[] { new ExternalVacationMonth(new DateOnly(2026, 12, 1), 900_000m, 36_000m, 36_000m, 0m) };

        var vacation = Vacation.Create(
            id, Tenant, Company, Employee, VacationOrigin.External, Start, End, 14, new DateOnly(2027, 1, 6), 2_800_000m, months, T0);

        Assert.Equal(id, vacation.Id);
        Assert.Equal((Tenant, Company, Employee), (vacation.TenantId, vacation.CompanyId, vacation.EmployeeId));
        Assert.Equal(VacationOrigin.External, vacation.Origin);
        Assert.Equal((Start, End), (vacation.StartDate, vacation.EndDate));
        Assert.Equal(14, vacation.BusinessDays);
        Assert.Equal(new DateOnly(2027, 1, 6), vacation.ReturnDate);
        Assert.Equal(2_800_000m, vacation.PreviousMonthIbc);
        Assert.Equal(months, vacation.ExternalMonths);
        Assert.Equal(1, vacation.Version);
        Assert.Equal((T0, T0), (vacation.CreatedAt, vacation.UpdatedAt));
    }

    [Fact]
    public void UpdateBumpsTheVersion()
    {
        var vacation = Qep();

        vacation.Update(VacationOrigin.Qep, Start, new DateOnly(2027, 1, 8), 17, new DateOnly(2027, 1, 12), 2_900_000m, [], T1);

        Assert.Equal(2, vacation.Version);
        Assert.Equal(new DateOnly(2027, 1, 8), vacation.EndDate);
        Assert.Equal(17, vacation.BusinessDays);
        Assert.Equal(2_900_000m, vacation.PreviousMonthIbc);
        Assert.Equal((T0, T1), (vacation.CreatedAt, vacation.UpdatedAt));
    }

    [Fact]
    public void TheMonthsListIsCopiedOnCreateAndUpdate()
    {
        // The caller keeps editing its own list (a request body); what was saved must not move with it.
        var typed = new List<ExternalVacationMonth> { new(new DateOnly(2026, 12, 1), 900_000m, 36_000m, 36_000m, 0m) };
        var vacation = Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.External, Start, End, 14, new DateOnly(2027, 1, 6), 2_800_000m, typed, T0);
        typed.Add(new ExternalVacationMonth(new DateOnly(2027, 1, 1), null, 0m, 0m, 0m));
        Assert.Single(vacation.ExternalMonths);

        var updated = new List<ExternalVacationMonth> { new(new DateOnly(2026, 12, 1), null, 0m, 0m, 0m) };
        vacation.Update(VacationOrigin.External, Start, End, 14, new DateOnly(2027, 1, 6), 2_800_000m, updated, T1);
        updated.Clear();
        Assert.Single(vacation.ExternalMonths);
    }

    [Fact]
    public void QepCannotCarryExternalMonths()
    {
        var months = new[] { new ExternalVacationMonth(new DateOnly(2026, 12, 1), null, 0m, 0m, 0m) };

        Assert.Throws<ArgumentException>(() => Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.Qep, Start, End, 15, new DateOnly(2027, 1, 6), null, months, T0));
        Assert.Throws<ArgumentException>(() =>
            Qep().Update(VacationOrigin.Qep, Start, End, 15, new DateOnly(2027, 1, 6), null, months, T1));
    }

    [Fact]
    public void ExternalNeedsThePreviousIbc() =>
        Assert.Throws<ArgumentException>(() => Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.External, Start, End, 15, new DateOnly(2027, 1, 6), null, [], T0));

    [Fact]
    public void ExternalNeedsAtLeastOneBusinessDay() =>
        Assert.Throws<ArgumentException>(() => Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.External, Start, End, 0, new DateOnly(2027, 1, 6), 2_800_000m, [], T0));

    [Fact]
    public void TheEndCannotPrecedeTheStart() =>
        Assert.Throws<ArgumentException>(() => Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.Qep, End, Start, 15, new DateOnly(2027, 1, 6), null, [], T0));

    [Fact]
    public void OverlapsIsInclusive()
    {
        var vacation = Qep();

        Assert.True(vacation.Overlaps(new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 10)));
        Assert.True(vacation.Overlaps(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 14)));
        Assert.True(vacation.Overlaps(new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 21)));
        Assert.False(vacation.Overlaps(new DateOnly(2027, 1, 6), new DateOnly(2027, 1, 10)));
        Assert.False(vacation.Overlaps(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 13)));
    }

    private static readonly DateOnly PaymentDate = new(2026, 12, 10);

    private static Vacation Compensated(decimal days = 7.5m) => Vacation.Create(
        VacationId.New(), Tenant, Company, Employee, VacationOrigin.Qep, PaymentDate, PaymentDate, 0, PaymentDate, null, [], T0,
        VacationKind.Compensated, days);

    [Fact]
    public void AnEnjoyedVacationIsTheDefaultKindWithoutDays()
    {
        var vacation = Qep();

        Assert.Equal(VacationKind.Enjoyed, vacation.Kind);
        Assert.Null(vacation.CompensatedDays);
        Assert.Throws<ArgumentException>(() => Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.Qep, Start, End, 15, new DateOnly(2027, 1, 6), null, [], T0,
            VacationKind.Enjoyed, 3m));
    }

    [Fact]
    public void CompensatedIsASingleDayWithDays()
    {
        var vacation = Compensated();

        Assert.Equal(VacationKind.Compensated, vacation.Kind);
        Assert.Equal(7.5m, vacation.CompensatedDays);
        Assert.Equal((PaymentDate, PaymentDate, PaymentDate), (vacation.StartDate, vacation.EndDate, vacation.ReturnDate));
        Assert.Equal(0, vacation.BusinessDays);

        // A range, business days, a previous IBC or missing, zero or too many days are not a payment.
        Assert.Throws<ArgumentException>(() => Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.Qep, PaymentDate, PaymentDate.AddDays(1), 0, PaymentDate, null, [], T0,
            VacationKind.Compensated, 3m));
        Assert.Throws<ArgumentException>(() => Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.Qep, PaymentDate, PaymentDate, 1, PaymentDate, null, [], T0,
            VacationKind.Compensated, 3m));
        Assert.Throws<ArgumentException>(() => Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.Qep, PaymentDate, PaymentDate, 0, PaymentDate, 2_000_000m, [], T0,
            VacationKind.Compensated, 3m));
        Assert.Throws<ArgumentException>(() => Compensated(days: 0m));
        Assert.Throws<ArgumentException>(() => Compensated(days: 360.01m));
        Assert.Throws<ArgumentException>(() => Compensated(days: 1.555m));
        Assert.Throws<ArgumentException>(() => Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.Qep, PaymentDate, PaymentDate, 0, PaymentDate, null, [], T0,
            VacationKind.Compensated, null));
    }

    [Fact]
    public void CompensatedUpdateCanChangeTheKind()
    {
        var vacation = Qep();

        vacation.Update(VacationOrigin.Qep, PaymentDate, PaymentDate, 0, PaymentDate, null, [], T1, VacationKind.Compensated, 2m);

        Assert.Equal(VacationKind.Compensated, vacation.Kind);
        Assert.Equal(2m, vacation.CompensatedDays);
        Assert.Equal(2, vacation.Version);
    }

    [Fact]
    public void CompensatedRejectsExternal() =>
        Assert.Throws<ArgumentException>(() => Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.External, PaymentDate, PaymentDate, 0, PaymentDate, 2_000_000m, [], T0,
            VacationKind.Compensated, 3m));

    [Fact]
    public void CompensatedNeverOverlaps()
    {
        var compensated = Compensated();
        var enjoyed = Vacation.Create(
            VacationId.New(), Tenant, Company, Employee, VacationOrigin.Qep, new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 18), 10,
            new DateOnly(2026, 12, 21), null, [], T0);

        Assert.False(compensated.Overlaps(PaymentDate, PaymentDate));
        Assert.False(compensated.Overlaps(enjoyed));
        Assert.False(enjoyed.Overlaps(compensated));
        Assert.False(compensated.Overlaps(Compensated()));
        Assert.True(enjoyed.Overlaps(PaymentDate, PaymentDate));
    }
}
