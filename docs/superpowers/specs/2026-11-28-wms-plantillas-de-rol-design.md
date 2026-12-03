# WMS: plantillas de rol «Supervisor de bodega» y «Operario de bodega»

Fecha: 2026-11-28. Estado: **aprobado por el owner el 2026-11-28 (las nueve recomendaciones tal cual); implementado en `feature/wms-role-templates`.** Tarjeta: <https://trello.com/c/YuAPcnkC>.
Rama: `feature/wms-role-templates`. Decisión de origen: O-6 del owner (2026-11-26), que revierte DA-31
(`docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md`, §13).

Todo lo de este documento se verificó en el código de `develop` (`641e9e845`). Lo que no existe en el código se marca como
**decisión del owner**.

## 1. Qué se pide

Dos roles listos para el WMS, también para las empresas que ya existen cuando se les prende el módulo `wms`:

- `warehouse_supervisor` («Supervisor de bodega»).
- `warehouse_operator` («Operario de bodega»).

Hoy los permisos `wms.*` van sólo en `admin`, y la prueba `TheWmsPermissionsRequireTheWmsModuleAndGoOnlyToAdmin` exige que
ninguna plantilla los lleve. Eso cambia, y es un cambio de arquitectura: lo autoriza el owner antes del merge (`CLAUDE.md`,
«Un cambio de arquitectura lo autoriza el owner antes del merge»).

## 2. Los permisos `wms.*` hoy (verificado)

`WmsPermissions` (`src/Modules/Wms/Modules.Wms.Application/WmsPermissions.cs`) tiene **18** constantes; todas con
`RequiredModules: [wms]` y todas en `admin` (`QepServiceCollectionExtensions.cs`, bloque «Spec WMS 2026-10-31 §11.5»).

| Permiso | Qué guarda hoy |
| --- | --- |
| `wms.warehouse.manage` | Crear, editar y borrar bodegas y ubicaciones; bodega principal; etiquetas de ubicación (`WarehouseEndpoints`, `LocationEndpoints`, `RenderLocationLabels`). |
| `wms.owner.manage` | Crear y editar dueños de inventario (`OwnerEndpoints`). |
| `wms.profile.manage` | Editar perfiles de variante (`VariantProfileEndpoints`) y crear unidades de medida (`UomEndpoints`). |
| `wms.document.read` | Todas las lecturas: bodegas, ubicaciones, dueños, perfiles, unidades, ajustes, novedades y tareas (`GET /tasks`, `/tasks/{id}`, `/tasks/summary`, `/tasks/mine`). **Y todas las acciones del operario**: `POST /tasks/next`, `claim`, `heartbeat`, `unclaim`, `lines/{id}/confirm`, `short`, `count`, y reportar una novedad (`POST /incidents`). El permiso de proceso (abajo) se exige además, por tipo de tarea. |
| `wms.stock.read` | `GET /stock`, `/stock/summary`, `/stock/movements`. |
| `wms.stock.export` | `POST /stock/export`. |
| `wms.adjustment.propose` | `POST /adjustments` y la importación de saldos iniciales (`preview`, `template`, `commit`). |
| `wms.adjustment.approve` | `approve`, `post` y `reject` de un ajuste (incluye el `CountVariance` que propone un conteo) y `POST /stock/movements/{id}/reverse`. |
| `wms.discrepancy.resolve` | `review`, `resolve` y `reject` de una novedad (`IncidentEndpoints`). |
| `wms.task.manage` | Crear tareas (`POST /tasks`), `GET /tasks/assignees` y las acciones del supervisor (asignar, priorizar, retener, cancelar…; `TaskEndpoints`, `SupervisorTaskActions`). |
| `wms.putaway.perform` | Ejecutar tareas `Move` (`TaskTypePermissions.For`). |
| `wms.count.perform` | Ejecutar tareas `Count` (`TaskTypePermissions.For`). |
| `wms.inventory_event.manage` | Listar, ver, reintentar y descartar eventos de inventario detenidos (`InventoryEventStopEndpoints`). **Riesgo alto: descartar deja inventario sin aplicar. Queda sólo en `admin`.** |
| `wms.count.approve` | **Ningún endpoint ni handler lo usa hoy.** Aprobar un conteo es aprobar su ajuste `CountVariance`, y eso lo guarda `wms.adjustment.approve`. Está registrado, pero inerte. |
| `wms.purchase_order.manage`, `wms.transfer.manage`, `wms.transfer.dispatch`, `wms.receipt.perform` | **Ningún endpoint ni handler los usa hoy** (sólo la definición y la política). Reservados para casos de uso que aún no existen. No hay permiso `pick`: tampoco hay tipo de tarea de picking (`WarehouseTaskType` = `Move`, `Count`). |

