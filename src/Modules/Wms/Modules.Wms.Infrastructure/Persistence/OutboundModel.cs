using Microsoft.EntityFrameworkCore;
using Modules.Wms.Domain.Outbound;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>El mapeo de los pedidos de salida y sus reglas por fuente (spec T5 §5.1, §5.2, §8). Mismo criterio que <see cref="InboundModel"/>: enums
/// como texto, <c>version</c> como bigint y cantidades <c>numeric(18,6)</c>, fijados a mano. Las FKs hacia <c>warehouses</c> y <c>owners</c> no se
/// declaran aquí (el dominio guarda <see cref="Guid"/> y EF no lo cruza con los ids de <c>Warehousing</c>): la migración las crea a mano.
/// <c>order_id</c> es el pedido de Quotations y <b>no</b> lleva FK entre módulos.</summary>
internal static class OutboundModel
{
    private const string Schema = WmsDbContext.Schema;

    public const string ActiveOrderIndex = "IX_outbound_orders_active_order";

    public static void Configure(ModelBuilder modelBuilder)
    {
        ConfigureOrder(modelBuilder);
        ConfigureLine(modelBuilder);
        ConfigureRule(modelBuilder);
    }

    private static void ConfigureOrder(ModelBuilder modelBuilder)
    {
        var order = modelBuilder.Entity<OutboundOrder>();
        order.ToTable("outbound_orders", Schema, table =>
        {
            table.HasCheckConstraint("CK_outbound_orders_status", "status IN ('Pending','Allocated','Short','Cancelled','Picking','Picked','Packed','Staged','Shipped')");
            table.HasCheckConstraint("CK_outbound_orders_source", "source IN ('Manual','Shopify','Store','Quotation','Wholesale')");
            table.HasCheckConstraint("CK_outbound_orders_released_via", "released_via IN ('Supervisor','Rule')");
        });
        order.HasKey(value => value.Id);
        order.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        order.Property(value => value.TenantId).HasColumnName("tenant_id");
        order.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        order.Property(value => value.OwnerId).HasColumnName("owner_id");
        order.Property(value => value.OrderId).HasColumnName("order_id");
        order.Property(value => value.OrderNumber).HasColumnName("order_number").HasMaxLength(32);
        order.Property(value => value.CustomerName).HasColumnName("customer_name").HasMaxLength(200);
        order.Property(value => value.CarrierName).HasColumnName("carrier_name").HasMaxLength(200);
        order.Property(value => value.Source).HasColumnName("source").HasMaxLength(16);
        order.Property(value => value.SourceVersion).HasColumnName("source_version").HasColumnType("bigint");
        order.Property(value => value.SourceChangedAt).HasColumnName("source_changed_at");
        order.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        order.Property(value => value.DueAt).HasColumnName("due_at");
        order.Property(value => value.ReleasedVia).HasColumnName("released_via").HasConversion<string>().HasMaxLength(16);
        order.Property(value => value.ReleasedBy).HasColumnName("released_by");
        order.Property(value => value.ReleasedAt).HasColumnName("released_at");
        order.Property(value => value.CancelledAt).HasColumnName("cancelled_at");
        order.Property(value => value.CancelReason).HasColumnName("cancel_reason").HasMaxLength(500);
        // T7 §5.4: quién y cuándo terminó el empaque (finish).
        order.Property(value => value.PackedAt).HasColumnName("packed_at");
        order.Property(value => value.PackedBy).HasColumnName("packed_by");
        // T7 §5.8 y §5.9: el despacho y el despacho parcial. El DEFAULT de partial cubre a los pods viejos.
        order.Property(value => value.ShippedAt).HasColumnName("shipped_at");
        order.Property(value => value.ShippedBy).HasColumnName("shipped_by");
        order.Property(value => value.TrackingNumber).HasColumnName("tracking_number").HasMaxLength(OutboundOrder.TrackingNumberMaxLength);
        order.Property(value => value.Partial).HasColumnName("partial").HasDefaultValue(false);
        order.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        order.Ignore(value => value.SourceChanged);
        order.Ignore(value => value.AllowedActions);

        // Un pedido de salida no cancelado por pedido de Quotations (spec §5.2, §9.2 del diseño).
        order.HasIndex(value => new { value.TenantId, value.OrderId }, ActiveOrderIndex)
            .IsUnique()
            .HasFilter("status <> 'Cancelled'");
        order.HasIndex(value => new { value.TenantId, value.WarehouseId, value.Status }, "IX_outbound_orders_warehouse_status");

        order.HasMany(value => value.Lines)
            .WithOne()
            .HasForeignKey(line => line.OutboundOrderId)
            .HasConstraintName("FK_outbound_order_lines_order")
            .OnDelete(DeleteBehavior.Cascade);
        order.Navigation(value => value.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void ConfigureLine(ModelBuilder modelBuilder)
    {
        var line = modelBuilder.Entity<OutboundOrderLine>();
        line.ToTable("outbound_order_lines", Schema, table =>
        {
            table.HasCheckConstraint("CK_outbound_order_lines_quantities", "quantity_requested > 0 AND quantity_allocated >= 0 AND quantity_awaiting >= 0 AND quantity_picked >= 0 AND quantity_packed >= 0");
            table.HasCheckConstraint("CK_outbound_order_lines_status", "line_status IN ('Pending','Allocated','Awaiting','Short','Cancelled')");
        });
        line.HasKey(value => value.Id);
        line.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        line.Property(value => value.OutboundOrderId).HasColumnName("outbound_order_id");
        line.Property(value => value.Position).HasColumnName("position");
        line.Property(value => value.OrderLineId).HasColumnName("order_line_id");
        line.Property(value => value.VariantId).HasColumnName("variant_id");
        line.Property(value => value.QuantityRequested).HasColumnName("quantity_requested").HasPrecision(18, 6);
        line.Property(value => value.QuantityAllocated).HasColumnName("quantity_allocated").HasPrecision(18, 6);
        line.Property(value => value.QuantityAwaiting).HasColumnName("quantity_awaiting").HasPrecision(18, 6);
        // T6 §5.11: lo entregado en empaque; sólo deliver a una estación Packing lo sube.
        line.Property(value => value.QuantityPicked).HasColumnName("quantity_picked").HasPrecision(18, 6).HasDefaultValue(0m);
        // T7 §5.4: lo que el pedido tiene en placas al terminar el empaque. El DEFAULT cubre a los pods viejos.
        line.Property(value => value.QuantityPacked).HasColumnName("quantity_packed").HasPrecision(18, 6).HasDefaultValue(0m);
        // T7 §5.9: lo renunciado con accept-short. El DEFAULT cubre a los pods viejos.
        line.Property(value => value.QuantityWaived).HasColumnName("quantity_waived").HasPrecision(18, 6).HasDefaultValue(0m);
        line.Property(value => value.LineStatus).HasColumnName("line_status").HasConversion<string>().HasMaxLength(16);
        line.Ignore(value => value.QuantityShort);
        line.Ignore(value => value.QuantityEffective);

        line.HasIndex(value => new { value.OutboundOrderId, value.OrderLineId }, "IX_outbound_order_lines_order_line").IsUnique();
        // CatalogVariantUsageChecker (sql-entre-modulos) busca por variante dentro de un tenant.
        line.HasIndex(value => value.VariantId, "IX_outbound_order_lines_variant");
    }

    private static void ConfigureRule(ModelBuilder modelBuilder)
    {
        var rule = modelBuilder.Entity<OutboundRule>();
        rule.ToTable("outbound_rules", Schema, table =>
        {
            table.HasCheckConstraint("CK_outbound_rules_source", "source IN ('Manual','Shopify','Store','Quotation','Wholesale')");
            table.HasCheckConstraint("CK_outbound_rules_release_mode", "release_mode IN ('Manual','Auto')");
            table.HasCheckConstraint("CK_outbound_rules_allocation_mode", "allocation_mode IN ('Rules','Supervisor')");
        });
        rule.HasKey(value => new { value.TenantId, value.Source });
        rule.Property(value => value.TenantId).HasColumnName("tenant_id");
        rule.Property(value => value.Source).HasColumnName("source").HasMaxLength(16);
        rule.Property(value => value.ReleaseMode).HasColumnName("release_mode").HasConversion<string>().HasMaxLength(16);
        rule.Property(value => value.AllocationMode).HasColumnName("allocation_mode").HasConversion<string>().HasMaxLength(16);
        rule.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        rule.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        rule.Property(value => value.UpdatedAt).HasColumnName("updated_at");
    }
}
