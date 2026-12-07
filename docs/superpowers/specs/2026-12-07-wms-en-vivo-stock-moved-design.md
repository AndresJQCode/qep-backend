# WMS en vivo: `wmsStockMoved` por cada movimiento de existencias de la bodega

Tarjeta `[backend]` de Lulo CRM: <https://trello.com/c/b6TNlJdA>. Rama `feature/wms-en-vivo-stock-moved`, desde `develop` `d6bf8498e`.
Contrato aprobado por el owner el 2026-12-06. Sin atajos aprobados en la tarjeta. Todo nombre, ruta y tipo citado se verificó en el código
de esa rama el 2026-12-06.

## 1. Qué y por qué

Pedido literal (tarjeta):

> Qué y por qué: el visor en modo «En vivo» anima cada placa que se mueve y cada picking. Hoy el hub sólo avisa que cambiaron las tareas.
>
> Verificado en el código (2026-12-06): Hub `app`, tópico `wms:warehouse:{id}`, único evento `wmsWarehouseTasksChanged`. `StockMovement` ya
> registra cada movimiento con su `MovementReason` (InternalMove, Putaway, Pick, Replenish…). No hay evento por movimiento ni por picking.
>
> Contrato aprobado por el owner (2026-12-06): evento nuevo `wmsStockMoved` en el tópico `wms:warehouse:{warehouseId}`, con el mismo permiso
> que ya exige ese tópico. Carga: `{ movementId, reason, fromLocationId, toLocationId, handlingUnitCode, occurredAt }`; fromLocationId,
> toLocationId y handlingUnitCode pueden ser nulos; sólo ids y un código, ni producto ni cantidad. Se emite DESPUÉS de confirmar la
> transacción (outbox), nunca antes. El canal avisa, no transporta: el frontend anima con los ids y vuelve a leer GET …/layout/bins. Lo que
> no cambia: `wmsWarehouseTasksChanged` y quién puede suscribirse.
>
> Fuera: posición en tiempo real de operarios/equipos y reproducir movimientos pasados.

Prototipo: https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT, mesa «Warehouse Studio», modo Visor con «En vivo» encendido.
Necesidad: https://trello.com/c/hBOTq8Oo

Criterios de aceptación (copiados de la tarjeta):

1. Un Putaway, un Pick y un InternalMove confirmados emiten un evento cada uno, con origen y destino correctos.
2. Una transacción que falla no emite nada.
3. Un suscriptor de otra bodega no recibe el evento.
4. Una carga masiva (saldos iniciales) no emite un evento por fila: se agrupa o se omite, y el spec dice cuál.

## 2. Diseño

### 2.1 Piezas, capa y patrón

| Pieza | Capa / archivo | Patrón del repo que sigue |
| --- | --- | --- |
| Nombre del evento `WmsRealtimeEvents.StockMoved = "wmsStockMoved"` | Application, `Modules.Wms.Application/Realtime/WmsRealtime.cs` | los otros eventos del hub viven ahí (`TaskChanged`, `WarehouseTasksChanged`, `OperatorsChanged`) |
| Anotar cada movimiento escrito | Infrastructure, `InventoryLedger.PostAsync` | el ledger es el **único** escritor de `wms.stock_movements` y ya **anota** sin tocar la base lo que la unidad de trabajo emite al guardar (`IBalanceChangeQueue.Stage`) |
| Lo anotado hasta el commit | Infrastructure, `Realtime/WmsStockMovedBuffer.cs` (nuevo, `internal sealed`, scoped) | como `WmsTaskNoticeBuffer` y el `_staged` de `BalanceChangeQueue`: vive en el scope, se vacía al empezar una transacción, al disponerla, al fallar el guardado y en `DiscardPendingChanges` |
| Decidir qué avisos salen | Infrastructure, `Realtime/WmsStockMovedPlanner.cs` (nuevo, `internal static`, puro) | como `WmsTaskNoticePlanner` y `WmsAvailabilityNoticePlanner`: decisión pura, probada en `Modules.Wms.UnitTests` |
| Publicar | Infrastructure, `WmsUnitOfWork.SaveChangesAsync`, **después** de `CommitAsync` | regla de `wms.md`: «Lo en vivo sale después de `CommitAsync`»; un `try` por publicación y log sólo con ids, como `PublishAvailabilityAsync` con `wmsOperatorsChanged` (directo por `IRealtimePublisher`, **sin** el coalescedor) |
| Logs | `Realtime/WmsRealtimeLog.cs` | `StockMovedNoticeFailed` y `StockMovedCapped`, como `OperatorsBoardNoticeFailed` y `UrgentFreeRecipientsCapped` |

