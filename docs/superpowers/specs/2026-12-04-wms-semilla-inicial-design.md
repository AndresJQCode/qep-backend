# WMS: semilla inicial al activar el módulo bodega

- **Fecha:** 2026-12-04
- **Tarjeta:** <https://trello.com/c/j1RN7r4S>
- **Rama:** `feature/wms-semilla-inicial`
- **Estado:** D-1, D-2, D-3, D-5, D-6 y D-7 aprobadas por el owner con la recomendación del spec (2026-12-04; D-6 incluye la
  autorización del acople Tenancy → Wms en tiempo de ejecución). D-4 la cambió el owner («las bodegas existentes se pueden
  borrar no hay clientes productivos») y queda reescrita en §3.d y §6, **pendiente de D-4a a D-4d**. Se puede implementar
  3.a, 3.b y 3.c; el borrado de §3.d no se escribe ni se corre sin la respuesta a D-4a–D-4d.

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

### 2.5 Lo que cuelga de `wms.warehouses` (para D-4)

Verificado en las migraciones de `Modules.Wms.Infrastructure/Persistence/Migrations`, en `WmsDbContextModelSnapshot.cs` y en
`InventoryLedgerSql.cs` (FKs del ledger, `:140-166`). **Todas las FKs hacia `warehouses` y `locations` son `ON DELETE
RESTRICT`**: un `DELETE FROM wms.warehouses` falla mientras quede una sola fila que la nombre. Ninguna tabla de otro esquema
tiene FK hacia `wms` (`REFERENCES wms.` y `principalSchema: "wms"` sólo aparecen dentro de `Modules.Wms.*`).

**El ledger no se deja borrar.** `wms.stock_movements` es inmutable: `trg_stock_movements_immutable` lanza
`wms.ledger.immutable` ante `UPDATE` o `DELETE` por fila (`InventoryLedgerSql.cs:38-43`), y referencia ubicaciones
(`FK_stock_movements_from_location`, `_to_location`). Mientras exista un movimiento, sus ubicaciones —y por lo tanto su
bodega— no se pueden borrar con `DELETE`. Los dos caminos son `TRUNCATE` (no es DML por fila, el trigger no lo ve, y sobre
la tabla padre vacía todas las particiones mensuales y `stock_movements_default`; `.claude/rules/wms.md`) o deshabilitar el
trigger, que es justo lo que la regla del ledger prohíbe. `stock_movements` no tiene `warehouse_id` ni puede filtrarse por
empresa con `TRUNCATE`: **el borrado es de todas las empresas o de ninguna**.

| Tabla (`wms.`) | Columna que apunta | Cómo | Qué se pierde |
|---|---|---|---|
| `warehouses` | — | — | las bodegas, su principal y sus ids de zona, muelle, `GENERAL` y `HANDLING` |
| `locations` | `warehouse_id`, `parent_id` | FK `RESTRICT` | todo el árbol de ubicaciones (y sus códigos impresos en etiquetas) |
| `stock_movements` (+ particiones) | `from_location_id`, `to_location_id` | FK `RESTRICT`, inmutable | **todo el historial de movimientos (kárdex)** |
| `stock_balances` | `warehouse_id`, `location_id` | FK `RESTRICT` | todos los saldos (existencias) |
| `balance_change_queue` | `warehouse_id` | sin FK | la cola de recálculo pendiente |
| `reservations` | `warehouse_id`, `location_id` | FK `RESTRICT` | reservas de demanda y asignaciones de pedidos |
| `document_stock_states` | `warehouse_id`, `location_id` | sin FK | el estado del inventario básico por pedido, compra o venta POS |
| `serial_units` | `current_location_id` (no nulo) | FK `RESTRICT` | las unidades seriadas y dónde están |
| `handling_units` | `warehouse_id`, `current_location_id` | FK `RESTRICT` | placas (unidades logísticas) |
| `adjustments` / `adjustment_lines` | `warehouse_id` / `location_id` | FK `RESTRICT` (líneas en cascada del ajuste) | ajustes propuestos, aprobados y contabilizados |
| `tasks` / `task_lines` / `task_events` / `task_dependencies` | `warehouse_id` / `from_location_id`, `to_location_id`, `suggested_location_ids` (sin FK) | FK `RESTRICT`; líneas y dependencias en cascada, eventos `RESTRICT` | todas las tareas y su historia |
| `incidents` / `incident_events` / `incident_evidence` | `warehouse_id`, `location_id` | FK `RESTRICT` (eventos y evidencia en cascada) | novedades y su evidencia |
| `inbound_documents` / `inbound_document_lines` / `receipts` / `receipt_counts` | `warehouse_id` | FK `RESTRICT` (líneas en cascada; recepciones y conteos `RESTRICT`) | documentos de recepción, recepciones y conteos |
| `outbound_orders` / `outbound_order_lines` | `warehouse_id` | FK `RESTRICT` (líneas en cascada) | pedidos de salida |
| `outbound_rules` | `warehouse_id` | FK `RESTRICT` | reglas de liberación automática por fuente |
| `warehouse_shift_schedules` / `warehouse_shifts` | `warehouse_id` | FK `RESTRICT` (turnos en cascada) | horarios de turno por bodega |
| `operator_shifts` / `operator_shift_extensions` | `warehouse_id` | sin FK (extensiones en cascada) | turnos de operarios, abiertos y cerrados |
| `operator_availability` | `warehouse_id` (nulable) | FK `RESTRICT` | el estado actual de cada operario (sin fila = `OffShift`) |
| `operator_availability_events` | `warehouse_id` | sin FK | historial de disponibilidad (productividad) |
| `assignment_wakeups` | `warehouse_id` | sin FK | despertadores pendientes de la asignación automática |
| `balance_checks` | `warehouse_id`, `location_id` | sin FK | resultados de la conciliación de saldos |
| `import_previews` | `warehouse_id` | sin FK | vistas previas de saldos iniciales sin confirmar |
| `member_scopes` | `warehouse_id` | sin FK | nada en la práctica: nace vacía y nadie la lee (`MemberScope.cs:3-7`) |
| `operation_receipts` | — (respuestas guardadas) | sin FK | recibos de idempotencia; un reintento devolvería ids borrados |