Consecuencia: la «propuesta de partida» de la tarjeta menciona `pick`, que no existe en el código; los permisos de proceso
reales son `putaway.perform` y `count.perform`.

## 3. Cómo se definen y se siembran las plantillas hoy (verificado)

- **Definición.** `RoleTemplate(Key, DisplayName, Description, Permissions)` (`Modules.Authorization.Application/RoleTemplate.cs`),
  registrada como singleton en `QepServiceCollectionExtensions` (cinco hoy: `advisor`, `billing`, `cashier`,
  `scheduling_manager`, `scheduling_provider`; claves en `RoleTemplateKeys`). La plantilla **no tiene módulo**.
- **Siembra.** `TenantRoleSeeder.SeedAsync(tenantId)`: si el tenant tiene fila en `authorization.role_seeds` (marca **por
  tenant**, no por plantilla) no hace nada; si no, crea cada plantilla cuya `Key` el tenant no tenga y escribe la marca
  (`TenantRoleSeedStore.TrySaveAsync`, un solo `SaveChanges`; las carreras se detectan por `PK_role_seeds` o
  `IX_roles_tenant_key` y devuelven `false`).
- **Cuándo corre.** En el alta del tenant (`TenantRolesProvisioning : INewTenantProvisioning`; si falla, log `Error` y el alta
  sigue) y al arrancar (`SeedTenantRolesAsync` → `SeedMissingAsync`, que recorre todos los tenants sin marca, de
  `TenancyRoleSeedTenantSource`; si falla, el arranque falla).
- **Cómo se empareja un rol del tenant con su plantilla.** Sólo por `Role.Key` (único por tenant, `IX_roles_tenant_key`,
  máximo 32 caracteres). No hay columna de plantilla de origen.
- **Rol «editado».** No hay bandera, pero se detecta: `Role.Version` arranca en 1 y sube con `Touch` en `ChangePermissions` y
  `Rename` (un cambio sin efecto no la sube); `UpdatedAt` igual. Version 1 = intacto. La siembra **no necesita** detectarlo:
  nunca toca un rol que ya existe.
- **Lo que no sirve tal cual.** Un tenant existente ya tiene la marca de `role_seeds`, así que `SeedAsync` jamás le agregaría
  plantillas nuevas. Y la regla actual dice «un permiso nuevo en una plantilla sólo llega a los tenants nuevos»
  (`.claude/rules/tenancy-y-servicios.md`). Hace falta una marca por plantilla.

## 4. Cómo se prende un módulo en un tenant existente (verificado)

Hay **dos** caminos que escriben `tenancy.tenant_modules` sobre un tenant ya creado:

1. **Consola del operador:** `ChangeTenantModulesHandler` (`TenantModuleChangeBatch.Plan` → filas → historial → auditoría
   `tenancy.tenant_modules.changed` → `tenantAccessVersion.BumpAsync` antes y después del commit).
2. **Vínculo de distribuidor:** `TenantModuleGrantService.EnsureActiveAsync` (`ITenantModuleGrants`, mismo cuerpo, motivo
   `contract`; hoy lo usa sólo `DistributorInvitationService` de Wholesale).

