# Eliminar una empresa sin datos de negocio (rebanada 1 de 5) — diseño

Tarjeta: <https://trello.com/c/BW5aSZsu> · Rama: `feature/tenant-deletion-core` · Habilita: <https://trello.com/c/XqqIs3uv> (frontend)

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> [backend] Eliminar una empresa sin datos de negocio
>
> El operador necesita borrar para siempre empresas de pruebas o basura. Esta rebanada deja el flujo completo (vista previa,
> solicitud, proceso en segundo plano, reintento, estado) para Tenancy, accesos, cuentas, archivos y lo que se siembra solo en
> una empresa nueva. Rebanada 1 de 5.

Prototipo: https://claude.ai/artifact/FzbpJiMtdeUHDRKZvsEABg (mesas `1-detalle-activa`, `2-detalle-inactiva`, `3-confirmar`, `4-eliminando`, `4e-fallo`, `5-eliminada`)
Necesidad: https://trello.com/c/eGkNd96U

Recorrido: `1-detalle-activa`: «Eliminar empresa» deshabilitado con «Para eliminarla, primero inactívala.»; `2-detalle-inactiva`:
«Reactivar» y «Eliminar empresa»; `3-confirmar`: aviso de irreversible, conteos, nota opcional y slug escrito; `4-eliminando`: la
lista muestra «Eliminando…»; `4e-fallo`: «Error al eliminar» y «Reintentar»; `5-eliminada`: aviso de éxito, la empresa ya no
aparece. La empresa operadora no muestra el botón.

**Contrato aprobado por el owner (2026-12-08)**, base `/api/v1/tenants/{tenantId}/operator`, permiso nuevo
`operator.tenants.delete`:

- `GET /tenants/{targetTenantId}/deletion-preview`
- `POST /tenants/{targetTenantId}/deletion`, con `If-Match`, cuerpo `{ confirmationSlug, note? }`, responde `202`
- `POST /tenants/{targetTenantId}/deletion/retry`
- `GET /tenants` y `GET /tenants/{targetTenantId}` añaden `deletion: { state: "Running" | "Failed", requestedAt } | null`
- Conteos de la vista previa, siempre presentes aunque sean 0: `invoices`, `orders`, `payments`, `payrollPeriods`, `customers`,
  `products`, `quotations`, `conversations`, `files`, `accountsDeleted`, `accountsLosingAccess`
- Errores: 422 `tenancy.tenant.operator_cannot_be_deleted`, `tenancy.tenant.not_inactive`, `tenancy.tenant.deletion_in_progress`,
  `tenancy.tenant.deletion_unsupported_data`; 422 `validation.failed` con `errors.confirmationSlug`; 403; 404
  `tenancy.tenant.not_found`; 412 `concurrency.conflict`; 428
- No cambia: inactivar y reactivar; `audit.entries` se conserva; las cuentas de compradores no se tocan

**Criterios de aceptación (copiados):**

1. Una empresa inactiva sin datos de negocio desaparece de `GET /tenants` y su slug se puede volver a registrar.
2. Se borran las cuentas que sólo pertenecían a ella; las que están en otras empresas se conservan.
3. Se borran sus archivos de R2 (privado y público).
4. Activa, operadora o slug equivocado: responde el error del contrato y no cambia nada.
5. Con datos de un módulo aún no cubierto: 422 `tenancy.tenant.deletion_unsupported_data` y no se borra nada.
6. Un fallo a mitad deja `deletion.state = "Failed"` y el reintento termina.
7. Mientras se elimina no se puede reactivar ni cambiar (422 `tenancy.tenant.deletion_in_progress`).
8. Una prueba falla si una tabla con datos de empresa no está cubierta por un purgador ni declarada como pendiente.

Decisiones de la necesidad que aplican: se conservan `audit.entries`; si la eliminada es proveedor o distribuidor de otra, la otra
conserva sus pedidos sin el vínculo (en esta rebanada esos vínculos bloquean, ver §2.6); supuesto sin verificar: las copias públicas
de PDF de cotización y factura no quedan en tablas y vencen por ciclo de vida.

Fuera de esta rebanada: ventas y catálogo (2), mensajería y automatización (3), nómina, RRHH y WMS (4), baja en proveedores (5).

## 2. Diseño

### 2.1 Términos (copiados de la tarjeta; no hay `docs/glosario.md`, se nombra como el código)

- **Empresa** (`Tenant`): Espacio de trabajo con sus propios datos y usuarios. nuevo
- **Eliminación de empresa** (`TenantDeletion`): Borrado irreversible de una **Empresa**, distinto de inactivarla. nuevo

En código: `Tenant` (ya existe, `Modules.Tenancy.Domain`), `TenantDeletion` (nuevo agregado en `Modules.Tenancy.Domain`, tabla
`tenancy.tenant_deletions`). En el texto se usa «purgador» para la implementación de `ITenantDataPurger`, igual que
`IUserReferencePurger`.

