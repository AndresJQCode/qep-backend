using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Modules.Storage.Infrastructure.Persistence;
using Npgsql;
using static Modules.Storage.IntegrationTests.PaymentProofStorageHarness;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// El consumidor reclamado genérico de <c>BuildingBlocks.Infrastructure.Messaging</c> (spec 2026-12-12, paso 3) en sus dos modos, contra
/// Storage real. Lo que entra es lo que usa un módulo: el lote, el <c>process</c> y el <c>onFailure</c>. Los eventos se insertan en
/// <c>platform.outbox_messages</c> con nombres propios de la prueba, así que ningún consumidor de Storage los toca.
/// </summary>
public sealed class GenericClaimedOutboxConsumerTests
{
    private const string Consumer = "storage.test-consumer";
    private const string EventName = "storage.test.event.v1";
    private const string OtherEventName = "storage.test.other-event.v1";
    private const string EffectEventName = "storage.test.effect.v1";

    private static readonly IReadOnlyList<TimeSpan> Curve =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ABatchTakesOnlyItsEventsAndSkipsProcessedOnes()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var pending = await AddEventAsync(factory, EventName, 1);
        var finished = await AddEventAsync(factory, EventName, 2);
        await AddEventAsync(factory, OtherEventName, 3);
        await FinishAsync(factory, finished);
        var seen = new List<Guid>();

        await ConsumerFor(factory, ClaimMode.CurveLease).ProcessBatchAsync(
            (message, _) =>
            {
                seen.Add(message.Record.Id);
                return Task.CompletedTask;
            },
            (_, _, _) => { },
            Ct);

