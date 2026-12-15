# WMS plano: el aviso «ubicaciones fuera del plano» no cuenta las ubicaciones del sistema

- Tarjeta: [backend] WMS plano: el aviso «ubicaciones fuera del plano» no debe contar las ubicaciones del sistema (HANDLING y
  GENERAL). <https://trello.com/c/jJ9vkX4q>
- Rama: `feature/wms-plano-fuera-del-plano-sistema`
- Prototipo: no aplica (backend)
- Necesidad: no aplica (bug reportado por el owner el 2026-12-08)
- Clase: normal

## 1. Qué y por qué

**Pedido (copia de la tarjeta).** En el paso 1 del asistente (`/wms/warehouses/{id}/intelligence/setup`) sale «N ubicaciones
fuera del plano» contando ubicaciones que el usuario no creó ni puede atar al plano.

**Verificado en el código** (re-verificado al escribir este spec):

- `OperatingProfileLayoutSummarizer.Summarize` (`src/Modules/Wms/Modules.Wms.Application/Warehousing/OperatingProfileLayoutSummarizer.cs:52`)
  calcula `outside = locations.Count(LayoutBinProjector.IsDrawableLeaf) - leaves.Count`: toda hoja dibujable (no virtual, `Bin` o
  `Dock`) que no cuelga de un elemento del plano.
- `Warehouse.Create` llama `InsertHandling` (`Warehouse.cs:122`, `:443`): `HANDLING` es un `Bin` en la raíz, rol `Handling`, físico.
  `Warehouse.EnsureGeneralLocation` (`Warehouse.cs:199`) crea `GENERAL`: `Bin` en la raíz, rol `Storage`, físico. La llaman
  `SetPrincipalWarehouse` y `PrincipalWarehouseProvisioner`.
- Ninguna de las dos se puede atar: `LayoutElementLocations.Accepts` sólo acepta `Rack`→`Rack`, `Zone`→`Zone`, `Dock`→`Dock` y
  `Station`→`Bin` con rol `Packing`; y como cuelgan de la raíz, no tienen ancestro que atar. Siempre caen en `outside`.
- `LocationDtoMapper.ToScannable` y `WarehouseDtoMapper` ya excluyen `HandlingLocationId` **por identidad**, no por código.
- El summarizer es puro y recibe `LayoutLocationFact` de `IWarehouseLayoutReadStore.ListLocationsAsync`, que no trae qué ids son del
  sistema: hoy no tiene cómo saberlo.

**Contrato.** `GET /api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/operating-profile`, permiso `wms.intelligence.read`, **sin
cambio de forma**. En `layout.pending[]`, la clave `LocationsOutsideLayout` cuenta sin `HandlingLocationId` ni `GeneralLocationId` de la
bodega (por identidad). Si queda en 0, el aviso no viaja (ya es así: `PendingOf` sólo lo agrega con `outside > 0`). Sin errores nuevos.
Guardar y activar responden el mismo `layout` porque los compone el mismo `OperatingProfileComposer`.

**No cambia:** textos, severidad, orden de avisos, los demás conteos de `layout` (`locations`, `locationsByRole`, etc.),
`/layout/bins`, la anomalía `BinsOffLayout` y el diagnóstico de picking fuera del plano.

**Recomendación aceptada de la tarjeta:** se excluyen las dos; un `Bin` o `Dock` creado por el usuario (incluido el muelle de recepción
`REC-01`) sigue contando.

**Criterios de aceptación:**

1. Una bodega recién creada y hecha principal (con `HANDLING` y `GENERAL`), cuyo plano ata la zona de recepción, **no** trae el aviso
   `LocationsOutsideLayout`. (Sin plano no lo trae ya hoy; sin atar la zona de recepción, `REC-01` sigue contando por el criterio 5.)
