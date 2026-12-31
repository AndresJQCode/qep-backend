using Microsoft.EntityFrameworkCore;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Las etiquetas RFID (spec 967). <c>variant_id</c> es una referencia blanda a Catalog, sin FK, como <c>identifiers.target_id</c>.
/// <c>assigned_by</c> entra en <see cref="WmsUserReferenceProbe"/>.
/// </summary>
internal static class RfidTagModel
{
    public const string TenantEpcIndex = "IX_rfid_tags_tenant_epc";
    public const string EpcCheck = "CK_rfid_tags_epc";

    public static void Configure(ModelBuilder modelBuilder)
    {
        var tag = modelBuilder.Entity<RfidTag>();
        tag.ToTable("rfid_tags", WmsDbContext.Schema, table =>
            // Repite lo que valida RfidEpc, como los demás CHECK del módulo.
            table.HasCheckConstraint(EpcCheck, "epc ~ '^([0-9A-F]{4}){1,31}$'"));
        tag.HasKey(value => value.Id);
        tag.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        tag.Property(value => value.TenantId).HasColumnName("tenant_id");
        tag.Property(value => value.Epc).HasColumnName("epc").HasMaxLength(RfidEpc.MaxLength);
        tag.Property(value => value.VariantId).HasColumnName("variant_id");
        tag.Property(value => value.AssignedBy).HasColumnName("assigned_by");
        tag.Property(value => value.AssignedAt).HasColumnName("assigned_at");

        tag.HasIndex(value => new { value.TenantId, value.Epc }).IsUnique().HasDatabaseName(TenantEpcIndex);
        // «¿La variante tiene alguna etiqueta RFID?» (conteo por RFID): sin él recorrería todas las de la empresa.
        tag.HasIndex(value => new { value.TenantId, value.VariantId }, "IX_rfid_tags_tenant_variant");
    }
}
