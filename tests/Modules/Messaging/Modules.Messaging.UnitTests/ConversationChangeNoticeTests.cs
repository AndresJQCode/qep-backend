using Microsoft.Extensions.Logging;
using Modules.Messaging.Application;

namespace Modules.Messaging.UnitTests;

/// <summary>Spec 2026-12-11 CA-2: el aviso a la bandeja va después del commit; si <c>pg_notify</c> falla se registra y el caso de uso
/// sigue, porque el cambio ya está guardado.</summary>
public sealed class ConversationChangeNoticeTests
{
    [Fact]
    public async Task AFailingNotifierIsLoggedAndDoesNotThrow()
    {
        var notifier = new FakeMessagingNotifier { Fail = new InvalidOperationException("pg_notify caído") };
        var logger = new CapturingLogger<ConversationChangeNotice>();
        var notice = new ConversationChangeNotice(notifier, logger);
        var conversationId = Guid.CreateVersion7();

        await notice.NotifyAsync(Guid.CreateVersion7(), conversationId);

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains(conversationId.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.Equal("pg_notify caído", entry.Exception?.Message);
    }

    [Fact]
    public async Task ANotifierThatWorksPublishesTheChange()
    {
        var notifier = new FakeMessagingNotifier();
        var notice = new ConversationChangeNotice(notifier, new CapturingLogger<ConversationChangeNotice>());
        var tenantId = Guid.CreateVersion7();
        var conversationId = Guid.CreateVersion7();

        await notice.NotifyAsync(tenantId, conversationId);

        var published = Assert.Single(notifier.Events);
        Assert.Equal(MessagingEventKinds.ConversationChanged, published.Kind);
        Assert.Equal(tenantId, published.TenantId);
        Assert.Equal(conversationId, published.ConversationId);
    }
}

/// <summary>Anota nivel, mensaje ya formateado y la excepción de cada entrada.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        Entries.Add((logLevel, formatter(state, exception), exception));
    }
}
