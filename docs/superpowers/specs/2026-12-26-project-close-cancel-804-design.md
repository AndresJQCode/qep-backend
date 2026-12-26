# 804 - Proyectos: cerrar, cancelar y reabrir

- Tarjeta: 804 `[backend]`. Rebanada 2 de 3.
- Rama: `feat/project-close-cancel-804`, desde `develop` `7e0ca288c` (ya trae la 782 a la 802).
- Habilita: <https://trello.com/c/NgnY5whW> (frontend, 805). Sigue la 806 (soporte), que no se hace acá.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> **Qué y por qué.** `ProjectStatus` sólo tiene `Active` y `Paused`: un proyecto nunca termina, se queda en la lista y su hito de cierre
> (`ProjectMilestoneTrigger.Closing`) no tiene qué lo dispare. Necesidad: https://trello.com/c/l0pZYDbq. Rebanada 2 de 3.
>
> **Contrato** (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner). Las tres con permiso `projects.manage`, `If-Match` y
> respuesta con el tablero:
>
> - `POST /api/v1/tenants/{tenantId}/projects/{id}/close` con `{ closedOn, note }`: fecha obligatoria y no futura, nota opcional hasta 2000. 422
>   `projects.project.stories_open` si queda alguna historia sin hacer; 422 `projects.project.timer_running` si alguien tiene el reloj corriendo.
> - `POST …/cancel` con `{ reason }`, obligatorio hasta 2000. Detiene los relojes que corran y conserva su tiempo.
> - `POST …/reopen`, sin cuerpo. Vuelve a `Active`.
> - Un paso que no corresponde al estado da 409 `projects.project.invalid_transition`.
> - `ProjectStatus` gana `Closed` y `Cancelled`. El tablero y la lista ganan `closedOn`, `closingNote` y `cancelReason` (nulos).
> - La lista sin `status` trae los que siguen vivos (`Active` y `Paused`). `status` acepta los valores nuevos y `Finished`, que junta los dos.
>
> **Reglas:**
>
> - Cerrar deja cobrable el hito `Closing`, como los de fecha. Cancelar no crea ningún cobro nuevo ni anula los que existen.
> - Un proyecto cerrado o cancelado no admite historias, movimientos, tiempo ni cambios de cronograma: 409 `projects.project.finished`. Los cobros, la
>   facturación y la rentabilidad siguen.
> - Reabrir después de cobrar el cierre se permite; volver a cerrar no lo cobra dos veces.
> - Las fechas de cobro pendientes de un proyecto cancelado dejan de volverse cobrables solas.
>
> **Términos:** **Cerrado** (`Closed`) y **Cancelado** (`Cancelled`): estados finales de un **Proyecto**. nuevo
>
> **Criterios de aceptación:**
>
> - Todas las escrituras del proyecto pasan por la misma comprobación de estado.
> - Cada paso queda en la auditoría con quién, cuándo y el motivo.
> - Los proyectos existentes no cambian de estado.
>
> **Escenarios:** ninguno. **Fuera:** cerrar por sí solo y borrar proyectos. **Habilita:** https://trello.com/c/NgnY5whW. Prototipo: no (la necesidad dice
> «son diálogos sobre pantallas que ya existen»).

Prototipo: no
Necesidad: https://trello.com/c/l0pZYDbq
Evidencia: ninguna

Los criterios, con número para citarlos: (CA-1) una sola comprobación de estado; (CA-2) auditoría; (CA-3) los existentes no cambian. Las reglas: (R-1)
cobro del cierre; (R-2) cancelar no toca cobros; (R-3) terminado no admite trabajo; (R-4) reabrir y volver a cerrar; (R-5) fechas de un cancelado.

Atajos aprobados por el owner: ninguno.

Decisión del owner (2026-12-25): «La idea es Que no se corran las pruebas de Integracion ni completas se hace al final» y «No crear video». Se cierra con
build, unitarias de los módulos tocados, `ArchitectureTests` y `.\scripts\test-feature.ps1 -DryRun`. Las de integración se escriben y compilan; corren en
<https://trello.com/c/lAJvDrRN>.

## 2. Diseño

**Cerrado** (`Closed`): estado final de un **Proyecto** cuyo trabajo se terminó; deja cobrable su **Hito** de cierre. nuevo
**Cancelado** (`Cancelled`): estado final de un **Proyecto** que no se va a terminar; conserva sus cobros y su tiempo. nuevo
«Terminado» (`Finished`) es los dos juntos y sólo existe como filtro de la lista.

### 2.1 Lo verificado en el código

- `Project.EnsureNotPaused` es la primera línea de cada método que escribe el tablero o el tiempo. `ProjectBoardWriteGate` y `ProjectStoryLoader` lo
  anticipan en todos los handlers del tablero. Los cuatro de tiempo (arrancar, registrar, editar, borrar) llaman directo al agregado.
- `ApiExceptionHandler` responde 422 a todo `DomainException` y 409 sólo a `ResourceConflictException`, que es de `BuildingBlocks.Application`: el dominio no
  puede lanzarla. El patrón del repo es `PurchasesConflicts.EnsureAllowed`: el 409 sale de Application y el dominio repite la guarda como red.
- **El tablero ya trae `allowedActions` a nivel de proyecto** (`ProjectBoardDto.AllowedActions`, con `Update`, `Pause` y `Resume`). Salen de
  `ProjectBoardActions.ByStatus`.
- Arrancar un cronómetro y registrar tiempo no suben `Project.Version`: con sólo la versión, un cronómetro arrancado mientras se cierra quedaría corriendo en
  un proyecto cerrado.
- `TimerStopping.Stop` detiene cualquier cronómetro, también ajeno: el registro queda a nombre de su dueño (`TimeEntry.FromTimer`) y la auditoría, de quien
  llama. No hay ningún proceso que detenga cronómetros: `ProjectsTimerRunningLongWorker` sólo avisa a las 8 horas.
- `StopMyTimerHandler` no carga el proyecto: detener siempre se permite.
- El cobro de un hito nace `Confirmed`. `ProjectChargeWriter.SaveDeliveryAsync` (802) crea los de una fase bajo el candado del consecutivo.
- Un proyecto en blanco no tiene hitos y `Executed` admite sólo el de `Approval`: ninguno de los dos cobra al cerrar.
- `ProjectDueMilestoneFeed` y `ProjectBillingCutFeed` traen proyectos de cualquier estado.
- `projects.status` es `varchar(16)`, sin `CHECK`, con conversión por nombre. `Cancelled` mide 9. Ya hay índice `IX_projects_tenant_status`.
- La auditoría sólo guarda nombres de campos (`changed_fields`) y ninguna ruta la lee. El motivo de otras acciones vive en Proyectos
  (`ProjectAdvanceWaiver.Reason`, `ProjectCharge.VoidReason`).
- Fuera de Projects nadie lee `projects.projects.status`: `OrdersReportSource`, `CustomerDeletionReferences`, `CustomerMergeReferences` y
  `QuotationProjectLookup` no miran el estado, y el módulo de IA no lee proyectos.

### 2.2 Transiciones

| Paso | `Active` | `Paused` | `Closed` | `Cancelled` |
| --- | --- | --- | --- | --- |
| `pause` | `Paused` | 422 `already_paused` | 409 `invalid_transition` | 409 `invalid_transition` |
| `resume` | 422 `not_paused` | `Active` | 409 `invalid_transition` | 409 `invalid_transition` |
| `close` | `Closed` | `Closed` | 409 `invalid_transition` | 409 `invalid_transition` |
| `cancel` | `Cancelled` | `Cancelled` | 409 `invalid_transition` | 409 `invalid_transition` |
| `reopen` | 409 `invalid_transition` | 409 `invalid_transition` | `Active` | `Active` |

Los dos 422 de hoy no cambian. Cerrar o cancelar un pausado borra `PausedAt` y `PausedByMemberId`, y reabrir siempre va a `Active`: la pausa vieja queda en la
auditoría.

### 2.3 Domain

`ProjectStatus` gana `Closed` y `Cancelled`, al final. En `Project`:

```csharp
public const int ClosingNoteMaxLength = 2000;
public const int CancelReasonMaxLength = 2000;

public static IReadOnlyList<ProjectStatus> LiveStatuses { get; } = [ProjectStatus.Active, ProjectStatus.Paused];
public static IReadOnlyList<ProjectStatus> FinishedStatuses { get; } = [ProjectStatus.Closed, ProjectStatus.Cancelled];

public DateOnly? ClosedOn { get; private set; }
public string? ClosingNote { get; private set; }
public DateTimeOffset? CancelledAt { get; private set; }
public string? CancelReason { get; private set; }

public bool IsFinished { get; }                                    // FinishedStatuses.Contains(Status), con su Ignore
public int StoriesOpen { get; }                                    // Stories.Count - StoriesDone, con su Ignore
public static bool IsFinishedStatus(ProjectStatus status);
public static bool IsChargedAutomatically(ProjectStatus status);   // todo menos Cancelled

public void EnsureNotFinished();
public void EnsureWritable();                                      // reemplaza a EnsureNotPaused
public static void EnsureWritable(ProjectStatus status);

public void Close(DateOnly closedOn, string? note, Guid? actorMemberId, bool hasRunningTimer, DateOnly today, DateTimeOffset now);
public void Cancel(string reason, Guid? actorMemberId, DateTimeOffset now);
public void Reopen(Guid? actorMemberId, DateTimeOffset now);
public IReadOnlyList<ProjectStatusChange> PullStatusChanges();
```

**La comprobación (CA-1).** `EnsureNotPaused` se **renombra** a `EnsureWritable` en todos sus usos. Primero mira terminado (`ProjectsDomainException`
`projects.project.finished`) y después pausado (422 `projects.project.paused`, igual que hoy). `EnsureWritable()` delega en la estática, que sirve también
para el estado releído bajo candado (§2.5). `Update` llama a `EnsureNotFinished`, no a `EnsureWritable`: pausado se sigue editando, terminado no.

**`Close`** falla antes de tocar nada, en este orden: `IsFinished`, `ProjectsDomainException` `projects.project.invalid_transition` (la red); alguna historia que
no esté en `Done`, también fuera del alcance, 422 `projects.project.stories_open` con el número en el mensaje («3 stories are not done.»); `hasRunningTimer`, 422
`projects.project.timer_running`; `closedOn > today`, 422 `validation.failed` en `ClosedOn` con «La fecha de cierre no puede ser posterior a hoy.». Los dos códigos
van sin mapa `errors`. Un proyecto sin historias se puede cerrar: no queda ninguna sin hacer.

**`Cancel`** y **`Reopen`** sólo miran la transición. `Reopen` deja en `null` las cuatro propiedades. Los tres recortan el texto (vacío queda `null` en la nota),
agregan un `ProjectStatusChange` pendiente y llaman a `Touch` una vez. Ninguno deja actividad: esa tabla es de las historias.

`Pause` y `Resume` ganan la misma red: con `IsFinished`, `invalid_transition`, antes de sus reglas de hoy.

**`P.Domain/ProjectStatusChange.cs`**, nuevo, append-only como `ProjectStoryActivity`: `Id`, `TenantId`, `ProjectId`, `ProjectStatus Status` (el estado al que se
llegó), `DateOnly? ClosedOn`, `string? Reason` (la nota del cierre, el motivo de la cancelación o `null` al reabrir), `Guid? ActorMemberId`, `DateTimeOffset
OccurredAt`. Fábrica `internal static ProjectStatusChange Of(Project project, string? reason, Guid? actorMemberId, DateTimeOffset now)`.

**`ProjectCharge`** gana `public static bool IsChargedOnEvent(ProjectCharge? latest) => latest is null || latest.CanChargeOnEvent;` (`CanChargeOnEvent` es el antiguo `CanChargeOnDelivery` de la 802, renombrado porque también decide el cierre): la condición que hoy está
escrita en `SaveDeliveryAsync`, en un solo sitio para entregar, cerrar y avisar en el tablero.

**Códigos nuevos** en `ProjectsErrorCodes`: `ProjectFinished` (`projects.project.finished`), `InvalidTransition` (`projects.project.invalid_transition`),
`StoriesOpen` (`projects.project.stories_open`) y `TimerRunning` (`projects.project.timer_running`).

### 2.4 El 409 y todas las escrituras

`P.Application/ProjectConflicts.cs`, nuevo, calco de `PurchasesConflicts`:

```csharp
internal static class ProjectConflicts
{
    public static void EnsureNotFinished(ProjectStatus status);   // 409 finished
    public static void EnsureWritable(ProjectStatus status);      // EnsureNotFinished y después Project.EnsureWritable(status)
    public static void EnsureTransition(bool allowed);            // 409 invalid_transition
}
```

La regla de qué es «terminado» no se repite: la responde `Project.IsFinishedStatus`.

| Escritura | Dónde comprueba | Terminado | Pausado |
| --- | --- | --- | --- |
| Crear, editar, mover y borrar una historia | `ProjectBoardWriteGate` (directo o por `ProjectStoryLoader.LoadForWriteAsync`) | 409 `finished` | 422 `paused` |
| Crear y renombrar una épica; agregar una fase opcional | `ProjectBoardWriteGate` | 409 | 422 |
| Entregar una fase y revertir la entrega | `ProjectBoardWriteGate` | 409 | 422 |
| Guardar el cronograma, la línea base y las dependencias | `ProjectBoardWriteGate` | 409 | 422 |
| Arrancar el cronómetro; registrar, editar y borrar tiempo | `ProjectConflicts.EnsureWritable` en el handler, y otra vez bajo candado (§2.5) | 409 | 422 |
| Cambiar el nombre y el responsable | `ProjectConflicts.EnsureNotFinished`, después de la versión | 409 | 200 |
| Pausar, reanudar, cerrar, cancelar, reabrir | `ProjectConflicts.EnsureTransition`, después de la versión | §2.2 | §2.2 |
| Detener el cronómetro propio | No comprueba | 200 | 200 |
| Proponer fechas y vista previa del cronograma | No escriben | 200 | 200 |
| Apartar horas del cobro, cobros, prefacturas, facturas, pagos, órdenes de compra, ajustes de cobro, equipo y exigencia del anticipo | No comprueban: son dinero | Siguen | Siguen |

`ProjectBoardWriteGate.Ensure` pasa a versión y `ProjectConflicts.EnsureWritable(project.Status)`. El equipo se queda con el dinero porque de él salen las tarifas de las
horas por cobrar, y su versión es la de los ajustes, no la del proyecto.

Detener con el proyecto terminado casi no ocurre (cerrar exige que no haya relojes y cancelar los detiene), pero queda permitido: es la salida si un pod viejo dejó uno.

**Orden de errores.** Tablero: 403, 428, 422 `validation.failed`, 404, 412, **409 `finished`** o 422 `paused`, y lo propio. Tiempo: lo de hoy, con el 409 donde estaba el 422
`paused` (después de 403 `not_owner`).

### 2.5 La carrera con el tiempo

Quien escribe tiempo no toca la versión, así que la separación es la **fila del proyecto**. `IProjectsUnitOfWork` gana dos métodos, que exigen transacción abierta y lanzan
`InvalidOperationException` sin ella, como `LockHoursAsync`:

```csharp
/// El estado guardado, reteniendo la fila para compartir (FOR SHARE) hasta el commit. null si no existe en el tenant.
Task<ProjectStatus?> HoldStatusAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);
/// La fila para cambiar su estado (FOR NO KEY UPDATE), hasta el commit.
Task LockStatusAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);
```

El SQL vive en `P.Infrastructure/Persistence/ProjectStatusLock.cs`: `SELECT status AS "Value" FROM projects.projects WHERE tenant_id = … AND id = … FOR SHARE` y el mismo con
`FOR NO KEY UPDATE`. Se leen con `SqlQuery<string>(…).ToListAsync()`, sin componer LINQ encima. Dos personas que registran tiempo no se esperan entre sí. Todo cambio de estado
es un `UPDATE` de esa fila, así que **también cubre pausar** sin tocarlo. `FOR NO KEY UPDATE` no choca con las llaves foráneas de los cobros.

**`ProjectHoursWriter`** queda con un solo cuerpo y tres entradas:

```csharp
public Task SaveAsync(Guid tenantId, Guid projectId, DateTimeOffset now, CancellationToken cancellationToken);   // la de hoy: detener y agregar fase
internal Task SaveTimeAsync(Guid tenantId, Guid writtenProjectId, Guid? countedProjectId, DateTimeOffset now, CancellationToken cancellationToken);
internal Task SaveAsync(Guid tenantId, Guid? countedProjectId, Func<CancellationToken, Task> before, DateTimeOffset now, CancellationToken cancellationToken);
```

