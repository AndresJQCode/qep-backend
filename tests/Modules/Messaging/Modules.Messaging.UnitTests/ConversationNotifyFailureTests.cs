using Microsoft.Extensions.Logging;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;

namespace Modules.Messaging.UnitTests;

/// <summary>Spec 2026-12-11 CA-2: si el <c>pg_notify</c> a la bandeja falla después del commit, tomar, marcar leída/no leída (también
/// desde un mensaje), resolver y reabrir responden igual que sin el fallo: el cambio ya está guardado y el fallo queda en el log.</summary>
public sealed class ConversationNotifyFailureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MessagingTestBed _bed = new();
    private readonly OpenCustomerConversationFixture _fixture;
    private readonly CapturingLogger<ConversationChangeNotice> _log = new();

    public ConversationNotifyFailureTests()
    {
        _fixture = new OpenCustomerConversationFixture(_bed);
        _bed.Notifier.Fail = new InvalidOperationException("pg_notify caído");
    }

    private ConversationChangeNotice Notice => new(_bed.Notifier, _log);

    private void AssertTheFailureWasLoggedOnce(Guid conversationId)
    {
        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains(conversationId.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.Equal("pg_notify caído", entry.Exception?.Message);
    }

    [Fact]
    public async Task TakingAConversationSucceedsWhenTheNotifierFails()
    {
        var row = _bed.OpenConversation(lastInboundHoursAgo: 1);
        var handler = new TakeConversationHandler(_fixture.Steps(Notice), _fixture.Inbox, new NoBotDelegations());

        var summary = await handler.HandleAsync(new TakeConversationCommand(_bed.TenantId, row.Id, _fixture.VersionOf(row.Id)), Ct);

        Assert.Equal(_bed.MemberId, summary.AssignedTo?.MemberId);
        Assert.Equal(_bed.MemberId, _fixture.AssignedOf(row.Id));
        Assert.Equal(1, _fixture.UnitOfWork.Saves);
        AssertTheFailureWasLoggedOnce(row.Id);
    }

    [Fact]
    public async Task MarkingReadSucceedsAndStillSendsTheReceiptWhenTheNotifierFails()
    {
        var row = _bed.OpenConversation(lastInboundHoursAgo: 1, lastInboundWamid: "wamid.in");
        var repository = new MarkingConversationRepository
        {
            NextRead = new ReadReceiptTarget(_bed.ConnectionId, "wamid.in", _bed.Now.AddHours(-1)),
        };
        var handler = new MarkConversationReadHandler(
            repository, _bed.Receipts, _bed.TenantModules, _fixture.Context, new FakeClock(_bed.Now), Notice);

        var changed = await handler.HandleAsync(new MarkConversationReadCommand(_bed.TenantId, row.Id), Ct);

        Assert.True(changed);
        Assert.Equal("wamid.in", Assert.Single(_bed.Meta.ReadReceipts));
        AssertTheFailureWasLoggedOnce(row.Id);
    }

    [Fact]
    public async Task MarkingUnreadSucceedsWhenTheNotifierFails()
    {
        var row = _bed.OpenConversation(lastInboundHoursAgo: 1);
        var repository = new MarkingConversationRepository { NextUnread = true };
        var handler = new MarkConversationUnreadHandler(repository, _bed.TenantModules, _fixture.Context, new FakeClock(_bed.Now), Notice);

        var changed = await handler.HandleAsync(new MarkConversationUnreadCommand(_bed.TenantId, row.Id), Ct);

        Assert.True(changed);
        AssertTheFailureWasLoggedOnce(row.Id);
    }

    [Fact]
    public async Task MarkingUnreadFromAMessageSucceedsWhenTheNotifierFails()
    {
        var row = _bed.OpenConversation(lastInboundHoursAgo: 1);
        var repository = new MarkingConversationRepository { NextUnreadFrom = UnreadFromOutcome.Marked };
        var handler = new MarkUnreadFromMessageHandler(repository, _bed.TenantModules, _fixture.Context, new FakeClock(_bed.Now), Notice);

        var changed = await handler.HandleAsync(new MarkUnreadFromMessageCommand(_bed.TenantId, row.Id, Guid.CreateVersion7()), Ct);

        Assert.True(changed);
        AssertTheFailureWasLoggedOnce(row.Id);
    }

    [Fact]
    public async Task ResolvingSucceedsWhenTheNotifierFails()
    {
        var row = _bed.OpenConversation(lastInboundHoursAgo: 1);
        var handler = new ResolveConversationHandler(
            _fixture.Repository, _bed.Conversations, new NoResolutionReasons(), _fixture.UnitOfWork, _fixture.Audit, _fixture.Events,
            _fixture.Summaries, _fixture.Caller, _bed.TenantModules, _fixture.Context, new FakeClock(_bed.Now), Notice, _bed.Receipts,
            new ResolveConversationValidator(), _fixture.Inbox, new NoBotDelegations());

        var summary = await handler.HandleAsync(new ResolveConversationCommand(_bed.TenantId, row.Id, _fixture.VersionOf(row.Id)), Ct);

        Assert.Equal("Resolved", summary.Status);
        Assert.Equal(1, _fixture.UnitOfWork.Saves);
        AssertTheFailureWasLoggedOnce(row.Id);
    }

    [Fact]
    public async Task ReopeningSucceedsWhenTheNotifierFails()
    {
        var row = _bed.OpenConversation(lastInboundHoursAgo: 1, resolved: true);
        var handler = new ReopenConversationHandler(
            _fixture.Repository, _bed.Conversations, _fixture.UnitOfWork, _fixture.Audit, _fixture.Events, _fixture.Summaries, _fixture.Caller,
            _bed.TenantModules, _fixture.Context, new FakeClock(_bed.Now), Notice);

        var summary = await handler.HandleAsync(new ReopenConversationCommand(_bed.TenantId, row.Id, _fixture.VersionOf(row.Id)), Ct);

        Assert.Equal("Open", summary.Status);
        Assert.Equal(1, _fixture.UnitOfWork.Saves);
        AssertTheFailureWasLoggedOnce(row.Id);
    }
}

