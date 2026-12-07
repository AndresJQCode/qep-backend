# WMS: número del documento de origen en la tarea (`sourceNumber`)

Rama `feature/task-source-number`. Tarjeta `[backend]` de Lulo CRM. Necesidad: <https://trello.com/c/GnsqTSGS> (la tarjeta `[android]` que lo
consume). Verificado en el código de la rama (worktree `task-source-number`) el 2026-12-06.

## 1. Qué y por qué

Copia literal de la tarjeta:

> [backend] Número del documento de origen en `TaskDto` (pedido, recepción…).
> Qué y por qué: el rediseño de la app Android muestra «T-4821 · Alistar · Pedido 10233» en la tarea, en «Bodega en turno» y en Inicio.
> `TaskDto` trae SourceType y SourceId pero no el número legible del documento de origen; hoy sólo `HandlingUnitDto.orderNumber` lo trae
> (empaque).
> Contrato propuesto: `TaskDto` y `TaskSummaryDto` (Modules.Wms.Application/Tasks/TaskDtos.cs) ganan `sourceNumber: string | null`, el número
> del documento de origen (número de pedido de salida para alistar o empacar, número del documento de entrada para recepción y ubicación).
> Nulo = la tarea no viene de un documento (reabastecimiento, conteo). Rutas: GET /api/v1/tenants/{t}/wms/tasks/{id}, GET .../wms/tasks/mine
> (current y assigned), POST .../tasks/next, POST .../tasks/{id}/claim. Sin permiso ni error nuevo; no cambian sourceType/sourceId ni demás
> campos.
> Criterio de aceptación: la app puede mostrar «Pedido <sourceNumber>» cuando sourceType es un pedido de salida. Prototipo: no aplica
> (backend). Necesidad: https://trello.com/c/GnsqTSGS (tarjeta android que lo consume).

Por qué hace falta en el backend (BFF): la app sólo tiene `sourceType` y `sourceId`. Para dibujar «Pedido 10233» tendría que pedir la ficha
del pedido de salida o del documento de entrada por cada tarea de la lista, con permisos que el operario no necesariamente tiene
(`wms.document.read` sobre pedidos y recepciones) y una consulta por fila con mala señal.

### Lo que hay hoy (verificado)

| Pieza | Dónde | Qué hace |
| --- | --- | --- |
| Orígenes de una tarea | `Modules.Wms.Domain/Tasks/TaskSourceType.cs` | `Manual`, `Incident`, `Receipt`, `OutboundOrder` |
| Qué tipo nace con qué origen | `Modules.Wms.Domain/Tasks/WarehouseTask.cs` | `OutboundOrder` (id del pedido de salida de WMS, no el de Quotations): `CreateReplenish`, `CreatePick`, `CreatePack`, `CreateStage`, `CreateExchange`, `CreateCrossDock`, `CreateReturnPutaway`. `Receipt` (id de la recepción): `CreatePutaway` desde `ConfirmReceipt.cs:114`. `Incident` (id de la novedad): el `Count` de verificación (`TaskIncidentRecorder.cs:130/165`) y el `Putaway` de un sobrante aceptado (`ReceivingIncidentResolver.cs`, `ShortTaskLine.cs:301`). `Manual`, sin id: `CreateMove`, el rescate `POST /tasks/putaway` (`CreatePutawayTask.cs:200/236`) |
| Número del pedido de salida | `OutboundOrder.OrderNumber` (`wms.outbound_orders`), foto del pedido de Quotations | ya en el esquema `wms`: no hace falta leer Quotations |
| Número del documento de entrada | `InboundDocument.SourceNumber` (`wms.inbound_documents.source_number`), foto del número de la orden de compra; la recepción apunta a su documento por `Receipt.InboundDocumentId` | ya en el esquema `wms` |
| Cómo sale hoy `HandlingUnitDto.orderNumber` | `WarehouseTaskDtoComposer.HandlingUnitsOfAsync` | `outboundOrders.FindUntrackedAsync(...)` (una consulta por tarea) y `order?.OrderNumber` al `HandlingUnitDtoComposer` |
| Quién arma `TaskDto` | `WarehouseTaskDtoComposer.ComposeAsync` | `GET /tasks/{id}`, `mine.current`, `next`, `claim` y toda acción del operario o del supervisor que devuelve la tarea |
| Quién arma `TaskSummaryDto` | `WarehouseTaskDtoComposer.ComposeSummariesAsync` (`ToSummary`) | `GET /tasks/mine` (`assigned`, `GetMyTasks.cs:49`) y `GET /tasks` del supervisor (`ListTasks.cs:52`) |
| Tablero | `TaskBoardDto` (operadores, `Recovery`, `CrossDockWaiting`) | **no** usa `TaskSummaryDto`: no cambia |

