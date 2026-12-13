using System.Globalization;
using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Modules.Buyers.Infrastructure.Persistence;

namespace Modules.Buyers.IntegrationTests;

/// <summary>
/// El reclamo de <c>buyers.inbox_messages</c> (spec 2026-12-13) contra Postgres de verdad: el lease es fijo, se suma a <c>now</c> y queda
/// en <c>claimed_until</c>. Los esperados son literales, y <see cref="Now"/> lleva una fracción por debajo del microsegundo a propósito.
/// No hace falta una fila en el outbox: el inbox no tiene FK hacia él. Necesitan Docker.
/// </summary>
public sealed class BuyerInboxClaimTests
{
    private const string Consumer = "buyers.test-consumer";
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 13, 15, 0, 0, TimeSpan.Zero).AddTicks(1_234_567);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(5, "2026-12-13T15:00:05.123456+00:00")]
    [InlineData(30, "2026-12-13T15:00:30.123456+00:00")]
    [InlineData(120, "2026-12-13T15:02:00.123456+00:00")]
    [InlineData(900, "2026-12-13T15:15:00.123456+00:00")]
    [InlineData(3540, "2026-12-13T15:59:00.123456+00:00")]
    public async Task TheFirstClaimLastsTheFixedLeaseFromNow(int leaseSeconds, string expectedClaimedUntil)
    {
        await using var api = await OpenAsync();
        var messageId = Guid.CreateVersion7();

        Assert.Equal(1, await ClaimAsync(api, messageId, Now, TimeSpan.FromSeconds(leaseSeconds)));

        Assert.True(await api.ScalarAsync<bool>(
            "SELECT processed_at IS NULL FROM buyers.inbox_messages WHERE message_id = $1", messageId));
        Assert.Equal(1, await AttemptsAsync(api, messageId));
        Assert.Equal(Parse(expectedClaimedUntil), await ClaimedUntilAsync(api, messageId));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task ARetakenClaimKeepsTheFixedLeaseAndCountsTheAttempt(int seededAttempts)
    {
        await using var api = await OpenAsync();
        var messageId = Guid.CreateVersion7();
        await api.ScalarAsync<int>(
            "INSERT INTO buyers.inbox_messages (consumer, message_id, claimed_until, attempts) VALUES ($1, $2, $3, $4) RETURNING attempts",
            Consumer,
            messageId,
            Now.AddMinutes(-1).ToUniversalTime(),
            seededAttempts);

        Assert.Equal(seededAttempts + 1, await ClaimAsync(api, messageId, Now, TimeSpan.FromSeconds(120)));

        Assert.Equal(seededAttempts + 1, await AttemptsAsync(api, messageId));
        Assert.Equal(Parse("2026-12-13T15:02:00.123456+00:00"), await ClaimedUntilAsync(api, messageId));
    }

    [Fact]
    public async Task WhileTheLeaseIsAliveTheClaimGetsNothing()
    {
        await using var api = await OpenAsync();
        var messageId = Guid.CreateVersion7();
        await ClaimAsync(api, messageId, Now, TimeSpan.FromSeconds(120));

        Assert.Null(await ClaimAsync(api, messageId, Now.AddMinutes(1), TimeSpan.FromSeconds(120)));

        Assert.Equal(1, await AttemptsAsync(api, messageId));
        Assert.Equal(Parse("2026-12-13T15:02:00.123456+00:00"), await ClaimedUntilAsync(api, messageId));
    }

    private static async Task<BuyersApiHarness.BuyersApi> OpenAsync()
    {
        var api = await BuyersApiHarness.OpenAsync();
        // Arranca el host (y con él las migraciones) antes de cualquier SQL crudo.
        _ = api.Factory.Services;
        return api;
    }

    private static async Task<int?> ClaimAsync(
        BuyersApiHarness.BuyersApi api, Guid messageId, DateTimeOffset now, TimeSpan lease)
    {
        await using var scope = api.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BuyersDbContext>();
        return await InboxClaims.TryClaimAsync<BuyerInboxMessage>(dbContext, Consumer, messageId, now, [lease], Ct);
    }

    private static Task<int> AttemptsAsync(BuyersApiHarness.BuyersApi api, Guid messageId) =>
        api.ScalarAsync<int>("SELECT attempts FROM buyers.inbox_messages WHERE message_id = $1", messageId);

    // Npgsql devuelve un timestamptz como DateTime en UTC.
    private static async Task<DateTimeOffset> ClaimedUntilAsync(BuyersApiHarness.BuyersApi api, Guid messageId) =>
        new(await api.ScalarAsync<DateTime>("SELECT claimed_until FROM buyers.inbox_messages WHERE message_id = $1", messageId));

    private static DateTimeOffset Parse(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
}
