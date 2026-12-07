# WMS inteligencia: rotación, recorrido y clase ABC por ubicación

- **Tarjeta:** <https://trello.com/c/b83D2yPk> (`[backend]`)
- **Viene de:** <https://trello.com/c/ixG5V2JW> (`[frontend]`, rebanada 7); necesidad <https://trello.com/c/hBOTq8Oo>.
- **Rama:** `feature/wms-inteligencia-bins`, desde `develop` `4f9f3553f` (ya trae la reubicación con reglas).
- **Base:** spec `2026-12-07-wms-reubicacion-reglas-design.md` (§6.1 foto, §6.2 recorrido, §6.4 rotación y ABC, §6.9 resumen).
- **Spec del frontend citado por la tarjeta** (`feature/wms-studio-relocation`, «Decisiones abiertas» 1): **no verificado**. El
  2026-12-07 esa rama no existe en el checkout de `qep-frontend` (en `develop`) ni en su remoto (`git ls-remote origin
  'feature/wms-studio*'` vacío). El contrato sale de la tarjeta y del código del backend.
- **Aprobación:** no hace falta (regla del owner del 2026-12-06). Las desviaciones del contrato propuesto están en §6 y van al
  comentario de cierre.

## 1. Pedido (copia literal)

### 1.1 Tarjeta

