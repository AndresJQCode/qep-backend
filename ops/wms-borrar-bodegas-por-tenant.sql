-- Borra las bodegas de UNA empresa (tenant) y todo lo que cuelga de ellas en el esquema wms, con DELETE y sin TRUNCATE.
-- Spec: docs/superpowers/specs/2026-12-04-wms-semilla-inicial-design.md, §2.5, §3.d y D-4.
--
-- Cómo correrlo (psql; el tenant va por variable, nunca escrito en el archivo):
--
--   psql -h <host> -p <puerto> -U <rol dueño de las tablas> -d <base> -v tenant_id=<uuid del tenant> -f ops/wms-borrar-bodegas-por-tenant.sql
--
-- o, dentro de una sesión de psql:  \set tenant_id '<uuid del tenant>'  y luego  \i ops/wms-borrar-bodegas-por-tenant.sql
--
-- Por defecto termina en ROLLBACK y no deja nada escrito. Revisa los conteos de «antes» (lo que se perdería) y los de «después».
-- Si cuadran, cambia el ROLLBACK de la última línea por COMMIT y córrelo otra vez. Una segunda corrida con COMMIT borra 0 filas.
--
-- Requisitos:
--   * Respaldo previo del esquema: pg_dump -n wms (es lo único que deshace esto).
--   * Un rol DUEÑO de wms.stock_movements y de sus particiones (el de las migraciones): ALTER TABLE ... DISABLE TRIGGER lo exige.
--   * Correr DESPUÉS de terminar el despliegue que trae los códigos en español (§3.b), no durante el rolling (riesgo 5).
--   * NUNCA en el Up de una migración (regla dura de CLAUDE.md: el Up no borra datos). Es un script manual, por ambiente y por
--     empresa, que decide el owner.
--   * Sin nadie usando WMS en esa base: el ALTER TABLE toma SHARE ROW EXCLUSIVE sobre wms.stock_movements y TODAS sus particiones,
--     así que los movimientos de inventario de TODAS las empresas esperan hasta el COMMIT o el ROLLBACK. La corrida dura segundos.
--
-- El trigger de inmutabilidad (trg_stock_movements_immutable, InventoryLedgerSql.CreateImmutabilityTrigger) se deshabilita sólo
-- dentro de esta transacción. ALTER TABLE es transaccional: con ROLLBACK, o si algo falla, el trigger vuelve a quedar como estaba.
-- Sobre la tabla particionada, el DISABLE/ENABLE se propaga a los triggers clonados de cada partición (PostgreSQL 15 o más; el
-- proyecto usa 18). El script lo verifica en pg_trigger y aborta si alguna partición no quedó como se esperaba. Mientras está
-- deshabilitado, el candado del ALTER impide que otra sesión escriba o borre en el ledger.
--
-- Qué borra (sólo filas de :tenant_id, en orden de hijos a padres; todas las FKs internas son RESTRICT salvo las CASCADE de abajo):
--   stock_movements (y sus particiones), balance_change_queue, balance_checks, task_events, tasks (+ task_lines y task_dependencies
--   en cascada), incidents (+ incident_events e incident_evidence en cascada), receipt_counts, receipts, inbound_documents
--   (+ inbound_document_lines), outbound_orders (+ outbound_order_lines), outbound_rules, reservations, stock_balances,
--   adjustments (+ adjustment_lines), serial_units, handling_units, document_stock_states, import_previews, member_scopes,
--   assignment_wakeups, operation_receipts, operator_availability_events, operator_availability, operator_shifts
--   (+ operator_shift_extensions), warehouse_shift_schedules (+ warehouse_shifts), locations y warehouses.
--
-- Qué conserva (no se toca): owners, lots, units_of_measure, uom_conversions, variant_profiles, identifiers, settings (incluido
-- receiving_enabled, D-4c), task_assignment_modes, inventory_event_stops e inbox_messages. Ninguna de ellas tiene FK hacia una
-- tabla que se borra. Fuera de wms no se escribe nada: sólo se lee tenancy.tenants para comprobar que la empresa existe.
--
-- Efectos colaterales (§2.5 y riesgos 9 a 11 del spec):
--   * Reservas perdidas: un pedido de Quotations o POS que estaba Reserved o HandedToOutbound pierde su reserva y su pedido de
--     salida, sin aviso; sigue Open en Quotations. Su próximo evento lo trata como un documento que WMS nunca vio.
--   * Etiquetas impresas: los códigos de ubicación y de placa ya pegados dejan de existir; escanearlos no encuentra nada. Se
--     reimprime desde las bodegas nuevas.
--   * Recepción de Compras (D-4c): una orden de compra con documento de recepción abierto se queda sin él y, con receiving_enabled
--     encendido, Compras no la deja recibir a mano. Este script no toca wms.settings: si hace falta, apaga la recepción por WMS
--     desde la consola (PUT /settings/receiving).
--   * Quedan sin contraparte, sin FK: notifications.push_deliveries.warehouse_id, las entradas de campana con warehouseId y
--     audit.entries (historia: no se toca).
--   * Las reglas de salida se borran con sus bodegas: hay que volver a guardarlas. La principal nueva la siembra el gancho de
--     activación (apagar y prender wms por consola, D-4d) o el primer evento de inventario (D-5).

