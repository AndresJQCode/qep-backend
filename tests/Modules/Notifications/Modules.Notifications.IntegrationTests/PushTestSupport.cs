using System.Collections.Concurrent;
using System.Text.Json;
using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure.Push;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// The one set of helpers of the push tests: the host and its database, the two doubles (the provider, there is no FCM here, and the
/// member's presence), a device written by hand, a pass of the real processor and the raw SQL. Each test class derives its own rig and
/// adds how it starts and what it seeds and reads.
/// </summary>
internal abstract class PushRig(
    PostgreSqlContainer database,
    NotificationsApiFactory factory,
    Guid tenantId,
    FakePushSender sender,
    FakePresence presence) : IAsyncDisposable
{
    /// <summary>The warehouse of the task notices <see cref="NoticeAsync"/> writes.</summary>
    public static readonly Guid NoticeWarehouse = Guid.Parse("88888888-8888-8888-8888-888888888888");

    protected const string WmsConsumer = "notifications.in-app.wms";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public NotificationsApiFactory Factory { get; } = factory;

    public Guid TenantId { get; } = tenantId;

    public FakePushSender Sender { get; } = sender;

    public FakePresence Presence { get; } = presence;

    public string ConnectionString => database.GetConnectionString();

    /// <summary>The doubles of every push host. A <c>null</c> <paramref name="sender"/> leaves the provider's own sender.</summary>
    protected static void UseDoubles(IServiceCollection services, FakePushSender? sender, FakePresence presence)
    {
        services.RemoveAll<IRealtimeMemberPublisher>();
        services.AddSingleton<IRealtimeMemberPublisher>(new RecordingMemberPublisher());
        if (sender is not null)
        {
            services.RemoveAll<IPushSender>();
            services.AddSingleton<IPushSender>(sender);
        }

        services.RemoveAll<ITaskNoticePresence>();
        services.AddSingleton<ITaskNoticePresence>(presence);
        TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
    }

    /// <summary>A device written by hand, so it is bound to no session. Returns its installation id.</summary>
    public async Task<Guid> AddDeviceAsync(Guid memberId, string token, Guid? tenantId = null)
    {
        var installationId = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO notifications.push_devices (id, tenant_id, member_id, installation_id, platform, token, registered_at, renewed_at)
            VALUES (@id, @tenant, @member, @installation, 'android', @token, now(), now())
            """,
            connection);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("tenant", tenantId ?? TenantId);
        command.Parameters.AddWithValue("member", memberId);
        command.Parameters.AddWithValue("installation", installationId);
        command.Parameters.AddWithValue("token", token);
        await command.ExecuteNonQueryAsync(Ct);
        return installationId;
    }

    public async Task<int> RunAsync(DateTimeOffset? now = null) =>
        await Factory.Services.GetRequiredService<PushDeliveryProcessor>().RunAsync(now ?? DateTimeOffset.UtcNow, Ct);

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Wms's outbox message and one drain of the bell's consumer: what writes the entry and, in the same transaction, the delivery.</summary>
    public async Task<Guid> NoticeAsync(Guid memberId, string kind, Guid? taskId = null, Guid? eventId = null)
    {
        var task = taskId ?? Guid.CreateVersion7();
        await InsertOutboxAsync(
            ConnectionString,
            "wms.task.notice.v1",
            JsonSerializer.Serialize(new
            {
                tenantId = TenantId,
                memberId,
                taskId = task,
                taskNumber = "TSK-20261128-0001",
                warehouseId = NoticeWarehouse,
                kind,
                eventId = eventId ?? Guid.CreateVersion7(),
            }));
        await DrainAsync(Factory, WmsConsumer);
        return task;
    }

    public async ValueTask DisposeAsync()
    {
        Factory.Dispose();
        await database.DisposeAsync();
    }
}

internal sealed class FakePresence : ITaskNoticePresence
{
    public bool Connected { get; set; }

    public bool Throws { get; set; }

    public Task<bool> IsConnectedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        Throws ? throw new InvalidOperationException("Presence is down.") : Task.FromResult(Connected);

    // Spec 2026-12-07 §2.6: «active» defaults to «connected», so the tests that never say otherwise keep their meaning.
    public bool? Active { get; set; }

    public Task<bool> IsActiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        Throws ? throw new InvalidOperationException("Presence is down.") : Task.FromResult(Active ?? Connected);
}

/// <summary>Records every send; the provider is faked because there is no FCM in the tests (that one is checked by hand).</summary>
internal sealed class FakePushSender : IPushSender
{
    private readonly ConcurrentQueue<(PushMessage Message, string Token)> _sent = new();

    public ConcurrentQueue<(PushMessage Message, string Token)> Sent => _sent;

    public Func<string, PushTokenResult> ResultOf { get; set; } = _ => PushTokenResult.Accepted;

    public Task<PushTokenResult> SendAsync(PushMessage message, string token, CancellationToken cancellationToken)
    {
        _sent.Enqueue((message, token));
        return Task.FromResult(ResultOf(token));
    }
}
