# 991 - WMS: límites del conteo por RFID con muchos saldos y al contabilizar

- **Tarjeta:** 991 (`[backend]`, `Deuda:`), https://trello.com/c/GtOf3cDl · **Clase:** compleja
- **Rama:** `fix/wms-rfid-count-limits-991` (sale de `develop`, con la 976 adentro, merge `5ecb749ab`)
- **Viene de:** `docs/superpowers/specs/2026-12-31-wms-rfid-count-design.md` («el spec de la 974») y
  `docs/superpowers/specs/2026-12-31-wms-rfid-count-slots-design.md` («el spec de la 976»)

## Qué y por qué

El conteo por RFID quedó con cinco límites conocidos: con más de 200 saldos que no cuadran algunos no se cuentan nunca; un envío toma un candado
por cada uno; la tarea de un producto por lote no se puede cerrar en 0; un movimiento común se puede cruzar con la entrada de un producto no
esperado; y contabilizarla pide otra conexión con el candado de la estantería puesto. Los cinco se confirmaron leyendo el código.

Criterios de aceptación (texto de la tarjeta; la numeración es de este spec):

| Criterio | Pasos |
| --- | --- |
| **CA-1.** Con 250 saldos que no cuadran, envíos sucesivos terminan pidiendo el conteo de los 250, aunque las primeras tareas ya se hayan cerrado; con una prueba. | 1, 2, 4 |
| **CA-2.** El número de candados por envío tiene un tope conocido, y las tareas ya abiertas se siguen reutilizando. | 3, 4 |
| **CA-3.** La tarea de un producto por lote no esperado se puede cerrar en 0 sin lote, y no propone ajuste; con lote sigue igual. Si cambia el contrato de `count`, se comenta para `[android]`. | 5 |
| **CA-4.** Una prueba cruza un movimiento común con la contabilización de un producto no esperado y quedan sólo las unidades reales. | 6, 7 |
| **CA-5.** Una prueba de pool pequeño muestra que contabilizar no agota las conexiones, o se corrige. | 8, 9 |

Necesidad: https://trello.com/c/wGTCYyvJ

Prototipo: no hay

Evidencia: ninguna

## Diseño

Términos de `docs/glosario.md`: Conteo por RFID, Estantería, Slot.

| Pendiente | Capa | Pieza | Patrón |
| --- | --- | --- | --- |
| 1 | Domain, `Control` | `RfidCountRules.NextToCount`, `AskedCount` | Regla pura, junto a `SlotsToCount` |
| 1 | Application, `Tasks` | `IWarehouseTaskRepository.FindLastCountsAsync` | Consulta de conjunto, como `FindOpenCountsAsync` |
| 2 | Application, `Incidents` | `TaskIncidentRecorder.LockCountTargetsAsync` | El método de la 976, con tope |
| 2, 4 | Application y Infrastructure | `IWmsUnitOfWork.LockAllAsync` y `LockAllSharedAsync` | `LockAsync`, para varias claves en una ida |
| 2 | Application, `Tasks` | `IWarehouseTaskRepository.LockManyAsync` | `FOR UPDATE` ordenado por id, como las placas del ledger |
| 3 | Application, `Tasks` | `CountTaskLineHandler`, `BlindCountOnHand.HasNoneAsync` | Regla en el handler que ya la tiene |
| 4 | Application, `Inventory` | `StockVariantLock` | Clave de candado, como `RfidCountLock` |
| 4 | Infrastructure | `InventoryLedger`, `StockReadQueries.LockBalancesAsync` | Compartido para quien mueve, exclusivo para quien exige ausencia, como `ReferenceLock` |
| 5 | Application, `Control` | `PostAdjustmentHandler`, `AdjustmentDtoComposer` | Lo de otra conexión va antes de la transacción, como `SubmitRfidCountHandler` |
| 5 | Application y Infrastructure | `IDefaultVariantProfiles` | Extrae `InventoryLedger.CreateDefaultProfileAsync` |

Sin migración, ruta, permiso, código de error ni módulo nuevos.

### Pendiente 1: a qué saldos se les pide primero

Un envío elige, entre las claves que no tienen un `Count` abierto, **las que hace más tiempo no se piden**: primero las que nunca tuvieron un `Count`
y después por la fecha de creación de su último `Count`, de la más vieja a la más nueva. Los empates van por `StockKeyComparer`.

- **Por qué nadie queda fuera:** lo elegido pasa al final de la fila en cuanto se pide. Con N claves sin tarea abierta, a cada
  una le toca a más tardar en `ceil(N / 200)` envíos, aunque las ya contadas sigan sin cuadrar porque su ajuste no se aprueba.
- **De dónde sale:** `wms.tasks.created_at` de las tareas `Count` con una línea de esa clave, en cualquier estado (también `Cancelled`: se pidió) y
  de cualquier origen. Ya está guardado, así que no hay migración. `rfid_count_tasks` no sirve: no conoce las que abrió una novedad.
- **Lote:** al cerrar, la línea guarda el lote escaneado (`WarehouseTaskLine.RecordCount`). Por eso una clave **sin lote** cuenta como pedida si hubo un
  `Count` de su dueño, slot, variante y estado **con cualquier lote**. Sin esto, la de un no esperado por lote sería siempre «nunca pedida» y
  ganaría siempre. Una clave con lote sólo mira el suyo.
