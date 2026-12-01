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
