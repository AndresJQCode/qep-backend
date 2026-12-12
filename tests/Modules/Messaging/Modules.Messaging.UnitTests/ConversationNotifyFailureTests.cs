using Microsoft.Extensions.Logging;
using Modules.Messaging.Application;

namespace Modules.Messaging.UnitTests;

/// <summary>Spec 2026-12-11 CA-2: si el <c>pg_notify</c> a la bandeja falla después del commit, tomar y reabrir responden igual que sin el
/// fallo: el cambio ya está guardado y el fallo queda en el log. Marcar leída/no leída (también desde un mensaje) y resolver se prueban en
/// <c>ConversationNotifyFailureApiTests</c> (integración): escriben por el repositorio y la base, que acá no se simulan.</summary>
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