Ninguno publica un evento: Tenancy no tiene ganchos de «módulo prendido». `wms` depende de `catalog`
(`TenantModuleKeys`, «el inventario es de variantes del catálogo»), así que el lote ya trae el cierre completo. El alta de un
tenant (`INewTenantProvisioning`) no prende `wms`.

**Enmascaramiento (verificado).** Con el módulo apagado, `ModuleEntitlementMask.Apply` quita del efectivo todo permiso cuyo
`RequiredModules` no esté activo, y `RoleAssignability` marca `assignable: false` a un rol sin ningún permiso ofrecido
(`422 tenancy.membership.role_unavailable` al agregarlo). Quien ya tiene el rol lo conserva, sin permisos WMS efectivos.

### Hook propuesto (opción A, recomendada)

Mismo patrón que `INewTenantProvisioning`, sin referencias nuevas entre módulos (el cableado va en Bootstrapper):

1. `Tenancy.Application`: puerto `ITenantModulesActivated.OnActivatedAsync(TenantId, IReadOnlyList<TenantModuleKey> keys, ct)`
   (varias implementaciones, como `INewTenantProvisioning`). Los dos caminos de arriba lo llaman **después del commit** y de
   la segunda subida de versión, sólo con las claves que pasaron a `Active` (`plan` con `To == Active`; en el segundo camino,
   lo que devuelve `EnsureActiveAsync`). Una lista vacía no llama.
2. `Bootstrapper`: `TenantRolesModuleActivation : ITenantModulesActivated` llama a
   `ITenantRoleSeeder.SeedModuleTemplatesAsync(tenantId, keys)`. Una falla se registra como `Error` y no sube (el módulo ya
   quedó prendido y el rol es una comodidad), igual que `TenantRolesProvisioning`.
3. **Reparación al arrancar:** `SeedMissingAsync` suma una pasada que, para cada plantilla con módulo, busca los tenants con
   ese módulo `Active` y sin marca de plantilla, y los siembra. Cubre a los tenants que ya tienen `wms` prendido cuando se
   despliega esto y cualquier falla del gancho. El origen de tenants lo implementa Bootstrapper (como
   `TenancyRoleSeedTenantSource`), porque Authorization no lee tablas de Tenancy.

Alternativas descartadas:

- **Evento en el outbox consumido por Authorization:** Tenancy sí tiene `IOutboxWriter`, pero haría un contrato de evento
  nuevo entre módulos, un consumidor y un reintento por una operación que hoy es síncrona y de baja frecuencia.
- **Sólo la reparación al arrancar:** el rol aparecería hasta el siguiente despliegue; no cumple «al prender el módulo».
- **Opción B (sin gancho, precedente de Agenda):** sembrar las plantillas en **todo** tenant, en el alta y al arrancar, con
  marca por plantilla; con el módulo apagado quedan sin asignar (`assignable: false`). Es lo más simple y sigue el
  precedente de los roles de Agenda, pero contradice la tarjeta («al prender el módulo») y llena de roles de bodega la lista de
  roles de tenants que nunca tendrán WMS. Queda como decisión 1.

## 5. M3 (estado: **hecha, en `develop`**)

M3 es el punto 1 de la tarjeta `snLjp0i1` («qué puede reclamar un operario»). Verificado: el commit `ab6c93e83`
(`feat(wms): claim by id only accepts tasks offered to the caller`) y el merge `a5f7ce066` son ancestros de `HEAD`. Hoy
`POST /tasks/{id}/claim` responde `422 wms.task.not_offered` (`WmsErrorCodes.TaskNotOffered`) cuando la tarea es del pool
(`Ready`) y no es el reclamo vencido de quien llama; el trabajo nuevo llega por `POST /tasks/next`. El comentario de la
tarjeta confirma la autorización del owner (2026-11-27). **No bloquea esta plantilla.**

