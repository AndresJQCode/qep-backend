using Microsoft.EntityFrameworkCore;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-11-30 §5.4 (R4): el despertador del motor, una fila por bodega que tiene trabajo posible. <c>WmsUnitOfWork</c> la escribe con
/// un upsert en la misma transacción del cambio (sube <see cref="RequestedAt"/>), el <c>INSERT</c> timbra la cola
/// <c>wms_assignment</c> (<c>QueueDoorbellInterceptor</c>) y el motor la reclama con <c>FOR UPDATE SKIP LOCKED</c> + <see cref="ClaimedUntil"/>
/// (dos pods no corren la misma bodega) y la borra al terminar si nadie la volvió a pedir mientras corría. Sólo SQL: no es dominio.
/// </summary>
internal sealed class AssignmentWakeupRow
{
    public Guid TenantId { get; init; }

    public Guid WarehouseId { get; init; }

    public DateTimeOffset RequestedAt { get; init; }

    public DateTimeOffset? ClaimedUntil { get; init; }
}

internal static class AssignmentWakeupModel
{
    public const string Table = "assignment_wakeups";

    /// <summary>Pide que el motor mire la bodega: crea la fila o sube <c>requested_at</c>. No toca <c>claimed_until</c>: si un motor la tiene
    /// tomada, al terminar ve que la volvieron a pedir y la suelta en vez de borrarla.</summary>
    public static Task<int> UpsertAsync(
        WmsDbContext dbContext, Guid tenantId, Guid warehouseId, DateTimeOffset now, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO wms.assignment_wakeups (tenant_id, warehouse_id, requested_at, claimed_until)
            VALUES ({tenantId}, {warehouseId}, {now}, NULL)
            ON CONFLICT (tenant_id, warehouse_id) DO UPDATE SET requested_at = EXCLUDED.requested_at
            """,
            cancellationToken);

    public static void Configure(ModelBuilder modelBuilder)
    {
        var wakeup = modelBuilder.Entity<AssignmentWakeupRow>();
        wakeup.ToTable(Table, WmsDbContext.Schema);
        wakeup.HasKey(value => new { value.TenantId, value.WarehouseId }).HasName("PK_assignment_wakeups");
        wakeup.Property(value => value.TenantId).HasColumnName("tenant_id");
        // Referencia blanda a la bodega: el despertador se borra solo y no debe impedir nada.
        wakeup.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        wakeup.Property(value => value.RequestedAt).HasColumnName("requested_at");
        wakeup.Property(value => value.ClaimedUntil).HasColumnName("claimed_until");
    }
}
