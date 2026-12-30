using Microsoft.EntityFrameworkCore;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Infrastructure.Persistence;

public sealed class PurchasesDbContext(DbContextOptions<PurchasesDbContext> options)
    : DbContext(options)
{
    public const string Schema = "purchases";

    /// <summary>Único del consecutivo: con el contador no debería chocar nunca; si choca es un bug, no un 422.</summary>
    public const string OrderNumberIndex = "IX_purchase_orders_tenant_number";

    /// <summary>
    /// Posición de la línea en el cuerpo. El dominio no la guarda (la lista ya está en orden); vive como columna sombra y la
    /// pone <see cref="StampLineOrdinals"/> antes de cada guardado.
    /// </summary>
    internal const string LineOrdinal = "Ordinal";

    /// <summary>Clave primaria de <c>purchases.settings</c>: dos altas a la vez del ajuste del mismo tenant chocan acá.</summary>
    public const string SettingsPrimaryKey = "PK_settings";

    /// <summary>Único del producto del proveedor por tenant: dos altas a la vez del mismo vínculo chocan acá (409).</summary>
    public const string SupplierProductLinkIndex = "IX_supplier_products_tenant_supplier_variant";

    /// <summary>Único del código propio que eligió un vínculo pendiente: dos pendientes no eligen el mismo código.</summary>
    public const string SupplierProductNewCodeIndex = "IX_supplier_products_tenant_new_code";

    /// <summary>
    /// Tarjeta 615: a lo sumo un proveedor preferido por variante propia. Dos marcados a la vez chocan acá y es un 412, no un 500;
    /// <c>SupplierProductPreference</c> y el candado de la variante evitan llegar hasta el índice.
    /// </summary>
    public const string SupplierProductPreferredIndex = "IX_supplier_products_tenant_preferred";

    /// <summary>
    /// Tarjeta 615: un proveedor externo (sin variante del proveedor) tiene un solo vínculo por variante propia. Choca como el vínculo
    /// del mayorista: 409 <c>already_linked</c>.
    /// </summary>
    public const string SupplierProductExternalIndex = "IX_supplier_products_tenant_supplier_own_variant";

    private const string OrderIdColumn = "OrderId";

    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();

    internal DbSet<PurchaseOrderNumberCounter> OrderNumberCounters => Set<PurchaseOrderNumberCounter>();

    internal DbSet<PurchasesSettings> Settings => Set<PurchasesSettings>();

    internal DbSet<SupplierProduct> SupplierProducts => Set<SupplierProduct>();

    // Proyección de escritura de audit.entries (ExcludeFromMigrations): el módulo Audit es dueño de la tabla.
    internal DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    // Mayorista fase 3: el inbox del consumidor de los eventos del mayorista y la proyección de sólo lectura del outbox de
    // plataforma (ExcludeFromMigrations), como Pipeline.
    internal DbSet<PurchasesInboxMessage> Inbox => Set<PurchasesInboxMessage>();

    internal DbSet<PurchasesOutboxRecord> Outbox => Set<PurchasesOutboxRecord>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampLineOrdinals();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampLineOrdinals();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false);
        ConfigureOrder(modelBuilder);
        ConfigureLine(modelBuilder);
        ConfigureCounter(modelBuilder);
        ConfigureSettings(modelBuilder);
        ConfigureSupplierProducts(modelBuilder);
        ConfigureInbox(modelBuilder);
        ConfigureOutboxProjection(modelBuilder);
    }

    // Las líneas de una orden van en el orden del cuerpo: el índice en la lista del agregado es la posición que se guarda.
    private void StampLineOrdinals()
    {
        ChangeTracker.DetectChanges();
        foreach (var order in ChangeTracker.Entries<PurchaseOrder>().Where(entry => entry.State != EntityState.Deleted))
        {
            var lines = order.Entity.Lines;
            for (var index = 0; index < lines.Count; index++)
            {
                var ordinal = Entry(lines[index]).Property<int>(LineOrdinal);
                if (ordinal.CurrentValue != index)
                {
                    ordinal.CurrentValue = index;
                }
            }
        }
    }

    // El estado va como texto de 16 y `version` como bigint fijado a mano: un cambio del tipo CLR no cambia el esquema.
    // Proveedor, variante y membresías son referencias blandas: viven en otros esquemas y no llevan FK.
    private static void ConfigureOrder(ModelBuilder modelBuilder)
    {
        var order = modelBuilder.Entity<PurchaseOrder>();
        order.ToTable("purchase_orders", Schema);
        order.HasKey(value => value.Id);
        order.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new PurchaseOrderId(value))
            .ValueGeneratedNever();
        order.Property(value => value.TenantId).HasColumnName("tenant_id");
        order.Property(value => value.Number).HasColumnName("number").HasMaxLength(20);
        order.Property(value => value.SupplierId).HasColumnName("supplier_id");
        // Mayorista fase 3: el modo vinculado (D-10) y el pedido que la orden creó en el mayorista. Referencias blandas a otro
        // tenant: sin FK.
        order.Property(value => value.SupplierTenantId).HasColumnName("supplier_tenant_id");
        order.Property(value => value.LinkedOrderId).HasColumnName("linked_order_id");
        order.Property(value => value.LinkedOrderNumber).HasColumnName("linked_order_number").HasMaxLength(64);
        order.Property(value => value.Currency).HasColumnName("currency").HasColumnType("char(3)");
        order.Property(value => value.Notes).HasColumnName("notes").HasMaxLength(PurchaseOrder.NotesMaxLength);
        order.Property(value => value.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(16);
        order.Property(value => value.ConfirmedWithChanges).HasColumnName("confirmed_with_changes");
        // Expand/contract: columnas nulables; un pod anterior ni las lee ni las escribe.
        order.Property(value => value.LastEmailStatus)
            .HasColumnName("last_email_status")
            .HasConversion<string>()
            .HasMaxLength(16);
        order.Property(value => value.LastEmailTo).HasColumnName("last_email_to").HasMaxLength(254);
        order.Property(value => value.LastEmailAt).HasColumnName("last_email_at");
        order.Property(value => value.CreatedByMemberId).HasColumnName("created_by_member_id");
        order.Property(value => value.CreatedAt).HasColumnName("created_at");
        order.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        order.Property(value => value.Version)
            .HasColumnName("version")
            .HasColumnType("bigint")
            .IsConcurrencyToken();
        // Spec 2026-12-17 rama 1 (R1/R6): la foto del pedido del mayorista — envío, excedente de IVA y retenciones. La
        // migración agrega las columnas con default 0: una orden aprobada antes del cambio queda en cero (expand/contract).
        order.Property(value => value.FreightSubtotal).HasColumnName("freight_subtotal").HasPrecision(14, 2);
        order.Property(value => value.FreightTaxAmount).HasColumnName("freight_tax_amount").HasPrecision(14, 2);
        order.Property(value => value.VatSurplus).HasColumnName("vat_surplus");
        order.Property(value => value.RetentionAmount).HasColumnName("retention_amount").HasPrecision(14, 2);

        order.HasIndex(value => new { value.TenantId, value.Number })
            .IsUnique()
            .HasDatabaseName(OrderNumberIndex);
        // El orden de la lista (D-13): created_at DESC, id DESC.
        order.HasIndex(value => new { value.TenantId, value.CreatedAt, value.Id })
            .IsDescending(false, true, true)
            .HasDatabaseName("IX_purchase_orders_tenant_created");
        order.HasIndex(value => new { value.TenantId, value.Status }).HasDatabaseName("IX_purchase_orders_tenant_status");
        order.HasIndex(value => new { value.TenantId, value.SupplierId }).HasDatabaseName("IX_purchase_orders_tenant_supplier");
        // Mayorista fase 3: la orden de un pedido del mayorista. Parcial: las órdenes externas y los borradores no lo tienen.
        order.HasIndex(value => new { value.TenantId, value.LinkedOrderId })
            .HasFilter("linked_order_id IS NOT NULL")
            .HasDatabaseName("IX_purchase_orders_tenant_linked_order");

        order.HasMany(value => value.Lines)
            .WithOne()
            .HasForeignKey(OrderIdColumn)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        order.Navigation(value => value.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);

        // El historial no tiene identidad propia: la orden y la posición. Owned, así viaja siempre con la orden.
        order.OwnsMany(value => value.History, history =>
        {
            history.ToTable("purchase_order_history", Schema);
            history.WithOwner().HasForeignKey(OrderIdColumn);
            history.Property<PurchaseOrderId>(OrderIdColumn)
                .HasColumnName("order_id")
                .HasConversion(id => id.Value, value => new PurchaseOrderId(value));
            history.Property(entry => entry.Sequence).HasColumnName("sequence").ValueGeneratedNever();
            history.HasKey(OrderIdColumn, nameof(PurchaseOrderHistoryEntry.Sequence));
            history.Property(entry => entry.Status)
                .HasColumnName("status")
                .HasConversion<string>()
                .HasMaxLength(16);
            history.Property(entry => entry.OccurredAt).HasColumnName("occurred_at");
            history.Property(entry => entry.MemberId).HasColumnName("member_id");
        });
        order.Navigation(value => value.History).UsePropertyAccessMode(PropertyAccessMode.Field);

        // Spec 2026-12-17 rama 1 (R1): el desglose de retenciones que llegó con la aprobación. Owned, viaja siempre con la
        // orden, como el historial; el nombre va a 120 y la tasa a 6,3 como quotation_withholdings, porque es la misma
        // tasa que el pedido del mayorista congeló.
        order.OwnsMany(value => value.Withholdings, withholding =>
        {
            withholding.ToTable("purchase_order_withholdings", Schema);
            withholding.WithOwner().HasForeignKey(OrderIdColumn);
            withholding.Property<PurchaseOrderId>(OrderIdColumn)
                .HasColumnName("order_id")
                .HasConversion(id => id.Value, value => new PurchaseOrderId(value));
            withholding.Property(entry => entry.Sequence).HasColumnName("sequence").ValueGeneratedNever();
            withholding.HasKey(OrderIdColumn, nameof(PurchaseOrderWithholding.Sequence));
            withholding.Property(entry => entry.Name).HasColumnName("name").HasMaxLength(120);
            withholding.Property(entry => entry.TaxRatePercent).HasColumnName("tax_rate_percent").HasPrecision(6, 3);
            withholding.Property(entry => entry.Base).HasColumnName("base").HasPrecision(14, 2);
            withholding.Property(entry => entry.Amount).HasColumnName("amount").HasPrecision(14, 2);
        });
        order.Navigation(value => value.Withholdings).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void ConfigureLine(ModelBuilder modelBuilder)
    {
        var line = modelBuilder.Entity<PurchaseOrderLine>();
        line.ToTable("purchase_order_lines", Schema);
        line.HasKey(value => value.Id);
        line.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        line.Property<PurchaseOrderId>(OrderIdColumn)
            .HasColumnName("order_id")
            .HasConversion(id => id.Value, value => new PurchaseOrderId(value));
        line.Property<int>(LineOrdinal).HasColumnName("ordinal");
        line.Property(value => value.VariantId).HasColumnName("variant_id");
        line.Property(value => value.Code).HasColumnName("code").HasMaxLength(64);
        line.Property(value => value.Name).HasColumnName("name").HasMaxLength(300);
        line.Property(value => value.Quantity).HasColumnName("quantity").HasPrecision(10, 2);
        line.Property(value => value.UnitCost).HasColumnName("unit_cost").HasPrecision(14, 2);
        line.Property(value => value.ConfirmedQuantity).HasColumnName("confirmed_quantity").HasPrecision(10, 2);
        line.Property(value => value.ConfirmedUnitCost).HasColumnName("confirmed_unit_cost").HasPrecision(14, 2);
        line.Property(value => value.TaxRatePercent).HasColumnName("tax_rate_percent").HasPrecision(5, 2);
        // Mayorista fase 3: la variante del mayorista y la foto de su lista (D-9), IVA incluido. VariantId y Quantity pasan a
        // nulables (una línea vinculada no tiene variante propia hasta confirmar; una agregada por el mayorista no se pidió).
        line.Property(value => value.SupplierVariantId).HasColumnName("supplier_variant_id");
        line.Property(value => value.ListBasePrice).HasColumnName("list_base_price").HasPrecision(14, 2);
        line.Property(value => value.ListDiscountPercent).HasColumnName("list_discount_percent").HasPrecision(5, 2);
        line.Property(value => value.ListUnitPrice).HasColumnName("list_unit_price").HasPrecision(14, 2);
        // Spec 2026-12-17: el precio con IVA que aprobó el mayorista. Nulo en las filas anteriores (no se migran).
        line.Property(value => value.ConfirmedListUnitPrice).HasColumnName("confirmed_list_unit_price").HasPrecision(14, 2);
        // Tarjeta 941: el motivo del mayorista. Nulo en las filas anteriores (no se rellenan).
        line.Property(value => value.ChangeReason)
            .HasColumnName("change_reason")
            .HasMaxLength(PurchaseOrderLine.ChangeReasonMaxLength);
        // Las filas que ya existen quedan en false: la migración agrega la columna con ese default.
        line.Property(value => value.CreatedInCatalog).HasColumnName("created_in_catalog");
        line.HasIndex(OrderIdColumn, LineOrdinal).HasDatabaseName("IX_purchase_order_lines_order_ordinal");
    }

    private static void ConfigureInbox(ModelBuilder modelBuilder)
    {
        var inbox = modelBuilder.Entity<PurchasesInboxMessage>();
        inbox.ToTable("inbox_messages", Schema);
        inbox.HasKey(value => new { value.Consumer, value.MessageId });
        inbox.Property(value => value.Consumer).HasColumnName("consumer").HasMaxLength(200);
        inbox.Property(value => value.MessageId).HasColumnName("message_id");
        inbox.Property(value => value.ProcessedAt).HasColumnName("processed_at");
        // Los nombres van a mano porque InboxClaims (BuildingBlocks) los escribe en SQL crudo.
        inbox.Property(value => value.ClaimedUntil).HasColumnName("claimed_until");
        inbox.Property(value => value.Attempts).HasColumnName("attempts").HasDefaultValue(1);
    }

    private static void ConfigureOutboxProjection(ModelBuilder modelBuilder)
    {
        var outbox = modelBuilder.Entity<PurchasesOutboxRecord>();
        outbox.ToTable("outbox_messages", "platform", table => table.ExcludeFromMigrations());
        outbox.HasKey(value => value.Id);
        outbox.Property(value => value.Id).HasColumnName("id");
        outbox.Property(value => value.EventName).HasColumnName("event_name");
        outbox.Property(value => value.PayloadJson).HasColumnName("payload").HasColumnType("jsonb");
        outbox.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        // Columnas que sólo escribe PurchaseOrderEventPublisher; el consumidor mayorista no las lee.
        outbox.Property(value => value.CorrelationId).HasColumnName("correlation_id").HasMaxLength(100);
        outbox.Property(value => value.ProcessedAt).HasColumnName("processed_at");
        outbox.Property(value => value.Attempts).HasColumnName("attempts");
        outbox.Property(value => value.LastError).HasColumnName("last_error");
    }

    // Una fila por tenant. La versión es de la fila entera y la sube el dominio (no es token de concurrencia: el PUT la compara
    // a mano, con la fila bloqueada); `bigint` fijado a mano como en las órdenes.
    private static void ConfigureSettings(ModelBuilder modelBuilder)
    {
        var settings = modelBuilder.Entity<PurchasesSettings>();
        settings.ToTable("settings", Schema, table => table.HasCheckConstraint("CK_settings_version", "version >= 1"));
        settings.HasKey(value => value.TenantId).HasName(SettingsPrimaryKey);
        settings.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        settings.Property(value => value.AutoConfirmOnSend)
            .HasColumnName("auto_confirm_on_send")
            .HasDefaultValueSql("false");
        settings.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint");
        settings.Property(value => value.UpdatedAt).HasColumnName("updated_at");
    }

    // Tarjeta 611: a qué producto propio corresponde cada producto de un proveedor. Proveedor y variante propia son referencias
    // blandas (otros esquemas, sin FK). Vinculado (variant_id) o pendiente (nombre y código propios), nunca una mezcla.
    // Tarjeta 615: un proveedor externo no tiene variante del proveedor (supplier_variant_id nulo, siempre con variante propia), el
    // vínculo guarda su costo, y a lo sumo uno por variante es el preferido.
    private static void ConfigureSupplierProducts(ModelBuilder modelBuilder)
    {
        var link = modelBuilder.Entity<SupplierProduct>();
        link.ToTable(
            "supplier_products",
            Schema,
            table =>
            {
                table.HasCheckConstraint(
                    "CK_supplier_products_target",
                    "(variant_id IS NOT NULL AND new_product_name IS NULL AND new_product_code IS NULL) "
                    + "OR (variant_id IS NULL AND new_product_name IS NOT NULL AND new_product_code IS NOT NULL)");
                // El costo y su moneda vienen juntos o ninguno, y el costo es positivo.
                table.HasCheckConstraint(
                    "CK_supplier_products_cost",
                    "(unit_cost IS NULL) = (currency IS NULL) AND (unit_cost IS NULL OR unit_cost > 0)");
                // Sólo un vínculo con variante propia puede ser el preferido.
                table.HasCheckConstraint("CK_supplier_products_preferred", "NOT is_preferred OR variant_id IS NOT NULL");
                // Sin variante del proveedor (un externo) hace falta la variante propia.
                table.HasCheckConstraint(
                    "CK_supplier_products_external", "supplier_variant_id IS NOT NULL OR variant_id IS NOT NULL");
            });
        link.HasKey(value => value.Id);
        link.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new SupplierProductId(value))
            .ValueGeneratedNever();
        link.Property(value => value.TenantId).HasColumnName("tenant_id");
        link.Property(value => value.SupplierId).HasColumnName("supplier_id");
        link.Property(value => value.SupplierVariantId).HasColumnName("supplier_variant_id");
        link.Property(value => value.SupplierCode).HasColumnName("supplier_code").HasMaxLength(SupplierProduct.SupplierCodeMaxLength);
        link.Property(value => value.VariantId).HasColumnName("variant_id");
        link.Property(value => value.NewProductName).HasColumnName("new_product_name").HasMaxLength(SupplierProduct.NewProductNameMaxLength);
        link.Property(value => value.NewProductCode).HasColumnName("new_product_code").HasMaxLength(SupplierProduct.NewProductCodeMaxLength);
        // Tarjeta 615: costo guardado (sin IVA, la precisión de purchase_order_lines.unit_cost), preferencia y versión. La migración
        // las agrega con default (expand/contract): una fila anterior queda sin costo, sin preferencia y en versión 1.
        // Tarjeta 680: el costo y su moneda son un valor opcional (nulo = las dos columnas nulas); las mismas columnas de siempre.
        link.ComplexProperty(
            value => value.Cost,
            cost =>
            {
                cost.Property(value => value.UnitCost).HasColumnName("unit_cost").HasPrecision(14, 2);
                cost.Property(value => value.Currency).HasColumnName("currency").HasColumnType("char(3)");
            });
        link.Property(value => value.IsPreferred).HasColumnName("is_preferred").HasDefaultValueSql("false");
        link.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").HasDefaultValueSql("1");
        link.Property(value => value.CreatedAt).HasColumnName("created_at");
        link.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        link.Ignore(value => value.IsPending);

        // CA-3: un producto del proveedor tiene un solo vínculo por tenant. Lleva el proveedor porque un mayorista eliminado e
        // invitado de nuevo es otro proveedor y su vínculo no debe chocar con el del anterior.
        link.HasIndex(value => new { value.TenantId, value.SupplierId, value.SupplierVariantId })
            .IsUnique()
            .HasDatabaseName(SupplierProductLinkIndex);
        link.HasIndex(value => new { value.TenantId, value.NewProductCode })
            .IsUnique()
            .HasFilter("variant_id IS NULL")
            .HasDatabaseName(SupplierProductNewCodeIndex);
        // A quién se le compra cada producto propio, y la limpieza al borrar el producto.
        // Con nombre en el modelo: el índice del preferido de abajo cubre las mismas propiedades y, sin nombre, EF los fundiría en uno.
        link.HasIndex(value => new { value.TenantId, value.VariantId }, "IX_supplier_products_tenant_variant")
            .HasDatabaseName("IX_supplier_products_tenant_variant");
        // Tarjeta 615, CA-2: a lo sumo un preferido por variante propia, en todo el tenant.
        link.HasIndex(value => new { value.TenantId, value.VariantId }, SupplierProductPreferredIndex)
            .IsUnique()
            .HasFilter("is_preferred")
            .HasDatabaseName(SupplierProductPreferredIndex);
        // Tarjeta 615: el índice único del vínculo de arriba no frena a los externos (dos nulos no chocan en PostgreSQL), así que
        // un externo tiene el suyo: un vínculo por proveedor y variante propia.
        link.HasIndex(value => new { value.TenantId, value.SupplierId, value.VariantId })
            .IsUnique()
            .HasFilter("supplier_variant_id IS NULL")
            .HasDatabaseName(SupplierProductExternalIndex);
    }

    private static void ConfigureCounter(ModelBuilder modelBuilder)
    {
        var counter = modelBuilder.Entity<PurchaseOrderNumberCounter>();
        counter.ToTable("order_number_counters", Schema);
        counter.HasKey(value => value.TenantId);
        counter.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        counter.Property(value => value.NextValue).HasColumnName("next_value").HasColumnType("bigint");
    }
}

/// <summary>Una fila por tenant con el siguiente consecutivo. Sólo la escribe <see cref="PurchaseOrderNumberGenerator"/> por SQL.</summary>
internal sealed class PurchaseOrderNumberCounter
{
    public Guid TenantId { get; set; }

    public long NextValue { get; set; }
}
