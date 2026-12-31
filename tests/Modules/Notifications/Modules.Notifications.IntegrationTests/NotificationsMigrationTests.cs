using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Notifications.Infrastructure.Persistence;
using Npgsql;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec 2026-12-04 (push de mensaje entrante) §2.6 and §4.4: <c>AddConversationPushDeliveries</c> only loosens two <c>NOT NULL</c>, adds a
/// nullable column and a <c>CHECK</c> every existing row meets. A task delivery written before it stays the same after it, and a row that
/// names neither a task nor a conversation is refused. The database comes migrated, so the test goes back to the previous migration (the
/// <c>Down</c>), writes the row the old code would write, and migrates up again.
///
/// <para>Spec 982: <c>AddRestaurantPushDeliveries</c> adds a nullable column and widens the same <c>CHECK</c>, with the same two
/// guarantees.</para>
/// </summary>
public sealed class NotificationsMigrationTests
{
    private const string MigrationSuffix = "_AddConversationPushDeliveries";

    private const string RestaurantMigrationSuffix = "_AddRestaurantPushDeliveries";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ATaskDeliveryWrittenBeforeTheMigrationStaysTheSame()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var migrations = context.Database.GetMigrations().ToList();
        var target = migrations.Single(id => id.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(target) - 1];
        await migrator.MigrateAsync(previous, Ct);
        var id = Guid.CreateVersion7();
        var tenant = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var task = Guid.CreateVersion7();
        var warehouse = Guid.CreateVersion7();
        await ExecuteAsync(connectionString, $"""
            INSERT INTO notifications.push_deliveries
                (id, tenant_id, member_id, kind, task_id, warehouse_id, in_app_notification_id, dedupe_key, status, attempts, created_at)
            VALUES ('{id}', '{tenant}', '{member}', 'WmsTaskUrgent', '{task}', '{warehouse}', NULL, 'wms-urgent-free:old', 'Pending', 0,
                    '2026-12-01T12:00:00Z')
            """);

        await migrator.MigrateAsync(null, Ct);

