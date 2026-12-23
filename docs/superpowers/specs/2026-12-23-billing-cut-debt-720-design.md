# 720 — Deuda del corte mensual: plan ilegible, outbox en la eliminación de empresa y ayudante de pruebas

- Tarjeta: 720, <https://trello.com/c/iPZNRNxc>.
- Rama: `fix/billing-cut-debt-720`, desde `develop` `59d8d82ef` (ya trae la 653).

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects`, `Y` es `src/Modules/Tenancy/Modules.Tenancy`, `B` es
`src/Bootstrapper`, `TP` es `tests/Modules/Projects/Modules.Projects` y `TY` es `tests/Modules/Tenancy/Modules.Tenancy`
(`P.Application/X.cs` es `src/Modules/Projects/Modules.Projects.Application/X.cs`).

Risk: medio. El bloque 2 borra filas del outbox de plataforma. Lo mitigan que sólo mira empresas ya eliminadas, que retiene lo que un
consumidor con efecto fuera de la empresa no ha procesado y que no toca eliminaciones anteriores.

## 1. Qué y por qué

El corte mensual (653) dejó tres deudas: un dato roto de un proyecto deja sin cobrar a toda su empresa, los eventos de una empresa eliminada se
quedan en el outbox con nombres adentro, y un ayudante de pruebas está copiado ocho veces.

Criterios de aceptación (copiados de la tarjeta):

- **CA-1:** Con un proyecto cuyo plan no se puede leer, los demás de su empresa se cortan y se cobran en la misma corrida, y el fallo queda
  registrado con el id del proyecto, con prueba.
- **CA-2:** Al purgar una empresa no quedan filas suyas en `platform.outbox_messages`, con prueba; o queda escrito en
  `.claude/rules/tenancy-y-servicios.md` por qué se conservan, si el código muestra que es a propósito.
- **CA-3:** `SaveNewProjectAsync` existe una sola vez y las ocho clases lo usan, sin cambiar lo que afirman.

Prototipo: ninguno

Necesidad: https://trello.com/c/fU1UAO7s

Evidencia: ninguna

**Copia literal del pedido:**

> 720 - [backend] Deuda: proceso del corte mensual (dato roto por página, outbox en la eliminación de empresa y ayudantes de prueba)
>
> Necesidad: https://trello.com/c/fU1UAO7s
>
> Pendientes:
> - Un proyecto con una forma de cobro o un disparador de hito desconocidos hace fallar la pasada de toda su empresa, en el corte mensual y en los
>   hitos por fecha: `ModeOf` y `TriggerOf` lanzan al leer la página, antes del aislamiento por proyecto —
>   `src/Bootstrapper/ProjectsBillingPlanSource.cs:93` y `:104`; el recorrido está en `ProjectDueSweep.RunTenantAsync`. Hoy no ocurre: todos los
>   valores están mapeados, y las demás empresas siguen. No se hizo porque toca Bootstrapper, fuera de los archivos de la rama.
> - `platform.outbox_messages` no se borra al eliminar una empresa, y varios eventos llevan nombres (los de Proyectos, `projectName`).
>   `PlatformTenantDataPurger` sólo cubre `request_failures`; Buyers borra los suyos por su cuenta —
>   `src/Modules/Platform/Modules.Platform.Infrastructure/Persistence/PlatformTenantDataPurger.cs`. Ya pasaba antes de la 653. No se encontró una
>   regla que lo excluya a propósito, pero la búsqueda no fue exhaustiva. No se hizo porque es de toda la plataforma.
> - `SaveNewProjectAsync` está repetido en ocho clases de `tests/Modules/Projects/Modules.Projects.IntegrationTests` (Advance, BillingCut,
>   ChargeConfirmation, ChargeDraft, Charge, Team, TimeBilling y Time, todas `…PersistenceTests`; dos reciben además el nombre). No se hizo porque
>   siete no eran archivos de la rama.
>
> Criterios de aceptación:
> - CA-1: Con un proyecto cuyo plan no se puede leer, los demás de su empresa se cortan y se cobran en la misma corrida, y el fallo queda registrado
>   con el id del proyecto, con prueba.
> - CA-2: Al purgar una empresa no quedan filas suyas en `platform.outbox_messages`, con prueba; o queda escrito en
>   `.claude/rules/tenancy-y-servicios.md` por qué se conservan, si el código muestra que es a propósito.
> - CA-3: `SaveNewProjectAsync` existe una sola vez y las ocho clases lo usan, sin cambiar lo que afirman.
>
> Decisiones pendientes del owner: ninguna.

## 2. Diseño

Términos del glosario: Corte (`BillingCut`), Cobro (`ProjectCharge`), Hito (`ProjectMilestone`), Eliminación de empresa (`TenantDeletion`).
Ninguno nuevo. Sin cambios de contrato HTTP.

### 2.1 Plan ilegible (CA-1) — Bootstrapper y Projects.Application

**Verificado en el código.** Hay dos puntos de falla, y la tarjeta sólo nombra el segundo:

1. `QuotationsDbContext` guarda `project_plan_pricing` y `project_approval` como jsonb con `JsonStringEnumConverter`. Un **nombre** desconocido
   (`"Weekly"`) lanza `JsonException` al materializar: tumba el `ToListAsync` de toda la página, antes de `ModeOf`.
2. Un **número** desconocido (`99`) sí materializa y lanza `ArgumentOutOfRangeException` en `ModeOf` o `TriggerOf`.

Los dos se aíslan en `ProjectsBillingPlanSource.FindManyAsync`:

- Camino normal: la misma consulta única de hoy.
- Si la excepción, o su `GetBaseException()`, es `JsonException`, se relee cotización por cotización con el mismo filtro y se omite sólo la que
  vuelve a fallar con `JsonException`. Pasa sólo cuando hay un dato roto.
- `PlanOf` (puro, en memoria) se aísla por fila: la que lanza se omite.
- Una falla de base o de conexión y una cancelación **siempre suben**: no son un dato roto.
- Cada cotización omitida se registra en Error con su id y el tipo de la excepción, sin nombres, montos ni el mensaje de la excepción.

El puerto `IProjectsBillingPlanSource` no cambia de firma; su documentación dice que una cotización ilegible tampoco viene. El proyecto lo
registra quien lo conoce:

- Corte mensual y horas sin cobrar: `ProjectBillingPlanReader.ReadManyAsync` ya registra el ausente con el id del proyecto. Sólo cambia el texto a
  «has no readable frozen billing plan».
- Hitos por fecha: `ProjectDueMilestoneReader` hoy lo salta callado. Recibe `ILogger<ProjectDueMilestoneReader>? logger = null` y lo registra en
  Error con el id del proyecto y el de la cotización.
- Lista de proyectos (`ProjectAdvanceReader.ListWaitingAsync`): no cambia. La fila sale sin anticipo pendiente, como hoy una sin plan.
- `FindAsync` y `ReadAsync` (el proyecto que se mira, `GET …/billing`) siguen lanzando: no se disfraza el dato roto.

### 2.2 Outbox de la empresa eliminada (CA-2) — Tenancy y Bootstrapper

**No se conserva a propósito.** `TenantDeletionCoverage.Kept` es sólo `audit.entries` y `tenancy.tenant_deletions`; el spec
`2026-10-29-purga-del-outbox-design.md` dice que nadie consulta la tabla para investigar, y el `2026-12-10-tenant-deletion-payroll-wms-design.md`
(R4) la nombra como residuo porque no tiene `tenant_id`, no como decisión. Se borra.

**Cómo se reconoce una fila de la empresa.** Por el `tenantId` del payload, en sus dos formas: `payload->>'tenantId'` (casi todos los módulos) y
`payload->'tenantId'->>'value'` (los eventos de Tenancy serializan `TenantId`). Un evento de otra empresa que nombra a la eliminada
(`buyerTenantId` en los `wholesale-*`, `operatorTenantId` y `occurrences[]` en Geography) es de la otra y se queda.

**Qué no se puede borrar todavía.** Algunos consumidores tienen efecto fuera de los datos de la empresa. Su mensaje espera hasta tener la fila del
inbox con `processed_at`:

| Evento | Inbox | Consumidor |
|---|---|---|
| `platform.audit.recorded.v1` | `audit.inbox_messages` | `audit.projection` |
| `tenancy.membership-suspended.v1` | `identity.inbox_messages` | `identity.session-revocation` |
| `tenancy.membership-removed.v1` | `identity.inbox_messages` | `identity.session-revocation` |
| `tenancy.membership-removed.v1` | `identity.inbox_messages` | `identity.orphan-user-cleanup` |
| `customers.customer.media-released.v1` | `messaging.inbox_messages` | `messaging.customer-media-purge` |
| `store.buyer-signup-requested.v1` | `buyers.inbox_messages` | `buyers.signup-requested` |
| `quotations.order.payment-proofs-detached.v1` | `storage.inbox_messages` | `storage.payment-proof-detach` |

El `processed_at` del outbox no sirve como señal: `OutboxProcessor` lo marca en todas. El retiro de comprobantes está en la lista porque su payload
es la única referencia a la copia pública en R2 que hay que borrar (ver el comentario de `PaymentProofDetachProcessor`). Los pendientes de los
consumidores que no están en la tabla se borran.

**Las auditorías apartadas se quedan.** `AuditProjectionWorker.SetAsideAsync` marca `audit.inbox_messages.processed_at` sin escribir
`audit.entries` (payload ilegible o dato que Postgres rechaza) y deja el mensaje en el outbox para reproyectarlo: es la única copia. Por eso
`processed_at` de Audit no prueba que se proyectó. `platform.audit.recorded.v1` se borra sólo si tiene `processed_at` **y** existe su entrada en
`audit.entries`: misma empresa, y `actor_id`, `action`, `resource_type`, `resource_id` y `occurred_at` iguales a los del payload, como los copia
`AuditProjectionWorker.ParsePayload`. La fecha se compara con 1 ms de holgura (el payload trae 100 ns y la columna microsegundos) y se convierte
dentro de un `CASE` con `pg_input_is_valid`, para que un payload ilegible no lance. Sin cruce, la fila se conserva. No depende de ninguna marca, así
que vale también para las apartadas antes del despliegue. El módulo Audit no cambia.

**Cuándo.** Después de `Completed`, porque `TenantDeletionCompletion` publica los `membership-removed` al cerrar, cuando los purgadores ya pasaron:

- Columna nueva `tenancy.tenant_deletions.outbox_purge_due_at` (`timestamptz`, nullable). `TenantDeletion.Complete` la pone en `occurredAt` + 15 min.
- `TenantDeletionWorker.DrainAsync`, al final de su pasada, reclama las vencidas con un `UPDATE … RETURNING` sobre `FOR UPDATE SKIP LOCKED` que
  corre la fecha otros 15 min: un solo ganador entre réplicas, y si el proceso muere, vuelve sola.
- Por cada una llama a `ITenantOutboxPurge`. Si **no encontró ninguna fila** (las auditorías apartadas no cuentan), la columna queda en `null` y termina. Si encontró, aunque las haya
  borrado todas, vuelve a mirar a los 15 min.
- Una falla se registra en Error con el id de la eliminación y se reintenta en la vuelta siguiente. No cambia el estado `Completed` ni frena a las demás.

`TenantOutboxPurge` (Bootstrapper) lee una vez los ids de la empresa y borra por llave primaria, en lotes de 1000, los que no esperan a nadie. Las
filas de inbox se quedan: sólo tienen ids. La condición de «apartada» existe una sola vez y la usan la lectura y el borrado. Los comandos de la purga
corren con un timeout propio de 5 minutos, porque la lectura recorre todo el outbox; al terminar, el contexto queda con el que tenía.

**Migraciones.** `AddTenantDeletionOutboxPurge` (Tenancy): el `Up` es un solo `AddColumn` nullable, aditivo y sin borrar datos; el `Down` quita
la columna.

**Consecuencias que se aceptan y se nombran al cerrar:**

- Las filas desaparecen al menos 15 min después de `Completed`, no en el mismo instante.
- Las eliminaciones ya completadas, y la que cierre un pod viejo durante el despliegue, quedan en `null` y no se purgan.
- Una auditoría apartada por ilegible se queda en el outbox después de eliminar la empresa: es su única copia.
- Cada pasada recorre la tabla completa, porque no hay índice por empresa. Sólo ocurre con una eliminación reciente.
- Si un consumidor retenido nunca procesa su mensaje, la fila se queda y la pasada se repite cada 15 min: falla hacia no perder.

### 2.3 Ayudante de pruebas (CA-3)

Un solo `ProjectPersistenceTests.SaveNewProjectAsync(QepApiFactory factory, string name = "Portal de pacientes")`, junto a `NewProject` y
`SaveAsync`, que ya usa. El nombre por defecto es el mismo de `NewProject`, así que las ocho clases quedan igual.

### 2.4 Decisiones tomadas

- Decisión tomada: un plan ilegible se omite en las lecturas de varios proyectos y sigue fallando en la de uno solo; alternativa: que también se omita en el detalle; se deshace con: un cambio en `FindAsync`.
- Decisión tomada: ante un `JsonException` se relee cotización por cotización; alternativa: leer siempre una por una; se deshace con: quitar la relectura en `FindManyAsync`.
- Decisión tomada: el puerto conserva su firma y el proyecto lo registra cada lector; alternativa: devolver también la lista de ilegibles; se deshace con: cambiar la firma del puerto y su doble.
- Decisión tomada: el outbox se purga después de `Completed`, desde `TenantDeletionWorker`; alternativa: un worker aparte; se deshace con: mover la pasada y conservar la columna.
- Decisión tomada: 15 minutos de espera y de reintento; alternativa: otro plazo; se deshace con: cambiar la constante `TenantDeletion.OutboxPurgeDelay`.
- Decisión tomada: las eliminaciones ya completadas no se purgan; alternativa: rellenar la columna para ellas; se deshace con: un `UPDATE` de `outbox_purge_due_at` si el owner lo pide.
- Decisión tomada: `SaveNewProjectAsync` vive en `ProjectPersistenceTests`; alternativa: `ProjectsApiHarness`, que la rama de la 655 está editando; se deshace con: moverlo.
- Decisión tomada: una auditoría apartada por ilegible no se borra del outbox al purgar la empresa; se reconoce porque no tiene su entrada en audit.entries, y la purga termina cuando sólo quedan apartadas; alternativa: marcarla con una columna nueva, que no alcanza las apartadas antes del despliegue; se deshace con: quitar esa condición en TenantOutboxPurge.

### 2.5 Alternativas descartadas

- **Camino corto CA-1: `try/catch` sólo alrededor de `PlanOf`.** No atrapa el `JsonException`, que ocurre antes.
- **Atrapar la página en `ProjectDueSweep`.** Los demás proyectos de la página se quedan sin cobrar: no cumple CA-1.
- **Conversor tolerante en Quotations.** Esconde el dato roto y puede pisarlo al guardar.
- **Camino corto CA-2: `DELETE` en `PlatformTenantDataPurger`.** Pierde auditorías y bajas de cuentas sin procesar, y no alcanza los eventos del cierre.
- **Esperar a los consumidores dentro del purgador.** Bloquea la eliminación y consume sus tres intentos.
- **Columna `tenant_id` o índice por expresión en el outbox.** Obliga a cambiar todos los productores o encarece cada escritura.
- **Construir la purga general del 2026-10-29.** Es otro alcance y otra decisión.
- **Conservarlo y documentarlo.** El CA-2 sólo lo admite si el código muestra que es a propósito, y no lo muestra.

## 3. Código a imitar

| Pieza | Imita |
|---|---|
| Registro del plan ilegible en el adaptador y en `ProjectDueMilestoneReader` | `LogNoPlan` y el `ILogger<…>? logger = null` de `P.Application/ProjectBillingPlanReader.cs` |
| Reclamo de la purga en la cola | `TryClaimAsync` de `Y.Infrastructure/Persistence/TenantDeletionQueue.cs` |
| Pasada en el worker, con un scope por eliminación | `DrainAsync` de `Y.Infrastructure/TenantDeletionWorker.cs` |
| Puerto en Tenancy.Application con adaptador SQL | `Y.Application/ITenantPendingData.cs` y `B/TenantDeletionPendingData.cs` |
| `DELETE` condicionado al inbox procesado | `src/Modules/Buyers/Modules.Buyers.Infrastructure/BuyerHousekeepingWorker.cs` |
| Columna nueva en la entidad | `ProviderOffboarding` en `Y.Domain/TenantDeletion.cs` y `TenancyDbContext.ConfigureTenantDeletion` |
| Pruebas de los procesos | `AFailingProjectDoesNotStopTheOthers` y `AFailingMilestoneDoesNotStopTheOthers` en `TP.IntegrationTests` |
| Prueba del adaptador contra el esquema migrado | `TY.IntegrationTests/TenantDeletionPendingDataTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD, el `Up` no borra datos, sin `docs/estado.md` en la rama, `.cs` con la herramienta de edición, línea `Session:` en cada commit.
- `.claude/rules/projects.md`: una vista de toda la empresa no se cae por un proyecto roto; `ReadAsync` sigue lanzando.
- `.claude/rules/tenancy-y-servicios.md`: eliminar una empresa, `Kept`, y las cuentas las decide `OrphanUserCleanupWorker`.
- `.claude/rules/sql-entre-modulos.md`: el adaptador lee por nombre los inbox de cinco módulos y `audit.entries`; se anota ahí y se amarra con una prueba.
- `.claude/rules/build-y-despliegue.md`: migración aditiva, segura con pods viejos.
- `.claude/rules/pipeline.md`: la marca de pedido eliminado vive en el outbox. Aquí se borran a la vez todos los eventos de la empresa, incluido el
  `created` que esa marca frena, así que la puerta no pierde nada.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada y una corrida a la vez.
