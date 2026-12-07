# WMS: lo que el paso 9 del asistente necesita del backend (simulación, diagnóstico y estrategia elegida)

Fecha: 2026-12-07. Tarjeta `[backend]` <https://trello.com/c/a7jqcrJW>. Rama `feature/wms-profile-simulation-contract`, desde
`develop` `faab38d25`. Habilita la tarjeta `[frontend]` <https://trello.com/c/PvJOvNzc> (spec del frontend: `qep-frontend`, rama
`feature/wms-profile-simulation`, commit `f8e973e0`, `docs/superpowers/specs/2026-12-07-wms-operating-profile-simulation-design.md`
§1.3). Extiende el spec `2026-12-07-wms-diagnostico-simulacion-design.md` (rebanada 6), cuyas decisiones M-1 a M-23 y DV-1 a DV-10
siguen vigentes salvo donde este spec dice otra cosa (DV-11 a DV-16, §2.9). La tarjeta no trae líneas «Atajo aprobado por el owner»:
no hay atajos permitidos.

## 1. Qué y por qué

El paso 9 de la maqueta del asistente compara estrategias de picking con pedidos reales y deja elegir una para activar el perfil. El
contrato de hoy no trae la estrategia elegida ni su compuerta, ni las filas de la tabla de resultados (grupos, km, h, hora pico, uso
de clasificación), ni el número de pedidos de cada conjunto, ni el grupo de cada hallazgo, ni la versión del motor y la huella de
parámetros. Nada de eso se calcula en el navegador: lo da el backend.

Prototipo: https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT (mesa «Asistente de configuración», paso 9)
Necesidad: https://trello.com/c/hBOTq8Oo

### 1.1 Pedido (copia literal de la descripción de la tarjeta)

> **Qué y por qué.** El owner pidió construir la maqueta completa del paso 9 del asistente del perfil operativo («no tomar atajos
> priorizar robustez», 2026-12-07). El contrato actual no trae: la estrategia elegida y la compuerta de activación, filas de la tabla
> de resultados, el número de pedidos de cada conjunto, el grupo de cada hallazgo, la versión del motor y la huella de parámetros.
> Ninguna cifra se calcula en el navegador. Viene de https://trello.com/c/PvJOvNzc. Necesidad: https://trello.com/c/hBOTq8Oo.
> Maqueta: `qep-frontend/docs/superpowers/specs/2026-12-06-warehouse-studio-ui/maqueta/Asistente.dc.html`, líneas 333-429 y 798-1047.
>
> **Estado: por construir.** Spec frontend (qep-frontend, rama `feature/wms-profile-simulation`, commit `f8e973e0`, sin push):
> `docs/superpowers/specs/2026-12-07-wms-operating-profile-simulation-design.md` §1.3.
>
> **Verificado en el código (develop `faab38d25`):**
> - `Warehousing/OperatingProfileDtos.cs`: `OperatingProfileSettingsRequest` sin estrategia; `OperatingProfileCatalogsDto` sin
>   catálogos de simulación ni de grupos; versión y activo sin huella ni versión del motor.
> - `Intelligence/IntelligenceDtos.cs`: `DiagnosisFindingDto` sin grupo; `SimulationRunDto` sólo trae m, min, líneas/h, cortes,
>   `operatorLoad`, `discarded`, `discardReasons`.
> - `Intelligence/SimulateOperatingProfile.cs`: exige 1 a 5 `groupSizes` en lote; no revisa la cancelación dentro del cálculo.
> - `Intelligence/WarehouseSimulator.cs`: los viajes ya traen `StartedAt`/`FinishedAt`; grupos, tamaño promedio y uso de clasificación
>   existen adentro y no salen.
> - `Intelligence/SimulationRecommender.cs`: no mira recursos en la hora pico.
> - `Intelligence/IWarehouseIntelligenceReader.cs`: `CountOrdersAsync` y `FindPeakDayAsync` existen, sin ruta que cuente cada conjunto.
>
> **Contrato** (propuesto). Base `/api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/operating-profile`. Todo con
> `wms.intelligence.read`; guardar y activar siguen con `wms.intelligence.manage`.
>
> B-1. `GET …/simulation-datasets` → `{ datasets: [{ key, text, ordersPerDay, days }] }`. En orden: `Yesterday` «Ayer»,
> `PeakDayOfMonth` «Día pico del mes», `Last7DaysAverage` «Promedio de los últimos 7 días». `ordersPerDay` (1 decimal) = pedidos del
> conjunto por día con pedidos. Sin pedidos: `0` y `days: 0`, nunca 422.
>
> B-2. En `catalogs` de `GET …/operating-profile`, cada uno `{ key, text }[]` en este orden:
> - `simulationModes`: `BatchSortAfter` «Clasificando después», `BatchSortOnCart` «Clasificando en el equipo».
> - `simulationGroupings`: `Proximity` «Cercanía de las ubicaciones», `Cutoff` «Corte de despacho», `SharedProducts` «Productos
>   compartidos».
> - `simulationRoutes`: `SShape` «En S por los pasillos», `Shortest` «Ruta más corta».
> - `simulationAssignments`: `ByZone` «Por zona asignada», `Balanced` «Carga equilibrada».
> - `diagnosisGroups`: `MissingInformation` «Información incompleta», `Inconsistency` «Inconsistencias», `InsufficientCapacity`
>   «Capacidad insuficiente», `DataToValidate` «Datos por validar», `UnusableStrategy` «Estrategias que no se pueden usar».
>
> B-3. `POST …/diagnosis`: cada hallazgo suma `group` (clave de `diagnosisGroups`). La respuesta suma `summary: { blocking, warnings }`
> (`warnings` = no `Blocking`), `steps: [{ step, issues }]` (`Blocking` + `Warning` por paso, sólo con `issues > 0`) y
> `usableModes: string[]` (modos de lote que permite algún equipo activo que participa, con `Quantity > 0`; `BatchSortOnCart` además
> `Compartments > 1`). Acepta `profile.strategy` y lo ignora.
>
> B-4. `POST …/simulations`:
> - `groupSizes` acepta 0 a 5 en lote; con 0, `runs: []` y `recommendedGroupSize: null`.
> - Suma `engineVersion` (string), `profileFingerprint` (string, p. ej. `PRM-DD4657`, huella del perfil sin `strategy`) y
>   `ordersPerDay`.
> - `baseline` y cada corrida suman: `groups` (por día; `null` en línea base); `averageGroupSize` (`null` en línea base o
>   descartada); `limitedBy: { code, equipmentName } | null` con `code` en `max_wait | sorting_capacity | equipment_weight |
>   equipment_volume | equipment_compartments`; `distanceKm`, `pickingHours`, `sortingHours` (1 decimal, `null` si descartada);
>   `peakOperators: { needed, available, exceeded } | null` y `peakEquipment` igual; `sortingPositionsUsedPct: { value, exceeded } |
>   null` y `sortingRateUsedPct` igual (`null` si no se clasifica después); `exceedsPeakResources: boolean`.
> - La recomendada prefiere `exceedsPeakResources: false`; si no hay, cualquiera no descartada.
> - Respetar el `CancellationToken` entre días y corridas.
> - Medir una simulación en el tope (5 000 pedidos / 50 000 líneas) y confirmar si 120 s le alcanzan a la pantalla.
>
> B-5. Estrategia elegida:
> - `strategy: { mode, grouping, route, assignment, groupSize, fingerprint } | null` en el cuerpo de guardar, diagnosticar y simular, y
>   en `active.profile`. Opcional; ausente = `null`.
> - Validación al guardar: 422 `wms.operating_profile.invalid` con rutas `strategy.*`. `SingleOrder` lleva `groupSize: 1`; los demás,
>   1 a 100.
> - Al activar (`POST …/versions` con `activate: true` y `…/versions/{n}/activate`), tras la compuerta del diagnóstico: 422
>   `wms.operating_profile.strategy_required` sin estrategia; 422 `wms.operating_profile.strategy_stale` si `strategy.fingerprint` no
>   coincide con la huella del perfil sin estrategia. Ninguno escribe.
> - Activo y versión suman `fingerprint` y `engineVersion` (la del motor se guarda con la versión). Migración si la forma persistida
>   lo pide.
>
> Lo que no cambia: rutas y campos actuales; todo lo nuevo se agrega.
>
> **Requisitos** (decisiones técnicas con recomendación; tómalas sin consultar):
> 1. Hora pico = hora local del día con más viajes simultáneos. `needed` = máximo ocupados a la vez en esa hora. `available` de
>    operarios = los que recogen y cuyo turno la cubre (sin turnos, todos); de equipos = suma de `Quantity` de los que sirven a la
>    modalidad. En línea base (a pie), `peakEquipment: null`.
> 2. Promedio de 7 días: cifras de hora pico del peor día; las demás, promedio.
> 3. `limitedBy` con varias causas: la que más acorta los grupos.
> 4. La línea base nunca es la sugerida.
> 5. Huella: `PRM-` + 6 hex en mayúscula del SHA-256 del JSON canónico del perfil sin `strategy`. `engineVersion` = constante del
>    simulador que sube al cambiar el modelo.
> 6. Versiones guardadas sin estrategia: al reactivar responden `strategy_required`.
> 7. Bodega sin historial: no puede activar el perfil hasta tener un día con pedidos (así lo dice la maqueta); no frena la operación
>    del WMS.
>
> **Decisiones pendientes del owner:** ninguna.

### 1.2 Criterios de aceptación

Base de las rutas: `/api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/operating-profile`.

1. **(B-1)** `GET …/simulation-datasets` responde 200 `{ datasets }` con los tres conjuntos en el orden `Yesterday`,
   `PeakDayOfMonth`, `Last7DaysAverage`, sus textos de la tarjeta, `days` = días locales del conjunto con al menos un pedido y
   `ordersPerDay` = pedidos del conjunto ÷ `days`, a 1 decimal. Un conjunto sin pedidos va con `ordersPerDay: 0` y `days: 0`; nunca
   422. Pide `wms.intelligence.read`; bodega ajena o inexistente: 403. No escribe.
2. **(B-2)** `catalogs` de `GET …/operating-profile` (y de guardar y activar, que componen la misma lectura) suma `simulationModes`,
   `simulationGroupings`, `simulationRoutes`, `simulationAssignments` y `diagnosisGroups`, cada uno `{ key, text }[]` con las claves,
   los textos y el orden de la tarjeta.
3. **(B-3)** Cada hallazgo del diagnóstico trae `group`, una clave de `diagnosisGroups`; también los de la extensión `findings` del 422
   `has_blocking_findings`.
4. **(B-3)** El diagnóstico suma `summary: { blocking, warnings }` (`warnings` = hallazgos no `Blocking`, `Info` incluido),
   `steps: [{ step, issues }]` (por paso, `Blocking` + `Warning`, sólo pasos con `issues > 0`, de menor a mayor) y `usableModes` (en el
   orden de `simulationModes`: `BatchSortAfter` si algún equipo activo del perfil con `Quantity > 0` lo permite; `BatchSortOnCart` si
   alguno así lo permite y tiene `Compartments > 1`).
