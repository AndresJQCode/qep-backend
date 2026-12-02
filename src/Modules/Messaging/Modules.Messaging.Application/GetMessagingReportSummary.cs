using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Messaging.Domain;
using Modules.Tenancy.Application;

namespace Modules.Messaging.Application;

/// <summary>
/// Spec 2026-10-28: <c>GET /messaging/reports/summary</c>. <c>From</c>/<c>To</c> son días locales del tenant (inclusivos), <c>GroupBy</c>
/// es <c>day|week|month</c> y <c>Channel</c> <c>WhatsApp|Instagram</c> (ausente = ambos). Texto y no enums: un valor inválido es 422 con el mapa
/// <c>errors</c>, no un 400 opaco del binder.
/// </summary>
public sealed record GetMessagingReportSummaryQuery(Guid TenantId, DateOnly? From, DateOnly? To, string? GroupBy, string? Channel)
    : MessagingReportFilter(From, To, GroupBy, Channel), IQuery<MessagingReportSummaryDto>;

/// <summary>El filtro que comparten <c>/reports/summary</c> y <c>/reports/waits/summary</c>.</summary>
public abstract record MessagingReportFilter(DateOnly? From, DateOnly? To, string? GroupBy, string? Channel);

public sealed class GetMessagingReportSummaryValidator : MessagingReportFilterValidator<GetMessagingReportSummaryQuery>;

/// <summary>La clave de <c>errors</c> es el nombre del query string (<c>OverridePropertyName</c>). El tope del rango va en el handler: su 422 lleva código.</summary>
public abstract class MessagingReportFilterValidator<TQuery> : AbstractValidator<TQuery>
    where TQuery : MessagingReportFilter
{
    protected MessagingReportFilterValidator()
    {
        RuleFor(query => query.From).NotNull().OverridePropertyName("from").WithMessage("from is required (yyyy-MM-dd).");
        RuleFor(query => query.To).NotNull().OverridePropertyName("to").WithMessage("to is required (yyyy-MM-dd).");
        RuleFor(query => query.From)
            .Must((query, from) => from is null || query.To is null || from <= query.To)
            .OverridePropertyName("from").WithMessage("from must not be after to.");
        RuleFor(query => query.GroupBy)
            .Must(value => MessagingReportRange.TryParseGrouping(value, out _))
            .OverridePropertyName("groupBy").WithMessage("groupBy must be day, week or month.");
        RuleFor(query => query.Channel)
            .Must(value => value is null or nameof(ConversationChannel.WhatsApp) or nameof(ConversationChannel.Instagram))
            .OverridePropertyName("channel").WithMessage("channel must be WhatsApp or Instagram.");
    }
}

/// <summary>Spec 2026-10-28 D-9: topes por agrupación, contados en buckets (día ≤ 92, semana ≤ 53, mes ≤ 24).</summary>
public static class MessagingReportRange
{
    public const int MaxDays = 92;
    public const int MaxWeeks = 53;
    public const int MaxMonths = 24;

    /// <summary>Spec 2026-12-02 (esperas) D-11: las esperas crecen con los mensajes y no con las sesiones; sólo baja el tope de meses.</summary>
    public const int MaxWaitsMonths = 12;

    public static bool TryParseGrouping(string? text, out ReportGrouping grouping)
    {
        grouping = default;
        return text is not null && Enum.TryParse(text, ignoreCase: true, out grouping) && Enum.IsDefined(grouping);
    }

    public static ReportGrouping ParseGrouping(string text) =>
        TryParseGrouping(text, out var grouping) ? grouping : throw new ArgumentException("Unknown grouping.", nameof(text));

    public static bool IsWithinLimit(DateOnly from, DateOnly to, ReportGrouping groupBy) => IsWithinLimit(from, to, groupBy, MaxMonths);

    public static bool IsWithinWaitsLimit(DateOnly from, DateOnly to, ReportGrouping groupBy) => IsWithinLimit(from, to, groupBy, MaxWaitsMonths);

    private static bool IsWithinLimit(DateOnly from, DateOnly to, ReportGrouping groupBy, int maxMonths) => groupBy switch
    {
        ReportGrouping.Day => to.DayNumber - from.DayNumber + 1 <= MaxDays,
        ReportGrouping.Week => MessagingReportAggregator.BucketStarts(from, to, groupBy).Count <= MaxWeeks,
        _ => MessagingReportAggregator.BucketStarts(from, to, groupBy).Count <= maxMonths,
    };
}

