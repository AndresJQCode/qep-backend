using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Tenancy.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInvoicingModuleKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_tenant_modules_module_key",
                schema: "tenancy",
                table: "tenant_modules");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tenant_modules_module_key",
                schema: "tenancy",
                table: "tenant_modules",
                sql: "module_key IN ('catalog','customers','companies','quotations','orders','reporting','pos','messaging','pipeline','shopify','automations','suppliers','billing','developer','loans','store','ai','copilot','support','purchases','wholesale','siigo','hr','payroll','scheduling','wms','projects','coordinadora','invoicing')");

            // Spec 2026-12-15: todo tenant que ya tiene siigo recibe invoicing con el mismo estado. Sólo agrega filas: ON CONFLICT
            // hace que correrla otra vez no duplique ni pise nada.
            migrationBuilder.Sql("""
                INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source, status, status_changed_at, hidden_in_menu)
                SELECT tenant_id, 'invoicing', now(), 'backfill', status, now(), hidden_in_menu
                FROM tenancy.tenant_modules
                WHERE module_key = 'siigo'
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // El Down sí puede borrar (sólo corre en un rollback manual): sin las filas invoicing el CHECK de abajo se puede rehacer.
            migrationBuilder.Sql("DELETE FROM tenancy.tenant_modules WHERE module_key = 'invoicing';");

            migrationBuilder.DropCheckConstraint(
                name: "CK_tenant_modules_module_key",
                schema: "tenancy",
                table: "tenant_modules");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tenant_modules_module_key",
                schema: "tenancy",
                table: "tenant_modules",
                sql: "module_key IN ('catalog','customers','companies','quotations','orders','reporting','pos','messaging','pipeline','shopify','automations','suppliers','billing','developer','loans','store','ai','copilot','support','purchases','wholesale','siigo','hr','payroll','scheduling','wms','projects','coordinadora')");
        }
    }
}
