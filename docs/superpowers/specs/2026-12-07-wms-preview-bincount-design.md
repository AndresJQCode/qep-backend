# WMS plano: la vista previa del bloque de estanterías dice cuántas posiciones crea (`binCount`)

Tarjeta: <https://trello.com/c/lIMpgNYl>. Viene de <https://trello.com/c/hbVoHWE7>. Rama `feature/wms-preview-bincount`.

## 1. Qué y por qué

Copia literal del pedido:

> [backend] WMS plano: la vista previa del bloque de estanterías dice cuántas posiciones crea (binCount)
> Qué y por qué. La maqueta del editor de Warehouse Studio cuenta las posiciones del bloque en su aviso, en el resumen del paso 2 y en la leyenda. La vista previa sólo trae `locationCount`, que cuenta todas las filas creadas (pasillo, estanterías, niveles y posiciones), y la pantalla no calcula cifras: hoy esos textos no se dibujan. Viene de https://trello.com/c/hbVoHWE7.
> Contrato propuesto (base /api/v1/tenants/{tenantId}/wms, permiso wms.warehouse.manage):
> - Ruta: POST /warehouses/{warehouseId}/layout/racks/preview, la misma.
> - Campo nuevo en la respuesta: binCount (entero, nunca nulo): cuántas ubicaciones Bin crearía el bloque.
> - Errores: sin cambios.
> - Lo que no cambia: elements, locationCount, sampleCodes, conflicts y el generador.
> Decisiones pendientes del owner: ninguna.

La tarjeta no trae criterios de aceptación explícitos, ni línea `Prototipo:` ni `Necesidad:`. Estos criterios salen del contrato
propuesto:

- **C1.** La respuesta 200 de `POST …/layout/racks/preview` trae `binCount`, número entero y nunca nulo, igual a
  `sides · racksPerSide · levels · baysPerRack · positionsPerLevel`: exactamente los nodos `Bin` que armaría el generador.
- **C2.** `binCount` no cuenta la zona nueva (`newZone`), el pasillo, las estanterías ni los niveles: con y sin `newZone` el bloque da
  el mismo `binCount`, aunque `locationCount` difiera en uno.
- **C3.** Por encima del tope (`RackBlockPlan.MaxLocations` = 5 000, conflicto `wms.layout.too_many_locations`) `binCount` sigue viniendo
  con el valor real (6 000 en el bloque de 10·2·10·10·3), igual que hoy viene `locationCount`; con parámetros que desbordan, se satura
  en `long.MaxValue` sin lanzar, como `LocationCount`.
- **C4.** No cambia nada más: `elements`, `locationCount`, `sampleCodes`, `conflicts`, los errores (403, 422) y
  `POST …/layout/racks` (el generador, su auditoría y su respuesta `LayoutDto`).

## 2. Diseño

- **Capa: dominio, en el plan puro.** `RackBlockPlan` ya calcula `LocationCount` sin armar nodos (`Count(spec)`, en `long` y saturado con
  `Multiply`/`Add`). Se agrega `BinCount` (`long`) al plan, calculado con el **mismo** producto que ya usa `Count`: se extrae un
  `private static long Bins(RackBlockSpec spec)` (o equivalente) que `Count` reutiliza y que alimenta la propiedad nueva, así el número
  de bins vive en un solo sitio. Se calcula siempre, también cuando el plan pasa del tope (los nodos vienen vacíos, la cifra no).
- **DTO:** `RackBlockPreviewDto` gana `long BinCount` justo después de `LocationCount`, y su `<summary>` dice por qué existe (BFF: la
  pantalla no multiplica, mismo argumento que ya está escrito para `LocationCount`). `long` y no `int` por coherencia con
  `LocationCount` y porque el valor se satura en `long.MaxValue`; en JSON es un número entero igual.
- **Handler:** `PreviewRackBlockHandler` pasa `plan.BinCount`. El generador no se toca.

Alternativas descartadas:

- **Camino corto: contar en el handler** `plan.Nodes.Count(n => n.Kind == LocationKind.Bin)`. Da 0 por encima del tope (los nodos están
  vacíos), rompe C3 y pone lógica de dominio en Application.
- **Restar en el handler** `LocationCount − 1 − racks − levels (− zona)`: duplica la fórmula de `Count` fuera del dominio y se rompe la
  próxima vez que cambie el árbol.
- **`int` en el DTO:** obliga a un cast con pérdida cuando el valor se satura; `long` ya es la convención del mismo DTO.

## 3. Código a imitar

- Propiedad calculada y saturada del plan: `LocationCount` y `Count(spec)` en
  `src/Modules/Wms/Modules.Wms.Domain/Warehousing/RackBlock.cs`.
- Campo del DTO con su motivo BFF en el `<summary>`: `LocationCount` en
  `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutWriteDtos.cs`.
- Pruebas unitarias del conteo: `LocationCountCountsEveryRow`, `MoreThanFiveThousandIsTooManyWithoutBuildingCodes`,
  `TheCountSaturatesInsteadOfOverflowing` y `ANewZoneHangsTheAisleAndIsCountedFirst` en
  `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/RackBlockPlanTests.cs`.
- Pruebas de integración de la vista previa: `PreviewCountsTheLocationsAndWritesNothing`, `PreviewOverTheCapReportsTooManyLocations` y
  `PreviewWithANewZoneCountsItAndWritesNothing` en `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutWriteApiTests.cs`.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: «Las APIs se construyen como backend for frontend» y «el motivo se escribe en el DTO».
