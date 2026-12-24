# Piezas comunes para los workers periódicos (tarjeta 594)

Rama `chore/periodic-workers-common-594`, desde `develop` `a463956fb`. Inventario:
[`2026-12-22-periodic-workers-594-inventory.md`](2026-12-22-periodic-workers-594-inventory.md).

Risk: medio. Toca 45 workers de 20 proyectos con un cambio de la misma forma. No hay migraciones, contratos HTTP, permisos ni
configuración nueva.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> Los workers periódicos copian el mismo armazón (ciclo, lectura de la hora, recorrido por tenant, aislamiento de errores, guardas). La
> razón principal no es repetir menos código sino que no se pueda olvidar una guarda: el aviso del cronómetro nació sin revisar si el
> módulo Proyectos estaba prendido (tarjeta iO8f9mKp, corregido en d53187c2a).

Diseño propuesto en la tarjeta, literal:

> 1. Un solo ciclo periódico en BuildingBlocks: intervalo, hora (IClock), parada, errores y métricas. 2. Un solo recorrido por tenant para
> los que trabajan así: aísla el fallo de cada tenant y aplica siempre las guardas (eliminación pedida y módulo apagado). El worker que no
> deba aplicar una lo declara y explica por qué. 3. La lógica propia queda en cada módulo: qué buscar, cuándo parar, la marca contra
> réplicas y la transacción. 4. Una prueba de arquitectura que falle si un worker periódico escribe su propio ciclo.

Criterios de aceptación (copiados de la tarjeta):

- **CA1.** Existe el inventario de todos los workers periódicos, con sus guardas verificadas en el código.
- **CA2.** Todos los periódicos usan el ciclo común (o está escrito por qué no).
- **CA3.** Las pruebas de cada módulo migrado siguen en verde y la prueba de arquitectura nueva pasa.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

Decisiones pendientes del owner: ninguna.

## 2. Diseño

El inventario encontró 45 periódicos. Los 45 pasan al ciclo común, sin excepción. De ellos, 5 recorren tenants uno a uno y pasan
también al recorrido común: `HrMedicalExamsReminderWorker`, `LoansGenerationWorker`, `ServiceContractsReminderWorker`,
`ProjectsTimerRunningLongWorker` y `SupportUnassignedAlertWorker`.

### 2.1 Piezas

| Pieza | Dónde | Qué hace |
|---|---|---|
| `PeriodicLoop` y `PeriodicSchedule` | `BuildingBlocks.Application` | El ciclo: primer tick, intervalo, parada, errores y métrica |
| `PeriodicClock` | `BuildingBlocks.Infrastructure/Workers` | Convierte un tick que recibe la hora en un tick sin argumentos |
| `ITenantWorkGuard` | `BuildingBlocks.Application` | Puerto con las dos preguntas de las guardas |
| `TenantWorkGuard` | `Modules.Tenancy.Infrastructure` | Lo implementa sobre `ITenantDeletionState` e `ITenantModules` |
| `TenantSweep` y `TenantSweepGuards` | `BuildingBlocks.Infrastructure/Workers` | El recorrido por tenant, con las guardas y el aislamiento |
| `PeriodicWorkerLoopTests` | `tests/ArchitectureTests` | Falla si alguien escribe su propio ciclo |
| `PeriodicWorkerGuardInventory` y sus pruebas | `tests/ArchitectureTests` | Falla si un periódico no declara sus dos guardas |

**`PeriodicLoop`.**

```csharp
public sealed record PeriodicSchedule   // constructor privado
{
    public static PeriodicSchedule Immediately(string worker, TimeSpan interval);
    public static PeriodicSchedule AfterInterval(string worker, TimeSpan interval);
    public static PeriodicSchedule AfterDelay(string worker, TimeSpan delay, TimeSpan interval);
}

public static Task RunAsync(
    PeriodicSchedule schedule,
    Func<CancellationToken, Task> tick,
    Action<Exception> onFailure,
    CancellationToken stoppingToken,
    TimeProvider? time = null);
```

- El primer tick es explícito porque hoy hay tres comportamientos reales y cambiarlo sería un cambio de comportamiento.
- El temporizador se crea después de la espera inicial y antes del primer tick. La cadencia cuenta desde el comienzo del tick y un tick
  largo no se solapa con el siguiente, como hoy.
