# 976 - WMS: resolver por slot las diferencias del conteo por RFID

- **Tarjeta:** 976 (`[backend]`), https://trello.com/c/e9i9e8GO · **Clase:** compleja
- **Rama:** `feature/wms-rfid-count-slots-976` (sale de `develop`, con la rebanada 1 adentro, merge `c78e79a5d`)
- **Habilita:** https://trello.com/c/qLfGUwS0 (`[android]`). **Viene de:** https://trello.com/c/7ePJTLfK (rebanada 1,
  `docs/superpowers/specs/2026-12-31-wms-rfid-count-design.md`, en adelante «el spec de la 974»)

## Qué y por qué

El lector no distingue en qué slot está cada etiqueta RFID. Con un producto que no cuadra y está en varios slots no se sabe a cuál ajustar, así
que se pide contar cada uno a mano. Y falta decir dónde está un producto que se leyó y que el sistema no esperaba en esa estantería.

Pedido literal del owner (necesidad, 2026-12-31):

> P0 «¿El conteo por RFID va por estantería o total de bodega?» → Por estantería
>
> P5 «¿Tu inventario está separado por niveles, o cada estantería es una sola ubicación?» → si  cada estanteria tiene niveles y cada nivel tiene 4 slot
>
> APROBADO.

Criterios de aceptación (texto de la tarjeta; la numeración es de este spec):

| Criterio | Pasos |
| --- | --- |
| **CA-1.** Producto con diferencia en dos slots: quedan dos tareas `Count`, una por slot, y ningún ajuste todavía (E3). | 1, 3, 4, 7, 8 |
| **CA-2.** Con varios lotes o estados se crea un `Count` por cada uno. | 1, 8 |
| **CA-3.** Si ya hay un `Count` abierto de ese slot y producto, se usa ése y no se crea otro. | 3, 4, 9 |
| **CA-4.** Un producto no esperado con su slot deja un ajuste propuesto; sin slot, no cambia nada (E5). | 5, 6, 10 |
| **CA-5.** Un producto por serie no crea tarea ni ajuste. | 1, 8, 10 |
| **CA-6.** Repetir el envío con la misma llave no duplica tareas ni ajustes. | 5, 9 |

Fuera de esta rebanada: guardar en qué slot está cada etiqueta RFID; conteos asignados o programados; la deuda
https://trello.com/c/e0LFPYL3.

Prototipo: no hay; ver el Recorrido de la necesidad, `3-resultado` y `4-enviado`.

Necesidad: https://trello.com/c/wGTCYyvJ. Rebanada 2 de 2.

Evidencia: ninguna

## Diseño

**Términos** (de la tarjeta; ya están en `docs/glosario.md`):

- **Conteo por RFID** (`RfidCount`): Lectura de las etiquetas de una **Estantería** para comparar lo que hay con las existencias. nuevo
- **Estantería** (`Rack`): Mueble de la bodega con niveles, y cada nivel con **Slots**. nuevo
- **Slot** (`Bin`): Puesto de un nivel de la **Estantería** donde se guarda la mercancía. nuevo

### Piezas

| Capa | Pieza | Patrón |
| --- | --- | --- |
| Domain, `Control` | `RfidCountRules.SlotsToCount` | Regla pura, junto a `Evaluate` |
| Domain, `Control` | `RfidCountLineTask`, `RfidCountLine.TaskIds` | Entidad hija inmutable, como `RfidCountLine` |
| Domain, `Tasks` | `TaskSourceType.RfidCount` | Valor de enum guardado por nombre |
| Application, `Incidents` | `TaskIncidentRecorder.LockCountTargetsAsync` y `OpenCountsAsync` | El camino del `Count` que ya existe, en plural; el singular pasa por ahí |
| Application, `Tasks` | `IWarehouseTaskRepository.FindOpenCountsAsync` | Reemplaza a `FindOpenCountAsync` |
| Application, `Control` | `RfidCountRack.EnsureSlots`, `RfidCountReader`, `SubmitRfidCount` | Los de la 974, ampliados |
| Application, `Control` | `ApproveAdjustmentHandler` | Suma a los que contaron por RFID lo que originó el `Count` |
| Infrastructure | `RfidCountModel`, `RfidCountRepository`, `WarehouseTaskRepository`, migración `AddRfidCountTasks` | Modelo EF por archivo |

No hay ruta, permiso, política, worker ni módulo nuevos, ni SQL entre módulos.

### Contrato HTTP

`POST /api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/rfid-counts`, permiso `wms.count.perform`, `Idempotency-Key`, 200. `preview` no
cambia ni en el cuerpo ni en la respuesta.

```json
{ "locationId": "…", "epcs": ["…"], "quantities": [], "occurredAt": "2026-12-31T15:00:00Z", "deviceId": "c72-01",
  "placements": [{ "variantId": "…", "locationId": "…" }] }
{ "items": [
    { "variantId": "…", "productName": "Cuido X", "variantName": "20 kg", "code": "CX-20", "tagsRead": 18, "status": "Differs",
      "adjustmentNumber": null, "taskNumbers": ["TSK-20261231-0004", "TSK-20261231-0005"] },
    { "variantId": "…", "productName": "Arena", "variantName": "10 kg", "code": "AR-10", "tagsRead": 1, "status": "Unexpected",
      "adjustmentNumber": "ADJ-20261231-0002", "taskNumbers": [] } ],
  "unknownTags": 0 }
```

| Campo | Tipo | Regla |
| --- | --- | --- |
| `placements` | objeto[] | Opcional: ausente o `null` es «ninguno». Hasta 500, sin `variantId` repetido ni elementos `null` |
| `placements[].variantId` | uuid | Tiene que existir en el catálogo de la empresa |
| `placements[].locationId` | uuid | Un `Bin` que cuelga de la estantería contada. Dos productos pueden ir al mismo |
| `items[].taskNumbers` | string[] | **Nunca nulo**: `[]` cuando no hay. Sin repetir y en orden de número. Trae tanto las creadas como las que ya estaban abiertas |

`adjustmentNumber` y `taskNumbers` no vienen llenos a la vez en el mismo producto. `placements` no lleva cantidad: es la contada (`quantities` si
la escribieron, si no las etiquetas RFID leídas).

**Errores, en orden.** Los del spec de la 974 no cambian; se agregan los marcados con **+**:

1. 403, 413, 428, 409 y recibo guardado: igual.
2. 422 `validation.failed`: **+** `placements` (más de 500 o variante repetida) y `placements[0]` (elemento `null`).
3. 403 sin membresía, 422 `wms.movement.occurred_at_out_of_range`, 404 `wms.warehouse.not_found`, 404 `wms.location.not_found` (estantería) y
   422 `wms.rfid_count.location_not_rack`: igual.