## 2. Diseño

**Capa y módulo.** Todo en `Wms`, sin cruzar módulos: los dos números ya están copiados en el esquema `wms` (`outbound_orders.order_number`,
`inbound_documents.source_number`). La composición vive en Application (`WarehouseTaskDtoComposer`), la lectura en Infrastructure detrás de
los repositorios que ya son dueños de esas tablas.

**Patrón.** El mismo de `IWarehouseRepository.FindLocationCodesAsync`: un método por lote en el repositorio, sin rastreo, filtrado por
tenant, que devuelve un diccionario id → texto. Dos métodos nuevos:

- `IOutboundOrderRepository.FindOrderNumbersAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken)` →
  `IReadOnlyDictionary<Guid, string>` (id del pedido de salida → `OrderNumber`). Es la versión por lote de lo que hoy hace
  `HandlingUnitsOfAsync` con `FindUntrackedAsync(...).OrderNumber`.
- `IReceiptRepository.FindDocumentNumbersAsync(Guid tenantId, IReadOnlyCollection<Guid> receiptIds, CancellationToken)` →
  `IReadOnlyDictionary<Guid, string>` (id de la recepción → `InboundDocument.SourceNumber`), un `Join` de LINQ entre `Receipt` e
  `InboundDocument` con el `tenant_id` de los dos. Es la versión por lote de `FindDocumentIdAsync`, que ya lee la recepción para llegar a su
  documento.

**Regla de resolución** (pura, en el composer, por tarea):

| `SourceType` | `sourceNumber` |
| --- | --- |
| `OutboundOrder` | `OrderNumber` del pedido de salida `SourceId` |
| `Receipt` | `SourceNumber` del documento de entrada de la recepción `SourceId` |
| `Incident` | `null` (el origen es una novedad, no un documento; ver D-1) |
| `Manual` | `null` |

Si el documento no existe en el tenant, o su número viene vacío o en blanco, `null`: la ficha nunca falla por el número.

**Sin N+1.** El composer agrupa los `SourceId` de las tareas por tipo y hace **a lo sumo dos consultas por composición**, sin importar
cuántas tareas compone: una a `outbound_orders` si hay alguna tarea `OutboundOrder` y una a `receipts ⨝ inbound_documents` si hay alguna
`Receipt`; ninguna si no hay. `ComposeSummariesAsync` (listas `mine.assigned` y `GET /tasks`) resuelve la página entera de una vez;
`ComposeAsync` (una tarea) usa el mismo método con una sola tarea. Las lecturas van a la base sin rastreo, como el resto del composer
(su comentario de clase: lo creado en la transacción ya está enviado con `FlushAsync` antes de componer; los pedidos y recepciones de
origen existen antes que sus tareas).

**DTO.** `string? SourceNumber = null` se agrega **al final** de `TaskSummaryDto` y de `TaskDto`, como parámetro opcional (el precedente de
`BlockedReason`, `QuantityInHand`, `DeliveryKind`…), y viaja como `sourceNumber`. El `summary` de cada DTO lleva la nota BFF de por qué existe.
`TaskDto` lo copia del `summary` que ya arma `ComposeAsync`.

**Alternativas descartadas.**