### 2.2 Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón del repo |
| --- | --- | --- |
| `ITenantDataPurger`, `TenantDataTable`, `TenantDataCounts` | `BuildingBlocks.Application` | Puerto entre módulos, mismo lugar y forma que `IUserReferencePurger` (Tenancy los resuelve como `IEnumerable<>` sin referenciar módulos) |
| `TenantDeletion` (agregado) + `TenantDeletionStatus` (`Running`, `Failed`, `Completed`) | `Modules.Tenancy.Domain` | Trabajo con lease y `Failed` reintentable, como `ShopifyCityCorrectionJob` |
| `Tenant.RequestDeletion(now)` | `Modules.Tenancy.Domain` | Transición del agregado: exige `Suspended` (si no, `tenancy.tenant.not_inactive`) y sube `Version`, para que un reactivar concurrente choque en 412 por el token de concurrencia |
| `Membership.ReleaseWithTenant(now)` | `Modules.Tenancy.Domain` | Levanta `MembershipRemovedDomainEvent` sin la regla del dueño, para que el outbox dispare a `OrphanUserCleanupWorker` y `SessionRevocationWorker` |
| `RequestTenantDeletionCommand`/`Handler`/`Validator`, `RetryTenantDeletionCommand`/`Handler`, `GetTenantDeletionPreviewQuery`/`Handler` | `Modules.Tenancy.Application` | CQ propio + `OperatorAuthorization.EnsureAuthorized` + FluentValidation (texto libre ⇒ validador) |
| `TenantDeletionGuard.EnsureNotDeletingAsync` | `Modules.Tenancy.Application` | Revalidación en el handler, como `TenantModuleGuard` |
| `ITenantDeletionRepository`, `ITenantDeletionQueue` | puerto en `Modules.Tenancy.Application`, impl. en `Modules.Tenancy.Infrastructure` | Repositorio + unidad de trabajo; la cola reclama por SQL (`UPDATE … RETURNING attempts`), como `ShopifyCityCorrectionJobQueue` |
| `TenantDeletionProcessor` | `Modules.Tenancy.Application` | Orquestador: corre los purgadores y cierra en una transacción de Tenancy |
| `TenantDeletionWorker` | `Modules.Tenancy.Infrastructure` | `BackgroundService` con lotes, reclamo, lease creciente y `Failed` al último intento, copia de `ShopifyCityCorrectionWorker` |
| `ITenantPendingData` (puerto) / `TenantDeletionPendingData` (adaptador) | puerto en `Modules.Tenancy.Application`, adaptador en `src/Bootstrapper` | SQL crudo entre módulos, como `PlatformUsageSource` y `CustomerDeletionReferences` |
| Purgadores de Identity, Authorization, ApiAccess, Storage, Notifications, Platform y el sembrado de Quotations | `Modules.<Modulo>.Infrastructure` de cada uno | Cada módulo borra y cuenta lo suyo, idempotente y con su propio commit, como `MembershipUserReferencePurger` |
| `FileObjectPurge` | `Modules.Storage.Application` (público) | Servicio de Application que encapsula `StorageKey` para la infraestructura, como `FilePublication` (ver §2.7) |
| Endpoints | `Modules.Tenancy.Api/OperatorEndpoints.cs` | Minimal API con `RequireAuthorization` + `IfMatchHeader.RequireVersion` |
| Permiso | `OperatorPermissions.TenantsDelete = "operator.tenants.delete"` + política en `AddAuthorization` + `PermissionDefinition` + rol `admin` (`QepServiceCollectionExtensions`) | Las dos mitades del permiso (CLAUDE.md) |

### 2.3 Flujo

1. **Vista previa** (`GET …/deletion-preview`, permiso `operator.tenants.delete`): 404 si el tenant no existe. Suma
   `TenantDataCounts` de cada `ITenantDataPurger.CountAsync` más `ITenantPendingData.CountAsync`, y Tenancy agrega
   `accountsDeleted` y `accountsLosingAccess` (ver §2.5). Todos los campos viajan, en cero si no hay nada (BFF: la pantalla no
   conoce la lista del backend). No bloquea por estado: es lectura.
2. **Solicitud** (`POST …/deletion`), en este orden, sin escribir nada hasta el final:
   1. `OperatorAuthorization.EnsureAuthorized(…, OperatorPermissions.TenantsDelete, …)` → 403.
   2. Validador: `confirmationSlug` obligatorio (`NotEmpty`), `note` ≤ `TenantDeletion.NoteMaxLength` (= `TenantChange.NoteMaxLength`, 300), `ExpectedVersion > 0` → 422 `validation.failed`.
   3. Destino operador → 422 `tenancy.tenant.operator_cannot_be_deleted` (antes de cargar, como `operator_cannot_be_suspended`).
   4. Tenant inexistente → 404 `tenancy.tenant.not_found`; `Version` distinta → 412 `concurrency.conflict`.
   5. Eliminación abierta (`Running` o `Failed`) → 422 `tenancy.tenant.deletion_in_progress`.
   6. `tenant.RequestDeletion(now)` → 422 `tenancy.tenant.not_inactive` si no está `Suspended`.
   7. Slug: `confirmationSlug.Trim().ToLowerInvariant()` distinto de `tenant.Slug` (ordinal) → `throw new ValidationException([new ValidationFailure("confirmationSlug", …)])` → 422 `validation.failed` con `errors.confirmationSlug` (precedente: `ListApiKeyRequests.cs:62`).
   8. `ITenantPendingData.FindTablesWithDataAsync` con alguna fila → 422 `tenancy.tenant.deletion_unsupported_data`.
   9. Agrega `TenantDeletion.Request(…)` (`Running`, snapshot de slug, nombre, nota, quién, cuándo), audita
      `tenancy.tenant.deletion_requested` con `IAuditRecorder`, y guarda en la misma `SaveChangesAsync` de `TenancyUnitOfWork`.
      Un `23505` del índice parcial `IX_tenant_deletions_tenant_id_open` se traduce a `deletion_in_progress` por nombre de índice.
   10. Responde `202` con el `OperatorTenantDetailDto` releído (ya con `deletion` en `Running`), como los demás POST de la consola.
3. **Proceso** (`TenantDeletionWorker` → `TenantDeletionProcessor.ProcessAsync`), por eliminación reclamada:
   1. Vuelve a preguntar `ITenantPendingData.FindTablesWithDataAsync`: si apareció algo, lanza (cuenta como intento fallido).
   2. Corre cada `ITenantDataPurger.PurgeAsync(tenantId)` registrado; cada uno commitea lo suyo y es idempotente.
   3. Cierre en **una** transacción de Tenancy (`TenantDeletionCompletion`): por cada membresía del tenant,
      `ReleaseWithTenant` + `IOutboxWriter.Add` del `MembershipRemovedDomainEvent` y `Remove`; borra
      `tenancy.tenant_settings_change_log` del tenant; `ITenantRepository.Remove(tenant)` (cascada a `tenant_modules`,
      `tenant_providers`, `tenant_changes`, `tenant_price_roundings`); `deletion.Complete(now, purgedRowsBySource)`; audita
      `tenancy.tenant.deleted` (tenant = el eliminado, actor = quien pidió, detalles con slug y filas por fuente);
      `ITenantAccessVersion.BumpAsync` antes y después del guardado. Si el tenant ya no existe, sólo marca `Completed`.
   4. Las cuentas: el evento `tenancy.membership-removed.v1` lo consume `OrphanUserCleanupWorker`, que borra al usuario si
      ninguna sonda lo retiene (bajo el lock de ciclo de vida, con sus purgadores); una persona con membresía viva en otra
      empresa la retiene `MembershipUserReferenceProbe` y se conserva. `SessionRevocationWorker` revoca sus sesiones. Es
      asíncrono y eventual, igual que quitar un miembro.
