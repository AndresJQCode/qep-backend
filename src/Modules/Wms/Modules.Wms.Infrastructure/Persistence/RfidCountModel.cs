using Microsoft.EntityFrameworkCore;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Los conteos por RFID (tarjeta 974). <c>variant_id</c> es una referencia blanda a Catalog y <c>adjustment_id</c> no tiene FK, como
/// <c>incidents.adjustment_id</c>. <c>counted_by</c> entra en <see cref="WmsUserReferenceProbe"/> y la FK de la estantería en
/// <see cref="WmsDbContext.LocationReferenceForeignKeys"/>.
/// </summary>
internal static class RfidCountModel
{
    private const int StatusMaxLength = 32;

    public static void Configure(ModelBuilder modelBuilder)
    {
        ConfigureCount(modelBuilder);
        ConfigureLine(modelBuilder);
        ConfigureLineTask(modelBuilder);
    }

    private static void ConfigureCount(ModelBuilder modelBuilder)
    {
        var count = modelBuilder.Entity<RfidCount>();
        count.ToTable("rfid_counts", WmsDbContext.Schema);
        count.HasKey(value => value.Id);
        count.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        count.Property(value => value.TenantId).HasColumnName("tenant_id");
        count.Property(value => value.WarehouseId)
            .HasColumnName("warehouse_id")
            .HasConversion(id => id.Value, value => new WarehouseId(value));
        count.Property(value => value.RackId)
            .HasColumnName("rack_id")
            .HasConversion(id => id.Value, value => new LocationId(value));
        count.Property(value => value.CountedBy).HasColumnName("counted_by");
        count.Property(value => value.DeviceId).HasColumnName("device_id").HasMaxLength(WarehouseTask.DeviceIdMaxLength);
        count.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        count.Property(value => value.RecordedAt).HasColumnName("recorded_at");
        count.Property(value => value.UnknownTags).HasColumnName("unknown_tags");

        count.HasIndex(value => new { value.TenantId, value.OccurredAt }, "IX_rfid_counts_tenant_occurred");
        count.HasIndex(value => value.WarehouseId, "IX_rfid_counts_warehouse");
        count.HasIndex(value => value.RackId, "IX_rfid_counts_rack");

        count.HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(value => value.WarehouseId)
            .HasConstraintName("FK_rfid_counts_warehouse")
            .OnDelete(DeleteBehavior.Restrict);
        count.HasOne<Location>()
            .WithMany()
            .HasForeignKey(value => value.RackId)
            .HasConstraintName("FK_rfid_counts_rack")
            .OnDelete(DeleteBehavior.Restrict);
        count.HasMany(value => value.Lines)
            .WithOne()
            .HasForeignKey("RfidCountId")
            .HasConstraintName("FK_rfid_count_lines_count")
            .OnDelete(DeleteBehavior.Cascade);
        count.Navigation(value => value.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void ConfigureLine(ModelBuilder modelBuilder)
    {
        var line = modelBuilder.Entity<RfidCountLine>();
        line.ToTable("rfid_count_lines", WmsDbContext.Schema, table =>
            table.HasCheckConstraint(
                "CK_rfid_count_lines_status", "status IN ('Matches','Differs','Untagged','Unexpected','SerialTracked')"));
        line.HasKey(value => value.Id);
        line.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        line.Property<Guid>("RfidCountId").HasColumnName("rfid_count_id");
        line.Property(value => value.VariantId).HasColumnName("variant_id");
        line.Property(value => value.TagsRead).HasColumnName("tags_read");
        line.Property(value => value.ManualQty).HasColumnName("manual_qty").HasPrecision(18, 6);
        line.Property(value => value.ExpectedQty).HasColumnName("expected_qty").HasPrecision(18, 6);
        line.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(StatusMaxLength);
        line.Property(value => value.AdjustmentId).HasColumnName("adjustment_id");

        line.HasIndex("RfidCountId", nameof(RfidCountLine.VariantId)).IsUnique().HasDatabaseName("IX_rfid_count_lines_count_variant");
        // Al aprobar un ajuste de conteo se busca quién lo contó por RFID.
        line.HasIndex(value => value.AdjustmentId, "IX_rfid_count_lines_adjustment").HasFilter("adjustment_id IS NOT NULL");
        line.Ignore(value => value.TaskIds);
        line.HasMany(value => value.Tasks)
            .WithOne()
            .HasForeignKey("RfidCountLineId")
            .HasConstraintName("FK_rfid_count_tasks_line")
            .OnDelete(DeleteBehavior.Cascade);
        line.Navigation(value => value.Tasks).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void ConfigureLineTask(ModelBuilder modelBuilder)
    {
        var task = modelBuilder.Entity<RfidCountLineTask>();
        task.ToTable("rfid_count_tasks", WmsDbContext.Schema);
        task.Property<Guid>("RfidCountLineId").HasColumnName("rfid_count_line_id");
        task.Property(value => value.TaskId).HasColumnName("task_id").ValueGeneratedNever();
        task.HasKey("RfidCountLineId", nameof(RfidCountLineTask.TaskId));
        // Al aprobar un ajuste de conteo se busca quién contó por RFID lo que originó el Count.
        task.HasIndex(value => value.TaskId, "IX_rfid_count_tasks_task");
        // CASCADE a propósito: la purga de una empresa borra las tareas antes que los conteos, y un pod viejo también.
        task.HasOne<WarehouseTask>()
            .WithMany()
            .HasForeignKey(value => value.TaskId)
            .HasConstraintName("FK_rfid_count_tasks_task")
            .OnDelete(DeleteBehavior.Cascade);
    }
}
