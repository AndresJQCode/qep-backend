# WMS perfil operativo: resumen del plano de la bodega para el paso 1 del asistente

Tarjeta `[backend]` de Lulo CRM: <https://trello.com/c/O3mBBexo>. Rama `feature/wms-resumen-plano-perfil`, desde `develop` `994432a5d`.
Viene de la DA-3 de <https://trello.com/c/nnkDCVPo> (aprobada por el owner el 2026-12-07). Se apoya en el perfil operativo
(`2026-12-07-wms-perfil-operativo-design.md`), en el plano (`2026-12-06-wms-plano-bodega-design.md`) y en el diagnóstico
(`2026-12-07-wms-diagnostico-simulacion-design.md`, DV-1: no hay sentido de circulación guardado).

## 1. Qué y por qué

Pedido literal de la tarjeta:

> «[backend] WMS perfil operativo: resumen del plano de la bodega para el paso 1 del asistente»
>
> **Qué y por qué.** El paso 1 del asistente muestra «Lo que QEP leyó del plano», el estado del plano de cada bodega y «Lo que falta o
> conviene revisar». El contrato no trae nada de eso y contar el plano en el navegador está prohibido. Hoy la pantalla dibuja sólo
> «Dimensiones». Viene de https://trello.com/c/nnkDCVPo (DA-3, aprobada por el owner el 2026-12-07).
>
> **Estado: por construir.** El contrato actual está en `develop` de qep-backend (merge `062f2a97c`). El frontend no espera esta tarjeta.
>
> **Fuente** (qep-frontend, `develop`): `docs/superpowers/specs/2026-12-06-warehouse-studio-ui/maqueta/Asistente.dc.html`, líneas 519-528,
> y capturas `asistente-01` y `asistente-01b`.
>
> **Contrato propuesto** (campo nuevo y opcional en `GET /api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/operating-profile`,
> permiso `wms.intelligence.read`, sin rutas ni permisos nuevos):
> - `layout`: estado del plano (completo o incompleto), dimensiones, número de zonas, pasillos y estanterías, niveles máximos, ubicaciones
>   totales y por tipo, conexiones entre pasillos, sentido de circulación (nulo si el plano no lo define).
> - `layout.pending[]`: lo que falta o conviene revisar, cada uno con clave y texto.
> - Si es útil para el aviso «El plano cambió desde la versión N»: la versión del plano con que se guardó la versión activa.
> - Lo que no cambia: el resto de la respuesta, `profile` y los errores.
>
> **Decisiones pendientes del owner:** ninguna. Recomendación: entregar sólo lo que el plano guarda hoy y omitir lo que no exista (el
> frontend no dibuja lo ausente); el estado por bodega de la lista del paso 1 puede ir en el mismo `layout` de cada bodega consultada.

Verificado en `develop` `994432a5d` (y en `qep-frontend`, rama `develop`):

- El plano guarda edificio (`WidthM`, `LengthM`, `HeightM`), `Version`, `UpdatedAt` y elementos `Rack`, `Zone`, `Dock` y `Station` con
  `LocationId` opcional, `Levels` y `Positions` (`WarehouseLayout.cs:4-66`, `:318-354`). Los pasillos **no** son elementos: son ubicaciones
  `Aisle` (`LocationKind.cs`; `LayoutDtos.cs:78-81`).
- **No** guarda conexiones entre pasillos ni sentido de circulación: ningún campo en `WarehouseLayout`, `LayoutElement` ni en el perfil; el
  diagnóstico ya lo registró (`aisle_direction_undefined` declarado y no emitido, DV-1 de `2026-12-07-wms-diagnostico-simulacion-design.md`;
  `.claude/rules/wms.md`, bullet «Diagnóstico y simulación»). Las rutas suponen doble sentido.
- `OperatingProfileVersion` **no** guarda la versión del plano (`OperatingProfileVersion.cs`, `OperatingProfileModel.cs`); sí guarda
  `CreatedAt`, y el plano guarda `UpdatedAt`, que sube con la versión en cada cambio (`WarehouseLayout.Bump`).
- El modelo no tiene los «tipos» de la maqueta (Estante, Palé, Piso, Especial): una ubicación tiene `LocationKind` y `LocationRole`.
- Qué es «estar en el plano» ya lo decide `LayoutBinProjector.Project`: una hoja no virtual `Bin`/`Dock` con un elemento propio o de un
  ancestro (`LayoutBinProjector.cs:60-168`); una ubicación sin elemento está fuera de ruta (`LayoutRouteIndex.cs`, `DiagnosisRules.cs:80-97`).
  El punto de partida de los recorridos es la primera hoja `Packing` del plano, si no un `Dock` del plano, si no la esquina
  (`LayoutRouteIndex.DepotOf`).
- La maqueta (`Asistente.dc.html:519-528`) dibuja, por bodega, «Plano completo/incompleto»; en «Lo que QEP leyó del plano»: Dimensiones,
  Zonas, Pasillos, Estanterías, Niveles («Hasta 5»), Ubicaciones, Tipos de ubicación, Conexiones y Sentido de circulación; el aviso «El
  plano cambió desde la versión 2 de este perfil» (línea 129); y la lista «Lo que falta o conviene revisar» con título, descripción y color
  (líneas 952-956). `asistente-01b` muestra la bodega bloqueada: «tiene 1 zona dibujada y ningún pasillo, estantería ni ubicación».

**Criterios de aceptación** (derivados del contrato propuesto; la tarjeta no los trae):

