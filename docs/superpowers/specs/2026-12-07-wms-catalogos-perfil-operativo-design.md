# WMS perfil operativo: catálogos con los textos, claves y orden de la maqueta

- Tarjeta: <https://trello.com/c/Y1tbITwQ> («[backend] WMS perfil operativo: catálogos con los textos, claves y orden de la maqueta»)
- Viene de: <https://trello.com/c/nnkDCVPo> (DA-1, aprobada por el owner el 2026-12-07)
- Rama: `feature/wms-catalogos-perfil-operativo`, desde `develop` (contrato actual: merge `062f2a97c`, que **no** está en `main`: no hay
  versiones guardadas en producción, sólo en bases locales)
- Fuente de los textos: `qep-frontend`, rama `develop`,
  `docs/superpowers/specs/2026-12-06-warehouse-studio-ui/maqueta/Asistente.dc.html` (constantes de las líneas 564-613; valores
  iniciales en `blank()`, líneas 645-651; restricciones fijas en `_hard()`, líneas 888-904; diagnóstico en `_diag()`, líneas 845-885)

## 1. Qué y por qué

### Copia literal del pedido

> TARJETA https://trello.com/c/Y1tbITwQ — «[backend] WMS perfil operativo: catálogos con los textos, claves y orden de la maqueta»
> Qué y por qué: el asistente de configuración pinta los catálogos tal como llegan en `GET …/operating-profile` (el frontend no puede
> escribir esos textos). Hoy no coinciden con la maqueta, que manda (owner, 2026-12-06): se escribieron sin verla (M-1). Viene de
> https://trello.com/c/nnkDCVPo (DA-1, aprobada por el owner el 2026-12-07).
> Estado: por construir. Contrato actual en develop (merge 062f2a97c). El frontend no espera esta tarjeta.
> Verificado en la tarjeta (`OperatingProfileCatalog.cs`, `OperatingProfileCatalogTexts.cs`): 7 objetivos, 4 grupos y 9 reglas, 3
> políticas de división, 4 métodos de identificación, 5 validaciones, 3 modalidades, asignación Fefo|Fifo, 2 fuentes.
> Contrato pedido (mismas rutas y forma, `catalogs`):
> - `ruleGroups` y `rules`: los 6 grupos y 16 reglas de la maqueta, con las notas de grupo y su orden. El grupo «Liberar un grupo
>   incompleto cuando» con clave `Release`: ahí pone la pantalla la espera máxima y el margen antes del corte.
> - `goals`: los 7 textos de la maqueta (GOALS), en su orden.
> - `splitPolicies`, `idMethods`, `checks`, `pickingModes`: textos y orden de la maqueta, la opción por defecto primero (el frontend toma
>   la primera como valor inicial).
> - `allocations`: la maqueta ofrece «FIFO | Sin regla» para productos sin vencimiento.
> - `factSources`: textos cortos, p. ej. «Historial de pedidos · 90 días».
> - Lo que no cambia: rutas, permisos, forma de `profile` y códigos de error.
> Ojo: el comentario del catálogo dice que las claves «se agregan, no se renombran» porque quedan guardadas en cada versión, y
> diagnóstico, simulación y reubicación pueden leerlas. Revisa quién lee cada clave antes de decidir.
> Decisiones pendientes del owner: ninguna. Recomendación para claves: conservar la clave cuando el significado es el mismo y cambiar
> sólo el texto; clave nueva para lo que no existe; lo que la maqueta no tiene se deja de ofrecer sin romper la lectura de versiones ya
> guardadas.
> Criterios de aceptación: los puntos del «Contrato pedido».

### Criterios de aceptación

1. `catalogs.ruleGroups` trae los 6 grupos de la maqueta, en su orden, con su nota (`note`, `null` si la maqueta no tiene); el de «Liberar
   un grupo incompleto cuando» tiene clave `Release`.
2. `catalogs.rules` trae las 16 reglas de la maqueta, en su orden, cada una con su grupo.
3. `catalogs.goals` trae los 7 objetivos de `GOALS`, con sus textos y en su orden.
4. `catalogs.splitPolicies`, `idMethods`, `checks` y `pickingModes` traen los textos de la maqueta, la opción por defecto primero y el
   resto en el orden de la maqueta.
5. `catalogs.allocations` trae «FIFO | Sin regla» (productos sin vencimiento), FIFO primero.
6. `catalogs.factSources` trae textos cortos.
7. No cambian rutas, permisos, la forma de `profile` ni los códigos de error. Una versión guardada con claves que ya no se ofrecen se sigue
   leyendo (200) y su perfil vuelve como un borrador válido con el catálogo vigente (§2.4).

Prototipo: `qep-frontend` (rama `develop`) `docs/superpowers/specs/2026-12-06-warehouse-studio-ui/maqueta/Asistente.dc.html`
Necesidad: <https://trello.com/c/hBOTq8Oo>

## 2. Diseño

### 2.1 Dónde vive cada pieza

Todo en el módulo `Wms`, sin capa ni patrón nuevo, sin migración y sin tocar `Infrastructure` ni `Api`.

| Pieza | Capa | Patrón |
| --- | --- | --- |
| Claves y orden de cada catálogo | Domain, `OperatingProfileCatalog` | constantes estáticas, como hoy |
| Textos, notas de grupo y textos cortos de regla | Application, `OperatingProfileCatalogTexts` | diccionarios `Build(...)`, como hoy |
| Forma de `catalogs` | Application, `OperatingProfileDtos.cs` | records posicionales BFF |
| Armado de `catalogs` | Application, `OperatingProfileComposer.Catalogs()` | como hoy |
| Lectura de un perfil guardado con el catálogo vigente | Application, `OperatingProfileMapper.ToDto` | normalización del mapper, como la que `ToSettings` ya hace al guardar |
| Restricciones que la maqueta hace fijas | Application, `WarehouseSimulator` y `DiagnosisRules` | se quita la condición `Rules.Contains(...)` |
| Objetivos medibles | Application, `SimulationRecommender.Recommend` | un caso más del `switch` |

### 2.2 Quién lee cada clave hoy (verificado en el código)

| Clave o lista | Quién la lee | Efecto |
| --- | --- | --- |
| `Rules`: `RespectEquipmentCapacity`, `RespectEquipmentRestrictions`, `OperatorsOnlyInTheirZones`, `OperatorsOnlyWithTheirEquipment`, `UrgentNeverWaitsForGroup`, `NoGroupPastCutoff` | `OperatingProfileResources` (constantes), `WarehouseSimulator` (`Applies`, `Break`, `Group`, `ReasonOrder`), `DiagnosisRules.Evaluate` (sólo `OperatorsOnlyInTheirZones`) | prenden restricciones del cálculo; las rotas viajan como `discardReasons` |
| `Rules`: `NoFragileUnderHeavy`, `NoFragileWithBulky`, `SpecialHandlingByQualifiedStaff` | `WarehouseSimulator.NotSimulated` | salen en `rulesNotSimulated` |
| `SplitPolicy`: `SplitAny`, `KeepUrgentWhole` | `WarehouseSimulator.RunState.CanSplit` (literales) | partir un pedido que no cabe |
| `Goals`: `MeetCutoffs`, `ShortenTravel`, `BalanceWorkload` | `SimulationRecommender.Recommend` (literales) | orden de la recomendación |
| `Goals` (lista entera) | `OperatingProfileChecks.GoalsProblem` | 422 `goals_incomplete` |
| `FactSources[0]`, `FactSources[1]` | `OperatingProfileFactsCalculator` (por índice) | `source` de cada dato |
| `Allocation`, `IdMethod`, `Checks` | sólo validador y mapper | ningún cálculo |
| Todas | `OperatingProfileValidator` (al guardar, diagnosticar y simular) | 422 `profile.…` |

- **Reubicación no lee ninguna clave de catálogo**: `RelocationSnapshotLoader` sólo usa `Overrides.ProductsByClass`. La IA tampoco:
  `IntelligenceBrief.Catalog()` es el catálogo de reubicación, no el del perfil.
- **El simulador y el diagnóstico de un borrador nunca ven una versión guardada**: los dos pasan por `OperatingProfileDraftValidator`, que
  rechaza una clave fuera del catálogo. La única lectura de un perfil guardado que mira reglas es el diagnóstico al activar
  (`ActivateOperatingProfileVersionHandler` → `OperatingProfileDiagnostician.EnsureActivatableAsync`) y la lectura `GET`.

### 2.3 Decisiones