El cuerpo: abre la transacción, corre `before`, guarda, y sólo con `countedProjectId` toma el candado de las horas y decide el aviso; después, commit. El de `SaveTimeAsync` es
`HoldStatusAsync(writtenProjectId)`, 404 si es `null`, y `ProjectConflicts.EnsureWritable(status)`.

| Quién guarda | `writtenProjectId` | `countedProjectId` |
| --- | --- | --- |
| Arrancar sin otro corriendo | El de la historia | `null` |
| Arrancar deteniendo otro | El de la historia | El del cronómetro detenido |
| Registrar y borrar; editar los minutos | El proyecto | El proyecto |
| Editar sólo fecha o nota | El proyecto | `null` |

`StartStoryTimerHandler` y `UpdateTimeEntryHandler` dejan de recibir `IProjectsUnitOfWork`. La comprobación previa del handler se queda: responde sin tocar el cronómetro anterior.

| Carrera | Qué pasa |
| --- | --- |
| Arrancar o registrar, y cerrar | En fila por la fila del proyecto. Primero el tiempo: cerrar lo ve y responde 422 `timer_running`, o cierra con el registro ya guardado. Primero cerrar: el tiempo relee `Closed` y responde 409 |
| Arrancar y cancelar | Igual: cancelar detiene el que alcanzó a arrancar, o el arranque recibe 409 |
| Detener el propio mientras cancelan | Los dos borran la misma fila: el segundo es 412 y no guarda nada. No quedan dos registros |
| Mover una historia, o cualquier escritura del tablero, y cerrar | `projects.version`: la segunda es 412 |
| Dos `close`, o `close` y `cancel` | El segundo espera la fila y choca al guardar: 412, y sus cobros se deshacen |
| Reintentar `close` | Versión vieja, 412; versión nueva, 409 `invalid_transition` |
| `close` y marcar a mano el hito de cierre | El candado del consecutivo los pone en fila: queda un cobro |

**Orden de candados.** Cerrar: contador de cobros (sólo con hitos), fila del proyecto y contador de prefacturas si aplica. Cancelar y quien escribe tiempo: fila del
proyecto y horas. `SaveDeliveryAsync` no llama a `LockStatusAsync`: toma el contador de cobros, el de prefacturas si aplica y la fila del proyecto al final, en el `UPDATE`;
no hay ciclo con el cierre porque el contador de cobros los pone en fila.

### 2.6 Cerrar y su cobro (R-1, R-4)

`P.Application/ProjectClosing.cs`: `CloseProjectRequest(DateOnly? ClosedOn, string? Note)`, `CancelProjectRequest(string? Reason)`, sus dos validadores, los tres comandos y sus
handlers.

`CloseProjectHandler`:

1. 403; validador; `FindAsync` 404; `ProjectVersions.Ensure` 412; `EnsureTransition(!project.IsFinished)`.
2. `ProjectsCaller.FindAsync` (puede ser `null`, como al pausar) y `ITenantClock.GetAsync`: de ahí salen `Today` y `UtcNow`.
3. Los hitos: sin `QuotationId`, ninguno y no lee el plan; con él, `ProjectPlanMilestones.OfClosing(plan)`. Un plan ilegible lanza y no se guarda nada.
4. `writer.SaveClosingAsync(…)` con la acción que lista los cronómetros, llama a `project.Close` y audita.
5. Responde el tablero.

**`ProjectPhaseMilestones` se renombra a `ProjectPlanMilestones`** (archivo propio, `P.Application/ProjectPlanMilestones.cs`), con `OfPhase(plan, phaseId)` (el `Of` de hoy) y
`OfClosing(plan)`. Los dos parten de la misma lista sin ids repetidos, y después filtran.

**`ProjectChargeWriter`.** El cuerpo de `SaveDeliveryAsync` que va después del candado se extrae, sin cambiar su comportamiento, a
`private Task ChargeMilestonesAsync(Guid tenantId, Project project, IReadOnlyList<ProjectChargeTarget> targets, DateOnly dueOn, Guid? memberId, DateTimeOffset now,
CancellationToken cancellationToken)`: lee el último cobro de cada hito, se queda con los de `IsChargedOnEvent`, y crea cobro, orden de compra, prefactura, auditoría y aviso. Lo usan
la entrega y el cierre:

```csharp
internal Task SaveClosingAsync(
    Guid tenantId, Project project, IReadOnlyList<ProjectChargeTarget> targets, DateOnly closedOn, Guid? memberId, DateTimeOffset now,
    Func<CancellationToken, Task> close, CancellationToken cancellationToken);
```

Transacción; `numbers.LockAsync` sólo si hay hitos; `LockStatusAsync`; `close`; `ChargeMilestonesAsync` si hay hitos; un `SaveChangesAsync`; commit.

| Caso | Resultado al cerrar |
| --- | --- |
| Uno o varios hitos `Closing` | Un cobro `Confirmed` por cada uno, con sus montos congelados, todos o ninguno |
| Ya cobrado a mano, o en un cierre anterior (`Confirmed`, `Invoiced` o `Paid`) | No crea otro (R-4) |
| Cobro marcado y después anulado | Crea otro: el anulado no se cobró. Es la regla de la 802, para corregir un cierre registrado por error |
| Hito anulado sin cobrarlo | No crea |
| En blanco, por lo ejecutado o sin hito de cierre | Ninguno |
| Anticipo, entregas o fechas sin cobrar | No frenan el cierre ni se cobran con él |

El aviso es `projects.milestone.due.v1` con `dueOn = closedOn`: quien cierra puede no tener `projects.billing.manage`.

### 2.7 Cancelar y reabrir (R-2)

`CancelProjectHandler`: los pasos 1 y 2 de cerrar y `hours.SaveAsync(tenantId, project.Id, before, now, …)`. `before`: `LockStatusAsync`; `timers.ListByProjectAsync`; `TimerStopping.Stop`
por cada uno; `project.Cancel`; auditoría. Va por `ProjectHoursWriter` porque detener cambia los minutos dentro del alcance; el aviso de consumo puede salir, como al detener a mano. No
lee el plan ni toca cobros.

`IStoryTimerRepository` gana `Task<IReadOnlyList<StoryTimer>> ListByProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)`, con seguimiento y por `StartedAt`, `Id`.

`ReopenProjectHandler`: `LoadAsync`, `EnsureTransition(project.IsFinished)`, `project.Reopen`, auditoría y `SaveChangesAsync`. No anula cobros ni vuelve a arrancar relojes.

`ProjectPauseFlow` se renombra a `ProjectStatusFlow` (mismo archivo) y `PersistAsync` recibe los `changedFields`: lo usan pausar, reanudar y reabrir.

### 2.8 Los procesos (R-5)

La regla es `Project.IsChargedAutomatically`: nada nace solo en un cancelado.

| Proceso | `Closed` | `Cancelled` |
| --- | --- | --- |
| Hitos por fecha (640) | Sigue: son cobros acordados | No los cobra |
| Corte mensual (653) | Sigue: recoge las horas que quedaron sin cobrar | No crea borrador **ni mueve la marca** |
| Aviso de 8 horas de cronómetro | Sin cambios | Sin cambios |

- `ProjectDueMilestoneProject` y `ProjectBillingCutProject` ganan al final `ProjectStatus Status`, que los dos feeds proyectan. Los lectores (`ProjectDueMilestoneReader`, `ProjectDueCutReader`)
  quitan los cancelados **antes** de leer planes.
- **La defensa va bajo candado**, como ya hace la 640: `ChargeDueMilestoneAsync` y `CreateCutDraftAsync`, después del consecutivo, llaman a `HoldStatusAsync` y salen con `false` si es `null` o no se
  cobra solo. `CreateCutDraftAsync` lo hace antes de `TryHandleAsync` y, en ese caso, **no** marca el corte al salir.
- Al reabrir un cancelado, la corrida siguiente cobra las fechas ya vencidas y atiende el último corte pendiente.
- A mano se sigue pudiendo todo: marcar un hito, el soporte, el borrador por horas.

Cobros sigue mostrando `nextCutOn` en un cancelado, aunque ese corte no cree borrador.

