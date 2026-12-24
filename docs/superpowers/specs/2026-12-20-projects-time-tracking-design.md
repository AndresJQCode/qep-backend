# Proyectos: cronómetro y registro de tiempo de una historia

Tarjeta 569, `[backend] Proyectos: cronómetro y registro de tiempo`. Rama `feature/projects-time-tracking`, sale de `develop` `40d71d2f6`.
Es la rebanada 7 de 8 de la entrega 2 de Proyectos. Se apoya en la rebanada 3 (`docs/superpowers/specs/2026-12-19-projects-story-out-of-scope-delete-epics-design.md`,
regla `projects.story.has_time`) y en la 6 (`docs/superpowers/specs/2026-12-20-projects-pause-resume-design.md`, `Project.EnsureNotPaused` y
`ProjectBoardWriteGate`). Las dos ya están en `develop`.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> **Qué y por qué.** Cada persona registra el tiempo que dedica a una historia, con un cronómetro (uno corriendo por persona, P10) o a mano (P15), para que el proyecto sepa cuántas horas lleva. Es la base de horas de la entrega 4. Necesidad: https://trello.com/c/Xz3nDjlk. Rebanada 7 de 8.
>
> **Prototipo:** https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas «8 · Tablero del proyecto» (cronómetro de la tarjeta y horas) y «9 · Detalle de una historia» (sección Tiempo).
>
> **Contrato aprobado por el owner (2026-12-18, https://trello.com/c/Xz3nDjlk):** base `/api/v1/tenants/{tenantId}/projects`. Todo propuesto.
> - Rutas:
>   - `GET /projects/timer` (`projects.work`): el cronómetro corriendo de quien llama, `{projectId, projectName, storyId, storyKey, storyTitle, startedAt}`, o 204 sin cronómetro.
>   - `POST /projects/{id}/stories/{storyId}/timer/start` (`projects.work`): arranca; si la persona tenía otro corriendo, lo detiene primero y guarda su registro (un cronómetro por persona). Devuelve el cronómetro.
>   - `POST /projects/timer/stop` (`projects.work`): detiene el de quien llama y crea un registro con fecha de inicio y minutos redondeados hacia arriba (mínimo 1). 204 si no había.
>   - `GET /projects/{id}/stories/{storyId}/time-entries` (`projects.read`): `[{id, memberId, memberName, date, minutes, note?, source: Timer | Manual, canEdit}]`, más `totalMinutes`.
>   - `POST …/time-entries` (`projects.work`): `{date, minutes, note?}`. `PUT …/time-entries/{entryId}` y `DELETE …/time-entries/{entryId}`: sólo el autor (o `projects.manage`).
>   - `GET /projects/{id}` llena `loggedMinutes` por historia y agrega `myRunningTimer? {storyId, startedAt}`.
> - Errores: 422 `projects.time_entry.future_date` (campo `date`); validación de `minutes` (1–1440, campo `minutes`) y `note` (tope 500); 403 `projects.time_entry.not_owner` al tocar el registro de otra persona; 404 `projects.time_entry.not_found`; 422 `projects.project.paused` (arrancar o registrar en un pausado; detener sí se permite).
> - La hora la pone el servidor; `date` es fecha local del tenant (zona de la configuración regional).
> - Lo que no cambia: el tiempo no tiene valor en pesos en esta entrega.
>
> **Términos:**
> - **Cronómetro** (`Timer`): medición en curso del tiempo de una persona en una historia; uno por persona. — nuevo
> - **Registro de tiempo** (`TimeEntry`): minutos trabajados por una persona en una historia en una fecha. — nuevo
>
> **Criterios de aceptación:**
> - Arrancar el cronómetro en una historia con otro corriendo detiene el anterior y guarda su registro.
> - Detener crea un registro y suma `loggedMinutes` de la historia.
> - Un registro con fecha futura responde 422 `future_date`; editar el de otra persona sin `projects.manage`, 403 `not_owner`.
> - Con el proyecto pausado, arrancar responde 422 `paused` y detener funciona.
> - Borrar una historia con registros sigue respondiendo 422 `projects.story.has_time` (rebanada 3).
>
> **Fuera de esta rebanada:** aviso del cronómetro largo (8); horas de la entrega 4.
> **Habilita:** https://trello.com/c/ZMimDWrk
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación, copiados de la tarjeta:

1. **CA-1.** Arrancar el cronómetro en una historia con otro corriendo detiene el anterior y guarda su registro.
2. **CA-2.** Detener crea un registro y suma `loggedMinutes` de la historia.
3. **CA-3.** Un registro con fecha futura responde 422 `future_date`; editar el de otra persona sin `projects.manage`, 403 `not_owner`.
4. **CA-4.** Con el proyecto pausado, arrancar responde 422 `paused` y detener funciona.
5. **CA-5.** Borrar una historia con registros sigue respondiendo 422 `projects.story.has_time` (rebanada 3).

Fuera de esta rebanada: el aviso del cronómetro largo (rebanada 8) y las horas de la entrega 4.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas «8 · Tablero del proyecto» (cronómetro de la tarjeta y horas) y «9 · Detalle de una historia» (sección Tiempo).
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: API

## 2. Diseño

Este spec se desvía del contrato aprobado en varios puntos. Cada uno, con su archivo y su motivo, está en «Desviaciones del contrato», más
abajo: la acción `LogTime` en `allowedActions`, editar y borrar un registro también responden 422 `paused`, el cuerpo de las respuestas que
el contrato no fija, arrancar en la historia que ya corre, `has_time` con un cronómetro corriendo, el 403 sin membresía, el 412 de las
carreras, la política compuesta de `PUT`/`DELETE`, `canEdit` con el proyecto pausado, el alcance de `myRunningTimer`, los registros del
cronómetro de más de 1440 minutos, la clase `StoryTimer` y la falta de `If-Match`.

Todo vive en `Modules.Projects` (Domain → Application → Infrastructure → Api) más el registro en `Bootstrapper`. **No hay puerto nuevo hacia
otro módulo, ni adaptador de Bootstrapper, ni referencia nueva entre módulos.** La zona del tenant sale de `ITenantClock`
(`Modules.Tenancy.Application`), que Projects ya referencia (`ProjectsLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules`).
**Hay migración**: dos tablas nuevas. Su `Up` sólo crea (§ «Infraestructura»). Ninguna prueba de `tests/ArchitectureTests/` cambia, salvo el
snapshot `ValidationErrorKeys.snapshot.txt`, que suma tres líneas por el validador nuevo (está en las desviaciones).

### Términos

Términos de la tarjeta. Mandan sobre el glosario. `docs/glosario.md` todavía no los tiene y los escribe `cerrar-rama` en `develop`, no esta rama:

- **Cronómetro** (`Timer`): medición en curso del tiempo de una persona en una historia; uno por persona. — nuevo. En el código la clase es
  `StoryTimer` (ver desviaciones).
- **Registro de tiempo** (`TimeEntry`): minutos trabajados por una persona en una historia en una fecha. — nuevo

Términos que ya existen y se usan: **Proyecto** (`Project`), **Historia** (`ProjectStory`, clave HU-n), **Épica** (`ProjectEpic`),
**Pausado** (`Paused`), **Columna** (`StoryColumn`), **Responsable del proyecto** (`ResponsibleMemberId`).

### Lo que ya existe y se reutiliza (verificado en `develop` `40d71d2f6`)

- `ProjectsPermissions.Read` (`projects.read`), `Work` (`projects.work`) y `Manage` (`projects.manage`) existen en
  `src/Modules/Projects/Modules.Projects.Application/ProjectsPermissions.cs`, y cada uno tiene su `PermissionDefinition` y su política en
  `src/Bootstrapper/Registration/ProjectsRegistration.cs` (`AddProjectsModulePermissions` y `AddProjectsModulePolicies`). **No hace falta
  ningún permiso nuevo.** Sí hace falta una **política compuesta** nueva (no es un permiso): ver «API».
- `Project.EnsureNotPaused()` es público, y su `<summary>` ya dice que «la rebanada 7 (cronómetro y tiempo) lo llama desde cada escritura de
  tiempo». `ProjectsErrorCodes.ProjectPaused` ya está documentado para «(y, desde la rebanada 7, del tiempo)».
- `projects.story.has_time` (`ProjectsErrorCodes.StoryHasTime`) lo lanza `Project.RemoveStory(storyId, hasTime, now)` cuando `hasTime` es
  verdadero. `DeleteProjectStoryHandler` lo pide al puerto `IProjectStoryTimeProbe.HasTimeAsync(tenantId, storyId, ct)` y
  `ProjectStoryDetailComposer.CanDeleteAsync` también. **Hoy el adaptador `ProjectStoryTimeProbe`
  (`src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectStoryTimeProbe.cs`) devuelve siempre `false`**, y las pruebas
  de integración lo reemplazan por el doble `ProjectsApiHarness.SeededStoryTime`. Esta rebanada pone la consulta real y quita el doble.
- `ProjectStoryDto.LoggedMinutes` ya viaja en el tablero y hoy vale siempre `0` (`ProjectBoardComposer`, literal `0`). Su `<param>` dice que
  se queda para esta rebanada.
- El reloj es `IClock` (`BuildingBlocks.Application`), y el «hoy» y la zona del tenant salen de `ITenantClock.GetAsync(tenantId, ct)`, que
  devuelve un `TenantCalendar` con `UtcNow`, `TimeZone`, `Today` (fecha local) y `ToLocal(instant)`. `TenantClock`
  (`src/Modules/Tenancy/Modules.Tenancy.Infrastructure/TenantClock.cs`) lee `Tenant.TimeZone` (IANA) de `ITenantDirectory`. Precedente de
  uso en un handler: `CreateLoanHandler` (`var calendar = await tenantClock.GetAsync(...); var now = calendar.UtcNow; ... calendar.Today`).
  **No se usa `TimeProvider`**: ningún módulo lo inyecta, y `IClock`/`ITenantClock` es el patrón del repo.

### Dominio (`Modules.Projects.Domain`)

**Dos entidades nuevas, fuera del agregado `Project`**, con su propia tabla y su propio repositorio. Las crean y las cambian métodos de
`Project` que llaman `EnsureNotPaused` en su primera línea, igual que las escrituras del tablero. Así la regla de pausa vive una sola vez y
«ninguna escritura de tiempo entra sin pasar por el guardián», como prometió la rebanada 6. Precedente: `ProjectStoryActivity` también la
crea el agregado y se guarda en otra tabla (`PullActivity`). La diferencia es que aquí el método devuelve la entidad y el handler la agrega
al repositorio, porque un registro se edita y se borra después y una fila de actividad no. **Registrar tiempo no toca el agregado:** no
cambia la `Version` del proyecto ni su `UpdatedAt`. Si lo hiciera, cada arranque del cronómetro invalidaría el `If-Match` del tablero que
tienen abierto los demás.

`ProjectsErrorCodes.cs` (modificar): `TimeEntryFutureDate = "projects.time_entry.future_date"`. `not_owner` y `not_found` no son códigos de
dominio: viven en Application, como los demás 403 y 404 (`ProjectsAuthorization`, `ProjectsNotFound`).

`ProjectStory.cs` (modificar): `public static string KeyOf(int number) => $"HU-{number}";` y `Key => KeyOf(Number)`. Así la clave del
cronómetro (`storyKey`), que se lee por proyección sin cargar la historia, sale de la misma regla.

**`TimeEntry.cs` (nuevo):**

```csharp
public enum TimeEntrySource { Timer, Manual }          // viaja por nombre
public enum TimeEntryField { Date, Minutes, Note }     // el orden es el del contrato

public sealed class TimeEntry
{
    public const int MaxManualMinutes = 1440;
    public const int NoteMaxLength = 500;

    public Guid Id { get; private set; }               // Guid.CreateVersion7()
    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid StoryId { get; private set; }
    public Guid MemberId { get; private set; }         // la membresía del autor (como ActorMemberId), no el usuario
    public DateOnly Date { get; private set; }         // fecha local del tenant
    public int Minutes { get; private set; }
    public string? Note { get; private set; }          // recortada; vacía → null
    public TimeEntrySource Source { get; private set; }
    public long Version { get; private set; }          // token de concurrencia; nace en 1
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    internal static TimeEntry Manual(ProjectStory story, Guid memberId, DateOnly date, int minutes, string? note, DateOnly today, DateTimeOffset now);
    internal static TimeEntry FromTimer(StoryTimer timer, DateOnly startedOn, int minutes, DateTimeOffset now);
    internal List<TimeEntryField> Edit(DateOnly date, int minutes, string? note, DateOnly today, DateTimeOffset now);
}
```

- `Manual` y `Edit`: con `date > today` lanzan `ProjectsDomainException(ProjectsErrorCodes.TimeEntryFutureDate, "The date is after today in
  the tenant time zone.", { ["Date"] = ["La fecha no puede ser posterior a hoy."] })`. El 422 sale con el código y con `errors.date`
  (`ApiExceptionHandler` baja la clave a camelCase). Con `minutes` fuera de 1..`MaxManualMinutes` o una nota recortada de más de
  `NoteMaxLength` caracteres lanzan `ArgumentOutOfRangeException`: es la red del dominio, y el 422 con campo lo da antes el validador
  (precedente: `Project.NormalizeName`).
- `Edit` devuelve los campos que cambiaron, en el orden del enum. Sin cambios devuelve la lista vacía y no toca nada. Con cambios sube
  `Version` una vez y pone `UpdatedAt = now`. `Source` no cambia al editar: un registro del cronómetro editado sigue siendo `Timer`.
- `FromTimer`: `Source = Timer`, `Note = null`, `Date = startedOn` (la fecha local del **inicio**: «fecha de inicio» del contrato) y
  `Minutes` el que llega (≥ 1, **sin tope**: ver desviaciones).

**`StoryTimer.cs` (nuevo).** El cronómetro. La fila sólo existe mientras corre: detenerlo la borra y crea el registro.

```csharp
public sealed class StoryTimer
{
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid StoryId { get; private set; }
    public Guid MemberId { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }

    internal static StoryTimer Start(ProjectStory story, Guid memberId, DateTimeOffset now);

    /// Detiene: devuelve el registro con los minutos redondeados hacia arriba, mínimo 1. Público porque detener se permite con el
    /// proyecto pausado y no necesita cargar el proyecto.
    public TimeEntry Stop(DateTimeOffset now, DateOnly startedOn);

    /// Minutos enteros hacia arriba, con aritmética de ticks (sin double): 0 s → 1, 30 s → 1, 60 s → 1, 61 s → 2; un `now` anterior a
    /// `StartedAt` (reloj de otro pod) → 1.
    public static int RoundedMinutes(DateTimeOffset startedAt, DateTimeOffset stoppedAt) =>
        Math.Max(1, (int)Math.Ceiling((decimal)Math.Max(0, (stoppedAt - startedAt).Ticks) / TimeSpan.TicksPerMinute));
}
```

**`Project.cs` (modificar).** Cuatro métodos nuevos. Ninguno llama `Touch`:

```csharp
public StoryTimer StartTimer(Guid storyId, Guid memberId, DateTimeOffset now);
public TimeEntry LogTime(Guid storyId, Guid memberId, DateOnly date, int minutes, string? note, DateOnly today, DateTimeOffset now);
public IReadOnlyList<TimeEntryField> EditTimeEntry(TimeEntry entry, DateOnly date, int minutes, string? note, DateOnly today, DateTimeOffset now);
public void RemoveTimeEntry(TimeEntry entry);
```

- La primera línea de los cuatro es `EnsureNotPaused()` (422 `projects.project.paused`, sin mapa de campos), antes del 422 `future_date`.
- `StartTimer` y `LogTime` usan `RequireStory(storyId)`: una historia que no es del agregado es `InvalidOperationException`, porque el
  handler ya respondió 404.
- `EditTimeEntry` y `RemoveTimeEntry` exigen `entry.ProjectId == Id` (si no, `InvalidOperationException`). `RemoveTimeEntry` no borra nada
  por sí mismo: el handler quita la entidad del repositorio después de que el guardián deja pasar.
- **Detener no pasa por `Project`** (`StoryTimer.Stop`): el contrato lo permite con el proyecto pausado.
- `<summary>` de `Project`: suma el cronómetro y el tiempo, que el agregado crea pero no guarda. `<summary>` de `EnsureNotPaused`: deja de
  decir «la rebanada 7 lo llama» y dice que lo llaman `StartTimer`, `LogTime`, `EditTimeEntry` y `RemoveTimeEntry`, y que detener no lo llama.

### Aplicación (`Modules.Projects.Application`)

**Puertos (`ProjectsPorts.cs`, modificar).** Todo método recibe `tenantId`:

```csharp
public interface ITimeEntryRepository
{
    /// Con seguimiento. null si no existe en esa historia del tenant (la búsqueda va por tenant, historia e id).
    Task<TimeEntry?> FindAsync(Guid tenantId, Guid storyId, Guid entryId, CancellationToken cancellationToken);
    /// Sin seguimiento, de la fecha más nueva a la más vieja, después CreatedAt descendente y después Id.
    Task<IReadOnlyList<TimeEntry>> ListByStoryAsync(Guid tenantId, Guid storyId, CancellationToken cancellationToken);
    /// Una sola consulta agrupada (GROUP BY story_id): los minutos de cada historia del proyecto. Una historia sin registros no aparece.
    Task<IReadOnlyDictionary<Guid, int>> SumMinutesByStoryAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);
    void Add(TimeEntry entry);
    void Remove(TimeEntry entry);
}

/// El cronómetro corriendo de una persona, con lo que la pantalla muestra, leído en una sola consulta (cronómetro, proyecto e historia).
public sealed record RunningTimerRow(Guid ProjectId, string ProjectName, Guid StoryId, int StoryNumber, string StoryTitle, DateTimeOffset StartedAt);

public interface IStoryTimerRepository
{
    /// Con seguimiento. null si la persona no tiene uno corriendo.
    Task<StoryTimer?> FindRunningAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);
    /// Sin seguimiento: la proyección de GET /projects/timer.
    Task<RunningTimerRow?> FindRunningRowAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);
    void Add(StoryTimer timer);
    void Remove(StoryTimer timer);
}
```

El `<summary>` de `IProjectStoryTimeProbe` cambia. Deja de decir «no existen» y dice que una historia tiene tiempo si tiene algún
registro **o** un cronómetro corriendo (ver desviaciones).

**DTOs (`ProjectTimeDtos.cs`, nuevo).** El motivo de cada uno va en su `<summary>` (BFF):

```csharp
/// Todo anulable: la ausencia de un campo es 422 validation.failed con su clave en errors, no un 400 del binding.
public sealed record TimeEntryWriteRequest(DateOnly? Date, int? Minutes, string? Note);

/// La colección que se edita vuelve entera y en orden: GET, POST, PUT y DELETE la devuelven, y la sección Tiempo repinta lista y total sin
/// un segundo viaje. TotalMinutes lo suma el servidor (la pantalla no suma).
public sealed record TimeEntryListDto(IReadOnlyList<TimeEntryDto> Items, int TotalMinutes);

/// MemberName viene resuelto (o «Sin nombre»), y Source viaja por nombre (Timer, Manual). CanEdit dice si quien lo pide puede editarlo o
/// borrarlo, para que la pantalla no replique la regla del autor ni la del estado.
public sealed record TimeEntryDto(Guid Id, Guid MemberId, string MemberName, DateOnly Date, int Minutes, string? Note, string Source, bool CanEdit);

/// GET /projects/timer y arrancar. StoryKey (HU-n) y los nombres vienen resueltos: el aviso global del cronómetro se dibuja sin abrir el
/// tablero.
public sealed record RunningTimerDto(Guid ProjectId, string ProjectName, Guid StoryId, string StoryKey, string StoryTitle, DateTimeOffset StartedAt);

/// Detener: el registro creado y los minutos que la historia suma ahora, para que la tarjeta del tablero repinte sus horas sin releer el
/// tablero.
public sealed record StoppedTimerDto(Guid ProjectId, Guid StoryId, Guid TimeEntryId, DateOnly Date, int Minutes, int StoryLoggedMinutes);

/// El cronómetro de quien lee el tablero, sólo si corre en una historia de ESTE proyecto: la tarjeta lo pinta corriendo. Uno de otro
/// proyecto lo da GET /projects/timer.
public sealed record MyRunningTimerDto(Guid StoryId, DateTimeOffset StartedAt);
```

**Tablero (`ProjectBoardDtos.cs`, `ProjectReads.cs`, modificar).**

- `ProjectBoardDto` suma `MyRunningTimerDto? MyRunningTimer` entre `PausedByName` y `AvailableOptionalPhases`. Viaja **siempre**, `null`
  cuando no hay (el serializador no omite `null`).
- `ProjectStoryDto.LoggedMinutes` pasa a ser real. Su `<param>` y el `<summary>` del tablero dejan de decir «vale 0».
- `ProjectBoardComposer(IExecutionContext executionContext, IProjectsMemberDirectory members, ITimeEntryRepository timeEntries,
  IStoryTimerRepository timers, ProjectsCaller caller)`. **Sin N+1:** son una consulta agrupada (`SumMinutesByStoryAsync(tenantId,
  project.Id)`), una membresía (`caller.FindAsync`, que ya se guarda por request) y, si hay membresía, una consulta del cronómetro
  (`timers.FindRunningAsync`). Todo eso se suma a la única llamada de hoy a `FindNamesAsync`. `LoggedMinutes =
  sums.GetValueOrDefault(story.Id)`. `MyRunningTimer` sólo si `timer.ProjectId == project.Id`. Como lo usan todos los handlers que
  devuelven el tablero (crear, borrar historia, épicas, fase, pausar…), todos devuelven las horas reales sin código extra.

**`allowedActions` (`ProjectStories.cs`, modificar).** `ProjectBoardAction` suma `LogTime` al final del enum. `AddWork` (lo comparten
`ProjectBoardActions.For` y `ForStoryAsync`) agrega `LogTime` después de `EditStory`, con `projects.work`. El estado sigue mandando: con
`Paused` el tablero sólo ofrece `Resume` y el detalle nada. Quedan así:

- tablero, los tres permisos: `["MoveStory", "EditStory", "LogTime", "CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase", "Pause"]`;
- `projects.read` + `projects.work`: `["MoveStory", "EditStory", "LogTime"]`;
- sólo `projects.manage` (sin `work`): sin cambio.

`LogTime` cubre arrancar el cronómetro y registrar a mano, porque las dos tienen el mismo permiso y la misma regla de estado.

**Autorización (`ProjectsAuthorization.cs`, `ProjectsNotFound.cs`, `ProjectsPolicies.cs`).** Calco de `SupportAuthorization` y
`SupportPolicies`:

- `ProjectsPolicies` (nuevo, fuera de `ProjectsPermissions` para que el descubrimiento de permisos no la cuente):
  `public const string TimeEntryWrite = "projects.time_entry.write";` acepta `projects.work` **o** `projects.manage`.
- `ProjectsAuthorization`: `EnsureAsync` pasa a delegar en un `private static EnsureAnyAsync(executionContext, tenantModules, tenantId,
  IReadOnlyList<string> permissions, ct)`, con la misma regla de hoy (tenant de la ruta y algún permiso → si no, 403 `authorization.denied`;
  después el módulo → 403 `tenancy.module_not_enabled`). Se suman `public static Task EnsureCanWriteTimeEntryAsync(…)` (la misma regla que la
  política: `Work` o `Manage`) y `public static RequestForbiddenException NotOwner() => new("projects.time_entry.not_owner", "Only the author
  or a projects manager can change this time entry.");`.
- `ProjectsNotFound.TimeEntry(Guid id) => new("projects.time_entry.not_found", …)`.
- `ProjectsAuditActions`: `TimerStarted = "projects.timer.started"`, `TimerStopped = "projects.timer.stopped"`, `TimeEntryCreated =
  "projects.time_entry.created"`, `TimeEntryUpdated = "projects.time_entry.updated"`, `TimeEntryDeleted = "projects.time_entry.deleted"`;
  recursos `Timer = "timer"` y `TimeEntry = "time_entry"`.

**Validador (`ProjectTimeEntries.cs`).** `TimeEntryWriteValidator : AbstractValidator<TimeEntryWriteRequest>`. Hay texto libre (`note`), así
que lleva validador aunque el dominio valide:

- `Date`: `NotNull().WithMessage("Elige la fecha.")`.
- `Minutes`: `Cascade(Stop).NotNull().WithMessage("Escribe los minutos.").InclusiveBetween(1, TimeEntry.MaxManualMinutes).WithMessage("Registra
  entre 1 y 1440 minutos.")`.
- `Note`: `Must(note => note!.Trim().Length <= TimeEntry.NoteMaxLength).When(note is not null).WithMessage("La nota admite hasta 500
  caracteres.")`.
- Las claves quedan `date`, `minutes` y `note`. La fecha futura **no** va en el validador, porque depende del «hoy» del tenant: la da el
  dominio con su código.

**Casos de uso del cronómetro (`ProjectTimers.cs`, nuevo).**

```csharp
public sealed record GetMyTimerQuery(Guid TenantId) : IQuery<RunningTimerDto?>;
public sealed record StartStoryTimerCommand(Guid TenantId, Guid ProjectId, Guid StoryId) : ICommand<RunningTimerDto>;
public sealed record StopMyTimerCommand(Guid TenantId) : ICommand<StoppedTimerDto?>;
```

- `GetMyTimerHandler(IExecutionContext, ITenantModules, ProjectsCaller, IStoryTimerRepository)`. Orden: `EnsureAsync(Work)` (403);
  `caller.FindAsync` (sin membresía → `null`); `timers.FindRunningRowAsync` (sin fila → `null`); arma el DTO con
  `ProjectStory.KeyOf(row.StoryNumber)`. El endpoint responde 204 con `null`.
- `StartStoryTimerHandler(IExecutionContext, ITenantModules, ITenantClock, IProjectRepository, IStoryTimerRepository, ITimeEntryRepository,
  IProjectsUnitOfWork, IProjectsAuditPublisher, ProjectsCaller)`. Orden:
  1. `EnsureAsync(Work)` (403).
  2. `caller.RequireAsync` (403 `authorization.denied` sin membresía activa, como mover y editar).
  3. `ProjectStoryLoader.LoadAsync` (404 `projects.project.not_found` o `projects.story.not_found`). Es la carga de lectura: no hay `If-Match`.
  4. `var calendar = await tenantClock.GetAsync(...)`.
  5. `var started = project.StartTimer(story.Id, memberId, calendar.UtcNow)`. Si el proyecto está pausado responde 422 `paused` **antes de
     tocar el cronómetro anterior**, que sigue corriendo.
  6. `var running = await timers.FindRunningAsync(tenantId, memberId)`. Si `running?.StoryId == story.Id`, devuelve el DTO de `running` sin
     guardar ni auditar (la misma historia: ver desviaciones).
  7. Si hay `running` en otra historia, `TimerStopping.Stop(running, calendar, …)`: lo detiene con `running.Stop(calendar.UtcNow, startedOn)`
     (`startedOn = DateOnly.FromDateTime(calendar.ToLocal(running.StartedAt).DateTime)`), `timers.Remove(running)`, `timeEntries.Add(entry)`,
     y audita `projects.timer.stopped` (recurso `timer`, id del cronómetro, campos `["timer"]`) y `projects.time_entry.created` (recurso
     `time_entry`, id del registro, campos `["date", "minutes", "source"]`). El cronómetro anterior puede ser de otro proyecto, incluso de uno
     pausado: detener siempre se permite.
  8. `timers.Add(started)` y audita `projects.timer.started` (recurso `timer`, campos `["storyId", "startedAt"]`).
  9. Un solo `SaveChangesAsync`: `DELETE` del anterior, `INSERT` del registro y `INSERT` del nuevo, en una transacción. EF ordena el `DELETE`
     antes del `INSERT` cuando comparten el valor de un índice único. Si la prueba de integración del paso 10 muestra que no lo hace, se
     guarda en dos `SaveChangesAsync` dentro de `unitOfWork.BeginTransactionAsync()` (precedente de la interfaz `IProjectsTransaction`).
  10. Devuelve `RunningTimerDto` con el proyecto y la historia ya cargados.
- `StopMyTimerHandler(IExecutionContext, ITenantModules, ITenantClock, IStoryTimerRepository, ITimeEntryRepository, IProjectsUnitOfWork,
  IProjectsAuditPublisher, ProjectsCaller)`. Orden: `EnsureAsync(Work)` (403); `caller.FindAsync` (sin membresía → `null`, 204);
  `FindRunningAsync` (sin cronómetro → `null`, 204); `TimerStopping.Stop`; guardar; `SumMinutesByStoryAsync(tenantId, entry.ProjectId)`
  para `StoryLoggedMinutes`. **No carga el proyecto ni pregunta por la pausa.**
- `TimerStopping` (`internal static`, calco de `ProjectPauseFlow`): el cuerpo que comparten arrancar y detener (detener, quitar, agregar el
  registro y las dos entradas de auditoría).

**Casos de uso del registro (`ProjectTimeEntries.cs`, nuevo).**

```csharp
public sealed record ListStoryTimeEntriesQuery(Guid TenantId, Guid ProjectId, Guid StoryId) : IQuery<TimeEntryListDto>;
public sealed record LogTimeEntryCommand(Guid TenantId, Guid ProjectId, Guid StoryId, TimeEntryWriteRequest Request) : ICommand<TimeEntryListDto>;
public sealed record UpdateTimeEntryCommand(Guid TenantId, Guid ProjectId, Guid StoryId, Guid EntryId, TimeEntryWriteRequest Request) : ICommand<TimeEntryListDto>;
public sealed record DeleteTimeEntryCommand(Guid TenantId, Guid ProjectId, Guid StoryId, Guid EntryId) : ICommand<TimeEntryListDto>;
```

- `TimeEntryListComposer(IExecutionContext, ITimeEntryRepository, IProjectsMemberDirectory, ProjectsCaller)`, con
  `ComposeAsync(Guid tenantId, Project project, Guid storyId, CancellationToken)`. Hace una consulta de lista y **una** llamada a
  `FindNamesAsync` con los autores. El nombre que falta es `ProjectBoardComposer.NoName`. `TotalMinutes` es la suma de la lista. `CanEdit =
  project.Status == Active && (HasPermission(Manage) || (HasPermission(Work) && entry.MemberId == callerMemberId))`.
- `ListStoryTimeEntriesHandler`: `EnsureAsync(Read)` (403), `ProjectStoryLoader.LoadAsync` (404) y el compositor.
- `LogTimeEntryHandler(…, ITenantClock, IValidator<TimeEntryWriteRequest>, ProjectsCaller, TimeEntryListComposer)`. Orden:
  `EnsureAsync(Work)` (403), validador (422 `validation.failed`), `caller.RequireAsync` (403), `LoadAsync` (404), `calendar`,
  `project.LogTime(story.Id, memberId, request.Date!.Value, request.Minutes!.Value, request.Note, calendar.Today, calendar.UtcNow)` (422
  `paused` y después 422 `future_date`), `timeEntries.Add`, auditoría `projects.time_entry.created` (campos `["date", "minutes"]` más
  `"note"` si quedó nota), guardar y la lista (201).
- `UpdateTimeEntryHandler`. Orden: `EnsureCanWriteTimeEntryAsync` (403), validador (422), `caller.FindAsync` (puede ser `null`: un gestor
  sin membresía edita el de otro), `LoadAsync` (404), `timeEntries.FindAsync(tenantId, story.Id, entryId)` (404
  `projects.time_entry.not_found`), **dueño**: `entry.MemberId != callerMemberId && !HasPermission(Manage)` → 403
  `projects.time_entry.not_owner`, después `project.EditTimeEntry(...)` (422 `paused` y después `future_date`). Sin cambios: ni auditoría
  ni guardado. Con cambios: auditoría `projects.time_entry.updated` con los nombres del contrato de los campos cambiados (`date`,
  `minutes`, `note`; traducción calco de `ProjectStoryEditFields`) y guardado. Devuelve la lista (200).
- `DeleteTimeEntryHandler`: igual que editar hasta el dueño, después `project.RemoveTimeEntry(entry)` (422 `paused`),
  `timeEntries.Remove(entry)`, auditoría `projects.time_entry.deleted` (campos `["timeEntry"]`, calco de `StoryDeleted`), guardado y la lista
  (200).

**El orden de los errores** de una escritura de tiempo: 403 permiso o tenant, 422 `validation.failed`, 403 sin membresía (arrancar,
registrar), 404 proyecto, 404 historia, 404 registro, 403 `not_owner`, 422 `paused`, 422 `future_date`. Ningún status se arma a mano: 403
`RequestForbiddenException`, 404 `ResourceNotFoundException`, 422 `ProjectsDomainException` o `ValidationException`. El mapeo es de
`src/Api/ApiExceptionHandler.cs`.

### Infraestructura (`Modules.Projects.Infrastructure`)

`ProjectsDbContext.cs` (modificar): `DbSet<TimeEntry> TimeEntries`, `DbSet<StoryTimer> StoryTimers` y dos métodos `ConfigureTimeEntry` y
`ConfigureStoryTimer`, con sus constantes de índice:

- `projects.project_time_entries`: `id` (pk, `ValueGeneratedNever`), `tenant_id`, `project_id`, `story_id`, `member_id`, `date` (`date`),
  `minutes` (`integer`), `note` (`HasMaxLength(500)`, anulable), `source` (`HasConversion<string>().HasMaxLength(16)`, sin CHECK, como
  `status` y `column`), `version` (`bigint`, `IsConcurrencyToken`), `created_at` y `updated_at`. CHECK `CK_project_time_entries_minutes`
  `minutes >= 1`: repite la red del dominio para que la base no dependa de quien escribe (precedente `CK_roles_hourly_rate`). Índices
  `IX_project_time_entries_tenant_story` (`tenant_id, story_id`: la lista y la sonda) y `IX_project_time_entries_tenant_project`
  (`tenant_id, project_id`: la suma del tablero). FK a `project_stories` con `OnDelete(NoAction)` y sin navegación (calco de
  `ConfigureStoryActivity`), con nombre `FK_project_time_entries_project_stories_story_id`.
- `projects.project_story_timers`: `id`, `tenant_id`, `project_id`, `story_id`, `member_id` y `started_at`. **Índice único**
  `IX_project_story_timers_tenant_member` (`tenant_id, member_id`; constante `ProjectsDbContext.StoryTimerMemberIndex`): un cronómetro por
  persona lo garantiza la base. Es **completo, no parcial**, porque la tabla sólo guarda cronómetros corriendo (ver alternativas). FK a
  `project_stories` `NoAction`, nombre `FK_project_story_timers_project_stories_story_id`.

`ProjectsUnitOfWork.cs` (modificar). Discrimina por nombre de índice o de FK, como las ramas de hoy:

- `IsUniqueViolationOf(exception, ProjectsDbContext.StoryTimerMemberIndex)` → `RequestConcurrencyException("concurrency.conflict", "Another
  timer of this person was started while this one was being saved.")`. Es la carrera de dos arranques a la vez de la misma persona.
- `IsForeignKeyViolationOf(exception, "FK_project_time_entries_project_stories_story_id")` y `…_project_story_timers_…` → 412
  `concurrency.conflict`. Es la carrera entre borrar la historia y registrar o arrancar en ella. Acepta `23503` o `23001`, igual que la rama
  de la actividad. **Va antes** de la rama genérica de FK de la actividad y después de `DbUpdateConcurrencyException`, que ya cubre detener
  dos veces y editar a la vez (`DELETE`/`UPDATE` que no afecta filas).

Repositorios (`ProjectsRepositories.cs`, modificar): `TimeEntryRepository` y `StoryTimerRepository`.
`SumMinutesByStoryAsync` hace `Where(tenant, project).GroupBy(StoryId).Select(g => new { g.Key, Sum = g.Sum(e => e.Minutes) })`.
`FindRunningRowAsync` es una proyección LINQ que une `StoryTimers` con `Projects` y `ProjectStories` dentro de `ProjectsDbContext`: es el
mismo módulo, no SQL entre módulos.

`ProjectStoryTimeProbe.cs` (modificar): recibe `ProjectsDbContext` y devuelve `TimeEntries.AnyAsync(tenant && story) ||
StoryTimers.AnyAsync(tenant && story)`. Su `<summary>` cambia.

`ProjectsUserReferenceProbe.cs` (modificar): suma `project_time_entries.member_id` y `project_story_timers.member_id`, y el `<summary>` pasa
de seis a ocho columnas («Una columna nueva con un id de membresía entra acá»).

`ProjectsTenantDataPurger.cs` (modificar): `Tables` suma `("projects", "project_time_entries")` y `("projects", "project_story_timers")`, y
`PurgeAsync` las borra **antes** de `project_stories` (FK a la historia). Sin esto falla `TenantDeletionCoverageTests`.

`ProjectsInfrastructureExtensions.cs` (modificar): `AddScoped<ITimeEntryRepository, TimeEntryRepository>()` y
`AddScoped<IStoryTimerRepository, StoryTimerRepository>()`.

**Migración `AddTimeTracking`**, generada con el factory de diseño: `dotnet ef migrations add AddTimeTracking --project
src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations`.

- `Up`: **sólo** `CreateTable` de las dos tablas, con sus índices, el CHECK y las FK. No lleva `Sql(...)`, `UPDATE`, `DELETE`, `DROP` ni
  `AlterColumn`. No toca ninguna tabla existente.
- `Down`: los dos `DropTable`. Está permitido porque sólo corre en un rollback manual.
- Después, `dotnet ef migrations has-pending-model-changes --project src/Modules/Projects/Modules.Projects.Infrastructure --context
  ProjectsDbContext` tiene que decir que no hay cambios.
- Expand/contract (`.claude/rules/build-y-despliegue.md`): es **aditiva**. Durante el rollout, un pod viejo no conoce las tablas: muestra
  `loggedMinutes` 0, no muestra `myRunningTimer` y su sonda de tiempo responde `false`. Si un pod viejo borra una historia que ya tiene un
  registro, la FK `NoAction` lo impide (`23503`), y el pod viejo responde 500 porque su unidad de trabajo no conoce esa FK. Es una ventana
  de minutos sin pérdida de datos. Se dice así en el handoff.

### API (`ProjectsEndpoints.cs`)

En el grupo `/api/v1/tenants/{tenantId:guid}/projects`. Los literales `timer` van antes de `{id:guid}`, y el orden documenta que no chocan:

| Ruta | Política | Endpoint | Produce |
| --- | --- | --- | --- |
| `GET /timer` | `ProjectsPermissions.Work` | `GetMyTimerAsync` → `Ok(dto)` o `NoContent()` (calco de `TaskEndpoints.NextAsync`) | 200 `RunningTimerDto`, 204; 403 |
| `POST /timer/stop` | `ProjectsPermissions.Work` | `StopMyTimerAsync` → `Ok(dto)` o `NoContent()` | 200 `StoppedTimerDto`, 204; 403 |
| `POST /{id:guid}/stories/{storyId:guid}/timer/start` | `ProjectsPermissions.Work` | `StartTimerAsync` → `Ok(dto)`, sin cuerpo | 200 `RunningTimerDto`; 403, 404, 412, 422 |
| `GET /{id:guid}/stories/{storyId:guid}/time-entries` | `ProjectsPermissions.Read` | `ListTimeEntriesAsync` | 200 `TimeEntryListDto`; 403, 404 |
| `POST /{id:guid}/stories/{storyId:guid}/time-entries` | `ProjectsPermissions.Work` | `LogTimeEntryAsync` → `Created(<la misma URL de la lista>, list)` | 201 `TimeEntryListDto`; 403, 404, 412, 422 |
| `PUT /{id:guid}/stories/{storyId:guid}/time-entries/{entryId:guid}` | `ProjectsPolicies.TimeEntryWrite` | `UpdateTimeEntryAsync` | 200 `TimeEntryListDto`; 403, 404, 412, 422 |
| `DELETE /{id:guid}/stories/{storyId:guid}/time-entries/{entryId:guid}` | `ProjectsPolicies.TimeEntryWrite` | `DeleteTimeEntryAsync` | 200 `TimeEntryListDto`; 403, 404, 412, 422 |

Ninguna pide `If-Match`.

### Bootstrapper

`ProjectsRegistration.cs` (modificar):

- `AddProjectsModule`: los siete handlers a mano, con ruta completa (un handler olvidado responde 500), más `TimeEntryListComposer`. El
  validador lo recoge `AddValidatorsFromAssemblyContaining`.
- `AddProjectsModulePolicies`: `.AddPolicy(ProjectsPolicies.TimeEntryWrite, policy => AddAnyPermissionRequirement(policy,
  ProjectsPermissions.Work, ProjectsPermissions.Manage))`, con su comentario «no es un permiso, no se asigna a roles» (calco de
  `SupportRegistration`).

No hay permiso nuevo, así que no cambia `AddProjectsModulePermissions` ni `PermissionPolicyCoverageTests`.

### Desviaciones del contrato

Se nombran en el comentario de cierre y van a la tarjeta [frontend] https://trello.com/c/ZMimDWrk.

1. **`allowedActions` suma `LogTime`** (`ProjectStories.cs`, `ProjectBoardActions.AddWork`), con `projects.work` y sólo con el proyecto
   activo, en el tablero y en el detalle de una historia. El frontend saca sus botones de `allowedActions` (precedentes: `Pause`, rebanada 6;
   `AddOptionalPhase`, rebanada 5). Sin esa acción, la pantalla tendría que replicar el permiso y la pausa para pintar el cronómetro de la
   tarjeta y el botón de registrar. Cambian ocho listas literales de pruebas existentes (§ 5); lo que afirman no cambia.
2. **Editar y borrar un registro también responden 422 `paused`** (`Project.EditTimeEntry`, `RemoveTimeEntry`). El contrato de esta tarjeta
   dice «arrancar o registrar», y el de la rebanada 6, que el owner aprobó el mismo día, dice «toda escritura de … cronómetro y tiempo sobre
   un proyecto pausado». Sólo detener queda libre.
3. **Cuerpos que el contrato no fija** (`ProjectsEndpoints.cs`):
   - arrancar responde 200 con `RunningTimerDto` («devuelve el cronómetro»);
   - detener con cronómetro responde 200 con `StoppedTimerDto` (el contrato sólo fija el 204);
   - `POST` de un registro responde 201, y `PUT` y `DELETE` responden 200, los tres con la lista entera `{items, totalMinutes}`. El nombre
     `items` no lo fija el contrato (precedente `ProjectListDto.Items`). `DELETE` no responde 204, porque la sección Tiempo repinta lista y
     total sin un segundo viaje.
4. **Arrancar en la historia que ya corre** devuelve el cronómetro actual (mismo `startedAt`), sin detenerlo, sin crear un registro y sin
   auditar (`StartStoryTimerHandler`). Si no fuera así, un doble clic dejaría un registro de 1 minuto.
5. **`projects.story.has_time` también con un cronómetro corriendo** en la historia (`ProjectStoryTimeProbe`). Si no, borrar la historia
   dejaría el cronómetro sin historia, y el tiempo en curso de esa persona se perdería en silencio.
6. **403 `authorization.denied` sin membresía activa** al arrancar y al registrar (`ProjectsCaller.RequireAsync`, como mover y editar): el
   registro se atribuye a una membresía. Leer y detener sin membresía responden 204 (no puede haber cronómetro).
7. **412 `concurrency.conflict` en las carreras** (`ProjectsUnitOfWork`): dos arranques a la vez de la misma persona (índice único), detener
   dos veces o editar a la vez (token), y borrar la historia mientras alguien registra o arranca en ella (FK). El contrato no lista 412 para el
   tiempo.
8. **Política compuesta `projects.time_entry.write`** (`work` o `manage`) en `PUT` y `DELETE` (`ProjectsPolicies`, `ProjectsRegistration`).
   Con una sola política de `work`, un gestor sin `work` no podría editar el registro de otra persona, que el contrato le permite. Tiene
   precedente (`SupportPolicies`, `PayrollPolicies`).
9. **`canEdit` es `false` con el proyecto pausado**, aunque sea del autor: editar respondería 422. El estado manda sobre el permiso, como en
   `allowedActions`.
10. **`myRunningTimer` sólo si el cronómetro de quien llama corre en una historia de ese proyecto.** El contrato da `{storyId, startedAt}`,
    que no tiene sentido sobre otro tablero. Uno de otro proyecto lo da `GET /projects/timer`.
11. **Un registro del cronómetro puede pasar de 1440 minutos.** El tope 1–1440 es de la entrada a mano (`POST` y `PUT`). Al detener se guardan
    los minutos reales: el aviso del cronómetro largo es de la rebanada 8, y recortar inventaría un dato. Editar ese registro después exige
    dejarlo en ≤ 1440. Corregido por la tarjeta 589 (`docs/superpowers/specs/2026-12-20-registro-cronometro-editar-nota-589-design.md`): unos
    minutos sin cambios no se vuelven a validar contra el tope.
12. **La clase es `StoryTimer` y no `Timer`.** Con `ImplicitUsings` (`System.Threading` global), `Timer` choca con `System.Threading.Timer` en
    cada archivo de Application, Infrastructure y pruebas que importe `Modules.Projects.Domain` (CS0104). El término sigue siendo
    «Cronómetro». `cerrar-rama` decide si el glosario muestra `StoryTimer`.
13. **Sin `If-Match` en las rutas de tiempo, y registrar no sube la `version` del proyecto.** El contrato no lo pide, y el tiempo no es parte
    del tablero que protege la versión. La carrera la cierran el índice, el token del registro y las FK (punto 7). Queda una ventana
    conocida: un registro que entra en el mismo instante en que otro pausa el proyecto.
14. **La lista va de la fecha más nueva a la más vieja** (después, por creación descendente). El contrato no fija el orden.
15. **`tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` suma tres líneas** (`TimeEntryWriteValidator | . | date`,
    `minutes` y `note`). Es un archivo de `tests/ArchitectureTests/` modificado: `test-feature.ps1` puede avisar «Requiere autorización del
    owner», y se registra aquí.

### Revisión de migraciones

Hay una migración nueva, `AddTimeTracking`. Su `Up` sólo crea `projects.project_time_entries` y `projects.project_story_timers`, con sus
índices, su CHECK y sus FK. No hay `DELETE`, `TRUNCATE`, `DROP`, `UPDATE`, `AlterColumn` ni conversión de columna. No toca ninguna tabla
existente. La sesión que cierra la revisa contra el archivo generado y le informa el resultado al owner antes del merge (regla dura de
`CLAUDE.md`).

### Decisiones abiertas

Ninguna bloquea. Las decisiones tomadas que el owner puede querer revisar en «Code Review» son las desviaciones 2, 4, 5 y 11.

### Alternativas descartadas

- **Camino corto: `if (project.Status == Paused) throw …` en cada handler de tiempo.** Sería la regla copiada en la capa equivocada. La
  regla vive en `Project.EnsureNotPaused`, que llaman los métodos del agregado.
- **Meter los registros y el cronómetro dentro del agregado `Project`** (colecciones cargadas en `FindAsync`). Cada lectura del tablero
  cargaría todo el historial de horas, y cada registro subiría la versión del proyecto e invalidaría el `If-Match` de los demás.
- **Guardar los cronómetros detenidos, con `stopped_at`, y un índice único parcial `WHERE stopped_at IS NULL`.** Sería una segunda copia del
  tiempo que ya guarda el registro. Si sólo existe la fila del que corre, el índice único completo basta y la regla queda en la base.
- **Validar «un cronómetro por persona» sólo en Application** (consulta previa). Dos arranques a la vez pasarían los dos. El índice único es
  la red, y su error se traduce en Infrastructure por nombre.
- **`TimeProvider` en vez de `IClock`/`ITenantClock`.** No tiene precedente en el repo, y la fecha local necesita la zona del tenant, que da
  `ITenantClock`.
- **La fecha futura en el validador.** Necesitaría el «hoy» del tenant (async, I/O) dentro de FluentValidation. El dominio la recibe como
  `today` y da su código `future_date` con el campo.
- **Una política de `projects.read` en `PUT`/`DELETE` y toda la decisión en el handler.** Debilita la primera capa del aislamiento. La
  política compuesta tiene precedente.
- **`loggedMinutes` con una consulta por historia, o sumando en memoria la lista de registros de cada historia.** Sería N+1. Se usa una sola
  consulta agrupada por proyecto.
- **Cerrar el cronómetro de una historia borrada en cascada (`OnDelete(Cascade)`).** Perdería el tiempo en curso sin aviso. Se bloquea con
  `has_time`.
- **Dos acciones (`StartTimer` y `LogTime`) en `allowedActions`.** Tienen la misma regla, y dos nombres obligarían a la pantalla a
  mantenerlas iguales.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| `TimeEntry`, `StoryTimer` (entidades fuera del agregado, creadas por él) | `src/Modules/Projects/Modules.Projects.Domain/ProjectStoryActivity.cs` |
| `Project.StartTimer`, `LogTime`, `EditTimeEntry`, `RemoveTimeEntry` | `src/Modules/Projects/Modules.Projects.Domain/Project.cs` (`EditStory`: `EnsureNotPaused` primero, campos cambiados; `RemoveStory`) |
| `TimeEntry.Edit` con la lista de campos y `Version` | `src/Modules/Projects/Modules.Projects.Domain/ProjectStory.cs` (`Edit`) y `Project.Touch` |
| `TimeEntryFutureDate` con mapa de campos | `src/Modules/Projects/Modules.Projects.Domain/Project.cs` (`StoryEpicNotFound` con `["EpicId"]`) |
| Puertos de repositorio | `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs` (`IProjectRepository`) |
| DTOs con el motivo BFF | `src/Modules/Projects/Modules.Projects.Application/ProjectBoardDtos.cs` |
| `TimeEntryWriteValidator` | `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (`UpdateProjectStoryValidator`) |
| Handlers de escritura con auditoría y `ProjectsCaller` | `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (`MoveProjectStoryHandler`) |
| `TimerStopping` (cuerpo compartido) | `src/Modules/Projects/Modules.Projects.Application/ProjectPause.cs` (`ProjectPauseFlow`) |
| Uso de `ITenantClock` en un handler | `src/Modules/Loans/Modules.Loans.Application/CreateLoan.cs` |
| `TimeEntryListComposer` | `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (`ProjectStoryDetailComposer`, una llamada a `FindNamesAsync`) |
| Traducción de campos al contrato | `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (`ProjectStoryEditFields`) |
| `ProjectsPolicies`, `EnsureCanWriteTimeEntryAsync` | `src/Modules/Support/Modules.Support.Application/SupportPolicies.cs`, `SupportAuthorization.cs` |
| Política compuesta | `src/Bootstrapper/Registration/SupportRegistration.cs` (`AddAnyPermissionRequirement`) |
| Tablas, índice único, FK `NoAction`, CHECK | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` (`ConfigureStoryActivity`, `ConfigureRole`, `ConfigureServiceType`) |
| Mapeo por nombre de índice o FK | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs` |
| Repositorios | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsRepositories.cs` (`ProjectRepository.ListAsync` con subconsultas) |
| Migración que sólo crea | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/Migrations/20261219104259_AddStoryDetail.cs` |
| Endpoints, 204 con `null` | `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs`, `src/Modules/Wms/Modules.Wms.Api/TaskEndpoints.cs` (`NextAsync`) |
| Registro de handlers | `src/Bootstrapper/Registration/ProjectsRegistration.cs` |
| Pruebas de dominio | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTests.cs` |
| Pruebas de handlers con dobles | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectPauseHandlerTests.cs`, `ProjectsTestDoubles.cs` |
| Reloj del tenant fijo en unitarias | `tests/Modules/ServiceContracts/Modules.ServiceContracts.UnitTests/FixedTenantClock.cs` |
| Reloj del tenant movible en integración | `tests/Modules/Loans/Modules.Loans.IntegrationTests/LoansApiHarness.cs` (`MutableTenantClock`) y `LoanApiTests.cs` (`RemoveAll<ITenantClock>`) |
| Pruebas de validador | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectStoryValidatorTests.cs` |
| Prueba de migración | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` |
| Integración con tablero abierto y evidencia | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPauseApiTests.cs`, `ProjectStoryAddDeleteApiTests.cs` (`OpenedBoard`) |
| Sonda y purgador | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsUserReferenceProbeTests.cs`, `ProjectsTenantDataPurgerTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «IMPORTANTE: el `Up` de una migración nunca borra datos»: `AddTimeTracking` sólo crea dos tablas (§ 2, «Revisión de
  migraciones»). La sesión que cierra revisa el `Up` y le informa al owner antes del merge.
- `CLAUDE.md`, «Aislamiento de tenant, doble capa»: cada ruta lleva su política, y cada handler revalida el tenant y el permiso
  (`ProjectsAuthorization`). Otra empresa en la ruta es **403, nunca 404**. Cada método de repositorio recibe `tenantId`, y el registro se
  busca por tenant **e** historia.
- `CLAUDE.md`, «Un permiso nuevo necesita dos mitades»: no hay permiso nuevo. La política compuesta no es un permiso, pero también se
  registra a mano en `AddProjectsModulePolicies`. Sin ella, `RequireAuthorization` responde 500.
- `CLAUDE.md`, «Un caso de uso con texto libre lleva validador de FluentValidation aunque el dominio ya valide»: `TimeEntryWriteValidator`
  (claves `date`, `minutes`, `note` en `errors`). La fecha futura es un `ProjectsDomainException` con campo, que sale con `errors.date`
  (`IHasFieldErrors`).
- `CLAUDE.md`, «Ningún status HTTP se arma a mano en un handler»: el mapeo es de `src/Api/ApiExceptionHandler.cs`.
- `CLAUDE.md`, «Traducir errores de base va en Infrastructure», «discriminar por nombre de índice» y «una FK `OnDelete(Restrict)` responde
  `23001`»: el índice del cronómetro y las dos FK se traducen en `ProjectsUnitOfWork` por nombre, aceptando `23503` o `23001`.
- `CLAUDE.md`, «Las APIs se construyen como backend for frontend»: nombres resueltos, `totalMinutes` y `storyLoggedMinutes` calculados en el
  servidor, `canEdit` y `LogTime` para que la pantalla no replique reglas, la colección que se edita vuelve entera y en orden, los enums por
  nombre, y el motivo de cada decisión en el `<summary>` del DTO.
- `CLAUDE.md`, «Auditoría y outbox en la misma transacción»: `IProjectsAuditPublisher` en el mismo `SaveChanges`, no `IAuditRecorder`. Las
  pruebas afirman la fila de auditoría, no sólo el status.
- `CLAUDE.md`, «Convenciones del backend» y `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: no hay referencia nueva, y
  `ITenantClock` es de `Modules.Tenancy.Application`, que ya está permitido.
- `CLAUDE.md`, «No inventar» y «La autoridad es el código»: todo lo que el contrato no fija está en «Desviaciones». Los `<summary>` de
  `Project`, `EnsureNotPaused`, `IProjectStoryTimeProbe`, `ProjectStoryTimeProbe`, `ProjectsUserReferenceProbe`, `ProjectBoardDto`,
  `ProjectStoryDto` y `ProjectBoardActions` se corrigen para decir lo que hace el código.
- `CLAUDE.md`, «TDD obligatorio»: cada paso trae su prueba primero (§ 6).
- `CLAUDE.md`, «`docs/estado.md` se actualiza en `develop`, al mergear»: la rama no toca `docs/estado.md` ni `docs/glosario.md`.
- `CLAUDE.md`, «Cómo se escriben los mensajes»: los mensajes del validador y del dominio que ve la persona van en español tuteando («Elige la
  fecha.», «La fecha no puede ser posterior a hoy.»). Los códigos (`projects.time_entry.future_date`) y los enums (`Timer`, `Manual`) no se
  traducen.
- `CLAUDE.md`, «Edita los `.cs` con la herramienta de edición»: sin `Set-Content`, y sin mojibake en las tildes de los mensajes.
- `.claude/rules/build-y-despliegue.md`, «Toda migración es expand/contract» y «Las migraciones se generan con el factory de diseño»: la
  migración es aditiva y se genera con `dotnet ef migrations add … --context ProjectsDbContext`.
- `.claude/rules/pruebas-y-entorno-local.md`, «La lógica nueva se prueba con pruebas unitarias»: el redondeo, la fecha, la pausa, el dueño,
  el orden de errores y `canEdit` van en `*.UnitTests`. A integración sólo va lo que toca HTTP, la base, la sonda y el purgador.
- `.claude/rules/pruebas-y-entorno-local.md`, «El stub de desarrollo concede sólo los permisos de tenancy»: cada cliente pide `projects.*`
  por `X-Permissions` (helpers del harness).
- `.claude/rules/pruebas-y-entorno-local.md`, «Endurecer una regla de dominio rompe las pruebas de integración»: sumar `LogTime` cambia listas
  literales. Se barren las de § 5.
- `.claude/rules/tenancy-y-servicios.md`, «Eliminar una empresa»: las dos tablas con `tenant_id` entran a `ProjectsTenantDataPurger`.
- `ProjectsUserReferenceProbe` (`<summary>`): «Una columna nueva con un id de membresía entra acá».
- `.claude/rules/sql-entre-modulos.md`: no aplica más allá de confirmarlo. Ninguna tabla nueva la lee otro módulo, ni hay SQL crudo entre
  módulos.

## 5. Archivos

Dominio (`src/Modules/Projects/Modules.Projects.Domain/`):

- `ProjectsErrorCodes.cs` (modificar): `TimeEntryFutureDate`.
- `ProjectStory.cs` (modificar): `KeyOf(int number)`, y `Key` lo usa.
- `TimeEntry.cs` (nuevo): `TimeEntry`, `TimeEntrySource`, `TimeEntryField`; `Manual`, `FromTimer` y `Edit`.
- `StoryTimer.cs` (nuevo): `StoryTimer`; `Start`, `Stop` y `RoundedMinutes`.
- `Project.cs` (modificar): `StartTimer`, `LogTime`, `EditTimeEntry`, `RemoveTimeEntry` y los `<summary>` de `Project` y `EnsureNotPaused`.

Aplicación (`src/Modules/Projects/Modules.Projects.Application/`):

- `ProjectsPorts.cs` (modificar): `ITimeEntryRepository`, `IStoryTimerRepository`, `RunningTimerRow`, `<summary>` de `IProjectStoryTimeProbe`.
- `ProjectTimeDtos.cs` (nuevo): los seis DTOs de § 2.
- `ProjectTimers.cs` (nuevo): consulta y comandos del cronómetro, sus tres handlers y `TimerStopping`.
- `ProjectTimeEntries.cs` (nuevo): consulta y comandos del registro, sus cuatro handlers, `TimeEntryWriteValidator`, `TimeEntryListComposer`
  y la traducción de `TimeEntryField`.
- `ProjectsPolicies.cs` (nuevo): `TimeEntryWrite`.
- `ProjectsAuthorization.cs` (modificar): `EnsureAnyAsync` privado, `EnsureCanWriteTimeEntryAsync` y `NotOwner`.
- `ProjectsNotFound.cs` (modificar): `TimeEntry(Guid id)`.
- `ProjectsAuditActions.cs` (modificar): las cinco acciones y los dos recursos.
- `ProjectBoardDtos.cs` (modificar): `ProjectBoardDto.MyRunningTimer`, y los `<summary>` y `<param>` de `LoggedMinutes` y `AllowedActions`.
- `ProjectReads.cs` (modificar): `ProjectBoardComposer` con las horas reales y `MyRunningTimer`.
- `ProjectStories.cs` (modificar): `ProjectBoardAction.LogTime`, `AddWork` y el `<summary>` de `ProjectBoardActions`.
- `ProjectStoryDtos.cs` (modificar): el `<summary>` de `ProjectStoryDetailDto` sobre `LogTime`.

Infraestructura (`src/Modules/Projects/Modules.Projects.Infrastructure/`):

- `Persistence/ProjectsDbContext.cs` (modificar): los dos `DbSet`, `ConfigureTimeEntry`, `ConfigureStoryTimer` y `StoryTimerMemberIndex`.
- `Persistence/Migrations/<marca>_AddTimeTracking.cs` y `.Designer.cs` (nuevos, generados): en el `Up`, dos `CreateTable` con índices, CHECK y
  FK; en el `Down`, dos `DropTable`.
- `Persistence/Migrations/ProjectsDbContextModelSnapshot.cs` (modificar, generado).
- `Persistence/ProjectsRepositories.cs` (modificar): `TimeEntryRepository` y `StoryTimerRepository`.
- `Persistence/ProjectsUnitOfWork.cs` (modificar): las ramas del índice del cronómetro y de las dos FK.
- `Persistence/ProjectStoryTimeProbe.cs` (modificar): la consulta real (registros o cronómetro).
- `Persistence/ProjectsUserReferenceProbe.cs` (modificar): las dos columnas `member_id` y el `<summary>` con ocho columnas.
- `Persistence/ProjectsTenantDataPurger.cs` (modificar): las dos tablas, borradas antes que las historias.
- `ProjectsInfrastructureExtensions.cs` (modificar): los dos repositorios.

API: `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (modificar): las siete rutas.

Bootstrapper: `src/Bootstrapper/Registration/ProjectsRegistration.cs` (modificar): los siete handlers, `TimeEntryListComposer` y la política
compuesta.

Pruebas unitarias (`tests/Modules/Projects/Modules.Projects.UnitTests/`):

- `TimeEntryTests.cs` (nuevo): registrar, la fecha futura, editar y borrar, y el guardián de la pausa.
- `StoryTimerTests.cs` (nuevo): arrancar, la pausa, el redondeo, la fecha de inicio y que detener está libre.
- `TimeEntryWriteValidatorTests.cs` (nuevo): claves y límites.
- `ProjectTimerHandlerTests.cs` (nuevo): consultar, arrancar y detener: orden de errores, cambio de historia, la misma historia, auditoría.
- `ProjectTimeEntriesHandlerTests.cs` (nuevo): listar, registrar, editar y borrar: dueño, pausa, fecha, auditoría y `canEdit`.
- `ProjectsTestDoubles.cs` (modificar): `FakeTimeEntryRepository`, `FakeStoryTimerRepository`, `FakeTenantClock(DateTimeOffset utcNow,
  string timeZone = "America/Bogota")`.
- `ProjectReadsHandlerTests.cs` (modificar): el constructor del compositor, `loggedMinutes`, `myRunningTimer` y la lista literal de la línea
  132, que suma `"LogTime"`.
- `ProjectStoryDetailComposerTests.cs` (modificar): la lista de la línea 95, que suma `"LogTime"`.
- `ProjectPauseHandlerTests.cs`, `AddProjectOptionalPhaseHandlerTests.cs`, `CreateBlankProjectHandlerTests.cs`,
  `ProjectFromQuotationHandlerTests.cs` y `ProjectBoardWritesHandlerTests.cs` (modificar): sólo el constructor de `ProjectBoardComposer`
  (dobles vacíos). Lo que afirman no cambia.

Pruebas de integración (`tests/Modules/Projects/Modules.Projects.IntegrationTests/`):

- `ProjectsMigrationTests.cs` (modificar): `TheTimeTrackingUpOnlyCreatesTheTwoTimeTables`.
- `ProjectTimePersistenceTests.cs` (nuevo): suma agrupada, proyección del cronómetro, sonda real y traducción del índice y de la FK a 412.
- `ProjectsUserReferenceProbeTests.cs` (modificar): el autor de un registro y el dueño de un cronómetro retienen al usuario.
- `ProjectsTenantDataPurgerTests.cs` (modificar): siembra un registro y un cronómetro, y la lista literal de tablas suma las dos.
- `ProjectTimerApiTests.cs` (nuevo): las tres rutas del cronómetro, el tablero, la pausa y la evidencia.
- `ProjectTimeEntriesApiTests.cs` (nuevo): las cuatro rutas del registro, el dueño, la fecha, la pausa y la evidencia.
- `ProjectsApiHarness.cs` (modificar): se quita `SeededStoryTime` y se suman `MutableTenantClock` (calco de Loans, con `Replace()`) y
  `LogTimeAsync(HttpClient, OpenedBoard, string key, object body, string? evidenceFile = null)`.
- `ProjectStoryAddDeleteApiTests.cs` (modificar): `DeletingAStoryWithTimeIs422` y `TheDetailOffersDeleteOnlyForAnAddedStoryWithoutTime`
  guardan un registro real por `POST …/time-entries` en vez de `SeededStoryTime`. La lista de la línea 450 suma `"LogTime"`.
- Listas literales de `allowedActions` con `projects.work`, que suman `"LogTime"` después de `"EditStory"`: `ProjectsReadApiTests.cs`
  (líneas 192 y 226), `ProjectsBlankApiTests.cs` (293; la igualdad de la 294 no cambia), `ProjectOptionalPhasesApiTests.cs` (54) y
  `ProjectStoryApiTests.cs` (199).

Arquitectura: `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (modificar): las tres líneas de
`TimeEntryWriteValidator`.

Documentación: `README.md` (modificar):

- sección nueva «Proyectos (cronómetro y registro de tiempo)», después de «Proyectos (pausar y reanudar)»;
- en «Proyectos (pausar y reanudar)», el último párrafo («Cronómetro y tiempo (rebanada 7). Aún no existen…») se reescribe con lo que hace
  ahora;
- en la tabla de «Proyectos (crear el proyecto desde la cotización aprobada)», `loggedMinutes` 0 se corrige.

## 6. Pasos

Son tres bloques, con un implementador por bloque y un commit por paso (conventional commits en inglés, con la línea `Session:` que pasa
quien lanza). RED antes que GREEN, con evidencia literal de los dos. Un RED que falla por compilación se evidencia con la salida del build.
Las pruebas de integración se corren filtradas por clase, una a la vez:
`dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter "FullyQualifiedName~<Clase>"` (en Windows, más
`-e DOCKER_HOST=npipe://./pipe/kiri`). El implementador **no** corre el gate.

**Datos de seed** (inventados y fijos, los de `ProjectsQuotationSeed`; ninguno es real):

- miembros «Lina Líder» (`Members.Lead`), «Walter Trabajador» (`Members.Worker`), «Ada Asesora» (`Members.Advisor`);
- el proyecto «Portal de pacientes» (`OpenedBoard.OpenAsync`), con historias `HU-1` «Talleres con el cliente» … `HU-4` y `version` 1;
- clientes: Walter con `CreateWorkerClient` (read + work); Lina gestora con `CreateManagerMemberClient` (read + manage); Ada trabajadora con
  `CreateWorkerClient(factory, Members.Advisor)` (read + work, no es la autora); el lector con `CreateReader`;
- el reloj del tenant es `MutableTenantClock` con la zona `America/Bogota` (UTC−5, sin horario de verano).

**Instantes fijos de las pruebas:**

- unitarias: `Now = 2026-12-20T15:00:00Z` (10:00 en Bogotá, hoy local `2026-12-20`);
- integración: `T0 = 2026-12-20T04:30:00Z`, que en Bogotá es el `2026-12-19` a las 23:30, mientras que en UTC ya es el 20. Así se prueba que
  la fecha es la local.

Archivos de evidencia esperados en `TestResults/evidencia/`. Los deja `ProjectsApiHarness.SendAsync(…, evidenceFile:)`, que llama
`ApiEvidence.WriteAsync`. Sólo llevan datos de seed:

| Archivo | Prueba que lo deja |
| --- | --- |
| `projects_timer_start.json` | `ProjectTimerApiTests.StartingATimerReturnsItAndGetTimerShowsIt` |
| `projects_timer_get.json` | `ProjectTimerApiTests.StartingATimerReturnsItAndGetTimerShowsIt` |
| `projects_timer_get_none.json` | `ProjectTimerApiTests.WithoutATimerGetAndStopAre204` |
| `projects_timer_stop_none.json` | `ProjectTimerApiTests.WithoutATimerGetAndStopAre204` |
| `projects_timer_start_switch.json` | `ProjectTimerApiTests.StartingOnAnotherStoryStopsThePreviousAndLogsIt` |
| `projects_timer_stop.json` | `ProjectTimerApiTests.StoppingCreatesAnEntryAndAddsToLoggedMinutes` |
| `projects_board_logged_minutes.json` | `ProjectTimerApiTests.StoppingCreatesAnEntryAndAddsToLoggedMinutes` |
| `projects_board_my_running_timer.json` | `ProjectTimerApiTests.StartingOnAnotherStoryStopsThePreviousAndLogsIt` |
| `projects_timer_start_paused.json` | `ProjectTimerApiTests.OnAPausedProjectStartingIs422PausedAndStoppingWorks` |
| `projects_timer_stop_paused.json` | `ProjectTimerApiTests.OnAPausedProjectStartingIs422PausedAndStoppingWorks` |
| `projects_time_entry_create.json` | `ProjectTimeEntriesApiTests.LoggingTimeByHandReturnsTheListWithTotal` |
| `projects_time_entries_list.json` | `ProjectTimeEntriesApiTests.TheListResolvesNamesAndCanEditPerCaller` |
| `projects_time_entry_future_date.json` | `ProjectTimeEntriesApiTests.AFutureDateInTheTenantZoneIs422FutureDate` |
| `projects_time_entry_invalid.json` | `ProjectTimeEntriesApiTests.InvalidMinutesOrNoteAre422WithTheirField` |
| `projects_time_entry_update.json` | `ProjectTimeEntriesApiTests.TheAuthorOrAManagerEditsAndDeletes` |
| `projects_time_entry_delete.json` | `ProjectTimeEntriesApiTests.TheAuthorOrAManagerEditsAndDeletes` |
| `projects_time_entry_not_owner.json` | `ProjectTimeEntriesApiTests.EditingSomeoneElsesEntryWithoutManageIs403NotOwner` |
| `projects_time_entry_not_found.json` | `ProjectTimeEntriesApiTests.AnEntryOfAnotherStoryOrUnknownIs404` |
| `projects_time_entry_create_paused.json` | `ProjectTimeEntriesApiTests.OnAPausedProjectEveryTimeEntryWriteIs422Paused` |
| `projects_story_delete_has_time.json` | `ProjectStoryAddDeleteApiTests.DeletingAStoryWithTimeIs422` (reescrita con un registro real) |

### Bloque 1 — dominio y persistencia

**Paso 1 — el registro a mano en el dominio (CA-3, CA-4).** Pruebas primero, unitarias, en `TimeEntryTests`. El proyecto se arma con
`Project.CreateFromQuotation` desde un alcance de dos ítems, como `ProjectTests`. `today = 2026-12-20`; `Walter` es un `Guid` fijo.

- `LoggingTimeCreatesAManualEntryWithoutTouchingTheProject`: `project.LogTime(hu1, Walter, 2026-12-19, 90, "  Taller con el cliente  ",
  today, Now)` → `Source == Manual`, `Minutes == 90`, `Note == "Taller con el cliente"`, `Date == 2026-12-19`, `MemberId == Walter`,
  `ProjectId`/`StoryId` correctos, `Version == 1`; `project.Version` sigue en 1 y `PullActivity()` sale vacía.
- `ABlankNoteIsStoredAsNull`: nota `"   "` → `Note == null`.
- `TodayIsAllowedAndTomorrowIs422FutureDate`: `date = today` → pasa. `date = 2026-12-21` → `ProjectsDomainException` con `Code ==
  "projects.time_entry.future_date"` y `FieldErrors` con la clave `"Date"`.
- `EditingReturnsTheChangedFieldsInContractOrderAndBumpsTheVersion`: editar minutos y nota → `[Minutes, Note]`, `Version == 2`,
  `UpdatedAt == Now.AddHours(1)`. Editar con los mismos valores → `[]` y `Version` sigue en 2. Editar con una fecha futura →
  `future_date`, sin cambios.
- `EveryTimeWriteOnAPausedProjectIs422PausedBeforeTheDateRule`: registrar una entrada, después `project.Pause(null, Now)`. Luego `LogTime`
  con fecha futura, `EditTimeEntry` y `RemoveTimeEntry` → cada uno `Code == "projects.project.paused"`, y la entrada queda igual.
- `AnEntryOfAnotherProjectIsRejected`: `EditTimeEntry` con una entrada de otro proyecto → `InvalidOperationException`.

RED: no compila (`LogTime`, `TimeEntry`). Cambio: `ProjectsErrorCodes.TimeEntryFutureDate`, `TimeEntry.cs`, los métodos de `Project` y
`ProjectStory.KeyOf`.

**Paso 2 — el cronómetro en el dominio (CA-1, CA-2, CA-4).** Pruebas primero, en `StoryTimerTests`:

- `StartingATimerDoesNotTouchTheProject`: `project.StartTimer(hu1, Walter, Now)` → `StoryId == hu1`, `ProjectId == project.Id`,
  `MemberId == Walter`, `StartedAt == Now`, y `project.Version` en 1.
- `StartingOnAPausedProjectIs422Paused`: `Pause` y después `StartTimer` → `projects.project.paused`.
- `MinutesRoundUpWithAMinimumOfOne` (Theory, literales escritos a mano): `0 s → 1`, `30 s → 1`, `60 s → 1`, `61 s → 2`, `25 min 10 s → 26`,
  `−5 s → 1`, sobre `StoryTimer.RoundedMinutes`.
- `StoppingCreatesATimerEntryOnTheStartDate`: arrancar en `Now`, después `timer.Stop(Now.AddMinutes(40), startedOn: 2026-12-19)` →
  `Source == Timer`, `Minutes == 40`, `Date == 2026-12-19`, `Note == null`, `MemberId`/`StoryId`/`ProjectId` los del cronómetro.
- `StoppingWorksOnAPausedProject`: arrancar, `project.Pause`, y `timer.Stop(...)` no lanza.
- `ATimerEntryCanPass1440Minutes`: detener a las 30 h → `Minutes == 1800`.

RED: no compila. Cambio: `StoryTimer.cs`, `TimeEntry.FromTimer` y `Project.StartTimer`.

**Paso 3 — tablas y migración.** Prueba primero, en `ProjectsMigrationTests`:

- `TheTimeTrackingUpOnlyCreatesTheTwoTimeTables`: las operaciones de `new AddTimeTracking().UpOperations` sólo son `CreateTableOperation`,
  `CreateIndexOperation`, `AddForeignKeyOperation` o `AddCheckConstraintOperation`. Sus tablas son exactamente `project_time_entries` y
  `project_story_timers`. Ninguna es `DropTableOperation`, `DropColumnOperation`, `AlterColumnOperation` ni `SqlOperation`.

RED: no compila (`AddTimeTracking` no existe). Cambio: `ConfigureTimeEntry`, `ConfigureStoryTimer` y los `DbSet`. Después, `dotnet ef
migrations add AddTimeTracking …` (§ 2), revisar a mano el `Up`, y `has-pending-model-changes` sin cambios. Las otras pruebas de
`ProjectsMigrationTests` siguen verdes.

**Paso 4 — repositorios, sonda real y traducción de errores (CA-2, CA-5).** Pruebas primero, de integración, en
`ProjectTimePersistenceTests`. El proyecto se arma con `ProjectPersistenceTests.NewProject`/`SaveAsync`. Las entidades se crean con los
métodos del agregado y se guardan por los repositorios y `IProjectsUnitOfWork`, cada escritura en su propio scope:

- `TheBoardSumIsOneQueryPerProjectAndIgnoresOtherProjects`: 30 y 45 minutos en la historia 1, 20 en la 2 y 99 en una historia de otro
  proyecto → `SumMinutesByStoryAsync(tenant, project)` da `{h1: 75, h2: 20}`.
- `TheListIsNewestFirstAndScopedToTheStory`: tres registros con fechas 18, 19 y 19 (el segundo del 19 creado después) → el orden es 19
  (nuevo), 19, 18, y no trae los de otra historia.
- `TheRunningTimerRowCarriesProjectNameStoryNumberAndTitle`: un cronómetro en `HU-1` → `RunningTimerRow("Portal de pacientes", 1,
  "Talleres con el cliente", startedAt)`. Para otro miembro → `null`.
- `TheTimeProbeSeesEntriesAndRunningTimers`: una historia sin nada → `false`; con un registro → `true`; otra con sólo un cronómetro → `true`.
- `ASecondTimerOfTheSamePersonIs412`: dos scopes que agregan cada uno un cronómetro para la misma membresía; el segundo `SaveChangesAsync` →
  `RequestConcurrencyException` `concurrency.conflict`.
- `DeletingAStoryThatGotAnEntryMeanwhileIs412`: el scope A carga el proyecto, el scope B guarda un registro en la historia agregada, y A hace
  `RemoveStory(id, hasTime: false, …)` y guarda → `RequestConcurrencyException` (la FK `NoAction`, no un 500).

RED: no compila (puertos y repositorios). Cambio: los puertos de § 2, `TimeEntryRepository`, `StoryTimerRepository`, su registro,
`ProjectStoryTimeProbe` con la consulta y las ramas de `ProjectsUnitOfWork`.

**Paso 5 — retención de usuarios y borrado de la empresa.** Pruebas primero, de integración:

- `ProjectsUserReferenceProbeTests.TheAuthorOfATimeEntryIsRetained` y `TheOwnerOfARunningTimerIsRetained`: como las vecinas, cada columna
  aislada. Un registro (o un cronómetro) cuyo `member_id` es la única referencia de la membresía → `RetainsAsync` verdadero; un tercero →
  falso.
- `ProjectsTenantDataPurgerTests.ThePurgeLeavesNoProjectsRowOfTheTenantAndKeepsTheOther` (modificar): `SeedProjectsDataAsync` también guarda
  un registro y un cronómetro. La lista literal ordenada de tablas suma `"projects.project_story_timers"` y `"projects.project_time_entries"`.
  El «sin esto la prueba afirmaría ceros» cubre las dos tablas nuevas.

RED: aserción (la sonda no ve las columnas; la lista de tablas y las filas sobrantes). Cambio: `ProjectsUserReferenceProbe` y
`ProjectsTenantDataPurger`, con sus `<summary>`.

### Bloque 2 — aplicación

**Paso 6 — validador, DTOs y autorización.** Pruebas primero, unitarias, en `TimeEntryWriteValidatorTests`:

- `AValidBodyPasses`: `{2026-12-19, 90, "Taller"}` y `{2026-12-19, 1, null}`.
- `MissingDateAndMinutesAreMarked`: `{null, null, null}` → errores en `Date` y `Minutes`, con «Elige la fecha.» y «Escribe los minutos.».
- `MinutesOutsideOneTo1440AreMarked` (Theory): `0`, `-5` y `1441` → error en `Minutes` con «Registra entre 1 y 1440 minutos.». `1440` pasa.
- `ANoteOver500TrimmedCharactersIsMarked`: 501 caracteres → error en `Note`. 500 caracteres más espacios alrededor pasan.

RED: no compila. Cambio: `ProjectTimeDtos.cs` (todos los DTOs), `TimeEntryWriteValidator`, `ProjectsPolicies`,
`ProjectsAuthorization.EnsureCanWriteTimeEntryAsync`/`NotOwner`, `ProjectsNotFound.TimeEntry` y `ProjectsAuditActions`. Después,
`dotnet test tests/ArchitectureTests --filter "FullyQualifiedName~ValidationErrorKey"` falla con las tres claves nuevas: se suman al
snapshot (desviación 15) y queda verde.

**Paso 7 — consultar, arrancar y detener (CA-1, CA-2, CA-4).** Pruebas primero, unitarias, en `ProjectTimerHandlerTests`, con
`FakeProjectRepository`, `FakeStoryTimerRepository`, `FakeTimeEntryRepository`, `FakeProjectsUnitOfWork`, `FakeProjectsAuditPublisher`,
`FakeMembershipDirectory(Walter)` y `FakeTenantClock(Now)`:

- `StartingCreatesTheTimerAuditsAndReturnsItWithKeyAndNames`: → DTO con `ProjectName` «Portal de pacientes», `StoryKey` «HU-1», `StoryTitle`
  del seed y `StartedAt == Now`. Un cronómetro guardado, una auditoría `projects.timer.started` (recurso `timer`, campos `["storyId",
  "startedAt"]`), un guardado y `project.Version` en 1.
- `StartingOnAnotherStoryStopsThePreviousAndLogsIt` (CA-1): un cronómetro previo en `HU-2`, arrancado a `Now − 10 min` → el previo quitado,
  un registro `Timer` de 10 minutos en `HU-2` con `Date` 2026-12-20, el nuevo cronómetro en `HU-1`, y las auditorías en orden `timer.stopped`,
  `time_entry.created` y `timer.started`. **Un solo** guardado.
- `StartingTheStoryThatIsAlreadyRunningReturnsItUntouched`: un previo en `HU-1` con `StartedAt = Now − 5 min` → el DTO trae ese
  `StartedAt`, sin registros, sin auditoría y sin guardado.
- `StartingOnAPausedProjectIs422AndLeavesThePreviousRunning` (CA-4): previo en otro proyecto y proyecto destino pausado → `paused`; el previo
  sigue; nada guardado ni auditado.
- `StartingWithoutMembershipIs403AndUnknownStoryIs404`: `FakeMembershipDirectory(null)` → `RequestForbiddenException`
  `authorization.denied`; una historia inventada → `ResourceNotFoundException` `projects.story.not_found`.
- `StoppingCreatesAnEntryWithRoundedMinutesOnTheLocalStartDate` (CA-2): un cronómetro desde `2026-12-20T04:30Z`, detenido a
  `2026-12-20T04:55:10Z` → `StoppedTimerDto` con `Minutes == 26`, `Date == 2026-12-19` (Bogotá) y `StoryLoggedMinutes == 26 + lo que ya
  tenía`. Auditorías `timer.stopped` y `time_entry.created` (campos `["date", "minutes", "source"]`).
- `StoppingWorksOnAPausedProjectWithoutLoadingIt` (CA-4): el proyecto del cronómetro, pausado y guardado en el doble → se detiene igual.
- `WithoutATimerOrMembershipGetAndStopReturnNull`: sin cronómetro → `null` en los dos; `FakeMembershipDirectory(null)` → `null` en los dos.
- `WithoutProjectsWorkTheTimerRoutesAreForbidden`: sólo `projects.read` → 403 `authorization.denied` en los tres.

RED: no compila. Cambio: `ProjectTimers.cs` y los dobles nuevos en `ProjectsTestDoubles.cs`.

**Paso 8 — listar, registrar, editar y borrar (CA-3, CA-4).** Pruebas primero, unitarias, en `ProjectTimeEntriesHandlerTests`:

- `LoggingSavesAuditsAndReturnsTheWholeList`: Walter registra 90 minutos el 2026-12-19 con una nota → la lista con un ítem
  (`MemberName` «Walter Trabajador», `Source` `"Manual"`, `CanEdit` verdadero), `TotalMinutes == 90`, auditoría `projects.time_entry.created`
  con `["date", "minutes", "note"]` y un guardado.
- `AFutureDateIs422FutureDateWithTheDateField` (CA-3): `FakeTenantClock(2026-12-20T03:00Z)` (Bogotá 19, 22:00) y `date = 2026-12-20` →
  `projects.time_entry.future_date` con la clave `Date`, nada guardado. Con `date = 2026-12-19` pasa.
- `EditingSomeoneElsesEntryWithoutManageIs403NotOwner` (CA-3): el registro es de Walter; quien llama es Ada con read + work →
  `RequestForbiddenException` con `Code == "projects.time_entry.not_owner"`, nada guardado. Con read + manage y sin membresía → edita.
- `TheAuthorEditsOnlyWhatChanged`: Walter cambia los minutos → auditoría `projects.time_entry.updated` con `["minutes"]`. Con los mismos
  valores → sin auditoría ni guardado.
- `DeletingRemovesAuditsAndReturnsTheRest`: dos registros, borrar uno → la lista con el otro, auditoría `projects.time_entry.deleted` con
  `["timeEntry"]`.
- `OnAPausedProjectLogEditAndDeleteAre422PausedAfterTheOwnerCheck` (CA-4): proyecto pausado → `paused` en los tres. Ada sobre el registro
  de Walter en el proyecto pausado → `not_owner` (el 403 va antes que el 422).
- `AnEntryOfAnotherStoryIs404`: un registro de `HU-2` pedido por la ruta de `HU-1` → `ResourceNotFoundException`
  `projects.time_entry.not_found`.
- `CanEditFollowsAuthorManageAndState`: un registro de Walter y otro de Lina. Leyendo Walter (read + work): `[true, false]`. Un gestor (read
  + manage): `[true, true]`. Un lector: `[false, false]`. El proyecto pausado con el gestor: `[false, false]`.
- `WithoutWorkOrManageEditIsForbidden`: sólo `projects.read` → 403 `authorization.denied`.

RED: no compila. Cambio: `ProjectTimeEntries.cs` (handlers, compositor y traducción de campos).

**Paso 9 — el tablero lleva las horas, el cronómetro y `LogTime` (CA-2).** Pruebas primero, unitarias:

- En `ProjectReadsHandlerTests`:
  - `TheBoardCarriesLoggedMinutesPerStoryFromOneSum`: el doble de registros devuelve `{HU-1: 75}` → `HU-1.LoggedMinutes == 75`, y las demás 0.
  - `TheBoardShowsMyRunningTimerOnlyForThisProject`: un cronómetro de quien llama en `HU-2` de este proyecto → `MyRunningTimer == (HU-2,
    startedAt)`. Uno en otro proyecto → `null`. Sin membresía → `null`.
  - `TheBoardOfAnActiveProjectHasNoPauseAndOffersPause` (modificar la línea 132): `["MoveStory", "EditStory", "LogTime", "CreateStory",
    "CreateEpic", "RenameEpic", "AddOptionalPhase", "Pause"]`.
- En `ProjectStoryDetailComposerTests`, `TheStoryOfAPausedProjectOffersNoAction` (modificar la línea 95): reanudado → `["MoveStory",
  "EditStory", "LogTime", "DeleteStory"]`; pausado → `[]` (sin cambio).
- El constructor nuevo de `ProjectBoardComposer`, con dobles vacíos, en `ProjectPauseHandlerTests`, `AddProjectOptionalPhaseHandlerTests`,
  `CreateBlankProjectHandlerTests`, `ProjectFromQuotationHandlerTests` y `ProjectBoardWritesHandlerTests`. Siguen verdes sin cambiar lo que
  afirman.

RED: aserción (`LoggedMinutes` 0, sin `MyRunningTimer`, sin `LogTime`) y compilación del constructor. Cambio: `ProjectBoardComposer`,
`ProjectBoardDto.MyRunningTimer`, `ProjectBoardAction.LogTime`, `AddWork` y los `<summary>`/`<param>`.

### Bloque 3 — API, integración y documentación

**Paso 10 — las rutas del cronómetro (CA-1, CA-2, CA-4).** Pruebas primero, de integración, en `ProjectTimerApiTests`. El reloj es
`MutableTenantClock(T0)`, puesto con `OpenAsync(configureServices: clock.Replace())`. El tablero se abre con `OpenedBoard.OpenAsync`.

- `StartingATimerReturnsItAndGetTimerShowsIt`: Walter `POST {StoryUrl("HU-1")}/timer/start` sin cuerpo → 200 con `projectName` «Portal de
  pacientes», `storyKey` «HU-1», `storyTitle` «Talleres con el cliente» y `startedAt == T0` (deja **`projects_timer_start.json`**).
  `GET /projects/timer` → el mismo cuerpo (deja **`projects_timer_get.json`**). La `version` del tablero sigue en 1, y hay una auditoría
  `projects.timer.started`.
- `WithoutATimerGetAndStopAre204`: Walter sin cronómetro → `GET` 204 (deja **`projects_timer_get_none.json`**) y `POST /projects/timer/stop`
  204 (deja **`projects_timer_stop_none.json`**). El lector → 403 en los dos.
- `StartingOnAnotherStoryStopsThePreviousAndLogsIt` (CA-1): arranca `HU-1` en `T0`; el reloj pasa a `T0 + 10 min`; arranca `HU-2` → 200 con
  `storyKey` «HU-2» (deja **`projects_timer_start_switch.json`**). `GET …/HU-1/time-entries` → un ítem `source` `"Timer"`, `minutes` 10 y
  `date` `"2026-12-19"`. El tablero → `HU-1.loggedMinutes` 10 y `myRunningTimer.storyId == HU-2` (deja
  **`projects_board_my_running_timer.json`**). Un ítem en `GET /projects/timer`.
- `StoppingCreatesAnEntryAndAddsToLoggedMinutes` (CA-2): arranca `HU-1` en `T0`; el reloj pasa a `T0 + 25 min 10 s`; detener → 200 con
  `minutes` 26, `date` `"2026-12-19"` y `storyLoggedMinutes` 26 (deja **`projects_timer_stop.json`**). El tablero con Walter →
  `HU-1.loggedMinutes` 26 y `myRunningTimer` `null` (deja **`projects_board_logged_minutes.json`**). `GET /projects/timer` → 204. Las
  auditorías `projects.timer.stopped` y `projects.time_entry.created`, una cada una.
- `OnAPausedProjectStartingIs422PausedAndStoppingWorks` (CA-4): Walter arranca `HU-1`; Lina pausa con `If-Match: "1"` (arrancar no subió la
  versión); Walter arranca `HU-2` → 422 `projects.project.paused` (deja **`projects_timer_start_paused.json`**), y `GET /projects/timer`
  sigue en `HU-1`; Walter detiene → 200 con un registro (deja **`projects_timer_stop_paused.json`**).
- `TwoStartsAtOnceLeaveOneTimer`: dos arranques de Walter en `HU-1` y `HU-2` con `Task.WhenAll` → cada status es 200 o 412 y al menos uno es
  200. `GET /projects/timer` trae exactamente uno.
- `AnotherTenantOrUnknownStoryIsRejected`: la ruta con `OtherTenantId` → 403; una historia inventada → 404 `projects.story.not_found`.

RED: 404/405 de las rutas (salida de las pruebas). Cambio: las tres rutas en `ProjectsEndpoints.cs`, el registro de los handlers y de
`TimeEntryListComposer` en `ProjectsRegistration.cs`, y `MutableTenantClock` y `LogTimeAsync` en el harness. Si
`StartingOnAnotherStoryStopsThePreviousAndLogsIt` falla con el índice único, se aplica el plan B del paso 9 de `StartStoryTimerHandler` (§ 2).

**Paso 11 — las rutas del registro (CA-3, CA-4).** Pruebas primero, de integración, en `ProjectTimeEntriesApiTests`:

- `LoggingTimeByHandReturnsTheListWithTotal`: Walter `POST …/HU-1/time-entries` con `{date: "2026-12-19", minutes: 90, note: "Taller con
  el cliente"}` → 201 con la lista (un ítem, `memberName` «Walter Trabajador», `source` `"Manual"`, `canEdit` true) y `totalMinutes` 90
  (deja **`projects_time_entry_create.json`**). El tablero → `HU-1.loggedMinutes` 90. Una auditoría `projects.time_entry.created`.
- `TheListResolvesNamesAndCanEditPerCaller`: registran Walter y Lina (Lina con `CreateWorkerClient(Lead)`). `GET` con Walter → dos ítems,
  nombres resueltos y `canEdit` `[true, false]` según autor (deja **`projects_time_entries_list.json`**). Con el lector, todo `false`.
- `AFutureDateInTheTenantZoneIs422FutureDate` (CA-3): el reloj en `2026-12-20T03:00Z` (Bogotá 19, 22:00). `date` `"2026-12-20"` → 422
  `projects.time_entry.future_date` con `errors.date` (deja **`projects_time_entry_future_date.json`**); `"2026-12-19"` → 201.
- `InvalidMinutesOrNoteAre422WithTheirField`: `minutes` 0 → 422 `validation.failed` con `errors.minutes` (deja
  **`projects_time_entry_invalid.json`**); `minutes` 1441 → igual; `note` de 501 caracteres → `errors.note`; sin `date` → `errors.date`.
- `TheAuthorOrAManagerEditsAndDeletes`: Walter edita su registro a 120 minutos → 200 con la lista (deja
  **`projects_time_entry_update.json`**). Lina gestora (read + manage, sin `work`) borra el de Walter → 200 con la lista vacía y
  `totalMinutes` 0 (deja **`projects_time_entry_delete.json`**). Las auditorías `updated` y `deleted`, una cada una.
- `EditingSomeoneElsesEntryWithoutManageIs403NotOwner` (CA-3): Ada (read + work) `PUT` sobre el de Walter → 403 con `code`
  `projects.time_entry.not_owner` (deja **`projects_time_entry_not_owner.json`**). `DELETE` → igual. El registro sigue igual. El lector
  `PUT` → 403 sin cuerpo (corta la política).
- `AnEntryOfAnotherStoryOrUnknownIs404`: el id de un registro de `HU-2` por la ruta de `HU-1` → 404 `projects.time_entry.not_found` (deja
  **`projects_time_entry_not_found.json`**). Un id inventado → igual.
- `OnAPausedProjectEveryTimeEntryWriteIs422Paused` (CA-4): Walter registra, y Lina pausa con `If-Match: "1"`. Después, `POST` (deja
  **`projects_time_entry_create_paused.json`**), `PUT` y `DELETE` de Walter → 422 `projects.project.paused`. `GET` → 200, con `canEdit`
  false.

RED: 404/405 de las rutas. Cambio: las cuatro rutas en `ProjectsEndpoints.cs` y la política compuesta en `AddProjectsModulePolicies`.

**Paso 12 — `has_time` real y listas literales (CA-5).** Pruebas primero (reescritas), en `ProjectStoryAddDeleteApiTests`:

- `DeletingAStoryWithTimeIs422`: sin `SeededStoryTime`. Lina agrega una historia (`version` 2); Walter le registra 30 minutos por
  `LogTimeAsync` (la `version` sigue en 2); Lina hace `DELETE` con `If-Match: "2"` → 422 `projects.story.has_time` (deja
  **`projects_story_delete_has_time.json`**). La historia sigue en el tablero y no hay auditoría `projects.story.deleted`.
- `TheDetailOffersDeleteOnlyForAnAddedStoryWithoutTime`: el registro real reemplaza `time.Seed`. Las listas: `["DeleteStory"]` para Lina
  antes; `["MoveStory", "EditStory", "LogTime"]` para el trabajador (línea 450); `[]` después del registro.
- Se quita `SeededStoryTime` de `ProjectsApiHarness`. Las listas literales con `projects.work` de `ProjectsReadApiTests` (192, 226),
  `ProjectsBlankApiTests` (293), `ProjectOptionalPhasesApiTests` (54) y `ProjectStoryApiTests` (199) suman `"LogTime"` después de
  `"EditStory"`.

RED: compilación (`SeededStoryTime` ya no existe) y aserción de las listas. Si `DeletingAStoryWithTimeIs422` pasa a la primera (la sonda es
la del paso 4), el reporte lo dice así; su rojo de control es devolver `false` en `ProjectStoryTimeProbe` (no se commitea). Después, el
implementador corre filtradas `ProjectStoryAddDeleteApiTests`, `ProjectsReadApiTests`, `ProjectsBlankApiTests`,
`ProjectOptionalPhasesApiTests`, `ProjectStoryApiTests` y `ProjectPauseApiTests`: todas en verde.

**Paso 13 — documentación.** Correr `dotnet test tests/ArchitectureTests --filter
"FullyQualifiedName~ProjectsLayerTests|FullyQualifiedName~ValidationErrorKey|FullyQualifiedName~PermissionPolicyCoverage|FullyQualifiedName~CompositionRoot"`
en verde. Si `ProjectsLayerTests` pide un cambio, el diseño está mal: se para y se revisa. La sección del README «Proyectos (cronómetro y
registro de tiempo)» lleva:

- las siete rutas (política, cuerpo y status, incluidos los 204);
- `loggedMinutes` y `myRunningTimer` en el tablero (siempre presente, sólo para este proyecto) y `LogTime` en `allowedActions`;
- un cronómetro por persona: el índice único y el 412 de la carrera; arrancar en otra historia detiene y registra la anterior; la misma
  historia se devuelve igual;
- el redondeo hacia arriba con mínimo 1, la fecha local de inicio y que no hay tope al detener;
- `date` como fecha local del tenant (`ITenantClock`) y `future_date`;
- el dueño (`not_owner`, la política compuesta) y `canEdit`;
- la pausa: arrancar, registrar, editar y borrar responden 422 y detener funciona;
- `has_time` con registros o con un cronómetro corriendo;
- el orden de los errores, la auditoría (cinco acciones) y la migración `AddTimeTracking` (aditiva, sólo crea);
- las dos columnas en la sonda y las dos tablas en el purgador.

Además se reescribe el último párrafo de «Proyectos (pausar y reanudar)» y se corrige `loggedMinutes` en la tabla de «crear el proyecto». El
commit es `docs(projects): …`.

**Cobertura de criterios:**

- CA-1 → pasos 2, 7 (`StartingOnAnotherStoryStopsThePreviousAndLogsIt`) y 10.
- CA-2 → pasos 2, 4 (suma), 7 (`StoppingCreatesAnEntryWithRoundedMinutesOnTheLocalStartDate`), 9 y 10
  (`StoppingCreatesAnEntryAndAddsToLoggedMinutes`).
- CA-3 → pasos 1, 8 y 11 (`AFutureDateInTheTenantZoneIs422FutureDate`, `EditingSomeoneElsesEntryWithoutManageIs403NotOwner`).
- CA-4 → pasos 1, 2, 7, 8, 10 (`OnAPausedProjectStartingIs422PausedAndStoppingWorks`) y 11.
- CA-5 → pasos 4 (`TheTimeProbeSeesEntriesAndRunningTimers`, `DeletingAStoryThatGotAnEntryMeanwhileIs412`) y 12
  (`DeletingAStoryWithTimeIs422`).

## 7. Atajos prohibidos

- Chequear el estado del proyecto en los handlers de tiempo en vez de en los métodos del agregado; dejar `StartTimer`, `LogTime`,
  `EditTimeEntry` o `RemoveTimeEntry` sin `EnsureNotPaused` como primera línea; o hacer que detener pase por el guardián (el contrato lo
  permite pausado).
- Garantizar «un cronómetro por persona» sólo con la consulta previa, sin el índice único; o traducir su error en Application, o por
  `SqlState` sin el nombre del índice.
- Calcular `loggedMinutes` con una consulta por historia, sumar en memoria los registros de cada historia, o hacer una segunda llamada a
  `FindNamesAsync` en el tablero o en la lista.
- Calcular la fecha con `DateTime.Today`, `DateTimeOffset.UtcNow`, la fecha UTC o la hora de la máquina: la fecha sale de `ITenantClock`. Leer
  `DateTimeOffset.UtcNow` en un handler en vez de `calendar.UtcNow`.
- Redondear con `Math.Round` o sin mínimo; recortar los minutos del cronómetro a 1440.
- Subir la `version` del proyecto, o pedir `If-Match`, al arrancar o registrar.
- Devolver 404 para el registro de otra persona, o 404 para otro tenant (siempre 403 ahí).
- Armar un status HTTP a mano en el handler o en el endpoint; usar `IAuditRecorder`; probar sólo el status sin la fila de auditoría.
- Un permiso nuevo en vez de la política compuesta, o una política sin su `AddPolicy`.
- Dejar `ProjectStoryTimeProbe` devolviendo `false`, o conservar `SeededStoryTime` y probar `has_time` sin un registro real.
- Olvidar `member_id` de las dos tablas en `ProjectsUserReferenceProbe`, o las dos tablas en `ProjectsTenantDataPurger`.
- Un `Up` que haga algo más que crear las dos tablas (un `Sql(...)`, un `UPDATE`, un `DROP`, un `AlterColumn`), o escribir la migración a
  mano en vez de generarla con el factory de diseño.
- Llamar `Timer` a la clase (choca con `System.Threading.Timer`) o resolver el choque con alias en cada archivo.
- Ajustar lo que afirma una prueba existente: sólo cambian las listas literales de `allowedActions` y los constructores nombrados en § 5, y
  las dos pruebas de `has_time`, que pasan de un doble a un registro real.
- Simular en integración el repositorio, el `DbContext` o los compositores. En integración el único doble es el reloj del tenant
  (`MutableTenantClock`). En las unitarias, sólo dobles como los vecinos.
- Pruebas tautológicas, con el esperado calculado con `StoryTimer.RoundedMinutes`, `ProjectBoardActions` o `TenantCalendar`: los esperados son
  literales escritos a mano (26 minutos, `"2026-12-19"`, «Walter Trabajador», las listas de acciones).
- Evidencia tomada a mano.
- Datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los textos de los `<summary>` y de los `message` en inglés de las excepciones, siempre que los `<summary>` tuteen. Los mensajes del
  validador y del dominio pueden reformularse, siempre que sigan en español y tuteando.
- Si los handlers viven en `ProjectTimers.cs` y `ProjectTimeEntries.cs` o en otra partición dentro de `Modules.Projects.Application`.
- La forma de la consulta de `FindRunningRowAsync` (join o subconsultas), siempre que sea una sola consulta.
- Si `TimerStopping` es una clase estática o un método privado compartido, siempre que arrancar y detener usen el mismo cuerpo.
- Si las dos escrituras de arrancar (detener el anterior y crear el nuevo) van en un `SaveChangesAsync` o en dos dentro de una transacción
  (§ 2, paso 9 de `StartStoryTimerHandler`), según lo que muestre la prueba de integración.
- Un helper de pruebas para construir `ProjectBoardComposer` con dobles vacíos, si reduce la repetición en las clases que sólo cambian el
  constructor.
- El nombre del archivo de la migración (lo pone `dotnet ef` con su marca de tiempo), siempre que la clase se llame `AddTimeTracking`.
- Cómo cada prueba de integración mueve el reloj y encadena las peticiones.
- El orden de los commits dentro de un paso.