5. **(B-3)** El diagnóstico acepta `profile.strategy` y no cambia nada por ella: el mismo perfil con o sin estrategia responde lo
   mismo.
6. **(B-4)** En los modos de lote `groupSizes` admite de 0 a 5 valores; con 0 la respuesta es 200 con `runs: []` y
   `recommendedGroupSize: null` (la línea base sí viaja). Con 6 o con `null`: 422 `validation.failed` en `groupSizes`.
7. **(B-4)** La simulación suma `engineVersion` (la constante del motor), `profileFingerprint` (la huella del perfil del cuerpo, sin
   `strategy`) y `ordersPerDay` (pedidos simulados ÷ días simulados, 1 decimal).
8. **(B-4)** `baseline` y cada corrida suman `groups`, `averageGroupSize`, `limitedBy`, `distanceKm`, `pickingHours`, `sortingHours`,
   `peakOperators`, `peakEquipment`, `sortingPositionsUsedPct`, `sortingRateUsedPct` y `exceedsPeakResources`, con los nulos de la
   tarjeta: en la línea base `groups`, `averageGroupSize`, `limitedBy` y `peakEquipment` son `null`; en una corrida descartada todo
   lo nuevo es `null` y `exceedsPeakResources` es `false`; los dos `sorting*UsedPct` son `null` salvo en `BatchSortAfter`.
9. **(B-4, requisito 3)** `limitedBy` es la causa que más pedidos le quita a los grupos frente al tamaño pedido (§2.5); `null` si ningún
   grupo quedó corto por una de las cinco causas. `equipmentName` sólo en las tres causas de equipo.
10. **(B-4, requisito 1)** La hora pico es la hora local del día con más viajes simultáneos; `needed` es el máximo de viajes a la vez
    en esa hora (de operarios: todos; de equipos: los que llevan equipo), `available` es el de §2.6 y `exceeded` = `needed >
    available`. `exceedsPeakResources` es verdadero si algún uso de la hora pico se pasa.
11. **(B-4, requisito 2)** Con `Last7DaysAverage`, `peakOperators`, `peakEquipment` y `sortingRateUsedPct` salen del peor día (§2.6);
    lo demás, del promedio de los días con pedidos (M-21).
12. **(B-4, requisito 4)** La recomendada sale de las no descartadas con `exceedsPeakResources: false`; si no hay ninguna, de las no
    descartadas; la línea base nunca.
13. **(B-4)** La simulación mira el `CancellationToken` antes de cada día de cada corrida (también de la línea base): cancelada, corta
    con `OperationCanceledException` sin terminar el cálculo.
14. **(B-4)** Se mide una simulación en el tope (5 000 pedidos y 50 000 líneas) en el motor puro y de punta a punta, y el comentario
    de cierre dice el tiempo y si 120 s alcanzan.
15. **(B-5)** `strategy: { mode, grouping, route, assignment, groupSize, fingerprint } | null` viaja en el cuerpo de guardar,
    diagnosticar y simular, y en `active.profile`; ausente es `null`. Se valida igual en los tres cuerpos: 422
    `wms.operating_profile.invalid` con rutas `profile.strategy.mode`, `….grouping`, `….route`, `….assignment`, `….groupSize`,
    `….fingerprint`. `SingleOrder` exige `groupSize: 1`; los demás modos, de 1 a 100; `fingerprint` tiene la forma `PRM-` + 6 hex en
    mayúscula.
16. **(B-5)** Activar (guardar con `activate: true` y `…/versions/{n}/activate`) corre, después de la compuerta del diagnóstico,
    la de la estrategia: sin estrategia, 422 `wms.operating_profile.strategy_required`; con una cuya huella no es la del perfil
    guardado, 422 `wms.operating_profile.strategy_stale`. Ninguno escribe versión, sello ni auditoría. Guardar sin activar acepta una
    estrategia vieja. Reactivar la versión que ya está activa no corre ninguna de las dos compuertas.
17. **(B-5, requisito 6)** Una versión guardada sin estrategia (incluidas las anteriores a este cambio) responde `strategy_required`
    al reactivarla.
18. **(B-5, requisito 5)** La huella es `PRM-` + los 6 primeros hex en mayúscula del SHA-256 del JSON canónico (§2.3) del perfil sin
    `strategy`; la versión del motor es `SimulationAssumptions.EngineVersion`. Cada versión guardada desde este cambio guarda las dos;
    `active` y cada fila de `versions` suman `fingerprint` y `engineVersion` (`null` en las guardadas antes).
19. **(B-5)** La migración sólo agrega columnas nulables y un `CHECK` que las filas existentes cumplen: su `Up` no borra ni pisa datos.
20. **(Requisito 7)** Una bodega sin pedidos no consigue una huella simulada (la simulación responde `no_history`), así que no puede
    activar; el resto del WMS no cambia.
21. Nada de lo actual cambia de ruta ni de nombre; todo lo nuevo se agrega. Las desviaciones de comportamiento están en §2.9.

## 2. Diseño

Todo va en el módulo `Wms`, con las capas que ya usa el perfil operativo: claves en `Modules.Wms.Domain/Warehousing/`, cálculo puro
y casos de uso en `Modules.Wms.Application/Warehousing/` y `…/Intelligence/`, SQL por nombre de columna en
`Modules.Wms.Infrastructure/Persistence/`, rutas en `Modules.Wms.Api/OperatingProfileEndpoints.cs` y el registro del handler nuevo en
`src/Bootstrapper/QepServiceCollectionExtensions.cs`. No hay módulo nuevo, ni referencia nueva entre módulos, ni prueba de
arquitectura modificada.

### 2.1 Catálogos (B-2)

- **Domain**, `OperatingProfileCatalog` suma las claves en su orden canónico: `SimulationModes` (`BatchSortAfter`,
  `BatchSortOnCart`: los modos de lote de `PickingMode`, escritos con `nameof`), `SimulationGroupings`, `SimulationRoutes` y
  `SimulationAssignments` (`Enum.GetNames` de `SimulationGrouping`, `SimulationRoute` y `SimulationAssignment`, cuyo orden ya es el de
  la tarjeta), `SimulationDatasets` (`Enum.GetNames<SimulationDataset>()`) y `DiagnosisGroups`
  (`MissingInformation`, `Inconsistency`, `InsufficientCapacity`, `DataToValidate`, `UnusableStrategy`).
- **Application**, `OperatingProfileCatalogTexts` suma `SimulationModes`, `SimulationGroupings`, `SimulationRoutes`,
  `SimulationAssignments`, `SimulationDatasets` y `DiagnosisGroups` con los textos literales de la tarjeta (los de los conjuntos los usa
  B-1). `OperatingProfileCatalogsDto` suma las cinco listas de B-2 al final y `OperatingProfileComposer.Catalogs()` las arma con
  `Items(...)`, como las demás. `SimulationModes` tiene texto propio («Clasificando después») distinto del de `PickingModes`
  («Agrupado, clasificando después»): son dos catálogos y la tarjeta da los dos.

### 2.2 Estrategia elegida en el perfil (B-5)

- **Domain**, `OperatingProfileSettings.cs`: `public sealed record OperatingProfileStrategy(string Mode, string Grouping, string Route,
  string Assignment, int GroupSize, string Fingerprint);` y `OperatingProfileSettings` suma el parámetro posicional final
  `OperatingProfileStrategy? Strategy`. Viaja dentro del `jsonb` `profile`: es parte de la foto inmutable de la versión y una fila
  vieja sin la propiedad se lee con `Strategy = null` (System.Text.Json da el valor por defecto al parámetro ausente; el lector ya
  tolera propiedades de más). No pide migración ni sube `SchemaVersion`: el cambio es aditivo y nulable, como agregar una clave de
  catálogo (`OperatingProfileCatalogTexts`, «cambiar un texto o agregar una clave no pide migración»).
- **Application**, `OperatingProfileDtos.cs`: `OperatingProfileStrategyRequest(string? Mode, string? Grouping, string? Route, string?
  Assignment, int? GroupSize, string? Fingerprint)` y `OperatingProfileSettingsRequest` suma `OperatingProfileStrategyRequest?
  Strategy` al final; `OperatingProfileStrategyDto(string Mode, string Grouping, string Route, string Assignment, int GroupSize, string
  Fingerprint)` y `OperatingProfileSettingsDto` suma `OperatingProfileStrategyDto? Strategy` al final. `OperatingProfileMapper` la lleva
  tal cual en los dos sentidos (sin estrategia, `null`).
- **Validación**, `OperatingProfileValidator.ValidateStrategy` (llamado desde el `Custom` de `Profile` si `profile.Strategy` no es
  `null`): `mode` ∈ `Enum.GetNames<PickingMode>()`, `grouping` ∈ `SimulationGrouping`, `route` ∈ `SimulationRoute`, `assignment` ∈
  `SimulationAssignment` (por nombre exacto, ordinal, como `SimulateOperatingProfileValidator.CheckName`); `groupSize` obligatorio, `1`
  con `SingleOrder` («Pedido por pedido lleva grupos de 1.») y `1`–`100` con los modos de lote; `fingerprint` obligatorio y con la
  forma `^PRM-[0-9A-F]{6}$` («La huella no tiene la forma de una huella de QEP.»). Rutas `profile.strategy.<campo>`. Como el validador
  es el de `OperatingProfileDraftValidator`, diagnosticar y simular validan la estrategia igual que guardar (DV-2 de la rebanada 6) y
  después no la miran (criterio 5).

### 2.3 Huella del perfil y versión del motor (requisito 5)

- **Application**, `OperatingProfileFingerprint` (nuevo, `public static`, en `Warehousing/`): `public static string Of(OperatingProfileSettings
  settings)` serializa `settings with { Strategy = null }` con unas opciones propias y fijas (`JsonSerializerDefaults.Web`,
  `DefaultIgnoreCondition = WhenWritingNull`, sin sangría, y un `JsonConverter<decimal>` que escribe el decimal sin ceros de escala a la
  derecha para que `5` y `5.0` den lo mismo), calcula `SHA256.HashData` de los bytes UTF-8 y devuelve `"PRM-" +
  Convert.ToHexString(hash)[..6]`. Una segunda sobrecarga, `public static string Of(OperatingProfileSettingsRequest validRequest)`,
  normaliza con `OperatingProfileMapper.ToSettings` (interno) y llama la primera: el mapper no es visible para las pruebas de
  integración. Es pública y sin estado, como `OperatingProfileComposer.Catalogs()`, porque esas pruebas la usan para armar estrategias
  válidas (§2.10). Siempre se calcula sobre el perfil **ya normalizado** (cortes ascendentes, reglas y tipos en el orden del catálogo):
  la huella no depende del orden en que la pantalla mande una lista que el mapper ordena. Equipos y operarios conservan el orden recibido (el mapper no los ordena): cambiar su orden es otro perfil.
- **Versión del motor**: `SimulationAssumptions.EngineVersion = "1.0.0"` (la primera que sale en el contrato; la cuenta del modelo cambia
  en este mismo spec, §2.5, y nunca se publicó antes una versión). Una prueba dorada (`TheEngineVersionPinsTheModel`, §6) fija las
  cifras de un escenario chico junto a la versión: cambiar el modelo la rompe y su mensaje dice que se suba la constante.
