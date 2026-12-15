using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

public sealed class ProjectsDbContext(DbContextOptions<ProjectsDbContext> options)
    : DbContext(options)
{
    public const string Schema = "projects";

    /// <summary>La llave del índice único del nombre de un tipo de servicio: <c>lower(name)</c>, calculada por la base.</summary>
    internal const string ServiceTypeNormalizedName = "NormalizedName";

    internal const string ServiceTypeNameIndex = "IX_service_types_tenant_normalized_name";

    internal const string ServiceTypeDefaultIndex = "IX_service_types_tenant_default";

    public DbSet<ProjectRole> Roles => Set<ProjectRole>();

    public DbSet<ServiceType> ServiceTypes => Set<ServiceType>();

    public DbSet<ScopeTemplate> ScopeTemplates => Set<ScopeTemplate>();

    // Proyección de escritura de audit.entries (ExcludeFromMigrations): el módulo Audit es dueño de la tabla.
    internal DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false);
        ConfigureRole(modelBuilder);
        ConfigureServiceType(modelBuilder);
        ConfigureScopeTemplate(modelBuilder);
    }

    // Sin índice único sobre el nombre: el PUT reemplaza la lista entera, y intercambiar dos nombres en un guardado chocaría a mitad
    // del UPDATE fila por fila con un índice no diferible y saldría un name_taken falso. La unicidad la garantiza
    // ProjectRoleCatalog.Replace sobre la lista completa. El CHECK repite lo que el dominio ya valida, para que la base no dependa de
    // quien escribe.
    private static void ConfigureRole(ModelBuilder modelBuilder)
    {
        var role = modelBuilder.Entity<ProjectRole>();
        role.ToTable("roles", Schema, table =>
            table.HasCheckConstraint("CK_roles_hourly_rate", "hourly_rate >= 0"));
        role.HasKey(value => value.Id);
        role.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        role.Property(value => value.TenantId).HasColumnName("tenant_id");
        role.Property(value => value.Name).HasColumnName("name").HasMaxLength(ProjectRole.NameMaxLength);
        role.Property(value => value.HourlyRate).HasColumnName("hourly_rate").HasPrecision(14, 2);
        role.Property(value => value.IsArchived).HasColumnName("is_archived");
        role.Property(value => value.Position).HasColumnName("position");
        role.Property(value => value.CreatedAt).HasColumnName("created_at");
        role.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        role.HasIndex(value => new { value.TenantId, value.Position }).HasDatabaseName("IX_roles_tenant_position");
    }

    // Sin FK a catalog (otro esquema): la variante es una referencia blanda y el tipo guarda su foto para pintarse si desaparece. El
    // nombre es único entre activos y archivados (índice sobre lower(name), como las listas de precios de Catalog) y a lo sumo un tipo
    // por tenant es el de por defecto (índice único parcial).
    private static void ConfigureServiceType(ModelBuilder modelBuilder)
    {
        var type = modelBuilder.Entity<ServiceType>();
        type.ToTable("service_types", Schema);
        type.HasKey(value => value.Id);
        type.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        type.Property(value => value.TenantId).HasColumnName("tenant_id");
        type.Property(value => value.Name).HasColumnName("name").HasMaxLength(ServiceType.NameMaxLength);
        type.Property<string>(ServiceTypeNormalizedName)
            .HasColumnName("normalized_name")
            .HasMaxLength(ServiceType.NameMaxLength)
            .HasComputedColumnSql("lower(name)", stored: true);
        type.OwnsOne(value => value.Variant, variant =>
        {
            variant.Property(value => value.VariantId).HasColumnName("variant_id");
            variant.Property(value => value.ProductId).HasColumnName("product_id");
            variant.Property(value => value.Name).HasColumnName("variant_name").HasMaxLength(ServiceVariantSnapshot.NameMaxLength);
            variant.Property(value => value.Code).HasColumnName("variant_code").HasMaxLength(ServiceVariantSnapshot.CodeMaxLength);
        });
        type.Navigation(value => value.Variant).IsRequired();
        type.Property(value => value.IsDefault).HasColumnName("is_default");
        type.Property(value => value.IsArchived).HasColumnName("is_archived");
        type.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        type.Property(value => value.CreatedAt).HasColumnName("created_at");
        type.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        type.HasIndex(nameof(ServiceType.TenantId), ServiceTypeNormalizedName).IsUnique().HasDatabaseName(ServiceTypeNameIndex);
        type.HasIndex(value => value.TenantId).IsUnique().HasDatabaseName(ServiceTypeDefaultIndex).HasFilter("is_default");
    }

    // El contenido es jsonb y no tablas: es una foto que viaja y se reemplaza entera y nunca se consulta por campo (calco de ConfigureProject
    // de QuotationsDbContext). Es un record con listas, así que el comparador también va por el JSON.
    private static void ConfigureScopeTemplate(ModelBuilder modelBuilder)
    {
        var json = ScopeTemplateContent.JsonOptions;
        var template = modelBuilder.Entity<ScopeTemplate>();
        template.ToTable("scope_templates", Schema);
        template.HasKey(value => value.Id);
        template.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        template.Property(value => value.TenantId).HasColumnName("tenant_id");
        template.Property(value => value.Name).HasColumnName("name").HasMaxLength(ScopeTemplateLimits.NameMaxLength);
        template.Property(value => value.Content)
            .HasColumnName("content")
            .HasColumnType("jsonb")
            .HasConversion(
                new ValueConverter<ScopeTemplateContent, string>(
                    value => JsonSerializer.Serialize(value, json),
                    text => JsonSerializer.Deserialize<ScopeTemplateContent>(text, json)!),
                new ValueComparer<ScopeTemplateContent>(
                    (left, right) => JsonSerializer.Serialize(left, json) == JsonSerializer.Serialize(right, json),
                    value => JsonSerializer.Serialize(value, json).GetHashCode(StringComparison.Ordinal),
                    value => JsonSerializer.Deserialize<ScopeTemplateContent>(JsonSerializer.Serialize(value, json), json)!));
        template.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        template.Property(value => value.CreatedAt).HasColumnName("created_at");
        template.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        template.HasIndex(value => value.TenantId).HasDatabaseName("IX_scope_templates_tenant");
    }
}
