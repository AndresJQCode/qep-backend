# Deuda del aviso del cronómetro (tarjeta 590) — diseño

Repo: `qep-backend` · Rama: `chore/timer-debt-590` · Base: `develop` `453ba8b05` ·
Tarjeta: 590 - [backend] Deuda: worker del aviso del cronómetro, comentarios en inglés, ayudantes de prueba repetidos

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta, tal como llegó en el encargo):**

> Título: 590 - [backend] Deuda: worker del aviso del cronómetro, comentarios en inglés, ayudantes de prueba repetidos
> Deuda. Viene de https://trello.com/c/XGqkBI2u (tarjeta 571, ya mergeada en develop, merge 453ba8b05). Necesidad: https://trello.com/c/Xz3nDjlk. Prototipo: ninguno (sin pantalla). Términos: ninguno nuevo.
> Pendientes:
> 1. Posible grupo de datos en el job: `tenantId` viaja siempre junto a `candidate`, y `now` junto a `cutoff` (`cutoff = now - 8h`), en `RunTenantAsync`, `NotifyAsync` y `TryMarkAsync(tenantId, timerId, cutoff, now, …)`. Arreglo: agregar `TenantId` a `RunningLongTimer` y que `TryMarkAsync` calcule el corte con `StoryTimer.RunningLongCutoff(now)`. Archivos: src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsTimerRunningLongWorker.cs, .../Persistence/TimerRunningLongStore.cs.
> 2. Posible código duplicado: el esqueleto de `ProjectsTimerRunningLongWorker` (PeriodicTimer, IClock de un scope, try/catch por tenant y por candidato, tres LoggerMessage) repite el de `SupportUnassignedAlertWorker`, igual que cada worker del repo. Extraer una base común sería una capa nueva en BuildingBlocks: DECISIÓN DE ARQUITECTURA DEL OWNER (se recomienda evaluarla con los 40 y pico workers de una vez, no con éste).
> 3. Posible código duplicado en pruebas: `RemoveTenantDeletionWorker` y `RequestTenantDeletionAsync` de `ProjectsApiHarness` (tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs) copian los de `SupportApiHarness` (también hay en Notifications, Geography, Shopify y Messaging); podrían vivir una vez en tests/Shared.
> 4. Comentarios nuevos en inglés junto a vecinos en español (tono de los vecinos): `ProjectsDbContext.cs` (propiedad `Outbox`), `ProjectsOutboxMessage.cs`, `TimerRunningLongStore.cs`, `ProjectsTimerRunningLongWorker.cs`.
> 5. Dos pruebas de integración repetidas, cada una con su Postgres: `TimerRunningLongWorkerTests.ATimerOfSevenHoursFiftyNineMinutesDoesNotAlert` repite `TimerRunningLongStoreTests.TheMarkRefusesATimerOfSevenHoursFiftyNineMinutes`, y `ASecondPassDoesNotRepeatTheAlert` repite `TheMarkWinsOnceAndThenRefuses` (cuesta tiempo de gate). Cada par cubre una capa distinta (store y worker): verifica si de verdad se puede quitar una sin perder cobertura.
> 6. El job no consulta `ITenantModules` (los handlers sí): si un tenant apaga Proyectos con un cronómetro corriendo, el dueño igual recibe el aviso. DECISIÓN DE PRODUCTO DEL OWNER.
> Criterios de aceptación:
> - `TryMarkAsync` y el worker reciben un único tipo con tenant, cronómetro y hora, sin cambio de comportamiento: `TimerRunningLongStoreTests` y `TimerRunningLongWorkerTests` siguen en verde.
> - Los ayudantes de tenant en borrado del arnés de Projects son los compartidos de tests/Shared (o queda escrito que no se comparten y por qué).
> - Los comentarios nuevos de esos cuatro archivos están en español.
> - Queda decidido (por el owner) si el job respeta `ITenantModules`; si sí, hay prueba de que un tenant sin Proyectos no recibe el aviso.
> Decisiones pendientes del owner: si el aviso debe respetar que el tenant tenga el módulo Proyectos prendido; y si se extrae una base común de workers periódicos.

**Criterios de aceptación** (copiados de la tarjeta):

1. `TryMarkAsync` y el worker reciben un único tipo con tenant, cronómetro y hora, sin cambio de comportamiento:
   `TimerRunningLongStoreTests` y `TimerRunningLongWorkerTests` siguen en verde.
2. Los ayudantes de tenant en borrado del arnés de Projects son los compartidos de tests/Shared (o queda escrito que no se
   comparten y por qué).
3. Los comentarios nuevos de esos cuatro archivos están en español.
4. Queda decidido (por el owner) si el job respeta `ITenantModules`; si sí, hay prueba de que un tenant sin Proyectos no
   recibe el aviso.

Prototipo: ninguno
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: ninguna

**Por qué:** la tarjeta 571 dejó el aviso funcionando, pero con tres deudas que crecen si nadie las paga: un par de datos que
viaja siempre junto por cuatro firmas, ayudantes de prueba copiados en ocho módulos y comentarios en inglés en un módulo que
escribe en español. Las pendientes 2 y 6 no son deuda técnica sino decisiones del owner, y este spec las deja planteadas con
su recomendación.

