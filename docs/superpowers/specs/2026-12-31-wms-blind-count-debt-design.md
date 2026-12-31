# 988 - WMS: conteo a ciegas, separación de funciones y bordes del conteo

- **Tarjeta:** 988 (`[backend]`, `Deuda:`), https://trello.com/c/e0LFPYL3
- **Rama:** `fix/wms-blind-count-debt-988` (sale de `develop`, con la 976 adentro, merge `5ecb749ab`)
- **Viene de:** `2026-12-31-wms-rfid-count-design.md` (974) y `2026-12-31-wms-rfid-count-slots-design.md` (976)
- **En paralelo:** la 991 cambia `SubmitRfidCount.cs`, `TaskIncidentRecorder.cs`, `CountVarianceFreshness.cs`, `PostAdjustment.cs` y el cierre en 0 de
  `CountTaskLine.cs`. Este plan no toca los dos primeros ni `PostAdjustment.cs`; en los otros dos cambia sólo las líneas que se dicen.

Rutas: `App/` es `src/Modules/Wms/Modules.Wms.Application/`; `Dom/`, `…Domain/`; `Inf/`, `…Infrastructure/`; `Api/`, `…Api/`. Pruebas: `UT/` es
`tests/Modules/Wms/Modules.Wms.UnitTests/`; `IT/`, `tests/Modules/Wms/Modules.Wms.IntegrationTests/`.

## Qué y por qué

El conteo es a ciegas y quien cuenta o reporta no aprueba su propia diferencia. Hoy las dos reglas tienen huecos, la sonda que evita borrar a un
usuario con ajustes compara el id equivocado, y una cantidad justo en el tope responde 500.

| Criterio | Pasos |
| --- | --- |
| **CA-1.** Sin `wms.stock.read`, ni las novedades `CountVariance` ni sus ajustes (lista y detalle) dejan ver o deducir la cantidad esperada; con el permiso todo sigue igual. El contrato resultante se comenta para `[frontend]` y `[android]` si lo leen. | 1 a 4 |
| **CA-2.** Quien reportó una novedad de esa misma clave no aprueba el ajuste de una diferencia encontrada por RFID (422 `wms.incident.self_resolution`); un tercero sí. | 6, 7 |
| **CA-3.** Quien contó en el conteo original no aprueba el ajuste de su recuento, por tarea ni por RFID; un tercero sí. | 5, 6, 8 |
| **CA-4.** La sonda retiene al usuario cuya membresía propuso, aprobó o rechazó un ajuste, con una prueba que crea el ajuste por la API y no a mano. | 9 |
| **CA-5.** Cada validador de la lista rechaza 1.000.000.000.000 con 422 `validation.failed`, con su prueba. | 10 |

Necesidad: https://trello.com/c/wGTCYyvJ

Prototipo: no hay

Evidencia: ninguna

### Lo que el código dice distinto de la tarjeta

- **Pendiente 1.** Es cierto, y hay más sitios: la nota del rechazo automático («había 8 y ahora hay 7») queda en `adjustments.reject_note` y en
  `incidents.resolution_note`, y sale también en el 422 `wms.adjustment.count_stale`. El 422 `wms.stock.insufficient` trae
  `available`. Ver «Vías revisadas» y, por el visor de la bodega, «Para que lo decida el owner».
- **Pendiente 3.** `OpenRecountAsync` no enlaza la `CountVariance` rechazada, pero `CountVarianceFreshness.RejectAndRecountAsync` sí pasa al `Count`
  nuevo las novedades que el viejo verificaba. Falta quien contó, por tarea y por RFID.
- **Pendiente 4.** Es cierto desde G-5 (`2ff946be6`, 2026-11-28). Las filas anteriores guardan el id de **usuario** (lo dice el doc de
  `AdjustmentDto`), así que la sonda tiene que mirar los dos ids, no cambiar uno por otro.
- **Pendiente 5.** Son cinco archivos y además `WrongItem.cs:73`, que usa el mismo `PackRules.QuantityLimit`. `ConfirmTaskLine` y
  `ProposeAdjustment` no tienen tope: un `confirm` con el lease perdido guarda su cantidad en la novedad `SyncConflict`, y la línea de un ajuste va
  directo a `numeric(18,6)`. Y `LessThan` no alcanza: `999999999999.9999999` pasa y PostgreSQL lo redondea al tope.

## Diseño

### Piezas

| Capa | Pieza | Patrón |
| --- | --- | --- |
| Application, `Control` | `AdjustmentDto.WithoutCountedQuantities()`, aplicado por `AdjustmentDtoComposer` | Permiso leído en el compositor, como `AllowedActionsOf` |
| Application, `Incidents` | `IncidentDtoComposer` recibe `IExecutionContext` | El mismo |
| Domain, `Inventory` | `StockInsufficientException.WithoutAvailable()` | Excepción con `IHasProblemExtensions` |
| Api | `StockQuantityVisibilityFilter`, `AdjustmentReplayFilter` | `IEndpointFilter`, como `IdempotencyKeyFilter` |
| Domain, `Control` | `Incident.RecountTaskId` y `LinkRecount` | Enlace por `Guid` sin FK, como `FollowUpTaskId` |
| Application, `Control` | `CountVarianceInvolvement` | Servicio de aplicación, como `CountVarianceFreshness` |
| Application | `QuantityColumnRules.FitsQuantityColumn` | Regla compartida, como `TaskDeviceRules.MustBeADeviceId` |
| Infrastructure | columna `incidents.recount_task_id`, dos índices, repositorios y sonda | Modelo EF por archivo |

