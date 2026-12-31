# Restaurante 1: salón, mesas y cuentas de mesa (905) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.
>
> En este repo manda `CLAUDE.md` § «Ejecución de planes: por bloques»: **un implementador por bloque**, una revisión por bloque y la
> revisión fuerte de toda la rama al final.

**Goal:** Que un tenant con la capacidad `restaurant` guarde su salón y abra, mueva o libere la cuenta de una mesa.

**Architecture:** Capacidad nueva en Tenancy, código dentro del módulo Pos en carpetas `Restaurant/`. Dos agregados: `Floor` (se
reemplaza entero, con versión) y `TableCheck` (idempotente por `id`). Un índice único parcial y candados de fila sobre
`restaurant_floors` cierran las carreras.

**Tech Stack:** .NET 10, EF Core + Npgsql, FluentValidation, xUnit v3, Testcontainers.

**Spec:** `docs/superpowers/specs/2026-12-30-restaurant-floor-design.md`. Se leen los dos; este plan no repite contratos ni tablas.

## Global Constraints

- **Las pruebas se escriben y NO se ejecutan** (decisión del owner para esta tarjeta, 2026-12-30): ni unitarias, ni de arquitectura, ni
  de integración. No se pide evidencia RED/GREEN. Nadie dice que una prueba «pasa»: se reporta «compila, sin ejecutar».
- La única verificación es `dotnet build` y, al cerrar el Bloque 3, `.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos.
- Trabajo sólo en `C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\qep-backend-worktrees\restaurant-floor-905`,
  rama `feature/restaurant-floor-905`, con rutas absolutas. Nada en el checkout principal, sin push, sin tocar `docs/estado.md`.
- El `Up` de una migración nunca borra datos. Si el generado trae `DropTable`, `DropColumn`, `DELETE` o `UPDATE`, se para y se avisa.
- Rutas, permisos y errores actuales de `/pos` no cambian.
- `Modules.Pos.Application` no referencia EF Core ni Npgsql, ni otro módulo que no sea Tenancy.
- Identificadores y commits en inglés; comentarios y textos visibles en español, tuteando. Los `.cs` se editan con la herramienta de
  edición, nunca con `Set-Content` ni `Out-File`.
- Cada commit termina, tras una línea en blanco, con `Session: Siguiente card sin pruebas`. Sin `Co-Authored-By`.

**Abreviaturas:** `POS` = `src/Modules/Pos/Modules.Pos`, `TEN` = `src/Modules/Tenancy/Modules.Tenancy`, `REG` =
`src/Bootstrapper/Registration`, `UT` = `tests/Modules/Pos/Modules.Pos.UnitTests`, `IT` = `tests/Modules/Pos/Modules.Pos.IntegrationTests`,
`TUT` y `TIT` = `tests/Modules/Tenancy/Modules.Tenancy.UnitTests` y `.IntegrationTests`, `ARCH` =
`tests/ArchitectureTests/ArchitectureTests`.

**Ciclo de cada tarea** (no se repite abajo):

1. Escribe las pruebas de la tarea con los nombres y aserciones dados.
2. Escribe el código hasta que compile.
3. `dotnet build Backend.slnx`, sin pipe. Esperado: `0 Error(s)`. Un `MSB3021` o `MSB3027` es un proceso que bloquea la copia: avisa, no
   lo detengas.
4. `git branch --show-current` (`feature/restaurant-floor-905`), `git status --short`, `git diff --cached` sin mojibake, y el commit.

## Review Focus

Entradas que el spec insinúa y que más pueden molestar a una persona. Cada una tiene su prueba en la tarea que se nombra.

1. Se pierde la respuesta al abrir la mesa, la cuenta se mueve y el celular reintenta: recibe su cuenta, no `occupied` (Tarea 6,
   `RetryingAnOpenAfterTheCheckMovedReturnsTheSameCheck`).
2. Se quita una mesa en el editor mientras un mesero la abre: gana uno solo y nunca queda una cuenta sin mesa (Tarea 6,
   `RemovingATableWhileItIsOpenedNeverLeavesAnOrphanCheck`).
3. Se intercambian los nombres de dos mesas en un solo guardado: se acepta (Tarea 5, `SwappingTwoTableNamesIsAccepted`).
4. Una mesa pegada a otra o a una pared, con medidas que no son exactas en binario: tocarse no es cruzarse (Tarea 3,
   `TouchingPiecesDoNotOverlap`).
5. Se achica el local con mesas ya puestas: responde qué pieza quedó por fuera y no guarda nada (Tarea 5,
   `ShrinkingTheRoomNamesThePieceLeftOutside`).

---

## Bloque 1: capacidad, permisos y roles

### Task 1: Capacidad `restaurant`

**Files:**

- Modify: `TEN.Domain/TenantModuleKey.cs`, `TEN.Infrastructure/Persistence/TenancyDbContext.cs:164`
- Create: `TEN.Infrastructure/Persistence/Migrations/<timestamp>_AddRestaurantModuleKey.cs` (generada)
- Test: `TUT/TenantModuleKeysTests.cs`, `TUT/OperatorReadHandlerTests.cs`, `TIT/TenantModulesApiTests.cs`,
  `TIT/OperatorConsoleApiTests.cs`, `TIT/SeedStartupTests.cs`

**Interfaces:**

- Produces: `TenantModuleKeys.Restaurant` (`TenantModuleKey`, valor `"restaurant"`). En `REG` y `ARCH`, `ModuleKeys` es un
  alias de esa clase: `ModuleKeys.Restaurant` sale solo.

- [ ] **Paso 1: pruebas.** En `TenantModuleKeysTests`:

```csharp
[Fact]
public void RestaurantIsTheLastKnownKeyOutsideTheDefaults()
{
    Assert.Same(TenantModuleKeys.Restaurant, TenantModuleKey.Parse("restaurant"));
    Assert.Equal("restaurant", TenantModuleKeys.All[^1].Value);
    Assert.Equal(29, TenantModuleKeys.All.Count);
    Assert.DoesNotContain(TenantModuleKeys.Restaurant, TenantModuleKeys.DefaultForNewTenants);
    Assert.Equal([TenantModuleKeys.Pos], TenantModuleKeys.DependenciesOf(TenantModuleKeys.Restaurant));
}