**Lo que no cambia (verificado en el código):** ninguna ruta HTTP, ningún permiso ni política, ningún contrato del evento
`projects.timer.running-long.v1` (el `TimerPayload` de `TimerRunningLongEventPublisher` sigue con los mismos ocho campos y
nombres), ninguna tabla ni columna. **No hace falta migración**, así que no hay `Up` que revisar. Todos los tipos que se tocan
(`TimerRunningLongStore`, `RunningLongTimer`, `ProjectsTimerRunningLongWorker`, `TimerRunningLongEventPublisher`) son
`internal` de `Modules.Projects.Infrastructure`, visibles sólo para `Modules.Projects.UnitTests` y
`Modules.Projects.IntegrationTests` (`InternalsVisibleTo` del `.csproj`).

## 2. Diseño

### 2.1 Pendiente 1: un solo tipo con tenant y cronómetro, una sola hora

**Lo que dice el código hoy.** `RunOnceAsync(now)` calcula `cutoff = StoryTimer.RunningLongCutoff(now)` y desde ahí los dos
viajan juntos: `RunTenantAsync(tenantId, now, cutoff)` → `NotifyAsync(tenantId, candidate, now, cutoff)` →
`TryMarkAsync(tenantId, candidate.TimerId, cutoff, now)`, y `TimerRunningLongEventPublisher.Add(candidate, tenantId, now)`.
`RunningLongTimer` (el registro que devuelve `ListCandidatesAsync`) no trae el tenant aunque la consulta lo filtra.

**Diseño.** Todo en `Modules.Projects.Infrastructure`, sin capas nuevas:

- `RunningLongTimer` (en `Persistence/TimerRunningLongStore.cs`) gana `Guid TenantId` como **primer** campo, como los
  candidatos de otros workers (`UnreferencedFileCandidate`, `PendingOffer`). `ListCandidatesAsync` lo llena con
  `timer.TenantId`. Éste es el «único tipo con tenant y cronómetro» del criterio 1.
- Los tres métodos de `TimerRunningLongStore` reciben **la hora del tick (`now`)** y no el corte: `ListTenantIdsAsync(now, …)`,
  `ListCandidatesAsync(tenantId, now, take, …)` y `TryMarkAsync(RunningLongTimer timer, DateTimeOffset now, …)`. Cada uno
  calcula el corte con `StoryTimer.RunningLongCutoff(now)`, la regla del dominio que ya existe: el umbral de 8 horas sigue
  viviendo en `StoryTimer` y el store sólo la aplica en su `WHERE`. `TryMarkAsync` usa `timer.TenantId` y `timer.TimerId`.
- El worker deja de manejar `cutoff`: `RunOnceAsync(now)` → `RunTenantAsync(tenantId, now)` → `NotifyAsync(candidate, now)`.
  `RunTenantAsync` conserva el `tenantId` suelto porque la guarda de eliminación y la lista de candidatos se piden **antes** de
  tener un candidato.
- `TimerRunningLongEventPublisher.Add(RunningLongTimer timer, DateTimeOffset now)` toma el tenant de `timer.TenantId`.
- La normalización `now.ToUniversalTime()` se queda donde está (al inicio de `RunOnceAsync` y en cada parámetro del SQL).

**Cómo leo el criterio 1.** «Un único tipo con tenant, cronómetro y hora»: el tipo es `RunningLongTimer` (tenant y
cronómetro, con su `StartedAt`) y la hora es **un solo** `now`, sin el `cutoff` que la acompañaba. Meter `now` dentro de
`RunningLongTimer` mezclaría el dato leído de la base con el instante del tick; por eso no se hace (ver alternativas).

**Contrato y arquitectura:** no cambia ninguno. Son firmas `internal` del mismo assembly; no se agrega referencia entre
módulos ni se toca `tests/ArchitectureTests/` por diseño. Sí se actualiza **un texto** en
`tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` (la evidencia «`TimerRunningLongStore.cs:42
(TryMarkAsync)`», cuya línea se mueve). `test-feature.ps1` va a avisar «Requiere autorización del owner: cambió una prueba de
arquitectura»: según `CLAUDE.md` («Specs, planes y contratos no piden aprobación») eso **no bloquea**; se registra en el
comentario de cierre con el motivo (sólo cambia el número de línea citado, no la clasificación `Idempotent`).

**Alternativas descartadas:**

- *Camino corto: agregar `TenantId` al registro y dejar `cutoff` como parámetro de `TryMarkAsync` (o una sobrecarga vieja «por
  compatibilidad»).* Deja el par `now`/`cutoff` vivo y dos firmas para lo mismo; la tarjeta pide justo quitarlo.
- *Un tipo nuevo `RunningLongPass(Now)` con `Cutoff` calculado.* Una clase para envolver un solo valor, cuando la función del
  dominio ya existe; agrega un concepto sin quitar ninguno.
- *Meter `now` en `RunningLongTimer`.* El registro es lo que se leyó de la base; el instante es del tick y es el mismo para
  todos los candidatos. Mezclarlos obliga a construir un registro por tick.
- *Que sólo `TryMarkAsync` derive el corte y las listas sigan recibiendo `cutoff`.* `RunTenantAsync` seguiría cargando
  `now` y `cutoff` juntos (uno para la lista, otro para la marca): el grupo de datos no desaparece.

