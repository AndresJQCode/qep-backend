using Modules.Messaging.Domain;

namespace Modules.Messaging.Application;

/// <summary>
/// Spec 2026-10-28: arma el reporte a partir de las sesiones y los contactos nuevos ya extraídos. Pura: sin E/S. El tiempo de atención
/// pasa por <see cref="BusinessHoursClock"/> con el horario de la conexión de cada sesión (<c>null</c> = de corrido). Percentiles por rango
/// más cercano (nearest-rank): el valor está en la muestra, siempre entero.
/// </summary>
public static class MessagingReportAggregator
{
    public const string UnassignedName = "Sin asignar";
    public const string DeletedMemberName = "Miembro eliminado";
    public const string DeletedChatbotName = "Chatbot eliminado";

    private const long FifteenMinutes = 900;

    private static readonly ConversationChannel[] ChannelOrder = [ConversationChannel.WhatsApp, ConversationChannel.Instagram];

    private static readonly (string Key, long UpperExclusive)[] BucketEdges =
    [
        ("lt5m", 300), ("5to15m", 900), ("15to60m", 3600), ("1to4h", 14400), ("gt4h", long.MaxValue),
    ];

    public static MessagingReportSummaryDto Build(
        ReportWindow current,
        ReportData currentData,
        ReportWindow previous,
        ReportData previousData,
        ReportGrouping groupBy,
        TimeZoneInfo timeZone,
        Func<Guid, BusinessHoursSchedule?> scheduleOf,
        IReadOnlyDictionary<Guid, string> memberNames,
        IReadOnlyCollection<ConversationChannel>? channelsWithData = null,
        IReadOnlyList<ReportResolutionRow>? resolutions = null,
        IReadOnlyDictionary<Guid, string>? chatbotNames = null,
        IReadOnlyList<MessagingAttendedContactsDto>? attendedContacts = null)
    {
        var now = Measure(currentData, current, timeZone, scheduleOf);
        var before = Measure(previousData, previous, timeZone, scheduleOf);

        return new MessagingReportSummaryDto(
            new MessagingReportPeriodDto(current.From, current.To, GroupByName(groupBy), timeZone.Id),
            new MessagingReportPreviousDto(previous.From, previous.To),
            now.BusinessHoursApplied,
            new MessagingReportTotalsPairDto(Totals(currentData, current), Totals(previousData, previous)),
            Series(currentData, now.Clocks, current, groupBy, timeZone),
            ResponseTime(now.First, before.First),
            ResponseTime(now.Advisor, before.Advisor),
            Advisors(now, memberNames),
            ChannelNames(channelsWithData),
            Chatbots(resolutions ?? [], chatbotNames ?? new Dictionary<Guid, string>()),
            attendedContacts ?? []);
    }

    /// <summary>Spec 2026-10-28 D-13: orden fijo WhatsApp, Instagram; sólo los presentes.</summary>
    private static string[] ChannelNames(IReadOnlyCollection<ConversationChannel>? channels) =>
        channels is null
            ? []
            : [.. ChannelOrder.Where(channels.Contains).Select(c => c.ToString())];

    /// <summary>
    /// Qué parte de las resoluciones de cada canal cerró cada chatbot. El denominador sale de todas las filas del canal, las de miembros
    /// incluidas, antes de quedarse con las de chatbots: dos chatbots en un canal comparten el mismo total. Un id sin nombre es un chatbot
    /// borrado (el borrado es físico) y todos los borrados van a una sola fila, siempre la última.
    /// </summary>
    private static List<MessagingReportChatbotDto> Chatbots(IReadOnlyList<ReportResolutionRow> resolutions, IReadOnlyDictionary<Guid, string> names)
    {
        var totals = resolutions.GroupBy(row => row.Channel).ToDictionary(group => group.Key, group => group.Sum(row => row.Resolved));
        var byChatbot = resolutions.Where(row => row.ChatbotId is not null).ToLookup(row => row.ChatbotId!.Value);

        var rows = byChatbot
            .Where(group => names.ContainsKey(group.Key))
            .Select(group => (Total: group.Sum(row => row.Resolved), Chatbot: new MessagingReportChatbotDto(group.Key, names[group.Key], Bars(group, totals))))
            .OrderByDescending(row => row.Total)
            .ThenBy(row => row.Chatbot.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Chatbot.ChatbotId)
            .Select(row => row.Chatbot)
            .ToList();

        var deleted = byChatbot.Where(group => !names.ContainsKey(group.Key)).SelectMany(group => group).ToList();
        if (deleted.Count > 0)
        {
            rows.Add(new MessagingReportChatbotDto(null, DeletedChatbotName, Bars(deleted, totals)));
        }

        return rows;
    }

