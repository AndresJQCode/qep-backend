using Microsoft.EntityFrameworkCore;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>El mapeo de la recepción contra la orden de compra (spec T3a §5). Mismo criterio que <see cref="IncidentModel"/>: enums como
/// texto, <c>version</c> como bigint y cantidades <c>numeric(18,6)</c>, fijados a mano. Las FKs del documento hacia <c>warehouses</c> y
/// <c>owners</c> no se declaran aquí: el dominio las guarda como <see cref="Guid"/> y EF no cruza ese tipo con los ids de
/// <c>Warehousing</c>; la migración las crea a mano (<c>FK_inbound_documents_warehouse</c>, <c>FK_inbound_documents_owner</c>).</summary>
internal static class InboundModel
{
    private const string Schema = WmsDbContext.Schema;

    private const int EnumMaxLength = 32;

    public static void Configure(ModelBuilder modelBuilder)
    {
        ConfigureSettings(modelBuilder);
        ConfigureDocument(modelBuilder);
        ConfigureLine(modelBuilder);
        ConfigureReceipt(modelBuilder);
        ConfigureCount(modelBuilder);
    }

    private static void ConfigureSettings(ModelBuilder modelBuilder)
    {
        var settings = modelBuilder.Entity<WmsSettings>();
        settings.ToTable("settings", Schema, table =>
        {
            table.HasCheckConstraint("CK_settings_urgent_free_task_push", "urgent_free_task_push IN ('Off','WarehouseOperators')");
            // Spec 2026-11-30 §4.4: los rangos de los umbrales (WmsSettings.Min*/Max*).
            table.HasCheckConstraint(
                "CK_settings_signal_lost_minutes",
                $"signal_lost_minutes BETWEEN {WmsSettings.MinSignalLostMinutes} AND {WmsSettings.MaxSignalLostMinutes}");
            table.HasCheckConstraint(
                "CK_settings_inactivity_minutes",
                $"inactivity_minutes BETWEEN {WmsSettings.MinInactivityMinutes} AND {WmsSettings.MaxInactivityMinutes}");
            // Spec 2026-12-01 §4.4: tolerancia y duración máxima del turno (WmsSettings.Min*/Max*).
            table.HasCheckConstraint(
                "CK_settings_shift_grace_minutes",
                $"shift_grace_minutes BETWEEN {WmsSettings.MinShiftGraceMinutes} AND {WmsSettings.MaxShiftGraceMinutes}");
            table.HasCheckConstraint(
                "CK_settings_max_shift_minutes",
                $"max_shift_minutes BETWEEN {WmsSettings.MinMaxShiftMinutes} AND {WmsSettings.MaxMaxShiftMinutes}");
        });
        settings.HasKey(value => value.TenantId).HasName(WmsDbContext.SettingsPrimaryKey);
        settings.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        settings.Property(value => value.ReceivingEnabled).HasColumnName("receiving_enabled").HasDefaultValue(false);
        // T7 §5.9 (O-4): el despacho parcial, apagado por defecto; una fila vieja (o un pod viejo que inserta sin la columna) queda apagada.
        settings.Property(value => value.PartialDispatchEnabled).HasColumnName("partial_dispatch_enabled").HasDefaultValue(false);
        // Spec WMS 2026-11-28 §4.7: by name, like the other enums; the row's absence (or an old row) means Off.
        settings.Property(value => value.UrgentFreeTaskPush).HasColumnName("urgent_free_task_push").HasConversion<string>().HasMaxLength(24)
            .HasDefaultValueSql("'Off'");
        // Con default en la base: una fila vieja (o un pod viejo que inserta sin la columna) queda con el valor del owner.
        settings.Property(value => value.SignalLostMinutes).HasColumnName("signal_lost_minutes").HasColumnType("smallint")
            .HasDefaultValue(WmsSettings.DefaultSignalLostMinutes);
        settings.Property(value => value.InactivityMinutes).HasColumnName("inactivity_minutes").HasColumnType("smallint")
            .HasDefaultValue(WmsSettings.DefaultInactivityMinutes);
        // Spec 2026-12-01 §4.4: con default en la base, como los umbrales; el barrido de cierre lee la tolerancia por nombre de columna.
        // El 0 está en el rango (sin tolerancia) y es el default del tipo: sin un sentinel fuera del rango, EF omitiría el 0 en el INSERT
        // y la base pondría el 30. Las demás columnas con default tienen mínimo mayor que 0 y no lo necesitan.
        settings.Property(value => value.ShiftGraceMinutes).HasColumnName("shift_grace_minutes").HasColumnType("smallint")
            .HasDefaultValue(WmsSettings.DefaultShiftGraceMinutes).HasSentinel((short)-1);
        settings.Property(value => value.MaxShiftMinutes).HasColumnName("max_shift_minutes").HasColumnType("smallint")
            .HasDefaultValue(WmsSettings.DefaultMaxShiftMinutes);
        settings.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        settings.Property(value => value.UpdatedAt).HasColumnName("updated_at");

        ConfigureAssignmentModes(modelBuilder);
    }

