# Plan — WMS T4: almacenamiento dirigido

Spec aprobado: [`2026-11-28-wms-t4-almacenamiento-dirigido-design.md`](../specs/2026-11-28-wms-t4-almacenamiento-dirigido-design.md).
Tarjeta <https://trello.com/c/ceXljePH>. Rama `feature/wms-t4-putaway`.

El plan va en dos bloques, cada uno con un solo implementador y una revisión al final del bloque, según la regla de presupuesto de
pruebas. Cada corte del spec (§9) conserva su commit. El implementador hace TDD con el build, las unitarias y la integración filtrada
por el nombre de sus pruebas, y nunca corre el gate.

## Bloque 1: cortes 1 y 2 del spec

Van juntos porque el corte 2 genera las tareas que el corte 1 define, y los dos tocan `WarehouseTask`, `TaskTypePolicy` y el ledger
de tareas.

1. **Corte 1:**
   - el tipo `Putaway` y su entrada en cada método de `TaskTypePolicy`, incluido el nuevo `DestinationStatus`, que se aplica en
     `ConfirmTaskLine`, `ShortTaskLine` y `ResolveIncident`;
   - el ranker puro y la sugerencia al reclamar (`ITaskClaimedHook` en `ClaimTask` y `NextTask`), guardada en
     `suggested_location_ids`;
   - forzar un bin con motivo;
   - la migración `AddPutawayTasks`: `CK_tasks_type`, la columna y `CK_incidents_type`, todo aditivo.
2. **Corte 2:** la generación desde `ReceivingStockPoster` (confirmar, `CompleteLot`, `LateCount`) y desde `ReceivingIncidentResolver`
   (`AcceptIntoStock`). Va en la misma transacción, con `task-seq` antes del ledger.

## Bloque 2: cortes 3 y 4 del spec

1. **Corte 3:**
   - `POST /tasks/{id}/lines/{lineId}/location-full`;
   - `QtyMismatch` sobre `short`;
   - el filtro de novedades y tareas desconocidas (`KnownIncidentValues`).
2. **Corte 4:**
   - `PUT /wms/settings/receiving`. El `GET` lo construye FCM; si T4 llega antes a `develop`, T4 construye el `GET` con
     `receivingEnabled` (§5.7);
   - el rescate `POST /tasks/putaway`;
   - D-7: `wms.receipt.perform` para `warehouse_operator`, con el cambio en `CompositionRootTests` que autorizó el owner;
   - las reglas en `wms.md` y el README.

## Cierre

- El gate lo corre la sesión.
- Después, `/code-review` en nivel medium y `/security-review`, porque la rama toca permisos, contrato, datos guardados y migraciones.
- Merge con `cerrar-rama`.
- Al final, la tarjeta `[frontend]` (pantalla de ajustes y novedades) y el contrato para A3.
