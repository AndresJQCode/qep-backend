# 653 — Proyectos: corte mensual automático con aviso

- Tarjeta: 653, <https://trello.com/c/1WpNezDr>. Rebanada 10 de 21.
- Rama: `feature/project-monthly-cut-653`, desde `develop` `f2c173400` (ya trae 640, 641, 650 y 651).

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects`, `N` es `src/Modules/Notifications/Modules.Notifications`, `B` es
`src/Bootstrapper`, `T` es `tests/Modules/Projects/Modules.Projects` y `TN` es `tests/Modules/Notifications/Modules.Notifications`
(`P.Domain/X.cs` es `src/Modules/Projects/Modules.Projects.Domain/X.cs`). «Spec 640», «641» y «650» son los de esas tarjetas en esta carpeta.

Risk: medio. Un proceso sin nadie mirando reclama horas y crea borradores. Lo mitigan que el borrador nunca se confirma solo, que se puede borrar,
que usa el mismo candado que crearlo a mano y que cada corte se atiende una sola vez.

**Copia literal del pedido:**

> 653 - [backend] Proyectos: corte mensual automático con aviso
>
> Qué y por qué. Al terminar el día de corte, el borrador del cobro por horas aparece solo y se avisa a quien administra los cobros. Necesidad:
> https://trello.com/c/fU1UAO7s. Rebanada 10 de 21.
>
> Contrato aprobado por el owner (2026-12-22, https://trello.com/c/fU1UAO7s):
> - Sin rutas nuevas. Un proceso programado crea el borrador con las mismas reglas de `POST /projects/{id}/charges/drafts`.
> - Aviso nuevo en la campana con `kind` `ProjectCutReady` (propuesto), para los miembros con `projects.billing.manage`. Los datos que trae se
>   comentan al cerrar.
> - Lo que no cambia: el borrador nunca se confirma solo, y se puede seguir cobrando fuera de corte.
>
> Términos:
> - Corte (`BillingCut`): día del mes en que las horas sin cobrar pasan a un Cobro en borrador. nuevo
>
> Criterios de aceptación:
> - CA-1 El borrador nace al terminar el día de corte en la zona horaria de la empresa, también en febrero y con «último día».
> - CA-2 Con dos réplicas nace un solo borrador y sale un solo aviso por persona.
> - CA-3 Sin horas por cobrar, o con un borrador abierto, no crea otro.
> - CA-4 Una hora registrada tarde entra en el corte siguiente.
> - CA-5 Si el proceso estuvo apagado ese día, lo recupera en la corrida siguiente.
> - CA-6 El fallo de un proyecto no frena el corte de los demás.
>
> Fuera de esta rebanada: el descuento del anticipo (11).
>
> Habilita: https://trello.com/c/AJaApJgA (654, frontend: el aviso nombra el proyecto y al abrirlo lleva al borrador del corte; si ya se confirmó o
> se borró, lleva a los cobros del proyecto).
>
> Decisiones pendientes del owner: ninguna.

## 1. Qué y por qué

Que el cobro por horas no dependa de que alguien se acuerde: al terminar el día de corte nace el borrador y la campana lo avisa.

Criterios de aceptación (copiados de la tarjeta):

- **CA-1** El borrador nace al terminar el día de corte en la zona horaria de la empresa, también en febrero y con «último día».
- **CA-2** Con dos réplicas nace un solo borrador y sale un solo aviso por persona.
- **CA-3** Sin horas por cobrar, o con un borrador abierto, no crea otro.
- **CA-4** Una hora registrada tarde entra en el corte siguiente.
- **CA-5** Si el proceso estuvo apagado ese día, lo recupera en la corrida siguiente.
- **CA-6** El fallo de un proyecto no frena el corte de los demás.

Prototipo: ninguno

Necesidad: https://trello.com/c/fU1UAO7s

Evidencia: ninguna

## 2. Diseño

### 2.1 Términos

- **Corte** (`BillingCut`): día del mes en que las horas sin cobrar pasan a un **Cobro** en borrador. Ya está así en `docs/glosario.md`.
- **Cobro** (`ProjectCharge`), **Por lo ejecutado** (`Executed`), **Registro de tiempo** (`TimeEntry`), **Proyecto en blanco** y **Empresa**
  (`Company`), como en el glosario. «La zona de la empresa» de la tarjeta es la del **Espacio de trabajo** (`Tenant.TimeZone`, por `ITenantClock`).

«Atendido» es un corte que el proceso ya miró, haya creado borrador o no. Sólo es un nombre del código.

### 2.2 Lo verificado en el código

| Hecho | Consecuencia |
| --- | --- |
| `BillingCutSchedule.LastBefore(today)` da el último corte **estrictamente anterior** a hoy, y tras un cambio de día, el que de verdad pasó. | «Terminó el día de corte» es que ese corte sea posterior al último atendido. No se calcula en otro sitio. |
| Nada guarda qué corte se procesó. Un borrador se puede borrar, y un corte sin horas no deja cobro. | No se puede deducir de `project_charges`: hace falta una marca propia (§2.4). |
| `ProjectChargeWriter.CreateDraftAsync` usa `IExecutionContext` y `ProjectsCaller`; fuera de una petición `SubjectId` lanza. | El proceso necesita su propio método, que comparta el cuerpo. |
| `CreateUnderNumberLockAsync` sale sin confirmar si `decide` da `null`: el número vuelve. | Un corte sin nada que cobrar no deja huecos en la numeración. |
| `ListClaimableAsync` trae **todo** lo facturable sin cobrar con fecha `<= through`. | Lo tardío y lo de cortes perdidos entra solo, marcado `late`. |
| `ProjectStatus` sólo tiene `Active` y `Paused`; un proyecto no se termina ni se archiva. | No hay regla que escribir para proyectos terminados. |
| `IProjectDueMilestoneFeed` deja por fuera los proyectos en blanco. | El corte sí los necesita: tiene su propia lectura. |
| `InAppOutboxConsumer` descarta eventos de más de 24 horas y ya frena una empresa que se elimina. | El evento nace con el borrador, en el instante de la corrida. |

### 2.3 Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `BillingCutSchedule.DueOn(today, handledThrough)` | Domain, función pura | El corte que falta atender, o `null` |
| `IProjectBillingCutFeed`, `ProjectBillingCutProject` | Puerto en Application | Empresas con proyectos y, por empresa, sus proyectos por páginas, con la marca de cada uno |
| `ProjectDueCutReader`, `ProjectDueCut` | Application, sólo lectura | De una página, los cortes por atender, listos para crear |
| `IProjectBillingCutMarks.TryHandleAsync` | Puerto en Application | Marca el corte como atendido; `true` sólo para quien gana |
| `ProjectChargeWriter.CreateCutDraftAsync` | Application | Crea el borrador como sistema, bajo el candado del consecutivo |
| `IProjectChargeEventPublisher.PublishCutReady`, `ProjectsEventNames.CutReady` | Application | El evento del aviso |
| `ProjectBillingCutMark`, `ProjectBillingCutMarks`, `ProjectBillingCutFeed` | Infrastructure | La tabla y los adaptadores |
| `ProjectsBillingCutWorker` | Infrastructure, `BackgroundService` | El ciclo, el recorrido y un scope por proyecto |
| Migración `AddProjectBillingCuts` | Infrastructure | La tabla y su punto de partida |
| `ProjectCutEvents.Ready`, `InAppNotificationKind.ProjectCutReady` | Notifications | La copia del nombre del evento y el tipo del aviso |

**Un worker aparte, no el de hitos.** El repo tiene un worker por trabajo (`ProjectsTimerRunningLongWorker`, `ProjectsMilestoneDueWorker`), con su
intervalo y su entrada propia en los dos inventarios. Además recorre otros proyectos (los en blanco) y su fallo no debe tapar el de los hitos.

### 2.4 Qué corte ya se atendió

Tabla nueva `projects.project_billing_cuts`, una fila por proyecto:

| Columna | Tipo | Qué es |
| --- | --- | --- |
| `project_id` | `uuid`, llave primaria, FK a `projects` en cascada | El proyecto |
| `tenant_id` | `uuid` | La empresa |
| `handled_through` | `date` | Todo corte con esta fecha o anterior está atendido |
| `updated_at` | `timestamptz` | Cuándo se movió |

`TryHandleAsync(tenantId, projectId, cutOn, now)` es un solo comando: `INSERT … ON CONFLICT (project_id) DO UPDATE … WHERE
project_billing_cuts.handled_through < EXCLUDED.handled_through`. Devuelve `true` si cambió una fila. La marca sólo avanza.

`DueOn(today, handledThrough)` es `LastBefore(today)` si es mayor que `handledThrough`. Sin fila, `handledThrough` es **el día anterior a la
creación del proyecto** en la zona de la empresa: cuenta el corte del mismo día en que nació y ninguno anterior.

Qué pasa con cada corte:

| Situación al correr | Borrador y aviso | ¿Queda atendido? |
| --- | --- | --- |
| Hay horas facturables sin cobrar hasta el corte | Sí | Sí, en la misma transacción |
| No hay horas (CA-3) | No | Sí: una hora tardía espera al corte siguiente (CA-4) |
| Hay un borrador abierto, a mano o de otro corte (CA-3) | No | Sí: si no, al confirmarlo o borrarlo nacería otro con lo que alguien acababa de desmarcar |
| El borrador del corte se borró después | No vuelve a nacer | Ya lo estaba |
| Proyecto sin empresa que factura | No | **No:** espera (§2.6) |
| Falló | No | No: se reintenta en la corrida siguiente |

La marca vive fuera de `project_billing_settings`: la `version` de esa tabla es el `If-Match` de los ajustes y del equipo, y el proceso no debe
hacer chocar a quien los edita.

### 2.5 Cómo corre

1. `ProjectsBillingCutWorker` usa `PeriodicLoop` con `PeriodicSchedule.Immediately` y `PeriodicClock.WithNow`, cada
   `Projects:Workers:BillingCutIntervalMinutes` (nuevo; 15 por defecto, mínimo 1). El borrador nace a más tardar ese tiempo después de la medianoche
   de la empresa. `Projects:Workers:Enabled` lo apaga con los otros dos.
2. `TenantSweep.RunAsync` con `TenantSweepGuards.ForModule(TenantModuleKeys.Projects.Value)`: no toca una empresa con la eliminación pedida ni una
   con Proyectos apagado, y aísla el fallo de cada una.
3. Si `ITenantDirectory.GetStatusAsync` no da `Active`, no hace nada. Con la empresa suspendida o el módulo apagado el corte no se marca: al volver, la
   corrida siguiente recupera el último.
4. Recorre **todas** las páginas de proyectos (200, siguiendo después del último `Id`).
5. `ProjectDueCutReader.ListDueAsync` recibe la página y el instante de la corrida: lee los planes (`ProjectBillingPlanReader.ReadManyAsync`) y los
   ajustes (`IProjectBillingSettingsRepository.ListAsync`), descarta los que no son `Executed`, calcula `DueOn` y descarta los que no tienen empresa
   que factura.
6. Cada corte se atiende en **su propio scope y transacción**. El fallo de uno se registra con el id del proyecto y el tipo de la excepción, sin
   nombres ni montos, y los demás siguen (CA-6).

**Costo.** Una consulta de empresas y, por empresa activa, su estado y sus guardas. Por página: proyectos con su marca, planes, ajustes con equipo, y
a lo sumo una de zona y una de moneda. Son constantes, nunca una por proyecto. El proyecto completo, las horas y el candado sólo se leen cuando
hay un corte por atender, una vez al mes por proyecto. No hacen falta índices: la marca se une por su llave primaria.

Un proyecto cotizado sin plan es un dato roto: `ReadManyAsync` ya lo salta con un `LogError`, y aquí se registra en cada corrida.

### 2.6 El borrador

- **`through` es el día del corte**, no el de la corrida. Entran todas las horas facturables sin cobrar con esa fecha o anterior, también las tardías
  (CA-4) y las que se registren entre la medianoche y la corrida con fecha del día de corte. Lo trabajado hoy no entra.
- `periodFrom` es el día siguiente a `schedule.LastBefore(cutOn)`, la misma cuenta de `CreateProjectChargeDraftHandler`. Lo anterior sale con `late`.
- La moneda es la del plan, y el concepto, «Horas trabajadas», como a mano. Las horas que no se pueden valorar también se reclaman y salen en
  `unpriceable`: son las mismas reglas del `POST`.
- **Varios cortes perdidos (CA-5):** un solo borrador, con `through` en el último corte; lo de los anteriores entra como `late`. Sólo cabe un borrador
  abierto por proyecto, y así no se pierde ninguna hora.
- **Cambio de día («rige desde el siguiente»):** lo resuelve `BillingCutSchedule`. Pasar del 15 al 18 un día 20 no inventa un corte del 18 ya vencido.
  Cambiarlo el mismo día de corte, antes de que termine, deja ese corte sin efecto; cambiarlo pasada la medianoche, no.
- **Proyecto pausado:** también se corta. El `POST` y los hitos ya funcionan en pausa.
- **Proyecto `Fixed`:** no tiene corte (`nextCutOn` es `null`). Se salta y no se le escribe marca.
- **Sin empresa que factura:** el `POST` responde 422 `projects.charge.company_required`, así que no hay borrador. El corte queda esperando; cuando
  alguien elige la empresa, la corrida siguiente crea el borrador del último corte. Si antes lo cobraron a mano, no encuentra horas y queda atendido.
  No se registra en cada corrida: es un estado normal de un proyecto en blanco.
- **Primer despliegue:** los proyectos que ya existen empiezan en su siguiente corte. La migración les pone `handled_through` dos días antes de
  la fecha UTC del despliegue: con cualquier zona horaria, eso cubre un corte que termine esa noche y evita que nazcan de una vez los borradores y
  avisos de todos los cortes pasados; a lo sumo nace el del corte de la víspera. No se pierde nada: esas horas entran en el primer corte como `late`.

### 2.7 Un solo borrador y un solo aviso

`ProjectChargeWriter.CreateCutDraftAsync` entra por `CreateUnderNumberLockAsync`. En ese orden: transacción, consecutivo (deja bloqueada la fila del
contador de la empresa) y, **ya con el candado**, `TryHandleAsync`, borrador abierto y horas reclamables.

- **Marca perdida** (otra réplica ya lo atendió), **borrador abierto** o **sin horas:** `decide` da `null`, la transacción se deshace y el número y la
  marca vuelven. Después se llama otra vez a `TryHandleAsync`, ahora fuera de esa transacción: deja el corte atendido sin gastar un número, y no hace
  nada si otra réplica ya lo marcó. Una hora registrada en ese instante espera al corte siguiente.
- **Con horas:** marca, cobro, horas reclamadas (`Project.ClaimTimeEntry`, que sube su `Version`), auditoría y evento se confirman juntos.

Casos de concurrencia:

- **Dos réplicas:** la segunda espera el commit de la primera, encuentra la marca y sale sin borrador, evento ni error (CA-2).
- **Alguien crea un borrador a mano a la vez:** es el mismo candado. Si gana la persona, el proceso ve su borrador y no avisa. Si gana el proceso, el
  `POST` responde 409 `projects.charge.draft_open` con `chargeId`, que ya existe. `IX_project_charges_open_draft` sigue de red.
- **Alguien edita una hora a la vez:** pierde uno de los dos. Si es el proceso, recibe `RequestConcurrencyException`, no queda nada guardado (tampoco la
  marca) y se reintenta en la corrida siguiente.

`CreateDraftAsync` y el método nuevo comparten un cuerpo privado (leer lo abierto y las horas; armar el borrador y reclamarlas). A mano se sigue
lanzando 409 y 422; el proceso sale con `false`.

### 2.8 Quién lo creó

- `CreatedByMemberId` queda `null` y `createdByName` sale `null`, como en los hitos por fecha. No se usa `IExecutionContext` ni `ProjectsCaller`.
- Auditoría `projects.charge.created` sobre `charge`, con los mismos `DraftFields` que a mano, por `PublishSystem` (`Guid.Empty`, `System`). Un corte
  atendido sin borrador no se audita: no cambia nada del cliente.

### 2.9 El evento y el aviso

Evento **nuevo** `projects.billing-cut.ready.v1`, en `platform.outbox_messages`, con `correlation_id` igual al id del cobro:

```
{ tenantId, projectId, projectName, chargeId, cutOn, occurredAt }
```

`cutOn` es el día del corte (`yyyy-MM-dd`), igual al `periodTo` del borrador. No lleva montos ni destinatarios.

`ProjectsInAppConsumer` (`notifications.in-app.projects`, que ya existe) lo lee y crea una entrada por cada miembro activo con
`projects.billing.manage`, con el puerto `IProjectBillingNoticeRecipients` que dejó la 641:

| Campo | Valor |
| --- | --- |
| `kind` | `ProjectCutReady` (nuevo, al final del enum; `varchar(64)` sin `CHECK`, sin migración en Notifications) |
| `resourceId` (no viaja en el DTO) | `chargeId` |
| `dedupeKey` | `project-cut-ready:{chargeId:D}` |

`data`, en camelCase y nunca nulas:

| Clave | Tipo | Para qué |
| --- | --- | --- |
| `projectId` | uuid | Abrir el proyecto |
| `projectName` | texto | Nombrarlo (un proyecto no se renombra) |
| `chargeId` | uuid | Abrir el borrador del corte |
| `cutOn` | `yyyy-MM-dd` | Decir de qué corte es |

- **Sin montos:** el permiso se revisa al crear el aviso y no al leerlo, y el borrador se recalcula en cada lectura.
- **Para la 654:** `GET /projects/{id}/charges/{chargeId}` dice si el borrador sigue. Con 404 `projects.charge.not_found` se borró; con
  `charge.status` distinto de `Draft` se confirmó. En los dos casos la pantalla va a los cobros del proyecto. No hace falta nada nuevo del backend.
- La clave es el cobro: el mismo evento en otro mensaje no duplica, y cada corte crea a lo sumo un cobro. El aviso no se resuelve solo, como el del
  hito, y no tiene push, correo ni WhatsApp.
- Un corte sin borrador nuevo no avisa, tampoco si había uno abierto: el aviso dice «está listo», y ése ya lo estaba.
- El cuerpo que hoy busca destinatarios y arma las entradas del hito se vuelve un método que usan los dos avisos.

### 2.10 Migración y despliegue

`AddProjectBillingCuts` (Projects). El `Up` crea la tabla y, con un `INSERT … SELECT`, le pone a cada proyecto existente
`(now() AT TIME ZONE 'UTC')::date - 2`. **No borra ni cambia ningún dato.** El `Down` quita la tabla.

- La FK en cascada deja que el purgador de un pod viejo, que no conoce la tabla, borre los proyectos.
- Un proyecto creado por un pod viejo después de la migración no tiene fila: rige su fecha de creación.
- Un pod viejo no reclama el evento, pero no sabe leer un aviso con el `kind` nuevo: su campana falla para ese miembro hasta que se retire. Es la
  ventana de cada `kind` anterior y se deja en el README.

### 2.11 Decisiones tomadas

- Decisión tomada: la marca es una tabla propia con una fila por proyecto; alternativa: una fila por corte, o una columna en `project_billing_settings`; se deshace con: revertir la migración `AddProjectBillingCuts`.
- Decisión tomada: un corte sin horas o con un borrador abierto queda atendido; alternativa: reintentarlo hasta que haya algo que cobrar; se deshace con: no llamar a `TryHandleAsync` cuando no nace borrador.
- Decisión tomada: varios cortes perdidos dan un solo borrador hasta el último; alternativa: uno por corte, imposible con un borrador abierto por proyecto; se deshace con: cambiar `DueOn` para devolver el más viejo.
- Decisión tomada: los proyectos existentes empiezan en su siguiente corte; alternativa: crear en el despliegue el borrador del último corte pasado; se deshace con: borrar a mano las filas de la siembra, y cada uno se cuenta desde su creación.
- Decisión tomada: el corte de un proyecto sin empresa que factura espera a que la elijan; alternativa: darlo por atendido; se deshace con: marcarlo en `ProjectDueCutReader` en vez de saltarlo.
- Decisión tomada: un proyecto pausado también se corta; alternativa: saltarlo hasta reanudarlo; se deshace con: un filtro en `ProjectBillingCutFeed`.
- Decisión tomada: un worker aparte cada 15 minutos; alternativa: sumarlo al de hitos; se deshace con: llamar a su pasada desde el otro.
- Decisión tomada: `data` lleva `projectId`, `projectName`, `chargeId` y `cutOn`, sin montos; alternativa: sumar `periodFrom` o el total; se deshace con: agregar la clave al evento y al mapper.
- Decisión tomada: si había un borrador abierto no sale aviso; alternativa: avisar del que está abierto; se deshace con: publicar el evento con ese `chargeId`.

Desviaciones del contrato: ninguna. El `kind` queda con el nombre propuesto. Decisiones que bloqueen: ninguna.

### 2.12 Alternativas descartadas

- **Camino corto: llamar a `CreateProjectChargeDraftHandler` o a `CreateDraftAsync` desde el worker.** Lanza sin petición HTTP, y fingir un usuario
  dejaría una auditoría falsa.
- **Deducir el corte de los cobros con `periodTo` igual al corte.** Un borrador borrado renacería y un corte sin horas se repetiría cada 15 minutos.
- **Correr sólo si hoy es el día siguiente al corte.** Pierde los días con el proceso apagado (rompe CA-5).
- **`TenantRunStore` (empresa y día), como Préstamos.** Un proyecto que falló esperaría a mañana, y la marca se necesita por proyecto.
- **Que la migración calcule el corte de cada proyecto.** Tendría que leer por SQL la zona de Tenancy y el plan de Cotizaciones.
- **Candado en Valkey o en memoria.** El del consecutivo ya ordena esta carrera y la de quien crea a mano.

**Corrección tras la revisión (sobre 2.1 a 2.12).**

- `periodFrom` de un corte pendiente salía mal si el día cambiaba antes de atenderlo: el corte anterior a `CutBeforeChange` se calculaba con el día
  nuevo. `ProjectBillingSettings.PreviousCutBeforeChange` (columna `previous_cut_before_change`, `date` nula) lo guarda con el calendario de antes del
  cambio y `BillingCutSchedule.LastBefore` lo devuelve. Migración aparte `AddPreviousCutBeforeChange`: el `Up` sólo agrega la columna. Las filas
  anteriores quedan en `null` y siguen como antes. Lo usan también el borrador a mano y no cambia ningún contrato HTTP.
- Los dos workers que crean cobros comparten el recorrido dentro de una empresa (`ProjectDueSweep`: estado `Active`, páginas por `Id`, un scope por
  vencido, aislamiento del fallo) y los dos feeds, la paginación (`ProjectPaging.PageAfter`). El ciclo, `TenantSweep`, el intervalo y los mensajes de
  log siguen en cada worker.

## 3. Código a imitar

| Pieza nueva | Se imita de |
| --- | --- |
| `BillingCutSchedule.DueOn` | `P.Domain/ProjectDateMilestone.cs` |
| `ProjectsBillingCutWorker` | `P.Infrastructure/ProjectsMilestoneDueWorker.cs` |
| `ProjectDueCutReader`, `IProjectBillingCutFeed` y sus records | `P.Application/ProjectDueMilestones.cs` |
| `ProjectBillingCutFeed` | `P.Infrastructure/Persistence/ProjectDueMilestoneFeed.cs` |
| `ProjectBillingCutMark` (clase sólo para la migración) | `P.Infrastructure/Persistence/ProjectChargeNumberCounter.cs` |
| `ProjectBillingCutMarks.TryHandleAsync` | `TryMarkAsync`, en `P.Infrastructure/Persistence/TimerRunningLongStore.cs`; el `ON CONFLICT … DO UPDATE … WHERE`, de `src/Modules/Loans/Modules.Loans.Infrastructure/Generation/TenantRunStore.cs` |
| `CreateCutDraftAsync` | `ChargeDueMilestoneAsync` y `CreateDraftAsync`, en `P.Application/ProjectCharges.cs` |
| `PublishCutReady` | `PublishMilestoneDue`, en `P.Infrastructure/ProjectChargeEventPublisher.cs` |
| Siembra en la migración | `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/Migrations/20261007081219_AddTenantModules.cs` |
| `ProjectCutEvents` | `N.Application/ProjectMilestoneEvents.cs` |
| El aviso | `BuildMilestoneDueAsync`, en `N.Infrastructure/InApp/ProjectsInAppConsumer.cs` |
| Pruebas del worker, con el candado retenido y el disparador que falla | `T.IntegrationTests/ProjectsMilestoneDueWorkerTests.cs` |
| Prueba de la migración | `TheMigrationKeepsExistingSettingsAndCharges`, en `T.IntegrationTests/ProjectChargeDraftPersistenceTests.cs` |
| Pruebas del aviso | `TN.IntegrationTests/InAppProjectMilestoneDueTests.cs` |
| Paridad del nombre del evento | `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectMilestoneEventParityTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` no borra datos y se revisa antes del merge; TDD con evidencia; auditoría y outbox en la misma transacción; Application no
  referencia EF Core ni Npgsql; todo método de repositorio recibe `tenantId` (salvo listar ids de empresa); los `.cs` se editan con la herramienta de
  edición; `docs/estado.md` no se toca en la rama.
- `.claude/rules/projects.md`: «El corte vigente sale sólo de `BillingCutSchedule`»; «El último corte es estrictamente anterior a hoy»; el candado del
  consecutivo va **antes** de leer; reclamar horas sube su `Version` y nunca va por `UPDATE` directo; el borrador no guarda montos; una vista de toda la
  empresa no se cae por un proyecto roto; el proceso no usa `IExecutionContext`; los destinatarios salen del permiso, la clave es el cobro y el aviso
  no lleva montos.
- `.claude/rules/tenancy-y-servicios.md`: la guarda de eliminación y su prueba, la de módulo, y «Un worker periódico nuevo» (`PeriodicLoop`,
  `TenantSweep`, `PeriodicWorkerGuardInventory`). Una tabla con `tenant_id` entra en el purgador, o falla `TenantDeletionCoverageTests`.
- `.claude/rules/build-y-despliegue.md`: `MultiReplicaInventory` en el mismo commit que el worker, con su evidencia, y expandir sin romper al pod viejo.
- `.claude/rules/sql-entre-modulos.md`: Projects no lee tablas de Tenancy ni de Cotizaciones por nombre, tampoco en la migración.
- `.claude/rules/infra-valkey-sesiones.md`: el aviso en vivo lleva ids; ya lo hace `InAppNotificationWriter`. El worker no usa Valkey.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre y de a una corrida.

## 5. Archivos

**Projects**

- `P.Domain/BillingCutSchedule.cs`: `DueOn`.
- `P.Application/ProjectDueCuts.cs` (nuevo): `IProjectBillingCutFeed`, `IProjectBillingCutMarks`, sus records y `ProjectDueCutReader`.
- `P.Application/ProjectCharges.cs`: `CreateCutDraftAsync` y el cuerpo compartido con `CreateDraftAsync`.
- `P.Application/ProjectChargeDraftReader.cs`: `ProjectBillingIssuerFacts.CompanyIdOf` recibe `quotationId` en vez del `Project`, para que el lector no
  cargue el agregado.
- `P.Application/ProjectChargeDrafts.cs`: la llamada a `CompanyIdOf`.
- `P.Application/IProjectChargeEventPublisher.cs`: `PublishCutReady`.
- `P.Application/ProjectsEventNames.cs`: `CutReady`, con su cuerpo documentado.
- `P.Infrastructure/ProjectsBillingCutWorker.cs` (nuevo): el proceso programado.
- `P.Infrastructure/ProjectChargeEventPublisher.cs`: escribe el evento.
- `P.Infrastructure/ProjectsWorkerOptions.cs`: `BillingCutIntervalMinutes = 15`.
- `P.Infrastructure/ProjectsInfrastructureExtensions.cs`: registra los adaptadores y el worker, dentro del `if` de `Enabled`.
- `P.Infrastructure/Persistence/ProjectBillingCutMark.cs`, `ProjectBillingCutMarks.cs` y `ProjectBillingCutFeed.cs` (nuevos): la fila, la marca y la
  lectura por páginas.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`: la tabla.