Fuera de `wms`, sin FK y sin borrar: `notifications.push_deliveries.warehouse_id` y las entradas de campana con `warehouseId`
(un toque lleva a una bodega que ya no existe), y `audit.entries` (historia: no se toca). Siigo guarda un `WarehouseId` propio
de Siigo (`SiigoSettings.cs:63`), no de WMS.

Lo que **no** cuelga de bodegas y se conserva: `owners`, `lots`, `units_of_measure`, `uom_conversions`, `variant_profiles`,
`identifiers`, `settings` (incluido `receiving_enabled`), `task_assignment_modes`, `inbox_messages` e `inventory_event_stops`.

**Efecto en otros módulos** (datos de ellos que quedan sin contraparte en WMS):

- **Quotations y POS:** un pedido que el inventario básico tenía `Reserved` o `HandedToOutbound` pierde la reserva y el pedido de
  salida; el pedido sigue `Open` en Quotations. El próximo evento de ese documento lo encuentra sin estado y lo trata como uno que
  WMS nunca vio (`InventoryEventApplier.cs:55-67`, nace `None`).
- **Compras:** una orden con documento de recepción abierto se queda sin él. Con `receiving_enabled` encendido, el «Recibir» manual
  de Compras sigue bloqueado (`purchases.order.receive_by_wms`, `.claude/rules/wms.md`), así que esa orden no se puede recibir por
  ningún lado hasta apagar la recepción por WMS (`PUT /settings/receiving`; apagar con documentos `Open` es 422, pero después del
  borrado ya no queda ninguno). Ver D-4c.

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
`Warehouse.Create`. Las bodegas existentes no se renombran: se borran fuera del despliegue (§3.d, D-4).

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

- Renombrar códigos de bodegas existentes (sería un `UPDATE` en un `Up`). El owner eligió borrarlas (§3.d).
- Una migración que borre: el `Up` no borra datos (regla dura de `CLAUDE.md`). El borrado va por script manual (§3.d).
- Backfill automático de tenants con `wms` ya prendido (D-5 aprobada: lo cubre el perezoso; §3.d dice cómo acelerarlo).
- Escribir en `qep-frontend`: se crea su tarjeta (D-7).

### 3.d Borrado de las bodegas existentes (D-4, pendiente de D-4a a D-4d)

Pedido del owner (tarjeta, literal): «cambiar: **D-4** las bodegas existentes se puede borrar no hay clientes productivos.»

Borrar una bodega no es borrar una fila: arrastra todo lo de §2.5, y el ledger sólo se vacía con `TRUNCATE`, que no distingue
empresa. En la práctica es **vaciar los datos operativos de WMS de todas las empresas** y conservar su configuración (dueños,
unidades, perfiles de variante, lotes, ajustes del tenant).

**Alternativas.**

