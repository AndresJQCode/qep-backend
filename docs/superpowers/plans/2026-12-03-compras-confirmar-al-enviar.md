# Compras: confirmar automáticamente al enviar — Plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking. Por `CLAUDE.md` § «Ejecución de planes: por bloques», un implementador por **bloque** (A = tareas 1-2, B = tareas 3-5); cada tarea conserva su commit; el implementador **no** corre el gate.

**Goal:** Un ajuste por tenant (`autoConfirmOnSend`, apagado por defecto) hace que «Enviar» una orden de compra externa la deje `Confirmed` en el mismo guardado.

**Architecture:** Entidad `PurchasesSettings` (Domain) con tabla `purchases.settings` y repositorio propio de Compras; `TransitionPurchaseOrderHandler` lo lee en el caso `Send` de una orden no vinculada y llama a un método de dominio nuevo que envía y confirma tal cual se pidió. `GET/PUT /purchases/settings` y el permiso `purchases.settings.manage`.

**Tech Stack:** .NET 10, EF Core + Npgsql, xUnit, FluentValidation, ASP.NET minimal APIs.

**Spec:** `docs/superpowers/specs/2026-12-03-compras-confirmar-al-enviar-design.md` (aprobado por el owner el 2026-12-03, tarjeta <https://trello.com/c/cAq5Gay5>).

## Global Constraints

- Valor por defecto del ajuste: **apagado**; sin fila, `autoConfirmOnSend = false` y `version = 0`.
- Las órdenes **vinculadas** (`order.IsLinked`) ignoran el ajuste: nunca se auto-confirman.
- `Send` + `Confirm` en **un solo** `SaveChangesAsync`; auditoría `purchases.order.sent` (sin `confirmed` aparte).
- Permiso nuevo `purchases.settings.manage`: categoría «Compras», `RequiredModules: [purchases]`, solo al rol de fábrica `admin`; sin migración de roles.
- Constante **y** política en `AddAuthorization` (sin política, `RequireAuthorization` da 500, no 403).
- Rutas bajo `/api/v1/tenants/{tenantId:guid}/purchases/settings`; `GET` con `purchases.order.read`, `PUT` con `purchases.settings.manage`.
- Versión en el cuerpo (no `If-Match`); versión distinta de la actual → 412 `concurrency.conflict` sin tocar nada; repetir el mismo valor → 200 sin subir la versión ni auditar.
- Otro tenant → 403 `authorization.denied`, nunca 404. Con el módulo apagado, 403 pelado (sin `tenancy.module_not_enabled`).
- La migración solo crea `purchases.settings`; el `Up` no borra datos.
- Los `.cs` se editan con la herramienta de edición, no con `Set-Content`/`Out-File` de PowerShell 5.1 (mojibake).
- Rutas absolutas del worktree `…\qep-backend-worktrees\compras-confirmar-al-enviar` y `Set-Location` a él en cada llamada de PowerShell; tras cada tarea, `git status --short` también en el checkout principal.
- `docs/estado.md` **no** se toca en esta rama.
- Commits en inglés, conventional, con `Session:` y `Co-Authored-By:` (ver `CLAUDE.md`).

## Review Focus

- Orden **vinculada** con el ajuste encendido: `Send` la deja `Sent` (Tarea 2).
- Orden externa con una línea sin cantidad o sin costo: queda `Sent`, no lanza (Tarea 1).
- Dos `PUT` con `version = 0` a la vez: uno crea, el otro responde 412, nunca 500 (Tarea 5).
- Rol `advisor`, `billing` y `cashier` sin el permiso nuevo; sin él el `PUT` es 403 y el `GET` sigue funcionando con `purchases.order.read` (Tareas 4 y 5).
- Apagar el ajuste después no toca órdenes ya `Confirmed`; solo cambia las próximas (Tarea 2).

---

## Bloque A — dominio y `Send`

### Task 1: `PurchasesSettings` y `PurchaseOrder.SendAutoConfirmed`

**Files:**
- Create: `src/Modules/Purchases/Modules.Purchases.Domain/PurchasesSettings.cs`
- Modify: `src/Modules/Purchases/Modules.Purchases.Domain/PurchaseOrder.cs` (junto a `Send`, línea ~155)
- Test: `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchaseOrderTests.cs`, `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchasesSettingsTests.cs`

**Interfaces:**
- Produces: `sealed class PurchasesSettings` con `Guid TenantId`, `bool AutoConfirmOnSend`, `long Version`, `DateTimeOffset UpdatedAt`; `static PurchasesSettings Create(Guid tenantId, bool autoConfirmOnSend, DateTimeOffset now)` (versión 1); `bool SetAutoConfirmOnSend(bool value, DateTimeOffset now)` (devuelve `false` y no toca nada si ya tenía ese valor; si cambia, sube `Version` y `UpdatedAt`).
- Produces: `bool PurchaseOrder.SendAutoConfirmed(Guid memberId, DateTimeOffset now)` — `Send` y, si **todas** las líneas traen `Quantity` y `UnitCost`, `Confirm` con `PurchaseOrderLineConfirmation(line.Id, line.Quantity.Value, line.UnitCost.Value)` por línea; devuelve `true` si quedó `Confirmed`, `false` si quedó `Sent`. Una orden vinculada lanza el mismo `InvalidOperationException` que `Send`.

- [ ] **Step 1: Escribe las pruebas que fallan.** En `PurchaseOrderTests`: `SendAutoConfirmedLeavesTheOrderConfirmedAsRequested` (estado `Confirmed`, `ConfirmedWithChanges` falso, cada línea `Unchanged`, `History` termina en `Sent` y luego `Confirmed`, mismo `memberId`, `Version` = la de `Send` + `Confirm`) y `SendAutoConfirmedLeavesTheOrderSentWhenALineHasNoCost` (devuelve `false`, estado `Sent`). En `PurchasesSettingsTests`: `CreateStartsAtVersionOne`, `SettingTheSameValueChangesNothing` (devuelve `false`, versión igual), `SettingANewValueBumpsTheVersion`. Usa los helpers `Order()`, `Line(...)`, `MemberId`, `Now` de `PurchaseOrderTestData`.
- [ ] **Step 2: Corre RED.** `dotnet test tests/Modules/Purchases/Modules.Purchases.UnitTests --filter "FullyQualifiedName~SendAutoConfirmed|FullyQualifiedName~PurchasesSettingsTests"`. Esperado: error de compilación (símbolos inexistentes). La evidencia es la salida del build, sin contenedores.
- [ ] **Step 3: Implementa** `PurchasesSettings` (constructor privado, como `WmsSettings`) y `PurchaseOrder.SendAutoConfirmed` reutilizando `Send` y `Confirm`; sin copiar su lógica.
- [ ] **Step 4: Corre GREEN** con el mismo filtro. Esperado: pasan. Corre también `FullyQualifiedName~PurchaseOrderTests` para ver que `Send` y `Confirm` no cambiaron.
- [ ] **Step 5: Commit** `feat(purchases): add PurchasesSettings and SendAutoConfirmed`.

### Task 2: el handler de `Send` lee el ajuste

**Files:**
- Modify: `src/Modules/Purchases/Modules.Purchases.Application/Ports.cs` (puerto nuevo), `src/Modules/Purchases/Modules.Purchases.Application/TransitionPurchaseOrder.cs:101-103` (caso `Send` no vinculada)
- Modify: `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchasesFakes.cs` (fake), el constructor de `TransitionPurchaseOrderHandler` en las pruebas existentes (`TransitionPurchaseOrderEmailTests`, `LinkedPurchaseOrderHandlersTests`, `PurchaseOrderReceivedEventTests`)
- Test: `tests/Modules/Purchases/Modules.Purchases.UnitTests/TransitionPurchaseOrderAutoConfirmTests.cs`

**Interfaces:**
- Consumes: `PurchasesSettings`, `PurchaseOrder.SendAutoConfirmed` (Tarea 1).
- Produces: `interface IPurchasesSettingsRepository` en `Ports.cs` con `Task<PurchasesSettings?> FindAsync(Guid tenantId, CancellationToken ct)`, `Task<PurchasesSettings?> FindForUpdateAsync(Guid tenantId, CancellationToken ct)` y `void Add(PurchasesSettings settings)`. `TransitionPurchaseOrderHandler` recibe `IPurchasesSettingsRepository settings` como último parámetro del constructor primario.

- [ ] **Step 1: Escribe las pruebas que fallan** (`TransitionPurchaseOrderAutoConfirmTests`, con el fake del repositorio y el `FakePurchasesUnitOfWork`): `SendWithTheSwitchOnConfirmsAnExternalOrderInOneSave` (estado `Confirmed`, **un** `SaveChangesAsync`, una sola auditoría con la acción `PurchasesAuditActions.Sent`), `SendWithTheSwitchOnLeavesALinkedOrderSent` (orden vinculada: queda `Sent`, no llama a `SendAutoConfirmed`), `SendWithTheSwitchOffOrWithoutARowLeavesTheOrderSent`, `TurningTheSwitchOffLeavesAConfirmedOrderUntouched`.
- [ ] **Step 2: Corre RED** con `--filter "FullyQualifiedName~TransitionPurchaseOrderAutoConfirmTests"`. Esperado: error de compilación.
- [ ] **Step 3: Implementa** el puerto y el cambio del `case PurchaseOrderAction.Send:` (la rama no vinculada): lee `settings.FindAsync(command.TenantId, ...)`; si `AutoConfirmOnSend`, llama `order.SendAutoConfirmed(memberId, clock.UtcNow)`, si no, `order.Send(...)`. La rama vinculada no cambia. Actualiza los constructores de las pruebas existentes con el fake.
- [ ] **Step 4: Corre GREEN** con el filtro nuevo y luego `FullyQualifiedName~TransitionPurchaseOrder|FullyQualifiedName~LinkedPurchaseOrderHandlersTests|FullyQualifiedName~PurchaseOrderReceivedEventTests`. Esperado: pasan.
- [ ] **Step 5: Commit** `feat(purchases): auto-confirm external orders on send when the tenant asks`.

---

## Bloque B — persistencia, permiso y API

### Task 3: tabla, repositorio y migración

**Files:**
- Modify: `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesDbContext.cs` (`DbSet` y `ConfigureSettings` en `OnModelCreating`)
- Create: `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesSettingsRepository.cs`
- Create: migración `AddPurchasesSettings` en `Persistence/Migrations/` (con su `Designer` y el `ModelSnapshot` actualizado)
- Modify: `src/Bootstrapper/QepServiceCollectionExtensions.cs` (registrar `IPurchasesSettingsRepository`, junto a los demás de Compras, ~línea 3060)
- Test: `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/PurchasesSettingsPersistenceTests.cs`

**Interfaces:**
- Consumes: `IPurchasesSettingsRepository` y `PurchasesSettings` (Tareas 1-2).
- Produces: tabla `purchases.settings` (`tenant_id uuid` PK, `auto_confirm_on_send boolean not null default false`, `version bigint not null`, `updated_at timestamptz not null`, `CHECK (version >= 1)`); `FindForUpdateAsync` toma la fila con `FOR UPDATE` dentro de la transacción del llamador.

- [ ] **Step 1: Escribe la prueba que falla** `ARowRoundTripsAndTheMigrationCreatesOnlyTheTable`: crea, lee y actualiza una fila; sin fila, `FindAsync` devuelve `null`; la tabla trae el `CHECK` de versión. Usa el harness de integración de Compras (`PurchasesApiHarness`/`SharedPurchasesHost`).
- [ ] **Step 2: Corre RED** con `--filter "FullyQualifiedName~PurchasesSettingsPersistenceTests"` en `Modules.Purchases.IntegrationTests` (compila rojo hasta que exista el mapeo; si compila, falla porque la tabla no existe).
- [ ] **Step 3: Implementa** el mapeo (`PurchasesDbContext.Schema`, nombres de columna arriba, `version` como `bigint` fijado a mano como el resto) y el repositorio. Genera la migración con `dotnet ef migrations add AddPurchasesSettings` sobre `PurchasesDbContext` (usa `PurchasesDbContextFactory`, de diseño). **Revisa el `Up`: solo `CreateTable`.** Si trae otra cosa, para y avisa (regla del owner: el `Up` nunca borra).
- [ ] **Step 4: Corre GREEN** con el mismo filtro.
- [ ] **Step 5: Commit** `feat(purchases): add purchases.settings table and repository`.

### Task 4: permiso `purchases.settings.manage`

**Files:**
- Modify: `src/Modules/Purchases/Modules.Purchases.Application/PurchasesPermissions.cs` (constante `SettingsManage`), `src/Bootstrapper/QepServiceCollectionExtensions.cs` (lista del rol `admin` ~línea 3612, `PermissionDefinition` ~línea 4778 con `Shape = new("purchases.settings", "Ajustes de compras", "manage")`, política en `AddAuthorization` ~línea 5824)
- Test: `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs`

**Interfaces:**
- Produces: `PurchasesPermissions.SettingsManage = "purchases.settings.manage"`.

- [ ] **Step 1: Escribe la prueba que falla** `ThePurchasesSettingsPermissionRequiresThePurchasesModuleAndGoesOnlyToAdmin`, calcada de `ThePurchasesPermissionsRequireThePurchasesModuleAndGoOnlyToAdmin`: valor exacto de la constante, categoría «Compras», `RequiredModules` = `[ModuleKeys.Purchases]`, incluido en `FactoryPermissions(provider, "admin")`, ausente en `advisor`, `billing` y `cashier`, y la política resuelve.
- [ ] **Step 2: Corre RED** (`dotnet test` del proyecto de arquitectura con `--filter "FullyQualifiedName~ThePurchasesSettingsPermission"`). Esperado: compilación roja.
- [ ] **Step 3: Implementa** las tres mitades (constante, definición, política) y la entrada del rol `admin`. Descripción del permiso: «Permite cambiar los ajustes de Compras.».
- [ ] **Step 4: Corre GREEN** con el mismo filtro y luego `FullyQualifiedName~Purchases` en ese proyecto.
- [ ] **Step 5: Commit** `feat(purchases): add purchases.settings.manage permission`.

### Task 5: `GET/PUT /purchases/settings`

**Files:**
- Create: `src/Modules/Purchases/Modules.Purchases.Application/PurchasesSettingsHandlers.cs` (DTO, comandos, validador, handlers)
- Modify: `src/Modules/Purchases/Modules.Purchases.Application/PurchasesAuditActions.cs` (`SettingsUpdated = "purchases.settings.updated"`, recurso `PurchasesSettings = "purchases_settings"`), `src/Modules/Purchases/Modules.Purchases.Api/PurchaseOrderEndpoints.cs` (grupo `/purchases/settings`), el registro de handlers y validador donde Compras registra los suyos
- Test: `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/PurchasesSettingsApiTests.cs` (patrón de `WmsReceivingSwitchApiTests`)

**Interfaces:**
- Produces: `sealed record PurchasesSettingsDto(bool AutoConfirmOnSend, long Version)`; `GetPurchasesSettingsQuery(Guid TenantId) : IQuery<PurchasesSettingsDto>`; `UpdatePurchasesSettingsCommand(Guid TenantId, bool AutoConfirmOnSend, long? ExpectedVersion) : ICommand<PurchasesSettingsDto>`; `sealed record UpdatePurchasesSettingsRequest(bool AutoConfirmOnSend, long? Version)` (contrato HTTP).

- [ ] **Step 1: Escribe las pruebas que fallan** (`PurchasesSettingsApiTests`): `GetWithoutARowReturnsFalseAndVersionZero`; `PutWithVersionZeroCreatesTheRow` (200, versión 1, auditoría `purchases.settings.updated`); `PutWithAStaleVersionIs412`; `RepeatingTheSameValueIs200WithoutBumpingTheVersionOrAuditing`; `TwoCreatesAtTheSameTimeLeaveOneWinnerAnd412NotA500`; `AnotherTenantIs403NeverNotFound`; `PutWithoutTheNewPermissionIs403WhileGetWorksWithOrderRead`; `PutWithAMissingVersionIs422`.
- [ ] **Step 2: Corre RED** con `--filter "FullyQualifiedName~PurchasesSettingsApiTests"`. Esperado: 404 de ruta o error de compilación.
- [ ] **Step 3: Implementa** los handlers: `PurchasesAuthorization.EnsureAuthorized` con `OrderRead` (GET) y `SettingsManage` (PUT); el PUT abre transacción, lee con `FindForUpdateAsync`, compara versión (distinta → `RequestConcurrencyException("concurrency.conflict", …)`, como `WmsVersions.Ensure`), crea con `version = 0` o llama `SetAutoConfirmOnSend`, y audita **solo** si cambió algo. Una violación de la PK en el alta concurrente se traduce en `PurchasesUnitOfWork.SaveChangesAsync` al mismo `RequestConcurrencyException`, por **nombre de índice** (`PK_settings`), no por `SqlState`. El validador exige `Version` presente (`422 validation.failed` con el mapa `errors`). Rutas en el grupo existente de Compras con `.RequireAuthorization(...)`.
- [ ] **Step 4: Corre GREEN** con el mismo filtro; luego `FullyQualifiedName~PurchaseOrderTransitionApiTests|FullyQualifiedName~PurchasesAccessApiTests` para ver que no se rompió el resto.
- [ ] **Step 5: Commit** `feat(purchases): add GET/PUT purchases settings`.

---

## Autorrevisión

- **Cobertura del spec:** ajuste y tabla (T3), permiso (T4), contrato HTTP (T5), comportamiento de `Send` incl. vinculadas y línea sin costo (T1-T2), auditoría (T2, T5), migración sin borrar (T3), pruebas de arquitectura (T4). Frontend: fuera de esta rama (tarjeta `[frontend]` al cerrar).
- **Consistencia de nombres:** `PurchasesSettings`, `IPurchasesSettingsRepository`, `SendAutoConfirmed`, `SettingsManage`, `PurchasesSettingsDto` son los mismos en todas las tareas.
- **Decisión del plan, no del spec:** el spec habla de un puerto `IPurchasesSettingsReader`; el plan usa el repositorio, que ya cubre la lectura (la tabla es de Compras, sin SQL entre módulos).
- **Cierre:** `.\scripts\test-feature.ps1` lo corre la sesión que cierra la rama (`cerrar-rama`), no el implementador.