### 2.2 Pendiente 3: los ayudantes de la eliminación de empresas, una vez en `tests/Shared`

**Lo que dice el código hoy.** Las dos funciones viven copiadas casi al carácter en `ProjectsApiHarness.cs:384-405`,
`SupportApiHarness.cs:389-410`, `InAppTestSupport.cs:30-50` (Notifications), `GeographyApiHarness.cs:87` (sólo la de pedir la
eliminación) y, en línea dentro de la clase de prueba, en `ShopifyTenantDeletionIntakeTests.cs`,
`TenantDeletionIntakeTests.cs` (Messaging), `AutomationsTenantDeletionIntakeTests.cs`, `WmsTenantDataPurgerTests.cs`,
`InventoryEventsConsumerTests.cs` (Wms) y tres pruebas de Quotations. Cada arnés tiene **su propio** `QepApiFactory`, así que la
firma `RequestTenantDeletionAsync(QepApiFactory, …)` no se puede compartir tal cual.

**Diseño.** Un archivo nuevo `tests/Shared/TenantDeletionTestSupport.cs`, `namespace Qep.Testing`, `internal static class
TenantDeletionTestSupport`, enlazado a todos los `*.IntegrationTests` desde `tests/Directory.Build.props` con una línea más en
el `ItemGroup` que ya enlaza `StubPermissions.cs`, `TenantDataPurgerRows.cs` y compañía (archivo enlazado, no proyecto: así lo
pide el comentario de ese `ItemGroup`). Los 36 proyectos `*.IntegrationTests` referencian `src/Api/Api.csproj` (verificado), así
que todos ven `ITenantDeletionRepository`, `TenantDeletion` e `ITenancyUnitOfWork`. Dos métodos:

- `RemoveTenantDeletionWorker(IServiceCollection services)`: quita el `IHostedService` cuyo tipo se llama
  `TenantDeletionWorker` y **falla si no quita exactamente uno**, como ya hacen Shopify y Messaging (`Assert.Single`). El worker
  se registra sin condición (`TenancyInfrastructureExtensions.cs:42`), así que en Projects no cambia nada, y si alguien lo
  renombra la prueba lo dice en vez de seguir corriendo con el worker prendido.
- `RequestTenantDeletionAsync(IServiceProvider services, Guid tenantId)`: pide la eliminación por el agregado `TenantDeletion` y
  la unidad de trabajo de Tenancy del host, con el mismo slug y nombre que hoy (`"empresa-eliminada"`, `"Empresa eliminada"`).
  Recibe `factory.Services` y no la fábrica, porque cada módulo tiene su `QepApiFactory`.

`ProjectsApiHarness` **borra** sus dos copias y `TimerRunningLongWorkerTests` llama a las compartidas. El criterio 2 se cumple
para Projects.

**Alcance: sólo Projects en esta tarjeta.** Migrar las otras once copias toca las pruebas de integración de Support,
Notifications, Geography, Shopify, Messaging, Automations, Wms y Quotations: el gate correría clases de ocho módulos ajenos a la
tarjeta, y `.claude/rules/pruebas-y-entorno-local.md` pide no mezclar migraciones de pruebas existentes con otro cambio. Se
propone una tarjeta aparte, `[backend] Deuda: usar TenantDeletionTestSupport en los demás módulos`, que además decida si
`RequestTenantDeletionAsync` necesita slug y nombre como parámetros (Quotations y Wms usan otros) o un `completed` (Messaging).
Ojo para esa tarjeta: Support llama `RemoveTenantDeletionWorker` dentro de su propio `OpenAsync`, y una segunda llamada
fallaría con la nueva comprobación.

**Alternativas descartadas:**

- *Camino corto: dejar la copia en `ProjectsApiHarness` y que delegue en la compartida.* Dos nombres para lo mismo; la
  duplicación sólo cambia de forma.
- *Un proyecto de pruebas compartido con `ProjectReference`.* El repo eligió archivos enlazados a propósito
  (`tests/Directory.Build.props`: «un archivo enlazado y no un proyecto, para no sumar referencias entre proyectos de pruebas»).
- *Parámetro `WebApplicationFactory<Program>`.* Sirve igual, pero `IServiceProvider` no ata el ayudante al tipo `Program` y es
  lo único que el método usa.
- *Migrar los ocho módulos aquí.* Ver «Alcance».

### 2.3 Pendiente 4: comentarios en español

Se traducen al español, con el tono de los vecinos (español colombiano, tuteando cuando le hablan al lector), **los
comentarios** (`//`, `///`) que dejó la tarjeta 571 en estos archivos de Projects, donde los vecinos escriben en español:

- Los cuatro de la tarjeta: `Persistence/ProjectsDbContext.cs` (comentario de la propiedad `Outbox`),
  `Persistence/ProjectsOutboxMessage.cs`, `Persistence/TimerRunningLongStore.cs` y `ProjectsTimerRunningLongWorker.cs`.
- **Uno más que la tarjeta no nombra:** `TimerRunningLongEventPublisher.cs`, del mismo commit de la 571 y con vecinos en
  español.
- **Las dos clases de prueba** `TimerRunningLongStoreTests.cs` y `TimerRunningLongWorkerTests.cs`: este spec las modifica de
  todas formas (pendientes 1, 3 y 5), sus vecinas en `Modules.Projects.IntegrationTests` escriben en español, y `CLAUDE.md` pide
  corregir el texto cuando se toca el archivo.

