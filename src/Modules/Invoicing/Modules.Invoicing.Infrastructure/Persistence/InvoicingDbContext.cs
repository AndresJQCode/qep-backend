using Microsoft.EntityFrameworkCore;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Infrastructure.Persistence;

public sealed class InvoicingDbContext(DbContextOptions<InvoicingDbContext> options)
    : DbContext(options)
{
    public const string Schema = "invoicing";

    /// <summary>La conexión sólo la usa una empresa del tenant (spec 2026-12-15 §2): el índice que cierra la carrera de dos empresas
    /// que piden la misma. <c>InvoicingUnitOfWork</c> lo traduce a 409 <c>connection_taken</c> por su nombre.</summary>
    public const string TenantConnectionIndex = "IX_company_providers_tenant_connection";

    /// <summary>La llave de la fila: dos peticiones que crean la asignación de la misma empresa a la vez chocan aquí y la perdedora
    /// recibe 412, como si hubiera mandado una versión vieja.</summary>
    public const string PrimaryKeyName = "PK_company_providers";

    public DbSet<CompanyInvoicingProvider> CompanyProviders => Set<CompanyInvoicingProvider>();

    // Proyección de escritura de audit.entries (ExcludeFromMigrations): el módulo Audit es dueño de la tabla.
    internal DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false);
        ConfigureCompanyProvider(modelBuilder);
    }

    // La empresa es una referencia blanda: otro esquema, sin FK. El borrado de una empresa lo frena CompanyUsageChecker (la fila con
    // conexión cuenta como uso) y el candado de referencias de la empresa serializa la carrera con quien la asigna.
    private static void ConfigureCompanyProvider(ModelBuilder modelBuilder)
    {
        var entity = modelBuilder.Entity<CompanyInvoicingProvider>();
        entity.ToTable("company_providers", Schema, table =>
            table.HasCheckConstraint("CK_company_providers_pair", "(provider_key IS NULL) = (connection_id IS NULL)"));
        entity.HasKey(value => new { value.TenantId, value.CompanyId }).HasName(PrimaryKeyName);
        entity.Property(value => value.TenantId).HasColumnName("tenant_id");
        entity.Property(value => value.CompanyId).HasColumnName("company_id");
        entity.Property(value => value.ProviderKey)
            .HasColumnName("provider_key")
            .HasMaxLength(CompanyInvoicingProvider.ProviderKeyMaxLength);
        entity.Property(value => value.ConnectionId).HasColumnName("connection_id");
        entity.Property(value => value.Version)
            .HasColumnName("version")
            .HasColumnType("bigint")
            .IsConcurrencyToken();
        entity.Property(value => value.CreatedAt).HasColumnName("created_at");
        entity.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        entity.Ignore(value => value.Invoices);
        // Postgres trata los NULL como distintos en un índice único: las filas sin proveedor no chocan entre sí.
        entity.HasIndex(value => new { value.TenantId, value.ConnectionId })
            .IsUnique()
            .HasDatabaseName(TenantConnectionIndex);
    }
}