Flujo: `InventoryLedger.PostAsync` arma los `StockMovement` (ya lo hace) y, justo después de `AddRange`, anota uno por movimiento en
`WmsStockMovedBuffer` con lo que ya tiene en memoria: el `LedgerLocationInfo` de origen y destino (`WarehouseId`, `IsVirtual`) y el
`HandlingUnit.Code` de las placas que bloqueó (`units`). No hace consultas nuevas. `WmsUnitOfWork.SaveChangesAsync` guarda, commitea, y
recién ahí pide el plan al planificador y publica cada aviso con
`topicPublisher.PublishAsync(tenant, WmsRealtimeTopics.WarehouseOf(warehouseId), WmsRealtimeEvents.StockMoved, payload, CancellationToken.None)`.

Registro staged (en el buffer): `StagedStockMovement(Guid TenantId, Guid MovementId, MovementReason Reason, Guid FromWarehouseId,
Guid FromLocationId, bool FromIsVirtual, string? FromHandlingUnitCode, Guid ToWarehouseId, Guid ToLocationId, bool ToIsVirtual,
string? ToHandlingUnitCode, DateTimeOffset OccurredAt)`.

Reglas del planificador (`WmsStockMovedPlanner.Plan`), en este orden:

1. **`InitialLoad` se omite** (punto 4, abajo).
2. **Un lado virtual viaja nulo.** `fromLocationId`/`toLocationId` son `null` cuando esa ubicación es virtual (`PROVEEDOR`, `CLIENTE`,
   `AJUSTE`, `TRANSITO`, etc.): el visor no la dibuja (`LayoutBinProjector` descarta `IsVirtual`) y no tiene a dónde animar. Así se cumple
   el «pueden ser nulos» del contrato con un significado verificable; en la base nunca son nulos. **Si los dos lados son virtuales, no hay
   aviso.**
3. **`handlingUnitCode` = el de la placa de destino, o si no hay, el de origen**, o `null` si el movimiento es de stock suelto. El
   `Putaway` de placa (`HandlingUnitPutawayMover.MoveToBinAsync`) saca de la placa y deja suelto en el bin: lleva el código de la placa de
   origen, que es la que el visor anima.
4. **Bodega(s):** se avisa al tópico de la bodega de cada lado **no virtual**, sin repetir (un movimiento entre bodegas avisa a las dos).
5. **Un aviso por ruta y por commit.** Movimientos del mismo commit con la misma
   `(tenant, bodega, reason, fromLocationId, toLocationId, handlingUnitCode)` se funden en uno, con el `movementId` y el `occurredAt` del
   primero anotado. Motivo: la serie expande una entrada en un movimiento por unidad (`InventoryLedger`, §5.1 del spec serie) y una placa
   con varias variantes es una entrada por variante: sin fundir, una placa de 200 series serían 200 eventos idénticos para el visor.
6. **Tope `MaxStockMovedPerCommit = 100` por bodega y por commit**, en orden de anotación; lo que sobra no sale y queda un `Warning`
   (`StockMovedCapped`) con tenant, bodega, total y tope. Precedente: `WmsUnitOfWork.MaxUrgentFreeRecipients`. Un ajuste o una recepción
   de cientos de líneas no inunda el tópico; el visor igual relee `GET …/layout/bins`.

Carga publicada (camelCase por `RealtimeEventJson.Options`, `JsonSerializerDefaults.Web`):
`new { movementId, reason = reason.ToString(), fromLocationId, toLocationId, handlingUnitCode, occurredAt }`. `reason` va **por nombre**
(`Putaway`, `Pick`, `InternalMove`…): con `JsonSerializerDefaults.Web` un enum sin `ToString()` saldría como número, y el repo manda
los enums por nombre (`CLAUDE.md`, BFF).