- `P.Infrastructure/Persistence/Migrations/<fecha>_AddProjectBillingCuts.cs` (nuevo, con Designer y snapshot).
- `P.Infrastructure/Persistence/ProjectsTenantDataPurger.cs`: borra la tabla antes que `projects`.

**Notifications, Bootstrapper y Api**

- `N.Domain/InAppNotificationKind.cs`: `ProjectCutReady`, al final.
- `N.Application/ProjectCutEvents.cs` (nuevo): la copia del nombre del evento.
- `N.Application/InApp/InAppNotificationMapper.cs`: las cuatro claves.
- `N.Infrastructure/InApp/ProjectsInAppConsumer.cs`: lee el evento, con el paso de destinatarios compartido.
- `B/Registration/ProjectsRegistration.cs`: registra `ProjectDueCutReader`.
- `src/Api/appsettings.example.json`: la opción nueva en `Projects:Workers`.

**Pruebas**

- `T.UnitTests/BillingCutScheduleTests.cs`: `DueOn`.
- `T.UnitTests/ProjectDueCutReaderTests.cs` (nuevo): qué cortes salen.
- `T.UnitTests/ProjectsTestDoubles.cs`: el doble de `IProjectBillingCutMarks` y `PublishCutReady`.
- `T.UnitTests/ProjectChargeDraftHandlerTests.cs`, `ProjectChargesHandlerTests.cs` y `ProjectChargeInvoicePaymentHandlerTests.cs`: sólo compilan con el
  constructor nuevo del writer.
