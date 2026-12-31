using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Notifications.Infrastructure.InApp;
using Npgsql;
using Qep.Testing;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>The switch of <see cref="SwitchablePort"/>: while it is on, the port throws (the provoked failure).</summary>
public sealed class PortFailure
{
    private volatile bool _fails;

    public bool Fails
    {
        get => _fails;
        set => _fails = value;
    }
}

/// <summary>The real adapter of a port behind a switch: with the switch off every call goes to it, so the retry is not a double. It is a
/// <see cref="DispatchProxy"/> so one piece serves any port; the runtime derives from it, hence public and not sealed.</summary>
public class SwitchablePort : DispatchProxy
{
    private object _real = null!;
    private PortFailure _failure = null!;

    public static TPort Around<TPort>(TPort real, PortFailure failure)
        where TPort : class
    {
        var port = Create<TPort, SwitchablePort>();
        var proxy = (SwitchablePort)(object)port;
        proxy._real = real;
        proxy._failure = failure;
        return port;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        _failure.Fails ? throw new InvalidOperationException("The port is down.") : targetMethod!.Invoke(_real, args);
}

/// <summary>Spec 2026-11-22: shared helpers of the in-app inbox tests. The host runs the real migrations, so (as in
/// <see cref="NotificationsDeliveryHarness"/>) the raw-SQL helpers only work once the host has started.</summary>
internal static class InAppTestSupport
{
    public static NotificationsApiFactory NewFactory(string connectionString, RecordingMemberPublisher publisher) =>
        new(
            connectionString,
            configureServices: services =>
            {
                services.RemoveAll<IRealtimeMemberPublisher>();
                services.AddSingleton<IRealtimeMemberPublisher>(publisher);
                TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
            });

    /// <summary>
    /// <see cref="NotificationsDeliveryHarness.RegisterOwnerAsync"/> with the Projects module on. No company is born with it and the notices
    /// of Projects ask for it: without the row, a test that expects no notice would pass without proving anything.
    /// </summary>
    public static Task<(Guid TenantId, Guid UserId, string Email)> RegisterProjectsOwnerAsync(
        NotificationsApiFactory factory, string connectionString) =>
        RegisterOwnerWithModulesAsync(factory, connectionString, "projects");

    /// <summary>
    /// As <see cref="RegisterProjectsOwnerAsync"/> with the Purchases module on, and Suppliers, which it depends on: with
    /// <c>purchases</c> alone the module is not effective.
    /// </summary>
    public static Task<(Guid TenantId, Guid UserId, string Email)> RegisterPurchasesOwnerAsync(
        NotificationsApiFactory factory, string connectionString) =>
        RegisterOwnerWithModulesAsync(factory, connectionString, "purchases", "suppliers");

    private static async Task<(Guid TenantId, Guid UserId, string Email)> RegisterOwnerWithModulesAsync(
        NotificationsApiFactory factory, string connectionString, params string[] moduleKeys)
    {
        var owner = await RegisterOwnerAsync(factory);
        foreach (var moduleKey in moduleKeys)
        {
            await HrBirthdayTestSupport.ExecuteAsync(
                connectionString,
                """
                INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                VALUES (@tenant, @module, now(), 'seed')
                """,
                ("tenant", owner.TenantId),
                ("module", moduleKey));
        }

        return owner;
    }

    /// <summary>
    /// A consumer that reads its recipients through <typeparamref name="TPort"/> never swallows a failure: the message stays unprocessed
    /// with no entry and no live notice, and when its lease expires the retry (healthy read, the real adapter) leaves the entry of the owner
    /// of a new tenant. <paramref name="payload"/> receives the tenant and the member id of that owner. <paramref name="register"/> creates
    /// the company with the modules its notice asks for; without it, the one of Projects.
    /// </summary>
    public static async Task AssertRetriedUntilThePortRecoversAsync<TPort>(
        string consumer,
        string eventName,
        Func<Guid, Guid, string> payload,
        Func<NotificationsApiFactory, string, Task<(Guid TenantId, Guid UserId, string Email)>>? register = null)
        where TPort : class
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        var failure = new PortFailure { Fails = true };
        using var factory = new NotificationsApiFactory(
            connectionString,
            configureServices: services =>
            {
                services.RemoveAll<IRealtimeMemberPublisher>();
                services.AddSingleton<IRealtimeMemberPublisher>(publisher);
                TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
                var real = services.Single(descriptor => descriptor.ServiceType == typeof(TPort));
                services.Remove(real);
                services.AddScoped(provider => SwitchablePort.Around(
                    (TPort)ActivatorUtilities.CreateInstance(provider, real.ImplementationType!), failure));
            });
        var (tenantId, ownerUserId, _) = await (register ?? RegisterProjectsOwnerAsync)(factory, connectionString);
        var owner = await MemberIdOfAsync(connectionString, tenantId, ownerUserId);
        var messageId = await InsertOutboxAsync(connectionString, eventName, payload(tenantId, owner));

        await DrainAsync(factory, consumer);

        var failed = await FindInboxAsync(connectionString, consumer, messageId);
        Assert.Null(failed!.ProcessedAt);
        Assert.Empty(await EntriesAsync(connectionString, tenantId));
        Assert.Empty(publisher.Published);

        // The lease expires and the read is healthy again.
        failure.Fails = false;
        await PutInboxAsync(connectionString, consumer, messageId, processedAt: null, DateTimeOffset.UtcNow.AddMinutes(-1), failed.Attempts);
        await DrainAsync(factory, consumer);