**No se traducen:** los mensajes de `[LoggerMessage]` (no son comentarios, y los de los workers vecinos, como
`SupportUnassignedAlertWorker`, están en inglés), los identificadores, el nombre del evento ni las claves del payload. Tampoco
los comentarios en inglés de Notifications (`ProjectTimerEvents.cs`, `ProjectsInAppConsumer.cs`): ahí los vecinos escriben en
inglés.

**Alternativa descartada:** *traducir sólo los cuatro archivos literales.* Dejaría el publicador y las pruebas que este mismo
cambio edita con el defecto que la tarjeta quiere quitar.

### 2.4 Pendiente 5: las pruebas repetidas — no se quita ninguna capa, se juntan las dos del worker

**Lo que cubre cada una (leído en el código):**

| Prueba | Qué ejercita |
| ------ | ------------ |
| `TimerRunningLongStoreTests.TheMarkRefusesATimerOfSevenHoursFiftyNineMinutes` | La guarda `started_at <= corte` del `UPDATE` de `TryMarkAsync`. Después de la pendiente 1 el corte se calcula **dentro** de `TryMarkAsync`: esta prueba pasa a ser la única que lo protege. |
| `TimerRunningLongStoreTests.TheMarkWinsOnceAndThenRefuses` | La guarda `running_long_notified_at IS NULL` del `UPDATE`: la red contra dos réplicas. Ninguna prueba del worker llega a una marca que pierda. |
| `TimerRunningLongWorkerTests.ATimerOfSevenHoursFiftyNineMinutesDoesNotAlert` | La composición por el worker: a las 7 h 59 min nada se publica ni se marca, y a las 8 h sí. |
| `TimerRunningLongWorkerTests.ASecondPassDoesNotRepeatTheAlert` | La composición por el worker: la segunda pasada no vuelve a publicar. No llega a `TryMarkAsync`: la detiene el filtro de candidatos. |

**Conclusión.** Ningún par es duplicado: las del store prueban la guarda del `UPDATE` (que en el flujo normal nunca se ejercita
desde el worker, porque los candidatos ya vienen filtrados) y las del worker prueban que el job, de punta a punta, avisa desde
las 8 horas y una sola vez (el criterio de la 571). Quitar una de las dos capas pierde cobertura. Lo que sí se puede ahorrar sin
perder nada es **un host**: las dos pruebas del worker se funden en una sola, `ATimerAlertsFromEightHoursOnwardAndOnlyOnce`, que
conserva todas las afirmaciones de las dos (7 h 59 min → 0, sin evento y sin marca; 8 h → 1; 9 h → 0; un solo evento, con su
`timerId`). Las dos del store se quedan como están, salvo la firma nueva.

**Alternativas descartadas:**

- *Camino corto: borrar las dos del worker.* El aviso «desde 8 horas y una vez» deja de probarse por el job; si el worker
  dejara de pasar `now` o leyera mal los candidatos, sólo lo vería una prueba que no lo llama.
- *Borrar las dos del store.* Después de la pendiente 1 son las únicas que prueban el corte calculado dentro de `TryMarkAsync` y
  la red entre réplicas.
- *Fundir también con `ATimerOfEightHoursAlertsItsOwnerAndKeepsRunning`.* Ahorraría otro host, pero esa prueba afirma el
  payload completo y que el cronómetro sigue corriendo: con todo junto, el nombre ya no diría qué falla.

### 2.5 Pendiente 2: base común de workers periódicos — no se hace aquí

En `src/` hay 81 clases que heredan de `BackgroundService` y 50 archivos con `PeriodicTimer`; ninguna base común existe hoy.
Extraerla es una capa nueva en `BuildingBlocks` (cambio de arquitectura) y tiene sentido evaluarla con todos los workers, no con
uno. Este spec no la toca: ningún paso depende de ella.

### 2.6 Decisiones abiertas

**D-1 (producto): ¿el aviso respeta que el tenant tenga Proyectos prendido?**

- *Recomendación: sí.* En `RunTenantAsync`, en el mismo scope y **después** de la guarda de eliminación, se lee
  `ITenantModules.FindAsync(tenantId)`; si el conjunto existe y `!IsEnabled(TenantModuleKeys.Projects)`, ese tenant se salta en
  ese tick (devuelve 0) **sin marcar** sus cronómetros.
- *Por qué:* los handlers de Proyectos rechazan con `403 tenancy.module_not_enabled` todo lo del módulo apagado
  (`ProjectsAuthorization.EnsureAnyAsync` → `TenantModuleGuard.EnsureEnabledAsync`), incluido detener el cronómetro
  (`ProjectTimers`). Un aviso que dice «tu cronómetro lleva 8 horas» cuando la persona no puede abrir el tablero ni detenerlo es
  un aviso sin salida. Hay precedente de workers que se callan con el módulo apagado: `ServiceContractsReminderProcessor.cs:78-83`
  («El módulo puede apagarse con servicios ya creados: sin él no se genera ni se avisa nada») y `AiInboxWorker` (vía
  `AiModuleStatus`).