4. **Fallo y reintento**: un intento que lanza deja el reclamo vivo hasta su lease (`Leases = [10 min, 15 min, 30 min]`); al
   intento `MaxAttempts = 3` la cola marca `Failed` con `last_error` (tipo y mensaje de la causa base, truncado a 512).
   `POST …/deletion/retry` (permiso `operator.tenants.delete`) pasa `Failed → Running` con `attempts = 0`, `lease_until = null`,
   audita `tenancy.tenant.deletion_retried` y responde `202` con el detalle. Ver la decisión abierta D3 para `Running` y «sin
   eliminación».
   **Lease (corregido 2026-12-08):** el lease es a la vez dueño del intento y espera antes del siguiente
   (`TenantDeletionQueue.TryClaimAsync`), y no se renueva. Con `10 s` de primer lease, una purga larga (muchos objetos en R2) la
   reclamaría otra réplica en paralelo y gastaría intentos hasta `Failed`. Se sigue el patrón del repo para trabajos largos sin
   renovación: un lease mayor que la peor corrida (`ExportJob.LeaseDuration` 10 min, `SiigoInvoiceBatchWorker.Lease` 12 min «porque
   este lease no se renueva», `ReconcileStore.LeaseDuration` 30 min). En el repo no hay renovación de lease en ningún worker (la de
   WMS es de tareas humanas), así que no se inventa un latido. El reintento del operador no espera: pone `lease_until = null`.
5. **Bloqueo mientras se elimina**: con una eliminación `Running` o `Failed`, `ChangeTenantStatus`, `ChangeTenantModules`,
   `CopyTenantModules` (destino), `ChangeTenantProvider`, `ChangeWorkspaceCreation` y `ChangeModuleMenuVisibility` responden 422
   `tenancy.tenant.deletion_in_progress` (guard después de autorizar y antes de cargar el agregado). `Failed` también bloquea: los
   datos ya están a medio borrar y la única salida es el reintento. Los ajustes del propio tenant ya los frena `EnsureActive`
   (está `Suspended`).
6. **Lectura**: `OperatorTenantListItemDto` y `OperatorTenantDetailDto` suman, **al final** (para no mover el orden posicional),
   `OperatorTenantDeletionDto? Deletion` = `{ State, RequestedAt }` de la eliminación abierta, o `null`. Una `Completed` no se ve:
   su tenant ya no existe. El resumen de la lista no cambia.

### 2.4 Persistencia

`tenancy.tenant_deletions` (migración `AddTenantDeletions` de `TenancyDbContext`, sólo `CreateTable` y sus índices en el `Up`; el
`Down` hace `DropTable`): `id uuid PK`, `tenant_id uuid NOT NULL` **sin FK** (es el registro que sobrevive a la empresa), `slug
varchar(63)`, `display_name`, `note varchar(300) NULL`, `requested_by uuid`, `requested_at`, `status varchar(16)` con check
`IN ('Running','Failed','Completed')`, `attempts int`, `lease_until NULL`, `last_error varchar(512) NULL`, `completed_at NULL`,
`purged_rows jsonb NULL`. Índice único parcial `IX_tenant_deletions_tenant_id_open` sobre `tenant_id` `WHERE status <>
'Completed'`, e índice `(status, lease_until)` para la cola. Es aditiva: ningún pod viejo la lee.

### 2.5 Cuentas en la vista previa

Lo cuenta Tenancy sobre `tenancy.memberships` (método nuevo de `IOperatorTenantReader`): usuarios distintos con alguna membresía en
el tenant; de ellos, `accountsLosingAccess` = los que tienen en **otra** empresa una membresía `Invited`, `Active` o `Suspended`
(la frontera de `Membership.GrantsOrPromisesAccess`) **y** una de ese tipo en esta; `accountsDeleted` = los que no tienen ninguna
viva en otra empresa. Es una estimación: otra sonda de `OrphanUserCleanupWorker` puede retener a alguien. El motivo va en el XML
del DTO.

### 2.6 Cobertura de tablas

- Cada purgador declara `Tables` (`TenantDataTable(Schema, Table, Column = "tenant_id")`). Tenancy declara las suyas en
  `TenancyTenantData.Tables` (las borra el cierre, no un purgador).
- `TenantDeletionPendingData.Tables` (Bootstrapper) declara las pendientes, agrupadas por rebanada con un comentario, incluidas las
  columnas que apuntan a otra empresa (`quotations.orders.buyer_tenant_id`, `purchases.purchase_orders.supplier_tenant_id`,
  `suppliers.suppliers.linked_tenant_id`, `wholesale.distributors.distributor_tenant_id`,
  `integrations.shopify_installs.initiated_tenant_id`): en esta rebanada un vínculo así **bloquea** (se suelta en las rebanadas
  2 y 5).
- `TenantDeletionCoverage.Kept` (Tenancy.Application): `audit.entries` (decisión del owner) y `tenancy.tenant_deletions` (el
  registro).
- La prueba de cobertura lee del esquema migrado toda columna `tenant_id` o `%_tenant_id` (`information_schema.columns`, fuera de
  `pg_catalog`/`information_schema`) y exige que cada `(esquema, tabla, columna)` esté en exactamente una de las tres listas.

Cubiertas en esta rebanada (verificado en las `*DbContext` y snapshots):

| Fuente | Tablas | Cuenta |
| --- | --- | --- |
| Tenancy (cierre) | `tenancy.memberships`, `tenant_changes`, `tenant_modules`, `tenant_price_roundings`, `tenant_providers`, `tenant_settings_change_log` y la fila de `tenancy.tenants` | cuentas (§2.5) |
| Identity | `identity.user_preferences`, `identity.user_table_preferences` (filas de ese tenant; el resto del usuario lo borra `OrphanUserCleanupWorker`) | — |
| Authorization | `authorization.roles`, `role_seeds`, `role_template_seeds` | — |
| ApiAccess | `api_access.api_keys`, `api_access.api_key_requests` | — |
| Storage | `storage.file_resources` (+ `file_variants` por cascada) y sus objetos en R2 | `files` |
| Notifications | `notifications.notifications`, `in_app_notifications`, `push_deliveries`, `push_devices`, `task_notice_escalations`, `hr_birthday_deliveries` | — |
| Platform | `platform.request_failures` | — |
| Quotations (sólo lo sembrado en el alta por `QuotationsNewTenantProvisioning`) | `quotations.tenant_quotation_settings`, `quotations.tenant_minimum_totals` | — |

Notifications y Platform no están en ninguna rebanada de la necesidad; entran acá porque una empresa sin datos de negocio ya los
tiene (la invitación de un miembro escribe `notifications.notifications`). El resto de las ~246 columnas queda pendiente.

