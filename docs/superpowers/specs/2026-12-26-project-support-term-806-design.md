# 806 - Proyectos: plazo de soporte tras el cierre, con aviso antes de vencer

- Tarjeta: 806 `[backend]`. Rebanada 3 de 3.
- Rama: `feat/project-support-term-806`, desde `develop` `ed57bb8df` (ya trae la 804).
- Habilita: <https://trello.com/c/Q4FPn0LM> (frontend).

En las rutas, `P` es `src/Modules/Projects/Modules.Projects`, `N` es `src/Modules/Notifications/Modules.Notifications`, `T` es
`tests/Modules/Projects/Modules.Projects` y `TN` es `tests/Modules/Notifications/Modules.Notifications` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> **Qué y por qué.** Una cotización de proyecto puede incluir días de soporte (`ProjectPricing.cs`, tope `MaxSupportDays`), pero al terminar el
> proyecto nadie sabe hasta cuándo van. Necesidad: https://trello.com/c/l0pZYDbq. Rebanada 3 de 3.
>
> **Contrato** (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):
>
> - El tablero y la lista ganan `support`: `{ days, endsOn, status } | null`. Nulo sin soporte cotizado. `endsOn` es el cierre más los días cotizados
>   (de calendario) y es nulo mientras no se cierre. `status`: `NotStarted`, `Active` o `Ended`.
> - Campana al responsable: `InAppNotificationKind.ProjectSupportEnding`, nuevo al final, siete días antes de `endsOn`. Datos: `projectId`,
>   `projectName`, `endsOn`.
>
> **Reglas:**
>
> - Reabrir borra `endsOn`; al volver a cerrar se cuenta desde la fecha nueva.
> - Un proyecto cancelado no tiene plazo de soporte.
> - El cobro del soporte que ya existe (`…/support/charge`) no cambia, y nada se cobra solo.
> - Si el plazo es de siete días o menos, el aviso sale al cerrar.
> - El barrido sigue el patrón de `ProjectsMilestoneDueWorker`, con la zona del tenant.
>
> **Términos:** Plazo de soporte (`SupportTerm`): días cotizados de soporte, contados desde el cierre. nuevo
>
> **Criterios de aceptación:**
>
> - El aviso sale una sola vez por cierre, con varias réplicas también.
> - El último día del plazo todavía está activo.
>
> **Escenarios:** ninguno.
> **Fuera de esta rebanada:** registrar tiempo de soporte después del cierre y unirlo con los tickets de Soporte.
> **Habilita:** https://trello.com/c/Q4FPn0LM.
> **Decisiones pendientes del owner:** ninguna.

Prototipo: no
Necesidad: https://trello.com/c/l0pZYDbq
Evidencia: ninguna

Con número, para citarlos: (CA-1) un aviso por cierre, también con réplicas; (CA-2) el último día sigue activo. Las reglas: (R-1) reabrir y volver a
cerrar; (R-2) el cancelado; (R-3) el cobro del soporte no cambia; (R-4) plazo corto avisa al cerrar; (R-5) barrido con la zona del tenant. El contrato:
(C-1) `support` en tablero y lista; (C-2) la campana.

Atajos aprobados por el owner: ninguno.

Decisión del owner (2026-12-25): «La idea es Que no se corran las pruebas de Integracion ni completas se hace al final cuando no se tengan más cards» y
«No crear video». Se cierra con build, unitarias de los módulos tocados, `ArchitectureTests` y `.\scripts\test-feature.ps1 -DryRun`. Las de integración
se escriben y compilan; corren en <https://trello.com/c/lAJvDrRN>.

## 2. Diseño

**Plazo de soporte** (`SupportTerm`): días cotizados de soporte, contados desde el cierre. nuevo

El **plazo** no se guarda: se calcula al leer con los días cotizados y `closed_on`. Lo único que se guarda es que un cierre ya avisó.

### 2.1 Lo verificado en el código

- Los días viven en `ProjectPricing.Support.Days` (0 a `ProjectPricingLimits.MaxSupportDays`, 3650). **`ProjectApproval.Support` sólo trae montos**, y es
  `null` si el soporte no tiene precio: no sirve para saber si hay soporte. Los días sí quedan congelados: el precio sólo se escribe en borrador
  (`Quotation.EnsureProjectPricingStage`). Es el mismo caso de `CutDay`, `AdvanceRequired` y las tarifas, que ya salen de `ProjectPricing`.
- `ProjectsBillingPlan` no trae los días. Sus campos no llevan valor por defecto, a propósito, y `ProjectBillingPlanReader` es el único que consume
  `IProjectsBillingPlanSource` (`OnlyThePlanReaderDependsOnTheBillingPlanSource`).
- El compositor del tablero ya lee el plan y «hoy» una vez. La lista lee los planes en lote, pero **escondidos** dentro de
  `ProjectAdvanceReader.ListWaitingAsync`, su único llamador es `ListProjectsHandler`, y no tiene «hoy».
- `ReadManyAsync` omite y registra un plan ilegible; `ReadAsync` lanza.
- `Project.ClosedOn` es `null` salvo en `Closed`. `Project.Update` rechaza lo terminado: el nombre y el responsable **no pueden cambiar entre el
  cierre y el aviso**.
- Cada cierre deja una fila propia en `projects.project_status_changes`, con su `Id`, desde la 804: no hay proyectos cerrados sin ella. Esa fila es el
  cierre. Se inserta en `ProjectsUnitOfWork.SaveChangesAsync`, o sea **después** de la acción que recibe `SaveClosingAsync`.