### 2.9 La base

**Migración `AddProjectClosing`.** Su `Up` son cuatro `AddColumn` nulas en `projects.projects`, sin valor por defecto, una `CreateTable` y su índice. **No borra ni pisa datos** y ninguna fila
cambia de estado (CA-3). El `Down` quita las columnas y la tabla.

| `projects.projects` | Tipo |
| --- | --- |
| `closed_on` | `date` |
| `closing_note` | `varchar(2000)` |
| `cancelled_at` | `timestamptz` |
| `cancel_reason` | `varchar(2000)` |

`projects.project_status_changes`: `id` `uuid` PK, `tenant_id` `uuid`, `project_id` `uuid` con FK a `projects.projects` `ON DELETE CASCADE` (el purgador de un pod viejo no la conoce), `status`
`varchar(16)`, `closed_on` `date` nula, `reason` `varchar(2000)` nula, `actor_member_id` `uuid` nula, `occurred_at` `timestamptz`. Índice `IX_project_status_changes_project` por (`project_id`,
`occurred_at`). Las filas pendientes las agrega `ProjectsUnitOfWork.SaveChangesAsync`, junto a la actividad. La tabla entra a `ProjectsTenantDataPurger`, antes de los proyectos, y
`actor_member_id` a `ProjectsUserReferenceProbe` (quince columnas).

**Despliegue.** El esquema es aditivo, pero un pod viejo no conoce `Closed` ni `Cancelled` y EF lanza al leer el nombre («Cannot convert string value…»): si alguien cierra o cancela durante el
despliegue, la lista de esa empresa y ese proyecto fallan **en el pod viejo** hasta que se retire. Es la misma ventana de cada `kind` nuevo de la campana. Vale igual para un rollback después
del primer cierre: antes habría que reabrir. No corrompe datos. Va en el README y en el comentario de cierre.

### 2.10 Auditoría (CA-2)

En el mismo guardado, por `IProjectsAuditPublisher`, sobre el recurso `project` y con quién y cuándo:

| Acción | Campos |
| --- | --- |
| `projects.project.closed` | `status`, `closedOn`, `closingNote` |
| `projects.project.cancelled` | `status`, `cancelledAt`, `cancelReason` |
| `projects.project.reopened` | `status`, `closedOn`, `closingNote`, `cancelledAt`, `cancelReason` |

Además, `projects.timer.stopped` y `projects.time_entry.created` por cada cronómetro detenido, y `projects.charge.created` por cada cobro.

**El motivo** no va en `audit.entries`: la regla del módulo es que ahí sólo van nombres de campos. Queda completo en `project_status_changes`, con quién y cuándo, y no se pierde al reabrir ni al
cancelar otra vez.

### 2.11 Las rutas

| Ruta | Éxito | Declara |
| --- | --- | --- |
| `POST …/projects/{id}/close` | 200 con el tablero | 200, 403, 404, 409, 412, 422, 428 |
| `POST …/projects/{id}/cancel` | 200 con el tablero | las mismas |
| `POST …/projects/{id}/reopen`, sin cuerpo | 200 con el tablero | 200, 403, 404, 409, 412, 428 |

Política `projects.manage`, que ya existe; `If-Match` con la versión del tablero y sin `ETag`, como pausar.

```json
{ "closedOn": "2026-12-26", "note": "Entregado y firmado" }
{ "reason": "El cliente no sigue" }
```

Textos de los validadores: «Elige la fecha de cierre.», «La nota admite hasta 2000 caracteres.», «Escribe el motivo.», «El motivo admite hasta 2000 caracteres.» y «… tiene un carácter no
permitido.». `ProjectWriteRules` gana `Reason(rule, int maxLength)`, en la que delega `ChargeReason`, y `OptionalNote(rule, int maxLength)`, que también usa `RecordEpicDeliveryValidator`.

**Declaran además 409,** porque ahora lo responden: `POST`, `PUT`, `DELETE` y `move` de historias, `PUT …/dependencies`, `POST` y `PUT` de épicas, `PUT …/schedule`, `POST …/schedule/baseline`,
`PUT /{id}`, `pause`, `resume`, `timer/start` y las tres de `time-entries` de una historia. Agregar una fase y las dos de entrega ya lo declaran.

**Snapshot de `ArchitectureTests`.** Tres líneas en `ValidationErrorKeys.snapshot.txt`, entre `AddProjectOptionalPhaseValidator` y `CreateBlankProjectValidator`. No cambia ninguna otra:

```
Modules.Projects.Application.CancelProjectValidator | . | reason
Modules.Projects.Application.CloseProjectValidator | . | closedOn
Modules.Projects.Application.CloseProjectValidator | . | note
```

`MultiReplicaInventory` cita `ProjectCharges.cs:497` y `:308`: se actualizan los números. No cambian permisos, políticas ni referencias entre módulos.

### 2.12 Lo que ve la pantalla

**`ProjectBoardDto`** gana al final `DateOnly? ClosedOn`, `string? ClosingNote`, `DateTimeOffset? CancelledAt`, `string? CancelReason` e `IReadOnlyList<string> ClosingMilestones`. Viajan siempre.

- `ClosingMilestones` son los nombres de los hitos que cerrar dejaría cobrables ahora, para que el diálogo avise sin conocer el plan ni los cobros. Sin montos: el tablero no muestra dinero. Es `[]`
  sin `projects.manage`, con el proyecto terminado o si no hay ninguno. Usa `ProjectPlanMilestones.OfClosing` e `IsChargedOnEvent`, lo mismo que cerrar.
- `IProjectChargeRepository` gana `Task<IReadOnlyDictionary<Guid, ProjectCharge>> ListLatestOfMilestonesAsync(Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> milestoneIds,
  CancellationToken cancellationToken)`: sin seguimiento, el de número mayor de cada hito, en una consulta. El compositor la llama una vez, y sólo si hay hitos de cierre que mirar.
- Cuántas historias faltan ya lo dicen `storiesDone` y `storiesTotal`, exactos porque `close` exige la versión del tablero.

**`allowedActions`.** `ProjectBoardAction` gana `Close`, `Cancel` y `Reopen`, después de `Resume`. Con `projects.manage`:

| Estado | `allowedActions` del tablero | `pausedActions` |
| --- | --- | --- |
| `Active` | las de hoy, y al final `Pause`, `Close`, `Cancel` | `[]` |
| `Paused` | `Update`, `Resume`, `Close`, `Cancel` | las de hoy |
| `Closed`, `Cancelled` | `Reopen` | `[]` |

`Close` se ofrece aunque haya historias abiertas o relojes: la pantalla dice cuántas faltan. Terminado, `[]` en el detalle de una historia, el cronograma y las épicas. Todo sale de `ByStatus`, que recibe una
tercera lista, `whileFinished`. `canEdit` del tiempo ya exige `Active`.

**La lista.** `ProjectListItemDto` y `ProjectListRow` ganan al final `ClosedOn`, `ClosingNote`, `CancelledAt` y `CancelReason`. `status` se lee como `ProjectStatusFilter` (enum de Application: `Active`, `Paused`,
`Closed`, `Cancelled`, `Finished`), por nombre y sin distinguir mayúsculas; otro valor sigue en 422 con la lista de nombres. `IProjectRepository.ListAsync` recibe `IReadOnlyCollection<ProjectStatus> statuses` en vez de
`ProjectStatus?`: sin filtro, `Project.LiveStatuses`; `Finished`, `FinishedStatuses`; los demás, el suyo. `quotationsWithoutProject` no cambia: una cotización con el proyecto terminado sigue teniendo proyecto. Las
horas sin cobrar (`GET …/unbilled-time`) siguen trayendo los de cualquier estado. La lista no tiene contadores por estado.

### 2.13 Decisiones tomadas

