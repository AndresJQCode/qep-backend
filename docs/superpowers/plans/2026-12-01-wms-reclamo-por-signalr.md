# Plan: WMS — el reclamo se mantiene vivo por la conexión al hub (R1)

Spec: [`2026-12-01-wms-reclamo-por-signalr-design.md`](../specs/2026-12-01-wms-reclamo-por-signalr-design.md), aprobado por el owner
(D-1, D-3, D-4 y D-5 tal como recomienda). Tarjeta: <https://trello.com/c/mzyMC4M6>. Rama `feature/wms-reclamo-signalr`.
**Sólo R1**: el endpoint `heartbeat` queda idéntico (más un log de uso); R2 (retirarlo) espera a D-3.

TDD en cada tarea: RED (build o prueba en rojo) antes de GREEN, con evidencia literal. Un commit por tarea en verde.

## Bloque 1 — dominio, barrido, observador, pausa y avisos (unitarias)

1. **Dominio `WarehouseTask.ExtendLeaseTo(at)`** (§4.3). Sólo `InProgress`; `lease = max(lease, at + LeaseDuration(tipo))`; sin
   `Version++`, sin evento, sin tocar `LastActivityAt`; vale con el lease vencido sin barrer; devuelve si cambió.
   Pruebas: `WarehouseTaskLeaseTests` (las seis de §7.1).
2. **Avisos en vivo** (§6.2). `WmsTaskNoticePlanner`: `LeaseExpired` al reclamante cuando el lease vence (`InProgress` → no
   `InProgress` con el hecho `LeaseExpired`); `Claimed` al reclamante anterior cuando otra persona reclama una tarea cuyo reclamo vencido
   conservaba. Sólo en vivo, sin campana. Pruebas: las cuatro de §7.1 en `WmsTaskNoticePlannerTests`; la prueba vieja
   `AnExpiredLeaseBackToAssignedNoticesTheWarehouseOnly` cambia de comportamiento por el spec.
3. **Repositorio** (§4.4). `LockRenewableAsync(now, margin, after, limit)` reemplaza a `LockExpiredAsync` (keyset por
   `(lease_expires_at, id)`, mismo filtro `KnownTaskValues`, `FOR UPDATE SKIP LOCKED`); `LockInProgressOfMemberSkipLockedAsync(tenant,
   member)` para el observador. Evidencia RED: el build (doble de `TaskWorld`).
4. **Barrido** (§4.2, §4.9). `TaskLeaseSweep` (pasada sin hosting, como `OperatorSignalSweep`): vivo (conectado y sin `Paused`/`OffShift`,
   sin fila = trabajando) → `ExtendLeaseTo(now)`; no vivo y vencido → `ExpireLease`; no vivo sin vencer → nada; falla de presencia → ni
   vence ni renueva ese tenant (`Warning`). `TaskLeaseSweeper.RunOnceAsync` recorre por keyset hasta un lote no lleno y sigue devolviendo
   cuántas venció. `RenewalMargin` = 5 min. Pruebas: las siete de §7.1 con dobles.
5. **Observador** `WmsClaimConnectionObserver` (§4.2.1, §4.10). Conectar y desconectar: tarea en curso con `SKIP LOCKED` → si el miembro
   no está `Paused`/`OffShift` → `ExtendLeaseTo(at)`. Registro junto a `WmsConnectionObserver`. Pruebas: las cinco de §7.1.
6. **Pausa y fin de turno** (§4.7). `ChangeMyAvailabilityHandler`: un cambio efectivo que deja `Paused`/`OffShift` extiende la tarea en
   curso desde `changedAt` (`task-member` → fila → `LockAsync` de la tarea). Pruebas en `MyAvailabilityHandlersTests`.
7. **Log de uso del latido** (§6.3) en el endpoint (`Information`, sólo ids). Arquitectura: `CompositionRootTests` resuelve el observador
   nuevo y el texto de `TaskLeaseSweeper` en `MultiReplicaInventory` dice que depende de la presencia compartida (D-4, aprobado).

## Bloque 2 — integración y reglas

8. **Integración** (`Modules.Wms.IntegrationTests`, filtrada por nombre): `AConnectedOperatorKeepsTheTaskPastTheLease`,
   `ClosingTheConnectionStartsTheLeaseFromThatMoment`, `ReconnectingBeforeTheLeaseKeepsTheTask`, `ReconnectingAfterTheSweepGets409Resumable`,
   `TheClaimantHearsLeaseExpiredOnAnotherConnection`, `PausingStartsTheLeaseEvenConnected`, `BackToAvailableBeforeTheLeaseKeepsTheTask`,
   más el keyset del repositorio y el `SKIP LOCKED` del observador. Las de latido y confirmación existentes (`TaskOperatorApiTests`) cubren
   `TheOldHeartbeatStillAnswers200` y `AConfirmationStillRenews`; se corren filtradas. Las clases que barren hoy siguen sin cambio.
9. **Reglas**: `.claude/rules/wms.md` (reclamo vivo por el hub, `ExtendLeaseTo` sin versión, pausa que extiende, cierre de turno del
   sistema, keyset del barrido) e `infra-valkey-sesiones.md` (segundo observador de Wms y requisito de presencia compartida).

## Fuera de este plan

R2; el gate (`test-feature.ps1`) y las clases completas los corre la sesión que cierra la rama; la tarjeta `[android]` recibe el contrato
al mergear.