4. **+** Por cada `placements`, en el orden del cuerpo y cortando en el primero que falle: 404 `wms.location.not_found` si la ubicación no
   existe, es de otra bodega o de otra empresa (la misma respuesta); 422 **`wms.rfid_count.slot_not_in_rack`** si existe en la bodega y no es un
   slot de esa estantería: cuelga de otra, es la estantería misma, un nivel o una virtual. El mensaje nombra el código de la ubicación, para que
   se sepa cuál volver a escanear.
5. 422 `validation.failed` con lo que sólo se sabe con Catalog: `quantities[0].variantId`, `quantities[0].quantity` y **+**
   `placements[0].variantId` (la variante no existe o es de otra empresa). Todos en el mismo mapa.

Con cualquier error no se guarda nada. Un slot **bloqueado o en conteo sí se acepta**: la mercancía está ahí físicamente; el ledger responde
`wms.location.blocked` al contabilizar mientras siga bloqueado, como con cualquier ajuste.

El código nuevo hay que comentarlo en la tarjeta de Android (lo hace quien coordina).

**Tope de cuerpo:** sigue en 512 KB. El envío válido más grande pasa de unos 300 a unos 360 KB (500 `placements` de unos 110 bytes).

### Qué slots se cuentan (`RfidCountRules.SlotsToCount`)

Pura, un producto a la vez. Devuelve claves sólo con `Status == Differs` y `AdjustableKey == null`; en lo demás, vacío. Así:

1. Se dejan fuera las filas en **placa** y toda fila del producto en una ubicación donde también lo haya en placa. El `Count` compara con lo
   suelto (`FindOnHandAsync` pide `handling_unit_id IS NULL`) y quien cuenta ve también lo de la placa: propondría un sobrante falso.
2. El resto se agrupa por clave de conteo: dueño, ubicación, lote y `BlindCount.CountKeyStatus(estado, muelle)`. Fuera de un muelle de recepción
   cada estado es su grupo; en uno, `Available` y `Received` son uno solo.
3. Se deja fuera el grupo cuya suma es **negativa**: `Incident.Report` rechaza un esperado negativo, así que esa tarea no se podría cerrar nunca.
4. Cada grupo da una clave, con su estado de menor valor en el enum (`Available` si lo hay), en el orden de `StockKeyComparer`.

| Caso | Resultado |
| --- | --- |
| Dos slots, o dos lotes, estados o dueños | Un `Count` por clave de saldo |
| Dos dueños en un slot | Dos `Count`: una tarea es de un solo dueño (`tasks.owner_id`) |
| Una sola fila suelta | Ajuste, como en la 974. No es tarea |
| Una fila suelta y otra en placa, en ubicaciones distintas | Un `Count`, el de la suelta |
| Todo en una placa, o una sola fila negativa | `Differs`, sin ajuste ni tarea (como en la 974) |
| Muelle de recepción dentro de la estantería, con `Available` y `Received` | Un solo `Count` de ese slot |
| Slot bloqueado o en conteo, o la estantería misma con saldo | Se cuenta como cualquier otro: suma en lo esperado y `count` no mira el estado |
| `Matches`, `Untagged`, `SerialTracked` | Nada |
| Ajuste abierto de una de esas claves (el producto se repartió después) | Se crean los `Count`; el ajuste no se toca ni se devuelve. El que se contabilice primero cambia el saldo y la frescura rechaza el otro |

### El `Count`

- **Una tarea por clave, con una línea**, como las que crea una novedad: `WarehouseTask.CreateCount`, publicada, sin asignar y del sistema
  (`CreatedBy = Guid.Empty`). Entra al pool y despierta la asignación automática sin código nuevo.
- **Origen:** `TaskSourceType.RfidCount`, con `SourceId` = el id del `RfidCount`. `source_type` es `varchar(32)` **sin `CHECK`**, así que no pide
  migración. `sourceNumber` queda `null`, como en `Incident` y `Manual`. No se pone nota en la tarea.
- **Reutilizar:** si la clave ya tiene un `Count` abierto se devuelve su número, lo haya creado una novedad, un recuento u otro conteo por RFID, y
  esté libre, asignado o en curso de otra persona. No se reasigna, ni cambia su origen ni su versión.
- **No lleva novedad.** `CountVerificationHook` funciona con cero novedades: sin diferencia no hace nada y con diferencia propone el ajuste y su
  `CountVariance`.
- **Tope:** hasta **200 tareas nuevas por envío** (`MaxNewCounts`). Se crean en el orden de `items` y, dentro del producto, en el de
  `StockKeyComparer`; las que ya estaban abiertas no gastan tope. Lo que no cupo no sale en `taskNumbers` y el siguiente envío lo crea, porque las
  primeras ya están abiertas. Una lectura vacía de una estantería grande no inunda el pool, y tampoco se pierde el conteo.
- **A ciegas:** la tarea lleva lo planeado en 0 y ni la línea, ni la nota, ni el DTO dicen lo esperado, ni que hubo diferencia. Lo que el ajuste y
  la novedad muestran con `wms.document.read` es la deuda e0LFPYL3: pasa igual con cualquier `Count` de hoy.

### Un producto no esperado con su slot

`placements` sólo tiene efecto si el producto es `Unexpected` en la **segunda** lectura (con el candado) y lo contado es mayor que 0:

| Caso | Resultado |
| --- | --- |
| Leído o escrito, con slot | Ajuste `CountVariance` de `+contado`; la novedad, con esperado 0 |
| Sin slot | Nada: ésa es la forma de descartarlo |
| Cantidad escrita en 0, aunque se haya leído | Nada: no hay delta |
| Producto controlado por **lote** | No se propone: se abre (o reutiliza) un `Count` de ese slot sin lote, y su número va en `taskNumbers` |
| Por serie | `SerialTracked`; el slot no tiene efecto |
| El producto ya no es inesperado (entró mercancía entre leer y enviar), o no se leyó ni se escribió | El slot no tiene efecto y no es un error; no agrega un producto a `items` |

- **Clave:** el dueño propio de la empresa (`Self`), el slot, la variante, sin lote y `Available`. En un muelle de recepción, `BlindCount.Split`
  ya manda el sobrante a `Received`. `Self` lo garantiza `IWmsProvisioner.EnsureAsync`, que va **antes** de abrir la transacción y sólo si vienen
  `placements`.
- **Lote:** el ledger exige lote (`wms.lot.required`) y el contrato no lo trae, así que ese ajuste no se podría contabilizar nunca. La acción
  `count` sí le pide al operario escanearlo y propone el ajuste con él: el ajuste llega un paso después.
- **Frescura con esperado 0:** `CountVarianceFreshness` compara 0 con el saldo de la clave, y una clave sin fila suma 0. Si entró algo a ese slot
  antes de aprobar, el ajuste se rechaza solo y pide un `Count`. No hay que tocarla.
- **Reutilizar:** la regla de la 974 sin cambios: misma clave, esperado y contado, y fecha en la ventana, devuelve el ajuste abierto.

### Quién cuenta y quién aprueba