- **Muelle de recepción:** `Available` y `Received` son una clave, como en `BlindCount`.
- El orden de `items` y de creación no cambia: la prioridad sólo decide **quién entra**. La consulta corre únicamente cuando no caben todas.

### Pendiente 2: tope de candados

Un envío maneja **a lo sumo 1.000 tareas** (`MaxCounts`), y de ellas **a lo sumo 200 nuevas** (`MaxNewCounts`, sin cambio). `LockCountTargetsAsync`:

1. Con `rfid-count` ya tomado, lee sin bloquear los `Count` abiertos de todas las claves (`FindOpenCountsAsync`). Las claves que ya tienen uno se
   **reutilizan**: las primeras 1.000, en el orden recibido.
2. De las que no tienen, elige `min(200, 1.000 − reutilizadas)` con `NextToCount`.
3. Toma el `count-key` **sólo de las elegidas**, en orden de `StockKeyComparer` y en una sentencia (`LockAllAsync`).
4. Vuelve a buscar los abiertos de las elegidas: otro pudo crear uno mientras se esperaba.
5. Bloquea en una sentencia, por id, las filas de las reutilizadas y de las halladas en 4 (`LockManyAsync`), y relee su estado y número.
6. Devuelve en el orden recibido: las abiertas con su tarea y las elegidas sin tarea (a crear). Las demás **no vienen**.

| Candado de un envío | Tope |
| --- | --- |
| `rfid-count` | 1 |
| `count-key` | 200 |
| Filas de `wms.tasks` | 1.000 |
| `adj-seq`, `incident-seq`, `task-seq` | 3 |

- **Las filas reutilizadas sí se bloquean.** `rfid_count_tasks` tiene FK a `tasks`, y guardarla pide `FOR KEY SHARE` de cada fila. Si se pidiera
  sólo al guardar, el envío ya tendría `adj-seq` y esperaría la fila de un operario que está cerrando su `Count` y espera `adj-seq`: un bloqueo mutuo.
- **Una reutilizada que se cerró mientras se esperaba su fila no se vuelve a crear en ese envío:** su `count-key` no se tomó y pedirlo después de la fila
  invierte el orden. Entra en el siguiente. Cambia lo que decía el spec de la 976 («si ya cerró crea otra»), sólo para esa carrera.
- **Con 1.000 abiertas en la estantería no se abren más** hasta que se cierre alguna. Si las novedades la pasaran de 1.000, las que sobran no salen en
  `taskNumbers` y tampoco se duplican.
- `LockCountTargetAsync` (novedades y frescura) conserva su firma y siempre toma el `count-key`, porque ahí se enlaza una novedad.

### Pendiente 3: cerrar en 0 sin lote

En `CountTaskLineHandler`, con variante por lote, línea sin lote y sin lote escaneado:

| `quantityCounted` | El sistema tiene en ese slot, de ese dueño y variante | Respuesta |
| --- | --- | --- |
| 0 | Nada, en ningún lote, estado ni placa | 200; la línea cierra sin lote. `CountVerificationHook` compara 0 con 0: no propone nada |
| 0 | Algo | 422 `wms.lot.required`, igual que hoy |
| Mayor que 0 | Cualquier cosa | 422 `wms.lot.required`, igual que hoy |

- **Por qué se mira el saldo:** un `Count` sin lote nace también de un faltante (`TaskCountRecordingApiTests.ArrangeLotCountingAsync`: 10 del lote L1 y tarea
  sin lote). Aceptar 0 ahí compararía contra «sin lote», daría «sin diferencia» y cerraría la novedad escondiendo el faltante.
- **Por qué no se mira el origen:** el envío reutiliza un `Count` que abrió una novedad, y ese también es «la tarea de un producto no esperado».
- **A ciegas:** ni el mensaje ni el código dicen cuánto ni de qué lote. Sí se deduce que hay algo registrado; es la misma respuesta de hoy.
- `CountVerificationHook` y el validador no se tocan.

**Cambio de contrato** de `POST /api/v1/tenants/{tenantId}/wms/tasks/{id}/lines/{lineId}/count`: el cuerpo y la respuesta son iguales; un caso que
respondía 422 `wms.lot.required` ahora puede responder 200. Es compatible con versiones viejas de la app. Para `[android]` (lo comenta quien coordina):
hoy la app **ni llega a enviar**, porque `LineStep.product` bloquea toda línea por lote sin lote con «Esta línea necesita lote. Avísale al supervisor.».
Tiene que dejar escribir 0 con `lotId: null` y seguir tratando `wms.lot.required` como hoy. El backend se despliega antes que esa app.

### Pendiente 4: un movimiento común contra la entrada de un no esperado

La entrada vale mientras el producto siga **ausente** de toda la estantería, y una fila que no existe no se puede bloquear. Se usa un candado por
**producto de la empresa**, `StockVariantLock.KeyFor(tenantId, variantId)` = `stock-variant:{tenantId:N}:{variantId:N}`:

- **Compartido, todo el que mueve o bloquea saldos.** Se toma en los dos únicos lugares por donde pasan: `InventoryLedger.PostAsync` (el único
  escritor de saldos, `WmsLayerTests`; lo usan tareas, recepción, despacho, asignación, cancelaciones, eventos de inventario, reversos, novedades, carga inicial
  y ajustes) y `StockReadQueries.LockBalancesAsync` (la asignación bloquea saldos **antes** de llamar al ledger). Dos compartidos no se esperan.
- **Exclusivo, sólo quien contabiliza la entrada de un no esperado**, en `CountVarianceFreshness.LockBalancesAsync`, antes de los saldos y de la última
  comprobación. Los demás ajustes no lo toman.

| Orden | Resultado |
| --- | --- |
| El movimiento ya escribió y no ha confirmado | La contabilización espera, lo ve y responde 412 `concurrency.conflict`, como ya hace `LockBalancesAsync`. El reintento responde 422 `wms.adjustment.count_stale` y pide el recuento |
| El movimiento llega con la entrada comprobada y sin confirmar | Espera unos milisegundos y se asienta después |

**Lo que no cubre:** en el segundo caso el movimiento queda posterior a la entrada, igual que si llegara minutos más tarde (un celular sin conexión). Si era la
misma mercancía, el siguiente conteo lo muestra. No se puede rechazar un movimiento que el operario ya hizo, ni saber que es la misma. Lo que se
cierra es la ventana de la tarjeta: ya nada confirma entre la última comprobación y el asiento sin que se vea.

**Orden completo de candados** (reemplaza el de la 976 en `wms.md`; cada camino toma un subconjunto y siempre en este orden):

1. Operario (`task-member`).
2. Documento: `inventory-document`, o el del ajuste, que es `try` y no espera.
3. `rfid-count` de la estantería.
4. Fila de la tarea → sus dependientes, por id.
5. `count-key`, en orden de `StockKeyComparer` → filas de los `Count` abiertos, por id.
6. Numeraciones: `adj-seq` → `incident-seq` → `task-seq` en el conteo por RFID; los demás caminos, como hoy.
7. Placas, por id → series, por id.
8. **`stock-variant`** (nuevo), por clave en orden ordinal. Exclusivo, a lo sumo uno por transacción.
9. Saldos, en orden de `StockKeyComparer` → reservas llevadas.
10. Cola de cambios de saldo, al guardar.

`RfidTagLock` va aparte: quien lo toma no toma ninguno de estos.

**Por qué no hay bloqueo mutuo.** Quien tiene el exclusivo sólo espera saldos de ese producto, y todo el que tenga uno bloqueado tomó antes el compartido:
con el exclusivo concedido no queda ninguno. Mientras lo espera tiene su documento, que nadie espera, y `rfid-count`, que sólo piden envíos y otras
contabilizaciones **antes** de tener saldos. Una entrada de no esperado tiene un solo producto y no viene de un `Count`, así que no numera. Entre
compartidos sólo puede haber espera detrás de un exclusivo **en cola**; PostgreSQL deshace ese ciclo reordenando la cola, sin abortar a nadie. Por eso `LockBalancesAsync`
también toma el compartido: sin él, la asignación tendría el saldo y pediría después el candado, y ahí sí se trabarían.

**Costo:** una ida más por llamada al ledger. Un lote tiene como mucho 500 movimientos (`LedgerBatch.MaxEntries`), así que cabe en la tabla de candados.
Mientras dura una entrada se frena sólo ese producto, no la bodega.

| Alternativa | Por qué no |
| --- | --- |
| Comprobar después de asentar, en la misma transacción | En READ COMMITTED no ve lo que otro escribió y no ha confirmado: los dos confirman |
| `SERIALIZABLE` | Sólo protege si **todos** los que mueven también lo son; habría que reintentar `40001` en cada camino, y rompe «candado y después leer» |
| `rfid-count` compartido en los movimientos | El ledger tendría que saber la estantería de cada ubicación, y ese candado va **antes** de las tareas: invertiría el orden |
| Exclusivo por bodega | Frena toda la bodega; lo prohíbe la tarjeta |
| Bloquear las filas de los slots | El movimiento las pide por FK al guardar, después de los saldos: orden inverso |
| **Camino corto:** dejar la ventana documentada | No cumple CA-4 |

### Pendiente 5: contabilizar sin otra conexión

Hoy, dentro de la transacción, `PostAdjustmentHandler` pide otra conexión para los módulos de la empresa y la membresía (antes del candado), el huso si rechaza, el
perfil por defecto (`InventoryLedger.CreateDefaultProfileAsync`) y Catalog y los nombres (`AdjustmentDtoComposer`). Todo va **antes** de `BeginTransactionAsync`:

1. Permiso y `scope.Key`, como hoy.
2. `adjustments.FindAsync`, sin rastreo: 404, autorización por dueño y bodega, versión y `EnsurePostable`.
3. `caller.RequireAsync` y `numberingDay.OfAsync`. Sólo se llaman antes: `WmsCaller` y `TenantClock` ya recuerdan su respuesta en el mismo scope.
4. `IDefaultVariantProfiles.EnsureAsync` con las variantes de las líneas.
5. `composer.LoadContextAsync`: Catalog, lotes, unidades, nombres y dueños.
6. Transacción, documento, `GetAsync` **con rastreo**, y otra vez versión y `EnsurePostable`: la lectura de afuera no decide nada. Lo demás igual, y
   al final `composer.ComposeAsync(adjustment, null, context, …)`.