Permiso y suscripción: **no cambian.** El tópico es `WmsRealtimeTopics.WarehouseOf(id)` y lo autoriza `WmsRealtimeAccess.CanSubscribeAsync`
con `WmsPermissions.DocumentRead` (`wms.document.read`), módulo `wms` y bodega del tenant. Por eso el punto 3 lo cumple el hub tal cual:
el aviso sólo va al grupo del tópico de su bodega.

`wmsWarehouseTasksChanged`, `WmsWarehouseNoticeCoalescer`, `WmsTaskNoticePlanner` y el autorizador **no se tocan.**

Sin migración: no hay columna, tabla ni `CHECK` nuevos. Sin prueba de capas nueva: todo vive en `Modules.Wms.Infrastructure` y
`Modules.Wms.Application` ya existentes, sin referencias nuevas entre proyectos ni módulos (`WmsLayerTests` no cambia). El buffer es
scoped, no singleton: `MultiReplicaInventory` no lo clasifica (sólo workers y singletons con estado).

### 2.2 Punto 4 de aceptación: **se omite**

La carga de saldos iniciales (`CommitInitialBalancesHandler`, motivo `MovementReason.InitialLoad`, hasta `LedgerBatch.MaxEntries` = 500
filas en un solo lote) **no emite `wmsStockMoved`**. Motivos: (a) agrupar exigiría otra forma de carga (una lista, o un evento «carga
completa»), y eso es cambiar el contrato aprobado; (b) cada fila va de `AJUSTE` (virtual) a un bin distinto, así que la fusión por ruta no
la agrupa; (c) no es un movimiento de piso que el visor tenga que animar: es la puesta en marcha desde la consola. El visor ve esas
existencias en su siguiente lectura de `GET …/layout/bins`. La omisión es por motivo (`InitialLoad`), no por tamaño, así que no depende de
cuántas filas traiga la carga.

### 2.3 Alternativas descartadas

- **Outbox (`IWmsEventPublisher` → `wms.outbox_messages` → un consumidor que publique al hub).** Es lo que dice el paréntesis del contrato,
  pero en Wms el outbox es para la campana y la integración entre módulos (`wms.task.notice.v1`, `wms.balance.changed.v1`); lo en vivo del
  propio módulo sale de `WmsUnitOfWork` tras el commit (`wms.md`, regla «Lo en vivo sale después de `CommitAsync`»). Sumaría una fila de
  outbox por movimiento dentro de la transacción del ledger (500 en un ajuste grande) y la latencia del reclamo del consumidor, para un aviso
  que el contrato declara descartable («el canal avisa, no transporta»). Ver «Desviaciones del contrato».
- **Observar las entradas `Added` de `StockMovement` en el `ChangeTracker` desde `WmsUnitOfWork`** (como `ObserveTasks` con
  `WarehouseTaskEvent`). Descartada: tras un `FlushAsync` (lo hacen `HandlingUnitPutawayMover` y varios handlers) las filas ya no están
  `Added`, y resolver bodega y código de placa dependería de que el ledger haya dejado `Location` y `HandlingUnit` rastreados, un efecto
  lateral que nadie garantiza.
- **Pasar por `WmsWarehouseNoticeCoalescer`.** Descartada: funde señales iguales en una (`{ warehouseId }`); acá cada aviso trae ids
  distintos y fundirlos perdería las rutas.
- **Publicar desde cada handler que mueve stock** (el camino corto). Descartado: hay decenas de handlers que llaman al ledger
  (`ConfirmTaskLineHandler`, `ShortTaskLineHandler`, `ResolveIncidentHandler`, `OutboundAllocator`, `InventoryEventApplier`…); uno nuevo
  quedaría mudo sin error, justo lo que la regla «todo cambio que el operario o el supervisor deban ver sale de `WmsUnitOfWork`» evita.
- **Agrupar la carga inicial en un evento resumen.** Descartada en §2.2: cambia el contrato.

## 3. Código a imitar

