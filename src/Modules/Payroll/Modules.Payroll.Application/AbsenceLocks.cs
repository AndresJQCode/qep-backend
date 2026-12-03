using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>
/// What a write of absences does to the quincenas it reaches (spec «Períodos»). Unlike <see cref="VacationLocks"/> the lock does not
/// use the fingerprint: an employee blocked in R1 has no fingerprint, and reading «no fingerprint» as «nothing changes» would let
/// every edit over an approved quincena through. It compares what the quincena reads of the employee's absences before and after.
/// </summary>
public sealed class AbsenceLocks(IPayrollPeriodRepository periods)
{
    internal const string NotEditableDetail = "Reabre la quincena para cambiar esta ausencia.";

    /// <summary>
    /// For every Approved or Closed quincena that the write reaches, what that quincena reads of the employee's absences (type, dates
    /// clipped to the month up to its end, day number in the chain, typed IBC) must be the same before and after; else 422
    /// payroll.period.not_editable. A later extension, a longer end past the quincena and an edit of only the notes pass.
    /// </summary>
    public async Task EnsureUnlockedAsync(
        Guid tenantId,
        Guid companyId,
        IReadOnlyList<Absence> before,
        IReadOnlyList<Absence> after,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        foreach (var start in ReachedStarts(AbsenceReach.Affected(before, after)))
        {
            var period = await periods.FindByStartAsync(tenantId, companyId, start, cancellationToken);
            if (period is not { Status: PayrollPeriodStatus.Approved or PayrollPeriodStatus.Closed })
            {
                continue;
            }

            var read = AbsenceReach.Readings(before, period.StartDate, period.EndDate);
            var wouldRead = AbsenceReach.Readings(after, period.StartDate, period.EndDate);
            if (!read.SequenceEqual(wouldRead))
            {
                throw new PayrollDomainException(PayrollErrorCodes.PeriodNotEditable, NotEditableDetail);
            }
        }
    }

    /// <summary>
    /// MarkOutdated on every reached quincena that is Liquidated or Reopened (tracked); Draft is read when liquidating, and Approved and
    /// Closed were already checked by <see cref="EnsureUnlockedAsync"/>. A write of only the notes reaches nothing.
    /// </summary>
    public async Task MarkReachedOutdatedAsync(
        Guid tenantId,
        Guid companyId,
        IReadOnlyList<Absence> before,
        IReadOnlyList<Absence> after,
        PayrollActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        foreach (var start in ReachedStarts(AbsenceReach.Affected(before, after)))
        {
            var period = await periods.FindTrackedByStartAsync(tenantId, companyId, start, cancellationToken);
            if (period is { Status: PayrollPeriodStatus.Liquidated or PayrollPeriodStatus.Reopened })
            {
                period.MarkOutdated(actor, now);
            }
        }
    }

    /// <summary>The quincenas of every absence of the list plus their later links: what <see cref="AbsenceCanDto"/> looks at.</summary>
    internal static SortedSet<DateOnly> ReachedStarts(IEnumerable<Absence> absences) =>
        [.. absences.SelectMany(absence => AbsenceReach.QuincenaStarts(absence))];
}