- `ProjectsMilestoneDueWorker` recorre con `TenantSweep` (eliminación pedida y módulo apagado) y `ProjectDueSweep` (empresa no activa, páginas y cada
  vencido en su scope). `ProjectBillingCutMarks` y `SupportUnassignedAlertStore.TryClaimAsync` son el patrón de la marca con `ON CONFLICT`.
- `ProjectsInAppConsumer.CanReceiveAsync` pregunta módulo encendido, membresía activa y `projects.read` (815).
- `kind` es `varchar(64)` por nombre y sin `CHECK`: el tipo nuevo no pide migración.
- `TheBoardRoutesStillCarryNoMoney` prohíbe `milestones`, `totals` y `currency` en tablero, lista y alcance.

### 2.2 Domain

`P.Domain/SupportTerm.cs`, nuevo. Puro, sin reloj:

```csharp
public enum SupportTermStatus { NotStarted, Active, Ended }

public sealed record SupportTerm
{
    public const int NoticeDays = 7;

    public int Days { get; }
    public DateOnly? EndsOn { get; }

    /// null sin días cotizados o en un proyecto cancelado.
    public static SupportTerm? Of(int days, ProjectStatus status, DateOnly? closedOn);
    public SupportTermStatus StatusOn(DateOnly today);
    public bool IsEndingOn(DateOnly today);
}
```

- `EndsOn` es `closedOn.AddDays(days)`, o `null` si no está cerrado.
- `StatusOn`: sin `EndsOn`, `NotStarted`; `today <= EndsOn`, `Active` (CA-2); después, `Ended`.
- `IsEndingOn`: cierto sólo si está `Active` y faltan `NoticeDays` días o menos. Se compara con `DayNumber`: restar días a una fecha de cierre
  absurdamente vieja (el validador no pone mínimo) lanzaría y tumbaría el cierre.
- Es el único sitio que compara el estado con `Cancelled` para esto.

`Project.Close` pasa de `void` a devolver el `ProjectStatusChange` que ya creaba: es el cierre que el aviso identifica. No cambia nada más.

### 2.3 Los días, por el plan (C-1)

`ProjectsBillingPlan` gana al final `int SupportDays`, **sin valor por defecto**, como sus vecinos: un plan armado sin decirlo sería «no hay soporte»
callado. `ProjectsBillingPlanSource.PlanOf` lo toma de `pricing.Support.Days`; `ProjectBillingPlanReader.Blank` pone 0. No se deduce de
`plan.Support`, que es el monto. No se toca `IProjectsQuotationSource` ni se copia nada al proyecto.

`GET …/billing` y su `support` (montos) no cambian (R-3).

### 2.4 Lo que ve la pantalla (C-1, R-1, R-2)

`P.Application/ProjectSupport.cs`, nuevo, trae `ProjectSupportTermDto(int Days, DateOnly? EndsOn, string Status)` y su fábrica
`static ProjectSupportTermDto? Of(SupportTerm? term, DateOnly today)`. `ProjectBoardDto` y `ProjectListItemDto` ganan al final
`ProjectSupportTermDto? Support`. Viaja siempre, sin importar el permiso: son días, no dinero.

| Proyecto | `support` |
| --- | --- |
| En blanco, 0 días cotizados o cancelado | `null` |
| `Active` o `Paused`, 90 días | `{ "days": 90, "endsOn": null, "status": "NotStarted" }` |
| Cerrado el 2026-12-26, 30 días, hoy hasta 2027-01-25 | `{ "days": 30, "endsOn": "2027-01-25", "status": "Active" }` |
| El mismo, desde 2027-01-26 | `{ "days": 30, "endsOn": "2027-01-25", "status": "Ended" }` |
| Reabierto | Vuelve a `NotStarted` |

- **Tablero:** `SupportTerm.Of(plan.SupportDays, project.Status, project.ClosedOn)` con el plan y el «hoy» que ya tiene. Ninguna consulta nueva.
- **Lista:** `ListProjectsHandler` lee los planes una vez con `ProjectBillingPlanReader.ReadManyAsync` (sólo los cotizados) y los pasa al anticipo. Recibe
  además `ProjectBillingPlanReader` e `ITenantClock`. `ProjectAdvanceReader.ListWaitingAsync` deja de leerlos y queda:

  ```csharp
  public Task<IReadOnlySet<Guid>> ListWaitingAsync(
      Guid tenantId, IReadOnlyList<ProjectListRow> rows, IReadOnlyDictionary<Guid, ProjectsBillingPlan> plans, CancellationToken cancellationToken);
  ```

  Conserva las filas porque la rama de la 835 trabaja ahí. Sigue siendo **una** consulta de planes para toda la lista. Un proyecto con el plan ilegible
  sale con `support` en `null`, registrado una sola vez por el lector, y no tumba la lista. Su tablero sigue fallando, como hoy.

### 2.5 El aviso: una vez por cierre (CA-1)

Tabla nueva `projects.project_support_notices`, una fila por cierre avisado:

| Columna | Tipo |
| --- | --- |
| `closing_id` | `uuid`, llave primaria: el `Id` de la fila `Closed` de `project_status_changes` |
| `tenant_id` | `uuid` |
| `project_id` | `uuid`, FK a `projects.projects` `ON DELETE CASCADE` |
| `notified_at` | `timestamptz` |

`closing_id` no lleva FK a `project_status_changes`: al cerrar, la marca se escribe antes de que `SaveChangesAsync` inserte esa fila.

Puertos nuevos, en `P.Application/ProjectSupport.cs`:

```csharp
public sealed record ProjectSupportProject(
    Guid Id, string Name, Guid ResponsibleMemberId, Guid QuotationId, ProjectStatus Status, DateOnly? ClosedOn, Guid ClosingId);

public interface IProjectSupportFeed
{
    Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken);
    /// Cerrados, cotizados y con el cierre vigente sin avisar, por Id.
    Task<IReadOnlyList<ProjectSupportProject>> ListProjectsAsync(Guid tenantId, Guid? afterProjectId, int take, CancellationToken cancellationToken);
    /// El cierre vigente; null si el proyecto no está cerrado.
    Task<Guid?> FindClosingIdAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);
}

public interface IProjectSupportNoticeMarks
{
    /// true sólo para quien deja la marca. Se confirma con la transacción en curso.
    Task<bool> TryMarkAsync(Guid tenantId, Guid projectId, Guid closingId, DateTimeOffset now, CancellationToken cancellationToken);
}

public interface IProjectSupportEventPublisher
{
    void PublishEnding(
        Guid tenantId, Guid projectId, string projectName, Guid responsibleMemberId, Guid closingId, DateOnly endsOn, DateTimeOffset occurredAt);
}
```

- El cierre vigente es la fila `Closed` más reciente del proyecto (`occurred_at`, después `id`), y sólo si `closed_on` no es nulo.
- `TryMarkAsync`: `INSERT … ON CONFLICT (closing_id) DO NOTHING`, y ganar es haber insertado una fila.

`ProjectSupportNoticeWriter` (Application, scoped) es el **único** que marca y publica:

```csharp
/// Dentro de la transacción del cierre; no guarda ni confirma.
internal Task NotifyOnClosingAsync(
    Guid tenantId, Project project, Guid closingId, int supportDays, DateOnly today, DateTimeOffset now, CancellationToken cancellationToken);
/// Desde el barrido, en su propia transacción. false si no avisó.
internal Task<bool> NotifyEndingAsync(Guid tenantId, ProjectSupportEnding due, DateTimeOffset now, CancellationToken cancellationToken);
```

Los dos terminan en un mismo método privado: `TryMarkAsync` y, sólo si ganó, `PublishEnding`.

`NotifyEndingAsync`: transacción; `HoldStatusAsync` (fila del proyecto `FOR SHARE`), `false` si es `null`; `FindClosingIdAsync` tiene que ser `due.ClosingId`;
marca y evento; `SaveChangesAsync`; commit. No sube la versión del proyecto.

| Carrera | Qué pasa |
| --- | --- |
| Dos réplicas, el mismo cierre | La segunda espera el `INSERT` de la primera, inserta cero filas y suelta: un evento |
| El barrido y reabrir | En fila por la fila del proyecto. Si primero se reabrió, no hay cierre vigente y no avisa |
| Reabrió y volvió a cerrar tras leer la página | El cierre vigente es otro: no avisa con la fecha vieja; la corrida siguiente lo mira |
| El barrido y cerrar | El barrido no ve el cierre hasta su commit, y para entonces la marca ya está |
| El cierre falla al guardar (412) | Marca, evento y cobro se deshacen juntos |

**Evento** `projects.support.ending.v1` (`ProjectsEventNames.SupportEnding`): `{ tenantId, projectId, projectName, responsibleMemberId, closingId, endsOn,
occurredAt }`, `endsOn` en `yyyy-MM-dd` y `correlation_id` igual al proyecto. Sin dinero. Sin auditoría: es un aviso, como los de horas.

### 2.6 Al cerrar (R-4)

El plazo corto lo avisa **el propio cierre, en su transacción**. `CloseProjectHandler` lee el plan una sola vez (en blanco, ninguna, como hoy) y de él
salen los hitos y los días; `ProjectPlanMilestones` gana `TargetsOf(plan, milestones)`, que `ReadTargetsAsync` reutiliza. En la acción que ya recibe
`SaveClosingAsync`, después de `project.Close` y la auditoría, llama a `NotifyOnClosingAsync` con el cierre devuelto.

La condición es `IsEndingOn(hoy)`, no «los días son siete o menos»: con una fecha de cierre pasada, un plazo de 15 días puede tener sólo cinco por
delante, y también avisa ahí. Si al cerrar el plazo ya venció, no avisa: «está por vencer» sería falso, y el tablero ya dice `Ended`.

`ProjectChargeWriter` no cambia. Orden de candados: contador de cobros, fila del proyecto, marca del soporte y contador de prefacturas. La marca es una fila
que sólo este cierre puede tener, así que no agrega ciclos.

### 2.7 El barrido (R-5)

`P.Infrastructure/ProjectsSupportEndingWorker.cs`, calco de `ProjectsMilestoneDueWorker`: `PeriodicLoop` con `PeriodicSchedule.Immediately`,
`PeriodicClock`, `TenantSweep` con `TenantSweepGuards.ForModule(projects)` y `ProjectDueSweep.RunTenantAsync`. Clave nueva
`Projects:Workers:SupportEndingIntervalMinutes`, 15 por defecto y mínimo 1. `Projects:Workers:Enabled` también lo apaga.

`ProjectSupportEndingReader` (Application) recibe la página, lee los planes con `ReadManyAsync` y «hoy» con `ITenantClock` en el instante del tick, y
devuelve `ProjectSupportEnding(Guid ProjectId, string ProjectName, Guid ResponsibleMemberId, Guid ClosingId, DateOnly EndsOn)` por cada `IsEndingOn(hoy)`.

| Caso | Resultado |
| --- | --- |
| Proceso apagado varios días | Avisa en la corrida siguiente si el plazo sigue activo; si ya venció, no avisa |
| Eliminación pedida, módulo apagado o empresa no activa | No avisa ni marca; al volver, igual que la fila anterior |
| Cerrado por un pod viejo con plazo corto | Lo recoge el barrido: es también la red del cierre |
| Ya cerrado al desplegar | Un aviso si le quedan siete días o menos; nada si ya venció |
| Plan ilegible | Se registra y los demás siguen |
| En blanco | No sale: no tiene cotización |

