using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.Infrastructure.InApp;

/// <summary>
/// Spec 2026-12-15 §2 (Proyectos, rebanada 2): the bell of the lead of a project quotation. <c>quotations.project-quotation.scope-submitted.v1</c>
/// becomes <see cref="InAppNotificationKind.ProjectQuotationScopeSubmitted"/> for <c>leadMemberId</c>, one per «Pasar a precio». The event
/// already carries <b>members</b> (not users), so there is nothing to translate. The key of the entry is semantic (the quotation and the
/// version the step left), never the message: a republished message finds the entry already there, and a second pass after the lead
/// returned the quotation (a higher version) notifies again. When the lead is the one who passed it, there is nobody to tell: the message is
/// processed with no entry, as Support does with a self-assignment. Only the keys the screen draws are copied.
/// Since card 815 the lead receives it only if they can read the quotation (<see cref="IProjectNoticeRecipients"/>: active membership,
/// <c>projects.read</c> and the Projects module on), checked when the entry is created; otherwise the message is processed with no entry.
/// <para>
/// Spec 2026-12-20 §2 (rebanada 8): <c>projects.timer.running-long.v1</c> becomes <see cref="InAppNotificationKind.ProjectTimerRunningLong"/>
/// for <c>memberId</c>, the owner of the timer (already a member). The key is per timer (<c>timerId</c>), never per message: a republished
/// event finds the entry, a new timer notifies again. Stopping the timer resolves nothing (contract).
/// </para>
/// <para>
/// Spec 2026-12-22 §2 (tarjeta 641): <c>projects.milestone.due.v1</c> becomes <see cref="InAppNotificationKind.ProjectMilestoneDue"/> for
/// every active member whose roles grant <c>projects.billing.manage</c> (<see cref="IProjectBillingNoticeRecipients"/>); the event names no
/// recipient. The key is the <b>charge</b> (<c>chargeId</c>), per member, never the message and never only the milestone: the same message
/// delivered twice stops at the inbox, the same fact in another message stops at the unique index, and milestone ids repeat between
/// quotations. A deleted entry is not revived by a repeated event. No amounts travel: the permission is checked when the entry is created,
/// not when it is read. The charge being invoiced, paid or annulled resolves nothing (the contract does not ask for it).
/// </para>
/// <para>
/// Spec 2026-12-23 §2.9 (tarjeta 653): <c>projects.billing-cut.ready.v1</c> becomes <see cref="InAppNotificationKind.ProjectCutReady"/>
/// for the same recipients and with the same rules: the key is the <b>charge</b> (the draft of the cut), per member, and no amounts travel.
/// The draft being confirmed or deleted resolves nothing.
/// </para>
/// <para>
/// Spec 792 §2.7: <c>quotations.project-quotation.client-responded.v1</c> becomes
/// <see cref="InAppNotificationKind.ProjectQuotationClientResponded"/> for <c>leadMemberId</c>. The key is the quotation and the version
/// the answer left, so each answer notifies once and a republished message does not duplicate it. The text of the client is not in the
/// event nor in the entry. Since card 815 it asks the same question about the lead as «Pasar a precio».
/// </para>
/// <para>
/// Card 790: <c>projects.hours.threshold-reached.v1</c> becomes <see cref="InAppNotificationKind.ProjectHoursAtRisk"/> or
/// <see cref="InAppNotificationKind.ProjectHoursOver"/> for <c>responsibleMemberId</c> (already a member), even when they logged the hours.
/// Since card 812 only if their membership is active and grants <c>projects.read</c> (<see cref="IProjectNoticeRecipients"/>), checked
/// when the entry is created; otherwise the message is processed with no entry and nobody else is told.
/// The key is the project and the notice number (<c>notice</c>): a republished event finds the entry, a new crossing notifies again. An
/// unknown <c>status</c> throws. The figures are the ones of that moment and the entry resolves nothing.
/// </para>
/// <para>
/// Spec 796: <c>quotations.project-quotation.awaiting-reply.v1</c> becomes
/// <see cref="InAppNotificationKind.ProjectQuotationAwaitingReply"/> and <c>quotations.project-quotation.expiring.v1</c> becomes
/// <see cref="InAppNotificationKind.ProjectQuotationExpiring"/>, both for <c>leadMemberId</c>, only if they can still read projects (same
/// check as the hours notice). The key is the quotation and the link of that send (<c>linkId</c>): a republished event finds the entry, a
/// new send notifies again. No amounts travel and the entry resolves nothing.
/// </para>
/// <para>
/// Card 806: <c>projects.support.ending.v1</c> becomes <see cref="InAppNotificationKind.ProjectSupportEnding"/> for
/// <c>responsibleMemberId</c>, with the same question about them as the hours notice and nobody in their place. The key is the
/// <b>closing</b> (<c>closingId</c>), never the project or the date: a republished event finds the entry, and closing the project again,
/// even with the same end date, notifies again. Reopening resolves nothing.
/// </para>
/// </summary>
internal sealed class ProjectsInAppConsumer(IServiceScopeFactory scopeFactory, ILogger<ProjectsInAppConsumer> logger)
    : InAppOutboxConsumer(scopeFactory, logger)
{
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;

    protected override string Consumer => "notifications.in-app.projects";

    protected override IReadOnlyCollection<string> EventNames =>
        [
            ProjectQuotationEvents.ScopeSubmitted, ProjectQuotationEvents.ClientResponded, ProjectQuotationEvents.AwaitingReply,
            ProjectQuotationEvents.Expiring, ProjectTimerEvents.RunningLong, ProjectMilestoneEvents.Due, ProjectCutEvents.Ready,
            ProjectHoursEvents.ThresholdReached, ProjectSupportEvents.Ending,
        ];

    protected override async Task<IReadOnlyList<InAppNotification>> BuildAsync(
        OutboxRecord record, InAppContext context, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(record.PayloadJson);
        var root = document.RootElement;
        if (record.EventName == ProjectMilestoneEvents.Due)
        {
            return await BuildMilestoneDueAsync(record, root, context, cancellationToken);
        }

        if (record.EventName == ProjectCutEvents.Ready)
        {
            return await BuildCutReadyAsync(record, root, context, cancellationToken);
        }

        if (record.EventName == ProjectTimerEvents.RunningLong)
        {
            return BuildTimerRunningLong(record, root, context);
        }

        if (record.EventName == ProjectQuotationEvents.ClientResponded)
        {
            return await BuildClientRespondedAsync(record, root, context, cancellationToken);
        }

        if (record.EventName == ProjectQuotationEvents.AwaitingReply)
        {
            return await BuildQuotationFollowUpAsync(
                record, root, context, InAppNotificationKind.ProjectQuotationAwaitingReply, "awaiting-reply", "sentAt",
                cancellationToken);
        }

        if (record.EventName == ProjectQuotationEvents.Expiring)
        {
            return await BuildQuotationFollowUpAsync(
                record, root, context, InAppNotificationKind.ProjectQuotationExpiring, "expiring", "validUntil", cancellationToken);
        }

        if (record.EventName == ProjectHoursEvents.ThresholdReached)
        {
            return await BuildHoursThresholdAsync(record, root, context, cancellationToken);
        }

        if (record.EventName == ProjectSupportEvents.Ending)
        {
            return await BuildSupportEndingAsync(record, root, context, cancellationToken);
        }

        var leadMemberId = root.GetProperty("leadMemberId").GetGuid();
        var submittedByMemberId = root.GetProperty("submittedByMemberId").GetGuid();
        if (leadMemberId == submittedByMemberId)
        {
            return [];
        }

        var tenantId = root.GetProperty("tenantId").GetGuid();
        if (!await CanReceiveAsync(tenantId, leadMemberId, cancellationToken))
        {
            return [];
        }

        var quotationId = root.GetProperty("quotationId").GetGuid();
        var version = root.GetProperty("version").GetInt64();
        var data = JsonSerializer.Serialize(new
        {
            quotationId,
            quotationNumber = root.GetProperty("quotationNumber").GetString(),
            name = root.GetProperty("name").GetString(),
            submittedByMemberId,
        });
        return
        [
            InAppNotification.Create(
                tenantId,
                leadMemberId,
                InAppNotificationKind.ProjectQuotationScopeSubmitted,
                resourceId: quotationId,
                data,
                dedupeKey: $"project-quotation:{quotationId:D}:scope-submitted:{version}",
                sourceMessageId: record.Id,
                createdAt: context.Clock.UtcNow),
        ];
    }

    private Task<IReadOnlyList<InAppNotification>> BuildMilestoneDueAsync(
        OutboxRecord record, JsonElement root, InAppContext context, CancellationToken cancellationToken)
    {
        var chargeId = root.GetProperty("chargeId").GetGuid();
        var data = JsonSerializer.Serialize(new
        {
            projectId = root.GetProperty("projectId").GetGuid(),
            projectName = root.GetProperty("projectName").GetString(),
            milestoneId = root.GetProperty("milestoneId").GetGuid(),
            milestoneName = root.GetProperty("milestoneName").GetString(),
            chargeId,
            dueOn = root.GetProperty("dueOn").GetString(),
        });
        return BuildForBillingAsync(
            record, root, context, InAppNotificationKind.ProjectMilestoneDue, chargeId, data,
            $"project-milestone-due:{chargeId:D}", cancellationToken);
    }

    private Task<IReadOnlyList<InAppNotification>> BuildCutReadyAsync(
        OutboxRecord record, JsonElement root, InAppContext context, CancellationToken cancellationToken)
    {
        var chargeId = root.GetProperty("chargeId").GetGuid();
        var data = JsonSerializer.Serialize(new
        {
            projectId = root.GetProperty("projectId").GetGuid(),
            projectName = root.GetProperty("projectName").GetString(),
            chargeId,
            cutOn = root.GetProperty("cutOn").GetString(),
        });
        return BuildForBillingAsync(
            record, root, context, InAppNotificationKind.ProjectCutReady, chargeId, data,
            $"project-cut-ready:{chargeId:D}", cancellationToken);
    }

    /// <summary>
    /// One entry for every member who administers billing. The recipients are asked in a scope of their own, one per message:
    /// <c>TenantRoleCatalog</c> remembers the roles for the life of its scope, and the one of the tick lasts a whole batch. It runs before
    /// the transaction of Notifications opens and it throws if the read fails (the claim expires and the message is retried). Only by the
    /// tenant of the event (never another), with no cap: every member who administers billing is told. Nobody with the permission is a
    /// message processed with no entry.
    /// </summary>
    private async Task<IReadOnlyList<InAppNotification>> BuildForBillingAsync(
        OutboxRecord record,
        JsonElement root,
        InAppContext context,
        InAppNotificationKind kind,
        Guid chargeId,
        string data,
        string dedupeKey,
        CancellationToken cancellationToken)
    {
        var tenantId = root.GetProperty("tenantId").GetGuid();
        IReadOnlyList<Guid> recipients;
        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            recipients = await scope.ServiceProvider.GetRequiredService<IProjectBillingNoticeRecipients>()
                .ListAsync(tenantId, cancellationToken);
        }

        var createdAt = context.Clock.UtcNow;
        return
        [
            .. recipients.Select(memberId => InAppNotification.Create(
                tenantId,
                memberId,
                kind,
                resourceId: chargeId,
                data,
                dedupeKey,
                sourceMessageId: record.Id,
                createdAt)),
        ];
    }

    private async Task<IReadOnlyList<InAppNotification>> BuildClientRespondedAsync(
        OutboxRecord record, JsonElement root, InAppContext context, CancellationToken cancellationToken)
    {
        var tenantId = root.GetProperty("tenantId").GetGuid();
        var leadMemberId = root.GetProperty("leadMemberId").GetGuid();
        if (!await CanReceiveAsync(tenantId, leadMemberId, cancellationToken))
        {
            return [];
        }

        var quotationId = root.GetProperty("quotationId").GetGuid();
        var data = JsonSerializer.Serialize(new
        {
            answer = root.GetProperty("answer").GetString(),
            quotationId,
            quotationNumber = root.GetProperty("quotationNumber").GetString(),
            name = root.GetProperty("name").GetString(),
        });
        return
        [
            InAppNotification.Create(
                tenantId,
                leadMemberId,
                InAppNotificationKind.ProjectQuotationClientResponded,
                resourceId: quotationId,
                data,
                dedupeKey: $"project-quotation:{quotationId:D}:client-responded:{root.GetProperty("version").GetInt64()}",
                sourceMessageId: record.Id,
                createdAt: context.Clock.UtcNow),
        ];
    }

    /// <summary>
    /// One entry for the lead of a sent project quotation, only if they can still read projects (<see cref="CanReceiveAsync"/>). The
    /// two follow-up notices differ only in their kind, the name of the notice in the key and the date they carry
    /// (<paramref name="dateKey"/>, copied as the event wrote it).
    /// </summary>
    private async Task<IReadOnlyList<InAppNotification>> BuildQuotationFollowUpAsync(
        OutboxRecord record,
        JsonElement root,
        InAppContext context,
        InAppNotificationKind kind,
        string notice,
        string dateKey,
        CancellationToken cancellationToken)
    {
        var tenantId = root.GetProperty("tenantId").GetGuid();
        var leadMemberId = root.GetProperty("leadMemberId").GetGuid();
        if (!await CanReceiveAsync(tenantId, leadMemberId, cancellationToken))
        {
            return [];
        }

        var quotationId = root.GetProperty("quotationId").GetGuid();
        var data = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["name"] = root.GetProperty("name").GetString(),
            ["quotationId"] = quotationId,
            ["quotationNumber"] = root.GetProperty("quotationNumber").GetString(),
            [dateKey] = root.GetProperty(dateKey).GetString(),
        });
        return
        [
            InAppNotification.Create(
                tenantId,
                leadMemberId,
                kind,
                resourceId: quotationId,
                data,
                dedupeKey: $"project-quotation:{quotationId:D}:{notice}:{root.GetProperty("linkId").GetGuid():D}",
                sourceMessageId: record.Id,
                createdAt: context.Clock.UtcNow),
        ];
    }

    /// <summary>
    /// The question of the notices addressed to one person (the hours, the support term and the four of the lead): whether they can still read projects
    /// (<see cref="IProjectNoticeRecipients"/>). The one of the timer (<see cref="BuildTimerRunningLong"/>) is the exception: it does not
    /// ask. Asked in a scope of its own, one per message, and it throws if the read fails, as <see cref="BuildForBillingAsync"/>.
    /// </summary>
    private async Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IProjectNoticeRecipients>()
            .CanReceiveAsync(tenantId, memberId, cancellationToken);
    }

    /// <summary>
    /// One entry for the responsible of the project, only if they can still read projects (<see cref="CanReceiveAsync"/>). Nobody takes
    /// their place and the notice is not kept for later: the message is processed with no entry.
    /// </summary>
    private async Task<IReadOnlyList<InAppNotification>> BuildHoursThresholdAsync(
        OutboxRecord record, JsonElement root, InAppContext context, CancellationToken cancellationToken)
    {
        var status = root.GetProperty("status").GetString();
        var kind = status switch
        {
            "AtRisk" => InAppNotificationKind.ProjectHoursAtRisk,
            "Over" => InAppNotificationKind.ProjectHoursOver,
            _ => throw new InvalidOperationException($"Unknown hours status '{status}' in message {record.Id}."),
        };
        var tenantId = root.GetProperty("tenantId").GetGuid();
        var responsibleMemberId = root.GetProperty("responsibleMemberId").GetGuid();
        if (!await CanReceiveAsync(tenantId, responsibleMemberId, cancellationToken))
        {
            return [];
        }

        var projectId = root.GetProperty("projectId").GetGuid();
        var data = JsonSerializer.Serialize(new
        {
            projectId,
            projectName = root.GetProperty("projectName").GetString(),
            loggedMinutes = root.GetProperty("loggedMinutes").GetInt32(),
            estimatedMinutes = root.GetProperty("estimatedMinutes").GetInt32(),
        });
        return
        [
            InAppNotification.Create(
                tenantId,
                responsibleMemberId,
                kind,
                resourceId: projectId,
                data,
                dedupeKey: $"project-hours:{projectId:D}:{root.GetProperty("notice").GetInt32()}",
                sourceMessageId: record.Id,
                createdAt: context.Clock.UtcNow),
        ];
    }

    /// <summary>
    /// One entry for the responsible of the closed project, only if they can still read projects (<see cref="CanReceiveAsync"/>). As with
    /// the hours, nobody takes their place and the notice is not kept for later: the message is processed with no entry.
    /// </summary>
    private async Task<IReadOnlyList<InAppNotification>> BuildSupportEndingAsync(
        OutboxRecord record, JsonElement root, InAppContext context, CancellationToken cancellationToken)
    {
        var tenantId = root.GetProperty("tenantId").GetGuid();
        var responsibleMemberId = root.GetProperty("responsibleMemberId").GetGuid();
        if (!await CanReceiveAsync(tenantId, responsibleMemberId, cancellationToken))
        {
            return [];
        }

        var projectId = root.GetProperty("projectId").GetGuid();
        var data = JsonSerializer.Serialize(new
        {
            projectId,
            projectName = root.GetProperty("projectName").GetString(),
            endsOn = root.GetProperty("endsOn").GetString(),
        });
        return
        [
            InAppNotification.Create(
                tenantId,
                responsibleMemberId,
                InAppNotificationKind.ProjectSupportEnding,
                resourceId: projectId,
                data,
                dedupeKey: $"project-support-ending:{root.GetProperty("closingId").GetGuid():D}",
                sourceMessageId: record.Id,
                createdAt: context.Clock.UtcNow),
        ];
    }

    private static IReadOnlyList<InAppNotification> BuildTimerRunningLong(OutboxRecord record, JsonElement root, InAppContext context)
    {
        var storyId = root.GetProperty("storyId").GetGuid();
        var data = JsonSerializer.Serialize(new
        {
            projectId = root.GetProperty("projectId").GetGuid(),
            storyId,
            storyKey = root.GetProperty("storyKey").GetString(),
            startedAt = root.GetProperty("startedAt").GetDateTimeOffset(),
        });
        return
        [
            InAppNotification.Create(
                root.GetProperty("tenantId").GetGuid(),
                root.GetProperty("memberId").GetGuid(),
                InAppNotificationKind.ProjectTimerRunningLong,
                resourceId: storyId,
                data,
                dedupeKey: $"project-timer-running-long:{root.GetProperty("timerId").GetGuid():D}",
                sourceMessageId: record.Id,
                createdAt: context.Clock.UtcNow),
        ];
    }
}