- **Quien contó por RFID puede hacer el `Count`.** No declaró un faltante en ningún slot: el lector no lo sabe y la respuesta no se lo dice.
  DA-45 (`CountSelfVerificationRule`) es de quien reportó la novedad que el `Count` verifica, y sigue valiendo si el `Count` reutilizado nació de
  una novedad suya.
- **No puede aprobar el ajuste que salga de ese `Count`**, lo haya contado él u otra persona, y tampoco quien envió otro conteo que reutilizó la
  tarea: los dos provocaron la diferencia (DA-17, DA-47). `ApproveAdjustmentHandler` suma `ListCountersOfTaskAsync(variance.SourceTaskId)` a lo
  que ya excluye. Mismo código, `wms.incident.self_resolution`.
- Tras un recuento automático ese vínculo no pasa al `Count` nuevo. Es el tercer pendiente de e0LFPYL3 («por tarea o por RFID») y no se resuelve
  aquí; la tabla de abajo es lo que esa tarjeta necesitará para enlazarlo.

### Esquema

Tabla `wms.rfid_count_tasks`, sin `tenant_id`, como `rfid_count_lines`: qué tareas dejó o reutilizó cada producto de un conteo.

| Columna | Tipo | Nota |
| --- | --- | --- |
| `rfid_count_line_id` | `uuid` | PK (1). `FK_rfid_count_tasks_line`, `CASCADE` |
| `task_id` | `uuid` | PK (2). `FK_rfid_count_tasks_task` a `wms.tasks`, **`CASCADE`** |

Índice `IX_rfid_count_tasks_task` (`task_id`): la aprobación busca por tarea.

`CASCADE` hacia la tarea a propósito, como `FK_task_dependencies_task`: `WmsTenantDataPurger` borra `tasks` **antes** que `rfid_counts`, y un
`RESTRICT` tumbaría la eliminación de una empresa, también la que corra un pod viejo. Fuera de esa purga nada borra tareas. El purgador no cambia
y la tabla no entra en su lista, que es de las que tienen `tenant_id`.

Migración `AddRfidCountTasks`: el `Up` sólo trae un `CreateTable` y un `CreateIndex`. **Aditiva**; no borra ni transforma datos.

### Flujo del envío

Sobre el flujo del spec de la 974; lo que no se nombra queda igual:

1. Autorización, validador, membresía, fecha, `RfidCountRack.ResolveAsync` y, enseguida, `RfidCountRack.EnsureSlots`.
2. Con `placements`: `provisioner.EnsureAsync` y `owners.GetSelfAsync`. Después `numberingDay` y la primera lectura, que ahora valida también las
   variantes de `placements`.
3. Transacción, `RfidCountLock` y segunda lectura.
4. Con lo leído se arman dos listas: las **diferencias** (clave ajustable, o no esperado con slot) y los **conteos** (`SlotsToCount`, o no
   esperado por lote con slot).
5. `recorder.LockCountTargetsAsync` con las claves de los conteos: **antes** de numerar nada.
6. Ajustes reutilizados y `CountVarianceProposer.ProposeAsync` (`adj-seq`, `incident-seq`).
7. `recorder.OpenCountsAsync` (`task-seq`).
8. `RfidCount.Create` con ajuste y tareas por línea, recibo y `SaveChangesAsync`. Todo en una transacción.

### Candados

`rfid-count` → todos los `count-key` en el orden de `StockKeyComparer` → las filas de los `Count` abiertos en orden de id → `adj-seq` →
`incident-seq` → `task-seq`. Nunca saldos. Es el orden de `wms.md`.

- **Varios `count-key`:** el comparador ordena primero por ubicación, igual que `ReportWrongItem`, el único otro camino que toma dos. Las filas
  van por id, como `CrossDockShorts.LockPendingCountsAsync`.
- **Dos envíos de la misma estantería:** `rfid-count` los pone en fila; el segundo encuentra los `Count` del primero y los devuelve. Con la misma
  llave, el segundo choca con el recibo, se deshace y recibe la respuesta del primero.
- **Contra una novedad que crea un `Count` de esa clave:** el que llega segundo al `count-key` espera, y después encuentra la tarea ya creada.
- **Contra la acción `count` de esa tarea:** el envío espera la fila. Al tenerla vuelve a mirar el estado, y si ya cerró crea otra.
- **Nada de otra conexión con el candado puesto:** `atDock` sale de la bodega ya cargada y el día se pasa por parámetro. Ni `WmsNumberingDay` ni
  `IWmsProvisioner` se llaman adentro.
- **Costo:** un candado por clave, y todo lo demás en consultas de conjunto (abiertos, estados y numeración), sin importar cuántas claves haya.

### Idempotencia, auditoría, outbox y tiempo real

- **Hash del cuerpo:** `RequestHasher` hashea el DTO ya enlazado, con sus nulos. Un campo nuevo cambiaría el hash de un envío sin `placements`, y
  un reintento que cruce el despliegue recibiría 409 `wms.idempotency_key_reused`. Por eso `Placements` lleva
  `[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]`, como `RelocationDtos.cs`.
- **Auditoría:** el ajuste, igual que en la 974 (`source = rfid_count`). Las tareas no se auditan aparte, como ningún `Count` del sistema: quedan
  su historia, su origen y `rfid_count_tasks`.
- **Outbox y tiempo real:** nada nuevo. `WmsUnitOfWork` despierta la asignación al guardar una tarea libre, y crear un `Count` del sistema no
  publica nada hoy.

### Compatibilidad

- **App con el cuerpo de la rebanada 1:** sigue sirviendo; recibe un campo más, que ignora (`ignoreUnknownKeys`).
- **App nueva contra un pod viejo:** ignoraría `placements` y respondería sin `taskNumbers`, y el recibo guardaría esa respuesta. Por eso el
  backend termina de desplegarse antes de publicar la app, que es el orden de la necesidad.
- **Pod viejo con una tarea `RfidCount`:** no conoce el origen y materializarla lanza. El barrido y el tablero la saltan (`KnownTaskValues`), pero
  `next` y la lista no filtran por origen y responderían 500 en ese pod hasta que termine el rollout. Sólo pasa si alguien ya envía conteos por RFID
  durante el despliegue; si 974 y 976 salen juntas, no pasa. No hay forma de cubrirlo desde el código nuevo sin mentir sobre el origen.
- **Consola:** `labelOf` muestra el valor crudo (`RfidCount`) hasta que el frontend agregue su etiqueta. Es una tarjeta `[frontend]`, que crea
  quien coordina.

### Lo que un criterio no alcanza

- **CA-1 y CA-2, «un `Count` por cada uno»:** no se crea donde el producto está en placa ni en una clave con saldo negativo, y en un muelle de
  recepción `Available` y `Received` son una sola tarea. En los tres, el `Count` de más daría un ajuste falso o no se podría cerrar.