        Assert.Equal([pending], seen);
    }

    [Fact]
    public async Task AFailureDoesNotStopTheBatchAndReportsTheAttempt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var failing = await AddEventAsync(factory, EventName, 1);
        var healthy = await AddEventAsync(factory, EventName, 2);
        var processed = new List<Guid>();
        var failures = new List<(string Message, Guid Id, int? Attempts)>();

        await ConsumerFor(factory, ClaimMode.CurveLease).ProcessBatchAsync(
            (message, _) =>
            {
                if (message.Record.Id == failing)
                {
                    throw new InvalidOperationException("boom");
                }

                processed.Add(message.Record.Id);
                return Task.CompletedTask;
            },
            (exception, record, attempts) => failures.Add((exception.Message, record.Id, attempts)),
            Ct);

        Assert.Equal([healthy], processed);
        Assert.Equal([("boom", failing, (int?)1)], failures);
    }

    [Fact]
    public async Task InCurveLeaseModeAFailedMessageReturnsWhenItsClaimExpires()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        var before = DateTimeOffset.UtcNow;

        await ConsumerFor(factory, ClaimMode.CurveLease).ProcessBatchAsync(
            (_, _) => throw new InvalidOperationException("boom"), (_, _, _) => { }, Ct);

        // Nada se reprograma: queda el reclamo del primer intento, 5 s desde que se tomó.
        var row = await FindAsync(database.GetConnectionString(), messageId);
        Assert.Equal(1, row.Attempts);
        Assert.InRange(row.ClaimedUntil!.Value, before.AddSeconds(4), DateTimeOffset.UtcNow.AddSeconds(6));
    }

    [Fact]
    public async Task InFixedLeaseModeAFailedMessageIsRescheduledWithTheCurve()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        var before = DateTimeOffset.UtcNow;

        await ConsumerFor(factory, ClaimMode.FixedLease).ProcessBatchAsync(
            (_, _) => throw new InvalidOperationException("boom"), (_, _, _) => { }, Ct);

        // El reclamo largo de 2 min se acorta a la espera de la curva: 5 s tras el primer intento, no 2 min.
        var row = await FindAsync(database.GetConnectionString(), messageId);
        Assert.Equal(1, row.Attempts);
        Assert.InRange(row.ClaimedUntil!.Value, before.AddSeconds(4), DateTimeOffset.UtcNow.AddSeconds(6));
    }

    [Fact]
    public async Task InFixedLeaseModeAMessageThatAsksToRetryLaterReturnsWithTheCurve()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        var before = DateTimeOffset.UtcNow;
        var consumer = ConsumerFor(factory, ClaimMode.FixedLease);

        await consumer.ProcessBatchAsync(
            (message, token) => consumer.ScheduleRetryAsync(message, token), (_, _, _) => { }, Ct);

        var row = await FindAsync(database.GetConnectionString(), messageId);
        Assert.Null(row.ProcessedAt);
        Assert.InRange(row.ClaimedUntil!.Value, before.AddSeconds(4), DateTimeOffset.UtcNow.AddSeconds(6));
    }

    [Fact]
    public async Task InCurveLeaseModeTheMarkIsSavedOnlyWithTheCallersSaveChanges()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var unsaved = await AddEventAsync(factory, EventName, 1);
        var saved = await AddEventAsync(factory, EventName, 2);
        var consumer = ConsumerFor(factory, ClaimMode.CurveLease);

        await consumer.ProcessBatchAsync(
            async (message, token) =>
            {
                await consumer.MarkProcessedAsync(message, token);
                if (message.Record.Id == saved)
                {
                    await message.DbContext.SaveChangesAsync(token);
                }
            },
            (_, _, _) => { },
            Ct);

        Assert.Null((await FindAsync(database.GetConnectionString(), unsaved)).ProcessedAt);
        Assert.NotNull((await FindAsync(database.GetConnectionString(), saved)).ProcessedAt);
    }

    [Fact]
    public async Task InFixedLeaseModeTheMarkThrowsWhenAnotherReplicaAlreadyFinished()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        var consumer = ConsumerFor(factory, ClaimMode.FixedLease);
        var failures = new List<Exception>();

        await consumer.ProcessBatchAsync(
            async (message, token) =>
            {
                await using var transaction = await message.DbContext.Database.BeginTransactionAsync(token);
                message.DbContext.Outbox.Add(NewOutboxMessage(EffectEventName, DateTimeOffset.UtcNow));
                await message.DbContext.SaveChangesAsync(token);

                // Otra réplica terminó el mensaje entre el reclamo de ésta y su marca.
                await FinishAsync(factory, messageId);

                await consumer.MarkProcessedAsync(message, token);
                await transaction.CommitAsync(token);
            },
            (exception, _, _) => failures.Add(exception),
            Ct);

        Assert.IsType<InvalidOperationException>(Assert.Single(failures));
        // La transacción de quien llama se deshizo: su efecto no quedó.
        Assert.Equal(0, await CountEventsAsync(database.GetConnectionString(), EffectEventName));
    }

    [Fact]
    public async Task InFixedLeaseModeTheMarkWithoutTheCallersTransactionThrowsAndMarksNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        var consumer = ConsumerFor(factory, ClaimMode.FixedLease);
        var failures = new List<Exception>();

        await consumer.ProcessBatchAsync(
            (message, token) => consumer.MarkProcessedAsync(message, token),
            (exception, _, _) => failures.Add(exception),
            Ct);

        Assert.IsType<InvalidOperationException>(Assert.Single(failures));
        var row = await FindAsync(database.GetConnectionString(), messageId);
        Assert.Null(row.ProcessedAt);
        Assert.Equal(1, row.Attempts);
    }

    [Fact]
    public async Task ScheduleRetryIsOnlyForFixedLease()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var record = new StorageOutboxMessage { Id = messageId, EventName = EventName };
        var message = new ClaimedMessage<StorageDbContext, StorageOutboxMessage>(
            scope.ServiceProvider, dbContext, record, DateTimeOffset.UtcNow, 1);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ConsumerFor(factory, ClaimMode.CurveLease).ScheduleRetryAsync(message, Ct));
    }

    [Fact]
    public async Task AFullBatchReportsThatThereIsMore()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        for (var index = 1; index <= 21; index++)
        {
            await AddEventAsync(factory, EventName, index);
        }

        var consumer = ConsumerFor(factory, ClaimMode.CurveLease);
        var processed = 0;
        async Task FinishEachAsync(ClaimedMessage<StorageDbContext, StorageOutboxMessage> message, CancellationToken token)
        {
            await consumer.MarkProcessedAsync(message, token);
            await message.DbContext.SaveChangesAsync(token);
            processed++;
        }

        Assert.True(await consumer.ProcessBatchAsync(FinishEachAsync, (_, _, _) => { }, Ct));
        Assert.Equal(20, processed);

        Assert.False(await consumer.ProcessBatchAsync(FinishEachAsync, (_, _, _) => { }, Ct));
        Assert.Equal(21, processed);
    }

    private static ClaimedOutboxConsumer<StorageDbContext, StorageInboxMessage, StorageOutboxMessage> ConsumerFor(
        StorageApiFactory factory, ClaimMode mode) =>
        new(factory.Services.GetRequiredService<IServiceScopeFactory>(), new ClaimedOutboxOptions(Consumer, [EventName], Curve, mode));

    private static StorageOutboxMessage NewOutboxMessage(string eventName, DateTimeOffset occurredAt)
    {
        var id = Guid.CreateVersion7();
        return new StorageOutboxMessage
        {
            Id = id,
            EventName = eventName,
            PayloadJson = "{}",
            CorrelationId = id.ToString(),
            OccurredAt = occurredAt,
        };
    }

    /// <summary>Un evento del outbox de plataforma; <paramref name="order"/> son los segundos desde un instante fijo, para que el lote
    /// los tome en ese orden.</summary>
    private static async Task<Guid> AddEventAsync(StorageApiFactory factory, string eventName, int order)
    {
        var message = NewOutboxMessage(eventName, new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero).AddSeconds(order));
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        dbContext.Outbox.Add(message);
        await dbContext.SaveChangesAsync(Ct);
        return message.Id;
    }

    /// <summary>Lo deja terminado para el consumidor de la prueba: lo reclama y lo marca, como lo haría una réplica.</summary>
    private static async Task FinishAsync(StorageApiFactory factory, Guid messageId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var now = DateTimeOffset.UtcNow;
        await InboxClaims.TryClaimAsync<StorageInboxMessage>(dbContext, Consumer, messageId, now, Curve, Ct);
        Assert.True(await InboxClaims.TryMarkProcessedAsync<StorageInboxMessage>(dbContext, Consumer, messageId, now, Ct));
    }

    private sealed record InboxRow(DateTimeOffset? ProcessedAt, DateTimeOffset? ClaimedUntil, int Attempts);

    private static async Task<InboxRow> FindAsync(string connectionString, Guid messageId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT processed_at, claimed_until, attempts FROM storage.inbox_messages WHERE consumer = @consumer AND message_id = @id",
            connection);
        command.Parameters.AddWithValue("consumer", Consumer);
        command.Parameters.AddWithValue("id", messageId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        return new InboxRow(
            reader.IsDBNull(0) ? null : reader.GetFieldValue<DateTimeOffset>(0),
            reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1),
            reader.GetInt32(2));
    }

    private static async Task<long> CountEventsAsync(string connectionString, string eventName)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM platform.outbox_messages WHERE event_name = @name", connection);
        command.Parameters.AddWithValue("name", eventName);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