[Fact]
public void RestaurantWithoutPosCountsAsOff() // contratada, con catalog y companies, sin pos
```

  La segunda afirma `IsContracted` cierto, `IsEnabled` falso y `MissingDependencies` igual a `[Pos]`. En el mismo archivo, `28` pasa a
  `29`, `invoicing` a `[^2]` y `coordinadora` a `[^3]`; la prueba de `invoicing` deja de llamarse «last».
- [ ] **Paso 2: listas fijas.** Suma `restaurant`, al final o en su lugar alfabético según la lista, en
  `OperatorReadHandlerTests.cs:68`, `TenantModulesApiTests.cs:106-114`, `OperatorConsoleApiTests.cs:329-341` y
  `SeedStartupTests.cs:218,267,329,356,436`. `SeedModuleKeysAsync` lee las filas **activas**, no las efectivas: en la 267 `restaurant`
  aparece aunque `pos` esté apagada. Después corre `rg "'invoicing'|\"invoicing\"" tests` y revisa cada lista restante.
- [ ] **Paso 3: clave y CHECK.** `Restaurant` al final de `All`, con dependencia `[Pos]` y un `<summary>` que cite el spec. En el CHECK,
  `'restaurant'` después de `'invoicing'`, sin quitar `'siigo'`.
- [ ] **Paso 4: migración.**

```powershell
dotnet ef migrations add AddRestaurantModuleKey --project src/Modules/Tenancy/Modules.Tenancy.Infrastructure --context TenancyDbContext -o Persistence/Migrations
```

  El `Up` queda sólo con `DropCheckConstraint` y `AddCheckConstraint`. En el `Down`, antes de reponer el CHECK viejo:
  `DELETE FROM tenancy.tenant_modules WHERE module_key = 'restaurant';`, como `AddInvoicingModuleKey`.
- [ ] **Paso 5: compila y commit** `feat(tenancy): add the restaurant module key`.

### Task 2: Permisos, políticas y roles

**Files:**

- Create: `POS.Application/Restaurant/RestaurantPermissions.cs`
- Modify: `REG/PosRegistration.cs` (`AddPosModulePermissions`, `AddPosModulePolicies`), `REG/AuthorizationRegistration.cs`,
  `src/Modules/Authorization/Modules.Authorization.Application/{RoleTemplate,PermissionVocabulary}.cs`
- Test: `ARCH/CompositionRootTests.cs`, `TIT/TenantRoleSeedingTests.cs:92`, `TIT/AuthorizationCatalogApiTests.cs`, y nuevo
  `TIT/RestaurantRoleTemplatesTests.cs`

**Interfaces:**

- Consumes: `ModuleKeys.Restaurant`.
- Produces: `RestaurantPermissions.TableRead`, `.TableServe`, `.LayoutManage`, `.KitchenOperate`; `RoleTemplateKeys.Waiter = "waiter"`,
  `RoleTemplateKeys.Kitchen = "kitchen"`.

- [ ] **Paso 1: pruebas de arquitectura.**
  - `EveryRestaurantPermissionRequiresExactlyTheRestaurantModule`: compara los campos de `RestaurantPermissions` por reflexión contra la
    tabla de `Shape` del spec, como la prueba de WMS; categoría `"Pos"`, módulos `[ModuleKeys.Restaurant]`, los cuatro en `admin`.
  - `EveryRestaurantPermissionHasAPolicy` (async): `GetPolicyAsync(permiso)` no es nulo para los cuatro.
  - `TheRestaurantTemplatesCarryExactlyTheAgreedPermissions`: `waiter` = `[TableRead, TableServe]`, `kitchen` = `[KitchenOperate]`, los
    dos con `RequiredModule` = `ModuleKeys.Restaurant`; `cashier` contiene `TableRead` y ninguno de los otros tres.
  - `TheEightTemplatesAreRegisteredWithTheirNames` pasa a `TheTenTemplates…`: `(Kitchen, "Cocina")` tras `Employee` y
    `(Waiter, "Mesero")` tras `SchedulingProvider`, antes de `WarehouseOperator` (orden ordinal).
  - En `TheWarehouseTemplatesCarryExactly…`, `Waiter` y `Kitchen` se suman a las plantillas que sí llevan módulo. Revisa las listas de
    roles de las líneas 975 y 1009.
- [ ] **Paso 2: pruebas de integración.** `RestaurantRoleTemplatesTests`, con el molde de `EmployeeRoleTemplateTests`:
  - `TurningOnRestaurantCreatesTheWaiterAndKitchenRoles`: prende `pos` y `restaurant`; los dos roles existen, `IsSystem` falso, nombres
    «Mesero» y «Cocina» y sus permisos exactos.
  - `ATenantWithoutRestaurantHasNeitherRole`: sólo `pos`.
  - `StartupSeedsTheRolesOnceForATenantThatAlreadyHasRestaurant`: segundo y tercer arranque, uno de cada.
  - `TheCashierOfAnExistingTenantDoesNotChange`: quita `restaurant.table.read` del Cajero, reinicia y sigue sin él.

  En `TenantRoleSeedingTests:92`, suma `kitchen` y `waiter` en orden. En `AuthorizationCatalogApiTests`, la prueba análoga a la de
  `pos.` con el prefijo `restaurant.`: `admin` ve los cuatro y `cashier` sólo `restaurant.table.read`.
- [ ] **Paso 3: implementa** la tabla de permisos y la de roles del spec, con sus nombres, riesgos y `Shape`. Descripciones:

| Permiso o rol | Descripción |
| --- | --- |
| `restaurant.table.read` | Permite ver el salón, sus mesas y las cuentas abiertas. |
| `restaurant.table.serve` | Permite abrir, mover y liberar la cuenta de una mesa. |
| `restaurant.layout.manage` | Permite cambiar las medidas, zonas, mesas y elementos del salón. |
| `restaurant.kitchen.operate` | Permite trabajar las comandas en la cocina. |
| Mesero | Atiende las mesas del salón. No cobra. |
| Cocina | Prepara las comandas del restaurante. |

  `ActionLabels` suma `["serve"] = "Atender"`. El comentario de las plantillas dice por qué no llevan `TaskUse` (D-16) y por qué el
  permiso de cocina nace sin ruta (D-15).
- [ ] **Paso 4: compila y commit** `feat(pos): add the restaurant permissions and the waiter and kitchen roles`.

**Revisión del Bloque 1:** el `Up` de Tenancy, que ninguna plantilla de restaurante lleve permisos de otro módulo, y que no quede
ninguna lista fija sin `restaurant`.

---

## Bloque 2: dominio y persistencia

### Task 3: Dominio del salón y de la cuenta

**Files:**

- Create en `POS.Domain/Restaurant/`: `RestaurantEnums.cs`, `RestaurantIds.cs`, `RestaurantLimits.cs`, `FloorLayoutInput.cs`,
  `FloorGeometry.cs`, `Floor.cs`, `TableCheck.cs`, `RestaurantLayoutException.cs`
- Test: `UT/Restaurant/{FloorGeometryTests,FloorTests,TableCheckTests}.cs`

**Interfaces (Produces),** namespace `Modules.Pos.Domain.Restaurant`:

```csharp
public enum TableShape { Round, Square, Rectangular }
public enum FloorElementKind { Wall, Door, Window, Bar, Column, Plant }
public enum FloorStyle { Oak, Terracotta, Terrace, Stone }
public enum TableCheckStatus { Open, Released }