| | Mecanismo | A favor | En contra |
|---|---|---|---|
| (a) | Migración cuyo `Up` borra (`TRUNCATE` de §2.5) | corre sola en cada ambiente, en orden con el código | **prohibido por la regla dura** sin tu visto bueno sobre la lista exacta; corre en cada despliegue futuro a una base nueva o restaurada (en una base con datos reales, más adelante, borraría todo); no tiene `Down` útil; corre bajo el candado de arranque mientras los pods esperan |
| (b) | Script SQL versionado que tú corres a mano en cada ambiente, fuera del despliegue | decides cuándo y dónde; queda en el repo y en la tarjeta qué se corrió; no vuelve a correr solo; se prueba contra el esquema migrado | es un paso manual por ambiente; si alguien agrega una tabla nueva con FK a bodegas, el script la tiene que conocer (se protege solo, ver abajo) |
| (c) | No borrar y renombrar códigos (`UPDATE` en un `Up`) | conserva historia y saldos | lo descartaste al pedir borrar; rompe etiquetas impresas; las virtuales y `HANDLING` no tienen renombre por la API; también prohibido sin tu visto bueno |

**Recomiendo (b).** Es la única que respeta la regla dura sin excepción (no hay `Up` que borre) y la única que no se queda
armada para el futuro: una migración con `TRUNCATE` vaciaría también el WMS de una base restaurada o de un ambiente nuevo que
ya tenga datos reales.

**Cómo sería (b)** —se escribe sólo con D-4a a D-4d respondidas—:

1. Archivo `scripts/wms/vaciar-bodegas.sql` (nombre de trabajo), en este repo y en esta rama.
2. Primero cuenta y muestra las filas por tabla de §2.5 (lo que se va a perder), sin escribir nada.
3. Después, en **una** transacción, un solo `TRUNCATE` con la lista explícita de tablas de §2.5 (sin `CASCADE`). Si mañana
   aparece una tabla nueva con FK a una de la lista y no está en ella, PostgreSQL **rechaza** el `TRUNCATE` en vez de vaciarla
   por arrastre: el script falla y no borra nada. `TRUNCATE` sobre `stock_movements` vacía todas sus particiones; el trigger de
   inmutabilidad no se toca.
4. Lo corres tú, con un respaldo previo del esquema `wms` (`pg_dump -n wms`), con la API ya desplegada con este cambio y sin
   nadie usando WMS (`TRUNCATE` toma un candado exclusivo de las tablas: las rutas de WMS esperan mientras corre).
5. Orden por ambiente: local → (staging está postergado) → producción. En cada uno, comentas en la tarjeta el resultado de los
   conteos.

**Qué pasa después con los tenants que tienen `wms` prendido.** Quedan sin bodegas hasta que algo dispare la siembra:

- Solo: el aprovisionamiento perezoso (D-5 aprobada) crea `PRINCIPAL` / `Principal` con los códigos en español en el primer evento
  de inventario de ese tenant (un pedido, una compra o una venta POS).
- Al momento: apagar y volver a prender `wms` desde la consola de operador dispara el gancho nuevo de §3.a (la clave pasa a
  activa) y siembra la principal en ese instante. Es la vía recomendada para dejarlos listos sin esperar un evento.
- Mientras tanto, la consola muestra «sin bodegas» y una regla `Auto` sin bodega responde 422 (`wms.md:191`), igual que hoy en un
  tenant nuevo. Las reglas de salida se borraron con sus bodegas y hay que volver a guardarlas.

Con esto desaparece el riesgo de códigos mezclados (riesgo 4): después del script, toda bodega nace con los códigos de 3.b.

## 4. Riesgos

1. **El gancho no es atómico con la activación.** Si falla, el módulo queda prendido sin bodega hasta el primer evento de
   inventario o hasta que el usuario cree una. Se acepta igual que con los roles: log `Error` y reparación perezosa.
2. **Latencia de la consola.** Activar `wms` agrega una transacción corta a la respuesta del operador. Sin I/O externo.
3. **Concurrencia.** Activación y primer evento de inventario a la vez se serializan con `wms-principal:{tenantId}`; el segundo
   ve la principal del primero. Dos operadores a la vez ya se serializan en Tenancy (`BeginTenantChangeScopeAsync`).
4. **Códigos mezclados en un mismo tenant.** Sólo entre el despliegue y el script de §3.d: un tenant con bodegas viejas tendrá
   unas en inglés y otras en español. No rompe nada (la lógica va por rol o id). El script lo elimina.
