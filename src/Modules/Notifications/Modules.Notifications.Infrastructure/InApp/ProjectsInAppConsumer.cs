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
/// </summary>
internal sealed class ProjectsInAppConsumer(IServiceScopeFactory scopeFactory, ILogger<ProjectsInAppConsumer> logger)
    : InAppOutboxConsumer(scopeFactory, logger)
{
    protected override string Consumer => "notifications.in-app.projects";

    protected override IReadOnlyCollection<string> EventNames => [ProjectQuotationEvents.ScopeSubmitted];

    protected override Task<IReadOnlyList<InAppNotification>> BuildAsync(
        OutboxRecord record, InAppContext context, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(record.PayloadJson);
        var root = document.RootElement;
        var leadMemberId = root.GetProperty("leadMemberId").GetGuid();
        var submittedByMemberId = root.GetProperty("submittedByMemberId").GetGuid();
        if (leadMemberId == submittedByMemberId)
        {
            return Task.FromResult<IReadOnlyList<InAppNotification>>([]);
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
        return Task.FromResult<IReadOnlyList<InAppNotification>>(
        [
            InAppNotification.Create(
                root.GetProperty("tenantId").GetGuid(),
                leadMemberId,
                InAppNotificationKind.ProjectQuotationScopeSubmitted,
                resourceId: quotationId,
                data,
                dedupeKey: $"project-quotation:{quotationId:D}:scope-submitted:{version}",
                sourceMessageId: record.Id,
                createdAt: context.Clock.UtcNow),
        ]);
    }
}