| Pieza nueva | Archivo existente que hace lo mismo |
| --- | --- |
| Constante `StockMoved` | `src/Modules/Wms/Modules.Wms.Application/Realtime/WmsRealtime.cs` (`WmsRealtimeEvents.OperatorsChanged`) |
| Anotar desde el ledger sin tocar la base | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/InventoryLedger.cs` líneas 115-123 (`balanceChanges.Stage(changed)`) y `Persistence/BalanceChangeQueue.cs` (`Stage`/`ClearStaged`) |
| Buffer scoped que se vacía con la transacción | `src/Modules/Wms/Modules.Wms.Infrastructure/Realtime/WmsTaskNoticeBuffer.cs` y su limpieza en `WmsUnitOfWork` (`BeginTransactionAsync`, `NoticeScopedTransaction.DisposeAsync`, `DiscardPendingChanges`, `catch` de `SaveChangesAsync`) |
| Planificador puro | `src/Modules/Wms/Modules.Wms.Infrastructure/Realtime/WmsTaskNoticePlanner.cs` |
| Publicar tras el commit al tópico, sin coalescedor, un `try` por aviso | `WmsUnitOfWork.PublishAvailabilityAsync` (bucle de `wmsOperatorsChanged`) |
| Tope con `Warning` | `WmsUnitOfWork.MaxUrgentFreeRecipients` y `WmsRealtimeLog.UrgentFreeRecipientsCapped` |
| `HasPendingStockMoved` para las pruebas | `WmsUnitOfWork.HasPendingTaskNotices` |
| Prueba unitaria del planificador | `tests/Modules/Wms/Modules.Wms.UnitTests/Realtime/WmsTaskNoticePlannerTests.cs` |
| Prueba de la unidad real con un publicador que graba | `tests/Modules/Wms/Modules.Wms.IntegrationTests/Realtime/WmsUnitOfWorkRealtimeTests.cs` (`RecordingMemberPublisher`, `RolledBackTransactionPublishesNothing`, `AFailedSaveEmptiesThePendingNotices`) |
| Prueba contra el hub real | `tests/Modules/Wms/Modules.Wms.IntegrationTests/Realtime/WmsRealtimeTests.cs` (`SubscribeConsoleAsync`, `ConfirmAsync`, `WaitUntilDeliveredToTopicAsync`) |
| Postear al ledger en una prueba | `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsLedgerSeeding.cs` (`ArrangeAsync`, `PostAsync`, `Batch`, `Entry`, `StockAsync`, `SeedHandlingUnitAsync`, `SeedBalanceAsync`) |

## 4. Reglas del repo que aplican

- `.claude/rules/wms.md`: «Lo en vivo sale después de `CommitAsync`; la campana, antes» (publicar tras el commit, nunca romper la
  escritura, un `try` por publicación, log sólo con ids; una transacción deshecha no publica nada).
- `.claude/rules/wms.md`: «Todo cambio de una tarea que el operario o el supervisor deban ver sale de `WmsUnitOfWork`, no de los handlers».
- `.claude/rules/wms.md`: «La cola de saldos se encola una sola vez, al guardar la unidad de trabajo» (el ledger anota, la unidad emite; un
  camino que escribe al ledger termina en `IWmsUnitOfWork.SaveChangesAsync`).
- `.claude/rules/wms.md`: «El ledger netea y ordena las claves por `StockKeyComparer`» (no agregar bloqueos ni lecturas dentro del ledger:
  la anotación usa sólo lo que ya está en memoria).
- `.claude/rules/wms.md`: «El tópico `wms:warehouse:{id}` sólo admite la forma canónica del Guid» y su autorización con
  `wms.document.read` (usar `WmsRealtimeTopics.WarehouseOf`, no armar el string).
- `.claude/rules/wms.md`: «`WmsWarehouseNoticeCoalescer` es estado por pod por diseño» (no se toca ni se reutiliza para esto).
- `.claude/rules/wms.md`: «La campana de una tarea sólo lleva ids y el número» (mismo criterio: la carga no lleva producto ni cantidad).
- `.claude/rules/infra-valkey-sesiones.md`: «Los payloads son ids, nunca texto»; el grupo del tópico lo resuelve el `AppHub`.
- `CLAUDE.md` (repo), «Las APIs se construyen como backend for frontend»: enums por nombre; el motivo del formato se escribe en el código.
- `CLAUDE.md` (repo), TDD obligatorio con RED y GREEN literales; «Edita los `.cs` con la herramienta de edición»; «Un subagente en un
  worktree arranca con el cwd en el checkout principal» (rutas absolutas).
- `CLAUDE.md` (workspace), presupuesto de pruebas: integración filtrada por nombre mientras se itera; la clase completa una vez por
  bloque; nunca dos corridas de integración a la vez.

## 5. Archivos

Crear:

- `src/Modules/Wms/Modules.Wms.Infrastructure/Realtime/WmsStockMovedBuffer.cs`: `StagedStockMovement` y el buffer scoped (`Stage`,
  `Drain`, `Clear`, `IsEmpty`).
- `src/Modules/Wms/Modules.Wms.Infrastructure/Realtime/WmsStockMovedPlanner.cs`: reglas 1 a 6 de §2.1; devuelve los avisos
  (`StockMovedNotice(TenantId, WarehouseId, MovementId, Reason, FromLocationId?, ToLocationId?, HandlingUnitCode?, OccurredAt)`) y las
  bodegas recortadas por el tope.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Realtime/WmsStockMovedPlannerTests.cs`: las reglas del planificador.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/Realtime/WmsStockMovedTests.cs`: ledger real + unidad real + publicador que graba, y
  dos pruebas contra el hub real.

Modificar:

- `src/Modules/Wms/Modules.Wms.Application/Realtime/WmsRealtime.cs`: `WmsRealtimeEvents.StockMoved = "wmsStockMoved"` con su `<summary>`
  (carga, nulos = ubicación virtual, «el canal avisa, no transporta»).
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/InventoryLedger.cs`: inyecta `WmsStockMovedBuffer` y anota cada movimiento tras
  `AddRange`.
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsUnitOfWork.cs`: inyecta el buffer; lo vacía donde hoy vacía
  `_taskNotices`/`balanceChanges`; `HasPendingStockMoved`; `MaxStockMovedPerCommit = 100`; `PublishStockMovedAsync` tras el commit.
- `src/Modules/Wms/Modules.Wms.Infrastructure/Realtime/WmsRealtimeLog.cs`: `StockMovedNoticeFailed`, `StockMovedCapped`.
- `src/Modules/Wms/Modules.Wms.Infrastructure/WmsInfrastructureExtensions.cs`: `services.AddScoped<WmsStockMovedBuffer>();`.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/Realtime/WmsRealtimeHarness.cs`: `Listen` escucha `WmsRealtimeEvents.StockMoved`;
  `Received.StockMoved()` y `WaitForStockMovedAsync(Guid movementId)`.
