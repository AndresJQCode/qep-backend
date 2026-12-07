using Microsoft.EntityFrameworkCore;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Los tipos de equipo, las marcas de siembra y los equipos de picking (spec 2026-12-07 §3.3 y §4). Mismo criterio que
/// <see cref="WarehouseLayoutModel"/>: enums como texto y la FK a bodega la crea la migración a mano (el agregado guarda
/// <see cref="Guid"/> y la clave de <c>Warehouse</c> es un <c>WarehouseId</c>). El índice único por <c>lower(name)</c> de los tipos
/// tampoco lo conoce el snapshot.
/// </summary>
internal static class EquipmentModel
{
    private const string Schema = WmsDbContext.Schema;

    public const string TypeNameIndex = "IX_equipment_types_name";
    public const string CodeIndex = "IX_equipment_warehouse_code";
    public const string TypeForeignKey = "FK_equipment_type";
    public const string WarehouseForeignKey = "FK_equipment_warehouse";

    public static void Configure(ModelBuilder modelBuilder)
    {
        var type = modelBuilder.Entity<EquipmentType>();
        type.ToTable("equipment_types", Schema);
        type.HasKey(value => value.Id);
        type.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        type.Property(value => value.TenantId).HasColumnName("tenant_id");
        type.Property(value => value.Name).HasColumnName("name").HasMaxLength(EquipmentType.NameMaxLength);
        type.Property(value => value.IsSeed).HasColumnName("is_seed").HasDefaultValue(false);
        type.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        type.Property(value => value.CreatedAt).HasColumnName("created_at");
        type.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        type.HasIndex(value => value.TenantId, "IX_equipment_types_tenant");

        // La marca de siembra: una fila por tenant, escrita sólo por EquipmentTypeSeeds con SQL crudo (no hay DbSet).
        var seed = modelBuilder.Entity<EquipmentTypeSeedMark>();
        seed.ToTable("equipment_type_seeds", Schema);
        seed.HasKey(value => value.TenantId);
        seed.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        seed.Property(value => value.SeededAt).HasColumnName("seeded_at");

        var equipment = modelBuilder.Entity<Equipment>();
        equipment.ToTable("equipment", Schema, table =>
        {
            table.HasCheckConstraint("CK_equipment_quantity", "quantity >= 1");
            table.HasCheckConstraint(
                "CK_equipment_capacity", "(max_weight_kg IS NULL OR max_weight_kg > 0) AND (max_volume_l IS NULL OR max_volume_l > 0)");
            table.HasCheckConstraint(
                "CK_equipment_size",
                "(length_cm IS NULL OR length_cm > 0) AND (width_cm IS NULL OR width_cm > 0) AND (height_cm IS NULL OR height_cm > 0)");
            table.HasCheckConstraint("CK_equipment_compartments", "compartments IS NULL OR compartments >= 1");
            table.HasCheckConstraint("CK_equipment_status", "status IN ('Active','Maintenance','Retired')");
            table.HasCheckConstraint(
                "CK_equipment_restrictions",
                "restrictions <@ ARRAY['NoRackAisles','RequiresCertifiedOperator','FloorLevelOnly','NoFragile']::text[]");
            table.HasCheckConstraint(
                "CK_equipment_picking_modes", "picking_modes <@ ARRAY['SingleOrder','BatchSortAfter','BatchSortOnCart']::text[]");
            table.HasCheckConstraint(
                "CK_equipment_base_position",
                "(base_x_m IS NULL AND base_z_m IS NULL AND base_rotation_deg IS NULL) OR "
                + "(base_x_m IS NOT NULL AND base_z_m IS NOT NULL AND base_rotation_deg IS NOT NULL "
                + "AND base_x_m >= 0 AND base_z_m >= 0 AND base_rotation_deg >= 0 AND base_rotation_deg < 360)");
        });
        equipment.HasKey(value => value.Id);
        equipment.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        equipment.Property(value => value.TenantId).HasColumnName("tenant_id");
        equipment.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        equipment.Property(value => value.TypeId).HasColumnName("type_id");
        equipment.Property(value => value.Code).HasColumnName("code").HasMaxLength(Equipment.CodeMaxLength);
        equipment.Property(value => value.Name).HasColumnName("name").HasMaxLength(Equipment.NameMaxLength);
        equipment.Property(value => value.Quantity).HasColumnName("quantity");
        equipment.Property(value => value.MaxWeightKg).HasColumnName("max_weight_kg").HasPrecision(12, 3);
        equipment.Property(value => value.MaxVolumeL).HasColumnName("max_volume_l").HasPrecision(12, 3);
        equipment.Property(value => value.LengthCm).HasColumnName("length_cm").HasPrecision(9, 2);
        equipment.Property(value => value.WidthCm).HasColumnName("width_cm").HasPrecision(9, 2);
        equipment.Property(value => value.HeightCm).HasColumnName("height_cm").HasPrecision(9, 2);
        equipment.Property(value => value.Compartments).HasColumnName("compartments");
        // Restricciones y modalidades: un puñado de textos sin identidad que se reemplaza entero con la ficha (como las clases de
        // almacenamiento de Location). Las propiedades públicas son la vista tipada de esos campos.
        equipment.PrimitiveCollection<List<string>>("_restrictions")
            .HasColumnName("restrictions")
            .HasColumnType("text[]")
            .IsRequired()
            .HasDefaultValueSql("'{}'");
        equipment.PrimitiveCollection<List<string>>("_pickingModes")
            .HasColumnName("picking_modes")
            .HasColumnType("text[]")
            .IsRequired()
            .HasDefaultValueSql("'{}'");
        equipment.Ignore(value => value.Restrictions);
        equipment.Ignore(value => value.PickingModes);
        equipment.Ignore(value => value.BasePosition);
        equipment.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        equipment.Property(value => value.BaseXM).HasColumnName("base_x_m").HasPrecision(9, 3);
        equipment.Property(value => value.BaseZM).HasColumnName("base_z_m").HasPrecision(9, 3);
        equipment.Property(value => value.BaseRotationDeg).HasColumnName("base_rotation_deg").HasPrecision(6, 2);
        equipment.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        equipment.Property(value => value.CreatedAt).HasColumnName("created_at");
        equipment.Property(value => value.UpdatedAt).HasColumnName("updated_at");

        // Único por bodega y sin distinguir mayúsculas: el código ya se guarda en mayúsculas (S-10).
        equipment.HasIndex(value => new { value.WarehouseId, value.Code }, CodeIndex).IsUnique();
        equipment.HasIndex(value => value.TypeId, "IX_equipment_type");
        // RESTRICT: un tipo con equipos no se borra (422 in_use). Sólo mira el id, no el tenant: el handler filtra el tipo ajeno.
        equipment.HasOne<EquipmentType>()
            .WithMany()
            .HasForeignKey(value => value.TypeId)
            .HasConstraintName(TypeForeignKey)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>La fila de <c>wms.equipment_type_seeds</c>: el tenant ya recibió sus seis tipos de nacimiento (spec 2026-12-07 §4.3).</summary>
internal sealed class EquipmentTypeSeedMark
{
    public Guid TenantId { get; set; }

    public DateTimeOffset SeededAt { get; set; }
}
