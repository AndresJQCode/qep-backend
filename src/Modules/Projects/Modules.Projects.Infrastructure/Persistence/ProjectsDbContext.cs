using Microsoft.EntityFrameworkCore;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

public sealed class ProjectsDbContext(DbContextOptions<ProjectsDbContext> options)
    : DbContext(options)
{
    public const string Schema = "projects";

    public DbSet<ProjectRole> Roles => Set<ProjectRole>();

    // Proyección de escritura de audit.entries (ExcludeFromMigrations): el módulo Audit es dueño de la tabla.
    internal DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false);
        ConfigureRole(modelBuilder);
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
}