/// <summary>Lo que los dos reportes de mensajería resuelven igual antes de agregar: los periodos y el horario de cada conexión.</summary>
internal static class MessagingReportSetup
{
    /// <summary>D-4: el periodo anterior tiene los mismos días, justo antes.</summary>
    public static (ReportWindow Current, ReportWindow Previous) Windows(TenantCalendar calendar, DateOnly from, DateOnly to)
    {
        var days = to.DayNumber - from.DayNumber + 1;
        return (Window(calendar, from, to), Window(calendar, from.AddDays(-days), from.AddDays(-1)));
    }

    /// <summary>Asignación de la conexión → predeterminado del tenant → ninguno (de corrido), la misma cadena que <c>IBusinessHours</c> (D-H4).</summary>
    public static async Task<Func<Guid, BusinessHoursSchedule?>> ScheduleResolverAsync(
        IBusinessHoursRepository businessHours, Guid tenantId, CancellationToken cancellationToken)
    {
        var schedules = await businessHours.ListAsync(tenantId, cancellationToken);
        var assignments = (await businessHours.ListAssignmentsAsync(tenantId, cancellationToken)).ToDictionary(row => row.ConnectionId, row => row.ScheduleId);
        var byId = schedules.ToDictionary(schedule => schedule.Id);
        var fallback = schedules.FirstOrDefault(schedule => schedule.IsDefault);
        return connectionId => assignments.TryGetValue(connectionId, out var scheduleId) && byId.TryGetValue(scheduleId, out var assigned)
            ? assigned
            : fallback;
    }

    private static ReportWindow Window(TenantCalendar calendar, DateOnly from, DateOnly to) =>
        new(from, to, calendar.StartOfDayUtc(from), calendar.EndOfDayExclusiveUtc(to));
}