- **Versión guardada**: `OperatingProfileVersion` suma `string? ProfileFingerprint` y `string? EngineVersion`, sin setter público, y
  `Save(...)` los recibe (después de `profile`) y valida su forma (`ArgumentException` si la huella no es `PRM-` + 6 hex o la versión del
  motor está vacía o pasa de 16): son defectos de quien llama. Se guardan en columnas y no se recalculan al leer: así el `fingerprint`
  de una versión no cambia si mañana cambia la forma canónica, y la compuerta de activar una versión guardada compara contra lo que se
  calculó al guardarla. Las versiones de antes quedan con las dos en `null`.

### 2.4 Compuerta de la estrategia (B-5, requisitos 6 y 7)

- Una sola compuerta para los dos caminos que activan, como la del diagnóstico: `OperatingProfileDiagnostician.EnsureActivatableAsync`
  pasa a `EnsureActivatableAsync(Guid tenantId, Warehouse warehouse, OperatingProfileSettings profile, string? profileFingerprint,
  CancellationToken ct)`. Primero el diagnóstico (422 `has_blocking_findings`, como hoy) y después la estrategia:
  `profile.Strategy is null` → `WmsDomainException(WmsErrorCodes.OperatingProfileStrategyRequired, "Elige una estrategia en la
  simulación antes de activar el perfil.")`; `profileFingerprint is null` o distinto (ordinal) de `profile.Strategy.Fingerprint` →
  `WmsDomainException(WmsErrorCodes.OperatingProfileStrategyStale, "La estrategia elegida es de otra versión del perfil: vuelve a
  simular y elígela de nuevo.")`. Sin mapa `errors`: el frontend las tiene en `CODES` con campo `null`.
- `SaveOperatingProfileVersionHandler`: después de validar el borrador calcula `var fingerprint = OperatingProfileFingerprint.Of(settings)`,
  si activa llama la compuerta con esa huella (antes de la transacción, como hoy) y guarda con `OperatingProfileVersion.Save(..., settings,
  fingerprint, SimulationAssumptions.EngineVersion, member, now)`.
- `ActivateOperatingProfileVersionHandler`: llama la compuerta con `version.Profile` y `version.ProfileFingerprint`, en el mismo punto de
  hoy (bajo el candado, antes del `Supersede`). La que ya está activa sigue sin diagnosticar ni mirar la estrategia.
- `WmsErrorCodes` suma `OperatingProfileStrategyRequired = "wms.operating_profile.strategy_required"` y `OperatingProfileStrategyStale =
  "wms.operating_profile.strategy_stale"`, junto a `OperatingProfileHasBlockingFindings`; las dos salen 422 por el mapeo central de
  `WmsDomainException`.
- **Requisito 7** se cumple por el flujo, sin una compuerta aparte: la estrategia necesita la `profileFingerprint` de una simulación y
  una bodega sin pedidos recibe `no_history`. La compuerta no vuelve a simular ni mira el historial (§2.8).

### 2.5 Grupos, tamaño promedio y `limitedBy` (B-4, requisito 3)

Hoy `WarehouseSimulator.Group` arma grupos de hasta `groupSize` y después **descarta** la corrida si `groupSize` pasa los pedidos por
grupo o las posiciones de la clasificación, o los compartimientos del equipo. La tarjeta pide que esos límites **acorten** los grupos
y lo digan (`limitedBy`), como la maqueta (`_cap`, línea 776): con descarte, `sorting_capacity` y `equipment_compartments` nunca
podrían salir en una corrida no descartada. Por eso el modelo cambia (DV-11) y `EngineVersion` lo marca:

- **Equipo tope de la corrida**: el primero de los candidatos de M-23 (utilizables con el modo, sin tope de peso primero, luego mayor
  peso, código, id), o ninguno.
- **Tope fijo del grupo** (`cap`), calculado una vez por corrida en los modos de lote, empezando en `groupSize`:
  - `BatchSortAfter` con `sorting`: `sortCap = max(1, min(MaxOrdersPerGroup, Positions / max(1, SimultaneousGroups)))` (división
    entera); si `sortCap < cap`, `cap = sortCap` con causa `sorting_capacity`. `MaxOrdersPerGroup` es por grupo (así se llama y se
    valida, 1–100, desde la rebanada 5); la maqueta lo trata como «pedidos a la vez» y lo mete antes de dividir: aquí manda el campo
    del contrato.
  - `BatchSortOnCart` con equipo tope con `Compartments`: si `Compartments < cap`, `cap = max(1, Compartments)` con causa
    `equipment_compartments`.
- **Formación** (`Group`, M-10): la semilla y, si cabe más de uno y no es un urgente solo, los candidatos de la ventana en el orden de
  `Closest`. Cada candidato se agrega si el grupo no llegó a `cap` y, con equipo tope con `MaxWeightKg`/`MaxVolumeL`, si el grupo con
  él no pasa el peso (`Σ quantity × weightKg`) ni el volumen (`Σ quantity × volumeM3 × 1000`) del equipo tope; si no cabe, se salta y
  se cuenta como saltado por peso (o por volumen si el peso sí cabía). La semilla entra siempre: si sola no cabe, la parte
  `SplitByCapacity` como hoy.
- **Causa de un grupo corto** (`faltan = groupSize − pedidos > 0`, salvo el urgente que va solo por regla, que no cuenta): si llegó a
  `cap` y `cap < groupSize`, la causa del tope fijo; si no, la de más pedidos saltados entre `equipment_weight` y `equipment_volume`
  (empate: peso); si no se saltó ninguno, `max_wait` (la ventana de espera, o el día, se acabó sin pedidos compatibles).
- **Por corrida**: `faltantes[causa] = Σ faltan` de sus grupos; `limitedBy` = la causa con más faltantes (empate: el orden
  `max_wait`, `sorting_capacity`, `equipment_weight`, `equipment_volume`, `equipment_compartments`), `equipmentName` = `Name` del equipo
  tope en las tres de equipo y `null` en las otras; `null` si no hay faltantes. Con varios días, se suman los faltantes de todos.
- **Descartes que se quedan**: `no_sorting_zone`, `no_equipment_for_mode`, las cuatro restricciones fijas y `equipment_compartments`
  cuando el equipo **elegido** para un viaje (por restricciones, M-23) tiene menos compartimientos que los pedidos de ese viaje (hoy
  compara contra `groupSize`; pasa a los pedidos del viaje). **Dejan de emitirse** `max_orders_per_group` y `sorting_positions`: el
  tope los vuelve imposibles. Las constantes y `ReasonOrder` se quedan (el frontend ya tiene sus textos).
- `groups` = grupos formados del día (antes de partir por zona o por capacidad); `averageGroupSize` = pedidos ÷ grupos. Con varios días,
  `groups` es el promedio por día y `averageGroupSize` el total de pedidos ÷ el total de grupos, los dos a 1 decimal.

### 2.6 Hora pico y usos (B-4, requisitos 1 y 2)

El simulador reparte los viajes entre los operarios del perfil y los pone en cola cuando todos están ocupados, así que los viajes a la
vez nunca pasan de los operarios que hay. Para que `needed` pueda pasar de `available`, la hora pico se mide con la **demanda**: cada
viaje ocupa `[ReadyAt, ReadyAt + ocupado)`, donde `ReadyAt` es cuando su grupo queda listo y `ocupado` son sus minutos de picking (más
la clasificación si es en el equipo), es decir, el viaje como si nadie esperara.

- `SimulationTrip` suma `DateTimeOffset ReadyAt`, `decimal BusyMinutes`, `decimal PickingMinutes` e `int Units` (Σ `ceil(quantity)`).
- **`SimulationPeakHour`** (nuevo, `internal static`, puro): `public static SimulationPeak? Find(DateOnly day, IReadOnlyList<SimulationTrip>
  trips, TimeZoneInfo zone)` recorre las horas locales del día (`ToUtc(day, h:00)` a `ToUtc(day, h+1:00)`, la 23 hasta las 00:00 del día
  siguiente; un día con cambio de hora tiene sus horas reales) y, en cada una, el máximo de intervalos que se solapan en algún instante
  de la hora (barrido sobre los inicios dentro de la hora más el inicio de la hora). La hora pico es la de mayor máximo; empate, la más
  temprana; sin viajes, `null`. Devuelve `SimulationPeak(DateTimeOffset Start, DateTimeOffset End, int Trips, int EquipmentTrips, int
  SortingUnits)`: `Trips` es el máximo de todos los viajes, `EquipmentTrips` el de los que llevan equipo y `SortingUnits` las unidades
  de los viajes cuyo picking termina (`ReadyAt + PickingMinutes`) dentro de la hora.
- **Disponibles** (en `WarehouseSimulator`, con el `SimulationSetup`): operarios = los pickers reales (sin el anónimo de un perfil sin
  operarios) cuyo turno cubre la hora entera: sin `ShiftId`, o con un `ShiftId` que ya no está en el horario (se tolera un id borrado,
  regla del perfil), cuentan siempre; si no, cuentan si alguna ocurrencia de su turno que empieza el día o el anterior
  (`ShiftScheduleCalculator.OccurrencesOn`) cumple `Start ≤ hora.Start` y `End ≥ hora.End`. Equipos = Σ `Quantity` de los equipos
  utilizables del perfil (`OperatingProfileResources.UsableEquipment`) que tienen el modo de la corrida. `SimulationSetup` suma
  `IReadOnlyList<WarehouseShift> Shifts` (los del horario de la bodega, vacío sin horario) y `SimulationOperator` suma `Guid? ShiftId`.
- **Por día** (`DayRun` suma `int Groups`, `int GroupedOrders`, `IReadOnlyDictionary<string, int> Shortfalls` y `PeakUse? Peak`):
  `peakOperators = (Trips, disponibles, Trips > disponibles)`; `peakEquipment = (EquipmentTrips, Σ Quantity, …)`, `null` en la línea
  base; `sortingRateUsedPct` sólo en `BatchSortAfter`: `SortingUnits ÷ (Staff × UnitsPerHour) × 100`, y con `Staff = 0` el valor es
  `null` y `exceeded` es verdadero si llegan unidades (`UnitsPerHour` es lo que clasifica **una persona** por hora: así lo dice la
  maqueta, línea 543, y así lo usa ya el simulador al contar minutos-persona de clasificación).
- **`sortingPositionsUsedPct`** no es de hora pico: `averageGroupSize × SimultaneousGroups ÷ Positions × 100`, sólo en
  `BatchSortAfter` (la maqueta, `usePos`). Con el tope de §2.5 no pasa de 100, y se deja `exceeded` por si cambia el modelo.
- **Varios días (requisito 2)**: el peor día es el de mayor `needed − available` de operarios; empate, mayor el de equipos; empate, el
  más reciente. `peakOperators`, `peakEquipment` y `sortingRateUsedPct` salen de ese día; lo demás, del promedio (M-21).
- `exceedsPeakResources` = algún `exceeded` verdadero entre `peakOperators`, `peakEquipment`, `sortingPositionsUsedPct` y
  `sortingRateUsedPct`; `false` en una descartada. Un perfil sin operarios tiene `available: 0` y siempre se pasa: lo dice el
  diagnóstico (`no_operator_for_zone`), y la recomendación cae a «cualquiera no descartada».

