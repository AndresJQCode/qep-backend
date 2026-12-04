# Compras: confirmar automáticamente al enviar (proveedor externo)

Fecha: 2026-12-03. Estado: aprobado por el owner el 2026-12-03 («APROBADO», copiado a la tarjeta).

## Pedido del owner (copia literal, resumida de la conversación)

> «Tengo un proveedor propio externo. Creo la orden de compra, la envío, se marca como enviada, luego tengo que darle
> confirmar y luego otra vez recibida. ¿Ese confirmar es para qué, y se puede evitar por tenant mediante una
> configuración?» … «Un switch en la configuración, apagado por defecto: si está encendido, al enviar es como si también
> hubieran presionado confirmar.» … «Solo aplica a proveedores externos; las órdenes a proveedores internos ignoran la
> configuración.» … «Permiso nuevo» (`purchases.settings.manage`).

## Por qué existe «Confirmar» hoy

`PurchaseOrder.Confirm` registra la respuesta del proveedor: cantidad y costo unitario confirmados por línea
(`line.Confirm(...)`) y `ConfirmedWithChanges` (`PurchaseOrder.cs:285-311`). La cantidad confirmada es la que el WMS toma
como esperada al recibir (`WmsPurchaseOrderReader`: `ConfirmedQuantity ?? Quantity`). Con un proveedor externo la orden sale
por PDF o correo y alguien registra la respuesta a mano; con uno vinculado al mayorista la confirmación llega sola
(`ApplyConfirmation`, historial con `memberId = Guid.Empty`).

`AllowedActions()` es fija: `Sent` → `Confirm | Cancel`; `Confirmed` → `Receive | Cancel`. No hay ajuste por tenant que
salte el paso (verificado en el código el 2026-12-03).

## Objetivo

Que un tenant que no necesita registrar la respuesta de sus proveedores externos pase de «Enviar» a «Recibir» con un
solo paso intermedio menos.

## No objetivos

- No cambia el ciclo de las órdenes **vinculadas** al mayorista (confirma el mayorista).
- No salta «Recibir»: sigue siendo manual, o por el cierre de recepción del WMS.
- No migra roles existentes ni toca `purchases.order.manage`.
- No cambia órdenes ya enviadas o confirmadas cuando el ajuste se enciende o se apaga.

## Anti-metas

- Que una orden quede `Sent` y `Confirmed` en dos transacciones (la ventana intermedia dejaría el botón «Confirmar»
  visible un instante o una orden a medias si falla el segundo paso).
- Que el ajuste confirme una orden vinculada: inventaría una respuesta que el mayorista no dio.

## Enfoques considerados

1. **Permitir `Receive` desde `Sent`** (cambiar `AllowedActions`). Descartado: las líneas nunca pasan por `Confirm`, quedan sin
   `ConfirmedQuantity` y el historial pierde el paso; además cambia el contrato `allowedActions` para todos los tenants.
2. **Ajuste por tenant que ejecuta `Confirm` al enviar** (elegido por el owner). Conserva el historial completo
   (`Sent`, `Confirmed`) y no cambia el ciclo de quien no lo enciende.
3. **Mantener el ajuste en `wms.settings`.** Descartado: no es del WMS y Compras no referencia al WMS.

## Diseño

### Ajuste

Tabla `purchases.settings`, una fila por empresa (como `wms.settings`):

| Columna | Tipo | Nota |
|---|---|---|
| `tenant_id` | `uuid` PK | |
| `auto_confirm_on_send` | `boolean not null default false` | apagado por defecto |
| `version` | `bigint not null` | concurrencia, en el cuerpo (no `If-Match`) |
| `updated_at` | `timestamptz not null` | |

Sin fila: `autoConfirmOnSend = false` y `version = 0`. El primer `PUT` con `version = 0` crea la fila (versión 1); dos que
crean a la vez chocan en la PK y se traducen al mismo 412 que una versión vieja, nunca 500 (patrón `WmsUnitOfWork`).

### Contrato HTTP (propuesto)

- `GET /api/v1/tenants/{tenantId}/purchases/settings` → `200 { autoConfirmOnSend: bool, version: long }`. Permiso
  `purchases.order.read` (la pantalla de órdenes necesita saberlo para explicar por qué no hay botón «Confirmar»).