- `.claude/rules/infra-valkey-sesiones.md`: no aplica el timbre del outbox; la purga no consume mensajes, corre en el ciclo de `TenantDeletionWorker`.

## 5. Archivos

**Bloque 1**

- `B/ProjectsBillingPlanSource.cs` — modificar: `FindManyAsync` aísla y registra la cotización ilegible.
- `P.Application/ProjectsPorts.cs` — modificar: sólo la documentación de `FindManyAsync`.
- `P.Application/ProjectBillingPlanReader.cs` — modificar: texto de `LogNoPlan` y su comentario.
- `P.Application/ProjectDueMilestones.cs` — modificar: `ProjectDueMilestoneReader` registra el proyecto sin plan.
- `TP.UnitTests/ProjectDueMilestoneReaderTests.cs` — modificar: registro del ausente.
- `TP.IntegrationTests/ProjectsBillingCutWorkerTests.cs` — modificar: plan ilegible en el corte.
- `TP.IntegrationTests/ProjectsMilestoneDueWorkerTests.cs` — modificar: plan ilegible en los hitos.
- `TP.IntegrationTests/ProjectAdvanceApiTests.cs` — modificar: la lista responde y el detalle falla.
- `.claude/rules/projects.md` — modificar: «sin plan» pasa a «sin plan o con un plan ilegible», y dónde se aísla.

