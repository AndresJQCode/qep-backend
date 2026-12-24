# Proyectos: los hitos por fecha quedan cobrables solos

Tarjeta 640 (Trello, `[backend]`): <https://trello.com/c/W0I7ZaLB>. Rebanada 5 de 21, primera de dos tarjetas de backend. Rama
`feature/milestone-auto-640`, desde `develop` `40104b1ff` (ya trae la 633, la 635 y la 638).

Risk: medio. Un proceso sin nadie mirando crea cobros. Lo mitigan que usa el mismo candado que marcar a mano, que cualquier cobro previo del hito
(también anulado) lo frena y que un cobro creado de más se anula con motivo. No hay migración.

## 1. Qué y por qué

Copia literal de la tarjeta:

> **Qué y por qué.** Un hito con fecha no debería depender de que alguien se acuerde: al llegar su día queda cobrable. Necesidad:
> https://trello.com/c/fU1UAO7s. Rebanada 5 de 21, primera de dos tarjetas de backend.
>
> **Contrato aprobado por el owner (2026-12-22, https://trello.com/c/fU1UAO7s):**
> - Sin rutas nuevas. Un proceso programado crea el cobro del hito cuando llega su día en la zona horaria de la empresa.
> - Publica un evento para el aviso; la campana es de la tarjeta siguiente.
> - Lo que no cambia: los hitos que no van por fecha se siguen marcando a mano, y un hito por fecha también se puede marcar a mano antes.
>
> **Criterios de aceptación:**
> - El hito queda cobrable el día de su fecha en la zona de la empresa, no en UTC.
> - Con dos réplicas corriendo nace un solo cobro y sale un solo evento.
> - Si el proceso estuvo apagado ese día, lo recupera en la corrida siguiente.
> - Un hito anulado, o cuyo cobro se anuló, no se vuelve a marcar solo.
> - Un hito ya marcado a mano no crea otro cobro.
>
> **Fuera de esta rebanada:** el corte mensual por horas (10).
>
> **Habilita:** ninguna.
>
> **Decisiones pendientes del owner:** ninguna.

En los pasos, los criterios se citan en ese orden como CA-1 a CA-5.

Prototipo: ninguno

Necesidad: https://trello.com/c/fU1UAO7s

Evidencia: ninguna

(No hay ruta, campo ni pantalla nueva: el cobro sale por `GET …/billing` con la forma que ya tiene.)

## 2. Diseño

**Términos.** **Cobro** (`ProjectCharge`): lo que se le cobra al cliente de un **Proyecto** en un momento dado, antes y después de facturarlo.
_Evitar:_ cuenta de cobro. Ya está así en `docs/glosario.md` (lo agregó la 633): el glosario no cambia.

### Lo que ya existe

- La fecha de un hito está congelada en `ProjectApproval.Milestones` (jsonb `quotations.quotations.project_approval`), y Proyectos la lee sólo
  por `IProjectsBillingPlanSource` (`ProjectsBillingMilestone.Trigger` y `.Date`). Sólo un plan `Fixed` puede tener hitos `Date`: en `Executed`,
  Cotizaciones admite únicamente un hito `Approval`. Un proyecto en blanco no tiene hitos.
- Marcar a mano (`ChargeProjectMilestoneHandler`) usa `ProjectChargeWriter.MarkAsync`: transacción, consecutivo con el candado de la fila del
  contador de la empresa, lectura del cobro más reciente ya con el candado, `ProjectCharge.Mark` (nace `Confirmed`), auditoría y commit.
- Anular un hito pendiente crea un cobro que nace `Voided`. Por eso «hito anulado» y «cobro anulado» se ven igual: **el hito tiene algún cobro**.
- La zona de la empresa es `Tenant.TimeZone`, leída por `ITenantClock`.

### Piezas

| Capa | Pieza | Qué hace |
| --- | --- | --- |
| Domain | `ProjectDateMilestone.IsDue(trigger, date, today)` (nuevo, estático y puro) | Verdadero si el disparador es `Date`, hay fecha y `date <= today`. El `<=` recupera los días perdidos (CA-3) |
| Application | `IProjectDueMilestoneFeed` (puerto nuevo) | Las empresas con proyectos nacidos de cotización y, por empresa, esos proyectos (`Id`, `QuotationId`, `Name`) por páginas, ordenados por `Id` |
| Application | `IProjectChargeRepository.ListTouchedMilestonesAsync` (método nuevo) | En una consulta, los pares proyecto-hito que tienen algún cobro, en **cualquier** estado |
| Application | `ProjectDueMilestoneReader` (nuevo) | De una página de proyectos, los hitos vencidos que nadie ha tocado. «Hoy» sale de la zona de la empresa |
| Application | `ProjectChargeWriter.ChargeDueMilestoneAsync` (método nuevo) | Crea el cobro como sistema, bajo el mismo candado. Devuelve `false` si el hito ya tiene algún cobro |
| Application | `IProjectChargeEventPublisher` (puerto nuevo), `ProjectsEventNames.MilestoneDue` | El evento del aviso |
| Application | `IProjectsAuditPublisher.PublishSystem` (método nuevo) | La auditoría sin persona detrás |
| Infrastructure | `ProjectDueMilestoneFeed`, `ProjectChargeEventPublisher`, y los métodos nuevos en `ProjectChargeRepository` y `ProjectsAuditPublisher` | Los adaptadores |
| Infrastructure | `ProjectsMilestoneDueWorker` (nuevo) | El ciclo, el recorrido por empresas y un scope por hito |

### Cómo corre

1. `ProjectsMilestoneDueWorker` usa `PeriodicLoop` con `PeriodicSchedule.Immediately` y `PeriodicClock.WithNow`, cada
   `Projects:Workers:MilestoneDueIntervalMinutes` (15 por defecto, mínimo 1). El hito queda cobrable a más tardar ese tiempo después de la
   medianoche de la empresa. `Projects:Workers:Enabled` lo apaga junto con el del cronómetro.
2. `TenantSweep.RunAsync` con `TenantSweepGuards.ForModule(TenantModuleKeys.Projects.Value)`: no toca una empresa con la eliminación pedida ni
   una con Proyectos apagado, y aísla el fallo de cada una.
3. Dentro de cada empresa, primero `ITenantDirectory.GetStatusAsync`: si no está `Active`, no hace nada. Al reactivarla, la corrida siguiente
   recupera lo pendiente. Es el criterio de `LoansGenerationProcessor`, que también crea dinero; además, la campana descarta eventos de más de 24
   horas (`InAppOutboxConsumer.MaxEventAge`) y el aviso se perdería durante la suspensión.
4. Recorre **todas** las páginas de proyectos (200 por página, siguiendo después del último `Id`). Por página hace una consulta de proyectos, una
   de planes (`FindManyAsync`) y una de hitos tocados. No sirve un tope fijo por pasada: qué proyecto tiene un hito vencido sólo se sabe después
   de leer su plan, y los primeros 200 taparían para siempre a los demás.
5. `today = new TenantCalendar(now, calendar.TimeZone).Today`, con `now` del tick y `calendar` de `ITenantClock`. Así la fecha, `CreatedAt` y
   `occurredAt` salen del mismo instante.
6. Cada hito vencido se crea en **su propio scope y transacción**. El fallo de uno se registra con su id y el tipo de excepción, y los demás
   siguen; se reintenta en el tick siguiente porque continúa sin cobro.

### Un solo cobro y un solo evento

`ChargeDueMilestoneAsync` abre la transacción, llama a `IProjectChargeNumberGenerator.NextAsync` (candado de la fila del contador) y **sólo
entonces** lee `FindLatestOfMilestoneAsync`. Si hay un cobro, en el estado que sea, suelta la transacción sin commit (el número vuelve) y devuelve
`false`. Si no hay, guarda el cobro, la auditoría y el evento en un mismo `SaveChanges`, y hace commit. La segunda réplica espera el commit de la
primera, ve su cobro y sale sin publicar. Vale también contra alguien que marca o anula el hito en ese instante. El índice
`IX_project_charges_live_milestone` queda como red. La lectura de hitos tocados del paso 4 sólo evita trabajo; no es la defensa.

La diferencia con marcar a mano es deliberada: a mano, un cobro anulado deja volver a marcar; el proceso no (CA-4).

### Quién lo creó

- `HttpExecutionContext.SubjectId` lanza fuera de una petición, así que el camino nuevo no usa `IExecutionContext` ni `ProjectsCaller`.
- `CreatedByMemberId` queda `null`, un valor que la 633 ya admite (D-16).
- La auditoría es `projects.charge.created` sobre `charge`, con los mismos `CreatedFields` que a mano, actor `Guid.Empty` y
  `AuditActorType.System`. No se crea una acción nueva: es el mismo hecho con otro actor. El aviso del cronómetro no audita, pero aquí nace un
  cobro y debe quedar rastro.

### El evento

`projects.milestone.due.v1`, en `platform.outbox_messages` por `ProjectsDbContext.Outbox`, con `correlation_id` igual al id del cobro:

```
{ tenantId, projectId, projectName, milestoneId, milestoneName, chargeId, dueOn, occurredAt }
```

`dueOn` es la fecha del hito (`yyyy-MM-dd`), no el día en que corrió. Lleva los nombres porque la tarjeta 641 debe «nombrar el proyecto y el hito»
y Notifications no referencia Projects; `ProjectQuotationEvents.ScopeSubmitted` ya lo hace. No lleva montos ni destinatarios: quién tiene
`projects.billing.manage` lo resuelve la 641 al crear el aviso. Hasta que la 641 llegue nadie lo consume, y eso no rompe nada.

### Casos que conviene tener claros

- **Proyecto pausado:** también se cobra. El contrato no hace excepción y a mano ya se puede (633, D-15).
- **Proyecto creado después de la fecha del hito:** el cobro nace en la primera corrida después de crearlo.
- **Primer despliegue:** los hitos por fecha ya vencidos que nadie ha tocado quedan cobrables en la primera corrida, uno por hito. Es CA-3.
- **Plan que falta en una cotización:** ese proyecto se salta, como en `ProjectAdvanceReader.ListWaitingAsync`.

### Cambios de contrato

Ninguno en HTTP. `createdByName` ya podía ser `null`; ahora también lo es en un cobro creado por el proceso. El único contrato nuevo es el evento
de arriba, que se comenta en la tarjeta 641 al cerrar.

### Migración

No hay: no cambia ninguna tabla. Se usan `IX_project_charges_tenant_project` y `IX_projects_tenant_status`. Durante el rollout, un pod viejo sin
el worker no estorba. El purgador de empresas no cambia.

### Alternativas descartadas

- **Camino corto: llamar a `MarkAsync` desde el worker.** Lanza sin petición HTTP, y volvería a marcar un hito anulado (rompe CA-4).
- **Una columna o tabla «ya marcado por el proceso».** Duplica lo que el cobro ya dice y se puede desincronizar.
- **Reclamar por (empresa, día), como `TenantRunStore` de Préstamos.** Un hito que falló o un proyecto creado al mediodía esperaría a mañana.
- **SQL crudo sobre el jsonb de la aprobación para filtrar por fecha.** Lee la tabla de otro módulo por nombre y se salta
  `IProjectsBillingPlanSource`. Leer planes por página alcanza para una pasada cada 15 minutos.
- **Calcular «cobrable» al leer, sin crear el cobro.** No habría número, evento ni nada que facturar; el contrato pide crear el cobro.
- **Candado en Valkey o un advisory lock nuevo.** El candado del consecutivo ya ordena esta carrera y también la de los clics.

Decisión abierta para el owner: ninguna.

## 3. Código a imitar

Rutas desde la raíz del repo; `P` es `src/Modules/Projects`.

| Pieza nueva | Se imita de |
| --- | --- |
| `ProjectsMilestoneDueWorker` | `P/Modules.Projects.Infrastructure/ProjectsTimerRunningLongWorker.cs` |
| El recorrido por páginas | `src/Modules/Support/Modules.Support.Infrastructure/SupportAutoCloseWorker.cs` |
| Saltar la empresa no activa | `src/Modules/Loans/Modules.Loans.Infrastructure/Generation/LoansGenerationProcessor.cs` |
| `ProjectDateMilestone` | `P/Modules.Projects.Domain/ProjectAdvance.cs` |
| `ProjectDueMilestoneReader` | `ProjectAdvanceReader.ListWaitingAsync`, en `P/Modules.Projects.Application/ProjectAdvances.cs` |
| `IProjectDueMilestoneFeed` | `src/Modules/Support/Modules.Support.Application/ISupportAutoCloseFeed.cs` |
| `ProjectDueMilestoneFeed` | `P/Modules.Projects.Infrastructure/Persistence/TimerRunningLongStore.cs` |
| `ListTouchedMilestonesAsync` | `ListPaidMilestonesAsync`, en `P/Modules.Projects.Infrastructure/Persistence/ProjectChargeRepository.cs` |
| `ChargeDueMilestoneAsync` | `CreateUnderLockAsync`, en `P/Modules.Projects.Application/ProjectCharges.cs` |
| `PublishSystem` | `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportAuditPublisher.cs` |
| `IProjectChargeEventPublisher` (el puerto) | `src/Modules/Purchases/Modules.Purchases.Application/IPurchaseOrderEventPublisher.cs` |
| `ProjectChargeEventPublisher` (el adaptador) | `P/Modules.Projects.Infrastructure/TimerRunningLongEventPublisher.cs` |
| Pruebas del worker | `tests/Modules/Projects/Modules.Projects.IntegrationTests/TimerRunningLongWorkerTests.cs` |
| Prueba con un candado retenido a mano | `HoldExclusiveAsync`, en `ProjectsApiHarness.cs` de la misma carpeta |

## 4. Reglas del repo que aplican

- `.claude/rules/projects.md`:
  - «Marcar un hito toma el candado del consecutivo ANTES de leer el cobro del hito».
  - «El dinero de un proyecto sale sólo por `IProjectsBillingPlanSource` y de lo congelado».
  - Los hitos se buscan por **proyecto e hito**, nunca sólo por hito: los ids se repiten entre cotizaciones.
  - «Hoy» es el de la empresa (`ITenantClock`), nunca `DateTime.UtcNow`.
- `.claude/rules/tenancy-y-servicios.md`: «La guarda de eliminación» (sin caché, por empresa) y «Un worker periódico nuevo» (`PeriodicLoop`,
  `TenantSweep`, entrada en `PeriodicWorkerGuardInventory`).
- `.claude/rules/build-y-despliegue.md`: un hosted service nuevo se clasifica en `MultiReplicaInventory`, en el mismo commit y con su evidencia.
- `.claude/rules/sql-entre-modulos.md`: no se lee `quotations.*` por nombre de columna.
- `.claude/rules/infra-valkey-sesiones.md`: no aplica en la práctica; este worker no usa Valkey.
- `CLAUDE.md`: auditoría y outbox en la misma transacción; Application no referencia EF Core ni Npgsql; todo método de repositorio recibe
  `tenantId` (la única excepción es listar ids de empresas, como `TimerRunningLongStore.ListTenantIdsAsync`); TDD con evidencia literal; los
  `.cs` se editan con la herramienta de edición, no con PowerShell; `docs/estado.md` no se toca en la rama.

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `P/Modules.Projects.Domain/ProjectDateMilestone.cs` (nuevo) | La regla de cuándo vence un hito por fecha |
| `P/Modules.Projects.Application/ProjectDueMilestones.cs` (nuevo) | El puerto `IProjectDueMilestoneFeed`, sus records y `ProjectDueMilestoneReader` |
| `P/Modules.Projects.Application/IProjectChargeEventPublisher.cs` (nuevo) | El puerto del evento |
| `P/Modules.Projects.Application/ProjectCharges.cs` | `ProjectChargeWriter.ChargeDueMilestoneAsync` |
| `P/Modules.Projects.Application/ProjectsPorts.cs` | `ListTouchedMilestonesAsync` con su record, y `PublishSystem` |
| `P/Modules.Projects.Application/ProjectsEventNames.cs` | `MilestoneDue`, con el payload documentado |
| `P/Modules.Projects.Infrastructure/Persistence/ProjectDueMilestoneFeed.cs` (nuevo) | Las consultas de empresas y de páginas de proyectos |
| `P/Modules.Projects.Infrastructure/Persistence/ProjectChargeRepository.cs` | La consulta de hitos tocados |
| `P/Modules.Projects.Infrastructure/Persistence/ProjectsAuditPublisher.cs` | La entrada de auditoría del sistema |
| `P/Modules.Projects.Infrastructure/ProjectChargeEventPublisher.cs` (nuevo) | Escribe el evento en el outbox del contexto |
| `P/Modules.Projects.Infrastructure/ProjectsMilestoneDueWorker.cs` (nuevo) | El proceso programado |
| `P/Modules.Projects.Infrastructure/ProjectsWorkerOptions.cs` | `MilestoneDueIntervalMinutes = 15` |
| `P/Modules.Projects.Infrastructure/ProjectsInfrastructureExtensions.cs` | Registra los adaptadores y el worker, dentro del `if` de `Enabled` |
| `src/Bootstrapper/Registration/ProjectsRegistration.cs` | Registra `ProjectDueMilestoneReader` junto a `ProjectAdvanceReader` |
| `src/Api/appsettings.example.json` | La opción nueva en `Projects:Workers` |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Entrada `Idempotent`, con el candado del consecutivo como evidencia |
| `tests/ArchitectureTests/ArchitectureTests/PeriodicWorkerGuardInventory.cs` | Entrada `Sweep`, `Sweep` |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectDateMilestoneTests.cs` (nuevo) | La regla de vencimiento |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectDueMilestoneReaderTests.cs` (nuevo) | Qué hitos se eligen |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargesHandlerTests.cs` | Compila con el constructor nuevo del writer |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargeInvoicePaymentHandlerTests.cs` | Lo mismo |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` | Los dobles de los puertos nuevos y de los métodos agregados |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectDueMilestonePersistenceTests.cs` (nuevo) | Las consultas y el alta como sistema, contra Postgres |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMilestoneDueWorkerTests.cs` (nuevo) | Los criterios de aceptación, de punta a punta |
| `README.md` | Subsección «Hitos por fecha (tarjeta 640)» dentro de «Proyectos (plan de cobro)» |
| `.claude/rules/projects.md` | Una regla: el proceso no vuelve a marcar un hito con **cualquier** cobro, y por qué difiere de marcar a mano |

## 6. Pasos

Las pruebas de integración usan `SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed)`, cuyo hito «Cierre» (`ClosingMilestone`) vence
el 2027-03-31, y la empresa sembrada en `America/Bogota`. Los workers ya están apagados en el host de pruebas: el instante es un argumento de
`RunOnceAsync(now)`. Cada paso termina en un commit.

### Bloque 1: la regla, la lectura y el alta (pasos 1 a 3)

1. **La regla de vencimiento.**
   - Prueba: `ProjectDateMilestoneTests.OnlyADateMilestoneOfTodayOrEarlierIsDue` (teoría con fechas literales). Para «hoy» 2027-03-31: `Date` del
     30 y del 31, sí; `Date` del 1 de abril, no; `Date` sin fecha, no; `Approval`, `PhaseDelivery` y `Closing`, no, aunque traigan fecha.
   - Cambio: `ProjectDateMilestone`.
2. **Qué hitos están vencidos y sin tocar.** (CA-1, CA-4, CA-5)
   - Pruebas unitarias, en `ProjectDueMilestoneReaderTests`:
     - `TodayIsTheOneOfTheCompanyZone`: con `now` 2027-03-31T04:59Z y Bogotá no sale el hito del 31; a las 05:00Z sí. Con Madrid sale desde
       2027-03-30T22:00Z.
     - `AMilestoneWithAnyChargeIsSkipped`: no sale con un cobro `Confirmed`, uno anulado después de marcarlo, ni uno que nació `Voided`.
     - `TheSameMilestoneIdInAnotherProjectIsStillDue`: dos proyectos con el mismo id de hito, uno con cobro; sale sólo el del otro.
     - `AProjectWithoutAPlanDoesNotStopThePage`: el proyecto sin plan se salta y el siguiente sale.
   - Pruebas de integración, en `ProjectDueMilestonePersistenceTests`:
     - `TheFeedPagesOnlyProjectsFromAQuotationOfThatTenant`: dos páginas de a uno sin repetir ni saltar; no salen el proyecto en blanco ni el de otra
       empresa.
     - `TouchedMilestonesIncludeEveryStatusButNotTheSupport`: salen los pares con cobro `Confirmed` y `Voided`; el soporte, que no tiene hito, no.
   - Cambio: `IProjectDueMilestoneFeed` y su adaptador, `ListTouchedMilestonesAsync`, `ProjectDueMilestoneReader` y sus registros.
3. **Crear el cobro como sistema, con su evento.** (CA-4, CA-5)
   - Pruebas de integración, en `ProjectDueMilestonePersistenceTests`, sin petición HTTP:
     - `ADueMilestoneIsChargedWithItsAuditAndItsEvent`: devuelve `true`. El cobro queda `Confirmed`, número 1, concepto «Cierre», moneda USD, base
       1000000 y sin autor. Hay una entrada `projects.charge.created` con actor `System` y `Guid.Empty`. El único `projects.milestone.due.v1` trae
       las ocho claves con sus valores literales (`dueOn` `2027-03-31`) y ninguna de monto.
     - `AMilestoneWithAChargeIsLeftAloneAndTheNumberReturns` (teoría: `Confirmed` y `Voided`): devuelve `false`, no agrega cobro, auditoría ni
       evento, y el cobro siguiente de la empresa toma el número que sigue, sin hueco.
   - Cambio: `ChargeDueMilestoneAsync`, `PublishSystem`, `IProjectChargeEventPublisher` y su adaptador, `ProjectsEventNames.MilestoneDue`.
   - Al final del bloque, `ProjectChargesHandlerTests`, `ProjectChargeInvoicePaymentHandlerTests` y
     `ProjectChargesApiTests.TwoClicksAtOnceLeaveOneCharge` siguen en verde: marcar a mano no cambió.

### Bloque 2: el proceso programado (pasos 4 a 7)

4. **El worker y sus inventarios.** (CA-1, CA-3)
   - Pruebas, en `ProjectsMilestoneDueWorkerTests`:
     - `TheMilestoneIsChargeableOnItsDayInTheCompanyZone`: la corrida de 2027-03-31T04:59Z devuelve 0 y no deja nada; la de las 05:00Z devuelve 1.
       `GET …/billing` muestra el `chargeId` del hito, y los hitos de anticipo, entrega y soporte siguen sin cobro.
     - `ADayWithTheProcessOffIsRecoveredOnTheNextRun`: la primera corrida es el 2027-04-05; crea el cobro y el evento dice `dueOn` `2027-03-31`. Otra
       corrida devuelve 0 y no agrega nada.
     - `APausedProjectIsChargedToo`: con el proyecto pausado, la corrida del día devuelve 1.
   - En rojo también, al registrar el worker: `MultiReplicaInventoryTests` y `PeriodicWorkerGuardInventoryTests`, hasta agregar sus entradas.
   - Cambio: `ProjectsMilestoneDueWorker`, la opción, el registro, `appsettings.example.json` y los dos inventarios, en el mismo commit.
5. **Dos réplicas.** (CA-2)
   - Prueba: `TwoReplicasAtOnceLeaveOneChargeAndOneEvent`. La prueba crea la fila del contador marcando otro hito, la bloquea en una conexión aparte
     (`SELECT … FOR UPDATE`), lanza dos instancias del worker, espera en `pg_stat_activity` a que las **dos** sesiones estén bloqueadas y suelta. La
     suma de lo que devuelven es 1; quedan un cobro del hito, un evento y ningún hueco de número. Sin esa espera, una réplica podría terminar antes
     de que la otra lea, y la prueba pasaría sin candado.
   - Cambio: no se espera ninguno. Para tener el RED se corre una vez con la lectura del cobro puesta antes del candado, se guarda la salida y se
     deshace.
6. **Lo que una persona ya tocó no se repite.** (CA-4, CA-5)
   - Pruebas, por las rutas reales:
     - `AMilestoneMarkedByHandIsNotChargedAgain`: se marca antes de su fecha; la corrida del día devuelve 0, hay un cobro y ningún evento.
     - `AVoidedMilestoneOrChargeIsNotMarkedAgain` (teoría): anular el hito pendiente, o marcarlo y anular su cobro; la corrida devuelve 0 y no hay
       evento.
   - Cambio: no se espera ninguno; el RED se obtiene como en el paso 5, dejando pasar un cobro `Voided`.
7. **Las guardas, el aislamiento y los documentos.**
   - Pruebas:
     - `ATenantBeingDeletedGetsNoCharge`.
     - `ATenantWithProjectsOffIsChargedWhenItIsTurnedOn`.
     - `ASuspendedTenantIsChargedWhenItIsActiveAgain`.
     - `AFailingMilestoneDoesNotStopTheOthers`: dos proyectos con un hito vencido; el alta de uno falla y el otro queda cobrado.
     - En las que recuperan, la corrida siguiente devuelve 1.
   - Cambio: la revisión del estado de la empresa y el `try/catch` por hito; después, `README.md` y `.claude/rules/projects.md`.

Al final de cada bloque se corren completas las clases nuevas y `ProjectChargesApiTests`. El gate lo corre la sesión que cierra la rama.

## 7. Atajos prohibidos

Se aplica la regla de `docs/atajos.md` del plugin; en esta tarjeta no hay ningún atajo aprobado. Los que tientan:

- Calcular «hoy» con `DateTime.UtcNow`, `now.UtcDateTime` o la zona del servidor, o fijar `America/Bogota`.
- Comparar con `date == today`: pierde los días con el proceso apagado.
- Un `lock`, un `SemaphoreSlim` o un «ya corrí hoy» en memoria: no protege entre réplicas.
- Leer el cobro del hito antes del consecutivo, o confiar en que el índice único atrape la carrera.
- Reusar la condición de marcar a mano (`Status is not Voided`): vuelve a marcar lo anulado.
- Buscar los cobros sólo por `milestoneId`.
- Publicar el evento después del commit o en otro `SaveChanges`.
- Fingir un `IExecutionContext` o inventar un usuario «sistema» para reusar `MarkAsync`, o auditar como `Human`.
- Copiar el alta en el worker o hacer `INSERT` por SQL en vez de pasar por `ProjectChargeWriter` y `ProjectCharge.Mark`.
- Un `PeriodicTimer` propio, o entradas `NotNeeded` o `Gap` en los inventarios para que pasen.
- Un tope fijo de proyectos por pasada, o una consulta de plan por proyecto.
- Agregar la campana, el `kind` `ProjectMilestoneDue` o un consumidor: son de la tarjeta 641.
- Un `catch` vacío. Cada fallo se registra con su id y el tipo de excepción, sin montos ni nombres.
- Una prueba de réplicas que sólo haga `Task.WhenAll`, sin forzar que las dos lleguen al candado.

## 8. Lo que queda al criterio del implementador

- Los nombres de los records internos y de las variables, y cómo se reparten los tipos dentro de `ProjectDueMilestones.cs`.
- Si `ChargeDueMilestoneAsync` comparte un paso privado con `CreateUnderLockAsync` o lo repite en pocas líneas, mientras el orden (transacción,
  número, lectura) quede visible y marcar a mano no cambie.
- La expresión de EF para seguir después de un `Id`, siempre que se traduzca a SQL y el orden sea el mismo de la comparación.
- El orden en que se crean los cobros dentro de una página; se sugiere por fecha del hito.
- Los textos y niveles de los `LoggerMessage`, y los ayudantes de las pruebas.
- Cómo se provoca el fallo en `AFailingMilestoneDoesNotStopTheOthers`, por un borde y sin simular clases propias.

## Desviaciones registradas al implementar

- **Paso 6 (guardas).** El RED relajó la guarda del escritor y la del lector (`ListTouchedMilestonesAsync`) a la vez: con una sola relajada, la otra
  sigue defendiendo y la prueba no se pone en rojo.
- **Paso 5 (dos réplicas).** `TwoReplicasAtOnceLeaveOneChargeAndOneEvent` afirma además que ninguna réplica registró un error, con un `CapturingLogger`:
  el índice único y `TenantSweep` ocultan la carrera en el resultado observable (un solo cobro, un solo evento) y sólo el error registrado la delata.
- **Paso 7 (empresa suspendida).** La API responde 403 a una empresa suspendida, así que la prueba afirma 0 cobros y 0 eventos mientras está
  suspendida, y el cobro (y su evento) después de reactivarla.
- **Paso 7 (fallo de un hito).** El fallo de un hito se provoca con un disparador de Postgres `BEFORE INSERT` sobre `projects.project_charges`: es un
  borde real y no un doble.
- **Visibilidad tras traer `develop`.** La tarjeta 685 dejó `ProjectChargeTarget` como `internal`, así que `ProjectDueMilestone`,
  `ProjectDueMilestoneReader.ListDueAsync` y `ProjectChargeWriter.ChargeDueMilestoneAsync` son `internal`, y `Modules.Projects.Application` da
  `InternalsVisibleTo` a `Modules.Projects.Infrastructure` y a `Modules.Projects.IntegrationTests`. El csproj de Application no estaba en `Archivos`.
- **Tamaño de página del worker.** `ProjectsMilestoneDueWorker.PageSize` pasó de constante a propiedad `internal` (por defecto
  `DefaultPageSize = 200`) para que `EveryProjectOfTheCompanyIsChargedAcrossPages` recorra varias páginas sin sembrar cientos de proyectos.
