using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Tenancy.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInvoicingModuleKey : Migration
    {
        /// <summary>
        /// Las mismas guardas de <c>MoveInvoicesFromSiigo</c> (Invoicing), adelantadas. Tenancy migra primero: si una factura o una tanda
        /// quedó a medias, el despliegue aborta aquí sin haber cambiado nada y la versión anterior vuelve a subir sin rollback. Más tarde
        /// ya existirían las filas <c>invoicing</c>, que esa versión no sabe leer. Sólo lee; sin las tablas de Siigo no hace nada, y sin
        /// <c>unanswered_at</c> tampoco mira las facturas (esa columna la crea y la rellena Siigo, que migra después).
        /// </summary>
        private const string UnfinishedInvoicingGuardSql = """
            DO $$
            DECLARE
                open_items bigint;
                unrecorded bigint;
            BEGIN
                IF to_regclass('siigo.invoice_batch_items') IS NOT NULL THEN
                    SELECT count(*) INTO open_items FROM siigo.invoice_batch_items WHERE status IN ('Pending', 'Sending');
                    IF open_items > 0 THEN
                        RAISE EXCEPTION 'Hay % pedidos de tandas de facturación sin terminar (Pending o Sending). No se cambió nada: vuelve a subir la versión anterior para que terminen.', open_items;
                    END IF;
                END IF;

                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'siigo' AND table_name = 'invoices' AND column_name = 'unanswered_at') THEN
                    SELECT count(*) INTO unrecorded FROM siigo.invoices
                    WHERE status = 'Pending'
                      AND unanswered_at IS NULL
                      AND error_code IN ('siigo.invoice.timeout', 'siigo.invoice.network', 'siigo.invoice.rate_limited', 'siigo.invoice.siigo_service');
                    IF unrecorded > 0 THEN
                        RAISE EXCEPTION 'Hay % facturas Pending de un envío sin registrar. No se cambió nada: vuelve a subir la versión anterior y revísalas.', unrecorded;
                    END IF;
                END IF;
            END
            $$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Va primero: si aborta, no se cambió nada.
            migrationBuilder.Sql(UnfinishedInvoicingGuardSql);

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