1. `GET …/warehouses/{warehouseId}/operating-profile` trae `layout` **siempre** (nunca `null`), con la forma exacta de §2.4. `active`,
   `versions`, `catalogs`, los permisos y los errores (403 por tenant, bodega ajena, WMS apagado o sin `wms.intelligence.read`) no cambian.
2. Bodega sin plano: `status: "Incomplete"`, `version: 0`, `changedSinceActive: false`, `building: null`, los cinco conteos de elementos y
   `locations` en 0, `maxLevels: null`, `locationsByRole` con los 12 roles en 0, y `pending` = `[NoLayout]` y nada más.
3. Bodega con plano: `building` son las medidas guardadas; `zones`, `racks`, `docks` y `stations` cuentan los elementos de ese `kind`;
   `aisles` cuenta las ubicaciones `Aisle` no virtuales con al menos una hoja en el plano; `locations` cuenta las hojas en el plano y es
   igual a `totals.all` de `GET …/layout/bins` para la misma bodega; `locationsByRole` reparte esas mismas hojas por `LocationRole` y suma
   `locations`; `maxLevels` es el mayor nivel de esas hojas (`null` si no hay ninguna).
4. `status` es `"Complete"` si y sólo si ningún `pending` es `Blocking` (hay plano y al menos una ubicación en él); si no, `"Incomplete"`.
5. `pending` trae, en el orden de §2.4 y con sus textos exactos, sólo los avisos cuya condición se cumple: `NoLayout`,
   `NoLocationsInLayout`, `LocationsOutsideLayout`, `UnlinkedRacks`, `BlockedLocations`, `NoPackingStation`.
6. `changedSinceActive` es `true` si y sólo si hay versión activa, hay plano y el plano se modificó después de guardar esa versión
   (`warehouse_layouts.updated_at > operating_profile_versions.created_at` de la activa).
7. `POST …/operating-profile/versions` y `POST …/versions/{number}/activate` responden el mismo `layout` que la lectura (los arma el mismo
   `OperatingProfileComposer`); repetir el guardado con la misma `Idempotency-Key` devuelve la respuesta guardada (sin recalcular).
8. Sin rutas, permisos, códigos de error ni migraciones nuevos. Conexiones y sentido de circulación **no** viajan (DV-1).

Prototipo: `qep-frontend` › `develop` › `docs/superpowers/specs/2026-12-06-warehouse-studio-ui/maqueta/Asistente.dc.html` (líneas 519-528,
129-151 y 952-956) y capturas `capturas/asistente-01-bodega.png` y `capturas/asistente-01b-bodega-sin-plano.png`.

Necesidad: https://trello.com/c/hBOTq8Oo

## 2. Diseño

### 2.1 Piezas, capa y patrón

| Pieza | Capa / archivo | Patrón del repo |
|---|---|---|
| `OperatingProfileLayoutDto` y sus records | Application, archivo nuevo `Warehousing/OperatingProfileLayoutDtos.cs` | records posicionales BFF con el motivo en el comentario (`LayoutDtos.cs`) |
| `OperatingProfileLayoutStatus` y `OperatingProfileLayoutPendingKey` (enums que viajan por nombre) | Application, en `Warehousing/OperatingProfileLayoutSummarizer.cs` | enums de pantalla en Application (`LayoutDisplayState`, `LayoutAttentionKind` en `LayoutDisplayState.cs`) |
| `OperatingProfileLayoutSummarizer.Summarize(...)` | Application, archivo nuevo, `public static`, puro | cálculo puro y testeable (`OperatingProfileFactsCalculator.Calculate`, `LayoutBinProjector.TotalsOf/GroupsOf/AttentionOf`) |
| `OperatingProfileLayoutTexts` | Application, archivo nuevo `Warehousing/OperatingProfileLayoutTexts.cs` | textos en Application, no en Domain (`OperatingProfileCatalogTexts`) |
| `LayoutBinProjector.IsDrawableLeaf` | Application, `Layout/LayoutBinProjector.cs` (extraer el predicado que ya usa `Project`) | reutilizar el helper en vez de duplicar |
| `IWarehouseLayoutReadStore.GetLayoutUpdatedAtAsync` | puerto en Application (`Layout/IWarehouseLayoutReadStore.cs`), implementación en `Infrastructure/Persistence/WarehouseLayoutReadStore.cs` | lecturas sin rastreo acotadas a tenant y bodega del mismo almacén |
| `OperatingProfileComposer.ComposeAsync` arma `layout` | Application, `OperatingProfileComposer.cs` | la composición única que usan lectura, guardar y activar |
| `OperatingProfileDto.Layout` | Application, `OperatingProfileDtos.cs` (sólo el record raíz) | campo aditivo al final del record posicional |

Ningún handler cambia: `GetOperatingProfileHandler`, `SaveOperatingProfileVersionHandler` y `ActivateOperatingProfileVersionHandler` ya
llaman al composer después de autorizar (permiso → bodega del tenant, 403). Ni Domain ni migración: todo sale de lo que ya se guarda.

### 2.2 Cómo se calcula (en `OperatingProfileLayoutSummarizer`)

```csharp
public static OperatingProfileLayoutDto Summarize(
    LayoutDto layout,
    DateTimeOffset? layoutUpdatedAt,
    IReadOnlyList<LayoutLocationFact> locations,
    DateTimeOffset? activeSavedAt);
```

