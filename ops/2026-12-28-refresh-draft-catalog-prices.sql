-- Pone al día los borradores que quedaron con el precio o el impuesto viejos del catálogo (spec 903 §3.8).
--
-- El evento catalog.pricing.changed.v1 sólo sale cuando algo cambia en el catálogo, así que un borrador que ya estaba viejo
-- antes del despliegue (o que una réplica vieja no avisó) no se corrige solo.
--
-- Qué hace: deja en el outbox un evento de todo el catálogo (variantIds en null) por cada empresa con borradores que siguen
-- al catálogo (borrador nunca enviado, sin eliminar, que no es de proyecto). El consumidor quotations.catalog-events los
-- encola uno por uno y cada borrador se relee con el precio, el impuesto, las escalas y la compra mínima de ahora, se
-- recalcula y se guarda con su historial y su auditoría. Los que ya están bien no se tocan ni suben de versión.
--
-- Qué no hace:
--   * No escribe cotizaciones ni catálogo: sólo inserta mensajes en platform.outbox_messages.
--   * No toca enviadas, convertidas, anuladas, vencidas, eliminadas, de proyecto ni pedidos.
--   * No cambia una línea cuyo producto quedó inactivo, sin precio en la moneda o ya no existe: conserva lo que tenía.
--
-- Cuándo correrlo: DESPUÉS de desplegar todas las réplicas. Una réplica vieja no publica el evento ni tiene el consumidor.
--
-- Cómo correrlo. En DBeaver, con Ejecutar script SQL (Alt+X), todo de una vez y en la misma conexión. Revisa los números de
-- la vista previa (empresas, borradores que alcanza y el máximo de una sola empresa). Por defecto termina en ROLLBACK y no
-- deja nada escrito. Correrlo con COMMIT en producción cambia de una vez el total de todos los borradores viejos: lo decide
-- el owner. Si los números cuadran y lo aprueba, cambia la última línea por COMMIT y córrelo otra vez. Una segunda corrida
-- con COMMIT vuelve a avisar, pero no cambia ningún borrador.
BEGIN;

CREATE TEMP TABLE draft_tenants ON COMMIT DROP AS
SELECT q.tenant_id, count(*) AS drafts
  FROM quotations.quotations q
 WHERE q.status = 'Draft' AND q.sent_at IS NULL AND q.deleted_at IS NULL
   AND q.kind = 'Standard' AND q.project_stage IS NULL
 GROUP BY q.tenant_id;

SELECT count(*) AS empresas, sum(drafts) AS borradores, max(drafts) AS maximo_por_empresa FROM draft_tenants;

INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
SELECT gen_random_uuid(), 'catalog.pricing.changed.v1',
       jsonb_build_object('tenantId', tenant_id, 'variantIds', NULL), tenant_id::text, now(), 0
  FROM draft_tenants;

-- Cambia esta línea por COMMIT después de revisar los números.
ROLLBACK;