- **CA-4, «deja un ajuste propuesto»:** con un producto por lote queda un `Count` y el ajuste sale al contarlo.
- **Contrato, «la aprobación de ajustes no cambia»:** se excluye a quien contó por RFID, como ya hizo la 974. Ni rutas ni códigos cambian.

### Decisiones

- Decisión tomada: una tarea por clave de saldo (dueño, slot, lote y estado); alternativa: una por slot con varias líneas; se deshace con: agrupar en `OpenCountsAsync`; fuente: CA-2, `tasks.owner_id` y `FindOpenCountAsync`, que busca por clave.
- Decisión tomada: en el muelle de recepción, `Available` y `Received` comparten tarea; alternativa: una por estado; se deshace con: quitar `CountKeyStatus` de `SlotsToCount`; fuente: `BlindCount.cs`, revisión M2.
- Decisión tomada: donde el producto está en placa no se pide `Count`; alternativa: contar lo suelto igual; se deshace con: quitar ese filtro; fuente: `StockReadQueries.FindOnHandAsync`, que sólo suma lo suelto.
- Decisión tomada: una clave con suma negativa no pide `Count`; alternativa: crearla; se deshace con: quitar ese filtro; fuente: `Incident.Report`, que rechaza un esperado negativo y dejaría la tarea sin cierre.
- Decisión tomada: los slots bloqueados y la estantería misma con saldo también se cuentan; alternativa: saltarlos; se deshace con: un filtro por estado o tipo; fuente: el spec de la 974 (suman en lo esperado) y `CountTaskLine.cs`, que no mira el estado.
- Decisión tomada: origen nuevo `TaskSourceType.RfidCount` con el id del conteo; alternativa: `Manual` o `Incident`; se deshace con: cambiar el valor al crear y un `UPDATE` de las filas; fuente: la tarjeta, `WarehouseTaskModel.cs` (sin `CHECK`) y `KnownTaskValues.cs`.
- Decisión tomada: `sourceNumber` queda nulo; alternativa: el código de la estantería; se deshace con: una lectura más en `SourceNumbersAsync`; fuente: `WarehouseTaskDtoComposer.cs`, donde es el número de un documento, y `TaskUi.kt`, que no lo dibujaría.
- Decisión tomada: hasta 200 tareas nuevas por envío y el resto en el siguiente; alternativa: sin tope, o un 422; se deshace con: la constante; fuente: `epcs: []` pide contar toda la estantería, y la revisión de la 974, que trató como grave que un producto tumbara el conteo entero.
- Decisión tomada: tabla `rfid_count_tasks`; alternativa: derivarlo de `source_id`, o un `uuid[]` en la línea; se deshace con: una migración que la quite; fuente: un `Count` reutilizado guarda otro origen, y `task_dependencies`.
- Decisión tomada: `CASCADE` hacia la tarea; alternativa: `RESTRICT` y reordenar el purgador; se deshace con: una migración de la FK; fuente: `WmsTenantDataPurger.cs`, que borra `tasks` antes que `rfid_counts`, y los pods viejos.
- Decisión tomada: quien contó por RFID puede hacer el `Count`; alternativa: prohibírselo como en DA-45; se deshace con: una condición en `CountSelfVerificationRule`; fuente: `OperatorTaskGuard.cs` y el Recorrido, donde el mismo operario ve qué slots contar.
- Decisión tomada: quien contó por RFID no aprueba el ajuste de ese `Count`; alternativa: dejar que apruebe; se deshace con: quitar esa consulta de `ApproveAdjustment.cs`; fuente: DA-17, DA-47 y la deuda e0LFPYL3, que no se puede ampliar.
- Decisión tomada: con un ajuste abierto de una de las claves se crean igual los `Count`; alternativa: saltar esa clave; se deshace con: un filtro con `ListOpenCountVariancesAsync`; fuente: CA-1, y `CountVarianceFreshness`, que ya rechaza al que quede viejo.
- Decisión tomada: el producto no esperado se ajusta al dueño propio, sin lote y `Available`; alternativa: deducir el dueño de otros saldos; se deshace con: cómo se arma la clave en el handler; fuente: `ProposeAdjustment.cs` (sin dueño es `Self`) y que otra persona aprueba.
- Decisión tomada: si el no esperado exige lote, se abre un `Count` de ese slot; alternativa: no hacer nada, o agregar `lotId` al contrato; se deshace con: esa rama del handler; fuente: `LedgerEntryRules.EnsureTracking` y `CountTaskLine.cs`, que pide el lote.
- Decisión tomada: un slot para un producto que no es inesperado no tiene efecto; alternativa: 422; se deshace con: una validación tras la segunda lectura; fuente: el saldo cambia entre `preview` y envío, y un error dejaría al operario sin salida.
- Decisión tomada: sólo vale un `Bin` de la estantería, no la estantería ni un nivel; alternativa: cualquier ubicación que cuelgue; se deshace con: la condición de `EnsureSlots`; fuente: el término **Slot** (`Bin`) y el contrato.
- Decisión tomada: el código es `wms.rfid_count.slot_not_in_rack`; alternativa: reutilizar `location_not_rack`; se deshace con: la constante; fuente: la tarjeta deja fijarlo aquí, y la app tiene que distinguir los dos casos.
- Decisión tomada: un slot bloqueado se acepta; alternativa: 422 `wms.location.blocked`; se deshace con: una condición en `EnsureSlots`; fuente: `ProposeAdjustment.cs`, que tampoco lo mira, y el ledger, que sí al contabilizar.
- Decisión tomada: una variante desconocida en `placements` es 422 `validation.failed`; alternativa: ignorarla; se deshace con: quitarla de la validación de `RfidCountReader`; fuente: el spec de la 974, que hace lo mismo con `quantities`.
- Decisión tomada: hasta 500 `placements`; alternativa: 2.000; se deshace con: la constante; fuente: el tope de `quantities`.
- Decisión tomada: `taskNumbers` siempre es una lista; alternativa: `null` sin tareas; se deshace con: el mapeo; fuente: `CLAUDE.md`, las colecciones viajan completas.
- Decisión tomada: `FindOpenCountsAsync` reemplaza a la singular; alternativa: dejar las dos; se deshace con: restaurarla; fuente: `docs/atajos.md` del plugin (duplicar es un atajo) y que sólo la usa `TaskIncidentRecorder`.

### Alternativas descartadas

- **Camino corto: llamar `LockCountTargetAsync` y `OpenRecountAsync` por cada slot.** `NextNumberAsync` cuenta filas guardadas, así que repite el
  número sin un `FlushAsync` por tarea; carga la bodega entera por clave; pide el huso por otra conexión con el candado puesto; y necesita una
  novedad que aquí no existe.
- **Crear una novedad por slot para que ella genere el `Count`:** nadie reportó nada, llenaría la bandeja del supervisor, y DA-45 le prohibiría
  contar a quien leyó la estantería.
- **Repartir la diferencia entre los slots:** inventa un dato que el lector no tiene.
- **Un solo `Count` con una línea por slot:** dos personas no se lo pueden repartir, y ningún `Count` de hoy tiene más de una línea.