- `hasLayout = layout.Building is not null`.
- Hojas en el plano: `LayoutBinProjector.Project(locations, elementByLocation, new Dictionary<Guid, LayoutStockFact>())` con
  `elementByLocation` armado como en `LayoutRouteIndex.Build` (elementos con `LocationId`; si dos elementos apuntan a la misma ubicación, el
  de menor `Name` ordinal y luego `Id`). Sin saldos: el estado `Blocked` no depende de ellos (`LayoutDisplayStates.Decide` lo decide primero).
- `zones`, `racks`, `docks`, `stations`: `layout.Elements.Count(e => e.Kind == nameof(LayoutElementKind.X))`.
- `aisles`: `LayoutBinProjector.GroupsOf(leaves, locations, elementByLocationDto).ByAisle.Count` (los pasillos no son elementos; el visor
  usa la misma lista).
- `locations`: `leaves.Count`. `maxLevels`: `leaves.Count == 0 ? null : leaves.Max(l => l.Level)`.
- `locationsByRole`: `Enum.GetValues<LocationRole>()` en orden del enum, cada uno con `leaves.Count(l => l.Location.Role == role)`.
- `outside`: `hasLayout ? locations.Count(LayoutBinProjector.IsDrawableLeaf) - leaves.Count : 0`.
- `unlinkedRacks`: elementos `Rack` con `LocationId` nulo.
- `blocked`: `LayoutBinProjector.TotalsOf(leaves).ByDisplayState.Blocked`.
- `hasPacking`: alguna hoja con `Role == LocationRole.Packing`.
- `changedSinceActive`: `activeSavedAt is { } saved && layoutUpdatedAt is { } updated && updated > saved`.
- `status`: `Complete` si ningún `pending` tiene severidad `Blocking`.

El composer arma las entradas: `layouts.GetLayoutAsync`, `layouts.GetLayoutUpdatedAtAsync`, `layouts.ListLocationsAsync` (las tres por
`IWarehouseLayoutReadStore`) y `active?.CreatedAt` de la lista de versiones que ya lee.

### 2.3 Avisos de `pending` (orden fijo = orden del enum; severidad fija por clave, nombres de `DiagnosisSeverity`)

`{n}` se escribe con `n.ToString("N0", CultureInfo.GetCultureInfo("es-CO"))` (separador de miles «.», como la maqueta: «2.199»). Singular
cuando `n == 1`.

| `key` | `severity` | Condición | `text` (n = 1 / n > 1) | `detail` |
|---|---|---|---|---|
| `NoLayout` | `Blocking` | sin plano | «La bodega no tiene plano» | «Dibújala en el editor de bodega. Sin plano, QEP no puede calcular recorridos ni capacidades.» |
| `NoLocationsInLayout` | `Blocking` | hay plano y `locations == 0` | «Ninguna ubicación está en el plano» | «Ata las zonas, estanterías o muelles del plano a sus ubicaciones en el editor de bodega. Sin eso, QEP no puede calcular recorridos ni capacidades.» |
| `LocationsOutsideLayout` | `Warning` | hay plano y `outside > 0` | «1 ubicación fuera del plano» / «{n} ubicaciones fuera del plano» | «No cuelgan de ningún elemento del plano: QEP no las tiene en cuenta para calcular recorridos.» |
| `UnlinkedRacks` | `Warning` | `unlinkedRacks > 0` | «1 estantería sin ubicación» / «{n} estanterías sin ubicación» | «Están dibujadas en el plano pero no atadas a una ubicación del WMS: QEP no sabe qué guardan.» |
| `BlockedLocations` | `Info` | `blocked > 0` | «1 ubicación bloqueada» / «{n} ubicaciones bloqueadas» | «Están bloqueadas en el WMS: el diagnóstico no las cuenta para picking.» |
| `NoPackingStation` | `Info` | `locations > 0` y ninguna hoja `Packing` | «No hay estación de empaque en el plano» | «Los recorridos empiezan y terminan en un muelle del plano o, si no hay, en la esquina del edificio.» |

Cada `detail` es una afirmación verificada en el código: rutas y capacidades sin plano (`LayoutRouteIndex.Build` con `Building` nulo: sin
paradas), fuera de ruta (`LayoutRouteIndex`, `DiagnosisRules` `LocationsOffRoute`), bloqueadas fuera de `pickLocations`
(`DiagnosisRules.cs:31-35`) y el depósito (`LayoutRouteIndex.DepotOf`).

### 2.4 Contrato JSON exacto

Campo nuevo al final de la respuesta de `GET`, `POST …/versions` (201 y su repetición IK) y `POST …/versions/{number}/activate`:

```json
{
  "active": { "…": "sin cambio" },
  "versions": [ "…sin cambio" ],
  "catalogs": { "…": "sin cambio" },
  "layout": {
    "status": "Incomplete",
    "version": 3,
    "changedSinceActive": false,
    "building": { "widthM": 40.000, "lengthM": 60.000, "heightM": 8.500 },
    "zones": 1,
    "aisles": 1,
    "racks": 1,
    "docks": 1,
    "stations": 0,
    "maxLevels": 2,
    "locations": 4,
    "locationsByRole": [
      { "role": "Receiving", "count": 0 },
      { "role": "Storage", "count": 4 },
      { "role": "Picking", "count": 0 },
      { "role": "Shipping", "count": 0 },
      { "role": "Quarantine", "count": 0 },
      { "role": "Returns", "count": 0 },
      { "role": "Transit", "count": 0 },
      { "role": "Adjustment", "count": 0 },
      { "role": "Supplier", "count": 0 },
      { "role": "Customer", "count": 0 },
      { "role": "Handling", "count": 0 },
      { "role": "Packing", "count": 0 }
    ],
    "pending": [
      {
        "key": "LocationsOutsideLayout",
        "severity": "Warning",
        "text": "1 ubicación fuera del plano",
        "detail": "No cuelgan de ningún elemento del plano: QEP no las tiene en cuenta para calcular recorridos."
      }
    ]
  }
}
```