Un cierre con el plazo vencido o sin soporte no se marca y se vuelve a leer en cada corrida. Es el mismo costo que ya paga la 640, que lee todos los
proyectos cotizados.

### 2.8 La campana (C-2)

- `InAppNotificationKind.ProjectSupportEnding`, al final. `ProjectSupportEvents.Ending` en `N.Application`, con prueba de paridad.
- `InAppNotificationMapper`: `["projectId", "projectName", "endsOn"]`.
- `ProjectsInAppConsumer.BuildSupportEndingAsync`: pregunta `CanReceiveAsync(tenantId, responsibleMemberId)` y crea **una** entrada, con `resourceId` el
  proyecto y clave `project-support-ending:{closingId:D}`. La clave es el cierre: un evento republicado no duplica, y cerrar otra vez, aun con la misma
  fecha, avisa otra vez.
- El responsable sin membresía activa, sin `projects.read` o con el módulo apagado: mensaje procesado sin aviso, sin reemplazo (regla 815). El
  responsable no cambia mientras el proyecto esté cerrado. Si se reabre, se cambia y se cierra, el aviso va al nuevo.
- No se resuelve solo ni se retira al reabrir, como los demás avisos de Proyectos.
- Se guarda el nombre: el proyecto cerrado no se renombra y, si se reabre y se renombra, el aviso conserva el de ese momento, como el de horas.

### 2.9 La base y el despliegue

**Migración `AddProjectSupportNotices`:** su `Up` es una `CreateTable` y el índice de la FK. **No borra ni pisa datos.** El `Down` quita la tabla. Entra a
`ProjectsTenantDataPurger`, en `Tables` y en `PurgeAsync`, antes que `projects`. No guarda personas: `ProjectsUserReferenceProbe` no cambia.

Durante el despliegue, un pod viejo no conoce la tabla ni reclama el evento; su purgador borra el proyecto y la FK se lleva la marca. Tampoco sabe leer una
fila con el `kind` nuevo: la lista de la campana de ese miembro falla en ese pod hasta que se retire, y también en un rollback después del primer aviso.
Es la misma ventana de cada `kind` anterior.

### 2.10 `ArchitectureTests`

Cambian exactamente dos archivos, y no se puede evitar: sus pruebas detectan todo proceso periódico nuevo.

- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: entrada `Modules.Projects.Infrastructure.ProjectsSupportEndingWorker`,
  `Idempotent`, con el archivo y la línea de `TryMarkAsync`. Las líneas citadas de `ProjectCharges.cs` siguen iguales porque no se toca.
- `tests/ArchitectureTests/ArchitectureTests/PeriodicWorkerGuardInventory.cs`: la misma clase, `GuardAnswer.Sweep` en las dos guardas.

El simulacro del gate dará por cada uno «Requiere autorización del owner: cambió una prueba de arquitectura». No se relaja ninguna prueba: sólo se
declara un proceso. `ValidationErrorKeys.snapshot.txt` no cambia (no hay validador) y tampoco hay referencias nuevas entre módulos, permisos ni rutas.

### 2.11 Decisiones tomadas

- Decisión tomada: los días salen de `ProjectPricing.Support.Days` por un campo nuevo de `ProjectsBillingPlan`; alternativa: copiarlos al proyecto al crearlo, con migración y relleno; se deshace con: quitar el campo y leerlos de otra fuente.
- Decisión tomada: `endsOn` y `status` se calculan al leer y no se guardan; alternativa: una columna `support_ends_on`; se deshace con: agregar la columna y escribirla al cerrar.
- Decisión tomada: un proyecto cancelado responde `support: null`; alternativa: los días con `endsOn` nulo; se deshace con: una condición en `SupportTerm.Of`.
- Decisión tomada: el soporte con precio y cero días es `support: null`; alternativa: mostrarlo con `days` 0; se deshace con: la misma condición.
- Decisión tomada: el aviso de un plazo corto lo emite el cierre en su transacción y el barrido queda de red; alternativa: dejarlo al siguiente tick, hasta 15 minutos después; se deshace con: quitar la llamada de `CloseProjectHandler`.
- Decisión tomada: si el plazo ya venció, al cerrar o en el barrido, no sale aviso; alternativa: avisar tarde; se deshace con: quitar esa condición de `IsEndingOn`.
- Decisión tomada: la marca es una fila por cierre en una tabla propia; alternativa: una columna en `projects` que `Reopen` limpie, que un pod viejo no limpiaría; se deshace con: dejar de escribirla (la tabla es aditiva).
- Decisión tomada: los proyectos ya cerrados al desplegar avisan si les quedan siete días o menos; alternativa: sembrar marcas para callarlos; se deshace con: un filtro por fecha en el feed.
- Decisión tomada: si el responsable no puede recibir el aviso no se busca a otro ni se guarda; alternativa: avisar a quien gestiona proyectos; se deshace con: otro destinatario en `BuildSupportEndingAsync`.
- Decisión tomada: reabrir no retira el aviso ya entregado; alternativa: resolverlo; se deshace con: un evento de reapertura.

### 2.12 Desviaciones del contrato

Ninguna. Campos, valores y datos de la campana son los de la tarjeta. `closingId` y `responsibleMemberId` viajan sólo en el evento interno.

### 2.13 Alternativas descartadas