El contexto no envejece: con la misma versión el ajuste tiene las mismas líneas y las mismas personas. Con esto, entre `rfid-count` y el commit sólo se usa la
conexión propia. Los códigos no cambian; un ajuste que no existe o de otra versión se responde antes que `wms.document.busy`. Un perfil por defecto
creado para una contabilización que después falla se queda, como hoy en el ledger.

**No se toca:** `approve`, que también compone con la transacción abierta pero no toma la estantería; ni la devolución de un `CrossDock`, que no aplica a una
entrada de no esperado.

### Despliegue

Sin migración ni revisión de `Up`. `count-key` y `rfid-count` conservan su formato. Un pod viejo no toma `stock-variant`: mientras dure el rollout, la ventana
del pendiente 4 sigue como hoy.

### Decisiones

- Decisión tomada: entran primero las claves que nunca se pidieron y después las de último `Count` más viejo; alternativa: saltar las que tienen un ajuste sin aprobar; se deshace con: `NextToCount`; fuente: `AClosedCountIsNotReused` (una cerrada se vuelve a pedir) y que un ajuste puede quedarse meses sin aprobar.
- Decisión tomada: la fecha sale de `wms.tasks`; alternativa: una columna o tabla nueva; se deshace con: otra consulta en `FindLastCountsAsync`; fuente: `WarehouseTaskModel.cs` (`created_at` y el índice de `from_location_id`).
- Decisión tomada: una clave sin lote cuenta como pedida con cualquier lote; alternativa: la clave exacta; se deshace con: esa condición de `NextToCount`; fuente: `WarehouseTaskLine.RecordCount`, que guarda el lote escaneado.
- Decisión tomada: a lo sumo 1.000 tareas por envío, 200 de ellas nuevas; alternativa: tope sólo a los `count-key`; se deshace con: las dos constantes; fuente: CA-2 y la FK de `rfid_count_tasks`, que obliga a bloquear también las filas.
- Decisión tomada: una tarea reutilizada que se cierra durante la espera se vuelve a pedir en el siguiente envío; alternativa: tomar el `count-key` de todas; se deshace con: incluirlas en el paso 3; fuente: el orden `count-key` → `Count` de `wms.md`.
- Decisión tomada: el 0 sin lote se acepta si no hay existencias del producto en el slot, sin mirar el origen de la tarea; alternativa: sólo las de origen `RfidCount`, o aceptarlo siempre; se deshace con: la condición de `CountTaskLineHandler`; fuente: `ArrangeLotCountingAsync` y la reutilización de tareas de una novedad.
- Decisión tomada: con existencias responde el mismo 422 `wms.lot.required`; alternativa: proponer un ajuste por lote; se deshace con: una rama en `CountVerificationHook`; fuente: CA-3 («con lote sigue igual») y `OperationKey`, única por empresa en las novedades.
- Decisión tomada: candado compartido y exclusivo por producto de la empresa; alternativa: por bodega y producto, o por slot; se deshace con: `StockVariantLock.KeyFor` y sus tres usos; fuente: `StockKey`, que no trae bodega, y que una entrada de no esperado es rara y dura milisegundos.
- Decisión tomada: el compartido se toma en el ledger y en `LockBalancesAsync`; alternativa: en cada handler; se deshace con: quitar las dos llamadas; fuente: `WmsLayerTests` (un solo escritor) y `OutboundAllocator`, que bloquea saldos antes.
- Decisión tomada: si un movimiento se cruza, 412 y el reintento da 422; alternativa: rechazar y pedir el recuento en la misma petición; se deshace con: no aplica, es lo que ya hace `LockBalancesAsync`; fuente: `CountVarianceFreshness`, donde ya con los saldos no se puede tomar `count-key`.
- Decisión tomada: todo lo de otra conexión va antes de la transacción, no sólo antes de la estantería; alternativa: moverlo sólo antes de `LockRackAsync`; se deshace con: volver a llamarlo adentro; fuente: con tantas transacciones como conexiones, cada una con la suya, pedir otra también agota el pool.
- Decisión tomada: extraer `IDefaultVariantProfiles` del ledger; alternativa: `GetOrCreateDefaultAsync` y guardar en el contexto del handler; se deshace con: devolver el método al ledger; fuente: `InventoryLedger.CreateDefaultProfileAsync`, que explica por qué va en un scope propio.

## Código a imitar

`W/` es `src/Modules/Wms/`, `U/` es `tests/Modules/Wms/Modules.Wms.UnitTests/` e `I/` es `tests/Modules/Wms/Modules.Wms.IntegrationTests/`.