- **D-1. Una clave no se renombra: se conserva si el significado es el mismo, se retira si no, y lo nuevo es clave nueva.** Retirar es
  dejar de ofrecerla en el catálogo; el `jsonb` de las versiones guardadas no se toca (sin migración) y la lectura la lleva al catálogo
  vigente (D-5). Ninguna clave retirada se vuelve a usar con otro significado: lo amarra una prueba (`RetiredKeysAreNoLongerOffered`).
- **D-2. La opción por defecto va primero** (`splitPolicies`, `idMethods`, `pickingModes`, `allocations`) y el resto conserva el orden de
  la maqueta. Defecto = el valor de `blank()` de la maqueta: `split: 'any'`, `idMethod: 'label'`, `out: 'fifo'`, y `modes: { single }`
  para un equipo nuevo. Sólo `splitPolicies` queda en otro orden que la maqueta (`any` es el último allá): la tarjeta pide la de defecto
  primero porque el frontend toma la primera como valor inicial. `checks` y `rules` son interruptores sin valor por defecto (`blank()` los
  deja todos apagados): van en el orden de la maqueta.
- **D-3. Cuatro restricciones pasan a ser fijas, sin interruptor**: capacidad del equipo, restricciones del equipo, operario sólo en sus
  zonas y operario sólo con sus tipos de equipo. La maqueta no las ofrece como regla y las trata como obligatorias siempre: `_hard()`
  agrega sin condición «Tareas sólo a operarios habilitados, en su turno y sus zonas» y la capacidad del equipo, y `_diag()` bloquea sin
  regla cuando nadie está habilitado en la zona de picking. Si sólo se retiraran del catálogo, ningún perfil nuevo las tendría y el
  simulador dejaría de aplicarlas sin aviso. Consecuencias, registradas como cambio de comportamiento:
  - `WarehouseSimulator` las aplica siempre en las corridas; la **línea base no** (es «la operación de hoy, sin aplicar reglas»).
  - Cuando se rompen, el motivo de descarte deja de ser una clave de regla y pasa a ser un código fijo, como los de M-12:
    `equipment_capacity`, `equipment_restrictions`, `operator_zones`, `operator_equipment`.
  - `DiagnosisRules` evalúa siempre la cobertura de zonas (`no_operator_for_zone`, `Blocking`, paso 6). Una versión guardada que antes se
    activaba sin la regla puede responder 422 `wms.operating_profile.has_blocking_findings` al activarla (la regla de `wms.md` ya avisa que
    una regla `Blocking` cambia qué se puede activar).
  - **Un perfil sin ningún operario que recoja no se activa si las ubicaciones de picking están dentro de una zona** (422
    `has_blocking_findings`, un `no_operator_for_zone` `Blocking` por zona). Es lo que hace la maqueta: `_diag()` (líneas 863-864) bloquea
    por turno, sin mirar ninguna regla, cuando `_pickers()` no encuentra a nadie que recoja en la zona de picking, y un perfil sin operarios
    da cero en cada turno. Si las ubicaciones de picking no tienen zona, sigue siendo el `Warning` de hoy (el backend no tiene una zona que
    nombrar). Verificado al retomar el plan (2026-12-07): D-3 se mantiene; lo que faltaba eran las pruebas de integración que activan un
    perfil sin operario en una bodega con zona (paso 10).
- **D-4. Dos reglas nuevas heredan el cálculo que ya existía**, porque el significado del cálculo es el de la regla nueva:
  - `NoMixCutoffs` («Pedidos de cortes de despacho distintos» no se combinan) es lo que el simulador ya hacía con `NoGroupPastCutoff`
    (`sameCutoff`: un grupo sólo junta pedidos del mismo corte). Cambia la clave que lee, no el cálculo.
  - `UrgentOrdersFirst` («Los urgentes van primero») toma el cálculo de `UrgentNeverWaitsForGroup` (un urgente sale solo, sin esperar a
    que se complete un grupo): es la única forma de adelantar un pedido que tiene el simulador.
  - `ReleaseOnMaxWait` («Se cumple el tiempo máximo de espera») ya se cumple siempre: M-10 limita cada grupo a la espera máxima con o sin
    regla, igual que la maqueta (`_simulate` usa `maxWait` siempre y `_hard()` lo agrega sin mirar `relWait`).
  - Las otras 13 reglas no las simula nadie: salen en `rulesNotSimulated` si están prendidas.
- **D-5. La lectura devuelve el perfil guardado llevado al catálogo vigente** (`OperatingProfileMapper.ToDto`): la pantalla precarga el
  borrador con lo que lee y lo devuelve tal cual, así que una clave retirada la dejaría con un 422 que no puede corregir (no hay
  interruptor para una regla que ya no se ofrece). Reglas: las vigentes, en orden de catálogo. Validaciones: las vigentes, en el orden
  guardado. Objetivos: los vigentes en el orden guardado, y después los que falten en el orden del catálogo (siempre una permutación de
  los 7). `allocation`, `splitPolicy` e `idMethod` retirados: la primera opción del catálogo (la de defecto, D-2). El `jsonb` guardado no
  cambia y el diagnóstico al activar sigue leyendo el perfil del dominio, no el DTO. El motivo se escribe en el comentario del DTO (regla
  BFF).
- **D-6. Los textos cortos de las reglas viajan en `rules[].summary`** (`null` si la maqueta no tiene): son la cuarta columna de `RULES`
  («texto corto para el perfil»), los que el paso 10 muestra en la lista de restricciones, y el frontend no puede escribirlos.
- **D-7. `KeepWholesaleWhole` se simula como `SplitAny`**: el simulador no conoce el tipo de pedido (`SimulationOrderFact` sólo trae id,
  liberación y urgencia). Queda escrito en el comentario de `CanSplit`.
- **D-8. `allocation` cambia de significado**: era «FEFO o FIFO»; ahora es la regla de los productos **sin** vencimiento (los que vencen
  salen siempre por FEFO: «viene del WMS y no se cambia aquí», nota de la maqueta). Sigue sin cambiar `PickAllocationStrategy`.

### 2.4 Tablas exactas (clave → texto → orden)

El orden de cada tabla es el orden de la lista en `OperatingProfileCatalog` y en la respuesta. Columna «Origen»: `conserva` (misma clave,
texto nuevo), `nueva`, o la clave de la maqueta de la que sale.

**`goals`** (7; el orden es el por defecto de `blank()`):

| # | Clave | Texto | Maqueta | Origen |
| --- | --- | --- | --- | --- |
| 1 | `MeetCutoffs` | Cumplir los horarios de despacho | `cut` | conserva |
| 2 | `ShortenPickingTime` | Reducir el tiempo total de picking | `time` | nueva |
| 3 | `ShortenTravel` | Reducir la distancia recorrida | `dist` | conserva |
| 4 | `MoreLinesPerHour` | Recoger más líneas por hora | `lph` | nueva |
| 5 | `BalanceWorkload` | Equilibrar la carga entre operarios | `bal` | conserva |
| 6 | `ShortenSortingTime` | Reducir el tiempo de clasificación | `sort` | nueva |
| 7 | `ReduceAisleCongestion` | Reducir la congestión en los pasillos | `cong` | nueva |

Se retiran: `UrgentFirst`, `PickAccuracy`, `CompleteOrders`, `UseEquipmentCapacity`.

**`ruleGroups`** (6; los grupos no se guardan en la versión, así que los cuatro viejos simplemente se reemplazan):

| # | Clave | Texto | Nota (`note`) | Maqueta |
| --- | --- | --- | --- | --- |
| 1 | `Combine` | Pedidos que no se combinan en un mismo grupo | Incluye transportadora y destino. | `combine` |
| 2 | `Carry` | Productos que no viajan juntos | Usa las marcas del paso 3. | `carry` |
| 3 | `Priority` | Pedidos con prioridad especial | `null` | `prio` |
| 4 | `Release` | Liberar un grupo incompleto cuando | `null` | `release` |
| 5 | `Lot` | Lote, vencimiento y manipulación | `null` | `lot` |
| 6 | `Replan` | Interrumpir o replanificar una tarea cuando | `null` | `replan` |

Se retiran: `Products`, `Equipment`, `Staff`, `Orders`.

**`rules`** (16):