\set ON_ERROR_STOP on

\if :{?tenant_id}
\else
    \echo 'Falta la variable tenant_id: usa -v tenant_id=<uuid> o \\set tenant_id ''<uuid>'' antes de correr el script.'
    \quit
\endif

BEGIN;

-- El tenant viaja a los bloques DO por un ajuste local a la transacción: psql no interpola variables dentro de $$ ... $$.
SELECT set_config('wms_borrado.tenant_id', :'tenant_id', true) AS tenant_id;

DO $$
DECLARE
    v_tenant uuid := current_setting('wms_borrado.tenant_id')::uuid;
BEGIN
    IF NOT EXISTS (SELECT 1 FROM tenancy.tenants WHERE id = v_tenant) THEN
        RAISE EXCEPTION 'El tenant % no existe en tenancy.tenants: no se borra nada.', v_tenant;
    END IF;
END
$$;

SELECT id, slug FROM tenancy.tenants WHERE id = :'tenant_id';

-- Conteos por tabla para el tenant. Las tablas sin tenant_id se cuentan por su padre.
CREATE TEMP VIEW wms_borrado_conteos AS
SELECT 'borra' AS accion, 1 AS orden, 'stock_movements' AS tabla, count(*) AS filas FROM wms.stock_movements WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 2, 'balance_change_queue', count(*) FROM wms.balance_change_queue WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 3, 'balance_checks', count(*) FROM wms.balance_checks WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 4, 'task_events', count(*) FROM wms.task_events WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 5, 'task_lines (cascada de tasks)', count(*) FROM wms.task_lines l JOIN wms.tasks t ON t.id = l.task_id WHERE t.tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 5, 'task_dependencies (cascada de tasks)', count(*) FROM wms.task_dependencies WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 5, 'tasks', count(*) FROM wms.tasks WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 6, 'incident_events (cascada de incidents)', count(*) FROM wms.incident_events WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 6, 'incident_evidence (cascada de incidents)', count(*) FROM wms.incident_evidence e JOIN wms.incidents i ON i.id = e.incident_id WHERE i.tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 6, 'incidents', count(*) FROM wms.incidents WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 7, 'receipt_counts', count(*) FROM wms.receipt_counts WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 8, 'receipts', count(*) FROM wms.receipts WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 9, 'inbound_document_lines (cascada de inbound_documents)', count(*) FROM wms.inbound_document_lines l JOIN wms.inbound_documents d ON d.id = l.inbound_document_id WHERE d.tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 9, 'inbound_documents', count(*) FROM wms.inbound_documents WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 10, 'outbound_order_lines (cascada de outbound_orders)', count(*) FROM wms.outbound_order_lines l JOIN wms.outbound_orders o ON o.id = l.outbound_order_id WHERE o.tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 10, 'outbound_orders', count(*) FROM wms.outbound_orders WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 11, 'outbound_rules', count(*) FROM wms.outbound_rules WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 12, 'reservations', count(*) FROM wms.reservations WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 13, 'stock_balances', count(*) FROM wms.stock_balances WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 14, 'adjustment_lines (cascada de adjustments)', count(*) FROM wms.adjustment_lines l JOIN wms.adjustments a ON a.id = l.adjustment_id WHERE a.tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 14, 'adjustments', count(*) FROM wms.adjustments WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 15, 'serial_units', count(*) FROM wms.serial_units WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 16, 'handling_units', count(*) FROM wms.handling_units WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 17, 'document_stock_states', count(*) FROM wms.document_stock_states WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 18, 'import_previews', count(*) FROM wms.import_previews WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 19, 'member_scopes', count(*) FROM wms.member_scopes WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 20, 'assignment_wakeups', count(*) FROM wms.assignment_wakeups WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 21, 'operation_receipts', count(*) FROM wms.operation_receipts WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 22, 'operator_availability_events', count(*) FROM wms.operator_availability_events WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 23, 'operator_availability', count(*) FROM wms.operator_availability WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 24, 'operator_shift_extensions (cascada de operator_shifts)', count(*) FROM wms.operator_shift_extensions WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 24, 'operator_shifts', count(*) FROM wms.operator_shifts WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 25, 'warehouse_shifts (cascada de warehouse_shift_schedules)', count(*) FROM wms.warehouse_shifts WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 25, 'warehouse_shift_schedules', count(*) FROM wms.warehouse_shift_schedules WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 26, 'locations', count(*) FROM wms.locations WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'borra', 27, 'warehouses', count(*) FROM wms.warehouses WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'conserva', 90, 'owners', count(*) FROM wms.owners WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'conserva', 91, 'lots', count(*) FROM wms.lots WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'conserva', 92, 'units_of_measure', count(*) FROM wms.units_of_measure WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'conserva', 93, 'uom_conversions', count(*) FROM wms.uom_conversions WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'conserva', 94, 'variant_profiles', count(*) FROM wms.variant_profiles WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'conserva', 95, 'identifiers', count(*) FROM wms.identifiers WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'conserva', 96, 'settings', count(*) FROM wms.settings WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'conserva', 97, 'task_assignment_modes', count(*) FROM wms.task_assignment_modes WHERE tenant_id = :'tenant_id'
UNION ALL SELECT 'conserva', 98, 'inventory_event_stops', count(*) FROM wms.inventory_event_stops WHERE tenant_id = :'tenant_id';