- *Camino corto*: llamar `outboundOrders.FindUntrackedAsync` (y `receipts.GetAsync` + `documents.GetAsync`) por tarea dentro de `ToSummary`,
  copiando `HandlingUnitsOfAsync`. No: en `mine.assigned` y `GET /tasks` (50 filas) son hasta 100 consultas por página, y carga el pedido
  con líneas sólo para leer un texto.
- *Puerto de lectura nuevo* (`ITaskSourceNumberReader`, como `IPutawayCandidateReader`). No: las tablas ya tienen repositorio dueño, y un
  puerto más es una abstracción y un registro de DI que no aporta nada que dos métodos por lote no den.
- *Columna `source_number` en `wms.tasks`* copiada al crear la tarea. No: migración, siete fábricas y sus llamadores tocados, y un número que
  podría quedar distinto del documento; leerlo al componer cuesta una consulta indexada por PK.
- *Leer Quotations o Compras* (`IWmsOrderReader`, SQL entre módulos). No: el número ya está en `wms` y cruzar módulos agrega un adaptador de
  Bootstrapper sin necesidad.

**Discrepancia con la tarjeta (gana el código).** La tarjeta pone el reabastecimiento como ejemplo de «nulo», pero en el código un
`Replenish` nace con `SourceType = OutboundOrder` y el pedido de salida como `SourceId` (`WarehouseTask.CreateReplenish`), y lo mismo
`Stage`, `Exchange`, `CrossDock` y el `Putaway` de devolución. Como la tarjeta define nulo = «la tarea no viene de un documento», y estas sí
vienen de un pedido, llevan el número del pedido. El conteo sí queda nulo: su origen es `Incident` o `Manual`.

**Contrato: cambia (campo aditivo sourceNumber). Aprobado por el owner el 2026-12-07 («aprobadas todas»), con D-1 y D-2 como se recomendaron
abajo: `Incident` queda `null` y `Replenish` lleva el número del pedido. El paso 5 no se hizo.**

Decisiones del owner (cerradas):

- **D-1. `Putaway` con origen `Incident`** (sobrante de recepción aceptado, o lo que quedó en el muelle tras un faltante). La novedad
  guarda `InboundDocumentId` (`Incident.cs:94`), así que el número del documento de entrada se podría resolver con una tercera consulta por
  lote. Este spec lo deja en `null` (el origen declarado es una novedad, no un documento). Si el owner quiere «Recepción OC-…» también ahí,
  es un paso más (§6, paso 5 opcional) sin cambiar el contrato.