### Desviaciones al implementar

- El handler se armó en tres pasos y no sólo en el 7, para ver fallar cada comportamiento antes de escribirlo: el paso 7 trae
  `taskNumbers`, el 8 los `Count` por slot y el 10 el producto no esperado (con `EnsureSlots`, el `provisioner` y el dueño propio).
- **La frescura sí cambia** (corrección de la revisión), al revés de «No hay que tocarla» de «Un producto no esperado». Motivo: «no
  esperado» se decide con toda la estantería y la frescura sólo miraba la clave del slot, así que dos envíos con slots distintos, o un
  movimiento a otro slot, duplicaban la entrada. `CountVarianceFreshness` comprueba además que la variante siga sin existencias bajo la
  estantería (la sabe por la línea `Unexpected` de `rfid_count_lines`), y `PostAdjustment` toma antes el candado de la estantería. Toca la
  aprobación y la contabilización, que el contrato daba por fijas; rutas, cuerpos y códigos no cambian. El mensaje de este rechazo no
  lleva cantidades.

## Código a imitar

`W/` es `src/Modules/Wms/`, `U/` es `tests/Modules/Wms/Modules.Wms.UnitTests/` e `I/` es `tests/Modules/Wms/Modules.Wms.IntegrationTests/`.

| Pieza nueva | Archivo |
| --- | --- |
| `SlotsToCount` | `W/Modules.Wms.Domain/Control/RfidCountRules.cs` (`Evaluate`) y `BlindCount.cs` |
| `RfidCountLineTask` y su mapeo | `W/Modules.Wms.Domain/Control/RfidCountLine.cs`; `W/Modules.Wms.Infrastructure/Persistence/WarehouseTaskModel.cs` (`ConfigureDependency`) |
| `LockCountTargetsAsync`, `OpenCountsAsync` | `W/Modules.Wms.Application/Incidents/TaskIncidentRecorder.cs` |
| Bloquear varias filas por id | `W/Modules.Wms.Application/Outbound/CrossDockShorts.cs` (`LockPendingCountsAsync`) |
| Numerar varias tareas | `W/Modules.Wms.Application/Warehousing/Relocation/ApproveRelocationProposal.cs` (`NextNumbersAsync`) |
| `FindOpenCountsAsync` | `W/Modules.Wms.Infrastructure/Persistence/WarehouseTaskRepository.cs` (`FindOpenCountAsync`) |
| `ListCountersOfTaskAsync` | `W/Modules.Wms.Infrastructure/Persistence/RfidCountRepository.cs` |
| Reglas de `placements` | `W/Modules.Wms.Application/Control/SubmitRfidCount.cs` (las de `quantities`) |
| Campo opcional que no cambia el hash | `W/Modules.Wms.Application/Warehousing/Relocation/RelocationDtos.cs` |
| `Self` antes de la transacción | `W/Modules.Wms.Application/Control/ProposeAdjustment.cs` |
| Migración aditiva y su prueba | `U/WmsDbContextMappingTests.cs` (`AddRfidCountsOnlyAddsTablesAndIndexes`) |
| Envío, repetición y carrera | `I/RfidCountApiTests.cs` e `I/RfidCountAdjustmentTests.cs` |
| Reclamar y contar por la API | `I/Tasks/TaskApiSupport.cs` (`NextRawAsync`, `CountRawAsync`) e `I/Tasks/TaskCountRecordingApiTests.cs` |
| Pool chico | `I/RfidCountPoolTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`: aislamiento en doble capa; validador aunque el dominio valide; el `Up` nunca borra datos; TDD con evidencia; colecciones completas,
  aun vacías; español tuteando en lo que lee una persona.
- `.claude/rules/wms.md`: el `Count` es a ciegas; orden de bloqueos (`count-key` y el `Count` abierto antes de numerar); todo cierre pasa por
  `TaskClosedNotifier`; `KnownTaskValues` no se quita; DA-45, DA-17 y DA-47; un `Count` por bin en el muelle; con el candado de la estantería
  puesto no se abre otra conexión; `NextNumbersAsync` para varias; recibo antes de `SaveChangesAsync`.
- `.claude/rules/build-y-despliegue.md`: expand/contract; migración con el factory de diseño, sin `--startup-project`.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca base ni HTTP va en `UnitTests`; en integración, `RentAsync()`; host propio sólo con
  su motivo escrito; `$env:Seed__Enabled = "false"`.
- `.claude/rules/sql-entre-modulos.md`: se leyó y no se activa; nadie fuera de Wms lee `wms.tasks.source_type`, y dentro sólo se compara con
  `'OutboundOrder'`.
- `docs/glosario.md`: Conteo por RFID, Estantería y Slot.

## Archivos

Crear:

- `W/Modules.Wms.Domain/Control/RfidCountLineTask.cs`: la tarea que dejó o reutilizó una línea.
- `W/Modules.Wms.Infrastructure/Persistence/Migrations/<fecha>_AddRfidCountTasks.cs` y su `.Designer.cs`: generados con `dotnet ef`.
- `I/RfidCountSlotTests.cs`: tareas por slot, reutilización, carrera, separación de funciones y producto no esperado.

Modificar:

- `W/Modules.Wms.Domain/Control/RfidCountRules.cs`: `SlotsToCount`.
- `W/Modules.Wms.Domain/Control/RfidCountLine.cs`: `Tasks`, `TaskIds` y el parámetro de `Create`.
- `W/Modules.Wms.Domain/Tasks/TaskSourceType.cs`: `RfidCount`, al final del enum.
- `W/Modules.Wms.Domain/Tasks/WarehouseTask.cs`: sólo el comentario de `CreateCount` (el origen ya no es siempre una novedad).
- `W/Modules.Wms.Domain/WmsErrorCodes.cs`: `RfidCountSlotNotInRack = "wms.rfid_count.slot_not_in_rack"`.
- `W/Modules.Wms.Application/Incidents/TaskIncidentRecorder.cs`: los dos métodos en plural; los singulares pasan por ellos.
- `W/Modules.Wms.Application/Tasks/IWarehouseTaskRepository.cs`: `FindOpenCountsAsync` y `OpenCountRef`, en lugar de `FindOpenCountAsync`.
- `W/Modules.Wms.Application/Tasks/TaskDtos.cs`: el comentario de `SourceNumber` nombra también `RfidCount`.
- `W/Modules.Wms.Application/Control/RfidCountDtos.cs`: `placements`, `taskNumbers` y el mapeo.
- `W/Modules.Wms.Application/Control/RfidCountRack.cs`: `EnsureSlots`.
- `W/Modules.Wms.Application/Control/RfidCountReader.cs`: valida las variantes de `placements`; `RfidCountProduct` lleva sus saldos y si va por lote.
- `W/Modules.Wms.Application/Control/SubmitRfidCount.cs`: validador y flujo.
- `W/Modules.Wms.Application/Control/IRfidCountRepository.cs`: `ListCountersOfTaskAsync`.
- `W/Modules.Wms.Application/Control/ApproveAdjustment.cs`: quien contó por RFID no aprueba lo que salga de su `Count`.
- `W/Modules.Wms.Application/Control/RfidCountLock.cs`: el comentario del orden de candados.
- `W/Modules.Wms.Api/RfidCountEndpoints.cs`: sólo el comentario del tamaño del cuerpo.
- `W/Modules.Wms.Infrastructure/Persistence/RfidCountModel.cs` y `RfidCountRepository.cs`: tabla nueva y consulta.
- `W/Modules.Wms.Infrastructure/Persistence/WarehouseTaskRepository.cs`: `FindOpenCountsAsync`.
- `W/Modules.Wms.Infrastructure/Persistence/Migrations/WmsDbContextModelSnapshot.cs`: lo regenera `dotnet ef`.
- `U/Control/RfidCountRulesTests.cs`, `RfidCountTests.cs`, `RfidCountValidatorTests.cs` y `RfidCountReaderTests.cs`: los casos nuevos.
- `U/WmsDbContextMappingTests.cs`: tabla, FK y operaciones de la migración.
- `U/Tasks/TaskWorld.Writes.cs`: los dobles de `FindOpenCountsAsync` y `FindRefsAsync` (hoy lanza `NotSupportedException`).
- `I/Tasks/TaskCandidateQueryTests.cs`: la prueba de `FindOpenCountAsync` pasa a la consulta en plural, con las mismas afirmaciones.
- `I/RfidCountTestSupport.cs`: `placements` opcional en `SubmitBody` y `SubmitAsync`; sin él **no** se manda el campo.
- `I/RfidCountApiTests.cs`: `taskNumbers` en el conjunto exacto de propiedades, y los errores nuevos.
- `I/RfidCountAdjustmentTests.cs`: `SeveralSlotsLotsOrStatusesAreOnlyReported` pasa a `RfidCountSlotTests`; se queda el caso de la placa.
- `I/RfidCountKestrelTests.cs`: el envío más grande lleva también 500 `quantities` y 500 `placements`.
- `I/RfidCountPoolTests.cs`: los 24 envíos llevan además un producto en dos slots y uno no esperado con slot.
- `I/WmsTenantDataPurgerTests.cs`: el conteo sembrado apunta a una tarea.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: `placements` y `placements[]` de `SubmitRfidCountValidator`.
- `README.md`, § «Conteo por RFID»: contrato, qué crea tarea, tope, no esperado, error nuevo, tabla y migración.
- `.claude/rules/wms.md`: la entrada del conteo por RFID y la de quién aprueba.

`W/Modules.Wms.Infrastructure/Persistence/WmsTenantDataPurger.cs` y `CountVarianceFreshness.cs` **no** se tocan. `docs/estado.md` y su registro no
van en la rama durante la implementación.

## Pasos

Cada paso es RED y luego GREEN, con evidencia literal, y cierra con su commit. Un RED de compilación se prueba con el build, sin contenedores. La
integración se filtra por nombre de prueba. Una revisión al terminar cada bloque.

### Bloque 1: dominio, tabla y camino del `Count`

**1. Qué slots se cuentan** (CA-1, CA-2, CA-5). Primero, en `RfidCountRulesTests`:

- `TwoSlotsAskForACountOfEach`: 12 y 8 con 18 leídas → las dos claves, en orden de ubicación.
- `TwoLotsStatusesOrOwnersInASlotAskForOneCountEach` (Theory de tres casos): dos claves.
- `AProductThatIsNotSplitAsksForNoCount` (Theory): una fila que difiere (tiene clave ajustable), dos filas que cuadran, sin etiquetar, por serie con
  dos slots y no esperado → vacío.
- `AHandlingUnitTakesItsLocationOut`: suelto en A y placa en B → sólo A; suelto y placa en A, y suelto en B → sólo B; sólo una placa → vacío.
- `ANegativeSlotIsLeftOut`: −3 en A y 5 en B → sólo B.
- `AtTheReceivingDockAvailableAndReceivedAreOneCount`: los dos en el muelle → una clave `Available`; sólo `Received` en el muelle y otro slot →
  la del muelle conserva `Received`; los dos estados fuera del muelle → dos claves.

Cambio: `static IReadOnlyList<StockKey> RfidCountRules.SlotsToCount(RfidCountResult result, IReadOnlyList<StockOnHand> balances, Func<Guid, bool> isReceiving)`.
`RfidCountResult` y `RfidCountFacts` no cambian.

**2. La tarea de cada línea y su tabla** (CA-3). Primero:

- `RfidCountTests.ALineKeepsTheTasksItLeft`: conserva los dos ids que recibe; sin tareas, vacío.
- `WmsDbContextMappingTests.ARfidCountLineKeepsItsTasks`: PK `(rfid_count_line_id, task_id)`, las dos FK en `Cascade` y el índice por `task_id`.
- `WmsDbContextMappingTests.AddRfidCountTasksOnlyAddsItsTable`: exactamente un `CreateTableOperation` de `rfid_count_tasks` y un
  `CreateIndexOperation`.
- `WmsTenantDataPurgerTests`: `SeedEverythingAsync` enlaza su conteo con una tarea ya sembrada, por SQL.
  `ThePurgeLeavesNoWmsRowOfTheTenantAndKeepsTheOtherOne` queda en verde sin tocar el purgador; el RED se demuestra con la FK en `Restrict` por un
  momento, y se restaura con Edit y se vuelve a generar la migración.

Cambio: `RfidCountLineTask.Create(Guid taskId)`; `RfidCountLine.Create(RfidCountResult result, Guid? adjustmentId, IReadOnlyList<Guid>? taskIds = null)`,
con `IReadOnlyList<RfidCountLineTask> Tasks` y `TaskIds` calculada (`Ignore` en el modelo); el modelo y la migración:

```powershell
dotnet ef migrations add AddRfidCountTasks --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations
```

`TheModelHasNoChangesPendingAMigration` queda en verde.

**3. Bloquear varios `Count`** (CA-1, CA-3). Primero:

- `TaskCandidateQueryTests.FindOpenCountsAsyncIgnoresClosedCountsAndOtherKeys`: las mismas afirmaciones que tenía la singular; y con dos claves
  abiertas devuelve las dos, cada una con su clave.

Se corren **antes y después**, sin editarlas: `TaskCountRecordingApiTests`, `CountVarianceStaleApiTests`, `CountVarianceAdjustmentTests` y
`CrossDockClosingTests`.

Cambio:

```csharp
public sealed record OpenCountRef(Guid TaskId, StockKey Key);
// IWarehouseTaskRepository, en orden de (created_at, id):
Task<IReadOnlyList<OpenCountRef>> FindOpenCountsAsync(
    Guid tenantId, Guid warehouseId, IReadOnlyCollection<StockKey> keys, CancellationToken cancellationToken);
// TaskIncidentRecorder:
public Task<IReadOnlyList<VerificationTarget>> LockCountTargetsAsync(
    Guid tenantId, Warehouse warehouse, IReadOnlyList<StockKey> keys, CancellationToken cancellationToken);
```

