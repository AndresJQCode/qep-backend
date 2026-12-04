# WMS: semilla inicial al activar el módulo bodega

- **Fecha:** 2026-12-04
- **Tarjeta:** <https://trello.com/c/j1RN7r4S>
- **Rama:** `feature/wms-semilla-inicial`
- **Estado:** borrador, pendiente de las decisiones D-1 a D-7 del owner. No se implementa sin respuesta.

## 1. Pedido (copia literal)

> [backend] semilla inicial al activar módulo bodega.
> La primera vez que se le activa a un tenant se debe configurar por defecto:
> - warehouse con nombre Principal
> - ubicaciones en español hoy día sale HANDLING, RECEIVINg.

## 2. Estado actual verificado

### 2.1 La bodega principal nace tarde, en el primer evento de inventario

- `src/Modules/Wms/Modules.Wms.Application/Inventory/PrincipalWarehouseProvisioner.cs:6-11`: da la principal «en el primer
  evento que la necesita» y dice textualmente «Encender el módulo no provisiona nada». Lo llama sólo
  `InventoryEventApplier` (`Inventory/InventoryEventApplier.cs:22`), dentro de la transacción del consumidor.
- `PrincipalWarehouseProvisioner.cs:19-20`: código base `PRINCIPAL` y nombre `"Bodega principal"`.
- `PrincipalWarehouseProvisioner.cs:23-45` (`EnsureAsync`): llama a `IWmsProvisioner.EnsureAsync` (dueño `Self` y unidades de
  sistema), busca la principal y, si falta, toma el candado `SetPrincipalWarehouseHandler.LockKey` (`wms-principal:{tenantId}`,
  `Warehousing/SetPrincipalWarehouse.cs:47`) y vuelve a leer. Exige transacción abierta: `IWmsUnitOfWork.LockAsync` es un lock de
  transacción (`WmsPorts.cs:27-29`).
- `PrincipalWarehouseProvisioner.cs:47-98` (`ProvisionAsync`): con bodegas activas, la más antigua pasa a principal; sin ninguna
  activa, crea una con el primer código libre (`PRINCIPAL`, `PRINCIPAL-1`…), la marca principal, le asegura `GENERAL` y audita
  `wms.warehouse.created` o `wms.warehouse.updated` con actor de sistema (`Guid.Empty`).