- Sólo la cancelación de `stoppingToken` termina el ciclo, y termina sin lanzar. Cualquier otra excepción, incluida una cancelación
  ajena, llama a `onFailure` y el ciclo sigue.
- `onFailure` es obligatorio. Cada worker conserva su `LoggerMessage`, así que no cambian mensajes, niveles ni categorías.
- La métrica es un histograma `qep.worker.tick.duration` (segundos) del meter `Qep.Workers`, con las etiquetas `worker` y `outcome`
  (`ok` o `failed`). Sale sola por el comodín `Qep.*` de `QepObservability`. Un tick cortado por el apagado no se mide.
- No agrega paquetes a `BuildingBlocks.Application`, que hoy no tiene ninguno.

**`PeriodicClock`.** `IClock` es *scoped*, así que hay que abrir un scope por tick para leerlo. `PeriodicClock.WithNow(scopeFactory, tick)`
lo hace en un solo sitio. Va aparte porque necesita `IServiceScopeFactory`. Lo usan los workers cuyo tick recibe `now`; los demás
siguen leyendo la hora en el scope de su propio trabajo.

**`TenantSweep`.**

```csharp
public static Task<int> RunAsync<T>(
    IServiceScopeFactory scopeFactory,
    IReadOnlyCollection<T> items,
    Func<T, Guid> tenantOf,
    TenantSweepGuards guards,
    Func<IServiceProvider, T, CancellationToken, Task<int>> work,
    Action<Guid, Exception> onTenantFailed,
    CancellationToken cancellationToken);
```

- Por cada elemento abre un scope, pregunta primero por la eliminación y después por el módulo, y sólo entonces llama a `work` con ese
  mismo scope. Devuelve la suma de los resultados.
- El fallo de un tenant, también al preguntar una guarda, llama a `onTenantFailed` y sigue con el siguiente. Sólo sube la cancelación
  de la pasada.
- `guards` es obligatorio. `TenantSweepGuards.ForModule(clave)` aplica las dos y es la única forma: un worker que necesite eximir una
  guarda no usa `TenantSweep`, va al inventario como `NotNeeded` con su motivo (así una exención no puede esconderse en un `Sweep`).
- Un conjunto de módulos `null` (el tenant del stub) no bloquea, igual que `TenantModuleGuard`.
- Las guardas no usan caché entre scopes: `ITenantDeletionState` se pregunta una vez por tenant y por pasada.

Los procesadores de Hr, Loans y ServiceContracts **conservan** su revisión de `TenantStatus.Active` y de módulo. Es más estricta (un
conjunto `null` bloquea) y las pruebas los llaman directo. La segunda lectura de módulos sale de la memoria del scope si se usa el mismo.

### 2.2 Los que no recorren tenants

Un worker de cola descubre el tenant al reclamar la fila, y su procesador ya pregunta ahí. Meterlos en `TenantSweep` cambiaría reclamos
y transacciones. Para que tampoco ahí se olvide una guarda, `PeriodicWorkerGuardInventory` tiene una entrada por cada uno de los 45, con
una respuesta para eliminación y otra para módulo:

- `Sweep`: la aplica `TenantSweep`. La prueba comprueba en el IL que el worker lo llama.
- `AppliedBy(tipos)`: la aplica otro tipo. La prueba comprueba en el IL que ese tipo hace la pregunta.
- `NotNeeded(motivo)`: exención con motivo.
- `Gap(motivo)`: brecha conocida, con su tarjeta. La lista está congelada y sólo puede encoger.

Un periódico nuevo sin entrada rompe la prueba. Ese es el objetivo principal de la tarjeta.

`QuotationExpirationProcessor` agrupa por tenant, pero no pasa a `TenantSweep`: guarda todos los tenants en un solo `SaveChanges`, y
partirlo cambiaría la transacción. Queda como `AppliedBy`. `ShopifyReconcileWorker` recorre tiendas y sus guardas viven en
`ShopifyConnectionDirectory`: también `AppliedBy`.

### 2.3 La prueba del ciclo

`PeriodicWorkerLoopTests` busca en `src/`, salvo en `PeriodicLoop.cs`:

- `new PeriodicTimer(` en cualquier archivo;
- `Task.Delay(` en un archivo que nombre `BackgroundService`;
- `new Timer(` y `Timers.Timer`, que hoy no se usan.

La lista encontrada debe ser **igual** a la permitida, así que un archivo nuevo la rompe y uno ya migrado también, hasta sacarlo. Tiene
dos partes:

- **Por migrar:** los 42 archivos con `new PeriodicTimer(` de hoy (41 workers y `WorkerLoop.cs`). Existió mientras duró la migración y se borró al cerrarla.
- **Permanentes, con motivo:** `RealtimeEventsListener` y `MessagingEventsListener` (espera para reconectar), `CampaignDispatchWorker`
  (pausa entre lotes), y `WmsInventoryEventsWorker`, `OperatorSignalSweeper` y `WmsAssignmentWorker` (espera de arranque antes del
  timbre).

### 2.4 Desviaciones de «sin cambio de comportamiento»

1. **Una cancelación ajena ya no apaga el worker.** Hoy un timeout HTTP que llega como `OperationCanceledException` termina en silencio
   `HrMedicalExamsReminderWorker`, `LoansGenerationWorker`, `ServiceContractsReminderWorker`, `QuotationExpirationWorker` y
   `WmsHousekeepingWorker` hasta reiniciar el pod. Con el ciclo común se registra y sigue. En los tres primeros, además, queda aislada en
   su tenant. Es la semántica que ya tienen los demás; conservar la vieja obligaría a dos modos de parada.
2. **Cuatro workers dejan de poder detener el host.** En `QueueSamplerWorker`, `RealtimePresenceSweeper`, `AppPresenceHeartbeatWorker` y
   `PresenceHeartbeatWorker` hay excepciones que hoy salen de `ExecuteAsync`. Ahora se registran. El muestreador y los dos latidos ganan
   un mensaje de log nuevo; los latidos, además, un `ILogger` en el constructor.
3. **La segunda corrida se mueve en dos limpiezas de 24 h.** `PaymentProofOrphanCleanupWorker` y `UnreferencedFileSweepWorker` crean hoy
   el temporizador antes de la espera inicial. Su segunda corrida llegará 5 y 10 minutos más tarde; el intervalo entre corridas pasa a
   ser exacto.
4. **La segunda corrida de cuatro workers de Integrations se adelanta** lo que haya durado la primera: hoy crean el temporizador al
   terminarla. Son `InstagramTokenRefreshWorker`, `ConnectionSecretRekeyWorker`, `ShopifyInstallSweeper` y `ShopifyTokenRefreshWorker`.
5. **Dos lecturas más por tenant** en las pasadas de Hr, Loans y ServiceContracts: las guardas del recorrido. El resultado es el mismo.
6. **Una métrica nueva**, con a lo sumo dos series por worker.
7. **Límite de la métrica.** `failed` sólo cubre lo que sube al ciclo; una alerta sobre `failed` no ve lo que el worker o `TenantSweep`
   atrapan por dentro (`HrBirthdayDeliveryWorker`, `TaskNoticeEscalationWorker`, el paso de mover de `PaymentProofMoveWorker` y los fallos
   por tenant que `TenantSweep` aísla terminan en `ok`). No se cambia el comportamiento de esos workers.

### 2.5 Alternativas descartadas

- **Camino corto: agregar sólo la prueba de arquitectura.** Cuesta mucho menos, pero deja 41 copias del ciclo y no aplica ninguna guarda.
- **Una clase base `PeriodicWorker`.** La tarjeta pide composición. `AiModelWorker` corre cuatro ciclos y `AutomationInboxWorker` mezcla
  dos con un timbre: no caben en una herencia.
- **`TenantSweep` en `Modules.Tenancy.Application`.** Evita el puerto y usaría `TenantModuleKey` tipado, pero ningún proyecto Application
  usa `IServiceScopeFactory` y habría que sumarle el paquete. El precedente de una pieza genérica con scopes es
  `ClaimedOutboxConsumer`, en `BuildingBlocks.Infrastructure`.