- `T.IntegrationTests/ProjectBillingCutPersistenceTests.cs` (nuevo): marca, lectura, migración y alta como sistema.
- `T.IntegrationTests/ProjectsBillingCutWorkerTests.cs` (nuevo): los criterios, de punta a punta.
- `T.IntegrationTests/ProjectsTenantDataPurgerTests.cs`: la tabla nueva.
- `TN.UnitTests/InAppProjectsKindsTests.cs`: las claves que se sirven.
- `TN.IntegrationTests/InAppProjectCutReadyTests.cs` (nuevo): el aviso.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectCutEventParityTests.cs` (nuevo): el nombre es el mismo en los dos lados.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: entrada `Idempotent` (candado del consecutivo y marca), y la línea citada de
  `ProjectCharges.cs` del worker de hitos, que se corre.
- `tests/ArchitectureTests/ArchitectureTests/PeriodicWorkerGuardInventory.cs`: entrada `Sweep`, `Sweep`.

**Docs**

- `README.md`: subsección «Corte mensual (tarjeta 653)» después de «Hitos por fecha»: proceso, marca, aviso con sus claves, migración y despliegue.
- `.claude/rules/projects.md`: una regla: qué deja atendido un corte y por qué, la marca sólo avanza, y no se deduce de los cobros.

Proyectos de prueba con cambios: seis. `CompositionRootTests` y `ValidationErrorKeys.snapshot.txt` no cambian: no hay puertos entre módulos ni validadores
nuevos.

**Corrección tras la revisión (archivos añadidos).** `P.Domain/ProjectBillingSettings.cs`, `P.Infrastructure/ProjectDueSweep.cs`,
`P.Infrastructure/ProjectsMilestoneDueWorker.cs`, `P.Infrastructure/Persistence/ProjectPaging.cs`, `ProjectDueMilestoneFeed.cs`, la migración
`AddPreviousCutBeforeChange` y sus pruebas en `T.UnitTests` e `T.IntegrationTests`.

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo; si el rojo es de compilación, basta la salida del build. En integración el worker se arma a
mano y el instante es un argumento de `RunOnceAsync(now)`. La empresa sembrada está en `America/Bogota`: su medianoche es a las 05:00Z. Los proyectos
sembrados nacen con `now()`: cada prueba les fija `created_at` por SQL antes de los cortes que usa.

### Bloque 1 — La regla, la marca y el borrador

**Paso 1. Cuándo hay un corte por atender (CA-1, CA-5).** Prueba: `BillingCutScheduleTests`.

- `ACutIsDueOnlyWhenItsDayIsOver` (teoría: día, hoy, atendido → esperado): 15, `2026-12-15`, `2026-11-15` → nada; 15, `2026-12-16`, `2026-11-15` →
  `2026-12-15`; último día, `2027-02-28`, `2027-01-31` → nada; último día, `2027-03-01`, `2027-01-31` → `2027-02-28`; último día, `2028-03-01`,
  `2028-01-31` → `2028-02-29`; 28, `2027-03-01`, `2027-01-28` → `2027-02-28`.
- `AHandledCutIsNotDueAgain` (15, `2026-12-20`, `2026-12-15` → nada) y `OnlyTheLastOfSeveralMissedCutsIsDue` (15, `2027-03-20`, `2026-12-15` →
  `2027-03-15`).
- `AChangedDayIsDueFromTheNextCut`: del 15 al 18 el `2026-12-20`, atendido `2026-12-15`: el `2026-12-22`, nada; el `2027-01-19`, `2027-01-18`.

```csharp
public DateOnly? DueOn(DateOnly today, DateOnly handledThrough);
```

**Paso 2. La tabla y la marca (CA-2).** Pruebas, en `ProjectBillingCutPersistenceTests`:

- `TheMarkOnlyMovesForward`: `true` la primera vez, `false` con la misma fecha y con una anterior, `true` con una posterior.
- `TheMigrationStartsExistingProjectsAtTheirNextCut`: un proyecto insertado antes de `AddProjectBillingCuts` queda con la fecha UTC de hoy menos dos días.
- `ProjectsTenantDataPurgerTests.ThePurgeLeavesNoProjectsRowOfTheTenantAndKeepsTheOther` siembra y espera la tabla nueva. `TenantDeletionCoverageTests` se
  pone en rojo con la migración y en verde con el purgador.

```csharp
public interface IProjectBillingCutMarks
{
    Task<bool> TryHandleAsync(Guid tenantId, Guid projectId, DateOnly cutOn, DateTimeOffset now, CancellationToken cancellationToken);
}
```

**Paso 3. Qué proyectos tienen un corte por atender (CA-1, CA-5).** Pruebas:

- Unitarias, `ProjectDueCutReaderTests`:
  - `TodayIsTheOneOfTheCompanyZone`: último día, `2027-03-01T04:59Z` en Bogotá, nada; a las `05:00Z`, corte `2027-02-28` con período desde `2027-02-01`.
  - `AProjectCountsFromTheDayItWasCreated`: creado el 10 de marzo y sin marca, el corte de febrero no sale y el de marzo sí; creado el mismo 31, el de
    ese día sale.
  - `ABlankProjectWithoutABillingCompanyWaits`: no sale; con empresa, sí. Uno cotizado sin emisor tampoco sale.
  - `AFixedProjectHasNoCut` y `AQuotedProjectWithoutAPlanDoesNotStopThePage`.
- Integración, `ProjectBillingCutPersistenceTests.TheFeedPagesEveryProjectOfTheTenantWithItsMark`: dos páginas de a uno, con el proyecto en blanco, sin el de
  otra empresa, y la marca de cada uno (`null` si no tiene).

```csharp
public sealed record ProjectBillingCutProject(Guid Id, string Name, Guid? QuotationId, DateTimeOffset CreatedAt, DateOnly? HandledThrough);