| # | Clave | Grupo | Texto | Texto corto (`summary`) | Maqueta | Origen |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | `NoMixWholesale` | `Combine` | Mayorista con otros tipos de pedido | Mayorista no se mezcla con otros tipos | `noMixWholesale` | nueva |
| 2 | `NoMixCarriers` | `Combine` | Pedidos de transportadoras distintas | Un grupo, una transportadora | `noMixCarrier` | nueva |
| 3 | `NoMixCutoffs` | `Combine` | Pedidos de cortes de despacho distintos | Un grupo, un corte de despacho | `noMixCut` | nueva (cálculo de `NoGroupPastCutoff`, D-4) |
| 4 | `NoMixLocalAndOutOfTown` | `Combine` | Pedidos de fuera de la ciudad con pedidos locales | Locales y de fuera de la ciudad van aparte | `noMixDest` | nueva |
| 5 | `NoFragileWithBulky` | `Carry` | Frágiles con voluminosos | Frágiles y voluminosos nunca juntos | `noFragBulky` | conserva |
| 6 | `SpecialHandlingAlone` | `Carry` | Manipulación especial con otros productos | Manipulación especial viaja aparte | `specialAlone` | nueva |
| 7 | `UrgentOrdersFirst` | `Priority` | Los urgentes van primero | Urgentes primero | `urgentFirst` | nueva (cálculo de `UrgentNeverWaitsForGroup`, D-4) |
| 8 | `WholesaleAppointmentBeforeCutoff` | `Priority` | Mayorista con cita de entrega va antes de su corte | Mayorista con cita antes de su corte | `wholesaleAppt` | nueva |
| 9 | `ReleaseOnMaxWait` | `Release` | Se cumple el tiempo máximo de espera | `null` | `relWait` | nueva |
| 10 | `ReleaseNearCutoff` | `Release` | Falta poco para el corte de despacho | `null` | `relCut` | nueva |
| 11 | `ReleaseOnIdleOperator` | `Release` | Hay un operario libre y pedidos esperando | `null` | `relIdle` | nueva |
| 12 | `StrictFefo` | `Lot` | Respetar FEFO aunque alargue el recorrido | FEFO siempre, aunque alargue el recorrido | `fefoStrict` | nueva |
| 13 | `OneLotPerProductPerOrder` | `Lot` | No mezclar lotes de un producto en un mismo pedido | Un solo lote por producto en cada pedido | `noMixLot` | nueva |
| 14 | `ReplanOnUrgentOrder` | `Replan` | Entra un pedido urgente | `null` | `reUrgent` | nueva |
| 15 | `ReplanOnShortLocation` | `Replan` | Una ubicación no tiene las unidades esperadas | `null` | `reShort` | nueva |
| 16 | `ReplanOnCancelledOrder` | `Replan` | Se cancela un pedido del grupo | `null` | `reCancel` | nueva |

Se retiran: `NoFragileUnderHeavy`, `SpecialHandlingByQualifiedStaff`, `RespectEquipmentCapacity`, `RespectEquipmentRestrictions`,
`OperatorsOnlyInTheirZones`, `OperatorsOnlyWithTheirEquipment` (las cuatro, fijas por D-3), `UrgentNeverWaitsForGroup`,
`NoGroupPastCutoff`.

**`splitPolicies`** (3; la de defecto primero, D-2):

| # | Clave | Texto | Maqueta | Origen |
| --- | --- | --- | --- | --- |
| 1 | `SplitAny` | Se pueden dividir | `any` | conserva |
| 2 | `KeepAllWhole` | Ninguno se divide | `none` | conserva |
| 3 | `KeepWholesaleWhole` | Sólo mayorista no se divide | `wholesale` | nueva |

Se retira: `KeepUrgentWhole`.

**`idMethods`** (3):

| # | Clave | Texto | Maqueta | Origen |
| --- | --- | --- | --- | --- |
| 1 | `PrintedLabel` | Etiqueta del pedido | `label` | conserva |
| 2 | `ContainerBarcode` | Placa del contenedor | `lpn` | conserva (la placa se lee con lector de código de barras: `_diag()` lo exige para etiqueta o placa) |
| 3 | `NumberedPosition` | Posición numerada | `slot` | nueva |

Se retiran: `PositionColor`, `PutToLight`.

**`checks`** (4):

| # | Clave | Texto | Maqueta | Origen |
| --- | --- | --- | --- | --- |
| 1 | `ScanEachUnit` | Leer cada unidad al clasificar | `scan` | conserva |
| 2 | `CountUnits` | Confirmar las cantidades de cada pedido | `qty` | conserva |
| 3 | `CheckLotAndExpiry` | Revisar lote y vencimiento | `lot` | nueva |
| 4 | `OnlyCompleteOrders` | Pasar a empaque sólo pedidos completos | `full` | nueva |

Se retiran: `WeighOrder`, `PhotoOfOrder`, `SupervisorReview`.

**`pickingModes`** (3; las claves son `PickingMode` y no cambian; el orden del enum ya es el de la maqueta y `SingleOrder` es el defecto):

| # | Clave | Texto | Maqueta |
| --- | --- | --- | --- |
| 1 | `SingleOrder` | Pedido por pedido | `single` |
| 2 | `BatchSortAfter` | Agrupado, clasificando después | `batch` |
| 3 | `BatchSortOnCart` | Agrupado, clasificando en el equipo | `cart` |

**`allocations`** (2; productos sin vencimiento, D-8):

| # | Clave | Texto | Maqueta | Origen |
| --- | --- | --- | --- | --- |
| 1 | `Fifo` | FIFO: primero lo más antiguo | `fifo` | conserva |
| 2 | `NearestLocation` | Sin regla: la ubicación más cercana | `free` | nueva |

Se retira: `Fefo`.

**`factSources`** (2; claves y orden sin cambio, porque `OperatingProfileFactsCalculator` las lee por índice):

| # | Clave | Texto |
| --- | --- | --- |
| 1 | `OutboundOrders` | Historial de pedidos · 90 días |
| 2 | `PickTasks` | Tareas de picking · 90 días |

### 2.5 Contrato: qué cambia

Rutas, permisos, forma de `profile` (cuerpo y respuesta) y códigos de error **no cambian**. Cambios, todos registrados:

| # | Qué | Antes | Ahora |
| --- | --- | --- | --- |
| C-1 | Valores y textos de `catalogs.*` | §6 del spec 2026-12-07 del perfil | §2.4 de este spec |
| C-2 | `catalogs.ruleGroups[]` | `{ key, text }` | `{ key, text, note }` (`note: string \| null`) |
| C-3 | `catalogs.rules[]` | `{ key, text, group }` | `{ key, text, group, summary }` (`summary: string \| null`) |
| C-4 | Claves que acepta `profile` al guardar, diagnosticar y simular | las viejas | las de §2.4; una retirada es 422 `wms.operating_profile.invalid` en su campo (mismo código y ruta que hoy para una desconocida) |
| C-5 | `active.profile` de una versión con claves retiradas | tal cual se guardó | llevado al catálogo vigente (D-5) |
| C-6 | `runs[].discardReasons` del simulador | claves de regla (`RespectEquipmentCapacity`…) o códigos de M-12 | sólo códigos: `equipment_capacity`, `equipment_restrictions`, `operator_zones`, `operator_equipment` y los de M-12, en ese orden |
| C-7 | `rulesNotSimulated` | 3 reglas fijas si estaban prendidas | toda regla prendida salvo `UrgentOrdersFirst`, `NoMixCutoffs` y `ReleaseOnMaxWait`, en orden de catálogo |
| C-8 | Comportamiento del simulador y del diagnóstico | las 4 restricciones de D-3 sólo con su regla | siempre (D-3) |

El frontend aún no construye el asistente (`git grep` en `qep-frontend` `develop`: sin uso de `operating-profile`, `ruleGroups` ni
`discardReasons`), así que ningún cambio rompe una pantalla existente.

### 2.6 Fuera de alcance

- Las frases dinámicas del paso 10 que arma `_hard()` (tipos de ubicación, FEFO/FIFO, «Ningún pedido se divide», espera máxima): no son
  catálogos y la tarjeta no las pide.
- Las reglas del diagnóstico de la maqueta que el backend no tiene (lectores de código de barras, espera mayor que el margen del corte,
  turnos sin operario): no son catálogos.
- Simular las 13 reglas que nadie simula: salen en `rulesNotSimulated`, que es el contrato para eso.

### 2.7 Alternativas descartadas

- **Camino corto: cambiar sólo los textos y conservar todas las claves viejas** con el texto de la maqueta. No: varias no significan lo
  mismo (p. ej. `SpecialHandlingByQualifiedStaff` frente a «Manipulación especial con otros productos») y el simulador seguiría
  calculando el significado viejo bajo el texto nuevo.
- **Retirar las cuatro restricciones del catálogo sin hacerlas fijas.** No: ningún perfil nuevo las tendría y el simulador dejaría de
  respetar la capacidad y las habilitaciones sin decir nada.
- **Migración que reescriba las claves del `jsonb`.** No: una versión es una foto inmutable (`wms.md`), un `UPDATE` que pisa un valor
  guardado es borrar datos en un `Up`, y no hay mapeo uno a uno.