**Bloque 2**

- `Y.Domain/TenantDeletion.cs` — modificar: `OutboxPurgeDueAt`, `OutboxPurgeDelay` y su fijación en `Complete`.
- `Y.Application/ITenantDeletionQueue.cs` — modificar: reclamar y terminar la purga.
- `Y.Application/ITenantOutboxPurge.cs` — crear: puerto de la purga.
- `Y.Infrastructure/Persistence/TenantDeletionQueue.cs` — modificar: el SQL de los dos métodos.
- `Y.Infrastructure/Persistence/TenancyDbContext.cs` — modificar: la columna.
- `Y.Infrastructure/Persistence/Migrations/*_AddTenantDeletionOutboxPurge.cs`, su `Designer` y el snapshot — crear con `dotnet ef`.
- `Y.Infrastructure/TenantDeletionWorker.cs` — modificar: la pasada al final de `DrainAsync`.
- `B/TenantOutboxPurge.cs` — crear: el adaptador SQL y la lista de consumidores que retienen.
- `B/Registration/TenancyRegistration.cs` — modificar: registro junto a `ITenantPendingData`.
- `TY.UnitTests/TenantDeletionTests.cs` — modificar: `Complete` fija la fecha.
- `TY.IntegrationTests/TenantDeletionPersistenceTests.cs` — modificar: reclamo y cierre.
- `TY.IntegrationTests/TenantOutboxPurgeTests.cs` — crear: qué borra y qué retiene.
- `TY.IntegrationTests/TenantDeletionApiTests.cs` — modificar: de punta a punta hasta cero filas.
- `.claude/rules/tenancy-y-servicios.md` — modificar: la purga del outbox y declarar ahí un consumidor nuevo con efecto fuera de la empresa.
- `.claude/rules/sql-entre-modulos.md` — modificar: las tablas y columnas que lee `TenantOutboxPurge`.
- `.claude/rules/pipeline.md` — modificar: la nota de `IOrderDeletionGate` («hoy sólo Buyers purga»).
- `README.md` — modificar: una frase donde describe `platform.outbox_messages`.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` — modificar: sólo el texto de `TenantDeletionWorker`.

**Bloque 3**

- `TP.IntegrationTests/ProjectPersistenceTests.cs` — modificar: el único `SaveNewProjectAsync`.
- `TP.IntegrationTests/Project{Advance,BillingCut,ChargeConfirmation,ChargeDraft,Charge,Team,TimeBilling,Time}PersistenceTests.cs` — modificar: borrar
  la copia y llamar al único.

`docs/estado.md` no se toca en la rama.

## 6. Pasos

Las corridas de integración en Windows llevan `-e DOCKER_HOST=npipe://./pipe/kiri`. Cada paso termina en su commit.