2. `GENERAL` (el id de `GeneralLocationId`) no cuenta como fuera del plano.
3. `HANDLING` (el id de `HandlingLocationId`) no cuenta como fuera del plano.
4. Un `Bin` o un `Dock` creado por el usuario y fuera del plano sí cuenta.
5. El muelle de recepción (`REC-01`) fuera del plano sigue contando.
6. La anomalía `BinsOffLayout` queda intacta.

## 2. Diseño

**Capa y módulo:** módulo `Wms`, capa `Application` (summarizer y composer) más un método nuevo en el puerto de lectura
`IWarehouseLayoutReadStore`, implementado en `Infrastructure` (`WarehouseLayoutReadStore`). Sin migración, sin dominio nuevo, sin ruta
nueva.

**Patrón del repo:** el «read store» del plano (`IWarehouseLayoutReadStore`: SQL sin rastreo, una consulta por conjunto, acotada a
tenant y bodega) alimenta a un componedor puro (`OperatingProfileLayoutSummarizer`), y la regla `.claude/rules/wms.md` (bullet del
`layout` del perfil operativo) manda que todo conteo o aviso del `layout` viva ahí y no en un handler. La exclusión por identidad copia la
de `LocationDtoMapper.ToScannable` (`location.Id != warehouse.HandlingLocationId`).

**Cambio:**

1. `IWarehouseLayoutReadStore.ListSystemLocationIdsAsync(Guid tenantId, Guid warehouseId, CancellationToken)` →
   `Task<IReadOnlyList<Guid>>`: los `HandlingLocationId` y `GeneralLocationId` no nulos de la bodega, en una consulta `AsNoTracking`
   sobre `dbContext.Warehouses` filtrada por `TenantId` e `Id`. Bodega inexistente o de otro tenant: lista vacía.
2. `OperatingProfileLayoutSummarizer.Summarize` recibe un parámetro nuevo `IReadOnlyCollection<Guid> systemLocationIds`. `outside` pasa a
   ser: hojas dibujables cuyo id no está entre las hojas proyectadas (`leaves`) **ni** en `systemLocationIds`. Se cuenta por conjunto de
   ids, no restando, para que una ubicación del sistema nunca reste dos veces. Nada más del método cambia: `leaves`, `locations`,
   `locationsByRole`, `NoLocationsInLayout` y demás siguen saliendo de `LayoutBinProjector` igual que hoy.
3. `OperatingProfileComposer.ComposeAsync` lee `ListSystemLocationIdsAsync` junto a las otras lecturas del plano y se lo pasa a
   `Summarize`.

**Términos:** `docs/glosario.md` no define «plano», «ubicación del sistema», `HANDLING` ni `GENERAL`; se usan los nombres del código:
hoja dibujable (`IsDrawableLeaf`), elemento del plano (`LayoutElementDto`), `HandlingLocationId`, `GeneralLocationId`, aviso
(`OperatingProfileLayoutPendingKey`).

**Alternativas descartadas:**

- **Excluir por código (`HANDLING`, `GENERAL`) o por rol en el summarizer** (el camino corto: no toca el puerto ni el composer). Se
  descarta: el código puede ser `GENERAL-1`/`HANDLING-1` y el usuario puede tener un `Bin` llamado así; el rol `Storage` de `GENERAL` es
  el mismo de cualquier bin del usuario. El repo reconoce estas ubicaciones por identidad (`LocationDtoMapper`, `DeliverTask`,
  `Warehouse.UpdateLocation`/`RemoveLocation`). La tarjeta lo pide así. Sin línea «Atajo aprobado», no se toma.
- **Excluir los `Bin` de la raíz.** Mismo problema: es una inferencia de forma, no de identidad, y mañana otra ubicación del sistema o un
  backfill podría vivir en la raíz con otro sentido.
- **Agregar `IsSystem` a `LayoutLocationFact`.** Toca un registro que comparten el visor, la reubicación, `ListStationLocations` y sus
  pruebas, y el filtro sólo lo necesita este aviso; además arrastraría la tentación de filtrarlo en `/layout/bins` o en `BinsOffLayout`,
  que no deben cambiar.
