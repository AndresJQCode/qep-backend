using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Invoicing.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-15 (facturas y tandas detrás del puerto del proveedor), §2 «Esquema <c>invoicing.*</c> y la migración de datos».
    /// Las tres tablas de las facturas se <b>mueven</b> de <c>siigo</c> a <c>invoicing</c> en el mismo lugar, no se copian: son el registro de
    /// documentos legales, y <c>ALTER TABLE … SET SCHEMA</c> conserva filas, ids, índices, <c>CHECK</c> y la llave foránea de los ítems.
    /// <para><b>El <c>Up</c> no borra ni pisa nada</b> (regla dura del repo): sólo mueve, renombra dos columnas sin cambiar su tipo ni sus
    /// valores y agrega cuatro con <c>DEFAULT</c> (que llena las filas existentes sin un <c>UPDATE</c>) y un índice. Los <c>error_code</c> ya
    /// guardados siguen diciendo <c>siigo.invoice.*</c>: son datos de un documento legal. Las guardas sólo abortan, sin cambiar nada. El
    /// <c>Down</c> sí puede quitar columnas: sólo corre en un rollback manual y devuelve todas las filas, también las emitidas después.</para>
    /// <para>Esta migración <b>rompe al código anterior</b> (las tablas cambian de esquema): se despliega con corte, sin réplicas viejas.</para>
    /// </summary>
    public partial class MoveInvoicesFromSiigo : Migration
    {
        /// <summary>
        /// El movimiento completo en un bloque, para que corra entero o no corra. Si <c>invoicing.invoices</c> ya existe no hace nada
        /// (repetible). Las guardas abortan con el conteo: un ítem de tanda abierto (<c>Pending</c> o <c>Sending</c>: la ventana es «sin
        /// emitir» y el worker tiene que estar drenado, porque su reclamo apunta a la tabla vieja y su <c>payments_json</c> trae la forma
        /// vieja) y una factura <c>Pending</c> sin <c>unanswered_at</c> cuyo motivo sólo lo deja un envío que salió (el relleno de
        /// <c>AddSiigoBackgroundInvoicing</c> tiene que correr antes: el dominio ya no reconoce esos códigos).
        /// </summary>
        public const string MoveSql = """
            DO $$
            DECLARE
                open_items bigint;
                unrecorded bigint;
            BEGIN
                IF to_regclass('invoicing.invoices') IS NOT NULL THEN
                    RETURN;
                END IF;

                IF to_regclass('siigo.invoices') IS NULL
                   OR to_regclass('siigo.invoice_batches') IS NULL
                   OR to_regclass('siigo.invoice_batch_items') IS NULL THEN
                    RAISE EXCEPTION 'Siigo debe migrar antes que Invoicing: siigo.invoices, siigo.invoice_batches y siigo.invoice_batch_items tienen que existir.';
                END IF;

                SELECT count(*) INTO open_items FROM siigo.invoice_batch_items WHERE status IN ('Pending', 'Sending');
                IF open_items > 0 THEN
                    RAISE EXCEPTION 'Hay % pedidos de tandas de facturación sin terminar (Pending o Sending): drena el worker antes de mover las facturas.', open_items;
                END IF;

                SELECT count(*) INTO unrecorded FROM siigo.invoices
                WHERE status = 'Pending'
                  AND unanswered_at IS NULL
                  AND error_code IN ('siigo.invoice.timeout', 'siigo.invoice.network', 'siigo.invoice.rate_limited', 'siigo.invoice.siigo_service');
                IF unrecorded > 0 THEN
                    RAISE EXCEPTION 'Hay % facturas Pending de un envío sin registrar: corre antes el relleno de AddSiigoBackgroundInvoicing.', unrecorded;
                END IF;

                ALTER TABLE siigo.invoices SET SCHEMA invoicing;
                ALTER TABLE siigo.invoice_batches SET SCHEMA invoicing;
                ALTER TABLE siigo.invoice_batch_items SET SCHEMA invoicing;

                ALTER TABLE invoicing.invoices RENAME COLUMN siigo_invoice_id TO provider_invoice_id;
                ALTER TABLE invoicing.invoices RENAME COLUMN siigo_total TO provider_total;

                ALTER TABLE invoicing.invoices
                    ADD COLUMN provider_key character varying(40) NOT NULL DEFAULT 'siigo',
                    ADD COLUMN stale_after interval NOT NULL DEFAULT interval '24 hours',
                    ADD COLUMN send_lease interval NOT NULL DEFAULT interval '8 minutes',
                    ADD COLUMN missing_resolution_delay interval NOT NULL DEFAULT interval '10 minutes';
                ALTER TABLE invoicing.invoices
                    ALTER COLUMN provider_key DROP DEFAULT,
                    ALTER COLUMN stale_after DROP DEFAULT,
                    ALTER COLUMN send_lease DROP DEFAULT,
                    ALTER COLUMN missing_resolution_delay DROP DEFAULT;

                CREATE INDEX "IX_invoices_tenant_connection_status" ON invoicing.invoices (tenant_id, connection_id)
                    WHERE status IN ('Pending', 'Unknown');
            END
            $$;
            """;

        /// <summary>
        /// El rollback manual: devuelve las tres tablas a <c>siigo</c> con todas sus filas. Sólo aquí hay <c>DROP</c>. Antes de tocar nada,
        /// dos guardas abortan con el conteo: una factura de otro Proveedor de facturación (quedaría como de Siigo al perder <c>provider_key</c>) y un ítem
        /// de tanda abierto (<c>Pending</c> o <c>Sending</c>: su <c>payments_json</c> tiene la forma nueva, que el código viejo no lee).
        /// </summary>
        public const string RevertSql = """
            DO $$
            DECLARE
                foreign_invoices bigint;
                open_items bigint;
            BEGIN
                SELECT count(*) INTO foreign_invoices FROM invoicing.invoices WHERE provider_key <> 'siigo';
                IF foreign_invoices > 0 THEN
                    RAISE EXCEPTION 'Hay % facturas de otro proveedor de facturación: el rollback las dejaría como de Siigo. Resuélvelo a mano antes de revertir.', foreign_invoices;
                END IF;

                SELECT count(*) INTO open_items FROM invoicing.invoice_batch_items WHERE status IN ('Pending', 'Sending');
                IF open_items > 0 THEN
                    RAISE EXCEPTION 'Hay % pedidos de tandas de facturación sin terminar (Pending o Sending): drena el worker antes de revertir.', open_items;
                END IF;

                DROP INDEX IF EXISTS invoicing."IX_invoices_tenant_connection_status";
                ALTER TABLE invoicing.invoices
                    DROP COLUMN provider_key,
                    DROP COLUMN stale_after,
                    DROP COLUMN send_lease,
                    DROP COLUMN missing_resolution_delay;
                ALTER TABLE invoicing.invoices RENAME COLUMN provider_invoice_id TO siigo_invoice_id;
                ALTER TABLE invoicing.invoices RENAME COLUMN provider_total TO siigo_total;
                ALTER TABLE invoicing.invoices SET SCHEMA siigo;
                ALTER TABLE invoicing.invoice_batches SET SCHEMA siigo;
                ALTER TABLE invoicing.invoice_batch_items SET SCHEMA siigo;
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
