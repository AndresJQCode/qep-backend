using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Messaging.Domain;
using Modules.Tenancy.Application;

namespace Modules.Messaging.Application;

/// <summary>
/// Spec 2026-12-02 (esperas) § 4: <c>GET /messaging/reports/waits/summary</c>, con el mismo filtro que <see cref="GetMessagingReportSummaryQuery"/>.
/// </summary>
public sealed record GetMessagingWaitsReportQuery(Guid TenantId, DateOnly? From, DateOnly? To, string? GroupBy, string? Channel)
    : MessagingReportFilter(From, To, GroupBy, Channel), IQuery<MessagingWaitsReportDto>;

public sealed class GetMessagingWaitsReportValidator : MessagingReportFilterValidator<GetMessagingWaitsReportQuery>;

public sealed class GetMessagingWaitsReportHandler(
    IMessagingReportSource source,
    IBusinessHoursRepository businessHours,
    IMessagingMemberNames memberNames,
    ITenantClock tenantClock,
    ITenantModules tenantModules,
    IExecutionContext executionContext,
    IValidator<GetMessagingWaitsReportQuery> validator,
    ILogger<GetMessagingWaitsReportHandler> logger)
    : IQueryHandler<GetMessagingWaitsReportQuery, MessagingWaitsReportDto>
{
    /// <summary>Arriba de estas filas (los dos relojes y los dos periodos juntos) se avisa en el log; no hay 422.</summary>
    public const int WaitWarningThreshold = 250_000;

    private static readonly Action<ILogger, Guid, int, int, DateOnly, DateOnly, Exception?> LargeRange = LoggerMessage.Define<Guid, int, int, DateOnly, DateOnly>(
        LogLevel.Warning,
        new EventId(1, "MessagingWaitsReportLargeRange"),
        "Messaging waits report for tenant {TenantId} loaded {Waits} waits (> {Threshold}) for {From}..{To}.");

    public async Task<MessagingWaitsReportDto> HandleAsync(GetMessagingWaitsReportQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await MessagingAuthorization.EnsureAsync(executionContext, tenantModules, query.TenantId, MessagingPermissions.ConversationRead, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var from = query.From!.Value;
        var to = query.To!.Value;
        var groupBy = MessagingReportRange.ParseGrouping(query.GroupBy!);
        if (!MessagingReportRange.IsWithinWaitsLimit(from, to, groupBy))
        {
            throw new MessagingDomainException(
                MessagingErrorCodes.ReportRangeTooLarge,
                "The range exceeds the limit for this grouping: 92 days, 53 weeks or 12 months.");
        }

        ConversationChannel? channel = query.Channel is null ? null : Enum.Parse<ConversationChannel>(query.Channel);
        var calendar = await tenantClock.GetAsync(query.TenantId, cancellationToken);
        var (current, previous) = MessagingReportSetup.Windows(calendar, from, to);

        // Los dos periodos son contiguos: una sola consulta, y el agregador los separa por el inicio de cada espera.
        var rows = await source.WaitsAsync(query.TenantId, previous.StartUtc, current.EndExclusiveUtc, channel, cancellationToken);
        if (rows.Count > WaitWarningThreshold)
        {
            LargeRange(logger, query.TenantId, rows.Count, WaitWarningThreshold, from, to, null);
        }

        var schedules = await MessagingReportSetup.ScheduleResolverAsync(businessHours, query.TenantId, cancellationToken);

        // Sólo los que pueden salir en «advisors»: periodo actual y reloj de asesor.
        var memberIds = rows
            .Where(row => row.Clock is ReportWaitClock.AdvisorReply && row.StartedAt >= current.StartUtc)
            .Select(row => row.Outcome is ReportWaitOutcome.Answered ? row.AnsweredByMemberId : row.AssignedMemberId)
            .OfType<Guid>()
            .Distinct()
            .ToArray();
        var names = memberIds.Length == 0
            ? new Dictionary<Guid, string>()
            : (await memberNames.FindAsync(query.TenantId, memberIds, cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value);

        return MessagingWaitsAggregator.Build(current, previous, rows, groupBy, calendar.TimeZone, schedules, names);
    }
}
