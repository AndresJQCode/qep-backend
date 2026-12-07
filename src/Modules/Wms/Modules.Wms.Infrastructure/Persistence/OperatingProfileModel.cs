using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Las versiones del perfil operativo de una bodega (spec 2026-12-07 §3.2). El perfil va en <c>jsonb</c>: una versión es una foto
/// inmutable que se escribe una vez y se lee entera, y lo que nombra (equipos, turnos, zonas, membresías) no lleva FK para que siga
/// legible cuando se borra después. Mismo criterio que <see cref="EquipmentModel"/>: enums como texto y la FK a bodega la crea la
/// migración a mano (el agregado guarda <see cref="Guid"/> y la clave de <c>Warehouse</c> es un <c>WarehouseId</c>).
/// </summary>
internal static class OperatingProfileModel
{
    private const string Schema = WmsDbContext.Schema;

    public const string NumberIndex = "IX_operating_profile_versions_number";
    public const string ActiveIndex = "IX_operating_profile_versions_active";
    public const string WarehouseForeignKey = "FK_operating_profile_versions_warehouse";

    // Web: camelCase, como pide el spec. Leer tolera propiedades desconocidas (un pod más nuevo puede haber escrito más campos).
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void Configure(ModelBuilder modelBuilder)
    {
        var version = modelBuilder.Entity<OperatingProfileVersion>();
        version.ToTable("operating_profile_versions", Schema, table =>
        {
            table.HasCheckConstraint("CK_operating_profile_versions_status", "status IN ('Saved','Active','Superseded')");
            table.HasCheckConstraint("CK_operating_profile_versions_number", "number >= 1");
            table.HasCheckConstraint(
                "CK_operating_profile_versions_stamps",
                "(status = 'Saved' AND activated_at IS NULL AND activated_by IS NULL AND superseded_at IS NULL AND superseded_by IS NULL) "
                + "OR (status = 'Active' AND activated_at IS NOT NULL AND activated_by IS NOT NULL AND superseded_at IS NULL AND superseded_by IS NULL) "
                + "OR (status = 'Superseded' AND activated_at IS NOT NULL AND activated_by IS NOT NULL AND superseded_at IS NOT NULL AND superseded_by IS NOT NULL)");
            table.HasCheckConstraint("CK_operating_profile_versions_profile", "jsonb_typeof(profile) = 'object'");
            // Las dos juntas o ninguna: las filas anteriores (y las de un pod viejo durante el rollout) las dejan en NULL.
            table.HasCheckConstraint(
                "CK_operating_profile_versions_fingerprint",
                "(profile_fingerprint IS NULL AND engine_version IS NULL) "
                + "OR (profile_fingerprint ~ '^PRM-[0-9A-F]{6}$' AND engine_version <> '')");
        });
        version.HasKey(value => value.Id);
        version.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        version.Property(value => value.TenantId).HasColumnName("tenant_id");
        version.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        version.Property(value => value.Number).HasColumnName("number");
        version.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        version.Property(value => value.SchemaVersion).HasColumnName("schema_version").HasDefaultValue((short)1);
        version.Property(value => value.Profile)
            .HasColumnName("profile")
            .HasColumnType("jsonb")
            .HasConversion(
                settings => JsonSerializer.Serialize(settings, JsonOptions),
                json => JsonSerializer.Deserialize<OperatingProfileSettings>(json, JsonOptions)!,
                // El valor nunca cambia, pero EF exige un comparador para un tipo de referencia convertido: por el JSON serializado.
                new ValueComparer<OperatingProfileSettings>(
                    (left, right) => JsonSerializer.Serialize(left, JsonOptions) == JsonSerializer.Serialize(right, JsonOptions),
                    settings => JsonSerializer.Serialize(settings, JsonOptions).GetHashCode(StringComparison.Ordinal),
                    settings => JsonSerializer.Deserialize<OperatingProfileSettings>(JsonSerializer.Serialize(settings, JsonOptions), JsonOptions)!));
        version.Property(value => value.ProfileFingerprint).HasColumnName("profile_fingerprint").HasMaxLength(10);
        version.Property(value => value.EngineVersion).HasColumnName("engine_version").HasMaxLength(16);
        version.Property(value => value.CreatedBy).HasColumnName("created_by");
        version.Property(value => value.CreatedAt).HasColumnName("created_at");
        version.Property(value => value.ActivatedBy).HasColumnName("activated_by");
        version.Property(value => value.ActivatedAt).HasColumnName("activated_at");
        version.Property(value => value.SupersededBy).HasColumnName("superseded_by");
        version.Property(value => value.SupersededAt).HasColumnName("superseded_at");
        version.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();

        // Número por bodega (sirve también la lista ordenada) y, como mucho, una activa por bodega: la garantiza la base.
        version.HasIndex(value => new { value.TenantId, value.WarehouseId, value.Number }, NumberIndex).IsUnique();
        version.HasIndex(value => new { value.TenantId, value.WarehouseId }, ActiveIndex)
            .IsUnique()
            .HasFilter("status = 'Active'");
    }
}
