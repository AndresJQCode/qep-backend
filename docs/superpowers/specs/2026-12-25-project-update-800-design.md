# 800 - Proyectos: cambiar el nombre y el responsable

- Tarjeta: <https://trello.com/c/u5u1lpRf>. Rebanada 4 de 4.
- Rama: `feat/project-update-800`, desde `develop` `4dad49620`.
- Habilita: <https://trello.com/c/4vrVsg9x> (frontend).

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> [backend] Proyectos: cambiar el nombre y el responsable
>
> Qué y por qué. Un proyecto creado no se puede renombrar ni pasar a otro responsable: no hay ruta de edición. Si esa persona se va, el proyecto
> queda a su nombre y los avisos le siguen llegando.
>
> Contrato:
>
> - `PUT /api/v1/tenants/{tenantId}/projects/{id}`, permiso `projects.manage`, `If-Match`. Cuerpo `{ name, responsibleMemberId }`, los dos
>   obligatorios. Responde el tablero. 422 en `name` con la misma regla de largo que al crear; `projects.project.responsible_not_eligible`; 404
>   `projects.project.not_found`; 412 `concurrency.conflict`; 428 sin `If-Match`.
> - `allowedActions` gana `Update`. También con el proyecto pausado.
>
> Términos: ninguno.
>
> Escenarios: ninguno.
>
> Fuera de esta rebanada: cambiar el cliente y borrar un proyecto.

El contrato lo propuso el agente con la autonomía que dio el owner.

Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesa `4-tablero`
Necesidad: https://trello.com/c/QsZy88pJ
Evidencia: ninguna

Criterios de aceptación (literales; el número es para citarlos):

- (CA-1) Cambia el nombre del proyecto, no el de la cotización.
- (CA-2) El responsable anterior conserva sus historias y sus horas.
- (CA-3) Los avisos siguientes van al responsable nuevo.
- (CA-4) Guardar sin cambios no sube la versión ni deja auditoría.
- (CA-5) La auditoría dice quién cambió qué.

Atajos aprobados por el owner: ninguno.

Decisión del owner (2026-12-25): en esta tarjeta no se corre integración, ni la filtrada. Las pruebas de integración se escriben, compilan y corren en
<https://trello.com/c/lAJvDrRN>. Sin video.

## 2. Diseño

Términos: ninguno nuevo. **Responsable del proyecto** (`ResponsibleMemberId`) ya está en `docs/glosario.md`.

### 2.1 Lo verificado en el código

- `Project.Name` y `Project.ResponsibleMemberId` se escriben sólo en `Project.New`. Son columnas que ya existen: **no hay migración**.
- El nombre del proyecto es del proyecto. El de la cotización vive en `Quotation.ProjectName` y nada los une después de crear.
- Las historias guardan su propio `AssigneeMemberId` y las horas, su `MemberId`. Ninguno se deriva del responsable.
- Un solo aviso va al responsable: el del consumo de horas. `ProjectHoursWriter` lee nombre y responsable con `FindHoursFactsAsync` en el momento de
  guardar, bajo el candado, y los pone en el evento. Los de hito por fecha y de corte van a quienes tienen `projects.billing.manage`, y el del
  cronómetro, a su dueño.
- `ProjectsDbContext` tiene `version` como token de concurrencia y `ProjectsUnitOfWork` traduce el choque a 412.
- `ProjectsUserReferenceProbe` lee el responsable en vivo: quien deja de serlo queda libre por ese lado.

### 2.2 Quién lee el nombre o el responsable

Nadie guarda una copia en otra tabla de Proyectos: no hay nada que actualizar al editar. Lo que cambia con el dato:

| Lector | Qué pasa al editar |
| --- | --- |
| Lista, tablero, cronómetro, horas sin cobrar, `ProjectChargeLabels` (facturación) | Muestran el nombre nuevo |
| Evento y campana de horas, de hito y de corte | Los nuevos llevan el nombre de ese momento; los que ya salieron no cambian |
| PDF y página pública de la prefactura, y su correo | Leen el nombre al armarse: una prefactura ya enviada muestra el nombre nuevo |
| Factura electrónica (`ProjectChargeInvoicing`, Invoicing, Siigo) | Observaciones y vendedor son los de hoy al emitir; lo emitido no cambia |
| Informe de ventas (`OrdersReportSource`, SQL en Bootstrapper) | La venta se cuenta al responsable **de hoy**: las ya facturadas pasan al nuevo (§2.9) |