- **Cargar el agregado con `IWarehouseRepository.GetAsync` en el composer.** Trae el árbol entero rastreado para leer dos ids, y el
  composer también corre dentro de la transacción de guardar y activar. El puerto de lectura del plano es el lugar.
- **Filtrar en `LayoutBinProjector.IsDrawableLeaf`.** Cambiaría `/layout/bins`, `BinsOffLayout` y el diagnóstico, que la tarjeta deja
  fuera.

## 3. Código a imitar

- `src/Modules/Wms/Modules.Wms.Application/Warehousing/LocationDtoMapper.cs` (`ToScannable`): excluye `HANDLING` por identidad
  (`location.Id != warehouse.HandlingLocationId`), con el comentario que explica por qué no por código.
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WarehouseLayoutReadStore.cs` (`GetLayoutUpdatedAtAsync`): lectura de una
  proyección chica, `AsNoTracking`, `Where` por tenant y bodega, `SingleOrDefaultAsync`. El método nuevo sigue esa forma.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/OperatingProfileLayoutSummarizerTests.cs` y
  `tests/Modules/Wms/Modules.Wms.IntegrationTests/OperatingProfileLayoutApiTests.cs`: forma de las pruebas nuevas (helper `Loc`,
  `Layout`, `Keys`; en integración `ArrangePlanAsync`, `ReadProfileAsync`, `PendingKeysOf` y la siembra del plano por SQL de
  `LayoutTestSupport`).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (los ids y rutas existen); la autoridad es el código.
