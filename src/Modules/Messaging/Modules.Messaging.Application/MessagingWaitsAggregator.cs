using Modules.Messaging.Domain;

namespace Modules.Messaging.Application;

/// <summary>
/// Spec 2026-12-02 (esperas) § 4.2: arma el reporte de esperas a partir de las filas ya extraídas de los dos periodos, que son contiguos. Pura: sin
/// E/S. Una espera es del periodo en que empieza, aunque termine después. El tiempo de atención, los percentiles y los rangos son los de
/// <see cref="MessagingReportAggregator"/>.
/// </summary>
public static class MessagingWaitsAggregator
{
    public static MessagingWaitsReportDto Build(
        ReportWindow current,
        ReportWindow previous,
        IReadOnlyList<ReportWaitRow> rows,
        ReportGrouping groupBy,
        TimeZoneInfo timeZone,
        Func<Guid, BusinessHoursSchedule?> scheduleOf,
        IReadOnlyDictionary<Guid, string> memberNames)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(scheduleOf);
        ArgumentNullException.ThrowIfNull(memberNames);

        var now = Measure(rows, current, timeZone, scheduleOf);
        var before = Measure(rows, previous, timeZone, scheduleOf);
        var advisor = now.Where(wait => wait.Row.Clock is ReportWaitClock.AdvisorReply).ToList();

        return new MessagingWaitsReportDto(
            new MessagingReportPeriodDto(current.From, current.To, MessagingReportAggregator.GroupByName(groupBy), timeZone.Id),
            new MessagingReportPreviousDto(previous.From, previous.To),
            now.Any(wait => wait.HasSchedule),
            Time(now, before, ReportWaitClock.AnyReply),
            Time(now, before, ReportWaitClock.AdvisorReply),
            Series(now, current, groupBy, timeZone),
            Advisors(advisor, memberNames));
    }

    private static List<Wait> Measure(
        IReadOnlyList<ReportWaitRow> rows, ReportWindow window, TimeZoneInfo timeZone, Func<Guid, BusinessHoursSchedule?> scheduleOf) =>
        rows.Where(row => row.StartedAt >= window.StartUtc && row.StartedAt < window.EndExclusiveUtc)
            .Select(row =>
            {
                var schedule = scheduleOf(row.ConnectionId);
                long? seconds = row is { Outcome: ReportWaitOutcome.Answered, EndedAt: { } end }
                    ? BusinessHoursClock.BusinessSeconds(schedule, row.StartedAt, end, timeZone)
                    : null;
                return new Wait(row, seconds, schedule is not null);
            })
            .ToList();

    private static WaitTimeDto Time(List<Wait> now, List<Wait> before, ReportWaitClock clock)
    {
        var waits = now.Where(wait => wait.Row.Clock == clock).ToList();
        var seconds = Seconds(waits);
        return new WaitTimeDto(
            seconds.Count,
            Count(waits, ReportWaitOutcome.Pending),
            Count(waits, ReportWaitOutcome.ResolvedWithoutReply),
            MessagingReportAggregator.Percentile(seconds, 0.5),
            MessagingReportAggregator.Percentile(seconds, 0.9),
            MessagingReportAggregator.Average(seconds),
            MessagingReportAggregator.Previous(Seconds(before.Where(wait => wait.Row.Clock == clock))),
            MessagingReportAggregator.Buckets(seconds));
    }

    private static List<WaitPointDto> Series(List<Wait> now, ReportWindow window, ReportGrouping groupBy, TimeZoneInfo timeZone)
    {
        var byStart = now.ToLookup(wait => (
            MessagingReportAggregator.BucketStart(MessagingReportAggregator.LocalDate(wait.Row.StartedAt, timeZone), groupBy), wait.Row.Clock));
        return MessagingReportAggregator.BucketStarts(window.From, window.To, groupBy)
            .Select(start =>
            {
                var advisor = Seconds(byStart[(start, ReportWaitClock.AdvisorReply)]);
                var any = Seconds(byStart[(start, ReportWaitClock.AnyReply)]);
                return new WaitPointDto(
                    start, advisor.Count, MessagingReportAggregator.Percentile(advisor, 0.5), MessagingReportAggregator.Percentile(any, 0.5));
            })
            .ToList();
    }

    private static List<WaitAdvisorDto> Advisors(List<Wait> advisor, IReadOnlyDictionary<Guid, string> names)
    {
        var answered = advisor.Where(wait => wait.Row.AnsweredByMemberId is not null).ToLookup(wait => wait.Row.AnsweredByMemberId!.Value);
        var open = advisor.Where(wait => wait.Row.Outcome is not ReportWaitOutcome.Answered).ToList();
        var charged = open.Where(wait => wait.Row.AssignedMemberId is not null).ToLookup(wait => wait.Row.AssignedMemberId!.Value);

        var rows = answered.Select(group => group.Key).Union(charged.Select(group => group.Key))
            .Select(memberId =>
            {
                var seconds = Seconds(answered[memberId]);
                return new WaitAdvisorDto(
                    memberId,
                    names.TryGetValue(memberId, out var name) ? name : MessagingReportAggregator.DeletedMemberName,
                    seconds.Count,
                    MessagingReportAggregator.Percentile(seconds, 0.5),
                    MessagingReportAggregator.Under15mRatio(seconds),
                    Count(charged[memberId], ReportWaitOutcome.Pending),
                    Count(charged[memberId], ReportWaitOutcome.ResolvedWithoutReply));
            })
            .OrderByDescending(row => row.Answered)
            .ThenBy(row => row.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var unassigned = open.Where(wait => wait.Row.AssignedMemberId is null).ToList();
        if (unassigned.Count > 0)
        {
            rows.Add(new WaitAdvisorDto(
                null, MessagingReportAggregator.UnassignedName, 0, null, null,
                Count(unassigned, ReportWaitOutcome.Pending), Count(unassigned, ReportWaitOutcome.ResolvedWithoutReply)));
        }

        return rows;
    }

    private static List<long> Seconds(IEnumerable<Wait> waits) => [.. waits.Select(wait => wait.Seconds).OfType<long>()];

    private static int Count(IEnumerable<Wait> waits, ReportWaitOutcome outcome) => waits.Count(wait => wait.Row.Outcome == outcome);

    /// <summary>Una espera con su tiempo de atención; <c>Seconds</c> <c>null</c> si nadie respondió.</summary>
    private readonly record struct Wait(ReportWaitRow Row, long? Seconds, bool HasSchedule);
}