- *`null` (tenant sin fila, sólo pasa con el stub de desarrollo):* no bloquea, igual que `TenantModuleGuard` y los handlers de
  Proyectos. (`ServiceContractsReminderProcessor` hace lo contrario; aquí manda ser coherente con los handlers del mismo
  módulo.) Sin caché propia: `TenantModules` ya guarda por scope, y el tick es cada 5 minutos.
- *Qué pasa al prenderlo de nuevo:* como no se marcó nada, un cronómetro que siga corriendo con 8 horas o más avisa en el
  siguiente tick. La prueba lo afirma.
- *Costo:* una lectura de `tenancy.tenant_modules` por tenant con candidatos y por tick (sólo los que tienen cronómetros de 8
  horas sin aviso), unas 6 líneas en el worker y una prueba de integración con su host. No agrega referencia entre módulos:
  `Modules.Projects.Infrastructure` ya ve `Modules.Tenancy.Application` (usa `ITenantDeletionState`) a través de
  `Modules.Projects.Application`.
- *Alternativa:* no hacer nada (comportamiento de hoy): el dueño recibe el aviso aunque no pueda actuar. Otra, marcar sin
  publicar: se descarta porque escribe en un tenant con el módulo apagado y, al prenderlo, la persona nunca se enteraría.

**D-2 (arquitectura): ¿se extrae una base común de workers periódicos?**

- *Recomendación: no en esta tarjeta; abrir una tarjeta aparte* («[backend] Evaluar una base común para los workers
  periódicos») que inventaríe los 50 workers con `PeriodicTimer`, mida qué parte del esqueleto es igual de verdad (IClock de un
  scope, try/catch por tenant y por elemento, guarda de eliminación, mensajes de log) y proponga la base con dos o tres
  workers migrados como prueba.
- *Por qué:* es una capa nueva en `BuildingBlocks`; diseñarla mirando un solo worker la deja a la medida de éste. Hecha aquí,
  sumaría un cambio de arquitectura a una tarjeta de deuda chica.
- *Costo de esperar:* el worker sigue con su esqueleto propio, como los otros 80. Costo de la tarjeta aparte: alto (decenas de
  archivos y sus pruebas), por eso pide decisión con el inventario delante.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| ----- | ---------------------------------- |
| Candidato de un worker que trae su `TenantId` | `src/Modules/Storage/Modules.Storage.Infrastructure/UnreferencedFiles/UnreferencedFileCandidates.cs` (`UnreferencedFileCandidate`, línea 9) |
| El corte calculado desde la regla del dominio | `src/Modules/Projects/Modules.Projects.Domain/StoryTimer.cs` (`RunningLongCutoff`) — se llama, no se copia |
| Ayudante compartido enlazado a todos los `*.IntegrationTests` | `tests/Shared/StubPermissions.cs` y `tests/Shared/TenantDataPurgerRows.cs` (`namespace Qep.Testing`, `internal static class`), enlazados en `tests/Directory.Build.props` |
| Quitar el `TenantDeletionWorker` exigiendo que esté | `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyTenantDeletionIntakeTests.cs` (líneas 106-115, `Assert.Single`) |
| Pedir la eliminación por el agregado | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs:398-404` (se mueve tal cual) |
| (D-1) Worker que se salta un tenant con el módulo apagado | `src/Modules/ServiceContracts/Modules.ServiceContracts.Infrastructure/Reminders/ServiceContractsReminderProcessor.cs:78-83`, con la semántica de `null` de `src/Modules/Tenancy/Modules.Tenancy.Application/TenantModuleGuard.cs:16-29` |
| (D-1) Prueba con un tenant sembrado sin un módulo | `ProjectsApiHarness.OpenAsync(modules: …)` y `SeedTenantAsync(…, modules: …)` (inserta sólo las claves que faltan, así que sirve también para prenderlo después) |
| Comentarios en español en el mismo módulo | `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsWorkerOptions.cs` y `ProjectsInfrastructureExtensions.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **TDD obligatorio** (RED antes que GREEN, con evidencia literal); **No inventar** (nada de valores
  de relleno en `RunningLongTimer`); **La autoridad es el código**; **Commits** con `Session:`; comprobar la rama antes de
  commitear; **el `Up` de una migración nunca borra datos** (aquí no hay migración: dilo en el cierre igual).
- `CLAUDE.md` § Reglas duras, «Specs, planes y contratos no piden aprobación»: el aviso del gate por
  `MultiReplicaInventory.cs` no bloquea, pero se registra; D-1 sí espera al owner (decisión de producto) y D-2 es de
  arquitectura.