### 2.3 La ruta

`PUT /api/v1/tenants/{tenantId}/projects/{id}`, política `projects.manage`, `If-Match` con la versión del tablero.

```json
{ "name": "Portal de pacientes 2027", "responsibleMemberId": "01900000-0000-7000-8000-000000000a02" }
```

Responde `200` con `ProjectBoardDto` entero, como pausar. Sin `ETag`: la versión va en el cuerpo, como en las demás rutas del tablero.

Orden de los errores:

1. 403 sin `projects.manage` (política), y 428 `precondition.if_match_required` sin `If-Match` (endpoint).
2. 403 `authorization.denied` si la ruta es de otra empresa, o `tenancy.module_not_enabled`.
3. 422 `validation.failed`, con `errors.name` o `errors.responsibleMemberId`.
4. 404 `projects.project.not_found`.
5. 412 `concurrency.conflict`, también si no habría cambios.
6. 422 `projects.project.responsible_not_eligible`, con `errors.responsibleMemberId`, **sólo si el responsable cambia**.
7. El agregado. Un choque al guardar es 412.

No hay código de error nuevo.

### 2.4 Piezas

**Domain (`P.Domain/Project.cs`)**

- `public enum ProjectEditField { Name, ResponsibleMember }`. El orden es el del contrato.
- `public IReadOnlyList<ProjectEditField> Update(string name, Guid responsibleMemberId, DateTimeOffset now)`: normaliza el nombre con `NormalizeName`
  antes de tocar nada, compara, asigna lo que cambió y llama a `Touch(now)` una sola vez si algo cambió. Devuelve lo que cambió, vacía si nada.
- **No llama a `EnsureNotPaused`.** No es una escritura del tablero: el contrato la admite con el proyecto pausado. El motivo va en el `<summary>`.
- No deja `ProjectStoryActivity`: esa tabla es la actividad de una historia.

**Application (`P.Application`)**

- `UpdateProjectRequest(string? Name, Guid? ResponsibleMemberId)` en `ProjectBoardDtos.cs`, anulable para que un campo ausente sea 422 y no 400.
- `ProjectUpdate.cs`, nuevo:
  - `UpdateProjectValidator`, con `.ProjectName()` y `.ResponsibleMember()` de `ProjectWriteRules`. No repite textos ni topes.
  - `UpdateProjectCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion, UpdateProjectRequest Request) : ICommand<ProjectBoardDto>`.
  - `UpdateProjectHandler`, con el orden de §2.3. Usa `ProjectVersions.Ensure`, no `ProjectBoardWriteGate`, que rechaza un proyecto pausado.
  - `ProjectEditFields.ContractNames`, interno: `name` y `responsibleMemberId`.
- `ProjectsAuditActions.ProjectUpdated = "projects.project.updated"`.
- `ProjectBoardAction.Update` y su lugar en `ProjectBoardActions` (§2.6).

**Api**: `MapPut("/{id:guid}", UpdateAsync)`. **Bootstrapper**: el registro del handler en `ProjectsRegistration`. El validador lo recoge
`AddValidatorsFromAssemblyContaining`.

### 2.5 Sin cambios, nombre y responsable

- **Nombre:** se recortan los espacios de los extremos, como al crear. Los de adentro se conservan. La comparación es ordinal contra lo guardado:
  cambiar sólo mayúsculas o tildes sí es un cambio.
- **Sin cambios (CA-4):** mismo nombre recortado y mismo responsable. Responde `200` con el tablero y la misma versión; no audita ni guarda.
- **Responsable sin permiso que ya estaba:** no se revalida. Es el caso «la persona se fue y quiero renombrar». `UpdateProjectStoryHandler` hace lo mismo
  con el responsable de una historia y `ReplaceProjectTeamHandler`, con quien ya está en el equipo. Volver a ponerlo después de cambiarlo sí se valida.
