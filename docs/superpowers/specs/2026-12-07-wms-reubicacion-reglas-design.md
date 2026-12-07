# WMS: reubicación de placas con motor de reglas (Warehouse Intelligence, rebanada 7)

- **Tarjeta:** <https://trello.com/c/U1uPkBT2> (`[backend]`, rebanada 7 de 8)
- **Necesidad:** https://trello.com/c/hBOTq8Oo
- **Prototipo:** https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT, mesa «Warehouse Studio», modo Inteligencia: sección «Reubicación de
  placas · Motor de decisiones» (opción «Motor de reglas») y pestaña de la propuesta con «Simular en el plano». No se abrió para este spec
  (encargo del despachador); la guía de la maqueta vive en `qep-frontend` de otro PC (merge `10e00d90`, que no está en este checkout:
  `git -C ../qep-frontend log --all` no lo conoce el 2026-12-07).
- **Rama:** `feature/wms-reubicacion-reglas`, desde `develop` `9f1bec1c6` (ya trae el plano, rebanada 1, y el perfil operativo, rebanada 5).
- **Habilita:** <https://trello.com/c/ixG5V2JW> (`[frontend]`, rebanada 7) y la espera la reubicación asistida por IA
  (<https://trello.com/c/Db6dkaWs>, rebanada 8, que suma `origin: AiAssisted`).
- **En paralelo:** <https://trello.com/c/X0SDZwDW> (diagnóstico y simulación, rama `feature/wms-diagnostico-simulacion`). §3.8 dice qué
  archivos comparten las dos ramas y cómo se evita el choque.
- **Contrato:** aprobado por el owner el 2026-12-06. Este spec lo implementa; lo que agrega, interpreta o cambia está en §11
  («Desviaciones y decisiones del agente»). Por la regla del owner del 2026-12-06 nada de eso bloquea: se registra en el comentario de
  cierre para que el owner lo vea en «Code Review».

## 1. Pedido (copia literal)

### 1.1 Descripción de la tarjeta

> **Qué y por qué.** Con el plano y el perfil operativo, QEP recomienda qué placas conviene cambiar de ubicación (lo que más rota, más cerca y a mejor altura) usando un motor de decisiones que el supervisor configura a mano, sin IA. La propuesta se ve y se simula en el plano; sólo al aprobarla se crean las tareas de movimiento. Necesidad: https://trello.com/c/hBOTq8Oo. Rebanada 7 de 8.
>
> **Prototipo:** https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT, mesa «Warehouse Studio», modo Inteligencia: sección «Reubicación de placas · Motor de decisiones» (opción «Motor de reglas») y pestaña de la propuesta con «Simular en el plano».
>
> **Verificado en el código** (qep-backend, 2026-12-06):
> - `HandlingUnit` (la placa: `Code` con prefijo `HU:`, `Kind` `Box`/`Pallet`, `Status`, `CurrentLocationId`) sólo se mueve con tareas; no hay ruta suelta de «mover placa».
> - `POST /tasks` crea una tarea `Move` con `wms.task.manage`. Error existente: `wms.task.handling_unit_has_open_task`.
> - `StockMovement` guarda el historial con su motivo: de ahí sale la rotación.
> - No existe clasificación ABC, ni cálculo de recorrido, ni propuesta de reubicación. El plan `2026-11-27-wms-motor-decisiones` trata las decisiones del dueño en el motor de tareas, no esto.
>
> **Contrato aprobado por el owner (2026-12-06, https://trello.com/c/hBOTq8Oo)** (base `/api/v1/tenants/{tenantId}/wms`):
> - `GET /warehouses/{warehouseId}/intelligence/summary`, `wms.intelligence.read`. propuesto. Indicadores que la pantalla pinta sin calcular: recorrido por línea, productos de clase A mal ubicados, uso de los niveles cómodos, recorrido por pasillo y anomalías.
> - `POST /warehouses/{warehouseId}/relocation-proposals`, `wms.intelligence.manage`, con `Idempotency-Key`. propuesto. Cuerpo `{ objective, scope, maxMoves, rules }`.
>   - `objective`: `LessTravel`, `Ergonomics`, `Balance`. `scope`: `ClassA`, `ClassAB`, `All`. `rules`: `{ comfortLevelsOnly, sameAisleOnly }` (las que el supervisor prende; el catálogo crece en el spec).
>   - Responde la propuesta: `{ id, status, origin, params, rules, moves, validCount, before, after, basedOnProfileVersion, expiresAt }`.
>   - `moves[]`: `{ handlingUnitId, handlingUnitCode, variantName, fromLocationId, toLocationId, valid, rejection, savedMetersPerDay }`. `rejection` es un código o `null`.
>   - `before` / `after`: `{ metersPerLine, hoursPerDay, classAInGoldenZonePct }`.
> - `GET /warehouses/{warehouseId}/relocation-proposals/{id}`, `wms.intelligence.read`. propuesto.
> - `POST …/relocation-proposals/{id}/approve`, exige `wms.intelligence.manage` y `wms.task.manage`, con `Idempotency-Key`. propuesto. Crea una tarea `Move` por movimiento válido y deja la propuesta `Approved` con los ids de las tareas.
> - `POST …/relocation-proposals/{id}/discard`, `wms.intelligence.manage`. propuesto.
> - `status`: `Draft`, `Approved`, `Discarded`, `Stale`. `origin`: `Rules` (la rebanada 8 suma `AiAssisted`).
> - Reglas que siempre se cumplen, las valida el WMS y no se apagan: capacidad del destino, clase de almacenamiento compatible, destino activo y libre, placa sin tarea abierta.
> - Errores propuestos: 422 `wms.relocation.no_layout`, 422 `wms.relocation.no_active_profile`, 409 `wms.relocation.proposal_stale` (cambió el inventario o el plano desde que se calculó: se vuelve a calcular), 409 `wms.relocation.already_resolved`. `rejection` de un movimiento: `destination_full`, `storage_class_mismatch`, `destination_blocked`, `handling_unit_has_open_task`.
> - Lo que no cambia: la tarea `Move`, su ejecución en la app Android y sus eventos.
>
> **Criterios de aceptación:**
> - Calcular una propuesta no crea tareas ni mueve nada.
> - Los mismos datos y parámetros dan la misma propuesta (determinista).
> - Con `comfortLevelsOnly` ningún destino queda fuera de los niveles cómodos; con `sameAisleOnly` ninguno cambia de pasillo.
> - Aprobar crea exactamente una tarea `Move` por movimiento válido; repetir con la misma `Idempotency-Key` no crea más.
> - Aprobar una propuesta vencida responde `wms.relocation.proposal_stale` y no crea ninguna tarea.
> - La aprobación queda en auditoría con quién, cuándo y cuántas tareas.
>
> **Fuera de esta rebanada:** recomendación y explicación con IA (8). Aprobar en automático, sin una persona: fuera de la necesidad.
>
> **Habilita:** la tarjeta `[frontend]` de esta rebanada (url en el comentario de esta tarjeta).
>
> **Decisiones pendientes del owner:** ninguna. Aprobadas el 2026-12-06 con las recomendaciones de la necesidad (D1 orden, D3 permisos).

### 1.2 Recorrido de la necesidad (modo Inteligencia, copia literal)

> Modo Inteligencia: indicadores (recorrido por línea, productos de alta rotación mal ubicados, uso de niveles cómodos), «Reubicación de placas · Motor de decisiones» con dos caminos, «Motor de reglas» y «Asistida por IA»; la propuesta con una tarjeta por placa; «Simular en el plano» (las placas viajan del origen al destino; el WMS no cambia); «Aprobar» crea las tareas de movimiento. Analista para preguntar por la bodega.

Decisión de arquitectura aprobada que aplica: «propuestas de reubicación con vencimiento».

### 1.3 Encargo del despachador (copia literal del pedido)

> Escribe el spec y el plan por bloques de la tarjeta de Trello https://trello.com/c/U1uPkBT2 («[backend] WMS reubicación de placas: motor de reglas, propuesta validada y aprobación que crea las tareas»). No implementes código.
> […] La tarjeta trae «Contrato aprobado por el owner»: el spec lo implementa sin desviarse. Si algo obliga a desviarse o falta un dato, decide tú lo más razonable (CLAUDE.md: specs y contratos no piden aprobación) y márcalo explícitamente en una sección «Desviaciones y decisiones del agente» con el motivo. […] No inventes rutas, permisos ni códigos que contradigan el código existente: verifícalos.
> El spec copia literalmente los criterios de aceptación, la línea «Prototipo:» y «Necesidad:» de la tarjeta, y la copia literal del pedido. Incluye: contrato HTTP exacto (DTOs, errores, permisos y sus políticas en AddAuthorization), modelo de datos y migración (el Up no borra datos), definición determinista de rotación/ABC, recorrido, niveles cómodos, alcance y reglas, qué hace «stale», idempotencia, auditoría, y pruebas.
> Ojo: otra sesión trabaja EN PARALELO en el mismo módulo la tarjeta https://trello.com/c/X0SDZwDW […] Ambas crean el permiso/lecturas de intelligence y calculan distancias: diseña para minimizar choques de merge (archivos propios, sin refactorizar lo compartido).

## 2. Lo que hay hoy (verificado en `9f1bec1c6`)

| Pieza | Dónde | Qué dice para este cambio |
| --- | --- | --- |
| Permisos `wms.intelligence.read` / `.manage` | `WmsPermissions.cs:89-92`; definición, lista de `admin` y política en `src/Bootstrapper/QepServiceCollectionExtensions.cs` (~3783, ~5488, ~6179) | **Ya existen** (rebanada 5, commit `6c64aa364`). Esta rebanada **no crea permisos** ni toca `AddAuthorization` ni `CompositionRootTests`: usa las políticas que ya están. `wms.task.manage` también existe con política. |
| Plano | `WarehouseLayout`/`LayoutElement` (`Domain/Warehousing/WarehouseLayout.cs`), `IWarehouseLayoutReadStore` (`GetLayoutAsync`, `ListLocationsAsync`, `ListStockByLocationAsync`), `LayoutBinProjector.Project` (internal, Application) | Sólo lectura (la escritura del plano, rebanada 2, no está en `develop`). Elemento: `x`, `z`, `widthM`, `depthM`, `heightM`, `rotationDeg`, `levels?`, `positions?`. La hoja dibujable trae `elementId`, `level` y `position` (1-based, orden ordinal del código). `LayoutDto.Version` = 0 sin plano. |
| Perfil operativo | `IOperatingProfileRepository.FindActiveAsync`, `OperatingProfileSettings.Overrides.ProductsByClass` (`{ A, B, C }`, nulable) | Una activa por bodega; inmutable. Quien la lea tolera ids que ya no existen (regla de `wms.md`). |
| Placa | `HandlingUnit` (`Domain/Inventory/HandlingUnit.cs`): `Building`, `Active`, `Closed`; `CurrentLocationId` | **Hallazgo:** una placa de recepción se **desarma** al almacenarse (T4b, D-1 opción C: `HandlingUnitPutawayMover.MoveToBinAsync` deja cada clave suelta y `Available` en el bin y el ledger cierra la placa). Las de empaque viajan de la estación al carril (`Stage`). En ubicaciones de almacenamiento o picking **no hay placas con saldo**: hay saldo suelto por `(dueño, variante, lote, estado)`. Ver §11 DV-1. |
| Tarea `Move` | `CreateMoveTask.cs`, `WarehouseTask.CreateMove`, `WarehouseTaskLine.Create(variantId, lotId, status, from, to, quantity)` | Líneas por variante, lote, estado y cantidad, de una ubicación física a otra que admite almacenamiento. Nace publicada (`publish = true`) o planeada; `TaskSourceType.Manual`. Confirmar mueve saldo **suelto** (`StockKey` sin placa). No hay línea `Move` de placa entera (sólo `Stage` y `Putaway` de placa la tienen). Máximo `WarehouseTask.MaxLines = 100`. |
| Numeración y candados de tareas | `IWarehouseTaskRepository.NextNumberAsync` (toma `task-seq`), `IWmsUnitOfWork.LockAsync` | Orden de `wms.md`: documento → … → `task-seq` → placa → saldos. |
| Clase de almacenamiento | `Location.StorageClasses` (`locations.storage_classes`), `VariantLogisticsProfile.StorageClass` (`variant_profiles.storage_class`) | `PutawayRanker.AdmitsClass` (privado): «con clase, una ubicación que lista otras no la admite; sin clase nadie se excluye». |
| Capacidad | `LocationCapacity(MaxWeightKg?, MaxVolumeM3?, MaxUnits?)`; `VariantLogisticsProfile.WeightKg?`, `VolumeM3?` | `null` = sin límite. |
| Historial | `wms.stock_movements` (particionada por mes de `occurred_at`; `reason` texto, `from_location_id`, `variant_id`, `document_line_id`, `reverses_movement_id`) | Índice `IX_stock_movements_tenant_occurred (tenant_id, occurred_at DESC, id DESC)`. Un `Pick` de dos pasos escribe bin → `HANDLING` y `HANDLING` → estación, los dos con motivo `Pick`. Una variante por serie escribe un movimiento por serie. |
| Idempotencia | `IdempotencyKeyFilter` (`RequireIdempotencyKey()`), `IIdempotentRequest`, `IOperationReceipts.Record` | Sin cuerpo, el hash es `método + ruta`. Repetir devuelve la respuesta guardada con **200**. El recibo se escribe antes de `SaveChangesAsync`. |
| Errores con status | `ApiExceptionHandler.cs`: `DomainException` → 422, `ResourceConflictException` → 409, `ResourceNotFoundException` → 404, `RequestForbiddenException` → 403 | Ningún status se arma en el handler. |
| Auditoría | `IWmsAuditRecorder.Record` (atómica), `WmsAuditActions` | `CreateMoveTaskHandler` audita `wms.task.created` con `ownerId`, `number`, `lineCount`. |
| Tiempo real | `WmsUnitOfWork` emite `wmsWarehouseTasksChanged` al guardar tareas | Aprobar no necesita evento propio. |
| Última migración de Wms | `20261207045420_AddOperatingProfile` | La nueva va encima. |

## 3. Diseño

### 3.1 La unidad que se reubica (DV-1)

El contrato habla de «placas», pero el WMS desarma la placa al almacenarla (§2). Lo que de verdad ocupa una posición de una estantería
es **el contenido de una variante de un dueño en una ubicación**: el saldo `Available`, suelto, de `(ubicación, dueño, variante)`, con
todos sus lotes. Ésa es la unidad de un movimiento («la placa física»). Así:

- Una tarea `Move` normal la mueve sin cambios: una línea por lote, `Available`, de la ubicación de origen al destino, con la cantidad
  que había al calcular. **La tarea `Move`, su ejecución en la app Android y sus eventos no cambian** (lo exige el contrato).
- `handlingUnitId` y `handlingUnitCode` van en la respuesta, nulables, y hoy salen **siempre `null`**. Se llenarán el día que el WMS
  guarde placas con saldo en almacenamiento (otra necesidad). La tarjeta de la propuesta muestra la variante y las ubicaciones.
- Lo que la ubicación tenga en otro estado (`Quarantine`, `Damaged`, …) o dentro de una placa no viaja: no es parte de la unidad.

### 3.2 Dónde vive (archivos propios, sin área nueva)

Todo en el área `Warehousing`, como el plano y el perfil (sin área nueva, `WmsLayerTests` no cambia). Archivos nuevos, todos con el
prefijo `Relocation` o `IntelligenceSummary` para no chocar con la rebanada 6:

| Capa | Archivo nuevo | Qué tiene |
| --- | --- | --- |
| Domain `Warehousing/` | `RelocationProposal.cs` | Entidad, `RelocationMove` (hija), enums `RelocationProposalStatus`, `RelocationOrigin`, `RelocationObjective`, `RelocationScope`, record `RelocationRules`, `RelocationMoveLine`, `RelocationMetrics` |
| Domain `Warehousing/` | `RelocationErrorCodes.cs` | Los seis códigos de §5 (clase estática propia, no `WmsErrorCodes`: §3.8) |
| Application `Warehousing/Relocation/` (namespace `Modules.Wms.Application`, como `Layout/`) | `RelocationDtos.cs` | DTOs y requests de §4 |
| | `RelocationPorts.cs` | `IRelocationProposalRepository`, `IRelocationReadStore` y sus records; `RelocationAudit` (recurso y acciones) |
| | `RelocationSnapshot.cs` + `RelocationSnapshotLoader.cs` | La foto de la bodega que leen el resumen, el cálculo y la aprobación (§6.1) |
| | `RelocationGeometry.cs` | Puntos del plano, distancia y niveles cómodos (§6.2, §6.3), puro |
| | `RelocationAbc.cs` | Rotación y clase ABC (§6.4), puro |
| | `RelocationChecks.cs` | Las cuatro reglas que siempre se cumplen y su orden (§6.6), puro |
| | `RelocationPlanner.cs` | El motor de reglas (§6.7), puro |
| | `RelocationMetricsCalculator.cs` | `before`/`after`, `savedMetersPerDay` y el resumen (§6.8, §6.9), puro |
| | `RelocationComposer.cs` | Propuesta + nombres de Catalog → `RelocationProposalDto` |
| | `GetIntelligenceSummary.cs`, `CreateRelocationProposal.cs` (con su validador), `GetRelocationProposal.cs`, `ApproveRelocationProposal.cs`, `DiscardRelocationProposal.cs` | Un caso de uso por archivo |
| Infrastructure `Persistence/` | `RelocationProposalModel.cs`, `RelocationProposalRepository.cs`, `RelocationReadStore.cs`, migración `AddRelocationProposals` | Mapeo, repositorio, SQL de lectura (§7) |
| Api | `RelocationEndpoints.cs` | Las cinco rutas de §4 |

Archivos compartidos que se tocan (una línea o un bloque, sin refactorizar): `WmsDbContext.cs` (`DbSet` y `RelocationProposalModel.Configure`),
`WmsInfrastructureExtensions.cs` (registros), `WmsEndpoints.cs` (`RelocationEndpoints.Map(group);` al **final** de la lista, después de
`ProductivityEndpoints`), `src/Bootstrapper/QepServiceCollectionExtensions.cs` (cinco handlers, en un bloque **justo después de los del
plano**, `GetLayoutBinQuery`, ~1506), `WmsUserReferenceProbe.cs` (dos columnas) y el snapshot de migraciones.

### 3.3 Modelo de datos

**Decisión:** cabecera en una tabla y movimientos en una tabla hija. Los movimientos son inmutables salvo el `task_id`, que se llena al
aprobar; con `jsonb` habría que reescribir el arreglo entero para eso.

#### `wms.relocation_proposals`

| Columna | Tipo | Nota |
| --- | --- | --- |
| `id` | `uuid` PK | v7 |
| `tenant_id` | `uuid NOT NULL` | |
| `warehouse_id` | `uuid NOT NULL` | FK a mano `FK_relocation_proposals_warehouse` → `wms.warehouses(id)` `ON DELETE RESTRICT` (el dominio guarda `Guid`, como `FK_operating_profile_versions_warehouse`; el snapshot no la conoce) |
| `status` | `varchar(16) NOT NULL` | `Draft`, `Approved`, `Discarded`, `Stale` |
| `origin` | `varchar(16) NOT NULL` | `Rules` (la rebanada 8 agrega `AiAssisted` al enum y al `CHECK`) |
| `objective` | `varchar(16) NOT NULL` | `LessTravel`, `Ergonomics`, `Balance` |
| `scope` | `varchar(16) NOT NULL` | `ClassA`, `ClassAB`, `All` |
| `max_moves` | `integer NOT NULL` | `1`–`200` |
| `rules` | `jsonb NOT NULL` | `RelocationRules` serializado (camelCase). `jsonb` porque el catálogo crece: una regla nueva es un `bool` con default `false` y no pide migración |
| `based_on_profile_version` | `integer NOT NULL` | número de la versión activa del perfil al calcular |
| `layout_version` | `bigint NOT NULL` | `warehouse_layouts.version` al calcular |
| `window_from`, `window_to` | `timestamptz NOT NULL` | ventana de rotación (§6.4) |
| `window_days` | `integer NOT NULL` | días efectivos de la ventana (§6.4); `0` si no hubo picking |
| `travel_origin` | `varchar(16) NOT NULL` | `Packing`, `Shipping`, `Dock`, `BuildingCorner` (§6.2) |
| `before`, `after` | `jsonb NOT NULL` | `RelocationMetrics` (`metersPerLine`, `hoursPerDay`, `classAInGoldenZonePct`, cada uno nulable) |
| `valid_count` | `integer NOT NULL` | |
| `created_by` | `uuid NOT NULL` | membresía (`WmsCaller.RequireAsync`) |
| `created_at` | `timestamptz NOT NULL` | |
| `expires_at` | `timestamptz NOT NULL` | `created_at + 24 h` (§6.10) |
| `resolved_by` | `uuid NULL` | membresía de quien aprobó o descartó |
| `resolved_at` | `timestamptz NULL` | aprobada, descartada o marcada vencida |
| `version` | `bigint NOT NULL` | token de concurrencia (`IsConcurrencyToken`) |

`CHECK`s: `CK_relocation_proposals_status` (`status IN ('Draft','Approved','Discarded','Stale')`), `CK_relocation_proposals_origin`
(`origin IN ('Rules')`), `CK_relocation_proposals_objective`, `CK_relocation_proposals_scope`, `CK_relocation_proposals_max_moves`
(`max_moves BETWEEN 1 AND 200`), `CK_relocation_proposals_resolved` (`(status = 'Draft' AND resolved_at IS NULL AND resolved_by IS NULL)
OR (status IN ('Approved','Discarded') AND resolved_at IS NOT NULL AND resolved_by IS NOT NULL) OR (status = 'Stale' AND resolved_at IS NOT
NULL AND resolved_by IS NULL)`).

Índice: `IX_relocation_proposals_warehouse` `(tenant_id, warehouse_id, created_at DESC)` (todas las lecturas van por tenant y bodega).

#### `wms.relocation_moves`

| Columna | Tipo | Nota |
| --- | --- | --- |
| `id` | `uuid` PK | v7 (interno; no viaja) |
| `proposal_id` | `uuid NOT NULL` | FK `FK_relocation_moves_proposal` → `relocation_proposals(id)` `ON DELETE CASCADE` (EF la conoce: es la colección del agregado) |
| `ordinal` | `integer NOT NULL` | orden del motor, desde 1 |
| `owner_id`, `variant_id` | `uuid NOT NULL` | |
| `handling_unit_id` | `uuid NULL` | hoy siempre `null` (§3.1); sin FK |
| `from_location_id`, `to_location_id` | `uuid NOT NULL` | sin FK: la propuesta es historia y una ubicación se puede borrar después |
| `abc_class` | `varchar(1) NOT NULL` | `A`, `B`, `C` |
| `pick_lines` | `integer NOT NULL` | líneas de picking de esa variante desde esa ubicación en la ventana |
| `units` | `numeric(18,6) NOT NULL` | suma de `lines` |
| `lines` | `jsonb NOT NULL` | `[{ lotId, quantity }]` del contenido al calcular, orden por `lotId` (nulo primero). Es lo que crea las líneas de la tarea y lo que se revalida |
| `valid` | `boolean NOT NULL` | |
| `rejection` | `varchar(40) NULL` | uno de los cuatro códigos de §5.2; `CHECK (valid = (rejection IS NULL))` |
| `saved_meters_per_day` | `numeric(12,2) NOT NULL` | |
| `task_id` | `uuid NULL` | la tarea `Move` creada al aprobar; sólo en movimientos válidos de una propuesta `Approved`; sin FK (como el `jsonb` del perfil: no se nombra con FK lo que no se posee) |

Índices: único `IX_relocation_moves_ordinal` `(proposal_id, ordinal)`.

**Retención de usuarios:** `created_by` y `resolved_by` entran en `WmsUserReferenceProbe` (regla de `wms.md`: toda columna nueva con id de
membresía en el esquema `wms`).

**Sin purga en esta rebanada:** cada cálculo escribe una fila. Si el volumen lo pide, una purga de `Discarded`/`Stale` viejas es otra
tarjeta (un worker, no una migración).

### 3.4 Domain

`RelocationProposal`:

- `static CreateDraft(Guid id, Guid tenantId, Guid warehouseId, RelocationObjective, RelocationScope, int maxMoves, RelocationRules,
  int profileVersion, long layoutVersion, DateTimeOffset windowFrom, DateTimeOffset windowTo, int windowDays, string travelOrigin,
  RelocationMetrics before, RelocationMetrics after, IReadOnlyList<RelocationMove> moves, Guid createdBy, DateTimeOffset now)` →
  `Draft`, `Version = 1`, `ExpiresAt = now + Lifetime` (`Lifetime = 24 h`, constante pública), `ValidCount` = movimientos válidos.
  Invariantes (`ArgumentException`: el validador ya frenó antes): `maxMoves` en `1..200`, ordinales consecutivos desde 1, a lo sumo
  `maxMoves` válidos.
- `IsExpired(DateTimeOffset now)` = `Status == Draft && now >= ExpiresAt`.
- `EffectiveStatus(now, long currentLayoutVersion, int? activeProfileVersion)`: `Draft` que venció, o cuyo plano o perfil activo ya no son
  los del cálculo → `Stale`; si no, `Status`. Lo usan las lecturas, que no escriben (§6.10).
- `Approve(Guid by, DateTimeOffset now, IReadOnlyDictionary<int, Guid> taskIdByOrdinal)`: sólo desde `Draft` → `Approved`; fija
  `ResolvedBy/At` y el `TaskId` de cada movimiento válido (uno por ordinal válido, ni uno más ni uno menos: si no, `ArgumentException`);
  `Version++`. Desde otro estado → `InvalidOperationException` (el handler responde antes).
- `Discard(Guid by, DateTimeOffset now)`: desde `Draft` o `Stale` → `Discarded`; `Version++`.
- `MarkStale(DateTimeOffset now)`: sólo desde `Draft` → `Stale`, `ResolvedAt = now`, `ResolvedBy = null`; `Version++`.
- No hay método que cambie parámetros, movimientos ni métricas: un cálculo nuevo es otra propuesta.

`RelocationRules(bool ComfortLevelsOnly, bool SameAisleOnly)`. `RelocationMetrics(decimal? MetersPerLine, decimal? HoursPerDay,
decimal? ClassAInGoldenZonePct)`. `RelocationMoveLine(Guid? LotId, decimal Quantity)`. Los enums se persisten por nombre (un valor nuevo
va al final y al `CHECK`).

### 3.5 Application: puertos

```csharp
public interface IRelocationProposalRepository
{
    void Add(RelocationProposal proposal);
    Task<RelocationProposal?> FindAsync(Guid tenantId, Guid warehouseId, Guid id, CancellationToken ct);          // rastreada, con movimientos
    Task<RelocationProposal?> FindUntrackedAsync(Guid tenantId, Guid warehouseId, Guid id, CancellationToken ct); // para el GET
}

public sealed record RelocationBalanceFact(
    Guid LocationId, Guid OwnerId, Guid VariantId, Guid? LotId, string Status, Guid? HandlingUnitId, decimal OnHand, decimal Reserved);
public sealed record RelocationPickFact(Guid VariantId, Guid LocationId, int Lines, DateTimeOffset FirstAt);
public sealed record RelocationOpenTaskLineFact(Guid FromLocationId, Guid? ToLocationId, Guid? VariantId, Guid? HandlingUnitId);
public sealed record RelocationLocationFact(Guid Id, bool AllowsPicking, IReadOnlyList<string> StorageClasses);
public sealed record RelocationVariantFact(Guid VariantId, string? StorageClass, decimal? WeightKg, decimal? VolumeM3);

/// SQL sin rastreo, una consulta por conjunto (nunca una por ubicación ni por variante), todo por tenant y bodega.
public interface IRelocationReadStore
{
    Task<IReadOnlyList<RelocationBalanceFact>> ListBalancesAsync(Guid tenantId, Guid warehouseId, CancellationToken ct);
    Task<IReadOnlyList<RelocationPickFact>> ListPickLinesAsync(Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
    Task<IReadOnlyList<RelocationOpenTaskLineFact>> ListOpenTaskLinesAsync(Guid tenantId, Guid warehouseId, CancellationToken ct);
    Task<IReadOnlyList<RelocationLocationFact>> ListLocationTraitsAsync(Guid tenantId, Guid warehouseId, CancellationToken ct);
    Task<IReadOnlyList<RelocationVariantFact>> ListVariantTraitsAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct);
    Task<IReadOnlyList<Guid>> ListHandlingUnitLocationsAsync(Guid tenantId, Guid warehouseId, CancellationToken ct); // DV-19
}
```

`IWarehouseLayoutReadStore` y `LayoutBinProjector` se **reusan sin cambios** (plano, ubicaciones, saldos por ubicación, hojas con
elemento, nivel y posición). `IOperatingProfileRepository.FindActiveAsync`, `IWarehouseTaskRepository.NextNumberAsync`,
`IVariantProfileRepository.GetOrCreateDefaultAsync` e `IWmsCatalogReader.GetVariantsAsync` también, sin cambios.

`RelocationAudit` (en `RelocationPorts.cs`): `Resource = "wms.relocation_proposal"`, `Created = "wms.relocation.created"`,
`Approved = "wms.relocation.approved"`, `Discarded = "wms.relocation.discarded"`. `wms.task.created` sale de `WmsAuditActions.TaskCreated`
(existente).

### 3.6 Api

`RelocationEndpoints.cs` (§4). Las rutas cuelgan del grupo `/api/v1/tenants/{tenantId:guid}/wms` de `WmsEndpoints`.

### 3.7 Bootstrapper

Cinco handlers, uno por uno, en un bloque con el comentario «Spec 2026-12-07 (reubicación de placas)», después de los del plano. El
validador entra por `AddValidatorsFromAssemblyContaining` (ya existe). **Sin** `PermissionDefinition`, lista de `admin` ni políticas
nuevas: las de `wms.intelligence.read`, `wms.intelligence.manage` y `wms.task.manage` ya están en `AddAuthorization`.

### 3.8 Convivencia con la rebanada 6 (X0SDZwDW, en paralelo)

- **Permisos:** ninguna de las dos los crea; ya existen (§2). No se toca `CompositionRootTests`.
- **Distancias:** esta rebanada calcula las suyas en `RelocationGeometry.cs`, propio. **No** se extrae ni se comparte una calculadora con
  la simulación de picking mientras las dos ramas están abiertas. Si al cerrar ambas hay dos modelos de distancia, unificarlos es otra
  tarjeta (se nombra en el cierre).
- **Códigos y auditoría:** en clases propias (`RelocationErrorCodes`, `RelocationAudit`), no al final de `WmsErrorCodes` ni de
  `WmsAuditActions`, donde las dos ramas agregarían líneas en el mismo sitio.
- **Rutas:** las de esta rebanada viven en `RelocationEndpoints.cs`; las de la 6 cuelgan de `operating-profile` (su archivo).
- **Migración:** la 6 no persiste nada (su contrato). Si alguna rama mergea antes una migración de Wms, la otra **borra la suya, trae
  `develop` y la genera encima** (no se fusiona el snapshot a mano; `TheModelHasNoChangesPendingAMigration` lo vigila) y reescribe la FK
  a mano.
- **Bloques compartidos** (registros de handlers, `WmsEndpoints`, `WmsInfrastructureExtensions`): si chocan, se conservan los dos bloques.

## 4. Contrato HTTP

Base `/api/v1/tenants/{tenantId}/wms`. Todas las rutas: `RequireAuthorization(política)` **y** `WmsAuthorization.EnsureAsync` en el
handler con `warehouseId` antes de cualquier repositorio; bodega ajena o inexistente (`IWarehouseRepository.ExistsAsync` falso) → 403
`authorization.denied`, nunca 404; con `wms` apagado, 403 (la máscara de entitlements frena antes del handler, como en todo WMS).

| Ruta | Política (ya existe) | Filtro | Respuesta |
| --- | --- | --- | --- |
| `GET /warehouses/{warehouseId:guid}/intelligence/summary` | `wms.intelligence.read` | — | 200 `IntelligenceSummaryDto` |
| `POST /warehouses/{warehouseId:guid}/relocation-proposals` | `wms.intelligence.manage` | `RequireIdempotencyKey()` | 201 `RelocationProposalDto`, `Location: /api/v1/tenants/{t}/wms/warehouses/{w}/relocation-proposals/{id}`; repetida con la misma clave y cuerpo, 200 con la respuesta guardada |
| `GET /warehouses/{warehouseId:guid}/relocation-proposals/{id:guid}` | `wms.intelligence.read` | — | 200 `RelocationProposalDto` |
| `POST /warehouses/{warehouseId:guid}/relocation-proposals/{id:guid}/approve` | `wms.intelligence.manage` **y** `wms.task.manage` (`.RequireAuthorization(IntelligenceManage, TaskManage)`: ASP.NET exige las dos) | `RequireIdempotencyKey()` (sin cuerpo: el hash es método + ruta) | 200 `RelocationProposalDto` (`Approved`, con `taskId` por movimiento válido); repetida con la misma clave, 200 guardado |
| `POST /warehouses/{warehouseId:guid}/relocation-proposals/{id:guid}/discard` | `wms.intelligence.manage` | — | 200 `RelocationProposalDto` (`Discarded`) |

`.Produces`/`.ProducesProblem` con 403, 404, 409, 412, 422 y 428 donde apliquen.

### 4.1 Cuerpo de `POST …/relocation-proposals`

```csharp
public sealed record CreateRelocationProposalRequest(
    string? Objective, string? Scope, int? MaxMoves, RelocationRulesRequest? Rules) : IIdempotentRequest;
public sealed record RelocationRulesRequest(bool? ComfortLevelsOnly, bool? SameAisleOnly);
```

`CreateRelocationProposalValidator` (FluentValidation → 422 `validation.failed` con el mapa `errors`; claves por nombre de propiedad,
como el resto de los validadores del módulo):

| Clave | Regla | Mensaje |
| --- | --- | --- |
| `Objective` | obligatorio; nombre exacto de `LessTravel`, `Ergonomics`, `Balance` | «Elige un objetivo: LessTravel, Ergonomics o Balance.» |
| `Scope` | obligatorio; `ClassA`, `ClassAB`, `All` | «Elige un alcance: ClassA, ClassAB o All.» |
| `MaxMoves` | obligatorio; `1`–`200` | «El máximo de movimientos va de 1 a 200.» |

`rules` ausente o `null` = las dos en `false`; un campo ausente dentro de `rules` = `false`.

### 4.2 `RelocationProposalDto`

Motivo BFF escrito en el DTO: la tarjeta de cada placa, la simulación en el plano y los indicadores antes/después se dibujan sin cruzar
con otra lectura ni calcular nada.

```csharp
public sealed record RelocationProposalDto(
    Guid Id,
    string Status,                          // efectivo (§6.10): un Draft vencido o con plano/perfil cambiado sale Stale
    string Origin,                          // Rules
    RelocationParamsDto Params,
    RelocationRulesDto Rules,
    IReadOnlyList<RelocationMoveDto> Moves, // en el orden del motor; válidos e inválidos mezclados
    int ValidCount,
    RelocationMetricsDto Before,
    RelocationMetricsDto After,
    int BasedOnProfileVersion,
    DateTimeOffset ExpiresAt,
    // Agregados (DV-3):
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    int WindowDays,
    string TravelOrigin);

public sealed record RelocationParamsDto(string Objective, string Scope, int MaxMoves);
public sealed record RelocationRulesDto(bool ComfortLevelsOnly, bool SameAisleOnly);   // las dos siempre, aunque el cuerpo no las mandara
public sealed record RelocationMetricsDto(decimal? MetersPerLine, decimal? HoursPerDay, decimal? ClassAInGoldenZonePct);

public sealed record RelocationMoveDto(
    Guid? HandlingUnitId,        // hoy siempre null (§3.1)
    string? HandlingUnitCode,    // hoy siempre null (§3.1)
    string? VariantName,         // de Catalog; null si la variante ya no existe
    Guid FromLocationId,
    Guid ToLocationId,
    bool Valid,
    string? Rejection,           // destination_full | storage_class_mismatch | destination_blocked | handling_unit_has_open_task | null
    decimal SavedMetersPerDay,   // 2 decimales; puede ser 0 o negativo con Ergonomics y Balance (§6.8)
    // Agregados (DV-3):
    Guid VariantId,
    string? ProductName,
    string FromLocationCode,
    string ToLocationCode,
    decimal Units,
    string AbcClass,
    Guid? TaskId);               // la tarea Move creada al aprobar; null antes y en los inválidos
```

### 4.3 `IntelligenceSummaryDto`

Motivo BFF: el modo Inteligencia pinta estos indicadores tal cual; las colecciones de tamaño fijo viajan completas, incluso en cero.

```csharp
public sealed record IntelligenceSummaryDto(
    DateTimeOffset From, DateTimeOffset To, int WindowDays,     // ventana de rotación (§6.4)
    int? BasedOnProfileVersion,                                  // null sin perfil activo: el resumen no lo exige (§6.9)
    long LayoutVersion,
    string TravelOrigin,
    decimal? MetersPerLine,                                      // recorrido por línea; null sin picking en la ventana
    decimal? HoursPerDay,
    IntelligenceClassADto ClassA,
    IntelligenceComfortDto ComfortLevels,
    IReadOnlyList<IntelligenceAisleDto> Aisles,
    IReadOnlyList<IntelligenceAnomalyDto> Anomalies);            // siempre los cinco códigos de §6.9, en ese orden

public sealed record IntelligenceClassADto(int Variants, int Misplaced, decimal? InGoldenZonePct);
public sealed record IntelligenceComfortDto(int Bins, int OccupiedBins, decimal OccupiedPct, decimal? PickLinesPct);
public sealed record IntelligenceAisleDto(Guid? AisleLocationId, string? Code, int PickLines, decimal? MetersPerLine, decimal MetersPerDay, decimal SharePct);
public sealed record IntelligenceAnomalyDto(string Code, int Count, IReadOnlyList<Guid> SampleLocationIds); // muestra ≤ 20, por path
```

## 5. Errores

### 5.1 De la API

| Status | Código | Cuándo | Origen |
| --- | --- | --- | --- |
| 403 | `authorization.denied` | tenant, permiso (cualquiera de los dos al aprobar, o el alcance por dueño de `wms.task.manage`: §6.11), bodega ajena o inexistente | existente |
| 422 | `validation.failed` | cuerpo de §4.1 | existente |
| 422 | `wms.relocation.no_layout` | la bodega no tiene plano (`LayoutDto.Building == null`): crear una propuesta **y** el resumen | contrato |
| 422 | `wms.relocation.no_active_profile` | crear una propuesta sin versión activa del perfil | contrato |
| 404 | `wms.relocation.proposal_not_found` | `GET`, `approve`, `discard` de un id que no es una propuesta de **esa** bodega del tenant (la bodega ya pasó el 403) | **nuevo, DV-4** |
| 409 | `wms.relocation.proposal_stale` | aprobar una propuesta vencida o que ya no se puede cumplir (§6.10) | contrato |
| 409 | `wms.relocation.already_resolved` | aprobar una `Approved`/`Discarded`; descartar una `Approved`/`Discarded` | contrato |
| 428 | `wms.idempotency_key_required` | crear o aprobar sin clave UUID | existente |
| 409 | `wms.idempotency_key_reused` | misma clave con otro cuerpo (o otra ruta) | existente |
| 412 | `concurrency.conflict` | escritura fuera del candado (`version`) | existente |

`no_layout` y `no_active_profile` son `WmsDomainException` (422); `proposal_stale` y `already_resolved`, `ResourceConflictException`
(409); `proposal_not_found`, `ResourceNotFoundException` (404). Mensajes en español con tuteo: «Esta bodega todavía no tiene plano:
dibújalo en el editor antes de calcular.», «Activa un perfil operativo de la bodega antes de calcular.», «No encontramos esa propuesta en
esta bodega.», «La bodega cambió desde que se calculó la propuesta: vuelve a calcularla.», «Esta propuesta ya se aprobó o se descartó.».

### 5.2 `rejection` de un movimiento (las reglas que siempre se cumplen)

| Código | Regla del contrato | Cuándo (§6.6) |
| --- | --- | --- |
| `handling_unit_has_open_task` | placa sin tarea abierta | el contenido de origen tiene saldo apartado (`reserved > 0`) o una línea abierta de una tarea abierta lo toca |
| `destination_blocked` | destino activo | el destino no está `Active` (bloqueado o en conteo) o una línea abierta de una tarea abierta sale de él o va a él |
| `storage_class_mismatch` | clase compatible | el destino lista clases de almacenamiento y no la de la variante |
| `destination_full` | capacidad y destino libre | el destino tiene saldo (cualquier estado) o una placa no cerrada, o el contenido no cabe por unidades, peso o volumen |

## 6. Reglas y cálculos

Todo lo de esta sección es puro (sin base), determinista y probado con pruebas unitarias. Decimales con `MidpointRounding.AwayFromZero`;
órdenes con desempate total (código o ruta con `StringComparer.Ordinal` y, al final, el `Guid`).

### 6.1 La foto (`RelocationSnapshotLoader`)

Una sola lectura para el resumen, el cálculo y la revalidación al aprobar, en este orden: plano (`GetLayoutAsync`; sin edificio →
`no_layout`), ubicaciones (`ListLocationsAsync`), saldos por ubicación (`ListStockByLocationAsync`), hojas con
`LayoutBinProjector.Project`, y de `IRelocationReadStore` los saldos, el picking de la ventana, las líneas abiertas, los rasgos de las
ubicaciones, los de las variantes con saldo y las ubicaciones con una placa no cerrada (DV-19). Nueve consultas por conjunto, sin importar
cuántas ubicaciones haya; la décima es el perfil activo.

**Ubicación candidata** (origen o destino): hoja dibujable de `Kind = Bin`, no virtual, `Role` `Storage` o `Picking`, `AllowsStorage`.
Muelles, estaciones, carriles, `HANDLING` y cuarentena nunca son origen ni destino.

**Contenido** = `(ubicación candidata, dueño, variante)` con las filas de saldo `Available` y sin placa (`handling_unit_id IS NULL`) con
`on_hand > 0`. `lines` = esas filas (`lotId`, `on_hand`), `units` = su suma, `reserved` = suma de su `reserved`.

### 6.2 Recorrido

Modelo explicable, sin sentido de circulación ni obstáculos (la geometría no los tiene: verificado en la tarjeta de la rebanada 6):

1. **Centro de un elemento:** `(x + widthM/2, z + depthM/2)`. Se toma `(x, z)` como la esquina del elemento sin girar y el giro
   (`rotationDeg`, sobre el eje vertical) alrededor del centro (DV-6). Todo en `RelocationGeometry.CenterOf`, para cambiarlo en un sitio si la
   rebanada 2 fija otra convención.
2. **Punto de una hoja:** en un `Rack`, sobre el eje largo: desplazamiento local `u = ((position − 0.5) / P − 0.5) × widthM`, con
   `P = element.Positions` o, si es nulo, la mayor `position` de las hojas de ese elemento en ese nivel; `v = 0`; se gira `(u, v)` por
   `rotationDeg` y se suma al centro. En una `Zone` o un `Dock`, el centro del elemento. Giros múltiplos de 90° se calculan exactos; otros
   con `Math.Cos`/`Math.Sin`, y las coordenadas se redondean a milímetros (así el resultado no depende de la plataforma).
3. **Origen del recorrido** (`travelOrigin`), primero que exista: las hojas dibujables con `Role = Packing` (`Packing`); con `Role =
   Shipping` (`Shipping`); los elementos `Dock` (`Dock`); la esquina del edificio `(0, 0)` (`BuildingCorner`).
4. **Distancia de una ubicación** `d(b)`: la menor distancia rectilínea (`|Δx| + |Δz|`) del punto de la hoja a un punto de origen, en
   metros con 3 decimales.
5. **Viaje por línea** `trip(b) = 2 × d(b)` (ida y vuelta, un pedido a la vez).

### 6.3 Niveles cómodos (y «zona dorada»)

- **Nivel de una hoja:** el de `LayoutBinProjector` (1-based; sin ancestro `Level`, 1).
- **Altura de la base del nivel:** `(level − 1) × H / N`, con `H = element.HeightM` y `N = element.Levels` o, si es nulo, el mayor
  nivel de las hojas de ese elemento.
- **Cómodo** si esa base está por debajo de `ComfortMaxBaseHeightM = 1.6 m` (se alcanza de pie, sin escalera ni montacargas). En una
  `Zone` (piso) toda hoja es cómoda. Ejemplos: estantería de 2 m con 5 niveles → niveles 1 a 4; rack de 6 m con 4 niveles → 1 y 2.
- **Zona dorada** = niveles cómodos (una sola definición: `classAInGoldenZonePct` y «uso de niveles cómodos» miden lo mismo, DV-7).

### 6.4 Rotación y clase ABC

- **Ventana:** `from = now − 90 días`, `to = now` (UTC, igual que `facts` del perfil, M-7 de la rebanada 5).
- **Línea de picking:** un `Pick` que sacó la variante de una ubicación de la bodega. SQL (§7.2): movimientos con `reason = 'Pick'`,
  `reverses_movement_id IS NULL`, `occurred_at` en la ventana, cuyo `from_location_id` es una ubicación de la bodega con `role <>
  'Handling'` (descarta la entrega `HANDLING` → estación). Se cuenta `count(DISTINCT coalesce(document_line_id, id))`: una línea de tarea
  tomada en varias veces o con N series cuenta una vez.
- **Rotación** de un contenido `L(v, b)` = líneas de esa variante desde esa ubicación; de una variante `L(v)` = la suma en la bodega
  (incluidas las ubicaciones fuera del plano).
- **Días efectivos** `windowDays = clamp(ceil((to − primera línea) / 1 día), 1, 90)`; sin líneas, `0` y las métricas de recorrido salen
  `null`.
- **Clase:** las variantes con saldo en la bodega o con líneas, ordenadas por `L(v)` descendente y después por `variantId`.
  - Si el perfil activo trae `overrides.productsByClass = { a, b, c }`: las primeras `a` con `L(v) > 0` son `A`, las siguientes `b` son
    `B`, el resto `C` (el supervisor corrigió cuántos productos hay en cada clase en el paso 2 del asistente).
  - Si no: la regla de la rebanada 5 (M-9) sobre líneas de picking: con `acumulado` = la participación de las anteriores en el total de
    líneas, `A` si `acumulado < 80 %`, `B` si `< 95 %`, `C` en otro caso.
  - `L(v) = 0` es siempre `C`.
- **Alcance:** `ClassA` → orígenes de clase `A`; `ClassAB` → `A` o `B`; `All` → todos.

### 6.5 Reglas del supervisor (`rules`, se prenden y se apagan)

| Regla | Efecto sobre los destinos |
| --- | --- |
| `comfortLevelsOnly` | sólo destinos cómodos (§6.3) |
| `sameAisleOnly` | sólo destinos con el **mismo** ancestro `Aisle` que el origen; un origen sin ancestro `Aisle` no se mueve |

Catálogo cerrado en esta rebanada: dos. Una regla nueva es un `bool` más en `RelocationRules`, `RelocationRulesRequest` y
`RelocationRulesDto` (default `false`), sin migración.

### 6.6 Reglas que siempre se cumplen (`RelocationChecks`, no se apagan)

Se evalúan en este orden; la primera que falla da el `rejection`:

1. **Origen** (`CheckSource`): `reserved > 0`, o existe una línea `Open` de una tarea en estado distinto de `Done`/`Cancelled` con
   (`from_location_id = b` y (`variant_id = v` o `handling_unit_id` no nulo)) o (`to_location_id = b` y `variant_id = v`) →
   `handling_unit_has_open_task`.
2. **Destino** (`CheckTarget`):
   1. `Status ≠ Active`, o una línea abierta de una tarea abierta tiene `from_location_id = t` o `to_location_id = t` →
      `destination_blocked`.
   2. La variante tiene `storage_class` y el destino lista clases sin ella (comparación sin mayúsculas y recortada, la misma de
      `PutawayRanker`) → `storage_class_mismatch`.
   3. El destino tiene saldo (`on_hand ≠ 0` en cualquier estado) o una placa no cerrada, o `MaxUnits < units`, o (`MaxWeightKg` y
      `WeightKg` conocidos y `MaxWeightKg < units × WeightKg`), o lo mismo con volumen → `destination_full`.

La misma función corre al calcular y al revalidar en la aprobación: una sola definición de «válido».

### 6.7 El motor (`RelocationPlanner.Plan(snapshot, params)`)

**Orígenes:** los contenidos con `L(v, b) > 0`, de una clase dentro del alcance, con a lo sumo `WarehouseTask.MaxLines` (100) lotes y,
con `Ergonomics`, que **no** estén en un nivel cómodo. Orden: clase (`A`, `B`, `C`), `L(v, b)` descendente, `d(b)` descendente, `path`
de la ubicación, `variantId`, `ownerId`.

**Destinos posibles de un origen `s`:** ubicación candidata (§6.1) distinta de `s`, con el mismo `AllowsPicking` que `s` (un bin de
picking no se manda a reserva ni al revés: la asignación de salidas sólo toma de `allows_picking`), que cumpla `rules` (§6.5), que no sea
el destino ni el origen de un movimiento **válido** anterior de la misma propuesta (sin cadenas ni intercambios: cada tarea es
independiente y su orden no importa), y que **mejore** según el objetivo:

| Objetivo | Mejora si | Orden de los destinos |
| --- | --- | --- |
| `LessTravel` | `d(t) < d(s)` | `d(t)` ascendente, cómodo primero, `path`, id |
| `Ergonomics` | `t` es cómodo (y `s` no lo es) | `d(t)` ascendente, `path`, id |
| `Balance` | `carga(pasillo(t)) + L(v, s) < carga(pasillo(s))` | `carga(pasillo(t))` ascendente, cómodo primero, `d(t)` ascendente, `path`, id |

`carga(pasillo)` = suma de `L` de los contenidos de las ubicaciones con ese ancestro `Aisle` (las que no tienen pasillo forman un grupo
propio); se actualiza después de cada movimiento válido. Con `sameAisleOnly`, `Balance` no produce movimientos (lo dice el resultado: cero
movimientos, no un error).

**Para cada origen, en orden:**

1. Si no tiene destinos posibles, no genera nada.
2. Si `CheckSource` falla: un movimiento **inválido** con ese `rejection` y `toLocationId` = el primer destino posible.
3. Si no: el primer destino posible que pasa `CheckTarget` da un movimiento **válido**; si ninguno pasa, un movimiento **inválido** con
   el `rejection` del primer destino posible (lo que impide la mejor mejora: «la ubicación ideal está llena»).

**Topes:** se detiene cuando hay `maxMoves` válidos. Los inválidos se listan hasta `maxMoves` (los siguientes se descartan sin cortar
la búsqueda de válidos). La lista sale en el orden del recorrido, con `ordinal` desde 1: a lo sumo `2 × maxMoves`.

Ningún paso usa el reloj, el azar ni el orden de lectura de la base: la misma foto y los mismos parámetros dan los mismos movimientos
(criterio 2; la prueba baraja la entrada).

### 6.8 Antes y después (`RelocationMetricsCalculator`)

Sobre los contenidos en ubicaciones candidatas dibujables (lo que no está en el plano no se puede medir; el resumen lo cuenta en
`BinsOffLayout`):

- `metersPerLine = Σ L(v,b) × trip(b) / Σ L(v,b)`, 2 decimales.
- `hoursPerDay = (Σ L(v,b) × trip(b) / windowDays) / WalkingSpeedMps / 3600`, con `WalkingSpeedMps = 1.0`, 2 decimales.
- `classAInGoldenZonePct = 100 × (contenidos de clase A en nivel cómodo) / (contenidos de clase A)`, 1 decimal.
- Sin líneas, las dos primeras son `null`; sin contenidos de clase A, la tercera es `null`.
- `after`: lo mismo con cada movimiento **válido** aplicado (el contenido pasa de `s` a `t`).
- `savedMetersPerDay` de un movimiento = `L(v, s) × (trip(s) − trip(t)) / windowDays`, 2 decimales. Con `LessTravel` siempre es
  positivo; con `Ergonomics` y `Balance` puede ser cero o negativo (se acepta recorrer un poco más por ergonomía o reparto, y se muestra).

### 6.9 Resumen (`GET …/intelligence/summary`)

Misma foto y mismas fórmulas que `before`, sin perfil obligatorio (con perfil activo usa su `productsByClass`; sin él, 80/95 y
`basedOnProfileVersion: null`, DV-8). Sin plano, 422 `wms.relocation.no_layout`. No escribe.

- `classA`: `variants` = variantes de clase `A`; `misplaced` = variantes `A` con algún contenido fuera de nivel cómodo o con `d(b)`
  mayor que la mediana de `d` de las ubicaciones candidatas dibujables de picking (`AllowsPicking`) (si la cantidad es par, la menor de
  las dos centrales); `inGoldenZonePct` = la de §6.8.
- `comfortLevels`: `bins` = ubicaciones candidatas dibujables cómodas; `occupiedBins` = las que tienen saldo; `occupiedPct`
  (1 decimal, `0` si `bins = 0`); `pickLinesPct` = % de las líneas de la ventana que salieron de ellas (`null` sin líneas).
- `aisles`: uno por ancestro `Aisle` con ubicaciones candidatas dibujables, en orden ordinal del código, más uno con `aisleLocationId:
  null` y `code: null` si hay ubicaciones sin pasillo; `pickLines`, `metersPerLine` (`null` sin líneas), `metersPerDay` (`Σ L×trip /
  windowDays`, `0` sin líneas), `sharePct` de las líneas (1 decimal).
- `anomalies`, siempre estos cinco, en este orden (el texto lo pone el frontend por código):

| Código | Cuenta |
| --- | --- |
| `OverCapacity` | ubicaciones con `MaxUnits` y unidades (todos los estados) por encima |
| `StorageClassMismatch` | contenidos en una ubicación que lista clases sin la de su variante |
| `StockInBlockedLocation` | ubicaciones `Blocked` con saldo |
| `IdleInComfortLevels` | contenidos en un nivel cómodo con `L(v, b) = 0` en la ventana |
| `BinsOffLayout` | ubicaciones `Storage`/`Picking` físicas con saldo y sin elemento en el plano (no entran en ningún cálculo de recorrido) |

### 6.10 Vencimiento y «stale»

Una propuesta `Draft` deja de poder aprobarse si pasa cualquiera de estas:

1. `now >= expiresAt` (`created_at + 24 h`).
2. La versión del plano ya no es `layout_version`.
3. La versión activa del perfil ya no es `based_on_profile_version` (o ya no hay activa).
4. Para algún movimiento **válido**: el contenido de origen ya no tiene exactamente las mismas `lines` (mismos lotes y cantidades), o
   falla `CheckSource`; o el destino ya no es ubicación candidata, falla `CheckTarget` o cambió su `AllowsPicking`.

Lecturas (`GET` de la propuesta): calculan 1 a 3 (dos lecturas baratas: plano y perfil activo) y responden `status: "Stale"` **sin
escribir** (regla del módulo: un `GET` no escribe). La 4 sólo la revisa la aprobación (necesita la foto entera).

Aprobación: si pasa cualquiera de las cuatro, la propuesta queda `Stale` (`MarkStale`, se confirma la transacción) y responde 409
`wms.relocation.proposal_stale` **sin crear ninguna tarea** (criterio 5). Los movimientos inválidos no se revalidan.

### 6.11 Aprobar (`ApproveRelocationProposalHandler`)

1. `EnsureAsync` de `wms.intelligence.manage` y de `wms.task.manage` (bodega), `ExistsAsync` (403), membresía de quien llama
   (`WmsCaller.RequireAsync`).
2. `GetOrCreateDefaultAsync` del perfil de cada variante de los movimientos válidos (P-8, como `CreateMoveTask`), **antes** de la
   transacción.
3. Transacción; `LockAsync($"relocation-proposal:{id:N}")`; **después** `FindAsync` (rastreada). `null` → 404.
4. `Approved`/`Discarded` → 409 `already_resolved`. `Stale` → 409 `proposal_stale`.
5. Foto nueva (§6.1) y §6.10. Si está vencida: `MarkStale`, `SaveChangesAsync`, 409 `proposal_stale`.
6. Por cada dueño distinto de los movimientos válidos, `EnsureAsync(TaskManage, ownerId, warehouseId)` (alcance por dueño, como
   `CreateMoveTaskHandler`).
7. Numera la primera tarea (`NextNumberAsync` toma `task-seq`) y **con `task-seq` tomado** vuelve a leer las líneas abiertas
   (`ListOpenTaskLinesAsync`) y repite `CheckSource`/el punto 1 de `CheckTarget` sobre los válidos: otra tarea creada entre el paso 5 y el
   7 ya no puede colarse. Si ahora falla, 409 `proposal_stale` **sin** persistir (se deshace: carrera rara, el siguiente intento la marca).
8. Por cada movimiento válido, en orden de `ordinal`: `WarehouseTask.CreateMove(tenant, number, warehouseId, new OwnerId(owner),
   priority: null, dueAt: null, note: "Reubicación aprobada en Warehouse Studio", lines, assignTo: null, publish: true, createdBy: member,
   now)`, con `lines` = una `WarehouseTaskLine.Create(variant, lot, Available, from, to, quantity)` por cada `RelocationMoveLine`;
   `tasks.Add`; auditoría `wms.task.created` (la misma de `CreateMoveTaskHandler`, más `relocationProposalId`). Cada tarea siguiente numera
   con `NextNumberAsync`.
9. `proposal.Approve(member, now, taskIdByOrdinal)`; auditoría `wms.relocation.approved`; `FlushAsync`; compone la respuesta;
   `receipts.Record(dto)`; `SaveChangesAsync`. `WmsUnitOfWork` emite `wmsWarehouseTasksChanged` como con cualquier tarea.

Una propuesta con `validCount = 0` se aprueba sin crear tareas (queda `Approved`, auditoría con `taskCount: 0`): no hay código para
negarlo y la pantalla puede deshabilitar el botón.

Orden de candados: `relocation-proposal` → `task-seq`. No toca placas ni saldos (crear una `Move` no aparta stock: DA-26, lo valida el
ledger al confirmar).

### 6.12 Crear y descartar

**Crear** (`CreateRelocationProposalHandler`): `EnsureAsync(IntelligenceManage)` → validador → `ExistsAsync` (403) → membresía → foto
(`no_layout`) → perfil activo (`no_active_profile`) → `RelocationPlanner` → métricas → `RelocationProposal.CreateDraft` → `Add` →
auditoría `wms.relocation.created` → `FlushAsync` → compone → `receipts.Record` → `SaveChangesAsync`. Sin candado: sólo inserta. No
llama al ledger ni a repositorios de tareas (criterio 1).

**Descartar** (`DiscardRelocationProposalHandler`): `EnsureAsync(IntelligenceManage)` → `ExistsAsync` → membresía → transacción →
`LockAsync($"relocation-proposal:{id:N}")` → `FindAsync` (404) → `Approved`/`Discarded` → 409 `already_resolved` → `Discard` →
auditoría `wms.relocation.discarded` → `SaveChangesAsync`. `Draft` y `Stale` se descartan. Sin `Idempotency-Key` (contrato): repetir da
409 `already_resolved`, que la pantalla trata como hecho.

### 6.13 Idempotencia

- Crear y aprobar: IK con `RequireIdempotencyKey()`; recibo con `IOperationReceipts.Record` antes de `SaveChangesAsync`. Repetir con la
  misma clave y cuerpo devuelve la respuesta guardada con 200 y no crea otra propuesta ni otra tarea (criterio 4). Dos aprobaciones con
  claves distintas: el candado `relocation-proposal` las serializa y la segunda ve `Approved` → 409 `already_resolved`.
- Un 409 `proposal_stale` no deja recibo: reintentar con la misma clave vuelve a responder 409 (la propuesta ya está `Stale`).

## 7. Infrastructure

### 7.1 Mapeo y repositorio

`RelocationProposalModel.Configure` (patrón `OperatingProfileModel` y `WarehouseTaskModel`): las dos tablas de §3.3, enums como texto,
`rules`/`before`/`after`/`lines` con `HasConversion` a `jsonb` (`JsonSerializerDefaults.Web`, `ValueComparer` por JSON serializado; leer
tolera propiedades desconocidas), los `CHECK`, índices, `HasMany` de movimientos con campo de respaldo y `CASCADE`, `Version` como token.
Constantes de nombres (`WarehouseForeignKey`). `RelocationProposalRepository`: todo por `tenantId` **y** `warehouseId`.

### 7.2 `RelocationReadStore` (SQL por nombre de columna, tablas del propio esquema `wms`)

```sql
-- Saldos de la bodega
SELECT location_id, owner_id, variant_id, lot_id, status, handling_unit_id, on_hand, reserved
FROM wms.stock_balances WHERE tenant_id = @t AND warehouse_id = @w AND on_hand <> 0;

-- Líneas de picking por variante y ubicación (la ventana poda particiones)
SELECT m.variant_id, m.from_location_id AS location_id,
       count(DISTINCT coalesce(m.document_line_id, m.id))::int AS lines, min(m.occurred_at) AS first_at
FROM wms.stock_movements m JOIN wms.locations l ON l.id = m.from_location_id
WHERE m.tenant_id = @t AND m.reason = 'Pick' AND m.reverses_movement_id IS NULL
  AND m.occurred_at >= @from AND m.occurred_at < @to
  AND l.warehouse_id = @w AND l.role <> 'Handling'
GROUP BY m.variant_id, m.from_location_id;

-- Líneas abiertas de tareas abiertas
SELECT tl.from_location_id, tl.to_location_id, tl.variant_id, tl.handling_unit_id
FROM wms.task_lines tl JOIN wms.tasks t ON t.id = tl.task_id
WHERE t.tenant_id = @t AND t.warehouse_id = @w AND t.status NOT IN ('Done','Cancelled') AND tl.line_status = 'Open';

-- Rasgos de las ubicaciones
SELECT id, allows_picking, storage_classes FROM wms.locations WHERE tenant_id = @t AND warehouse_id = @w;

-- Ubicaciones con una placa no cerrada, aunque esté vacía (DV-19)
SELECT DISTINCT current_location_id FROM wms.handling_units
WHERE tenant_id = @t AND warehouse_id = @w AND status <> 'Closed' AND current_location_id IS NOT NULL;

-- Rasgos de las variantes con saldo
SELECT variant_id, storage_class, weight_kg, volume_m3 FROM wms.variant_profiles WHERE tenant_id = @t AND variant_id = ANY(@ids);
```

El implementador confirma cada nombre de columna contra el modelo (`WarehouseTaskModel`, `WmsDbContext`, `InventoryLedgerModel`) y la
prueba `TheReadStoreReadsTheMigratedSchema` lo amarra: renombrar una columna compila y rompe. Índices que sirven: `IX_stock_balances_*`,
`IX_stock_movements_tenant_occurred`, los de `tasks`/`task_lines`. **Sin índice nuevo.**

### 7.3 Otros

- `WmsDbContext`: `DbSet<RelocationProposal> RelocationProposals` y `RelocationProposalModel.Configure(modelBuilder)`.
- `WmsInfrastructureExtensions`: `IRelocationProposalRepository`, `IRelocationReadStore`, `RelocationSnapshotLoader`,
  `RelocationComposer` (scoped).
- `WmsUserReferenceProbe`: `OR EXISTS (SELECT 1 FROM wms.relocation_proposals WHERE created_by = ANY({membershipIds}) OR resolved_by =
  ANY({membershipIds}))` y el resumen nombra las dos columnas.
- `WmsUnitOfWork`: sin cambios (el 412 por `version` ya lo traduce).

## 8. Migración `AddRelocationProposals` (aditiva)

```powershell
dotnet ef migrations add AddRelocationProposals --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations
```

Va después de `20261207045420_AddOperatingProfile` (si `develop` trae otra antes del merge: §3.8).

`Up` (sólo crea): `CREATE TABLE wms.relocation_proposals` y `wms.relocation_moves` con columnas, `CHECK`s, índices y
`FK_relocation_moves_proposal`; a mano, `migrationBuilder.AddForeignKey("FK_relocation_proposals_warehouse", …, principalTable:
"warehouses", onDelete: ReferentialAction.Restrict)`.

`Down`: borra la FK a mano y las dos tablas (sólo en un rollback manual).

**Revisión del `Up` (regla dura):** no borra, no trunca, no quita columnas, no acorta ni convierte tipos y no pisa valores guardados:
sólo `CREATE TABLE`, `CREATE INDEX` y `ADD CONSTRAINT` sobre tablas nuevas. Sin `INSERT` ni `UPDATE`. Expand puro: los pods viejos no
conocen las tablas. Se despliega sin corte. El resultado se le informa al owner antes del merge.

## 9. Auditoría

Atómica (`IWmsAuditRecorder.Record` antes de `SaveChangesAsync`), actor `executionContext.SubjectId`, `WmsActorType.Human`, recurso
`wms.relocation_proposal`, `resourceId` = id de la propuesta; `occurredAt` = `now`:

| Acción | Cuándo | `changedFields` |
| --- | --- | --- |
| `wms.relocation.created` | cada cálculo | `warehouseId`, `objective`, `scope`, `maxMoves`, `validCount`, `profileVersion` |
| `wms.relocation.approved` | aprobar | `warehouseId`, `taskCount`, `validCount`, `profileVersion`, `taskIds` (separados por coma) |
| `wms.relocation.discarded` | descartar | `warehouseId`, `previousStatus` |
| `wms.task.created` (recurso `wms.task`) | cada tarea creada al aprobar | `ownerId`, `number`, `lineCount`, `relocationProposalId` |

Quién y cuándo de la aprobación (criterio 6): actor y `occurredAt` de `wms.relocation.approved`; cuántas tareas: `taskCount`. Marcar
`Stale` no se audita (lo decide el sistema y no cambia la operación).

## 10. Pruebas (TDD: RED primero, con evidencia literal)

Filtros del implementador:
`dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~Relocation|FullyQualifiedName~IntelligenceSummary"` y
`dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~Relocation|FullyQualifiedName~IntelligenceSummary"`.

### 10.1 Unitarias (`tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/`)

`RelocationProposalTests`: `ADraftExpiresTwentyFourHoursAfterItWasCreated`, `ApprovingSetsWhoWhenAndOneTaskPerValidMove`,
`ApprovingWithMissingOrExtraTaskIdsThrows`, `OnlyADraftCanBeApprovedOrMarkedStale`, `DraftAndStaleCanBeDiscardedButResolvedOnesCannot`,
`EffectiveStatusIsStaleWhenExpiredOrLayoutOrProfileChanged`, `TheProposalHasNoSetterForItsMoves`.

`RelocationGeometryTests`: `TheCenterOfAnUnrotatedElementIsItsMiddle`, `BinsSpreadAlongTheRackInPositionOrder`,
`ARightAngleRotationIsExact`, `AnyRotationIsRoundedToMillimetres`, `DistanceIsTheRectilinearMinimumToAnOrigin`,
`TheOriginFallsBackFromPackingToShippingToDockToTheCorner`, `ComfortLevelsAreThoseWhoseBaseIsBelowOnePointSixMetres`,
`AZoneBinIsAlwaysComfortable`, `MissingLevelsOrPositionsComeFromTheBinsOfTheElement`.

`RelocationAbcTests`: `TheFirstVariantIsAAndTheSplitIsEightyNinetyFive`, `ProfileClassCountsCutTheRankingWhenPresent`,
`VariantsWithoutPickLinesAreC`, `TiesAreBrokenByVariantIdNotByInputOrder`, `WindowDaysCountFromTheFirstPickCappedAtNinety`.

`RelocationChecksTests`: un caso por `rejection` y `TheFirstFailingRuleWinsInTheContractOrder`,
`AVariantWithoutClassFitsAnyLocation`, `UnknownWeightOrVolumeDoesNotBlock`.

`RelocationPlannerTests`: `ShuffledInputGivesTheSameMoves` (criterio 2), `NoDestinationOutsideComfortLevelsWithComfortLevelsOnly` y
`NoDestinationChangesAisleWithSameAisleOnly` (criterio 3, sobre una bodega con varios pasillos y niveles), `ScopeClassAMovesOnlyClassA`,
`LessTravelOnlyMovesCloser`, `ErgonomicsOnlyMovesIntoComfortLevels`, `BalanceMovesFromTheBusiestAisle`,
`StopsAtMaxMovesValidAndListsAtMostMaxMovesInvalid`, `ADestinationIsUsedOnceAndASourceIsNeverADestination`,
`ASourceWithAnOpenTaskIsInvalidWithItsCode`, `WhenEveryBetterDestinationFailsTheBestOnesRejectionIsShown`,
`PickingBinsStayPickingAndReserveStaysReserve`, `ContentsWithMoreThanAHundredLotsAreSkipped`.

`RelocationMetricsCalculatorTests`: `BeforeAndAfterFollowTheFormulas`, `SavedMetersPerDayIsNegativeWhenTheDestinationIsFarther`,
`WithoutPickLinesTravelMetricsAreNull`, `WithoutClassAContentsTheGoldenZonePctIsNull`, `SummaryAnomaliesAlwaysComeInTheSameFiveCodes`,
`AislesComeInCodeOrderPlusOneWithoutAisle`, `MisplacedCountsVariantsOutsideComfortOrBeyondTheMedian`.

`CreateRelocationProposalValidatorTests`: `AValidBodyPasses`, `UnknownObjectiveOrScopeIsAFieldError`, `MaxMovesOutsideOneToTwoHundredIsAFieldError`,
`MissingRulesMeansBothOff`.

### 10.2 Integración (`tests/Modules/Wms/Modules.Wms.IntegrationTests/`)

Siembra: plano y elementos por SQL (como `WarehouseLayoutApiTests`), perfil activo por la API (`OperatingProfileTestSupport`), saldos
con un ajuste o carga inicial por la API, y picking real (un `Pick` completado con `TaskTestSupport`) o filas de `stock_movements` por el
ledger. Nada de `UPDATE`/`DELETE` sobre `stock_movements` (trigger).

`RelocationProposalApiTests`:
- `CalculatingCreatesNoTaskAndMovesNothing` (criterio 1: cuenta `wms.tasks`, `wms.stock_movements` y la suma de `stock_balances` antes y
  después).
- `TheSameDataAndParametersGiveTheSameProposal` (criterio 2: dos cálculos con claves distintas, `moves`, `before`, `after` iguales).
- `ComfortLevelsOnlyKeepsEveryDestinationInComfortLevels` y `SameAisleOnlyKeepsEveryDestinationInItsAisle` (criterio 3).
- `ApprovingCreatesExactlyOneMoveTaskPerValidMove` (criterio 4: tipo `Move`, publicada, origen, destino, lotes y cantidades de cada
  movimiento; `taskId` en la respuesta y en `GET`).
- `RepeatingTheApprovalWithTheSameKeyCreatesNoMoreTasks` (criterio 4: 200 guardado, mismas tareas) y
  `ApprovingAgainWithAnotherKeyIs409AlreadyResolved`.
- `ApprovingAnExpiredProposalIs409StaleAndCreatesNoTask` (criterio 5: `expires_at` al pasado por SQL sobre la tabla nueva) y
  `ApprovingAfterTheSourceChangedIs409StaleAndCreatesNoTask` (otra `Move` manual sobre el origen) y
  `ApprovingAfterTheProfileChangedIs409Stale`; después de cada una, `GET` responde `Stale`.
- `TheApprovalIsAuditedWithWhoWhenAndHowManyTasks` (criterio 6: `CountAuditEntriesAsync` de `wms.relocation.approved`, actor, `taskCount`)
  y `EachCreatedTaskIsAuditedAsTaskCreated`.
- `WithoutLayoutIs422NoLayout`, `WithoutActiveProfileIs422NoActiveProfile`, `AnInvalidBodyIs422ValidationFailedWithItsField`.
- `GetOfAnotherWarehousesProposalIs404AndAnotherTenantsRouteIs403`.
- `ApproveNeedsBothPermissions` (sin `wms.task.manage` → 403; sin `wms.intelligence.manage` → 403) y
  `AReaderCanGetButNotCalculate`.
- `DiscardingADraftLeavesItDiscardedAndDiscardingTwiceIs409`; `DiscardingAnApprovedProposalIs409AlreadyResolved`.
- `CalculatingWithoutIdempotencyKeyIs428` y `TheSameKeyWithAnotherBodyIs409Reused`.
- `TwoApprovalsAtOnceCreateTheTasksOnce`.
- `AMoveTaskFromAProposalRunsLikeAnyMove` (confirmar una tarea creada mueve el contenido por el ledger con motivo `InternalMove`: la
  tarea `Move` no cambió).
- `FiveThousandBinsAnswerWithoutAQueryPerBin` (5.000 bins sembrados, respuesta completa en menos de 10 s; el puerto sólo tiene consultas por
  conjunto).

`IntelligenceSummaryApiTests`: `WithoutLayoutIs422NoLayout`, `WithoutProfileItAnswersWithProfileVersionNull`,
`WithoutPickingTravelIsNullAndAnomaliesComeInZero`, `MetricsMatchTheSeededWarehouse`, `ItWritesNothing`, `AnotherTenantOrWarehouseIs403`.

`RelocationReadStoreTests`: `TheReadStoreReadsTheMigratedSchema`, `PickLinesCountDistinctTaskLinesAndSkipHandlingAndReversals`.

`RelocationMigrationTests`: `TheUpOnlyCreatesTheTwoTablesWithTheirChecksAndForeignKeys`.

`WmsUserReferenceProbe` (en el archivo de la sonda): `AProposalCreatedOrResolvedByTheUserRetainsIt`.

### 10.3 Arquitectura

`WmsLayerTests` sin cambios (sin área nueva; Application sin EF ni Npgsql; el SQL en Infrastructure). `CompositionRootTests` sin cambios
(sin permisos nuevos). `MultiReplicaInventory` no aplica (sin hosted service ni singleton con estado).

## 11. Desviaciones y decisiones del agente

Ninguna cambia una ruta, un permiso ni un código aprobado. Lo que se interpreta, agrega o decide:

| # | Qué | Dónde | Motivo |
| --- | --- | --- | --- |
| DV-1 | **La unidad que se reubica es el contenido de una variante de un dueño en una ubicación** (saldo `Available` suelto, todos sus lotes), no una `HandlingUnit`. `handlingUnitId`/`handlingUnitCode` viajan y hoy salen siempre `null` | §3.1, `RelocationPlanner`, `RelocationMoveDto` | El código desarma la placa al almacenarla (T4b D-1 opción C, `HandlingUnitPutawayMover`): en almacenamiento no hay placas con saldo, y la tarea `Move` sólo mueve saldo suelto por variante. Mover placas enteras exigiría una línea `Move` de placa, que cambia la tarea `Move` y su app Android (el contrato lo prohíbe). **El owner lo ve en «Code Review»**; la tarjeta `[frontend]` debe mostrar la variante cuando `handlingUnitCode` es `null`. |
| DV-2 | `handling_unit_has_open_task` también cubre el saldo apartado del contenido (`reserved > 0`) | §5.2, §6.6 | Con algo apartado (un `Pick` asignado) la `Move` fallaría al confirmar por el guard del ledger; es «la placa tiene una tarea abierta» en el lenguaje del contrato. |
| DV-3 | Campos agregados: en la propuesta `createdAt`, `resolvedAt`, `windowDays`, `travelOrigin`; en cada movimiento `variantId`, `productName`, `fromLocationCode`, `toLocationCode`, `units`, `abcClass`, `taskId` | §4.2 | BFF: la tarjeta por placa muestra códigos y producto sin cruzar con `/layout/bins`; `taskId` cumple «deja la propuesta `Approved` con los ids de las tareas» en el sitio donde la pantalla lo necesita. Aditivos. |
| DV-4 | Código nuevo 404 `wms.relocation.proposal_not_found` | §5.1 | El contrato no dice qué responde un id inexistente; 403 mentiría (la bodega sí es tuya) y no hay código existente para esto. Precedente: `wms.equipment.not_found` (DP-1 de la rebanada 3), también fuera del contrato. |
| DV-5 | Definición del resumen (`IntelligenceSummaryDto`): `classA`, `comfortLevels`, `aisles` y cinco `anomalies` con sus códigos | §4.3, §6.9 | El contrato nombra los indicadores sin forma. Códigos de anomalía nuevos (`OverCapacity`, `StorageClassMismatch`, `StockInBlockedLocation`, `IdleInComfortLevels`, `BinsOffLayout`), texto en el frontend. |
| DV-6 | Convención del plano: `(x, z)` es la esquina del elemento sin girar y el giro es sobre su centro; el punto de una hoja va sobre el eje largo del rack; distancia rectilínea al origen más cercano | §6.2 | La rebanada 1 no fija la convención ni hay sentido de circulación. Aislado en `RelocationGeometry.CenterOf` para cambiarlo en un sitio. |
| DV-7 | Niveles cómodos = base del nivel por debajo de 1,6 m (en piso, siempre); zona dorada = niveles cómodos | §6.3 | Ni el perfil ni el plano los definen y la maqueta no se pudo leer. Una sola definición evita dos cifras que no cuadran. Constante `ComfortMaxBaseHeightM`. |
| DV-8 | El resumen no exige perfil activo (`basedOnProfileVersion: null`) y sin plano responde 422 `wms.relocation.no_layout` | §6.9 | El contrato sólo lista errores de las propuestas. Sin plano no hay recorrido que mostrar; el perfil sólo afina la clase ABC. |
| DV-9 | Rotación = líneas de picking distintas desde la ubicación en 90 días (`stock_movements`, motivo `Pick`); ABC por líneas de picking con 80/95 o con `overrides.productsByClass` del perfil activo | §6.4 | La tarjeta dice que la rotación sale de `StockMovement`. Misma ventana y mismos cortes que `facts` (rebanada 5); la corrección del supervisor manda. |
| DV-10 | `maxMoves` va de 1 a 200 y cuenta los válidos; los inválidos se listan hasta `maxMoves` (lista ≤ `2 × maxMoves`) | §4.1, §6.7 | El contrato no fija el rango ni si los inválidos cuentan. Aprobar crea una tarea por válido: el tope es de tareas. |
| DV-11 | Sin cadenas ni intercambios: el destino debe estar vacío y un origen liberado no se reusa en la misma propuesta | §6.7 | «Destino libre» del contrato; las tareas quedan independientes (sin dependencias entre ellas). Cuando la mejor ubicación está ocupada, el movimiento sale inválido con `destination_full` y lo dice. |
| DV-12 | Vencimiento a 24 h; un `GET` muestra `Stale` derivado (vencida, plano o perfil cambiados) sin escribir; la aprobación revalida el inventario y persiste `Stale` | §6.10 | La decisión de arquitectura pide vencimiento sin fijar el plazo. La revalidación de la aprobación protege la corrección; las 24 h, la vigencia de la rotación. |
| DV-13 | `discard` acepta `Draft` y `Stale`; repetir es 409 `already_resolved` y no lleva `Idempotency-Key` | §6.12 | El contrato no trae clave para descartar; descartar una vencida limpia la lista sin daño. |
| DV-14 | Aprobar con `validCount = 0` queda `Approved` sin tareas | §6.11 | No hay código para negarlo y no hace daño. |
| DV-15 | Las tareas nacen publicadas, sin asignado, con prioridad por defecto y la nota «Reubicación aprobada en Warehouse Studio»; `TaskSourceType.Manual` | §6.11 | La tarea `Move` no cambia (contrato): no hay origen «propuesta»; el vínculo vive en `relocation_moves.task_id` y en la auditoría. |
| DV-16 | Velocidad de marcha `1,0 m/s` para `hoursPerDay`; un viaje es ida y vuelta por línea | §6.8 | Modelo explicable de un pedido a la vez; el agrupado es de la simulación (rebanada 6). |
| DV-17 | Códigos y acciones de auditoría en clases propias (`RelocationErrorCodes`, `RelocationAudit`) | §3.2, §3.8 | Evitar el choque de merge con la rebanada 6 al final de `WmsErrorCodes`/`WmsAuditActions`. |
| DV-18 | El perfil se usa para la clase ABC (`productsByClass`), `basedOnProfileVersion` y el «stale»; sus reglas (`rules[]`, p. ej. `NoFragileUnderHeavy`) **no** entran al motor | §6.4, §6.10 | Esas reglas son de picking y empaque, y el motor sólo tiene las del contrato. Sumarlas es catálogo nuevo de `rules` en otra tarjeta. |
| DV-19 | El lector tiene un método más, `ListHandlingUnitLocationsAsync` (ubicaciones con una placa no cerrada) | §3.5, §6.1, §6.6 | §6.6 pide rechazar un destino con una placa no cerrada aunque esté vacía, y ninguna lectura la veía: el plano cuenta las placas desde los saldos con existencias. Interno, no cambia el contrato. |
| DV-20 | Aprobar pide todos los números de tarea de una vez (`NextNumbersAsync`), no uno por tarea con `NextNumberAsync` | §6.11 pasos 7 y 8 | `NextNumberAsync` cuenta las tareas ya guardadas: repetido sin guardar daría el mismo número. |
| DV-21 | Aprobar hace una lectura sin rastreo antes de la transacción, para crear los perfiles de variante por defecto | §6.11 paso 2 | El 404 `proposal_not_found` puede salir de esa lectura. |
| DV-22 | «Cambió `AllowsPicking`» se comprueba comparando el destino con el origen de ahora | §6.10 punto 4 | La propuesta no guarda el valor original: si los dos cambian juntos, no se detecta. |
| DV-23 | Las líneas de picking de una ubicación se reparten cuando dos dueños tienen allí la misma variante (`RelocationRotation.ShareOf`) | §6.4 | El historial de movimientos no guarda el dueño. |

**No hay preguntas abiertas para el owner:** nada de esto es una decisión de producto nueva, el `Up` no borra datos, no hay secretos y
nada es externo. DV-1 es la que más le conviene mirar en «Code Review».

## 12. Al desplegar

- Sin corte (migración aditiva) y sin nada que encender: las rutas son nuevas y los permisos ya existen (sólo en `admin`; cada tenant los
  marca a quien configure la bodega).
- Backend antes que frontend (orden de la necesidad).
- La tarjeta `[frontend]` <https://trello.com/c/ixG5V2JW> recibe el contrato verificado en el código al cerrar, con DV-1 (placa nula) y
  DV-3 (campos agregados).

## 13. Tamaño

Unos 40 archivos: Domain 2 nuevos; Application 14 nuevos; Infrastructure 5 nuevos (migración y Designer incluidos) y 4 tocados; Api 1
nuevo y 1 tocado; Bootstrapper 1 tocado; pruebas 12 nuevas y 1 tocada; la regla de `wms.md`.