| Campo | Tipo | Nulo | Nota |
|---|---|---|---|
| `status` | string `Complete` \| `Incomplete` | no | regla del criterio 4 |
| `version` | long | no | versión del plano; 0 sin plano (como `LayoutDto.Version`) |
| `changedSinceActive` | bool | no | criterio 6; la pantalla escribe «desde la versión N» con `active.number` |
| `building` | `LayoutBuildingDto` (`widthM`, `lengthM`, `heightM`) | sí, sin plano | reusa el record del visor |
| `zones`, `aisles`, `racks`, `docks`, `stations`, `locations` | int | no | §2.2 |
| `maxLevels` | int | sí, sin hojas en el plano | §2.2 |
| `locationsByRole` | arreglo de `{ role: string, count: int }` | no | 12 entradas siempre, en el orden de `LocationRole`, también en 0 |
| `pending` | arreglo de `{ key, severity, text, detail }` (todas string) | no (vacío si no hay nada) | §2.3 |

Records (en `OperatingProfileLayoutDtos.cs`):

```csharp
public sealed record OperatingProfileLayoutDto(
    string Status,
    long Version,
    bool ChangedSinceActive,
    LayoutBuildingDto? Building,
    int Zones,
    int Aisles,
    int Racks,
    int Docks,
    int Stations,
    int? MaxLevels,
    int Locations,
    IReadOnlyList<OperatingProfileLayoutRoleCountDto> LocationsByRole,
    IReadOnlyList<OperatingProfileLayoutPendingDto> Pending);

public sealed record OperatingProfileLayoutRoleCountDto(string Role, int Count);

public sealed record OperatingProfileLayoutPendingDto(string Key, string Severity, string Text, string Detail);
```

Y en `OperatingProfileDtos.cs`, sólo el record raíz:

```csharp
public sealed record OperatingProfileDto(
    OperatingProfileActiveDto? Active,
    IReadOnlyList<OperatingProfileVersionDto> Versions,
    OperatingProfileCatalogsDto Catalogs,
    OperatingProfileLayoutDto Layout);
```

### 2.5 Desviaciones del contrato propuesto (DV)

| # | Qué | Motivo |
|---|---|---|
| DV-1 | No viajan `connections` ni `circulation`, ni un aviso de «sentido de circulación» | El plano no los guarda (§1). Un campo siempre `null` o un aviso siempre presente no se puede corregir en ningún lado: es el mismo criterio de DV-1 del diagnóstico. La tarjeta recomienda omitir lo que no existe. |
| DV-2 | En vez de «la versión del plano con que se guardó la versión activa», `version` (la actual) y `changedSinceActive` | Lo guardado hoy alcanza: `warehouse_layouts.updated_at` sube en cada cambio y `operating_profile_versions.created_at` es el momento del guardado. Evita una migración, un cambio de `OperatingProfileVersion.Save` y tocar el guardado. El detalle «Se agregó el pasillo B03…» **no** se entrega: no hay historia del plano. |
| DV-3 | «Ubicaciones por tipo» es por `LocationRole` | El modelo no tiene Estante/Palé/Piso/Especial; el rol es lo que guarda cada ubicación (el visor ya pinta por rol). |
| DV-4 | `pending` lleva `severity` y `detail` además de `key` y `text` | La maqueta dibuja dos líneas y un color por aviso; la pantalla no decide severidades (BFF). |
| DV-5 | Además de zonas, pasillos y estanterías: `docks` y `stations` | Son elementos guardados en el plano; la maqueta los nombra en «Tipos de ubicación». |
| DV-6 | `layout` nunca es `null` y viaja también al guardar y activar | Forma fija (el frontend no ramifica) y la pantalla repinta con la respuesta de guardar (precedente del composer). «Opcional» se cumple porque es aditivo. |
| DV-7 | No se emiten «No hay una zona marcada como clasificación» ni «Punto de entrega del picking» de la maqueta | La zona de clasificación es del perfil (paso 5, diagnóstico `NoSortingZone`), no del plano. El punto de entrega se cubre al revés: `NoPackingStation` avisa cuando falta. |

### 2.6 Alternativas descartadas

- **Camino corto: calcular en `GetOperatingProfileHandler` y devolver `dto with { Layout = … }`.** Lógica en el handler, y guardar y activar
  responderían sin `layout`: la pantalla repinta con esa respuesta.
- **Ruta nueva (`…/operating-profile/layout` o una lista de bodegas con estado).** La tarjeta pide «sin rutas ni permisos nuevos»; la lista
  del paso 1 lee el `layout` de cada bodega con la misma lectura.
- **Guardar `layout_version` en `operating_profile_versions` (migración + `Save(..., layoutVersion)`).** Exacto, pero cambia Domain,
  persistencia, el guardado y cuatro llamadores de `Save` en pruebas para dar el mismo booleano que ya dan los dos sellos de tiempo.
- **Agregar `UpdatedAt` a `LayoutDto`.** Cambia el contrato de `GET …/layout` y obliga a tocar cada `new LayoutDto(...)` de las pruebas del
  simulador, que la rama `feature/wms-catalogos-perfil-operativo` está editando.