public readonly record struct TableCheckId(Guid Value);

public sealed record DiningZoneInput(Guid Id, string Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, FloorStyle FloorStyle);
public sealed record DiningTableInput(Guid Id, string Name, int Seats, TableShape Shape, decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);
public sealed record FloorElementInput(Guid Id, FloorElementKind Kind, string? Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);
public sealed record FloorLayoutInput(decimal WidthM, decimal LengthM, IReadOnlyList<DiningZoneInput> Zones,
    IReadOnlyList<DiningTableInput> Tables, IReadOnlyList<FloorElementInput> Elements);

public readonly record struct FloorRect(decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);
public static class FloorGeometry
{
    public static bool IsInside(FloorRect piece, decimal roomWidthM, decimal roomLengthM, decimal toleranceM);
    public static bool Overlaps(FloorRect a, FloorRect b);
    public static Guid? ZoneOf(decimal x, decimal z, IReadOnlyList<DiningZone> zones);
}

public sealed class Floor   // Zones, Tables y Elements: IReadOnlyList<DiningZone | DiningTable | FloorElement>, por Position
{
    public static Floor CreateDefault(Guid tenantId);
    public bool Replace(FloorLayoutInput layout, IReadOnlySet<Guid> occupiedTableIds, DateTimeOffset now);
    public DiningTable? FindTable(Guid tableId);
}