| Pieza nueva | Archivo |
| --- | --- |
| `NextToCount` | `W/Modules.Wms.Domain/Control/RfidCountRules.cs` (`SlotsToCount`) |
| `FindLastCountsAsync` | `W/Modules.Wms.Infrastructure/Persistence/WarehouseTaskRepository.cs` (`FindOpenCountsAsync`) |
| `LockManyAsync` | `W/Modules.Wms.Infrastructure/Persistence/InventoryLedger.cs` (`LockHandlingUnitsAsync`, el `ORDER BY id FOR UPDATE`) |
| `LockAllAsync`, `LockAllSharedAsync` | `W/Modules.Wms.Infrastructure/Persistence/WmsUnitOfWork.cs` (`LockAsync`) y `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs` (compartido y exclusivo) |
| `StockVariantLock` | `W/Modules.Wms.Application/Control/RfidCountLock.cs` |
| `IDefaultVariantProfiles` | `W/Modules.Wms.Infrastructure/Persistence/InventoryLedger.cs` (`CreateDefaultProfileAsync`) y `WmsProvisioner.cs` |
| Lo externo antes de la transacción | `W/Modules.Wms.Application/Control/SubmitRfidCount.cs` |
| Carrera sin espera fija | `I/RfidCountSlotTests.cs` (`ACountWaitsForWhoeverIsOpeningTheSameSlot`) y `tests/Shared/AdvisoryLockQueue.cs` |
| Pool chico | `I/RfidCountPoolTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; no inventar; aislamiento por empresa en cada consulta; textos en español tuteando; `Session:` en cada commit.
- `.claude/rules/wms.md`: orden de bloqueos; un solo escritor de saldos; el `Count` es a ciegas y `count` no toma `count-key`; nada de otra conexión con la
  estantería tomada; `count_stale` se guarda antes del `throw`; `NextNumbersAsync` para varias.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca base ni HTTP va en `UnitTests`; `RentAsync()`; host propio sólo con su motivo escrito.
- `.claude/rules/infra-valkey-sesiones.md` y `sql-entre-modulos.md`: no se activan; no hay caché ni SQL de otro módulo.
- `docs/glosario.md`: Conteo por RFID, Estantería, Slot.

## Archivos

Crear:

- `W/Modules.Wms.Domain/Control/AskedCount.cs`: clave y fecha de su último `Count`.
- `W/Modules.Wms.Application/Inventory/StockVariantLock.cs`: la clave del candado por producto, sus reglas y el orden completo.
- `W/Modules.Wms.Application/Inventory/IDefaultVariantProfiles.cs`: puerto para dejar guardados los perfiles que faltan.
- `W/Modules.Wms.Infrastructure/Persistence/DefaultVariantProfiles.cs`: el código que hoy está en el ledger.
- `I/StockVariantLockTests.cs`: quién espera a quién en el ledger y en `LockBalancesAsync`.

Modificar:

- `W/Modules.Wms.Domain/Control/RfidCountRules.cs`: `NextToCount`.
- `W/Modules.Wms.Application/WmsPorts.cs`: `LockAllAsync` y `LockAllSharedAsync` en `IWmsUnitOfWork`.
- `W/Modules.Wms.Application/Tasks/IWarehouseTaskRepository.cs`: `FindLastCountsAsync` y `LockManyAsync`.
- `W/Modules.Wms.Application/Incidents/TaskIncidentRecorder.cs`: elección, topes y candados en una ida; `OpenCountsAsync` sin `maxNew`. `OpenRecountAsync` **no**
  se toca (la cambia la 988).
- `W/Modules.Wms.Application/Control/SubmitRfidCount.cs`: pasa los topes; comentario de `MaxNewCounts`.
- `W/Modules.Wms.Application/Control/RfidCountLock.cs`: el comentario del orden remite a `StockVariantLock`.
- `W/Modules.Wms.Application/Control/BlindCountOnHand.cs`: `HasNoneAsync`.
- `W/Modules.Wms.Application/Tasks/CountTaskLine.cs`: sólo el handler. El validador lo cambia la 988.
- `W/Modules.Wms.Application/Control/CountVarianceFreshness.cs`: el exclusivo en `LockBalancesAsync` y los comentarios.
- `W/Modules.Wms.Application/Inventory/IStockReadQueries.cs`: el comentario de `LockBalancesAsync` (también toma el compartido).
- `W/Modules.Wms.Application/Control/PostAdjustment.cs`: lo externo antes de la transacción.
- `W/Modules.Wms.Application/Control/IAdjustmentRepository.cs`: `FindAsync`, sin rastreo.
- `W/Modules.Wms.Application/Control/AdjustmentDtos.cs`: sólo `AdjustmentDtoComposer` (`LoadContextAsync` y la sobrecarga). Los DTO los cambia la 988.
- `W/Modules.Wms.Infrastructure/Persistence/WmsUnitOfWork.cs`, `WarehouseTaskRepository.cs`, `AdjustmentRepository.cs`: las implementaciones.
- `W/Modules.Wms.Infrastructure/Persistence/InventoryLedger.cs`: el compartido, y usa `IDefaultVariantProfiles`.
- `W/Modules.Wms.Infrastructure/Persistence/StockReadQueries.cs`: el compartido en `LockBalancesAsync`; recibe `IWmsUnitOfWork`.
- `W/Modules.Wms.Infrastructure/WmsInfrastructureExtensions.cs`: registra `IDefaultVariantProfiles` (scoped).
- `U/Control/RfidCountRulesTests.cs`, `U/Tasks/TaskIncidentRecorderCountTests.cs`: los casos nuevos.
- `U/Tasks/TaskWorld.Writes.cs` y los demás dobles de `IWmsUnitOfWork`, `IWarehouseTaskRepository` e `IAdjustmentRepository` que dejen de compilar.
- `I/RfidCountSlotTests.cs`: 250 saldos, candados, cierre en 0 y la carrera con el movimiento.
- `I/Tasks/TaskCandidateQueryTests.cs`: `FindLastCountsAsync`.
- `I/Tasks/TaskCountRecordingApiTests.cs`: el 0 sin lote con existencias.
- `I/RfidCountPoolTests.cs`: contabilizar con el pool chico.
- `README.md`: § «Conteo por RFID» (prioridad, topes, cierre en 0, concurrencia), y `wms.lot.required` al contar.
- `.claude/rules/wms.md`: el orden completo, `stock-variant` y las entradas de la 974 y la 976 que dejan de ser ciertas («hasta 200 nuevos… sólo mientras los
  primeros sigan abiertos», «Un movimiento común no toma el candado…»).

`docs/estado.md` y su registro no van en la rama.

## Pasos

Cada paso es RED y luego GREEN, con evidencia literal, y cierra con su commit. Un RED de compilación se prueba con el build. La integración se filtra por
nombre. Una revisión al terminar cada bloque.

### Bloque 1: qué se cuenta y cómo se cierra (pendientes 1, 2 y 3)

**1. La regla de prioridad** (cubre CA-1). Primero, en `RfidCountRulesTests`:

- `WhatWasNeverAskedGoesFirst`: tres claves, la primera pedida ayer, y tope 2 → las otras dos.
- `ThenTheOnesAskedLongestAgo`: tres pedidas hace 1, 3 y 2 días, tope 2 → las de 3 y 2.
- `SuccessiveCountsReachEverySlot`: 450 claves y tope 200; cada vuelta marca como pedidas las elegidas → a la tercera se pidieron todas.
- `ASlotWithoutLotWasAskedIfAnyLotWasCounted`: clave sin lote e historia con L1 → cuenta como pedida; una clave con L2 e historia de L1, no.
- `AtTheReceivingDockBothStatusesShareTheirHistory`: historia `Received`, clave `Available` en el muelle → pedida; fuera del muelle, no.
- `TiesFollowTheStockKeyOrder`: ninguna pedida, recibidas en desorden → las primeras por `StockKeyComparer`.

Cambio:

```csharp
public sealed record AskedCount(StockKey Key, DateTimeOffset LastAskedAt);
// RfidCountRules:
public static IReadOnlySet<StockKey> NextToCount(
    IReadOnlyList<StockKey> keys, IReadOnlyList<AskedCount> history, Func<Guid, bool> isReceiving, int max);
