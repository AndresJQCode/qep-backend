# El push respeta la eliminación de la empresa y una eliminación atascada no retrasa a las demás

Tarjeta 621, `Deuda:` de la 600 (https://trello.com/c/R02BLmdN, merge `c38c78c67`).
Rama `chore/push-delivery-deletion-guard-621`, desde `develop` `e5770a540`.

## 1. Qué y por qué

La tarjeta 600 puso la guarda de eliminación en tres workers y dejó cuatro pendientes: el push no la tiene, una prueba no comprueba la
señal que dice cubrir, hay citas de línea corridas y los reclamos de Notifications pueden gastar su lote en una empresa atascada.

Criterios de aceptación (copiados de la tarjeta):

1. **CA-1.** `PushDeliveryProcessor` no envía ni cambia nada de una empresa con la eliminación pedida, con prueba; sin eliminación se
   comporta igual.
2. **CA-2.** La prueba de delegaciones huérfanas afirma que no se encola `ReleaseRun` y cubre un lote lleno.
3. **CA-3.** Las citas de `MultiReplicaInventory.cs` apuntan a las líneas reales.
4. **CA-4.** Una empresa con eliminación atascada no retrasa los reclamos de otras (o queda escrito como riesgo aceptado).

Prototipo: no aplica
Necesidad: ninguna
Evidencia: ninguna

### Lo que se verificó en el código

| Afirmación de la tarjeta | Estado en `e5770a540` |
| --- | --- |
| El push no pregunta por la eliminación | Cierto. Ni el procesador ni `IPushRecipientGate` lo hacen. |
| La prueba de delegaciones nunca ve la señal | Cierto. `AiDelegationSweep` sólo encola si existe la conversación, y la prueba siembra un `conversation_id` inventado. |
| Los procesadores reclaman filas de la empresa cada 2 min | Cierto en `TaskNoticeEscalationProcessor` y `HrBirthdayDeliveryProcessor`. Al push le pasa lo mismo. |
| `AiSessionSweeper.cs:60-66` es hoy `CloseAsync` | Cierto: líneas 99 a 136. |
| `AiDelegationSweep.cs` va de la 26 a la 61 | Inexacto: el método va de la 30 a la 62 y la sentencia, de la 34 a la 60. |
| Citas corridas en ~144, 169, 171 y 310 | Cierto, y falta la 167: cita `PushDeliveryProcessor.cs:102-111` y el reclamo está en 106-120. En la 144 también está corrida `AiConversations.cs:194`: el reclamo de la cola está en la 286. |

## 2. Diseño

Sin contrato HTTP, migración, permiso, código de error, estado ni referencia entre proyectos nuevos.
`Modules.Notifications.Infrastructure` ya referencia `Modules.Tenancy.Application`. Término del glosario: **Eliminación de empresa**
(`TenantDeletion`). Ninguno nuevo.

### La guarda y la exclusión en los tres procesadores (Notifications.Infrastructure)

Los tres quedan con el mismo ciclo en `RunAsync`, el de `AiSessionSweeper.SweepIdleAsync`:

1. Una lista de empresas excluidas, vacía al empezar cada `RunAsync`. No se guarda entre pasadas.
2. `ClaimAsync` recibe esa lista, suma `AND tenant_id <> ALL({excluded})` en el `SELECT`, antes del `LIMIT`, y devuelve `id` y
   `tenant_id`.
3. Por cada fila, dentro del `try` que ya la aísla: si su empresa está excluida, se salta. Si no, se pregunta
   `ITenantDeletionState.IsDeletionRequestedAsync`. Con `true`, la empresa entra a la lista y la fila se suelta sin escribir nada. Con
   `false`, sigue `ProcessAsync`.
4. Si el reclamo vino lleno y apareció una empresa nueva para excluir, se reclama otra vez en la misma pasada. Si no, termina. El ciclo
   acaba porque cada vuelta exige una empresa más en la lista.
5. `RunAsync` devuelve cuántas filas trajo el **último** reclamo. Los tres llamadores lo comparan con `BatchSize` para saber si queda
   trabajo, y el último reclamo es el que lo dice.

Detalles por procesador:

- **`PushDeliveryProcessor`** es singleton: el puerto, que es `scoped`, se resuelve del `IServiceProvider` de la pasada, como
  `IPushRecipientGate`, y después de la salida por `Provider = off`. El constructor no cambia. La guarda queda antes de
  `Attempts > MaxAttempts`, de la compuerta, del envío y del borrado de dispositivos muertos.
- **`TaskNoticeEscalationProcessor` y `HrBirthdayDeliveryProcessor`** ya reciben el puerto. Su guarda pasa de `ProcessAsync` al ciclo de
  `RunAsync`, con su comentario; no se pregunta dos veces. Sigue antes de `Attempts > MaxAttempts`.

Consecuencias aceptadas:

- Una pasada reclama hasta 20 filas por cada empresa atascada antes de excluirla, y ese reclamo mueve `attempts` y `claimed_until`. Es
  lo que ya acepta «La guarda de eliminación»: el trabajo reclamado se suelta sin efecto y vence su lease.
- Las vueltas de una pasada comparten `now` y el fin del lease. Las filas soltadas no se vuelven a reclamar en ella, y
  `RenewOwnershipAsync` sigue protegiendo el envío.
- En cumpleaños, una fila que falló y soltó su lease (`Release()`) puede reintentarse en la vuelta siguiente. Ya pasa hoy entre las
  pasadas de un mismo tick, y `MaxAttempts` la acota.
- Sin eliminaciones pedidas hay un solo reclamo por pasada, con las mismas filas y el mismo orden. El push suma una lectura por fila.
- Queda la carrera de milisegundos entre la pregunta y la escritura, aceptada en la regla (R1 del spec 2026-12-09).

### Decisión del cuarto pendiente: excluir, con el puerto y no con `NOT EXISTS`

Se cierra el caso; no queda como riesgo aceptado. Hoy un tick procesa hasta 400 filas (20 pasadas de 20) y el lease dura 2 minutos: con
unas 800 filas vencidas de una empresa atascada, las demás podrían no recibir turno.

La tarjeta propone un `NOT EXISTS` sobre `tenancy.tenant_deletions`. El repo tiene dos formas de excluir, según dónde vive el código:

| Forma | Dónde se usa |
| --- | --- |
| `NOT EXISTS` sobre la tabla de Tenancy | `AiDelegationSweep`, en **Bootstrapper**, donde viven los adaptadores con SQL entre módulos |
| Lista de excluidas armada con el puerto | `AiSessionSweeper` y `ListIdleAsync`, **dentro de un módulo** |

Los procesadores están dentro de un módulo. En `src/Modules`, fuera de las migraciones, no se encontró SQL que lea tablas de otro módulo;
las lecturas equivalentes están en los candados de `BuildingBlocks.Infrastructure` y en Bootstrapper. Se usa la segunda forma, que cumple
el criterio sin un acoplamiento por nombre nuevo.

### La prueba de delegaciones (Ai.IntegrationTests)

Cada delegación se siembra con una conversación real de su empresa que no la apunta (`automation_delegation_id` nulo). Así sigue siendo
huérfana y la señal `ReleaseRun` sí puede salir. La empresa que se conserva es el control: su delegación termina `Interrupted` con
exactamente una fila `ReleaseRun`. Sin ese control, «0 filas» pasaría por cualquier motivo. El código de `AiDelegationSweep` no cambia;
sólo su comentario, que hoy dice que la prueba comprueba únicamente el estado.

### Las citas de `MultiReplicaInventory.cs`

Se corrigen las entradas 144, 167, 169, 171 y 310, con todas las citas de cada una. Va de último: los pasos anteriores mueven esas líneas.

### Alternativas descartadas

- **`NOT EXISTS` en el reclamo de Notifications.** Más corto y no reclama ninguna fila de la empresa, pero mete SQL de Tenancy dentro de
  otro módulo. El spec 600 §2 ya lo descartó.
- **Riesgo aceptado por escrito (camino corto).** El criterio lo admite, pero el patrón para cerrarlo ya existe.
- **Arreglar sólo los dos procesadores que nombra la tarjeta.** El push tiene el mismo reclamo y el criterio habla de cualquier empresa.
- **Sólo la guarda, sin exclusión, en el push (camino corto).** Cumple CA-1 y deja CA-4 a medias.
- **Listar las empresas con filas pendientes y preguntar por cada una antes de reclamar.** Agrega consultas a cada pasada aunque no haya
  ninguna eliminación.
- **Subir `BatchSize`, `MaxPassesPerTick` o el lease.** Corre el umbral, no quita la causa.
- **Marcar las filas `Skipped` o `Failed`.** Es un cambio en la empresa; el purgador las borra.
- **Una clase base o un ayudante común para los tres.** Ya tienen reclamos separados a propósito, con tabla, orden y ciclo de vida
  propios. Unificarlos es una capa nueva, fuera de esta deuda.
- **Quitar los números de línea del inventario.** Cambia el formato «archivo:línea — mecanismo» de todas sus entradas.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| Ciclo con empresas excluidas | `SweepIdleAsync` en `src/Modules/Ai/Modules.Ai.Application/AiSessionSweeper.cs` |
| Exclusión en el SQL antes del `LIMIT` | `ListIdleAsync` en `src/Modules/Ai/Modules.Ai.Infrastructure/Persistence/AgentSessionRepository.cs` |
| Guarda y su comentario | `src/Modules/Notifications/Modules.Notifications.Infrastructure/HrBirthdays/HrBirthdayDeliveryProcessor.cs` |
| Prueba de la guarda | `ATenantBeingDeletedGetsNoEscalationAndItsRowStaysPending` en `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/TaskNoticeEscalationTests.cs` |
| Prueba de lote lleno | `ManyIdleSessionsOfATenantBeingDeletedDoNotHoldBackTheOthers` en `tests/Modules/Ai/Modules.Ai.IntegrationTests/AiSessionSweeperTenantDeletionTests.cs` |
| Rig de push sin el worker de eliminación | `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/ConversationPushTests.cs` |
| Conversación sembrada por SQL | `tests/Modules/Automations/Modules.Automations.IntegrationTests/AutomationConversationsAdapterTests.cs` |
| Afirmar la señal `ReleaseRun` | `TheOrphanSweepSignalsTheChatbotOfEachInterruptedDelegation` en `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/BotDelegationPersistenceTests.cs` |

## 4. Reglas del repo que aplican

- `.claude/rules/tenancy-y-servicios.md`, «La guarda de eliminación»: se pregunta por la solicitud, sin caché; el trabajo reclamado se
  suelta sin efecto; la prueba pide la eliminación por el agregado.
- `.claude/rules/sql-entre-modulos.md`: dónde vive el SQL entre módulos, y la entrada de `AiDelegationSweep` que nombra su prueba.
- `.claude/rules/wms.md`: el push de tareas y de mensajes, `push_deliveries` y `Provider = off`.
- `.claude/rules/infra-valkey-sesiones.md`: el push pregunta «activo» y la escalada, «conectado». No se intercambian.
- `.claude/rules/messaging.md` y `.claude/rules/ai-copiloto.md`: `ReleaseRun`, `automation_inbox` y las delegaciones.
- `.claude/rules/pruebas-y-entorno-local.md`: van con Postgres porque prueban el SQL del reclamo.
- `CLAUDE.md`: TDD con RED y GREEN literales, el implementador no corre el gate, `docs/estado.md` sólo en `develop` y los commits
  terminan con la línea `Session:`.

## 5. Archivos

Modificar en `src/`:

- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Push/PushDeliveryProcessor.cs`: guarda, exclusión y comentario de clase.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/TaskNotices/TaskNoticeEscalationProcessor.cs`: la guarda pasa al ciclo,
  exclusión y comentarios.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/HrBirthdays/HrBirthdayDeliveryProcessor.cs`: lo mismo.
- `src/Bootstrapper/AiDelegationSweep.cs`: sólo el comentario, que ahora dice que la prueba cubre también la señal.

Modificar en `tests/`:

- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/PushDeliveryTests.cs`: dos pruebas; el rig quita el worker de
  eliminación y siembra filas de otra empresa.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/TaskNoticeEscalationTests.cs`: prueba de lote lleno.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/HrBirthdayDeliveryTests.cs`: prueba de lote lleno; `SeedAsync`
  acepta la empresa.
- `tests/Modules/Ai/Modules.Ai.IntegrationTests/AiSessionSweeperTenantDeletionTests.cs`: montaje con conversación, afirmación de la señal
  y lote lleno de delegaciones.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: sólo números de línea de cinco entradas.

Documentación:

- `.claude/rules/tenancy-y-servicios.md`: un reclamo por lotes con lease también excluye a la empresa antes del `LIMIT`. Dentro de un
  módulo, con el puerto y la lista; en Bootstrapper, con `NOT EXISTS`.
- `.claude/rules/sql-entre-modulos.md`: la entrada de `AiDelegationSweep` nombra las dos pruebas y dice que cubren la señal.

No se crea ningún archivo.

## 6. Pasos

Un commit por paso, con el build en verde. Pruebas filtradas:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Cada RED falla por la aserción, no por el montaje.

### Bloque 1: Notifications

1. **Guarda del push (CA-1).** Prueba: `PushDeliveryTests.ATenantBeingDeletedGetsNoPushAndItsDeliveryStaysPending`. Un miembro con
   dispositivo y un aviso; se pide la eliminación y se corren `MaxAttempts + 1` pasadas separadas por 10 minutos. Afirma que no se envió
   nada, que la fila sigue `Pending` sin `skip_reason` y que el dispositivo sigue registrado. RED: se envía un push. Cambio: la pregunta
   por fila en `RunAsync`, antes de `ProcessAsync`.
   Después, `PushDeliveryTests` y `ConversationPushTests` enteras: cubren que sin eliminación se comporta igual.
2. **Exclusión en el push (CA-4).** Prueba: `PushDeliveryTests.ManyDeliveriesOfATenantBeingDeletedDoNotHoldBackTheOthers`. Siembra
   `BatchSize` filas viejas de otra empresa con la eliminación pedida y un aviso más nuevo de la empresa del rig, con dispositivo. Tras
   **un** `RunAsync`, el aviso está `Sent`, hay un solo envío y las demás siguen `Pending`. RED: el aviso sigue `Pending`. Cambio: lista
   de excluidas, filtro en `ClaimAsync` y ciclo.
3. **Exclusión en el escalamiento (CA-4).** Prueba: `TaskNoticeEscalationTests.ManyRowsOfATenantBeingDeletedDoNotHoldBackTheOthers`.
   `BatchSize` filas de la empresa del rig, en eliminación, con `due_at` más viejo, y una de otra empresa. Tras un `RunAsync(T0)`, la otra
   está `Whatsapp`, hay un solo envío y las primeras siguen `Pending`. RED: la otra sigue `Pending`. Cambio: el mismo ciclo, con la
   guarda movida desde `ProcessAsync`. Después, la clase entera, con `ATenantBeingDeletedGetsNoEscalationAndItsRowStaysPending` y
   `AFullBatchIsFollowedByAnotherPassInTheSameTick`.
4. **Exclusión en cumpleaños (CA-4).** Prueba: `HrBirthdayDeliveryTests.ManyRowsOfATenantBeingDeletedDoNotHoldBackTheOthers`, igual a la
   anterior. El orden es por `created_at`, que `SeedDeliveryAsync` calcula como `expiresAt - 10 h`: la fila de la otra empresa lleva un
   `expiresAt` posterior. La otra queda `Sent`. RED: sigue `Pending`. Después, la clase entera, con
   `ATenantBeingDeletedGetsNoGreetingsAndItsRowsStayPending`.

### Bloque 2: IA, reglas y citas

5. **La señal de las delegaciones (CA-2).** `AnOrphanDelegationOfATenantBeingDeletedIsNotInterrupted` siembra una conversación por
   delegación. Afirma, en la empresa que se conserva, `Interrupted` y una fila `ReleaseRun` de esa conversación en
   `messaging.automation_inbox`; en la que se elimina, `Live` y 0 filas.
   El código ya cumple, así que la prueba nace verde. El RED se demuestra quitando a mano el `NOT EXISTS` de `tenant_deletions` en
   `AiDelegationSweep`, y para comprobar que la señal se vigila, se corre también con la aserción de 0 filas antes que la de estado. Se
   guarda la salida, se restaura y `git diff` confirma que el SQL quedó igual. En el commit va el comentario de la clase.
6. **Lote lleno de delegaciones (CA-2).** Prueba: `ManyOrphanDelegationsOfATenantBeingDeletedDoNotHoldBackTheOthers`.
   `AiSessionSweeper.BatchSize` delegaciones de la empresa en eliminación, con `started_at` más viejo y su conversación, y una de la otra.
   Tras **un** `SweepOrphanDelegationsAsync`, la otra está `Interrupted` con su señal, las primeras siguen `Live` y su empresa tiene 0
   filas en `automation_inbox`. RED: la misma mutación del paso 5.
7. **Reglas.** Las dos frases de la sección 5. Sin prueba: se verifica releyendo que las clases y pruebas nombradas existan (`git grep`).
8. **Citas (CA-3).** Con el código ya final, se corrigen las cinco entradas. Sin prueba automática, porque `MultiReplicaInventoryTests` no
   comprueba números de línea. Se imprime cada rango citado y se confirma que contiene el mecanismo que dice la entrada:

   | Entrada | Qué debe mostrar la cita |
   | --- | --- |
   | 144 | `AutomationInbox.cs`: `FOR UPDATE SKIP LOCKED`. `AiConversations.cs`: `ClaimAsync(…, BotKind.Agent, …)`. `AiSessionSweeper.cs`: `CloseAsync`, con el candado y `FindLiveForUpdateAsync`. `AiDelegationSweep.cs`: la sentencia entera |
   | 167, 169 y 171 | El `UPDATE` del reclamo de cada procesador, de `SET claimed_until` a `RETURNING` |
   | 310 | `AiInboxWorker.cs`: las horas del próximo barrido. `AiSessionSweeper.cs`: el mismo rango que la 144 |

   Después, `MultiReplicaInventoryTests` entera y `git diff` del archivo: sólo cambian números.
9. **Cierre.** Las clases enteras `PushDeliveryTests`, `ConversationPushTests`, `TaskNoticeEscalationTests`, `HrBirthdayDeliveryTests`,
   `AiSessionSweeperTenantDeletionTests` y `MultiReplicaInventoryTests`. El gate lo corre quien cierra la rama.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1 |
| CA-2 | 5 y 6 |
| CA-3 | 8 |
| CA-4 | 2, 3 y 4 |

## 7. Atajos prohibidos

- Dejar la prueba de delegaciones afirmando sólo `status`, o afirmar 0 filas sin el control de la empresa que sí encola.
- Dar por buenas las pruebas de los pasos 5 y 6 sin haberlas visto en rojo con la mutación, o commitear la mutación.
- Copiar a las citas los números de la tarjeta o de este spec sin verificarlos contra el código final.
- Dar el cuarto pendiente por riesgo aceptado, o dejar el push por fuera de la exclusión.
- Leer `tenancy.tenant_deletions` con SQL desde Notifications.
- Poner la guarda del push después de `Attempts > MaxAttempts`, o sólo en `NotificationsDeliveryWorker`.
- Guardar la lista de excluidas entre pasadas, o recordar las respuestas `false`.
- Atrapar la excepción de la pregunta y enviar igual. Si falla, la fila se registra y espera su lease, como cualquier otra.
- Marcar filas `Skipped` o `Failed`, llamar a `Release()` o `Defer()`, o inventar un motivo nuevo para la empresa en eliminación.
- Simular `ITenantDeletionState` en estas pruebas, o pedir la eliminación con un `INSERT` en vez de `TenantDeletionTestSupport`.
- Correr varias pasadas en las pruebas de lote lleno: esconden el retraso que deben detectar.

## 8. Lo que queda al criterio del implementador

- El tipo que devuelve `ClaimAsync` (un `record` privado por procesador) y los nombres internos.
- La redacción de los comentarios, en el idioma de cada archivo: inglés en Notifications, español en Ai y Bootstrapper.
- Cómo sembrar los lotes: un ciclo con el ayudante o un `INSERT` con `generate_series`.
- Si el montaje de la conversación queda en la clase de pruebas o en `AiApiHarness`. Debe cumplir `CK_conversations_identity`: `wa_id` o
  `user_id`.
- El rango exacto de cada cita, si contiene el mecanismo.
- El orden de los pasos 3 y 4, y el de 5 y 6. El 8 va siempre después de los demás cambios de código.

## Para registrar (no frenan)

- **El gate mostrará `Requiere autorización del owner: cambió una prueba de arquitectura`** por `MultiReplicaInventory.cs`.
  `scripts/TestSelection.psm1` avisa por cualquier archivo cambiado en `tests/ArchitectureTests/` (salvo `packages.lock.json`), sin mirar
  el contenido. Aquí sólo cambian números de línea: ninguna clasificación ni regla se afloja. Según `CLAUDE.md` («Specs, planes y
  contratos no piden aprobación») no frena el merge; se nombra en el comentario de cierre con este motivo.
- **Desviación de la tarjeta:** el cuarto pendiente se cierra con la lista de excluidas y no con el `NOT EXISTS` que proponía. El motivo
  está en la sección 2.
- **Quedan citas corridas en entradas que esta tarjeta no nombra.** Al revisar el inventario aparecieron, entre otras, la 136
  (`ShopifyRepositories.cs:199-202`), la 376 (`MessagingInfrastructureExtensions.cs:147`), la 381
  (`NotificationsInfrastructureExtensions.cs:71`) y la 391 (`SupportInfrastructureExtensions.cs:48`). CA-3 se lee con el alcance de su pendiente, que enumera las entradas. Quien cierra la rama
  registra el resto en una tarjeta de deuda.