No hay ruta, permiso, política, código de error, worker ni módulo nuevos.

### 1. Qué ve quien no tiene `wms.stock.read`

La regla es una: `executionContext.HasPermission(WmsPermissions.StockRead)`. Con el permiso, cada respuesta es la de hoy.

| Respuesta | Sin el permiso |
| --- | --- |
| Novedad `CountVariance`, fila y ficha | `expectedQty` nulo |
| Ficha de esa novedad | además, `note` y `resolutionNote` nulos |
| Ajuste con `reason = CountVariance`: lista, ficha y la respuesta de `POST /adjustments`, `approve`, `post` y `reject` | `rejectNote` nulo. Una línea por ubicación, variante y lote, con `quantityDelta`, `status`, `capturedUom` y `capturedQty` nulos y `serials` vacía |
| 422 `wms.adjustment.count_stale` | el mismo código y la misma frase, sin «: había … y ahora hay …» |
| 422 `wms.stock.insufficient` | sin la extensión `available` |

`actualQty` se queda: es lo contado, no lo esperado, y sin la diferencia no permite calcularlo. Número, estado, producto, ubicación, personas,
historia y enlaces se quedan. La historia de una `CountVariance` sólo lleva nombres de resolución en `detail`.

**Por qué se ocultan `status` y el número de líneas:** en el muelle de recepción el sobrante va a `Received` y el faltante sale primero de la clave
contada (`BlindCount.Split`). El estado de la línea dice el signo, y con el signo se llega a lo esperado contando varias veces por mitades. Dos
líneas dicen que el faltante pasó de lo que había en la primera clave.

**Por qué las notas enteras:** la de la novedad la arma el sistema con el esperado y el motivo de rechazo puede traerlo, escrito por el sistema o por
una persona. Las guardadas no se reescriben ni se analizan: se ocultan al leer, con lo que también quedan cubiertas las viejas. La `note` del ajuste
se queda: el sistema sólo pone el número de la tarea o el nombre del conteo.

### Vías revisadas

| Vía | Resultado |
| --- | --- |
| Lista y ficha de novedades y de ajustes; respuestas de `review`, `approve`, `post`, `reject` y proponer | Se cierra en los compositores, que todas usan |
| Repetición de `post` y de proponer | La clave del servidor (`adjustment:{id}:post:{version}`) devuelve el recibo de quien contabilizó, tal cual lo vio, y la de proponer, el de quien propuso. `AdjustmentReplayFilter` las oculta |
| Repetición de `resolve`, de contar y del conteo por RFID | Sus recibos no llevan lo esperado |
| 422 `count_stale` y `stock.insufficient` | Se cierran |
| Visor de la bodega | **Queda abierta**, porque su contrato está aprobado: ver «Para que lo decida el owner» |
| Respuesta y preview del conteo por RFID; detalle y eventos de una tarea `Count` | No la muestran: 974 y DA-39. `quantityPlanned` va en 0 y los eventos llevan lo contado |
| Búsqueda, filtros y orden de `GET /adjustments` y `GET /incidents` | No hay búsqueda; se filtra por estado, bodega, tipo y documento, y se ordena por fecha y número |
| `GET /stock*`, series, productos del plano, exportación de existencias | Piden `wms.stock.read` o `wms.stock.export`. No hay exportación de ajustes ni de novedades |
| Placas (`GET /handling-units…`) | Muestran lo que hay **en placa**. Un `Count` compara sólo lo suelto y un producto en placa no propone por RFID, así que no es lo esperado de ninguna `CountVariance` |
| Otras novedades | `expectedQty` es lo planeado de la línea o del documento, no el saldo. Se quedan igual |
| Pedidos de salida, entradas, productividad y tablero | Cantidades de documentos y de trabajo hecho, no saldos |
| Reubicación y perfil operativo | Piden `wms.intelligence.*`, que no trae el operario |
| Eventos y hub | `wms.adjustment.posted.v1` lleva `lineCount` y `reason`; `wmsStockMoved`, ids y códigos. `wms.balance.changed.v1` es de servidor a servidor |
| Auditoría | Guarda la nota del rechazo automático, pero ninguna ruta HTTP la lee. No cambia |
| Contar por RFID varias veces hasta que salga `Matches` | Es el contrato de la 974 («sólo se sabe si cuadra»). Sin signo no hay búsqueda por mitades, y cada intento deja un ajuste a su nombre |

### 2. Quién no aprueba

`CountVarianceInvolvement.ListAsync(Adjustment adjustment, Incident variance, CancellationToken)` devuelve las membresías que no aprueban.
`ApproveAdjustmentHandler` la llama y pasa el resultado a `variance.EnsureNotInvolvedInApproval`, que no cambia. Suma, sin repetir:

