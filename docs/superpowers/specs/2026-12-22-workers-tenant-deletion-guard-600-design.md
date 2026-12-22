# Tres workers preguntan por la eliminación de la empresa antes de actuar

Tarjeta 600: `Bug: tres workers actúan sobre empresas con la eliminación pedida` (https://trello.com/c/R02BLmdN).
Rama `fix/workers-tenant-deletion-600`, desde `develop` `36693b684`.

## 1. Qué y por qué

Tres procesos periódicos siguen enviando mensajes y cambiando filas de una empresa que ya tiene la eliminación pedida: el escalamiento
de avisos de tareas, la entrega de cumpleaños de RRHH y los barridos de sesiones de los agentes de IA.

Criterios de aceptación (copiados de la tarjeta):

1. **CA-1.** Con la eliminación pedida, ninguno de los tres envía ni cambia nada de esa empresa, con una prueba por cada uno.
2. **CA-2.** Sin eliminación pedida se comportan igual que hoy.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna (no cambia nada visible ni un contrato HTTP)

## 2. Diseño

Sin migraciones, rutas, permisos, códigos de error ni estados nuevos. Sin referencias nuevas entre proyectos ni cambios en
`tests/ArchitectureTests/`: `Modules.Notifications.Infrastructure` y `Modules.Ai.Application` ya referencian `Modules.Tenancy.Application`.

Término del glosario (`docs/glosario.md`): **Eliminación de empresa** (`TenantDeletion`). Ningún término nuevo.

### Diagnóstico confirmado

Los tres procesos reclaman o listan filas de todas las empresas y ninguno pregunta
`ITenantDeletionState.IsDeletionRequestedAsync(tenantId, cancellationToken)` antes de enviar o escribir:

| Proceso | Archivo |
| --- | --- |
| Escalamiento de avisos de tareas | `TaskNoticeEscalationProcessor` (Notifications.Infrastructure) |
| Entrega de cumpleaños | `HrBirthdayDeliveryProcessor` (Notifications.Infrastructure) |
| Sesiones inactivas y de módulo apagado | `AiSessionSweeper.SweepIdleAsync` y `SweepDisabledModuleAsync` (Ai.Application) |
| Delegaciones huérfanas | `AiSessionSweeper.SweepOrphanDelegationsAsync`, que ejecuta el SQL global de `src/Bootstrapper/AiDelegationSweep.cs` |

La tarjeta no nombra la última ruta. Se incluye porque el criterio dice «nada de esa empresa» y es parte del mismo barrido.

El puerto se registra `scoped` en `TenancyInfrastructureExtensions`, no tiene caché y responde `true` con cualquier fila de
`tenancy.tenant_deletions` (`Running`, `Failed` o `Completed`).

### Los dos procesadores de Notifications

`ITenantDeletionState` entra por el constructor. En `ProcessAsync`, la pregunta va **después** de comprobar que la fila sigue siendo de
esta pasada (`Status` y `ClaimedUntil`) y **antes** de `Attempts > MaxAttempts`. Con `true`, `return` sin guardar.

- Si fuera después de `Attempts`, la fila terminaría en `Failed` al cuarto reclamo, que es un cambio en la empresa.
- El reclamo sí mueve `attempts` y `claimed_until`. La regla del repo lo acepta: el trabajo reclamado se suelta sin efecto y vence su
  lease hasta que el purgador borre la fila. No se llama a `Release()` ni a `Defer()`: con `Release()` la fila se reclamaría otra vez en
  el mismo tick.
- Las filas saltadas no frenan a las demás empresas: quedan con lease de 2 minutos y las pasadas siguientes del tick toman otras.

### Los barridos de sesiones (Ai.Application)

`ITenantDeletionState` entra por el constructor de `AiSessionSweeper`. La pregunta va en cada barrido y no en `CloseAsync`, porque el de
inactividad necesita saber qué empresas saltó:

- **`SweepDisabledModuleAsync`** pregunta una vez por empresa, después de `modules.IsEnabledAsync` y antes de `ListLiveAsync`.
- **`SweepIdleAsync`** pregunta por candidata, justo antes de `CloseAsync`, y junta las empresas saltadas. `ListIdleAsync` recibe esas
  empresas y las excluye en el SQL, antes del `LIMIT`. Si la tanda vino llena y apareció una empresa nueva para excluir, se vuelve a
  listar. El ciclo termina porque cada vuelta exige una empresa más en la lista.

La exclusión cumple CA-2. `ListIdleAsync` trae las 100 sesiones más viejas de todas las empresas. Hoy cada sesión cerrada sale de la
lista. Con la guarda, las de una empresa en eliminación se quedan `Live` y siempre al principio: con 100 o más, y una eliminación en
`Failed`, ninguna otra empresa volvería a cerrar sus sesiones inactivas.

La pregunta se hace antes de abrir la transacción y tomar el candado de la conversación.

### Las delegaciones huérfanas (Bootstrapper)

El `SELECT` que elige las delegaciones en `AiDelegationSweep` suma, antes del `LIMIT`:

```sql
AND NOT EXISTS (SELECT 1 FROM tenancy.tenant_deletions t WHERE t.tenant_id = d.tenant_id)
```

Es la misma regla de `TenantDeletionStateReader`: cualquier fila, en cualquier estado. La señal `ReleaseRun` sale de las delegaciones
interrumpidas, así que tampoco se encola. Es una lectura nueva por nombre de una tabla de otro módulo, y queda escrita en el comentario
de la clase y en `.claude/rules/sql-entre-modulos.md`.

### Por qué ataca la causa

La causa es que estos procesos no preguntan por la solicitud antes de actuar. La pregunta se pone en cada uno, donde se decide el
efecto, con el puerto que ya usan los demás. Queda la carrera de milisegundos entre la pregunta y la escritura, ya aceptada en la regla
«La guarda de eliminación» (R1 del spec 2026-12-09).

### Alternativas descartadas

- **Camino corto: tapar sólo lo que nombra la tarjeta.** Deja las delegaciones huérfanas cambiando filas de la empresa.
- **Camino corto: guardar sin excluir en `ListIdleAsync`.** Puede dejar sin barrido a las demás empresas, contra CA-2.
- **Cerrar las filas con un motivo nuevo (`Skipped tenant_deleted`).** Es un cambio en la empresa y un código nuevo; el purgador las borra.
- **Filtrar en el `UPDATE` del reclamo de Notifications.** Agrega SQL entre módulos donde el puerto ya alcanza.
- **Preguntar en los `BackgroundService`.** El worker no conoce la empresa de cada fila, y quien llame al procesador directo no
  quedaría cubierto.
- **La guarda dentro de `CloseAsync`.** Cubre los dos barridos, pero su `false` no distingue «candado tomado» de «empresa en
  eliminación», y el de inactividad necesita ese dato.
- **Usar `ITenantDeletionState` en `AiDelegationSweep`.** Obliga a leer candidatas y actualizar después; hoy es una sola sentencia para
  que dos pods no se pisen.
- **Mirar el estado de la empresa o usar caché.** La regla del repo prohíbe las dos cosas.

### Fuera de alcance

`PushDeliveryProcessor` (Notifications.Infrastructure) tampoco pregunta por la eliminación. `PushRecipientGate` sólo mira la membresía,
el módulo y el permiso. No está en la tarjeta: quien cierra la rama lo registra en una tarjeta aparte.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| Soltar un trabajo reclamado sin efecto | `CopyOneAsync` en `src/Modules/Messaging/Modules.Messaging.Infrastructure/Media/MediaCopyProcessor.cs` |
| Guarda por candidata en un barrido | `CloseIfDueAsync` en `src/Modules/Support/Modules.Support.Application/AutoClose/SupportAutoCloser.cs` |
| Guarda una vez por empresa | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Expiration/QuotationExpirationProcessor.cs` |
| La guarda en el mismo módulo de IA | `ProcessAsync` en `src/Modules/Ai/Modules.Ai.Application/AiInboxProcessor.cs` |
| Arreglo como parámetro en SQL (`ANY`) | `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerDeletionStore.cs` |
| `NOT EXISTS` sobre `tenancy.tenant_deletions` | `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/Migrations/20261221232006_AddBasePriceListsForWholesaleTenants.cs` |

## 4. Reglas del repo que aplican

- `.claude/rules/tenancy-y-servicios.md`, «La guarda de eliminación»: se pregunta por la solicitud, sin caché, y no se escribe nada de la
  empresa; cada procesador lleva su prueba con la eliminación pedida por el agregado `TenantDeletion`.
- `.claude/rules/sql-entre-modulos.md`: toda lectura por nombre de una tabla de otro módulo se registra con la prueba que la amarra.
- `.claude/rules/ai-copiloto.md`: se lee antes de tocar el cierre de sesiones y las delegaciones.
- `.claude/rules/messaging.md`: `ReleaseRun` y las filas de `automation_inbox`.
- `.claude/rules/rrhh.md`: se carga por el tema; esta tarjeta no toca tablas ni documentos de RRHH.
- `.claude/rules/pruebas-y-entorno-local.md`: harness y contenedores de las pruebas de integración.
- `CLAUDE.md`: TDD con RED y GREEN literales, el implementador no corre el gate, y `docs/estado.md` sólo se toca en `develop`.

## 5. Archivos

Modificar en `src/`:

- `src/Modules/Notifications/Modules.Notifications.Infrastructure/TaskNotices/TaskNoticeEscalationProcessor.cs`: la guarda y el
  comentario de la clase.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/HrBirthdays/HrBirthdayDeliveryProcessor.cs`: la guarda y el comentario
  de la clase, que enumera las comprobaciones en orden.
- `src/Modules/Ai/Modules.Ai.Application/AiSessionSweeper.cs`: la guarda de los dos barridos y el ciclo del de inactividad.
- `src/Modules/Ai/Modules.Ai.Application/AgentSessionPorts.cs`: `ListIdleAsync` recibe las empresas excluidas.
- `src/Modules/Ai/Modules.Ai.Infrastructure/Persistence/AgentSessionRepository.cs`: la exclusión en el SQL.
- `src/Bootstrapper/AiDelegationSweep.cs`: el `NOT EXISTS` y el comentario «Acoplamiento por nombre».

Modificar en `tests/`:

- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/TaskNoticeEscalationTests.cs`: ya tiene su prueba roja; no cambia.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/HrBirthdayDeliveryTests.cs`: ya tiene su prueba roja; no cambia.
- `tests/Modules/Ai/Modules.Ai.IntegrationTests/AiSessionSweeperTenantDeletionTests.cs`: ya tiene tres pruebas rojas; se suma la de las
  otras empresas (paso 5).
- `tests/Modules/Ai/Modules.Ai.UnitTests/AgentBlockSessionProcessorTests.cs`: `World.Sweeper()` pasa un `FakeDeletions`.
- `tests/Modules/Ai/Modules.Ai.UnitTests/AgentSessionProcessorTests.cs`: el doble de `ListIdleAsync` recibe y respeta las excluidas.

Documentación:

- `.claude/rules/sql-entre-modulos.md`: `AiDelegationSweep` lee `tenancy.tenant_deletions (tenant_id)` por nombre; lo amarra
  `AiSessionSweeperTenantDeletionTests.AnOrphanDelegationOfATenantBeingDeletedIsNotInterrupted`.
- `.claude/rules/tenancy-y-servicios.md`: una frase en «La guarda de eliminación»: un barrido por lotes sin lease excluye a la empresa
  antes del `LIMIT`, o sus filas saltadas ocupan el lote y frenan a las demás.

## 6. Pasos

Un commit por paso, con el build en verde. Las pruebas van filtradas:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`.

1. **RED.** Las cinco pruebas rojas ya están en la rama (`b0a26d83d` y `bdfd93ac8`); no se escriben otras. Se corren y se guarda la salida
   literal, comprobando que fallan por la aserción:
   - `TaskNoticeEscalationTests.ATenantBeingDeletedGetsNoEscalationAndItsRowStaysPending`
   - `HrBirthdayDeliveryTests.ATenantBeingDeletedGetsNoGreetingsAndItsRowsStayPending`
   - `AiSessionSweeperTenantDeletionTests.AnIdleSessionOfATenantBeingDeletedIsNotClosed`
   - `AiSessionSweeperTenantDeletionTests.WithTheModuleOffTheSessionOfATenantBeingDeletedIsNotInterrupted`
   - `AiSessionSweeperTenantDeletionTests.AnOrphanDelegationOfATenantBeingDeletedIsNotInterrupted`
2. **Escalamiento de avisos (CA-1, CA-2).** La guarda en `TaskNoticeEscalationProcessor.ProcessAsync` pone en verde su prueba. Después, la
   clase `TaskNoticeEscalationTests` entera: `EscalatesByWhatsAppWithConnectionApprovedTemplateAndPhone`,
   `FallsBackToEmailWithoutConnection` y `AfterThreeClaimsTheRowFails` ya cubren a la empresa sin eliminación pedida.
3. **Cumpleaños (CA-1, CA-2).** La guarda en `HrBirthdayDeliveryProcessor.ProcessAsync` pone en verde su prueba. Después, la clase
   `HrBirthdayDeliveryTests` entera: `WhatsAppIsSentOnceWithTheDeliveryIdAsClientId`, `EmailIsSent` y `AttemptsExhaustedFails` ya cubren
   a la empresa sin eliminación pedida. No hacen falta pruebas nuevas en Notifications.
4. **Barridos de sesiones (CA-1, CA-2).** El puerto en `AiSessionSweeper` y la guarda en los dos barridos ponen en verde las dos pruebas de
   sesiones. `World.Sweeper()` pasa `new FakeDeletions()` para compilar. Cada prueba siembra también una empresa sin eliminación, cuya
   sesión sí cambia. Después, la clase `AgentBlockSessionProcessorTests` entera.
5. **Las demás empresas no se quedan sin barrido (CA-2).** Prueba nueva en `AiSessionSweeperTenantDeletionTests`:
   `ManyIdleSessionsOfATenantBeingDeletedDoNotHoldBackTheOthers`. Siembra `AiSessionSweeper.BatchSize` sesiones inactivas de la empresa en
   eliminación y una de la otra, inactiva pero más reciente. Tras **un** `SweepIdleAsync`, la otra está `Abandoned` y las primeras siguen
   `Live`. RED con el paso 4 hecho: la otra sigue `Live`. Cambio: las excluidas en `ListIdleAsync` (puerto, SQL y doble) y el ciclo de
   `SweepIdleAsync`.
6. **Delegaciones huérfanas (CA-1, CA-2).** El `NOT EXISTS` pone en verde `AnOrphanDelegationOfATenantBeingDeletedIsNotInterrupted`. En el
   mismo commit, el comentario de la clase y la entrada de `sql-entre-modulos.md`. Después,
   `BotDelegationPersistenceTests.TheOrphanSweepSignalsTheChatbotOfEachInterruptedDelegation` (Messaging): la señal `ReleaseRun` sigue
   saliendo sin eliminación pedida.
7. **Regla de Tenancy.** La frase en `tenancy-y-servicios.md`. Sin prueba: es documentación.
8. **Cierre.** Las clases enteras `TaskNoticeEscalationTests`, `HrBirthdayDeliveryTests`, `AiSessionSweeperTenantDeletionTests`,
   `AgentBlockSessionProcessorTests` y `AgentSessionProcessorTests`. Ni las suites completas ni el gate: ese lo corre quien cierra la rama.

## 7. Atajos prohibidos

- Poner la guarda después de `Attempts > MaxAttempts`, o subir `MaxAttempts` para que la prueba pase.
- Poner la guarda sólo en el worker y no en el procesador.
- Tapar sólo lo que nombra la tarjeta y dejar la ruta de las delegaciones huérfanas.
- Dejar el barrido de inactividad sin la exclusión del paso 5, o «resolverlo» subiendo `BatchSize`.
- Marcar la fila `Skipped` o `Failed`, o inventar un motivo o estado nuevo.
- Mirar el estado de la empresa (`ITenantDirectory`) o filtrar por `status` en `tenant_deletions`, en vez de preguntar por la solicitud.
- Guardar en caché la respuesta entre pasadas.
- Atrapar la excepción de la pregunta y seguir como si no hubiera eliminación pedida.
- Desactivar, borrar o debilitar una prueba, o pedir la eliminación con un `INSERT` en vez del agregado.
- Hacer opcional el parámetro nuevo del constructor para no tocar la prueba que construye el barrido a mano.

## 8. Lo que queda al criterio del implementador

- La redacción de los comentarios, en el idioma del archivo (inglés en Notifications, español en Ai y Bootstrapper).
- La forma del ciclo de `SweepIdleAsync` y el nombre del parámetro de `ListIdleAsync`, si mantiene la terminación y el lote de 100.
- Cómo sembrar las sesiones del paso 5 (un `INSERT` con `generate_series` o el ayudante en un ciclo).
- Si agrega un log al saltar una empresa. Si lo hace, sin una línea por fila en cada pasada.
- El orden de los pasos 2, 3, 4 y 6; el 5 va después del 4.
