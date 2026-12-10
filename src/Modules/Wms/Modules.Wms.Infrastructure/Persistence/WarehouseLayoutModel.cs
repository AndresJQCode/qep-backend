using Microsoft.EntityFrameworkCore;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// El plano de la bodega (spec 2026-12-06 §3). Mismo criterio que <see cref="HandlingUnitModel"/>: enums como texto y las FKs a bodega y
/// ubicación las crea la migración a mano. La de <c>location_id</c> es <c>SET NULL</c>: borrar una ubicación no lo frena el plano ni entra
/// en <c>LocationReferenceForeignKeys</c>.
/// </summary>
internal static class WarehouseLayoutModel
{
    private const string Schema = WmsDbContext.Schema;

    /// <summary>La clave primaria del plano (una fila por bodega): dos <c>PUT</c> con <c>version = 0</c> a la vez chocan aquí y <c>WmsUnitOfWork</c> lo
    /// traduce a 412. El nombre es el que EF le da por convención: el modelo no cambia.</summary>
    public const string LayoutPrimaryKey = "PK_warehouse_layouts";

    public const string LayoutWarehouseForeignKey = "FK_warehouse_layouts_warehouse";
    public const string ElementLayoutForeignKey = "FK_layout_elements_layout";
    public const string ElementLocationForeignKey = "FK_layout_elements_location";
    public const string ElementLocationIndex = "IX_layout_elements_location";

    public static void Configure(ModelBuilder modelBuilder)
    {
        var layout = modelBuilder.Entity<WarehouseLayout>();
        layout.ToTable("warehouse_layouts", Schema, table =>
        {
            table.HasCheckConstraint("CK_warehouse_layouts_dimensions", "width_m > 0 AND length_m > 0 AND height_m > 0");
        });
        layout.HasKey(value => value.WarehouseId);
        layout.Property(value => value.WarehouseId).HasColumnName("warehouse_id").ValueGeneratedNever();
        layout.Property(value => value.TenantId).HasColumnName("tenant_id");
        layout.Property(value => value.WidthM).HasColumnName("width_m").HasPrecision(9, 3);
        layout.Property(value => value.LengthM).HasColumnName("length_m").HasPrecision(9, 3);
        layout.Property(value => value.HeightM).HasColumnName("height_m").HasPrecision(9, 3);
        layout.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        layout.Property(value => value.CreatedAt).HasColumnName("created_at");
        layout.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        layout.HasMany(value => value.Elements)
            .WithOne()
            .HasForeignKey(element => element.WarehouseId)
            .HasConstraintName(ElementLayoutForeignKey)
            .OnDelete(DeleteBehavior.Cascade);
        layout.Navigation(value => value.Elements).UsePropertyAccessMode(PropertyAccessMode.Field);

        var element = modelBuilder.Entity<LayoutElement>();
        element.ToTable("layout_elements", Schema, table =>
        {
            table.HasCheckConstraint("CK_layout_elements_kind", "kind IN ('Rack','Zone','Dock','Station')");
            table.HasCheckConstraint("CK_layout_elements_size", "width_m > 0 AND depth_m > 0 AND height_m > 0");
            table.HasCheckConstraint("CK_layout_elements_grid", "(levels IS NULL OR levels > 0) AND (positions IS NULL OR positions > 0)");
        });
        element.HasKey(value => value.Id);
        element.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        element.Property(value => value.TenantId).HasColumnName("tenant_id");
        element.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        element.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(8);
        element.Property(value => value.LocationId).HasColumnName("location_id");
        element.Property(value => value.Name).HasColumnName("name").HasMaxLength(LayoutElement.NameMaxLength);
        element.Property(value => value.XM).HasColumnName("x_m").HasPrecision(9, 3);
        element.Property(value => value.ZM).HasColumnName("z_m").HasPrecision(9, 3);
        element.Property(value => value.WidthM).HasColumnName("width_m").HasPrecision(9, 3);
        element.Property(value => value.DepthM).HasColumnName("depth_m").HasPrecision(9, 3);
        element.Property(value => value.HeightM).HasColumnName("height_m").HasPrecision(9, 3);
        element.Property(value => value.RotationDeg).HasColumnName("rotation_deg").HasPrecision(6, 2);
        element.Property(value => value.Levels).HasColumnName("levels");
        element.Property(value => value.Positions).HasColumnName("positions");

        element.HasIndex(value => value.WarehouseId, "IX_layout_elements_warehouse");
        // Una ubicación, un elemento: el visor resuelve «a qué elemento cuelga» sin ambigüedad.
        element.HasIndex(value => value.LocationId, ElementLocationIndex).IsUnique().HasFilter("location_id IS NOT NULL");
    }
}