- `.claude/rules/wms.md`: una regla nueva corta: `wmsStockMoved` sale del ledger por `WmsStockMovedBuffer` y de `WmsUnitOfWork` tras el
  commit; `InitialLoad` se omite; un escritor de movimientos fuera del ledger queda mudo sin error.

No se tocan: `WmsRealtimeAccess`, `WmsRealtimeAuthorizer`, `WmsWarehouseNoticeCoalescer`, `WmsTaskNoticePlanner`, migraciones,
`tests/ArchitectureTests/`.

## 6. Pasos

Bloque único (un implementador, un commit por paso). Integración siempre filtrada:
`dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~WmsStockMovedTests.<Nombre>"`; la clase
`WmsStockMovedTests` completa y `WmsUnitOfWorkRealtimeTests` + `WmsRealtimeTests` una vez al final del bloque.

1. **Planificador.** RED: `WmsStockMovedPlannerTests` (la evidencia es el build que no compila: el tipo no existe):
   - `InitialLoadIsOmitted`: un `InitialLoad` bin→bin no produce aviso (criterio 4).
   - `VirtualSidesTravelAsNull`: `Putaway` desde `PROVEEDOR` (virtual) a un bin da `fromLocationId = null`, `toLocationId = bin`.
   - `BothSidesVirtualProducesNothing`.
   - `HandlingUnitCodeIsTheDestinationOneOrElseTheOrigin`: con las dos, la de destino; sólo origen, la de origen; ninguna, `null`.
   - `MovementsOfTheSameRouteFuseIntoOneWithTheFirstId`: tres movimientos con la misma ruta y placa dan un aviso con el `movementId`
     del primero; uno con otra ruta da otro aviso.
   - `AMovementBetweenTwoWarehousesNoticesBoth`: un aviso por bodega, misma carga.
   - `PutawayPickAndInternalMoveKeepTheirReasonAndRoute`: un aviso por cada uno, con su `Reason` y su origen y destino (criterio 1, nivel puro).
   - `NoticesPastTheCapAreDroppedPerWarehouse`: 101 rutas distintas en una bodega dan 100 avisos y la bodega en la lista de recortadas;
     otra bodega del mismo commit no se recorta.
   GREEN: `StagedStockMovement`, `WmsStockMovedPlanner` y el `MaxStockMovedPerCommit` que recibe por parámetro.
