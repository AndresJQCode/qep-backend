using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.Infrastructure.InApp;

/// <summary>
/// Tarjeta 943: <c>purchases.order.wholesale-confirmed.v1</c> becomes <see cref="InAppNotificationKind.WholesaleOrderApproved"/> for
/// <c>createdByMemberId</c> (already a member), only if they can still read purchase orders (<see cref="IPurchaseNoticeRecipients"/>:
/// active membership, <c>purchases.order.read</c> and the Purchases module on); otherwise the message is processed with no entry and
/// nobody else is told. The key of the entry is the order, never the message: an order is confirmed once, so the same fact in another
/// message stops at the unique index. The entry resolves nothing and writes no push row.
/// </summary>
internal sealed partial class PurchasesInAppConsumer(IServiceScopeFactory scopeFactory, ILogger<PurchasesInAppConsumer> logger)
    : InAppOutboxConsumer(scopeFactory, logger)
{
    // The contract of Purchases (PurchaseOrderWholesaleConfirmedEvent.EventName); Notifications does not reference that module.
    private const string WholesaleConfirmedEvent = "purchases.order.wholesale-confirmed.v1";

    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly ILogger<PurchasesInAppConsumer> _logger = logger;

    protected override string Consumer => "notifications.in-app.purchases";

    protected override IReadOnlyCollection<string> EventNames => [WholesaleConfirmedEvent];

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Outbox message {MessageId} of {Consumer}: the recipient cannot read purchase orders, so no entry is created.")]
    private static partial void LogNoRecipient(ILogger logger, Guid messageId, string consumer);

    protected override async Task<IReadOnlyList<InAppNotification>> BuildAsync(
        OutboxRecord record, InAppContext context, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(record.PayloadJson);
        var root = document.RootElement;
        var tenantId = root.GetProperty("tenantId").GetGuid();
        var createdByMemberId = root.GetProperty("createdByMemberId").GetGuid();
        if (!await CanReceiveAsync(tenantId, createdByMemberId, cancellationToken))
        {
            LogNoRecipient(_logger, record.Id, Consumer);
            return [];
        }

        var purchaseOrderId = root.GetProperty("purchaseOrderId").GetGuid();
        var data = JsonSerializer.Serialize(new
        {
            purchaseOrderId,
            purchaseOrderNumber = root.GetProperty("purchaseOrderNumber").GetString(),
            supplierId = root.GetProperty("supplierId").GetGuid(),
            withChanges = root.GetProperty("withChanges").GetBoolean(),
        });
        return
        [
            InAppNotification.Create(
                tenantId,
                createdByMemberId,
                InAppNotificationKind.WholesaleOrderApproved,
                resourceId: purchaseOrderId,
                data,
                dedupeKey: $"purchase-order-approved:{purchaseOrderId:D}",
                sourceMessageId: record.Id,
                createdAt: context.Clock.UtcNow),
        ];
    }

    // Asked in a scope of its own, one per message: TenantRoleCatalog remembers the roles for the life of its scope, and the one of
    // the tick lasts a whole batch. It throws if the read fails, so the message is retried.
    private async Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPurchaseNoticeRecipients>()
            .CanReceiveAsync(tenantId, memberId, cancellationToken);
    }
}
