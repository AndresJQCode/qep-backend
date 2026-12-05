using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.Infrastructure.InApp;

/// <summary>
/// Spec 2026-12-04 (push de mensaje entrante) §2.2: <c>messaging.message.received.v1</c>, which the live ingestion writes in its own
/// transaction for each new inbound message, becomes one push delivery per recipient. It is push only: an inbound message has no bell entry,
/// so <see cref="BuildAsync"/> builds none and the rows are written by the hook. A consumer of its own, apart from
/// <see cref="ConversationsInAppConsumer"/>, so its claim, its attempts and its inbox never hold back the bell of assignments.
/// <para>
/// The event name is a literal (Notifications does not reference Messaging) and the payload is read by name: ids and flags only, never the
/// text. The recipients are the assignee, or every reader of the tenant when nobody is assigned (D-2, P-2); an inbound the bot is going to
/// answer is not pushed (P-1). The key is the message, per member: a republished event finds it taken.
/// </para>
/// </summary>
internal sealed partial class ConversationsPushConsumer : InAppOutboxConsumer
{
    internal const string InboundEvent = "messaging.message.received.v1";

    /// <summary>Like the free urgent task of WMS: past this many readers the push stops and a warning says so, so a tenant with thousands of
    /// members does not turn one inbound message into thousands of rows.</summary>
    internal const int MaxRecipients = 200;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ConversationsPushConsumer> _logger;
    private readonly IOptions<NotificationsOptions> _options;

    public ConversationsPushConsumer(
        IServiceScopeFactory scopeFactory, ILogger<ConversationsPushConsumer> logger, IOptions<NotificationsOptions> options)
        : base(scopeFactory, logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options;
    }

    protected override string Consumer => "notifications.push.conversations";

    protected override IReadOnlyCollection<string> EventNames => [InboundEvent];

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Inbound message {MessageId} of tenant {TenantId} has {Readers} conversation readers; only the first {Max} are pushed.")]
    private static partial void LogRecipientsCapped(ILogger logger, Guid messageId, Guid tenantId, int readers, int max);

    // Push only (spec §2.2): the hook writes the deliveries even though no entry is built.
    protected override bool RunsHookWithoutEntries(OutboxRecord record) => true;

    protected override Task<IReadOnlyList<InAppNotification>> BuildAsync(
        OutboxRecord record, InAppContext context, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<InAppNotification>>([]);

    /// <summary>
    /// Inside the write transaction of Notifications, before the processed mark. With <c>Push:Provider = off</c> (the default) nothing is
    /// written. The readers are read from Tenancy in a scope of their own (another connection): if that read fails, the hook throws, the
    /// transaction is undone and the message is retried when its lease expires.
    /// </summary>
    protected override async Task OnInsertedAsync(
        NotificationsDbContext dbContext,
        OutboxRecord record,
        IReadOnlyList<InAppNotification> inserted,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (string.Equals(_options.Value.Push.Provider, PushOptions.OffProvider, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var document = JsonDocument.Parse(record.PayloadJson);
        var root = document.RootElement;
        // P-1: the bot is going to answer it; pushing every reader while it does would only be noise.
        if (root.GetProperty("automationQueued").GetBoolean())
        {
            return;
        }

        var tenantId = root.GetProperty("tenantId").GetGuid();
        var conversationId = root.GetProperty("conversationId").GetGuid();
        var messageId = root.GetProperty("messageId").GetGuid();
        var assigned = root.TryGetProperty("assignedMemberId", out var assignee) && assignee.ValueKind == JsonValueKind.String
            ? assignee.GetGuid()
            : (Guid?)null;

        IReadOnlyList<Guid> recipients = assigned is { } member
            ? [member]
            : await ReadersAsync(tenantId, messageId, cancellationToken);

        var dedupeKey = "messaging-inbound:" + messageId.ToString("D");
        var created = now.ToUniversalTime();
        foreach (var recipient in recipients)
        {
            // ON CONFLICT: a republished event, or a hook that ran in an earlier claim, writes nothing twice.
            await dbContext.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO notifications.push_deliveries
                    (id, tenant_id, member_id, kind, task_id, warehouse_id, conversation_id, in_app_notification_id, dedupe_key, status,
                     attempts, created_at)
                VALUES ({Guid.CreateVersion7()}, {tenantId}, {recipient}, {PushKinds.ConversationMessageReceived}, NULL, NULL, {conversationId},
                        NULL, {dedupeKey}, 'Pending', 0, {created})
                ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING
                """,
                CancellationToken.None);
        }
    }

    // Listed by the tenant of the event (the one the ingestion routed the connection to), never another one.
    private async Task<IReadOnlyList<Guid>> ReadersAsync(Guid tenantId, Guid messageId, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var readers = await scope.ServiceProvider.GetRequiredService<IPushRecipientGate>()
            .ListConversationReadersAsync(tenantId, cancellationToken);
        if (readers.Count <= MaxRecipients)
        {
            return readers;
        }

        LogRecipientsCapped(_logger, messageId, tenantId, readers.Count, MaxRecipients);
        return [.. readers.Take(MaxRecipients)];
    }
}