2. **Buffer y anotación en el ledger.** RED: `WmsStockMovedTests.PostingAPutawayStagesItsRouteAndThePlacaCode` (integración, sin hub,
   `IRealtimePublisher` reemplazado por un `RecordingTopicPublisher` como el `RecordingMemberPublisher` de `WmsUnitOfWorkRealtimeTests`):
   placa sembrada en el muelle `s.Receiving` (`REC-01`) (`SeedHandlingUnitAsync` + `SeedBalanceAsync` con `StockStatus.Received`), `PostAsync` de un `Putaway`
   placa→`s.BinA` suelto; afirma un solo `wmsStockMoved` grabado al tópico `WmsRealtimeTopics.WarehouseOf(s.WarehouseId)` con
   `movementId` = `posting.MovementIds[0]`, `reason = "Putaway"`, `fromLocationId = s.Receiving`, `toLocationId = s.BinA`,
   `handlingUnitCode = HandlingUnit.CodeOf(placa)` y `occurredAt` del movimiento. Falla (nada se publica). GREEN: `WmsStockMovedBuffer`,
   su registro scoped, `Stage` en `InventoryLedger.PostAsync`, `PublishStockMovedAsync` en `WmsUnitOfWork` tras el commit, logs.
3. **Criterio 1 completo.** RED/GREEN con `WmsStockMovedTests.PickAndInternalMoveEachPublishOneEventWithTheirRoute`: stock en `s.BinA`
   (`StockAsync`), un `InternalMove` `s.BinA`→destino (`CreateDestinationAsync`) y un `Pick` destino→`s.BinA`, cada uno en su
   `PostAsync`; afirma exactamente dos `wmsStockMoved`, uno por `movementId`, con `reason` `InternalMove` y `Pick` y origen y destino de
   cada uno, `handlingUnitCode` nulo. (Si el paso 2 ya lo deja verde, se registra el GREEN directo y se dice.)
4. **Criterio 2.** RED: `WmsStockMovedTests.PostingWithoutSavingPublishesNothing` (postea en una transacción que se dispone sin guardar;
   afirma cero `wmsStockMoved` tras 300 ms y `HasPendingStockMoved == false`) y
   `WmsStockMovedTests.AFailedSaveAfterPostingPublishesNothingAndEmptiesTheBuffer` (en la misma transacción postea, carga una tarea y la
   asigna, sube su `version` por SQL como `AFailedSaveEmptiesThePendingNotices`; `SaveChangesAsync` lanza `RequestConcurrencyException`;
   afirma cero `wmsStockMoved` y `HasPendingStockMoved == false`). GREEN: limpiar el buffer en `BeginTransactionAsync`,
   `NoticeScopedTransaction.DisposeAsync`, el `catch` de `SaveChangesAsync` y `DiscardPendingChanges`, y `HasPendingStockMoved`.
5. **Criterio 4 por la ruta real.** RED/GREEN con `WmsStockMovedTests.InitialLoadPublishesNoStockMoved`: `PostAsync` de un lote de
   tres entradas `InitialLoad` desde `s.Adjustment` a tres bins; afirma cero `wmsStockMoved` (y que `wmsWarehouseTasksChanged` no se
   cuenta: el grabador filtra por `kind`). GREEN ya lo da el planificador; si pasa a la primera, se registra y se dice.
6. **Criterio 3 y criterio 1 contra el hub real.** RED: `WmsStockMovedTests.ConfirmingAMoveTaskReachesOnlyItsWarehouseTopic`: segunda
   bodega `CreateWarehouseAsync(s.Manager, "MED")`; una consola suscrita a `wms:warehouse:{s.WarehouseId}` y otra (otra conexión, mismo
   sujeto) a la de `MED`, las dos probadas con `WaitUntilDeliveredToTopicAsync`; un `Move` publicado y reclamado por el operario y
   confirmado (`ConfirmAsync` de `WmsRealtimeTests`, movida a un helper si hace falta compartirla); afirma que la primera recibe un
   `wmsStockMoved` con `reason = "InternalMove"`, `fromLocationId = s.BinA` y `toLocationId` el destino, y que la de `MED` no recibe
   ninguno tras 1 s. GREEN: `WmsRealtimeHarness` escucha el evento (`Listen`, `StockMoved()`, `WaitForStockMovedAsync`).