Queda un residuo que no es M3: con `wms.document.read` el operario **lee** todo el pool (`GET /tasks`, `/tasks/summary`,
`/incidents`, `/adjustments`); sólo el reclamo está restringido. Es decisión 6.

G-2 (búsqueda de variantes en el WMS): **sigue abierta**; está en el bloque 3 de
`2026-11-27-wms-brechas-consola-bloque-1-design.md`. Hoy el WMS no tiene búsqueda propia de variantes.

## 6. Propuesta

### 6.1 Permisos de cada plantilla

Sólo códigos que existen en `WmsPermissions`. Ningún permiso no-WMS (ver decisión 4).

**«Supervisor de bodega»** (`warehouse_supervisor`): «Reparte y supervisa el trabajo de la bodega, resuelve novedades y
aprueba ajustes y conteos.»

| Permiso | Para qué |
| --- | --- |
| `wms.document.read` | Ver tablero, tareas, novedades y ajustes. |
| `wms.stock.read` | Ver existencias y movimientos. |
| `wms.task.manage` | Crear, asignar, priorizar y cancelar tareas. |
| `wms.discrepancy.resolve` | Revisar, resolver y rechazar novedades. |
| `wms.adjustment.approve` | Aprobar, contabilizar y rechazar ajustes (incluidos los de conteo) y reversar movimientos. |
| `wms.count.approve` | Aprobar conteos. Hoy inerte; queda para que el rol no cambie cuando se use. |

No lleva `perform` (no ejecuta tareas), ni `wms.inventory_event.manage`, ni `*.manage` de maestros.

**«Operario de bodega»** (`warehouse_operator`): «Ejecuta las tareas que le asignan o le llegan por Siguiente tarea:
ubicar mercancía y contar.»

| Permiso | Para qué |
| --- | --- |
| `wms.document.read` | Obligatorio para toda acción del operario y para reportar novedades. |
| `wms.putaway.perform` | Tareas `Move`. |
| `wms.count.perform` | Tareas `Count`. |

**No lleva `wms.stock.read`, a propósito:** un `Count` es a ciegas (`.claude/rules/wms.md`, «Un `Count` es a ciegas»); darle
al operario las existencias le deja ver lo esperado por otro camino. Tampoco `wms.adjustment.propose`: es una operación del
supervisor/administración. No lleva `wms.receipt.perform` ni los de traslados: no guardan nada hoy (decisión 5).

Clave, nombre y descripción de cada una son propuestos (`RoleTemplateKeys.WarehouseSupervisor = "warehouse_supervisor"`,
`WarehouseOperator = "warehouse_operator"`; no se cambian después, las membresías nombran el rol por su clave).

### 6.2 Cambios de diseño

- `RoleTemplate` suma `TenantModuleKey? RequiredModule = null`. Las cinco existentes no cambian; las dos nuevas llevan
  `ModuleKeys.Wms`. `SeedAsync` (alta y arranque, por tenant) **ignora** las plantillas con módulo; las siembra la ruta de
  módulo.
- Tabla nueva `authorization.role_template_seeds (tenant_id, template_key, seeded_at)`, PK `(tenant_id, template_key)`, con
  migración (`AddRoleTemplateSeeds`; aditiva: tabla nueva, sin tocar `roles` ni `role_seeds`).
- `ITenantRoleSeeder.SeedModuleTemplatesAsync(tenantId, keys)` y, por cada plantilla con módulo en `keys`:
  1. Con marca de plantilla: no hace nada (no revive un rol borrado, no duplica al apagar y volver a prender).
  2. Sin marca y **ya hay un rol con esa clave**: sólo escribe la marca; **nunca pisa** el rol existente (editado o no).
  3. Sin marca y sin rol: crea el rol y la marca juntos (un `SaveChanges`, mismas carreras que `TrySaveAsync`: `false` si
     ganó otra siembra).
  No sube la versión de acceso del tenant: un rol nuevo no tiene miembros.