/// <summary>
/// Las filas del reporte, extraídas con SQL (puerto de Infrastructure). <c>channel</c> <c>null</c> = ambos canales. Los instantes son
/// <c>created_at</c> (spec 2026-10-28 D-3).
/// </summary>
public interface IMessagingReportSource
{
    Task<ReportData> LoadAsync(Guid tenantId, ReportWindow window, ConversationChannel? channel, DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>
    /// D-13: los canales con al menos una sesión entre <paramref name="startUtc"/> y <paramref name="endExclusiveUtc"/> (el periodo anterior
    /// y el actual son contiguos), sin filtro de canal.
    /// </summary>
    Task<IReadOnlyList<ConversationChannel>> ChannelsWithDataAsync(Guid tenantId, DateTimeOffset startUtc, DateTimeOffset endExclusiveUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Los eventos <c>Resolved</c> del periodo por canal y chatbot, los de miembros incluidos (el denominador del bloque <c>chatbots</c>).
    /// Va aparte de <see cref="LoadAsync"/> porque ese corre también para el periodo anterior, y este dato no tiene comparación.
    /// </summary>
    Task<IReadOnlyList<ReportResolutionRow>> ResolutionsAsync(Guid tenantId, ReportWindow window, ConversationChannel? channel, CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-12-02 § B: por ventana, las conversaciones distintas con al menos una respuesta humana (la misma definición que el tiempo
    /// de asesor) con <c>created_at</c> en ella. Una sola consulta para las cuatro ventanas.
    /// </summary>
    Task<AttendedContactCounts> AttendedContactsAsync(Guid tenantId, AttendedContactsWindows windows, ConversationChannel? channel, CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-12-02 (esperas) § 5: cada espera que <b>empieza</b> entre <paramref name="startUtc"/> y <paramref name="endExclusiveUtc"/>, en
    /// los dos relojes y sin orden. Se pide una vez para el periodo anterior y el actual, que son contiguos; se separan por <c>StartedAt</c>.
    /// </summary>
    Task<IReadOnlyList<ReportWaitRow>> WaitsAsync(Guid tenantId, DateTimeOffset startUtc, DateTimeOffset endExclusiveUtc, ConversationChannel? channel, CancellationToken cancellationToken);
}

public sealed class GetMessagingReportSummaryHandler(
    IMessagingReportSource source,
    IBusinessHoursRepository businessHours,
    IMessagingMemberNames memberNames,
    IAutomationsChatbotNames chatbotNames,
    ITenantClock tenantClock,
    ITenantModules tenantModules,
    IExecutionContext executionContext,
    IValidator<GetMessagingReportSummaryQuery> validator,
    ILogger<GetMessagingReportSummaryHandler> logger)
    : IQueryHandler<GetMessagingReportSummaryQuery, MessagingReportSummaryDto>
{
    /// <summary>D-5: arriba de esto se avisa en el log; no hay 422.</summary>
    public const int SessionWarningThreshold = 250_000;

    private static readonly Action<ILogger, Guid, int, int, DateOnly, DateOnly, Exception?> LargeRange = LoggerMessage.Define<Guid, int, int, DateOnly, DateOnly>(
        LogLevel.Warning,
        new EventId(1, "MessagingReportLargeRange"),
        "Messaging report for tenant {TenantId} loaded {Sessions} sessions (> {Threshold}) for {From}..{To}.");

    public async Task<MessagingReportSummaryDto> HandleAsync(GetMessagingReportSummaryQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await MessagingAuthorization.EnsureAsync(executionContext, tenantModules, query.TenantId, MessagingPermissions.ConversationRead, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var from = query.From!.Value;
        var to = query.To!.Value;
        var groupBy = MessagingReportRange.ParseGrouping(query.GroupBy!);
        if (!MessagingReportRange.IsWithinLimit(from, to, groupBy))
        {
            throw new MessagingDomainException(
                MessagingErrorCodes.ReportRangeTooLarge,
                "The range exceeds the limit for this grouping: 92 days, 53 weeks or 24 months.");
        }

        ConversationChannel? channel = query.Channel is null ? null : Enum.Parse<ConversationChannel>(query.Channel);
        var calendar = await tenantClock.GetAsync(query.TenantId, cancellationToken);

        var (current, previous) = MessagingReportSetup.Windows(calendar, from, to);

        var currentData = await source.LoadAsync(query.TenantId, current, channel, calendar.UtcNow, cancellationToken);
        var previousData = await source.LoadAsync(query.TenantId, previous, channel, calendar.UtcNow, cancellationToken);
        if (currentData.Sessions.Count > SessionWarningThreshold)
        {
            LargeRange(logger, query.TenantId, currentData.Sessions.Count, SessionWarningThreshold, from, to, null);
        }

        var channelsWithData = await source.ChannelsWithDataAsync(query.TenantId, previous.StartUtc, current.EndExclusiveUtc, cancellationToken);

        var schedules = await MessagingReportSetup.ScheduleResolverAsync(businessHours, query.TenantId, cancellationToken);
        var memberIds = currentData.Sessions
            .SelectMany(s => new[] { s.FirstMemberId, s.AssignedMemberId })
            .OfType<Guid>()
            .Distinct()
            .ToArray();
        var names = memberIds.Length == 0
            ? new Dictionary<Guid, string>()
            : (await memberNames.FindAsync(query.TenantId, memberIds, cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value);

        var resolutions = await source.ResolutionsAsync(query.TenantId, current, channel, cancellationToken);
        var chatbotIds = resolutions.Select(row => row.ChatbotId).OfType<Guid>().Distinct().ToArray();
        var chatbots = await chatbotNames.ResolveAsync(query.TenantId, chatbotIds, cancellationToken);

        // Spec 2026-12-02 § B: anclado en el hoy del tenant, no en from/to.
        var attendedWindows = MessagingAttendedWindows.For(calendar.Today);
        var attendedCounts = await source.AttendedContactsAsync(query.TenantId, AttendedRange(calendar, attendedWindows), channel, cancellationToken);
        var attended = MessagingAttendedWindows.ToDtos(attendedWindows, attendedCounts);

        return MessagingReportAggregator.Build(
            current, currentData, previous, previousData, groupBy, calendar.TimeZone, schedules, names, channelsWithData, resolutions, chatbots, attended);
    }

    private static AttendedContactsWindows AttendedRange(TenantCalendar calendar, IReadOnlyList<AttendedWindowRange> windows)
    {
        DateTimeOffset StartOf(AttendedWindow window) => calendar.StartOfDayUtc(windows.Single(w => w.Window == window).From);
        return new AttendedContactsWindows(
            StartOf(AttendedWindow.Today), StartOf(AttendedWindow.Last7Days), StartOf(AttendedWindow.Last30Days), StartOf(AttendedWindow.ThisMonth),
            calendar.EndOfDayExclusiveUtc(calendar.Today));
    }
}