Conteos de negocio en esta rebanada (todos de módulos pendientes, los cuenta `TenantDeletionPendingData` por nombre; cada rebanada
los mueve al `CountAsync` del purgador del módulo): `orders` = `quotations.orders` del tenant; `quotations` =
`quotations.quotations`; `customers` = `customers.customers`; `products` = `catalog.products`; `conversations` =
`messaging.conversations`; `payrollPeriods` = `payroll.periods`; `invoices` y `payments`: ver decisión abierta D1. `files` lo cuenta
Storage: filas de `storage.file_resources` del tenant con `status NOT IN ('Deleted','Purged')`.

### 2.7 R2

El purgador de Storage, por lotes de filas del tenant (todas las del tenant, en cualquier estado), llama por cada fila a
`FileObjectPurge.DeleteAllObjectsAsync(resource)`, y después borra las filas del lote y commitea. `FileObjectPurge` es una clase
nueva, `public sealed`, en `Modules.Storage.Application` (registrada `AddScoped` en `StorageInfrastructureExtensions`, junto a
`FilePublication`): borra del bucket privado `resource.StorageKey`, el `StorageKey` de cada variante,
`StorageKey.StagingFor(resource.TenantId, resource.Id)` y `StorageKey.ProcessedMarkerFor(staging)` (`IObjectStorage.DeleteAsync`,
idempotente en S3), y retira las copias públicas con `FilePublication.RemovePublicCopiesAsync` (original y variantes, idempotente).
Un fallo de R2 sube: el lote no se borra de la base y el reintento vuelve a borrar lo mismo. Las copias públicas sin fila (PDF de
cotización y factura) quedan fuera, por el supuesto de la necesidad.

**Por qué una clase de Application y no `InternalsVisibleTo`:** `StorageKey` es `internal static` en `Modules.Storage.Application`
y hoy ningún archivo de `Modules.Storage.Infrastructure` lo usa: las reglas de claves viven en Application y la infraestructura
llama a un servicio público que las encapsula (`UnreferencedFileReleaser` → `FilePublication.RemovePublicCopiesAsync`). Abrir los
internos de Application a Infrastructure dejaría que cualquier adaptador arme claves por su cuenta; se descarta.

### 2.8 Siembra que podría revivir

`TenancyRoleSeedTenantSource.ListTenantIdsAsync` (y `ListTenantIdsWithModuleAsync`) excluyen los tenants con una eliminación
abierta: si un arranque cae entre el purgador de Authorization y el cierre, `SeedMissingAsync` volvería a sembrar los roles de una
empresa que se está borrando. Los demás sembrados (`QuotationsNewTenantProvisioning`, `TenantRolesProvisioning`) sólo corren en el
alta.

### 2.9 Alternativas descartadas

- **Camino corto: un solo handler síncrono que borra todo con SQL crudo desde Tenancy.** Rompe el aislamiento de módulos (Tenancy
  escribiendo esquemas ajenos), no es reintentable y un fallo de R2 a mitad deja datos sin registro de qué faltó.
- **Borrar los usuarios desde la eliminación.** Duplicaría el lock de ciclo de vida, las sondas y los purgadores de
  `OrphanUserCleanupWorker`; reusar el evento `membership-removed` deja una sola regla de cuándo se borra una cuenta.
- **Un valor nuevo de `TenantStatus` (`Deleting`).** Cambiaría el campo `status` del contrato y lo leen más de 100 llamadores; el
  contrato pide `deletion` aparte.
- **Un `kind` nuevo en `tenancy.tenant_changes` como registro.** Esa tabla cae en cascada con el tenant, y un `kind` nuevo da 500
  en pods viejos (regla de `tenancy-y-servicios`).
- **Una sonda por módulo pendiente** en vez de la lista declarada: unas 25 clases que las rebanadas 2-4 reemplazan por sus
  purgadores; la tarjeta pide justamente «declarada como pendiente».
- **Sin reintentos automáticos (fallar al primer error).** Un tropiezo pasajero de R2 o de la base pediría clic del operador; tres
  intentos con lease creciente (≈ 55 min, ver §2.3.4) y luego `Failed` siguen la curva de los otros trabajos con lease.

### 2.10 Decisiones pendientes del owner (también en la tarjeta)

- **D1 — Qué cuentan `invoices`, `payments` y `orders`.** El contrato da los nombres, no la fuente. Propuesta: `invoices` = filas de
  `siigo.invoices` del tenant; `payments` = `quotations.order_payment_proofs` de los pedidos del tenant más `pos.sale_payments` de
  sus ventas; `orders` = sólo `quotations.orders` (no `pos.sales`).
- **D2 — Notifications y Platform en esta rebanada.** No están en ninguna rebanada de la necesidad; se cubren acá porque una
  empresa sin datos de negocio ya escribe en `notifications.notifications` (invitación) y puede tener `platform.request_failures`.
- **D3 — `POST …/deletion/retry` sin una eliminación `Failed`.** El contrato no trae código para ese caso. Propuesta: con
  `Running`, `202` con el detalle y sin cambios (doble clic idempotente); sin eliminación abierta, 404 `tenancy.tenant.not_found`
  (el caso real es que ya terminó y el tenant no existe).
- **Cuerpo del `202`** (no es decisión abierta, se registra): el contrato no fija cuerpo; se devuelve `OperatorTenantDetailDto`,
  como los demás POST de la consola, para que la pantalla pinte «Eliminando…» sin otra lectura.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| `ITenantDataPurger` | `src/BuildingBlocks/BuildingBlocks.Application/IUserReferencePurger.cs` |