- `PUT /api/v1/tenants/{tenantId}/purchases/settings` con `{ autoConfirmOnSend: bool, version: long }` → `200` con el mismo
  cuerpo. Permiso `purchases.settings.manage`. Versión vieja → 412. Repetir el mismo valor → 200 sin subir la versión ni
  auditar.
- Aislamiento de tenant en doble capa (ruta + handler, `PurchasesAuthorization.EnsureAuthorized`): otro tenant → 403
  `authorization.denied`, nunca 404. Con el módulo `purchases` apagado, `ModuleEntitlementMask` quita el permiso y la API
  responde un 403 pelado, sin `tenancy.module_not_enabled` (así funciona hoy todo Compras; corregido el 2026-12-03 al leer
  `QepServiceCollectionExtensions`).

### Permiso nuevo

`purchases.settings.manage`, categoría «Compras», `RequiredModules: [purchases]`. Las dos mitades: constante en
`PurchasesPermissions` **y** política en `AddAuthorization` (sin la política `RequireAuthorization` responde 500, no 403).
Va solo al rol de fábrica `admin` (como los otros dos de Compras); un rol personalizado de un tenant no lo recibe y se le
asigna a mano. Sin migración de roles.

### Comportamiento de `Send`

En `TransitionPurchaseOrderHandler`, caso `Send` de una orden **no vinculada**, si el ajuste del tenant está encendido:

1. `order.Send(...)`.
2. `order.Confirm(lines, memberId, now)` con una confirmación por línea: `ConfirmedQuantity = Quantity` y
   `ConfirmedUnitCost = UnitCost`, así `ConfirmedWithChanges` queda en falso y no se dispara `ConfirmLinesMismatch`. Si alguna
   línea no trae cantidad o costo (no debería pasar en una orden externa), la orden queda `Sent` y se confirma a mano.
3. Un solo `SaveChanges`: auditoría `purchases.order.sent` (la acción del comando; sin acción `confirmed` aparte, porque el
   usuario pulsó un solo botón) y el historial de la orden con `Sent` y `Confirmed`, mismo miembro y misma hora.
4. El correo al proveedor sale igual que hoy, después de guardar.

Una orden vinculada ignora el ajuste: sigue por `SendToWholesaler` y queda `Sent`.

Lectura del ajuste: `IPurchasesSettingsRepository.FindAsync` en Compras (sin SQL entre módulos: la tabla es de Compras).
Con el ajuste encendido, enviar sube la versión de la orden en 2 (`Send` y `Confirm` tocan la versión); la respuesta trae la nueva.

### Frontend (tarjeta `[frontend]`)

Switch en la configuración de Compras, con el texto «Confirmar automáticamente las órdenes a proveedores externos al
enviarlas». El botón «Confirmar» no necesita lógica nueva: sale de `allowedActions` y la orden nunca queda en `Sent`.

## Migración

Solo crea `purchases.settings` (con `CHECK` sobre `version >= 1`). No borra ni reescribe datos: el `Up` no activa la regla
de datos del owner. `Down` puede quitar la tabla.

## Pruebas (TDD, RED antes que GREEN)

Unitarias de dominio/handler:
- encendido + orden externa: `Send` deja `Confirmed`, cantidades y costos iguales a los pedidos, `ConfirmedWithChanges` falso,
  historial `Sent` luego `Confirmed`.
- encendido + orden **vinculada**: `Send` la deja `Sent` (el caso que rompe quien «simplifica» el `if`).
- apagado (y sin fila): `Send` deja `Sent`, igual que hoy.
- encendido: un fallo al guardar no deja la orden en `Sent` ni en `Confirmed` (una sola transacción).

Integración (filtradas por nombre):
- `GET` sin fila → `autoConfirmOnSend = false`, `version = 0`; `PUT` con `version = 0` crea; `PUT` con versión vieja → 412;
  repetir el valor → 200 sin subir la versión; otro tenant → 403; sin `purchases.settings.manage` → 403.

Arquitectura:
- `CompositionRootTests`: `purchases.settings.manage` tiene definición, política, categoría «Compras», módulo `purchases`, va a
  `admin` y no a `advisor`, `billing` ni `cashier`.

## Pendiente del owner

- Aprobar este spec (cambia contrato y permiso).
- Confirmar que `GET` con `purchases.order.read` es lo que quiere (alternativa: exigir también el permiso nuevo).
- Hacer visible el permiso nuevo a los roles personalizados que lo necesiten (no se migra solo).