- **`PeriodicLoop` en `BuildingBlocks.Infrastructure`.** Ai, ApiAccess, Automations, Integrations y Platform no lo referencian, y
  arrastra EF, ImageSharp y ClosedXML. `DoorbellPolling`, su par, ya vive en Application.
- **Subir `WorkerLoop` de Wms tal cual.** Sólo sabe arrancar tras una espera y no mide. Se reemplaza y se borra.
- **Arreglar aquí las brechas.** Cambian qué hace el producto y necesitan su propia prueba roja. La tarjeta pide tarjetas aparte.

### 2.6 Arquitectura

No hay un patrón nuevo sin ejemplo: cada pieza tiene uno en la sección 3. Se agregan archivos a `tests/ArchitectureTests/`, así que el
gate avisará «Requiere autorización del owner». No frena el merge y se nombra en el cierre. No hay referencias nuevas entre proyectos.
`BuildingBlocks` sigue sin referenciar módulos.

## 3. Código a imitar

| Pieza | Archivo |
|---|---|
| `PeriodicLoop` | `DoorbellPolling`, en `src/BuildingBlocks/BuildingBlocks.Application/QueueDoorbell.cs`; y `src/Modules/Wms/Modules.Wms.Infrastructure/Workers/WorkerLoop.cs` |
| Métrica con meter estático | `src/BuildingBlocks/BuildingBlocks.Observability/QepObservability.cs` (`Meter`) |
| `PeriodicClock` | La lectura de `IClock` en `ExecuteAsync` de `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsTimerRunningLongWorker.cs` |
| `TenantSweep` | `RunOnceAsync` y `RunTenantAsync` de ese mismo worker; como pieza genérica con scopes, `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` |
| `ITenantWorkGuard` | `src/BuildingBlocks/BuildingBlocks.Application/ITenantDataPurger.cs` (puerto de BuildingBlocks que implementan módulos) |
| `TenantWorkGuard` | `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenantDeletionStateReader.cs`; el `null` que no bloquea, `TenantModuleGuard.cs` |
| `PeriodicWorkerLoopTests` | `tests/ArchitectureTests/ArchitectureTests/IfMatchConsolidationTests.cs` e `InboxOutboxConsolidationTests.cs` |
| `PeriodicWorkerGuardInventory` | `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`, con `IlScanner.cs` para leer el IL |
| Pruebas de `PeriodicLoop` | `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/QueueDoorbellTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con RED y GREEN literales; los `.cs` se editan con la herramienta de edición; el implementador corre sólo pruebas
  filtradas y nunca el gate; `docs/estado.md` sólo se toca en `develop`; ejecución por bloques.
- `.claude/rules/tenancy-y-servicios.md`, «La guarda de eliminación»: se pregunta por la solicitud, sin caché, y con `true` no se escribe
  nada de la empresa.
- `.claude/rules/build-y-despliegue.md`: `MultiReplicaInventory` se actualiza en el mismo commit cuando cambia su evidencia.
- `.claude/rules/infra-valkey-sesiones.md`: se carga al tocar `BuildingBlocks`, Tenancy y los workers de Bootstrapper. Los timbres no
  cambian.
- `.claude/rules/pruebas-y-entorno-local.md`: los hosts del pool arrancan sin workers; el que necesite uno usa host propio.
- `.claude/rules/sql-entre-modulos.md`: se carga al tocar Bootstrapper. No aplica más: no hay SQL nuevo entre módulos.
- La regla de cada módulo antes de migrarlo: `ai-copiloto`, `automatizaciones`, `buyers-store`, `messaging`, `projects`,
  `quotations-pos-catalog`, `rrhh`, `shopify`, `soporte-tickets`, `soporte-hub-notas-encuestas`, `storage-r2` y `wms`.

## 5. Archivos

**Crear en `src/`:**

- `src/BuildingBlocks/BuildingBlocks.Application/PeriodicLoop.cs`: `PeriodicLoop`, `PeriodicSchedule` y la métrica.
- `src/BuildingBlocks/BuildingBlocks.Application/ITenantWorkGuard.cs`: el puerto de las guardas.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/Workers/PeriodicClock.cs`: la hora por tick.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/Workers/TenantSweep.cs`: `TenantSweep` y `TenantSweepGuards`.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/TenantWorkGuard.cs`: la implementación.