public sealed class TableCheck
{
    public static TableCheck Open(TableCheckId id, Guid tenantId, DiningTable table, int guestCount, MemberId waiter, string waiterName, DateTimeOffset now);
    public bool IsReplayOf(Guid tableId, MemberId waiter);          // compara OpenedTableId y WaiterId
    public bool MoveTo(DiningTable table, DateTimeOffset now);      // false: ya está ahí
    public bool Release(MemberId member, DateTimeOffset now);       // false: ya estaba liberada
}

public sealed class RestaurantLayoutException : DomainException, IHasFieldErrors, IHasProblemExtensions
{
    public static RestaurantLayoutException NameTaken(int tableIndex, Guid tableId);
    public static RestaurantLayoutException TableInUse(Guid tableId);
    public static RestaurantLayoutException OutOfBounds(Guid pieceId);
    public static RestaurantLayoutException Overlap(Guid tableId, Guid otherId);
}
```

  `RestaurantLimits` lleva los topes, 18 × 12, `EdgeToleranceM = 0.20m` y `ContactToleranceM = 0.001m`. Los errores de la cuenta son
  `PosDomainException` con los códigos del spec.

- [ ] **Paso 1: `FloorGeometryTests`.** Medidas en metros:

| Prueba | Caso | Esperado |
| --- | --- | --- |
| `TouchingPiecesDoNotOverlap` | 0,95 × 0,95 en (1, 1) y en (1,95, 1); 0,1 × 0,1 en (0,1, 1) y (0,2, 1) | falso |
| `PiecesThatShareAreaOverlap` | 0,95 × 0,95 en (1, 1) y en (1,90, 1) | cierto |
| `RotationMakesTwoPiecesOverlap` | 2 × 0,6 en (2, 2) y 0,6 × 0,6 en (2, 3): giro 0 y giro 90 | falso y cierto |
| `RotatedPiecesWhoseBoxesOverlapMayNotTouch` | 2 × 0,2 a 45° en (2, 2) y 0,2 × 0,2 en (2,8, 1,2) | falso |
| `APieceRotatedOutOfTheRoomIsNotInside` | local 18 × 12, 2 × 0,85 en (0,5, 6): giro 90 y giro 0, tolerancia 1 mm | cierto y falso |
| `AWallCenteredOnTheEdgeIsInsideWithTheEdgeTolerance` | 18 × 0,14 en (9, 0): 0,20 m y 1 mm | cierto y falso |
| `TheLastZoneThatContainsTheCenterWins` | dos zonas encimadas; centro en las dos, sólo en la primera, en el borde y en ninguna | segunda, primera, la del borde, nulo |

- [ ] **Paso 2: `FloorTests`.**
  - `ANewFloorIsEighteenByTwelveWithVersionZero`.
  - `ReplaceStoresTheLayoutInOrderAndBumpsTheVersion` y `AnIdenticalReplaceReturnsFalseAndKeepsTheVersion` (también con `370` contra
    `10` grados y con un cuarto decimal que redondea igual).
  - `RotationIsStoredBetweenZeroAndThreeSixty`: `-90` queda en `270`, `360` en `0` y `359.999` en `0`.
  - `TwoTablesWithTheSameNameAreRejected`: «Mesa 1» y « mesa 1 »; código, `FieldErrors` con `tables[1].name` y extensión `id`.
  - `RemovingAnOccupiedTableIsRejected` y `MovingAnOccupiedTableIsAccepted`.
  - `ATableOutsideTheRoomIsRejectedWithItsId`, `AZoneOutsideTheRoomIsRejectedWithItsId` y `AWallOnTheEdgeIsAccepted`.
  - `ATableOverAnObstacleIsRejected` (teoría: otra mesa, `Wall`, `Bar`, `Column`, `Plant`; revisa `id` y `otherId`).
  - `ATableOverADoorAWindowOrAZoneIsAccepted` y `TwoElementsMayOverlap`.
  - `ARejectedReplaceChangesNothing`: tras cada error, medidas, piezas y versión quedan como estaban.
  - `TheFirstBrokenRuleWins`: nombre repetido, mesa en uso y mesa por fuera a la vez responden `name_taken`.
- [ ] **Paso 3: `TableCheckTests`.**
  - `OpenKeepsTheTableNameAndTheOpenedTable`.
  - `MoveToChangesTheTableButNotTheOpenedTable`, `MovingToTheSameTableReturnsFalse`, `MovingAReleasedCheckIsRejected` (`closed`).
  - `ReleaseClosesTheCheck`, `ReleasingTwiceReturnsFalse`, `ReleasingACheckWithItemsIsRejected` (`has_items`).
  - `IsReplayOfComparesTheOpenedTableAndTheWaiter`: cierto después de mover; falso con otra mesa u otro mesero.

  `ItemsCount` no tiene método que lo mueva: la prueba lo fija por reflexión, con un comentario que diga que lo mueve la rebanada 2.
- [ ] **Paso 4: implementa.** `Replace` normaliza a variables locales, valida todo y sólo entonces cambia el agregado. Las piezas que
  siguen se actualizan en su instancia (EF las rastrea por clave); las demás se quitan o se agregan. `Overlaps` descarta primero por la
  distancia entre centros contra la suma de semidiagonales y después aplica SAT con `double`: las piezas no se cruzan si en algún eje
  `maxA <= minB + 0.001` o al revés, con los ejes normalizados.
- [ ] **Paso 5: compila y commit** `feat(pos): add the restaurant floor and table check domain`.

### Task 4: Persistencia, migración y dueños de datos

**Files:**

- Create: `POS.Application/Restaurant/{IFloorRepository,ITableCheckRepository}.cs`,
  `POS.Infrastructure/Persistence/Restaurant/{FloorRepository,TableCheckRepository}.cs`, migración `<timestamp>_AddRestaurantFloor.cs`
- Modify en `POS.Infrastructure`: `Persistence/PosDbContext.cs`, `Persistence/PosUnitOfWork.cs`, `Persistence/PosTenantDataPurger.cs`,
  `Persistence/PosUserReferenceProbe.cs`, `PosInfrastructureExtensions.cs`
- Test: `IT/RestaurantPersistenceTests.cs`, `IT/PosTenantDataPurgerTests.cs`, `IT/PosIsolationApiTests.cs`

**Interfaces:**

- Consumes: los tipos de la Tarea 3 e `IPosUnitOfWork`.
- Produces:

```csharp
public enum FloorLock { None, Share, Update }