```

**2. Cuándo se pidió cada una** (cubre CA-1). Primero, `TaskCandidateQueryTests.FindLastCountsAsyncReturnsTheNewestOfEachKey`: dos `Count` cerrados de una
clave → la fecha del segundo; uno cancelado cuenta; uno abierto también; un `Move` del mismo slot, otra bodega y otra empresa, no.

Cambio, en `IWarehouseTaskRepository`:

```csharp
Task<IReadOnlyList<AskedCount>> FindLastCountsAsync(
    Guid tenantId, Guid warehouseId, IReadOnlyCollection<StockKey> keys, CancellationToken cancellationToken);
```

`GROUP BY` dueño, slot, variante, lote y estado con `max(created_at)`, filtrando por bodega, slots y variantes. **No** cruza la clave exacta: el lote y el muelle
los resuelve la regla. Salta un estado que este build no conoce, como `FindOpenCountsAsync`.

**3. Candados con tope** (cubre CA-2). Primero, en `TaskIncidentRecorderCountTests`, con `TaskWorld`:

- `OnlyTheChosenOnesAndTheOpenOnesComeBack`: tres claves, la primera con `Count` abierto, y 1 nueva permitida → la abierta con su número y la segunda sin
  tarea; la tercera no viene. Reemplaza a `TheLimitCountsOnlyNewTasksAndKeepsTheOrder`, porque el tope cambió de método.
- `TheOpenOnesUseUpTheTotal`: total 2, dos abiertas y una sin tarea → sólo las dos abiertas.
- Las otras dos pruebas del archivo sólo pierden el argumento `maxNew`.

Cambio:

```csharp
// IWmsUnitOfWork: en una sentencia y en el orden recibido; sin claves no hace nada; exigen la transacción.
Task LockAllAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken);
Task LockAllSharedAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken);
// IWarehouseTaskRepository: FOR UPDATE en orden de id; devuelve los que existen.
Task<IReadOnlyList<Guid>> LockManyAsync(Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken);
// TaskIncidentRecorder:
public Task<IReadOnlyList<VerificationTarget>> LockCountTargetsAsync(
    Guid tenantId, Warehouse warehouse, IReadOnlyList<StockKey> keys, int maxCounts, int maxNew, CancellationToken cancellationToken);