- Decisión tomada: el 409 sale de `ProjectConflicts` en Application y el dominio repite la guarda como red; alternativa: mapear códigos de dominio a 409 en `ApiExceptionHandler`; se deshace con: un commit que cambie el mapeo.
- Decisión tomada: un proyecto terminado tampoco cambia nombre ni responsable (409 `finished`); alternativa: admitirlo como en pausa; se deshace con: quitar `EnsureNotFinished` de `Project.Update` y de su handler.
- Decisión tomada: el equipo, los ajustes de cobro y apartar horas siguen con el proyecto terminado; alternativa: bloquearlos; se deshace con: llamar a `ProjectConflicts.EnsureNotFinished` en esos handlers.
- Decisión tomada: un proyecto pausado se cierra y se cancela sin reanudarlo; alternativa: exigir reanudar; se deshace con: cambiar la transición en `Close` y `Cancel`.
- Decisión tomada: pausar o reanudar uno terminado es 409 `invalid_transition`, y los 422 `already_paused` y `not_paused` no cambian; alternativa: 409 `finished`; se deshace con: un commit en los dos handlers.
- Decisión tomada: para cerrar cuentan todas las historias, también las de fuera del alcance; alternativa: sólo las de dentro; se deshace con: cambiar `StoriesOpen`.
- Decisión tomada: un proyecto sin historias se puede cerrar; alternativa: exigir al menos una; se deshace con: una condición en `Close`.
- Decisión tomada: el tiempo y el cierre se separan con la fila del proyecto (`FOR SHARE` y `FOR NO KEY UPDATE`); alternativa: un advisory lock nuevo, que pausar no tomaría; se deshace con: cambiar el SQL de `ProjectStatusLock`.
- Decisión tomada: volver a cerrar cobra de nuevo sólo un hito cuyo cobro se marcó y se anuló; alternativa: no tocar ninguno anulado; se deshace con: una condición propia del cierre en vez de `IsChargedOnEvent`.
- Decisión tomada: el corte mensual de un cancelado no crea borrador ni avanza la marca, y sus horas se cobran a mano; alternativa: seguir creando el borrador; se deshace con: quitar el filtro del corte.
- Decisión tomada: en un cerrado siguen los hitos por fecha y el corte mensual; alternativa: frenarlos también; se deshace con: cambiar `IsChargedAutomatically`.
- Decisión tomada: reabrir limpia fecha, nota y motivo del proyecto, y el historial queda en `project_status_changes`; alternativa: dejar los últimos valores en la fila; se deshace con: un commit en `Reopen`.
- Decisión tomada: `Close` se ofrece aunque falten historias; alternativa: esconderla; se deshace con: una condición en `ForBoard`.
- Decisión tomada: `reopen` responde el tablero con 200 y no pide motivo; alternativa: pedirlo; se deshace con: un cuerpo opcional.

### 2.14 Desviaciones del contrato

Ninguna frena el merge. Van en el comentario de cierre.

- Se desvía del contrato propuesto en: el motivo no va en `audit.entries`, sino en `projects.project_status_changes`. Motivo: la auditoría del módulo sólo lleva nombres de campos, y sin la tabla se perdería al reabrir.
- Se desvía del contrato propuesto en: el tablero y la lista ganan también `cancelledAt`. Motivo: la pantalla muestra la fecha del estado, y sin ella un cancelado no tendría ninguna.
- Se desvía del contrato propuesto en: el tablero gana `closingMilestones`. Motivo: el diálogo de cerrar avisa qué queda cobrable, y la pantalla no conoce el plan ni los cobros.
- Se desvía del contrato propuesto en: fecha futura es 422 `validation.failed` en `closedOn`. Motivo: el contrato no trae código; es el de la entrega y el pago.
- Se desvía del contrato propuesto en: `PUT /projects/{id}` también responde 409 `projects.project.finished`. Motivo: el criterio pide que todas las escrituras pasen por la misma comprobación.
- Se desvía del contrato propuesto en: un cancelado tampoco recibe el borrador del corte mensual. Motivo: es la fecha de cobro de un proyecto por lo ejecutado.

### 2.15 Alternativas descartadas

- **El camino corto:** poner `Closed` y `Cancelled` en el enum y agregar `|| IsFinished` donde hoy se mira `Paused`, sin releer bajo candado. Un reloj podría quedar corriendo en un proyecto cerrado, y el 409 saldría 422.
- **Que arrancar un cronómetro suba la versión del proyecto.** Quien registra tiempo chocaría con quien mueve historias.
- **Copiar `SaveDeliveryAsync` para el cierre.** Dos caminos del mismo cobro.
- **Un proceso que cobre el hito al ver el proyecto cerrado.** Hay una persona cerrando: el cobro nace con el acto, como en la 802.
- **Guardar el motivo en `changed_fields`.** Rompe la regla de la auditoría del módulo.
- **Anular el cobro del cierre al reabrir.** La regla dice que reabrir después de cobrarlo se permite, y sería anular dinero sin el permiso de cobros.
- **Un estado `Finished` guardado.** Es la suma de dos; sólo sirve para filtrar.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| `Close`, `Cancel`, `Reopen` | `P.Domain/Project.cs`, `Pause`, `Resume` y `DeliverEpic` |
| `hasRunningTimer` que responde Application | `P.Domain/Project.cs`, `RemoveStory(…, hasTime, …)` |
| `ProjectStatusChange` y `PullStatusChanges` | `P.Domain/ProjectStoryActivity.cs` y `Project.PullActivity` |
| `ProjectConflicts` | `src/Modules/Purchases/Modules.Purchases.Application/PurchasesConflicts.cs` |
| Handlers | `P.Application/ProjectEpicDelivery.cs` y `P.Application/ProjectPause.cs` |
| Validadores | `P.Application/ProjectEpicDelivery.cs`, `RecordEpicDeliveryValidator` |
| `SaveClosingAsync` | `P.Application/ProjectCharges.cs`, `SaveDeliveryAsync` y `SaveDeliveryRevertAsync` |
| `ProjectStatusLock` y sus dos métodos | `P.Infrastructure/Persistence/ProjectHoursLock.cs`, `ProjectNumberCounter.LockAsync` y `ProjectsUnitOfWork.LockHoursAsync` |
| `ListLatestOfMilestonesAsync` | `P.Infrastructure/Persistence/ProjectChargeRepository.cs`, `ListLiveMilestonesAsync` y `FindLatestOfMilestoneAsync` |
| Filtro de estado por varios valores | `P.Infrastructure/Persistence/ProjectsRepositories.cs`, `billed.Contains(charge.Status)` |
| Tabla con `CASCADE`, purgador y probe | `P.Infrastructure/Persistence/ProjectsDbContext.cs`, `ConfigureHoursNotice`; `ProjectsTenantDataPurger.cs`; `ProjectsUserReferenceProbe.cs` |
| Rutas | `P.Api/ProjectsEndpoints.cs`, `PauseAsync` y `RecordEpicDeliveryAsync` |
| Migración y su prueba | `P.Infrastructure/Persistence/Migrations/20261226125739_AddEpicDelivery.cs`; `T.IntegrationTests/ProjectsMigrationTests.cs` |
| Pruebas de los handlers | `T.UnitTests/ProjectEpicDeliveryHandlerTests.cs`, `ProjectPauseHandlerTests.cs` y `ProjectTimerHandlerTests.cs` |
| Carrera contra Postgres | `T.IntegrationTests/ProjectEpicDeliveryApiTests.cs`, `DeliveringAndMarkingByHandAtOnceLeaveOneCharge`; `ProjectHoursPersistenceTests.cs`, `TwoEntriesThatOnlyTogetherCrossNotifyOnce` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar; el `Up` nunca borra datos; los commits terminan sólo con `Session:`.
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO; 403 y nunca 404 entre empresas; validador para texto libre; ningún status a mano en un handler; auditoría y outbox en la misma transacción.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación», excepción de las tarjetas de Proyectos; «Ejecución de planes: por bloques».
- `.claude/rules/projects.md`: el cobro del hito se lee después del candado; el dinero sale sólo por `ProjectBillingPlanReader`; qué permite un cobro lo dicen sus `Can…`; todo cambio de minutos guarda por `ProjectHoursWriter` y su
  candado es el último; un corte sin atender no mueve la marca; el tablero no muestra dinero; «hoy» es el de la empresa; el motivo no viaja a la auditoría.
- `.claude/rules/build-y-despliegue.md`: expand/contract, migración con el factory de diseño y `MultiReplicaInventory` en el mismo commit.
- `.claude/rules/pruebas-y-entorno-local.md`: lo nuevo va en unitarias; Postgres, sólo para candados, SQL y HTTP.
- `.claude/rules/sql-entre-modulos.md`: no cambia ninguna columna leída por otro módulo.
- `docs/glosario.md` y `docs/estado.md`: los actualiza quien cierra la rama.

## 5. Archivos

**Crear en `src`**