- `ITenantRoleSeedStore` suma lectura de marcas de plantilla y guardado de roles con marcas; `IRoleSeedTenantSource`
  (o un puerto hermano) suma «tenants con el módulo X activo».
- **Módulo apagado después:** los roles se quedan; los permisos WMS se enmascaran (`ModuleEntitlementMask`), el rol queda
  `assignable: false` y quien ya lo tenía lo conserva sin efectos. Al volver a prender no se siembra de nuevo.
- **Tenants nuevos:** nacen con los cinco roles de hoy; los dos de bodega llegan cuando se prende `wms`.

### 6.3 Cambio de arquitectura (`tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs`)

Requiere la autorización del owner antes del merge. Cambian:

1. `TheWmsPermissionsRequireTheWmsModuleAndGoOnlyToAdmin` (línea ~958): se quita
   `Assert.All(templates, … DoesNotContain(permission …))`. Se renombra a `…GoToAdminAndOnlyTheWarehouseTemplates` y asegura
   que cada permiso `wms.*` está en `admin` y que **sólo** `warehouse_supervisor` y `warehouse_operator` pueden llevar alguno;
   los diez que ninguna plantilla lleva (`warehouse.manage`, `owner.manage`, `profile.manage`, `stock.export`,
   `adjustment.propose`, `purchase_order.manage`, `transfer.*`, `receipt.perform`, `inventory_event.manage`) siguen sin
   aparecer en ninguna.
2. `TheFiveTemplatesAreRegisteredWithTodaysNames` (línea ~1982): pasa a siete plantillas (renombrar a `TheSevenTemplates…`)
   con los nombres nuevos.
3. Prueba nueva `TheWarehouseTemplatesCarryExactlyTheAgreedPermissionsAndRequireTheWmsModule`: conjuntos exactos de §6.1 y
   `RequiredModule == ModuleKeys.Wms`; las otras cinco, `null`.
4. `EveryRoleTemplateIsASubsetOfAdmin` **no cambia** y sigue valiendo (todo lo de §6.1 está en `admin`).
5. `ASignedUpTenantIsBornWithTheFiveRoles` (`tests/Modules/Tenancy/.../TenantRoleSeedingTests.cs`) se mantiene: el alta no
   siembra las de bodega.

Se actualizan, además, el texto de `.claude/rules/tenancy-y-servicios.md` («Sólo `admin` es rol de sistema…»),
`.claude/rules/wms.md`, el README del módulo y la fila DA-31/O-6 de la spec de tareas.

## 7. Pruebas (TDD; RED = fallo de compilación o aserción, sin contenedores)

**Unitarias** (`TenantRoleSeederTests`, `Bootstrapper.UnitTests`):

- `AModuleTemplateIsSeededWhenItsModuleIsActivated`
- `AModuleTemplateIsNotSeededAtBirthOrByTheGeneralSeed` (con el tenant sin marca de plantilla)
- `AnExistingRoleWithTheTemplateKeyIsNeitherOverwrittenNorDuplicatedAndGetsTheMarker`
- `AnEditedRoleKeepsItsPermissionsWhenTheModuleIsActivated`
- `ADeletedModuleRoleIsNotRevivedWhenTheModuleIsTurnedOffAndOn`
- `ActivatingAnUnrelatedModuleSeedsNothing`
- `ALostRaceOnAModuleTemplateCountsAsAlreadySeeded`
- `StartupRepairSeedsOnlyTenantsWithTheModuleActiveAndNoTemplateMark`
- `TenantRolesModuleActivationLogsAnErrorAndDoesNotThrow` (como `AFailedSeedIsLoggedAsErrorAndDoesNotThrow`)
- Tenancy: `ChangeTenantModulesCallsTheActivationHookOnlyWithTheNewlyActiveKeysAfterTheCommit`,
  `TheModuleGrantServiceCallsTheActivationHook`, `NoHookCallWhenNothingChanged`.