La consulta filtra por bodega, ubicaciones y variantes con `= ANY`, y cruza la clave exacta en memoria. `LockCountTargetsAsync` devuelve en el orden
recibido y vacío no toma nada: (a) los `count-key` distintos, en orden de `StockKeyComparer`; (b) una `FindOpenCountsAsync` con las claves
expandidas por `BlindCountOnHand.KeysOf`; (c) `LockAsync` de cada fila, por id; (d) `FindRefsAsync` para releer estado y número: la que ya cerró
cuenta como que no hay. **No** mira si la variante es por serie: lo decide quien llama. `LockCountTargetAsync` conserva su firma, su consulta del
perfil y su lectura de la bodega, y delega el resto en el mismo método privado. El formato de `count-key` queda escrito una sola vez y **no cambia**:
los pods viejos usan el mismo.

**4. Crear los que faltan** (CA-1, CA-3). Primero, en `U/Tasks` con `TaskWorld.IncidentRecorder()`:

- `OnlyTheMissingCountsAreCreated`: dos destinos, uno con tarea abierta → una sola tarea nueva, `Ready`, de una línea, con origen `RfidCount` y su
  `SourceId`; el resultado trae las dos.
- `TheLimitCountsOnlyNewTasksAndKeepsTheOrder`: tres destinos, el primero ya abierto, y `maxNew` 1 → el abierto y el segundo; el tercero no viene.
- `WithNothingMissingNoNumberIsAsked`: todos abiertos → no se crea ninguna tarea.

Cambio: `TaskSourceType.RfidCount` y

```csharp
public sealed record OpenedCount(VerificationTarget Target, Guid TaskId, string Number);
public Task<IReadOnlyList<OpenedCount>> OpenCountsAsync(
    Guid tenantId, IReadOnlyList<VerificationTarget> targets, TaskSourceType sourceType, Guid sourceId,
    DateOnly numberingDay, int maxNew, DateTimeOffset now, CancellationToken cancellationToken);
```

Numera con **una** `NextNumbersAsync`, y sólo si falta alguna. El armado de la tarea, que hoy está repetido en `OpenRecountAsync` y
`LinkVerificationAsync`, sale a un método privado que usan los tres.

Al cerrar el bloque: build, `Modules.Wms.UnitTests` completo y las clases de integración nombradas en el paso 3.

### Bloque 2: envío, aprobación y contrato

**5. Validador y cuerpo** (CA-4, CA-6). Primero, en `RfidCountValidatorTests`:

- `PlacementsAreOptionalAndOnePerVariant`: ausentes y vacíos pasan; una variante repetida o 501 fallan en `Placements`; un `null`, en
  `Placements[0]`, sin excepción; dos variantes en el mismo slot pasan.
- `ABodyWithoutPlacementsKeepsItsHash`: el `RequestHasher.Hash` de un cuerpo fijo sin `placements` es un literal, calculado con el código **antes**
  del cambio y pegado en la prueba. RED: agregar el campo sin `JsonIgnore`.

Cambio: `RfidCountPlacementRequest(Guid VariantId, Guid LocationId)`; en `SubmitRfidCountRequest`, un último parámetro
`[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RfidCountPlacementRequest?>? Placements = null`; en el
comando, `Placements` (nulo pasa a `[]`); las reglas del validador; y las dos líneas del snapshot de llaves.

**6. Lectura y slots** (CA-4). Primero, en `RfidCountReaderTests`:

- `AnUnknownPlacedVariantNamesItsPosition`: `ValidationException` en `placements[1].variantId`; junto con una cantidad mala salen los dos campos.
- `APlacedVariantThatWasNotReadIsNotAProduct`: una conocida, sin leer ni escribir, no sale en `Products`.
- `AProductSaysWhetherItIsLotTracked`: perfil `Lot` → `true`; sin perfil → `false`.

Cambio: `RfidCountReader.ReadAsync` recibe `IReadOnlyList<Guid> placedVariantIds` después de `quantities` (`[]` en el preview): entran a
`variants.LoadAsync` y a la validación, no al universo de productos.
`RfidCountProduct(WmsVariantSnapshot Variant, RfidCountResult Result, IReadOnlyList<StockOnHand> Balances, bool IsLotTracked)`. Y
`RfidCountRack.EnsureSlots(RfidCountRackScope scope, IEnumerable<Guid> locationIds)`: 404 si `FindLocation` no la encuentra; 422 si no es `Bin` o no
está en `scope.LocationIds`, con el texto «La ubicación {Code} no es un slot de la estantería {Rack.Code}.». Se prueba por HTTP en el paso 10.

**7. El envío.** Primero, en `RfidCountApiTests`:

- `NeitherAnswerCarriesTheExpectedQuantity`: agrega `taskNumbers` a las propiedades del envío y del recibo; las del preview no cambian.

Cambio: el handler según «Flujo del envío», con `TaskIncidentRecorder`, `IOwnerRepository` e `IWmsProvisioner` en el constructor y
`private const int MaxNewCounts = 200`. `AdjustAsync` deja de recibir `RfidCountResult` y trabaja con
`Difference(Guid VariantId, StockKey Key, decimal Expected, decimal Counted)`, que sirve para la clave ajustable y para el no esperado. En `Draft`,
los estados que se ven juntos van en 0 salvo el de la clave, como hoy. `RfidCountItemDto` gana `IReadOnlyList<string> TaskNumbers` al final, y
`RfidCountDtoMapper.ToDto` recibe los números de tarea por variante.

**8. Una tarea por slot** (CA-1, CA-2, CA-5), en `RfidCountSlotTests`:

- `AShortageInTwoSlotsLeavesACountInEachAndNoAdjustment`: 12 y 8, 18 leídas → `Differs`, dos `taskNumbers` distintos, `adjustmentNumber` nulo; dos
  tareas `Count` `Ready`, una por slot, con origen `RfidCount`; cero ajustes y novedades, y el saldo igual.
- `LotsAndStatusesGetTheirOwnCount` (Theory: dos lotes, dos estados): dos tareas en el mismo slot, cada una con su lote o su estado.
- `ProductsThatDoNotAskForACountLeaveAnEmptyList`: uno que cuadra en dos slots, uno por serie con diferencia y uno sin etiquetar → `taskNumbers`
  vacío y no nulo, y cero tareas.
- `TheTaskDoesNotSayWhatWasExpected`: `next` con quien cuenta devuelve la tarea con `quantityPlanned` 0, `quantityRemaining` 0, `note` nula y
  `sourceNumber` nulo.
- `CountingTheSlotsProposesTheAdjustmentOfTheOneThatIsShort`: cuenta 12 en uno y 6 en el otro → un solo ajuste, de −2 en el segundo slot.