- **Devolver el perfil guardado tal cual y que el frontend filtre por el catálogo.** No: le pasa al cliente lógica que el backend ya tiene
  (regla BFF) y la pantalla quedaría con un 422 que no puede corregir.
- **Una bandera `default` en cada opción en vez de ponerla primero.** No: la tarjeta fija «la opción por defecto primero» y la forma de
  `catalogs` no debe crecer sin necesidad.
- **Seguir mandando las restricciones rotas como claves de regla** en `discardReasons`. No: la pantalla traduce las claves de regla con
  `catalogs.rules`, y estas ya no están ahí.

## 3. Código a imitar

| Pieza | Imitar |
| --- | --- |
| Listas de claves | `src/Modules/Wms/Modules.Wms.Domain/Warehousing/OperatingProfileCatalog.cs` (las listas actuales) |
| Diccionarios de textos, notas y textos cortos | `OperatingProfileCatalogTexts.Build(...)` en `src/Modules/Wms/Modules.Wms.Application/Warehousing/OperatingProfileCatalogTexts.cs` |
| `RuleGroupCatalogItemDto` y `summary` | `RuleCatalogItemDto` en `src/Modules/Wms/Modules.Wms.Application/Warehousing/OperatingProfileDtos.cs` |
| Normalización en `ToDto` | el filtro de `ToSettings` (`OperatingProfileCatalog.Rules.Select(rule => rule.Key).Where(rules.Contains)`) en `OperatingProfileMapper.cs` |
| Códigos fijos de descarte | `WarehouseSimulator.MaxOrdersPerGroup`/`SortingPositions` en `src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/WarehouseSimulator.cs` |
| Objetivo medible | los casos `"MeetCutoffs"`/`"ShortenTravel"` de `SimulationRecommender.Recommend` |
| Sembrar una versión vieja en integración | `WmsUserReferenceProbeTests` (`OperatingProfileVersion.Save` + `IOperatingProfileRepository.Add` + `SaveChangesAsync`), `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsUserReferenceProbeTests.cs:264-280` |
| Pruebas de catálogo | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/OperatingProfileCatalogTests.cs` |
| Pruebas del simulador | el `Floor` de `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/Intelligence/WarehouseSimulatorTests.cs` |
| Pruebas del recomendador | el helper `Run(...)` de `SimulationRecommenderTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: APIs BFF, el motivo de una forma discutible se escribe en el DTO; los enums y claves viajan
  por nombre; las colecciones de tamaño fijo viajan completas.
- `CLAUDE.md` § Reglas duras: TDD con RED antes que GREEN; no inventar; el `Up` de una migración nunca borra ni pisa datos (aquí no hay
  migración); conventional commits con `Session:` y `Co-Authored-By:`; comprobar la rama antes de commitear.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`/`Out-File` (mojibake en las
  tildes; este cambio está lleno de tildes y de «·»); revisar `git diff --cached` sin mojibake antes de commitear.
- `CLAUDE.md` § Ejecución de planes: por bloques, un implementador por bloque, cada tarea con su commit; el implementador no corre el
  gate.
- `.claude/rules/wms.md` (perfil operativo, línea 465 y siguientes): la versión es una foto inmutable en `jsonb`; quien lee el perfil
  guardado tolera lo que ya no existe; **«las claves quedan guardadas en cada versión, así que se agregan y no se renombran»** (este spec
  la precisa: se conserva o se retira, nunca se reusa; ver paso 9).
- `.claude/rules/wms.md` (diagnóstico y simulación, línea 495 y siguientes): el simulador es puro y determinista; una regla `Blocking`
  nueva cambia qué se puede activar; una validación nueva del perfil va en `OperatingProfileDraftValidator` o en lo que él llama.
- `C:\Users\andre\.claude\plugins\cache\qcode-dev-ai\qcode-dev-ai\0.23.0\docs\atajos.md`: ante dos caminos, el que respeta los patrones.

## 5. Archivos

Producción (`src/Modules/Wms/`):

| Archivo | Cambio |
| --- | --- |
| `Modules.Wms.Domain/Warehousing/OperatingProfileCatalog.cs` | Listas de §2.4. Comentario de la clase: D-1 (se conserva o se retira, nunca se renombra ni se reusa). Comentario de `Allocations`: D-8. |
| `Modules.Wms.Application/Warehousing/OperatingProfileCatalogTexts.cs` | Textos de §2.4; diccionarios nuevos `RuleGroupNotes` (2 entradas) y `RuleSummaries` (10 entradas). |
| `Modules.Wms.Application/Warehousing/OperatingProfileDtos.cs` | Record nuevo `RuleGroupCatalogItemDto(string Key, string Text, string? Note)`; `RuleCatalogItemDto` suma `string? Summary`; `OperatingProfileCatalogsDto.RuleGroups` pasa a `IReadOnlyList<RuleGroupCatalogItemDto>`; comentario de `OperatingProfileSettingsDto` con D-5. |
| `Modules.Wms.Application/Warehousing/OperatingProfileComposer.cs` | `Catalogs()` arma grupos con nota y reglas con texto corto. |
| `Modules.Wms.Application/Warehousing/OperatingProfileMapper.cs` | `ToDto` lleva el perfil al catálogo vigente (D-5); comentario de la clase. |
| `Modules.Wms.Application/Warehousing/Intelligence/OperatingProfileResources.cs` | Constantes de regla: `UrgentOrdersFirst`, `NoMixCutoffs` y `ReleaseOnMaxWait`; salen las seis viejas. |
| `Modules.Wms.Application/Warehousing/Intelligence/WarehouseSimulator.cs` | Códigos fijos nuevos, `ReasonOrder`, `Simulated` en vez de `NotSimulated`, restricciones siempre (menos en la base), `Group` con las claves nuevas, `CanSplit` con `KeepWholesaleWhole`. |
| `Modules.Wms.Application/Warehousing/Intelligence/SimulationRecommender.cs` | Cuatro objetivos medibles nuevos. |
| `Modules.Wms.Application/Warehousing/Intelligence/DiagnosisRules.cs` | Cobertura de zonas siempre (D-3). |
| `Modules.Wms.Application/Warehousing/Intelligence/IntelligenceDtos.cs` | Sólo comentarios de `DiscardReasons` y `RulesNotSimulated` (C-6, C-7). |

Sin cambio de código (verificado): `OperatingProfileValidator.cs`, `OperatingProfileChecks.cs`, `OperatingProfileDraftValidator.cs`,
`OperatingProfileFactsCalculator.cs`, `OperatingProfileSettings.cs`, todo `Infrastructure` y `Api`. Sin migración.

Pruebas (`tests/Modules/Wms/`):

| Archivo | Cambio |
| --- | --- |
| `Modules.Wms.UnitTests/Warehousing/OperatingProfileCatalogTests.cs` | Pruebas de §2.4 y de claves retiradas (paso 1). |
| `Modules.Wms.UnitTests/Warehousing/OperatingProfileMapperTests.cs` | Pruebas de D-5 y muestras con claves vigentes (paso 3). |
| `Modules.Wms.UnitTests/Warehousing/OperatingProfileValidatorTests.cs` | Claves vigentes; una retirada es error de campo (paso 4). |
| `Modules.Wms.UnitTests/Warehousing/OperatingProfileChecksTests.cs` | Objetivos vigentes (paso 4). |
| `Modules.Wms.UnitTests/Warehousing/Intelligence/WarehouseSimulatorTests.cs` | Restricciones fijas, códigos, claves nuevas, base sin restricciones (paso 5). |
| `Modules.Wms.UnitTests/Warehousing/Intelligence/SimulationRecommenderTests.cs` | Objetivos nuevos y códigos de descarte (paso 6). |
| `Modules.Wms.UnitTests/Warehousing/Intelligence/DiagnosisRulesTests.cs` | Cobertura de zonas sin regla (paso 7). |
| `Modules.Wms.UnitTests/Warehousing/Intelligence/ProfileSamples.cs` | `Allocation` `"Fifo"` (vigente); el resto ya es vigente. |
| `Modules.Wms.IntegrationTests/OperatingProfileTestSupport.cs` | Cuerpo válido con claves vigentes. |
| `Modules.Wms.IntegrationTests/OperatingProfileApiTests.cs` | La lectura sin versiones trae §2.4 entera (paso 8). |
| `Modules.Wms.IntegrationTests/OperatingProfileApiTests.Save.cs` | Claves vigentes y lectura de una versión vieja (paso 8). |
| `Modules.Wms.IntegrationTests/OperatingProfileDiagnosisApiTests.cs` | `ZoneRule` desaparece: la cobertura es fija (paso 8). |
| `Modules.Wms.IntegrationTests/OperatingProfileSimulationApiTests.cs` | `rulesNotSimulated` con claves vigentes (paso 8). |
| `Modules.Wms.IntegrationTests/OperatingProfileTestSupport.cs` | Helper `Picker(Guid memberId)`: un operario que recoge, sin turno, sin zonas (son todas) y sin tipos de equipo (paso 10). |
| `Modules.Wms.IntegrationTests/OperatingProfileApiTests.Save.cs` | `TheActiveVersionReturnsItsProfileAsSaved` usa `Picker(member)` en vez del objeto en línea (paso 10). |
| `Modules.Wms.IntegrationTests/OperatingProfileApiTests.Activate.cs` | `ActivatingCreatesOrChangesNoTask` y `ReactivatingTheActiveVersionSkipsTheDiagnosis` activan con un operario que recoge (paso 10). |
| `Modules.Wms.IntegrationTests/WmsLedgerSeeding.cs` | `LedgerSetup` suma `Guid MemberId` al final: la membresía que `ArrangeAsync` ya siembra (paso 10). |
| `Modules.Wms.IntegrationTests/RelocationTestSupport.cs` | `ActivateProfileAsync(QepApiFactory factory, Site site)` activa con `Picker(site.Setup.MemberId)` (paso 10). |
| `Modules.Wms.IntegrationTests/RelocationProposalApiTests.cs`, `RelocationProposalApiTests.Approve.cs`, `RelocationProposalApiTests.AiAssisted.cs`, `IntelligenceAiApiTests.cs`, `IntelligenceSummaryApiTests.cs` | Sólo la llamada: `ActivateProfileAsync(factory, site)` en vez de `(factory, site.Warehouse)` (17 llamadas; paso 10). |
| `Modules.Wms.IntegrationTests/OperatingProfileLayoutApiTests.cs` | Llegó de `develop` (merge `65982e006`) activando perfiles sin operario: con D-3 sus dos pruebas que activan usan `Picker(plan.Setup.MemberId)` (paso 10). |

Quedan como están, a propósito (son datos guardados, no pasan por el validador, y prueban que una versión vieja se lee):
`WmsDbContextMappingTests.cs`, `OperatingProfileVersionTests.cs`, `RelocationSnapshotLoaderTests.cs`, `IntelligenceAiWorld.cs`,
`WmsUserReferenceProbeTests.cs`.

Documentación:

| Archivo | Cambio |
| --- | --- |
| `.claude/rules/wms.md` | La frase «se agregan y no se renombran» (línea 479) pasa a: se conservan o se retiran, nunca se reusan, la lectura las lleva al catálogo vigente (`ToDto`) y las cuatro restricciones de D-3 son fijas. |
| `docs/superpowers/specs/2026-12-07-wms-perfil-operativo-design.md` | Bajo `## 6. Catálogos`, una línea: «Reemplazado por `2026-12-07-wms-catalogos-perfil-operativo-design.md` §2.4 (tarjeta Y1tbITwQ).» |
| `docs/superpowers/specs/2026-12-07-wms-diagnostico-simulacion-design.md` | Junto a `discardReasons` (línea 105) y la fila M-11, una línea que remite a C-6, C-7 y D-3 de este spec. |

