using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using static Modules.Payroll.UnitTests.AbsenceTestData;

namespace Modules.Payroll.UnitTests;

/// <summary>
/// The race of approving while an absence is written: the unlocked check reads a quincena that is still Liquidated, and by the time the
/// tracked read marks it outdated the quincena is Approved. The repository fake answers the two reads with different states, which is
/// the deterministic version of that race.
/// </summary>
public sealed class AbsenceLocksTests
{
    private static readonly PayrollActor Ana = new(Guid.Parse("01900000-0000-7000-8000-0000000000a1"), "Ana Gómez");
    private static readonly PayrollActor Beto = new(Guid.Parse("01900000-0000-7000-8000-0000000000a2"), "Beto Ruiz");
    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 15, 0, 0, TimeSpan.Zero);

    private static PayrollPeriod Period(PayrollPeriodStatus status)
    {
        var period = PayrollPeriod.Open(
            PayrollPeriodId.New(), Tenant, Company, (D("2026-12-01"), D("2026-12-15"), PayrollHalf.First), Ana, T0);
        if (status == PayrollPeriodStatus.Draft)
        {
            return period;
        }

        period.RecordLiquidation(Ana, true, "{\"a\":1}", D("2026-12-01"), "2026.12.1", "fp-1", "[]", T0.AddMinutes(1));
        if (status is PayrollPeriodStatus.Approved or PayrollPeriodStatus.Closed)
        {
            period.Approve(new ApprovalContext(Beto, false, false, false, true), T0.AddMinutes(2));
        }

        if (status == PayrollPeriodStatus.Closed)
        {
            period.Close(Ana, T0.AddMinutes(3));
        }

        return period;
    }

    private sealed class RacingPeriods(PayrollPeriod seen, PayrollPeriod tracked) : IPayrollPeriodRepository
    {
        public Task<PayrollPeriod?> FindByStartAsync(Guid tenantId, Guid companyId, DateOnly start, CancellationToken cancellationToken) =>
            Task.FromResult<PayrollPeriod?>(start == seen.StartDate ? seen : null);

        public Task<PayrollPeriod?> FindTrackedByStartAsync(Guid tenantId, Guid companyId, DateOnly start, CancellationToken cancellationToken) =>
            Task.FromResult<PayrollPeriod?>(start == tracked.StartDate ? tracked : null);

        public Task<PayrollPeriod?> FindAsync(Guid tenantId, PayrollPeriodId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PayrollPeriod>> ListAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PeriodInput>> ListInputsAsync(Guid tenantId, PayrollPeriodId periodId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Add(PayrollPeriod period) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListCompanyIdsAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static Task Mark(RacingPeriods periods, IReadOnlyList<Absence> before, IReadOnlyList<Absence> after) =>
        new AbsenceLocks(periods).MarkReachedOutdatedAsync(Tenant, Company, before, after, Ana, T0.AddMinutes(10), TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(PayrollPeriodStatus.Approved)]
    [InlineData(PayrollPeriodStatus.Closed)]
    public async Task AQuincenaApprovedAfterTheCheckRejectsAChangeItReads(PayrollPeriodStatus becameStatus)
    {
        var periods = new RacingPeriods(Period(PayrollPeriodStatus.Liquidated), Period(becameStatus));
        IReadOnlyList<Absence> after = [Make("2026-12-02", "2026-12-04")];

        // The unlocked check saw a Liquidated quincena and let it through...
        await new AbsenceLocks(periods).EnsureUnlockedAsync(Tenant, Company, [], after, TestContext.Current.CancellationToken);

        // ...and the tracked one finds it Approved or Closed: it must not be silently skipped.
        var failure = await Assert.ThrowsAsync<PayrollDomainException>(() => Mark(periods, [], after));
        Assert.Equal(PayrollErrorCodes.PeriodNotEditable, failure.Code);
    }

    [Fact]
    public async Task OnlyTheNotesStillPassOnAnApprovedQuincena()
    {
        var absence = Make("2026-12-02", "2026-12-04", notes: "uno");
        var withOtherNotes = Absence.Create(absence.Id, Tenant, Company, Employee, absence.Type, absence.StartDate, absence.EndDate, null, null, "otro", Now);
        var periods = new RacingPeriods(Period(PayrollPeriodStatus.Approved), Period(PayrollPeriodStatus.Approved));

        await Mark(periods, [absence], [withOtherNotes]);
    }

    [Fact]
    public async Task ALaterExtensionStillPassesOnAnApprovedQuincena()
    {
        var first = Make("2026-12-10", "2026-12-15");
        var extension = Make("2026-12-20", "2026-12-22", extensionOf: first);
        var periods = new RacingPeriods(Period(PayrollPeriodStatus.Approved), Period(PayrollPeriodStatus.Approved));

        await Mark(periods, [first], [first, extension]);
    }

    [Fact]
    public async Task ALiquidatedQuincenaIsMarkedOutdated()
    {
        var tracked = Period(PayrollPeriodStatus.Liquidated);
        var periods = new RacingPeriods(tracked, tracked);

        await Mark(periods, [], [Make("2026-12-02", "2026-12-04")]);

        Assert.True(tracked.Outdated);
    }

    private sealed class ByStartPeriods(params PayrollPeriod[] items) : IPayrollPeriodRepository
    {
        public Task<PayrollPeriod?> FindByStartAsync(Guid tenantId, Guid companyId, DateOnly start, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(item => item.StartDate == start));

        public Task<PayrollPeriod?> FindTrackedByStartAsync(Guid tenantId, Guid companyId, DateOnly start, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(item => item.StartDate == start));

        public Task<PayrollPeriod?> FindAsync(Guid tenantId, PayrollPeriodId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PayrollPeriod>> ListAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PeriodInput>> ListInputsAsync(Guid tenantId, PayrollPeriodId periodId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Add(PayrollPeriod period) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListCompanyIdsAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(PayrollPeriodStatus.Approved)]
    [InlineData(PayrollPeriodStatus.Closed)]
    public async Task AChoiceChangeOnAnApprovedQuincenaOfDayOneIsNotEditable(PayrollPeriodStatus status)
    {
        var before = Make("2026-12-14", "2026-12-18");
        var withChoice = Make("2026-12-14", "2026-12-18", id: before.Id, topUpChoice: GeneralIllnessTopUpChoice.FirstTwoDays, topUpReason: "Política interna de prueba");
        var withOtherReason = Make("2026-12-14", "2026-12-18", id: before.Id, topUpChoice: GeneralIllnessTopUpChoice.FirstTwoDays, topUpReason: "Otro motivo de prueba");
        var locks = new AbsenceLocks(new ByStartPeriods(Period(status)));

        var failure = await Assert.ThrowsAsync<PayrollDomainException>(
            () => locks.EnsureUnlockedAsync(Tenant, Company, [before], [withChoice], TestContext.Current.CancellationToken));
        Assert.Equal(PayrollErrorCodes.PeriodNotEditable, failure.Code);

        // Only the reason changed: nothing a quincena reads.
        await locks.EnsureUnlockedAsync(Tenant, Company, [withChoice], [withOtherReason], TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AChoiceChangeOutdatesOnlyTheLiquidatedQuincenaOfDaysOneAndTwo()
    {
        var first = Period(PayrollPeriodStatus.Liquidated);
        var second = PayrollPeriod.Open(
            PayrollPeriodId.New(), Tenant, Company, (D("2026-12-16"), D("2026-12-31"), PayrollHalf.Second), Ana, T0);
        second.RecordLiquidation(Ana, true, "{\"a\":1}", D("2026-12-16"), "2026.12.1", "fp-2", "[]", T0.AddMinutes(1));
        var head = Make("2026-12-14", "2026-12-15");
        var extension = Make("2026-12-16", "2026-12-18", extensionOf: head);
        var changed = Make("2026-12-14", "2026-12-15", id: head.Id, topUpChoice: GeneralIllnessTopUpChoice.FirstTwoDays, topUpReason: "Política interna de prueba");

        await new AbsenceLocks(new ByStartPeriods(first, second)).MarkReachedOutdatedAsync(
            Tenant, Company, [head, extension], [changed, extension], Ana, T0.AddMinutes(10), TestContext.Current.CancellationToken);

        Assert.True(first.Outdated);
        Assert.False(second.Outdated);
    }
}