- **Que el frontend pida `GET …/layout` y `…/layout/bins` y cuente.** Contar en el navegador está prohibido (tarjeta y BFF de `CLAUDE.md`).
- **Contar zonas y estanterías por ubicaciones con hojas (`GroupsOf`) en vez de por elementos.** Una zona dibujada sin ubicaciones daría 0,
  y `asistente-01b` dice «1 zona dibujada». Los pasillos sí salen de ubicaciones porque no son elementos.
- **Textos en `OperatingProfileCatalogTexts.cs` y DTOs en `OperatingProfileDtos.cs`.** Es lo que reescribe la rama de catálogos: archivos
  nuevos evitan el choque (§2.7).

### 2.7 Choque con `feature/wms-catalogos-perfil-operativo`

Esa rama cambia `OperatingProfileCatalog.cs`, `OperatingProfileCatalogTexts.cs`, `OperatingProfileCatalogsDto`/`RuleCatalogItemDto` de
`OperatingProfileDtos.cs`, `Catalogs()` de `OperatingProfileComposer.cs`, `OperatingProfileApiTests*.cs`, `OperatingProfileTestSupport.cs` y
el bullet del perfil de `wms.md` (frase «se agregan y no se renombran»). Esta rama:

- no toca `OperatingProfileCatalog*.cs`, `OperatingProfileApiTests*.cs` ni `OperatingProfileTestSupport.cs` (pruebas en archivo nuevo);
- en `OperatingProfileDtos.cs` sólo agrega el último parámetro de `OperatingProfileDto` (líneas 12-15);
- en `OperatingProfileComposer.cs` sólo toca el constructor y `ComposeAsync`, **nunca** `Catalogs()` ni `Items(...)`;
- en `wms.md` agrega un bullet nuevo **después** del de «Diagnóstico y simulación», no edita el del perfil.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
|---|---|
| Records BFF con motivo en el comentario, colección de tamaño fijo | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutDtos.cs` (`LayoutDisplayStateCountsDto`, `LayoutAttentionDto`) |
| Enums de pantalla en Application que viajan por nombre | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutDisplayState.cs` |
| Cálculo puro `public static` | `src/Modules/Wms/Modules.Wms.Application/Warehousing/OperatingProfileFactsCalculator.cs` |
| Avisos en lista con orden fijo y sólo los que aplican | `LayoutBinProjector.AttentionOf` en `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutBinProjector.cs` |
| `elementByLocation` con desempate por nombre e id | `LayoutRouteIndex.Build` en `src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/LayoutRouteIndex.cs` |
| Textos por clave en Application | `src/Modules/Wms/Modules.Wms.Application/Warehousing/OperatingProfileCatalogTexts.cs` (sólo como modelo; no se edita) |
| Número con cultura `es-CO` | `src/Bootstrapper/SchedulingReminderSender.cs:28` |
| Lectura sin rastreo del plano | `WarehouseLayoutReadStore.GetLayoutAsync` en `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WarehouseLayoutReadStore.cs` |
| Composer que inyecta un puerto de lectura | `src/Modules/Wms/Modules.Wms.Application/Warehousing/OperatingProfileComposer.cs` (`IWmsMemberDirectory`) |
| Pruebas unitarias con ubicaciones en memoria | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutBinProjectorTests.cs` (helper `Loc`, `ElementOf`) |
| Prueba de integración del perfil con plano sembrado | `tests/Modules/Wms/Modules.Wms.IntegrationTests/OperatingProfileDiagnosisApiTests.cs` + `LayoutTestSupport.ArrangePlanAsync` |
| Cambiar el plano por la API en una prueba | `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutWriteApiTests.cs` (`PUT …/layout`) |
| Fake del puerto en pruebas | `FakeStores` en `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/RelocationSnapshotLoaderTests.cs:175` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: BFF (la pantalla no cuenta; el motivo va en el DTO), colecciones de tamaño fijo completas incluso
  en cero (`locationsByRole`), enums por nombre (`status`, `severity`, `key`, `role`).
- `CLAUDE.md` § Convenciones: aislamiento de tenant en doble capa, 403 nunca 404 (ya lo hacen los tres handlers; el composer corre después).
- `CLAUDE.md` § Reglas duras: no inventar campos (DV-1, DV-3); TDD con RED y GREEN literales; commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Cómo se escriben los mensajes: textos de `pending` en español colombiano, tuteando («Dibújala», «Ata»), sin traducir claves.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición, nunca `Set-Content`/`Out-File` (mojibake en «ubicación»,
  «estantería»); revisar `git diff --cached` sin mojibake antes de commitear; `dotnet build | tail` oculta el exit code.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador corre build, unitarias e integración filtrada por nombre; el gate
  lo corre quien cierra la rama.
- `.claude/rules/wms.md`, bullet «Perfil operativo de la bodega»: guardar y activar componen con `OperatingProfileComposer` bajo el candado;
  la lectura del plano dentro de esa transacción es sólo lectura (no toma candados del plano).
- `.claude/rules/wms.md`, bullet «Diagnóstico y simulación»: `aisle_direction_undefined` no se emite porque nada guarda el sentido; las
  rutas suponen doble sentido (base de DV-1). `x, z` del plano no se usan aquí.
- `.claude/rules/wms.md`, bullets de IK: `receipts.Record(dto)` guarda la respuesta entera; la repetición devuelve el `layout` guardado.
- Workspace `CLAUDE.md` § Presupuesto de pruebas: nunca dos corridas de integración a la vez; filtrar por nombre de prueba.

## 5. Archivos

Producción (`src/Modules/Wms/`):

| Archivo | Responsabilidad |
|---|---|
| `Modules.Wms.Application/Warehousing/OperatingProfileLayoutDtos.cs` (nuevo) | Los tres records de §2.4 con su comentario BFF (por qué `layout` nunca es nulo, por qué los roles van completos, DV-1 a DV-3). |
| `Modules.Wms.Application/Warehousing/OperatingProfileLayoutSummarizer.cs` (nuevo) | Enums `OperatingProfileLayoutStatus { Complete, Incomplete }` y `OperatingProfileLayoutPendingKey` (orden de §2.3), y `Summarize` puro de §2.2. |
| `Modules.Wms.Application/Warehousing/OperatingProfileLayoutTexts.cs` (nuevo) | Textos y detalles de §2.3, con plural y número `es-CO`. |
| `Modules.Wms.Application/Warehousing/OperatingProfileDtos.cs` | `OperatingProfileDto` suma `OperatingProfileLayoutDto Layout` al final; una línea en su comentario. |
| `Modules.Wms.Application/Warehousing/OperatingProfileComposer.cs` | Constructor con `IWarehouseLayoutReadStore layouts`; `ComposeAsync` lee plano, sello y ubicaciones y pasa `Summarize(...)`. |
| `Modules.Wms.Application/Warehousing/Layout/LayoutBinProjector.cs` | Extrae `internal static bool IsDrawableLeaf(LayoutLocationFact location)` y `Project` lo usa. |
| `Modules.Wms.Application/Warehousing/Layout/IWarehouseLayoutReadStore.cs` | `Task<DateTimeOffset?> GetLayoutUpdatedAtAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)`. |
| `Modules.Wms.Infrastructure/Persistence/WarehouseLayoutReadStore.cs` | Implementación: `UpdatedAt` de la fila del plano, sin rastreo, `null` sin fila. |

Pruebas (`tests/Modules/Wms/`):

| Archivo | Responsabilidad |
|---|---|
| `Modules.Wms.UnitTests/Warehousing/OperatingProfileLayoutSummarizerTests.cs` (nuevo) | Pasos 2 y 3. |
| `Modules.Wms.UnitTests/Warehousing/LayoutBinProjectorTests.cs` | Prueba de `IsDrawableLeaf` (paso 1). |
| `Modules.Wms.UnitTests/Warehousing/RelocationSnapshotLoaderTests.cs` | `FakeStores` implementa `GetLayoutUpdatedAtAsync` (devuelve `null`); sin otra aserción. |
| `Modules.Wms.IntegrationTests/OperatingProfileLayoutApiTests.cs` (nuevo) | Paso 4. |

Documentación:

| Archivo | Responsabilidad |
|---|---|
| `.claude/rules/wms.md` | Bullet nuevo después del de «Diagnóstico y simulación» (paso 5). |
| este spec | «Probado / No probado» y DV al cerrar, si algo cambia. |

## 6. Pasos

Dos bloques (workspace `CLAUDE.md`): bloque A = pasos 1-3 (unitarias, sin contenedores); bloque B = pasos 4-5. Un commit por paso.

**Paso 1. `IsDrawableLeaf` (refactor con prueba).**
RED: en `LayoutBinProjectorTests`, `IsDrawableLeafIsTrueOnlyForNonVirtualBinsAndDocks` (`[Theory]` sobre los 7 `LocationKind` × virtual
sí/no: `true` sólo para `Bin` y `Dock` no virtuales). Falla por compilación (el método no existe): la evidencia es la salida del build.
GREEN: `internal static bool IsDrawableLeaf(LayoutLocationFact location) => !location.IsVirtual && location.Kind is LocationKind.Bin or
LocationKind.Dock;` y `Project` lo usa en lugar de `leafKinds`/`isLeaf`. Las pruebas existentes de `LayoutBinProjectorTests` siguen verdes.

**Paso 2. DTOs, enums y conteos del resumen (criterios 2, 3, 4, 6).**
RED en `OperatingProfileLayoutSummarizerTests` (falla por compilación; helpers propios `Loc(...)` y `Element(...)` como los de
`LayoutBinProjectorTests`):

- `WithoutALayoutItIsIncompleteWithZerosAllRolesAndOnlyNoLayout`: `LayoutDto(0, null, [])` + un `Bin` suelto → `Status "Incomplete"`,
  `Version 0`, `Building null`, conteos 0, `Locations 0`, `MaxLevels null`, `LocationsByRole` = 12 entradas en orden de `LocationRole`
  todas 0, `Pending` = `["NoLayout"]` (el `Bin` suelto **no** da `LocationsOutsideLayout` sin plano).
- `ItCountsElementsByKindAndAislesByLocationsWithLeavesOnTheLayout`: zona Z con pasillo P1 (con rack y 2 niveles con bins) y pasillo P2
  vacío; elementos: 2 `Zone`, 1 `Rack`, 1 `Dock`, 1 `Station` → `Zones 2`, `Racks 1`, `Docks 1`, `Stations 1`, `Aisles 1` (P2 sin hojas no
  cuenta).
- `LocationsAreTheDrawableLeavesAndByRoleAddsUpToThem`: hojas `Storage`, `Picking` y una `Packing` en el plano y un `Bin` virtual →
  `Locations 3`, `Storage 1`, `Picking 1`, `Packing 1`, el resto 0, la suma de `LocationsByRole` es `Locations`.
- `MaxLevelsIsTheHighestLevelOfTheLeavesAndNullWithoutLeaves`: rack con niveles `L1`, `L2`, `L3` → 3; plano sin hojas → `null`.
- `BuildingIsTheStoredMeasures`: `LayoutBuildingDto(64, 40, 10)` vuelve igual.
- `ItIsCompleteWithALayoutAndOneLocationOnIt`: plano + 1 hoja → `"Complete"`; plano sin hojas → `"Incomplete"`.
- `ChangedSinceActiveOnlyWhenTheLayoutWasUpdatedAfterTheActiveWasSaved` (`[Theory]`): (activa `null`, plano t1) → `false`;
  (activa t0, plano `null`) → `false`; (activa t1, plano t0) → `false`; (activa t0, plano t0) → `false`; (activa t0, plano t1) → `true`.
- `VersionIsTheLayoutVersion`: `LayoutDto(7, …)` → `Version 7`.

GREEN: `OperatingProfileLayoutDtos.cs`, enums y `Summarize` de §2.2 (sin `pending` salvo `NoLayout` y `NoLocationsInLayout`, que deciden
`status`).

**Paso 3. Avisos de `pending` (criterio 5).**
RED en `OperatingProfileLayoutSummarizerTests`:

- `PendingFollowsTheFixedOrderAndOnlyListsWhatApplies`: plano con 1 hoja bloqueada, 2 `Bin` fuera del plano, 1 `Rack` sin `LocationId`
  y sin `Packing` → claves exactas `["LocationsOutsideLayout", "UnlinkedRacks", "BlockedLocations", "NoPackingStation"]` y severidades
  `["Warning", "Warning", "Info", "Info"]`.
- `NoLocationsInLayoutIsBlockingAndComesWithOutsideWhenTheyExist`: plano sin hojas y un `Bin` suelto → `["NoLocationsInLayout",
  "LocationsOutsideLayout"]`, `Status "Incomplete"`; `NoPackingStation` no sale (exige `locations > 0`).
- `ACompleteLayoutWithPackingAndNothingElseHasNoPending`: → `Pending` vacío y `"Complete"`.
- `TextsAreSingularForOneAndPluralWithSpanishThousands` (`[Theory]`): `LocationsOutsideLayout` con 1 → «1 ubicación fuera del plano»,
  con 2.199 → «2.199 ubicaciones fuera del plano»; `UnlinkedRacks` con 1 → «1 estantería sin ubicación», con 3 → «3 estanterías sin
  ubicación»; `BlockedLocations` con 1 → «1 ubicación bloqueada», con 73 → «73 ubicaciones bloqueadas».
- `EveryPendingKeyHasTextAndDetail`: para cada valor de `OperatingProfileLayoutPendingKey`, texto y detalle no vacíos y el detalle es el de
  §2.3 literal (amarra los textos fijos).

GREEN: `OperatingProfileLayoutTexts.cs` y la lista de §2.3 en `Summarize`.

**Paso 4. Puerto, composer y contrato por HTTP (criterios 1, 3, 6, 7, 8).**
RED en `OperatingProfileLayoutApiTests` (nuevo, `public sealed class`; usa `OpenAsync`, `CreateIntelligenceReader`, `ReadProfileAsync`,
`SaveRequest`/`SaveAsync` de `OperatingProfileTestSupport` y `LayoutTestSupport.ArrangePlanAsync`; **no** edita esos archivos). Falla
porque `layout` no está en la respuesta:

- `AWarehouseWithoutLayoutReadsAnIncompleteLayoutWithOnlyNoLayout`: bodega nueva → criterio 2 completo (los 12 roles en orden, `pending`
  con una sola entrada `NoLayout` y sus textos literales).
- `AWarehouseWithAPlanReadsWhatTheVisorCounts`: `ArrangePlanAsync` → `building` `{40, 60, 8.5}`, `version 3`, `zones 1`, `racks 1`,
  `docks 1`, `stations 0`, `aisles 1`, `maxLevels 2`, `locations` igual a `totals.all` de `GET …/layout/bins` de la misma bodega (lector
  con permiso de documentos), la suma de `locationsByRole` igual a `locations`, `status "Complete"`; `LocationsOutsideLayout` aparece si y
  sólo si `GET …/locations` trae hojas `Bin`/`Dock` no virtuales que no están en `/layout/bins` (calcúlalo en la prueba con esas dos
  lecturas, no con un número fijo).
- `ChangedSinceActiveTurnsOnWhenThePlanChangesAfterSavingTheActive`: `ArrangePlanAsync` → guardar y activar (perfil válido que active
  sobre esa siembra, como en `OperatingProfileDiagnosisApiTests`) → `changedSinceActive false` en la respuesta y en la lectura → cambiar el
  plano **por la API** (`GET …/layout` y `PUT …/layout` con `heightM` distinto, como `WarehouseLayoutWriteApiTests`) → `version` sube y
  `changedSinceActive true`. Los dos sellos salen del mismo `IClock` de la aplicación: **no** sembrar `updated_at` con `now()` de SQL.
- `SaveAndActivateRespondTheSameLayoutAsTheReading`: el `layout` de la respuesta de `POST …/versions` y de `…/activate` es igual (JSON) al
  de un `GET` inmediato.
- `ReplayingASaveReturnsTheStoredLayout`: guardar con una clave, cambiar el plano por la API, repetir con la misma clave y cuerpo → 200 con
  el `layout` de la primera respuesta (versión vieja del plano).

GREEN: `GetLayoutUpdatedAtAsync` en el puerto, en `WarehouseLayoutReadStore` y en `FakeStores`; `OperatingProfileDto.Layout`;
`OperatingProfileComposer` con `IWarehouseLayoutReadStore` y:

```csharp
var layout = await layouts.GetLayoutAsync(tenantId, warehouseId, cancellationToken);
var layoutUpdatedAt = await layouts.GetLayoutUpdatedAtAsync(tenantId, warehouseId, cancellationToken);
var locations = await layouts.ListLocationsAsync(tenantId, warehouseId, cancellationToken);
// … active como hoy …
return new OperatingProfileDto(…, Catalogs(),
    OperatingProfileLayoutSummarizer.Summarize(layout, layoutUpdatedAt, locations, active?.CreatedAt));
