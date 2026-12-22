using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Purchases.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Tarjeta 615: los proveedores de un producto. <c>purchases.supplier_products</c> admite proveedores externos
    /// (<c>supplier_variant_id</c> y <c>supplier_code</c> pasan a nulables), guarda el costo (<c>unit_cost</c> y <c>currency</c>), la
    /// preferencia (<c>is_preferred</c>, a lo sumo una por variante propia) y una versión. <b>El <c>Up</c> agrega columnas y relaja dos a nulables:</b> no
    /// borra ni convierte ninguna fila, y el único <c>UPDATE</c> escribe una columna que nace en esta misma migración. El <c>Down</c>
    /// borra las filas externas antes de volver a <c>NOT NULL</c>, y sólo corre en un rollback manual.
    /// <para>No es aditiva para un pod viejo: relajar <c>supplier_variant_id</c> y <c>supplier_code</c> hace que, con un pod viejo que
    /// lea filas externas en <c>link-candidates</c>, la lectura dé 500. Si la 611 sale antes que la 615, la 615 va con corte; si llegan
    /// juntas a <c>main</c>, no aplica.</para>
    /// </summary>
    public partial class AddProductSuppliers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "supplier_variant_id",
                schema: "purchases",
                table: "supplier_products",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<string>(
                name: "supplier_code",
                schema: "purchases",
                table: "supplier_products",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64);

            migrationBuilder.AddColumn<string>(
                name: "currency",
                schema: "purchases",
                table: "supplier_products",
                type: "char(3)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_preferred",
                schema: "purchases",
                table: "supplier_products",
                type: "boolean",
                nullable: false,
                defaultValueSql: "false");

            migrationBuilder.AddColumn<decimal>(
                name: "unit_cost",
                schema: "purchases",
                table: "supplier_products",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "version",
                schema: "purchases",
                table: "supplier_products",
                type: "bigint",
                nullable: false,
                defaultValueSql: "1");

            // Siembra (CA-2): el vínculo más antiguo (created_at, id) de cada variante propia queda como preferido. Un pendiente no tiene
            // variante y nunca lo es. No pisa ningún valor guardado: la columna nace arriba, en false, y es lo único que se escribe.
            // Va antes del índice único parcial, que con un solo marcado por variante no puede chocar.
            migrationBuilder.Sql(
                """
                UPDATE purchases.supplier_products link
                SET is_preferred = true
                FROM (
                    SELECT DISTINCT ON (tenant_id, variant_id) id
                    FROM purchases.supplier_products
                    WHERE variant_id IS NOT NULL
                    ORDER BY tenant_id, variant_id, created_at, id
                ) oldest
                WHERE link.id = oldest.id;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_supplier_products_tenant_preferred",
                schema: "purchases",
                table: "supplier_products",
                columns: new[] { "tenant_id", "variant_id" },
                unique: true,
                filter: "is_preferred");

            migrationBuilder.CreateIndex(
                name: "IX_supplier_products_tenant_supplier_own_variant",
                schema: "purchases",
                table: "supplier_products",
                columns: new[] { "tenant_id", "supplier_id", "variant_id" },
                unique: true,
                filter: "supplier_variant_id IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_supplier_products_cost",
                schema: "purchases",
                table: "supplier_products",
                sql: "(unit_cost IS NULL) = (currency IS NULL) AND (unit_cost IS NULL OR unit_cost > 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_supplier_products_external",
                schema: "purchases",
                table: "supplier_products",
                sql: "supplier_variant_id IS NOT NULL OR variant_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_supplier_products_preferred",
                schema: "purchases",
                table: "supplier_products",
                sql: "NOT is_preferred OR variant_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_supplier_products_tenant_preferred",
                schema: "purchases",
                table: "supplier_products");

            migrationBuilder.DropIndex(
                name: "IX_supplier_products_tenant_supplier_own_variant",
                schema: "purchases",
                table: "supplier_products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_supplier_products_cost",
                schema: "purchases",
                table: "supplier_products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_supplier_products_external",
                schema: "purchases",
                table: "supplier_products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_supplier_products_preferred",
                schema: "purchases",
                table: "supplier_products");

            // Un externo no tiene variante del proveedor y la columna vuelve a NOT NULL: sin esta línea el Down fallaría con filas
            // externas. Sólo corre en un rollback manual, nunca en un despliegue.
            migrationBuilder.Sql("DELETE FROM purchases.supplier_products WHERE supplier_variant_id IS NULL;");

            migrationBuilder.DropColumn(
                name: "currency",
                schema: "purchases",
                table: "supplier_products");

            migrationBuilder.DropColumn(
                name: "is_preferred",
                schema: "purchases",
                table: "supplier_products");

            migrationBuilder.DropColumn(
                name: "unit_cost",
                schema: "purchases",
                table: "supplier_products");

            migrationBuilder.DropColumn(
                name: "version",
                schema: "purchases",
                table: "supplier_products");

            migrationBuilder.AlterColumn<Guid>(
                name: "supplier_variant_id",
                schema: "purchases",
                table: "supplier_products",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "supplier_code",
                schema: "purchases",
                table: "supplier_products",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64,
                oldNullable: true);
        }
    }
}