**9. Reutilizar, repetir, competir y aprobar** (CA-3, CA-6), en `RfidCountSlotTests`:

- `ReadingAgainReturnsTheSameOpenCounts`: otra llave → los mismos números y dos tareas en total, aunque una ya esté en curso de otra persona.
- `ACountOpenedByAnIncidentIsReused`: una novedad `LocationMismatch` con variante abrió el `Count` de un slot → ese número y uno nuevo; la tarea
  reutilizada conserva su origen `Incident`.
- `AClosedCountIsNotReused`: uno ya contado → se crea otro.
- `TheSameKeyLeavesTheSameTasks`: la misma llave dos veces → la misma respuesta, dos tareas y dos filas en `rfid_count_tasks`.
- `ACountWaitsForWhoeverIsOpeningTheSameSlot`: un scope toma el `count-key` de uno de los slots con `LockCountTargetAsync`; el envío no termina en
  500 ms; ese scope crea su `Count` con `OpenCountsAsync` y guarda; el envío responde 200 con ese número. Es la que manda.
- `TwoSimultaneousCountsLeaveTheSameTasks` (Theory: misma llave o distinta): los mismos números y dos tareas.
- `WhoeverCountedByRfidCannotApproveWhatTheSlotCountFound`: A envía por RFID y B reutiliza las tareas con otro envío; C cuenta corto un slot. A y B
  reciben 422 `wms.incident.self_resolution` al aprobar, y D aprueba. Con A contando también el slot, `count` le responde 200.

Cambio: `IRfidCountRepository.ListCountersOfTaskAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken)` y su uso en
`ApproveAdjustmentHandler` cuando `variance.SourceTaskId` no es nulo.

**10. El producto no esperado** (CA-4, CA-5), en `RfidCountSlotTests`; los errores, en `RfidCountApiTests.BadPlacementsAnswerTheirCode`:

- `AnUnexpectedProductWithItsSlotProposesItsEntry`: 2 leídas y su slot → `Unexpected` con `adjustmentNumber`; una línea de +2, dueño propio,
  `Available`, sin lote; la novedad con esperado 0. Otra persona aprueba y contabiliza, y el saldo queda en 2.
- `WithoutItsSlotNothingChanges`: el mismo, sin `placements` → cero ajustes, tareas y novedades.
- `TheTypedQuantityOfAnUnexpectedProductIsTheOneProposed`: 2 leídas y 5 escritas → +5; con 0 escritas → nada.
- `ALotTrackedUnexpectedProductAsksForACountOfItsSlot`: sin ajuste y con un número de tarea; contarla con el lote escaneado propone el ajuste con ese
  lote.
- `ASlotForAProductThatIsNotUnexpectedHasNoEffect`: uno que cuadra, uno por serie y uno que no se leyó → 200, nada creado, y el no leído no sale en
  `items`.
- `ReadingAgainTheSameUnexpectedProductReusesItsAdjustment`: el mismo número y un solo ajuste.
- `IfTheSlotReceivedStockTheEntryIsRejected`: entra 1 unidad al slot antes de aprobar → 422 `wms.adjustment.count_stale` y un `Count` abierto de ese
  slot.
- `ABlockedSlotIsAccepted`: 200 con ajuste.
- `BadPlacementsAnswerTheirCode`: ubicación inventada, de otra bodega y de otra empresa → 404 `wms.location.not_found`; un bin de otra estantería,
  la estantería misma, un nivel y una virtual → 422 `wms.rfid_count.slot_not_in_rack`; variante inventada y de otra empresa → 422 en
  `placements[0].variantId`; variante repetida → 422 en `placements`. Nada queda guardado en ninguno.

**11. Límite y pool.** `RfidCountKestrelTests.TheLargestValidCountPasses` lleva 2.000 EPC, 500 `quantities` y 500 `placements` de las mismas 500
variantes, sembradas por SQL en una sola sentencia o con el harness que ya exista; responde 200 y el tiempo va a la salida, sin umbral.
`RfidCountPoolTests` lleva los dos productos nuevos y los 24 envíos dan 200. RED del pool: pedir `numberingDay` o el `provisioner` con el candado
puesto.

**12. Documentación.** `README.md` y `.claude/rules/wms.md`, en un commit `docs(wms):`. Sin prueba: no hay comportamiento.

**13. Cierre.** Build de `src/Api`, `Modules.Wms.UnitTests` completo, las clases de integración tocadas, filtradas, `.\scripts\test-feature.ps1
-DryRun` leyendo sus avisos y, de último, el proyecto `tests/ArchitectureTests/ArchitectureTests` **completo**.

## Atajos prohibidos

- Llamar `LockCountTargetAsync`, `OpenRecountAsync` o `NextNumberAsync` en un ciclo por slot.
- Copiar el `count-key`, la búsqueda del `Count` abierto o el armado de la tarea en `SubmitRfidCount.cs`.
- Tomar un `count-key` o la fila de un `Count` después de numerar, o las claves en el orden en que lleguen.
- Pedir el huso, Catalog, el `provisioner` o la membresía con el candado puesto.
- Crear la tarea con origen `Manual` o `Incident`, o inventar una novedad para poder crearla.
- Poner lo esperado, la diferencia o «no cuadra» en la nota de la tarea, en la respuesta, en un mensaje o en un log.
- Proponer el ajuste de un producto por lote sin lote, o inventarle uno.
- Crear el `Count` de una placa o de un saldo negativo para que cuadre el número de tareas.
- Dejar que apruebe quien contó por RFID, «porque lo contó otra persona».
- Agregar `Placements` sin `JsonIgnore`, o poner en la prueba del hash un valor calculado con el código nuevo.
- Poner la FK a `tasks` en `RESTRICT`, o agregar la tabla a `NotSeeded` o a la lista del purgador.
- Decidir con la primera lectura, o poner la regla de qué slots contar en el handler o en el SQL.
- Atrapar la violación de unicidad y reintentar en vez de tomar el candado.
- Editar las pruebas del `Count` o las de la frescura para que la extracción pase; sólo cambia la firma en `TaskCandidateQueryTests`.
- Resolver aquí la deuda e0LFPYL3, o escribir la migración a mano.

## Lo que queda al criterio del implementador

- Los métodos privados del handler y de `TaskIncidentRecorder`, y usar LINQ o ciclos.
- En qué archivo de `U/Tasks` van las pruebas del paso 4, y partir `RfidCountSlotTests` en parciales si crece.
- Los nombres, cantidades y EPC de las pruebas, mientras cubran los casos nombrados.
- Los textos del validador, en inglés como los vecinos. El de `slot_not_in_rack` **no**: está fijado arriba.
- La redacción de `README.md` y de `.claude/rules/wms.md`, con el contenido que pide «Archivos».

Cualquier otro cambio de contrato, tabla, permiso, código de error u orden de candados no es criterio: se detiene y se informa.