\echo '== ANTES: lo que se perdería (borra) y lo que se queda (conserva) =='
SELECT accion, orden, tabla, filas FROM wms_borrado_conteos ORDER BY orden, tabla;

-- 1. El ledger. Deshabilitar el trigger en la tabla padre lo deshabilita en todas sus particiones (los triggers clonados).
ALTER TABLE wms.stock_movements DISABLE TRIGGER trg_stock_movements_immutable;

DO $$
DECLARE
    v_particiones int;
    v_triggers int;
    v_activos int;
BEGIN
    SELECT count(*) INTO v_particiones FROM pg_inherits WHERE inhparent = 'wms.stock_movements'::regclass;
    SELECT count(*), count(*) FILTER (WHERE t.tgenabled <> 'D')
      INTO v_triggers, v_activos
      FROM pg_trigger t
     WHERE t.tgname = 'trg_stock_movements_immutable'
       AND (t.tgrelid = 'wms.stock_movements'::regclass
            OR t.tgrelid IN (SELECT inhrelid FROM pg_inherits WHERE inhparent = 'wms.stock_movements'::regclass));
    IF v_triggers <> v_particiones + 1 OR v_activos <> 0 THEN
        RAISE EXCEPTION 'El trigger de inmutabilidad no quedó deshabilitado en la tabla y sus % particiones (encontrados %, activos %): no se borra nada.',
            v_particiones, v_triggers, v_activos;
    END IF;
END
$$;

DELETE FROM wms.stock_movements WHERE tenant_id = :'tenant_id';

ALTER TABLE wms.stock_movements ENABLE TRIGGER trg_stock_movements_immutable;

-- 2. Lo que no tiene FK y se recalcula o se descarta.
DELETE FROM wms.balance_change_queue WHERE tenant_id = :'tenant_id';
DELETE FROM wms.balance_checks WHERE tenant_id = :'tenant_id';

-- 3. Tareas. task_events -> tasks es RESTRICT: primero los eventos. task_lines y task_dependencies caen en cascada con la tarea;
--    las líneas apuntan a reservas, placas y ubicaciones, así que las tareas van antes que ellas.
DELETE FROM wms.task_events WHERE tenant_id = :'tenant_id';
DELETE FROM wms.tasks WHERE tenant_id = :'tenant_id';

