# Pruebas de integración que fallan por tiempo (tarjeta 899)

**Pedido literal:** «toma la card qeu haypendiente». La tarjeta es <https://trello.com/c/ut4GuWKQ>.

## 1. Diagnóstico

Corrida completa del 2026-12-27/28 en el Mac sobre `c9311a45c`, contra una corrida aislada el 2026-12-28 sobre el mismo commit.

### Identity: defecto de la prueba, que la carga destapa

`OrphanUserCleanupWorker` corre cada 15 s (`PollInterval`, desde `e7ea2083`) y `WaitUntilAsync` se rinde a los 15 s (`PollTimeout`).
Si la baja cae justo después de un tick, el siguiente llega a los 15 s más lo que tarde: la prueba ya falló.

| Medida | Resultado |
| --- | --- |
| Aislada, pruebas que corren el tick a mano | 5,6 a 7,2 s |
| Aislada, pruebas que esperan al timer | 16,4 a 18,3 s (unos 10 s son sólo espera) |
| Suite completa, las que pasaron | unos 17 s: el arranque es más lento y el tick llega casi enseguida |
| Suite completa, las dos rojas | 32,5 y 32,9 s: un ciclo entero de más |

El worker hace lo suyo: 15 s es su cadencia a propósito. No se cambia. `SessionRevocationTests` tiene el mismo límite contra el
mismo intervalo y puede fallar igual.

`AnInviteCommittedWhileTheLockIsHeldKeepsTheUser` duerme 8 s porque «el worker corre cada 3 s». Con 15 s, puede mirar antes de que
el worker haya reclamado nada y pasar sin probar el candado.

### Wms: carga del equipo

Generar 5.000 ubicaciones, aislado: 2,1 y 2,9 s en dos corridas (4,2 veces menos que los 10,9 s de la suite, con cuatro hosts y
Postgres a la vez). Por fases, en milisegundos acumulados: plan 34-42, `AddLocation` 145-318, `INSERT` de ubicaciones 1.758-1.833, total
2.121-2.928. El recorrido cuadrático de `Warehouse.AddLocation` pesa 0,1 a 0,3 s: no es la causa y no se toca.

## 2. Diseño

1. `PollInterval` de `OrphanUserCleanupWorker` y `SessionRevocationWorker` pasa de `private` a `internal`. Es el único cambio en `src`.
2. En las dos clases de prueba, `PollTimeout` se deriva: `Worker.PollInterval * 3`. Si alguien cambia la cadencia, el límite la sigue.
3. En `OrphanUserCleanupTests`, las esperas pasan a `TickUntilAsync`. Una sola prueba sigue esperando al timer,
   `RemovingTheOnlyMembershipDeletesTheUserAndItsSessions`, y lo dice en un comentario: es la que prueba que el worker corre solo.
   En `SessionRevocationTests` igual, con `RemovingAMembershipRevokesTheMembersSessions` esperando al timer.
4. `AnInviteCommittedWhileTheLockIsHeldKeepsTheUser` cambia el sueño de 8 s por una señal: lanza un tick sin esperarlo y espera
   a que `pg_locks` muestre un candado `advisory` sin conceder. Ahí comprueba que nada se borró, confirma la invitación y espera el tick.
5. `GeneratingExactlyTheCapFinishesInTenSeconds` pasa a contar los comandos del `WmsDbContext` durante la petición (un
   `DbCommandInterceptor`, patrón de `OutboundTotalsApiTests`) y exige un máximo fijo y holgado, muy por debajo de uno por
   ubicación. Se renombra a `GeneratingExactlyTheCapDoesNotSendACommandPerLocation`. Queda un tope de reloj de 60 s como red.

   En la suite completa el reloj sólo mide el equipo.
6. Una prueba unitaria nueva en `WarehouseTests` agrega 5.000 ubicaciones con `Warehouse.AddLocation`, sin base ni host, y exige
   menos de 10 s.

**Por qué 10 s no es un requisito de la petición:** sale de §8 del spec 2026-12-06 (`wms-plano-bodega`), «lo que queda al criterio del
implementador», no de producto. Servía para dos cosas, y cada una queda cubierta sin el reloj de la petición entera:

- Saber si `Warehouse.AddLocation` resulta lento en memoria con 5.000 nodos, que es lo que ese §8 pregunta. Hoy tarda 0,1 a 0,3 s. Lo
  vigila el punto 6 con el mismo umbral de 10 s, aplicado sólo a ese código: unas 30 veces lo que tarda.
- Notar una ida a la base por ubicación, que es para lo que lo usó el visor (§7 de su spec). Lo cuenta el punto 5.

**Qué sigue con `WaitUntilAsync`** (punto 3), porque no espera el siguiente ciclo o porque lo necesita: las dos `TwoReplicas*`, que ya
corrieron sus ticks; las esperas de `AnInvite…`, con un reclamo en curso; la segunda de `RemovingAMembershipRevokes…`; y
`AFailedMessageDoesNotLeakTrackedChangesIntoTheNextOne`, que exige los dos mensajes en un mismo lote: con un tick a mano, el del
timer podría reclamar uno y el de la prueba el otro.

## 3. Evidencia que se exige

- **Identity, RED:** con `PollInterval` en 20 s temporal, las dos pruebas de la tarjeta fallan antes del cambio. Con el cambio pasan, y se
  restaura 15 s.
- **Candado, mutación:** sin el `pg_advisory_xact_lock` del worker, la prueba de la invitación falla. Se restaura.
- **Wms, `AddLocation`:** con una demora temporal en `AddLocation`, la unitaria falla. Se restaura.
- **Wms, mutación:** con `MaxBatchSize(1)` temporal en el `WmsDbContext` de la prueba, el conteo falla. Se restaura.

## 4. Fuera de alcance

- `WarehouseLayoutApiTests` y `RelocationProposalApiTests` también tienen un tope de 10 s. Pasaron en la suite completa con holgura.
- Sin contrato, migración ni cambio de arquitectura.
