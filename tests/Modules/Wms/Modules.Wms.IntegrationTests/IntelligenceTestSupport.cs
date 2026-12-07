using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Una línea de <c>Pick</c> sembrada: qué variante, de dónde y cuánto.</summary>
internal sealed record PickedLine(Guid Variant, Guid Location, decimal Quantity);

/// <summary>Lo que comparten las pruebas del diagnóstico y la simulación (spec 2026-12-07 §13): pedidos de salida liberados con su
/// <c>Pick</c> y las medidas de una variante.</summary>
internal static class IntelligenceTestSupport
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Un pedido liberado en <paramref name="releasedAt"/> con un <c>Pick</c> que recoge sus líneas. Sin líneas no hay tarea.</summary>
    public static async Task<(OutboundOrder Order, WarehouseTask? Pick)> SeedPickedOrderAsync(
        QepApiFactory factory,
        LedgerSetup s,
        DateTimeOffset releasedAt,
        IReadOnlyList<PickedLine> lines,
        string? carrier = null,
        bool urgent = false)
    {
        IReadOnlyList<PickedLine> ordered = lines.Count > 0 ? lines : [new PickedLine(s.VariantId, s.BinA, 1m)];
        var order = OutboundOrder.Release(
            s.TenantId,
            s.WarehouseId,
            s.OwnerId,
            Guid.CreateVersion7(),
            "PED-" + Guid.NewGuid().ToString("N")[..10],
            null,
            carrier,
            "Manual",
            1,
            null,
            OutboundReleaseVia.Supervisor,
            Guid.CreateVersion7(),
            [.. ordered.Select(line => new OutboundLineSnapshot(Guid.CreateVersion7(), line.Variant, line.Quantity, true))],
            releasedAt);

        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IOutboundOrderRepository>().Add(order);
        WarehouseTask? pick = null;
        if (lines.Count > 0)
        {
            pick = WarehouseTask.CreatePick(
                s.TenantId,
                $"T-{Guid.NewGuid():N}"[..32],
                new WarehouseId(s.WarehouseId),
                new OwnerId(s.OwnerId),
                [.. lines.Select(line => WarehouseTaskLine.CreatePick(
                    line.Variant, null, new LocationId(line.Location), line.Quantity, null))],
                order.Id,
                null,
                releasedAt);
            if (urgent)
            {
                pick.ChangePriority(5, true, Guid.CreateVersion7(), releasedAt);
            }

            scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>().Add(pick);
        }

        await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        return (order, pick);
    }

    /// <summary>Cuántas filas hay en todo lo que una escritura de WMS tocaría: sirve para comprobar que algo no dejó nada.</summary>
    public static async Task<IReadOnlyDictionary<string, long>> RowCountsAsync(PostgreSqlContainer database)
    {
        string[] tables =
        [
            "wms.operating_profile_versions", "wms.outbound_orders", "wms.tasks", "wms.task_lines", "wms.task_events",
            "wms.operation_receipts", "wms.stock_balances", "wms.equipment", "wms.equipment_types", "wms.variant_profiles",
        ];
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            counts[table] = await ScalarAsync<long>(database, $"SELECT count(*) FROM {table}");
        }

        // Sólo la auditoría de WMS: la de otros módulos puede llegar tarde por el outbox de la siembra.
        counts["audit.entries"] = await ScalarAsync<long>(database, "SELECT count(*) FROM audit.entries WHERE action LIKE 'wms.%'");
        return counts;
    }

    /// <summary>Las medidas del perfil logístico de una variante, por SQL: crea la fila o la corrige.</summary>
    public static async Task SeedMeasuresAsync(
        PostgreSqlContainer database, Guid tenantId, Guid variantId, decimal? weightKg, decimal? volumeM3, bool fragile = false) =>
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.variant_profiles
                (tenant_id, variant_id, product_id, base_uom, base_uom_precision, tracking, tracks_expiry, is_fragile, weight_kg,
                 volume_m3, version, created_at, updated_at)
            VALUES (@t, @v, @v, 'UND', 0, 'None', false, @fragile, @weight, @volume, 1, now(), now())
            ON CONFLICT (tenant_id, variant_id)
            DO UPDATE SET is_fragile = excluded.is_fragile, weight_kg = excluded.weight_kg, volume_m3 = excluded.volume_m3
            """,
            ("t", tenantId),
            ("v", variantId),
            ("fragile", fragile),
            ("weight", weightKg),
            ("volume", volumeM3));
}