```

Iterar con `--filter "FullyQualifiedName~OperatingProfileLayoutApiTests"`; al final del bloque, una vez,
`--filter "FullyQualifiedName~OperatingProfile"` para ver que `OperatingProfileApiTests*`, `Diagnosis`, `Simulation` y `Facts` siguen verdes
(criterio 1: lo demás no cambia). Mirar antes que no haya otro `testhost` corriendo.

**Paso 5. Regla del módulo.**
En `.claude/rules/wms.md`, bullet nuevo después del de «Diagnóstico y simulación»: el `layout` del perfil lo arma sólo
`OperatingProfileLayoutSummarizer` desde `LayoutBinProjector` (un conteo nuevo va ahí, no en un handler); «en el plano» es
`IsDrawableLeaf` + elemento propio o de un ancestro; `changedSinceActive` compara `warehouse_layouts.updated_at` con el `created_at` de la
activa, así que **un camino que cambie el plano sin `Bump` lo deja mintiendo**; conexiones y sentido no viajan hasta que algo los guarde.
Sin prueba (documentación). `dotnet build src/Api` sin errores `CS`.

Cobertura: criterio 1 → paso 4 (las cinco pruebas + `OperatingProfile*` en verde); 2 → pasos 2 y 4; 3 → pasos 2 y 4; 4 → pasos 2 y 3;
5 → paso 3; 6 → pasos 2 y 4; 7 → paso 4; 8 → paso 4 (suite del perfil sin cambios) y §5 (sin migración ni ruta).

## 7. Atajos prohibidos

- Contar en `GetOperatingProfileHandler` o en el endpoint (`dto with { Layout = … }`): guardar y activar quedarían sin `layout`.
- Volver a escribir el recorrido del árbol o el predicado de hoja en el resumen en vez de usar `LayoutBinProjector.Project`, `GroupsOf`,
  `TotalsOf` e `IsDrawableLeaf`.
- Agregar `connections` o `circulation` en `null` fijo, o un aviso de sentido siempre presente (DV-1).
- Inventar «tipos» (Estante, Palé, Piso) a partir del `Kind` o del nombre del elemento (DV-3).
- Agregar `UpdatedAt` a `LayoutDto` o una migración para la versión del plano (§2.6).
- Poner los textos en `OperatingProfileCatalogTexts.cs` o las pruebas en `OperatingProfileApiTests*.cs` (choque con la rama de catálogos).
- Hacer `layout` nulable o omitir roles en 0 en `locationsByRole`.
- Sembrar o mover `updated_at` con SQL en las pruebas de `changedSinceActive`: los dos sellos tienen que salir del reloj de la aplicación.
- Afirmar sólo el status HTTP, o los conteos sin cruzarlos con `/layout/bins`.
- Formatear números con la cultura del hilo (`ToString()` sin cultura) o con `"N0"` invariante.

## 8. Lo que queda al criterio del implementador

- Nombres de helpers privados y de los métodos de prueba (los listados son la intención; pueden afinarse si dicen lo mismo).
- Si `Summarize` arma `elementByLocation` con una función privada o reutilizando la de `LayoutRouteIndex` extraída a un helper `internal`
  (si la extrae, que `LayoutRouteIndex` la use y sus pruebas sigan verdes).
- La forma interna de `OperatingProfileLayoutTexts` (diccionario por clave o `switch`), mientras los textos sean los de §2.3.
- El orden de las tres lecturas en el composer y si `GetLayoutUpdatedAtAsync` usa EF (`Select(value => value.UpdatedAt)`) o SQL.
- La redacción de los comentarios XML, en español colombiano y tuteando.

## 9. Probado / No probado

**Probado:** unitarias de Wms (2.197), arquitectura de Wms, `dotnet build src/Api` e integración filtrada por `OperatingProfile` (65
pruebas; 64 en verde). La roja es `OperatingProfileFactsReaderTests.TheReaderReadsTheMigratedSchema`, que no toca el código de esta rama:
compara un instante de .NET (100 ns) con el que devuelve PostgreSQL (microsegundos).

Después, el gate (`test-feature.ps1`) quedó en verde: arquitectura 390, unitarias de Wms 2.197 e integración del resumen 5.

**No probado:** la suite completa y la pantalla del asistente contra este contrato.

Sin desviaciones de §2. De lo que §8 dejaba a criterio, `elementByLocation` quedó en `LayoutBinProjector.ElementByLocation`, que ahora usan
también las rutas (`LayoutRouteIndex`).

Desviaciones en las pruebas de §6: la prueba de `changedSinceActive` cambia el plano por la API antes de guardar la activa, porque
`ArrangePlanAsync` sella `updated_at` con el reloj de la base y sin ese cambio mezclaría dos relojes; `EveryPendingKeyHasTextAndDetail`
quedó en `EveryPendingKeyHasItsTextAndDetail` y `NoPendingKeyIsLeftWithoutText`.