- **D-2. `Replenish` con número** (discrepancia de arriba). El spec implementa lo que dice el código; si el owner prefiere nulo para el
  reabastecimiento, se filtra por `WarehouseTaskType.Replenish` en la regla.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `OutboundOrderRepository.FindOrderNumbersAsync` | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WarehouseRepository.cs` (`FindLocationCodesAsync`: vacío → diccionario vacío, `Distinct`, `AsNoTracking`, `ToDictionaryAsync`) y `OutboundRepositories.cs` (`FindSourceOrderIdAsync`: proyección de una columna) |
| `ReceiptRepository.FindDocumentNumbersAsync` | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/ReceiptRepository.cs` (`FindDocumentIdAsync`) y `InboundDocumentRepository.cs` (`FindClosedSourcesAsync`: lote de ids con `Contains`) |
| Resolución por lote en el composer | `src/Modules/Wms/Modules.Wms.Application/Tasks/WarehouseTaskDtoComposer.cs` (`NamesAsync` y la lectura de `codes` en `ComposeSummariesAsync`: juntar ids, una consulta, diccionario) |
| Campo opcional al final del DTO con nota BFF | `src/Modules/Wms/Modules.Wms.Application/Tasks/TaskDtos.cs` (`QuantityInHand`, `DeliveryKind` y sus `<para>`) |
| Fakes de las pruebas unitarias | `tests/Modules/Wms/Modules.Wms.UnitTests/Tasks/TaskWorld.Writes.cs` (`FakeOutbound`, `FakeCandidates`; el registro en `world.Log`/`LocationReads`) |
| Pruebas del composer | `tests/Modules/Wms/Modules.Wms.UnitTests/Tasks/WarehouseTaskDtoComposerTests.cs` (`ThePickDetailShowsWhatIsInHandAndHowItIsDelivered`, `SummariesReadOnlyTheFirstSourceOfEachTask`) |
| Integración de un `Pick` | `tests/Modules/Wms/Modules.Wms.IntegrationTests/Outbound/OutboundPickingApiTests.cs` con `OutboundTestSupport.cs` (`FakeOrderReader`) |
| Integración de un `Putaway` de recepción | `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/ReceiptConfirmPutawayTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: **BFF**, el motivo se escribe en el DTO; los campos nuevos viajan con su nombre y se agregan sin
  romper a los clientes viejos.
- `CLAUDE.md` § Reglas duras: **TDD obligatorio** (RED antes que GREEN, evidencia literal), **no inventar** (los dos números salen de
  columnas que existen), **la autoridad es el código** (la discrepancia del reabastecimiento, §2), commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador hace TDD con build, unitarias e integración **filtrada por nombre**;
  **no corre el gate** (`.\scripts\test-feature.ps1`); un RED que falla por compilación no levanta contenedores.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (nunca `Set-Content` de PowerShell 5.1); un subagente en
  worktree usa rutas absolutas y `Set-Location` al worktree; `dotnet build ... | tail` esconde el exit code.
- `.claude/rules/wms.md`: «La campana de una tarea sólo lleva ids y el número» — `sourceNumber` **no** entra en `wms.task.notice.v1`, ni en el
  push ni en `wmsTaskChanged`; sólo en los DTO de HTTP. «El barrido y el tablero filtran por los valores que el build conoce
  (`KnownTaskValues`)» — no se toca: la resolución no materializa tareas nuevas. «Un `Count` es a ciegas» — no aplica al número, pero
  ningún campo nuevo puede llevar lo esperado.
- `.claude/rules/wms.md`, orden de bloqueos: componer **no** bloquea nada; las dos lecturas nuevas son sin rastreo y sin `FOR UPDATE`,
  después de los bloqueos que ya tenga la acción.
- `.claude/rules/sql-entre-modulos.md`: **no aplica**; no se lee ninguna tabla de otro módulo ni hay SQL crudo (LINQ sobre `WmsDbContext`).
- `docs/atajos.md` del plugin `qcode-dev-ai`: ante dos caminos, el que respeta los patrones; no hay atajos aprobados en la tarjeta.

## 5. Archivos

Producción:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Wms/Modules.Wms.Application/Tasks/TaskDtos.cs` | `string? SourceNumber = null` al final de `TaskSummaryDto` y de `TaskDto`, con su `<para>` BFF |
| `src/Modules/Wms/Modules.Wms.Application/Outbound/OutboundPorts.cs` | firma de `IOutboundOrderRepository.FindOrderNumbersAsync` |
| `src/Modules/Wms/Modules.Wms.Application/Inbound/IReceiptRepository.cs` | firma de `IReceiptRepository.FindDocumentNumbersAsync` |
| `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/OutboundRepositories.cs` | implementación por lote, sin rastreo, por tenant |
| `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/ReceiptRepository.cs` | implementación por lote con `Join` a `InboundDocument`, tenant en los dos lados |
| `src/Modules/Wms/Modules.Wms.Application/Tasks/WarehouseTaskDtoComposer.cs` | recibe `IReceiptRepository`; `SourceNumbersAsync(tenantId, tasks)` (a lo sumo dos consultas) y la regla de §2; `ToSummary` recibe el diccionario; `ComposeAsync` copia `summary.SourceNumber` a `TaskDto` |

Pruebas:

| Archivo | Responsabilidad |
| --- | --- |
| `tests/Modules/Wms/Modules.Wms.UnitTests/Tasks/TaskWorld.cs` | `Composer()` pasa el fake de recepciones; diccionarios `OutboundNumbers` y `ReceiptNumbers` del mundo; un helper para un `Putaway` con origen `Receipt` si no existe |
| `tests/Modules/Wms/Modules.Wms.UnitTests/Tasks/TaskWorld.Writes.cs` | `FakeOutbound.FindOrderNumbersAsync` y un `FakeReceipts : IReceiptRepository` (sólo el método nuevo; el resto `NotSupportedException`) que anotan cada lectura en `world.Log` con los ids pedidos |
| `tests/Modules/Wms/Modules.Wms.UnitTests/Tasks/WarehouseTaskDtoComposerTests.cs` | pruebas unitarias del §6, pasos 1 a 3 |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/Outbound/OutboundPickingApiTests.cs` | `Pick` real: `claim`, `next`, `mine` y `GET /tasks/{id}` con el número del pedido |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/ReceiptConfirmPutawayTests.cs` | `Putaway` real de una recepción confirmada con el número de la orden de compra |

No cambian: migraciones (no hay), `WmsInfrastructureExtensions.cs` (los repositorios ya están registrados y el composer se resuelve por
constructor), permisos, códigos de error, `TaskBoardDto`, avisos en vivo y campana, `tests/ArchitectureTests/`.

## 6. Pasos

Cada paso: prueba primero (RED con evidencia), cambio mínimo (GREEN), commit propio. Unitarias con
`dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~<Nombre>"`; integración filtrada por el nombre de la
prueba, nunca la clase completa ni el gate.

1. **El detalle de un `Pick` trae el número de su pedido.**
   - RED: `WarehouseTaskDtoComposerTests.APickShowsTheOrderNumberOfItsOutboundOrder` — el mundo registra el pedido de salida del `Pick` con
     número `"10233"`; `ComposeAsync(pick)` da `dto.SourceNumber == "10233"` y `dto.SourceType == "OutboundOrder"`. Y
     `ATaskWithoutADocumentHasNoSourceNumber` — un `Move` (`Manual`) y un `Count` de novedad (`Incident`) dan `SourceNumber == null` y
     `world.Log` no registra ninguna lectura de números. Falla por compilación (`TaskDto` no tiene `SourceNumber`, el fake no tiene el
     método): la evidencia es la salida del build, sin contenedores.
   - GREEN: campo en los dos DTO, `FindOrderNumbersAsync` (interfaz, implementación, fake), `SourceNumbersAsync(tenantId, tasks)` en el
     composer sólo con la rama `OutboundOrder`, llamado desde `ComposeAsync` con la tarea; `ToSummary` recibe el diccionario
     (`ComposeSummariesAsync` todavía le pasa uno vacío: lo cubre el paso 3).
   - Commit: `feat(wms): add source number of the outbound order to tasks`.
   - Cubre el criterio de aceptación en la composición.

2. **Un `Putaway` de recepción trae el número del documento de entrada.**
   - RED: `WarehouseTaskDtoComposerTests.APutawayFromAReceiptShowsTheNumberOfItsInboundDocument` — `Putaway` con origen `Receipt` y el
     mundo con la recepción → documento número `"OC-0042"`; `ComposeAsync` da `"OC-0042"`. Y `AMissingSourceDocumentLeavesTheNumberNull` —
     un `Pick` cuyo pedido no está en el mundo y un `Putaway` cuya recepción no está dan `null` sin lanzar. Falla por compilación
     (`FakeReceipts`, el método del repositorio y el parámetro nuevo del composer no existen).
   - GREEN: `FindDocumentNumbersAsync` (interfaz, implementación con `Join`, fake), el composer recibe `IReceiptRepository` y agrega la rama
     `Receipt`; número vacío o en blanco → `null`.
   - Commit: `feat(wms): add source number of the inbound document to putaway tasks`.

3. **Las listas resuelven los números en lote.**
   - RED: `WarehouseTaskDtoComposerTests.SummariesResolveSourceNumbersWithOneReadPerSourceType` — tres `Pick` de dos pedidos, un `Putaway`
     de recepción y un `Move`; `ComposeSummariesAsync` da los números de cada uno (y `null` en el `Move`), y `world.Log` registra
     **exactamente una** lectura de pedidos (con los dos ids, sin repetir) y **una** de recepciones. Falla por aserción: tras los pasos 1 y 2
     `ComposeSummariesAsync` todavía no resuelve números (todos `null`).
   - GREEN: `ComposeSummariesAsync` llama `SourceNumbersAsync` una vez con todas las tareas de la página.
   - Commit: `feat(wms): resolve task source numbers in batch for lists`.