1. Quienes reportaron una novedad que el `Count` de origen verifica (`ListReportersVerifiedByAsync`, como hoy).
2. Los **conteos que ese `Count` rehace**: las `CountVariance` cuyo `RecountTaskId` es el `Count` de origen. De cada una, su `ReportedBy`.
3. Quienes contaron por RFID el ajuste de la novedad o de cualquiera de las del punto 2, o dejaron o reutilizaron por RFID sus `Count` de origen.
4. **Sólo si hubo RFID** (la novedad no tiene `SourceTaskId`, o el punto 3 trajo a alguien): quienes reportaron cualquier novedad de la misma clave;
   y, de las `CountVariance` de esa clave que tienen `RecountTaskId`, también quienes las contaron por RFID.

**Desviaciones del punto 4 y del punto 2** (al implementar y revisar):
- De esas `CountVariance` con `RecountTaskId` se excluye además a quien **dejó o reutilizó por RFID su `Count` de origen**. Motivo: quien leyó
  dos slots podía aprobar el recuento que después se hizo por RFID, contra CA-3.
- **Recuento cancelado.** Las `CountVariance` de la misma clave cuyo `RecountTaskId` es un `Count` `Cancelled` cuentan como rehechas por el
  conteo que sigue (entran al punto 2 y al 3, haya habido RFID o no). Motivo: el `Count` que se abre después no las enlaza, así que quien había
  contado podía aprobar su ajuste. Sin migración: se lee el estado de la tarea, filtrado por tenant.

**Misma clave:** tenant, dueño, ubicación y variante iguales; el estado, uno de `BlindCount.StatusesCountedWith` (una novedad sin estado cuenta como
`Available`, como en `CountVerificationHook`); el lote igual o nulo en la novedad, y cualquiera si la clave no tiene lote. Va en cualquier estado y
sin límite de fecha, y `Guid.Empty` (el sistema) no cuenta.

**El enlace del recuento** se guarda al abrirlo. En `RejectAndRecountAsync`, con el `Count` nuevo o el que ya estaba abierto, `variance` y todas las
que apuntaban al `Count` viejo pasan a apuntar al nuevo con `LinkRecount`. Así una cadena de recuentos se lee con una consulta y sirve aunque se
reutilice un `Count` de otro origen. No se usa `verification_task_id`: ese enlace también decide quién puede **contar** (DA-45), y dejaría al
primero que contó sin poder hacer el recuento.

### 3. Migración `AddIncidentRecountTask`

- `wms.incidents.recount_task_id uuid NULL`, sin FK, como `verification_task_id` y `follow_up_task_id`.
- `IX_incidents_recount` en `(tenant_id, recount_task_id)`, con `recount_task_id IS NOT NULL`.
- `IX_incidents_key` en `(tenant_id, location_id, variant_id)`, con `location_id IS NOT NULL AND variant_id IS NOT NULL`: el índice por variante que
  hay sólo cubre las abiertas.

El `Up` sólo agrega. Un pod viejo no conoce la columna y sigue insertando con nulo. No es un id de persona, así que no va en
`WmsUserReferenceProbe`. No se rellena lo anterior: un recuento abierto antes del despliegue conserva la regla vieja.

### 4. Contrato HTTP: qué cambia y para quién

Sólo para quien no tiene `wms.stock.read`. Pasan a admitir nulo `AdjustmentLineDto.status` y `quantityDelta`; los demás ya lo admitían. No
cambian rutas, permisos ni códigos.

- **`qep-frontend`** (leído en `develop` con `git show`; el checkout estaba en `main`): lee todo. `expectedQty`, `note`, `resolutionNote` y
  `rejectNote` toleran nulo y muestran «—» o nada (`wms-incidents.api.ts`, `incident-detail-page.tsx`, `adjustment-sheet.tsx`). `quantityDelta`
  pasa por `num()`, que convierte nulo en 0: no se rompe, pero muestra «−0» hasta que se actualice. No lee
  `available` del error. **Necesita tarjeta `[frontend]`:** «—» y un aviso de que falta el permiso.
- **`qep-android`** (`develop`): no lee ajustes ni novedades, y de los errores usa sólo el código. Las versiones instaladas siguen igual y no
  necesita tarjeta; se comenta el contrato y ya.

### Para que lo decida el owner

`GET …/warehouses/{id}/layout/bins` muestra las unidades y la ocupación de cada slot, y `GET …/layout/bins/{locationId}`, las existencias por producto
y los 10 últimos movimientos, con su cantidad. Las dos piden sólo `wms.document.read`, así que el operario las puede leer: antes de un conteo ve el
saldo, y después, el movimiento del ajuste con la diferencia. Por ahí **se deduce lo esperado**, aunque las novedades y los ajustes ya no lo digan.

No se cambió: el owner aprobó ese contrato, con ese permiso, el 2026-12-07 (tarjeta `tMGZi9oU`, D-9 de
`2026-12-07-wms-visor-agregados-design.md`), y CA-1 sólo nombra las novedades `CountVariance` y sus ajustes.

**Recomendación:** mantener el permiso de las dos rutas y, sin `wms.stock.read`, entregar nulas las cantidades (`units`, `occupancyPct`, `onHand`,
`reserved` y la `quantity` de los movimientos), con la misma regla de este spec. El plano, los estados y los productos se siguen viendo. Mientras no
se decida, el conteo no es del todo a ciegas para quien abra el visor.

### Decisiones