- `CLAUDE.md` § Cómo se escriben los mensajes: comentarios en español colombiano, tuteando; no se traduce lo que es contrato.
- `CLAUDE.md` § Convenciones del backend, «Aislamiento de tenant»: todo método del store sigue filtrando por tenant salvo
  `ListTenantIdsAsync`, que sólo devuelve ids (lo dice su comentario).
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`/`Out-File` ni
  scripts (mojibake en las tildes, justo lo que esta tarjeta agrega); el subagente trabaja con rutas absolutas del worktree;
  `dotnet build … | tail` devuelve el código de `tail`; `dotnet format --verify-no-changes` no sirve como gate.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador corre build, unitarias e integración **filtrada por sus
  pruebas**, nunca el gate; un implementador por bloque.
- `.claude/rules/pruebas-y-entorno-local.md`:
  - «La lógica nueva se prueba con pruebas unitarias…; un host con Postgres, sólo para lo que de verdad toca la base»: el
    worker lee y escribe la base y el outbox, así que su prueba nueva (D-1) es de integración, como sus vecinas; la regla
    también pide no mezclar la migración de pruebas existentes con otro cambio (por eso la pendiente 3 sólo migra Projects).
  - «Las pruebas de integración comparten host por clase…, y no todas pueden»: las del worker siguen con host propio (cuentan
    eventos del outbox sin tenant y corren el worker a mano).
  - «Los hosts del pool arrancan sin workers…»: Projects no usa el pool; no cambia.
  - «En esta máquina las pruebas de integración necesitan `$env:Seed__Enabled = "false"`» y la nota de `DOCKER_HOST` según el
    motor, para las corridas filtradas.
- `.claude/rules/tenancy-y-servicios.md`, «La guarda de eliminación»: la guarda de `ITenantDeletionState` se queda **primero** y
  sin caché; la consulta de módulos de D-1 va después. (La regla carga por rutas de Tenancy, pero describe a todo worker que
  escribe filas de una empresa.)
- `.claude/rules/sql-entre-modulos.md`: no aplica: el `UPDATE` de `TryMarkAsync` es sobre la tabla propia
  (`projects.project_story_timers`) y el outbox se escribe por la proyección de EF que ya existe; no se agrega SQL contra tablas
  de otro módulo.
- `/Users/andresjaramillo/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.37.0/docs/atajos.md`: la regla del camino largo y
  la sección «Pruebas» (sin tautologías, sin dobles fuera de los bordes).

## 5. Archivos

Todas las rutas son relativas al worktree
`/Users/andresjaramillo/datos/repositories/qep/qep-backend-worktrees/timer-debt-590`.

**Bloques A y B (sin decisión del owner):**

| Archivo | Cambio |
| ------- | ------ |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/TimerRunningLongStore.cs` | Modificar: `RunningLongTimer` con `TenantId`; los tres métodos reciben `now` y derivan el corte con `StoryTimer.RunningLongCutoff`; `TryMarkAsync(RunningLongTimer, now)`; comentarios en español. |
| `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsTimerRunningLongWorker.cs` | Modificar: sin `cutoff`; `RunTenantAsync(tenantId, now)`, `NotifyAsync(candidate, now)`; comentarios en español (no los `LoggerMessage`). |
| `src/Modules/Projects/Modules.Projects.Infrastructure/TimerRunningLongEventPublisher.cs` | Modificar: `Add(RunningLongTimer, now)` con el tenant del registro; comentarios en español. |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` | Modificar: sólo el comentario de la propiedad `Outbox`, en español. |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsOutboxMessage.cs` | Modificar: sólo el comentario de cabecera, en español. |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/TimerRunningLongStoreTests.cs` | Modificar: llamadas con la firma nueva (el `RunningLongTimer` sale de datos reales del cronómetro sembrado); comentarios en español. |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/TimerRunningLongWorkerTests.cs` | Modificar: fundir las dos pruebas repetidas en `ATimerAlertsFromEightHoursOnwardAndOnlyOnce`; usar `TenantDeletionTestSupport`; comentarios en español. |
| `tests/Shared/TenantDeletionTestSupport.cs` | Crear: `RemoveTenantDeletionWorker(IServiceCollection)` (falla si no quita exactamente uno) y `RequestTenantDeletionAsync(IServiceProvider, Guid)`. |
| `tests/Directory.Build.props` | Modificar: enlazar `Shared/TenantDeletionTestSupport.cs` en el `ItemGroup` de los `*.IntegrationTests`, con su comentario de una línea. |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs` | Modificar: borrar `RemoveTenantDeletionWorker` y `RequestTenantDeletionAsync` (y los `using` que queden sin uso). |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Modificar: sólo el número de línea de `TimerRunningLongStore.cs:NN (TryMarkAsync)` en la evidencia de `ProjectsTimerRunningLongWorker`. |

**Bloque C (sólo si el owner aprueba D-1):**

| Archivo | Cambio |
| ------- | ------ |
| `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsTimerRunningLongWorker.cs` | Modificar: saltar el tenant con Proyectos apagado, después de la guarda de eliminación; comentario del motivo y línea en el `<summary>`. |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/TimerRunningLongWorkerTests.cs` | Modificar: prueba nueva `ATenantWithProjectsOffGetsNoAlertUntilItIsTurnedOn`. |

Ningún archivo de `src/Api`, `src/Bootstrapper`, migraciones, `docs/estado.md` (lo actualiza la sesión que mergea, en
`develop`) ni de `qep-frontend`.

## 6. Pasos

Los comandos filtrados van con `$env:Seed__Enabled = "false"` y, según el motor, el `DOCKER_HOST` de
`.claude/rules/pruebas-y-entorno-local.md`. Ningún paso corre `.\scripts\test-feature.ps1`.

### Bloque A — el tipo único y las pruebas del worker (pendientes 1, 5 y 4)

**Paso A1 — `RunningLongTimer` con tenant y una sola hora (criterio 1).**