- **Un responsable inválido no guarda nada,** tampoco el nombre.

### 2.6 `Update` en `allowedActions`

La ve quien tiene `projects.manage`, en los dos estados que existen (`Active` y `Paused`). `projects.work` solo no la ve.

| Permisos | Activo: `allowedActions` | Pausado: `allowedActions` | Pausado: `pausedActions` |
| --- | --- | --- | --- |
| `manage` | `CreateStory`, `CreateEpic`, `RenameEpic`, `AddOptionalPhase`, `Update`, `Pause` | `Update`, `Resume` | `CreateStory`, `CreateEpic`, `RenameEpic`, `AddOptionalPhase` |
| `work` | sin cambios | `[]` | sin cambios |

- `Pause` sigue de última, como dice el contrato del tablero, y `Update` ocupa el mismo lugar relativo antes de `Resume`.
- `pausedActions` es lo que la pantalla dibuja apagado. `Update` está disponible, así que no va ahí. `ByStatus` excluye `Pause` y todo lo que ya
  viene en `whilePaused`; la regla sigue en un solo sitio.
- El detalle de una historia no cambia: `ForStoryAsync` no la ofrece.

**Cruce con `feat/project-schedule-782`** (sin mergear), que agrega `EditSchedule` después de `Resume` y el método `ForSchedule` antes de `ByStatus`.
`Update` va en el enum **entre `AddOptionalPhase` y `Pause`**: así quedan dos líneas sin tocar entre los dos cambios. El valor viaja por nombre y no se
guarda, así que el lugar no rompe nada. Por lo mismo, la ruta, su método y el registro van junto a los de pausar, y no junto a `GET /{id}`, donde la 782
pone los suyos. `ForSchedule` usa `ByStatus` con `whilePaused` vacío: su resultado no cambia. Las dos ramas tocan el snapshot del validador en líneas
separadas.

### 2.7 Auditoría (CA-5)

Una entrada `projects.project.updated` sobre el recurso `project`, en el mismo `SaveChanges`, por `IProjectsAuditPublisher`. El actor es
`executionContext.SubjectId` y `changed_fields` lleva sólo lo que cambió: `["name"]`, `["responsibleMemberId"]` o los dos en ese orden. Van nombres de
campos y no valores, como toda la auditoría del módulo. Quien edita sin membresía activa puede hacerlo, como al crear y pausar.

### 2.8 Avisos (CA-3)

No cambia código. El evento que se decide después de guardar lleva al responsable nuevo. Uno que ya estaba en el outbox, o una campana ya creada, es del
anterior. El umbral que ya se avisó no se repite para el nuevo: `project_hours_notices` es por proyecto, y volverá a avisar en el siguiente cruce.

### 2.9 Decisión de producto pendiente: las ventas ya facturadas

El informe de ventas cuenta cada cobro al responsable del proyecto **hoy**. El spec de la tarjeta 666 (D-3) lo advirtió: «Hoy ninguna ruta cambia el
responsable; si una lo hace después, las ventas pasadas se irían con el responsable nuevo». Esta es esa ruta. Al cambiar el responsable:

- Las ventas ya facturadas salen del ranking y del filtro del anterior y entran a los del nuevo.
- Quien no tiene `reporting.all_advisors.read` deja de ver esas ventas, y el nuevo las empieza a ver.

La tarjeta sólo dice que el anterior conserva historias y horas. **A quién se le cuentan las ventas pasadas lo decide el owner; este spec no lo cierra.**
Mientras responde, el informe queda como está, que es el contrato que el owner aprobó en la 666 («La venta se cuenta al responsable del proyecto»). La
alternativa, recomendada si el ranking se usa para comisiones, es congelar el responsable en el cobro al facturar: una columna en `project_charges` y otra
fuente en `OrdersReportSource`, en su propia tarjeta. No es del todo reversible: el responsable anterior no queda guardado (la auditoría sólo lleva el
nombre del campo), así que congelarlo más tarde no recupera los cambios ya hechos. Por eso conviene la respuesta antes de llevar esta ruta a `main`. No
impide implementar: ninguna pieza de este spec cambia con la respuesta.