### Bloque 1 — Plan ilegible (CA-1)

1. **Registro en los hitos.** Prueba unitaria `ProjectDueMilestoneReaderTests.AProjectWithoutAPlanIsLoggedAndTheOthersAreListed`: dos proyectos, uno
   ausente del doble `FakeProjectsBillingPlanSource`; sale el hito del otro y hay un Error con el id del proyecto y el de la cotización, sin su nombre.
   Cambio: el `ILogger` opcional y el `LoggerMessage` en `ProjectDueMilestoneReader`.
2. **Corte.** Prueba `ProjectsBillingCutWorkerTests.AProjectWithAnUnreadablePlanDoesNotStopTheOthers`, `Theory` con `"\"Weekly\""` y `"99"`: un
   proyecto cotizado por lo ejecutado y uno en blanco, los dos con horas del periodo; se rompe el primero con
   `jsonb_set(project_plan_pricing, '{billingMode}', '<valor>')` en `quotations.quotations`. Afirma: `RunOnceAsync` devuelve 1, un borrador en el
   sano, ninguno en el roto, y un Error de `ILogger<ProjectBillingPlanReader>` con el id del proyecto roto y sin nombres. El logger se sustituye por
   `OpenAsync(configureServices: …)` con `CapturingLogger<ProjectBillingPlanReader>`.
   Cambio: el aislamiento en `FindManyAsync`, con `ILogger<ProjectsBillingPlanSource>` en el constructor, y el texto de `LogNoPlan`.
