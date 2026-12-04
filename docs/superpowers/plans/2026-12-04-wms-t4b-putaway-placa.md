# Plan — WMS T4b: almacenamiento dirigido de la placa entera

Spec: `docs/superpowers/specs/2026-12-04-wms-t4b-putaway-placa-design.md` (aprobado por el owner el 2026-12-04 con D-1 a D-8 como se
recomendaron: **D-1 opción C**, la placa se desarma al llegar al bin). Tarjeta: <https://trello.com/c/WIx94cLf>. Rama
`feature/wms-t4b-putaway-placa`.

Reglas: TDD (RED antes que GREEN, la salida del build cuando el RED es de compilación), integración filtrada por nombre, sin gate
(`test-feature.ps1` lo corre quien cierra la rama), un commit por tarea, el `Up` de una migración nunca borra datos.

## Decisiones del constructor (§13 del spec)

- **Lista** (§5.2) es una función pura compartida, `HandlingUnitPutawayReadiness`, en Application: la usan el planner (puntos 1 a 4), el
  confirmar y el desarme (puntos 1 y 3) y el rescate (1 a 4).
- **Novedades que cuentan para el punto 4 y para `openIncidentCount`:** las abiertas (`Open`, `InReview`) con esa placa y de un tipo de
  recepción (`IncidentCatalog.IsReceiving`). Así la `LocationFull` que el operario reporta sobre la placa (§5.6) no la vuelve «no lista».
- **Sugeridor:** una llamada a `IPutawayCandidateReader.FindAsync` por clave del contenido (sin SQL nuevo) y
  `PutawayRanker.RankForHandlingUnit` decide. El compositor explica las sugerencias guardadas con `FindForLinesAsync` (ya acota a ids).
- **Mover la placa** (confirmar y aceptar un `SyncConflict`) vive en un solo servicio, `HandlingUnitPutawayMover`: candado de la placa,
  comprobación de lista, `MoveTo(bin)` y una llamada al ledger `(muelle, Received, placa) → (bin, Available, suelto)` por clave.
- **`Putaway` abierto de una placa:** `IWarehouseTaskRepository.FindOpenHandlingUnitPutawaysAsync` (línea `Open`, sin variante, con
  `handling_unit_id`, tarea `Putaway` no `Done`/`Cancelled`).
- **`wms.task.handling_unit_has_open_task`** es `HandlingUnitHasOpenTaskException` (`DomainException` + `IHasProblemExtensions`, extensión
  `taskId`), como `TaskStockInHandException`.
- **Índices (§8):** se verifica en el snapshot si EF ya creó índices sobre `task_lines.handling_unit_id` e `incidents.handling_unit_id`; sólo
  si faltan, migración `AddHandlingUnitPutawayIndexes` con `CREATE INDEX` parciales.

## Bloque 1 — R1: la placa al bin

1. **Dominio** — `WarehouseTaskLine.CreateHandlingUnitPutaway`, `IsHandlingUnitLine`, la regla «una línea de placa va sola» en
   `WarehouseTask.CreatePutaway`, `PutawayRanker.RankForHandlingUnit` y `ReasonForHandlingUnit`. Unitarias:
   `WarehouseTaskHandlingUnitPutawayTests`, `PutawayRankerHandlingUnitTests`.
2. **Sugerencia y DTO de tarea** — rama de placa en `PutawaySuggester.SuggestLineAsync` y en el compositor (sugerencias con motivo y
   `TaskDto.handlingUnits` con la placa del `Putaway` de placa).
3. **Confirmar y `SyncConflict`** — `wms.task.handling_unit_not_ready`, `HandlingUnitPutawayReadiness`, `HandlingUnitPutawayMover`,
   `ConfirmTaskLineHandler.PutawayHandlingUnitAsync`, la placa en el sujeto del `SyncConflict` y `ResolveIncidentHandler.MoveIntoStockAsync`
   para la línea de placa. Integración: `HandlingUnitPutawayConfirmTests` (11 pruebas del spec).

## Bloque 2 — R2: generación, rescate y la placa en su DTO

4. **Planner y generador** — `HandlingUnitPutawayPlanner` (unitarias `HandlingUnitPutawayPlannerTests`),
   `PutawayTaskGenerator.CreateForHandlingUnitsAsync`, llamadas desde `ReceivingStockPoster` (confirmar, `CompleteLot`, `LateCount`) y
   `ReceivingIncidentResolver` (`AcceptIntoStock`/`ReturnToSupplier` con placa). Integración: `ReceiptConfirmHandlingUnitPutawayTests`.
5. **Rescate** — `CreatePutawayTaskRequest.handlingUnitId?` al final, validador «uno de los dos», 403/422 del spec,
   `HandlingUnitHasOpenTaskException`, auditoría con `handlingUnitId`. Integración: `HandlingUnitPutawayRescueTests`.
6. **`HandlingUnitDto`** — `putawayTaskId?`, `putawayTaskNumber?`, `openIncidentCount` al final; índices si faltan. Integración:
   `HandlingUnitDtoTests`.

## Bloque 3 — R3: novedades, cancelación y documentos

7. **`location-full` y `short` sobre la placa** — la placa en el sujeto de `LocationFull` (sin `Count`), el desarme en el muelle con
   `QtyMismatch` y `quantityFound = 0` y un `Putaway` suelto por clave. Integración: `HandlingUnitLocationFullTests`,
   `HandlingUnitQtyMismatchTests`.
8. **Cancelación y punta a punta** — `HandlingUnitPutawayCancelTests`, `EndToEndHandlingUnitPutawayTests` (recibir en un palet, confirmar y
   el stock disponible).
9. **Documentos** — `.claude/rules/wms.md` y README del módulo. `docs/estado.md` lo actualiza quien mergea.
