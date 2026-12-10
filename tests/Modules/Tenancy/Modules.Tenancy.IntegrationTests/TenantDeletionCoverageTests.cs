using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using static Modules.Tenancy.IntegrationTests.TenantModulesApiTests;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-12-08, criterio 8: una columna que apunta a una empresa está en un purgador (o en el cierre de Tenancy), declarada
/// como pendiente o conservada a propósito. Una tabla nueva sin declarar hace fallar esta prueba, no la eliminación en producción.
/// </summary>
public sealed class TenantDeletionCoverageTests
{
    [Fact]
    public async Task EveryTenantColumnIsPurgedPendingOrKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var declared = Declared(factory).ToHashSet(StringComparer.Ordinal);
        var undeclared = (await SchemaAsync(factory)).Where(column => !declared.Contains(column)).ToList();

        Assert.True(undeclared.Count == 0, $"Declare these columns:\n{string.Join('\n', undeclared)}");
    }

    [Fact]
    public async Task NoTableIsDeclaredTwiceOrMissingFromTheSchema()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var declared = Declared(factory);
        var schema = await SchemaAsync(factory);

        Assert.Empty(declared.GroupBy(column => column).Where(group => group.Count() > 1).Select(group => group.Key));
        Assert.Empty(declared.Except(schema));
    }

    // Spec 2026-12-10 §2.7 (criterio 4): cada módulo borra lo suyo; ninguna tabla queda en la lista pendiente.
    [Fact]
    public async Task NoTableIsPendingAnyMore()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var scope = factory.Services.CreateScope();

        var pending = scope.ServiceProvider.GetRequiredService<ITenantPendingData>().Tables;

        Assert.True(pending.Count == 0, $"Still pending:\n{string.Join('\n', pending.Select(table => $"{table.Schema}.{table.Table}"))}");
    }

    private static List<string> Declared(QepApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var purged = scope.ServiceProvider.GetServices<ITenantDataPurger>().SelectMany(purger => purger.Tables);
        var pending = scope.ServiceProvider.GetRequiredService<ITenantPendingData>().Tables;
        return
        [
            .. purged.Concat(TenancyTenantData.Tables).Concat(pending).Concat(TenantDeletionCoverage.Kept)
                .Select(table => $"{table.Schema}.{table.Table}.{table.Column}"),
        ];
    }

    // Las particiones heredan las columnas de su tabla madre, que ya está en la lista.
    private static async Task<List<string>> SchemaAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.SqlQueryRaw<string>(
                """
                SELECT col.table_schema || '.' || col.table_name || '.' || col.column_name AS "Value"
                  FROM information_schema.columns col
                  JOIN pg_namespace n ON n.nspname = col.table_schema
                  JOIN pg_class c ON c.relnamespace = n.oid AND c.relname = col.table_name
                 WHERE (col.column_name = 'tenant_id' OR col.column_name LIKE '%\_tenant\_id')
                   AND col.table_schema NOT IN ('pg_catalog', 'information_schema')
                   AND c.relkind IN ('r', 'p') AND NOT c.relispartition
                 ORDER BY 1
                """)
            .ToListAsync(TestContext.Current.CancellationToken);
    }
}