3. **Hitos.** Prueba `ProjectsMilestoneDueWorkerTests.AProjectWithAnUnreadablePlanDoesNotStopTheOthers`, `Theory` con los mismos dos valores: la
   siembra de `AFailingMilestoneDoesNotStopTheOthers`, rompiendo `project_approval` en `{milestones,0,trigger}` de una de las dos cotizaciones.
   Afirma: 1 cobro en el sano, 0 en el roto, y el Error de `ILogger<ProjectDueMilestoneReader>` con el id del roto. Pasa con los pasos 1 y 2: para ver
   su rojo se escribe antes del cambio del paso 2.
4. **Pantallas.** Prueba `ProjectAdvanceApiTests.AnUnreadablePlanDoesNotBreakTheListButItsOwnBillingFails`: con un plan roto por nombre, la lista de
   proyectos responde 200 con los dos proyectos y `GET …/billing` del roto no responde 200. Rojo antes del paso 2 en la lista.
5. **Regla.** `.claude/rules/projects.md`.

```powershell
dotnet test tests/Modules/Projects/Modules.Projects.UnitTests --filter "FullyQualifiedName~ProjectDueMilestoneReaderTests|FullyQualifiedName~ProjectDueCutReaderTests|FullyQualifiedName~ProjectUnbilledTimeHandlerTests"
dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~ProjectsBillingPlanSourceTests"
dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~UnreadablePlan|FullyQualifiedName~DoesNotStopTheOthers"
```