- Es la decisión del agente de `docs/superpowers/specs/2026-11-27-inventario-basico-design.md` §5.3 (líneas 196-200).
- Efecto visible hoy (`.claude/rules/wms.md:191`): en un tenant nuevo, `PUT /outbound-rules/{source}` con `Auto` y sin
  `warehouseId` responde 422 `wms.outbound.rule_invalid` hasta que exista la principal.
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsProvisioner.cs:10` dice «Tenancy no avisa cuando se activa un
  módulo»: **ya no es cierto** (ver 2.3); el comentario se corrige con este cambio.

### 2.2 Las ubicaciones que nacen con cada bodega

- `src/Modules/Wms/Modules.Wms.Domain/Warehousing/LocationCodes.cs:9-21`: `SUPPLIER`, `CUSTOMER`, `ADJUSTMENT`, `TRANSIT`,
  `RECEIVING` (zona), `REC-01` (muelle), `GENERAL` y `HANDLING`. Formato en `LocationCodes.Normalize` (`:27-38`):
  `[A-Z0-9._-]{1,32}`, sin tildes ni `Ñ`.
- `Warehouse.cs:71-102` (`Warehouse.Create`): siembra las cuatro virtuales (`:86-89`), la zona `RECEIVING` y el muelle `REC-01`
  (`:91-98`) y `HANDLING` (`:99`, por `InsertHandling`, `:340-351`, con sufijo `-1`, `-2`… si el código está tomado).
  `GENERAL` nace aparte, en `EnsureGeneralLocation` (`:169-190`), sólo en la principal.
- **La lógica no depende del texto del código** (verificado):
  - Virtuales por rol: `Warehouse.VirtualLocation(role)` (`Warehouse.cs:301-303`) y las búsquedas por `LocationRole.Supplier`,
    `Customer`, `Adjustment` (`ReceivingStockPoster.cs:352`, `InventoryEventApplier.cs:100,103,181`, `PostAdjustment.cs:61`,
    `CommitInitialBalances.cs:115`, `DispatchOutboundOrder.cs:183`, `ReceivingIncidentResolver.cs:101,117`). El SQL de existencias
    suma tránsito por `location_role = 'Transit'` (`InventoryLedgerSql.cs:91,111`).
  - Zona, muelle, `GENERAL` y `HANDLING` por id: `ReceivingZoneId`, `ReceivingDockId`, `GeneralLocationId`, `HandlingLocationId`
    (`Warehouse.cs:37-53`); el borrado se protege por id (`:283`, `:288`), no por código.
  - Los únicos literales de código en `src/` fuera de `LocationCodes` están en dos migraciones ya aplicadas:
    `20261128103420_AddInboundReceiving.cs:265` (`'REC-01'`) y `20261202004142_AddPickingLocations.cs:30,35` (`'HANDLING'`). No
    vuelven a correr en una base migrada y no se tocan.
- `FindLocationByCodeAsync` (`WmsPorts.cs:196`) sólo lo usa `PreviewInitialBalances.cs:153` con el código que escribió el usuario
  en el Excel; la plantilla lista los códigos que hay en la base, así que sigue sola a los códigos nuevos.
- **La ubicación no tiene nombre visible**: `Location` tiene `Code` y `Path`, sin `Name` (`Location.cs:15-51`), y `LocationDto`
  tampoco (`WmsDtos.cs:77-94`). Lo que la gente ve es el código.
- Editables por la API: la zona, el muelle y `GENERAL` (código incluido). No editables: las virtuales y `HANDLING`
  (`Warehouse.cs:248-258`, `wms.location.virtual_immutable`).

### 2.3 Cómo se activa un módulo y qué avisa

- Tabla `tenancy.tenant_modules`. Dos caminos la prenden para un tenant existente:
  - Consola de operador: `POST /api/v1/tenants/{tenantId}/operator/tenants/{targetTenantId}/modules/changes`
    (`Modules.Tenancy.Api/OperatorEndpoints.cs:20,35`) → `ChangeTenantModulesHandler` (`ChangeTenantModules.cs:43-142`).
  - Aceptación de invitación de mayorista: `TenantModuleGrantService.EnsureActiveAsync` (`TenantModuleGrantService.cs:22-103`).
- Ninguno publica un evento de integración ni escribe al outbox. Los dos llaman, **después del commit**, a todas las
  implementaciones de `ITenantModulesActivated` con las claves que pasaron a activas (`ChangeTenantModules.cs:130-138`,
  `TenantModuleGrantService.cs:95-100`). El contrato (`ITenantModulesActivated.cs:5-18`): no es atómico con el cambio, y quien lo
  implementa registra su fallo y no lo deja subir.
- Única implementación hoy: `Bootstrapper/TenantRolesModuleActivation.cs:17-36` (roles de bodega, spec 2026-11-28), registrada en
  `QepServiceCollectionExtensions.cs:2108`. Falla con log `Error`; la reparación es el arranque.
- `wms` no está en `DefaultForNewTenants` (migración `20261126021100_AddWmsModuleKey.cs:10`): el registro de un tenant nuevo no lo
  prende, así que un tenant sólo recibe `wms` por uno de los dos caminos de arriba (o por la semilla de desarrollo,
  `TenancySeeder.cs:195`, que no pasa por el gancho).
- WMS ya consume Tenancy: `Modules.Wms.Application.csproj:8-10` referencia `Modules.Tenancy.Application` («la única referencia a
  otro módulo que Application tiene permitida») y `tests/ArchitectureTests/ArchitectureTests/WmsLayerTests.cs:40-47` lo permite.
  Usa `ITenantModules` para saber si el módulo está prendido (`ReceivingGate.cs:27`, `InventoryEventApplier.cs:128-129`,
  `WmsRealtime.cs:90`).

### 2.4 Lo que depende de los literales en los otros repos

Verificado con `qep-frontend` en `develop` (`2a027c8f`, 2026-12-04) y `qep-android` en `develop` (`3bdf9c0`, 2026-12-04).

- **`qep-frontend`, código de producción:** `src/features/wms/utils/location-tree.ts:73-75` (`isReceivingFixture`) reconoce la
  zona y el muelle por `code === 'RECEIVING' || code === 'REC-01'`, y `components/location-tree.tsx:182` esconde con eso la opción
  de borrar. Con un código nuevo, la opción aparece; el backend igual rechaza el borrado (422 `wms.location.virtual_immutable`,
  por id). Es un defecto previo: ya falla si el usuario renombra la zona.
- `qep-frontend`, sólo pruebas y fixtures: `'SUPPLIER'`, `'ADJUSTMENT'`, `'HANDLING'`, `'REC-01'` y `'Bodega principal'` en
  `*.test.ts(x)` y `src/test/wms.ts`. No cambian comportamiento.
- `qep-android`: ningún literal de código de ubicación en `src/main` (sólo constantes con nombres parecidos, como
  `RECEIVING_TITLE`). La app busca lo escaneado por igualdad exacta contra la base.

## 3. Diseño propuesto

### 3.a Bodega principal al activar el módulo

**Disparador.** Una implementación nueva de `ITenantModulesActivated` en el módulo WMS (nombre de trabajo
`WmsModuleActivation`, en `Modules.Wms.Application`, registrada en `WmsInfrastructureExtensions` junto a
`PrincipalWarehouseProvisioner`, `:46`). No se crea evento de integración ni consumidor de outbox: el gancho ya existe, lo
llaman los dos caminos que prenden módulos, y es el mismo patrón de los roles de bodega. La ubicación (WMS o Bootstrapper) es D-6.

**Qué hace.**

1. Si `keys` no trae `TenantModuleKeys.Wms`, no hace nada.
2. Abre `IWmsUnitOfWork.BeginTransactionAsync` (`await using`), llama a `PrincipalWarehouseProvisioner.EnsureAsync(tenantId)` y
   guarda con `SaveChangesAsync` (que confirma la transacción, `WmsPorts.cs:31-32`). No se reescribe la lógica: el mismo método que
   usa el inventario básico, con su candado `wms-principal:{tenantId}`, su elección de la bodega más antigua, su código libre y su
   auditoría de sistema.
3. Ante cualquier excepción que no sea la cancelación pedida por quien llama: `DiscardPendingChanges()`, log `Error` con el
   `tenantId` y **no relanza** (contrato de `ITenantModulesActivated.cs:12-13`: el módulo ya quedó prendido y el operador no debe
   ver un error de un cambio que sí se guardó). Mismo manejo que `TenantRolesModuleActivation.cs:27-35`.

**Idempotencia.** La marca es que exista la principal: `EnsureAsync` no hace nada si `FindPrincipalAsync` la encuentra
(`PrincipalWarehouseProvisioner.cs:29-35`), y el candado serializa dos activaciones simultáneas, o una activación con el primer
evento de inventario. No hace falta tabla de marcas. Consecuencias que el owner debe conocer:

- Apagar y volver a prender `wms` no crea otra bodega si la principal sigue ahí (la principal no se puede desactivar,
  `Warehouse.cs:107-111`).
- Si al reactivar no hay principal y el tenant tiene bodegas activas, la más antigua pasa a principal (lo mismo que haría hoy el
  primer evento). Si todas están inactivas, crea `PRINCIPAL` (o `PRINCIPAL-1`… si el código lo tiene una inactiva).

**El aprovisionamiento perezoso se queda.** `InventoryEventApplier` sigue llamando a `EnsureAsync`. Es la reparación: cubre el
fallo del gancho, los tenants que ya tienen `wms` prendido (D-5) y la semilla de desarrollo. Se corrigen los comentarios de
`PrincipalWarehouseProvisioner.cs:10` y `WmsProvisioner.cs:10`.

**Nombre y código.** El pedido dice «nombre Principal». Se cambia `DefaultName` de `"Bodega principal"` a `"Principal"`, y vale
para los dos caminos (activación y perezoso). El código sigue `PRINCIPAL`. Ver D-2.

**Qué queda sembrado al activar** (bodega nueva): dueño `Self` y unidades de sistema (`IWmsProvisioner`), la bodega principal con
las ubicaciones de nacimiento de 3.b, más `GENERAL`.

**Efecto colateral bueno.** La regla `Auto` sin bodega (`wms.md:191`) deja de responder 422 en un tenant recién activado.

### 3.b Códigos en español para las bodegas nuevas

Se cambian los valores de las constantes de `LocationCodes` (los nombres de las constantes no cambian). Aplica a **toda bodega
creada después del despliegue**: la principal sembrada y las que cree el usuario con `POST /warehouses`, porque todas nacen en
`Warehouse.Create`. Las bodegas existentes no se tocan (sección 4 y D-4).

| Constante | Hoy | Propuesta | Notas |
|---|---|---|---|
| `Supplier` | `SUPPLIER` | `PROVEEDOR` | virtual |
| `Customer` | `CUSTOMER` | `CLIENTE` | virtual |
| `Adjustment` | `ADJUSTMENT` | `AJUSTE` | virtual |
| `Transit` | `TRANSIT` | `TRANSITO` | virtual, sin tilde |
| `ReceivingZone` | `RECEIVING` | `RECEPCION` | zona, sin tilde |
| `ReceivingDock` | `REC-01` | `REC-01` | sin cambio: ya se lee «recepción 01» y es el que se imprime en el muelle |
| `General` | `GENERAL` | `GENERAL` | igual en español |
| `Handling` | `HANDLING` | `EN-MANO` | la mercancía «en la mano» del operario (`InHand` en el código); alternativas en D-3 |

Todos cumplen `[A-Z0-9._-]{1,32}`. Los sufijos siguen la misma regla (`EN-MANO-1`, `GENERAL-1`). `Path` se arma con el código de
la bodega (`Warehouse.cs:371`), así que una bodega nueva queda `PRINCIPAL/RECEPCION/REC-01`.

No hay migración: el cambio es de valores por defecto en el dominio. La regla dura del `Up` no se activa.

### 3.c Lo que NO entra

- Renombrar códigos de bodegas existentes (rompe etiquetas impresas; sería un `UPDATE` en un `Up`). Queda en D-4.
- Cambiar el nombre de las principales que ya se llaman «Bodega principal». El usuario lo cambia con `PUT /warehouses/{id}`.
- Backfill de tenants con `wms` ya prendido (D-5).
- Escribir en `qep-frontend`: se crea su tarjeta (D-7).

## 4. Riesgos

1. **El gancho no es atómico con la activación.** Si falla, el módulo queda prendido sin bodega hasta el primer evento de
   inventario o hasta que el usuario cree una. Se acepta igual que con los roles: log `Error` y reparación perezosa.
2. **Latencia de la consola.** Activar `wms` agrega una transacción corta a la respuesta del operador. Sin I/O externo.
3. **Concurrencia.** Activación y primer evento de inventario a la vez se serializan con `wms-principal:{tenantId}`; el segundo
   ve la principal del primero. Dos operadores a la vez ya se serializan en Tenancy (`BeginTenantChangeScopeAsync`).
4. **Códigos mezclados en un mismo tenant.** Un tenant con bodegas viejas tendrá unas en inglés y otras en español. No rompe
   nada (la lógica va por rol o id), pero se ve distinto en el árbol y en las etiquetas.
5. **Despliegue con dos versiones.** Durante el rolling, un pod viejo crea bodegas en inglés y uno nuevo en español. Inofensivo
   por lo mismo del punto 4.
6. **Frontend.** `isReceivingFixture` deja de esconder «Eliminar» en `RECEPCION`. El backend responde 422
   `wms.location.virtual_immutable` y no se pierde nada, pero el usuario ve un botón que falla. Necesita la tarjeta `[frontend]`
   (D-7) antes o junto con el despliegue.
7. **Pruebas con literales.** 64 apariciones en 21 archivos de `tests/` usan los códigos (la mayoría en `WarehouseTests.cs`,
   `LocationApiTests.cs`, `LocationLabelApiTests.cs`, `WmsLedgerSeeding.cs`). Las que verifican bodegas nuevas cambian a
   `LocationCodes.*`; `PickingLocationsMigrationTests` prueba la migración histórica y conserva `'HANDLING'`.
8. **Renombrar códigos existentes** (si el owner lo pidiera): rompe etiquetas Code 128 ya pegadas en la bodega, y sería un
   `UPDATE` que pisa valores guardados en un `Up`: prohibido sin autorización explícita del owner. Las virtuales y `HANDLING` no se
   pueden renombrar por la API (`Warehouse.cs:248-258`).

## 5. Contrato y arquitectura

- **Contrato HTTP:** no cambia. Ninguna ruta, campo, permiso ni código de error nuevo. La respuesta de
  `POST …/modules/changes` es la misma; lo nuevo es un efecto en datos. Cambian **valores** que viajan en campos existentes
  (`WarehouseDto.Name` de la principal sembrada, `LocationDto.Code` de bodegas nuevas), y el frontend depende de dos de ellos
  (riesgo 6).
- **Arquitectura:** no hay `ProjectReference` nuevo (Wms.Application ya referencia Tenancy.Application, y Bootstrapper ya
  referencia a los dos), así que `test-feature.ps1` no avisará. Sí es un **acople nuevo en tiempo de ejecución Tenancy → Wms** por
  un gancho existente. Lo dejo como D-6 para que el owner lo autorice explícitamente.

## 6. Decisiones pendientes del owner

**D-1. Disparador.** (a) Al activar el módulo, con el perezoso como reparación; (b) mantener sólo el perezoso.
*Recomiendo (a):* es lo que pide la tarjeta («la primera vez que se le activa»), quita el 422 de la regla `Auto` en un tenant
nuevo y la consola deja de mostrar «sin bodegas» justo después de activar. Conservar el perezoso cubre el fallo del gancho sin
otra pieza.

**D-2. Nombre y código de la bodega sembrada.** (a) nombre `Principal`, código `PRINCIPAL`; (b) dejar `Bodega principal`.
*Recomiendo (a)*, en los dos caminos, porque es el texto literal de la tarjeta; el código `PRINCIPAL` no cambia. Las principales
que ya existen conservan su nombre.

**D-3. Tabla de códigos en español** (3.b). Pendiente sobre todo `HANDLING`: `EN-MANO`, `MANIPULACION` o `CARRO`.
*Recomiendo la tabla de 3.b con `EN-MANO`:* describe lo que es (mercancía en la mano o el carro del operario), es corta y nadie
la escanea (`HANDLING` no sale en `GET …/locations/scannable`). `REC-01` y `GENERAL` no cambian porque ya sirven en español.

**D-4. Bodegas existentes.** (a) no se tocan; (b) migración que renombra.
*Recomiendo (a):* (b) rompe etiquetas impresas y es un `UPDATE` en un `Up`, que la regla dura prohíbe sin tu autorización.
Quien quiera, renombra a mano la zona, el muelle y `GENERAL` desde la consola; las virtuales y `HANDLING` se quedan en inglés.

**D-5. Tenants que ya tienen `wms` prendido.** (a) nada: el perezoso los cubre en el primer evento; (b) reparación al arrancar
que siembre la principal a los que no tengan ninguna bodega.
*Recomiendo (a):* esos tenants ya operan, y la mayoría ya tiene principal o bodegas propias. (b) escribe datos de negocio en el
arranque de todos los pods. No sé cuántos tenants de producción están en ese caso: si te importa, lo miro antes.

**D-6. Dónde vive el gancho, y autorización del acople.** (a) en el módulo WMS (`Modules.Wms.Application`), registrado por WMS;
(b) en Bootstrapper, como `TenantRolesModuleActivation`.
*Recomiendo (a):* WMS ya tiene permitida la referencia a Tenancy (`WmsLayerTests`), no hace falta ninguna nueva y la lógica de
bodegas queda en su módulo. Con cualquiera de las dos, **pido tu autorización** para el acople Tenancy → Wms en tiempo de
ejecución, aunque el script no lo marque.

**D-7. Frontend (`isReceivingFixture` por código).** (a) tarjeta `[frontend]` para que reconozca también `RECEPCION` (sin
cambio de contrato); (b) un campo nuevo y aditivo en el DTO para que el frontend reconozca la zona y el muelle por id, con spec
propio que cambia contrato.
*Recomiendo (a) en esta tarjeta*, para no meterle cambio de contrato, y dejar (b) como mejora aparte: es lo que pide la regla de
backend for frontend y también arreglaría el caso de la zona renombrada, pero no es lo que pidió la tarjeta.

## 7. Plan de pruebas (TDD)

RED antes que GREEN, con la salida literal de ambos. Integración filtrada por nombre mientras se itera.

**Unitarias (`tests/Modules/Wms/Modules.Wms.UnitTests`):**

1. `WarehouseTests`: una bodega creada con `Warehouse.Create` siembra `PROVEEDOR`, `CLIENTE`, `AJUSTE`, `TRANSITO` (virtuales,
   con su rol), `RECEPCION` (zona), `REC-01` (muelle) y `EN-MANO` (rol `Handling`). RED: hoy salen los códigos en inglés.
2. `WarehouseTests`: `EnsureGeneralLocation` sigue dando `GENERAL`, y `EnsureHandlingLocation` toma `EN-MANO-1` si `EN-MANO` ya
   está ocupado.
3. Las pruebas existentes que comparan con literales de bodegas nuevas pasan a usar `LocationCodes.*`.

**Integración (`tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests`, junto a `WarehouseRoleTemplatesTests`, que ya prende
`wms` por `POST …/modules/changes`):**

4. Activar `wms` en un tenant sin bodegas deja una sola bodega `PRINCIPAL`, nombre `Principal`, `isPrincipal = true`, con
   `GENERAL` y las ubicaciones de 3.b, el dueño `Self` y la auditoría `wms.warehouse.created` con actor de sistema.
5. Activar `wms` en un tenant con una bodega activa sin principal la marca principal y no crea otra.
6. Apagar y volver a prender `wms` no crea una segunda bodega.
7. Activar otro módulo (no `wms`) no crea bodega.
8. Si el gancho falla (aprovisionador reemplazado por uno que lanza en el `QepApiFactory` de la prueba), la respuesta de la consola
   es 200 y el módulo queda prendido; el primer evento de inventario crea la principal después.
9. Aceptar una invitación de mayorista que prende `wms` (`TenantModuleGrantService`) también siembra la principal, si el corte
   de pruebas de esa ruta lo permite sin montar el flujo completo; si no, se cubre con una prueba del servicio.

**Regresión (`Modules.Wms.IntegrationTests`):** la clase del inventario básico que ya cubre el aprovisionamiento perezoso corre
filtrada para verificar que el nombre nuevo no rompe sus aserciones.

**Arquitectura:** `WmsLayerTests` corre sin cambios (no se modifica ninguna prueba de `tests/ArchitectureTests/`).