4. **El contrato por HTTP contra Postgres** (integración en GREEN, una corrida filtrada por el nombre de cada prueba). Verifica los
   adaptadores reales (el LINQ de los dos métodos contra el esquema migrado) y las rutas de la tarjeta; el RED del comportamiento ya quedó en
   los pasos 1 a 3. Si alguna falla, es un defecto del adaptador y se corrige aquí.
   - Pruebas: `OutboundPickingApiTests.TheClaimedPickCarriesTheOrderNumber` — con el pedido liberado y asignado (`FakeOrderReader` da el número),
     `POST /tasks/{id}/claim` y `GET /tasks/mine` (`current`) responden `sourceNumber` igual al `orderNumber` del pedido de salida, y
     `GET /tasks/{id}` también; y `OutboundPickingApiTests.TheNextPickAndTheAssignedListCarryTheOrderNumber` — `POST /tasks/next` lo trae
     en `task`, y un `Pick` asignado a otro operario sale en `mine.assigned[*].sourceNumber`.
     `ReceiptConfirmPutawayTests.ThePutawayOfAConfirmedReceiptCarriesThePurchaseOrderNumber` — tras confirmar, `GET /tasks/{id}` del
     `Putaway` generado responde `sourceNumber` = `sourceNumber` del documento de entrada.
   - Cambio: sólo lo que pida la traducción de EF (el `Join` y el `Contains`), si algo falla.
   - Commit: `test(wms): cover task source number over HTTP`.
   - Cubre el criterio de aceptación de punta a punta: la app recibe `sourceNumber` con `sourceType = OutboundOrder`.

5. **(Sólo si el owner responde D-1 a favor.)** `WarehouseTaskDtoComposerTests.APutawayFromAReceivingIncidentShowsItsInboundDocument` —
   `Putaway` con origen `Incident` cuya novedad tiene `InboundDocumentId` → número del documento; tercera lectura por lote
   (`IIncidentRepository` o `IInboundDocumentRepository`, método por lote nuevo con el mismo patrón). Sin respuesta, no se hace.

## 7. Atajos prohibidos

- Resolver el número con una consulta por tarea (`FindUntrackedAsync` o `GetAsync` dentro de `ToSummary` o de un `foreach`).
- Cargar el pedido o el documento completo (con líneas) sólo para leer el número.
- Leer Quotations o Compras, o escribir SQL crudo, para un dato que ya está en el esquema `wms`.
- Agregar una columna o una migración para guardar el número en la tarea.
- Calcular el número en el endpoint, en el handler o en la app en vez del composer; o devolverlo sólo en `TaskDto` y no en
  `TaskSummaryDto` (la lista `mine.assigned` lo necesita).
- Poner `sourceNumber` en la campana, el push o `wmsTaskChanged`.
- Tragarse un error de la consulta con `try/catch` para devolver `null`: `null` es sólo «sin documento» o «documento no encontrado».
- Cambiar el orden o el tipo de los parámetros existentes de los DTO (el campo va al final y es opcional).
- Pruebas que sólo miran el status HTTP sin afirmar el valor de `sourceNumber`.

## 8. Lo que queda al criterio del implementador

- El nombre y la forma exacta del helper privado del composer (`SourceNumbersAsync` o similar) y si devuelve un diccionario por id de
  tarea o por (tipo, id de origen).
- Cómo arma los fakes y los datos del mundo de pruebas unitarias, siempre que registren cada lectura con sus ids.
- Qué prueba de integración existente reutiliza como andamio (`OutboundTestSupport`, `PutawayTestSupport`) y los nombres finales de las
  pruebas, si conserva lo que afirma cada una.
- El texto de la nota BFF en los DTO.