`docs/estado.md` no se toca en la rama (se actualiza en `develop` al mergear).

## 6. Pasos

Tres bloques, un implementador por bloque, cada paso con su commit. RED antes que GREEN con evidencia literal; el RED de compilación se
prueba con la salida del build. Las integraciones se filtran por nombre mientras se itera.

### Bloque 1: catálogos, forma de `catalogs` y lectura (criterios 1 a 7)

**Paso 1. Claves, textos y orden de §2.4.**

Primero, en `OperatingProfileCatalogTests` (RED: fallan por valores; las que usan `RuleGroupNotes`/`RuleSummaries` fallan por
compilación):

- `GoalsAreTheSevenOfTheMockupInItsOrder`: `OperatingProfileCatalog.Goals` es exactamente `["MeetCutoffs", "ShortenPickingTime",
  "ShortenTravel", "MoreLinesPerHour", "BalanceWorkload", "ShortenSortingTime", "ReduceAisleCongestion"]` y cada texto es el de §2.4.
- `RuleGroupsAreTheSixOfTheMockupWithTheirNotes`: `RuleGroups` es `["Combine", "Carry", "Priority", "Release", "Lot", "Replan"]`;
  textos de §2.4; `RuleGroupNotes` tiene sólo `Combine` y `Carry` con sus notas.
- `RulesAreTheSixteenOfTheMockupInOrder`: `Rules` es la lista `(Key, Group)` de §2.4 en ese orden; textos de §2.4; `RuleSummaries` tiene
  exactamente las 10 reglas con texto corto y esos textos.
- `SplitPoliciesPutTheDefaultFirst`: `["SplitAny", "KeepAllWhole", "KeepWholesaleWhole"]` y textos.
- `IdMethodsPutTheLabelFirst`: `["PrintedLabel", "ContainerBarcode", "NumberedPosition"]` y textos.
- `ChecksFollowTheMockup`: `["ScanEachUnit", "CountUnits", "CheckLotAndExpiry", "OnlyCompleteOrders"]` y textos.
- `PickingModeTextsFollowTheMockup`: textos de `SingleOrder`, `BatchSortAfter`, `BatchSortOnCart` de §2.4.
- `AllocationsOfferFifoFirstThenNoRule`: `["Fifo", "NearestLocation"]` y textos.
- `FactSourcesKeepTheirKeysWithShortTexts`: `["OutboundOrders", "PickTasks"]` y los dos textos cortos.
- `RetiredKeysAreNoLongerOffered` (`[Theory]` o un solo `[Fact]` con una tabla): ninguna clave de las listas «Se retiran» de §2.4 está en
  su catálogo, **ni** en ningún otro catálogo del perfil (que no se reuse con otro significado).
- Ajustar `EveryRuleBelongsToAKnownGroup` (16 reglas, 6 grupos, cada grupo con al menos una regla) y `EveryCatalogKeyHasAText` (agrega:
  las claves de `RuleGroupNotes` ⊆ `RuleGroups`, las de `RuleSummaries` ⊆ claves de `Rules`, ningún texto vacío).
  `ThereAreExactlySevenGoalsWithUniqueKeys` queda.

GREEN: `OperatingProfileCatalog.cs` y `OperatingProfileCatalogTexts.cs` con §2.4 (D-1 y D-8 en los comentarios). Firmas nuevas:

```csharp
public static IReadOnlyDictionary<string, string> RuleGroupNotes { get; }  // OperatingProfileCatalogTexts
public static IReadOnlyDictionary<string, string> RuleSummaries { get; }   // OperatingProfileCatalogTexts
```

`src` sigue compilando (simulador, diagnóstico y recomendador leen literales o constantes de `OperatingProfileResources`), pero
algunas pruebas del simulador quedan rojas hasta el bloque 2: `ReasonOrder` sale de `OperatingProfileCatalog.Rules`, así que un motivo
viejo como `"RespectEquipmentCapacity"` deja de salir en `DiscardReasons`. Es esperado: el implementador del bloque 1 sólo corre
`OperatingProfileCatalogTests`, `OperatingProfileMapperTests`, `OperatingProfileValidatorTests` y `OperatingProfileChecksTests`.

**Paso 2. Notas de grupo y textos cortos en `catalogs` (C-2, C-3).**

Primero, en `OperatingProfileCatalogTests`, `TheCatalogsCarryGroupNotesAndRuleSummaries` (RED de compilación: no existe `Note` ni
`Summary`): con `OperatingProfileComposer.Catalogs()`, `RuleGroups[0]` es `("Combine", "Pedidos que no se combinan en un mismo grupo",
"Incluye transportadora y destino.")`, `RuleGroups[2].Note` es `null`, `Rules[0].Summary` es «Mayorista no se mezcla con otros tipos»,
`Rules[8]` (`ReleaseOnMaxWait`) tiene `Summary` `null` y `Group` `"Release"`.

GREEN:

```csharp
public sealed record RuleGroupCatalogItemDto(string Key, string Text, string? Note);
public sealed record RuleCatalogItemDto(string Key, string Text, string Group, string? Summary);
// OperatingProfileCatalogsDto(…, IReadOnlyList<RuleGroupCatalogItemDto> RuleGroups, …): mismo lugar en el record.
```

`Catalogs()` usa `OperatingProfileCatalogTexts.RuleGroupNotes.GetValueOrDefault(key)` y `RuleSummaries.GetValueOrDefault(key)` (un
diccionario de `string`: el defecto es `null`, que es lo que se quiere). El comentario de los dos records dice por qué la nota y el texto
corto viajan acá: la pantalla no puede escribirlos.

**Paso 3. La lectura lleva el perfil al catálogo vigente (D-5, C-5).**