**Modificar en `src/`, fuera de los workers:**

- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/TenancyInfrastructureExtensions.cs`: registro *scoped* de `ITenantWorkGuard`.

**Borrar:** `src/Modules/Wms/Modules.Wms.Infrastructure/Workers/WorkerLoop.cs`, en el bloque 4.

**Migrar.** En todos se reemplaza sólo el ciclo; las rutas completas están en el inventario:

- Bloque 1: `ProjectsTimerRunningLongWorker` y `SupportUnassignedAlertWorker` (ciclo, hora y recorrido); `RequestFailurePurgeWorker` (ciclo).
- Bloque 2:
  - Hr, Loans y ServiceContracts: `HrMedicalExamsReminderWorker`, `LoansGenerationWorker`, `ServiceContractsReminderWorker` (ciclo y
    recorrido).
  - Support: `SupportAutoCloseWorker`, `SupportThreadFollowWorker`.
  - Quotations: `QuotationExpirationWorker`, `OrderBrowserIpPurgeWorker`.
  - Scheduling: `AppointmentReminderWorker`.
  - Notifications: `HrBirthdayDeliveryWorker`, `TaskNoticeEscalationWorker`, `InAppNotificationRetentionWorker`.
- Bloque 3:
  - Ai: `AiInboxWorker`, `AiModelWorker` (un ciclo por carril).
  - Automations: `AutomationInboxWorker` (sólo sus dos barridos).
  - Integrations: `InstagramTokenRefreshWorker`, `ConnectionSecretRekeyWorker`, `ShopifyInstallSweeper`, `ShopifyTokenRefreshWorker`.
  - Shopify: `ShopifyCityCorrectionWorker`, `ShopifyOrderPushWorker`, `ShopifyReconcileWorker`, `ShopifyWebhookDeliveryPurgeWorker`.
  - Messaging: `CustomerMediaPurgeWorker`, `HistorySyncRequestWorker`, `WebhookPurgeWorker`.
- Bloque 4:
  - Storage: `StagingCleanupWorker`, `PaymentProofMoveWorker`, `PaymentProofOrphanCleanupWorker`, `ProductImageReleaseWorker`,
    `UnreferencedFileSweepWorker`.
  - Tenancy, Buyers y ApiAccess: `TenantDeletionWorker`, `BuyerHousekeepingWorker`, `ApiKeyRequestPurgeWorker`.
  - Wms: `BalanceChangePublisher`, `BalanceReconciliationWorker`, `PartitionMaintenanceWorker`, `TaskLeaseSweeper`,
    `WmsHousekeepingWorker`.
  - Bootstrapper: `QueueSamplerWorker`, `RealtimePresenceSweeper`, `AppPresenceHeartbeatWorker`, `PresenceHeartbeatWorker`.

**Crear en `tests/`:**

- `tests/Bootstrapper/Bootstrapper.UnitTests/Workers/PeriodicLoopTests.cs`: el ciclo y su métrica.
- `tests/Bootstrapper/Bootstrapper.UnitTests/Workers/PeriodicClockTests.cs`: la hora por tick.
- `tests/Bootstrapper/Bootstrapper.UnitTests/Workers/TenantSweepTests.cs`: guardas, exenciones y aislamiento.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantWorkGuardTests.cs`: las dos preguntas contra la base.
- `tests/ArchitectureTests/ArchitectureTests/PeriodicWorkerLoopTests.cs`: nadie escribe su propio ciclo.
- `tests/ArchitectureTests/ArchitectureTests/PeriodicWorkerGuardInventory.cs`: las guardas de los 45.
- `tests/ArchitectureTests/ArchitectureTests/PeriodicWorkerGuardInventoryTests.cs`: las comprueba.

**Modificar en `tests/`:**

- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: las líneas citadas que se corran.
- `tests/Modules/Loans/Modules.Loans.IntegrationTests/LoansGenerationProcessorTests.cs`,
  `tests/Modules/Hr/Modules.Hr.IntegrationTests/MedicalExamRemindersApiTests.cs` y
  `tests/Modules/ServiceContracts/Modules.ServiceContracts.IntegrationTests/ServiceContractsReminderProcessorTests.cs`: la prueba de la
  cancelación ajena.
