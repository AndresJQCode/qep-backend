# Proyectos: editar la nota de un registro del cronómetro de más de 1440 minutos, y agrupar fecha, minutos y nota

Tarjeta 589 del tablero. Rama `chore/timer-entry-edit-589`, sale de `develop` `5deeed4d7`. Viene de la tarjeta 569
(https://trello.com/c/44jhFnso, spec `docs/superpowers/specs/2026-12-20-projects-time-tracking-design.md`, merge `955e4ebef` en `develop`).
Todo lo que este spec cita del código está verificado en `5deeed4d7`.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> **589 - [backend] Deuda: registro del cronómetro de más de 1440 minutos no se puede editar sin recortarlo, y agrupar date/minutes/note del registro de tiempo**
>
> Pendientes:
> 1. Un registro de tiempo del cronómetro puede pasar de 1440 min (prueba `ATimerEntryCanPass1440Minutes`; la doc de `TimeEntry` dice que el del cronómetro no tiene tope), pero `PUT …/time-entries/{entryId}` aplica `InclusiveBetween(1, TimeEntry.MaxManualMinutes)` en `TimeEntryWriteValidator` (src/Modules/Projects/Modules.Projects.Application/ProjectTimeEntries.cs) y `RequireManualMinutes` en `TimeEntry.Edit` (src/Modules/Projects/Modules.Projects.Domain/TimeEntry.cs): con 1500 min no se puede cambiar sólo la nota (422 en `minutes`). Decisión de producto del owner: ¿intencional (documentar en `TimeEntry.Edit` y el DTO + prueba que lo fija) o el tope del PUT deja pasar un valor sin cambios en un registro `Source = Timer`? Recomendación de la tarjeta: permitir editar sólo la nota (no obliga a falsear minutos).
> 2. Agrupar `date, minutes, note` (viajan juntos con `today, now`) en un tipo pequeño del dominio (p. ej. `TimeEntryValues(Date, Minutes, Note)`) usado por `Project.LogTime`, `Project.EditTimeEntry`, `TimeEntry.Manual`, `TimeEntry.Edit`; sin cambio de comportamiento.
>
> Criterios de aceptación: (a) editar el registro de un cronómetro de >1440 min cambiando sólo la nota responde 200 sin tocar los minutos (o, si se decide intencional, la regla queda escrita en `TimeEntry.Edit` y el DTO con prueba que la fija); (b) los cuatro métodos reciben un único tipo con fecha, minutos y nota, sin cambio de comportamiento; `TimeEntryTests` y `ProjectTimeEntriesApiTests` siguen en verde.

Criterios de aceptación:

1. **CA-a.** Rama A: `PUT …/time-entries/{entryId}` sobre un registro `Timer` de más de 1440 minutos, con los mismos minutos y otra nota,
   responde 200 y los minutos no cambian. Rama B: la regla «para editar un registro del cronómetro de más de 1440 minutos hay que dejarlo
   en 1440 o menos» queda escrita en `TimeEntry.Edit` y en el DTO `TimeEntryWriteRequest`, con una prueba que la fija.
2. **CA-b.** `Project.LogTime`, `Project.EditTimeEntry`, `TimeEntry.Manual` y `TimeEntry.Edit` reciben un único tipo con fecha, minutos y
   nota (`TimeEntryValues`), sin cambio de comportamiento. `TimeEntryTests` y `ProjectTimeEntriesApiTests` siguen en verde.

**Por qué.** El cronómetro guarda los minutos reales al detenerse, sin tope (`TimeEntry.FromTimer`; desviación 11 del spec de la 569). Pero
editar ese registro pasa por el mismo tope de la entrada a mano en dos sitios: el validador (`InclusiveBetween(1, TimeEntry.MaxManualMinutes)`)
y el dominio (`RequireManualMinutes` dentro de `TimeEntry.Edit`). Quien detuvo un cronómetro después de 25 horas no puede corregir la nota sin
recortar los minutos a 1440, y recortarlos es inventar un dato. El pendiente 2 es deuda de forma: los cinco valores viajan sueltos por cuatro
firmas.

Prototipo: ninguno
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: API

La línea `Evidencia` vale para la **rama A**, que cambia el comportamiento del `PUT`. Si el owner elige la **rama B**, no cambia ningún
contrato: quien implementa cambia la línea a `Evidencia: ninguna` en el commit del paso B1, y § 6 no nombra archivos de evidencia para esa
rama.

## 2. Diseño

Todo vive en `Modules.Projects` (Domain y Application) y en sus pruebas. **No hay referencia nueva entre módulos, ni puerto, ni adaptador, ni
migración, ni permiso, ni política.** Ninguna prueba de `tests/ArchitectureTests/` cambia: el snapshot `ValidationErrorKeys.snapshot.txt`
sigue con las tres líneas de `TimeEntryWriteValidator` (`date`, `minutes`, `note`), porque las claves no cambian.

**¿Cambia un contrato o la arquitectura?**

- Pendiente 2: **no**. Es un refactor interno del dominio; el cuerpo, las respuestas y los códigos quedan igual.
- Pendiente 1, rama A: **cambia el comportamiento del `PUT`**, no su forma. La ruta, el cuerpo `{date, minutes, note}`, la respuesta
  `{items, totalMinutes}`, los permisos y los códigos de error son los mismos. Cambian dos cosas, que se registran en el comentario de
  cierre: (1) un `PUT` que mantiene los minutos de un registro de más de 1440 responde **200** donde antes respondía 422
  `validation.failed` con `errors.minutes`; (2) un `PUT` que **cambia** los minutos a más de 1440 sigue respondiendo **422
  `validation.failed` con `errors.minutes`** y el mismo mensaje («Registra entre 1 y 1440 minutos.»), pero ese 422 sale ahora **después** del
  403 `projects.time_entry.not_owner`, de los 404 y de los 422 `projects.project.paused` y `projects.time_entry.future_date`, no antes de
  cargar nada. La arquitectura no cambia.
- Pendiente 1, rama B: **no** cambia ningún contrato ni la arquitectura.

### Pendiente 2 — `TimeEntryValues` (independiente del pendiente 1)

`TimeEntry.cs` (modificar) suma, junto a `TimeEntrySource` y `TimeEntryField`:

```csharp
/// <summary>Lo que se escribe de un registro de tiempo: la fecha local del tenant, los minutos y la nota tal como llegan. Lo reciben
/// Project.LogTime, Project.EditTimeEntry, TimeEntry.Manual y TimeEntry.Edit. No valida ni normaliza: eso lo hace TimeEntry.</summary>
public sealed record TimeEntryValues(DateOnly Date, int Minutes, string? Note);
```

Las firmas quedan:

```csharp
// Project
public TimeEntry LogTime(Guid storyId, Guid memberId, TimeEntryValues values, DateOnly today, DateTimeOffset now);
public IReadOnlyList<TimeEntryField> EditTimeEntry(TimeEntry entry, TimeEntryValues values, DateOnly today, DateTimeOffset now);

// TimeEntry
internal static TimeEntry Manual(ProjectStory story, Guid memberId, TimeEntryValues values, DateOnly today, DateTimeOffset now);
internal List<TimeEntryField> Edit(TimeEntryValues values, DateOnly today, DateTimeOffset now);
```

- `today` y `now` **no** entran al tipo: son el reloj de la operación, no lo que se escribe. Es el mismo corte que `StoryEdit`
  (`ProjectStory.cs`), que agrupa lo editable de una historia mientras `Project.EditStory` recibe `now` aparte.
- `ArgumentNullException.ThrowIfNull(values)` en `Manual` y `Edit`, como ya hacen con `story` y `entry`.
- `LogTimeEntryHandler` y `UpdateTimeEntryHandler` arman `new TimeEntryValues(request.Date!.Value, request.Minutes!.Value, request.Note)`.
  El comentario «El validador ya garantizó que la fecha y los minutos no son nulos» se conserva.
- El orden de las comprobaciones dentro de `Manual` y `Edit` no cambia (fecha futura, minutos, nota), ni los mensajes, ni las excepciones.

### Pendiente 1 — dos ramas, decisión ABIERTA del owner

Hoy, un registro `Timer` con `Minutes = 1500` y un `PUT` con `{date: <la misma>, minutes: 1500, note: "otra"}` responde 422
`validation.failed` con `errors.minutes` («Registra entre 1 y 1440 minutos.»), y lo da el validador antes de cargar nada. Si el validador no
estuviera, el dominio lanzaría `ArgumentOutOfRangeException` (`RequireManualMinutes`), que sale como 500.

#### Rama A (propuesta, la recomendación de la tarjeta): un valor sin cambios no se vuelve a validar contra el tope

**La regla:** en `TimeEntry.Edit`, si los minutos que llegan son **iguales** a los guardados, se aceptan sin mirar el tope. Si **cambian**,
tienen que quedar entre 1 y `MaxManualMinutes`. El tope sigue siendo el de lo que una persona escribe a mano: un valor nuevo lo cumple siempre,
y el valor que el cronómetro midió se conserva mientras nadie lo cambie.

La regla no mira `Source`. Un registro `Manual` nunca guarda más de 1440 (nace por `Manual`, que exige el tope), así que «sin cambios» sólo
puede pasar de 1440 en un registro `Timer`. Es lo mismo que pide la tarjeta («un valor sin cambios en un registro `Source = Timer`») sin una
rama por origen. El `<summary>` de `Edit` lo dice.

Dónde vive cada mitad:

1. **Dominio (`TimeEntry.Edit`).** Ahí está la regla, porque es el único que conoce los minutos guardados:

   ```csharp
   var newMinutes = values.Minutes == Minutes ? Minutes : RequireEditedMinutes(values.Minutes);
   ```

   `RequireEditedMinutes` lanza `ProjectsDomainException(ProjectsErrorCodes.ValidationFailed, "An edited time entry has 1 to 1440 minutes.",
   { ["Minutes"] = ["Registra entre 1 y 1440 minutos."] })`. Así el 422 conserva el código `validation.failed` y el campo `minutes`
   (`ApiExceptionHandler` lee `IHasFieldErrors` y baja la clave a camelCase), y el formulario lo marca igual que hoy. Precedentes del mismo
   módulo: `ProjectStory.CriteriaFailed` y `ServiceType.MarkDefault`, que lanzan `ProjectsErrorCodes.ValidationFailed` con su mapa de campos
   desde el dominio. `TimeEntry.Manual` no cambia: sigue con `RequireManualMinutes` y `ArgumentOutOfRangeException` como red, porque en
   `POST` el validador da el 422 antes.
2. **Validador (`TimeEntryWriteValidator`).** Sigue siendo uno solo para `POST` y `PUT`. El límite inferior (≥ 1) y el `NotNull` aplican
   siempre. El superior (≤ 1440) aplica **salvo en modo edición**, que el handler marca en `RootContextData` (precedente:
   `OrderEditsValidation.ValidateAsync` y `OrderEditsValidator` en `src/Modules/Quotations/Modules.Quotations.Application/OrderEdits.cs`,
   con la clave `ProjectOrderKey`). El mensaje es el mismo en los dos límites. El texto «Registra entre 1 y 1440 minutos.» queda en **una**
   constante pública que usan el validador y el dominio (sin el literal duplicado).
3. **Handler (`UpdateTimeEntryHandler`).** Cambia `validator.ValidateAndThrowAsync(command.Request, …)` por la validación en modo edición
   (`ValidationContext<TimeEntryWriteRequest>.CreateWithOptions(request, options => options.ThrowOnFailures())` más la clave). El orden de
   los errores del handler no cambia para nada más. `LogTimeEntryHandler` no cambia.

Qué queda igual: `canEdit` (un registro del cronómetro de más de 1440 ya era editable), la auditoría (`changed_fields` = `["note"]` cuando sólo
cambia la nota) y que sin cambios no se guarda ni se audita.

**Costo:** dos archivos de producción (`TimeEntry.cs`, `ProjectTimeEntries.cs`), una prueba de dominio, una del validador, una del handler y
una de integración con dos archivos de evidencia, más mover dos ayudantes de URL de las pruebas al harness. Unas 8 a 10 piezas chicas. Cambia
el comportamiento de un endpoint: el frontend aún no consume las rutas de tiempo (en `qep-frontend` `develop` `5ed5a8e55`, `git log --all
-S "time-entries"` no devuelve nada), así que no hay pantalla que romper; la regla va a la tarjeta [frontend] https://trello.com/c/ZMimDWrk.

#### Rama B: es intencional y queda escrito

**La regla:** para editar un registro del cronómetro de más de 1440 minutos hay que dejarlo en 1440 o menos, aunque sólo se quiera cambiar la
nota. El código no cambia de comportamiento. Se escribe en el `<summary>` de `TimeEntry.Edit`, de `TimeEntry.MaxManualMinutes`, de
`TimeEntryWriteRequest` (el DTO) y de `TimeEntryWriteValidator`, en `README.md` («Detener» y «Registro a mano» de «Proyectos (cronómetro y
registro de tiempo)»), y una prueba lo fija.

**Costo:** sin cambio de producción más allá de comentarios; dos pruebas que fijan el comportamiento (dominio y handler). **Lo que deja:** la
persona sigue obligada a recortar los minutos medidos (inventar un dato, justo lo que la 569 evitó al no recortar al detener) para corregir
una nota, y la pantalla tendría que explicarlo o bloquear la edición de esos registros. Por eso no es la recomendada.

### Alternativas descartadas

- **Quitar el tope superior del `PUT` para todo registro `Timer`.** Permitiría subir 1500 a 9000 a mano: el tope dejaría de proteger lo
  que una persona escribe. La rama A sólo deja pasar el valor que ya estaba.
- **Dejar bajar sin llegar a 1440 (1500 → 1460) en un registro `Timer`.** Es una variante de A que se deja como decisión abierta (abajo); no
  va en la propuesta porque 1460 sería un valor escrito a mano por encima del tope.
- **Un validador aparte para el `PUT` (`TimeEntryEditRequest` y `TimeEntryEditValidator`).** Cambia el tipo que publica `.Accepts<>` de la
  ruta (y el nombre del esquema en OpenAPI), suma tres líneas al snapshot de `ValidationErrorKeys` (aviso «Requiere autorización del owner»)
  y duplica las reglas de `date` y `note`. `RootContextData` tiene precedente y no toca nada de eso.
- **Validar después de cargar el registro, con los minutos guardados en `RootContextData`.** Movería **todo** el 422 `validation.failed`
  del `PUT` (también `date` y `note` ausentes) detrás del 403 y de los 404. La rama A sólo mueve el caso «cambia a más de 1440».
- **`minutes` opcional en el `PUT` (null = sin cambio) o una ruta `PATCH …/note`.** Cambian el contrato (un campo deja de ser requerido o
  aparece una ruta) y le suman al frontend un segundo camino para lo mismo. Va contra «la colección que se edita vuelve entera» y el cuerpo
  único de `POST`/`PUT`.
- **Atrapar la `ArgumentOutOfRangeException` en el handler, o un `if (entry.Source == Timer)` en el handler.** Regla de negocio en la capa
  equivocada y error silenciado. La regla vive en `TimeEntry.Edit`.
- **Recortar los minutos a 1440 al detener.** Inventa un dato; la 569 lo descartó y el aviso del cronómetro largo es de la rebanada 8.
- **Meter `today` y `now` en `TimeEntryValues`, o normalizar la nota en el record.** Lo primero mezcla el reloj con lo que se escribe; lo
  segundo cambia dónde se lanza cada error y rompe «sin cambio de comportamiento». El record es un portador, como `StoryEdit`.

### Decisiones abiertas (cerradas)

**Decisión del owner, 2026-12-21 («aprobado»):** rama A, y **no** se puede bajar un registro `Timer` a un valor sobre 1440 sin llegar al
tope (1500 → 1460 sigue 422). Además se agrupan fecha, minutos y nota en `TimeEntryValues`. Lo que sigue es el análisis previo.

1. **Pendiente 1: rama A o rama B.** Decisión de producto del owner. **Recomiendo A**: cumple la necesidad sin obligar a falsear el dato
   medido, deja el tope intacto para todo valor escrito a mano, mantiene el código y el campo del 422 y no deja deuda en la pantalla (que
   en B tendría que explicar o bloquear la edición de esos registros). Cuesta más que B (unas 8 a 10 piezas contra 2), y eso se dice pero
   no decide. Hasta que el owner conteste, el implementador hace **sólo la parte I** (pendiente 2), que no depende de esto.
2. **Sólo en la rama A: ¿se puede bajar un registro `Timer` sin llegar a 1440 (1500 → 1460)?** Recomiendo **no**: 1460 sería un valor
   escrito a mano por encima del tope, y la regla «sin cambios, o entre 1 y 1440» se explica en una línea. Si el owner lo quiere, la regla
   pasa a «sin cambios, o entre 1 y `max(1440, minutos guardados)`», y CA-a suma un caso.

Decisiones tomadas que el owner puede revisar en «Code Review» (no bloquean): la regla de A no mira `Source` (equivale, ver arriba), y el
orden del 422 por minutos cambiados a más de 1440 en el `PUT` (§ «¿Cambia un contrato…?»).

## 3. Código a imitar

| Pieza | Archivo que hace lo mismo |
| --- | --- |
| `TimeEntryValues` (record del dominio que agrupa lo editable) | `src/Modules/Projects/Modules.Projects.Domain/ProjectStory.cs` (`StoryEdit`), usado por `Project.EditStory` en `src/Modules/Projects/Modules.Projects.Domain/Project.cs` |
| 422 `validation.failed` con campo lanzado desde el dominio (rama A) | `src/Modules/Projects/Modules.Projects.Domain/ProjectStory.cs` (`CriteriaFailed`) y `src/Modules/Projects/Modules.Projects.Domain/ServiceType.cs` (`MarkDefault`) |
| Validador con una regla que depende de `RootContextData` y el helper que arma el contexto (rama A) | `src/Modules/Quotations/Modules.Quotations.Application/OrderEdits.cs` (`OrderEditsValidation.ValidateAsync`, `ProjectOrderKey`, `OrderEditsValidator`) |
| Registro `Timer` de más de 1440 en una prueba de dominio | `tests/Modules/Projects/Modules.Projects.UnitTests/StoryTimerTests.cs` (`ATimerEntryCanPass1440Minutes`) |
| Prueba de dominio de editar | `tests/Modules/Projects/Modules.Projects.UnitTests/TimeEntryTests.cs` (`EditingReturnsTheChangedFieldsInContractOrderAndBumpsTheVersion`) |
| Prueba del validador | `tests/Modules/Projects/Modules.Projects.UnitTests/TimeEntryWriteValidatorTests.cs` (`MinutesOutsideOneTo1440AreMarked`) |
| Prueba del handler de editar, con auditoría y guardados | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTimeEntriesHandlerTests.cs` (`TheAuthorEditsOnlyWhatChanged`, `EditingSomeoneElsesEntryWithoutManageIs403NotOwner`) |
| Prueba de integración con reloj del tenant, cronómetro y evidencia | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectTimerApiTests.cs` (`StoppingCreatesAnEntryAndAddsToLoggedMinutes`) y `ProjectTimeEntriesApiTests.cs` (`TheAuthorOrAManagerEditsAndDeletes`) |
| Ayudante de ruta compartido en el harness | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs` (`LogTimeAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «TDD obligatorio»: cada paso trae su prueba primero, con RED y GREEN literales. En el refactor de la parte I el RED es el
  error de compilación; en la rama B, la prueba fija un comportamiento que ya existe y el RED se demuestra con una mutación temporal (§ 6).
- `CLAUDE.md`, «No inventar» y «La autoridad es el código»: el código de error (`validation.failed`), el campo (`minutes`) y el mensaje son
  los que ya existen. `README.md` y la desviación 11 del spec de la 569 se corrigen para decir lo que hace el código.
- `CLAUDE.md`, «Un caso de uso con texto libre lleva validador aunque el dominio ya valide» y «Ningún status HTTP se arma a mano en un
  handler»: el validador sigue dando el campo antes de cargar; el dominio da su 422 por `IHasFieldErrors`; el mapeo es de
  `src/Api/ApiExceptionHandler.cs`.
- `CLAUDE.md`, «Las APIs se construyen como backend for frontend»: el `PUT` sigue recibiendo el cuerpo entero (la pantalla manda lo que
  tiene) y el motivo de la regla se escribe en el `<summary>` de `TimeEntryWriteRequest`.
- `CLAUDE.md`, «Auditoría y outbox en la misma transacción»: las pruebas afirman `changed_fields` (unitaria) y la fila de auditoría
  (integración), no sólo el status.
- `CLAUDE.md`, «Specs, planes y contratos no piden aprobación» y «Sigue pidiendo la decisión del owner: una decisión de producto»: la
  elección entre A y B es de producto y queda abierta (§ 2). La parte I no espera.
- `CLAUDE.md`, «`docs/estado.md` se actualiza en `develop`, al mergear»: la rama no toca `docs/estado.md` ni `docs/glosario.md`.
- `CLAUDE.md`, «Cómo se escriben los mensajes»: el mensaje visible sigue en español tuteando («Registra entre 1 y 1440 minutos.»); el código
  `validation.failed` y el enum `Timer` no se traducen.
- `CLAUDE.md`, «Edita los `.cs` con la herramienta de edición» y «Un subagente en un worktree arranca con el cwd en el checkout principal»:
  rutas absolutas del worktree y sin mojibake en las tildes.
- `.claude/rules/pruebas-y-entorno-local.md`, «La lógica nueva se prueba con pruebas unitarias»: la regla va en `TimeEntryTests`,
  `TimeEntryWriteValidatorTests` y `ProjectTimeEntriesHandlerTests`. A integración sólo va la prueba que deja la evidencia del `PUT`.
- `.claude/rules/pruebas-y-entorno-local.md`, «Endurecer una regla de dominio rompe las pruebas de integración que arman el cuerpo a mano»:
  la rama A afloja una regla y no endurece ninguna; igual se barren los `PUT` con cuerpo crudo de `ProjectTimeEntriesApiTests` (ninguno
  usa más de 1440).
- `.claude/rules/sql-entre-modulos.md`, `build-y-despliegue.md` (migraciones), `tenancy-y-servicios.md`: no aplican; no hay SQL, migración
  ni tabla nueva.
- `CLAUDE.md`, «IMPORTANTE: el `Up` de una migración nunca borra datos»: no aplica, no hay migración.

## 5. Archivos

**Parte I (pendiente 2), siempre:**

- `src/Modules/Projects/Modules.Projects.Domain/TimeEntry.cs` (modificar): `TimeEntryValues`; `Manual` y `Edit` lo reciben.
- `src/Modules/Projects/Modules.Projects.Domain/Project.cs` (modificar): `LogTime` y `EditTimeEntry` lo reciben; sus `<summary>` nombran
  `TimeEntryValues`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectTimeEntries.cs` (modificar): `LogTimeEntryHandler` y `UpdateTimeEntryHandler`
  arman `TimeEntryValues`.
- Llamadas en pruebas que sólo cambian para compilar (lo que afirman no cambia):
  - `tests/Modules/Projects/Modules.Projects.UnitTests/TimeEntryTests.cs` (las 13 llamadas a `LogTime` y `EditTimeEntry`);
  - `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTimeEntriesHandlerTests.cs` (`StoredEntry`, línea 73);
  - `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTimerHandlerTests.cs` (línea 193);
  - `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectReadsHandlerTests.cs` (líneas 172 y 173);
  - `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectTimePersistenceTests.cs` (líneas 32 y 175);
  - `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsTenantDataPurgerTests.cs` (línea 79).

**Parte II, rama A (si el owner la elige):**

- `src/Modules/Projects/Modules.Projects.Domain/TimeEntry.cs` (modificar): `Edit` con «sin cambios, o entre 1 y 1440»,
  `RequireEditedMinutes`, la constante del mensaje, y los `<summary>` de `MaxManualMinutes` y `Edit`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectTimeEntries.cs` (modificar): `TimeEntryWriteValidator` (tope superior salvo en
  modo edición, mensaje desde la constante, `<summary>`), el helper de validación en modo edición y `UpdateTimeEntryHandler` (lo usa;
  `<summary>` con el orden de errores).
- `src/Modules/Projects/Modules.Projects.Application/ProjectTimeDtos.cs` (modificar): `<summary>` de `TimeEntryWriteRequest` con la regla y
  su motivo.
- `tests/Modules/Projects/Modules.Projects.UnitTests/TimeEntryTests.cs` (modificar): las pruebas de A1.
- `tests/Modules/Projects/Modules.Projects.UnitTests/TimeEntryWriteValidatorTests.cs` (modificar): la prueba de A2.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTimeEntriesHandlerTests.cs` (modificar): las pruebas de A3 y un ayudante que
  guarda un registro `Timer` (por `StartTimer` y `StoryTimer.Stop`).
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectTimeEntriesApiTests.cs` (modificar): la prueba de A3 con su evidencia.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs` (modificar): `StartTimerUrl(OpenedBoard, string key)` y
  `StopTimerUrl`, movidos desde `ProjectTimerApiTests`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectTimerApiTests.cs` (modificar): usa los ayudantes del harness en vez de
  sus `StartUrl` y `StopUrl` privados.
- `README.md` (modificar): en «Proyectos (cronómetro y registro de tiempo)», «Detener», «Registro a mano» y «Orden de los errores».
- `docs/superpowers/specs/2026-12-20-projects-time-tracking-design.md` (modificar): una línea al final de la desviación 11 que remite a este
  spec.

**Parte II, rama B (si el owner la elige):**

- `src/Modules/Projects/Modules.Projects.Domain/TimeEntry.cs` (modificar): `<summary>` de `MaxManualMinutes` y `Edit`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectTimeDtos.cs` (modificar): `<summary>` de `TimeEntryWriteRequest`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectTimeEntries.cs` (modificar): `<summary>` de `TimeEntryWriteValidator`.
- `tests/Modules/Projects/Modules.Projects.UnitTests/TimeEntryTests.cs` (modificar): la prueba de dominio de B1.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTimeEntriesHandlerTests.cs` (modificar): la prueba del handler de B1 y el
  ayudante del registro `Timer`.
- `README.md` (modificar): «Detener» y «Registro a mano».
- Este spec (modificar): `Evidencia: ninguna`.

No cambian: `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`, `ProjectsEndpoints.cs`, `ProjectsRegistration.cs`,
`docs/estado.md`, `docs/glosario.md`.

## 6. Pasos

Un commit por paso (conventional commits en inglés, con la línea `Session:` que pasa quien lanza). RED antes que GREEN, con la salida
literal de los dos; un RED por compilación se evidencia con la salida del build. Las pruebas unitarias se corren filtradas:
`dotnet test tests/Modules/Projects/Modules.Projects.UnitTests --filter "FullyQualifiedName~<Clase>"`. Las de integración, filtradas por
clase y una a la vez: `dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter "FullyQualifiedName~<Clase>"` (en
Windows, más `-e DOCKER_HOST=npipe://./pipe/kiri`). El implementador **no** corre el gate.

**La parte I no depende de la decisión del owner y va primero.** La parte II se hace sólo con la rama que el owner elija en la tarjeta
(`APROBADO` a la rama A, o `CAMBIAR: rama B`); sin respuesta, la tarjeta se bloquea después de la parte I.

**Datos de seed:** los de `ProjectsQuotationSeed` (Walter Trabajador, `Members.Worker`; Lina Líder, `Members.Lead`; Ada Asesora,
`Members.Advisor`; «Portal de pacientes», HU-1). Reloj: unitarias `Now = 2026-12-20T15:00:00Z`, hoy `2026-12-20`; integración
`T0 = 2026-12-20T04:30:00Z` (en Bogotá, `2026-12-19` 23:30) con `MutableTenantClock`.

### Parte I — `TimeEntryValues` (pendiente 2, CA-b)

**Paso 1. Los cuatro métodos reciben `TimeEntryValues`.**

- **Prueba primero:** en `TimeEntryTests`, las llamadas a `project.LogTime(…)` y `project.EditTimeEntry(…)` pasan a la firma nueva
  (`new TimeEntryValues(date, minutes, note)`), con los mismos valores y las mismas afirmaciones. RED: el build falla con `CS1501`/`CS1503`
  (no existe la sobrecarga).
- **Cambio:** `TimeEntryValues` en `TimeEntry.cs`; `TimeEntry.Manual`, `TimeEntry.Edit`, `Project.LogTime` y `Project.EditTimeEntry` lo
  reciben (§ 2); `LogTimeEntryHandler` y `UpdateTimeEntryHandler` lo arman; y las demás llamadas de pruebas de § 5 se actualizan.
- **GREEN:** `TimeEntryTests`, `StoryTimerTests`, `ProjectTimeEntriesHandlerTests`, `ProjectTimerHandlerTests` y
  `ProjectReadsHandlerTests` en verde; el proyecto de integración compila; `ProjectTimeEntriesApiTests` en verde (filtrado).
- Commit: `refactor(projects): group date, minutes and note of a time entry in TimeEntryValues`.

### Parte II, rama A — un valor sin cambios no se vuelve a validar (pendiente 1, CA-a)

**Paso A1. El dominio deja los minutos sin cambios y da 422 con campo si cambian fuera del tope.**

- **Pruebas primero** (en `TimeEntryTests`):
  - `EditingATimerEntryOver1440KeepingItsMinutesOnlyChangesTheNote`: arranca el cronómetro en HU-1 a `Now`, lo detiene a
    `Now.AddMinutes(1500)` con fecha `2026-12-20`; `EditTimeEntry(entry, new TimeEntryValues(2026-12-20, 1500, "Taller largo"), Today, …)`
    devuelve `[Note]`, y quedan `Minutes == 1500`, `Note == "Taller largo"`, `Source == Timer` y `Version == 2`.
  - `EditingTheMinutesOutsideOneTo1440IsValidationFailedOnMinutes` (Theory: el registro `Timer` de 1500 llevado a `1501`, y uno `Manual` de
    90 llevado a `1441`): lanza `ProjectsDomainException` con `Code == "validation.failed"` y
    `FieldErrors["Minutes"] == ["Registra entre 1 y 1440 minutos."]`, y el registro no cambia (`Minutes` y `Version`).
  - `ATimerEntryOver1440CanBeBroughtTo1440`: de 1500 a `1440` devuelve `[Minutes]` y `Minutes == 1440`.
- **RED:** la primera y la segunda fallan con `ArgumentOutOfRangeException` (`RequireManualMinutes`).
- **Cambio:** `TimeEntry.Edit` con `values.Minutes == Minutes ? Minutes : RequireEditedMinutes(values.Minutes)`; `RequireEditedMinutes`
  lanza el `ProjectsDomainException` de § 2; la constante del mensaje; `<summary>` de `Edit` y `MaxManualMinutes`.
- **GREEN:** `TimeEntryTests` y `StoryTimerTests` en verde.
- Commit: `fix(projects): editing a timer entry over 1440 minutes keeps its unchanged minutes`.

**Paso A2. El validador no aplica el tope superior en modo edición.**

- **Prueba primero** (en `TimeEntryWriteValidatorTests`): `InEditModeMinutesOver1440PassButBelowOneAreMarked`: con el contexto en modo
  edición, `1500` es válido y `0` da un solo error en `Minutes` con «Registra entre 1 y 1440 minutos.». `MinutesOutsideOneTo1440AreMarked`
  (sin modo edición, `1441` marcado) no cambia y sigue en verde.
- **RED:** `1500` en modo edición da el error de `Minutes`.
- **Cambio:** la regla de `Minutes` aplica el tope superior sólo sin la clave de modo edición, y el mensaje sale de la constante; el helper
  que arma el contexto en modo edición (calco de `OrderEditsValidation.ValidateAsync`); `<summary>` del validador.
- **GREEN:** `TimeEntryWriteValidatorTests` en verde.
- Commit: `feat(projects): time entry validator skips the upper minutes bound when editing`.

**Paso A3. `PUT` en modo edición: 200 con los minutos del cronómetro (prueba de aceptación y evidencia).**

- **Pruebas primero:**
  - `ProjectTimeEntriesHandlerTests.ATimerEntryOver1440EditsOnlyItsNote`: un registro `Timer` de 1500 de Walter (ayudante nuevo, por
    `StartTimer` y `Stop` con fecha `Yesterday`); `UpdateHandler(Walter, Work)` con `(Yesterday, 1500, "Taller largo")` devuelve la lista con
    `Minutes == 1500` y `TotalMinutes == 1500`, una auditoría `projects.time_entry.updated` con `changed_fields == ["note"]` y un guardado.
  - `ProjectTimeEntriesHandlerTests.ChangingATimerEntryToAnotherValueOver1440IsValidationFailedAfterTheOwnerCheck`: con `(Yesterday, 1501,
    "Taller largo")`, Ada sin `manage` recibe 403 `projects.time_entry.not_owner`, y Walter recibe `ProjectsDomainException`
    `validation.failed` con el campo `Minutes`; en los dos casos, sin auditoría ni guardado y el registro sigue en 1500.
  - `ProjectTimeEntriesApiTests.ATimerEntryOver1440EditsItsNoteWithoutTouchingTheMinutes` (integración): Walter arranca en HU-1 a `T0`, el
    reloj pasa a `T0.AddMinutes(1500)` y detiene (la respuesta trae `minutes == 1500`, `date == "2026-12-19"` y `timeEntryId`). Después:
    - `PUT` con `{date: "2026-12-19", minutes: 1500, note: "Taller largo con el cliente"}` → **200**; el registro de la lista trae
      `minutes == 1500`, `note == "Taller largo con el cliente"`, `source == "Timer"`, `canEdit == true`, y `totalMinutes == 1500`. Deja
      `projects_time_entry_update_timer_note.json`.
    - `PUT` con `minutes: 1501` → **422**, `code == "validation.failed"`, `errors` con la sola clave `minutes`. Deja
      `projects_time_entry_update_timer_minutes_over.json`.
    - `CountAuditEntriesAsync(factory, "projects.time_entry.updated", <timeEntryId>) == 1`.
    Usa `StartTimerUrl` y `StopTimerUrl` del harness, que se mueven en este paso desde `ProjectTimerApiTests` (que pasa a usarlos).
- **RED:** el handler todavía valida sin modo edición: la unitaria recibe `ValidationException` en `Minutes` y la de integración, 422 en el
  primer `PUT`.
- **Cambio:** `UpdateTimeEntryHandler` valida en modo edición; `<summary>` del handler con el orden de errores nuevo del caso «cambia a más
  de 1440».
- **GREEN:** `ProjectTimeEntriesHandlerTests` en verde; `ProjectTimeEntriesApiTests` y `ProjectTimerApiTests` en verde (filtradas, una a la
  vez).
- Commit: `feat(projects): PUT of a timer entry over 1440 minutes changes the note and keeps the minutes`.

Archivos de evidencia esperados en `TestResults/evidencia/` (los deja `ProjectsApiHarness.SendAsync(…, evidenceFile:)`; sólo datos de seed):

| Archivo | Prueba que lo deja |
| --- | --- |
| `projects_time_entry_update_timer_note.json` | `ProjectTimeEntriesApiTests.ATimerEntryOver1440EditsItsNoteWithoutTouchingTheMinutes` |
| `projects_time_entry_update_timer_minutes_over.json` | `ProjectTimeEntriesApiTests.ATimerEntryOver1440EditsItsNoteWithoutTouchingTheMinutes` |

**Paso A4. Documentación.**

- Sin prueba nueva (sólo texto). `<summary>` de `TimeEntryWriteRequest` en `ProjectTimeDtos.cs`: el `PUT` manda el cuerpo entero, y unos
  minutos iguales a los guardados no se validan contra el tope, para que la pantalla pueda corregir la nota de un registro del cronómetro de
  más de 1440 sin inventar minutos.
- `README.md`, «Proyectos (cronómetro y registro de tiempo)»: en «Detener», que el registro del cronómetro se edita sin tocar sus minutos;
  en «Registro a mano», la regla «sin cambios, o entre 1 y 1440» del `PUT`; en «Orden de los errores», que el 422 de minutos cambiados a más
  de 1440 en el `PUT` sale después de `future_date`.
- Spec de la 569, desviación 11: una línea al final, «Corregido por la tarjeta 589 (`docs/superpowers/specs/2026-12-20-registro-cronometro-editar-nota-589-design.md`): unos minutos sin cambios no se vuelven a validar contra el tope».
- Commit: `docs(projects): editing a timer entry over 1440 minutes`.

### Parte II, rama B — la regla es intencional y queda escrita (pendiente 1, CA-a)

**Paso B1. Pruebas que fijan la regla, y la regla escrita.**

- **Pruebas primero:**
  - `TimeEntryTests.EditingATimerEntryOver1440RequiresBringingItTo1440OrLess`: el registro `Timer` de 1500 (cronómetro detenido a
    `Now.AddMinutes(1500)`); `EditTimeEntry` con `(2026-12-20, 1500, "Taller largo")` lanza `ArgumentOutOfRangeException` y el registro no
    cambia; con `(2026-12-20, 1440, "Taller largo")` devuelve `[Minutes, Note]`.
  - `ProjectTimeEntriesHandlerTests.ATimerEntryOver1440CannotKeepItsMinutesWhenEditingTheNote`: el registro `Timer` de 1500 de Walter;
    `UpdateHandler(Walter, Work)` con `(Yesterday, 1500, "Taller largo")` lanza `FluentValidation.ValidationException` con un solo error en
    `Minutes` («Registra entre 1 y 1440 minutos.»), sin auditoría ni guardado, y el registro sigue en 1500.
- **RED:** las dos describen el comportamiento de hoy y pasan al escribirlas. Para probar que muerden, se corre una mutación temporal **sin
  commitear** (en `TimeEntryWriteValidator`, `InclusiveBetween(1, int.MaxValue)`, y en `RequireManualMinutes`, sin el tope superior): las
  dos fallan. Se pega esa salida como RED y se revierte la mutación.
- **Cambio:** `<summary>` de `TimeEntry.MaxManualMinutes` y `TimeEntry.Edit`, de `TimeEntryWriteRequest` y de `TimeEntryWriteValidator`: para
  editar un registro del cronómetro de más de 1440 minutos hay que dejarlo en 1440 o menos, aunque sólo cambie la nota. `README.md`: lo mismo
  en «Detener» y «Registro a mano». Este spec: `Evidencia: ninguna`.
- **GREEN:** `TimeEntryTests` y `ProjectTimeEntriesHandlerTests` en verde.
- Commit: `test(projects): pin that a timer entry over 1440 minutes must be brought to 1440 to be edited`.

### Cobertura de los criterios

- **CA-b:** paso 1 (las cuatro firmas, `TimeEntryTests` y `ProjectTimeEntriesApiTests` en verde).
- **CA-a, rama A:** pasos A1 a A3 (dominio, validador, handler e integración con evidencia) y A4 (texto).
- **CA-a, rama B:** paso B1.

Al cerrar (lo hace la sesión que cierra, no el implementador): en la rama A, el comentario de cierre nombra el cambio de comportamiento del
`PUT` y el orden del 422 (§ 2), y la regla se comenta en la tarjeta [frontend] https://trello.com/c/ZMimDWrk.

## 7. Atajos prohibidos

- Atrapar la `ArgumentOutOfRangeException` del dominio en el handler, o decidir en el handler con `if (entry.Source == TimeEntrySource.Timer)`
  o comparando con los minutos guardados: la regla vive en `TimeEntry.Edit`.
- Quitar o subir el tope (`MaxManualMinutes`) para todos, o quitarlo del `POST`.
- Un segundo validador, un `PATCH`, o `minutes` opcional en el `PUT` (§ 2, descartadas).
- Recortar los minutos al detener, o hacer que la pantalla mande 1440 para poder guardar la nota.
- Dejar el texto «Registra entre 1 y 1440 minutos.» duplicado como literal en el validador y en el dominio.
- Copiar `StartUrl`/`StopUrl` en otra clase de pruebas en vez de moverlos al harness.
- En la parte I: cambiar el orden de las comprobaciones, un mensaje, una excepción o la normalización de la nota; meter `today`/`now` en el
  record; validar o recortar dentro de `TimeEntryValues`.
- En la rama B: commitear las pruebas sin la evidencia de la mutación, o dejar la mutación en el código.
- Las pruebas de la lista base (`atajos.md`, «Pruebas»): un esperado calculado como lo calcula el código (los esperados son literales: 1500,
  1501, `["note"]`, el mensaje), simular clases propias fuera de los bordes (el reloj y los repositorios son los dobles que ya usan las
  pruebas vecinas), o afirmar sólo el status sin la auditoría.
- Editar un `.cs` con `Set-Content`/`Out-File`, o escribir con rutas relativas desde un subagente.

## 8. Lo que queda al criterio del implementador

- El nombre y el lugar de la constante del mensaje (recomendado: una `public const` en `TimeEntry`, junto a `MaxManualMinutes`), el nombre de
  la clave de modo edición y del helper de validación (recomendado: dentro de `ProjectTimeEntries.cs`, como `OrderEditsValidation`), y si la
  regla usa `.When((request, context) => …)` o `.Must((request, minutes, context) => …)`.
- El nombre de `RequireEditedMinutes` y de los ayudantes de las pruebas (el registro `Timer` de la unitaria, `StartTimerUrl`/`StopTimerUrl`).
- Si en `TimeEntryTests` la Theory del paso A1 lleva los dos casos o son dos `Fact`.
- La redacción exacta de los `<summary>` y de los párrafos de `README.md`, siempre que digan lo que hace el código.
- Los nombres de las variables en la parte I (`values`, `entryValues`), sin cambiar nombres públicos fuera de las cuatro firmas.