    private static List<MessagingReportChatbotChannelDto> Bars(IEnumerable<ReportResolutionRow> rows, Dictionary<ConversationChannel, int> totals)
    {
        var resolved = rows.GroupBy(row => row.Channel).ToDictionary(group => group.Key, group => group.Sum(row => row.Resolved));
        return ChannelOrder
            .Where(resolved.ContainsKey)
            .Select(channel => new MessagingReportChatbotChannelDto(
                channel.ToString(), resolved[channel], totals[channel], (double)resolved[channel] / totals[channel]))
            .ToList();
    }

    public static IReadOnlyList<DateOnly> BucketStarts(DateOnly from, DateOnly to, ReportGrouping groupBy)
    {
        var starts = new List<DateOnly>();
        for (var start = BucketStart(from, groupBy); start <= to; start = Next(start, groupBy))
        {
            starts.Add(start);
        }

        return starts;
    }

    public static DateOnly BucketStart(DateOnly date, ReportGrouping groupBy) => groupBy switch
    {
        ReportGrouping.Day => date,
        ReportGrouping.Week => date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
        _ => new DateOnly(date.Year, date.Month, 1),
    };

    public static string GroupByName(ReportGrouping groupBy) => groupBy switch
    {
        ReportGrouping.Day => "day",
        ReportGrouping.Week => "week",
        _ => "month",
    };

    private static DateOnly Next(DateOnly start, ReportGrouping groupBy) => groupBy switch
    {
        ReportGrouping.Day => start.AddDays(1),
        ReportGrouping.Week => start.AddDays(7),
        _ => start.AddMonths(1),
    };

