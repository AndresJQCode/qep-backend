using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Modules.Storage.Infrastructure.Persistence;
using Npgsql;
using static Modules.Storage.IntegrationTests.PaymentProofStorageHarness;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// Las sentencias del inbox de <c>BuildingBlocks.Infrastructure.Messaging</c> (spec 2026-12-12, paso 2) contra
/// <c>storage.inbox_messages</c> real, como <c>InboxClaimsTests</c> de Notificaciones: la PK da un solo ganador, y el lease decide
/// cuándo se puede retomar un mensaje. No hace falta una fila en el outbox, porque el inbox no tiene FK hacia él. Los instantes y las
/// duraciones esperadas son literales.
/// </summary>
public sealed class GenericInboxClaimsTests
{
    private const string Consumer = "storage.test-consumer";

    private static readonly DateTimeOffset Now = new(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyList<TimeSpan> Curve =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheFirstClaimWinsWithOneAttemptAndTheFirstLeaseOfTheCurve()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();

        Assert.Equal(1, await ClaimAsync(factory, messageId, Now, Curve));

        Assert.Equal(
            new InboxRow(null, Now.AddSeconds(5), 1),
            await FindAsync(database.GetConnectionString(), messageId));
    }

    [Fact]
    public async Task WhileTheClaimIsAliveASecondClaimGetsNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();
        await ClaimAsync(factory, messageId, Now, Curve);

        Assert.Null(await ClaimAsync(factory, messageId, Now.AddSeconds(4), Curve));

