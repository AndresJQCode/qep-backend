using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSerialTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Spec serie §8: sólo aditiva. Dos columnas nulas sin valor por defecto ni UPDATE (serial_units no tiene filas: no había
            // fábrica), dos índices, un CHECK que toda fila de hoy cumple (serial nulo) y una FK sobre una columna nula.
            migrationBuilder.AddColumn<Guid>(
                name: "handling_unit_id",
                schema: "wms",
                table: "serial_units",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "serial",
                schema: "wms",
                table: "receipt_counts",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_serial_units_handling_unit_id",
                schema: "wms",
                table: "serial_units",
                column: "handling_unit_id");

            migrationBuilder.CreateIndex(
                name: "IX_serial_units_key",
                schema: "wms",
                table: "serial_units",
                columns: new[] { "tenant_id", "current_location_id", "variant_id", "status", "handling_unit_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_counts_serial",
                schema: "wms",
                table: "receipt_counts",
                columns: new[] { "tenant_id", "receipt_id", "variant_id", "serial" },
                filter: "serial IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_receipt_counts_serial",
                schema: "wms",
                table: "receipt_counts",
                sql: "serial IS NULL OR delta IN (1, -1)");

            migrationBuilder.AddForeignKey(
                name: "FK_serial_units_handling_unit",
                schema: "wms",
                table: "serial_units",
                column: "handling_unit_id",
                principalSchema: "wms",
                principalTable: "handling_units",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_serial_units_handling_unit",
                schema: "wms",
                table: "serial_units");

            migrationBuilder.DropIndex(
                name: "IX_serial_units_handling_unit_id",
                schema: "wms",
                table: "serial_units");

            migrationBuilder.DropIndex(
                name: "IX_serial_units_key",
                schema: "wms",
                table: "serial_units");

            migrationBuilder.DropIndex(
                name: "IX_receipt_counts_serial",
                schema: "wms",
                table: "receipt_counts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_receipt_counts_serial",
                schema: "wms",
                table: "receipt_counts");

            migrationBuilder.DropColumn(
                name: "handling_unit_id",
                schema: "wms",
                table: "serial_units");

            migrationBuilder.DropColumn(
                name: "serial",
                schema: "wms",
                table: "receipt_counts");
        }
    }
}