### Bloque 2 — Outbox de la empresa eliminada (CA-2)

1. **Dominio.** Prueba `TenantDeletionTests.CompletingSchedulesTheOutboxPurge`: `OutboxPurgeDueAt` es `null` al pedirla y `occurredAt` + 15 min al
   completar. Cambio: `public static readonly TimeSpan OutboxPurgeDelay` y `public DateTimeOffset? OutboxPurgeDueAt { get; private set; }`.
2. **Cola y migración.** Pruebas en `TenantDeletionPersistenceTests`: `AnOutboxPurgeIsClaimedOnceUntilItsDelayPasses` (antes de la fecha no sale,
   después sale una vez, un segundo reclamo inmediato no la devuelve y a los 15 min vuelve) y `AFinishedOutboxPurgeIsNotClaimedAgain`. Una eliminación
   `Completed` con la columna en `null` nunca sale. Cambio, en `ITenantDeletionQueue`:

   ```csharp
   Task<IReadOnlyList<TenantOutboxPurgeClaim>> ClaimOutboxPurgesAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
   Task FinishOutboxPurgeAsync(Guid id, CancellationToken cancellationToken);
   public sealed record TenantOutboxPurgeClaim(Guid DeletionId, Guid TenantId);
   ```

   El reclamo exige `status = 'Completed' AND outbox_purge_due_at <= now`. Migración `AddTenantDeletionOutboxPurge`; se revisa que el `Up` sea sólo
   `AddColumn`.