5. **Despliegue con dos versiones.** Durante el rolling, un pod viejo crea bodegas en inglés y uno nuevo en español. Por eso el
   script de §3.d corre **después** de terminar el rolling, no durante.
6. **Frontend.** `isReceivingFixture` deja de esconder «Eliminar» en `RECEPCION`. El backend responde 422
   `wms.location.virtual_immutable` y no se pierde nada, pero el usuario ve un botón que falla. Necesita la tarjeta `[frontend]`
   (D-7) antes o junto con el despliegue.
7. **Pruebas con literales.** 64 apariciones en 21 archivos de `tests/` usan los códigos (la mayoría en `WarehouseTests.cs`,
   `LocationApiTests.cs`, `LocationLabelApiTests.cs`, `WmsLedgerSeeding.cs`). Las que verifican bodegas nuevas cambian a
   `LocationCodes.*`; `PickingLocationsMigrationTests` prueba la migración histórica y conserva `'HANDLING'`.
8. **El borrado de §3.d es irreversible y de todas las empresas.** `TRUNCATE` no deja filtrar por tenant y el ledger no admite
   `DELETE`; lo único que lo deshace es el respaldo previo (`pg_dump -n wms`). Si en producción hay un tenant con datos de WMS que
   alguien quiera conservar, el script no sirve tal cual (D-4a).
9. **Órdenes de compra atascadas.** Una orden con documento de recepción abierto queda sin él y, con `receiving_enabled`
   encendido, Compras no la deja recibir a mano (§2.5, D-4c).
10. **Pedidos con reserva.** Los pedidos `Reserved` o liberados a WMS pierden la reserva sin aviso al usuario; Quotations los
    sigue mostrando `Open` (§2.5).
11. **Etiquetas impresas.** Las etiquetas Code 128 ya pegadas con códigos viejos dejan de existir en la base: escanearlas no
    encuentra nada. Hay que reimprimir desde las bodegas nuevas.

## 5. Contrato y arquitectura

- **Contrato HTTP:** no cambia. Ninguna ruta, campo, permiso ni código de error nuevo. La respuesta de
  `POST …/modules/changes` es la misma; lo nuevo es un efecto en datos. Cambian **valores** que viajan en campos existentes
  (`WarehouseDto.Name` de la principal sembrada, `LocationDto.Code` de bodegas nuevas), y el frontend depende de dos de ellos
  (riesgo 6). El borrado de §3.d tampoco cambia el contrato: es un script de datos, sin ruta ni campo nuevo.
- **Arquitectura:** no hay `ProjectReference` nuevo (Wms.Application ya referencia Tenancy.Application, y Bootstrapper ya
  referencia a los dos), así que `test-feature.ps1` no avisará. Sí es un **acople nuevo en tiempo de ejecución Tenancy → Wms** por
  un gancho existente: **autorizado por el owner en D-6** (2026-12-04).
- **Migraciones:** este cambio no trae ninguna. El borrado no va en un `Up` (§3.d).

## 6. Decisiones del owner

Respuesta del owner en la tarjeta (2026-12-04): D-1, D-2, D-3, D-5, D-6 y D-7 **aprobadas** con la recomendación; D-4
**cambiada** («las bodegas existentes se puede borrar no hay clientes productivos»), con D-4a a D-4d pendientes.

**D-1 (APROBADA: a). Disparador.** (a) Al activar el módulo, con el perezoso como reparación; (b) mantener sólo el perezoso.
*Recomiendo (a):* es lo que pide la tarjeta («la primera vez que se le activa»), quita el 422 de la regla `Auto` en un tenant
nuevo y la consola deja de mostrar «sin bodegas» justo después de activar. Conservar el perezoso cubre el fallo del gancho sin
otra pieza.

**D-2 (APROBADA: a). Nombre y código de la bodega sembrada.** (a) nombre `Principal`, código `PRINCIPAL`; (b) dejar `Bodega principal`.
*Recomiendo (a)*, en los dos caminos, porque es el texto literal de la tarjeta; el código `PRINCIPAL` no cambia. Las principales
que ya existen ya no se conservan: se borran con §3.d (D-4), y la que se siembre después nace `Principal`.

**D-3 (APROBADA: tabla de 3.b con `EN-MANO`). Tabla de códigos en español** (3.b). Pendiente sobre todo `HANDLING`: `EN-MANO`, `MANIPULACION` o `CARRO`.
*Recomiendo la tabla de 3.b con `EN-MANO`:* describe lo que es (mercancía en la mano o el carro del operario), es corta y nadie
la escanea (`HANDLING` no sale en `GET …/locations/scannable`). `REC-01` y `GENERAL` no cambian porque ya sirven en español.