public interface IProjectBillingCutFeed
{
    Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ProjectBillingCutProject>> ListProjectsAsync(
        Guid tenantId, Guid? afterProjectId, int take, CancellationToken cancellationToken);
}

internal sealed record ProjectDueCut(Guid ProjectId, string ProjectName, string Currency, DateOnly CutOn, DateOnly PeriodFrom);

// ProjectDueCutReader
internal Task<IReadOnlyList<ProjectDueCut>> ListDueAsync(
    Guid tenantId, DateTimeOffset now, IReadOnlyList<ProjectBillingCutProject> page, CancellationToken cancellationToken);
```

**Paso 4. Crear el borrador como sistema (CA-2, CA-3).** Pruebas, en `ProjectBillingCutPersistenceTests`, sin petición HTTP:

- `ACutClaimsItsHoursWithItsAuditAndItsEvent`: devuelve `true`. El cobro queda `Executed`, `Draft`, con su período y sin autor; la hora del día de corte
  queda reclamada y con la `Version` subida, y la del día siguiente, libre. Hay una auditoría `projects.charge.created` con actor `System` y `Guid.Empty`,
  un evento `projects.billing-cut.ready.v1` con sus seis claves literales y ninguna de monto, y la marca queda en el corte.
- `ACutWithNothingToDraftIsHandledAndTheNumberReturns` (teoría: sin horas, sólo horas apartadas, borrador abierto): devuelve `false`, sin cobro nuevo,
  auditoría ni evento; la marca avanza y el cobro siguiente de la empresa toma el número que sigue.
- Siguen en verde, sin cambiar lo que afirman, `ProjectChargeDraftHandlerTests` y `ProjectChargeDraftsApiTests.TwoDraftsAtOnceLeaveOne`.

```csharp
// ProjectChargeWriter: true si nació el borrador
internal Task<bool> CreateCutDraftAsync(
    Guid tenantId, Project project, ProjectDueCut due, DateTimeOffset now, CancellationToken cancellationToken);