- **El camino corto:** calcular `endsOn` en el handler, que el barrido publique en cada corrida y que la clave única de la campana quite los repetidos.
  Llena el outbox, y la clave tendría que ser el proyecto y la fecha, que falla al reabrir y cerrar el mismo día.
- **Sumar el aviso a `ProjectsMilestoneDueWorker`** para no tocar los inventarios. Mezcla crear cobros con avisar, y la tarjeta pide seguir su patrón, no usarlo.
- **Marcar en `project_status_changes`.** Es append-only, y al cerrar la fila todavía no existe.
- **Leer los días con SQL sobre `quotations`.** Rompe la regla del único lector del plan.
- **Un segundo `ReadManyAsync` en la lista.** Dobla la consulta y el registro del plan ilegible.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| `SupportTerm` | `P.Domain/ProjectDateMilestone.cs` y `P.Domain/HoursConsumption.cs` |
| `SupportDays` en el plan | `CutDay`, en `P.Application/ProjectsPorts.cs` y `src/Bootstrapper/ProjectsBillingPlanSource.cs` |
| `support` en tablero y lista | `hoursStatus`, en `P.Application/ProjectReads.cs` y `ProjectBoardDtos.cs` |
| Feed | `P.Infrastructure/Persistence/ProjectBillingCutFeed.cs`, con `PageAfter` de `ProjectPaging.cs` |
| Lector de la página | `P.Application/ProjectDueMilestones.cs`, `ProjectDueMilestoneReader` |
| Marca, su fila y su configuración | `P.Infrastructure/Persistence/ProjectBillingCutMarks.cs`, `ProjectBillingCutMark.cs` y `ConfigureBillingCutMark` en `ProjectsDbContext.cs` |
| `NotifyEndingAsync` | `P.Application/ProjectHours.cs`, `ProjectHoursWriter`; el estado bajo candado, `ProjectCharges.cs`, `IsChargedAutomaticallyAsync` |
| Evento | `P.Infrastructure/ProjectHoursEventPublisher.cs` |
| Worker, opción y registro | `P.Infrastructure/ProjectsMilestoneDueWorker.cs`, `ProjectsWorkerOptions.cs` y `ProjectsInfrastructureExtensions.cs` |
| Campana | `BuildHoursThresholdAsync`, en `N.Infrastructure/InApp/ProjectsInAppConsumer.cs`; `N.Application/ProjectHoursEvents.cs` |
| Paridad del evento | `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectHoursEventParityTests.cs` |
| Pruebas del lector y del escritor | `T.UnitTests/ProjectDueMilestoneReaderTests.cs` y `ProjectHoursWriterTests.cs` |
| Pruebas del cierre | `T.UnitTests/ProjectClosingHandlerTests.cs` |
| Pruebas del worker | `T.IntegrationTests/ProjectsMilestoneDueWorkerTests.cs`, con `ProjectsWorkerTestSupport.cs`; la espera por la fila del proyecto, `WaitUntilWaitingAsync` en `ProjectClosingApiTests.cs` |
| Pruebas de la campana | `TN.IntegrationTests/InAppProjectHoursTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar; el `Up` nunca borra datos; los commits terminan sólo con `Session:`.
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO; auditoría y outbox en la misma transacción; todo repositorio recibe `tenantId`.
- `CLAUDE.md`, «Verificación» (excepción de las tarjetas de Proyectos) y «Ejecución de planes: por bloques».
- `.claude/rules/projects.md`: el plan sale sólo por `ProjectBillingPlanReader`; el tablero no muestra dinero; una vista de toda la empresa no se cae por
  un proyecto roto; el estado se relee con la fila retenida y no se compara en un handler, el compositor o un lector; «hoy» es el de la empresa; un aviso a
  una persona pasa por `CanReceiveAsync` y sus pruebas registran la empresa con `RegisterProjectsOwnerAsync`.
- `.claude/rules/build-y-despliegue.md`: expand/contract, migración con el factory de diseño, y los dos inventarios en el mismo commit que el worker.
- `.claude/rules/sql-entre-modulos.md`: no se lee ninguna tabla de otro módulo por nombre. El adaptador usa LINQ sobre el modelo de Cotizaciones.
- `docs/glosario.md` y `docs/estado.md`: los actualiza quien cierra la rama.

## 5. Archivos

**Crear en `src`**

- `P.Domain/SupportTerm.cs`: cuándo termina el soporte, su estado y si está por vencer.
- `P.Application/ProjectSupport.cs`: el DTO, los tres puertos, el lector de la página y `ProjectSupportNoticeWriter`.
- `P.Infrastructure/ProjectSupportEventPublisher.cs`: el evento en el outbox.
- `P.Infrastructure/ProjectsSupportEndingWorker.cs`: el barrido.
- `P.Infrastructure/Persistence/ProjectSupportFeed.cs`: los cerrados sin avisar y el cierre vigente.
- `P.Infrastructure/Persistence/ProjectSupportNoticeMark.cs` y `ProjectSupportNoticeMarks.cs`: la fila y su `INSERT … ON CONFLICT`.
- `P.Infrastructure/Persistence/Migrations/<fecha>_AddProjectSupportNotices.cs` y su `.Designer.cs`: generados.
- `N.Application/ProjectSupportEvents.cs`: la copia del nombre del evento.

**Modificar en `src`**

- `P.Domain/Project.cs`: `Close` devuelve su `ProjectStatusChange`.
- `P.Application/ProjectsPorts.cs`: `ProjectsBillingPlan.SupportDays` y su comentario.
- `P.Application/ProjectBillingPlanReader.cs`: 0 en `Blank`.
- `P.Application/ProjectAdvances.cs`: `ListWaitingAsync` recibe los planes.
- `P.Application/ProjectBoardDtos.cs`: `Support` en los dos DTO, con el motivo.
- `P.Application/ProjectReads.cs`: la lista lee los planes una vez; `support` en lista y tablero.
- `P.Application/ProjectPlanMilestones.cs`: `TargetsOf`.
- `P.Application/ProjectClosing.cs`: un solo plan y el aviso del plazo corto.
- `P.Application/ProjectsEventNames.cs`: `SupportEnding`.
- `P.Infrastructure/ProjectDueSweep.cs`: sólo su comentario; ya no es sólo de cobros.
- `P.Infrastructure/ProjectsWorkerOptions.cs` y `ProjectsInfrastructureExtensions.cs`: la clave, los registros y el worker.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`, `ProjectsTenantDataPurger.cs` y `Migrations/ProjectsDbContextModelSnapshot.cs` (generado): la tabla.
- `src/Bootstrapper/ProjectsBillingPlanSource.cs`: los días, y su comentario de qué sale de `ProjectPricing`.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: el lector y el escritor.
- `src/Api/appsettings.example.json`: `SupportEndingIntervalMinutes`.
- `N.Domain/InAppNotificationKind.cs`, `N.Application/InApp/InAppNotificationMapper.cs` y `N.Infrastructure/InApp/ProjectsInAppConsumer.cs`: el aviso.

