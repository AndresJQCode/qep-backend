using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Catalog.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-18 (maestros por defecto): los espacios de trabajo que ya tienen <c>wholesale</c> prendido y ninguna lista de
    /// precios reciben «Lista base»; los nuevos la reciben al prender el módulo. <b>Sólo inserta.</b> Lee
    /// <c>tenancy.tenant_modules</c> y <c>tenancy.tenant_deletions</c> por nombre (Tenancy migra antes); sin esas tablas no hace
    /// nada. Un espacio de trabajo con eliminación pedida no recibe nada.
    /// </summary>
    public partial class AddBasePriceListsForWholesaleTenants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // normalized_name es columna calculada. ON CONFLICT DO NOTHING cubre la carrera con un POST de lista durante el
            // despliegue: si choca el índice único, la fila se omite.
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF to_regclass('tenancy.tenant_modules') IS NOT NULL AND to_regclass('tenancy.tenant_deletions') IS NOT NULL THEN
                        INSERT INTO catalog.price_lists
                            (id, tenant_id, name, adjustment_percent, visibility, category_ids, excluded_category_ids,
                             excluded_product_ids, show_prices, version, created_at, updated_at)
                        SELECT gen_random_uuid(), m.tenant_id, 'Lista base', 0, 'AllActive',
                               '{}'::uuid[], '{}'::uuid[], '{}'::uuid[], true, 1, now(), now()
                        FROM tenancy.tenant_modules m
                        WHERE m.module_key = 'wholesale'
                          AND m.status = 'active'
                          AND NOT EXISTS (SELECT 1 FROM catalog.price_lists p WHERE p.tenant_id = m.tenant_id)
                          AND NOT EXISTS (SELECT 1 FROM tenancy.tenant_deletions d WHERE d.tenant_id = m.tenant_id)
                        ON CONFLICT DO NOTHING;
                    END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Vacío a propósito: no hay cómo distinguir la «Lista base» de este Up de una que el tenant creó, editó o asignó a un
            // distribuidor, y borrarla rompería distributors.price_list_id.
        }
    }
}