- Decisión tomada: ocultar los campos al leer según `wms.stock.read`, con nulos; alternativa: negar la novedad y el ajuste con 403; se deshace con: quitar la condición de los compositores; fuente: `AdjustmentDtoComposer.AllowedActionsOf` y el comentario de la plantilla del operario en `AuthorizationRegistration.cs`.
- Decisión tomada: ocultar también `status` y juntar las líneas del ajuste por ubicación, variante y lote; alternativa: anular sólo `quantityDelta`; se deshace con: dejar `Lines` como está en `WithoutCountedQuantities`; fuente: `BlindCount.Split`, que en el muelle delata el signo.
- Decisión tomada: ocultar por `reason = CountVariance`, también en un ajuste manual con ese motivo; alternativa: buscar si tiene una novedad detrás; se deshace con: cambiar la condición; fuente: `Adjustment.Reason` y el costo de una lectura más por página.
- Decisión tomada: ocultar enteras las notas de la novedad y el motivo del rechazo, aunque los haya escrito una persona; alternativa: quitar los números del texto; se deshace con: devolver el campo; fuente: `CountVarianceProposer`, `CountVarianceFreshness` y `RejectAdjustment`.
- Decisión tomada: `actualQty` sigue visible; alternativa: ocultarla también; se deshace con: anularla en `ToSummary`; fuente: CA-1, que habla de lo esperado.
- Decisión tomada: quitar `available` del 422 `wms.stock.insufficient` con un filtro del grupo WMS; alternativa: quitarlo para todos; se deshace con: borrar el filtro; fuente: `ConcurrentAdjustmentTests`, que lo exige con el permiso, y que ningún cliente lo lee.
- Decisión tomada: ocultar la repetición de `post` y de proponer con un filtro delante del de idempotencia; alternativa: guardar el recibo sin cantidades, que se las quitaría a quien sí tiene el permiso; se deshace con: borrar el filtro; fuente: `IdempotencyKeyFilter.Replay`.
- Decisión tomada: «reportó una novedad de esa misma clave» va en cualquier estado y sin límite de fecha; alternativa: sólo las abiertas o las posteriores al último ajuste contabilizado; se deshace con: filtrar en `ListTracesOfKeyAsync`; fuente: el texto de CA-2 y la regla del `Count`, que tampoco mira el estado. Quien quede fuera puede rechazar el ajuste, y otra persona aprobar.
- Decisión tomada: la regla de la misma clave aplica también al `Count` que dejó o reutilizó un conteo por RFID; alternativa: sólo a la novedad sin `SourceTaskId`; se deshace con: quitar esa mitad de la condición; fuente: la 976, donde la diferencia la encuentra el RFID y el slot lo dice el `Count`.
- Decisión tomada: columna nueva `incidents.recount_task_id`; alternativa: reutilizar `verification_task_id`, sin migración; se deshace con: quitar la columna; fuente: `LockNextCandidateAsync` y `CountSelfVerificationRule`, que con ese enlace le negarían el recuento a quien contó.
- Decisión tomada: no rellenar `recount_task_id` en lo ya guardado; alternativa: un `UPDATE` por `tasks.source_id`, que no ve los `Count` reutilizados; se deshace con: una migración posterior; fuente: `OpenRecountAsync`.
- Decisión tomada: la sonda compara las tres columnas del ajuste con las membresías **y** con el id de usuario; alternativa: sólo con las membresías; se deshace con: quitar la segunda mitad; fuente: el doc de `AdjustmentDto` sobre las filas anteriores a G-5.
- Decisión tomada: aplicar el tope también a `WrongItem`, `ConfirmTaskLine` y `ProposeAdjustment`, y medirlo después de redondear a 6 decimales; alternativa: sólo cambiar el operador en los cinco de la lista; se deshace con: quitar la regla de esos validadores; fuente: `RecordSyncConflictAsync`, `InventoryLedgerModel` y que esta tarjeta no puede dejar otra deuda.

### Alternativas descartadas

- **Camino corto: anular `expectedQty` y `quantityDelta` en los DTO.** Quedan la nota, el motivo, el 422 y el signo en el muelle.
- **Darle o quitarle permisos al operario.** `wms.document.read` es obligatorio para trabajar, y las plantillas no pisan los roles que ya existen.
- **Recorrer la cadena al aprobar por `tasks.source_id`.** Un `Count` reutilizado tiene otro origen y no lleva al conteo anterior.
- **Copiar a `rfid_count_tasks` el `Count` nuevo.** Cubre sólo a quien contó por RFID, y esa fila es inmutable.
- **Guardar en una tabla las personas que no aprueban.** Duplica lo que ya dicen la novedad y el conteo, y suma otra columna de membresía a la sonda.

## Código a imitar