-- 4. Novedades. incident_events e incident_evidence caen en cascada. FK_incidents_parent es RESTRICT sobre la misma tabla:
--    PostgreSQL la revisa al final de la sentencia, cuando padre e hija ya se borraron juntas. Apuntan a placas y ubicaciones.
DELETE FROM wms.incidents WHERE tenant_id = :'tenant_id';

-- 5. Recepción. receipt_counts -> receipts -> inbound_documents son RESTRICT; las líneas del documento caen en cascada.
DELETE FROM wms.receipt_counts WHERE tenant_id = :'tenant_id';
DELETE FROM wms.receipts WHERE tenant_id = :'tenant_id';
DELETE FROM wms.inbound_documents WHERE tenant_id = :'tenant_id';

-- 6. Salida. Las líneas caen en cascada con el pedido de salida.
DELETE FROM wms.outbound_orders WHERE tenant_id = :'tenant_id';
DELETE FROM wms.outbound_rules WHERE tenant_id = :'tenant_id';

-- 7. Existencias. Reservas y saldos apuntan a placas, ubicaciones y bodegas; las líneas de ajuste caen con el ajuste y apuntan a
--    ubicaciones; las unidades seriadas apuntan a ubicaciones (el ledger que las nombraba ya se borró en el paso 1).
DELETE FROM wms.reservations WHERE tenant_id = :'tenant_id';
DELETE FROM wms.stock_balances WHERE tenant_id = :'tenant_id';
DELETE FROM wms.adjustments WHERE tenant_id = :'tenant_id';
DELETE FROM wms.serial_units WHERE tenant_id = :'tenant_id';

-- 8. Placas: ya no las nombra nadie (tareas, novedades, conteos, reservas y saldos se borraron arriba).
DELETE FROM wms.handling_units WHERE tenant_id = :'tenant_id';

-- 9. Tablas que nombran bodega o ubicación sin FK, y las de operarios y turnos.
DELETE FROM wms.document_stock_states WHERE tenant_id = :'tenant_id';
DELETE FROM wms.import_previews WHERE tenant_id = :'tenant_id';
DELETE FROM wms.member_scopes WHERE tenant_id = :'tenant_id';
DELETE FROM wms.assignment_wakeups WHERE tenant_id = :'tenant_id';
DELETE FROM wms.operation_receipts WHERE tenant_id = :'tenant_id';
DELETE FROM wms.operator_availability_events WHERE tenant_id = :'tenant_id';
DELETE FROM wms.operator_availability WHERE tenant_id = :'tenant_id';
DELETE FROM wms.operator_shifts WHERE tenant_id = :'tenant_id';
DELETE FROM wms.warehouse_shift_schedules WHERE tenant_id = :'tenant_id';

-- 10. El árbol de ubicaciones y las bodegas. FK_locations_parent es RESTRICT sobre la misma tabla y se revisa al final de la
--     sentencia, como en incidents. Si mañana aparece una tabla con FK RESTRICT a locations o a warehouses que este script no
--     conoce, el DELETE falla y la transacción entera se deshace: no se borra nada a medias.
DELETE FROM wms.locations WHERE tenant_id = :'tenant_id';
DELETE FROM wms.warehouses WHERE tenant_id = :'tenant_id';

-- El trigger tiene que quedar habilitado en la tabla y en todas sus particiones antes de cerrar.
DO $$
DECLARE
    v_inactivos int;
BEGIN
    SELECT count(*) INTO v_inactivos
      FROM pg_trigger t
     WHERE t.tgname = 'trg_stock_movements_immutable'
       AND t.tgenabled <> 'O'
       AND (t.tgrelid = 'wms.stock_movements'::regclass
            OR t.tgrelid IN (SELECT inhrelid FROM pg_inherits WHERE inhparent = 'wms.stock_movements'::regclass));
    IF v_inactivos <> 0 THEN
        RAISE EXCEPTION 'El trigger de inmutabilidad quedó deshabilitado en % tabla(s): se deshace todo.', v_inactivos;
    END IF;
END
$$;

\echo '== DESPUÉS: todo lo de "borra" debe dar 0 y lo de "conserva", lo mismo que antes =='
SELECT accion, orden, tabla, filas FROM wms_borrado_conteos ORDER BY orden, tabla;

DROP VIEW wms_borrado_conteos;

-- Revisa los conteos. Si cuadran, cambia ROLLBACK por COMMIT y vuelve a correr el script.
ROLLBACK;
-- COMMIT;
