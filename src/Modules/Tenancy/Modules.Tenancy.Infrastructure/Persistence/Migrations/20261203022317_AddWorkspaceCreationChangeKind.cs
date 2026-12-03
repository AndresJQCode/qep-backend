using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Tenancy.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkspaceCreationChangeKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Aditiva (spec 2026-12-02 § 5): el CHECK acepta todo lo que escribe el código viejo. Lo que el código viejo no puede es
            // leer una fila del kind nuevo, así que el interruptor no se mueve hasta terminar el rollout.
            migrationBuilder.DropCheckConstraint(
                name: "CK_tenant_changes_kind",
                schema: "tenancy",
                table: "tenant_changes");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tenant_changes_kind",
                schema: "tenancy",
                table: "tenant_changes",
                sql: "kind IN ('module','tenant_status','provider','workspaces')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Antes que el CHECK de abajo: el de antes rechaza estas filas.
            migrationBuilder.Sql("DELETE FROM tenancy.tenant_changes WHERE kind = 'workspaces';");

            migrationBuilder.DropCheckConstraint(
                name: "CK_tenant_changes_kind",
                schema: "tenancy",
                table: "tenant_changes");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tenant_changes_kind",
                schema: "tenancy",
                table: "tenant_changes",
                sql: "kind IN ('module','tenant_status','provider')");
        }
    }
}
