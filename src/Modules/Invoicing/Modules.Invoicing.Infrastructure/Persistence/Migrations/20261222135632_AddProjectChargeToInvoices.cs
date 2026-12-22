using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Invoicing.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-22 (facturas de cobros de proyecto): una factura nace de un pedido o de un Cobro de proyecto. <b>Aditiva</b>: el código
    /// anterior siempre escribe <c>order_id</c> y no nombra la columna nueva, así que cumple <c>CK_invoices_source</c>. El código que
    /// escriba la primera factura de un cobro necesita esta versión desplegada en todos los pods: el anterior no sabe leer un
    /// <c>order_id</c> nulo. El <c>Down</c> se frena si hay facturas de cobros: <c>order_id</c> no tiene con qué llenarse.
    /// </summary>
    public partial class AddProjectChargeToInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "order_id",
                schema: "invoicing",
                table: "invoices",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "project_charge_id",
                schema: "invoicing",
                table: "invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_invoices_tenant_project_charge",
                schema: "invoicing",
                table: "invoices",
                columns: new[] { "tenant_id", "project_charge_id" },
                unique: true,
                filter: "project_charge_id IS NOT NULL AND status NOT IN ('Rejected', 'Failed', 'Annulled')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_invoices_source",
                schema: "invoicing",
                table: "invoices",
                sql: "(order_id IS NULL) <> (project_charge_id IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Antes de tocar nada: volver order_id a NOT NULL exigiría inventarle un pedido a un documento legal.
            migrationBuilder.Sql(
                """
                DO $$
                DECLARE
                    charge_invoices bigint;
                BEGIN
                    SELECT count(*) INTO charge_invoices FROM invoicing.invoices WHERE project_charge_id IS NOT NULL;
                    IF charge_invoices > 0 THEN
                        RAISE EXCEPTION 'Hay % facturas de cobros de proyecto: el rollback no tiene pedido que ponerles. Resuélvelo a mano antes de revertir.', charge_invoices;
                    END IF;
                END
                $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_invoices_source",
                schema: "invoicing",
                table: "invoices");

            migrationBuilder.DropIndex(
                name: "IX_invoices_tenant_project_charge",
                schema: "invoicing",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "project_charge_id",
                schema: "invoicing",
                table: "invoices");

            migrationBuilder.AlterColumn<Guid>(
                name: "order_id",
                schema: "invoicing",
                table: "invoices",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
