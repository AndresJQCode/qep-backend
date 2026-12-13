using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Bootstrapper.UnitTests.Messaging;

/// <summary>
/// El inbox simple (spec 2026-12-13): marcar sólo rastrea la fila, y una entidad mal mapeada se rechaza antes de tocar nada. Sin
/// conexión: <c>UseNpgsql</c> sólo construye el modelo, así que un guardado lanzaría.
/// </summary>
public sealed class SimpleInboxTests
{
    [Fact]
    public void MarkingAddsTheProcessedRowWithoutSaving()
    {
        using var context = new InboxContext();
        var messageId = new Guid("0193b000-0000-7000-8000-000000000001");
        var processedAt = new DateTimeOffset(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);

        SimpleInbox.MarkProcessed<TestInbox>(context, "test.consumer", messageId, processedAt);

        var tracked = Assert.Single(context.ChangeTracker.Entries<TestInbox>());
        Assert.Equal(EntityState.Added, tracked.State);
        Assert.Equal(
            ("test.consumer", messageId, processedAt),
            (tracked.Entity.Consumer, tracked.Entity.MessageId, tracked.Entity.ProcessedAt));
    }

    [Fact]
    public void AnInboxWhoseKeyIsNotConsumerAndMessageIdIsRejected()
    {
        using var context = new WrongKeyContext();

        var error = Assert.Throws<InvalidOperationException>(
            () => SimpleInbox.MarkProcessed<TestInbox>(context, "test.consumer", Guid.CreateVersion7(), DateTimeOffset.UnixEpoch));

        Assert.Contains(nameof(TestInbox), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInboxEntityThatIsNotMappedIsRejected()
    {
        using var context = new EmptyContext();

        var error = Assert.Throws<InvalidOperationException>(
            () => SimpleInbox.MarkProcessed<TestInbox>(context, "test.consumer", Guid.CreateVersion7(), DateTimeOffset.UnixEpoch));

        Assert.Contains(nameof(TestInbox), error.Message, StringComparison.Ordinal);
    }

    public sealed class TestInbox : ISimpleInboxEntry<TestInbox>
    {
        public string Consumer { get; init; } = string.Empty;

        public Guid MessageId { get; init; }

        public DateTimeOffset ProcessedAt { get; init; }

        public static TestInbox Processed(string consumer, Guid messageId, DateTimeOffset processedAt) =>
            new() { Consumer = consumer, MessageId = messageId, ProcessedAt = processedAt };
    }

    private sealed class InboxContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql("Host=unused");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var inbox = modelBuilder.Entity<TestInbox>();
            inbox.ToTable("inbox_messages", "test_schema");
            inbox.HasKey(value => new { value.Consumer, value.MessageId });
        }
    }

    private sealed class WrongKeyContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql("Host=unused");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var inbox = modelBuilder.Entity<TestInbox>();
            inbox.ToTable("inbox_messages", "test_schema");
            inbox.HasKey(value => value.MessageId);
        }
    }

    private sealed class EmptyContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql("Host=unused");
    }
}