- `WarehouseOperatorTemplateHasNoStockReadAndNoManagePermission` (guarda de la ceguera del conteo).

**Arquitectura:** las de §6.3.

**Integración** (`Modules.Tenancy.IntegrationTests`, filtradas por nombre; Testcontainers):

- `TurningOnWmsCreatesTheTwoWarehouseRolesForAnExistingTenant`
- `TurningOnWmsTwiceDoesNotDuplicateTheWarehouseRoles`
- `TurningOnWmsDoesNotOverwriteAnEditedWarehouseRole`
- `StartupSeedsTheWarehouseRolesOfATenantThatAlreadyHasWms`
- `ATenantWithoutWmsHasNoWarehouseRoles`
- `AnOperatorWithTheOperatorRoleCanClaimNextButNotReadStock` (200 en `POST /tasks/next`; 403 en `GET /stock`)
- `AnOperatorWithTheOperatorRoleGets422NotOfferedOnAPoolTask` (amarra con M3)
- `TheSupervisorRoleCanAssignAndResolveButNotPerformOrDiscardInventoryEvents`
- `TurningWmsOffMasksTheWarehouseRolePermissionsAndMakesTheRoleUnassignable`

## 8. Decisiones pendientes del owner

1. **Cuándo se siembran: ¿al prender `wms` (opción A, con gancho) o en todo tenant (opción B, sin gancho)?** Recomiendo
   **A**: es lo que dice la tarjeta y no llena de roles a quien no usa bodega; el costo es un puerto y dos llamadas.
2. **¿Se aprueba la tabla `authorization.role_template_seeds` (marca por plantilla)?** Recomiendo **sí**: es lo único que
   impide revivir un rol borrado o duplicar al apagar y prender.
3. **¿Se aprueban los cambios de `CompositionRootTests` de §6.3?** Recomiendo **sí**; son el cambio de arquitectura de la tarjeta.
4. **¿Se agrega algún permiso fuera del WMS (por ejemplo `catalog.product.read` al operario)?** Recomiendo **no**: la
   tarea ya trae sus líneas, y con `catalog.product.read` el rol sería asignable con el WMS apagado. La búsqueda de variantes
   (G-2) debe autorizarse con un permiso del propio WMS, a decidir en el bloque 3.
5. **¿Se incluyen los permisos inertes (`wms.receipt.perform` en el operario, `wms.count.approve` en el supervisor)?**
   Recomiendo **`count.approve` sí** (el owner pidió «aprobar conteos» y el nombre del permiso es inequívoco) y
   **`receipt.perform` no** hasta que exista el caso de uso. Ojo: un permiso que se agregue después a una plantilla sólo llega
   a tenants nuevos; para los existentes, o se marca en la pantalla de roles o hay una migración de datos.
6. **¿El operario puede leer el pool?** Con `wms.document.read` ve `GET /tasks`, el tablero, novedades y ajustes. Recomiendo
   **aceptarlo ahora** (M3 ya cierra el reclamo, que era lo grave) y, si el owner quiere cerrar DA-09 también en lectura,
   abrir una tarjeta aparte para separar un permiso de lectura de operario.
7. **¿El supervisor lleva `wms.adjustment.propose` y `wms.stock.export`?** Recomiendo **no** en la plantilla (proponer
   ajustes libres e importar saldos, y exportar existencias, son de administración); el tenant los marca si los quiere.
8. **Claves y nombres:** `warehouse_supervisor` «Supervisor de bodega» y `warehouse_operator` «Operario de bodega».
   Recomiendo **aprobarlos tal cual**; la clave no se cambia después.
9. **Orden de entrega:** M3 ya está. Recomiendo implementar esta plantilla **sin esperar a G-2**; G-2 llega en su bloque.