| Purgadores por módulo | `src/Modules/Tenancy/Modules.Tenancy.Application/MembershipUserReferencePurger.cs`; borrado por tenant en SQL: `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/UserTablePreferenceService.cs` (`DeleteAsync`) |
| Purgador de Storage (R2) | `src/Modules/Storage/Modules.Storage.Infrastructure/UnreferencedFiles/UnreferencedFileReleaser.cs` y `src/Modules/Storage/Modules.Storage.Application/FilePublication.cs` (`RemovePublicCopiesAsync`) |
| `TenantDeletion` | `src/Modules/Shopify/Modules.Shopify.Domain/ShopifyCityCorrectionJob.cs` |
| `TenantDeletionWorker` | `src/Modules/Shopify/Modules.Shopify.Infrastructure/Workers/ShopifyCityCorrectionWorker.cs` |
| `TenantDeletionQueue` (reclamo, `MarkFailedAsync`) | `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyCityCorrectionRepositories.cs` (`ShopifyCityCorrectionJobQueue`) |
| `RequestTenantDeletionHandler` (If-Match, operador, auditoría, bump) | `src/Modules/Tenancy/Modules.Tenancy.Application/ChangeTenantStatus.cs` |
| `GetTenantDeletionPreviewHandler` | `src/Modules/Tenancy/Modules.Tenancy.Application/GetModuleCopyPreview.cs` |
| `RetryTenantDeletionHandler` | `src/Modules/Geography/Modules.Geography.Application/CitySynonyms.cs` (`RetryCitySynonymCorrectionsHandler`) |
| `ValidationException` con campo desde el handler | `src/Modules/ApiAccess/Modules.ApiAccess.Application/ListApiKeyRequests.cs:62` |
| Traducción del `23505` por índice | `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenancyUnitOfWork.cs` |
| `TenantDeletionPendingData` | `src/Bootstrapper/PlatformUsageSource.cs`, `src/Bootstrapper/CustomerDeletionReferences.cs` |
| `TenantDeletionGuard` | `src/Modules/Tenancy/Modules.Tenancy.Application/TenantModuleGuard.cs` |
| Endpoints | `src/Modules/Tenancy/Modules.Tenancy.Api/OperatorEndpoints.cs` (`ChangeStatusAsync`) |
| Pruebas unitarias de handler | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/ChangeTenantStatusHandlerTests.cs`, `OperatorTestDoubles.cs`, `GetModuleCopyPreviewHandlerTests.cs` |
| Pruebas de integración de la consola | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/OperatorConsoleApiTests.cs`, `TenantLogoApiTests.cs` (archivos con dobles de R2) |
| Prueba del worker de cuentas | `tests/Modules/Identity/Modules.Identity.IntegrationTests/OrphanUserCleanupTests.cs` (`TickAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` de una migración nunca borra datos (la migración sólo crea); TDD con evidencia; aislamiento de tenant y 403
  antes de 404 (`OperatorAuthorization` primero); un permiso nuevo necesita constante **y** política; texto libre ⇒ validador;
  ningún status armado a mano (`ApiExceptionHandler`); traducir errores de base en Infrastructure por nombre de índice; auditoría
  en la misma transacción; BFF: el motivo de cada campo va en el XML del DTO; commits con `Session:`/`Co-Authored-By:`.
- `.claude/rules/tenancy-y-servicios.md`: el purgador nunca toma el lock de ciclo de vida; el worker de huérfanos evalúa una vez
  por baja; no agregar un `kind` a `tenant_changes`; `TenantRoleSeeder` resiembra todo tenant sin marca al arrancar.
- `.claude/rules/sql-entre-modulos.md`: un adaptador de Bootstrapper que lee tablas ajenas por nombre lleva su prueba contra el
  esquema migrado y su entrada en esta regla.
- `.claude/rules/storage-r2.md`: `AmazonS3Exception` no la mapea `ApiExceptionHandler` (acá corre en segundo plano y cuenta como
  intento fallido); un `AccessDenied` es token, no código.
- `.claude/rules/infra-valkey-sesiones.md`: todo cambio de permisos efectivos de un tenant llama `ITenantAccessVersion.BumpAsync`
  antes y después del guardado; borrar sesiones limpia la caché (lo hace `OrphanUserCleanupWorker`).
- `.claude/rules/build-y-despliegue.md`: migración expand/contract (aditiva); el hosted service nuevo entra en
  `MultiReplicaInventory` en el mismo commit; migraciones con el factory de diseño.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica en unitarias; host propio para lo que espera un worker; `Seed__Enabled=false`
  en local; imágenes de prueba que decodifican.
- `.claude/rules/buyers-store.md`: `buyers.*` no tiene `tenant_id` y no se toca.

## 5. Archivos

**BuildingBlocks**
- `src/BuildingBlocks/BuildingBlocks.Application/ITenantDataPurger.cs` (nuevo): puerto, `TenantDataTable`, `TenantDataCounts` (9
  enteros de datos con `Zero` y `Add`).

**Tenancy**
- `src/Modules/Tenancy/Modules.Tenancy.Domain/TenantDeletion.cs`, `TenantDeletionStatus.cs` (nuevos).
- `src/Modules/Tenancy/Modules.Tenancy.Domain/Tenant.cs`: `RequestDeletion`.
- `src/Modules/Tenancy/Modules.Tenancy.Domain/Membership.cs`: `ReleaseWithTenant`.
- `src/Modules/Tenancy/Modules.Tenancy.Application/OperatorPermissions.cs`: `TenantsDelete`.
- `src/Modules/Tenancy/Modules.Tenancy.Application/RequestTenantDeletion.cs`, `RetryTenantDeletion.cs`, `GetTenantDeletionPreview.cs`,
  `TenantDeletionGuard.cs`, `TenantDeletionProcessor.cs`, `TenantDeletionCompletion.cs`, `ITenantDeletionRepository.cs`,
  `ITenantDeletionQueue.cs`, `ITenantPendingData.cs`, `TenancyTenantData.cs`, `TenantDeletionCoverage.cs` (nuevos).
- `src/Modules/Tenancy/Modules.Tenancy.Application/OperatorDtos.cs`: `OperatorTenantDeletionDto`, `OperatorTenantDeletionPreviewDto`,
  `Deletion` al final de la fila y el detalle.
- `IOperatorTenantReader.cs`, `ListOperatorTenants.cs`, `OperatorTenantDetails.cs`: la eliminación abierta y el conteo de cuentas.
- `ITenantRepository.cs`: `Remove(Tenant)`; `IMembershipRepository.cs`: listar por tenant si no existe.
- `ChangeTenantStatus.cs`, `ChangeTenantModules.cs`, `CopyTenantModules.cs`, `ChangeTenantProvider.cs`, `ChangeWorkspaceCreation.cs`,
  `ChangeModuleMenuVisibility.cs`: el guard.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenancyDbContext.cs`: configuración de `tenant_deletions`.
- `.../Persistence/Migrations/<ts>_AddTenantDeletions.cs` (+ Designer, snapshot).
- `.../Persistence/TenantDeletionRepository.cs`, `TenantDeletionQueue.cs` (nuevos); `TenantRepository.cs`, `OperatorTenantReader.cs`,
  `TenancyUnitOfWork.cs` (índice `IX_tenant_deletions_tenant_id_open`), `OutboxWriter.cs` (sin cambio de mapeo: reusa
  `MembershipRemovedDomainEvent`).
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/TenantDeletionWorker.cs` (nuevo); `TenancyInfrastructureExtensions.cs`
  (registro).
- `src/Modules/Tenancy/Modules.Tenancy.Api/OperatorEndpoints.cs`: tres rutas, `DeleteTenantRequest(ConfirmationSlug, Note)`.

**Purgadores de cada módulo** (nuevo archivo + registro `AddScoped<ITenantDataPurger, …>` en su `*InfrastructureExtensions.cs`)
- `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/IdentityTenantDataPurger.cs`
- `src/Modules/Authorization/Modules.Authorization.Infrastructure/Persistence/AuthorizationTenantDataPurger.cs`
- `src/Modules/ApiAccess/Modules.ApiAccess.Infrastructure/ApiAccessTenantDataPurger.cs`
- `src/Modules/Storage/Modules.Storage.Infrastructure/StorageTenantDataPurger.cs`, más
  `src/Modules/Storage/Modules.Storage.Application/FileObjectPurge.cs` (nuevo, público; registro `AddScoped<FileObjectPurge>()` en
  `StorageInfrastructureExtensions.cs`). Sin `InternalsVisibleTo` en `Modules.Storage.Application.csproj` (§2.7).
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/NotificationsTenantDataPurger.cs`
- `src/Modules/Platform/Modules.Platform.Infrastructure/Persistence/PlatformTenantDataPurger.cs`
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsTenantDataPurger.cs`

**Bootstrapper**
- `src/Bootstrapper/TenantDeletionPendingData.cs` (nuevo) y su registro.
- `src/Bootstrapper/TenancyRoleSeedTenantSource.cs`: excluye eliminaciones abiertas.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs`: `PermissionDefinition` (`Shape = new("operator.tenants", "Tenants",
  "delete")`, `"high"`, `RequiredModules: []`), permiso en `admin`, política.

**Pruebas**
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantDeletionTests.cs`, `RequestTenantDeletionHandlerTests.cs`,
  `RetryTenantDeletionHandlerTests.cs`, `GetTenantDeletionPreviewHandlerTests.cs`, `TenantDeletionProcessorTests.cs`,
  `TenantDeletionGuardTests.cs` (nuevos); `OperatorTestDoubles.cs` (dobles de los puertos nuevos); `TenantStatusTests.cs`
  (`RequestDeletion`).
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionApiTests.cs`, `TenantDeletionCoverageTests.cs`,
  `TenantDeletionPersistenceTests.cs`, `TenantDeletionPendingDataTests.cs` (nuevos).
- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs`: `TenantsDelete` en la lista de operador.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: `TenantDeletionWorker` (reclamo por `UPDATE` con lease).
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantLogoApiTests.cs`: `InMemoryObjectStorage` e
  `InMemoryPublicObjectStorage` suman `Keys` (las claves guardadas) y un interruptor que hace fallar `DeleteAsync` (tarea 6).

**Ya commiteado fuera de la lista original** (registrado el 2026-12-08)
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Modules.Tenancy.Infrastructure.csproj`:
  `<InternalsVisibleTo Include="Modules.Tenancy.IntegrationTests" />`, para correr `TenantDeletionWorker.DrainAsync` a mano.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantModulesApiTests.cs`: `QepApiFactory` con
  `Action<IServiceCollection>? testServices` opcional (vía `ConfigureTestServices`), para registrar dobles en el host propio.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/OperatorConsoleApiTests.cs`: el orden de propiedades del detalle suma
  `deletion` al final.
- Unitarias ajustadas a los dobles nuevos: `Change*HandlerTests.cs` y `CopyTenantModulesHandlerTests.cs` (el guard),
  `OperatorReadHandlerTests.cs`, `InvitationServiceTests.cs`, `TenantRegistrationServiceTests.cs`, `TenantLogoHandlerTestDoubles.cs`,
  `WorkspaceCreationTestDoubles.cs`.

**Reglas**
- `.claude/rules/sql-entre-modulos.md` y `.claude/rules/tenancy-y-servicios.md`: una entrada cada una (ver paso 10).

## 6. Pasos

Tres bloques; cada tarea, su commit. RED de compilación sin contenedores; integración filtrada por nombre.

### Bloque A — Núcleo en Tenancy (contrato HTTP sin proceso)

**Tarea 1. Dominio y persistencia.**
- RED: `TenantDeletionTests`: `Request` deja `Running`, `Attempts = 0`, guarda slug, nombre, nota, actor y fecha;
  `Retry` desde `Failed` deja `Running` con `Attempts = 0` y `LeaseUntil = null`; `Retry` desde `Running` o `Completed` lanza
  `TenantDomainException`; `Complete` deja `Completed` con `CompletedAt`; nota de 301 caracteres lanza. `TenantStatusTests`:
  `RequestDeletion` en `Active` lanza `tenancy.tenant.not_inactive`; en `Suspended` sube `Version` en 1 y no cambia `Status`.
- GREEN: `TenantDeletion`, `TenantDeletionStatus`, `Tenant.RequestDeletion`, `Membership.ReleaseWithTenant`; configuración EF y
  migración `AddTenantDeletions`. `TenantDeletionPersistenceTests` (integración, filtrada): ida y vuelta de la fila; una segunda
  abierta del mismo tenant sale como `TenantDomainException("tenancy.tenant.deletion_in_progress")` por
  `IX_tenant_deletions_tenant_id_open`; una `Completed` más una nueva abierta sí entran; el `Up` de la migración sólo contiene
  `CreateTable`/`CreateIndex` (revisión del archivo, se informa al owner).
- Commit: `feat: add the tenant deletion record`.

**Tarea 2. Permiso, solicitud y vista previa.**
- RED (unitarias con dobles de `OperatorTestDoubles`):
  - `RequestTenantDeletionHandlerTests`: llamador no operador ⇒ `RequestForbiddenException("authorization.denied")` sin tocar el repositorio; destino operador ⇒
    `operator_cannot_be_deleted`; tenant inexistente ⇒ `ResourceNotFoundException("tenancy.tenant.not_found")`; versión distinta ⇒
    `RequestConcurrencyException`; `Active` ⇒ `not_inactive`; eliminación abierta ⇒ `deletion_in_progress`; slug `"otra"` ⇒
    `ValidationException` cuyo único error es `confirmationSlug`; slug `" Mi-Empresa "` contra `mi-empresa` pasa; `ITenantPendingData`
    con una tabla ⇒ `deletion_unsupported_data`; en cada rechazo, ninguna fila nueva ni auditoría; éxito ⇒ una `TenantDeletion`
    `Running`, `Version` + 1, auditoría `tenancy.tenant.deletion_requested`, bump antes y después, y el detalle devuelto trae
    `Deletion.State == "Running"`.
  - `GetTenantDeletionPreviewHandlerTests`: con dos purgadores dobles (`files: 3`) y pendientes (`orders: 2`, `customers: 1`) y
    cuentas (2, 1) devuelve los once campos con esos valores y los demás en 0; sin nada, los once en 0; tenant inexistente ⇒ 404.
- GREEN: `OperatorPermissions.TenantsDelete`, definición + `admin` + política en `QepServiceCollectionExtensions`;
  `CompositionRootTests` con el permiso nuevo; los handlers, validador, DTO, `ITenantPendingData`, conteo de cuentas en
  `OperatorTenantReader`; rutas en `OperatorEndpoints` (`deletion-preview` y `deletion` con `IfMatchHeader.RequireVersion`,
  `.Produces<OperatorTenantDetailDto>(202)` y los `ProducesProblem` 403/404/412/422/428).
- Firma: `public sealed record RequestTenantDeletionCommand(TenantId TenantId, TenantId TargetTenantId, string? ConfirmationSlug,
  string? Note, long ExpectedVersion) : ICommand<OperatorTenantDetailDto>;`
  `public sealed record GetTenantDeletionPreviewQuery(TenantId TenantId, TenantId TargetTenantId) : IQuery<OperatorTenantDeletionPreviewDto>;`
- Commit: `feat: request a tenant deletion from the operator console`.

**Tarea 3. Estado en lectura, reintento y bloqueo.**
- RED: `OperatorReadHandlerTests`: la fila y el detalle traen `Deletion` `{ "Running", requestedAt }` con una abierta y `null` sin
  ella. `RetryTenantDeletionHandlerTests`: `Failed` ⇒ `Running`, auditoría `tenancy.tenant.deletion_retried`, detalle devuelto;
  sin permiso ⇒ 403. `TenantDeletionGuardTests` + un caso en `ChangeTenantStatusHandlerTests`: reactivar con eliminación `Running`
  o `Failed` ⇒ `deletion_in_progress` y el tenant no cambia; mismo caso en módulos, copia, proveedores, workspaces y menú.
- GREEN: lector, DTO, `RetryTenantDeletion`, ruta `deletion/retry`, `TenantDeletionGuard` en los seis handlers.
- Commit: `feat: show and retry a tenant deletion and lock the tenant while it runs`.

### Bloque B — Proceso en segundo plano y purgadores

**Tarea 4. Puerto y orquestación.**
- RED (unitarias): `TenantDeletionProcessorTests`: corre `PurgeAsync` de cada purgador registrado y después el cierre; si un
  purgador lanza, la excepción sube y el cierre no corre; si `ITenantPendingData` encuentra filas, lanza antes del primer purgador.
- GREEN: `ITenantDataPurger`, `TenantDeletionProcessor`, `TenantDeletionCompletion` (§2.3.3), `ITenantDeletionQueue`
  (`ListPendingAsync`, `TryClaimAsync`, `MarkFailedAsync`), `TenantDeletionWorker` (`MaxAttempts = 3`, `Leases` de §2.3.4 —se
  commiteó con `[10 s, 1 min, 5 min]` y lo corrige la tarea 6—, `PollInterval = 10 s`, `DrainAsync` interno), registro y
  `MultiReplicaInventory`.
- Firma: `Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)`, `Task<TenantDataCounts> CountAsync(Guid
  tenantId, CancellationToken cancellationToken)`, `IReadOnlyCollection<TenantDataTable> Tables { get; }`, `string Source { get; }`.
- Commit: `feat: process tenant deletions in the background`.

**Tarea 5. Purgadores de accesos, cuentas, avisos y sembrado.**
- RED: `TenantDeletionApiTests.TheDeletedTenantLeavesNoRowInTheCoveredTables` (integración, host propio porque espera al worker):
  alta por signup, invitación a un miembro, rol custom, clave de API, preferencia de tabla; inactivar, `POST deletion`, correr
  `DrainAsync`; afirma 0 filas con ese `tenant_id` en cada tabla de los purgadores y de `TenancyTenantData`, y que
  `audit.entries` conserva `tenancy.tenant.deleted`.
- GREEN: los purgadores de Identity, Authorization, ApiAccess, Notifications, Platform y Quotations (sembrado), cada uno con
  `ExecuteSqlAsync`/`ExecuteDeleteAsync` por `tenant_id`, idempotente, y su registro.
- Commit: `feat: purge tenant accesses, settings and notices on deletion`.

**Tarea 6. Archivos y R2.**
- RED: `TenantDeletionApiTests.TheDeletedTenantFilesLeaveBothBuckets`: logo subido y publicado (como `TenantLogoApiTests`) ⇒ tras
  la eliminación, los dobles en memoria del bucket privado y del público no tienen ninguna clave del tenant, y
  `storage.file_resources` no tiene filas suyas. `…AnR2FailureKeepsTheRowsForTheRetry`: el doble privado falla en `DeleteAsync` ⇒
  las filas siguen. Para eso, `InMemoryObjectStorage` e `InMemoryPublicObjectStorage` de `TenantLogoApiTests` suman `Keys` y un
  interruptor de fallo en `DeleteAsync`, y el host propio los registra con `QepApiFactory(testServices: …)`.
  `TenantDeletionPersistenceTests.AClaimedDeletionIsNotReclaimedWhileItsFirstLeaseRuns`: `TryClaimAsync` en `t` devuelve 1; en
  `t + 5 min` devuelve `null` (otra réplica no la toma a mitad de purga); en `t + 10 min + 1 s` devuelve 2.
- GREEN: `FileObjectPurge` (Application, §2.7) y `StorageTenantDataPurger` que lo usa, con `CountAsync` de `files`;
  `TenantDeletionWorker.Leases = [10 min, 15 min, 30 min]` (§2.3.4). Si `AFailureLeavesFailedAndTheRetryFinishes` (tarea 9) ya
  avanza el reloj, que avance más allá de cada lease nuevo.
- Commit: `feat: delete tenant files from both buckets on deletion`.

### Bloque C — Criterios de punta a punta y cobertura

**Tarea 7. Cobertura de tablas (criterio 8).**
- RED: `TenantDeletionCoverageTests.EveryTenantColumnIsPurgedPendingOrKept` contra el esquema migrado (host propio o
  `StartDatabaseAsync`): falla listando cada `esquema.tabla.columna` sin declarar. Segundo caso:
  `NoTableIsDeclaredTwiceOrMissingFromTheSchema` (una entrada declarada que no existe en el esquema también falla).
- GREEN: `TenantDeletionPendingData.Tables` con todo lo que la prueba lista (agrupado por rebanada: 2 ventas y catálogo, 3
  mensajería y automatización, 4 nómina/RRHH/préstamos/contratos/WMS, y «sin rebanada» lo que no encaje, nombrado para el owner),
  `TenantDeletionCoverage.Kept`.
- Commit: `test: fail when a tenant table is not covered by the deletion`.

**Tarea 8. Datos pendientes (criterio 5).**
- RED: `TenantDeletionPendingDataTests.TheRealAdapterFindsAPendingRowAgainstTheMigratedSchema` (un cliente creado por la API de
  Customers en el tenant) y `TenantDeletionApiTests.APendingModuleRowBlocksTheDeletionAndChangesNothing`: 422
  `tenancy.tenant.deletion_unsupported_data`, sin fila en `tenant_deletions` y el tenant con la misma `version`. Vista previa con
  ese cliente ⇒ `customers: 1`.
- GREEN: `TenantDeletionPendingData` (EXISTS por tabla con identificadores entre comillas tomados de la lista, nunca de entrada;
  conteos de §2.6); registro.
- Commit: `feat: block a tenant deletion while a pending module has data`.

**Tarea 9. Punta a punta (criterios 1, 2, 4, 6, 7).**
- RED, en `TenantDeletionApiTests` (integración, host propio):
  - `AnInactiveTenantDisappearsAndItsSlugCanBeRegisteredAgain`: tras el proceso, `GET /tenants` no la lista, el detalle da 404 y un
    signup con el mismo slug responde 201.
  - `AccountsOnlyInTheTenantAreDeletedAndOthersKept`: dueño sólo en esta empresa y miembro también activo en otra; tras el proceso y
    `OrphanUserCleanupWorker.TickAsync`, el dueño no está en `identity.users` y el miembro sí, sin membresía en la eliminada.
  - `AnActiveTenantIsRejected`, `TheOperatorTenantIsRejected`, `AWrongSlugIsRejected` (`errors.confirmationSlug`),
    `AMissingIfMatchIs428`, `AStaleIfMatchIs412`: el error del contrato y la misma `version`, sin fila en `tenant_deletions`.
  - `AFailureLeavesFailedAndTheRetryFinishes`: un purgador de prueba registrado en el host que falla mientras una bandera esté
    prendida; tres `DrainAsync` con el reloj avanzado ⇒ `deletion.state == "Failed"`; se apaga la bandera, `POST retry` ⇒ `Running`,
    un `DrainAsync` ⇒ el tenant ya no existe.
  - `ReactivatingWhileDeletingIs422`: con `Running`, `POST …/status` `active` ⇒ 422 `tenancy.tenant.deletion_in_progress`.
  - `TheRoleSeedSourceSkipsATenantBeingDeleted` (en `TenantDeletionPersistenceTests`): `ListTenantIdsAsync` no devuelve el tenant
    con eliminación abierta.
- GREEN: lo que falte (normalmente `TenancyRoleSeedTenantSource` y ajustes del cierre).
- Commit: `test: cover the tenant deletion end to end`.

**Tarea 10. Reglas.**
- `.claude/rules/sql-entre-modulos.md`: `TenantDeletionPendingData` lee por nombre todas las tablas pendientes; renombrar una
  columna `tenant_id` compila y la vista previa y la solicitud dan 500 (`42703`); lo amarran `TenantDeletionPendingDataTests` y
  `TenantDeletionCoverageTests`; una rebanada que cubre un módulo saca sus tablas de la lista y mueve su conteo al purgador.
- `.claude/rules/tenancy-y-servicios.md`: una tabla nueva con `tenant_id` entra en un purgador o en la lista pendiente (o la prueba
  de cobertura falla); la eliminación borra cuentas sólo por el evento `membership-removed`; `Failed` también bloquea los cambios.
- Commit: `docs: record the tenant deletion rules`.

## 7. Atajos prohibidos

- Borrar tablas de otros módulos desde Tenancy o desde un handler (cada módulo borra lo suyo por `ITenantDataPurger`).
- Borrar usuarios de `identity.users` desde la eliminación en vez de dejar que `OrphanUserCleanupWorker` lo decida.
- Tragar un error de R2 o de un purgador (`catch` vacío o log y seguir): el intento tiene que fallar para que quede `Failed`.
- Armar el 422 o el 404 a mano en el endpoint; el `validation.failed` del slug va por `ValidationException`.
- Hacer pasar la prueba de cobertura declarando tablas como «conservadas» o vaciando la consulta: `Kept` sólo lleva
  `audit.entries` y `tenancy.tenant_deletions`.
- Un `DELETE` en el `Up` de la migración, o un `kind` nuevo en `tenant_changes`.
- Una prueba que sólo mira el status HTTP sin comprobar las filas, el R2 y la auditoría; un doble de un módulo propio donde el
  repo usa el real (sólo R2 y el reloj se simulan en integración).
- Saltarse el guard en algún comando de la consola «porque ya está inactivo».

## 8. Lo que queda al criterio del implementador

- El tamaño de lote del purgador de Storage y si los demás purgadores borran en una o varias sentencias.
- Los nombres internos de los métodos de lectura nuevos en `IOperatorTenantReader` e `IMembershipRepository`.
- Cómo se siembra el dato pendiente en `TenantDeletionPendingDataTests` (API de Customers u otra tabla pendiente por su API).
- Cómo se registra el purgador que falla en la prueba de la tarea 9 (`WithWebHostBuilder` + `AddScoped<ITenantDataPurger>`).
- El orden de los purgadores entre sí (son independientes); el cierre de Tenancy siempre va último.
- El texto de los mensajes en inglés de las excepciones de dominio y los `LoggerMessage`.
- Nada de §2.10: esas tres las decide el owner; mientras no responda, se implementa la propuesta tal cual.
