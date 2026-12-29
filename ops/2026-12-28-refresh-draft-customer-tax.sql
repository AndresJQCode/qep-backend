-- Pone al día los borradores que quedaron con los datos tributarios viejos de su cliente (spec 901 §3.7).
--
-- El evento customers.customer.tax-data-changed.v1 sólo sale cuando algo cambia en la ficha, así que un borrador que ya
-- estaba viejo antes del despliegue (o que una réplica vieja no avisó) no se corrige solo.
--
-- Qué hace: deja en el outbox un evento por cada cliente con borradores que siguen al cliente (borrador nunca enviado,
-- sin eliminar, que no es de proyecto). El consumidor quotations.customer-events relee al cliente, recalcula y guarda lo que
-- haga falta, con su historial y su auditoría. Los borradores que ya están bien no se tocan ni suben de versión.
--
-- Qué no hace:
--   * No escribe cotizaciones ni clientes: sólo inserta mensajes en platform.outbox_messages.
--   * No toca enviadas, convertidas, anuladas, vencidas, eliminadas, de proyecto ni pedidos.
--   * No recalcula descuentos ni precios.
--
-- Cuándo correrlo: DESPUÉS de desplegar todas las réplicas. Una réplica vieja no tiene el consumidor.
--
-- Cómo correrlo. En DBeaver, con Ejecutar script SQL (Alt+X), todo de una vez y en la misma conexión. Revisa los números
-- de la vista previa (con_excedente_distinto cuenta borradores cuyo excedente de IVA ya no es el del cliente; las
-- retenciones no se cuentan). Por defecto termina en ROLLBACK y no deja nada escrito. Si los números cuadran, cambia la
-- última línea por COMMIT y córrelo otra vez. Una segunda corrida con COMMIT vuelve a avisar, pero no cambia ningún borrador.
BEGIN;

CREATE TEMP TABLE draft_customers ON COMMIT DROP AS
SELECT q.tenant_id, q.client_id, count(*) AS drafts,
       count(*) FILTER (WHERE q.customer_vat_surplus <> c.vat_surplus) AS surplus_differs
  FROM quotations.quotations q
  JOIN customers.customers c ON c.tenant_id = q.tenant_id AND c.id = q.client_id
 WHERE q.status = 'Draft' AND q.sent_at IS NULL AND q.deleted_at IS NULL
   AND q.kind = 'Standard' AND q.project_stage IS NULL
 GROUP BY q.tenant_id, q.client_id;

SELECT count(*) AS clientes, sum(drafts) AS borradores, sum(surplus_differs) AS con_excedente_distinto FROM draft_customers;

INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
SELECT gen_random_uuid(), 'customers.customer.tax-data-changed.v1',
       jsonb_build_object('tenantId', tenant_id, 'customerId', client_id), client_id::text, now(), 0
  FROM draft_customers;

-- Cambia esta línea por COMMIT después de revisar los números.
ROLLBACK;