- `tests/Bootstrapper/Bootstrapper.UnitTests/QueueSamplerWorkerTests.cs`: el liderazgo que falla.
- `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyPresenceTests.cs` y `ValkeyAppMemberPresenceTests.cs`: el `ILogger` nuevo.

**Documentación:**

- `.claude/rules/tenancy-y-servicios.md`: en «La guarda de eliminación», que un periódico nuevo usa `PeriodicLoop`, usa `TenantSweep` si
  recorre tenants y declara sus guardas.
- `.claude/rules/build-y-despliegue.md`: junto a `MultiReplicaInventory`, el inventario nuevo.

**Migraciones de base:** ninguna.

## 6. Pasos

Un commit por paso, con el build en verde. Cada paso corre sólo sus pruebas:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Clase>"`.

**La prueba que va primero en una migración.** El ciclo ya está probado una vez, en `PeriodicLoopTests`. Para cada tanda, el RED es
`PeriodicWorkerLoopTests.OnlyListedFilesWriteTheirOwnPeriodicLoop` al sacar esos archivos de «Por migrar»: falla nombrándolos. Migrarlos
la pone en verde. Después se corren las clases del módulo, que no se cambian. En los cuatro workers de Wms que usan `WorkerLoop`, el RED
llega al sacar `WorkerLoop.cs`.

### Bloque 1: piezas comunes, trinquete y tres workers

1. **El ciclo (CA2).** `PeriodicLoopTests`:
   - `ImmediateScheduleRunsBeforeTheFirstInterval`, `AfterIntervalScheduleWaitsOneInterval` y `AfterDelayScheduleRunsAfterTheDelay`:
     cuándo corre el primer tick.
   - `AFailedTickIsReportedAndTheNextOneRuns`: el error llega a `onFailure` y hay otro tick.
   - `ACancellationThatIsNotTheShutdownIsReportedAndTheLoopGoesOn`: un `TaskCanceledException` ajeno no lo termina.
   - `StoppingDuringTheDelayATickOrTheWaitEndsWithoutThrowing`: las tres paradas terminan en `RanToCompletion` sin llamar a `onFailure`.
   - `EachTickIsMeasuredWithItsWorkerAndOutcome`: la métrica.

   Cambio: `PeriodicLoop.cs`.
2. **La hora.** `PeriodicClockTests.EachTickReadsTheClockFromItsOwnScope`: dos ticks reciben dos horas y cada scope queda cerrado. Cambio:
   `PeriodicClock.cs`.
3. **El recorrido.** `TenantSweepTests`:
   - `ATenantBeingDeletedIsSkipped` y `ATenantWithTheModuleOffIsSkipped`: no se llama a `work` para ese tenant y sí para el otro.
   - `AFailingTenantIsReportedAndTheOthersRun`: también si falla la guarda o si lanza una cancelación ajena.
   - `StoppingThePassPropagates`: la cancelación de la pasada sube.
   - `AModuleKeyIsRequired`: una clave de módulo vacía lanza.

   Cambio: `ITenantWorkGuard.cs` y `TenantSweep.cs`.
4. **La guarda real.** `TenantWorkGuardTests`: `ARequestedDeletionIsSeenAtOnce` (pedida con el agregado `TenantDeletion`),
   `AModuleTurnedOffIsNotEnabled` y `ATenantWithoutARowIsNotBlocked`. Cambio: `TenantWorkGuard.cs` y su registro.
5. **El trinquete y el inventario de guardas (CA1, CA3).**
   - `PeriodicWorkerLoopTests.EverySignatureCatchesItsForm` y `OnlyListedFilesWriteTheirOwnPeriodicLoop`. RED con la lista vacía: salen
     los 42 y los 6 permanentes. GREEN al congelarla.
   - `PeriodicWorkerGuardInventoryTests.EveryPeriodicWorkerDeclaresItsGuards`: detecta en el IL a los `BackgroundService` que crean un
     `PeriodicTimer` o llaman a `WorkerLoop` o a `PeriodicLoop`. RED con el inventario vacío: salen los 45.
   - `EveryAppliedByTypeAsksForItsGuard`, `EverySweepEntryUsesTenantSweep`, `EveryExemptionAndGapSaysWhy` y
     `EveryEntryIsStillAPeriodicWorker`.
   - Las entradas salen del inventario. Los cinco del recorrido empiezan como `AppliedBy` y pasan a `Sweep` al migrar.
