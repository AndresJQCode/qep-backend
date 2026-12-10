using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Infrastructure.Persistence;
using Npgsql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>El ledger es prueba de negocio (RNF-01): la base rechaza UPDATE y DELETE con un trigger, no la aplicación.</summary>
public sealed class LedgerImmutabilityTests
{
    [Fact]
    public async Task UpdatingAMovementFailsWithTheImmutableCode()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var anchors = await SeedMovementAnchorsAsync(factory, database);
        var id = await InsertRawMovementAsync(database, anchors, DateTimeOffset.UtcNow);

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(database, "UPDATE wms.stock_movements SET quantity = 1 WHERE id = @id", ("id", id)));

        Assert.Equal("wms.ledger.immutable", exception.MessageText);
    }

    [Fact]
    public async Task DeletingAMovementFailsWithTheImmutableCode()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var anchors = await SeedMovementAnchorsAsync(factory, database);
        var id = await InsertRawMovementAsync(database, anchors, DateTimeOffset.UtcNow);

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(database, "DELETE FROM wms.stock_movements WHERE id = @id", ("id", id)));

        Assert.Equal("wms.ledger.immutable", exception.MessageText);
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE id = @id", ("id", id)));
    }

    // El Down está vacío a propósito (S11): bajar a InitialWms deja la tabla, la fila y el trigger. La prueba termina abajo
    // y no llama a la API después (el Up no se puede volver a aplicar sobre las tablas que EF creó).
    [Fact]
    public async Task TheDownMigrationKeepsTheTriggerAndTheRows()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var anchors = await SeedMovementAnchorsAsync(factory, database);
        var id = await InsertRawMovementAsync(database, anchors, DateTimeOffset.UtcNow);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
        var migrator = context.GetService<IMigrator>();
        var initialWms = context.Database.GetMigrations().Single(m => m.EndsWith("_InitialWms", StringComparison.Ordinal));

        await migrator.MigrateAsync(initialWms, TestContext.Current.CancellationToken);

        // Sólo el de la tabla padre: PostgreSQL clona el trigger a cada partición, así que contar por nombre da uno por partición.
        Assert.Equal(1L, await ScalarAsync<long>(
            database,
            "SELECT count(*) FROM pg_trigger WHERE tgname = 'trg_stock_movements_immutable' AND tgrelid = 'wms.stock_movements'::regclass"));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE id = @id", ("id", id)));
        Assert.NotNull(await ScalarAsync<string?>(database, "SELECT to_regclass('wms.stock_balances')::text"));
        Assert.NotNull(await ScalarAsync<string?>(database, "SELECT to_regclass('wms.v_stock_summary')::text"));
        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(database, "DELETE FROM wms.stock_movements WHERE id = @id", ("id", id)));
        Assert.Equal("wms.ledger.immutable", exception.MessageText);
    }

    // Spec 2026-12-10 §2.5: la excepción del ledger. Con el ajuste local de una eliminación, sólo el DELETE de los movimientos de esa
    // empresa pasa; nada más cambia.
    [Fact]
    public async Task TheTenantDeletionSettingLetsOnlyThatTenantsMovementsBeDeleted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (tenantA, _) = await SeedTwoTenantsAsync(factory, database);
        var id = await InsertRawMovementAsync(database, tenantA, DateTimeOffset.UtcNow);
        await using var connection = await ConnectAsync(database);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await SetPurgeSettingAsync(connection, transaction, TenantId);

        var deleted = await RunAsync(connection, transaction, "DELETE FROM wms.stock_movements WHERE id = @id", id);
        await transaction.CommitAsync(Ct);

        Assert.Equal(1, deleted);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE id = @id", ("id", id)));
    }

    [Fact]
    public async Task TheTenantDeletionSettingDoesNotOpenAnotherTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (_, tenantB) = await SeedTwoTenantsAsync(factory, database);
        var other = await InsertRawMovementAsync(database, tenantB, DateTimeOffset.UtcNow);
        await using var connection = await ConnectAsync(database);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await SetPurgeSettingAsync(connection, transaction, TenantId);

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            RunAsync(connection, transaction, "DELETE FROM wms.stock_movements WHERE id = @id", other));
        await transaction.RollbackAsync(Ct);

        Assert.Equal("wms.ledger.immutable", exception.MessageText);
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE id = @id", ("id", other)));
    }

    [Fact]
    public async Task TheTenantDeletionSettingNeverAllowsAnUpdate()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (tenantA, _) = await SeedTwoTenantsAsync(factory, database);
        var id = await InsertRawMovementAsync(database, tenantA, DateTimeOffset.UtcNow);
        await using var connection = await ConnectAsync(database);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await SetPurgeSettingAsync(connection, transaction, TenantId);

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            RunAsync(connection, transaction, "UPDATE wms.stock_movements SET quantity = 2 WHERE id = @id", id));
        await transaction.RollbackAsync(Ct);

        Assert.Equal("wms.ledger.immutable", exception.MessageText);
        Assert.Equal(1m, await ScalarAsync<decimal>(database, "SELECT quantity FROM wms.stock_movements WHERE id = @id", ("id", id)));
    }

    [Fact]
    public async Task TheTenantDeletionSettingDiesWithItsTransaction()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (tenantA, _) = await SeedTwoTenantsAsync(factory, database);
        var first = await InsertRawMovementAsync(database, tenantA, DateTimeOffset.UtcNow);
        var second = await InsertRawMovementAsync(database, tenantA, DateTimeOffset.UtcNow);
        await using var connection = await ConnectAsync(database);
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await SetPurgeSettingAsync(connection, transaction, TenantId);
            Assert.Equal(1, await RunAsync(connection, transaction, "DELETE FROM wms.stock_movements WHERE id = @id", first));
            await transaction.CommitAsync(Ct);
        }

        // La misma conexión, ya sin la transacción que puso el ajuste.
        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            RunAsync(connection, null, "DELETE FROM wms.stock_movements WHERE id = @id", second));

        Assert.Equal("wms.ledger.immutable", exception.MessageText);
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE id = @id", ("id", second)));
    }

    // Bajar la migración devuelve la función estricta: con el ajuste puesto, el DELETE vuelve a fallar. La prueba termina abajo.
    [Fact]
    public async Task TheDownMigrationRestoresTheStrictFunction()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (tenantA, _) = await SeedTwoTenantsAsync(factory, database);
        var id = await InsertRawMovementAsync(database, tenantA, DateTimeOffset.UtcNow);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
            var migrations = context.Database.GetMigrations().ToList();
            var allow = migrations.FindIndex(m => m.EndsWith("_AllowLedgerPurgeOnTenantDeletion", StringComparison.Ordinal));
            Assert.True(allow > 0, "AllowLedgerPurgeOnTenantDeletion is not a migration of WmsDbContext");

            await context.GetService<IMigrator>().MigrateAsync(migrations[allow - 1], Ct);
        }

        await using var connection = await ConnectAsync(database);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await SetPurgeSettingAsync(connection, transaction, TenantId);
        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            RunAsync(connection, transaction, "DELETE FROM wms.stock_movements WHERE id = @id", id));
        await transaction.RollbackAsync(Ct);

        Assert.Equal("wms.ledger.immutable", exception.MessageText);
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE id = @id", ("id", id)));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Las anclas de movimientos de la empresa de la prueba y de otra, sembradas igual.</summary>
    private static async Task<(MovementAnchors TenantA, MovementAnchors TenantB)> SeedTwoTenantsAsync(
        QepApiFactory factory, Testcontainers.PostgreSql.PostgreSqlContainer database)
    {
        await SeedTenantAsync(factory, OtherTenantId);
        return (await SeedMovementAnchorsAsync(factory, database), await SeedMovementAnchorsAsync(factory, database, OtherTenantId));
    }

    private static async Task<NpgsqlConnection> ConnectAsync(Testcontainers.PostgreSql.PostgreSqlContainer database)
    {
        var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        return connection;
    }

    private static async Task SetPurgeSettingAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId)
    {
        await using var command = new NpgsqlCommand("SELECT set_config(@name, @tenant, true)", connection, transaction);
        command.Parameters.AddWithValue("name", WmsTenantDataPurger.LedgerPurgeSetting);
        command.Parameters.AddWithValue("tenant", Guid.Parse(tenantId).ToString());
        await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<int> RunAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, Guid id)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteNonQueryAsync(Ct);
    }
}
