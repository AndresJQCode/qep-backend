using Microsoft.EntityFrameworkCore;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// La placa (spec T7 §5.3). Mismo criterio que <see cref="InventoryLedgerModel"/>: enums como texto, <c>version</c> bigint como token de
/// concurrencia. Las FKs a bodega, dueño y ubicación las crea la migración a mano (el agregado guarda <see cref="Guid"/> y EF no lo cruza con
/// los ids convertidos de <c>Warehousing</c>), como las internas del ledger.
/// </summary>
internal static class HandlingUnitModel
{
    private const string Schema = WmsDbContext.Schema;

    public static void Configure(ModelBuilder modelBuilder)
    {
        var unit = modelBuilder.Entity<HandlingUnit>();
        unit.ToTable("handling_units", Schema, table =>
        {
            table.HasCheckConstraint("CK_handling_units_kind", "kind IN ('Box','Pallet')");
            table.HasCheckConstraint("CK_handling_units_status", "status IN ('Building','Active','Closed')");
            table.HasCheckConstraint("CK_handling_units_closed", "status <> 'Closed' OR closed_at IS NOT NULL");
        });
        unit.HasKey(value => value.Id);
        unit.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        unit.Property(value => value.TenantId).HasColumnName("tenant_id");
        unit.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        unit.Property(value => value.OwnerId).HasColumnName("owner_id");
        unit.Property(value => value.Code).HasColumnName("code").HasMaxLength(HandlingUnit.CodeMaxLength);
        unit.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
        unit.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        unit.Property(value => value.CurrentLocationId).HasColumnName("current_location_id");
        unit.Property(value => value.SourceType).HasColumnName("source_type").HasMaxLength(HandlingUnit.SourceTypeMaxLength);
        unit.Property(value => value.SourceId).HasColumnName("source_id");
        unit.Property(value => value.CreatedBy).HasColumnName("created_by");
        unit.Property(value => value.CreatedAt).HasColumnName("created_at");
        unit.Property(value => value.ClosedAt).HasColumnName("closed_at");
        unit.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();

        // D-9: el código es único por tenant y no se reutiliza (una cerrada lo conserva).
        unit.HasIndex(value => new { value.TenantId, value.Code }).IsUnique().HasDatabaseName(WmsDbContext.HandlingUnitCodeIndex);
        // Lo vivo de una ubicación (el carril, la estación) y las placas de un pedido.
        unit.HasIndex(value => new { value.TenantId, value.CurrentLocationId }, "IX_handling_units_location")
            .HasFilter("status <> 'Closed'");
        unit.HasIndex(value => new { value.TenantId, value.SourceType, value.SourceId }, "IX_handling_units_source");
    }
}