**Crear en pruebas**

- `T.UnitTests/SupportTermTests.cs`, `ProjectSupportEndingReaderTests.cs` y `ProjectSupportNoticeWriterTests.cs`.
- `T.IntegrationTests/ProjectsSupportEndingWorkerTests.cs`.
- `TN.IntegrationTests/InAppProjectSupportTests.cs`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectSupportEventParityTests.cs`.

**Modificar en pruebas**

- `T.UnitTests/ProjectsTestDoubles.cs`: `FakeProjectSupportFeed`, `FakeProjectSupportNoticeMarks`, `FakeProjectSupportEventPublisher`.
- `T.UnitTests/ProjectClosingTests.cs`, `ProjectClosingHandlerTests.cs`, `ProjectReadsHandlerTests.cs`, `ProjectAdvanceHandlerTests.cs` y `ListProjectsValidatorTests.cs`: casos de §6 y constructores.
- Los demás de `T.UnitTests` que construyen `ProjectsBillingPlan`: un `0` más, sin otro cambio. Los nombra el compilador.
- `T.IntegrationTests/ProjectsQuotationSeed.cs`: los días de soporte, 0 por defecto. `ProjectClosingApiTests.cs`, `ProjectBillingApiTests.cs`, `ProjectsReadApiTests.cs`, `ProjectsMigrationTests.cs` y `ProjectsTenantDataPurgerTests.cs`: casos de §6.
- `TN.UnitTests/InAppProjectsKindsTests.cs` y `TN.IntegrationTests/InAppProjectsModuleOffTests.cs`.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` y `PeriodicWorkerGuardInventory.cs`: §2.10.

**Documentos**

- `README.md`: un § «Proyectos (plazo de soporte)» después de «cerrar, cancelar y reabrir»: `support`, el aviso, la clave de configuración, la migración y el despliegue.
- `.claude/rules/projects.md`: una viñeta, y la de la 815 nombra también este aviso.

`docs/estado.md` y `docs/glosario.md` no se tocan en la rama. Al cerrar, el glosario gana **Plazo de soporte** (`SupportTerm`), por orden alfabético.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Los esperados son literales. En las unitarias hoy es 2026-12-26 en Bogotá.

### Bloque A: el plazo y lo que ve la pantalla

1. **La regla (CA-2, R-1, R-2).** `SupportTermTests`:
   - `BeforeClosingItHasNotStarted`, teoría `Active` y `Paused`: 90 días → `Days` 90, `EndsOn` nulo, `NotStarted`, y `IsEndingOn` falso.
   - `WithoutQuotedDaysThereIsNoTerm`: 0 días → `null` en `Active` y en `Closed`.
   - `ACancelledProjectHasNoTerm`: 90 días y `Cancelled` → `null`.
   - `TheLastDayIsStillActive`: cerrado el 2026-12-26 con 30 días → `EndsOn` 2027-01-25; `Active` el 2026-12-26 y el 2027-01-25; `Ended` el 2027-01-26.
   - `ItIsEndingFromSevenDaysBefore`, teoría sobre el mismo plazo: 2027-01-17 no; 2027-01-18, 2027-01-22 y 2027-01-25 sí; 2027-01-26 no.
   - `AShortTermIsEndingOnTheClosingDay`, teoría: 1 y 7 días sí; 8 no.
   - `AnAbsurdClosingDateDoesNotFail`: cerrado el 0001-01-01 con 3 días → `Ended`, `IsEndingOn` falso y sin excepción.

   Cambio: `SupportTerm.cs`.

2. **Los días en el plan y en el tablero (C-1, R-1, R-2).** `ProjectReadsHandlerTests.TheBoardCarriesTheSupportTerm`, teoría con 30 días: `Active` y `Paused` →
   `(30, null, "NotStarted")`; cerrado hoy → `(30, 2027-01-25, "Active")`; cerrado el 2026-11-26 → `(30, 2026-12-26, "Active")`; cerrado el 2026-11-25 →
   `(30, 2026-12-25, "Ended")`; cancelado → `null`; reabierto → `NotStarted`. Aparte: 0 días y un proyecto en blanco → `null`; un plan con montos de soporte y
   0 días → `null`; y con sólo `projects.read` sale igual. `ProjectReadsHandlerTests.TheBoardAsksTheSameNumberOfQueriesForAnySize` sigue en verde.

   Cambio: `SupportDays` en el plan, el adaptador, `Blank`, el DTO, su fábrica y el compositor.