| Pieza | Imita |
| --- | --- |
| Permiso leído en un compositor | `App/Control/AdjustmentDtos.cs`, `AllowedActionsOf` |
| Filtros del endpoint | `Api/IdempotencyKeyFilter.cs` (cómo resuelve `IExecutionContext`) |
| `Incident.RecountTaskId` y `LinkRecount` | `Dom/Control/Incident.cs`, `FollowUpTaskId` y `LinkFollowUp`; `Inf/Persistence/IncidentModel.cs`, `follow_up_task_id` e `IX_incidents_follow_up` |
| Pasar el enlace al recuento | `App/Control/CountVarianceFreshness.cs`, el ciclo de `RelinkVerification` |
| `CountVarianceInvolvement` | `App/Control/CountVarianceFreshness.cs` (servicio con puertos) y su registro en `Inf/WmsInfrastructureExtensions.cs` |
| Consultas nuevas | `Inf/Persistence/IncidentRepository.cs`, `ListVerifiedByAsync` y `ListOpenCountVariancesAsync`; `RfidCountRepository.cs` |
| Migración | `Inf/Persistence/Migrations/20261231204401_AddRfidCountTasks.cs` |
| Regla de validación | `App/Tasks/OperatorTaskGuard.cs`, `TaskDeviceRules` |
| Pruebas | `UT/Control/AdjustmentDtoComposerTests.cs`, `UT/Tasks/CreateMoveTaskValidatorTests.cs`, `IT/Incidents/CountVarianceStaleApiTests.cs`, `IT/RfidCountAdjustmentTests.cs`, `IT/RfidCountSlotTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`: el `Up` nunca borra datos; TDD con RED literal; BFF, con el motivo de cada campo en el DTO; el handler revalida el permiso; los errores se
  mapean en `ApiExceptionHandler`; el validador da el campo; los `.cs` se editan con la herramienta de edición.
- `.claude/rules/wms.md`: «Un `Count` es a ciegas»; el orden de candados con novedades; DA-45 (quién cuenta) y DA-47 (quién aprueba); el rechazo
  automático se guarda **antes** del `throw`; «El `Count` del muelle de recepción cuenta el bin entero»; «Quien contó por RFID no aprueba»; toda
  columna con id de membresía va en `WmsUserReferenceProbe`.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract, con pods viejos y nuevos a la vez.
- `.claude/rules/pruebas-y-entorno-local.md`: hosts compartidos y membresías en las pruebas.
- `.claude/rules/sql-entre-modulos.md`: no se renombra ninguna columna de `wms.incidents`.

## Archivos

**Crear**

| Archivo | Responsabilidad |
| --- | --- |
| `Api/StockQuantityVisibilityFilter.cs` | Quita `available` del 422 de saldo insuficiente |
| `Api/AdjustmentReplayFilter.cs` | Oculta las cantidades en la repetición de `post` y de proponer |
| `App/Control/CountVarianceInvolvement.cs` | Quién no aprueba un ajuste de conteo |
| `App/QuantityColumnRules.cs` | `FitsQuantityColumn`, el tope de `numeric(18,6)` |
| `Inf/Persistence/Migrations/<fecha>_AddIncidentRecountTask.cs` y su `Designer` | La columna y los dos índices |
| `UT/Control/IncidentDtoComposerTests.cs` | Lo que oculta la novedad |
| `UT/Control/StockQuantityVisibilityTests.cs` | `WithoutAvailable` |
| `UT/QuantityColumnValidatorTests.cs` | El tope en los nueve validadores |
| `IT/Incidents/CountVarianceVisibilityApiTests.cs` | CA-1 por la API |
| `IT/Incidents/CountVarianceRecountApprovalTests.cs` | CA-3 por tarea |
| `IT/RfidCountApprovalTests.cs` | CA-2 y CA-3 con RFID |

**Modificar**

| Archivo | Cambio |
| --- | --- |
| `App/Control/AdjustmentDtos.cs` | Campos nulables, `WithoutCountedQuantities` y su uso en el compositor |
| `App/Incidents/IncidentDtoComposer.cs`, `IncidentDtos.cs` | Ocultar en la fila y en la ficha; el motivo en el doc |
| `App/Control/CountVarianceFreshness.cs` | Sólo el texto que se lanza y el enlace del recuento en `RejectAndRecountAsync` |
| `App/Control/ApproveAdjustment.cs` | Llama a `CountVarianceInvolvement` en vez de armar la lista |
| `App/Control/IIncidentRepository.cs`, `IRfidCountRepository.cs` | Los puertos del paso 6 |
| `App/Tasks/{CountTaskLine,ShortTaskLine,TakeTaskLine,PackTask,WrongItem,ConfirmTaskLine}.cs`, `App/Incidents/ReportIncident.cs`, `App/Control/ProposeAdjustment.cs` | Sólo la regla de la cantidad y la constante que sobra |
| `Dom/Control/Incident.cs`, `Dom/Inventory/StockInsufficientException.cs` | `RecountTaskId`, `LinkRecount`; `WithoutAvailable` |
| `Api/WmsEndpoints.cs`, `AdjustmentEndpoints.cs` | Colgar los filtros |
| `Inf/WmsInfrastructureExtensions.cs` | Registrar `CountVarianceInvolvement` |
| `Inf/Persistence/{IncidentModel,IncidentRepository,RfidCountRepository,WmsUserReferenceProbe}.cs`, `Migrations/WmsDbContextModelSnapshot.cs` | Columna, índices, consultas y sonda |
| `UT/Tasks/TaskWorld.Gaps.cs`, `TaskWorld.Writes.cs` | El compositor de novedades y los métodos nuevos en `FakeIncidents` |
| `UT/Control/AdjustmentDtoComposerTests.cs`, `IncidentLifecycleTests.cs` | Casos de los pasos 1 y 5 |
| `IT/Incidents/CountVarianceStaleApiTests.cs` | Su aprobador pasa a tener `wms.stock.read`: espera «había 8 y ahora hay 7» |
| `IT/WmsUserReferenceProbeTests.cs`, `IT/Tasks/TaskCountRecordingApiTests.cs` | Casos de los pasos 9 y 10 |
| `README.md` | Secciones de ajustes, novedades («Códigos» y «El `Count` es a ciegas») y conteo por RFID: qué se oculta y quién no aprueba |
| `.claude/rules/wms.md` | Las reglas de «a ciegas», «quien contó por RFID no aprueba», el rechazo automático y la sonda |