public interface IFloorRepository
{
    Task<Floor?> FindAsync(Guid tenantId, FloorLock rowLock, CancellationToken cancellationToken);
    void Add(Floor floor);
}

public interface ITableCheckRepository
{
    Task<TableCheck?> FindAsync(Guid tenantId, TableCheckId id, bool forUpdate, CancellationToken cancellationToken);
    Task<IReadOnlyList<TableCheck>> ListOpenAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<bool> HasOpenAsync(Guid tenantId, Guid tableId, CancellationToken cancellationToken);
    void Add(TableCheck check);
}
```

- [ ] **Paso 1: `RestaurantPersistenceTests`,** con el molde de `PosPersistenceTests`:
  - `AFloorComesBackAsItWasSaved`: tres listas de dos piezas, giros `33.33`, medidas con tres decimales; mismo orden y valores en otro
    scope.
  - `TwoOpenChecksOnTheSameTableAreRejectedByThePartialIndex`: `PosDomainException` con `restaurant.table.occupied`.
  - `AReleasedCheckDoesNotBlockTheTable`.
  - `TheSameIdInAnotherTenantDoesNotCollide`: piezas y cuentas con los mismos `id` en dos tenants.
  - `TwoFirstFloorsForTheSameTenantAreAConcurrencyConflict`: `RequestConcurrencyException`.
- [ ] **Paso 2: purga y sonda.** `PosTenantDataPurgerTests` siembra una fila en cada una de las cinco tablas; sin eso falla, porque exige
  que toda tabla declarada tenga datos. En `PosIsolationApiTests`, que ya prueba la sonda, suma los casos de
  `waiter_id` y `closed_by`.
- [ ] **Paso 3: mapeo** según la tabla del spec, en un método `ConfigureRestaurant`. Enums como texto, nombres explícitos de PK e índice.
  `FindAsync` con candado usa `FromSqlInterpolated` con `FOR SHARE` o `FOR UPDATE` sobre la fila raíz y carga las colecciones **después**,
  ordenadas por `position`: así lee lo que dejó quien soltó el candado.
- [ ] **Paso 4: traducción de errores** en `PosUnitOfWork`, por nombre: `IX_table_checks_one_open_per_table` →
  `restaurant.table.occupied`; `PK_table_checks` → `restaurant.check.id_taken` (interno, como `pos.sale.id_taken`);
  `PK_restaurant_floors` → `RequestConcurrencyException("concurrency.conflict", …)`.
- [ ] **Paso 5: purgador y sonda.** En `Tables`, primero las hijas: `table_checks`, `floor_elements`, `dining_tables`, `dining_zones`,
  `restaurant_floors`.
- [ ] **Paso 6: migración.**

```powershell
dotnet ef migrations add AddRestaurantFloor --project src/Modules/Pos/Modules.Pos.Infrastructure --context PosDbContext -o Persistence/Migrations
```

  El `Up` sólo trae `CreateTable` y `CreateIndex`, y el índice parcial lleva `filter: "status = 'Open'"`.
- [ ] **Paso 7: compila y commit** `feat(pos): persist the restaurant floor and table checks`.

**Revisión del Bloque 2:** como SAT y candados no se ejecutan, el revisor sigue a mano la tabla del Paso 1 de la Tarea 3, comprueba que las
colecciones se leen después del candado y lee el `Up` completo.

---

## Bloque 3: casos de uso, API y documentación

### Task 5: Leer y guardar el salón

**Files:**

- Create en `POS.Application/Restaurant/`: `RestaurantDtos.cs`, `FloorMapping.cs`, `GetFloor.cs`, `ReplaceFloorLayout.cs` (comando,
  validador y handler)
- Create: `POS.Api/RestaurantEndpoints.cs`
- Modify: `REG/PosRegistration.cs` (`AddPosModule`), `src/Api/Program.cs:482`, `IT/PosApiHarness.cs`
- Test: `UT/Restaurant/{RestaurantTestDoubles,ReplaceFloorLayoutHandlerTests,ReplaceFloorLayoutValidatorTests}.cs`,
  `IT/RestaurantFloorApiTests.cs`

**Interfaces (Produces):**

```csharp
public sealed record GetFloorQuery(Guid TenantId);
public sealed record ReplaceFloorLayoutCommand(Guid TenantId, long ExpectedVersion, FloorLayoutRequest Layout);

