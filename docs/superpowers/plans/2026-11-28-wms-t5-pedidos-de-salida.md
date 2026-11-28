# Plan — WMS T5: pedidos de salida, reglas de liberación y asignación

Spec aprobado: [`2026-11-28-wms-t5-pedidos-de-salida-design.md`](../specs/2026-11-28-wms-t5-pedidos-de-salida-design.md).
Tarjeta <https://trello.com/c/hHxFmVuE>. Rama `feature/wms-t5-outbound`.

El plan va en tres bloques, cada uno con un solo implementador y una revisión al final del bloque. Cada corte del spec (§10) conserva
su commit. Se hace TDD con pruebas filtradas por nombre, y el gate lo corre la sesión.

## Bloque 1: T5.0 y T5a

Los dos tocan el motor y el ledger, pero no el HTTP.

- **T5.0:** el envejecimiento de prioridad sin tope (D-5), en `TaskPriority` y en el SQL de `LockNextCandidateAsync`. Son cambios de
  arquitectura autorizados.
- **T5a:** el ledger escribe `stock_balances.reserved` (D-11), con `CarriesReservation` y `ReservationShifts`. Incluye la parte de la
  migración `AddOutboundTasks` que agrega `task_lines.reservation_id`.

## Bloque 2: T5b y T5c

Los dos tocan el pedido de salida y el consumidor.

- **T5b:**
  - `OutboundOrder` y la migración `AddOutboundOrders`, que incluye `outbound_rules`;
  - el permiso `wms.outbound.manage`, con su política y su entrada en la plantilla de supervisor (D-8);
  - la asignación a mano, FEFO y FIFO;
  - el HTTP de §7 sin las reglas;
  - `IWmsOrderReader` con su adaptador en Bootstrapper, y la regla `sql-entre-modulos`.
- **T5c:**
  - las reglas por fuente;
  - la liberación automática en el consumidor (D-4);
  - el estado `HandedToOutbound` en `DocumentStockMachine`;
  - la anulación por `order.cancelled` (D-15) y `sourceChanged` (D-9).

## Bloque 3: T5d

- `Replenish` de un paso (D-6).
- `task_dependencies`, el estado `Blocked` y el hook que desbloquea a los dependientes desde `TaskClosedNotifier`. La cancelación del
  pedido también pasa por el notificador.
- El resto de la migración `AddOutboundTasks`.

## Cierre

- El gate lo corre la sesión.
- `/code-review` medium y `/security-review`, porque la rama toca permisos, contrato, datos guardados y migraciones.
- Merge con `cerrar-rama`.
- Al final, la tarjeta `[frontend]` W3 con el contrato.
