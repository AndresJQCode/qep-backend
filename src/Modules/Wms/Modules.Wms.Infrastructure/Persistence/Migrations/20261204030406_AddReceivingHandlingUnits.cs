using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReceivingHandlingUnits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Spec T3b §8: sólo aditiva. Quitar y volver a poner CK_handling_units_kind lo amplía a ('Box','Pallet'): ninguna fila deja de
            // cumplirlo y no toca datos. Las dos columnas nuevas son nulas, sin valor por defecto ni UPDATE.
            migrationBuilder.DropCheckConstraint(
                name: "CK_handling_units_kind",
                schema: "wms",
                table: "handling_units");

            migrationBuilder.AddColumn<Guid>(
                name: "handling_unit_id",
                schema: "wms",
                table: "receipt_counts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "handling_unit_id",
                schema: "wms",
                table: "incidents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipt_counts_handling_unit_id",
                schema: "wms",
                table: "receipt_counts",
                column: "handling_unit_id");

            migrationBuilder.CreateIndex(
                name: "IX_incidents_handling_unit_id",
                schema: "wms",
                table: "incidents",
                column: "handling_unit_id");

            migrationBuilder.AddCheckConstraint(
                name: "CK_handling_units_kind",
                schema: "wms",
                table: "handling_units",
                sql: "kind IN ('Box','Pallet')");

            migrationBuilder.AddForeignKey(
                name: "FK_incidents_handling_unit",
                schema: "wms",
                table: "incidents",
                column: "handling_unit_id",
                principalSchema: "wms",
                principalTable: "handling_units",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_receipt_counts_handling_unit",
                schema: "wms",
                table: "receipt_counts",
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
                name: "FK_incidents_handling_unit",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropForeignKey(
                name: "FK_receipt_counts_handling_unit",
                schema: "wms",
                table: "receipt_counts");

            migrationBuilder.DropIndex(
                name: "IX_receipt_counts_handling_unit_id",
                schema: "wms",
                table: "receipt_counts");

            migrationBuilder.DropIndex(
                name: "IX_incidents_handling_unit_id",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropColumn(
                name: "handling_unit_id",
                schema: "wms",
                table: "receipt_counts");

            migrationBuilder.DropColumn(
                name: "handling_unit_id",
                schema: "wms",
                table: "incidents");

            // Spec T3b §8 (precedente: el Down condicional de T7): el CHECK vuelve a ('Box') sólo si ninguna placa es un palet; si alguna lo
            // es, se queda ancho para no dejar filas que no lo cumplan.
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM wms.handling_units WHERE kind = 'Pallet') THEN
                        ALTER TABLE wms.handling_units DROP CONSTRAINT "CK_handling_units_kind";
                        ALTER TABLE wms.handling_units ADD CONSTRAINT "CK_handling_units_kind" CHECK (kind IN ('Box'));
                    END IF;
                END $$;
                """);
        }
    }
}
