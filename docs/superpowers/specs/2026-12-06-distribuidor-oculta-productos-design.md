# El tenant del distribuidor nace con «Productos» escondido del menú

- Tarjeta: https://trello.com/c/OQjk4nVF (`[backend]`).
- Rama `feature/distribuidor-oculta-productos`, desde `develop`.
- Base: spec [2026-12-05 «Esconder un módulo del menú»](2026-12-05-esconder-modulo-del-menu-design.md) (columna
  `tenancy.tenant_modules.hidden_in_menu`, `TenantModule.ChangeMenuVisibility`, `hiddenInMenu` en `GET .../modules`). La
  pantalla que esconde la entrada es de esa necesidad (tarjeta frontend https://trello.com/c/phA02nVB), no de ésta.

## 1. Qué y por qué

Pedido (copia literal del título de la tarjeta; la descripción está vacía):

> cuando un mayorista invita a un distribuidor debe ocultarse el item de productos del menú sidebar del distribuidor; el
> distribuidor sólo nace con los módulos productos (oculto el item del sidebar), compras y proveedores

Hoy el tenant que nace al aceptar la invitación (`mode = NewTenant`) ya tiene sólo `catalog`, `suppliers` y `purchases`
(`WholesaleModuleSets.InvitedDistributor`, decisión del owner 2026-11-23), pero `catalog` nace visible en el menú. `catalog`
no se puede quitar porque `purchases` depende de él (`TenantModuleKeys.Dependencies`), así que lo que falta es que nazca con
`hidden_in_menu = true`. Lo único nuevo es ese valor inicial.

Criterios de aceptación:

1. El tenant que nace al aceptar una invitación de mayorista (camino `NewTenant` y el reintento sobre el tenant reservado)
   queda con los módulos `catalog`, `suppliers` y `purchases` activos, y `catalog` con `HiddenInMenu = true`.
2. `suppliers` y `purchases` **no** quedan ocultos.
3. Vincular un tenant existente (`LinkTenantChoice`) **no** cambia la visibilidad del menú de ese tenant.
4. La respuesta existente donde el frontend lee `hiddenInMenu` (`GET /api/v1/tenants/{tenantId}/modules`) lo refleja, sin
   campos nuevos.

Prototipo: ninguno (backend).

Necesidad: ninguna.

**Contrato HTTP:** no cambia. Ninguna ruta, campo, código de error ni permiso nuevo; `AcceptedInvitationDto.EnabledModules`
sigue igual y `hiddenInMenu` ya existe en `TenantModuleResponse` y en `OperatorTenantModuleDto`.

**Arquitectura:** no cambia. Ninguna referencia nueva entre módulos ni entre capas: `Modules.Wholesale.Application` ya usa
`ITenantRegistration` (Tenancy.Application) y `TenantModuleKey` (Tenancy.Domain). Cambia la firma de un método de un puerto
que ya cruza, sin tocar `tests/ArchitectureTests/`.

**Migraciones:** ninguna. La columna existe desde `20261206011917_AddTenantModuleHiddenInMenu`. No hay backfill de los
distribuidores ya creados (sería un `UPDATE` que pisa un valor guardado en un `Up`): para ellos está la ruta de la consola
`POST .../operator/tenants/{targetTenantId}/modules/catalog/menu-visibility`. Queda fuera de alcance, no como decisión
abierta.

## 2. Diseño

### Elegido: el alta invitada recibe qué módulos nacen escondidos

`ITenantRegistration.RegisterInvitedTenantAsync` suma un parámetro, justo después de `modules`:

```csharp
Task<bool> RegisterInvitedTenantAsync(
    TenantId tenantId,
    Guid ownerUserId,
    TenantRegistrationData data,
    IReadOnlyList<TenantModuleKey> modules,
    IReadOnlyCollection<TenantModuleKey> hiddenInMenu,
    string correlationId,
    CancellationToken cancellationToken);
```

- **Quién decide qué se esconde:** Mayorista, como ya decide qué módulos nacen (D-21: reglas de Mayorista sobre claves de
  Tenancy). `WholesaleModuleSets` suma `InvitedDistributorHiddenInMenu = [TenantModuleKeys.Catalog]`, con su comentario
  citando esta tarjeta. `DistributorInvitationService.PlanTargetAsync` (caso `NewTenantChoice`) lo pasa en la llamada.
- **Quién valida:** Tenancy, igual que hoy con `EnsureClosedModuleSet` (ruling W11 (a): «la lista la arma otro módulo, así
  que no se confía en ella»). Un método privado nuevo en `TenantRegistrationService`, llamado junto a `EnsureClosedModuleSet`
  y **antes** del candado, lanza `ArgumentException` (`nameof(hiddenInMenu)`) si una clave de `hiddenInMenu` no está en
  `modules` o no cumple `TenantModule.SupportsMenuHiding(key)`. `null` → `ArgumentNullException`. Es un error de
  programación del llamador, no del usuario: 500, como el de módulos repetidos.
- **Quién escribe:** `AddOwnedTenant` recibe el conjunto a esconder. Al crear cada fila con `TenantModule.Create(...)`, si la
  clave está en el conjunto llama `row.ChangeMenuVisibility(true)` antes de `tenantModuleRepository.Add(row)`. La fila nace
  `Active`, así que la regla de dominio «esconder exige activa» se cumple sin caso especial. `RegisterMemberWorkspaceAsync`
  pasa un conjunto vacío (nada cambia para el workspace de un miembro). `RegisterOwnerTenantAsync` no usa `AddOwnedTenant` y
  no se toca.
- **Atomicidad:** el valor viaja en el mismo `SaveChangesAsync` que el tenant, sus módulos, la membresía, la auditoría y el
  outbox, bajo el candado del tenant reservado. Un tenant invitado nunca existe con `catalog` visible.
- **Reintento (criterio 1):** los dos caminos de reintento no escriben en Tenancy y encuentran lo que dejó el primer intento.
  `RegisterInvitedTenantAsync` con el tenant ya existente devuelve `false` sin escribir, y
  `DistributorInvitationService.OverExistingReservedTenant` (D-17 y Review Focus 1) ni lo llama. Como el alta es atómica, si
  el tenant reservado existe, ya nació con `catalog` escondido.
- **Vincular (criterio 3):** `LinkTenantChoice` va por `ITenantModuleGrants.EnsureActiveAsync`, que no se toca y no conoce
  `hidden_in_menu`. Una fila de `catalog` que se prende ahí nace con `false` y una existente conserva su valor.
- **Auditoría:** no se agrega una entrada `tenancy.module.menu_hidden`. Es el estado con que nace la fila, igual que los
  módulos mismos, que tampoco se auditan uno por uno en el alta: lo cubre `tenancy.tenant.registered`. La de
  `menu_hidden`/`menu_shown` es de un **cambio** hecho por el operador (spec 2026-12-05).
- **Sin `ITenantAccessVersion.BumpAsync` ni `tenant_changes`:** el valor no altera permisos ni el estado del módulo (mismo
  criterio que `ChangeModuleMenuVisibilityHandler`).

### Descartado: esconder después del alta, con otra llamada

Llamar a la visibilidad del menú después de `RegisterInvitedTenantAsync` (un puerto nuevo en Tenancy, o reutilizar
`ChangeModuleMenuVisibilityHandler`):

- `ChangeModuleMenuVisibilityHandler` exige `operator.modules.manage` y el tenant operador
  (`OperatorAuthorization.EnsureAuthorized`): el distribuidor que acepta no lo tiene. Reusarlo obligaría a saltarse esa
  autorización, que es justo un atajo.
- Un puerto nuevo sería otra transacción: si el proceso cae entre las dos, el tenant queda con «Productos» visible, y el
  reintento no lo arregla porque `OverExistingReservedTenant` no escribe en Tenancy. Arreglarlo pediría hacer idempotente
  también ese camino, con más código y una ventana igual.
- Suma una interfaz y una implementación para algo que el alta ya sabe hacer en su propio `SaveChangesAsync`.

### Descartado: cambiar `modules` por una lista de registros `(clave, escondido)`

Cambia el tipo de un parámetro que `WholesaleModuleSets`, `FakeTenancy`, el `AcceptedInvitationDto` y las pruebas usan como
lista de claves, y obliga a convertir en todos esos lugares. Un parámetro aparte deja `modules` como está y hace explícito,
en cada llamada, qué se esconde.

## 3. Código a imitar

- **Validación del conjunto que llega de otro módulo:** `TenantRegistrationService.EnsureClosedModuleSet`
  (`src/Modules/Tenancy/Modules.Tenancy.Application/TenantRegistrationService.cs:336-354`): `ArgumentException` antes del
  candado, con `nameof` del parámetro.
- **Cambiar la visibilidad en el agregado:** `ChangeModuleMenuVisibilityHandler`
  (`src/Modules/Tenancy/Modules.Tenancy.Application/ChangeModuleMenuVisibility.cs:72`), `row.ChangeMenuVisibility(hidden)`;
  la regla vive en `TenantModule` (`src/Modules/Tenancy/Modules.Tenancy.Domain/TenantModule.cs:57-90`).
- **Un conjunto de Mayorista sobre claves de Tenancy, con su prueba:** `WholesaleModuleSets.InvitedDistributor` y
  `WholesaleModuleSetsTests`.
- **Prueba unitaria del alta invitada:** `TenantRegistrationServiceTests.RegisterInvitedTenantCreatesTheTenantWithTheReservedIdAndTheGivenModules`
  (`InvitedFixture`, `invited.Modules.Added`).
- **Prueba unitaria de la aceptación:** `DistributorInvitationServiceTests.NewTenantCreatesTheReservedTenantSupplierAndCustomerAndActivates`
  (lee `_tenancy.Registered`).
- **Prueba de integración de la aceptación:** `InvitationAcceptanceApiTests.NewTenantCreatesOnlyCatalogSuppliersAndPurchasesEvenWithSignupDisabled`
  (SQL sobre `tenancy.tenant_modules`) y `LinkTenantEnablesSuppliersAndPurchasesAndKeepsTheRest` (vincular con
  `WholesaleApiHarness.NewTenantAsync` y `CreateSession(Factory, subjectId, tenantId)`).
- **Lectura de `hiddenInMenu` por HTTP:** `TenantModulesApiTests` (línea ~189, la prueba del spec 2026-12-05).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; no inventar; commits con trailers `Session:` y
  `Co-Authored-By:`; antes de commitear, `git branch --show-current`.
- `CLAUDE.md` § Convenciones: BFF (el frontend ya lee `hiddenInMenu`; no se agrega nada a la respuesta); ningún status armado
  a mano.
- `CLAUDE.md` § Gotchas: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`/`Out-File`; revisar
  `git diff --cached` sin mojibake.
- `CLAUDE.md` § «IMPORTANTE: el `Up` de una migración nunca borra datos»: no aplica porque no hay migración; **no** escribas
  un backfill de los distribuidores existentes.
- `.claude/rules/mayorista-compras.md`, «La aceptación confirma su marca antes de la primera escritura en otro módulo»: la
  escritura nueva va dentro del `WriteAsync` del plan (la llamada a `RegisterInvitedTenantAsync` ya está ahí), no antes de
  la marca. «La aceptación no es atómica entre módulos»: no reordenes los pasos.
- `.claude/rules/tenancy-y-servicios.md`: `INewTenantProvisioning` corre después del commit y no es atómico; este cambio no
  va ahí, va en el commit del alta.
- `CLAUDE.md` raíz del workspace, presupuesto de pruebas: integración filtrada por nombre de prueba mientras se itera;
  nunca dos corridas de integración a la vez.

## 5. Archivos

Producción:

- `src/Modules/Tenancy/Modules.Tenancy.Application/ITenantRegistration.cs`: parámetro `hiddenInMenu` y su `<param>` en el
  XML doc de `RegisterInvitedTenantAsync`.
- `src/Modules/Tenancy/Modules.Tenancy.Application/TenantRegistrationService.cs`: el parámetro, la validación nueva junto a
  `EnsureClosedModuleSet`, y `AddOwnedTenant` con el conjunto a esconder (`RegisterMemberWorkspaceAsync` pasa vacío).
- `src/Modules/Wholesale/Modules.Wholesale.Application/WholesaleModuleSets.cs`: `InvitedDistributorHiddenInMenu`.
- `src/Modules/Wholesale/Modules.Wholesale.Application/DistributorInvitationService.cs`: la llamada del caso
  `NewTenantChoice` pasa `WholesaleModuleSets.InvitedDistributorHiddenInMenu`.

Pruebas (nuevas o con la firma nueva):

- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantRegistrationServiceTests.cs`: pruebas nuevas del paso 1; las
  llamadas existentes a `RegisterInvitedTenantAsync` pasan `[]`.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/CreateMemberWorkspaceHandlerTests.cs`: `RecordingRegistration` con la
  firma nueva (sólo compila).
- `tests/Modules/Identity/Modules.Identity.IntegrationTests/PasswordAuthApiTests.cs`: `ThrowingRegistration` y
  `SkipEnsureRegistration` con la firma nueva, pasando el parámetro al `inner` (sólo compila).
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorFakes.cs`: `FakeTenancy.RegisterInvitedTenantAsync` con la
  firma nueva y el conjunto guardado en `Registered` (sumar el campo `HiddenInMenu` a la tupla).
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/WholesaleModuleSetsTests.cs`: prueba nueva del paso 2.
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorInvitationServiceTests.cs`: prueba nueva del paso 3.
- `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/InvitationAcceptanceApiTests.cs`: pruebas nuevas del paso 4.

Ningún archivo de `src/Api`, de `Infrastructure`, de migraciones ni de `tests/ArchitectureTests/`.

## 6. Pasos

Cada paso es un commit. Los pasos 1 a 3 son un bloque (unitarias, RED por compilación o por aserción); el paso 4 es la
integración, filtrada por nombre.

### Paso 1. Tenancy: el alta invitada esconde lo que le piden, y nada más (criterios 1 y 2, en Tenancy)

Pruebas primero, en `TenantRegistrationServiceTests`:

- `RegisterInvitedTenantHidesFromTheMenuOnlyTheRequestedModules`: con `modules = [catalog, suppliers, purchases]` y
  `hiddenInMenu = [catalog]`, `invited.Modules.Added` tiene la fila `catalog` con `HiddenInMenu == true` y `Status ==
  Active`, y `suppliers` y `purchases` con `HiddenInMenu == false`; un solo `save` y un solo `commit` (la visibilidad va en
  el mismo commit que el tenant).
- `RegisterInvitedTenantWithNothingToHideLeavesEveryModuleVisible`: con `hiddenInMenu = []`, todas las filas con
  `HiddenInMenu == false`.
- `RegisterInvitedTenantRejectsHidingAModuleItDoesNotGrant`: `hiddenInMenu = [catalog]` con `modules` sin `catalog` (por
  ejemplo `[customers]`) → `ArgumentException`, sin `lock:` en `invited.Steps` y nada agregado.
- `RegisterInvitedTenantRejectsHidingAModuleThatCannotBeHidden`: `hiddenInMenu = [suppliers]` con `suppliers` en `modules`
  → `ArgumentException` (`TenantModule.SupportsMenuHiding` es falso), sin candado ni escritura.
- `RegisterInvitedTenantRetryDoesNotTouchTheMenuVisibility`: primer llamado con `hiddenInMenu = [catalog]`, segundo con
  `[]` para el mismo owner → devuelve `false`, no hay `save` ni `commit` en el segundo, y la fila `catalog` sigue con
  `HiddenInMenu == true` (cubre el reintento del criterio 1 en Tenancy).

RED: no compila (la firma no tiene el parámetro). Evidencia: la salida del build.

Cambio: el parámetro en `ITenantRegistration` y `TenantRegistrationService`, la validación nueva, `AddOwnedTenant` con el
conjunto, `RegisterMemberWorkspaceAsync` con vacío, y los fakes y decoradores de pruebas con la firma nueva
(`CreateMemberWorkspaceHandlerTests`, `PasswordAuthApiTests`, `DistributorFakes` pasando el valor). Las llamadas existentes
de `TenantRegistrationServiceTests` pasan `[]`. Para que compile en el mismo commit, `DistributorInvitationService` pasa
`[]` en este paso; el paso 3 lo cambia.

### Paso 2. Mayorista: el conjunto a esconder del distribuidor invitado

Prueba primero, en `WholesaleModuleSetsTests`:

- `InvitedDistributorHidesOnlyCatalogFromTheMenu`: `WholesaleModuleSets.InvitedDistributorHiddenInMenu` es exactamente
  `["catalog"]`, cada clave está en `InvitedDistributor` y cumple `TenantModule.SupportsMenuHiding` (así Tenancy nunca lo
  rechaza), y no contiene `suppliers` ni `purchases`.

RED: no compila (no existe el miembro).

Cambio: `InvitedDistributorHiddenInMenu` en `WholesaleModuleSets`, con el comentario que cite la tarjeta y diga por qué
`catalog` se esconde y no se quita (`purchases` depende de él).

### Paso 3. Mayorista: la aceptación con tenant nuevo pide esconder catálogo; la vinculación no (criterios 1 y 3, en Mayorista)

Pruebas primero, en `DistributorInvitationServiceTests`:

- `NewTenantRegistersTheReservedTenantWithCatalogHiddenFromTheMenu`: aceptar con `NewTenantChoice` deja en
  `_tenancy.Registered` una entrada con `HiddenInMenu` igual a `WholesaleModuleSets.InvitedDistributorHiddenInMenu`.
- `ARetryOverTheReservedTenantRegistersNothingNew`: si ya existe el tenant reservado del usuario (como en
  `AReservedTenantThatExistsWinsOverTheRequestedMode`), la aceptación no agrega nada a `_tenancy.Registered` (lo escondido
  es lo que dejó el alta atómica). Si una prueba existente ya afirma `Assert.Empty(_tenancy.Registered)` en ese caso, se
  extiende ésa en vez de duplicarla.

RED: la primera falla por aserción (el paso 1 dejó `[]`). La segunda puede pasar de entrada: es de regresión, y se dice así
en el commit.

Cambio: `DistributorInvitationService`, caso `NewTenantChoice`, pasa `WholesaleModuleSets.InvitedDistributorHiddenInMenu`.
El caso `LinkTenantChoice` no se toca.

### Paso 4. Integración: lo guardado y lo que lee el frontend (criterios 1, 2, 3 y 4 de punta a punta)

Pruebas primero, en `InvitationAcceptanceApiTests`:

- `NewTenantIsBornWithCatalogHiddenFromTheMenuAndTheRestVisible`: aceptar con `mode = NewTenant`; luego, con
  `WholesaleApiHarness.CreateSession(Factory, userId, accepted.TenantId)`, `GET /api/v1/tenants/{accepted.TenantId}/modules`
  responde 200 y, en `modules`, `catalog` tiene `enabled = true` y `hiddenInMenu = true`, y `suppliers` y `purchases`
  `enabled = true` y `hiddenInMenu = false` (criterios 1, 2 y 4). Además, SQL sobre `tenancy.tenant_modules`:
  `hidden_in_menu` es `true` sólo en la fila `catalog` (prueba que el valor se guardó y no lo pierde el `HasDefaultValue`).
  Después, repetir el accept (como en `NewTenantCreatesTheLinkedSupplierInTheDistributorAndTheCustomerInTheWholesaler`):
  `created = false` y `catalog` sigue con `hidden_in_menu = true` (reintento del criterio 1).
- `LinkTenantDoesNotHideAnyModuleFromTheMenu`: un tenant de `WholesaleApiHarness.NewTenantAsync` con `catalog` y
  `customers`, aceptar con `mode = LinkTenant`; después, `hidden_in_menu` es `false` en todas sus filas de
  `tenancy.tenant_modules` (criterio 3).

RED: para tener el RED literal de la primera, escríbela y córrela filtrada **antes** del cambio de producción del paso 3
(falla con `hiddenInMenu = false` en `catalog`) y commitéala junto con el paso 4. La segunda es de regresión y pasa de
entrada; el commit lo dice.

Cambio: ninguno de producción. Integración filtrada por nombre
(`--filter "FullyQualifiedName~NewTenantIsBornWithCatalogHiddenFromTheMenuAndTheRestVisible|FullyQualifiedName~LinkTenantDoesNotHideAnyModuleFromTheMenu"`)
y, al final del bloque, la clase `InvitationAcceptanceApiTests` una vez, más `TenantRegistrationServiceTests` y las
unitarias de Mayorista. Las pruebas de `PasswordAuthApiTests` sólo cambian de firma: basta que compilen.

Cobertura de criterios: 1 (pasos 1, 3 y 4), 2 (pasos 1, 2 y 4), 3 (pasos 3 y 4), 4 (paso 4).

## 7. Atajos prohibidos

Además de la lista base (`atajos.md` del plugin):

- Esconder `catalog` desde Mayorista con SQL crudo sobre `tenancy.tenant_modules`, o con un adaptador de Bootstrapper que
  escriba esa tabla: la regla es del agregado `TenantModule`.
- Reusar `ChangeModuleMenuVisibilityHandler` o saltarse `OperatorAuthorization` para esconder desde la aceptación.
- Esconder en un paso aparte después de `RegisterInvitedTenantAsync` (otra transacción): rompe la atomicidad y el reintento.
- Esconder siempre `catalog` dentro de Tenancy para todo alta invitada, sin que lo pida el llamador: la decisión es de
  Mayorista (D-21), y Tenancy no sabe quién lo invoca.
- Poner `HiddenInMenu` con un `set` público, un constructor nuevo o un `Create` con bandera en `TenantModule` para saltar
  `ChangeMenuVisibility` y su regla de fila activa.
- Un parámetro opcional (`= null` o `= default`) en el puerto para no tocar los fakes: cada llamador tiene que decir qué
  esconde.
- Un backfill o un `UPDATE` de los distribuidores existentes en una migración.
- Tocar `AcceptedInvitationDto`, `TenantModuleResponse` u `OperatorTenantModuleDto`.

## 8. Lo que queda al criterio del implementador

- El nombre del método privado de validación y el texto de las `ArgumentException` (en inglés, como los de
  `EnsureClosedModuleSet`).
- El tipo concreto que recibe `AddOwnedTenant` para el conjunto (`IReadOnlyCollection<TenantModuleKey>` o un
  `HashSet`), mientras la firma pública sea la de § 2.
- Cómo se nombra el campo nuevo en la tupla de `FakeTenancy.Registered` y si las pruebas existentes que la desarman por
  posición se ajustan con nombre.
- Si el `GET .../modules` de la prueba del paso 4 se deserializa a un record local o se lee con `JsonElement`, como hacen
  `TenantModulesApiTests` y `OperatorConsoleApiTests`.
- Sumar el `<param name="hiddenInMenu">` al XML doc del puerto con el porqué (decisión de Mayorista, validado por Tenancy,
  mismo commit que el alta).