## Pasos

Cada paso escribe primero la prueba y la ve fallar; si el fallo esperado es de compilación, el RED es la salida del build. La integración se filtra
por nombre de prueba, y la clase completa corre una vez al final del bloque.

### Bloque 1: lo esperado no se ve (CA-1)

**1. El ajuste.** Cubre CA-1.
- Pruebas en `UT/Control/AdjustmentDtoComposerTests.cs`:
  - `WithoutStockReadACountAdjustmentHidesItsQuantities`: motivo `CountVariance`, dos líneas de la misma ubicación, variante y lote (`Available −5`,
    `Received −1`), rechazado con «había 6 y ahora hay 4». Sin `StockRead`: una línea con producto y ubicación; `QuantityDelta`, `Status`,
    `CapturedUom` y `CapturedQty` nulos, `Serials` vacía y `RejectNote` nulo. `Note` sigue.
  - `WithStockReadACountAdjustmentIsComplete`: las dos líneas, con sus cantidades y su motivo de rechazo.
  - `AnotherReasonHidesNothing`: motivo `Found`, sin el permiso, completo.
- Cambio: `AdjustmentLineDto.Status` pasa a `string?` y `QuantityDelta` a `decimal?`. En `AdjustmentDto`:

```csharp
/// <summary>Lo que ve quien no tiene wms.stock.read: un conteo es a ciegas, y la diferencia más lo contado dan lo esperado.</summary>
public AdjustmentDto WithoutCountedQuantities() =>
    Reason != nameof(AdjustmentReason.CountVariance)
        ? this
        : this with
        {
            RejectNote = null,
            // Una línea por clave sin estado: en el muelle, el estado y el número de líneas dicen el signo de la diferencia.
            Lines =
            [
                .. Lines.GroupBy(line => (line.LocationId, line.VariantId, line.LotId)).Select(group => group.First() with
                {
                    Status = null, QuantityDelta = null, CapturedUom = null, CapturedQty = null, Serials = [],
                }),
            ],
        };
```

  `AdjustmentDtoComposer.ToDto` devuelve `dto` con el permiso y `dto.WithoutCountedQuantities()` sin él.

**2. La novedad.** Cubre CA-1.
- Pruebas en `UT/Control/IncidentDtoComposerTests.cs`: `WithoutStockReadACountVarianceHidesWhatWasExpected` (fila y ficha: `ExpectedQty` nulo; ficha:
  `Note` y `ResolutionNote` nulos; `ActualQty` sigue), `WithStockReadACountVarianceIsComplete` y `OtherIncidentsKeepTheirExpectedQuantity` (un
  `ShortMove` sin el permiso).
- Cambio: `IncidentDtoComposer` recibe `IExecutionContext` y un `private bool Hides(Incident incident)` (`Type == CountVariance` y sin `StockRead`),
  que usan `ToSummary` y `ComposeAsync`. `ToSummary` deja de ser estático.

**3. Los errores.** Cubre CA-1.
- Pruebas: en `UT/Control/StockQuantityVisibilityTests.cs`, `WithoutAvailableKeepsTheRest` (mismo código, mensaje, `locationCode`, `variantId` y
  `lotCode`, y sin la clave `available`). En `IT/Incidents/CountVarianceVisibilityApiTests.cs`,
  `AStaleCountDoesNotSayTheBalanceWithoutStockRead` (422 `wms.adjustment.count_stale` sin «había»; `reject_note` en la base sí la guarda completa) y
  `AnOperatorWithoutStockReadIsNotToldTheAvailableQuantity` (un `confirm` de una tarea de 5 sobre un slot que quedó en 2: 422
  `wms.stock.insufficient` sin `available`). `ConcurrentAdjustmentTests` sigue verde sin tocarla.
- Cambio: `StockInsufficientException.WithoutAvailable()` devuelve otra igual sin esa extensión, con un constructor privado.
  `StockQuantityVisibilityFilter` atrapa esa excepción sólo si falta el permiso y lanza la recortada; se cuelga del grupo en `WmsEndpoints`. En
  `RejectAndRecountAsync` el texto se arma con una función local `NoteWith(string change)`: se guarda `NoteWith(change)` y se lanza
  `NoteWith(executionContext.HasPermission(WmsPermissions.StockRead) ? change : string.Empty)`.

**4. Por la API.** Cubre CA-1.
- Pruebas en `CountVarianceVisibilityApiTests`, sobre el JSON crudo, con el conteo de 5 contra 8:
  - `AnOperatorCannotReadWhatACountExpected`: con `DocumentRead` y `CountPerform`, lista y ficha de novedades y de ajustes traen los nulos de la
    tabla, y `s.Manager` sigue viendo `8` y `-3`.
  - `AnRfidCountWithQuantityZeroDoesNotRevealTheBalance`: el caso de la tarjeta, enviando cantidad 0.
  - `RepeatingAPostDoesNotRevealTheQuantities`: alguien con el permiso contabiliza; otra persona con `AdjustmentApprove` y sin `StockRead` repite con
    la misma versión y recibe 200 sin cantidades; el primero repite y las recibe.
  - `ActionsDoNotRevealTheQuantitiesEither`: sin `StockRead`, las respuestas de `approve` y de `reject` de un ajuste de conteo, la de `review` de su
    novedad y la de proponer un ajuste `CountVariance` (también repetida con la misma `Idempotency-Key`) traen los nulos.