```

El SQL garantiza el orden con una subconsulta ordenada, y la función va afuera:

```sql
SELECT pg_advisory_xact_lock(@ns, hashtext(k.key))
FROM (SELECT u.key FROM unnest(@keys) WITH ORDINALITY AS u(key, position) ORDER BY u.position) AS k
```

`LockCountTargetAsync` y `LockCountTargetsAsync` siguen compartiendo un método privado, que ahora recibe además las filas reutilizadas. El formato de
`count-key` no cambia. Sin editarlas, siguen en verde `ShortAndCountConcurrencyApiTests`, `TaskCountRecordingApiTests` y las de `RfidCountSlotTests`, salvo la
llamada a `OpenCountsAsync` de `ACountWaitsForWhoeverIsOpeningTheSameSlot`, que pierde un argumento.

**4. El envío con 250 saldos** (cubre CA-1 y CA-2). Primero, en `RfidCountSlotTests`, sembrando lotes como `ASubmitCreatesAtMostTwoHundredCounts`, que no se
edita:

- `SuccessiveCountsAskForEverySlotEvenIfTheFirstOnesClosed`: 250 lotes; envío → 200; se cierran las 200 por SQL (tarea y línea `Done`, contadas); otro envío →
  entre los dos cubren los 250 lotes. RED de hoy: 200.
- `ASubmitLocksOnlyWhatItCanAskFor`: 250 lotes y una conexión externa con `task-seq:{tenant:D}`; el envío queda en cola detrás
  (`AdvisoryLockQueue.WaitBehindAsync`) y su `pid` tiene en `pg_locks` entre 201 y 205 candados asesores concedidos. RED de hoy: más de 250.
- `TheOpenCountsAreLockedBeforeNumbering`: con un `Count` abierto y otro producto que propone ajuste, una conexión externa bloquea la fila de esa tarea; cuando el
  envío la espera (`pg_blocking_pids`, consultado con tope de tiempo), esa conexión toma `adj-seq:{tenant:D}` sin esperar y confirma; el envío
  responde 200. RED: quitar por un momento la fila reutilizada de `LockManyAsync`.

Cambio: `MaxCounts = 1_000` y `MaxNewCounts = 200` en `SubmitRfidCountHandler`, que las pasa a `LockCountTargetsAsync`.

**5. Cerrar en 0 sin lote** (cubre CA-3). Primero:

- `RfidCountSlotTests.AnEmptySlotOfALotTrackedUnexpectedProductClosesInZeroWithoutLot`: el arreglo de `ALotTrackedUnexpectedProductAsksForACountOfItsSlot`; `count` con 0 y
  `lotId` nulo → 200, tarea `Done`, línea sin lote, cero ajustes y cero novedades.
- `RfidCountSlotTests.WithoutLotOnlyZeroIsAccepted`: el mismo, con 2 → 422 `wms.lot.required` y la tarea sigue `InProgress`.
- `TaskCountRecordingApiTests.AZeroWithoutLotIs422IfTheSlotHasStockOfALot`: `ArrangeLotCountingAsync` y 0 → 422 `wms.lot.required`, la novedad sigue abierta y la
  respuesta no trae cantidades ni el lote. Ya pasa hoy; su RED es aceptar el 0 sin mirar el saldo, por un momento.

`ALotTrackedUnexpectedProductAsksForACountOfItsSlot` y `ALotTrackedVariantWithoutLotIs422LotRequired` no se editan.

Cambio, con `IStockReadQueries` en el constructor de `CountTaskLineHandler`:

```csharp
// BlindCountOnHand, sobre ListByLocationsAsync: cualquier lote, estado y placa.
public static Task<bool> HasNoneAsync(
    IStockReadQueries stock, Guid tenantId, Guid ownerId, Guid locationId, Guid variantId, CancellationToken cancellationToken);