Primero, en `OperatingProfileMapperTests` (RED por valores):

- `ToDtoDropsRetiredRulesAndChecks`: un `OperatingProfileSettings` con `Rules = ["NoFragileUnderHeavy", "NoFragileWithBulky",
  "RespectEquipmentCapacity"]` y `Sorting.Checks = ["WeighOrder", "CountUnits", "ScanEachUnit"]` da `Rules = ["NoFragileWithBulky"]` y
  `Checks = ["CountUnits", "ScanEachUnit"]` (orden guardado).
- `ToDtoCompletesOldGoalsWithTheCurrentOnes`: los 7 objetivos viejos en su orden (`MeetCutoffs, UrgentFirst, PickAccuracy, ShortenTravel,
  CompleteOrders, BalanceWorkload, UseEquipmentCapacity`) dan `["MeetCutoffs", "ShortenTravel", "BalanceWorkload", "ShortenPickingTime",
  "MoreLinesPerHour", "ShortenSortingTime", "ReduceAisleCongestion"]`, y `OperatingProfileChecks.GoalsProblem` de ese resultado es `null`.
- `ToDtoReplacesARetiredChoiceWithTheDefault`: `Allocation "Fefo"` → `"Fifo"`, `SplitPolicy "KeepUrgentWhole"` → `"SplitAny"`,
  `Sorting.IdMethod "PutToLight"` → `"PrintedLabel"`.
- `TheDtoMirrorsWhatWasSavedWithNestedValuesAndEmptyListsNeverNull` (existente) con claves vigentes: un perfil vigente vuelve idéntico
  (objetivos en el orden guardado, no en el del catálogo).
- `CutoffsAreSortedAndListsKeepTheirAgreedOrder` (existente): cambiar las claves por vigentes, mismo propósito.

GREEN, en `OperatingProfileMapper` (privados, `static`):

```csharp
private static List<string> Offered(IReadOnlyList<string> saved, IReadOnlyList<string> catalog);      // saved.Where(catalog.Contains), orden guardado
private static List<string> CompleteGoals(IReadOnlyList<string> saved);                               // vigentes en orden guardado sin repetir + faltantes en orden de catálogo
private static string OfferedOrDefault(string saved, IReadOnlyList<string> catalog);                  // catalog.Contains(saved) ? saved : catalog[0]
```

`ToDto` aplica: `Rules` → `[.. OperatingProfileCatalog.Rules.Select(rule => rule.Key).Where(settings.Rules.Contains)]` (orden de
catálogo, igual que `ToSettings`); `Sorting.Checks` → `Offered`; `Goals` → `CompleteGoals`; `Allocation`, `SplitPolicy`,
`Sorting.IdMethod` → `OfferedOrDefault`. `ToSettings` no cambia. Comentario en `OperatingProfileSettingsDto`: D-5 con su motivo.

**Paso 4. Validador y objetivos con las claves vigentes (C-4).**

Primero (RED por valores, porque hoy la clave vieja pasa):

- `OperatingProfileValidatorTests.ARetiredKeyIsAFieldErrorLikeAnUnknownOne`: un perfil válido con `Allocation "Fefo"`, `SplitPolicy
  "KeepUrgentWhole"`, `Sorting.IdMethod "PutToLight"`, `Sorting.Checks ["WeighOrder"]` y `Rules ["OperatorsOnlyInTheirZones"]` da errores en
  `profile.allocation`, `profile.splitPolicy`, `profile.sorting.idMethod`, `profile.sorting.checks[0]` y `profile.rules[0]`.
- `OperatingProfileChecksTests.TheOldGoalsAreIncomplete`: los 7 objetivos viejos dan un mensaje (no `null`) que nombra «Reducir el tiempo
  total de picking».
- Ajustar `AValidProfilePasses`, `AnUnknownAllocationSplitPolicyIdMethodCheckOrRuleIsAFieldError`, `TheSevenGoalsInAnyOrderAreComplete` y
  `GoalsMissingExtraUnknownOrRepeatedAreIncomplete` a las claves vigentes.

GREEN: ningún cambio de producción (el validador ya lee los catálogos); si alguna prueba pasa en RED, el RED es inválido y se revisa la
prueba. Revisión del bloque 1 al terminar.

### Bloque 2: simulador, recomendación y diagnóstico (D-3, D-4, D-7; C-6, C-7, C-8)

**Paso 5. Simulador.**

Primero, en `WarehouseSimulatorTests` (RED por valores, salvo los que nombran constantes nuevas, que son de compilación):

- `CapacityAlwaysSplitsTripsAndAnUnsplittableOrderDiscardsTheRun` (reemplaza `CapacitySplitsTripsAndAnUnsplittableOrderBreaksTheRule`):
  mismo escenario con `Rules = []`; parte igual y la corrida que no cabe tiene `DiscardReasons = ["equipment_capacity"]`.
- `KeepWholesaleWholeSplitsBecauseTheOrderTypeIsUnknown` (reemplaza `KeepUrgentWholeOnlySplitsWhatIsNotUrgent`): con `SplitPolicy
  "KeepWholesaleWhole"`, un pedido urgente que no cabe se parte igual que con `SplitAny` (mismos viajes, sin motivos).
- `KeepAllWholeNeverSplitsAnOrder`: con `KeepAllWhole`, el pedido que no cabe va entero y la corrida trae `["equipment_capacity"]`.
- `TheEquipmentAlwaysRespectsItsRestrictions` (reemplaza `…WhenTheRuleIsOn`): `Rules = []`; motivo `["equipment_restrictions"]`.
- `AZoneWithoutQualifiedOperatorDiscardsTheRun` (reemplaza `AZoneWithoutQualifiedOperatorBreaksTheRuleAndDiscardsTheRun`): `Rules = []`;
  motivo `["operator_zones"]`.
- `AnOperatorOnlyTakesTheEquipmentTypesTheyKnow`: `Rules = []`; motivo `["operator_equipment"]`.
- `UrgentOrdersGoAlone`: `Rules = ["UrgentOrdersFirst"]`, mismo resultado que hoy.
- `GroupsNeverMixCutoffsWhenTheRuleIsOn`: `Rules = ["NoMixCutoffs"]`, mismo resultado que hoy.
- `TheBaselineNeverAppliesTheConstraints`: un perfil con un operario habilitado sólo en una zona que no cubre las líneas y un equipo con
  peso máximo menor que un pedido: `Baseline(...)` tiene `RulesBroken = 0` y `DiscardReasons = []`.
- `TheBaselineIsOneOrderPerTripByPath`: quitar `Rules = [...]` viejo (la base las ignora igual).
- `RulesNotSimulatedAreTheActiveOnesButTheSimulated`: con `Rules` = las 16 en orden, `RulesNotSimulated` da las 13 restantes en orden de
  catálogo (sin `UrgentOrdersFirst`, `NoMixCutoffs`, `ReleaseOnMaxWait`); con `Rules = []`, vacío.
- `ReasonsComeInTheFixedOrder`: `OrderReasons(["no_sorting_zone", "operator_zones", "equipment_capacity", "operator_zones"])` da
  `["equipment_capacity", "operator_zones", "no_sorting_zone"]`.
- Revisar las demás pruebas del archivo: las que usaban equipos con peso o volumen máximo o operarios con zonas sin prender la regla
  ahora ven la restricción; se ajusta el escenario (no la afirmación) para que sigan probando lo suyo.

GREEN, en `WarehouseSimulator`:

```csharp
public const string EquipmentCapacity = "equipment_capacity";
public const string EquipmentRestrictions = "equipment_restrictions";
public const string OperatorZones = "operator_zones";
public const string OperatorEquipment = "operator_equipment";

private static readonly string[] ReasonOrder =
[
    EquipmentCapacity, EquipmentRestrictions, OperatorZones, OperatorEquipment,
    MaxOrdersPerGroup, SortingPositions, EquipmentCompartments, NoSortingZone, NoEquipmentForMode,
];

// Las reglas del catálogo que el cálculo aplica (D-4); las demás prendidas salen en RulesNotSimulated.
private static readonly string[] Simulated =
[
    OperatingProfileResources.UrgentOrdersFirst,
    OperatingProfileResources.NoMixCutoffs,
    OperatingProfileResources.ReleaseOnMaxWait,
];

public static IReadOnlyList<string> RulesNotSimulated(OperatingProfileSettings profile) =>
    [.. OperatingProfileCatalog.Rules.Select(rule => rule.Key).Where(key => profile.Rules.Contains(key) && !Simulated.Contains(key))];
```