        Assert.NotNull((await FindInboxAsync(connectionString, consumer, messageId))!.ProcessedAt);
        Assert.Equal(owner, Assert.Single(await EntriesAsync(connectionString, tenantId)).MemberId);
        Assert.Single(publisher.Published);
    }

    /// <summary>One drain tick of the consumer, the way the loop would run it.</summary>
    public static Task<bool> DrainAsync(NotificationsApiFactory factory, string consumer)
    {
        var definition = factory.Services.GetServices<InAppOutboxConsumer>().Single(candidate => candidate.ConsumerName == consumer);
        return definition.DrainAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>The names of the keys of a <c>data</c> object, in ordinal order: what a bell entry serves.</summary>
    public static IEnumerable<string> KeysOf(JsonElement data) =>
        data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal);

    public static async Task<Guid> MemberIdOfAsync(string connectionString, Guid tenantId, Guid userId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT id FROM tenancy.memberships WHERE tenant_id = @tenant AND user_id = @user", connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("user", userId);
        return (Guid)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>The development stub authenticates by headers; the member is whoever has an active membership for that user.</summary>
    public static HttpClient ClientFor(NotificationsApiFactory factory, Guid tenantId, Guid userId)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        return client;
    }

    /// <summary>A second member of the tenant, written directly (no invitation), named so a name lookup has something to find.</summary>
    public static async Task<(Guid MemberId, Guid UserId)> SeedMemberAsync(string connectionString, Guid tenantId, string displayName)
    {
        var memberId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO tenancy.memberships (id, user_id, tenant_id, state, roles, origin, invited_at, accepted_at, expires_at, version, created_at, updated_at, display_name)
            VALUES (@id, @user, @tenant, 'Active', ARRAY['advisor']::text[], 'invitation', now(), now(), now() + interval '3 days', 1, now(), now(), @name)
            """,
            connection);
        command.Parameters.AddWithValue("id", memberId);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("name", displayName);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return (memberId, userId);
    }

    /// <summary>A role of the company (a row of <c>authorization.roles</c>) that grants only what is given.</summary>
    public static Task SeedRoleAsync(string connectionString, Guid tenantId, string key, params string[] permissions) =>
        HrBirthdayTestSupport.ExecuteAsync(
            connectionString,
            """
            INSERT INTO "authorization".roles (id, tenant_id, key, display_name, description, version, created_at, updated_at, permissions)
            VALUES (@id, @tenant, @key, @key, 'Rol de la prueba', 1, now(), now(), @permissions)
            """,
            ("id", Guid.CreateVersion7()),
            ("tenant", tenantId),
            ("key", key),
            ("permissions", permissions));

    /// <summary>Replaces the roles of a membership by one, and leaves it in the given state.</summary>
    public static Task SetMembershipAsync(string connectionString, Guid memberId, string role, string state) =>
        HrBirthdayTestSupport.ExecuteAsync(
            connectionString,
            "UPDATE tenancy.memberships SET roles = ARRAY[@role]::text[], state = @state WHERE id = @id",
            ("id", memberId),
            ("role", role),
            ("state", state));

    /// <summary>An entry written the way the consumers leave it, with a chosen age and read state.</summary>
    public static async Task<Guid> InsertEntryAsync(
        string connectionString,
        Guid tenantId,
        Guid memberId,
        string kind,
        string dataJson,
        DateTimeOffset createdAt,
        DateTimeOffset? readAt = null,
        Guid? resourceId = null)
    {
        var id = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO notifications.in_app_notifications (id, tenant_id, member_id, kind, resource_id, data, dedupe_key, created_at, read_at)
            VALUES (@id, @tenant, @member, @kind, @resource, CAST(@data AS jsonb), @key, @created, @read)
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("member", memberId);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("resource", (object?)resourceId ?? DBNull.Value);
        command.Parameters.AddWithValue("data", dataJson);
        command.Parameters.AddWithValue("key", id.ToString("D"));
        command.Parameters.AddWithValue("created", createdAt);
        command.Parameters.Add(new NpgsqlParameter("read", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = (object?)readAt ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return id;
    }

    public static async Task<IReadOnlyList<InAppRow>> EntriesAsync(string connectionString, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, member_id, kind, resource_id, data::text, dedupe_key, source_message_id, created_at, read_at, resolved_at, dismissed_at
            FROM notifications.in_app_notifications WHERE tenant_id = @tenant ORDER BY created_at, id
            """,
            connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<InAppRow>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add(new InAppRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3),
                JsonDocument.Parse(reader.GetString(4)).RootElement,
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetGuid(6),
                reader.GetFieldValue<DateTimeOffset>(7),
                reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
                reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10)));
        }

        return rows;
    }
}

internal sealed record InAppRow(
    Guid Id,
    Guid MemberId,
    string Kind,
    Guid? ResourceId,
    JsonElement Data,
    string DedupeKey,
    Guid? SourceMessageId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset? DismissedAt);

/// <summary>Records what would go to the member's group, and fails nothing: the real publisher never throws either.</summary>
internal sealed class RecordingMemberPublisher : IRealtimeMemberPublisher
{
    private readonly ConcurrentQueue<MemberNotice> _published = new();

    public IReadOnlyList<MemberNotice> Published => [.. _published];

    public Task PublishToMemberAsync(Guid tenantId, Guid memberId, string kind, object payload, CancellationToken cancellationToken)
    {
        _published.Enqueue(new MemberNotice(tenantId, memberId, kind, JsonSerializer.SerializeToElement(payload, JsonSerializerOptions.Web)));
        return Task.CompletedTask;
    }
}

internal sealed record MemberNotice(Guid TenantId, Guid MemberId, string Kind, JsonElement Payload);