- `CLAUDE.md` § Convenciones del backend: API como BFF (el aviso que la pantalla no puede corregir no debe viajar); aislamiento de tenant
  (el método nuevo recibe `tenantId` y filtra por él).
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición, nunca con `Set-Content` (mojibake en los textos acentuados
  de las pruebas).
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias e integración **filtrada por nombre**, nunca el gate; motor Kiri
  con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/wms.md`, bullet «El `layout` del perfil operativo lo arma sólo `OperatingProfileLayoutSummarizer`, desde
  `LayoutBinProjector`»: el cambio va en el summarizer; «estar en el plano» sigue siendo `IsDrawableLeaf` más un elemento propio o de un
  ancestro.
- `.claude/rules/wms.md`, bullet «`layout/products` y `layout/bins?variantId=` comparten la regla de «qué hay en el plano» por
  `LayoutBinProjector`»: no se toca el projector.
- `.claude/rules/pruebas-y-entorno-local.md`: harness de integración y siembra.

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/IWarehouseLayoutReadStore.cs` | Declara `ListSystemLocationIdsAsync` con su `<summary>` (por qué existe: las ubicaciones del sistema no se atan al plano). |
| `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WarehouseLayoutReadStore.cs` | Implementa `ListSystemLocationIdsAsync`: una consulta sin rastreo sobre `Warehouses`, por tenant y bodega, devuelve los dos ids no nulos. |
| `src/Modules/Wms/Modules.Wms.Application/Warehousing/OperatingProfileLayoutSummarizer.cs` | Parámetro `systemLocationIds`; `outside` por conjunto de ids excluyendo hojas en el plano y del sistema; comentario del motivo. |
| `src/Modules/Wms/Modules.Wms.Application/Warehousing/OperatingProfileComposer.cs` | Lee los ids del sistema y los pasa a `Summarize`. |
| `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/OperatingProfileLayoutSummarizerTests.cs` | Helper `Summarize` con `systemLocationIds` opcional (por defecto `[]`); pruebas nuevas de los criterios 2 a 5. |
| `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/RelocationSnapshotLoaderTests.cs` | `FakeStores` implementa el método nuevo (devuelve `[]`; la reubicación no lo llama). Sólo para que compile. |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/OperatingProfileLayoutApiTests.cs` | Pruebas nuevas por la API de los criterios 1, 4 y 5 con `HANDLING` y `GENERAL` reales. |
| `.claude/rules/wms.md` | En el bullet del `layout` del perfil operativo, una frase: `LocationsOutsideLayout` excluye `HandlingLocationId` y `GeneralLocationId` por identidad, con los ids de `ListSystemLocationIdsAsync`; no se filtra por código ni en el projector. |

No se modifican: `LayoutBinProjector.cs`, `RelocationMetricsCalculator.cs`, `RelocationSnapshotLoader.cs`, `OperatingProfileLayoutTexts.cs`,
los DTO. La prueba existente `AWarehouseWithAPlanReadsWhatTheVisorCounts` sigue verde sin tocarla: su `anyOutside` sigue siendo verdadero
por `REC-01`, que el plano sembrado no ata.

## 6. Pasos

Un solo bloque, un implementador. Cada paso es un commit.

**Paso 1: el summarizer excluye los ids del sistema (criterios 2 a 5).**

- RED (compilación; la evidencia es la salida del build, sin contenedores). En `OperatingProfileLayoutSummarizerTests`, el helper
  `Summarize` recibe `IReadOnlyCollection<Guid>? systemLocationIds = null` y lo pasa (`?? []`) al summarizer. Pruebas nuevas, todas con
  una zona atada que contiene un `Bin` de rol `Packing` (para aislar el aviso):
  - `TheGeneralLocationDoesNotCountAsOutsideTheLayout`: un `Bin` en la raíz `GENERAL`, rol `Storage`, cuyo id va en
    `systemLocationIds` → `Keys(summary)` no contiene `LocationsOutsideLayout`.
  - `TheHandlingLocationDoesNotCountAsOutsideTheLayout`: igual con `HANDLING`, rol `Handling` → sin `LocationsOutsideLayout`.
  - `ALocationIsSystemByIdNotByCode`: un `Bin` en la raíz con código `GENERAL` cuyo id **no** va en `systemLocationIds`, más el
    verdadero `GENERAL` y `HANDLING` en la lista → texto exacto `"1 ubicación fuera del plano"`.
  - `UserBinsAndDocksOutsideTheLayoutStillCount`: con `HANDLING` y `GENERAL` del sistema, más un `Bin` de usuario en una zona sin atar
    y un `Dock` de usuario en la raíz sin atar → `"2 ubicaciones fuera del plano"`, severidad `Warning`.
  - `TheReceivingDockOutsideTheLayoutStillCounts`: zona `RECEPCION` (rol `Receiving`) sin atar con el `Dock` `REC-01`, más los dos del
    sistema → `"1 ubicación fuera del plano"`.
  - Falla porque `Summarize` no acepta el cuarto argumento (CS1501).
- GREEN: parámetro `IReadOnlyCollection<Guid> systemLocationIds` en `Summarize` (con `ArgumentNullException.ThrowIfNull`); `outside` =
  `locations.Count(l => IsDrawableLeaf(l) && !onLayout.Contains(l.Id) && !system.Contains(l.Id))` con `onLayout` = ids de `leaves`.
  Para que compile la solución, `OperatingProfileComposer` pasa `[]` en este paso (el paso 2 le pone los ids reales). Corre
  `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~OperatingProfileLayoutSummarizerTests"`: las nuevas
  y las existentes en verde.

**Paso 2: el composer lee los ids reales por el puerto (criterios 1, 4 y 5 de punta a punta).**