3. **La lista en una sola lectura (C-1).**
   - `ProjectReadsHandlerTests.TheListCarriesTheSupportTermWithASingleReadOfThePlans`: tres cotizados (uno vivo, uno cerrado hoy y uno cancelado) y uno en
     blanco, con estados `Active` y `Finished` → cada `support` esperado, y `ManyCalls` con un elemento por petición.
   - `ProjectReadsHandlerTests.AProjectWithoutAReadablePlanStaysInTheListWithoutSupport`: su cotización en `Missing` → la fila sale con `support` `null`,
     la otra conserva el suyo y hay un solo error registrado.
   - Las de `ProjectAdvanceHandlerTests` sobre `waitingAdvance` siguen en verde con el constructor nuevo.

   Cambio: `ListProjectsHandler` y `ListWaitingAsync`.

### Bloque B: el aviso por cierre

4. **La base.** Se escriben y compilan; corren en <https://trello.com/c/lAJvDrRN>.
   - `ProjectsMigrationTests.TheSupportNoticesUpOnlyCreatesItsTable`: una `CreateTableOperation` con FK `Cascade` y llave `closing_id`, y una
     `CreateIndexOperation`; ninguna otra operación, tampoco SQL.
   - La tabla en la lista de `ProjectsTenantDataPurgerTests`, con una marca sembrada.

   Cambio: la fila, su configuración, el purgador y la migración.

   ```powershell
   dotnet ef migrations add AddProjectSupportNotices --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations
   ```

5. **Marcar y publicar una sola vez (CA-1).** `ProjectSupportNoticeWriterTests`, sobre `NotifyEndingAsync`:
   - `TheResponsibleIsToldOnce`: la primera llamada, `true`, un evento con proyecto, nombre, responsable, cierre y `endsOn` 2027-01-02, un guardado y un commit;
     la segunda, `false`, y sigue uno.
   - `AProjectReopenedMeanwhileIsNotNotified`: el feed responde `null` → `false`, sin marca, evento ni commit.
   - `AProjectClosedAgainMeanwhileIsNotNotifiedWithTheOldDate`: el feed responde otro cierre → lo mismo.
   - `AProjectThatNoLongerExistsIsNotNotified`: `StatusUnderLock` nulo → lo mismo.
   - `ProjectSupportEventParityTests`, con `TheProducerAndTheBellUseTheSameEventName` y `BothCopiesAreTheNameInTheEventContract`
     (`projects.support.ending.v1`).

   Cambio: los puertos, el escritor, el feed, la marca, el publicador, los dos nombres del evento y sus registros.

6. **El plazo corto avisa al cerrar (R-4, R-1, R-3).**
   - `ProjectClosingTests.ClosingReturnsItsStatusChange`: lo devuelto es el mismo que entrega `PullStatusChanges`.
   - `ProjectClosingHandlerTests.AShortTermIsNotifiedWithTheClosing`, teoría: 1 día → `endsOn` 2026-12-27; 7 días → 2027-01-02; 15 días cerrando con fecha
     2026-12-16 → 2026-12-31. Un evento al responsable, un guardado y un commit, y **ningún cobro**.
   - `ALongerOrFinishedTermIsNotNotifiedOnClosing`, teoría: 8 días; 0 días; y 5 días cerrando con fecha 2026-12-16 → ningún evento.
   - `ClosingAgainOnTheSameDateNotifiesAgain`: cerrar, reabrir y cerrar con la misma fecha y 7 días → dos eventos con el mismo `endsOn` y distinto cierre.
   - `AClosingThatFailsNotifiesNothing`: con un reloj que aparece bajo el candado → `timer_running`, sin marca ni evento.
   - `ABlankProjectClosesWithoutReadingAPlan` y `CancellingNotifiesNothing`: sin evento; el primero, sin llamar al plan.
   - Las de cobro de `ProjectClosingHandlerTests` y las de `ProjectEpicDeliveryHandlerTests` siguen en verde sin cambiar sus esperados.

   Cambio: `Close`, `TargetsOf` y `CloseProjectHandler`.

7. **Qué vence, y el barrido (R-5).** `ProjectSupportEndingReaderTests`:
   - `OnlyTheClosingsAboutToEndAreListed`: cerrado hoy con 7, 8 y 0 días, y uno vencido ayer → sólo el primero, con todos sus datos.
   - `ADayWithTheProcessOffIsRecovered`: a tres días del final → sale; el último día → sale.
   - `TodayIsTheDayOfTheCompany`: plazo hasta 2027-01-03. A las 2026-12-27T04:59Z en Bogotá todavía es 26 → no sale; a las 05:00Z → sale.
   - `AnUnreadablePlanDoesNotStopTheOthers` y `ThePlansAreReadOnce`: tres proyectos → un `ManyCalls`. Página vacía → ninguna lectura.

   Cambio: el lector, el worker, la opción, sus registros, `appsettings.example.json` y los dos inventarios, en el mismo commit. `MultiReplicaInventoryTests` y
   `PeriodicWorkerGuardInventoryTests` salen rojas y nombran el worker: es el RED de los inventarios.

### Bloque C: la campana, la integración y los documentos

8. **El tipo y sus claves (C-2).** `InAppProjectsKindsTests.SupportEndingServesOnlyItsThreeKeys`: guardadas las tres más `amount` → sólo `endsOn`, `projectId` y
   `projectName`, con sus valores. Cambio: el enum, el mapper y `BuildSupportEndingAsync` en el consumidor, con su comentario.