6. **Projects y Support (CA2, CA3).** RED: sacar los dos archivos de «Por migrar» y pasar sus entradas a `Sweep`. Cambio: ciclo, hora y
   recorrido. `RunOnceAsync` conserva su firma. Siguen en verde, sin tocarlas, `TimerRunningLongWorkerTests` y
   `UnassignedAlertWorkerTests`, que ya cubren eliminación, módulo apagado y conjunto `null`.
7. **Platform (CA2, CA3).** RED: sacar `RequestFailurePurgeWorker`. Cambio: su ciclo. Verde: `RequestFailurePurgeTests`.

### Bloque 2: los que faltan por tenant, Support, Quotations, Scheduling y Notifications

8. **Hr, Loans y ServiceContracts (CA2, CA3).** Prueba nueva en cada módulo, `ACancelledTenantDoesNotStopTheOthers`: con dos tenants, el
   procesador del primero lanza `TaskCanceledException` y el segundo corre igual. RED: hoy la excepción corta la pasada. Para poder
   llamarla sin temporizador, la pasada sale a un `internal RunOnceAsync`. Cambio: ciclo y recorrido. Hr conserva sus dos corridas por
   tenant, cada una con su scope, su aislamiento y su log. Verde: `LoansGenerationProcessorTests`, `MedicalExamRemindersApiTests`,
   `BirthdayNoticesRunTests` y `ServiceContractsReminderProcessorTests`.
9. **Support (CA2, CA3).** RED: trinquete con `SupportAutoCloseWorker` y `SupportThreadFollowWorker`. Sus dos entradas de módulo siguen
   como `Gap`. Verde: `SupportAutoCloseApiTests`, `SupportThreadFollowerTests` y `SupportThreadFollowerResilienceTests`.
10. **Quotations (CA2, CA3).** RED: trinquete con sus dos workers. Verde: `QuotationExpirationApiTests` y `OrderBrowserIpPurgeTests`.
11. **Scheduling (CA2, CA3).** RED: trinquete. Se conserva el mínimo de 5 s. Verde: `AppointmentReminderWorkerTests`.
12. **Notifications (CA2, CA3).** RED: trinquete con sus tres workers. `TickAsync` conserva las 20 pasadas. Verde: `InAppRetentionTests`,
    `HrBirthdayDeliveryTests` y `TaskNoticeEscalationTests`.

### Bloque 3: Ai, Automations, Integrations, Shopify y Messaging

13. **Ai (CA2, CA3).** RED: trinquete con sus dos workers. Se conservan `Enabled` y los carriles. Verde: `AiModelWorkerLanesTests` y
    `AiSessionSweeperTenantDeletionTests`.
14. **Automations (CA2, CA3).** RED: trinquete. `EveryIntervalAsync` pasa a `PeriodicLoop` con un nombre de métrica por barrido y sigue
    leyendo la hora en su scope, porque el proyecto no referencia `BuildingBlocks.Infrastructure`. Verde: las clases de
    `Modules.Automations.IntegrationTests` que llaman a `SweepAsync` y `SweepSimulationsAsync`.
15. **Integrations (CA2, CA3).** RED: trinquete con sus cuatro workers. `FirstRunCompletion` se completa en un `finally` del tick, también
    si la primera corrida falla. Verde: `ConnectionSecretRekeyWorkerTests`, `InstagramConnectApiTests`, `ShopifyInstallSweeperTests` y
    `ShopifyTokenRefreshWorkerTests`.
16. **Shopify (CA2, CA3).** RED: trinquete con sus cuatro workers. Verde: `ShopifyCityCorrectionFlowTests`, `ShopifyOrderPushWorkerTests`,
    `ShopifyReconcileWorkerTests` y `ShopifyWebhookDeliveryPurgeTests`.
17. **Messaging (CA2, CA3).** RED: trinquete con sus tres workers. Verde: `CustomerMediaPurgeTests`, `HistorySyncRequestTests` y
    `WebhookArrivalSourceTests`.