7. **Publicar nunca rompe la escritura.** RED/GREEN con `WmsStockMovedTests.AFailingPublisherNeverFailsTheMove` (publicador que lanza para
   `wmsStockMoved`: el `PostAsync` + `SaveChangesAsync` termina bien y el movimiento queda en `wms.stock_movements`), como
   `FailingPublisherNeverFailsTheAction`.
8. **Regla y cierre del bloque.** Agregar la regla a `.claude/rules/wms.md`; correr completas `WmsStockMovedTests`,
   `WmsUnitOfWorkRealtimeTests`, `WmsRealtimeTests` y `WmsStockMovedPlannerTests` + `WmsTaskNoticePlannerTests`, en fila.

Cobertura: criterio 1 → pasos 1, 2, 3 y 6; criterio 2 → paso 4 (y 7: un fallo al publicar no deshace nada); criterio 3 → paso 6;
criterio 4 → pasos 1 y 5.

## 7. Atajos prohibidos

Además de la lista base (`qcode-dev-ai/docs/atajos.md`):

- Publicar `wmsStockMoved` desde un handler, o antes de `CommitAsync`.
- Leer la base dentro del ledger para resolver bodega o código de placa: todo sale de `locations` y `units`, que ya están cargados.
- Reutilizar `WmsWarehouseNoticeCoalescer` o mandar `wmsWarehouseTasksChanged` en lugar del evento nuevo.
- Armar el tópico a mano en vez de `WmsRealtimeTopics.WarehouseOf`.
- Mandar `reason` como número, o agregar producto, variante, lote o cantidad a la carga.
- Omitir por tamaño del lote en vez de por motivo `InitialLoad`, o quitar el tope por commit.
- Un `catch` que trague el fallo de guardado sin vaciar el buffer.
- Tocar el autorizador, el permiso del tópico o `wmsWarehouseTasksChanged`.
- Una migración (no hace falta ninguna).

## 8. Lo que queda al criterio del implementador

- Nombres internos de los métodos del buffer y del planificador, y si el planificador devuelve un record de plan o una tupla.
- Si `ConfirmAsync` de `WmsRealtimeTests` se mueve a `WmsRealtimeHarness` o se copia el mínimo en `WmsStockMovedTests` (preferir moverla).
- El orden de los avisos entre bodegas dentro de un mismo commit (dentro de una bodega, el de anotación).
- El texto de los `<summary>` y de los logs, en el idioma del archivo que toca.

## Desviaciones del contrato

Registradas para el owner, sin bloquear (decisión 2026-12-06 «quitar toda aprobación»):

1. **Sin outbox.** El contrato dice «se emite DESPUÉS de confirmar la transacción (outbox), nunca antes». Se cumple el «después del
   commit, nunca antes» y «una transacción que falla no emite nada», pero por el camino que el repo usa para todo lo en vivo de Wms
   (`WmsUnitOfWork` tras `CommitAsync`, regla de `wms.md`), no por `wms.outbox_messages`. Motivo en §2.3. Consecuencia aceptada: si el pod
   muere entre el commit y el `pg_notify`, ese aviso se pierde; el visor se repone al releer `GET …/layout/bins`, igual que hoy con
   `wmsWarehouseTasksChanged`.
2. **Un aviso por ruta, no por fila.** Movimientos del mismo commit con la misma ruta y placa se funden en un aviso con el `movementId`
   del primero (§2.1 regla 5), y hay un tope de 100 por bodega y commit (regla 6). La forma de la carga no cambia.
3. **Significado de los nulos.** `fromLocationId`/`toLocationId` nulos significan «ubicación virtual» (en la base nunca son nulos);
   un movimiento virtual→virtual no avisa (§2.1 regla 2).
4. **Punto 4: se omite** la carga de saldos iniciales (`InitialLoad`), no se agrupa (§2.2).
