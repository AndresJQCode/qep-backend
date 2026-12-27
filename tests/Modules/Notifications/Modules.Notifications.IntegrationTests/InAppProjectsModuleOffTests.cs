using System.Text.Json;
using Modules.Notifications.Domain;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Tarjeta 815: con el módulo Proyectos apagado, un evento pendiente no deja campana y el mensaje queda procesado. La empresa con el módulo
/// encendido recibe los mismos eventos y es el control: sin ella, «ninguna entrada» pasaría sin probar nada.
/// </summary>
public sealed class InAppProjectsModuleOffTests
{
    private const string Consumer = "notifications.in-app.projects";

    [Fact]
    public async Task WithProjectsOffAPendingEventLeavesNoEntry()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (offTenantId, offOwnerUserId, _) = await RegisterProjectsOwnerAsync(factory, connectionString);
        var (onTenantId, onOwnerUserId, _) = await RegisterProjectsOwnerAsync(factory, connectionString);
        var offOwner = await MemberIdOfAsync(connectionString, offTenantId, offOwnerUserId);
        var onOwner = await MemberIdOfAsync(connectionString, onTenantId, onOwnerUserId);
        var offMessageIds = await InsertPendingEventsAsync(connectionString, offTenantId, offOwner);
        await InsertPendingEventsAsync(connectionString, onTenantId, onOwner);
        await TenantModuleTestSupport.TurnModuleOffAsync(factory.Services, offTenantId, TenantModuleKeys.Projects);

        await DrainAsync(factory, Consumer);

        Assert.Empty(await EntriesAsync(connectionString, offTenantId));
        Assert.DoesNotContain(publisher.Published, notice => notice.TenantId == offTenantId);
        foreach (var messageId in offMessageIds)
        {
            Assert.NotNull((await FindInboxAsync(connectionString, Consumer, messageId))!.ProcessedAt);
        }

        var entries = await EntriesAsync(connectionString, onTenantId);
        Assert.All(entries, entry => Assert.Equal(onOwner, entry.MemberId));
        Assert.Equal(
            [
                nameof(InAppNotificationKind.ProjectCutReady),
                nameof(InAppNotificationKind.ProjectHoursAtRisk),
                nameof(InAppNotificationKind.ProjectMilestoneDue),
                nameof(InAppNotificationKind.ProjectQuotationAwaitingReply),
                nameof(InAppNotificationKind.ProjectQuotationClientResponded),
                nameof(InAppNotificationKind.ProjectQuotationExpiring),
                nameof(InAppNotificationKind.ProjectQuotationScopeSubmitted),
                nameof(InAppNotificationKind.ProjectSupportEnding),
            ],
            entries.Select(entry => entry.Kind).Order(StringComparer.Ordinal));
    }

    // Un evento de cada uno, como los escribe el productor; la persona es responsable del proyecto en el de horas y en el del plazo de
    // soporte, y líder en los de cotización.
    private static async Task<IReadOnlyList<Guid>> InsertPendingEventsAsync(string connectionString, Guid tenantId, Guid memberId)
    {
        var occurredAt = DateTimeOffset.UtcNow;
        (string Name, object Payload)[] events =
        [
            ("projects.hours.threshold-reached.v1", new
            {
                tenantId,
                projectId = Guid.CreateVersion7(),
                projectName = "Portal de pacientes",
                responsibleMemberId = memberId,
                status = "AtRisk",
                loggedMinutes = 1440,
                estimatedMinutes = 1920,
                notice = 1,
                occurredAt,
            }),
            ("projects.support.ending.v1", new
            {
                tenantId,
                projectId = Guid.CreateVersion7(),
                projectName = "Portal de pacientes",
                responsibleMemberId = memberId,
                closingId = Guid.CreateVersion7(),
                endsOn = "2027-01-02",
                occurredAt,
            }),
            ("projects.milestone.due.v1", new
            {
                tenantId,
                projectId = Guid.CreateVersion7(),
                projectName = "Portal de pacientes",
                milestoneId = Guid.CreateVersion7(),
                milestoneName = "Cierre",
                chargeId = Guid.CreateVersion7(),
                dueOn = "2027-03-31",
                occurredAt,
            }),
            ("projects.billing-cut.ready.v1", new
            {
                tenantId,
                projectId = Guid.CreateVersion7(),
                projectName = "Portal de pacientes",
                chargeId = Guid.CreateVersion7(),
                cutOn = "2027-02-28",
                occurredAt,
            }),
            ("quotations.project-quotation.scope-submitted.v1", new
            {
                tenantId,
                quotationId = Guid.CreateVersion7(),
                quotationNumber = "QUO-2026-0001",
                name = "Portal de pacientes",
                leadMemberId = memberId,
                submittedByMemberId = Guid.CreateVersion7(),
                version = 3,
                occurredAt,
            }),
            ("quotations.project-quotation.client-responded.v1", new
            {
                tenantId,
                quotationId = Guid.CreateVersion7(),
                quotationNumber = "QUO-2026-0001",
                name = "Portal de pacientes",
                leadMemberId = memberId,
                answer = "ChangesRequested",
                version = 7,
                occurredAt,
            }),
            ("quotations.project-quotation.awaiting-reply.v1", new
            {
                tenantId,
                quotationId = Guid.CreateVersion7(),
                quotationNumber = "QUO-2026-0001",
                name = "Portal de pacientes",
                leadMemberId = memberId,
                linkId = Guid.CreateVersion7(),
                sentAt = "2026-12-04T15:00:00+00:00",
                occurredAt,
            }),
            ("quotations.project-quotation.expiring.v1", new
            {
                tenantId,
                quotationId = Guid.CreateVersion7(),
                quotationNumber = "QUO-2026-0001",
                name = "Portal de pacientes",
                leadMemberId = memberId,
                linkId = Guid.CreateVersion7(),
                validUntil = "2026-12-20",
                occurredAt,
            }),
        ];

        var messageIds = new List<Guid>();
        foreach (var (name, payload) in events)
        {
            messageIds.Add(await InsertOutboxAsync(connectionString, name, JsonSerializer.Serialize(payload)));
        }

        return messageIds;
    }
}