> **Título:** [backend] WMS inteligencia: rotación, recorrido y clase ABC por ubicación para colorear el plano
>
> **Qué y por qué.** El modo «Inteligencia» de Warehouse Studio tiene en la maqueta «Color por: Rotación / Recorrido / Clase ABC», y
> ningún endpoint trae esos datos por ubicación, así que la pantalla sólo ofrece «Estado». Viene de https://trello.com/c/ixG5V2JW
> (necesidad https://trello.com/c/hBOTq8Oo).
> **Estado: por construir.** Parte del merge `4f9f3553f` de qep-backend (reubicación con reglas). Spec del frontend:
> `docs/superpowers/specs/2026-12-07-wms-studio-relocation-design.md` (rama feature/wms-studio-relocation), «Decisiones abiertas» 1.
> **Contrato propuesto** (verificado en `RelocationDtos.cs` y `RelocationEndpoints.cs` de ese merge: hoy `intelligence/summary` trae
> totales y recorrido por pasillo, nada por ubicación):
> - Ruta: `GET /api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/intelligence/bins`, permiso `wms.intelligence.read`.
> - Respuesta: `{ windowDays, items: [{ locationId, abcClass: "A"|"B"|"C"|null, pickLinesPerDay: number, metersPerDay: number }] }`.
>   `abcClass` nulo = sin contenido o sin picks en el corte.
> - Errores: los mismos de `intelligence/summary`.
> - Lo que no cambia: `intelligence/summary`, las rutas de propuestas ni sus permisos.
> **Requisitos:** los mismos cortes ABC, ventana y cálculo de recorrido del motor de reglas, para que el color coincida con la
> propuesta. La pantalla no calcula nada.
> **Habilita:** una tarjeta `[frontend]` con los tres modos de color y sus leyendas (se crea cuando este contrato esté en `develop`).
> **Decisiones pendientes del owner:** ninguna. La forma de la respuesta es una recomendación: ajústala si el código pide otra y comenta
> el contrato final.

### 1.2 Encargo del despachador (copia literal, sin las rutas locales)

> Escribe el spec (corto, con plan de implementación en el mismo archivo) de una tarjeta del backend de QEP. NO escribas código de
> producción ni corras pruebas. […] Contexto: hay otra rama en curso, feature/wms-reubicacion-ia […], que toca el mismo módulo y los
> endpoints de inteligencia; diseña para minimizar conflictos (archivos nuevos donde tenga sentido) y anótalo. La línea del
> estado/registro no la toques. […] El spec debe decir: contrato final (ruta, DTO, errores), de dónde sale cada valor (clases y métodos
> concretos del motor de reglas), qué pasa con ubicaciones sin contenido/picks, aislamiento de tenant, tareas de implementación TDD
> (idealmente un solo bloque) con archivos y nombres de pruebas.

## 2. Contrato final

`GET /api/v1/tenants/{tenantId:guid}/wms/warehouses/{warehouseId:guid}/intelligence/bins` — política `wms.intelligence.read`
(`WmsPermissions.IntelligenceRead`, ya existe con su política: **no** hay permiso nuevo ni toque a `AddAuthorization`). No escribe.

```json
{
  "windowDays": 10,
  "items": [
    { "locationId": "…", "abcClass": "A", "pickLinesPerDay": 1.00, "metersPerDay": 95.00 },
    { "locationId": "…", "abcClass": null, "pickLinesPerDay": 0, "metersPerDay": 0 }
  ]
}
```

DTOs nuevos (Application, namespace `Modules.Wms.Application`):

```csharp
public sealed record IntelligenceBinsDto(int WindowDays, IReadOnlyList<IntelligenceBinDto> Items);
public sealed record IntelligenceBinDto(Guid LocationId, string? AbcClass, decimal PickLinesPerDay, decimal MetersPerDay);
```

- `items`: **una fila por ubicación candidata** de la foto (`RelocationSnapshot.Bins`: hoja dibujable `Bin`, física, rol `Storage` o
  `Picking`, que admite almacenamiento), **incluidas las vacías** —colección completa, como `aisles` y `anomalies`: la pantalla no
  conoce la regla de candidata—, en orden ordinal de `Path` y después por `Id` (el mismo orden de las anomalías). Lo que no es candidata
  (muelles, estaciones, carriles, cuarentena, hojas fuera del plano) no viene: la pantalla lo pinta como «sin dato».
- `abcClass`: `"A" | "B" | "C"`, o `null` si la ubicación **no tiene contenido reubicable** (§3).
- `pickLinesPerDay` y `metersPerDay`: `decimal` con 2 decimales (`MidpointRounding.AwayFromZero`); `0` sin líneas o con
  `windowDays = 0`. Nunca `null`.
- El motivo de cada decisión va en el `<summary>` del DTO (regla BFF de `CLAUDE.md`).

**Errores** (los mismos de `intelligence/summary`, spec base §5.1, mapeo central en `ApiExceptionHandler`):

| Status | Código | Cuándo |
| --- | --- | --- |
| 403 sin cuerpo | — | la política de la ruta frena a quien no tiene `wms.intelligence.read` |
| 403 | `authorization.denied` | tenant ajeno, o bodega ajena o inexistente (`WmsAuthorization.EnsureAsync` + `EquipmentRules.EnsureWarehouseAsync`) |
| 422 | `wms.relocation.no_layout` | la bodega no tiene plano (`RelocationSnapshotLoader.LoadAsync`) |

Sin perfil activo responde igual (clases por 80/95, como el resumen, DV-8 del spec base). **No cambia:** `intelligence/summary`,
las rutas de propuestas ni sus permisos.

## 3. De dónde sale cada valor

Todo sale de **la misma foto y los mismos métodos** que el resumen y el motor; nada se recalcula aparte:

| Valor | Origen en el código |
| --- | --- |
| La foto | `RelocationSnapshotLoader.LoadAsync(tenantId, warehouseId, clock.UtcNow, ct)`, igual que `GetIntelligenceSummaryHandler` |
| `windowDays` | `RelocationSnapshot.WindowDays` = `RelocationAbc.EffectiveDays(picks, windowTo)` sobre la ventana `RelocationAbc.Window(now)` (90 días) |
| Contenidos y sus líneas | `RelocationMetricsCalculator.ItemsOf(snapshot)` (hoy privado): `RelocationRotation.Contents` en candidatas, con `Lines = RelocationRotation.ShareOf(content)` (reparte las líneas entre dueños de la misma variante en la misma ubicación) y `AbcClass = snapshot.ClassByVariant[variantId]` (default `C`) |
| Clase de cada variante | `RelocationAbc.Classify(variantsWithStock, picks, profile?.Profile.Overrides.ProductsByClass)`, ya en `snapshot.ClassByVariant`: los mismos cortes que usa `RelocationPlanner` y que viajan en `RelocationMoveDto.AbcClass` |
| `abcClass` de la ubicación | la **mejor** clase (`A` > `B` > `C`) entre los contenidos de esa ubicación; `null` si no tiene ninguno (DV-1, DV-3) |
| `pickLinesPerDay` | `Σ item.Lines / windowDays` de los contenidos de la ubicación |
| `metersPerDay` | `Σ item.Lines × Trip(bin) / windowDays`, con `Trip(bin) = 2 × RelocationBin.DistanceM` (`RelocationGeometry.Place`, spec base §6.2) — **la misma fórmula** de `IntelligenceAisleDto.MetersPerDay` en `RelocationMetricsCalculator.Aisles` |

Invariante que se prueba: la suma de `metersPerDay` de las ubicaciones de un pasillo es el `metersPerDay` de ese pasillo en el resumen
(salvo el redondeo a 2 decimales por fila).

**Ubicaciones sin contenido o sin picks:**

- Sin contenido reubicable (`RelocationContent`: saldo `Available`, suelto, `OnHand > 0`): `abcClass: null`, `0`, `0`. Eso incluye una
  ubicación vacía y una cuyo único saldo está en otro estado o en una placa (DV-1 del spec base): el motor tampoco la mide.
- Con contenido y sin líneas en la ventana: `abcClass: "C"` (lo que dice `Classify` para `L(v) = 0` y lo que diría la propuesta al
  moverlo), `0`, `0`. Son las mismas ubicaciones que cuenta la anomalía `IdleInComfortLevels` cuando están en nivel cómodo.
- Líneas de una variante que ya no está en la ubicación: **no cuentan**, igual que en `metersPerLine` y `aisles` (el motor mide sólo
  contenidos).
- `windowDays = 0` (sin líneas en 90 días): todas las cifras en `0`; las clases salen `C` o `null`.

## 4. Aislamiento de tenant

Doble capa, igual que el resumen: la ruta lleva `{tenantId:guid}` y exige `wms.intelligence.read`; el handler revalida con
`authorization.EnsureAsync(executionContext, tenantId, WmsPermissions.IntelligenceRead, warehouseId: …)` y
`EquipmentRules.EnsureWarehouseAsync` antes de leer, y responde **403, nunca 404**. Toda lectura de la foto ya recibe `tenantId`
(`IWarehouseLayoutReadStore`, `IRelocationReadStore`, `IOperatingProfileRepository`). No se agrega lectura nueva.

## 5. Archivos y convivencia con `feature/wms-reubicacion-ia`

| Archivo | Cambio | ¿Lo toca la rama IA? (diff contra `4f9f3553f` y su plan, 2026-12-07) |
| --- | --- | --- |
| `src/Modules/Wms/Modules.Wms.Application/Warehousing/Relocation/IntelligenceBinsDtos.cs` | **nuevo** | no |
| `src/Modules/Wms/Modules.Wms.Application/Warehousing/Relocation/GetIntelligenceBins.cs` | **nuevo** (query + handler) | no |
| `src/Modules/Wms/Modules.Wms.Application/Warehousing/Relocation/RelocationMetricsCalculator.cs` | método nuevo `Bins(snapshot)` | no (la IA sólo llama `Summarize`) |
| `src/Modules/Wms/Modules.Wms.Api/RelocationEndpoints.cs` | una ruta junto a `summary` | no (la IA crea `IntelligenceAiEndpoints.cs` y agrega una línea al final de `WmsEndpoints.cs`) |
| `src/Bootstrapper/QepServiceCollectionExtensions.cs` | un `AddScoped` justo después del de `GetIntelligenceSummaryHandler` | sí, pero en otro sitio: su bloque va **después** del de `DiscardRelocationProposalHandler` (12 líneas más abajo) y `IWarehouseAiAnalyst` cerca de la línea 3420. Hunks no adyacentes: merge limpio |
| `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/IntelligenceBinsCalculatorTests.cs` | **nuevo** | no |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/IntelligenceBinsApiTests.cs` | **nuevo** (con su propio helper de URL; no toca `RelocationTestSupport.cs`) | no |

Se pone la ruta en `RelocationEndpoints.cs` y **no** en un archivo nuevo registrado en `WmsEndpoints.cs`: ese final de archivo es justo
donde la rama IA agrega su línea, y sería el único choque. `tests/ArchitectureTests/`: **sin cambios** (no hay referencia nueva entre
módulos ni capa nueva). Sin migración. Sin permiso nuevo.

## 6. Desviaciones y decisiones del agente (van al comentario de cierre)

- **DV-1 (desviación del contrato propuesto):** la tarjeta decía «`abcClass` nulo = sin contenido **o sin picks**». Queda `null`
  **sólo sin contenido reubicable**; con contenido y sin picks es `"C"`. Motivo: `RelocationAbc.Classify` clasifica `L(v) = 0` como `C`
  y `RelocationMoveDto.AbcClass` diría `"C"` al proponer mover ese contenido; con `null` el plano y la propuesta no coincidirían, que es
  el requisito de la tarjeta. La pantalla distingue «vacía» (`null`) de «quieta» (`"C"` con `pickLinesPerDay: 0`).
- **DV-2 (precisión):** `items` trae todas las candidatas de la foto, vacías incluidas, y nada más (§2). La tarjeta no lo fijaba.
- **DV-3 (decisión de cálculo):** una ubicación con varias variantes toma la **mejor** clase (`A` > `B` > `C`): el modo ABC señala
  dónde vive lo que más rota, que es lo que el motor busca acercar. Rotación y recorrido sí suman todos los contenidos.
- **DV-4 (precisión):** las líneas de una variante que ya salió de la ubicación no cuentan (§3), por usar `ItemsOf` como el resto de las
  métricas de recorrido.
- Forma de la respuesta: **igual** a la propuesta (`windowDays`, `items[].locationId`, `abcClass`, `pickLinesPerDay`, `metersPerDay`).

**Risk:** bajo. Sólo lectura sobre la foto que ya arma el resumen; el costo por pedido es el mismo que `intelligence/summary`.

## 7. Plan de implementación (un bloque, TDD)

Un solo implementador, rutas absolutas del worktree. Cada tarea con su commit, RED antes que GREEN con evidencia literal. El
implementador corre sólo el build, las unitarias y la integración filtrada por los nombres de abajo; nunca el gate.

### Tarea 1 — Cálculo por ubicación (unitarias)

- `IntelligenceBinsDtos.cs` con los dos records de §2 y el `<summary>` que explica DV-1, DV-2 y el orden.
- `RelocationMetricsCalculator.Bins(RelocationSnapshot snapshot) : IntelligenceBinsDto` junto a `Aisles`, reutilizando `ItemsOf`, `Trip`
  y `Round`. El rango de clases (`A`=0, `B`=1, `C`=2) es un helper privado del mismo archivo.
- RED en `IntelligenceBinsCalculatorTests.cs` (datos de `RelocationTestData`):
  - `EveryCandidateBinComesOnceInPathOrderEvenWithoutContent`
  - `ABinWithoutContentHasNullClassAndZeroes`
  - `ABinWithContentButNoPicksIsClassC`
  - `TheBinTakesTheBestClassOfItsContents`
  - `PerDayValuesFollowTheTripFormula` (p. ej. 60 líneas a 10 m, `windowDays` 10 → `6.00` y `120.00`)
  - `BinsOfAnAisleAddUpToTheAisleOfTheSummary`
  - `TwoOwnersOfTheSameVariantInABinDoNotCountThePicksTwice`
  - `PicksOfAVariantNoLongerInTheBinDoNotCount`
  - `WithZeroWindowDaysEveryFigureIsZero`
  - `TheClassComesFromTheSnapshotClassification` (pasa `classes:` distinto del 80/95, como hace el perfil)
- Filtro: `IntelligenceBinsCalculatorTests`. Commit `feat(wms): per-bin rotation, travel and ABC class from the relocation snapshot`.

### Tarea 2 — Caso de uso, ruta y registro (integración)

- `GetIntelligenceBins.cs`: `GetIntelligenceBinsQuery(Guid TenantId, Guid WarehouseId) : IQuery<IntelligenceBinsDto>` y
  `GetIntelligenceBinsHandler`, copia del orden de `GetIntelligenceSummaryHandler` (permiso → bodega → foto → `Bins`).
- `RelocationEndpoints.cs`: `group.MapGet("/warehouses/{warehouseId:guid}/intelligence/bins", BinsAsync)` con
  `RequireAuthorization(WmsPermissions.IntelligenceRead)`, `Produces<IntelligenceBinsDto>()`, `ProducesProblem(403)` y `(422)`.
- `QepServiceCollectionExtensions.cs`: el `AddScoped<IQueryHandler<GetIntelligenceBinsQuery, IntelligenceBinsDto>,
  GetIntelligenceBinsHandler>()` inmediatamente después del de `GetIntelligenceSummaryHandler` (§5).
- RED en `IntelligenceBinsApiTests.cs` (montaje `RelocationTestSupport.ArrangeSiteAsync`, cliente `CreatePlanner`):
  - `WithoutLayoutIs422NoLayout`
  - `ValuesMatchTheSeededWarehouse`: 8 filas; `Far1B` `A`, `1.00`, `95.00`; `Far3A` `A`, `0.30`, `26.10`; `Near1A` `C`, `0`, `0`; las
    otras cinco `null`, `0`, `0`; `windowDays` 10.
  - `BinsAddUpToTheSummaryAisles` (la suma de `Aisle2Bins` = `aisles[1].metersPerDay` del resumen, `121.10`).
  - `WithoutPicksWindowIsZeroAndStockedBinsAreClassC` (`withPicks: false`).
  - `ItWritesNothing`
  - `AnotherTenantOrWarehouseIs403` (tenant ajeno y bodega inexistente con `authorization.denied`; sin permiso, 403 de la política).
- Filtro: `IntelligenceBinsApiTests`. Commit `feat(wms): GET intelligence/bins for the Studio color modes`.

### Cierre (sesión que cierra la rama)

`.\scripts\test-feature.ps1` y `cerrar-rama`. En el comentario de la tarjeta: el contrato final de §2, DV-1 a DV-4, «sin cambios en
ArchitectureTests». Con el merge en `develop`, la tarjeta `[frontend]` de los tres modos de color con `entregar-al-otro-repo`.