- RED (integración, filtrada por nombre). En `OperatingProfileLayoutApiTests`:
  - `AFreshPrincipalWarehouseWithItsReceivingZoneOnThePlanHasNoLocationsOutside`: crea la bodega por la API, la hace principal
    (`PUT …/warehouses/{id}/principal`, que crea `GENERAL`), siembra el plano por SQL como `LayoutTestSupport` con un elemento `Zone`
    atado a la zona de recepción (`LocationCodes.ReceivingZone`, leída de `ListLocationsAsync`) → `PendingKeysOf(layout)` no contiene
    `LocationsOutsideLayout`. Antes del cambio trae `"2 ubicaciones fuera del plano"`.
  - `UserLocationsAndTheReceivingDockOutsideThePlanStillCount`: `ArrangePlanAsync`, la bodega hecha principal, una zona de usuario sin
    atar con un `Bin` y un `Dock` de usuario en la raíz sin atar (por la API de ubicaciones) → el aviso existe con texto exacto
    `"3 ubicaciones fuera del plano"` (`REC-01`, el `Bin` y el `Dock`). Antes del cambio dice `"5 …"`.
  - Falla porque el composer todavía pasa `[]`. Comando:
    `dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~AFreshPrincipalWarehouseWithItsReceivingZoneOnThePlanHasNoLocationsOutside|FullyQualifiedName~UserLocationsAndTheReceivingDockOutsideThePlanStillCount" -e DOCKER_HOST=npipe://./pipe/kiri`.
- GREEN: `ListSystemLocationIdsAsync` en el puerto y en `WarehouseLayoutReadStore`; `FakeStores` lo implementa con `[]`;
  `OperatingProfileComposer` lo llama y lo pasa a `Summarize`. Mismo comando en verde, y además
  `--filter "FullyQualifiedName~OperatingProfileLayoutApiTests"` (la clase es chica: 7 pruebas) para ver que
  `AWarehouseWithAPlanReadsWhatTheVisorCounts` y `SaveAndActivateRespondTheSameLayoutAsTheReading` siguen verdes.

**Paso 3: `BinsOffLayout` intacta (criterio 6) y regla documentada.**

- Sin prueba nueva: el cambio no toca `LayoutBinProjector` ni `RelocationMetricsCalculator`. Evidencia: `git diff develop --stat` no los
  nombra, y `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~RelocationMetricsCalculatorTests|FullyQualifiedName~LayoutBinProjectorTests|FullyQualifiedName~RelocationSnapshotLoaderTests"`
  en verde sin modificarlas (salvo el `FakeStores` del paso 2).
- La frase en `.claude/rules/wms.md`, en un commit `docs(rules):`.

## 7. Atajos prohibidos

- Reconocer `HANDLING` o `GENERAL` por código (`"HANDLING"`, `"GENERAL"`, `StartsWith`) o por rol.
- Filtrar en `LayoutBinProjector.IsDrawableLeaf` o en `Project`: cambia `/layout/bins`, `locations`, `BinsOffLayout` y el diagnóstico.
- Calcular la exclusión en `OperatingProfileComposer` o en un handler restando del conteo: el aviso lo arma sólo el summarizer
  (`.claude/rules/wms.md`).
- Cargar el agregado `Warehouse` (rastreado y con todo el árbol) para leer dos ids.
- Restar `systemLocationIds.Count` de `outside` sin comprobar que el id está entre las hojas dibujables fuera del plano: un id nulo o de
  otra bodega restaría de más.
- Pruebas que calculan el número esperado con la misma fórmula del código: los conteos esperados son literales del texto (`"1 ubicación
  fuera del plano"`, `"3 ubicaciones fuera del plano"`).
- Correr el gate (`test-feature.ps1`) o la clase de integración entera fuera del paso 2.

## 8. Lo que queda al criterio del implementador

- El nombre exacto del método del puerto (`ListSystemLocationIdsAsync` es la propuesta) y si devuelve `IReadOnlyList<Guid>` o
  `IReadOnlyCollection<Guid>`, siempre que la consulta sea una sola, sin rastreo y filtrada por tenant.
- Si el parámetro de `Summarize` es `IReadOnlyCollection<Guid>` o `IReadOnlySet<Guid>`.
- Los códigos y nombres de las ubicaciones de usuario en las pruebas, y si la siembra del plano del paso 2 se extrae a un helper de
  `LayoutTestSupport` (sólo si lo reutilizan las dos pruebas).
- La redacción del comentario en el summarizer y de la frase en `.claude/rules/wms.md`.