### 2.10 `tests/ArchitectureTests`

La regla del repo pide validador para el texto libre, y todo validador nuevo entra al snapshot. `ValidationErrorKeys.snapshot.txt` gana exactamente estas dos
líneas, entre `UpdateProjectStoryValidator | criteria[] ChildRules | text` y `VoidClientPurchaseOrderValidator | . | reason`:

```text
Modules.Projects.Application.UpdateProjectValidator | . | name
Modules.Projects.Application.UpdateProjectValidator | . | responsibleMemberId
```

`test-feature.ps1 -DryRun` avisará «Requiere autorización del owner: cambió una prueba de arquitectura», y en estas tarjetas ese aviso frena el merge. Sólo
se agregan líneas; ninguna regla se afloja. Quien cierre la rama pide esa autorización.

### 2.11 Desviaciones del contrato

Ninguna. El contrato no dice si se revalida un responsable que no cambia ni si `Update` entra en `pausedActions`: son las decisiones de abajo.

### 2.12 Decisiones tomadas

Decisión tomada: el responsable se valida sólo si cambia; alternativa: validarlo siempre, y entonces no se puede renombrar un proyecto cuyo responsable se fue sin cambiarlo a la vez; se deshace con: quitar la condición en `UpdateProjectHandler`.

Decisión tomada: guardar sin cambios con una versión vieja responde 412; alternativa: responder 200 sin mirar la versión; se deshace con: mover `ProjectVersions.Ensure` después de comparar.

Decisión tomada: el nombre se compara recortado y de forma ordinal; alternativa: ignorar mayúsculas, y entonces no se podría corregir «portal» a «Portal»; se deshace con: cambiar la comparación en `Project.Update`.

Decisión tomada: `Update` no viaja en `pausedActions`, porque con el proyecto pausado ya está permitida; alternativa: que salga en las dos listas; se deshace con: quitar la exclusión en `ProjectBoardActions.ByStatus`.

Decisión tomada: `Update` va antes de `Pause` y de `Resume` en las listas y entre `AddOptionalPhase` y `Pause` en el enum; alternativa: al final; se deshace con: mover la línea.

Decisión tomada: la auditoría lleva los nombres de los campos y no los valores; alternativa: guardar también el valor anterior, que ninguna auditoría del módulo hace; se deshace con: ampliar `IProjectsAuditPublisher`.

Decisión tomada: `ProjectWriteRules.ProjectName()` rechaza el carácter NUL con `WithoutNullCharacter`, como los motivos y las notas, y así las tres rutas que lo usan (las dos altas y esta) dan 422 en `name` y no 500; alternativa: dejarlo para otra tarjeta con la ruta nueva dando 500; se deshace con: quitar esa llamada.

### 2.13 Descartadas

- **El camino corto:** reutilizar `CreateBlankProjectValidator` o validar a mano en el handler para no tocar el snapshot. Rompe la regla del validador y esconde
  el aviso que el owner pidió ver.