```

Cierre del bloque: build, `Modules.Wms.UnitTests` completo y las clases de integración tocadas.

### Bloque 2: contabilizar (pendientes 4 y 5)

**6. El candado por producto** (cubre CA-4). Primero, en `StockVariantLockTests`, cada movimiento con su scope y `IInventoryLedger`:

- `AMovementWaitsForWhoeverHoldsItsProduct`: un scope toma `StockVariantLock.KeyFor` con `LockAsync`; un movimiento de ese producto queda en cola; uno de otro
  producto termina; al soltarlo, el primero termina.
- `TwoMovementsOfTheSameProductDoNotWaitForEachOther`: el primero, 1A → 1B, asentado y sin confirmar; el segundo, 2A → 2B del mismo producto, asienta con
  `SET LOCAL lock_timeout = '5s'`.
- `LockingBalancesAlsoWaits`: `IStockReadQueries.LockBalancesAsync` de ese producto queda en cola detrás del exclusivo, y no tiene bloqueada la fila de saldo
  mientras espera (otra conexión la bloquea con `NOWAIT`).

Cambio: `StockVariantLock` con `KeyFor(Guid tenantId, Guid variantId)` y `KeysFor(Guid tenantId, IEnumerable<Guid> variantIds)` (distintas y en orden ordinal). En el ledger,
`LockAllSharedAsync` con las variantes de entradas y apartados **después** de placas y series y **antes** de `LockAndRevalidateCarriedAsync`. En
`StockReadQueries.LockBalancesAsync`, antes del ciclo.

**7. La carrera** (cubre CA-4). Primero, en `RfidCountSlotTests`:

- `AMovementInFlightIsSeenBeforePostingTheEntry`: 2 leídas de un no esperado con slot 1A, ajuste aprobado. Un scope asienta en el ledger 2 unidades hacia 2A y **no
  confirma**; se lanza `post` por HTTP y se espera a que quede en cola detrás de ese scope (`WaitBehindAsync` con su conexión); el scope guarda. `post` responde 412
  `concurrency.conflict`; repetido, 422 `wms.adjustment.count_stale`. En la estantería quedan 2, sólo en 2A, y un `Count` de 1A. RED de hoy: nadie queda en
  cola y `post` responde 200.
- `AShortageIsPostedWithoutWaitingForItsProduct`: una conexión externa tiene el candado del producto en **compartido**, como un movimiento en curso; el `post` de un
  ajuste de faltante responde 200 sin que ella lo suelte. RED: tomar el exclusivo en todos los ajustes, por un momento.

Cambio: en `CountVarianceFreshness.LockBalancesAsync`, si `FindRackOfUnexpectedAsync` devuelve una estantería, `LockAsync(StockVariantLock.KeyFor(...))` antes de
`stock.LockBalancesAsync`.

**8. El perfil por defecto, fuera del ledger** (cubre CA-5). Es una extracción: las pruebas de `InventoryLedgerPostingTests` que asientan una variante sin perfil corren
antes y después, sin editarlas. Cambio:

```csharp
public interface IDefaultVariantProfiles
{
    /// Los que faltan, cada uno en su scope y su transacción; si otra petición lo creó primero, no es un error.
    Task EnsureAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);
}
```

El ledger la llama donde hoy llama a `CreateDefaultProfileAsync` y vuelve a leer el perfil. La invariante de ese comentario se muda con el código.

**9. Contabilizar con el pool chico** (cubre CA-5). Primero, `RfidCountPoolTests.PostingTheEntriesOfARackDoesNotExhaustThePool`: el mismo host de 8 conexiones; un envío con 24
productos no esperados, sin perfil y con slot, deja 24 ajustes, que otra persona aprueba uno por uno. Una conexión ajena al pool toma `rfid-count`; se lanzan
los 24 `post`; se espera a que 8 queden en cola; se suelta. Los 24 responden 200 y quedan 24 unidades. RED de hoy: no llegan 8 a la cola o hay 500.

Cambio: el orden de «Pendiente 5», con

```csharp
// IAdjustmentRepository, con sus líneas y sin rastreo:
Task<Adjustment?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
// AdjustmentDtoComposer; LoadedContext pasa a ser el registro público AdjustmentDtoContext:
public Task<AdjustmentDtoContext> LoadContextAsync(Adjustment adjustment, CancellationToken cancellationToken);
public Task<AdjustmentDto> ComposeAsync(
    Adjustment adjustment, Warehouse? warehouse, AdjustmentDtoContext context, CancellationToken cancellationToken);
```

La firma actual de `ComposeAsync` se queda y delega en las dos. Sin editarlas, siguen en verde `ConcurrentAdjustmentTests`, `CountVarianceStaleApiTests` y
`TwoEntriesPostedAtOnceLeaveOne`.

**10. Documentación.** `README.md` y `.claude/rules/wms.md`, en un commit `docs(wms):`. Sin prueba: no hay comportamiento.

**11. Cierre.** Build de `src/Api`, `Modules.Wms.UnitTests` completo, las clases de integración tocadas más `InventoryLedgerPostingTests`, `InventoryLedgerReservationTests` y
`InventoryLedgerHandlingUnitTests`, `.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos y `tests/ArchitectureTests/ArchitectureTests` completo.

## Atajos prohibidos

- Subir `MaxNewCounts`, o rotar con un número al azar, en vez de la prioridad.
- Saltar las claves con un ajuste pendiente para que quepan las demás.
- Tomar candados en un ciclo, o el `count-key` de una clave que no se va a crear.
- Dejar sin bloquear las tareas reutilizadas, o bloquearlas después de numerar.
- Aceptar el 0 sin lote sin mirar las existencias, o inventar un lote para cerrar.
- Decir en el error, en un log o en la nota que el sistema esperaba algo en ese slot.
- Tomar `stock-variant` en cada handler, después de los saldos, o exclusivo en un movimiento común.
- Probar la carrera con `Task.Delay` o sólo lanzando dos peticiones a la vez.
- Atrapar el error del pool o subir su tamaño para que la prueba pase.
- Decidir con la lectura sin rastreo, o quitar la segunda comprobación de versión dentro de la transacción.
- Copiar `CreateDefaultProfileAsync` en vez de extraerlo.
- Editar `OpenRecountAsync`, los DTO de ajustes y novedades, `ApproveAdjustment.cs` o el validador de `CountTaskLine.cs`: son de la 988.

## Lo que queda al criterio del implementador

- Los métodos privados, y usar LINQ o ciclos.
- Los nombres, cantidades y EPC de las pruebas, y partir `RfidCountSlotTests` en parciales si crece.
- El SQL exacto que cierra las 200 tareas, mientras cumpla los `CHECK` de `wms.tasks` y `wms.task_lines`.
- La redacción de `README.md` y `wms.md`, con el contenido que pide «Archivos».

Cualquier otro cambio de contrato, código de error, tabla u orden de candados no es criterio: se detiene y se informa.