**D-4 (CAMBIADA por el owner: se borran las bodegas existentes). Bodegas existentes.** La propuesta original era no tocarlas; el
owner respondió «las bodegas existentes se puede borrar no hay clientes productivos». El detalle está en §2.5 (qué cuelga) y §3.d
(mecanismo). Antes de escribir o correr nada, necesito tu respuesta a:

- **D-4a. Alcance y lista exacta de lo que se pierde.** El borrado vacía, **en todas las empresas**, las tablas de `wms` de la
  tabla de §2.5 (bodegas, ubicaciones, kárdex completo, saldos, reservas, estado del inventario básico, seriales, placas,
  ajustes, tareas, novedades, recepciones, pedidos de salida, reglas de salida, horarios y turnos, disponibilidad e historial
  de operarios, conciliaciones, vistas previas de importación, recibos de idempotencia). Se conservan dueños, unidades, perfiles
  de variante, lotes y ajustes del tenant. No se puede hacer por empresa: el ledger sólo se vacía con `TRUNCATE`. ¿Apruebas esa
  lista tal cual, para todas las empresas?
- **D-4b. Mecanismo.** (a) migración con el `Up` que borra; (b) script SQL versionado que corres tú, a mano, en cada ambiente,
  después del despliegue y con respaldo `pg_dump -n wms`; (c) renombrar en vez de borrar. *Recomiendo (b)* (§3.d): no hay `Up`
  que borre y no se queda armado para bases futuras.
- **D-4c. Recepción por WMS de Compras.** Después del borrado, una orden de compra con documento de recepción abierto no se puede
  recibir mientras `receiving_enabled` siga encendido. (a) el script no toca `wms.settings` y, si hace falta, tú apagas la
  recepción desde la consola (`PUT /settings/receiving`); (b) el script también la apaga (es un `UPDATE` que pisa un valor
  guardado). *Recomiendo (a):* el script borra sólo lo de §2.5, y apagar es una acción de la consola que ya existe y queda
  auditada.
- **D-4d. Siembra después del borrado.** (a) esperar el perezoso (D-5): cada tenant recibe `Principal` en su primer evento de
  inventario; (b) además, apagar y volver a prender `wms` por consola en los tenants que lo tienen, para sembrar al instante con el
  gancho de §3.a. *Recomiendo (b)* para los tenants que vayas a usar en pruebas: quedan listos sin esperar un pedido; no requiere
  código adicional.

**D-5 (APROBADA: a). Tenants que ya tienen `wms` prendido.** (a) nada: el perezoso los cubre en el primer evento; (b) reparación al
arrancar que siembre la principal a los que no tengan ninguna bodega.
*Recomiendo (a):* (b) escribe datos de negocio en el arranque de todos los pods. Con el borrado de §3.d, ningún tenant conserva
bodega: el perezoso o el gancho (D-4d) siembran la principal nueva, con nombre `Principal` y los códigos de 3.b.

**D-6 (APROBADA: a, con el acople autorizado). Dónde vive el gancho, y autorización del acople.** (a) en el módulo WMS (`Modules.Wms.Application`), registrado por WMS;
(b) en Bootstrapper, como `TenantRolesModuleActivation`.
*Recomiendo (a):* WMS ya tiene permitida la referencia a Tenancy (`WmsLayerTests`), no hace falta ninguna nueva y la lógica de
bodegas queda en su módulo. Con cualquiera de las dos, **pido tu autorización** para el acople Tenancy → Wms en tiempo de
ejecución, aunque el script no lo marque.

**D-7 (APROBADA: a). Frontend (`isReceivingFixture` por código).** (a) tarjeta `[frontend]` para que reconozca también `RECEPCION` (sin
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

**Script de §3.d (sólo si D-4b es b):** una prueba de integración en `Modules.Wms.IntegrationTests` lee el archivo versionado y
lo corre contra el esquema migrado de Testcontainers con datos de dos tenants (bodega, movimientos, saldos, una tarea, un
documento de recepción, un turno). Verifica que todas las tablas de §2.5 quedan vacías, que dueños, lotes, perfiles y
`wms.settings` siguen, y que el primer evento de inventario después siembra `PRINCIPAL` con los códigos de 3.b. RED: el archivo no
existe. Si alguien agrega después una tabla con FK a bodegas y no la suma al script, esta prueba se pone en rojo (el `TRUNCATE`
sin `CASCADE` falla).