9. **La integración.** Acá la evidencia es que compila; corre en <https://trello.com/c/lAJvDrRN>.
   - `ProjectsSupportEndingWorkerTests`:
     - `TwoReplicasAtOnceLeaveOneNotice`: una transacción retiene la fila del proyecto `FOR NO KEY UPDATE` hasta que las dos réplicas esperan, visto en
       `pg_stat_activity`; al soltar, un evento, una marca y ningún error registrado (CA-1).
     - `TheNoticeGoesOutSevenDaysBeforeInTheCompanyZone`, `RepeatingTheRunAddsNothing` y `ATermAlreadyOverIsNotNotified`.
     - `ReopeningAndClosingAgainNotifiesAgain`: dos cierres y dos eventos; reabierto, ninguno.
     - `AShortTermClosedWithoutItsNoticeIsPickedUp`: se cierra por HTTP, se borran marca y evento, y el barrido lo recoge.
     - `ATenantBeingDeletedOffOrSuspendedIsNotNotified`, teoría de tres; apagado y suspendido, avisa al volver.
     - `EveryClosedProjectIsReachedAcrossPages`, con `PageSize` 1.
   - `ProjectClosingApiTests.ClosingWithAShortTermNotifiesInTheSameRequest`: tablero con `support`, un evento, y el barrido siguiente no agrega otro.
   - `ProjectBillingApiTests.TheBoardRoutesStillCarryNoMoney`: la cotización lleva además días y precio de soporte, y `support` trae exactamente `days`,
     `endsOn` y `status`. `ProjectsReadApiTests`: `support` en la lista.
   - `InAppProjectSupportTests`: `TheResponsibleGetsOneEntryPerClosing` (el mismo cierre en dos mensajes, una; otro cierre, dos) y
     `AResponsibleWhoCannotReadProjectsGetsNothing`. Se registra la empresa con `RegisterProjectsOwnerAsync`.
   - `InAppProjectsModuleOffTests`: el evento nuevo en los dos lados.

10. **Cierre,** en un commit `docs:`. README y la viñeta de `projects.md`, que dice: el plazo no se guarda y sale sólo de `SupportTerm`; los días vienen de
    `ProjectsBillingPlan.SupportDays`, no del monto; la marca y la clave de la campana son el cierre (`project_status_changes.id`), nunca el proyecto ni la
    fecha; marcar y publicar pasa sólo por `ProjectSupportNoticeWriter`; un plazo vencido no avisa.

    Después corren completos `Modules.Projects.UnitTests`, `Modules.Notifications.UnitTests`, `Bootstrapper.UnitTests` y `ArchitectureTests`, y compilan
    `src/Api`, `Modules.Projects.IntegrationTests` y `Modules.Notifications.IntegrationTests`. Quien cierra la rama corre `.\scripts\test-feature.ps1 -DryRun`
    leyendo sus avisos. **No se corre integración.**

| Criterio o regla | Pasos |
| --- | --- |
| CA-1 | 4, 5, 6, 9 |
| CA-2 | 1, 2 |
| R-1 | 1, 2, 6, 9 |
| R-2 | 1, 2, 3, 6 |
| R-3 | 2, 6, 9 |
| R-4 | 1, 6, 9 |
| R-5 | 7, 9 |
| C-1 | 2, 3, 9 |
| C-2 | 5, 8, 9 |

## 7. Atajos prohibidos

- Deducir si hay soporte de `plan.Support`, que es el monto, o darle valor por defecto a `SupportDays`.
- Leer los días con `IProjectsQuotationSource`, `IProjectsBillingPlanSource` o SQL, en vez de `ProjectBillingPlanReader`.
- Guardar `endsOn` o el estado, o repetir la cuenta fuera de `SupportTerm`.
- Poner el precio del soporte, o si ya se cobró, en `support`.
- Leer un plan por fila en la lista o en el barrido, o dos veces los mismos.
- Usar el proyecto, la fecha o el mensaje como clave del aviso, en la tabla o en la campana.
- Publicar sin haber ganado la marca, o marcar en una transacción distinta a la del evento.
- Marcar «avisado» un cierre que no avisó, para ahorrar lecturas.
- Avisar desde el barrido sin releer el cierre con la fila del proyecto retenida.
- Crear la entrada de la campana sin `CanReceiveAsync`, o tragar su excepción.
- Crear o anular un cobro de soporte al cerrar, vencer o reabrir.
- Usar la fecha UTC o la de la máquina como «hoy».
- Colgar el aviso de otro worker para no tocar los inventarios, o relajar una prueba de `ArchitectureTests`.
- Editar a mano la migración o su snapshot.
- Correr integración para tener un GREEN, o afirmar con dobles que dos réplicas dejan un aviso.
- Adelantar el tiempo de soporte después del cierre o los tickets.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y de los ayudantes de prueba.
- Si `ProjectSupport.cs` se parte en dos archivos (la lectura y el aviso).
- Cómo expresa el feed el cierre vigente en LINQ, mientras filtre en SQL y sea una consulta por página.
- Si los casos de una teoría van en pruebas separadas, mientras no falte ninguno.
- Los mensajes en inglés de los logs y las excepciones, y el texto de los comentarios, del README y de la viñeta, mientras digan lo de §2.

Risk: medio. La migración es aditiva y sin datos, y no toca dinero. Lo delicado es que el aviso salga una sola vez por cierre, que sólo prueba Postgres
(<https://trello.com/c/lAJvDrRN>), y que el aviso va dentro de la transacción que crea el cobro del cierre: si falla, falla el cierre. Durante el despliegue,
la campana del responsable avisado no abre en un pod viejo.