- `RunState` recibe `bool enforceConstraints` en el constructor: `Run` pasa `true`, `Baseline` pasa `false`. `Simulate(setup, day,
  groupSize, route, enforceConstraints)`. Con `true`: `ChooseEquipment` siempre filtra por restricciones (sin `Applies`),
  `SplitByCapacity` siempre parte por capacidad si el equipo tiene máximo, `ChoosePicker` siempre exige zonas y tipo de equipo. Con
  `false`: ninguna de las tres (todos los operarios hábiles, el primer equipo, sin partir), que es lo que hoy hace `Rules = []`.
- `Break(string reason)` recibe los códigos nuevos. `Applies(string rule)` queda sólo si algo más lo usa; si no, se borra.
- `Group`: `urgentAlone` lee `OperatingProfileResources.UrgentOrdersFirst`; `sameCutoff` lee `OperatingProfileResources.NoMixCutoffs`.
- `CanSplit`: `SplitPolicy is "SplitAny" or "KeepWholesaleWhole"`, con el comentario de D-7. Sin rama para `KeepUrgentWhole` (el
  validador no la deja llegar).
- `Baseline` conserva `Profile = setup.Profile with { Rules = [] }` (la base no aplica `UrgentOrdersFirst` ni `NoMixCutoffs`, como hoy
  no aplica sus equivalentes) y además pasa `enforceConstraints: false`.
- `OperatingProfileResources`: constantes `UrgentOrdersFirst`, `NoMixCutoffs`, `ReleaseOnMaxWait`; borrar las seis viejas; comentario
  «claves de `OperatingProfileCatalog.Rules` que el cálculo mira».
- Comentarios de `DiscardReasons` y `RulesNotSimulated` en `IntelligenceDtos.cs`: C-6 y C-7.

**Paso 6. Recomendación con los objetivos de la maqueta.**

Primero, en `SimulationRecommenderTests` (RED por valores):

- Extender el helper: `Run(int groupSize, decimal distance = 100, decimal picking = 50, decimal? compliance = 90, decimal[]? loads =
  null, decimal sorting = 0, decimal linesPerHour = 40, int trips = 1)`; `trips` va en cada `OperatorLoadDto`.
- `EveryMockupGoalIsMeasurable` (`[Theory]`): con `A = Run(2, picking: 60, sorting: 0, linesPerHour: 30, trips: 5)`,
  `B = Run(4, picking: 40, sorting: 30, linesPerHour: 50, trips: 3)`, `C = Run(8, picking: 45, sorting: 5, linesPerHour: 40, trips: 4)`:
  `ShortenPickingTime` → 8 (minutos totales 60/70/50), `MoreLinesPerHour` → 4, `ShortenSortingTime` → 2, `ReduceAisleCongestion` → 4.
- `TheFirstMeasurableGoalDecides`: cambiar `"UrgentFirst"`/`"PickAccuracy"` por una clave que no exista (`"Unknown"`): sigue probando que
  un objetivo sin cálculo no decide.
- `Discarded(...)` y `ADiscardedDayDiscardsTheWholeRun`: motivos `"equipment_capacity"`, `"operator_zones"`.

GREEN, en `Recommend`:

```csharp
"ShortenPickingTime" => ordered.ThenBy(run => run.PickingMinutes + run.SortingMinutes),
"MoreLinesPerHour" => ordered.ThenBy(run => -(run.LinesPerHour ?? 0m)),
"ShortenSortingTime" => ordered.ThenBy(run => run.SortingMinutes),
"ReduceAisleCongestion" => ordered.ThenBy(run => run.OperatorLoad.Sum(item => item.Trips)),
```

Métricas de la maqueta (`_simulate`, `metric`): `time = pickH + sortH`, `lph`, `sort = sortH`, `cong = trips`.

**Paso 7. Diagnóstico: la cobertura de zonas es fija.**

Primero, en `DiagnosisRulesTests` (RED por valores):

- `AZoneWithoutAnEnabledPickerBlocksStepSix` (reemplaza `…WhenTheRuleIsOn`): el mismo escenario con `Rules = []` da `no_operator_for_zone`
  `Blocking`, paso 6, con `zoneLocationId` y `zoneCode`.
- `NobodyPickingInUnzonedLocationsIsOnlyAWarning` (reemplaza `NobodyPickingWithoutTheRuleIsOnlyAWarning`): ubicaciones de picking sin
  zona arriba y ningún operario que recoge → un solo `no_operator_for_zone` `Warning` con `zoneLocationId` y `zoneCode` `null`.
- `NobodyPickingWithZonedLocationsBlocksEachZone`: ningún operario que recoge y ubicaciones en dos zonas → dos `Blocking`, uno por zona, y
  ningún `Warning`.
- `EnablingTheOuterZoneCoversTheZonesInside` y `ACompleteAndCoherentProfileHasNoFindings`: quitar `"OperatorsOnlyInTheirZones"` del
  escenario base; mismo resultado.

GREEN, en `DiagnosisRules.Evaluate`: calcular `uncovered` siempre; si hay, un `Blocking` por zona (como hoy); si no, y
`pickLocations.Count > 0 && pickers.Count == 0`, el `Warning` de hoy. Revisión del bloque 2 al terminar.

### Bloque 3: integración y documentación

**Paso 8. Integración.**

Primero (RED por valores; correr filtrado por nombre):

- `OperatingProfileApiTests.AWarehouseWithoutVersionsReadsNullActiveEmptyVersionsAndTheCatalogs`: las claves de cada lista de `catalogs`
  son exactamente las de §2.4 **en orden**; `ruleGroups[0].note` y `ruleGroups[3].key == "Release"` con `note` nulo; `rules[0].summary`;
  `splitPolicies[0].key == "SplitAny"`; `allocations` `["Fifo", "NearestLocation"]`.
- `OperatingProfileApiTests.Save.TheActiveVersionReturnsItsProfileAsSaved`: `UnsortedRules = ["NoMixCutoffs", "NoMixWholesale"]` vuelve
  `["NoMixWholesale", "NoMixCutoffs"]`; `allocation "NearestLocation"`, `splitPolicy "KeepWholesaleWhole"`; `TwoChecks = ["CountUnits",
  "ScanEachUnit"]` sin cambio.
- `OperatingProfileApiTests.Save.AVersionSavedWithRetiredKeysReadsWithTheCurrentCatalog` (nueva): sembrar, como
  `WmsUserReferenceProbeTests`, una versión activa con `Allocation "Fefo"`, `SplitPolicy "KeepUrgentWhole"`, `Rules
  ["NoFragileUnderHeavy", "NoFragileWithBulky"]`, `Sorting` con `IdMethod "PutToLight"` y `Checks ["WeighOrder"]`, y los 7 objetivos
  viejos; el `GET` responde 200 con `active.profile` según D-5 (`["NoFragileWithBulky"]`, `"Fifo"`, `"SplitAny"`, `"PrintedLabel"`,
  `[]`, los 7 objetivos de `ToDtoCompletesOldGoalsWithTheCurrentOnes`); y guardar ese `active.profile` tal cual responde 201 (el
  borrador que precarga la pantalla es válido; guardar crea una versión, así que es 201, no 200 como decía este paso).
- `MissingOrExtraGoalsAre422GoalsIncomplete`: `[.. seven, "MeetCutoffs"]` sigue sirviendo; agregar el caso de los 7 viejos → 422
  `goals_incomplete`.
- `OperatingProfileDiagnosisApiTests`: quitar `ZoneRule`; las pruebas que la usaban pasan igual sin regla (la cobertura es fija).
- `OperatingProfileSimulationApiTests.EveryRunHasZeroRulesBrokenOrIsDiscardedWithItsReasons`: el borrador prende `NoFragileWithBulky`
  (no simulada) y `rulesNotSimulated` es `["NoFragileWithBulky"]`; cualquier `discardReasons` sólo trae códigos de C-6.
- `OperatingProfileTestSupport`: `allocation "Fifo"`, `rules ["NoFragileWithBulky"]`, `idMethod "PrintedLabel"`, `checks
  ["ScanEachUnit"]`, `goals = OperatingProfileCatalog.Goals`.

GREEN: ningún cambio de producción nuevo; si una prueba queda roja, la causa está en los bloques 1 o 2.

**Paso 9. Documentación.** Los tres cambios de la tabla «Documentación» de §5, en un commit `docs:`. Sin `docs/estado.md`.

**Paso 10. Las pruebas que activan un perfil lo hacen con un operario que recoge (D-3).**