- `P.Domain/ProjectStatusChange.cs`: un paso de estado con su motivo.
- `P.Application/ProjectConflicts.cs`: los 409 del estado.
- `P.Application/ProjectClosing.cs`: cuerpos, validadores, comandos y handlers de cerrar, cancelar y reabrir.
- `P.Application/ProjectPlanMilestones.cs`: qué hitos deja cobrables una fase o el cierre (sale de `ProjectEpicDelivery.cs`).
- `P.Infrastructure/Persistence/ProjectStatusLock.cs`: los dos `SELECT … FOR`.
- `P.Infrastructure/Persistence/Migrations/<fecha>_AddProjectClosing.cs` y su `.Designer.cs`: generados.

**Modificar en `src`**

- `P.Domain/Project.cs`: enum, propiedades, la comprobación y los tres pasos.
- `P.Domain/ProjectCharge.cs`: `IsChargedOnEvent` y `CanChargeOnEvent`, con su comentario.
- `P.Domain/ProjectsErrorCodes.cs`: los cuatro códigos.
- `P.Domain/TimeEntry.cs`: sólo el comentario que nombra `EnsureNotPaused`.
- `P.Application/ProjectStories.cs`: `ProjectBoardWriteGate`, las tres acciones y `ByStatus`.
- `P.Application/ProjectPause.cs`: `ProjectStatusFlow` y `EnsureTransition`.
- `P.Application/ProjectUpdate.cs`: `EnsureNotFinished`.
- `P.Application/ProjectHours.cs`: las tres entradas de `ProjectHoursWriter`.
- `P.Application/ProjectTimers.cs` y `ProjectTimeEntries.cs`: la comprobación y `SaveTimeAsync`.
- `P.Application/ProjectCharges.cs`: `ChargeMilestonesAsync`, `SaveClosingAsync` y el estado bajo candado en los dos caminos automáticos.
- `P.Application/ProjectEpicDelivery.cs`: usa `ProjectPlanMilestones.OfPhase` y `OptionalNote`.
- `P.Application/ProjectWriteRules.cs`: `Reason` y `OptionalNote`.
- `P.Application/ProjectDueMilestones.cs` y `ProjectDueCuts.cs`: `Status` y el filtro.
- `P.Application/ProjectReads.cs`: el filtro de la lista y el compositor.
- `P.Application/ProjectBoardDtos.cs` y `ProjectsPorts.cs`: campos, puertos y sus comentarios. `ProjectListItemDto` está en el primero.
- `P.Application/ProjectsAuditActions.cs`: las tres acciones.
- `P.Application/ProjectsEventNames.cs` e `IProjectChargeEventPublisher.cs`: comentario; `dueOn` también es la fecha de cierre.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`: columnas, `Ignore`, `DbSet` y `ConfigureStatusChange`.
- `P.Infrastructure/Persistence/ProjectsUnitOfWork.cs`: los dos candados y las filas pendientes.
- `P.Infrastructure/Persistence/ProjectsRepositories.cs`: `ListAsync` y `StoryTimerRepository.ListByProjectAsync`.
- `P.Infrastructure/Persistence/ProjectChargeRepository.cs`: `ListLatestOfMilestonesAsync`.
- `P.Infrastructure/Persistence/ProjectDueMilestoneFeed.cs` y `ProjectBillingCutFeed.cs`: proyectan `Status`.
- `P.Infrastructure/Persistence/ProjectsTenantDataPurger.cs` y `ProjectsUserReferenceProbe.cs`: la tabla nueva.
- `P.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs`: generado.
- `P.Api/ProjectsEndpoints.cs`: las tres rutas y los 409 de §2.11.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: los tres handlers.

**Crear en pruebas**

- `T.UnitTests/ProjectClosingTests.cs`: transiciones y reglas del agregado.
- `T.UnitTests/ProjectClosingHandlerTests.cs`: los tres handlers con cobros, relojes y auditoría.
- `T.UnitTests/ProjectClosingValidatorTests.cs`: los dos validadores.
- `T.IntegrationTests/ProjectClosingApiTests.cs`: HTTP y carreras. Se escribe y compila; no se corre acá.

**Modificar en pruebas**

- `T.UnitTests/ProjectsTestDoubles.cs`: `HoldStatusAsync` y `LockStatusAsync` en `FakeProjectsUnitOfWork`, con `ProjectStatus? StatusUnderLock` (`Active` por defecto) y la lista de proyectos bloqueados; `ListByProjectAsync`;
  `ListLatestOfMilestonesAsync` y su contador; `ListAsync` con varios estados y los campos nuevos.
- `T.UnitTests/ProjectPhaseMilestonesTests.cs`: se renombra a `ProjectPlanMilestonesTests.cs` y gana el cierre.
- `T.UnitTests/`: `ProjectTests.cs`, `ProjectChargeTests.cs`, `ProjectPauseHandlerTests.cs`, `UpdateProjectHandlerTests.cs`, `ProjectHoursWriterTests.cs`, `ProjectTimerHandlerTests.cs`, `ProjectTimeEntriesHandlerTests.cs`,
  `ProjectReadsHandlerTests.cs`, `ProjectScheduleHandlerTests.cs`, `ProjectDueMilestoneReaderTests.cs`, `ProjectDueCutReaderTests.cs`, `ProjectChargesHandlerTests.cs` y `ProjectsRoutesTests.cs`: los casos de §6.
- `T.IntegrationTests/`: `ProjectsMigrationTests.cs`, `ProjectPersistenceTests.cs`, `ProjectChargePersistenceTests.cs`, `ProjectsUserReferenceProbeTests.cs`, `ProjectsTenantDataPurgerTests.cs`, `ProjectsReadApiTests.cs`, `ProjectsAccessApiTests.cs`,
  `ProjectsMilestoneDueWorkerTests.cs` y `ProjectsBillingCutWorkerTests.cs`; y la firma de `ListAsync` en `ProjectHoursPersistenceTests.cs` y `ProjectsFromQuotationApiTests.cs`.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` y `MultiReplicaInventory.cs`: §2.11.

**Documentos**

- `README.md`: un § «Proyectos (cerrar, cancelar y reabrir)» después de «pausar y reanudar», con rutas, transiciones, errores, migración y despliegue; `status` de la lista; el 409 en tablero, tiempo y edición; los cancelados en los §§ de la 640 y la 653.
- `.claude/rules/projects.md`: la viñeta nueva, `EnsureNotPaused` por su nombre nuevo en la de la 800 y `ProjectPlanMilestones` en la de la 802.

