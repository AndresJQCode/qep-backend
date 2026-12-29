using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Infrastructure.Persistence;
using Modules.Wms.Infrastructure.Persistence.Migrations;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

    // Host propio: migra la base.
/// <summary>La migración <c>DeleteExistingWarehouses</c> (spec 2026-12-04 semilla inicial, §3.d y D-4, autorizada por el owner):
/// su <c>Up</c> borra las bodegas de todas las empresas y lo que cuelga de ellas, kárdex incluido, con el trigger del ledger
/// deshabilitado sólo dentro de la transacción, y conserva la configuración del tenant.</summary>
public sealed class DeleteExistingWarehousesMigrationTests
{
    [Fact]
    public async Task TheUpDeletesTheWarehousesOfEveryTenantAndKeepsTheLedgerImmutable()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var anchors = await SeedMovementAnchorsAsync(factory, database);
        await InsertRawMovementAsync(database, anchors, DateTimeOffset.UtcNow);
        await SeedTenantAsync(factory, OtherTenantId);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);
        var theirs = await CreateWarehouseAsync(other, "OTR", OtherTenantId);
        await CreateBinAsync(other, theirs.Id, "ZB", "B1", tenantId: OtherTenantId);
        Assert.True(await ScalarAsync<long>(database, "SELECT count(DISTINCT tenant_id) FROM wms.warehouses") == 2);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
            var migrator = context.GetService<IMigrator>();
            var migrations = context.Database.GetMigrations().ToList();
            var target = migrations.Single(m => m.EndsWith("_" + nameof(DeleteExistingWarehouses), StringComparison.Ordinal));
            var previous = migrations[migrations.IndexOf(target) - 1];

            // El Down está vacío: bajar no toca nada. Subir otra vez corre el Up real sobre los datos sembrados.
            await migrator.MigrateAsync(previous, TestContext.Current.CancellationToken);
            await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        }

        foreach (var table in new[] { "stock_movements", "warehouses", "locations" })
        {
            Assert.Equal(0L, await ScalarAsync<long>(database, $"SELECT count(*) FROM wms.{table}"));
        }

        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.owners WHERE id = @id", ("id", anchors.OwnerId)));
        Assert.Equal(
            await ScalarAsync<long>(database, "SELECT count(*) + 1 FROM pg_inherits WHERE inhparent = 'wms.stock_movements'::regclass"),
            await ScalarAsync<long>(
                database,
                """
                SELECT count(*) FROM pg_trigger
                 WHERE tgname = 'trg_stock_movements_immutable' AND tgenabled = 'O'
                   AND (tgrelid = 'wms.stock_movements'::regclass
                        OR tgrelid IN (SELECT inhrelid FROM pg_inherits WHERE inhparent = 'wms.stock_movements'::regclass))
                """));
    }
}