### Bloque 4: Storage, Tenancy, Buyers, ApiAccess, Wms, Bootstrapper y cierre

18. **Storage (CA2, CA3).** RED: trinquete con sus cinco workers. Se conservan `InitialDelay` y `OnInitialDelayStarted`. Verde:
    `PaymentProofOrphanCleanupWorkerTests`, `UnreferencedFileSweepWorkerTests`, `PaymentProofMoveWorkerTests`,
    `ProductImageReleaseTests` y `PaymentProofStagingCleanupTests`.
19. **Tenancy, Buyers y ApiAccess (CA2, CA3).** RED: trinquete con los tres. Verde: `TenantDeletionApiTests`, `BuyerHousekeepingTests` y
    `ApiKeyRequestPersistenceTests`.
20. **Wms (CA2, CA3).** RED: trinquete con `WorkerLoop.cs` y `WmsHousekeepingWorker.cs`. Se borra `WorkerLoop.cs`. Verde:
    `BalanceChangePublisherTests`, `BalanceReconciliationTests`, `PartitionMaintenanceTests`, `TaskLeaseSweeperTests` y
    `WmsHousekeepingTests`.
21. **Bootstrapper (CA2, CA3).** Prueba nueva, `QueueSamplerWorkerTests.AFailureToLeadDoesNotEndTheWorker`: el liderazgo lanza y
    `ExecuteTask` no termina con error. RED: hoy sale de `ExecuteAsync`. Además, el trinquete con los cuatro workers. Los dos latidos
    siguen pasando su `TimeProvider`. Verde: `QueueSamplerWorkerTests`, `RealtimePresenceSweeperTests`, `ValkeyPresenceTests` y
    `ValkeyAppMemberPresenceTests`.
22. **Cierre (CA1, CA2, CA3).** Se borra la lista «Por migrar» (la protección es `OnlyListedFilesWriteTheirOwnPeriodicLoop`: un archivo con su
    propio ciclo que no esté en «Permanentes» rompe la prueba). Se simplifica
    la detección del inventario de guardas a `PeriodicLoop`, se actualizan las evidencias de `MultiReplicaInventory` y se escriben las dos
    reglas. Verde: el proyecto `ArchitectureTests` entero.

## 7. Atajos prohibidos

- Dejar sin dientes la prueba del ciclo: comparar con «contiene» en vez de igualdad, excluir carpetas o listar un archivo sin motivo.
- Pasar un worker a «Permanentes» para no migrarlo.
- Cambiar un intervalo, un primer tick, un mínimo o un mensaje de log que no esté en la sección 2.4.
- Tapar una brecha en esta rama, o anotarla como `NotNeeded`. Va como `Gap` y con su tarjeta.
- Eximir una guarda con un motivo vacío o genérico («no aplica»).
- Quitar la revisión de `Active` o de módulo de los procesadores de Hr, Loans y ServiceContracts porque ya la hace el recorrido.
- Guardar en caché la respuesta de las guardas, o tomar un error de la guarda como permiso para seguir.
- Un `onFailure` vacío, o hacerlo opcional.
- Meter la marca contra réplicas o la transacción en `TenantSweep`.
- Pasar un worker de cola a `TenantSweep`, o partir el `SaveChanges` de `QuotationExpirationProcessor`.
- Referenciar un módulo desde `BuildingBlocks`, o sumarle paquetes a `BuildingBlocks.Application`.
- Debilitar o borrar una prueba de módulo para que la migración pase.

## 8. Lo que queda al criterio del implementador

- Cómo controlar el tiempo en `PeriodicLoopTests`: un `TimeProvider` de prueba o intervalos cortos con señales. Nunca esperas fijas.
- Los nombres internos y la forma de `PeriodicSchedule`, mientras el primer tick sea explícito al llamar.
- El valor de la etiqueta `worker`: el nombre de la clase, y un sufijo en los dos barridos de Automations.
- Cómo se escribe el resultado cuando a un worker no le sirve la suma de `TenantSweep`.
- Si `PeriodicWorkerGuardInventory` usa registros o fábricas estáticas.
- La redacción de comentarios y mensajes de log nuevos, en el idioma de cada archivo.
- El orden de los pasos dentro de los bloques 2, 3 y 4.