### 2.7 Lo demás de la simulación (B-4)

- **DTO** (`IntelligenceDtos.cs`): `SimulationRunDto` suma, al final, `decimal? Groups`, `decimal? AverageGroupSize`, `SimulationLimitDto?
  LimitedBy`, `decimal? DistanceKm`, `decimal? PickingHours`, `decimal? SortingHours`, `SimulationPeakUseDto? PeakOperators`,
  `SimulationPeakUseDto? PeakEquipment`, `SimulationUsePctDto? SortingPositionsUsedPct`, `SimulationUsePctDto? SortingRateUsedPct` y
  `bool ExceedsPeakResources`; records nuevos `SimulationLimitDto(string Code, string? EquipmentName)`, `SimulationPeakUseDto(int
  Needed, int Available, bool Exceeded)` y `SimulationUsePctDto(decimal? Value, bool Exceeded)`. `OperatingProfileSimulationDto` suma
  `string EngineVersion`, `string ProfileFingerprint` y `decimal OrdersPerDay`. Cada campo nuevo lleva en el `<summary>` el motivo
  BFF (la pantalla no puede calcularlo: grupos y hora pico salen de los viajes simulados).
- **Unidades**: `distanceKm = round(promedio de m ÷ 1000, 1)`, `pickingHours = round(promedio de min ÷ 60, 1)`, `sortingHours` igual,
  sobre los promedios **sin redondear** (no se divide un valor ya redondeado). Porcentajes a 1 decimal, `AwayFromZero` (M-15).
- **Combinar** (`SimulationRecommender.Combine(SimulationSetup setup, IReadOnlyList<DayRun> days, bool baseline)`): lo de hoy más lo de
  §2.5 y §2.6. La línea base va con `groups`, `averageGroupSize`, `limitedBy` y `peakEquipment` en `null`.
- **Recomendar** (`Recommend`): igual que hoy, pero sobre las no descartadas con `ExceedsPeakResources == false` si hay alguna; si no,
  sobre todas las no descartadas. Sólo recibe `runs`: la línea base nunca entra.
- **Corrida entera** (`SimulationBatch`, nuevo, `internal static`, puro): `public static (SimulationRunDto Baseline,
  IReadOnlyList<SimulationRunDto> Runs) Run(SimulationSetup setup, IReadOnlyList<SimulationDay> days, IReadOnlyList<int> groupSizes,
  CancellationToken ct)` hace lo que hoy hace el handler (línea base y una corrida por tamaño, cada una día por día, y `Combine`) con
  `ct.ThrowIfCancellationRequested()` antes de cada día de cada corrida. El handler le pasa su `cancellationToken`.
- **Handler** (`SimulateOperatingProfileHandler`): el validador acepta de 0 a 5 tamaños en lote (`null` sigue siendo error, mensaje
  «Indica hasta 5 tamaños de grupo.»); arma el `SimulationSetup` con los turnos del horario que ya lee y los `ShiftId` de los pickers;
  llama `SimulationBatch.Run`; responde además `SimulationAssumptions.EngineVersion`, `OperatingProfileFingerprint.Of(settings)` y
  `ordersPerDay = round(simulados ÷ días, 1)` (los mismos `orders` y `days` de la respuesta: lo que se reprodujo, no lo que se despachó;
  el número de B-1 es otro y lo explica `excludedOrders`).

### 2.8 Diagnóstico (B-3)

- **Domain**, `OperatingProfileDiagnosis.cs`: `public static class DiagnosisGroups` con las cinco claves y `public static string Of(string
  code)`, que clasifica cada código del contrato (`ArgumentOutOfRangeException` con uno desconocido), y `DiagnosisFinding` suma la
  propiedad calculada `public string Group => DiagnosisGroups.Of(Code);` (no un parámetro: el grupo es función del código y no se
  puede escribir otro). La clasificación sigue a la maqueta (`_diag`, líneas 846-887, donde `g` es el índice del grupo):

  | Código | Grupo | Por qué (maqueta) |
  | --- | --- | --- |
  | `no_sorting_zone` | `MissingInformation` | «Faltan datos de la capacidad de clasificación», g 0 |
  | `products_without_measures` | `MissingInformation` | «productos sin peso / sin medidas», g 0 |
  | `no_operator_for_zone` | `InsufficientCapacity` | «nadie está habilitado para recoger en la zona», g 2 |
  | `no_equipment_for_mode` | `UnusableStrategy` | «… no se puede usar: ningún equipo lo permite», g 4 |
  | `locations_off_route` | `DataToValidate` | cambios del plano, g 3 |
  | `aisle_direction_undefined` | `DataToValidate` | «El plano no define el sentido de circulación», g 3 (no se emite, DV-1) |
  | `cutoff_without_carrier` | `DataToValidate` | dato del historial que contradice lo escrito, g 3 |

  `Inconsistency` queda en el catálogo sin código que lo use hoy (la maqueta lo usa para contradicciones que el backend no emite): la
  pantalla no dibuja grupos vacíos.
- `OperatingProfileBlockedException` suma `["group"] = finding.Group` a cada hallazgo de `findings`.
- **`usableModes`**: `DiagnosisRules.UsableModes(OperatingProfileSettings profile, IReadOnlyList<Equipment> equipment)` (puro), con
  `OperatingProfileResources.UsableEquipment` filtrado a `Quantity > 0`, en el orden de `OperatingProfileCatalog.SimulationModes`.
- `OperatingProfileDiagnostician.DiagnoseAsync` devuelve `DiagnosisOutcome(IReadOnlyList<DiagnosisFinding> Findings,
  IReadOnlyList<string> UsableModes)` (record nuevo en el mismo archivo); la compuerta usa `Findings`.
- **DTO**: `DiagnosisFindingDto` suma `string Group` al final; `OperatingProfileDiagnosisDto` suma `DiagnosisSummaryDto Summary` (`int
  Blocking, int Warnings`), `IReadOnlyList<DiagnosisStepIssuesDto> Steps` (`int Step, int Issues`) y `IReadOnlyList<string>
  UsableModes`; `OperatingProfileDiagnosisDto.Of(DiagnosisOutcome outcome)` los calcula.

### 2.9 Conjuntos (B-1) y desviaciones

- **Lector**: `IWarehouseIntelligenceReader.CountOrdersByDayAsync(Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset
  until, string timeZoneId, CancellationToken ct)` → `IReadOnlyList<DayOrderCount>` (`DayOrderCount(DateOnly Day, int Orders)`), con el
  universo de `CountOrdersAsync` (no cancelados, `released_at` en la ventana) agrupado por `(released_at AT TIME ZONE @zone)::date`
  como `FindPeakDayAsync`, ordenado por día. SQL por nombre de columna en `WarehouseIntelligenceReader`, amarrado por
  `TheReaderReadsTheMigratedSchema`.
- **Puro**: `SimulationDatasets.Summarize(IReadOnlyList<SimulationWindow> windows, IReadOnlyDictionary<DateOnly, int> ordersByDay)` →
  `(decimal OrdersPerDay, int Days)`: suma los días de las ventanas con pedidos; sin ninguno, `(0, 0)`.
- **Caso de uso** (`Intelligence/GetSimulationDatasets.cs`): `GetSimulationDatasetsQuery(Guid TenantId, Guid WarehouseId) :
  IQuery<SimulationDatasetsDto>` y su handler: permiso `IntelligenceRead` → bodega del tenant (`EquipmentRules.EnsureWarehouseAsync`,
  403) → zona efectiva (`ShiftZones.EffectiveAsync`, la misma de simular) → `FindPeakDayAsync` sobre `SimulationDatasets.PeakSearch`
  (la misma lectura que simular, así el día pico de los dos coincide) → una sola `CountOrdersByDayAsync` sobre esa ventana de 30 días
  (contiene a los otros dos conjuntos) → por cada clave de `OperatingProfileCatalog.SimulationDatasets`,
  `SimulationDatasets.Resolve` y `Summarize`. No escribe. DTO `SimulationDatasetsDto(IReadOnlyList<SimulationDatasetDto> Datasets)` y
  `SimulationDatasetDto(string Key, string Text, decimal OrdersPerDay, int Days)`, en `IntelligenceDtos.cs`.
- **Ruta**: `group.MapGet("/warehouses/{warehouseId:guid}/operating-profile/simulation-datasets", GetDatasetsAsync)
  .RequireAuthorization(WmsPermissions.IntelligenceRead).Produces<SimulationDatasetsDto>().ProducesProblem(403)`. El handler se
  registra en `QepServiceCollectionExtensions` junto a `GetOperatingProfileFactsHandler`.

**Desviaciones** (se nombran en el comentario de cierre):

| # | Qué | Dónde | Motivo |
| --- | --- | --- | --- |
| DV-11 | Los pedidos por grupo, las posiciones de clasificación y los compartimientos del equipo tope **acortan** los grupos en vez de descartar la corrida; `max_orders_per_group` y `sorting_positions` dejan de emitirse; `equipment_compartments` sólo descarta cuando el equipo elegido por restricciones tiene menos compartimientos que los pedidos del viaje. El peso y el volumen del equipo tope también acortan al formar el grupo | `WarehouseSimulator.cs` | `limitedBy` con `sorting_capacity` y `equipment_compartments` (B-4) no podría salir nunca; la maqueta acota, no descarta |
| DV-12 | Con `BatchSortOnCart`, `MaxOrdersPerGroup` ya no aplica | `WarehouseSimulator.cs` | Es la capacidad de la zona donde se clasifica después; la maqueta sólo la usa en ese modo |
| DV-13 | La hora pico se mide con la demanda (`ReadyAt` + minutos ocupados), no con el inicio real del viaje en cola | `SimulationPeakHour.cs` | Con la cola, `needed` nunca pasaría de los operarios que hay |
| DV-14 | `sortingRateUsedPct.value` es `null` con `Staff = 0` | `SimulationRecommender.cs` | Sin personas no hay ritmo contra qué dividir; `exceeded` dice si llegan unidades |
| DV-15 | `profile.strategy` se valida también en diagnosticar y simular (y después se ignora) | `OperatingProfileValidator.cs` | Un solo validador para los tres cuerpos (DV-2 de la rebanada 6) |
| DV-16 | `fingerprint` y `engineVersion` de las versiones guardadas antes de este cambio son `null` | `OperatingProfileComposer.cs` | No hay con qué calcularlas sin cambiar lo que guardaron; ninguna tiene estrategia, así que reactivarlas da `strategy_required` |

### 2.10 Persistencia y pruebas de soporte

- **Migración** `AddOperatingProfileFingerprint` (generada con el factory de diseño encima de `AddLayoutStationKind`): `AddColumn`
  `profile_fingerprint varchar(10) NULL` y `engine_version varchar(16) NULL` en `wms.operating_profile_versions`, y `AddCheckConstraint`
  `CK_operating_profile_versions_fingerprint`: `(profile_fingerprint IS NULL AND engine_version IS NULL) OR (profile_fingerprint ~
  '^PRM-[0-9A-F]{6}$' AND engine_version <> '')`. Las filas de hoy tienen las dos `NULL` y lo cumplen; un pod viejo que guarde durante
  el rollout escribe `NULL` en las dos y también lo cumple (expand). El `Down` quita el `CHECK` y las dos columnas. `OperatingProfileModel`
  mapea las dos propiedades y declara el `CHECK`. La FK `FK_operating_profile_versions_warehouse` no la conoce el snapshot: la
  migración generada no debe tocarla.
