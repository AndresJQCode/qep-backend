# WMS: diagnóstico del perfil operativo y simulación de estrategias de picking (Warehouse Intelligence, rebanada 6)

- **Tarjeta:** <https://trello.com/c/X0SDZwDW> (`[backend]`, rebanada 6 de 8)
- **Necesidad:** https://trello.com/c/hBOTq8Oo
- **Prototipo:** https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT, mesa «Asistente de configuración», paso 9 («Diagnóstico y simulación»). No
  se abrió para este spec (encargo); la guía y las capturas viven en `qep-frontend`.
- **Rama:** `feature/wms-diagnostico-simulacion`, desde `develop` `9f1bec1c6` (trae la rebanada 5, merge `062f2a97c`).
- **Habilita:** <https://trello.com/c/PvJOvNzc> (`[frontend]`, rebanada 6).
- **Contrato:** aprobado por el owner el 2026-12-06. Este spec lo sigue; lo que agrega o cambia está en §9 («Desviaciones», DV-n) y lo que
  el contrato dejaba abierto, en §10 («Decisiones menores», M-n). Por la regla del owner del 2026-12-06 nada de eso bloquea: se nombra en
  el comentario de cierre.

## 1. Pedido (copia literal de la descripción de la tarjeta)

> **Qué y por qué.** Antes de aprobar el perfil operativo, el administrador quiere saber dos cosas: qué le falta o está mal configurado, y cuánto mejoraría la operación con cada estrategia de picking. QEP revisa lo configurado y reproduce pedidos reales de la bodega con distintas estrategias. Nada se mueve ni se modifica. Necesidad: https://trello.com/c/hBOTq8Oo. Rebanada 6 de 8.
>
> **Prototipo:** https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT, mesa «Asistente de configuración», paso 9 («Diagnóstico y simulación»).
>
> **Verificado en el código** (qep-backend, 2026-12-06):
> - No hay cálculo de rutas ni de distancias: el orden de un picking sale del `Path` de la ubicación.
> - Un solo `Pick` abierto por pedido (DA-22); no existen olas, grupos ni muro de clasificación.
> - Existen el historial de pedidos de salida y los endpoints de productividad (sin distancia).
> - Las distancias necesitan la geometría de la rebanada 1; hoy no hay sentido de circulación por pasillo.
>
> **Contrato aprobado por el owner (2026-12-06, https://trello.com/c/hBOTq8Oo)** (base `/api/v1/tenants/{tenantId}/wms`):
> - `POST /warehouses/{warehouseId}/operating-profile/diagnosis`, `wms.intelligence.read`. propuesto. No escribe. Cuerpo `{ profile }` (el borrador, sin guardar). Responde `{ findings: [{ code, severity, step, params }], blocking }`.
>   - `severity`: `Blocking`, `Warning`, `Info`. `step` es el paso del asistente donde se corrige. `blocking` es verdadero si alguno impide activar.
>   - Códigos propuestos: `aisle_direction_undefined`, `locations_off_route`, `no_sorting_zone`, `no_equipment_for_mode`, `no_operator_for_zone`, `cutoff_without_carrier`, `products_without_measures`. El texto lo pone el frontend por código.
> - `POST /warehouses/{warehouseId}/operating-profile/simulations`, `wms.intelligence.read`. propuesto. No escribe. Cuerpo `{ profile, dataset, mode, grouping, route, assignment, groupSizes[] }`.
>   - `dataset`: `Yesterday`, `PeakDayOfMonth`, `Last7DaysAverage`. `mode`: `SingleOrder`, `BatchSortAfter`, `BatchSortOnCart`. `grouping`: `Proximity`, `Cutoff`, `SharedProducts`. `route`: `SShape`, `Shortest`. `assignment`: `ByZone`, `Balanced`.
>   - Responde `{ baseline, runs: [{ groupSize, distanceM, pickingMinutes, sortingMinutes, linesPerHour, cutoffCompliancePct, operatorLoad[], rulesBroken }], recommendedGroupSize, orders, lines }`. `baseline` es la operación de hoy (pedido por pedido) con los mismos pedidos.
> - Activar una versión con hallazgos `Blocking` responde 422 `wms.operating_profile.has_blocking_findings` (propuesto; cambia la ruta de activar de la rebanada 5).
> - Errores propuestos (422): `wms.simulation.no_history` (no hay pedidos en ese conjunto), `wms.simulation.no_layout` (la bodega no tiene plano), `wms.simulation.too_large` (tope de pedidos, lo fija el spec).
> - Lo que no cambia: tareas, pedidos, existencias. La simulación no persiste nada.
>
> **Criterios de aceptación:**
> - La simulación con los mismos datos y parámetros da el mismo resultado (determinista).
> - Ninguna corrida rompe una regla del perfil: `rulesBroken` es 0 o la corrida se descarta y lo dice.
> - Una bodega sin plano responde `wms.simulation.no_layout`, no una distancia inventada.
> - El diagnóstico de un perfil completo y coherente responde `findings: []`.
> - Nada queda escrito después de correr diagnóstico o simulación (se comprueba contando filas).
>
> **Fuera de esta rebanada:** ejecutar picking agrupado de verdad (D4: otra necesidad), optimización con IA (8).
>
> **Habilita:** la tarjeta `[frontend]` de esta rebanada (url en el comentario de esta tarjeta).
>
> **Decisiones pendientes del owner:** ninguna. Aprobadas el 2026-12-06 con las recomendaciones de la necesidad (D3 permisos, D4 picking agrupado sólo simulado).
>
> Bloqueada por https://trello.com/c/B3MxGphC

Del «Recorrido» de la necesidad, paso 9 del asistente: «9 Diagnóstico y simulación», entre «8 Prioridades» y «10 Aprobación (aprobar y
activar, o guardar la versión sin activar)».

## 2. Lo que hay hoy (verificado en `9f1bec1c6`)

| Pieza | Dónde | Qué dice para este cambio |
| --- | --- | --- |
| Permiso | `WmsPermissions.IntelligenceRead` (`wms.intelligence.read`), con su `PermissionDefinition`, `admin` y política en `QepServiceCollectionExtensions.cs` (~3783, ~5488, ~6179) | Ya existe con sus dos mitades: **no hay permiso nuevo** ni cambio en `CompositionRootTests`. |
| Perfil | `OperatingProfileSettings` (Domain/Warehousing), `OperatingProfileCatalog` (claves de reglas, objetivos, `PickingModes` = nombres de `PickingMode`) | Guarda ids sin FK: quien lee el perfil **tolera un id que ya no existe** (`wms.md`). |
| Validar un borrador | `SaveOperatingProfileVersionHandler.EnsureValidAsync` (privado): `OperatingProfileValidator` → `OperatingProfileChecks` (cortes, objetivos) → `OperatingProfileMapper.ToSettings` → `OperatingProfileReferences` | Mismos 422 con `errors` que guardar. Hoy no se puede reutilizar: es privado. |
| Activar | `SaveOperatingProfileVersion.cs` (`activate = true`) y `ActivateOperatingProfileVersion.cs` | Los dos caminos que activan; el candado `operating-profile:{warehouseId:N}`. |
| Plano | `IWarehouseLayoutReadStore.GetLayoutAsync` → `LayoutDto(Version, Building?, Elements)`; `LayoutBinProjector.Project` (elemento más cercano, nivel y posición por código ordinal) | Sin fila de plano, `Building` es `null`. Ningún campo de sentido de pasillo (ni en la rebanada 2, ver §8). |
| Ubicaciones | `Warehouse.Locations` (`IWarehouseRepository.GetAsync`): `Kind`, `Role`, `Status`, `IsVirtual`, `AllowsPicking`, `Path`, `ParentId` | `LayoutLocationFact` no trae `AllowsPicking`; por eso esta rebanada lee el árbol del agregado y no toca el almacén del plano. |
| Equipos | `IEquipmentRepository.ListAsync(tenant, warehouse)`: `Status`, `PickingModes`, `Restrictions` (`NoRackAisles`, `RequiresCertifiedOperator`, `FloorLevelOnly`, `NoFragile`), `MaxWeightKg`, `MaxVolumeL`, `Compartments`, `TypeId` | Rebanada 3. |
| Membresías | `IWmsMemberDirectory.FindActiveAsync`, `FindNamesAsync` | Rebanada 5. |
| Zona horaria | `ShiftZones.EffectiveAsync(tenantClock, tenantId, schedule)` (`Shifts/WarehouseShiftSchedules.cs`) | La del horario de la bodega o la del tenant. |
| Historial | `wms.outbound_orders` (`released_at`, `status`, `carrier_name`), `wms.tasks` (`type = 'Pick'`, `source_type = 'OutboundOrder'`, `source_id`, `urgent`, `status`), `wms.task_lines` (`from_location_id`, `variant_id`, `quantity_planned`, `line_status`), `wms.variant_profiles` (`weight_kg`, `volume_m3`, `is_fragile`, `is_bulky`; PK `(tenant_id, variant_id)`) | Lo que se reproduce. `IX_tasks_source` e `IX_outbound_orders_warehouse_status` sirven (§7). |
| Error con extensiones | `IHasProblemExtensions` (`BuildingBlocks.Domain`), precedente `OutboundTransitionException`; `ApiExceptionHandler.cs:86` | Un 422 con código y datos extra. |
| `POST` que no escribe | — | No hay precedente en `develop`: estas dos rutas son `IQuery` despachadas con `QueryAsync`. |

## 3. Contrato (lo que se construye)

Base `/api/v1/tenants/{tenantId}/wms`. Las dos rutas: `RequireAuthorization(wms.intelligence.read)`, **sin** `Idempotency-Key` (no
escriben), responden **200**.

### 3.1 `POST /warehouses/{warehouseId:guid}/operating-profile/diagnosis`

Cuerpo `{ profile }` con la forma de `OperatingProfileSettingsRequest` (la de guardar).

```json
{ "findings": [ { "code": "no_sorting_zone", "severity": "Blocking", "step": 5, "params": { } } ], "blocking": true }
```

`findings` va ordenado por severidad (`Blocking`, `Warning`, `Info`), luego `step`, `code` y el primer valor de `params`; `[]` si no hay
nada. Qué dispara cada código y sus `params`, en §5.

### 3.2 `POST /warehouses/{warehouseId:guid}/operating-profile/simulations`

Cuerpo `{ profile, dataset, mode, grouping, route, assignment, groupSizes[] }` (valores del contrato, por nombre).

```json
{
  "baseline": { "groupSize": 1, "distanceM": 8421.5, "pickingMinutes": 512.3, "sortingMinutes": 0, "linesPerHour": 41.2,
                "cutoffCompliancePct": 87.5, "operatorLoad": [ ], "rulesBroken": 0, "discarded": false, "discardReasons": [] },
  "runs": [ { "groupSize": 4, "...": "misma forma" } ],
  "recommendedGroupSize": 4,
  "orders": 120, "lines": 352, "excludedOrders": 3, "days": 1,
  "from": "2026-12-06T05:00:00Z", "to": "2026-12-07T05:00:00Z",
  "rulesNotSimulated": [ "NoFragileUnderHeavy" ]
}
```

- `runs`: una por `groupSize` pedido, ascendente. En `SingleOrder` se ignora `groupSizes` y hay una sola corrida con `groupSize: 1`.
- Corrida descartada (`discarded: true`): las métricas van `null`, `operatorLoad: []`, `rulesBroken` dice cuántas veces se rompió una
  regla y `discardReasons` por qué (claves de regla del catálogo o los motivos de M-12). Nunca es la recomendada.
  Cambiado por `2026-12-07-wms-catalogos-perfil-operativo-design.md` C-6, C-7 y D-3: hoy son sólo códigos y hay restricciones fijas.
- `operatorLoad[]`: `{ memberId, name, trips, lines, minutes, sharePct }`, **todos** los operarios de la bolsa (M-11), también en cero, en
  el orden del perfil. Sin operarios en el perfil, una sola fila con `memberId: null` y `name: null`.
- `cutoffCompliancePct` es `null` si el perfil no tiene horarios de corte.
- `orders`, `lines`: pedidos y líneas simulados (todo el conjunto); `excludedOrders`: los del conjunto que no se pudieron simular (M-8).
  Distancia y minutos son **por día** (en `Last7DaysAverage`, el promedio de los días con pedidos; `days` dice cuántos).

### 3.3 Activar con hallazgos `Blocking`

`POST …/operating-profile/versions` con `activate: true` y `POST …/versions/{number}/activate` (cuando la versión no es ya la activa)
corren el diagnóstico sobre el perfil que se va a activar. Si hay algún `Blocking`: **422 `wms.operating_profile.has_blocking_findings`**
con la extensión `findings` (la lista entera, misma forma de §3.1), sin escribir nada (ni versión, ni recibo, ni auditoría). Guardar **sin**
activar no corre el diagnóstico (una versión `Saved` puede tener hallazgos: se corrige después).

### 3.4 Errores

| Status | Código | Cuándo |
| --- | --- | --- |
| 403 | `authorization.denied` | tenant ajeno, sin permiso, bodega ajena o inexistente (nunca 404) |
| 422 | `wms.operating_profile.invalid` / `cutoff_duplicated` / `goals_incomplete` (con `errors`) | el `profile` del cuerpo no pasaría al guardar (DV-2) |
| 422 | `validation.failed` (con `errors`: `dataset`, `mode`, `grouping`, `route`, `assignment`, `groupSizes`, `groupSizes[i]`) | parámetros de la simulación fuera de su lista (§6.1) |
| 422 | `wms.simulation.no_layout` | la bodega no tiene plano, o el plano no cubre ninguna ubicación de los pedidos del conjunto (DV-7) |
| 422 | `wms.simulation.no_history` | el conjunto no tiene pedidos |
| 422 | `wms.simulation.too_large` (extensiones `orders`, `lines`, `maxOrders`, `maxLines`) | más de 5 000 pedidos o 50 000 líneas en el conjunto (M-9) |
| 422 | `wms.operating_profile.has_blocking_findings` (extensión `findings`) | §3.3 |

Orden en la simulación: permiso → bodega (403) → parámetros (`validation.failed`) → perfil (`wms.operating_profile.*`) → plano
(`no_layout`) → conjunto (`no_history`, `too_large`) → líneas (`no_layout` si ninguna es ruteable).

## 4. Diseño por capas

Todo en el área `Warehousing`; lo nuevo de Application va en la carpeta `Warehousing/Intelligence/` (namespace `Modules.Wms.Application`,
como `Layout/`). **Sin migración, sin permiso nuevo, sin referencia nueva entre módulos.** `WmsLayerTests` no cambia.

### 4.1 Domain (`Modules.Wms.Domain/Warehousing/`)

- `WarehouseSimulationOptions.cs`: enums `SimulationDataset` (`Yesterday`, `PeakDayOfMonth`, `Last7DaysAverage`), `SimulationGrouping`
  (`Proximity`, `Cutoff`, `SharedProducts`), `SimulationRoute` (`SShape`, `Shortest`), `SimulationAssignment` (`ByZone`, `Balanced`). El
  modo es `PickingMode` (ya existe). Viajan por nombre.
- `OperatingProfileDiagnosis.cs`: `DiagnosisSeverity` (`Blocking`, `Warning`, `Info`), `DiagnosisCodes` (las siete constantes del
  contrato) y `DiagnosisFinding(string Code, DiagnosisSeverity Severity, int Step, IReadOnlyDictionary<string, object?> Params)`.
- `OperatingProfileBlockedException : DomainException, IHasProblemExtensions` (código `has_blocking_findings`, extensión `findings`).
- `SimulationTooLargeException : DomainException, IHasProblemExtensions` (extensiones de §3.4).
- `WmsErrorCodes.cs`: `OperatingProfileHasBlockingFindings = "wms.operating_profile.has_blocking_findings"`,
  `SimulationNoHistory = "wms.simulation.no_history"`, `SimulationNoLayout = "wms.simulation.no_layout"`,
  `SimulationTooLarge = "wms.simulation.too_large"`. `no_history` y `no_layout` salen como `WmsDomainException` (422).

### 4.2 Application (`Modules.Wms.Application/Warehousing/` y `…/Intelligence/`)

| Archivo | Qué es |
| --- | --- |
| `OperatingProfileDraftValidator.cs` (Warehousing) | Lo que hoy es `EnsureValidAsync` de guardar, extraído sin cambiar el orden ni los códigos: `ValidateAsync(tenantId, warehouse, request, ct)` → `OperatingProfileSettings`. Lo usan guardar, diagnóstico y simulación. Scoped. |
| `Intelligence/IWarehouseIntelligenceReader.cs` | Puerto de lectura del historial (§7) y sus records. |
| `Intelligence/LayoutRouteIndex.cs` | Puro. Del árbol + el plano: punto de cada ubicación, su zona, su pasillo, su nivel, el depósito (M-2, M-3). Reutiliza `LayoutBinProjector.Project` (con saldos vacíos) para elemento, nivel y posición: no duplica la numeración del visor. |
| `Intelligence/PickRoutes.cs` | Puro. `Path`, `SShape`, `Shortest` → distancia en metros de un recorrido (M-1, M-4). |
| `Intelligence/DiagnosisRules.cs` | Puro. `Evaluate(DiagnosisInput)` → hallazgos ordenados (§5). |
| `Intelligence/OperatingProfileDiagnostician.cs` | Carga lo que `DiagnosisRules` necesita (árbol, plano, equipos, membresías activas, historial de 90 días) y lo evalúa. `DiagnoseAsync(tenantId, warehouse, settings, ct)`. Scoped. |
| `Intelligence/WarehouseSimulator.cs` | Puro. Agrupa, arma viajes, elige equipo y operario, avanza el reloj y mide (§6). Una corrida por `groupSize` más la línea base. |
| `Intelligence/SimulationAssumptions.cs` | Las constantes de M-5 y M-9, en un solo lugar. |
| `Intelligence/SimulationDatasets.cs` | Resuelve el conjunto a ventanas UTC con la zona efectiva (M-6). |
| `Intelligence/SimulationRecommender.cs` | Puro. `recommendedGroupSize` (M-14) y el promedio de días (M-21). |
| `Intelligence/IntelligenceDtos.cs` | DTOs con su motivo BFF (abajo). |
| `Intelligence/DiagnoseOperatingProfile.cs` | `DiagnoseOperatingProfileQuery(TenantId, WarehouseId, Profile)` → `OperatingProfileDiagnosisDto`. |
| `Intelligence/SimulateOperatingProfile.cs` | `SimulateOperatingProfileQuery(...)` → `OperatingProfileSimulationDto`, y su `SimulateOperatingProfileValidator` (FluentValidation, rutas camelCase). |

Handlers (los dos son `IQueryHandler`): `WmsAuthorization.EnsureAsync(…, IntelligenceRead, warehouseId)` → `IWarehouseRepository.GetAsync`
(`null` → `WmsAuthorization.Denied()`, 403) → validación → lectura → cálculo puro → DTO. **Nunca** llaman `SaveChangesAsync`, el recorder
de auditoría, `IOperationReceipts` ni repositorios con `Add`/`Remove`, ni los handlers de tipos de equipo (su siembra P-8 escribe).

Cambios en archivos existentes:

- `SaveOperatingProfileVersion.cs`: usa `OperatingProfileDraftValidator`; si `activate`, antes de abrir la transacción, `DiagnoseAsync` y,
  con algún `Blocking`, `throw new OperatingProfileBlockedException(findings)`.
- `ActivateOperatingProfileVersion.cs`: carga la bodega con `GetAsync` (misma respuesta 403 que `EnsureWarehouseAsync`); dentro del candado,
  después de `FindAsync` y sólo si la versión **no** está activa, `DiagnoseAsync(version.Profile)` y el mismo 422 antes de `Supersede`.

DTOs (`IntelligenceDtos.cs`), con el motivo escrito en cada uno:

```csharp
/// El paso 9 dibuja una tarjeta por hallazgo y el texto lo pone el frontend por código; params lleva lo que el texto nombra (zona,
/// cuántas ubicaciones) para que la pantalla no consulte nada más. blocking ya viene calculado: el botón «Aprobar y activar» se apaga con él.
public sealed record OperatingProfileDiagnosisDto(IReadOnlyList<DiagnosisFindingDto> Findings, bool Blocking);
public sealed record DiagnosisFindingDto(string Code, string Severity, int Step, IReadOnlyDictionary<string, object?> Params);

public sealed record SimulateOperatingProfileRequest(
    OperatingProfileSettingsRequest? Profile, string? Dataset, string? Mode, string? Grouping, string? Route, string? Assignment,
    IReadOnlyList<int>? GroupSizes);

/// Métricas ya redondeadas y la recomendación ya elegida: la pantalla compara baseline contra corridas sin calcular nada. Una corrida
/// descartada viaja igual (con sus motivos) para que la tabla diga por qué no sirve en vez de esconder la fila.
public sealed record OperatingProfileSimulationDto(
    SimulationRunDto Baseline, IReadOnlyList<SimulationRunDto> Runs, int? RecommendedGroupSize, int Orders, int Lines,
    int ExcludedOrders, int Days, DateTimeOffset From, DateTimeOffset To, IReadOnlyList<string> RulesNotSimulated);
public sealed record SimulationRunDto(
    int GroupSize, decimal? DistanceM, decimal? PickingMinutes, decimal? SortingMinutes, decimal? LinesPerHour,
    decimal? CutoffCompliancePct, IReadOnlyList<OperatorLoadDto> OperatorLoad, int RulesBroken, bool Discarded,
    IReadOnlyList<string> DiscardReasons);
/// Todos los operarios de la bolsa, también en cero: una fila que desaparece obligaría a la pantalla a saber quién estaba.
public sealed record OperatorLoadDto(Guid? MemberId, string? Name, int Trips, int Lines, decimal Minutes, decimal SharePct);
```

`DiagnosisFindingDto.Params` lleva claves camelCase escritas a mano (un diccionario no pasa por la política de nombres).

### 4.3 Infrastructure

- `Persistence/WarehouseIntelligenceReader.cs` (nuevo): el SQL de §7 con `Database.SqlQuery`, sin rastreo, sólo tablas del esquema `wms`
  (no es SQL entre módulos), columnas por nombre.
- `WmsInfrastructureExtensions.cs`: `IWarehouseIntelligenceReader`, `OperatingProfileDraftValidator` y `OperatingProfileDiagnostician`
  (scoped).

### 4.4 Api

`OperatingProfileEndpoints.cs`: las dos rutas `MapPost` con `RequireAuthorization(WmsPermissions.IntelligenceRead)`,
`.Accepts<…>("application/json")`, `.Produces<…>()`, `.ProducesProblem(403)`, `.ProducesProblem(422)`; despachan con
`dispatcher.QueryAsync`. Las rutas de guardar y activar suman `.ProducesProblem(422)` donde falte.

### 4.5 Bootstrapper

`QepServiceCollectionExtensions.cs`: los dos `IQueryHandler`, uno por uno, junto a los del perfil, con el comentario «Spec 2026-12-07
(diagnóstico y simulación)». Nada más (el permiso y su política ya existen).

## 5. Diagnóstico

Entrada de `DiagnosisRules.Evaluate`: el perfil, las ubicaciones con su ruta (`LayoutRouteIndex`), los equipos de la bodega, las membresías
activas entre los `memberId` del perfil y el historial de 90 días (`DiagnosisHistory`). Definiciones:

- **Ubicación de picking:** no virtual, `AllowsPicking`, `Status <> Blocked`, `Kind` en `pickFromLocationTypes`.
- **En ruta:** ella o un ancestro tiene un elemento en el plano (`LayoutRouteIndex`).
- **Zona de picking:** ubicación `Zone` no virtual con al menos una ubicación de picking debajo.
- **Operario que recoge:** `operators[i]` con `picks = true` y membresía activa. `zoneLocationIds` vacío = todas las zonas;
  `equipmentTypeIds` vacío = todos los tipos (M-17).
- **Equipo utilizable:** id de `equipmentIds` que existe en la bodega y está `Active` (un id borrado se ignora, sin error).

| Código | Severidad | Paso | Se dispara si | `params` |
| --- | --- | --- | --- | --- |
| `no_sorting_zone` | `Blocking` | 5 | `sorting` no es `null` y `sorting.zoneLocationId` es `null` o ya no es una zona no virtual de la bodega | `{}` |
| `no_equipment_for_mode` | `Blocking` | 4 | `sorting` no es `null` (la bodega agrupa) y ningún equipo utilizable tiene `BatchSortAfter` ni `BatchSortOnCart` | `{ "modes": ["BatchSortAfter","BatchSortOnCart"] }` |
| `no_operator_for_zone` | `Blocking` | 6 | la regla `OperatorsOnlyInTheirZones` está activa y una zona de picking no tiene operario que recoge habilitado en ella; un hallazgo por zona | `{ "zoneLocationId", "zoneCode" }` |
| `no_operator_for_zone` | `Warning` | 6 | la regla no está activa, hay ubicaciones de picking y ningún operario recoge | `{ "zoneLocationId": null, "zoneCode": null }` |
| `locations_off_route` | `Warning` | 1 | hay ubicaciones de picking fuera de ruta (sin plano, todas) | `{ "count", "total", "sampleCodes" (hasta 5, por `Path`), "hasLayout" }` |
| `products_without_measures` | `Warning` | 3 | variantes con líneas en los 90 días sin perfil o con `weight_kg` o `volume_m3` nulos | `{ "count", "total" }` |
| `cutoff_without_carrier` | `Info` | 2 | el perfil tiene horarios de corte, hubo pedidos en los 90 días y ninguno trae `carrier_name` (D6: el corte no se puede atar a lo que despacha) | `{ "orders" }` |
| `aisle_direction_undefined` | — | 1 | **no se emite en esta rebanada** (DV-1) | — |

`blocking` = algún hallazgo `Blocking`. Un perfil completo y coherente (plano que cubre las ubicaciones de picking, operarios que cubren
las zonas, `sorting` con zona y equipo de lote, medidas en lo despachado y transportadora en el historial) responde `findings: []`.

Por qué estos tres bloquean (M-16): son contradicciones del propio perfil que dejan sin sentido la simulación y la reubicación que lo leen
(agrupar sin dónde clasificar ni con qué, o una regla que deja una zona sin quien recoja). Lo demás es calidad de datos: avisa, no frena.
Activar sigue sin cambiar la operación (D4).

## 6. Simulación

### 6.1 Validación de parámetros (`validation.failed`)

`dataset`, `mode`, `grouping`, `route`, `assignment`: obligatorios, nombre exacto de su enum. `groupSizes`: en `SingleOrder` se ignora; en los
modos de lote, de 1 a 5 valores, cada uno entre 1 y 100, sin repetir (error en `groupSizes[i]` del segundo). Luego el perfil con
`OperatingProfileDraftValidator` (sus propios 422).

### 6.2 Qué se reproduce

1. Conjunto (M-6) → ventanas `[from, to)` en UTC; `Last7DaysAverage` da siete ventanas de un día.
2. `CountOrdersAsync` → 0: `no_history`; más de 5 000: `too_large`.
3. `ListOrdersAsync` y `ListPickLinesAsync` (§7); más de 50 000 líneas: `too_large`.
4. Una línea es **ruteable** si su `from_location_id` está en ruta. Un pedido sin líneas, o con alguna no ruteable, se excluye entero de la
   base y de todas las corridas (`excludedOrders`). Sin pedidos ruteables: `no_layout` (DV-7). Nunca se inventa una distancia.
5. Por cada día con pedidos: línea base y una corrida por `groupSize`; luego el promedio (M-21).

### 6.3 Una corrida (`WarehouseSimulator`, puro)

1. **Urgentes:** con `UrgentNeverWaitsForGroup` activa, cada urgente va solo (grupo de 1).
2. **Grupos** (M-10) de hasta `groupSize` pedidos; con `NoGroupPastCutoff` activa o `grouping = Cutoff`, sólo pedidos del mismo corte.
3. **Viajes:** `ByZone` parte el grupo en un viaje por zona; `Balanced`, un viaje por grupo. Con `RespectEquipmentCapacity` activa y un
   equipo con tope, el viaje se parte por pedidos para no pasar peso (`Σ quantity × weight_kg`) ni volumen (`Σ quantity × volume_m3 × 1000`
   L); un pedido que solo ya no cabe se parte por líneas si `splitPolicy` lo deja (`SplitAny`; `KeepUrgentWhole` si no es urgente) y, si no,
   cuenta 1 en `rulesBroken`. Una línea que sola no cabe también cuenta 1. Medida nula = 0 (lo avisa el diagnóstico).
4. **Equipo** del viaje (M-23).
5. **Operario** (M-11) y **reloj** (M-13).
6. **Ruta** del viaje con `route` (M-4); minutos (M-5).

Línea base: los mismos pedidos, `SingleOrder`, ruta por `Path` (lo que hace hoy `OutboundPickPlanner`), `Balanced`, a pie y sin aplicar
reglas (`rulesBroken: 0`, nunca descartada), `groupSize: 1`.

## 7. Lecturas (`IWarehouseIntelligenceReader`, SQL en Infrastructure)

```csharp
public sealed record DiagnosisHistory(int Orders, int OrdersWithCarrier, int VariantsPicked, int VariantsWithoutMeasures);
public sealed record SimulationOrderFact(Guid Id, DateTimeOffset ReleasedAt, bool Urgent);
public sealed record SimulationLineFact(
    Guid LineId, Guid OrderId, Guid VariantId, Guid LocationId, decimal Quantity, decimal? WeightKg, decimal? VolumeM3, bool IsFragile);

Task<DiagnosisHistory> ReadDiagnosisHistoryAsync(Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
Task<DateOnly?> FindPeakDayAsync(Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset to, string timeZoneId, CancellationToken ct);
Task<int> CountOrdersAsync(Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
Task<IReadOnlyList<SimulationOrderFact>> ListOrdersAsync(Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
Task<IReadOnlyList<SimulationLineFact>> ListPickLinesAsync(Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken ct);
```

Universo común: `outbound_orders` de la bodega con `status <> 'Cancelled'` y `released_at` en la ventana (el mismo de `facts`, M-11 de la
rebanada 5). `Urgent`: existe un `Pick` del pedido con `urgent`. Las líneas:

```sql
SELECT tl.id AS "LineId", t.source_id AS "OrderId", tl.variant_id AS "VariantId", tl.from_location_id AS "LocationId",
       tl.quantity_planned AS "Quantity", vp.weight_kg AS "WeightKg", vp.volume_m3 AS "VolumeM3",
       coalesce(vp.is_fragile, false) AS "IsFragile"
FROM wms.tasks t
JOIN wms.task_lines tl ON tl.task_id = t.id
LEFT JOIN wms.variant_profiles vp ON vp.tenant_id = t.tenant_id AND vp.variant_id = tl.variant_id
WHERE t.tenant_id = @tenant AND t.type = 'Pick' AND t.source_type = 'OutboundOrder' AND t.source_id = ANY(@orders)
  AND t.status <> 'Cancelled' AND tl.line_status <> 'Cancelled'
  AND tl.from_location_id IS NOT NULL AND tl.quantity_planned > 0
ORDER BY t.source_id, tl.id;
```

`FindPeakDayAsync` agrupa por `(released_at AT TIME ZONE @zone)::date` (zona IANA), orden `count desc, day desc`, `LIMIT 1`.
`ReadDiagnosisHistoryAsync` cuenta pedidos, pedidos con `carrier_name` no vacío, variantes distintas con líneas no canceladas y, de ellas,
las que no tienen fila en `variant_profiles` o tienen `weight_kg` o `volume_m3` nulos. **Sin índice nuevo** (M-22): sirven
`IX_outbound_orders_warehouse_status`, `IX_tasks_source` y la FK de `task_lines`.

## 8. Choques posibles con la rebanada 2 (`feature/wms-plano-bodega`, en curso en otro PC, no está en `develop`)

- **Convención de `x, z`:** esta rebanada toma `x, z` como la esquina mínima de la huella ya girada (lo que fija el spec de la rebanada 2,
  «igual que el visor»); la rebanada 1 no lo define en código. Si la 2 llega con otra convención, sólo cambia `LayoutRouteIndex`.
- **Numeración de posiciones y niveles:** se reutiliza `LayoutBinProjector` (orden por código); el generador de la 2 crea los códigos.
- **Archivos que la 2 también toca** (`WarehouseLayoutReadStore.cs`, `WarehouseLayout.cs`, `IWarehouseLayoutRepository`): esta rebanada
  **no los modifica**; sólo llama `IWarehouseLayoutReadStore.GetLayoutAsync`.
- **Choques de texto triviales** al mergear la segunda: `WmsErrorCodes.cs`, `WmsInfrastructureExtensions.cs`,
  `QepServiceCollectionExtensions.cs`, el final de `.claude/rules/wms.md`. Sin migración aquí: no hay snapshot que fusionar.
- La 2 no trae sentido de circulación por pasillo (su contrato no lo tiene): `aisle_direction_undefined` sigue sin fuente (DV-1).

## 9. Desviaciones del contrato aprobado

Ninguna cambia una ruta, un permiso ni un código aprobado.

| # | Qué | Dónde | Motivo |
| --- | --- | --- | --- |
| DV-1 | `aisle_direction_undefined` existe como constante pero **no se emite**; las rutas suponen pasillos de doble sentido | `DiagnosisRules.cs` | No hay dónde se defina el sentido (ni en el plano de la rebanada 1, ni en el contrato de la 2, ni en el perfil). Emitirlo siempre rompería «perfil completo → `findings: []`», porque nadie podría corregirlo. Ver §12. |
| DV-2 | Diagnóstico y simulación validan `profile` como guardar: 422 `wms.operating_profile.invalid` / `cutoff_duplicated` / `goals_incomplete` con `errors`; los parámetros de la simulación, 422 `validation.failed` con `errors` | `OperatingProfileDraftValidator.cs`, `SimulateOperatingProfileValidator` | El contrato no lista errores de forma. Reusar los de guardar le ahorra al asistente otra lista y marca el mismo campo. |
| DV-3 | La simulación suma `excludedOrders`, `days`, `from`, `to`, `rulesNotSimulated`; cada corrida suma `discarded` y `discardReasons`, y sus métricas son nulables | `IntelligenceDtos.cs` | «La corrida se descarta y lo dice» necesita el campo; el período y lo excluido explican un total que no cierra (regla BFF de `WithoutExpiry`). |
| DV-4 | `operatorLoad[]` = `{ memberId, name, trips, lines, minutes, sharePct }` | `IntelligenceDtos.cs` | El contrato no fija la forma. |
| DV-5 | `has_blocking_findings` lleva la extensión `findings` | `OperatingProfileBlockedException.cs` | El paso 10 muestra por qué no activa sin volver a llamar al diagnóstico. |
| DV-6 | `too_large` lleva `orders`, `lines`, `maxOrders`, `maxLines` | `SimulationTooLargeException.cs` | El texto dice el tope. |
| DV-7 | `no_layout` también cuando hay plano pero no cubre ninguna ubicación de los pedidos del conjunto | `SimulateOperatingProfile.cs` | Sin ubicaciones en el plano no hay distancia; responder 200 con todo excluido escondería la causa. |
| DV-8 | Las dos rutas responden 200, sin `Idempotency-Key`; además dan los 403 de toda ruta de WMS (`authorization.denied`) | `OperatingProfileEndpoints.cs` | No escriben. |
| DV-9 | `cutoffCompliancePct` es `null` sin horarios de corte; en `SingleOrder` se ignora `groupSizes` y hay una corrida con `groupSize: 1` | `WarehouseSimulator.cs` | Sin corte no hay cumplimiento que medir; un pedido por viaje no tiene tamaño de grupo. |
| DV-10 | Cambia una prueba de la rebanada 5: `TheActiveVersionReturnsItsProfileAsSaved` activa un perfil con `sorting` sin zona y sin equipos, que ahora es `Blocking`; se le da zona y un equipo de lote | `tests/…/OperatingProfileApiTests.Save.cs` | Es el efecto pedido por el contrato («cambia la ruta de activar de la rebanada 5»). No es prueba de arquitectura. |

## 10. Decisiones menores

| # | Tema | Decisión |
| --- | --- | --- |
| M-1 | Distancia | Rectilínea (`abs(dx) + abs(dz)`) entre puntos del plano, en metros. No modela obstáculos, sentido de pasillo ni altura. Es la misma métrica para base y corridas: compara estrategias, no promete metros exactos. |
| M-2 | Punto de una ubicación | Centro del elemento = `(x + W'/2, z + D'/2)` con `W' = abs(w·cosθ) + abs(d·sinθ)`, `D' = abs(w·sinθ) + abs(d·cosθ)`. Si la ubicación es hoja con posición `p` de `N` (`N` = `positions` del elemento o la mayor posición vista), se desplaza sobre el eje largo del elemento girado `((p − 0,5)/N − 0,5) × largo`. Sin posición (zona, muelle, nodo intermedio): el centro. Nivel: mismo punto. Cálculo en `double`, redondeado a 3 decimales y llevado a `decimal`. |
| M-3 | Depósito (donde empieza y termina cada viaje) | La primera ubicación `Packing` en ruta por `Path`; si no hay, el primer elemento `Dock` por nombre y luego id; si no, `(0, 0)`. |
| M-4 | Rutas | `Path` (base): orden ordinal del `Path`. `SShape`: pasillos (ancestro `Aisle` más cercano, o el elemento si no hay) ordenados por el centro de su primer elemento (x, luego z); cada pasillo visitado se recorre entero, de un extremo al otro (extremos = proyección mínima y máxima de todas sus hojas sobre su eje), alternando sentido. `Shortest`: vecino más cercano desde el depósito (empate por `Path`) y 2-opt hasta que no mejore, con tope de 200 paradas (más paradas: sólo vecino más cercano). Paradas = ubicaciones distintas del viaje. |
| M-5 | Tiempos | Caminar 1,0 m/s (60 m/min); 1,0 min por viaje (alistar), 0,25 min por parada, 0,15 min por línea. Clasificación: `BatchSortAfter` = unidades / `sorting.unitsPerHour` × 60 (unidades = Σ `ceil(quantity)`); `BatchSortOnCart` = 0,10 min por línea; `SingleOrder` = 0. `linesPerHour` = líneas × 60 / (picking + clasificación). Constantes en `SimulationAssumptions`. |
| M-6 | Conjuntos | Días locales de la zona efectiva (`ShiftZones.EffectiveAsync`). `Yesterday`: ayer. `PeakDayOfMonth`: el día con más pedidos entre los 30 días locales que terminan ayer (empate: el más reciente); se interpreta «del mes» como últimos 30 días para que el 1.° de mes no quede vacío. `Last7DaysAverage`: los 7 días que terminan ayer. Hoy nunca entra (está incompleto). |
| M-7 | Dónde se recogió cada línea | Las líneas no canceladas de los `Pick` no cancelados del pedido, con su `from_location_id` y `quantity_planned`. Es lo que la bodega de verdad asignó; las existencias de hoy no reproducirían el día. |
| M-8 | Pedidos excluidos | Sin líneas de `Pick` o con alguna ubicación fuera de ruta: fuera de la base y de las corridas, contados en `excludedOrders`. |
| M-9 | Tope | 5 000 pedidos y 50 000 líneas por conjunto (todos los días juntos). Con el vecino más cercano y 2-opt topado, cabe en una petición. |
| M-10 | Agrupación | Ventana de espera: sólo entran pedidos liberados hasta `maxGroupWaitMin` después de la semilla (el más antiguo sin grupo). `Cutoff`: por (corte, liberación, id). `Proximity`: de la ventana, los más cercanos al centroide de la semilla (empate: liberación, id). `SharedProducts`: mayor Jaccard de variantes con la semilla (empate: centroide, liberación, id). |
| M-11 | Operarios | Bolsa = operarios que recogen (§5). Se elige entre los habilitados el que se libera antes (empate: menos minutos, orden del perfil). `OperatorsOnlyInTheirZones` exige todas las zonas del viaje; `OperatorsOnlyWithTheirEquipment`, el tipo del equipo. Sin habilitado: +1 en `rulesBroken` y se asigna al que se libera antes. Sin operarios en el perfil: un operario anónimo sin restricciones. Los turnos no se simulan (todos disponibles el día entero). Cambiado por `2026-12-07-wms-catalogos-perfil-operativo-design.md` C-6, C-7 y D-3: las dos reglas de operario son restricciones fijas. |
| M-12 | Reglas | Se aplican y pueden romperse: `RespectEquipmentCapacity`, `RespectEquipmentRestrictions`, `OperatorsOnlyInTheirZones`, `OperatorsOnlyWithTheirEquipment` (+1 por ocurrencia). Se cumplen por construcción: `UrgentNeverWaitsForGroup`, `NoGroupPastCutoff`. No se simulan (van en `rulesNotSimulated` si están activas): `NoFragileUnderHeavy`, `NoFragileWithBulky` (cómo se apila, no el recorrido) y `SpecialHandlingByQualifiedStaff` (el perfil no dice quién está habilitado). Además descartan sin ser reglas del catálogo: `max_orders_per_group` (`groupSize > sorting.maxOrdersPerGroup`), `sorting_positions` (`BatchSortAfter` y `groupSize > sorting.positions`), `equipment_compartments` (`BatchSortOnCart` y `groupSize >` compartimentos del equipo), `no_sorting_zone` (`BatchSortAfter` sin `sorting`) y `no_equipment_for_mode` (modo de lote sin equipo utilizable que lo tenga). `discarded` = algún motivo. |
| M-13 | Reloj y corte | Cada día empieza con todos libres a las 00:00 locales. Grupo listo = liberación del último pedido; inicio = máx(libre del operario, listo); fin = inicio + minutos del viaje (+ clasificación en `BatchSortAfter`, sin cola de clasificación). Corte de un pedido: el primer `cutoffTimes` local ≥ su liberación; si ya pasó el último, el primero del día siguiente. Cumple si su viaje termina ≤ corte − `cutoffMarginMin`. |
| M-14 | Recomendación | Entre las no descartadas, por los objetivos del perfil en su orden, usando los medibles: `MeetCutoffs` (cumplimiento mayor), `ShortenTravel` (distancia menor), `BalanceWorkload` (menor diferencia entre el operario más y el menos cargado); los demás no se miden. Desempate: minutos totales, luego `groupSize` menor. Sobre los valores ya redondeados. Todas descartadas: `null`. |
| M-15 | Determinismo | Sin azar ni hora del reloj dentro del cálculo (sólo para resolver el conjunto); todo orden lleva desempate total (`Path` ordinal, liberación, id). Redondeo `AwayFromZero`: metros, minutos y porcentajes a 1 decimal. |
| M-16 | Severidades del diagnóstico | Las de §5. |
| M-17 | Listas vacías del operario | `zoneLocationIds` vacío = todas las zonas; `equipmentTypeIds` vacío = todos los tipos. La rebanada 5 no lo fijó; con la lectura contraria, un operario recién agregado no podría recoger nada. |
| M-18 | Auditoría | Ninguna: las dos rutas no cambian nada. `operatorLoad` es una carga hipotética, no la productividad real de una persona, así que no pasa por `TeamProductivityAudit` (que escribiría y rompería «nada queda escrito»). |
| M-19 | Validar el borrador | El mismo camino que guardar (DV-2), incluidas las referencias. |
| M-20 | Dónde corre la compuerta | Guardar con `activate`: después de validar y antes de la transacción. Activar: dentro del candado, después de encontrar la versión; el diagnóstico sólo lee. |
| M-21 | Promedio de 7 días | Se simula cada día por separado (los grupos no cruzan días). Distancia, minutos y `operatorLoad.minutes`: promedio de los días con pedidos; `linesPerHour` y porcentajes: sobre el total. `orders` y `lines`: totales. Un día con la corrida descartada descarta la corrida. |
| M-22 | Índices | Ninguno nuevo; si hace falta con volumen real, `(tenant_id, warehouse_id, released_at)` en una migración aparte (como M-8 de la rebanada 5). |
| M-23 | Equipo del viaje | Equipos utilizables con el modo, ordenados por peso máximo (sin tope primero, luego mayor) y código. Con `RespectEquipmentRestrictions` activa, el primero que cumple: `FloorLevelOnly` (todas las paradas en nivel 1), `NoRackAisles` (ninguna bajo `Aisle` o `Rack`), `NoFragile` (ninguna variante frágil); ninguno cumple: +1 en `rulesBroken`. `RequiresCertifiedOperator` no se evalúa (no hay certificación en el perfil). En `SingleOrder` sin equipo con el modo: a pie, sin tope. `Quantity` del equipo no limita viajes simultáneos. |

## 11. Migración

**Ninguna.** No hay tablas, columnas ni índices nuevos: el diagnóstico y la simulación leen y no guardan. Revisión del `Up`: no aplica
(no hay `Up` nuevo); se le informa así al owner antes del merge.

## 12. Decisiones abiertas de producto

1. **Sentido de circulación de los pasillos.** El contrato propone `aisle_direction_undefined`, pero ninguna rebanada define dónde se
   configura el sentido (¿el editor del plano, rebanada 2?, ¿el perfil?). Sin dato, este spec no emite el código y supone doble sentido
   (DV-1). **No frena esta rebanada.** Si el owner quiere el sentido, es un campo nuevo (contrato nuevo) en el plano o en el perfil.
2. *(Interpretación para revisar, no bloquea)* `cutoff_without_carrier`: con D6 los cortes son horas de la bodega, sin transportadora; se
   leyó como «hay cortes pero ningún pedido del historial trae transportadora» (`Info`). Si el owner quería otra cosa, cambia sólo la regla.

## 13. Pruebas (TDD: RED primero, con evidencia literal)

Filtros del implementador (nunca el gate):
`dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~LayoutRouteIndex|FullyQualifiedName~PickRoutes|FullyQualifiedName~DiagnosisRules|FullyQualifiedName~WarehouseSimulator|FullyQualifiedName~SimulationRecommender|FullyQualifiedName~SimulationDatasets|FullyQualifiedName~IntelligenceErrors"`
y
`dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~OperatingProfileDiagnosis|FullyQualifiedName~OperatingProfileSimulation|FullyQualifiedName~WarehouseIntelligenceReader|FullyQualifiedName~OperatingProfileApiTests"`.

**Unitarias** (`tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/Intelligence/`):

- `IntelligenceErrorsTests`: `BlockedExceptionCarriesTheFindings`, `TooLargeCarriesTheLimits`.
- `LayoutRouteIndexTests`: `ABinTakesItsPositionAlongTheRotatedLongAxis`, `AFloorBinTakesTheElementCenter`,
  `ALocationWithoutElementUpTheTreeIsOffRoute`, `TheDepotIsThePackingStationThenADockThenTheCorner`.
- `PickRoutesTests`: `PathVisitsInOrdinalPathOrder`, `SShapeTraversesEveryVisitedAisleEndToEndAlternating`,
  `TwoOptNeverLengthensTheNearestNeighbourTour`, `DistanceIsRectilinearAndRoundTripFromTheDepot`, `TiesBreakByPathSoTheResultIsStable`.
- `DiagnosisRulesTests`: uno por fila de §5 (dispara y no dispara), `ACompleteAndCoherentProfileHasNoFindings`,
  `AnIdThatNoLongerExistsIsIgnored`, `BlockingIsTrueOnlyWithABlockingFinding`, `FindingsComeInTheAgreedOrder`.
- `WarehouseSimulatorTests`: `TheBaselineIsOneOrderPerTripByPath`, `UrgentOrdersGoAlone`, `GroupsNeverMixCutoffsWhenTheRuleIsOn`,
  `CapacitySplitsTripsAndAnUnsplittableOrderBreaksTheRule`, `AZoneWithoutQualifiedOperatorBreaksTheRuleAndDiscardsTheRun`,
  `AGroupLargerThanTheSortingPositionsIsDiscarded`, `BatchWithoutEquipmentForTheModeIsDiscarded`,
  `SingleOrderIgnoresGroupSizes`, `CutoffComplianceUsesTheMargin`, `OperatorLoadListsEveryOperatorEvenAtZero`,
  `NoCutoffsGiveNullCompliance`, `TheSameInputGivesTheSameOutput` (dos corridas, igualdad de valor).
- `SimulationRecommenderTests`: `TheFirstMeasurableGoalDecides`, `TiesGoToFewerMinutesThenTheSmallerGroup`,
  `DiscardedRunsAreNeverRecommended`, `SevenDaysAverageDistanceAndMinutesOverDaysWithOrders`.
- `SimulationDatasetsTests`: `YesterdayIsTheLocalDayBeforeToday`, `TheSevenDaysEndYesterday`, `PeakLooksAtTheThirtyDaysEndingYesterday`.

**Integración** (`tests/Modules/Wms/Modules.Wms.IntegrationTests/`). La siembra del plano se saca de `WarehouseLayoutApiTests` a un helper
compartido (`LayoutTestSupport.ArrangePlanAsync`); los pedidos se siembran como en `OperatingProfileFactsApiTests` (`OutboundOrder.Release`),
más su `Pick` con líneas en ubicaciones del plano.

- `WarehouseIntelligenceReaderTests`: `TheReaderReadsTheMigratedSchema` (amarra los nombres de columna), `CancelledOrdersLinesAndTasksDoNotCount`,
  `ThePeakDayIsCountedInTheWarehouseZone`.
- `OperatingProfileDiagnosisApiTests`: `ACompleteAndCoherentProfileAnswersNoFindings` (criterio 4),
  `SortingWithoutZoneIsBlockingOnStepFive`, `PickLocationsOutsideTheLayoutAreAWarning`, `AnInvalidDraftIs422InvalidWithItsPath`,
  `WithoutReadPermissionIs403`, `AnotherTenantsWarehouseIs403`, `DiagnosisWritesNothing` (criterio 5: cuenta filas de
  `operating_profile_versions`, `tasks`, `operation_receipts` y la auditoría antes y después).
- `OperatingProfileSimulationApiTests`: `AWarehouseWithoutLayoutIs422NoLayout` (criterio 3), `ALayoutThatCoversNoOrderIs422NoLayout`,
  `AnEmptyDatasetIs422NoHistory`, `MoreThanTheCapIs422TooLargeWithItsLimits`, `TheSameRequestTwiceGivesTheSameBody` (criterio 1),
  `EveryRunHasZeroRulesBrokenOrIsDiscardedWithItsReasons` (criterio 2), `TheBaselineUsesTheSameOrders`,
  `AnUnknownDatasetIs422ValidationFailed`, `SimulationWritesNothing` (criterio 5), `AnotherTenantsWarehouseIs403`.
- `OperatingProfileApiTests` (se amplía): `ActivatingAVersionWithBlockingFindingsIs422AndWritesNothing`,
  `SavingWithActivateAndBlockingFindingsIs422AndAddsNoVersion`, `SavingWithoutActivatingAcceptsBlockingFindings`,
  `ReactivatingTheActiveVersionSkipsTheDiagnosis`; y el ajuste de DV-10.

**Arquitectura:** sin cambios (no hay permiso nuevo ni área nueva; Application no ve EF ni Npgsql).

## 14. Plan de implementación (3 bloques)

Un implementador por bloque, un commit por tarea (conventional commits en inglés, con las líneas `Session:` y `Co-Authored-By:` que
le pase quien lo lanza), una revisión por bloque. El implementador corre sólo los filtros de §13; **nunca el gate**. Rutas absolutas del
worktree.

### Bloque 1: dominio y cálculo puro (sin base)

1. **Códigos, enums y excepciones.** RED de `IntelligenceErrorsTests`; `WarehouseSimulationOptions.cs`, `OperatingProfileDiagnosis.cs`,
   `OperatingProfileBlockedException.cs`, `SimulationTooLargeException.cs`, `WmsErrorCodes.cs`.
   Commit: `feat(wms): diagnosis and simulation codes, options and errors`.
2. **Geometría.** RED de `LayoutRouteIndexTests`; `LayoutRouteIndex.cs`. Commit: `feat(wms): route index over the warehouse layout`.
3. **Rutas.** RED de `PickRoutesTests`; `PickRoutes.cs`. Commit: `feat(wms): path, s-shape and shortest pick routes`.
4. **Reglas del diagnóstico.** RED de `DiagnosisRulesTests`; `DiagnosisRules.cs`. Commit: `feat(wms): operating profile diagnosis rules`.
5. **Simulador.** RED de `WarehouseSimulatorTests`; `SimulationAssumptions.cs`, `WarehouseSimulator.cs`.
   Commit: `feat(wms): deterministic picking strategy simulator`.
6. **Recomendación y conjuntos.** RED de `SimulationRecommenderTests` y `SimulationDatasetsTests`; `SimulationRecommender.cs`,
   `SimulationDatasets.cs`. Commit: `feat(wms): simulation datasets and recommended group size`.

### Bloque 2: lecturas, casos de uso y rutas

1. **Lector.** `IWarehouseIntelligenceReader.cs`, `WarehouseIntelligenceReader.cs`, registro; RED → GREEN de
   `WarehouseIntelligenceReaderTests`. Commit: `feat(wms): warehouse intelligence history reader`.
2. **Validador del borrador.** Extraer `OperatingProfileDraftValidator.cs` de `SaveOperatingProfileVersion.cs` (sin cambiar orden ni
   códigos) y registrarlo; las pruebas de guardar de la rebanada 5 siguen verdes (filtro `OperatingProfileApiTests`).
   Commit: `refactor(wms): share operating profile draft validation`.
3. **Diagnóstico.** `IntelligenceDtos.cs`, `OperatingProfileDiagnostician.cs`, `DiagnoseOperatingProfile.cs`, ruta en
   `OperatingProfileEndpoints.cs`, handler en `QepServiceCollectionExtensions.cs`; helper `LayoutTestSupport` extraído de
   `WarehouseLayoutApiTests`; RED → GREEN de `OperatingProfileDiagnosisApiTests`. Commit: `feat(wms): operating profile diagnosis endpoint`.
4. **Simulación.** `SimulateOperatingProfile.cs` (query, validador, handler), ruta, handler; RED → GREEN de
   `OperatingProfileSimulationApiTests`. Commit: `feat(wms): picking strategy simulation endpoint`.

### Bloque 3: compuerta de activación y cierre

1. **Compuerta.** `SaveOperatingProfileVersion.cs` y `ActivateOperatingProfileVersion.cs` (§3.3, M-20); ajuste de DV-10; RED → GREEN de
   los cuatro casos nuevos de `OperatingProfileApiTests`. Commit: `feat(wms): block activating a profile with blocking findings`.
2. **Cierre.** Regla nueva al final de `.claude/rules/wms.md` (las dos rutas son `IQuery` y nunca escriben ni auditan; el simulador es
   puro y determinista, todo orden con desempate total; la compuerta corre el diagnóstico al activar y sobre el perfil guardado tolera ids
   borrados; `WarehouseIntelligenceReader` lee `outbound_orders`, `tasks`, `task_lines` y `variant_profiles` por nombre de columna;
   `aisle_direction_undefined` no se emite hasta que exista el sentido de pasillo; la convención `x, z` de §8). `dotnet build src/Api` sin
   pipe; `git diff --cached` sin mojibake. Commit: `docs(wms): diagnosis and simulation rules`.

`docs/estado.md` y su registro los toca quien mergea, en `develop`. El comentario de cierre nombra DV-1 a DV-10 y la decisión abierta de §12,
y comenta en <https://trello.com/c/PvJOvNzc> el contrato verificado en el código.

## 15. Archivos que se tocan

- **Domain** (`src/Modules/Wms/Modules.Wms.Domain/`): `Warehousing/WarehouseSimulationOptions.cs`, `Warehousing/OperatingProfileDiagnosis.cs`,
  `Warehousing/OperatingProfileBlockedException.cs`, `Warehousing/SimulationTooLargeException.cs` (nuevos); `WmsErrorCodes.cs`.
- **Application** (`src/Modules/Wms/Modules.Wms.Application/Warehousing/`): `OperatingProfileDraftValidator.cs` y `Intelligence/` (12
  nuevos, §4.2); `SaveOperatingProfileVersion.cs`, `ActivateOperatingProfileVersion.cs`.
- **Infrastructure:** `Persistence/WarehouseIntelligenceReader.cs` (nuevo); `WmsInfrastructureExtensions.cs`.
- **Api:** `OperatingProfileEndpoints.cs`.
- **Bootstrapper:** `QepServiceCollectionExtensions.cs` (dos handlers).
- **Pruebas:** 7 archivos unitarios nuevos; integración: `WarehouseIntelligenceReaderTests.cs`, `OperatingProfileDiagnosisApiTests.cs`,
  `OperatingProfileSimulationApiTests.cs`, `LayoutTestSupport.cs` (nuevos), `WarehouseLayoutApiTests.cs` (usa el helper),
  `OperatingProfileApiTests.Activate.cs` y `OperatingProfileApiTests.Save.cs`.
- **Reglas:** `.claude/rules/wms.md`.

Ni migración, ni `WarehouseLayoutReadStore.cs`, ni `tests/ArchitectureTests/`.

## 16. Al desplegar

Sin corte: no hay migración. Activar un perfil empieza a leer el historial de 90 días y el plano (unas cinco consultas más dentro del
candado de activar). Un pod viejo durante el despliegue activa sin compuerta: aceptable (activar no cambia la operación, D4).

Risk: medio. Sin migración ni permisos nuevos y las dos rutas sólo leen; el riesgo está en el cambio de comportamiento de activar (un perfil
que antes se activaba puede responder 422) y en que las cifras de la simulación son un modelo aproximado (M-1, M-5) que la pantalla debe
presentar como comparación entre estrategias, no como metros o minutos reales.
