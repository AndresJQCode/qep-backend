using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Modules.Storage.Infrastructure.Persistence;
using Npgsql;
using static Modules.Storage.IntegrationTests.PaymentProofStorageHarness;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// El consumidor reclamado genérico de <c>BuildingBlocks.Infrastructure.Messaging</c> (spec 2026-12-12, paso 3), contra Storage
/// real. Lo que entra es lo que usa un módulo: el lote, el <c>process</c> y el <c>onFailure</c>. Los eventos se insertan en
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

        await ConsumerFor(factory).ProcessBatchAsync(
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

        await ConsumerFor(factory).ProcessBatchAsync(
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
    public async Task AFailedMessageIsRescheduledWithTheCurve()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        var before = DateTimeOffset.UtcNow;

        await ConsumerFor(factory).ProcessBatchAsync(
            (_, _) => throw new InvalidOperationException("boom"), (_, _, _) => { }, Ct);

        // El reclamo largo de 2 min se acorta a la espera de la curva: 5 s tras el primer intento, no 2 min.
        var row = await FindAsync(database.GetConnectionString(), messageId);
        Assert.Equal(1, row.Attempts);
        Assert.InRange(row.ClaimedUntil!.Value, before.AddSeconds(4), DateTimeOffset.UtcNow.AddSeconds(6));
    }

    [Fact]
    public async Task AMessageThatAsksToRetryLaterReturnsWithTheCurve()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        var before = DateTimeOffset.UtcNow;
        var consumer = ConsumerFor(factory);

        await consumer.ProcessBatchAsync(
            (message, token) => consumer.ScheduleRetryAsync(message, token), (_, _, _) => { }, Ct);

        var row = await FindAsync(database.GetConnectionString(), messageId);
        Assert.Null(row.ProcessedAt);
        Assert.InRange(row.ClaimedUntil!.Value, before.AddSeconds(4), DateTimeOffset.UtcNow.AddSeconds(6));
    }

    [Fact]
    public async Task RenewingExtendsTheClaimFromNow()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        var consumer = ConsumerFor(factory);
        var renewed = false;
        InboxRow? before = null;
        InboxRow? after = null;

        await consumer.ProcessBatchAsync(
            async (message, token) =>
            {
                before = await FindAsync(database.GetConnectionString(), messageId);
                renewed = await consumer.RenewClaimAsync(message, token);
                after = await FindAsync(database.GetConnectionString(), messageId);
            },
            (_, _, _) => { },
            Ct);

        Assert.True(renewed);
        Assert.True(after!.ClaimedUntil > before!.ClaimedUntil);
        Assert.Equal(1, after.Attempts);
    }

    [Fact]
    public async Task RenewingFailsWhenAnotherReplicaReclaimedTheMessage()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        var consumer = ConsumerFor(factory);
        bool? renewed = null;

        await consumer.ProcessBatchAsync(
            async (message, token) =>
            {
                await ReclaimAsync(factory, messageId);
                renewed = await consumer.RenewClaimAsync(message, token);
            },
            (_, _, _) => { },
            Ct);

        Assert.False(renewed);
    }

    [Fact]
    public async Task TheMarkThrowsWhenAnotherReplicaAlreadyFinished()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        var consumer = ConsumerFor(factory);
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
    public async Task TheMarkWithoutTheCallersTransactionThrowsAndMarksNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = await AddEventAsync(factory, EventName, 1);
        var consumer = ConsumerFor(factory);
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
    public async Task FinishingOthersWithoutTheCallersTransactionThrows()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        await AddEventAsync(factory, EventName, 1);
        var other = await AddEventAsync(factory, OtherEventName, 2);
        var consumer = ConsumerFor(factory);
        var failures = new List<Exception>();

        await consumer.ProcessBatchAsync(
            (message, token) => consumer.FinishUnclaimedAsync(message, [other], token),
            (exception, _, _) => failures.Add(exception),
            Ct);

        Assert.IsType<InvalidOperationException>(Assert.Single(failures));
        // El otro sigue sin terminar: se puede reclamar.
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        Assert.Equal(1, await InboxClaims.TryClaimAsync<StorageInboxMessage>(
            dbContext, Consumer, other, DateTimeOffset.UtcNow, Curve, Ct));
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

        var consumer = ConsumerFor(factory);
        var processed = 0;
        async Task FinishEachAsync(ClaimedMessage<StorageDbContext, StorageOutboxMessage> message, CancellationToken token)
        {
            await using var transaction = await message.DbContext.Database.BeginTransactionAsync(token);
            await consumer.MarkProcessedAsync(message, token);
            await transaction.CommitAsync(token);
            processed++;
        }

        Assert.True(await consumer.ProcessBatchAsync(FinishEachAsync, (_, _, _) => { }, Ct));
        Assert.Equal(20, processed);

        Assert.False(await consumer.ProcessBatchAsync(FinishEachAsync, (_, _, _) => { }, Ct));
        Assert.Equal(21, processed);
    }

    // Spec 917 (CA-1a): veinticinco mensajes viejos de una correlación no dejan por fuera del lote al de otra.
    [Fact]
    public async Task AFairBatchStartsWithTheOldestOfEachCorrelation()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        for (var index = 1; index <= 25; index++)
        {
            await AddEventAsync(factory, EventName, index, "busy");
        }

        var quiet = await AddEventAsync(factory, EventName, 26, "quiet");
        var seen = new List<Guid>();

        var full = await ConsumerFor(factory, fairByCorrelation: true).ProcessBatchAsync(
            (message, _) =>
            {
                seen.Add(message.Record.Id);
                return Task.CompletedTask;
            },
            (_, _, _) => { },
            Ct);

        Assert.True(full);
        Assert.Equal(20, seen.Count);
        Assert.Contains(quiet, seen);
    }

    [Fact]
    public async Task ADefaultBatchKeepsTheArrivalOrder()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var oldest = new List<Guid>();
        for (var index = 1; index <= 25; index++)
        {
            oldest.Add(await AddEventAsync(factory, EventName, index, "busy"));
        }

        await AddEventAsync(factory, EventName, 26, "quiet");
        var seen = new List<Guid>();

        await ConsumerFor(factory).ProcessBatchAsync(
            (message, _) =>
            {
                seen.Add(message.Record.Id);
                return Task.CompletedTask;
            },
            (_, _, _) => { },
            Ct);

        Assert.Equal(oldest.Take(20), seen);
    }

    private static ClaimedOutboxConsumer<StorageDbContext, StorageInboxMessage, StorageOutboxMessage> ConsumerFor(
        StorageApiFactory factory, bool fairByCorrelation = false) =>
        new(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            new ClaimedOutboxOptions(Consumer, [EventName], Curve, fairByCorrelation: fairByCorrelation));

    private static StorageOutboxMessage NewOutboxMessage(
        string eventName, DateTimeOffset occurredAt, string? correlationId = null)
    {
        var id = Guid.CreateVersion7();
        return new StorageOutboxMessage
        {
            Id = id,
            EventName = eventName,
            PayloadJson = "{}",
            CorrelationId = correlationId ?? id.ToString(),
            OccurredAt = occurredAt,
        };
    }

    /// <summary>Un evento del outbox de plataforma; <paramref name="order"/> son los segundos desde un instante fijo, para que el lote
    /// los tome en ese orden.</summary>
    private static async Task<Guid> AddEventAsync(
        StorageApiFactory factory, string eventName, int order, string? correlationId = null)
    {
        var message = NewOutboxMessage(
            eventName, new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero).AddSeconds(order), correlationId);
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

    /// <summary>Otra réplica retoma el mensaje como si el reclamo de ésta ya hubiera vencido.</summary>
    private static async Task ReclaimAsync(StorageApiFactory factory, Guid messageId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        Assert.Equal(2, await InboxClaims.TryClaimAsync<StorageInboxMessage>(
            dbContext, Consumer, messageId, DateTimeOffset.UtcNow.AddHours(1), Curve, Ct));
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