    internal static DateOnly LocalDate(DateTimeOffset instant, TimeZoneInfo timeZone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, timeZone).DateTime);

    private static MessagingReportTotalsDto Totals(ReportData data, ReportWindow window)
    {
        var returning = data.Sessions
            .Where(s => s.FirstInboundEverAt is { } first && first < window.StartUtc)
            .Select(s => s.ConversationId)
            .Distinct()
            .Count();
        var whatsApp = data.NewContacts.Count(c => c.Channel == ConversationChannel.WhatsApp);
        var instagram = data.NewContacts.Count(c => c.Channel == ConversationChannel.Instagram);
        return new MessagingReportTotalsDto(
            data.Sessions.Count, data.NewContacts.Count, returning, new NewContactsByChannelDto(whatsApp, instagram));
    }

    /// <summary>
    /// Spec 2026-12-02 § A: las conversaciones van por el arranque de la sesión; los tiempos, por la fecha local del entrante de arranque.
    /// </summary>
    private static List<MessagingReportPointDto> Series(
        ReportData data, IReadOnlyList<SessionClock> clocks, ReportWindow window, ReportGrouping groupBy, TimeZoneInfo timeZone)
    {
        var sessions = data.Sessions.GroupBy(s => BucketStart(LocalDate(s.SessionStart, timeZone), groupBy)).ToDictionary(g => g.Key, g => g.Count());
        var news = data.NewContacts.GroupBy(c => BucketStart(LocalDate(c.FirstInboundAt, timeZone), groupBy)).ToDictionary(g => g.Key, g => g.Count());
        var times = clocks.ToLookup(c => BucketStart(LocalDate(c.InboundAt, timeZone), groupBy));
        return BucketStarts(window.From, window.To, groupBy)
            .Select(start =>
            {
                var advisor = times[start].Select(c => c.AdvisorSeconds).OfType<long>().ToList();
                var first = times[start].Select(c => c.FirstSeconds).OfType<long>().ToList();
                return new MessagingReportPointDto(
                    start, sessions.GetValueOrDefault(start), news.GetValueOrDefault(start), advisor.Count, Percentile(advisor, 0.5), Percentile(first, 0.5));
            })
            .ToList();
    }

    private static Measures Measure(ReportData data, ReportWindow window, TimeZoneInfo timeZone, Func<Guid, BusinessHoursSchedule?> scheduleOf)
    {
        _ = window;
        var first = new List<long>();
        var advisor = new List<long>();
        var firstUnanswered = 0;
        var advisorUnanswered = 0;
        var applied = false;
        var perMember = new Dictionary<Guid, List<long>>();
        var unansweredByAssignee = new Dictionary<Guid, int>();
        var unansweredUnassigned = 0;
        var clocks = new List<SessionClock>();

        foreach (var session in data.Sessions)
        {
            if (session.StartInboundAt is not { } inbound)
            {
                // S3: sin entrante no hay reloj de respuesta; sigue contando como conversación pero no como sesión medible.
                continue;
            }

            var schedule = scheduleOf(session.ConnectionId);
            applied |= schedule is not null;
            long? firstSeconds = null;
            long? advisorSeconds = null;

            if (session.FirstAnyOutboundAt is { } anyOut)
            {
                firstSeconds = BusinessHoursClock.BusinessSeconds(schedule, inbound, anyOut, timeZone);
                first.Add(firstSeconds.Value);
            }
            else
            {
                firstUnanswered++;
            }

            if (session.FirstMemberOutboundAt is { } memberOut)
            {
                var seconds = BusinessHoursClock.BusinessSeconds(schedule, inbound, memberOut, timeZone);
                advisorSeconds = seconds;
                advisor.Add(seconds);
                if (session.FirstMemberId is { } memberId)
                {
                    if (!perMember.TryGetValue(memberId, out var list))
                    {
                        perMember[memberId] = list = [];
                    }

                    list.Add(seconds);
                }
            }
            else
            {
                advisorUnanswered++;
                if (session.AssignedMemberId is { } assignee)
                {
                    unansweredByAssignee[assignee] = unansweredByAssignee.GetValueOrDefault(assignee) + 1;
                }
                else
                {
                    unansweredUnassigned++;
                }
            }

            clocks.Add(new SessionClock(inbound, firstSeconds, advisorSeconds));
        }

        return new Measures(
            applied, new Times(first, firstUnanswered), new Times(advisor, advisorUnanswered), perMember, unansweredByAssignee, unansweredUnassigned, clocks);
    }

    private static ResponseTimeDto ResponseTime(Times now, Times before) => new(
        now.Seconds.Count,
        now.Unanswered,
        Percentile(now.Seconds, 0.5),
        Percentile(now.Seconds, 0.9),
        Average(now.Seconds),
        Previous(before.Seconds),
        Buckets(now.Seconds));

    // Las cuentas que comparte MessagingWaitsAggregator: una sola definición de mediana, promedio, rangos y fecha local.
    internal static ResponsePreviousDto Previous(List<long> seconds) => new(Percentile(seconds, 0.5), Percentile(seconds, 0.9), Average(seconds));

    internal static List<ResponseBucketDto> Buckets(List<long> seconds) =>
        BucketEdges.Select((edge, index) => new ResponseBucketDto(
            edge.Key,
            seconds.Count(s => s < edge.UpperExclusive && (index == 0 || s >= BucketEdges[index - 1].UpperExclusive)))).ToList();

    /// <summary>Qué parte respondió en menos de 15 minutos (0..1); <c>null</c> sin respondidas.</summary>
    internal static double? Under15mRatio(List<long> seconds) =>
        seconds.Count == 0 ? null : (double)seconds.Count(s => s < FifteenMinutes) / seconds.Count;

    private static List<MessagingReportAdvisorDto> Advisors(Measures measures, IReadOnlyDictionary<Guid, string> names)
    {
        var members = measures.PerMember.Keys.Union(measures.UnansweredByAssignee.Keys);
        var rows = members.Select(memberId =>
        {
            var times = measures.PerMember.GetValueOrDefault(memberId) ?? [];
            return new MessagingReportAdvisorDto(
                memberId,
                names.TryGetValue(memberId, out var name) ? name : DeletedMemberName,
                times.Count,
                Percentile(times, 0.5),
                Under15mRatio(times),
                measures.UnansweredByAssignee.GetValueOrDefault(memberId));
        })
        .OrderByDescending(a => a.SessionsAttended)
        .ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

        if (measures.UnansweredUnassigned > 0)
        {
            rows.Add(new MessagingReportAdvisorDto(null, UnassignedName, 0, null, null, measures.UnansweredUnassigned));
        }

        return rows;
    }

    internal static long? Percentile(List<long> values, double p)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.Order().ToList();
        var rank = (int)Math.Ceiling(p * sorted.Count);
        return sorted[Math.Max(rank, 1) - 1];
    }

    /// <summary>Spec 2026-12-02 DP-3: promedio redondeado al segundo, las mitades hacia arriba; <c>null</c> sin datos.</summary>
    internal static long? Average(List<long> values) =>
        values.Count == 0 ? null : (long)Math.Round(values.Sum(v => (decimal)v) / values.Count, MidpointRounding.AwayFromZero);

    private sealed record Times(List<long> Seconds, int Unanswered);

    /// <summary>Lo medido de una sesión con reloj: su entrante de arranque (el bucket de la serie) y los dos tiempos, <c>null</c> sin respuesta.</summary>
    private sealed record SessionClock(DateTimeOffset InboundAt, long? FirstSeconds, long? AdvisorSeconds);

    private sealed record Measures(
        bool BusinessHoursApplied,
        Times First,
        Times Advisor,
        Dictionary<Guid, List<long>> PerMember,
        Dictionary<Guid, int> UnansweredByAssignee,
        int UnansweredUnassigned,
        List<SessionClock> Clocks);
}