        Assert.Equal(
            $"{tenant}|{member}|WmsTaskUrgent|{task}|{warehouse}|<null>|wms-urgent-free:old|Pending|0",
            await ScalarAsync<string>(connectionString, $"""
                SELECT tenant_id || '|' || member_id || '|' || kind || '|' || task_id || '|' || warehouse_id || '|'
                       || coalesce(conversation_id::text, '<null>') || '|' || dedupe_key || '|' || status || '|' || attempts
                FROM notifications.push_deliveries WHERE id = '{id}'
                """));
    }

    [Fact]
    public async Task ADeliveryWithoutTaskNorConversationIsRefused()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();

        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connectionString, $"""
            INSERT INTO notifications.push_deliveries (id, tenant_id, member_id, kind, dedupe_key, status, attempts, created_at)
            VALUES ('{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', 'ConversationMessageReceived',
                    'messaging-inbound:x', 'Pending', 0, now())
            """));

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal("CK_push_deliveries_target", error.ConstraintName);
    }

    [Fact]
    public async Task AConversationDeliveryNeedsNoTask()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();

        await ExecuteAsync(connectionString, $"""
            INSERT INTO notifications.push_deliveries
                (id, tenant_id, member_id, kind, conversation_id, dedupe_key, status, attempts, created_at)
            VALUES ('{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', 'ConversationMessageReceived',
                    '{Guid.CreateVersion7()}', 'messaging-inbound:x', 'Pending', 0, now())
            """);

        Assert.Equal(1L, await ScalarAsync<long>(connectionString, "SELECT count(*) FROM notifications.push_deliveries"));
    }

    // §2.6: the Down (a manual rollback only) deletes the conversation rows, which have no task to keep, before the two NOT NULL come back;
    // without that DELETE the SET NOT NULL would fail. The task rows stay as they were, and the Up applies again on top.
    [Fact]
    public async Task TheDownWithConversationDeliveriesKeepsTheTaskOnes()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var migrations = context.Database.GetMigrations().ToList();
        var target = migrations.Single(id => id.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(target) - 1];
        var taskRow = Guid.CreateVersion7();
        var tenant = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var task = Guid.CreateVersion7();
        var warehouse = Guid.CreateVersion7();
        await ExecuteAsync(connectionString, $"""
            INSERT INTO notifications.push_deliveries
                (id, tenant_id, member_id, kind, task_id, warehouse_id, in_app_notification_id, dedupe_key, status, attempts, created_at)
            VALUES ('{taskRow}', '{tenant}', '{member}', 'WmsTaskUrgent', '{task}', '{warehouse}', NULL, 'wms-urgent-free:kept', 'Sent', 1,
                    '2026-12-01T12:00:00Z');
            INSERT INTO notifications.push_deliveries
                (id, tenant_id, member_id, kind, conversation_id, dedupe_key, status, attempts, created_at)
            VALUES ('{Guid.CreateVersion7()}', '{tenant}', '{member}', 'ConversationMessageReceived', '{Guid.CreateVersion7()}',
                    'messaging-inbound:a', 'Pending', 0, now()),
                   ('{Guid.CreateVersion7()}', '{tenant}', '{member}', 'ConversationMessageReceived', '{Guid.CreateVersion7()}',
                    'messaging-inbound:b', 'Sent', 1, now());
            """);

        await migrator.MigrateAsync(previous, Ct);

        Assert.Equal(
            $"{taskRow}|{tenant}|{member}|WmsTaskUrgent|{task}|{warehouse}|wms-urgent-free:kept|Sent|1",
            await ScalarAsync<string>(connectionString, """
                SELECT string_agg(id || '|' || tenant_id || '|' || member_id || '|' || kind || '|' || task_id || '|' || warehouse_id || '|'
                                  || dedupe_key || '|' || status || '|' || attempts, ',')
                FROM notifications.push_deliveries
                """));
        Assert.Equal(
            "task_id:NO,warehouse_id:NO",
            await ScalarAsync<string>(connectionString, """
                SELECT string_agg(column_name || ':' || is_nullable, ',' ORDER BY column_name)
                FROM information_schema.columns
                WHERE table_schema = 'notifications' AND table_name = 'push_deliveries'
                  AND column_name IN ('task_id', 'warehouse_id', 'conversation_id')
                """));

        await migrator.MigrateAsync(null, Ct);

        Assert.Equal(1L, await ScalarAsync<long>(connectionString, "SELECT count(*) FROM notifications.push_deliveries"));
    }

    [Fact]
    public async Task ARestaurantDeliveryNeedsNoTaskNorConversation()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();

        await ExecuteAsync(connectionString, $"""
            INSERT INTO notifications.push_deliveries
                (id, tenant_id, member_id, kind, restaurant_check_id, dedupe_key, status, attempts, created_at)
            VALUES ('{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', 'RestaurantItemsReady',
                    '{Guid.CreateVersion7()}', 'restaurant-item-ready:x', 'Pending', 0, now())
            """);

        Assert.Equal(1L, await ScalarAsync<long>(connectionString, "SELECT count(*) FROM notifications.push_deliveries"));
    }

    [Fact]
    public async Task TheRestaurantUpKeepsTheTaskAndConversationDeliveries()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousOf(context, RestaurantMigrationSuffix), Ct);
        await ExecuteAsync(connectionString, TaskAndConversationRows());
        var before = await RowsAsync(connectionString);

        await migrator.MigrateAsync(null, Ct);

        Assert.Equal(before, await RowsAsync(connectionString));
        Assert.Equal(
            0L,
            await ScalarAsync<long>(
                connectionString, "SELECT count(*) FROM notifications.push_deliveries WHERE restaurant_check_id IS NOT NULL"));
    }

    // The Down (a manual rollback only) deletes the restaurant rows, which the narrower CHECK would refuse.
    [Fact]
    public async Task TheDownDropsOnlyTheRestaurantDeliveries()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await ExecuteAsync(connectionString, TaskAndConversationRows());
        var before = await RowsAsync(connectionString);
        await ExecuteAsync(connectionString, $"""
            INSERT INTO notifications.push_deliveries
                (id, tenant_id, member_id, kind, restaurant_check_id, dedupe_key, status, attempts, created_at)
            VALUES ('{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', 'RestaurantItemsReady',
                    '{Guid.CreateVersion7()}', 'restaurant-item-ready:x', 'Pending', 0, now())
            """);

        await migrator.MigrateAsync(PreviousOf(context, RestaurantMigrationSuffix), Ct);

        Assert.Equal(before, await RowsAsync(connectionString));

        await migrator.MigrateAsync(null, Ct);

        Assert.Equal(before, await RowsAsync(connectionString));
    }

    private static string PreviousOf(NotificationsDbContext context, string suffix)
    {
        var migrations = context.Database.GetMigrations().ToList();
        var target = migrations.Single(id => id.EndsWith(suffix, StringComparison.Ordinal));
        return migrations[migrations.IndexOf(target) - 1];
    }

    private static string TaskAndConversationRows() => $"""
        INSERT INTO notifications.push_deliveries
            (id, tenant_id, member_id, kind, task_id, warehouse_id, dedupe_key, status, attempts, created_at)
        VALUES ('{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', 'WmsTaskUrgent',
                '{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', 'wms-urgent-free:old', 'Pending', 0, '2026-12-01T12:00:00Z');
        INSERT INTO notifications.push_deliveries
            (id, tenant_id, member_id, kind, conversation_id, dedupe_key, status, attempts, created_at)
        VALUES ('{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', 'ConversationMessageReceived',
                '{Guid.CreateVersion7()}', 'messaging-inbound:a', 'Sent', 1, '2026-12-01T13:00:00Z');
        """;

    // Every column of every row but the new one, so the same text compares before and after the migration.
    private static Task<string> RowsAsync(string connectionString) =>
        ScalarAsync<string>(connectionString, """
            SELECT string_agg((to_jsonb(delivery) - 'restaurant_check_id')::text, ';' ORDER BY delivery.created_at)
            FROM notifications.push_deliveries AS delivery
            """);

    private static NotificationsDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<NotificationsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "notifications"))
            .Options);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }
}