3. **Adaptador.** Pruebas en `TenantOutboxPurgeTests`, contra el esquema migrado, con los workers de fondo del host sin registrar para controlar el
   inbox:
   - `ItDeletesBothShapesOfTheTenantAndKeepsTheRest`: borra una fila con `tenantId` plano y otra con `{ "value": … }`; quedan una de otra empresa, un
     `wholesale-*` de otra empresa donde la eliminada es `buyerTenantId` y un evento de Geography.
   - `AMessageWaitsForEveryConsumerWithAnEffectOutsideTheTenant`: `Theory` con las filas de la tabla de §2.2; con el inbox ausente o sin
     `processed_at` la fila se queda y con todos sus consumidores procesados se borra. `membership-removed` con uno solo de sus dos se queda.
   - `APendingMessageOfAnotherConsumerIsDeleted`: `projects.*` sin ningún inbox se borra.
   - `ItReturnsHowManyRowsItFound`: cuenta también las retenidas; sin filas devuelve 0.
   - `ItDeletesMoreRowsThanOneBatch`: 2500 filas se van en una pasada.
   - `ItsCommandsRunWithTheirOwnTimeoutAndTheContextKeepsItsOwn`: la lectura y el borrado llevan 300 s y el contexto conserva el suyo.

   Cambio: `ITenantOutboxPurge` y `TenantOutboxPurge`, registrado `Scoped`:

   ```csharp
   /// <summary>Borra lo que ya no espera a nadie; devuelve cuántas filas de la empresa encontró, retenidas incluidas.</summary>
   Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken);
   ```
4. **De punta a punta.** Prueba `TenantDeletionApiTests.TheDeletedTenantEndsWithNoOutboxRows`: empresa con membresías y un evento de Proyectos con
   `projectName`; tras `DrainAsync` la eliminación está `Completed` y hay filas; con el reloj 16 min adelante se repite `DrainAsync` (avanzando el
   reloj, con tope de tiempo) hasta que no queden filas en ninguna de las dos formas; las cuentas huérfanas se borraron, las entradas de `audit.entries` de
   la empresa siguen ahí, y otra pasada deja `outbox_purge_due_at` en `null`. Prueba `AFailingOutboxPurgeKeepsTheDeletionCompleted`: con un
   `ITenantOutboxPurge` que lanza, sigue `Completed` y la fecha queda 15 min adelante. Cambio: la pasada en `TenantDeletionWorker`. Las pruebas
   existentes de la clase no cambian lo que afirman.