/// <summary>Sólo lo que usan marcar leída, no leída y no leída desde un mensaje: el resultado que se le ponga; lo demás no se llama.</summary>
internal sealed class MarkingConversationRepository : IConversationRepository
{
    public ReadReceiptTarget? NextRead { get; set; }

    public bool NextUnread { get; set; }

    public UnreadFromOutcome NextUnreadFrom { get; set; }

    public Task<ReadReceiptTarget?> MarkReadAsync(Guid tenantId, Guid conversationId, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult(NextRead);

    public Task<bool> MarkUnreadAsync(Guid tenantId, Guid conversationId, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult(NextUnread);

    public Task<UnreadFromOutcome> MarkUnreadFromAsync(Guid tenantId, Guid conversationId, Guid messageId, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult(NextUnreadFrom);

    public Task<Conversation?> FindAsync(Guid tenantId, Guid conversationId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<AutoAssignOutcome> TryAutoAssignAsync(Guid tenantId, Guid conversationId, Guid memberId, Guid actorUserId, DateTimeOffset now, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<RepliedTarget?> MarkRepliedAsync(Guid tenantId, Guid conversationId, int seen, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> ExistsAsync(Guid tenantId, Guid conversationId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> SetAutomationStepAsync(Guid tenantId, Guid conversationId, string? stepTitle, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> SetAutomationChatbotAsync(Guid tenantId, Guid conversationId, Guid chatbotId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Guid?> LinkCustomerAsync(Guid tenantId, Guid conversationId, Guid customerId, bool created, DateTimeOffset now, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

/// <summary>Resolver sin motivo no toca el repositorio de motivos.</summary>
internal sealed class NoResolutionReasons : IResolutionReasonRepository
{
    public Task<ResolutionReason?> FindActiveAsync(Guid tenantId, Guid reasonId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ResolutionReason?> FindActiveByNameAsync(Guid tenantId, string trimmedName, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> CountActiveAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<ResolutionReason>> ListActiveAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Add(ResolutionReason reason) => throw new NotSupportedException();
}
