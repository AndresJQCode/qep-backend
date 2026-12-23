using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Invoicing.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-16 (llamadas fallidas de cualquier Proveedor de facturación). <c>siigo.call_failures</c> se <b>mueve</b> a
    /// <c>invoicing</c> en el mismo lugar, no se copia: <c>ALTER TABLE … SET SCHEMA</c> conserva filas, ids, índices y la llave.
    /// <para><b>El <c>Up</c> no borra ni pisa nada</b> (regla dura del repo): mueve, renombra una columna sin cambiar su tipo ni sus valores y
    /// agrega <c>provider_key</c> con <c>DEFAULT</c> (que llena las filas existentes sin un <c>UPDATE</c>). El <c>Down</c> sí quita esa
    /// columna: sólo corre en un rollback manual y devuelve todas las filas.</para>
    /// <para>Esta migración <b>rompe al código anterior</b> (la tabla cambia de esquema): se despliega con corte, sin réplicas viejas.</para>
    /// </summary>
    public partial class MoveCallFailuresFromSiigo : Migration
    {
        /// <summary>El movimiento completo en un bloque, para que corra entero o no corra. Si <c>invoicing.call_failures</c> ya existe no hace
        /// nada (repetible).</summary>
        public const string MoveSql = """
            DO $$
            BEGIN
                IF to_regclass('invoicing.call_failures') IS NOT NULL THEN
                    RETURN;
                END IF;

                IF to_regclass('siigo.call_failures') IS NULL THEN
                    RAISE EXCEPTION 'Siigo debe migrar antes que Invoicing: siigo.call_failures tiene que existir.';
                END IF;

                ALTER TABLE siigo.call_failures SET SCHEMA invoicing;
                ALTER TABLE invoicing.call_failures RENAME COLUMN siigo_invoice_id TO provider_invoice_id;
                ALTER TABLE invoicing.call_failures ADD COLUMN provider_key character varying(40) NOT NULL DEFAULT 'siigo';
                ALTER TABLE invoicing.call_failures ALTER COLUMN provider_key DROP DEFAULT;
            END
            $$;
            """;

        /// <summary>El rollback manual: devuelve la tabla a <c>siigo</c> con todas sus filas. Sólo aquí se quita una columna. Antes de tocar
        /// nada, aborta con el conteo si hay fallas de otro Proveedor de facturación (quedarían como de Siigo al perder
        /// <c>provider_key</c>).</summary>
        public const string RevertSql = """
            DO $$
            DECLARE
                foreign_failures bigint;
            BEGIN
                SELECT count(*) INTO foreign_failures FROM invoicing.call_failures WHERE provider_key <> 'siigo';
                IF foreign_failures > 0 THEN
                    RAISE EXCEPTION 'Hay % llamadas fallidas de otro proveedor de facturación: el rollback las dejaría como de Siigo. Resuélvelo a mano antes de revertir.', foreign_failures;
                END IF;

                ALTER TABLE invoicing.call_failures DROP COLUMN provider_key;
                ALTER TABLE invoicing.call_failures RENAME COLUMN provider_invoice_id TO siigo_invoice_id;
                ALTER TABLE invoicing.call_failures SET SCHEMA siigo;
            END
            $$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(MoveSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(RevertSql);
        }
    }
}
