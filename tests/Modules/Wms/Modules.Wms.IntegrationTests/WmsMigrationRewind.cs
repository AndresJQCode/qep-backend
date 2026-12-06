using Microsoft.EntityFrameworkCore;
using Modules.Wms.Infrastructure.Persistence.Migrations;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// Hasta dónde sube una prueba que baja Wms para probar el relleno de una migración vieja. <c>DeleteExistingWarehouses</c> (spec
/// 2026-12-04 semilla inicial, autorizada por el owner) borra en su <c>Up</c> las bodegas de todas las empresas y lo que cuelga de
/// ellas: subir a la última (<c>MigrateAsync(null)</c>) vuelve a correrla y vacía justo lo que la prueba sembró para verificar. Por
/// eso se sube sólo hasta la anterior; la prueba de esa migración vive en <c>DeleteExistingWarehousesMigrationTests</c>.
/// </summary>
internal static class WmsMigrationRewind
{
    internal static string LastBeforeWarehouseReset(DbContext context)
    {
        var migrations = context.Database.GetMigrations().ToList();
        var reset = migrations.Single(m => m.EndsWith("_" + nameof(DeleteExistingWarehouses), StringComparison.Ordinal));
        return migrations[migrations.IndexOf(reset) - 1];
    }
}