5. **Reglas y README.**
6. **Auditorías apartadas.** `TenantOutboxPurgeTests.ASetAsideAuditIsKeptAndDoesNotHoldThePurgeOpen`, `Theory` (payload sin `occurredAt`,
   `occurredAt` que no es fecha y `resourceId` demasiado largo): la apartada sigue y, sin otras, `PurgeAsync` devuelve 0; la proyectada se borra.
   `AnAuditProjectedByTheRealWorkerIsDeleted`: la proyecta `AuditProjectionWorker`, con `occurredAt` por debajo del microsegundo.
7. **Fallas y registro.** `TenantDeletionApiTests.AFailingOutboxPurgeDoesNotStopTheOthers`,
   `ProjectsMilestoneDueWorkerTests.TheBillingPlanSourceLogsTheQuotationItLeavesOut` y, en `ProjectsBillingPlanSourceTests`, una base caída y una
   cancelación que no se toman por plan ilegible.

```powershell
dotnet test tests/Modules/Tenancy/Modules.Tenancy.UnitTests --filter "FullyQualifiedName~TenantDeletion"
dotnet test tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~TenantOutboxPurgeTests|FullyQualifiedName~TenantDeletionPersistenceTests|FullyQualifiedName~OutboxRows|FullyQualifiedName~AFailingOutboxPurge|FullyQualifiedName~TheDeletedTenantLeavesNoRowInTheCoveredTables|FullyQualifiedName~AccountsOnlyInTheTenantAreDeletedAndOthersKept"
dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~MultiReplicaInventoryTests|FullyQualifiedName~PeriodicWorkerGuardInventoryTests|FullyQualifiedName~TenancyLayerTests"
```

### Bloque 3 — Ayudante de pruebas (CA-3)

1. Refactor sin comportamiento nuevo: la red son las pruebas existentes de las ocho clases, en verde antes y después. Cambio: agregar el método único,
   borrar las ocho copias y llamarlo. Comprobación: `git grep -c "Task<Project> SaveNewProjectAsync" -- tests` da una sola línea con 1, y el diff no toca ningún
   `Assert`.

```powershell
dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~PersistenceTests"
```

**Choque con la 655** (`feature/project-advance-discount-655`, en curso): las dos ramas editan `ProjectsBillingCutWorkerTests.cs`,
`ProjectChargePersistenceTests.cs`, `ProjectChargeConfirmationPersistenceTests.cs`, `.claude/rules/projects.md` y `README.md`, en partes distintas.
La segunda en mergear trae `develop` y repite la comprobación del bloque 3. Hoy la 655 no agrega otra copia.

## 7. Atajos prohibidos

- Aislar sólo `PlanOf`, o probar sólo con `99`: el nombre desconocido es el caso que tumba la página.
- Un `catch (Exception)` sobre la consulta: escondería una base caída como «plan ilegible».
- Convertir un valor desconocido en `Fixed`, `Executed` o cualquier disparador: cobraría algo que nadie acordó.
- Registrar nombres, montos o el mensaje de la excepción.
- Un `DELETE` del outbox por empresa sin mirar los inbox, o fiarse de `outbox_messages.processed_at`.
- Tomar `processed_at` de audit como prueba de que se proyectó.
- Poner la columna en `null` después de borrar sin una pasada que encuentre cero.
- Borrar por `buyerTenantId`, por `correlation_id` o buscando el id como texto en el payload.
- Rellenar `outbox_purge_due_at` para eliminaciones anteriores, o cualquier borrado en el `Up`.
- Cambiar afirmaciones de pruebas existentes para que pasen.
- Editar la rama de la 655.

## 8. Lo que queda al criterio del implementador

- Los nombres de métodos privados, los textos exactos de los registros y cómo reparte los comentarios.
- La forma del SQL de `TenantOutboxPurge` (una sentencia por evento o una sola con la lista), si los identificadores salen de una lista fija y los
  valores van como parámetros.
- Cómo se siembran las filas de outbox e inbox en las pruebas y qué ayudantes existentes reutiliza.
- Llamar al ayudante calificado o con `using static`, según haya ambigüedad.
- La posición del hito que se rompe, si el de índice 0 no sirve con esa siembra.