- Cambio: `AdjustmentReplayFilter`, puesto en `post` y en `POST /adjustments` **antes** del filtro de idempotencia de cada una (el primero en agregarse es el de afuera). Si falta
  el permiso y el resultado es `ContentHttpResult`, deserializa el `AdjustmentDto` con `JsonSerializerOptions.Web` y responde
  `Results.Ok(dto.WithoutCountedQuantities())`. Lo demás pasa igual.

### Bloque 2: quién aprueba (CA-2 y CA-3)

**5. El enlace del recuento.** Cubre CA-3.
- Pruebas: en `UT/Control/IncidentLifecycleTests.cs`, `ACountVarianceRemembersTheCountThatRedoesIt` (guarda el id, se puede cambiar, y no sube la
  versión ni agrega evento) y `OnlyACountVarianceIsRecounted` (`InvalidOperationException`). En
  `IT/Incidents/CountVarianceRecountApprovalTests.cs`, `TheRejectedVarianceIsLinkedToItsRecount`, con el `Count` nuevo y con uno que ya estaba
  abierto.
- Cambio: `Incident.RecountTaskId` y `public void LinkRecount(Guid countTaskId)` (con `EnsureCountVariance`), el modelo, los índices y la migración,
  generada con `dotnet ef migrations add`. En `RejectAndRecountAsync`, tras `OpenRecountAsync`: `variance.LinkRecount(recountId)` y, dentro del
  `if` que ya mira `variance.SourceTaskId`, lo mismo para cada una de `incidents.ListRecountedByAsync(tenantId, oldCount)`. El
  `SaveChangesAsync` y el `throw` no se mueven.

**6. Quién participó.** Cubre CA-2 y CA-3; lo prueban los pasos 7 y 8.
- Puertos:

```csharp
/// <summary>Lo que hace falta de una novedad para saber quién participó en ella.</summary>
public sealed record CountTrace(Guid ReportedBy, Guid? AdjustmentId, Guid? SourceTaskId, bool WasRecounted);

// IIncidentRepository
Task<IReadOnlyList<Incident>> ListRecountedByAsync(Guid tenantId, Guid countTaskId, CancellationToken ct);      // rastreadas
Task<IReadOnlyList<CountTrace>> ListTracesOfRecountAsync(Guid tenantId, Guid countTaskId, CancellationToken ct); // sin rastreo
Task<IReadOnlyList<CountTrace>> ListTracesOfKeyAsync(
    Guid tenantId, StockKey key, IReadOnlyCollection<StockStatus> statuses, CancellationToken ct);               // sin rastreo

// IRfidCountRepository: reemplaza a ListCountersOfAdjustmentAsync y ListCountersOfTaskAsync, que sólo usa ApproveAdjustment
Task<IReadOnlyList<Guid>> ListCountersAsync(
    Guid tenantId, IReadOnlyCollection<Guid> adjustmentIds, IReadOnlyCollection<Guid> taskIds, CancellationToken ct);
```

- `CountVarianceInvolvement` sigue los cuatro puntos de «Quién no aprueba». La clave sale del sujeto de la novedad (sin ubicación o variante, el punto 4
  no aplica); el muelle, de `BlindCountOnHand.AtReceivingDockAsync`. `ApproveAdjustmentHandler` cambia sus tres consultas por una llamada y sigue
  comparando **antes** de abrir la transacción y de mirar la frescura.
- Las pruebas de aprobación que ya existen siguen verdes: `WhoeverCountedTheSameDifferenceCannotApproveIt`,
  `WhoeverCountedByRfidCannotApproveWhatTheSlotCountFound` y las de `CountVarianceAdjustmentTests`.

**7. Reportó y otro contó por RFID.** Cubre CA-2. En `IT/RfidCountApprovalTests.cs`:
- `WhoReportedTheSlotCannotApproveWhatRfidFound`: A declara `LocationMismatch` por `POST /incidents` en el slot con esa variante; B envía el conteo por
  RFID; A recibe 422 `wms.incident.self_resolution` y un tercero, 200.
- `AReportAlreadyResolvedStillCounts`: igual, con la novedad de A resuelta con `Accept` antes del conteo.
- `AReportOfAnotherSlotDoesNotCount`: A reportó otra ubicación y aprueba (200).

**8. Contó y otro recontó.** Cubre CA-3. El saldo cambia entre los dos conteos, y el rechazo lo dispara un aprobador.
- En `IT/Incidents/CountVarianceRecountApprovalTests.cs`: `TheFirstCounterCannotApproveTheRecount` (y un tercero sí);
  `NeitherOfTheFirstTwoCountersApprovesASecondRecount` (dos recuentos seguidos); `TheRecountOfAReusedCountAlsoExcludesTheFirstCounter` (el `Count` ya
  estaba abierto por otra novedad); `TheFirstCounterCanStillDoTheRecount` (lo reclama y lo cuenta: DA-45 no se amplió).