- **Revisión del `Up`**: dos `AddColumn` nulables y un `AddCheckConstraint`; no hay `DELETE`, `TRUNCATE`, `DROP`, conversión con pérdida
  ni `UPDATE`. Se le informa así al owner antes del merge.
- **Pruebas de integración**: `OperatingProfileTestSupport.SaveRequest` agrega una estrategia válida cuando el diccionario del perfil no
  trae la clave `strategy` (`StrategyFor(profile)`: `BatchSortAfter`, `Proximity`, `SShape`, `ByZone`, `groupSize: 6` y la huella de
  `OperatingProfileFingerprint.Of(OperatingProfileSettingsRequest)` sobre el perfil deserializado a ese record con
  `JsonSerializerDefaults.Web`); una prueba que quiere un perfil sin estrategia pone `profile["strategy"] = null`. Así las pruebas que hoy activan siguen
  activando sin repetir el cálculo en cada una.

### 2.11 Alternativas descartadas

- **Camino corto: recortar la maqueta** (sin estrategia, sin las filas nuevas, sin números de conjunto): el owner pidió lo contrario.
- **Huella calculada al leer, sin columna**: un cambio de la forma canónica cambiaría la huella de todas las versiones guardadas y
  dejaría `strategy_stale` una estrategia elegida antes del despliegue.
- **Estrategia en columnas propias** fuera del `jsonb`: la estrategia es parte del perfil de la versión (viaja en `active.profile`) y la
  foto inmutable ya es el `jsonb`; partirla obligaría a otra forma de leer y escribir la misma versión.
- **Huella con HMAC o firmada**: detecta un perfil cambiado, no un cliente malicioso; quien activa ya tiene `wms.intelligence.manage`.
- **Una compuerta de estrategia aparte en cada handler**: un tercer camino que active podría llamar una y no la otra; va dentro de
  `EnsureActivatableAsync`, la compuerta que ya llaman los dos.
- **Exigir historial al activar** (requisito 7 como regla propia): sería un código de error que el contrato no tiene; el flujo ya lo
  impide (§2.4).
- **Mantener los descartes y sacar `limitedBy` sólo de la espera y el peso**: deja dos códigos del contrato inalcanzables y la tabla
  diría «Descartada» donde la maqueta dice «quedan en N pedidos».
- **Hora pico con el inicio real en cola**: nunca se pasaría de los operarios disponibles (DV-13).
- **Contar los conjuntos con tres lecturas** (una por conjunto) o elegir el día pico en memoria: tres idas a la base, o dos reglas de
  «día pico» que podrían no coincidir con la que usa simular.
- **Diagnóstico que ignora `strategy` sin validarla**: dos caminos de validación del mismo cuerpo.

## 3. Código a imitar

| Pieza nueva | Imita |
| --- | --- |
| Claves de catálogo y sus textos | `src/Modules/Wms/Modules.Wms.Domain/Warehousing/OperatingProfileCatalog.cs`, `src/Modules/Wms/Modules.Wms.Application/Warehousing/OperatingProfileCatalogTexts.cs` y `OperatingProfileComposer.Catalogs()` |
| `OperatingProfileStrategy` y su request/DTO | `SortingSettings` en `src/Modules/Wms/Modules.Wms.Domain/Warehousing/OperatingProfileSettings.cs` y `OperatingProfileSortingRequest`/`Dto` en `src/Modules/Wms/Modules.Wms.Application/Warehousing/OperatingProfileDtos.cs` |
| `ValidateStrategy` | `ValidateSorting`/`ValidateKey` en `src/Modules/Wms/Modules.Wms.Application/Warehousing/OperatingProfileValidator.cs`; nombres de enum como `CheckName` en `src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/SimulateOperatingProfile.cs` |
| `OperatingProfileFingerprint` | el hash de `src/Modules/Ai/Modules.Ai.Application/AgentSessionPorts.cs` (línea 278, `SHA256.HashData` de UTF-8) y las opciones fijas de `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/OperatingProfileModel.cs` |
| Columnas nuevas, `CHECK` y migración | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/OperatingProfileModel.cs` y `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/Migrations/20261207152645_AddLayoutStationKind.cs` |
| Compuerta de la estrategia y sus 422 | `OperatingProfileDiagnostician.EnsureActivatableAsync` en `src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/OperatingProfileDiagnostician.cs` |
| `DiagnosisGroups` y `UsableModes` | `DiagnosisCodes` en `src/Modules/Wms/Modules.Wms.Domain/Warehousing/OperatingProfileDiagnosis.cs` y `DiagnosisRules` en `src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/DiagnosisRules.cs` |
| `GetSimulationDatasets` (consulta GET sin escribir) | `src/Modules/Wms/Modules.Wms.Application/Warehousing/GetOperatingProfileFacts.cs` |
| `CountOrdersByDayAsync` | `FindPeakDayAsync` en `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WarehouseIntelligenceReader.cs` |
| `SimulationPeakHour`, `SimulationBatch` | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/PickRoutes.cs` y `SimulationRecommender.cs` (estáticos puros con desempate total) |
| Tope del grupo y causas | `Group`/`SplitByCapacity` en `src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/WarehouseSimulator.cs` |
| Ruta GET | `/operating-profile/facts` en `src/Modules/Wms/Modules.Wms.Api/OperatingProfileEndpoints.cs` |
| Registro del handler | `GetOperatingProfileFactsHandler` en `src/Bootstrapper/QepServiceCollectionExtensions.cs` (línea ~1594) |
| Pruebas puras del simulador | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/Intelligence/WarehouseSimulatorTests.cs`, `PlanBuilder.cs`, `ProfileSamples.cs` |
| Pruebas de la ruta y de «no escribe» | `tests/Modules/Wms/Modules.Wms.IntegrationTests/OperatingProfileFactsApiTests.cs` y `OperatingProfileSimulationApiTests.SimulationWritesNothing` |
| Siembra masiva en el tope | `OperatingProfileSimulationApiTests.MoreThanTheCapIs422TooLargeWithItsLimits` (`generate_series` + `jsonb_populate_record`) |
| Medición con reloj | `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/QueueDoorbellTests.cs` (`Stopwatch`) |
| Prueba de la migración | `OperatingProfileMigrationTests.TheUpOnlyAddsAndExistingVariantProfilesReadFalse` en `tests/Modules/Wms/Modules.Wms.IntegrationTests/OperatingProfileMigrationTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: el `Up` de una migración nunca borra datos (y se revisa antes del merge, §2.10); TDD con RED y GREEN
  literales; no inventar campos, rutas, permisos ni códigos; commits con `Session:` y `Co-Authored-By:`; nada a `main`.
- `CLAUDE.md` § Convenciones del backend: BFF con el motivo escrito en el DTO; colecciones de tamaño fijo completas (los cinco catálogos,
  los tres conjuntos aunque estén en cero); enums por nombre; aislamiento de tenant en doble capa con 403, nunca 404; ningún status
  armado en un handler.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (nunca `Set-Content`); `dotnet build | tail` esconde el
  exit code; un subagente en worktree usa rutas absolutas del worktree.
- `.claude/rules/wms.md`, «Perfil operativo de la bodega»: versión inmutable en `jsonb`; claves de catálogo que se conservan o se
  retiran, nunca se renombran; textos en `OperatingProfileCatalogTexts`; el 422 del perfil es `WmsDomainException` con `errors`
  `profile.…`; guardar y activar toman `operating-profile:{warehouseId:N}`; activar la activa no escribe.
- `.claude/rules/wms.md`, «Diagnóstico y simulación del perfil operativo»: `IQuery` aunque la ruta sea `POST`, nunca escriben ni
  auditan (`*WritesNothing`); validan por `OperatingProfileDraftValidator`; **el simulador es puro y determinista**, sin azar ni reloj y
  con desempate total en cada orden (vale para el tope, las causas, la hora pico y el peor día); la compuerta de activar la llaman los
  dos caminos; `WarehouseIntelligenceReader` lee por nombre de columna y lo amarra `TheReaderReadsTheMigratedSchema`.
- `.claude/rules/wms.md`: `FK_operating_profile_versions_warehouse` está escrita a mano y el snapshot no la conoce; si `develop` trae otra
  migración de Wms antes del merge, se borra la de esta rama y se genera encima (no se fusiona el snapshot a mano).
- `.claude/rules/build-y-despliegue.md`: toda migración es expand/contract (ésta es aditiva: §2.10); las migraciones se generan con
  `dotnet ef migrations add AddOperatingProfileFingerprint --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext
  -o Persistence/Migrations`.
- `.claude/rules/sql-entre-modulos.md`: no aplica más allá de lo dicho; el SQL nuevo lee tablas del propio esquema `wms` por nombre de
  columna y lo amarra la prueba del lector.
- `.claude/rules/pruebas-y-entorno-local.md` y el `CLAUDE.md` del workspace: la integración se filtra por nombre de prueba mientras se
  itera; nunca dos corridas de integración a la vez; el implementador no corre el gate.

## 5. Archivos

Domain (`src/Modules/Wms/Modules.Wms.Domain/`):

- `Warehousing/OperatingProfileSettings.cs`: `OperatingProfileStrategy` y el parámetro `Strategy` del perfil.
- `Warehousing/OperatingProfileVersion.cs`: `ProfileFingerprint`, `EngineVersion` y su validación en `Save`.
- `Warehousing/OperatingProfileCatalog.cs`: claves de los catálogos de simulación, de los conjuntos y de los grupos de hallazgos.
- `Warehousing/OperatingProfileDiagnosis.cs`: `DiagnosisGroups` y `DiagnosisFinding.Group`.
- `Warehousing/OperatingProfileBlockedException.cs`: `group` en cada hallazgo de `findings`.
- `WmsErrorCodes.cs`: `strategy_required` y `strategy_stale`.

Application (`src/Modules/Wms/Modules.Wms.Application/Warehousing/`):