```

### Bloque 2 — El proceso programado

**Paso 5. El worker y sus inventarios (CA-1, CA-4, CA-5).** Pruebas, en `ProjectsBillingCutWorkerTests`:

- `TheDraftIsBornWhenTheCutDayEndsInTheCompanyZone`: proyecto en blanco creado el `2027-02-01` con una hora del 28. La corrida de las `04:59Z` del 1 de
  marzo devuelve 0; la de las `05:00Z`, 1. `GET …/billing` muestra el borrador del 1 al 28 de febrero, y otra corrida devuelve 0.
- `ALateHourGoesInTheNextCut`: el corte de febrero corre sin horas; después se registra una con fecha 20 de febrero. La corrida del 2 de marzo devuelve 0;
  la del 1 de abril crea el borrador de marzo, y el detalle trae la hora con `late`.
- `SeveralMissedCutsLeaveOneDraftUpToTheLast`: horas de enero, febrero y marzo, y la primera corrida es el 5 de abril: un borrador, con `periodTo`
  `2027-03-31` y las tres horas.
- En rojo también, al registrar el worker: `MultiReplicaInventoryTests` y `PeriodicWorkerGuardInventoryTests`.

El cambio: el worker, la opción, el registro, `appsettings.example.json` y los dos inventarios, en el mismo commit.

**Paso 6. Dos réplicas (CA-2).** Prueba: `TwoReplicasAtOnceLeaveOneDraftAndOneEvent`. Se siembra la fila del contador, se retiene en una conexión aparte, se
lanzan dos workers, se espera en `pg_stat_activity` a que los **dos** estén bloqueados y se suelta. Suman 1; queda un borrador, un evento, ningún hueco de
número y **ningún error registrado**. No se espera cambio de código: para el RED se corre una vez leyendo el borrador abierto y las horas antes del
consecutivo y sin mirar lo que devuelve la marca (con una sola de las dos, la otra defiende); se guarda la salida y se deshace. Crear a mano a la vez usa el mismo candado y no lleva prueba aparte.

**Paso 7. Lo que una persona ya decidió no se repite (CA-3).** Pruebas, por las rutas reales:

- `ADeletedCutDraftIsNotBornAgain`: se borra el borrador del corte con `DELETE …/charges/{chargeId}`; la corrida siguiente devuelve 0 y no hay otro evento.
- `AnOpenDraftUsesUpTheCut`: hay un borrador hecho a mano; la corrida devuelve 0. Se borra, y la siguiente también devuelve 0.

Para el RED se corre una vez sin avanzar la marca.

**Paso 8. Aislamiento y guardas (CA-5, CA-6).** Pruebas:

- `AFailingProjectDoesNotStopTheOthers`: un disparador de Postgres rechaza el cobro de uno de dos proyectos. El otro queda con su borrador y el error trae
  sólo el id y el tipo de la excepción. Sin el disparador, la corrida siguiente devuelve 1: la marca no había avanzado.
- `ACutWaitsForTheBillingCompany`: la corrida devuelve 0; se elige la empresa y la siguiente devuelve 1, con el mismo `periodTo`.
- `ASuspendedTenantIsCutWhenItIsActiveAgain` y `ATenantBeingDeletedGetsNoDraft`. El módulo apagado es la misma guarda de `TenantSweep`, que ya tiene su
  prueba en el worker de hitos, y la exige `PeriodicWorkerGuardInventoryTests`.

### Bloque 3 — El aviso y los documentos

**Paso 9. El contrato del aviso.** Pruebas: `ProjectCutEventParityTests` (productor y campana iguales entre sí y al literal `projects.billing-cut.ready.v1`) e
`InAppProjectsKindsTests.CutReadyServesOnlyItsFourKeys` (una fila con las cuatro claves más `amount` sirve sólo `chargeId`, `cutOn`, `projectId` y
`projectName`). El cambio: el nombre, el valor del enum y su caso en el mapper.

**Paso 10. Llega a quien administra cobros, una vez (CA-2).** Pruebas, en `InAppProjectCutReadyTests`:

- `EveryActiveMemberWhoManagesBillingGetsOneEntryAndNobodyElse`: el dueño y un miembro con un rol propio que concede `projects.billing.manage` reciben la
  entrada, con las cuatro claves, `resourceId` y `dedupeKey`. No la recibe un `advisor` ni el dueño de otra empresa, que también tiene el permiso. El mismo
  cuerpo en un segundo mensaje no agrega entradas.
- La lectura que falla, la empresa que se elimina y «nadie con el permiso» son el mismo código que ya prueba `InAppProjectMilestoneDueTests`: se corre
  completa, porque su cuerpo se extrae.

**Paso 11. Documentos.** `README.md` y `.claude/rules/projects.md`. Sin prueba propia; se comprueba con `.\scripts\test-feature.ps1 -DryRun`.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 3, 5 |
| CA-2 | 2, 4, 6, 10 |
| CA-3 | 4, 7 |
| CA-4 | 5 |
| CA-5 | 1, 3, 5, 8 |
| CA-6 | 8 |

## 7. Atajos prohibidos

Ningún atajo está aprobado en la tarjeta. Los que tientan:

- Deducir que un corte ya corrió mirando los cobros, o guardarlo en memoria.
- Comparar `hoy == corte + 1`, o calcular «hoy» en UTC o con la zona del servidor.
- Llamar a `BillingCut` directo en vez de a `BillingCutSchedule`.
- Fingir un usuario para reutilizar el handler del `POST`, o auditar como `Human`.
- Marcar el corte **antes** de crear el borrador y en otra transacción: si el alta falla, el corte se pierde.
- Leer la marca, el borrador abierto o las horas antes de tomar el consecutivo, o confiar en que el índice único atrape la carrera.
- Confirmar la transacción cuando no nace borrador: deja un hueco en la numeración cada mes.
- Reclamar horas por SQL, o copiar el cuerpo de `CreateDraftAsync`.
- Leer el plan, los ajustes o el proyecto uno por uno al buscar cortes, o poner un tope fijo de proyectos por corrida.
- Escribir la marca en `project_billing_settings`, o subir su `version`.
- Quitar de la migración la siembra de los proyectos existentes.
- Avisar a los `admin`, copiar por segunda vez el paso de destinatarios, o poner montos en `data`.
- Una entrada `NotNeeded` o `Gap` en los inventarios para que pasen, o un `catch` vacío.
- Probar las réplicas con `Task.WhenAll` sin forzar que las dos lleguen al candado, o con dobles.
- Descontar el anticipo: es de la rebanada 11.

## 8. Lo que queda al criterio del implementador

- Cómo se reparten los tipos dentro de `ProjectDueCuts.cs` y los nombres de lo privado.
- La forma del cuerpo compartido entre `CreateDraftAsync` y `CreateCutDraftAsync`, mientras el orden del candado quede visible y el `POST` responda igual.
- El nombre del método compartido en `ProjectsInAppConsumer`.
- Si la marca se une a la página de proyectos con un `LEFT JOIN` o con una segunda consulta por página.
- Los textos de los `LoggerMessage`, los ayudantes de siembra de las pruebas y la redacción del README y de la regla.