public sealed record FloorLayoutRequest(decimal WidthM, decimal LengthM, IReadOnlyList<DiningZoneRequest>? Zones,
    IReadOnlyList<DiningTableRequest>? Tables, IReadOnlyList<FloorElementRequest>? Elements);  // enums como string
public sealed record FloorDto(long Version, decimal WidthM, decimal LengthM, IReadOnlyList<DiningZoneDto> Zones,
    IReadOnlyList<DiningTableDto> Tables, IReadOnlyList<FloorElementDto> Elements, FloorSummaryDto Summary);
public sealed record FloorSummaryDto(int TableCount, int OccupiedTableCount, int GuestCount);
public sealed record TableCheckSummaryDto(Guid Id, int GuestCount, DateTimeOffset OpenedAt, DateTimeOffset OpenedAtLocal, string WaiterName, bool HasItems);

internal static class FloorMapping
{
    public static FloorDto ToDto(Floor floor, IReadOnlyList<TableCheck> openChecks, TenantCalendar calendar);
}

public static IEndpointRouteBuilder MapRestaurantEndpoints(this IEndpointRouteBuilder endpoints);
```

  Los demás DTO llevan los campos del JSON del spec. Los handlers implementan las mismas interfaces de consulta y comando que los de Pos.
  En el harness: `EnableRestaurantAsync(...)` (prende `restaurant` después de `EnablePosAsync`) e
  `InviteMemberAsync(..., params string[] roles)`, que `InviteCashierAsync` pasa a usar.

- [ ] **Paso 1: unitarias.** Dobles en memoria de los dos repositorios. Handler:
  - `AStaleVersionIsRejectedBeforeAnyOtherRule`: versión vieja y nombre repetido dan `RequestConcurrencyException`.
  - `VersionZeroCreatesTheFloor` y `VersionOneWithoutAFloorIsAConflict`.
  - `AnIdenticalLayoutNeitherSavesNorAudits`.
  - `ASavedLayoutAuditsOnceInTheSameSave`: `restaurant.layout.updated`, recurso `restaurant_floor`.
  - `AnotherTenantIsForbiddenBeforeReading` y `WithoutThePermissionItIsForbidden`.

  Validador, una teoría por regla del spec, con el campo esperado: `seats` 0 y 21, local de 1,99 y 100,01, pieza de 0,04, `id` vacío,
  `id` repetido entre una mesa y un elemento, enum desconocido y enum numérico (`"0"`), nombre vacío y de 41, 201 mesas, lista ausente,
  elemento nulo dentro de una lista y giro de 361.
- [ ] **Paso 2: integración, `RestaurantFloorApiTests`.**
  - `ANewTenantReadsTheDefaultFloor`: `version` 0, 18, 12, listas vacías y cifras en cero.
  - `WhatIsSavedComesBackTheSame` (CA-7): el `GET` es igual a la respuesta del `PUT` y a lo enviado, con giros, pisos y elementos.
  - `TheZoneOfATableIsCalculated`, con una mesa sin zona (`null`).
  - `SavingWithoutIfMatchIsRejected` (428), `AStaleVersionIsAConflict` y `TwoFirstSavesAtOnceKeepOne`: 412; en la última, un 200 y un
    412.
  - `EachLayoutRuleAnswersItsCode` (CA-4, CA-8, CA-9): `name_taken` con `errors["tables[1].name"]`, `out_of_bounds` con `id`, `overlap`
    por giro con `id` y `otherId`.
  - `SwappingTwoTableNamesIsAccepted` y `ShrinkingTheRoomNamesThePieceLeftOutside`; en la segunda el `GET` siguiente no cambió.
  - `WithRestaurantOffNoRouteAnswersData` (CA-6): 403 en el `GET` y el `PUT`, también con `restaurant` prendida y `pos`
    apagada por SQL (`DisablePosAsync`; la consola no deja ese lote).
  - `AWaiterReadsTheFloorButCannotSaveIt` (200 y 403) y `AnotherTenantIsForbidden` (403, nunca 404).
- [ ] **Paso 3: implementa.** En el `PUT`: autoriza, valida, abre transacción, `FindAsync(Update)`, compara la versión (sin fila vale 0),
  `ListOpenAsync`, `Replace`, audita, guarda y confirma. El endpoint usa
  `IfMatchPrecondition.RequireVersion(header, IfMatchZero.Accepted, …)`. Los enums se leen por nombre exacto, sin aceptar números. Cada
  ruta lleva su `RequireAuthorization` y sus `ProducesProblem`; registra cada handler a mano en `AddPosModule`.
- [ ] **Paso 4: compila y commit** `feat(pos): read and save the restaurant floor`.

### Task 6: Abrir, mover y liberar cuentas

**Files:**

- Create en `POS.Application/Restaurant/`: `OpenTableCheck.cs`, `MoveTableCheck.cs`, `ReleaseTableCheck.cs`
- Modify: `POS.Application/Restaurant/{RestaurantDtos,FloorMapping}.cs`, `POS.Api/RestaurantEndpoints.cs`, `REG/PosRegistration.cs`
- Test: `UT/Restaurant/TableCheckHandlersTests.cs`, `IT/RestaurantChecksApiTests.cs`

**Interfaces:**

- Consumes: Tareas 3 a 5, `PosCashierResolver.ResolveAsync`, `IPosCashierLookup.FindNameAsync`, `ITenantClock.GetAsync`.
- Produces:

```csharp
public sealed record OpenTableCheckCommand(Guid TenantId, Guid Id, Guid TableId, int GuestCount);
public sealed record MoveTableCheckCommand(Guid TenantId, Guid CheckId, Guid TableId);
public sealed record ReleaseTableCheckCommand(Guid TenantId, Guid CheckId);
public sealed record TableCheckDto(Guid Id, Guid TableId, string TableName, int GuestCount, string Status, DateTimeOffset OpenedAt,
    DateTimeOffset OpenedAtLocal, string WaiterName, bool HasItems);