- *Prueba primero (RED):* en `TimerRunningLongStoreTests`, el ayudante `MarkAsync` pasa a llamar
  `TryMarkAsync(RunningLongTimer timer, DateTimeOffset now, …)` con un `RunningLongTimer` armado con los datos reales del
  cronómetro sembrado (tenant, id, proyecto, historia, número, miembro, inicio), y las llamadas a `ListCandidatesAsync` y
  `ListTenantIdsAsync` pasan `now` en vez de `StoryTimer.RunningLongCutoff(now)`. En `CandidatesAreScopedToTheTenantAndOldestFirst`
  se agrega `Assert.All(candidates, candidate => Assert.Equal(Tenant, candidate.TenantId))`: afirma que el candidato trae el
  tenant que se leyó. RED = el build de `Modules.Projects.IntegrationTests` falla con los `CS****` de las firmas viejas (copiar la
  salida literal).
- *Cambio (GREEN):* `TimerRunningLongStore` (registro con `TenantId`, los tres métodos con `now` y el corte derivado),
  `TimerRunningLongEventPublisher.Add(timer, now)` y el worker sin `cutoff` (§ 2.1).
- *Verde:* `dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter
  "FullyQualifiedName~TimerRunningLongStoreTests|FullyQualifiedName~TimerRunningLongWorkerTests"` — todas en verde, sin tocar
  ninguna afirmación de comportamiento.
- *Commit:* `refactor(projects): running-long timer carries its tenant and the store derives the cutoff`.

**Paso A2 — fundir las dos pruebas repetidas del worker (pendiente 5).**

- *Prueba primero:* `ATimerAlertsFromEightHoursOnwardAndOnlyOnce` en `TimerRunningLongWorkerTests`: un cronómetro de Walter
  iniciado en `T0`; `RunAsync(T0 + 7 h 59 min)` = 0, sin eventos y sin marca; `RunAsync(T0 + 8 h)` = 1;
  `RunAsync(T0 + 9 h)` = 0; un solo evento, con el `timerId` y el `memberId` del cronómetro. Se escribe **antes** de borrar las
  dos viejas y se corre: como el comportamiento ya existe, pasa en verde de una (es una consolidación, no lógica nueva). Para
  demostrar que protege, se rompe a propósito y **en local, sin commitear**, la condición `running_long_notified_at IS NULL` de
  `ListCandidatesAsync` y la guarda de `TryMarkAsync`, se ve el RED (la tercera pasada da 1) con su salida literal, y se
  restaura.
- *Cambio:* borrar `ATimerOfSevenHoursFiftyNineMinutesDoesNotAlert` y `ASecondPassDoesNotRepeatTheAlert`. Las dos del store
  no se tocan (§ 2.4).
- *Verde:* el mismo filtro de A1.
- *Commit:* `test(projects): fold the two repeated running-long worker tests into one`.

**Paso A3 — comentarios en español (criterio 3) y evidencia del inventario.**

- *Sin prueba nueva:* no cambia comportamiento. La señal es el build de `src/Api/Api.csproj` y de
  `Modules.Projects.IntegrationTests`, y `git diff --cached` sin mojibake en las tildes.
- *Cambio:* traducir los comentarios de los siete archivos de § 2.3 con la herramienta de edición; actualizar el número de
  línea de `TryMarkAsync` en `MultiReplicaInventory.cs` (sólo el texto de la evidencia).
- *Verde:* `dotnet build src/Api/Api.csproj` y `dotnet test tests/ArchitectureTests/ArchitectureTests --filter
  "FullyQualifiedName~MultiReplicaInventoryTests"`.
- *Commit:* `docs(projects): running-long timer comments in Spanish, like their neighbours`.

### Bloque B — los ayudantes compartidos (pendiente 3)

**Paso B1 — `TenantDeletionTestSupport` en `tests/Shared` (criterio 2).**

- *Prueba primero (RED):* en `TimerRunningLongWorkerTests`, `OpenHostAsync` pasa a
  `OpenAsync(configureServices: TenantDeletionTestSupport.RemoveTenantDeletionWorker)` y `ATenantBeingDeletedGetsNoAlert` a
  `TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Tenant)`. RED = el build falla con `CS0103` (el tipo
  no existe); salida literal.
- *Cambio (GREEN):* crear `tests/Shared/TenantDeletionTestSupport.cs` (§ 2.2), enlazarlo en `tests/Directory.Build.props` y
  borrar las dos copias de `ProjectsApiHarness`.
- *Verde:* `dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter
  "FullyQualifiedName~TimerRunningLongWorkerTests"` (incluye `ATenantBeingDeletedGetsNoAlert`, que prueba los dos ayudantes:
  sin el worker quitado o sin la eliminación pedida, esa prueba cambia de resultado). Como el archivo entra a los 36 proyectos
  `*.IntegrationTests`, además **un** `dotnet build Backend.slnx` (sólo compilar, sin pruebas) para ver que ningún proyecto choca
  con el nombre nuevo.
- *Commit:* `test(shared): one copy of the tenant-deletion helpers, used by Projects`.

### Bloque C — sólo si el owner aprueba D-1 (pendiente 6)

**Paso C1 — el aviso respeta el módulo Proyectos (criterio 4).**