    // Spec 2026-11-30 §4.4 y §4.5: una fila por tipo que alguna vez se configuró. El tipo repite el CHECK de CK_tasks_type: un tipo nuevo
    // necesita los dos (y su AssignmentModePolicy.Default). Cuelga de la fila de ajustes con Cascade.
    private static void ConfigureAssignmentModes(ModelBuilder modelBuilder)
    {
        var modes = modelBuilder.Entity<TaskAssignmentModeSetting>();
        modes.ToTable("task_assignment_modes", Schema, table =>
        {
            table.HasCheckConstraint("CK_task_assignment_modes_mode", "mode IN ('Automatic','Manual','Free')");
            table.HasCheckConstraint("CK_task_assignment_modes_type", "task_type IN ('Move','Count','Putaway','Replenish','Pick','Pack','Stage','Exchange','CrossDock')");
        });
        modes.HasKey(value => new { value.TenantId, value.TaskType }).HasName(WmsDbContext.AssignmentModePrimaryKey);
        modes.Property(value => value.TenantId).HasColumnName("tenant_id");
        modes.Property(value => value.TaskType).HasColumnName("task_type").HasConversion<string>().HasMaxLength(16);
        modes.Property(value => value.Mode).HasColumnName("mode").HasConversion<string>().HasMaxLength(16);
        modes.HasOne<WmsSettings>()
            .WithMany()
            .HasForeignKey(value => value.TenantId)
            .HasConstraintName("FK_task_assignment_modes_settings")
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureDocument(ModelBuilder modelBuilder)
    {
        var document = modelBuilder.Entity<InboundDocument>();
        document.ToTable("inbound_documents", Schema, table =>
        {
            table.HasCheckConstraint("CK_inbound_documents_status", "status IN ('Open','Closed')");
            table.HasCheckConstraint("CK_inbound_documents_source_type", "source_type IN ('PurchaseOrder')");
        });
        document.HasKey(value => value.Id);
        document.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        document.Property(value => value.TenantId).HasColumnName("tenant_id");
        document.Property(value => value.OwnerId).HasColumnName("owner_id");
        document.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        document.Property(value => value.SourceType).HasColumnName("source_type").HasMaxLength(EnumMaxLength);
        document.Property(value => value.SourceId).HasColumnName("source_id");
        document.Property(value => value.SourceNumber).HasColumnName("source_number").HasMaxLength(64);
        document.Property(value => value.SupplierName).HasColumnName("supplier_name").HasMaxLength(200);
        document.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(EnumMaxLength);
        document.Property(value => value.OpenedBy).HasColumnName("opened_by");
        document.Property(value => value.OpenedAt).HasColumnName("opened_at");
        document.Property(value => value.ClosedBy).HasColumnName("closed_by");
        document.Property(value => value.ClosedAt).HasColumnName("closed_at");
        document.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        document.Ignore(value => value.NothingArrived);

        // Un documento abierto por orden de compra, en cualquier bodega del tenant (spec §5.2).
        document.HasIndex(value => new { value.TenantId, value.SourceType, value.SourceId }, WmsDbContext.InboundOpenSourceIndex)
            .IsUnique()
            .HasFilter("status = 'Open'");
        document.HasIndex(value => new { value.TenantId, value.Status, value.WarehouseId }, "IX_inbound_documents_tenant_status");

        document.HasMany(value => value.Lines)
            .WithOne()
            .HasForeignKey(line => line.InboundDocumentId)
            .HasConstraintName("FK_inbound_document_lines_document")
            .OnDelete(DeleteBehavior.Cascade);
        document.Navigation(value => value.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void ConfigureLine(ModelBuilder modelBuilder)
    {
        var line = modelBuilder.Entity<InboundDocumentLine>();
        line.ToTable("inbound_document_lines", Schema, table =>
            table.HasCheckConstraint(
                "CK_inbound_document_lines_quantities",
                "expected_qty >= 0 AND received_qty >= 0 AND quarantined_qty >= 0 AND damaged_qty >= 0"));
        line.HasKey(value => value.Id);
        line.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        line.Property(value => value.InboundDocumentId).HasColumnName("inbound_document_id");
        line.Property(value => value.SourceLineId).HasColumnName("source_line_id");
        line.Property(value => value.VariantId).HasColumnName("variant_id");
        line.Property(value => value.Code).HasColumnName("code").HasMaxLength(64);
        line.Property(value => value.Name).HasColumnName("name").HasMaxLength(300);
        line.Property(value => value.ExpectedQty).HasColumnName("expected_qty").HasPrecision(18, 6);
        line.Property(value => value.ReceivedQty).HasColumnName("received_qty").HasPrecision(18, 6);
        line.Property(value => value.QuarantinedQty).HasColumnName("quarantined_qty").HasPrecision(18, 6);
        line.Property(value => value.DamagedQty).HasColumnName("damaged_qty").HasPrecision(18, 6);
        line.Property(value => value.Position).HasColumnName("position");
        line.Ignore(value => value.Remaining);
        line.Ignore(value => value.ShortfallQty);
        line.HasIndex(value => new { value.InboundDocumentId, value.SourceLineId }, "IX_inbound_document_lines_source").IsUnique();
    }

    private static void ConfigureReceipt(ModelBuilder modelBuilder)
    {
        var receipt = modelBuilder.Entity<Receipt>();
        receipt.ToTable("receipts", Schema, table =>
            table.HasCheckConstraint("CK_receipts_status", "status IN ('Counting','Confirmed','Discarded')"));
        receipt.HasKey(value => value.Id);
        receipt.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        receipt.Property(value => value.TenantId).HasColumnName("tenant_id");
        receipt.Property(value => value.InboundDocumentId).HasColumnName("inbound_document_id");
        receipt.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(EnumMaxLength);
        receipt.Property(value => value.StartedBy).HasColumnName("started_by");
        receipt.Property(value => value.StartedAt).HasColumnName("started_at");
        receipt.Property(value => value.ConfirmedBy).HasColumnName("confirmed_by");
        receipt.Property(value => value.ConfirmedAt).HasColumnName("confirmed_at");
        receipt.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();

        // A lo sumo una recepción en conteo por documento (spec §5.3).
        receipt.HasIndex(value => value.InboundDocumentId, WmsDbContext.ReceiptCountingIndex)
            .IsUnique()
            .HasFilter("status = 'Counting'");
        receipt.HasIndex(value => new { value.TenantId, value.InboundDocumentId }, "IX_receipts_document");
        receipt.HasOne<InboundDocument>()
            .WithMany()
            .HasForeignKey(value => value.InboundDocumentId)
            .HasConstraintName("FK_receipts_document")
            .OnDelete(DeleteBehavior.Restrict);
    }

    // Sólo se insertan: es la historia del conteo. `tenant_id` va en la fila por el índice único de la clave de operación (spec §12 B2).
    private static void ConfigureCount(ModelBuilder modelBuilder)
    {
        var count = modelBuilder.Entity<ReceiptCount>();
        count.ToTable("receipt_counts", Schema, table =>
        {
            table.HasCheckConstraint("CK_receipt_counts_condition", "condition IN ('Good','Damaged')");
            table.HasCheckConstraint("CK_receipt_counts_delta", "delta <> 0");
            // Spec serie §8 (T3b §5.4): un conteo con serie cuenta o deshace exactamente una unidad.
            table.HasCheckConstraint("CK_receipt_counts_serial", "serial IS NULL OR delta IN (1, -1)");
        });
        count.HasKey(value => value.Id);
        count.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        count.Property(value => value.TenantId).HasColumnName("tenant_id");
        count.Property(value => value.ReceiptId).HasColumnName("receipt_id");
        count.Property(value => value.VariantId).HasColumnName("variant_id");
        count.Property(value => value.SourceLineId).HasColumnName("source_line_id");
        count.Property(value => value.LotCode).HasColumnName("lot_code").HasMaxLength(Lot.CodeMaxLength);
        count.Property(value => value.ExpiresOn).HasColumnName("expires_on");
        count.Property(value => value.Condition).HasColumnName("condition").HasConversion<string>().HasMaxLength(EnumMaxLength);
        count.Property(value => value.LotUnknown).HasColumnName("lot_unknown");
        count.Property(value => value.Delta).HasColumnName("delta").HasPrecision(18, 6);
        // T3b §5.2: la placa de la recepción en la que se contó (nula = suelto).
        count.Property(value => value.HandlingUnitId).HasColumnName("handling_unit_id");
        count.Property(value => value.Serial).HasColumnName("serial").HasMaxLength(SerialUnit.MaxLength);
        count.Property(value => value.RawCode).HasColumnName("raw_code").HasMaxLength(200);
        // Hasta cinco ids de archivo: un puñado sin identidad que viaja entero con la fila.
        count.PrimitiveCollection<List<Guid>>("_photoFileIds")
            .HasColumnName("photo_file_ids")
            .HasColumnType("jsonb")
            .IsRequired()
            .HasDefaultValueSql("'[]'::jsonb");
        count.Ignore(value => value.PhotoFileIds);
        count.Ignore(value => value.Key);
        count.Property(value => value.CountedBy).HasColumnName("counted_by");
        count.Property(value => value.DeviceId).HasColumnName("device_id").HasMaxLength(WarehouseTask.DeviceIdMaxLength);
        count.Property(value => value.CountedAt).HasColumnName("counted_at");
        count.Property(value => value.OperationKey).HasColumnName("operation_key").HasMaxLength(OperationReceipt.KeyMaxLength);

        count.HasIndex(value => new { value.TenantId, value.OperationKey }, WmsDbContext.ReceiptCountOperationKeyIndex).IsUnique();
        count.HasIndex(value => value.ReceiptId, "IX_receipt_counts_receipt");
        // No único: la tabla es de deltas y la regla «0 o 1 por serie» se revisa bajo el candado de la recepción (T3b §8).
        count.HasIndex(value => new { value.TenantId, value.ReceiptId, value.VariantId, value.Serial }, "IX_receipt_counts_serial")
            .HasFilter("serial IS NOT NULL");
        count.HasOne<Receipt>()
            .WithMany()
            .HasForeignKey(value => value.ReceiptId)
            .HasConstraintName("FK_receipt_counts_receipt")
            .OnDelete(DeleteBehavior.Restrict);
        count.HasOne<HandlingUnit>()
            .WithMany()
            .HasForeignKey(value => value.HandlingUnitId)
            .HasConstraintName("FK_receipt_counts_handling_unit")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