Agregado al retomar el plan: con D-3, activar `ValidProfile()` (sin operarios) en una bodega cuyos bins están dentro de la zona `A` da
422 `has_blocking_findings` (`no_operator_for_zone` `Blocking`). Afecta a toda prueba que activa en una bodega sembrada con
`WmsLedgerSeeding.ArrangeAsync` (crea la zona `A` y el bin `A-01-02`), `RelocationTestSupport.ArrangeSiteAsync` (zona `A`, pasillos y
bins de picking) o `ArrangeBatchAsync` de `OperatingProfileApiTests.Activate.cs` (zona `A` y el bin `A-01`). Las demás pruebas que
activan (`OperatingProfileApiTests*` con `CreateWarehouseAsync` y sin bins) no tienen ubicaciones de picking y no cambian. Inventario
verificado con `grep` de `activate: true`, `ActivateAsync(`, `ActivateRequest(` y `ActivateProfileAsync` en `tests/Modules/Wms`, y de
`operating-profile` en el resto de `tests/` (sin usos fuera de WMS).

RED (ya observado por el implementador del bloque 3; se captura literal, filtrado por nombre, antes de tocar nada):

- `OperatingProfileApiTests.ActivatingCreatesOrChangesNoTask` y `OperatingProfileApiTests.ReactivatingTheActiveVersionSkipsTheDiagnosis`:
  422 `has_blocking_findings` en el guardado con `activate: true`.
- `IntelligenceSummaryApiTests.MetricsMatchTheSeededWarehouse`: 422 en `ActivateProfileAsync`.

GREEN (sólo pruebas; ningún cambio de producción):

```csharp
// OperatingProfileTestSupport
/// <summary>Un operario que recoge, sin turno, sin zonas elegidas (son todas) y sin tipos de equipo: el mínimo para que activar no
/// bloquee por <c>no_operator_for_zone</c> (D-3).</summary>
public static object Picker(Guid memberId) =>
    new { memberId, picks = true, shiftId = (Guid?)null, zoneLocationIds = Array.Empty<Guid>(), equipmentTypeIds = Array.Empty<Guid>() };

// WmsLedgerSeeding: LedgerSetup(…, Guid VariantId, Guid MemberId); ArrangeAsync guarda lo que devuelve SeedCallerMembershipAsync.

// RelocationTestSupport
public static async Task ActivateProfileAsync(QepApiFactory factory, Site site)
{
    using var intelligence = OperatingProfileTestSupport.CreateIntelligence(factory);
    await OperatingProfileTestSupport.SaveAsync(
        intelligence,
        site.Warehouse,
        OperatingProfileTestSupport.ValidProfile(profile => profile["operators"] = new[] { OperatingProfileTestSupport.Picker(site.Setup.MemberId) }),
        activate: true);
}
```

- Las 17 llamadas a `ActivateProfileAsync(factory, site.Warehouse)` pasan a `ActivateProfileAsync(factory, site)` (tabla de §5).
- `ActivatingCreatesOrChangesNoTask`: los dos `SaveAsync` llevan `ValidProfile(profile => profile["operators"] = new[] { Picker(s.MemberId) })`
  (la versión 2 también se activa). Sus afirmaciones no cambian.
- `ReactivatingTheActiveVersionSkipsTheDiagnosis`: `var member = await SeedCallerMembershipAsync(factory);` y cada `BatchProfile(zone, cart)`
  se guarda con `profile["operators"] = new[] { Picker(member) }` asignado sobre el diccionario que devuelve (no cambia la firma de
  `BatchProfile`: un parámetro opcional `Guid?` antes de `params Guid[]` tomaría el `cart`). El `Blocking` sigue siendo
  `["no_equipment_for_mode"]`. El `Warning` pasa de `["locations_off_route", "no_operator_for_zone"]` a `["locations_off_route"]`: con
  D-3 ese aviso ya no puede salir en una bodega con zona (sin operario es `Blocking` y la versión 1 ni se activaría), así que la
  afirmación cambia porque cambió el escenario, no para que pase. El comentario «la lista viaja entera» se conserva: la lista sigue
  trayendo el `Warning` de `locations_off_route`.
- `TheActiveVersionReturnsItsProfileAsSaved`: el operario en línea pasa a `Picker(member)`.

Mientras se itera: las tres pruebas del RED filtradas por nombre. Al cerrar el bloque, una vez cada clase, en fila (no dos corridas de
integración a la vez): `OperatingProfileApiTests`, `IntelligenceSummaryApiTests`, `IntelligenceAiApiTests` y `RelocationProposalApiTests`
(sus tres archivos parciales). El gate en `-DryRun` sólo filtra `OperatingProfile*`; quien cierra la rama corre aparte las clases de
`Relocation*` e `Intelligence*` si el gate no las incluye. Commit `test:`.

Cobertura de criterios: 1 → pasos 1, 2, 8; 2 → pasos 1, 2, 8; 3 → pasos 1, 8; 4 → pasos 1, 8; 5 → pasos 1, 8; 6 → pasos 1, 8; 7 →
pasos 3, 4, 8 (y 5 a 7 para que ningún cálculo pierda una restricción; 10 para que las pruebas que activan respeten D-3).

### Desviaciones aceptadas (registradas al retomar el plan, 2026-12-07)

Las reportó el implementador del bloque 3; se aceptan y van al comentario de cierre de la tarjeta:

1. **RED del paso 4 restaurando por un momento el catálogo anterior.** El paso 1 ya había cambiado el catálogo, así que las pruebas del
   validador pasaban de entrada; el RED se demostró volviendo un momento al catálogo viejo. Válido: prueba que la prueba distingue.
2. **`OperatorsOnlyInTheirZones` se conservó como constante hasta el paso 7**, para que `src` compilara entre bloques. Se borra en el
   paso 7 (verificado: ya no está en `src`).
3. **La versión vieja del paso 8 se siembra con objetivos vigentes** (el dominio no deja nacer otra cosa) y los objetivos viejos se
   escriben con un `UPDATE` del `jsonb` **sólo en la prueba** (no es una migración). Guardar el perfil leído responde 201, no 200: el
   paso 8 quedó corregido.
4. **`TheActiveVersionReturnsItsProfileAsSaved` suma un operario que recoge**: la prueba activa en una bodega con zona y, por D-3, sin
   operario sería 422. Cambió el escenario, no la afirmación.
5. **El equipo de la simulación de integración se crea sin restricciones**: con D-3 las restricciones del equipo se aplican siempre, y
   el escenario de esa prueba no las necesita. Cambió el escenario, no la afirmación.
6. **`OperatingProfileApiTests.ReactivatingTheActiveVersionSkipsTheDiagnosis` cambia su `Warning`** (paso 10, con su motivo).

Fuera de la rama: `OperatingProfileFactsReaderTests.TheReaderReadsTheMigratedSchema` salió roja por precisión de fechas (`…6034137`
frente a `…6034130`: Postgres guarda microsegundos y .NET compara ticks). La rama no toca el lector de datos ni `Infrastructure`;
quien cierra la rama lo demuestra corriéndola aparte sobre `develop`, y si falla allá va a una tarjeta propia. El implementador no la toca.

## 7. Atajos prohibidos

- Cambiar sólo los textos y dejar las claves viejas con el significado nuevo (§2.7).
- Una migración o un `UPDATE` que reescriba el `jsonb` de las versiones guardadas.
- Dejar las cuatro restricciones de D-3 detrás de una clave que ya no se ofrece, o borrarlas del simulador.
- Escribir los textos, notas o textos cortos fuera de `OperatingProfileCatalogTexts` (en el composer, el DTO o una prueba de producción).
- Literales de clave regados por el simulador o el recomendador cuando ya hay constante (`OperatingProfileResources`): una clave del
  catálogo que el cálculo mira va ahí.
- Normalizar la lectura en el handler o en el composer: va en `OperatingProfileMapper.ToDto`, que es quien arma `profile`.
- Reusar una clave retirada con otro significado (en cualquier catálogo del perfil).
- Ajustar una afirmación existente del simulador o del diagnóstico para que pase en vez de ajustar el escenario.
- Editar los `.cs` con `Set-Content`/`Out-File`.
- Tocar `docs/estado.md` en la rama.

## 8. Lo que queda al criterio del implementador

- Si las pruebas de catálogo van como `[Fact]` con aserciones de lista o como `[Theory]` con `TheoryData`.
- El nombre exacto de los helpers privados de `OperatingProfileMapper` (las firmas de §6 son la referencia).
- Cómo se reparte el parámetro `enforceConstraints` dentro de `RunState` (campo o propiedad), siempre que la base no aplique ninguna
  restricción y las corridas apliquen las cuatro.
- Cómo se ajustan los escenarios de las pruebas existentes del simulador que ahora ven la capacidad o las zonas (bajar el peso de una
  línea, darle todas las zonas a un operario), sin cambiar lo que cada prueba afirma.
- La redacción de los comentarios de código, en español con tuteo.
