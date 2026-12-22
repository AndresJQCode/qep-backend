-- Sólo lectura. Sirve antes y después de la migración: busca las tablas en siigo o en invoicing.
-- Las dos líneas "guarda" tienen que dar 0 antes de desplegar. Las demás se comparan antes y después.
\set ON_ERROR_STOP on
SELECT CASE WHEN to_regclass('invoicing.invoices') IS NULL THEN 'siigo' ELSE 'invoicing' END AS esquema \gset
SELECT CASE WHEN to_regclass('invoicing.call_failures') IS NULL THEN 'siigo' ELSE 'invoicing' END AS esquema_fallas \gset
\echo Facturas en el esquema :esquema

SELECT 'guarda: items de tanda abiertos' AS dato, count(*) AS total
FROM :"esquema".invoice_batch_items WHERE status IN ('Pending', 'Sending')
UNION ALL
SELECT 'guarda: facturas con envio sin registrar', count(*)
FROM :"esquema".invoices
WHERE status = 'Pending' AND unanswered_at IS NULL
  AND error_code IN ('siigo.invoice.timeout', 'siigo.invoice.network', 'siigo.invoice.rate_limited', 'siigo.invoice.siigo_service');

SELECT 'facturas ' || status AS dato, count(*) AS total FROM :"esquema".invoices GROUP BY status
UNION ALL SELECT 'tandas', count(*) FROM :"esquema".invoice_batches
UNION ALL SELECT 'items ' || status, count(*) FROM :"esquema".invoice_batch_items GROUP BY status
UNION ALL SELECT 'llamadas fallidas', count(*) FROM :"esquema_fallas".call_failures
UNION ALL SELECT 'tenants con siigo', count(*) FROM tenancy.tenant_modules WHERE module_key = 'siigo'
UNION ALL SELECT 'tenants con invoicing', count(*) FROM tenancy.tenant_modules WHERE module_key = 'invoicing'
ORDER BY dato;
