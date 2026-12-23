using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Purchases.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Tarjeta 611: crea <c>purchases.supplier_products</c> (a qué producto propio corresponde cada producto de un proveedor) y
    /// siembra los vínculos sin duda. <b>El <c>Up</c> sólo crea e inserta:</b> no borra ni actualiza ninguna fila. El <c>Down</c> borra
    /// la tabla, que sólo corre en un rollback manual.
    /// </summary>
    public partial class AddSupplierProducts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "supplier_products",
                schema: "purchases",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    variant_id = table.Column<Guid>(type: "uuid", nullable: true),
                    new_product_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    new_product_code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_supplier_products", x => x.id);
                    table.CheckConstraint("CK_supplier_products_target", "(variant_id IS NOT NULL AND new_product_name IS NULL AND new_product_code IS NULL) OR (variant_id IS NULL AND new_product_name IS NOT NULL AND new_product_code IS NOT NULL)");
                });

            migrationBuilder.CreateIndex(
                name: "IX_supplier_products_tenant_new_code",
                schema: "purchases",
                table: "supplier_products",
                columns: new[] { "tenant_id", "new_product_code" },
                unique: true,
                filter: "variant_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_supplier_products_tenant_supplier_variant",
                schema: "purchases",
                table: "supplier_products",
                columns: new[] { "tenant_id", "supplier_id", "supplier_variant_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_supplier_products_tenant_variant",
                schema: "purchases",
                table: "supplier_products",
                columns: new[] { "tenant_id", "variant_id" });

            // Siembra los vínculos sin duda (spec 2026-12-22 §2.8): la variante propia que creó una compra (alguna línea con
            // created_in_catalog), que viene de un solo proveedor y de una sola variante suya, y cuya variante del proveedor no
            // apunta a otra propia. Sólo inserta. Lee catalog.product_variants por nombre (Catalog migra antes en Program.cs):
            // sin ese esquema no siembra nada. ON CONFLICT cubre un POST de vínculo durante el despliegue.
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF to_regclass('catalog.product_variants') IS NOT NULL THEN
                        WITH bought AS (
                            SELECT o.tenant_id, o.supplier_id, l.supplier_variant_id, l.variant_id, l.code, l.created_in_catalog,
                                   o.created_at, o.id AS order_id, l.ordinal
                            FROM purchases.purchase_order_lines l
                            JOIN purchases.purchase_orders o ON o.id = l.order_id
                            WHERE l.variant_id IS NOT NULL AND l.supplier_variant_id IS NOT NULL
                              AND EXISTS (SELECT 1 FROM catalog.product_variants v WHERE v.tenant_id = o.tenant_id AND v.id = l.variant_id)
                        ), sure AS (
                            SELECT tenant_id, variant_id,
                                   (array_agg(supplier_id))[1] AS supplier_id,
                                   (array_agg(supplier_variant_id))[1] AS supplier_variant_id,
                                   (array_agg(code ORDER BY created_at DESC, order_id DESC, ordinal DESC))[1] AS supplier_code
                            FROM bought
                            GROUP BY tenant_id, variant_id
                            HAVING bool_or(created_in_catalog)
                               AND count(DISTINCT supplier_id) = 1
                               AND count(DISTINCT supplier_variant_id) = 1
                        )
                        INSERT INTO purchases.supplier_products
                            (id, tenant_id, supplier_id, supplier_variant_id, supplier_code, variant_id, created_at, updated_at)
                        SELECT gen_random_uuid(), s.tenant_id, s.supplier_id, s.supplier_variant_id, s.supplier_code, s.variant_id, now(), now()
                        FROM sure s
                        WHERE NOT EXISTS (
                            SELECT 1 FROM bought b
                            WHERE b.tenant_id = s.tenant_id AND b.supplier_id = s.supplier_id
                              AND b.supplier_variant_id = s.supplier_variant_id AND b.variant_id <> s.variant_id)
                        ON CONFLICT DO NOTHING;
                    END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "supplier_products",
                schema: "purchases");
        }
    }
}
