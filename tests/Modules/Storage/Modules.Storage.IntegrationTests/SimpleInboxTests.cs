using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Storage.Infrastructure.Persistence;
using Npgsql;
using static Modules.Storage.IntegrationTests.PaymentProofStorageHarness;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// El inbox simple de <c>BuildingBlocks.Infrastructure.Messaging</c> (spec 2026-12-13) contra <c>storage.inbox_messages</c> real: la
/// marca vale sólo cuando quien llama guarda, se cuenta por consumidor y la clave deja un solo ganador. Los instantes son literales.
/// </summary>
public sealed class SimpleInboxTests
{
    private const string Consumer = "storage.a";
    private const string OtherConsumer = "storage.b";
    private const string EventName = "test.simple-inbox.v1";

    private static readonly DateTimeOffset ProcessedAt = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AMarkCountsOnlyAfterTheCallersSaveChanges()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();

        SimpleInbox.MarkProcessed<StorageInboxMessage>(dbContext, Consumer, messageId, ProcessedAt);
        Assert.False(await IsProcessedAsync(factory, Consumer, messageId));

        await dbContext.SaveChangesAsync(Ct);
        Assert.True(await IsProcessedAsync(factory, Consumer, messageId));
    }

    [Fact]
    public async Task AMarkedStorageRowIsBornProcessedWithTheColumnDefaults()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();

        await MarkAsync(factory, Consumer, messageId);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT processed_at, claimed_until, attempts FROM storage.inbox_messages WHERE consumer = @consumer AND message_id = @id",
            connection);
        command.Parameters.AddWithValue("consumer", Consumer);
        command.Parameters.AddWithValue("id", messageId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal(ProcessedAt, reader.GetFieldValue<DateTimeOffset>(0));
        Assert.True(reader.IsDBNull(1));
        Assert.Equal(1, reader.GetInt32(2));
    }

    [Fact]
    public async Task IsProcessedAnswersPerConsumerAndMessage()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();

        await MarkAsync(factory, Consumer, messageId);

        Assert.True(await IsProcessedAsync(factory, Consumer, messageId));
        Assert.False(await IsProcessedAsync(factory, OtherConsumer, messageId));
        Assert.False(await IsProcessedAsync(factory, Consumer, Guid.CreateVersion7()));
    }

    [Fact]
    public async Task ExcludeProcessedLeavesOutOnlyTheConsumersOwnRows()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var mine = await AddEventAsync(factory, EventName, minute: 1);
        var others = await AddEventAsync(factory, EventName, minute: 2);
        var unmarked = await AddEventAsync(factory, EventName, minute: 3);
        await MarkAsync(factory, Consumer, mine);
        await MarkAsync(factory, OtherConsumer, others);

        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var pending = await SimpleInbox
            .ExcludeProcessed<StorageInboxMessage, StorageOutboxMessage>(
                dbContext.Outbox.AsNoTracking().Where(record => record.EventName == EventName), dbContext, Consumer)
            .Select(record => record.Id)
            .ToListAsync(Ct);

        Assert.Equal(new[] { others, unmarked }.Order(), pending.Order());
    }

    [Fact]
    public async Task ExcludeProcessedKeepsTheCallersFilterOrderAndTake()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var fourth = await AddEventAsync(factory, EventName, minute: 50);
        var second = await AddEventAsync(factory, EventName, minute: 30);
        var third = await AddEventAsync(factory, EventName, minute: 40);
        var first = await AddEventAsync(factory, EventName, minute: 20);
        // Más viejos que los cuatro pendientes: uno ya procesado y otro de un evento que quien llama no pide.
        await MarkAsync(factory, Consumer, await AddEventAsync(factory, EventName, minute: 10));
        await AddEventAsync(factory, "test.another-event.v1", minute: 5);

        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var batch = await SimpleInbox
            .ExcludeProcessed<StorageInboxMessage, StorageOutboxMessage>(
                dbContext.Outbox.AsNoTracking().Where(record => record.EventName == EventName), dbContext, Consumer)
            .OrderBy(record => record.OccurredAt)
            .Take(2)
            .Select(record => record.Id)
            .ToListAsync(Ct);

        Assert.Equal([first, second], batch);
        Assert.DoesNotContain(third, batch);
        Assert.DoesNotContain(fourth, batch);
    }

    [Fact]
    public async Task ASecondMarkOfTheSameMessageCollidesWithTheKey()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();
        await using var winnerScope = factory.Services.CreateAsyncScope();
        await using var loserScope = factory.Services.CreateAsyncScope();
        var winner = winnerScope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var loser = loserScope.ServiceProvider.GetRequiredService<StorageDbContext>();
        SimpleInbox.MarkProcessed<StorageInboxMessage>(winner, Consumer, messageId, ProcessedAt);
        SimpleInbox.MarkProcessed<StorageInboxMessage>(loser, Consumer, messageId, ProcessedAt);

        await winner.SaveChangesAsync(Ct);
        await Assert.ThrowsAsync<DbUpdateException>(() => loser.SaveChangesAsync(Ct));

        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        Assert.Equal(1, await dbContext.Inbox.CountAsync(entry => entry.MessageId == messageId, Ct));
    }

    private static async Task MarkAsync(StorageApiFactory factory, string consumer, Guid messageId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        SimpleInbox.MarkProcessed<StorageInboxMessage>(dbContext, consumer, messageId, ProcessedAt);
        await dbContext.SaveChangesAsync(Ct);
    }

    private static async Task<bool> IsProcessedAsync(StorageApiFactory factory, string consumer, Guid messageId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        return await SimpleInbox.IsProcessedAsync<StorageInboxMessage>(dbContext, consumer, messageId, Ct);
    }

    private static async Task<Guid> AddEventAsync(StorageApiFactory factory, string eventName, int minute)
    {
        var id = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        dbContext.Outbox.Add(new StorageOutboxMessage
        {
            Id = id,
            EventName = eventName,
            CorrelationId = id.ToString(),
            OccurredAt = new DateTimeOffset(2026, 12, 13, 14, minute, 0, TimeSpan.Zero),
        });
        await dbContext.SaveChangesAsync(Ct);
        return id;
    }
}