`docs/estado.md` y `docs/glosario.md` no se tocan en la rama. Al cerrar, el glosario gana las dos entradas de §2, por orden alfabético.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro: `dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Los esperados son literales.

### Bloque A: el agregado y la base

1. **Terminar un proyecto.** `ProjectClosingTests`. Hoy es 2026-12-26.
   - `ClosingADoneProjectRecordsDateAndNote`: historias hechas, 2026-12-24 y `"  Entregado  "` → `Closed`, `ClosedOn` 2026-12-24, nota «Entregado», versión más 1, sin actividad, y un `ProjectStatusChange` `Closed` con «Entregado», el miembro y la
     hora. Nota `"   "` → `null`.
   - `AnOpenStoryHoldsTheClosing`, teoría: una en `InProgress`, una en `InReview` y una de fuera del alcance en `ToDo` → `projects.project.stories_open`, sin tocar versión ni estado. Sin historias, cierra.
   - `ARunningTimerHoldsTheClosing`: `projects.project.timer_running`; con una historia abierta gana `stories_open`.
   - `AFutureClosingDateIsRejected`: 2026-12-27 → `validation.failed` con la única clave `ClosedOn`.
   - `CancellingKeepsTheReason`: con historias abiertas → `Cancelled`, `CancelledAt`, motivo recortado y su `ProjectStatusChange`.
   - `ReopeningClearsTheEnding`, teoría cerrado y cancelado: `Active`, las cuatro en `null`, versión más 1 y tercer `ProjectStatusChange` `Active` sin motivo; el del motivo sigue en la lista.
   - `FinishingAPausedProjectClearsThePause`, teoría cerrar y cancelar: `PausedAt` y `PausedByMemberId` nulos; reabierto queda `Active`.
   - `OnlyTheTransitionsOfTheTableAreAllowed`, teoría con las veinte celdas de §2.2: el estado de llegada o el código.

   Cambio: enum, propiedades, `ProjectStatusChange`, los tres pasos, `Pause`, `Resume` y los códigos.

2. **Una sola comprobación (CA-1, R-3).** `ProjectTests`:
   - `EveryBoardWriteOnAFinishedProjectIsFinishedAndChangesNothing`, teoría cerrado y cancelado: los dieciséis métodos que llaman a `EnsureWritable` (`MoveStory`, `EditStory`, `RescheduleStories`, `SetStoryDependencies`, `SetScheduleBaseline`, `AddStory`,
     `RemoveStory`, `StartTimer`, `LogTime`, `EditTimeEntry`, `RemoveTimeEntry`, `AddEpic`, `AddOptionalPhase`, `RenameEpic`, `DeliverEpic`, `RevertEpicDelivery`) y `Update` → `projects.project.finished`; misma versión e historias.
   - `AFinishedProjectStillSettlesItsTime`: `SetTimeEntryBillable` y `ClaimTimeEntry` funcionan.
   - `EveryBoardWriteOnAPausedProjectIs422PausedAndChangesNothing` y `APausedProjectCanBeUpdated` siguen en verde sin cambiar sus esperados.

   Cambio: `EnsureWritable`, `EnsureNotFinished` y el renombre.

3. **Qué cobra un hecho y qué se cobra solo.**
   - `ProjectChargeTests.AnEventChargesWhatHasNoLiveCharge`, teoría: `null` → `true`; `Confirmed`, `Invoiced`, `Paid` → `false`; marcado y anulado → `true`; `BornVoided` → `false`.
   - `ProjectClosingTests.OnlyACancelledProjectStopsChargingItself`, teoría: `Active`, `Paused`, `Closed` → `true`; `Cancelled` → `false`.

4. **La base (CA-3).** Se escriben y compilan; corren en <https://trello.com/c/lAJvDrRN>.
   - `ProjectsMigrationTests.TheProjectClosingUpOnlyAdds`: cuatro `AddColumnOperation` nulas y sin valor por defecto, una `CreateTableOperation` con FK `Cascade` y un `CreateIndexOperation`; ninguna otra operación, tampoco SQL.
   - `ProjectPersistenceTests.TheEndingOfAProjectRoundTrips`: cierra, relee, reabre, cancela y relee; tres filas en `project_status_changes`, en orden, con sus motivos.
   - `ProjectPersistenceTests.TheStatusLocksNeedATransaction`.
   - `ProjectsUserReferenceProbeTests.WhoFinishedAProjectIsRetained` y la tabla en la lista de `ProjectsTenantDataPurgerTests`.

   Cambio: `ProjectsDbContext`, `ProjectsUnitOfWork`, `ProjectStatusLock`, purgador, probe y migración. Si el modelo queda desfasado, va en un solo commit con el paso 1.

   ```powershell
   dotnet ef migrations add AddProjectClosing --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations
   ```

### Bloque B: los casos de uso

5. **El tiempo bajo candado (CA-1).**
   - `ProjectHoursWriterTests.TimeIsNotSavedOnAProjectThatFinishedMeanwhile`, teoría sobre `SaveTimeAsync` con `StatusUnderLock`: `Closed` y `Cancelled` → `ResourceConflictException` `projects.project.finished`; `Paused` → `projects.project.paused`;
     `null` → 404 `projects.project.not_found`. En todos, 0 guardados y 0 commits. `Active` → uno de cada uno.
   - `ProjectTimerHandlerTests.StartingOnAFinishedProjectIs409AndLeavesThePreviousRunning` y `StartingWhileTheProjectClosesIs409`: la segunda, con el proyecto cargado `Active` y `StatusUnderLock = Closed`.
   - `ProjectTimerHandlerTests.StoppingWorksOnAFinishedProject`.
   - `ProjectTimeEntriesHandlerTests.OnAFinishedProjectLogEditAndDeleteAre409AfterTheOwnerCheck`, y el caso cancelado en `CanEditFollowsAuthorManageAndState` → `false`.
   - `EditingOnlyTheNoteNotifiesNothing` sigue en verde: bloquea el estado, no las horas.

   Cambio: `ProjectConflicts`, los dos métodos del puerto, `ProjectHoursWriter`, los cuatro handlers y `ProjectBoardWriteGate`.

6. **Pausar y editar lo terminado.** `ProjectPauseHandlerTests.PausingOrResumingAFinishedProjectIs409InvalidTransition` y `UpdateProjectHandlerTests.AFinishedProjectIsNotUpdated` (409 `finished`; con la versión vieja gana el 412). Sin guardar ni auditar.
   Cambio: `ProjectStatusFlow` y los tres handlers.

7. **Los validadores.** `ProjectClosingValidatorTests`: cerrar `{}` → `ClosedOn`; nota de 2000 con espacios en los bordes pasa, 2001 no, `null` pasa, NUL → `Note`. Cancelar `{}` y `"   "` → `Reason`; 2000 pasa, 2001 no; NUL → `Reason`.
   `RecordEpicDeliveryValidatorTests` y `VoidProjectChargeValidatorTests` siguen en verde. `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey` sale roja y nombra las tres líneas de §2.11, que se agregan en este commit.

8. **Cerrar y su cobro (R-1, R-4, CA-2).**
   - `ProjectPlanMilestonesTests.OnlyTheClosingMilestonesAreTaken`: `Approval`, `Date`, `PhaseDelivery` y dos `Closing` → los dos, en el orden del plan; uno con el id repetido de un hito anterior de otro disparador no sale.
   - `ProjectClosingHandlerTests.ClosingChargesTheClosingMilestone`: un cobro `Milestone` `Confirmed`, «Saldo final», base 5.000.000 e IVA 950.000, con autor; auditoría `projects.charge.created` y `projects.project.closed` con `status`, `closedOn`, `closingNote`; un aviso con
     `dueOn` igual a `closedOn`; un guardado y un commit; el tablero trae `Closed`, `closedOn`, `closingNote` y `["Reopen"]`.
   - `ReopeningAndClosingAgainDoesNotChargeTwice`, teoría con el cobro en `Confirmed`, `Invoiced` y `Paid` → sigue uno; anulado después de marcado → uno nuevo; hito anulado sin cobrar → ninguno.
   - `AProjectWithoutAClosingMilestoneClosesWithoutCharging`, teoría: en blanco (sin leer el plan en el handler), por lo ejecutado y con sólo hito de anticipo → `Closed`, sin cobros y sin tocar el consecutivo.
   - `ATimerStartedMeanwhileHoldsTheClosing`: el cronómetro aparece al tomar `LockStatusAsync` → `timer_running`; ni cobro, ni auditoría, ni commit.
   - `TheClosingDayIsTheOneOfTheCompany`: a las 2026-12-27T02:00Z en Bogotá, 2026-12-27 → `validation.failed` en `ClosedOn`; 2026-12-26 pasa.
   - `TheClosingErrorsComeInTheOrderOfTheContract`: sin `projects.manage` y en otra empresa → 403; cuerpo vacío en un proyecto que no existe → `ValidationException`; 404; versión vieja de uno cerrado → 412; cerrado → 409 `invalid_transition`; con historia abierta y reloj →
     `stories_open`. En todos, 0 commits y sin cobros.
   - Las de `ProjectEpicDeliveryHandlerTests` siguen en verde sin tocarlas: es la red de la extracción.

   Cambio: `ProjectPlanMilestones`, `ChargeMilestonesAsync`, `SaveClosingAsync`, el handler y su registro.

9. **Cancelar y reabrir (R-2, CA-2).** `ProjectClosingHandlerTests`:
   - `CancellingStopsEveryTimerAndKeepsTheirTime`: relojes de Walter (61 s) y Ada (30 min) → dos registros de 2 y 30 minutos, a nombre de cada uno; ninguno corriendo; auditorías `projects.timer.stopped`, `projects.time_entry.created` y `projects.project.cancelled`; un commit. El
     reloj de otro proyecto sigue.
   - `CancellingLeavesTheChargesAlone`: con un cobro `Confirmed` y un hito de cierre sin cobrar → el cobro conserva estado y versión, ninguno nuevo y sin avisos.
   - `CancellingATimerThatCrossesNotifies`: el aviso de horas sale una vez.
   - `ReopeningKeepsTheCharges`: `Active`, el cobro igual y auditoría `projects.project.reopened`.
   - `TheOtherErrorsComeInOrder`: cancelar y reabrir, con 403, 422 (sólo cancelar), 404, 412 y 409 `invalid_transition`.

10. **Los procesos (R-5).**
    - `ProjectDueMilestoneReaderTests.ACancelledProjectHasNothingDue` y `ProjectDueCutReaderTests.ACancelledProjectHasNoCut`; uno cerrado, en las dos, sí sale.
    - `ProjectChargesHandlerTests.AMilestoneOfAProjectCancelledMeanwhileIsNotCharged`: `StatusUnderLock = Cancelled` → `false`, sin cobro, aviso ni commit.
    - `ProjectChargesHandlerTests.TheCutOfAProjectCancelledMeanwhileStaysPending`: `false`, sin borrador y **la marca no se movió**.

    Cambio: los dos registros, los feeds, los lectores, el escritor y los números de `MultiReplicaInventory`.

11. **El tablero y la lista.** `ProjectReadsHandlerTests`:
    - `TheActionsFollowTheStatus`, teoría con la tabla de §2.12, para `projects.manage` y `projects.work`; el detalle de una historia, las épicas y `ProjectScheduleHandlerTests.EditScheduleNeedsManageAndAnActiveProject`, `[]` terminado.
    - `TheBoardNamesWhatClosingWouldCharge`, teoría: hito de cierre sin cobro → `["Saldo final"]`; con cobro `Confirmed` → `[]`; marcado y anulado → el nombre; anulado sin cobrar, terminado o sin `projects.manage` → `[]`. Una consulta si hay hito que mirar y ninguna si no.
    - `TheListWithoutStatusBringsOnlyTheLiveOnes`: de cuatro proyectos, `Active` y `Paused`. `TheListFiltersByEachStatus`, teoría: los cuatro nombres, `Finished` y `finished`; `Archived` y `1` → `validation.failed` en `status`.
    - `AFinishedRowCarriesItsEnding`: `closedOn`, `closingNote`, `cancelledAt` y `cancelReason`, nulos en una viva.

12. **Las rutas.** `ProjectsRoutesTests.TheEndingRoutesDeclareTheirPolicyAndTheirAnswers`: las tres, `projects.manage` y los códigos de §2.11. `EveryWriteOfTheProjectDeclaresThe409OfAFinishedOne`: las de la lista de §2.11. Las cuatro que ya afirman códigos exactos (editar, cronograma,
    línea base y dependencias) ganan 409. `CompositionRootTests` sale roja si falta un registro.

### Bloque C: HTTP, carreras y documentos

13. **La integración.** Acá la evidencia es que compila; corre en <https://trello.com/c/lAJvDrRN>. `ProjectClosingApiTests`:
    - `ClosingChargesTheMilestoneAndNotifies`: 200, los nombres exactos de los campos, el cobro en `GET …/billing` y una fila `projects.milestone.due.v1`.
    - `ReopeningAndClosingAgainLeavesOneCharge`.
    - `EveryWriteOnAFinishedProjectIs409Finished`: todas las escrituras de la tabla de §2.4 por HTTP; `GET …/billing`, `GET …/profitability` y marcar un hito a mano siguen en 200 y 201.
    - `AStartInFlightHoldsTheClosing`: un ámbito retiene `HoldStatusAsync` con su cronómetro sin confirmar; `close` espera, visto en `pg_stat_activity`, y al confirmar responde 422 `timer_running`.
    - `AStartThatWaitsForTheClosingIs409`: al revés, con `LockStatusAsync`; no queda cronómetro.
    - `TwoClosingsAtOnceLeaveOneCharge`: 200 y 412 (o 409), un cobro y un evento.
    - `CancellingStopsTheTimersOfEveryone` y `TheHeadersAndTheBodyAreChecked` (428, 412, `errors.closedOn`, `errors.note`, `errors.reason`).
    - `ProjectChargePersistenceTests.TheLatestChargeOfEachMilestoneIsListed`: dos hitos, uno anulado y vuelto a marcar, otro proyecto y otra empresa.
    - `ProjectsReadApiTests`: el filtro contra Postgres. `ProjectsMilestoneDueWorkerTests.ACancelledProjectIsChargedOnlyAfterReopening` y su par del corte.
    - `ProjectsAccessApiTests`: las tres rutas en otra empresa y con el módulo apagado.

14. **Cierre,** en un commit `docs:`. README y la viñeta de `projects.md`, que dice: `EnsureWritable` es la única comprobación y el 409 sale de `ProjectConflicts`; quien escribe tiempo guarda por `SaveTimeAsync`, que relee el estado con la fila retenida; el orden de candados es contador
    de cobros, fila del proyecto, contador de prefacturas y horas; los hitos que cobra un hecho salen de `ProjectPlanMilestones` y se crean en `ChargeMilestonesAsync`; en un cancelado nada nace solo y su corte no mueve la marca; el motivo vive en `project_status_changes`.

    Después corren completos `Modules.Projects.UnitTests` y `ArchitectureTests`, y compilan `src/Api`, `Modules.Projects.IntegrationTests`, `Modules.Invoicing.IntegrationTests` y `Modules.Reporting.IntegrationTests`. Quien cierra la rama corre `.\scripts\test-feature.ps1 -DryRun`
    leyendo sus avisos. **No se corre integración.**

| Criterio o regla | Pasos |
| --- | --- |
| CA-1 | 2, 5, 6, 12, 13 |
| CA-2 | 1, 4, 8, 9 |
| CA-3 | 4 |
| R-1 | 3, 8, 13 |
| R-2 | 9 |
| R-3 | 2, 5, 13 |
| R-4 | 3, 8, 13 |
| R-5 | 3, 10, 13 |
| Relojes al cerrar y cancelar | 1, 8, 9, 13 |
| Lista y tablero | 11, 13 |

## 7. Atajos prohibidos

- Comparar `Status` con `Closed` o `Cancelled` en un handler, el compositor o un lector, en vez de `IsFinished`, `IsChargedAutomatically` y `ByStatus`.
- Dejar un `EnsureNotPaused` al lado de `EnsureWritable`, o un `catch` que convierta el 422 en 409.
- Confiar sólo en el proyecto ya cargado al guardar tiempo, o mirar los relojes antes de `LockStatusAsync`.
- Tomar la fila del proyecto antes que el contador de cobros, o cualquier candado después del de las horas.
- Copiar el cuerpo de `SaveDeliveryAsync` o llamar a `ChargeDueMilestoneAsync` para el cierre.
- Crear el cobro en otra petición o después del commit del cierre.
- Anular o borrar un cobro al cancelar o al reabrir.
- Detener los relojes con SQL, sin su registro o sin su auditoría.
- Guardar los minutos de una cancelación sin pasar por `ProjectHoursWriter`.
- Mover la marca del corte de un cancelado.
- Poner el motivo o la nota en la auditoría, un log o el mensaje de una excepción.
- Poner montos en `closingMilestones` o en cualquier campo del tablero.
- Dejar que la lista sin `status` traiga los terminados, o filtrar en memoria.
- Usar la fecha UTC o la de la máquina como «hoy».
- Editar a mano la migración o su snapshot, o rellenar el estado de proyectos viejos.
- Correr integración para tener un GREEN, o afirmar en una unitaria con dobles que el candado funciona.
- Adelantar algo del soporte (806).

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y de los ayudantes de prueba.
- Si los tres handlers comparten un ayudante de carga, mientras el validador siga antes del 404.
- Cómo devuelve el escritor el estado y el cobro leídos bajo candado (tupla o registro privado).
- Si `ListLatestOfMilestonesAsync` agrupa en SQL o en memoria, mientras sea una consulta.
- Si los casos de orden de errores van en una teoría o en pruebas separadas, mientras no falte ninguno.
- Los mensajes en inglés de las excepciones y el texto de los comentarios, del README y de la viñeta, mientras digan lo de §2.

Risk: medio. La migración es aditiva y sin datos. Lo delicado es la carrera entre el tiempo y el cierre, que sólo prueba Postgres (<https://trello.com/c/lAJvDrRN>), y que cerrar crea un cobro confirmado: lo cubren el candado, la versión y el paso 8. Durante el despliegue, un proyecto terminado no
se puede leer desde un pod viejo (§2.9).