        Assert.Equal(1, (await FindAsync(database.GetConnectionString(), messageId))?.Attempts);
    }

    // El reclamo número n dura 5 s, 30 s y 5 min, y del tercero en adelante, 5 min. Cada reclamo llega con el anterior ya vencido.
    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 30)]
    [InlineData(3, 300)]
    [InlineData(4, 300)]
    public async Task AnExpiredClaimIsRetakenAndItsLeaseFollowsTheCurve(int attempt, int expectedSeconds)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();
        var claimedAt = Now;
        int? result = null;
        for (var claim = 1; claim <= attempt; claim++)
        {
            claimedAt = Now.AddHours(claim - 1);
            result = await ClaimAsync(factory, messageId, claimedAt, Curve);
        }

        Assert.Equal(attempt, result);
        Assert.Equal(
            new InboxRow(null, claimedAt.AddSeconds(expectedSeconds), attempt),
            await FindAsync(database.GetConnectionString(), messageId));
    }

    [Fact]
    public async Task AProcessedMessageIsNeverClaimedAgain()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();
        await ClaimAsync(factory, messageId, Now, Curve);
        Assert.True(await MarkProcessedAsync(factory, messageId, Now.AddSeconds(1)));
        var before = await FindAsync(database.GetConnectionString(), messageId);

        Assert.Null(await ClaimAsync(factory, messageId, Now.AddDays(1), Curve));

        // El reclamo fallido no toca la fila: ni processed_at, ni el lease, ni los intentos.
        Assert.Equal(new InboxRow(Now.AddSeconds(1), Now.AddSeconds(5), 1), before);
        Assert.Equal(before, await FindAsync(database.GetConnectionString(), messageId));
    }

    [Fact]
    public async Task TwoConcurrentClaimsHaveOneWinner()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();
        // Fuerza el arranque del host antes de la carrera: lo que se mide es la sentencia, no el arranque.
        _ = factory.Services;

        var results = await Task.WhenAll(
            ClaimAsync(factory, messageId, Now, Curve),
            ClaimAsync(factory, messageId, Now, Curve));

        Assert.Equal(new int?[] { 1, null }, results.OrderByDescending(value => value).ToArray());
        Assert.Equal(1, await CountAsync(database.GetConnectionString(), messageId));
        Assert.Equal(1, (await FindAsync(database.GetConnectionString(), messageId))?.Attempts);
    }

    [Fact]
    public async Task AOneElementCurveIsAFixedLease()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();
        IReadOnlyList<TimeSpan> fixedLease = [TimeSpan.FromMinutes(2)];

        for (var claim = 1; claim <= 3; claim++)
        {
            var claimedAt = Now.AddHours(claim - 1);
            Assert.Equal(claim, await ClaimAsync(factory, messageId, claimedAt, fixedLease));
            Assert.Equal(
                new InboxRow(null, claimedAt.AddMinutes(2), claim),
                await FindAsync(database.GetConnectionString(), messageId));
        }
    }

    [Fact]
    public async Task ScheduleRetryMovesTheClaimOnlyWhileUnprocessed()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var open = Guid.CreateVersion7();
        var finished = Guid.CreateVersion7();
        await ClaimAsync(factory, open, Now, Curve);
        await ClaimAsync(factory, finished, Now, Curve);
        await MarkProcessedAsync(factory, finished, Now.AddSeconds(1));

        Assert.Equal(1, await ScheduleRetryAsync(factory, open, Now.AddSeconds(2), TimeSpan.FromSeconds(30)));
        Assert.Equal(0, await ScheduleRetryAsync(factory, finished, Now.AddSeconds(2), TimeSpan.FromSeconds(30)));

        Assert.Equal(new InboxRow(null, Now.AddSeconds(32), 1), await FindAsync(database.GetConnectionString(), open));
        Assert.Equal(new InboxRow(Now.AddSeconds(1), Now.AddSeconds(5), 1), await FindAsync(database.GetConnectionString(), finished));
    }

    [Fact]
    public async Task RenewExtendsTheClaimOfTheSameAttempt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();
        await ClaimAsync(factory, messageId, Now, Curve);

        Assert.True(await RenewAsync(factory, messageId, 1, Now.AddSeconds(3), TimeSpan.FromMinutes(2)));

        Assert.Equal(new InboxRow(null, Now.AddSeconds(123), 1), await FindAsync(database.GetConnectionString(), messageId));
    }

    [Fact]
    public async Task RenewDoesNotTouchAClaimTakenByAnotherAttempt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();
        await ClaimAsync(factory, messageId, Now, Curve);
        await ClaimAsync(factory, messageId, Now.AddHours(1), Curve);

        Assert.False(await RenewAsync(factory, messageId, 1, Now.AddHours(2), TimeSpan.FromMinutes(2)));

        Assert.Equal(
            new InboxRow(null, Now.AddHours(1).AddSeconds(30), 2), await FindAsync(database.GetConnectionString(), messageId));
    }

    [Fact]
    public async Task RenewDoesNotTouchAProcessedMessage()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();
        await ClaimAsync(factory, messageId, Now, Curve);
        await MarkProcessedAsync(factory, messageId, Now.AddSeconds(1));

        Assert.False(await RenewAsync(factory, messageId, 1, Now.AddSeconds(2), TimeSpan.FromMinutes(2)));

        Assert.Equal(
            new InboxRow(Now.AddSeconds(1), Now.AddSeconds(5), 1), await FindAsync(database.GetConnectionString(), messageId));
    }

    [Fact]
    public async Task MarkProcessedSucceedsOnceAndThenReportsFalse()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var messageId = Guid.CreateVersion7();
        await ClaimAsync(factory, messageId, Now, Curve);

        Assert.True(await MarkProcessedAsync(factory, messageId, Now.AddSeconds(1)));
        Assert.Equal(Now.AddSeconds(1), (await FindAsync(database.GetConnectionString(), messageId))?.ProcessedAt);

        Assert.False(await MarkProcessedAsync(factory, messageId, Now.AddSeconds(2)));
        Assert.Equal(Now.AddSeconds(1), (await FindAsync(database.GetConnectionString(), messageId))?.ProcessedAt);
    }

    // Spec 917 (CA-1b): sólo quedan terminados los mensajes que ningún consumidor tiene en el inbox.
    [Fact]
    public async Task FinishingUnclaimedMessagesLeavesTheClaimedOnesAlone()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var free = Guid.CreateVersion7();
        var claimed = Guid.CreateVersion7();
        await ClaimAsync(factory, claimed, Now, Curve);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            Assert.Equal(1, await InboxClaims.FinishUnclaimedAsync<StorageInboxMessage>(
                dbContext, Consumer, [free, claimed], Now.AddSeconds(1), Ct));
        }

        Assert.Equal(
            new InboxRow(Now.AddSeconds(1), Now.AddSeconds(1), 0), await FindAsync(database.GetConnectionString(), free));
        Assert.Null(await ClaimAsync(factory, free, Now.AddDays(1), Curve));
        Assert.Equal(new InboxRow(null, Now.AddSeconds(5), 1), await FindAsync(database.GetConnectionString(), claimed));
    }

    private static async Task<int?> ClaimAsync(
        StorageApiFactory factory, Guid messageId, DateTimeOffset now, IReadOnlyList<TimeSpan> leases)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        return await InboxClaims.TryClaimAsync<StorageInboxMessage>(dbContext, Consumer, messageId, now, leases, Ct);
    }

    private static async Task<int> ScheduleRetryAsync(StorageApiFactory factory, Guid messageId, DateTimeOffset now, TimeSpan delay)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        return await InboxClaims.ScheduleRetryAsync<StorageInboxMessage>(dbContext, Consumer, messageId, now, delay, Ct);
    }

    private static async Task<bool> RenewAsync(
        StorageApiFactory factory, Guid messageId, int attempt, DateTimeOffset now, TimeSpan lease)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        return await InboxClaims.RenewAsync<StorageInboxMessage>(dbContext, Consumer, messageId, attempt, now, lease, Ct);
    }

    private static async Task<bool> MarkProcessedAsync(StorageApiFactory factory, Guid messageId, DateTimeOffset now)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        return await InboxClaims.TryMarkProcessedAsync<StorageInboxMessage>(dbContext, Consumer, messageId, now, Ct);
    }

    private sealed record InboxRow(DateTimeOffset? ProcessedAt, DateTimeOffset? ClaimedUntil, int Attempts);

    private static async Task<InboxRow?> FindAsync(string connectionString, Guid messageId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT processed_at, claimed_until, attempts FROM storage.inbox_messages WHERE consumer = @consumer AND message_id = @id",
            connection);
        command.Parameters.AddWithValue("consumer", Consumer);
        command.Parameters.AddWithValue("id", messageId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        if (!await reader.ReadAsync(Ct))
        {
            return null;
        }

        return new InboxRow(
            reader.IsDBNull(0) ? null : reader.GetFieldValue<DateTimeOffset>(0),
            reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1),
            reader.GetInt32(2));
    }

    private static async Task<long> CountAsync(string connectionString, Guid messageId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM storage.inbox_messages WHERE consumer = @consumer AND message_id = @id", connection);
        command.Parameters.AddWithValue("consumer", Consumer);
        command.Parameters.AddWithValue("id", messageId);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