- `OperatingProfileDtos.cs`: estrategia en request y DTO, `fingerprint`/`engineVersion` en activa y versión, cinco catálogos nuevos.
- `OperatingProfileValidator.cs`: `ValidateStrategy`.
- `OperatingProfileMapper.cs`: la estrategia de ida y vuelta.
- `OperatingProfileFingerprint.cs` (nuevo): la huella canónica.
- `OperatingProfileCatalogTexts.cs`: textos de los catálogos nuevos y de los conjuntos.
- `OperatingProfileComposer.cs`: catálogos nuevos y `fingerprint`/`engineVersion` en la lectura.
- `SaveOperatingProfileVersion.cs`: calcula la huella, la pasa a la compuerta y la guarda con la versión del motor.
- `ActivateOperatingProfileVersion.cs`: pasa la huella guardada a la compuerta.
- `Intelligence/OperatingProfileDiagnostician.cs`: `DiagnosisOutcome` y la compuerta de la estrategia.
- `Intelligence/DiagnosisRules.cs`: `UsableModes`.
- `Intelligence/DiagnoseOperatingProfile.cs`: responde con el resultado entero.
- `Intelligence/IntelligenceDtos.cs`: campos nuevos del diagnóstico, de la simulación y de las corridas; DTOs de conjuntos.
- `Intelligence/SimulateOperatingProfile.cs`: 0 a 5 tamaños, turnos en el setup, `SimulationBatch`, huella, motor y pedidos por día.
- `Intelligence/WarehouseSimulator.cs`: tope del grupo, causas, conteo de grupos, campos de viaje, disponibles de la hora pico.
- `Intelligence/SimulationPeakHour.cs` (nuevo): la hora pico de un día.
- `Intelligence/SimulationBatch.cs` (nuevo): línea base y corridas con la cancelación.
- `Intelligence/SimulationRecommender.cs`: combinar con las cifras nuevas y recomendar dentro de los recursos.
- `Intelligence/SimulationAssumptions.cs`: `EngineVersion`.
- `Intelligence/SimulationDatasets.cs`: `Summarize`.
- `Intelligence/GetSimulationDatasets.cs` (nuevo): consulta y handler de B-1.
- `Intelligence/IWarehouseIntelligenceReader.cs`: `CountOrdersByDayAsync` y `DayOrderCount`.

Infrastructure (`src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/`):

- `OperatingProfileModel.cs`: las dos columnas y el `CHECK`.
- `Migrations/<timestamp>_AddOperatingProfileFingerprint.cs` y `.Designer.cs` (nuevos), `Migrations/WmsDbContextModelSnapshot.cs`.
- `WarehouseIntelligenceReader.cs`: la cuenta por día local.

Api y Bootstrapper:

- `src/Modules/Wms/Modules.Wms.Api/OperatingProfileEndpoints.cs`: `GET …/simulation-datasets`.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs`: registro de `GetSimulationDatasetsHandler`.

Reglas:

- `.claude/rules/wms.md`: la huella guardada en columna, la compuerta única con la estrategia, el tope del grupo en vez del descarte y la
  hora pico por demanda.

Pruebas unitarias (`tests/Modules/Wms/Modules.Wms.UnitTests/`):

- `Warehousing/OperatingProfileCatalogTests.cs`: catálogos nuevos, textos y orden.
- `Warehousing/OperatingProfileValidatorTests.cs`: la estrategia.
- `Warehousing/OperatingProfileMapperTests.cs`: la estrategia de ida y vuelta.
- `Warehousing/OperatingProfileFingerprintTests.cs` (nuevo): la huella.
- `Warehousing/OperatingProfileVersionTests.cs`: huella y motor guardados.
- `Warehousing/SimulateOperatingProfileValidatorTests.cs` (nuevo): 0 a 5 tamaños.
- `Warehousing/Intelligence/DiagnosisRulesTests.cs`: grupos y `UsableModes`.
- `Warehousing/Intelligence/DiagnosisDtoTests.cs` (nuevo): `summary` y `steps`.
- `Warehousing/Intelligence/IntelligenceErrorsTests.cs`: `group` en `findings`.
- `Warehousing/Intelligence/WarehouseSimulatorTests.cs`: tope, causas, grupos, campos de viaje; ajuste de las pruebas de descarte.
- `Warehousing/Intelligence/SimulationPeakHourTests.cs` (nuevo): hora pico y disponibles.
- `Warehousing/Intelligence/SimulationRecommenderTests.cs`: combinar y recomendar.
- `Warehousing/Intelligence/SimulationBatchTests.cs` (nuevo): cancelación, prueba dorada del motor y medición en el tope.
- `Warehousing/Intelligence/SimulationDatasetsTests.cs`: `Summarize`.
- `Warehousing/Intelligence/ProfileSamples.cs` y `PlanBuilder.cs`: lo que las pruebas nuevas necesiten armar (turnos, equipos con
  cantidad, un plano grande para la medición).
- `Warehousing/IntelligenceAiWorld.cs`, `Warehousing/RelocationSnapshotLoaderTests.cs`, `WmsDbContextMappingTests.cs`: compilan con la
  firma nueva de `OperatingProfileSettings`/`Save` (sin cambiar lo que afirman, salvo el mapeo de las dos columnas).

Pruebas de integración (`tests/Modules/Wms/Modules.Wms.IntegrationTests/`):

- `OperatingProfileTestSupport.cs`: `StrategyFor` y la estrategia por defecto en `SaveRequest`.
- `OperatingProfileApiTests.Save.cs`: huella, motor y estrategia en la lectura; ajuste de `TheActiveVersionReturnsItsProfileAsSaved`.
- `OperatingProfileApiTests.Activate.cs`: `strategy_required`, `strategy_stale`, orden de las compuertas, versiones viejas.
- `OperatingProfileDiagnosisApiTests.cs`: `group`, `summary`, `steps`, `usableModes`, estrategia ignorada.
- `OperatingProfileSimulationApiTests.cs`: campos nuevos, tamaños vacíos, de la simulación a activar, medición en el tope.
- `OperatingProfileSimulationDatasetsApiTests.cs` (nuevo): B-1.
- `WarehouseIntelligenceReaderTests.cs`: la cuenta por día y el esquema migrado.
- `OperatingProfileMigrationTests.cs`: la migración nueva.
- `OperatingProfileLayoutApiTests.cs`, `RelocationTestSupport.cs`, `WmsUserReferenceProbeTests.cs`: siguen activando con la estrategia
  por defecto y compilan con la firma nueva de `Save`.

## 6. Pasos

Tres bloques, un implementador por bloque y una revisión por bloque. Cada prueba se escribe primero y se ve fallar (RED con su salida
literal: la de compilación vale cuando el fallo esperado es de compilación, sin levantar contenedores); después el cambio la pone en
verde. La integración se corre filtrada por el nombre de la prueba (`--filter "FullyQualifiedName~<Nombre>"`) y la clase entera una vez
al final del bloque. Cada paso es un commit.

### Bloque A: estrategia, huella, migración y compuerta (B-2, B-5; criterios 2, 15-19, 21)

**A1. Catálogos (criterio 2).**
- RED: `OperatingProfileCatalogTests.SimulationCatalogsFollowTheCard`: `Catalogs()` trae `SimulationModes`, `SimulationGroupings`,
  `SimulationRoutes`, `SimulationAssignments` y `DiagnosisGroups` con exactamente las claves, los textos y el orden de la tarjeta; y
  `OperatingProfileCatalogTexts.SimulationDatasets` tiene «Ayer», «Día pico del mes», «Promedio de los últimos 7 días» en el orden de
  `SimulationDataset`. Se extiende `EveryCatalogKeyHasAText` a las seis listas nuevas.
- GREEN: §2.1.

**A2. Estrategia en el perfil y su validación (criterio 15).**
- RED (unitarias, `OperatingProfileValidatorTests`):
  - `ANullOrAbsentStrategyIsValid`: sin `Strategy` y con `null`, sin errores.
  - `AStrategyOutsideItsCatalogsIsAFieldError`: `mode: "Walk"`, `grouping: "proximity"` (mayúscula distinta), `route: "0"` y
    `assignment: null` dan error en `profile.strategy.mode`, `….grouping`, `….route` y `….assignment`.
  - `SingleOrderNeedsGroupSizeOne`: `SingleOrder` con `groupSize: 6` es error en `profile.strategy.groupSize`; con `1`, válido.
  - `ABatchStrategyTakesOneToOneHundred`: `0`, `101` y `null` son error; `1` y `100`, válidos.
  - `AMalformedFingerprintIsAFieldError`: `null`, `""`, `"PRM-dd4657"`, `"PRM-DD465"`, `"XYZ-DD4657"` son error en
    `profile.strategy.fingerprint`; `"PRM-DD4657"` es válida.
- RED (`OperatingProfileMapperTests.TheStrategyTravelsAsSavedAndAbsentIsNull`): `ToSettings` y `ToDto` llevan los seis campos tal cual;
  sin estrategia, `null` en los dos.
- GREEN: §2.2.

**A3. Huella (criterio 18).**
- RED (`OperatingProfileFingerprintTests`, nuevo):
  - `TheFingerprintIsPrmAndSixUpperHex`: coincide con `^PRM-[0-9A-F]{6}$`.
  - `TheStrategyDoesNotChangeTheFingerprint`: el mismo perfil con y sin estrategia (y con dos estrategias distintas) da la misma.
  - `EveryFieldOfTheProfileChangesTheFingerprint`: cambiar un corte, la espera, el margen, un tipo de ubicación, la asignación, un equipo,
    `sorting` (`null` contra un valor), un operario, una regla, la política de división o el orden de los objetivos da otra.
  - `DecimalScaleDoesNotChangeTheFingerprint`: `ordersPerDay: 5` y `5.0` dan la misma.
  - `TheSameDraftInAnotherListOrderGivesTheSameFingerprint`: dos requests con los cortes y las reglas en otro orden dan la misma por
    `Of(OperatingProfileSettingsRequest)`, y es la misma que `Of(OperatingProfileMapper.ToSettings(request))`.
  - `AKnownProfileHasAKnownFingerprint`: un perfil fijo de `ProfileSamples` da un valor literal (prueba dorada: cambiar la forma canónica
    la rompe a propósito).
- GREEN: §2.3, `OperatingProfileFingerprint`.

**A4. La versión guarda huella y motor; migración (criterios 18 y 19).**
- RED (`OperatingProfileVersionTests`):
  - `SaveKeepsTheFingerprintAndTheEngineVersion`: `Save(..., "PRM-ABC123", "1.0.0", ...)` los deja en `ProfileFingerprint` y
    `EngineVersion`.
  - `SaveRejectsAMalformedFingerprintOrEngineVersion`: `ArgumentException` con `"PRM-abc123"`, `""` o una versión de 17 caracteres.
  - `TheProfileHasNoSetter` se amplía a las dos propiedades nuevas.
- RED (`WmsDbContextMappingTests`): las dos propiedades mapean a `profile_fingerprint` y `engine_version` y el modelo declara
  `CK_operating_profile_versions_fingerprint`.
- RED (integración, `OperatingProfileMigrationTests.TheFingerprintMigrationOnlyAddsNullableColumns`): tras migrar, las dos columnas
  existen y son nulables; una fila insertada por SQL sin ellas (como la dejaría un pod viejo) se lee por la API con `fingerprint: null` y
  `engineVersion: null`; un `UPDATE` con `profile_fingerprint = 'PRM-abc123'` lo rechaza el `CHECK` (`23514`).
- GREEN: §2.3 en el dominio, `OperatingProfileModel`, la migración generada con el factory de diseño (revisar que no toque
  `FK_operating_profile_versions_warehouse`) y `OperatingProfileComposer`/DTOs (`fingerprint` y `engineVersion` en activa y versión).
  Se anota la revisión del `Up` (§2.10) para el comentario de cierre.

**A5. Lectura con estrategia, huella y motor (criterios 15 y 18).**
- RED (integración, `OperatingProfileApiTests.SavingStoresTheFingerprintTheEngineVersionAndTheStrategy`): guardar un perfil con
  estrategia responde, en `versions[0]`, `fingerprint` = `OperatingProfileFingerprint.Of` del perfil normalizado y `engineVersion:
  "1.0.0"`; al activarlo, `active.fingerprint`, `active.engineVersion` y `active.profile.strategy` con los seis campos.
- RED (`OperatingProfileApiTests.AnInvalidStrategyIs422InvalidWithItsPaths`): guardar con `strategy.groupSize: 0` y
  `strategy.fingerprint: "x"` da 422 `wms.operating_profile.invalid` con `profile.strategy.groupSize` y `profile.strategy.fingerprint`, sin
  escribir.
- GREEN: `OperatingProfileTestSupport.StrategyFor` y la estrategia por defecto de `SaveRequest` (§2.10); `SaveOperatingProfileVersionHandler`
  calcula y guarda la huella. Se ajusta `TheActiveVersionReturnsItsProfileAsSaved` (ahora el perfil trae `strategy`).

**A6. Compuerta de la estrategia (criterios 16, 17 y 20).**
- RED (integración, `OperatingProfileApiTests.Activate.cs`):
  - `ActivatingWithoutStrategyIs422StrategyRequiredAndWritesNothing`: por las dos rutas (guardar con `activate: true` y
    `…/versions/{n}/activate` de una guardada con `strategy: null`), 422 `wms.operating_profile.strategy_required`; mismas versiones,
    misma activa, ninguna auditoría nueva.
  - `ActivatingWithAStaleStrategyIs422StrategyStaleAndWritesNothing`: por las dos rutas, con una estrategia cuya huella es la de otro
    perfil, 422 `wms.operating_profile.strategy_stale`, sin escribir.
  - `BlockingFindingsAnswerBeforeTheStrategy`: un perfil con un hallazgo `Blocking` y sin estrategia responde
    `has_blocking_findings`.
  - `SavingWithoutActivatingAcceptsAStaleStrategy`: 201 y la versión queda `Saved`.
  - `AVersionSavedBeforeTheFingerprintAnswersStrategyRequired` (requisito 6): una versión insertada por SQL como la dejaba el código
    anterior (sin `strategy` en el `jsonb` y sin columnas) responde `strategy_required` al activarla.
  - `ReactivatingTheActiveVersionSkipsTheDiagnosis` se amplía: la activa sin estrategia (insertada por SQL) responde 200 sin escribir.
- GREEN: §2.4 (`EnsureActivatableAsync` con huella, los dos códigos, los dos handlers). Se corren las clases `OperatingProfileApiTests`,
  `OperatingProfileLayoutApiTests` y las de reubicación que activan (por `RelocationTestSupport.ActivateProfileAsync`) para confirmar que
  la estrategia por defecto las deja como estaban.

### Bloque B: diagnóstico y conjuntos (B-3, B-1; criterios 1, 3-5)

**B1. Grupo de cada hallazgo (criterio 3).**
- RED (unitarias):
  - `DiagnosisRulesTests.EveryDiagnosisCodeHasAGroupOfTheCatalog`: cada constante de `DiagnosisCodes` (por reflexión) tiene un
    `DiagnosisGroups.Of` que está en `OperatingProfileCatalog.DiagnosisGroups`; un código desconocido lanza.
  - `DiagnosisRulesTests.FindingsCarryTheGroupOfTheMockup`: la tabla de §2.8, código por código.
  - `IntelligenceErrorsTests.BlockedExceptionCarriesTheFindings`: el JSON literal suma `"group":"InsufficientCapacity"`.
- GREEN: §2.8 (`DiagnosisGroups`, `DiagnosisFinding.Group`, la extensión).

**B2. `usableModes` (criterio 4).**
- RED (`DiagnosisRulesTests`):
  - `UsableModesNeedAnActiveParticipatingEquipmentWithQuantity`: un equipo de lote inactivo, uno fuera de `equipmentIds` y uno con
    `Quantity = 0` no suman; uno activo del perfil con `BatchSortAfter` da `["BatchSortAfter"]`.
  - `OnCartNeedsMoreThanOneCompartment`: con `BatchSortOnCart` y `Compartments` `null` o `1`, no sale; con `2`, sí.
  - `UsableModesFollowTheCatalogOrder`: con los dos, `["BatchSortAfter", "BatchSortOnCart"]` aunque el equipo los liste al revés.
- GREEN: `DiagnosisRules.UsableModes` y `DiagnosisOutcome`.

**B3. `summary` y `steps` (criterio 4).**
- RED (`DiagnosisDtoTests.TheDtoCountsBlockingWarningsAndStepIssues`, nuevo): con hallazgos `Blocking` en 5, `Warning` en 1 y 3 e `Info`
  en 2, `summary` es `{ blocking: 1, warnings: 3 }` y `steps` es `[{1,1},{3,1},{5,1}]` (el paso 2 sólo tiene `Info` y no sale); sin
  hallazgos, `{0,0}` y `[]`.
- GREEN: `OperatingProfileDiagnosisDto.Of(DiagnosisOutcome)`.

**B4. Diagnóstico por la ruta (criterios 3, 4 y 5).**
- RED (integración, `OperatingProfileDiagnosisApiTests`):
  - `TheDiagnosisCarriesGroupSummaryStepsAndUsableModes`: `SortingWithoutZoneIsBlockingOnStepFive` ampliado: el hallazgo trae `group:
    "MissingInformation"`, `summary` y `steps` cuadran y `usableModes` es la lista del equipo del perfil.
  - `TheDiagnosisAcceptsAStrategyAndIgnoresIt`: el mismo perfil con y sin estrategia válida da el mismo cuerpo, byte a byte.
  - `OperatingProfileApiTests.ActivatingAVersionWithBlockingFindingsIs422AndWritesNothing` (existente, `….Activate.cs`) se amplía: cada
    hallazgo de la extensión `findings` trae `group`.
- GREEN: `DiagnoseOperatingProfileHandler` con el resultado entero.

**B5. Conjuntos (criterio 1).**
- RED (unitarias, `SimulationDatasetsTests`):
  - `SummarizeDividesByTheDaysWithOrders`: 7 ventanas con pedidos en 3 días (10, 0, 5, 6) dan `(7.0, 3)`; con 10 y 5 en 2 días,
    `(7.5, 2)`.
  - `ADatasetWithoutOrdersIsZeroAndZeroDays`: `(0, 0)`, también sin día pico.
- RED (integración, `WarehouseIntelligenceReaderTests`):
  - `OrdersAreCountedByLocalDay`: dos pedidos a ambos lados de la medianoche local quedan en sus días; los cancelados no cuentan; los de
    otra bodega tampoco.
  - `TheReaderReadsTheMigratedSchema` suma la consulta nueva.
- RED (integración, `OperatingProfileSimulationDatasetsApiTests`, nuevo):
  - `TheThreeDatasetsComeInOrderWithTheirTextsAndCounts`: con pedidos ayer y hace tres días, los tres conjuntos en orden, con sus
    textos, `days` y `ordersPerDay` esperados; el pico es el mismo día que usa simular.
  - `AWarehouseWithoutHistoryAnswersZerosNot422`: 200 con los tres en `0` y `days: 0` (y los pedidos de hoy no cuentan).
  - `WithoutReadPermissionIs403` y `AnotherTenantsWarehouseIs403`.
  - `DatasetsWritesNothing`: cuenta filas antes y después, como `SimulationWritesNothing`.
- GREEN: §2.9 (lector, `Summarize`, consulta, handler, ruta y registro).

### Bloque C: simulación (B-4; criterios 6-14)

**C1. Tamaños de grupo de 0 a 5 (criterio 6).**
- RED (unitarias, `SimulateOperatingProfileValidatorTests`, nuevo): `BatchModesAcceptZeroToFiveGroupSizes` (`[]` y 5 valores son
  válidos), `SixGroupSizesOrNullAreAnError` (error en `groupSizes`), `SingleOrderIgnoresGroupSizes` (ni `null` ni 6 son error).
- RED (integración, `OperatingProfileSimulationApiTests.BatchWithoutGroupSizesAnswersOnlyTheBaseline`): 200, `runs: []`,
  `recommendedGroupSize: null` y `baseline` con sus cifras.
- GREEN: `SimulateOperatingProfileValidator.CheckGroupSizes`.

**C2. Tope del grupo, grupos y causas (criterios 8 y 9).**
- RED (unitarias, `WarehouseSimulatorTests`; las firmas que se prueban son `WarehouseSimulator.Run(SimulationSetup, SimulationDay, int)`
  y `Baseline(...)`, que ahora devuelven `DayRun` con `Groups`, `GroupedOrders` y `Shortfalls`):
  - `GroupsAndGroupedOrdersComeOutOfTheRun`: 7 pedidos en la ventana con `groupSize: 3` dan 3 grupos (3, 3, 1) y 7 pedidos agrupados.
  - `TheSortingCapacityCapsTheGroup` (reemplaza `AGroupLargerThanTheSortingPositionsIsDiscarded`): `BatchSortAfter`, `positions: 8`,
    `simultaneousGroups: 2`, `maxOrdersPerGroup: 10`, `groupSize: 6`: no se descarta, los grupos son de 4 y la causa es
    `sorting_capacity`.
  - `TheMaxOrdersPerGroupCapsTheGroup`: con `maxOrdersPerGroup: 2` menor que el tope por posiciones, grupos de 2, `sorting_capacity`.
  - `TheCompartmentsOfTheCapEquipmentCapTheGroupOnCart`: carro de 4 compartimientos, `groupSize: 6`: grupos de 4, causa
    `equipment_compartments`, nombre del carro.
  - `AnOrderThatDoesNotFitTheCapEquipmentIsSkipped`: con un equipo tope de 10 kg y un candidato de 8 kg tras una semilla de 5 kg, el
    candidato pesado se salta, entra el siguiente que cabe y la causa del grupo corto es `equipment_weight` con el nombre del equipo; con
    volumen, `equipment_volume`.
  - `AGroupClosedByTheWaitIsLimitedByMaxWait`: pedidos separados más que `maxGroupWaitMin` quedan solos y la causa es `max_wait`.
  - `UrgentOrdersAloneAreNotShortened`: un urgente solo por `UrgentOrdersFirst` no suma faltantes.
  - `AChosenEquipmentWithFewerCompartmentsStillDiscards`: el equipo tope tiene 6 compartimientos y el único que cumple una restricción
    del viaje tiene 2: la corrida se descarta con `equipment_compartments`.
  - `MaxOrdersPerGroupDoesNotApplyOnCart` (DV-12).
  - `TheSameInputGivesTheSameOutput` (existente) se amplía a los campos nuevos.
- RED (unitarias, `SimulationRecommenderTests`):
  - `LimitedByIsTheCauseThatShortensTheMost`: días con faltantes `max_wait: 3` y `equipment_weight: 5` dan `equipment_weight`; en
    empate gana `max_wait`.
  - `AFullRunHasNoLimit`: sin faltantes, `limitedBy: null`.
  - `GroupsAreAveragedPerDayAndTheSizeOverTheTotal`: días con 4 grupos/12 pedidos y 2 grupos/4 pedidos dan `groups: 3.0` y
    `averageGroupSize: 2.7`.
- GREEN: §2.5 en `WarehouseSimulator` y `SimulationRecommender.Combine`.

**C3. Hora pico (criterios 10 y 11).**
- RED (unitarias, `SimulationPeakHourTests`, nuevo; firma `SimulationPeakHour.Find(DateOnly day, IReadOnlyList<SimulationTrip> trips,
  TimeZoneInfo zone)`):
  - `ThePeakHourIsTheLocalHourWithMostSimultaneousTrips`: tres viajes que se solapan a las 10:20 locales y dos a las 15:00 dan la hora
    10:00-11:00 con `Trips: 3`; en empate, la más temprana.
  - `NeededCountsTheDemandNotTheQueue`: viajes con el mismo `ReadyAt` cuentan todos aunque el simulador los haya puesto en cola.
  - `EquipmentTripsOnlyCountTripsWithEquipment`.
  - `SortingUnitsAreThoseWhosePickingEndsInTheHour`.
  - `ThePeakHourFollowsTheWarehouseZone`: el mismo viaje en UTC cae en otra hora local con otra zona.
  - `ADayWithoutTripsHasNoPeak`.
- RED (unitarias, `WarehouseSimulatorTests`):
  - `AvailableOperatorsAreThePickersWhoseShiftCoversTheHour`: sin turno cuenta; con un turno de 06:00-14:00 cuenta en la hora 10 y no
    en la 15; un turno nocturno de 22:00-06:00 del día anterior cuenta a las 02:00; un `ShiftId` que no está en el horario cuenta.
  - `AvailableEquipmentIsTheQuantityOfTheUsableEquipmentOfTheMode`: dos carros de lote (`Quantity` 3 y 2) y uno inactivo dan 5.
  - `TheBaselineHasNoPeakEquipment`.
  - `AProfileWithoutOperatorsHasNoneAvailable`: `available: 0`, `exceeded` verdadero.
- RED (unitarias, `SimulationRecommenderTests`):
  - `SevenDaysTakeThePeakFiguresOfTheWorstDay`: el día de mayor exceso de operarios aporta `peakOperators`, `peakEquipment` y
    `sortingRateUsedPct`; la distancia es el promedio.
  - `SortingRateUsesStaffTimesUnitsPerHour`: 1 800 unidades en la hora pico con `staff: 2`, `unitsPerHour: 900` dan `{ 100.0, false }`;
    con 1 801, `exceeded`; con `staff: 0`, `{ null, true }`.
  - `SortingPositionsUseTheAverageGroupSize`: `averageGroupSize` 4 × 2 grupos ÷ 8 posiciones = `100.0`.
  - `SortingUsesAreNullOutsideSortAfter`.
  - `ExceedsPeakResourcesIsAnyExceededUse`.
  - `UnitsAreKilometersAndHoursFromTheUnroundedAverages`: un promedio de 2,96 min de picking da `pickingMinutes: 3.0` y
    `pickingHours: 0.0` (de 3,0 min ya redondeados saldría `0.1`); 1 250 m dan `1.3` km.
  - `TheBaselineHasNoGroupsNoAverageNoLimitNoPeakEquipment`.
  - `ADiscardedRunHasNullMetricsAndDoesNotExceed`.
- GREEN: §2.6 (`SimulationTrip`, `SimulationPeakHour`, disponibles, `DayRun.Peak`, `Combine`).

**C4. Recomendación (criterio 12).**
- RED (`SimulationRecommenderTests`):
  - `TheRecommendationPrefersRunsWithinThePeakResources`: la mejor por objetivos se pasa de recursos y otra no: gana la que no.
  - `WithoutAnyWithinThePeakResourcesAnyNotDiscardedCounts`.
  - `TheBaselineIsNeverRecommended`: `Recommend` con `runs: []` da `null` aunque la línea base no se pase.
- GREEN: `SimulationRecommender.Recommend`.

**C5. Corrida entera, cancelación y versión del motor (criterios 7, 13 y 18).**
- RED (unitarias, `SimulationBatchTests`, nuevo; firma `SimulationBatch.Run(SimulationSetup setup, IReadOnlyList<SimulationDay> days,
  IReadOnlyList<int> groupSizes, CancellationToken ct)`):
  - `ACancelledTokenStopsBeforeSimulating`: con un token ya cancelado lanza `OperationCanceledException`.
  - `TheBatchIsTheBaselineAndOneRunPerSize`: con `[12, 6]` devuelve la línea base y las corridas de 6 y 12, iguales a las que arma hoy
    el handler.
  - `TheEngineVersionPinsTheModel`: un escenario chico fijo da cifras literales (grupos, m, min, causa, hora pico) y
    `SimulationAssumptions.EngineVersion` es `"1.0.0"`; el mensaje de la aserción dice «si cambiaste el modelo, sube `EngineVersion`».
- RED (integración, `OperatingProfileSimulationApiTests`):
  - `EveryRunCarriesTheNewMetrics`: `engineVersion: "1.0.0"`, `profileFingerprint` con la forma `PRM-` + 6 hex, `ordersPerDay` =
    `orders ÷ days`; la línea base y una corrida con los campos y nulos del criterio 8.
  - `ASimulatedStrategySavesAndActivates`: simula, toma `profileFingerprint` y una corrida, guarda el mismo perfil con esa estrategia y
    `activate: true`: 201 y activa. Con un corte cambiado después de simular: 422 `strategy_stale`.
- GREEN: §2.7 (`SimulationBatch`, `SimulationAssumptions.EngineVersion`, el handler).

**C6. Medición en el tope (criterio 14).**
- RED/GREEN (unitaria, `SimulationBatchTests.TheCapRunsWithinTheScreenTimeout`, `[Trait("Category", "Measurement")]`): un plano de
  `PlanBuilder` con 20 pasillos y 2 000 ubicaciones, 5 000 pedidos de 10 líneas (50 000) en un solo día con liberaciones repartidas
  entre las 06:00 y las 18:00, `BatchSortOnCart`, `Shortest`, `ByZone`, `SharedProducts`, tamaños `[6, 12, 18, 50, 100]` y equipo de
  lote con 100 compartimientos; mide `SimulationBatch.Run` con `Stopwatch`, escribe el tiempo con `TestContext.Current.SendDiagnosticMessage`
  y afirma que tarda menos de 120 s. Es medición, no regresión de rendimiento: si pasa de 60 s se anota en el cierre para que la tarjeta
  del frontend revise `SIMULATION_TIMEOUT_MS`.
- RED/GREEN (integración, `OperatingProfileSimulationApiTests.TheCapAnswersWithinTheScreenTimeout`): sobre el plano de la prueba,
  `generate_series` siembra 5 000 pedidos de ayer con 10 líneas cada uno (50 000) repartidos en las ubicaciones del plano; la petición
  responde 200 (no `too_large`: el tope es «más de»), y el `Stopwatch` de punta a punta queda por debajo de 120 s y se escribe en la
  salida. No se corre mientras haya otra corrida de integración en la máquina.
- El comentario de cierre lleva los dos tiempos y la respuesta a «¿alcanzan 120 s?».

**C7. Cierre del bloque.**
- `.claude/rules/wms.md`: las cuatro lecciones de §5 (Reglas).
- Clases enteras una vez: `OperatingProfileSimulationApiTests`, `OperatingProfileDiagnosisApiTests`,
  `OperatingProfileSimulationDatasetsApiTests`, `OperatingProfileApiTests`, `WarehouseIntelligenceReaderTests` y las unitarias de `Wms`.
  El gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.

## 7. Atajos prohibidos

- **Calcular la huella o la versión del motor en el frontend, o aceptar cualquier `fingerprint`**: la compuerta compara contra la huella
  que el servidor calculó; no se salta «porque la pantalla ya la comparó».
- **Recalcular la huella al leer** en vez de guardarla en la columna, o dejar el `fingerprint` de la versión en `null` para las nuevas.
- **Compuerta de la estrategia sólo en uno de los dos caminos** (o fuera de `EnsureActivatableAsync`), o después del `Supersede`.
- **Escribir antes de responder `strategy_required`/`strategy_stale`** (versión, sellos, auditoría o recibo).
- **Devolver `limitedBy` siempre `null`, o calcularlo con la fórmula de la maqueta** (λ, `D0`, `AREA`) en vez de con los grupos simulados:
  la maqueta es la referencia de la forma, no del cálculo.
- **Medir la hora pico con el inicio en cola**: `needed` nunca pasaría de `available` y `exceedsPeakResources` sería siempre falso.
- **Dividir valores ya redondeados** para km y h, o sacar `ordersPerDay` de `orders`/`days` ya redondeados en otro lado.
- **Un `OrderBy` sin desempate total** en el tope, las causas, la hora pico o el peor día: la misma petición respondería distinto.
- **Leer el reloj dentro del cálculo** (la hora pico se arma con el día y la zona, no con `DateTimeOffset.Now`).
- **Mirar la cancelación sólo al empezar**, o tragarse la `OperationCanceledException`.
- **Textos de catálogo, de conjuntos o de grupos escritos en el handler o en el DTO** en vez de `OperatingProfileCatalogTexts`.
- **Contar los conjuntos con SQL que no sea el universo de `CountOrdersAsync`**, o elegir el día pico con otra regla que la de
  `FindPeakDayAsync`.
- **Una migración que haga `UPDATE` para rellenar huellas viejas**: pisaría filas guardadas; quedan `null` (DV-16).
- **Regenerar la migración sin revisar** que no toque `FK_operating_profile_versions_warehouse`, o fusionar el snapshot a mano si
  `develop` trae otra migración de Wms.
- **Borrar o debilitar pruebas de descarte existentes** en vez de reescribirlas con el comportamiento nuevo y su DV.
- **Saltarse la medición** o reportar un tiempo sin la salida de la prueba.
- **Editar `.cs` con `Set-Content`/`Out-File`** o subir pruebas que sólo miran el status HTTP para un efecto que importa (que no escribe,
  que la versión no cambió).

## 8. Lo que queda al criterio del implementador

- Si `Strategy` de `OperatingProfileSettings` lleva valor por defecto `= null` o no (menos cambios en las pruebas que construyen el
  record), siempre como último parámetro.
- La forma interna de `DayRun`, `SimulationPeak` y de los faltantes por causa (diccionario o record), mientras el resultado sea el de
  §2.5 y §2.6.
- El algoritmo del barrido de la hora pico, si da el máximo exacto de solapes y desempata por la hora más temprana.
- Cómo se arma el escenario dorado de `TheEngineVersionPinsTheModel` y los datos del escenario de medición, si cumplen lo dicho en C5 y
  C6.
- Los mensajes en español de las fallas de validación de la estrategia y de los dos 422 nuevos, con tuteo.
- Cómo `StrategyFor` pasa el diccionario a `OperatingProfileSettingsRequest`, mientras use la sobrecarga pública de
  `OperatingProfileFingerprint` y dé la misma huella que el servidor.
- El orden de los commits dentro de cada bloque, si cada paso queda en su commit.