- `PATCH` o dos rutas, una por campo: el contrato pide un `PUT` con los dos.
- `Project.Rename` y `Project.ChangeResponsible` por separado: subirían la versión dos veces en un guardado.
- Pasar por `ProjectBoardWriteGate`: responde 422 `paused`.
- Reasignar las historias del responsable anterior: contradice CA-2.
- Cambiar el nombre en la cotización por un puerto: contradice CA-1.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| `Project.Update` y `ProjectEditField` | `P.Domain/Project.cs`, `EditStory`; `P.Domain/ProjectStory.cs`, `StoryEditField` |
| `UpdateProjectRequest` | `P.Application/ProjectBoardDtos.cs`, `CreateBlankProjectRequest` |
| `UpdateProjectValidator` | `P.Application/BlankProjects.cs`, `CreateBlankProjectValidator` |
| `UpdateProjectHandler` | `P.Application/ProjectBoardWrites.cs`, `RenameProjectEpicHandler`; sin compuerta, `P.Application/ProjectPause.cs` |
| Validar al responsable sólo si cambia | `P.Application/ProjectStories.cs`, `UpdateProjectStoryHandler` |
| `ProjectEditFields.ContractNames` | `P.Application/ProjectStories.cs`, `ProjectStoryEditFields` |
| La ruta | `P.Api/ProjectsEndpoints.cs`, `RenameEpicAsync` y su `MapPut` |
| Pruebas del handler | `T.UnitTests/ProjectPauseHandlerTests.cs` |
| Pruebas del validador | `T.UnitTests/CreateBlankProjectValidatorTests.cs` |
| Prueba de la ruta sin host | `T.UnitTests/ProjectsRoutesTests.cs` |
| Pruebas HTTP | `T.IntegrationTests/ProjectEpicsApiTests.cs` y `ProjectPauseApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar.
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO; 403 y nunca 404 entre empresas; texto libre con validador; auditoría
  en la misma transacción.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación», excepción de las tarjetas de Proyectos: sin integración; «Requiere autorización del owner» frena.
- `CLAUDE.md`, «Ejecución de planes: por bloques».
- `.claude/rules/projects.md`: la auditoría lleva sólo nombres de campos; el tablero no muestra dinero; las horas y sus avisos pasan por
  `ProjectHoursWriter`.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva va en unitarias; el host con Postgres, sólo para el HTTP y la base.
- `.claude/rules/sql-entre-modulos.md`: `OrdersReportSource` lee `projects.projects.responsible_member_id`. No se renombra ninguna columna.

## 5. Archivos

**Crear**

- `P.Application/ProjectUpdate.cs`: validador, comando, handler y los nombres de campos del contrato.
- `T.UnitTests/UpdateProjectValidatorTests.cs`: nombre y responsable obligatorios y el tope de 200.
- `T.UnitTests/UpdateProjectHandlerTests.cs`: orden de errores, sin cambios, auditoría, pausa y avisos.
- `T.IntegrationTests/ProjectUpdateApiTests.cs`: el contrato por HTTP. Se escribe y compila; no se corre acá.

**Modificar en `src`**

- `P.Domain/Project.cs`: `ProjectEditField`, `Update` y una frase en el `<summary>` de la clase.
- `P.Application/ProjectBoardDtos.cs`: `UpdateProjectRequest` y los comentarios de `AllowedActions` y `PausedActions`.
- `P.Application/ProjectStories.cs`: `ProjectBoardAction.Update`, `ForBoard`, `ByStatus` y el `<summary>`.
- `P.Application/ProjectWriteRules.cs`: `ProjectName()` rechaza el carácter NUL (prueba también en `T.UnitTests/CreateBlankProjectValidatorTests.cs`).
- `P.Application/ProjectsAuditActions.cs`: `ProjectUpdated`.
- `P.Api/ProjectsEndpoints.cs`: la ruta y `UpdateAsync`, justo antes de `pause`.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: el handler, justo antes del de pausar.

**Modificar en pruebas**

- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: las dos líneas de §2.10.
- `T.UnitTests/ProjectTests.cs`: `Project.Update`.
- `T.UnitTests/ProjectsRoutesTests.cs`: la ruta, su política y sus respuestas.
- `T.UnitTests/ProjectsTestDoubles.cs`: `FakeProjectsAuditPublisher` anota también el actor, en una lista `Actors` paralela a `Entries`.
- `T.UnitTests/ProjectReadsHandlerTests.cs`: las listas de `TheBoardOfAnActiveProjectHasNoPauseAndOffersPause`,
  `ThePausedBoardShowsWhoAndWhenAndOffersOnlyResume` (pasa a `ThePausedBoardShowsWhoAndWhenAndOffersUpdateAndResume`) y
  `ThePausedBoardListsWhatEachCallerCouldDoOnceResumed`.
- `T.UnitTests/ProjectPauseHandlerTests.cs`: `PausingSavesAuditsAndReturnsThePausedBoard` y
  `PausingReturnsTheBoardWithWhatTheCallerCouldDoOnceResumed`.
- Las listas literales de acciones en `T.IntegrationTests`: `ProjectPauseApiTests.cs` (cuatro: tres `["Resume"]` y la de reanudar),
  `ProjectOptionalPhasesApiTests.cs` (una), `ProjectsBlankApiTests.cs` (dos), `ProjectsFromQuotationApiTests.cs` (una) y `ProjectsReadApiTests.cs` (tres).

**Documentos**

- `README.md`: una sección «Proyectos (cambiar el nombre y el responsable)» después de la de pausar; en la de pausar, qué ofrece `Paused` ahora; en la de cobros
  del informe de ventas, que cambiar el responsable mueve las ventas ya facturadas.
- `.claude/rules/projects.md`: una viñeta, después de la de `projects.project.customer_not_found` y no al final, donde escribe la 782.

`docs/estado.md` no se toca en la rama. `docs/glosario.md` no cambia.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Los esperados son literales.

### Bloque A: la regla, el caso de uso y la ruta

1. **El agregado (CA-1, CA-2, CA-4).** En `ProjectTests`:
   - `UpdatingChangesTheNameAndTheResponsibleAndBumpsTheVersionOnce`: sobre `CreateWithCleanActivity()`, `Update("  Portal 2027  ", otro, later)` devuelve
     `[Name, ResponsibleMember]`; el nombre es `Portal 2027`, la versión sube en 1 y `UpdatedAt` es `later`. `QuotationId`, `QuotationNumber`, `QuotedScope`,
     `CustomerName` y las historias, con el responsable de cada una, quedan iguales, y `PullActivity()` viene vacía. Antes se asigna una historia a
     `Responsible` con `EditStory` y se vacía la actividad: la historia sigue suya.
   - `UpdatingOneFieldReturnsOnlyThatField`: sólo nombre → `[Name]`; sólo responsable → `[ResponsibleMember]`; `portal de pacientes` (sólo cambian las
     mayúsculas) → `[Name]`.
   - `UpdatingWithTheSameValuesChangesNothing`: `"  Portal de pacientes  "` y el mismo responsable → vacía, versión 1 y `UpdatedAt` sin cambio.
   - `APausedProjectCanBeUpdated`: pausado, cambia y sigue `Paused`, con `PausedAt` y `PausedByMemberId` intactos.
   - `AnInvalidNameIsRejectedBeforeTouchingAnything`: `""` y 201 caracteres con otro responsable → `ArgumentException`; el responsable y la versión no cambian.

   Cambio: `ProjectEditField` y `Project.Update`.

2. **El validador.** `UpdateProjectValidatorTests`:
   - `ANameThatIsMissingOrBlankFailsOnName`, teoría con `null`, `""` y `"   "` → `("Name", "Escribe el nombre del proyecto.")`.
   - `ANameOf201CharactersFailsOnNameAndOneOf200Passes`: el mismo texto que al crear, y 200 con espacios a los lados pasa.
   - `AMissingOrEmptyResponsibleFailsOnResponsibleMemberId`: `null` y `Guid.Empty` → `("ResponsibleMemberId", "Elige el responsable del proyecto.")`.

   - `ANameWithANullCharacterFailsOnName`: `"Por\0tal"` → un error en `Name`, con el texto que ya usan las otras reglas del módulo. El mismo caso en
     `CreateBlankProjectValidatorTests`.

   Cambio: `UpdateProjectRequest`, `UpdateProjectValidator` y `WithoutNullCharacter` en `ProjectWriteRules.ProjectName()`. Después, `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey` sale roja y nombra las dos
   líneas de §2.10; se agregan a mano al snapshot y queda en verde, en este mismo commit.

3. **El caso de uso (CA-1 a CA-5).** `UpdateProjectHandlerTests`, con los dobles que ya existen, el validador y el compositor de verdad:
   - `UpdatingSavesAuditsAndReturnsTheBoard`: el tablero trae el nombre y `responsibleName` nuevos, `Version` 2 y el mismo `QuotationNumber`; un guardado;
     una entrada `(Tenant, "projects.project.updated", "project", id, "success")` con `["name", "responsibleMemberId"]` y el `SubjectId` de quien llama en
     `Actors`.
   - `TheAuditNamesOnlyWhatChanged`: teoría, sólo nombre → `["name"]`; sólo responsable → `["responsibleMemberId"]`.
   - `SavingWithoutChangesNeitherAuditsNorSaves`: mismo responsable y nombre con espacios a los lados → `Version` 1, sin auditoría y 0 guardados.
   - `RenamingKeepsAResponsibleWhoCanNoLongerWork`: el responsable no está en `Eligible` → guarda y conserva el responsable.
   - `ANewResponsibleWhoCannotWorkIsNotEligibleAndNothingChanges`: con nombre nuevo → `projects.project.responsible_not_eligible`, clave
     `ResponsibleMemberId`; el nombre guardado es el de antes, sin auditoría ni guardado.
   - `APausedProjectIsUpdatedAndStaysPaused`: `Status` `Paused` y versión siguiente.
   - `TheErrorsComeInTheOrderOfTheContract`: sin `projects.manage` → 403 `authorization.denied`; otra empresa → el mismo; nombre vacío en un id que no existe →
     `ValidationException`; id que no existe → 404 `projects.project.not_found`; versión vieja con responsable no elegible → 412 `concurrency.conflict`;
     versión vieja sin cambios → 412. En todos, 0 guardados.
   - `TheNextHoursNoticeGoesToTheNewResponsible`: 1920 minutos estimados y 1440 registrados; se cambian nombre y responsable con el handler y después
     `TestHoursWriter` guarda → el único evento lleva el nombre y el responsable nuevos (CA-3). El registro sigue con el `MemberId` del anterior (CA-2).
     Las dos últimas afirmaciones pasan apenas existe el handler: fijan que nadie copie el responsable.

   `CompositionRootTests.EveryCommandAndQueryHasItsHandlerRegistered` sale roja con `UpdateProjectCommand` hasta registrarlo.

   Cambio: `UpdateProjectCommand`, `UpdateProjectHandler`, `ProjectEditFields`, `ProjectsAuditActions.ProjectUpdated`, el registro y `Actors` en el doble.

4. **La ruta.** `ProjectsRoutesTests.TheUpdateRouteDeclaresItsPolicyAndItsAnswers`: existe `PUT /{id:guid}`, con la política `projects.manage` y las
   respuestas 200, 403, 404, 412, 422 y 428. La prueba que exige el 412 en toda escritura sigue verde.

   Cambio: `MapPut` y
   `UpdateAsync(Guid tenantId, Guid id, UpdateProjectRequest request, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken)`,
   con `RequireVersion(httpContext)`.

### Bloque B: la acción, el contrato por HTTP y los documentos

5. **`Update` en el tablero.** Se cambian primero los esperados de `ProjectReadsHandlerTests` y `ProjectPauseHandlerTests` con la tabla de §2.6:
   - Con todos los permisos y activo: `MoveStory`, `EditStory`, `LogTime`, `CreateStory`, `CreateEpic`, `RenameEpic`, `AddOptionalPhase`, `Update`, `Pause`.
   - Pausado con `manage`: `["Update", "Resume"]`; con sólo `work` o sólo `read`: `[]`.
   - `PausedActions` se queda **como está hoy**: esas afirmaciones no se tocan y fallan si `Update` se cuela.

   Cambio: el enum, `ForBoard` (la agrega a `active` antes de `Pause` y a `resume` antes de `Resume`) y `ByStatus`. En el mismo commit, las listas literales de
   integración de la sección 5 y los comentarios de `ProjectBoardDto`.

6. **El contrato por HTTP.** `ProjectUpdateApiTests`, sobre `OpenedBoard` (el responsable es Walter). El RED y el GREEN de comportamiento ya los dieron las
   unitarias; acá la evidencia es que compila, y la corrida queda para la tarjeta 809.
   - `TheProjectIsRenamedAndHandedOverAndTheQuotationKeepsItsName`: Walter tiene `HU-1` asignada y 60 minutos. `PUT` con «Portal de pacientes 2027» y Lina →
     200, versión siguiente, nombre y `responsibleName` nuevos. `GET /projects` los muestra; el detalle de la cotización conserva «Portal de pacientes»;
     `HU-1` sigue de Walter, con sus 60 minutos. Hay una entrada `projects.project.updated` del proyecto, y su actor y sus campos se leen de `audit.entries`
     (CA-1, CA-2, CA-5).
   - `SavingTheSameValuesKeepsTheVersionAndLeavesNoAudit` (CA-4).
   - `ThePausedProjectOffersUpdateAndAcceptsIt`.
   - `TheErrorsOfTheContract`: nombre vacío, de 201 y cuerpo `{}` → 422 `validation.failed` con sus claves; Ada y Sara (sin permiso y suspendida) → 422
     `responsible_not_eligible` en `responsibleMemberId`; id que no existe → 404; versión vieja → 412; sin `If-Match` → 428.
   - `RenamingWorksWhenTheResponsibleLostTheirMembership`: la membresía de Walter pasa a `Suspended` por SQL; renombrar da 200 y conserva a Walter.
   - `OnlyAManagerOfTheCompanyUpdatesIt`: `work` y `read` → 403; otra empresa → 403 `authorization.denied`, nunca 404; módulo apagado → 403
     `tenancy.module_not_enabled`.
   - `TheNextNoticeReachesTheNewResponsible`: después del cambio, registrar horas hasta 1440 deja el evento con el id de Lina (CA-3), leído con
     `ProjectsWorkerTestSupport.OutboxPayloadsAsync`. Pide el reloj fijo de `ProjectHoursApiTests`.

7. **Cierre,** en un commit `docs:`. README y la viñeta de `projects.md`, que dice: `Project.Update` no llama a `EnsureNotPaused` a propósito; el responsable se
   valida sólo si cambia; nadie copia el nombre ni el responsable en otra tabla, y quien lo haga tiene que decidir qué pasa al cambiarlo; el informe de ventas
   sigue al responsable de hoy.

   Después corren completos `Modules.Projects.UnitTests`, `Bootstrapper.UnitTests` y `ArchitectureTests`, compila `Modules.Projects.IntegrationTests` y se corre
   `.\scripts\test-feature.ps1 -DryRun`. **No se corre integración.**

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 3, 6 |
| CA-2 | 1, 3, 6 |
| CA-3 | 3, 6 |
| CA-4 | 1, 3, 6 |
| CA-5 | 3, 6 |

## 7. Atajos prohibidos

- Evitar el snapshot reutilizando el validador de otra petición, validando a mano o excluyendo el validador en `ValidationErrorKeyTests`.
- Repetir en el validador el tope, los textos o la regla del responsable en vez de usar `ProjectWriteRules`.
- Llamar a `EnsureNotPaused` o a `ProjectBoardWriteGate`, o reanudar para editar.
- Decidir «sin cambios» en el handler en vez de en el agregado, o comparar el nombre sin recortar.
- Validar siempre al responsable, o no validarlo nunca.
- Reasignar historias, horas, equipo o cronómetros al responsable nuevo.
- Escribir en la cotización, o tocar `OrdersReportSource` sin la respuesta del owner (§2.9).
- Auditar siempre los dos campos, o auditar un guardado sin cambios.
- Poner la excepción de `Update` en `pausedActions` en el composer o en un handler: va en `ByStatus`.
- Cambiar las afirmaciones de `PausedActions` para que pase, o correr integración para tener un GREEN.

## 8. Lo que queda al criterio del implementador

- Los nombres de los ayudantes privados y de prueba.
- Si los casos de orden de errores van en una teoría o en pruebas separadas, mientras no falte ninguno.
- Cómo lee la prueba de integración el actor y los campos de `audit.entries`.
- El texto de los comentarios, del README y de la viñeta, mientras digan lo de §2.

Risk: bajo. Es una ruta nueva sin migración, sobre columnas que ya existen. Lo que toca a lo existente son las listas de `allowedActions`, que gana un valor, y el informe de ventas, que ahora puede cambiar de vendedor (§2.9).
