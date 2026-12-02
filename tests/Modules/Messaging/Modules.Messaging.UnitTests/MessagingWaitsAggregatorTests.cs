using System.Globalization;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;

namespace Modules.Messaging.UnitTests;

/// <summary>Spec 2026-12-02 (esperas) § 4.2: de las filas de espera a la respuesta, con los números de § 3.3 (5–11 de octubre de 2026, Bogotá).</summary>
public sealed class MessagingWaitsAggregatorTests
{
    private const ReportWaitClock Any = ReportWaitClock.AnyReply;
    private const ReportWaitClock Advisor = ReportWaitClock.AdvisorReply;

    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");
    private static readonly Guid Connection = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Laura = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Pedro = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Deleted = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000c1");

    private static readonly Dictionary<Guid, string> Names = new() { [Laura] = "Laura Gómez", [Pedro] = "Pedro Ruiz" };

    private static DateTimeOffset Bog(int month, int day, int hour = 9, int minute = 0) => new(2026, month, day, hour, minute, 0, TimeSpan.FromHours(-5));

    private static ReportWindow Window(DateOnly from, DateOnly to) => new(
        from, to,
        new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-5)),
        new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-5)));

    private static ReportWaitRow Answered(ReportWaitClock clock, DateTimeOffset start, int seconds, Guid? member, Guid? assigned = null) =>
        new(clock, Connection, assigned, start, start.AddSeconds(seconds), ReportWaitOutcome.Answered, member);

    private static ReportWaitRow Pending(ReportWaitClock clock, DateTimeOffset start, Guid? assigned = null) =>
        new(clock, Connection, assigned, start, null, ReportWaitOutcome.Pending, null);

    private static ReportWaitRow Closed(ReportWaitClock clock, DateTimeOffset start, Guid? assigned = null) =>
        new(clock, Connection, assigned, start, start.AddHours(1), ReportWaitOutcome.ResolvedWithoutReply, null);

    private static MessagingWaitsReportDto Build(
        IReadOnlyList<ReportWaitRow> rows,
        DateOnly? from = null,
        DateOnly? to = null,
        ReportGrouping groupBy = ReportGrouping.Day,
        Func<Guid, BusinessHoursSchedule?>? scheduleOf = null)
    {
        var f = from ?? new DateOnly(2026, 10, 5);
        var t = to ?? new DateOnly(2026, 10, 11);
        var days = t.DayNumber - f.DayNumber + 1;
        return MessagingWaitsAggregator.Build(
            Window(f, t), Window(f.AddDays(-days), f.AddDays(-1)), rows, groupBy, Bogota, scheduleOf ?? (_ => null), Names);
    }

    private static string Text(long? seconds) => seconds?.ToString(CultureInfo.InvariantCulture) ?? "-";

    /// <summary>X-1 + X-2 + X-3 de § 3.3.</summary>
    private static List<ReportWaitRow> SpecRows() =>
    [
        Answered(Any, Bog(10, 1), 180, Laura), Answered(Advisor, Bog(10, 1), 180, Laura),
        Answered(Any, Bog(10, 5), 600, Laura), Answered(Advisor, Bog(10, 5), 600, Laura),
        Answered(Any, Bog(10, 5, 14), 1800, Pedro), Answered(Advisor, Bog(10, 5, 14), 1800, Pedro),
        Answered(Any, Bog(10, 6), 5, null), Answered(Any, Bog(10, 6, 9, 10), 5, null), Answered(Any, Bog(10, 6, 9, 20), 1800, Laura),
        Answered(Advisor, Bog(10, 6), 3000, Laura),
        Answered(Any, Bog(10, 6, 10), 300, Laura), Answered(Advisor, Bog(10, 6, 10), 300, Laura),
        Closed(Any, Bog(10, 6, 10, 6)), Closed(Advisor, Bog(10, 6, 10, 6)),
    ];

    [Fact]
    public void WaitsCarryCountsPercentilesAverageAndBuckets()
    {
        var report = Build(SpecRows());

        Assert.Equal(new MessagingReportPeriodDto(new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 11), "day", "America/Bogota"), report.Period);
        Assert.Equal(new MessagingReportPreviousDto(new DateOnly(2026, 9, 28), new DateOnly(2026, 10, 4)), report.Previous);
        Assert.False(report.BusinessHoursApplied);

        var any = report.AnyReply;
        Assert.Equal((6, 0, 1), (any.Answered, any.Pending, any.ResolvedWithoutReply));
        Assert.Equal((300L, 1800L, 752L), (any.MedianSeconds, any.P90Seconds, any.AverageSeconds));
        Assert.Equal(new ResponsePreviousDto(180, 180, 180), any.Previous);
        Assert.Equal(["lt5m:2", "5to15m:2", "15to60m:2", "1to4h:0", "gt4h:0"], any.Buckets.Select(bucket => $"{bucket.Key}:{bucket.Count}"));

        var advisor = report.AdvisorReply;
        Assert.Equal((4, 0, 1), (advisor.Answered, advisor.Pending, advisor.ResolvedWithoutReply));
        Assert.Equal((600L, 3000L, 1425L), (advisor.MedianSeconds, advisor.P90Seconds, advisor.AverageSeconds));
        Assert.Equal(new ResponsePreviousDto(180, 180, 180), advisor.Previous);
        Assert.Equal(["lt5m:0", "5to15m:2", "15to60m:2", "1to4h:0", "gt4h:0"], advisor.Buckets.Select(bucket => $"{bucket.Key}:{bucket.Count}"));
    }

    [Fact]
    public void WaitTimesAreNullWithoutAnswers()
    {
        var report = Build([Pending(Any, Bog(10, 6)), Pending(Advisor, Bog(10, 6)), Closed(Any, Bog(10, 7)), Closed(Advisor, Bog(10, 7))]);

        foreach (var time in new[] { report.AnyReply, report.AdvisorReply })
        {
            Assert.Equal((0, 1, 1), (time.Answered, time.Pending, time.ResolvedWithoutReply));
            Assert.Null(time.MedianSeconds);
            Assert.Null(time.P90Seconds);
            Assert.Null(time.AverageSeconds);
            Assert.Equal(new ResponsePreviousDto(null, null, null), time.Previous);
            Assert.Equal(5, time.Buckets.Count);
            Assert.All(time.Buckets, bucket => Assert.Equal(0, bucket.Count));
        }
    }

    [Fact]
    public void WaitsCountOnlyBusinessHoursWhenTheConnectionHasASchedule()
    {
        var weekly = Enumerable.Range(1, 7).Select(day => new WeekdayHours(day, day <= 5 ? [new TimeRange(480, 1080)] : [])).ToList();
        var schedule = BusinessHoursSchedule.Create(Guid.CreateVersion7(), TenantId, "Oficina", weekly, [], null, new DateOnly(2026, 10, 1), Bog(10, 1));

        // X-12: del viernes 9 a las 17:50 al lunes 12 a las 8:10 son 20 minutos hábiles.
        var start = Bog(10, 9, 17, 50);
        var seconds = (int)(Bog(10, 12, 8, 10) - start).TotalSeconds;
        ReportWaitRow[] rows = [Answered(Any, start, seconds, Laura), Answered(Advisor, start, seconds, Laura)];

        var report = Build(rows, scheduleOf: connection => connection == Connection ? schedule : null);
        Assert.True(report.BusinessHoursApplied);
        Assert.Equal(1200, report.AdvisorReply.MedianSeconds);
        Assert.Equal(1200, report.AnyReply.MedianSeconds);
        Assert.Equal(1, report.AdvisorReply.Buckets.Single(bucket => bucket.Key == "15to60m").Count);
        Assert.Equal(1200, report.Series.Single(point => point.Start == new DateOnly(2026, 10, 9)).AdvisorMedianSeconds);

        // Un horario que sólo toca esperas del periodo anterior no marca el actual.
        Assert.False(Build([Answered(Advisor, Bog(10, 1), 60, Laura)], scheduleOf: _ => schedule).BusinessHoursApplied);
    }

    [Fact]
    public void TheWaitSeriesIsZeroFilledByTheLocalDayOfTheStart()
    {
        static string[] Points(MessagingWaitsReportDto report) =>
            [.. report.Series.Select(p => $"{p.Start:MM-dd}:{p.AdvisorAnswered}:{Text(p.AdvisorMedianSeconds)}:{Text(p.AnyMedianSeconds)}")];

        Assert.Equal(
            ["10-05:2:600:600", "10-06:2:300:5", "10-07:0:-:-", "10-08:0:-:-", "10-09:0:-:-", "10-10:0:-:-", "10-11:0:-:-"], Points(Build(SpecRows())));

        // X-6: las 23:50 del 11 en Bogotá ya son el 12 en UTC, y se responde el 12: es del 11 y de su semana.
        ReportWaitRow[] late = [Answered(Advisor, Bog(10, 11, 23, 50).ToUniversalTime(), 29_400, Laura), Answered(Advisor, Bog(11, 2), 60, Laura)];
        Assert.Equal(
            ["10-05:1:29400:-", "10-12:0:-:-"],
            Points(Build(late, to: new DateOnly(2026, 10, 18), groupBy: ReportGrouping.Week)));
        Assert.Equal(
            ["10-01:1:29400:-", "11-01:1:60:-"],
            Points(Build(late, to: new DateOnly(2026, 11, 5), groupBy: ReportGrouping.Month)));
    }

    [Fact]
    public void WaitAdvisorsCreditWhoAnsweredAndChargeTheCurrentAssignee()
    {
        static string[] Rows(MessagingWaitsReportDto report) =>
            [.. report.Advisors.Select(a =>
                $"{a.DisplayName}:{a.Answered}:{Text(a.MedianSeconds)}:{a.AnsweredUnder15mRatio?.ToString("0.####", CultureInfo.InvariantCulture) ?? "-"}:{a.Pending}:{a.ResolvedWithoutReply}")];

        Assert.Equal(
            ["Laura Gómez:3:600:0.6667:0:0", "Pedro Ruiz:1:1800:0:0:0", "Sin asignar:0:-:-:0:1"], Rows(Build(SpecRows())));

        // X-7 y X-8: la pendiente es del asignado de hoy; la respondida, de quien respondió aunque esté asignada a otro. Un miembro sin
        // nombre ya no existe. Las filas del reloj de cualquier respuesta no suman aquí, ni las del periodo anterior.
        var report = Build(
        [
            Pending(Advisor, Bog(10, 11, 12), assigned: Pedro), Pending(Any, Bog(10, 11, 12), assigned: Pedro),
            Answered(Advisor, Bog(10, 7), 2700, Pedro, assigned: Laura),
            Closed(Advisor, Bog(10, 8), assigned: Deleted),
            Pending(Advisor, Bog(10, 1), assigned: Laura),
            Pending(Any, Bog(10, 9)),
        ]);
        Assert.Equal(["Pedro Ruiz:1:2700:0:1:0", "Miembro eliminado:0:-:-:0:1"], Rows(report));
        Assert.Equal(Deleted, report.Advisors[1].MemberId);
    }
}