- En `IT/RfidCountApprovalTests.cs`: `WhoCountedByRfidCannotApproveTheRecountOfASlot`, la que sugiere la tarjeta (conteo por RFID en dos slots, `Count`
  por slot, cambio de saldo, rechazo, recuento de otra persona); `WhoCountedByRfidCannotApproveTheRecountByTask` (una sola clave: el ajuste por RFID
  queda viejo y otra persona cuenta la tarea); `WhoCountedCannotApproveARecountMadeByRfid` (tras el rechazo, otra persona vuelve a leer la
  estantería), con el primer conteo por tarea y por RFID, y también para quien sólo reutilizó aquel ajuste. En todas aprueba un tercero.

### Bloque 3: sonda, tope y documentación (CA-4 y CA-5)

**9. La sonda.** Cubre CA-4.
- Pruebas en `IT/WmsUserReferenceProbeTests.cs`: `WhoProposedApprovedOrRejectedAnAdjustmentIsRetained`, con tres personas y todo por la API: A propone
  dos ajustes, B aprueba uno y C rechaza el otro. Sin movimientos, la sonda retiene a las tres por su id de usuario, y a una cuarta con membresía y
  sin nada, no. `EachAdjustmentStampRetainsTheUserEvenWithoutAnyMovement` se conserva como el caso de las filas anteriores a G-5 y se renombra a
  `AnAdjustmentFromBeforeMembershipsRetainsItsUser`.
- Cambio: cada columna de `wms.adjustments` se compara con `ANY(membershipIds)` o con `userId`. Se corrigen los docs de la clase y de su prueba, que
  dicen que ahí se guarda el usuario.

**10. El tope.** Cubre CA-5.
- Pruebas: en `UT/QuantityColumnValidatorTests.cs`, una teoría por validador (`CountTaskLine`, `ShortTaskLine`, `ReportIncident`, `TakeTaskLine`, los
  dos de `PackTask`, `WrongItem`, `ConfirmTaskLine` y `ProposeAdjustment`, con la cantidad y lo capturado): `1000000000000` y
  `999999999999.9999999` fallan en su campo, y `999999999999.999999` pasa. En el ajuste, también los negativos. En
  `IT/Tasks/TaskCountRecordingApiTests.cs`, `ACountAtTheColumnLimitIsAValidationError`: 422 `validation.failed` con `QuantityCounted`.
- Cambio: `FitsQuantityColumn<T>()` para `decimal` y para `decimal?` (el nulo pasa), con
  `Math.Abs(decimal.Round(value, 6, MidpointRounding.AwayFromZero)) < 1_000_000_000_000m`. Reemplaza al tope de cada validador y conserva su mínimo
  (`GreaterThanOrEqualTo(0m)` o `GreaterThan(0m)`). Se borran las constantes que queden sin uso, también `PackRules.QuantityLimit`.
  `SubmitRfidCount` no se toca: ya rechaza el tope y lo está cambiando la 991.

**11. Documentación.** Se actualizan `README.md` y `.claude/rules/wms.md` como dice «Archivos». En la regla quedan tres cosas que no se ven en el código:
un DTO nuevo con saldos o diferencias pide `wms.stock.read` u oculta la cantidad (el visor es la excepción aprobada); el recuento se enlaza con `recount_task_id` y no con
`verification_task_id`; y la sonda mira los dos ids en los ajustes.

Para el cierre: crear la tarjeta `[frontend]` con la tabla de «Qué ve quien no tiene `wms.stock.read`» y comentar en la de Android que no lee esos
campos. Informar al owner el `Up`: una columna nulable y dos índices.

## Atajos prohibidos

- Anular sólo `expectedQty` y `quantityDelta`, y dejar las notas, el estado de la línea o los 422.
- Tocar el visor de la bodega (`LayoutQueries.cs`, los DTO `LayoutBin*`): su contrato está aprobado.
- Reescribir las notas guardadas, o quitarles los números con una expresión regular.
- Devolver 0 en vez de nulo: es un dato falso.
- Enlazar el recuento con `verification_task_id`, o recorrer `tasks.source_id` al aprobar.
- Mover el `SaveChangesAsync` o el `throw` de `RejectAndRecountAsync`, o tomar un candado nuevo ahí.
- Reestructurar `CountVarianceFreshness`, `CountTaskLine` o `TaskIncidentRecorder`: chocan con la 991.
- Cambiar el id de usuario por la membresía en la sonda sin conservar el primero, o probarla escribiendo las columnas a mano.
- Copiar el tope en cada validador en vez de usar la regla compartida.
- Darle `wms.stock.read` a un actor de prueba para que pase una prueba, salvo en `CountVarianceStaleApiTests`, donde está dicho.

## Lo que queda al criterio del implementador

- Los nombres de variables, los textos de los comentarios y cómo se reparten los ayudantes de prueba.
- Cómo se cambia el saldo en las pruebas de recuento: un `confirm` real, como en `CountVarianceStaleApiTests`, o un asiento, como en
  `RfidCountAdjustmentTests`.
- Si las consultas de `CountTrace` comparten una proyección privada.
- El orden de los pasos dentro de un bloque.
