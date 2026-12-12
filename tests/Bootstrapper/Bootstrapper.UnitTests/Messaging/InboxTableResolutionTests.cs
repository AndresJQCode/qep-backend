using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Bootstrapper.UnitTests.Messaging;

/// <summary>
/// La tabla del inbox sale del modelo de EF del <c>DbContext</c> del módulo, nunca de un literal (spec 2026-12-12, paso 2). Sin
/// conexión: <c>UseNpgsql</c> sólo construye el modelo y el generador de SQL, que es todo lo que la resolución necesita.
/// </summary>
public sealed class InboxTableResolutionTests
{
    [Fact]
    public void TheClaimTargetsTheTableTheModelMapsTheInboxTo()
    {
        using var context = new InboxContext();

        Assert.Equal("\"test_schema\".\"inbox_messages\"", InboxTable.Resolve<TestInbox>(context));
    }

    [Fact]
    public void AnInboxEntityThatIsNotMappedIsRejected()
    {
        using var context = new EmptyContext();

        var error = Assert.Throws<InvalidOperationException>(() => InboxTable.Resolve<TestInbox>(context));

        Assert.Contains(nameof(TestInbox), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInboxWithAColumnNamedOtherwiseIsRejected()
    {
        using var context = new RenamedColumnContext();

        var error = Assert.Throws<InvalidOperationException>(() => InboxTable.Resolve<RenamedInbox>(context));

        Assert.Contains("claimed_till", error.Message, StringComparison.Ordinal);
        Assert.Contains("claimed_until", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInboxWhoseKeyIsNotConsumerAndMessageIdIsRejected()
    {
        using var context = new WrongKeyContext();

        var error = Assert.Throws<InvalidOperationException>(() => InboxTable.Resolve<TestInbox>(context));

        Assert.Contains(nameof(TestInbox), error.Message, StringComparison.Ordinal);
    }

    public class TestInbox : IInboxEntry
    {
        public string Consumer { get; init; } = string.Empty;

        public Guid MessageId { get; init; }

        public DateTimeOffset? ProcessedAt { get; set; }

        public DateTimeOffset? ClaimedUntil { get; set; }

        public int Attempts { get; set; }
    }

    public sealed class RenamedInbox : TestInbox;

    private static void MapColumns(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TestInbox> inbox, string claimedUntil)
    {
        inbox.ToTable("inbox_messages", "test_schema");
        inbox.Property(value => value.Consumer).HasColumnName("consumer");
        inbox.Property(value => value.MessageId).HasColumnName("message_id");
        inbox.Property(value => value.ProcessedAt).HasColumnName("processed_at");
        inbox.Property(value => value.ClaimedUntil).HasColumnName(claimedUntil);
        inbox.Property(value => value.Attempts).HasColumnName("attempts");
    }

    private sealed class InboxContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql("Host=unused");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var inbox = modelBuilder.Entity<TestInbox>();
            inbox.HasKey(value => new { value.Consumer, value.MessageId });
            MapColumns(inbox, "claimed_until");
        }
    }

    private sealed class EmptyContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql("Host=unused");
    }

    private sealed class RenamedColumnContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql("Host=unused");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var inbox = modelBuilder.Entity<RenamedInbox>();
            inbox.HasKey(value => new { value.Consumer, value.MessageId });
            inbox.ToTable("inbox_messages", "test_schema");
            inbox.Property(value => value.Consumer).HasColumnName("consumer");
            inbox.Property(value => value.MessageId).HasColumnName("message_id");
            inbox.Property(value => value.ProcessedAt).HasColumnName("processed_at");
            inbox.Property(value => value.ClaimedUntil).HasColumnName("claimed_till");
            inbox.Property(value => value.Attempts).HasColumnName("attempts");
        }
    }

    private sealed class WrongKeyContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql("Host=unused");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var inbox = modelBuilder.Entity<TestInbox>();
            inbox.HasKey(value => value.MessageId);
            MapColumns(inbox, "claimed_until");
        }
    }
}
