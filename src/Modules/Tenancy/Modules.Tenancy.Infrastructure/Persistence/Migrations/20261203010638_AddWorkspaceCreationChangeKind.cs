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
            // Aditiva (spec 2026-12-02 § 5): el CHECK y la columna aceptan todo lo que escribe el código viejo. De 16 a 32 porque
            // «workspace_creation» mide 18; agrandar un varchar no reescribe la tabla. Lo que el código viejo no puede es leer una
            // fila del kind nuevo, así que el interruptor no se mueve hasta terminar el rollout.
            migrationBuilder.DropCheckConstraint(
                name: "CK_tenant_changes_kind",
                schema: "tenancy",
                table: "tenant_changes");

            migrationBuilder.AlterColumn<string>(
                name: "kind",
                schema: "tenancy",
                table: "tenant_changes",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            migrationBuilder.AddCheckConstraint(
                name: "CK_tenant_changes_kind",
                schema: "tenancy",
                table: "tenant_changes",
                sql: "kind IN ('module','tenant_status','provider','workspace_creation')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Antes que nada: ni caben en la columna de 16 ni pasan el CHECK de antes.
            migrationBuilder.Sql("DELETE FROM tenancy.tenant_changes WHERE kind = 'workspace_creation';");

            migrationBuilder.DropCheckConstraint(
                name: "CK_tenant_changes_kind",
                schema: "tenancy",
                table: "tenant_changes");

            migrationBuilder.AlterColumn<string>(
                name: "kind",
                schema: "tenancy",
                table: "tenant_changes",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32);

            migrationBuilder.AddCheckConstraint(
                name: "CK_tenant_changes_kind",
                schema: "tenancy",
                table: "tenant_changes",
                sql: "kind IN ('module','tenant_status','provider')");
        }
    }
}