public sealed record TableCheckOpening(TableCheckDto Check, bool Created);
```

- [ ] **Paso 1: unitarias, `TableCheckHandlersTests`.**
  - `AReplayWinsOverAnOccupiedTable`: la mesa está ocupada por la misma cuenta; `Created` falso y ningún guardado.
  - `TheSameIdForAnotherTableOrWaiterIsAConflict` (teoría): `restaurant.check.id_conflict`.
  - `ACollisionOnSaveIsReadAgainOnce` (teoría: `occupied` e `id_taken`): si al releer hay repetición, responde esa cuenta; si no, sale
    `occupied` o `id_conflict`.
  - `AnUnknownTableIsRejected` (`restaurant.table.not_found`) y `AnUnknownCheckIsNotFound` (404).
  - `MovingToTheSameTableNeitherSavesNorAudits` y `ReleasingTwiceNeitherSavesNorAudits`.
  - `EachActionAuditsOnce`: `opened`, `moved` y `released`, recurso `table_check`.
  - `GuestCountOutsideOneToNinetyNineIsInvalid` y `WithoutThePermissionItIsForbidden` en los tres.
- [ ] **Paso 2: integración, `RestaurantChecksApiTests`.**
  - `OpeningATableOccupiesIt`: 201 y `Location`; el `GET /floor` trae `Occupied`, el resumen y las cifras 1 y 3; `waiterName` no contiene
    `@`.
  - `TwoWaitersAtOnceOnlyOneOpensTheTable` (CA-1): `Task.WhenAll` con dos miembros e `id` distintos; un 201, un 422 `occupied` y una
    sola fila.
  - `RepeatingTheSameIdDoesNotDuplicateTheCheck` (CA-3): 201, 200 y una fila; y dos envíos iguales a la vez dan un 201 y un 200.
  - `RetryingAnOpenAfterTheCheckMovedReturnsTheSameCheck`: 200 con la mesa nueva.
  - `AnOccupiedTableCannotBeRemovedButCanBeMoved` (CA-2): `in_use` con `id`; después otro `PUT` le cambia `x` y la cuenta sigue.
  - `RemovingATableWhileItIsOpenedNeverLeavesAnOrphanCheck`: `PUT` sin la mesa y `POST /checks` a la vez; termina en `in_use` con cuenta,
    o en `restaurant.table.not_found` sin cuenta. Nunca los dos bien.
  - `MovingFreesTheOldTable` y `MovingToAnOccupiedTableIsRejected`.
  - `ReleasingACheckWithItemsIsRejected` (CA-5): sube `items_count` con `ExecuteSqlAsync`; después lo baja y liberar deja la mesa libre.
  - `ACheckOfAnotherTenantIsNotFound`: el mismo `id` pedido desde otro tenant propio da 404; por la ruta del tenant ajeno, 403.
  - `ServingDoesNotBumpTheLayoutVersion`: un `If-Match` leído antes de abrir la mesa sigue sirviendo.
  - `WithRestaurantOffTheCheckRoutesAreForbidden` (CA-6) y `ACashierCannotServeTables` (lee el salón, 403 en los tres `POST`).
- [ ] **Paso 3: implementa** en el orden del spec. Abrir: autoriza, valida, mesero y nombre, transacción, salón con `Share`, cuenta por
  `id` (repetición o conflicto), mesa, `HasOpenAsync`, alta, auditoría, guardado. Se atrapan los choques `restaurant.table.occupied` y
  `restaurant.check.id_taken`, se hace `ResetAsync` y se relee una vez; `id_taken` nunca sale por HTTP. Mover: salón `Share`, después
  cuenta `forUpdate`. Liberar: sólo la cuenta.
- [ ] **Paso 4: compila y commit** `feat(pos): open, move and release table checks`.

### Task 7: Documentación y cierre del bloque

**Files:**

- Modify: `README.md` (claves y dependencias de «Módulos por tenant», ~1022, 1046 y 1191; tabla de rutas ~1559; sección nueva «Restaurante:
  salón y mesas» después de «POS: caja y ventas»), `.claude/rules/quotations-pos-catalog.md`

- [ ] **Paso 1: README.** Las cinco rutas con permiso y para qué, los márgenes de 0,20 m y 1 mm, y «prende `restaurant` después de
  terminar el rollout». Enlaza el spec; no lo copies.
- [ ] **Paso 2: regla del módulo,** tres viñetas: el candado salón → cuenta y la repetición antes que `occupied`; `items_count` lo mueve
  la rebanada 2, bajo el `FOR UPDATE` de la cuenta; una plantilla con `RequiredModule` se siembra una vez, así que un permiso nuevo de
  Mesero o Cocina no llega solo a los tenants que ya los tienen.
- [ ] **Paso 3: verificación del bloque.** `dotnet build Backend.slnx` con `0 Error(s)` y `.\scripts\test-feature.ps1 -DryRun`. Copia sus
  avisos literales en el reporte. El de `tests/ArchitectureTests/` es esperado y va al comentario de cierre con su motivo: listas de roles
  y permisos.
- [ ] **Paso 4: commit** `docs(pos): document the restaurant floor routes`.

**Revisión del Bloque 3 y final:** un revisor de sólo lectura, sin el contexto de quien implementó, recorre toda la rama contra los CA del
spec. Revisa los dos `Up` y, como nada se ejecutó, lee las pruebas buscando las que no podrían fallar.

El comentario de cierre dice «pruebas escritas, sin ejecutar; compila», deja la línea `Risk:` y nombra las clases que el gate de noche corre
por primera vez: `FloorGeometryTests`, `FloorTests`, `TableCheckTests`, `RestaurantPersistenceTests`, `RestaurantFloorApiTests`,
`RestaurantChecksApiTests` y `RestaurantRoleTemplatesTests`.
