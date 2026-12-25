using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Tenancy.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CompleteInvoicingForSiigoTenants : Migration
    {
        /// <summary>
        /// Antes de retirar la clave <c>siigo</c> (tarjeta 511): un tenant con <c>siigo</c> prendido e <c>invoicing</c> apagado perdería
        /// la facturación electrónica. No se prende aquí, porque pisaría una decisión guardada del operador: se aborta sin cambiar nada
        /// y él decide en la consola. Sólo lee.
        /// </summary>
        private const string SiigoWithoutInvoicingGuardSql = """
            DO $$
            DECLARE
                switched_off bigint;
            BEGIN
                SELECT count(*) INTO switched_off
                FROM tenancy.tenant_modules s
                JOIN tenancy.tenant_modules i USING (tenant_id)
                WHERE s.module_key = 'siigo' AND s.status = 'active' AND i.module_key = 'invoicing' AND i.status <> 'active';

                IF switched_off > 0 THEN
                    RAISE EXCEPTION 'Hay % tenants con siigo prendido y la facturación electrónica (invoicing) apagada. No se cambió nada: en la consola del operador prende invoicing o apaga siigo en cada uno y vuelve a desplegar.', switched_off;
                END IF;
            END
            $$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Va primero: si aborta, no se cambió nada.
            migrationBuilder.Sql(SiigoWithoutInvoicingGuardSql);

            // El mismo INSERT de AddInvoicingModuleKey, para los tenants que recibieron siigo después. Sólo agrega filas.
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
            // Vacío a propósito: no se sabe qué filas agregó esta migración y cuáles ya estaban, y quitar invoicing dejaría sin
            // facturar a quien lo tenía.
        }
    }
}