- `CLAUDE.md` § Reglas duras: TDD obligatorio (RED antes que GREEN, con evidencia literal) y «No inventar» (el campo sale del contrato de
  la tarjeta).
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`/`Out-File` (mojibake).
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias e integración **filtrada por nombre**; no corre el gate.
- Raíz del workspace `CLAUDE.md` § Presupuesto de pruebas: nunca dos corridas de integración a la vez; mirar `testhost`/`dotnet` antes.
- `.claude/rules/wms.md`: no hay regla específica del generador de estanterías; ninguna de las del ledger, tareas o saldos se toca.

## 5. Archivos

- `src/Modules/Wms/Modules.Wms.Domain/Warehousing/RackBlock.cs` — `RackBlockPlan`: helper privado del producto de bins, reutilizado por
  `Count`; propiedad `BinCount` (`long`, saturada) asignada en el constructor desde `Create`, en las dos ramas (sobre el tope y `Build`).
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutWriteDtos.cs` — `RackBlockPreviewDto`: campo `long BinCount` tras
  `LocationCount`, con su motivo en el `<summary>`.
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/RackBlockHandlers.cs` — `PreviewRackBlockHandler`: pasa `plan.BinCount`.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/RackBlockPlanTests.cs` — pruebas nuevas de `BinCount` (paso 1).
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutWriteApiTests.cs` — aserciones de `binCount` en tres pruebas existentes
  de la vista previa (paso 2).

## 6. Pasos

1. **Dominio (C1, C2, C3).** Primero, en `RackBlockPlanTests`:
   - `BinCountCountsOnlyTheBins`: `Spec() with { Sides = 1, RacksPerSide = 3, BaysPerRack = 4, Levels = 5, PositionsPerLevel = 2 }` →
     `plan.BinCount == 120` y igual a `plan.Nodes.Count(n => n.Kind == LocationKind.Bin)`.
   - `BinCountIgnoresTheNewZone`: `RackBlockPlan.Create(WithNewZone()).BinCount` igual al `BinCount` del mismo spec sin zona nueva, y
     igual a sus nodos `Bin`; `LocationCount` difiere en 1.
   - `BinCountIsReportedOverTheCap`: el spec de `MoreThanFiveThousandIsTooManyWithoutBuildingCodes` (2·10·10·10·3) → `IsOverCap`,
     `Nodes` vacío y `BinCount == 6000`.
   - `TheBinCountSaturatesInsteadOfOverflowing`: el spec de `TheCountSaturatesInsteadOfOverflowing` → `BinCount == long.MaxValue`, sin
     excepción.

   RED: el build de `Modules.Wms.UnitTests` falla porque `BinCount` no existe (evidencia: la salida del build, sin contenedores). GREEN:
   extraer el producto de bins en `RackBlock.cs`, reutilizarlo en `Count` y exponer `BinCount`; las cuatro nuevas y las existentes de
   `RackBlockPlanTests` en verde. Commit `feat(wms): ...`.
2. **Contrato HTTP (C1, C2, C3, C4).** Primero, en `WarehouseLayoutWriteApiTests`, agregar a pruebas existentes:
   - `PreviewCountsTheLocationsAndWritesNothing`: `binCount == 48` (4 estanterías · 3 niveles · 2 módulos · 2 posiciones), junto al
     `locationCount == 65` que ya afirma.
   - `PreviewWithANewZoneCountsItAndWritesNothing`: `binCount == 48` con `locationCount == 66`.
   - `PreviewOverTheCapReportsTooManyLocations`: `binCount == 6000` con `locationCount == 6221`.

   RED: con el dominio ya hecho pero sin el campo en el DTO, las tres fallan con `KeyNotFoundException` en `GetProperty("binCount")`
   (corrida filtrada por nombre, p. ej. `--filter "FullyQualifiedName~WarehouseLayoutWriteApiTests.Preview"`). GREEN: campo en
   `RackBlockPreviewDto` y `plan.BinCount` en el handler. Las demás pruebas `Preview*` y `Generate*` de la clase siguen verdes sin tocarlas
   (C4); se corre la clase completa una vez al final del bloque. Commit `feat(wms): ...`.

Un solo bloque, un implementador.

## 7. Atajos prohibidos

Lista base: `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.23.0/docs/atajos.md`. En esta tarjeta, en concreto:

- Contar los bins en el handler sobre `plan.Nodes` o restando sobre `LocationCount` (lógica en la capa equivocada; rompe C3).
- Duplicar el producto `sides · racks · levels · bays · positions` en vez de extraerlo y reutilizarlo en `Count`.
- Multiplicar en `int` o en `long` sin saturar (desborda con los parámetros de `TheCountSaturatesInsteadOfOverflowing`).
- `binCount` anulable, u omitido cuando el plan pasa del tope.
- Tocar el generador (`GenerateRackBlockHandler`), su auditoría o su respuesta.
- Saltarse el RED o dejar pruebas que sólo comprueban el status HTTP.

## 8. Lo que queda al criterio del implementador

- El nombre del helper privado del producto de bins y si `BinCount` se guarda en un campo o se calcula desde `Spec` en la propiedad.
- La redacción del `<summary>` de `BinCount` en el DTO y en el plan, siempre que diga qué cuenta y por qué la pantalla no lo calcula.
- Si las aserciones de integración van en las pruebas existentes (lo indicado) o en una prueba nueva por caso, sin duplicar el arreglo.
