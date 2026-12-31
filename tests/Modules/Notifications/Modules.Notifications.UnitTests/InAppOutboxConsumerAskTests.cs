using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.InApp;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.UnitTests;

// Tarjeta 954: la pregunta a un puerto corre en un scope propio por mensaje (los roles se recuerdan durante el scope).
public sealed class InAppOutboxConsumerAskTests
{
    [Fact]
    public async Task EachQuestionRunsInAScopeOfItsOwn()
    {
        await using var services = new ServiceCollection().AddScoped<Port>().BuildServiceProvider();
        var consumer = new AskingConsumer(services.GetRequiredService<IServiceScopeFactory>());

        var first = await consumer.AskPortAsync();
        var firstWasClosed = first.IsDisposed;
        var second = await consumer.AskPortAsync();

        Assert.NotSame(first, second);
        Assert.True(firstWasClosed);
        Assert.True(second.IsDisposed);
    }

    [Fact]
    public async Task AFailedQuestionIsThrown()
    {
        await using var services = new ServiceCollection().AddScoped<Port>().BuildServiceProvider();
        var consumer = new AskingConsumer(services.GetRequiredService<IServiceScopeFactory>());

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => consumer.AskFailingAsync(new InvalidOperationException("boom")));

        Assert.Equal("boom", thrown.Message);
    }

    private sealed class Port : IAsyncDisposable
    {
        public bool IsDisposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class AskingConsumer(IServiceScopeFactory scopeFactory) : InAppOutboxConsumer(scopeFactory, NullLogger.Instance)
    {
        protected override string Consumer => "test.asking";

        protected override IReadOnlyCollection<string> EventNames => ["test.event.v1"];

        public Task<Port> AskPortAsync() => AskAsync<Port, Port>(Task.FromResult);

        public Task<bool> AskFailingAsync(Exception failure) => AskAsync<Port, bool>(_ => Task.FromException<bool>(failure));

        protected override Task<IReadOnlyList<InAppNotification>> BuildAsync(
            OutboxRecord record, InAppContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
