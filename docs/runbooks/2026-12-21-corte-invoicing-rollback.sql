-- SIN ENSAYAR. Pruébalo con una copia de la base antes de confiar en él (paso 0 del runbook).
-- Rollback manual del corte de Invoicing. Con el backend en CERO réplicas y ANTES de volver a la imagen anterior.
-- Uso: psql -v corte='2026-12-22T03:00:00Z'   (la hora UTC en que bajaste el backend)
-- Una sola transacción: si algo falla, no cambia nada. No borra facturas ni tandas: devuelve las tablas a siigo.
-- Aborta si ya se facturó con la versión nueva: el código viejo no lee esas tandas. En ese caso se corrige hacia adelante.
-- También sirve si la migración abortó a mitad: lo que no se alcanzó a mover se salta.
\set ON_ERROR_STOP on
BEGIN;
SELECT set_config('qep.corte', :'corte', true);

DO $$
DECLARE
    corte timestamptz := current_setting('qep.corte')::timestamptz;
    total bigint;
BEGIN
    IF to_regclass('invoicing.call_failures') IS NOT NULL THEN
        SELECT count(*) INTO total FROM invoicing.call_failures WHERE provider_key <> 'siigo';
        IF total > 0 THEN RAISE EXCEPTION 'Hay % llamadas fallidas de otro proveedor.', total; END IF;

        ALTER TABLE invoicing.call_failures DROP COLUMN provider_key;
        ALTER TABLE invoicing.call_failures RENAME COLUMN provider_invoice_id TO siigo_invoice_id;
        ALTER TABLE invoicing.call_failures SET SCHEMA siigo;
    END IF;

    IF to_regclass('invoicing.invoices') IS NOT NULL THEN
        SELECT count(*) INTO total FROM invoicing.invoices WHERE provider_key <> 'siigo';
        IF total > 0 THEN RAISE EXCEPTION 'Hay % facturas de otro proveedor.', total; END IF;
        SELECT count(*) INTO total FROM invoicing.invoice_batch_items WHERE status IN ('Pending', 'Sending');
        IF total > 0 THEN RAISE EXCEPTION 'Hay % items de tanda abiertos.', total; END IF;
        SELECT (SELECT count(*) FROM invoicing.invoices WHERE created_at >= corte)
             + (SELECT count(*) FROM invoicing.invoice_batches WHERE created_at >= corte) INTO total;
        IF total > 0 THEN RAISE EXCEPTION 'Hay % facturas o tandas creadas después del corte: corrige hacia adelante.', total; END IF;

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
    END IF;

    -- El historial de EF: así el siguiente despliegue vuelve a mover las tablas.
    IF to_regclass('invoicing.__ef_migrations_history') IS NOT NULL THEN
        DELETE FROM invoicing.__ef_migrations_history
        WHERE "MigrationId" IN ('20261215212141_MoveInvoicesFromSiigo', '20261216055002_MoveCallFailuresFromSiigo');
    END IF;
END $$;

-- La clave de módulo que la versión vieja no sabe leer, y su restricción como estaba en main.
DELETE FROM tenancy.tenant_modules WHERE module_key = 'invoicing';
ALTER TABLE tenancy.tenant_modules DROP CONSTRAINT "CK_tenant_modules_module_key";
ALTER TABLE tenancy.tenant_modules ADD CONSTRAINT "CK_tenant_modules_module_key" CHECK (module_key IN ('catalog','customers','companies','quotations','orders','reporting','pos','messaging','pipeline','shopify','automations','suppliers','billing','developer','loans','store','ai','copilot','support','purchases','wholesale','siigo','hr','payroll','scheduling','wms','projects','coordinadora'));
DELETE FROM platform.__ef_migrations_history WHERE "MigrationId" = '20261215165749_AddInvoicingModuleKey';
COMMIT;
\echo Rollback aplicado