- *Prueba primero (RED):* `ATenantWithProjectsOffGetsNoAlertUntilItIsTurnedOn` en `TimerRunningLongWorkerTests`: host abierto
  con `OpenAsync(modules: TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Projects), configureServices: …)`; se
  siembra `OtherTenantId` con todos los módulos; un cronómetro en cada tenant desde `T0`. `RunAsync(T0 + 8 h)` = 1, con un solo
  evento, del tenant `Other`, y el cronómetro de `Tenant` **sin marca**. Después
  `SeedTenantAsync(factory, TenantId, [TenantModuleKeys.Projects])` (prende el módulo) y `RunAsync(T0 + 8 h 5 min)` = 1, ahora
  del tenant `Tenant`. RED = la primera pasada da 2 (hoy el worker no mira los módulos); salida literal.
- *Cambio (GREEN):* en `RunTenantAsync`, en el mismo scope y después de la guarda de eliminación, leer
  `ITenantModules.FindAsync(tenantId)` y devolver 0 si el conjunto existe y `!IsEnabled(TenantModuleKeys.Projects)`; una línea
  en el `<summary>` del worker con el motivo (§ 2.6, D-1).
- *Verde:* el filtro `FullyQualifiedName~TimerRunningLongWorkerTests` (las demás siguen verdes: siembran todos los módulos).
- *Commit:* `feat(projects): no running-long notice for a tenant with Projects off`.

**Si el owner contesta que no:** no hay bloque C; el criterio 4 se cierra con la respuesta del owner citada en el comentario de
cierre de la tarjeta.

**Pendiente 2:** ningún paso en esta rama (D-2). La sesión que cierra crea la tarjeta aparte si el owner la quiere.

**Para quien cierra la rama:** A y B no dependen de ninguna decisión y se pueden mergear sin esperar D-1. Si al terminar A y B
D-1 sigue sin respuesta, la tarjeta queda con la pregunta (skill `tarjeta`, «bloquear») y C se hace en otra rama cuando llegue
el `APROBADO`. En el comentario de cierre van: el aviso del gate por `MultiReplicaInventory.cs` (sólo el número de línea), «sin
migración», y la propuesta de la tarjeta para migrar los demás módulos a `TenantDeletionTestSupport` (§ 2.2).

## 7. Atajos prohibidos

- **Dejar el `cutoff` vivo:** una sobrecarga vieja de `TryMarkAsync`, un parámetro opcional o un `cutoff` que el worker sigue
  pasando a las listas. Es exactamente el grupo de datos que la tarjeta pide quitar.
- **Copiar el umbral al store** (`now - TimeSpan.FromHours(8)` o `now.AddHours(-8)`): el corte se pide a
  `StoryTimer.RunningLongCutoff`; una segunda copia del 8 se desfasa sola.
- **Armar `RunningLongTimer` con valores de relleno** (`Guid.Empty`, `0`, `default`) en las pruebas porque `TryMarkAsync` sólo
  lee dos campos: los datos salen del cronómetro sembrado.
- **Borrar pruebas sin reemplazo** para ahorrar gate: ni las del store (protegen el corte nuevo y la red entre réplicas) ni las
  del worker sin la prueba fundida.
- **Dejar la copia en `ProjectsApiHarness`** o un envoltorio que delega en la compartida; o convertir `tests/Shared` en un
  proyecto con `ProjectReference`.
- **Traducir con un script o con `Get-Content`/`Set-Content`/`Out-File`**, o mezclar un `dotnet format` de normalización con
  estos commits.
- **Traducir lo que es contrato:** nombres de evento, claves del payload, identificadores, mensajes de `LoggerMessage`.
- **(C1) Usar `TenantModuleGuard.EnsureEnabledAsync` en el worker:** lanza `RequestForbiddenException`, que el `catch` por
  tenant registraría como error cada 5 minutos. La lectura va con `FindAsync` + `IsEnabled`, como `ServiceContractsReminderProcessor`.
- **(C1) Marcar sin publicar** el cronómetro de un tenant con Proyectos apagado, o poner la consulta de módulos **antes** de la
  guarda de eliminación.
- **Hacer aquí la base común de workers (D-2)** o cualquier clase nueva en `BuildingBlocks`.
- **Hacer el bloque C sin el `APROBADO` del owner** en la tarjeta.

## 8. Lo que queda al criterio del implementador

- La redacción exacta de los comentarios en español, siempre que diga lo mismo que el inglés de hoy (sin quitar ni agregar
  reglas) y tutee cuando le habla al lector.
- Cómo arman las pruebas del store el `RunningLongTimer` real: que `StartTimerAsync` lo devuelva, un ayudante nuevo junto a
  él, o leerlo con `ListCandidatesAsync` (como ya hace `TheMarkRefusesATimerStoppedAfterTheCandidateRead`). Si cambia lo que
  devuelve `StartTimerAsync`, ajustar las llamadas de `TimerRunningLongWorkerTests`.
- En `TenantDeletionTestSupport.RemoveTenantDeletionWorker`, si la comprobación de «exactamente uno» es `Assert.Single` o una
  `InvalidOperationException` con mensaje claro.
- Si `TenantDeletionTestSupport` se usa con nombre calificado o con `using static Qep.Testing.TenantDeletionTestSupport`.
- El número de línea nuevo que cita `MultiReplicaInventory.cs` (el que quede después de A1 y A3).
- La granularidad de los commits dentro de un bloque, con un commit por paso como mínimo y conventional commits en inglés con
  los trailers que pase el encargo.
