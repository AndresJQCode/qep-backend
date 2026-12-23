# Proyectos en blanco: guardar el tipo de servicio de cada historia

Tarjeta 643 (Trello, `[backend]`): <https://trello.com/c/ZL60PV3B>. Rebanada 6 de 21. Rama `feature/blank-story-service-type-643`, desde
`develop` `1774e8dbc`.

Risk: medio. Cambia el contrato de dos rutas en uso: en un proyecto en blanco, un tipo inventado que hoy se ignora pasa a ser 422, y crear sin tipo
en una empresa sin tipo por defecto también. Es lo que aprobó el owner. No hay migración ni se reescribe ninguna historia.

## 1. Qué y por qué

Copia literal de la tarjeta:

> **Qué y por qué.** El tipo de servicio define el IVA de las horas. En un proyecto con cotización ya se guarda; en uno en blanco se descarta, y sin
> él sus horas no se pueden cobrar. Necesidad: https://trello.com/c/fU1UAO7s. Rebanada 6 de 21.
>
> **Prototipo:** https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 8 (Tablero).
>
> **Contrato aprobado por el owner (2026-12-22, https://trello.com/c/fU1UAO7s):** bajo `/api/v1/tenants/{tenantId}`.
> - `POST /projects/{id}/stories` (ya existe, cambia): en un proyecto en blanco guarda `serviceTypeId`. Si falta, toma el tipo por defecto de la
>   configuración; si no hay ninguno, 422 `projects.story.service_type_required` (ya existe).
> - `PUT /projects/{id}/stories/{storyId}` (ya existe, cambia): acepta `serviceTypeId` opcional para completar las historias que no lo tienen;
>   ausente o `null` = no cambia. Una historia del alcance cotizado que ya lo tiene responde 422 `projects.story.from_quoted_scope` (ya existe).
> - `projects.story.service_type_not_found` (ya existe) no cambia.
> - Lo que no cambia: un proyecto con cotización, donde el tipo ya es obligatorio.
>
> **Verificado en el código (develop):** `Project.AddStory` descarta el tipo en un proyecto en blanco y `CreateProjectStoryHandler` lo ignora
> (`ProjectBoardWrites.cs`); `UpdateProjectStoryRequest` no lo trae. `ServiceTypeDto` ya tiene `isDefault`. Los tres códigos de error están en
> `ProjectsErrorCodes.cs`.
>
> **Términos:** ninguno
>
> **Criterios de aceptación:**
> - Una historia nueva en un proyecto en blanco guarda el tipo enviado, o el de la configuración si no se envía.
> - El frontend viejo, que no lo envía, sigue creando historias.
> - Una historia vieja sin tipo sigue abriendo, y se puede completar.
> - Un tipo de otro tenant se rechaza.
>
> **Fuera de esta rebanada:** cobrar las horas (9).
>
> **Habilita:** https://trello.com/c/Uy7WKayB. **Decisiones pendientes del owner:** ninguna.

En los pasos, los criterios se citan en ese orden como CA-1 a CA-4.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 8 (Tablero)

Necesidad: https://trello.com/c/fU1UAO7s

Evidencia: API

## 2. Diseño

### Lo que ya existe

- La columna `projects.project_stories.service_type_id` es `uuid` anulable desde `AddProjects`, sin FK ni `CHECK`. **No hace falta migración**, y
  las historias viejas se quedan en `null`.
- `Project.AddStory` es el único que crea historias agregadas, y sólo lo llama `CreateProjectStoryHandler`. El alta en blanco
  (`Project.CreateBlank`) nace sin historias y ninguna siembra del producto las crea. `CreateFromQuotation` y `AddOptionalPhase` usan
  `ProjectStory.FromItem`, que copia el tipo del ítem: no cambian.
- El tipo por defecto **puede no existir**, y **no puede estar archivado**: `ServiceType.Archive` lo desmarca, `MarkDefault` rechaza uno archivado y
  `IX_service_types_tenant_default` deja uno por empresa. `IServiceTypeRepository` ya trae `FindAsync` y `FindDefaultAsync`, los dos filtrados por
  empresa. `IProjectServiceTypeDirectory` es el puerto de Cotizaciones hacia Proyectos: aquí no se usa ni cambia.
- **Hay historias del alcance cotizado sin tipo, y son normales.** Una cotización con `ProjectPricing.DefaultServiceTypeId` se aprueba con ítems en
  `null` (`Quotation`, los huecos `ServiceTypeMissing` sólo se miran sin ese valor), y `ProjectsQuotationSource` copia el del ítem, no el efectivo.
- `EditStory` devuelve los campos que cambiaron. Con la lista vacía no sube la versión, no deja actividad, no audita y no guarda.
- El tablero (`ProjectBoardDto`) no lleva el tipo de cada historia; el detalle sí (`serviceTypeId`, `serviceTypeName`). El tablero no cambia.

### Piezas

| Capa | Pieza | Qué hace |
| --- | --- | --- |
| Domain | `Project.AddStory` | Exige el tipo en todo proyecto y guarda el que recibe. `OutOfScope` sigue saliendo de `QuotationId` |
| Domain | `Project.EnsureStoryAcceptsServiceType(Guid storyId, Guid? serviceTypeId)` (nuevo, público) | Lanza 422 `from_quoted_scope` si la historia es del alcance cotizado, ya tiene tipo y llega otro distinto |
| Domain | `StoryEdit.ServiceTypeId`, `StoryEditField.ServiceType`, `ProjectStory.Edit` | El tipo es un campo más de la edición; `null` conserva el guardado |
| Application | `ProjectStoryServiceTypes.EnsureUsableAsync` (nuevo, `internal static`) | El 422 `service_type_not_found` que hoy está en línea en el alta, extraído para que lo usen las dos rutas |
| Application | `CreateProjectStoryHandler` | Busca el tipo enviado en cualquier proyecto; sin él, en uno en blanco, toma el de por defecto |
| Application | `UpdateProjectStoryRequest`, su validador y `UpdateProjectStoryHandler` | Aceptan `serviceTypeId` y lo buscan sólo si cambia |
| Application | `ProjectStoryDetailComposer` | Muestra también el tipo que se le completó a una historia cotizada cuyo ítem no traía |

### Crear (`POST`)

El orden de hoy no cambia: permiso, validador, membresía, 404, 412, 422 `paused`, tipo, agregado (épica, tipo requerido).

1. Con `serviceTypeId`: `EnsureUsableAsync`, sea cual sea el proyecto. De otra empresa, inexistente o archivado es `service_type_not_found`.
2. Sin él, y sólo si `project.QuotationId is null`: `(await serviceTypes.FindDefaultAsync(...))?.Id`.
3. `project.AddStory(...)` con lo que resulte. Si sigue en `null`, el agregado lanza `service_type_required` en `ServiceTypeId`.

Quien elige el valor por defecto es Application, porque hay que leerlo de un puerto; que el tipo sea obligatorio lo decide el agregado, en un solo
sitio. Un proyecto con cotización y sin tipo sigue en 422 aunque la empresa tenga uno por defecto. La auditoría ya agrega `serviceTypeId` cuando la
historia quedó con tipo, así que también cubre el de por defecto.

### Completar (`PUT`)

Orden: permiso, validador, membresía, 404, 412, `paused`, responsable, **alcance cotizado, tipo**, agregado (épica y el resto).

`EnsureStoryAcceptsServiceType` se llama en el handler y otra vez al empezar `EditStory`, como ya pasa con `EnsureNotPaused`: el agregado es la regla
y el handler la anticipa para que una historia cotizada responda `from_quoted_scope` y no `service_type_not_found`. `EnsureUsableAsync` corre sólo si
el id es distinto del guardado. `EditStory` valida épica y alcance **antes de tocar nada**.

El campo cambiado se audita como `serviceTypeId`, el último de la lista, y deja una fila `Edited`. La versión del proyecto sube una vez.

### Detalle (`GET`, y la respuesta de las dos escrituras)

Hoy `serviceTypeId` va `null` en toda historia con ítem cotizado, porque su tipo está en `quotedItem.serviceTypeName`. Si el ítem no traía tipo, al
completarla la pantalla recibiría un 200 sin ver lo que guardó. La regla pasa a ser: `serviceTypeId` y `serviceTypeName` llevan el tipo de la
historia **salvo que ya venga en el ítem cotizado**. `quotedItem` no cambia nunca: es la foto del alcance aprobado.

### Interpretaciones del contrato

- **I-1. Historia que no es del alcance cotizado y ya tiene tipo, recibe otro:** se cambia. Vale en un proyecto en blanco y en una agregada fuera del
  alcance. El contrato sólo rechaza las del alcance cotizado, y así se corrige un tipo por defecto equivocado.
- **I-2. Historia del alcance cotizado que reenvía el mismo tipo:** no es un cambio, y responde 200. Es el criterio de `EditStory` con el responsable
  y la épica, y permite que un formulario mande de vuelta todo lo que leyó. Otro tipo distinto es 422 `from_quoted_scope`.
- **I-3. Historia del alcance cotizado sin tipo:** se completa una vez. Desde ahí «ya lo tiene», y otro distinto es 422.
- **I-4. «Del alcance cotizado» es `SourceItemId` con valor**, lo mismo que mira el detalle. Incluye las de una fase opcional agregada después.
- **I-5. `Guid.Empty`:** 422 `validation.failed` con `errors.serviceTypeId`, en las dos rutas. En el `POST` ya es así.
- **I-6. Tipo archivado:** nuevo, es `service_type_not_found`; ya guardado y reenviado, no se busca y no impide guardar el resto.
- **I-7. Tipo por defecto archivado:** no puede pasar (arriba). Si se archiva el de por defecto, la empresa queda sin ninguno y crear sin tipo es
  `service_type_required`. No se elige otro ni «el único que hay».
- **I-8. `PUT` sin tipo sobre una historia sin tipo:** guarda y la deja sin tipo. No pone el de por defecto ni exige uno: ausente es «no cambia», y el
  frontend viejo sigue editando. Un tipo no se puede quitar.
- **I-9. El 422 `from_quoted_scope` del `PUT` lleva `errors.serviceTypeId`** para que el formulario marque el campo. El del `DELETE` sigue sin mapa.
- **I-10. Permiso:** completar pide `projects.work`, el del `PUT`. El contrato no pide otro.

Desviaciones del contrato: ninguna. Decisión abierta para el owner: ninguna.

Para la rebanada 9: una historia cotizada con el tipo en `null` tiene un tipo efectivo en la cotización, su `DefaultServiceTypeId`. Aquí no se copia
ni se rellena; se comenta en la tarjeta al cerrar.

### Migración y despliegue

No hay migración ni relleno. Un pod viejo durante el rollout sigue ignorando el tipo en blanco; esa historia queda sin tipo y se completa después.

### Alternativas descartadas

- **Camino corto: quitar el `fromQuotation ?` de `AddStory` y copiar en el `PUT` el bloque de búsqueda del alta.** Duplica el 422 y su texto.
- **Elegir el tipo por defecto en `AddStory`.** El agregado no lee puertos, y pasarle dos ids para que escoja le da un dato que no es suyo.
- **Que el agregado sólo exija el tipo con cotización y el handler lo exija en blanco.** Deja la misma regla en dos capas.
- **Una migración que rellene las viejas con el tipo por defecto.** El contrato las deja completar a mano, y fijaría un IVA que nadie eligió.
- **422 también al reenviar el mismo tipo.** Rompe un formulario que reenvía lo leído en una historia cotizada recién completada.
- **Mostrar `serviceTypeId` en todas las historias cotizadas.** Cambia lo que hoy lee la pantalla sin que el contrato lo pida.
- **Una ruta o un código de error nuevos para completar el tipo.** El contrato usa el `PUT` y los tres códigos que existen.

## 3. Código a imitar

Rutas desde la raíz del repo; `P` es `src/Modules/Projects` y `T` es `tests/Modules/Projects`.

| Pieza nueva | Se imita de |
| --- | --- |
| `Project.EnsureStoryAcceptsServiceType` | `EnsureNotPaused` (público, anticipado por Application) y el 422 con campo de `MoveStory`, en `P/Modules.Projects.Domain/Project.cs` |
| `StoryEdit.ServiceTypeId` y su rama en `Edit` | La rama de `EpicId` en `P/Modules.Projects.Domain/ProjectStory.cs` |
| `ProjectStoryServiceTypes` | `P/Modules.Projects.Application/ProjectStoryLoader.cs` (ayudante `internal static` de los handlers de historias) |
| Buscar sólo si cambia | El responsable, en `UpdateProjectStoryHandler`, `P/Modules.Projects.Application/ProjectStories.cs` |
| `Guid? ServiceTypeId = null` al final del request | `OrderPaymentProofRequest`, en `src/Modules/Quotations/Modules.Quotations.Application/OrdersDtos.cs` |
| Regla del validador | `CreateProjectStoryValidator`, en `P/Modules.Projects.Application/ProjectBoardWrites.cs` |
| Pruebas de API y evidencia | `T/Modules.Projects.IntegrationTests/ProjectStoryAddDeleteApiTests.cs` |
| Tipo de otra empresa en una prueba | `T/Modules.Projects.IntegrationTests/ServiceTypesApiTests.cs`, la prueba del código de Siigo |

## 4. Reglas del repo que aplican

- `CLAUDE.md`:
  - TDD con evidencia literal; no inventar códigos; el dominio da el código y el validador, el campo.
  - APIs como backend for frontend, con el motivo escrito en el DTO.
  - Aislamiento de empresa: todo método de repositorio recibe `tenantId`. La ruta de otra empresa sigue en 403; un **id de tipo** de otra empresa en el
    cuerpo es 422 `service_type_not_found`, igual que uno inventado, y no confirma que exista.
  - Auditoría en el mismo `SaveChanges`. Los `.cs` se editan con la herramienta de edición. `docs/estado.md` no se toca en la rama.
- `.claude/rules/projects.md`: el 422 marca el campo que el formulario tiene. El tablero no muestra dinero: esta tarjeta no le agrega nada.
- `.claude/rules/pruebas-y-entorno-local.md`: el harness y los contenedores de las pruebas de integración.
- `.claude/rules/sql-entre-modulos.md`: no aplica en la práctica; no se renombra ni se lee ninguna columna de otro módulo.
- `docs/glosario.md`: **Historia**, **Tipo de servicio**, **Alcance cotizado** y **Fuera del alcance cotizado**. No cambia.

## 5. Archivos

Producción:

| Archivo | Responsabilidad |
| --- | --- |
| `P/Modules.Projects.Domain/Project.cs` | `AddStory` exige y guarda el tipo; `EnsureStoryAcceptsServiceType`; `EditStory` la llama; sus comentarios |
| `P/Modules.Projects.Domain/ProjectStory.cs` | `StoryEdit.ServiceTypeId`, `StoryEditField.ServiceType` (al final) y su rama en `Edit` |
| `P/Modules.Projects.Application/ProjectStoryServiceTypes.cs` (nuevo) | El 422 del tipo que no existe en la empresa o está archivado |
| `P/Modules.Projects.Application/ProjectBoardWrites.cs` | El alta: búsqueda en todo proyecto y tipo por defecto en uno en blanco; quitar los comentarios de «se ignora» |
| `P/Modules.Projects.Application/ProjectStories.cs` | El `PUT`: puerto de tipos, validador, orden y nombre `serviceTypeId` en la auditoría; el composer |
| `P/Modules.Projects.Application/ProjectStoryDtos.cs` | `UpdateProjectStoryRequest.ServiceTypeId` y los comentarios de los tres DTO |
| `P/Modules.Projects.Api/ProjectsEndpoints.cs` | Sólo el comentario de `CreateStoryAsync`; las rutas ya declaran el 422, y OpenAPI toma el campo del record |

Pruebas:

| Archivo | Responsabilidad |
| --- | --- |
| `T/Modules.Projects.UnitTests/ProjectBoardWritesTests.cs` | `AddStory` en un proyecto en blanco |
| `T/Modules.Projects.UnitTests/ProjectStoryTests.cs` | `EditStory` con el tipo |
| `T/Modules.Projects.UnitTests/ProjectBoardWritesHandlerTests.cs` | El alta con el de por defecto; el comentario de clase dice que un proyecto en blanco no tiene factoría, y ya la tiene |
| `T/Modules.Projects.UnitTests/ProjectStoriesHandlerTests.cs` | El `PUT`: orden de los 422, archivado y auditoría. **Cambia** `EditingEveryFieldAuditsAllSixContractNamesInOrder` |
| `T/Modules.Projects.UnitTests/ProjectStoryValidatorTests.cs` | `Guid.Empty` y ausente |
| `T/Modules.Projects.UnitTests/ProjectStoryDetailComposerTests.cs` | Qué tipo muestra el detalle |
| `T/Modules.Projects.UnitTests/ProjectAdvanceHandlerTests.cs` | **Cambia** el ayudante `BlankProject`: su historia necesita un tipo |
| `T/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs` | `SeedServiceTypeAsync` gana `bool isDefault = false` |
| `T/Modules.Projects.IntegrationTests/ProjectStoryAddDeleteApiTests.cs` | El `POST`. **Cambian** `ANewStoryInABlankProjectHasNoMarkNorServiceType` y `AnyStoryOfABlankProjectWithoutTimeCanBeDeleted` |
| `T/Modules.Projects.IntegrationTests/ProjectStoryServiceTypeApiTests.cs` (nuevo) | El `PUT` que completa el tipo |
| `T/Modules.Projects.IntegrationTests/ProjectsBlankApiTests.cs` | **Cambia** `ANewStoryInABlankProjectCreatedByTheRouteHasNoMark`: manda un tipo inventado y espera 201 |
| `T/Modules.Projects.IntegrationTests/ProjectAdvanceApiTests.cs` | **Cambia** `ABlankProjectAndOneWithoutTheRequirementAreNeverBlocked`: crea una historia en blanco sin tipo |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | La línea `UpdateProjectStoryValidator \| . \| serviceTypeId`, entre `epicId` y `title` |

Documentación:

| Archivo | Responsabilidad |
| --- | --- |
| `README.md` | «detalle, edición y movimiento»: el `PUT`, el `GET` y sus errores. «historia nueva fuera del alcance»: el párrafo «Historia nueva» dice que en blanco se ignora |
| `.claude/rules/projects.md` | Una regla: el tipo es obligatorio al crear en todo proyecto, el de por defecto sólo en blanco, y `null` en el `PUT` no completa ni borra |

Los specs del 2026-12-19 que describen el comportamiento viejo (P9) son históricos y no se editan.

## 6. Pasos

Cada paso termina en un commit. En RED, si el fallo esperado es de compilación, la evidencia es la salida del build.

### Bloque 1: crear (pasos 1 a 3)

1. **El agregado exige y guarda el tipo.** (CA-1)
   - Pruebas, en `ProjectBoardWritesTests`:
     - `ANewStoryInABlankProjectKeepsItsServiceTypeWithoutTheMark`: con `ServiceTypeA`, la historia es `HU-1`, guarda `ServiceTypeA`, `OutOfScope` es
       falso y `OutOfScopeCount` es 0.
     - `ANewStoryInABlankProjectWithoutServiceTypeIsServiceTypeRequired`: con `null`, código `projects.story.service_type_required`, campo
       `ServiceTypeId`; versión 1, sin historias, `LastStoryNumber` 0 y sin actividad.
   - Cambio: en `AddStory(string title, Guid? epicId, Guid? serviceTypeId, Guid actorMemberId, DateTimeOffset now)` la condición es
     `serviceTypeId is null`, y `ProjectStory.Added` recibe `serviceTypeId` tal cual. La épica se valida antes, como hoy.
   - Se ajusta `BlankProject` de `ProjectAdvanceHandlerTests`. `ANewStoryInAQuotationProjectWithoutServiceTypeIsServiceTypeRequired` sigue en verde.
2. **El handler del alta.** (CA-1, CA-2, CA-4)
   - Pruebas, en `ProjectBoardWritesHandlerTests`, con un proyecto de `Project.CreateBlank`:
     - `ABlankProjectTakesTheDefaultServiceTypeWhenNoneIsSent`: con dos tipos, uno por defecto, la historia queda con ese y la auditoría dice
       `["title", "serviceTypeId"]`.
     - `ABlankProjectWithoutADefaultServiceTypeIsServiceTypeRequired`: con un solo tipo que no es el de por defecto, 422, sin guardar ni auditar.
     - `ABlankProjectRejectsAnUnusableServiceType` (teoría: inventado, archivado, de otra empresa): `service_type_not_found` en `ServiceTypeId`,
       aunque haya un tipo por defecto.
     - `AQuotationProjectDoesNotTakeTheDefaultServiceType`: con uno por defecto y sin enviarlo, sigue en `service_type_required`.
   - Cambio: `internal static class ProjectStoryServiceTypes` con
     `Task EnsureUsableAsync(IServiceTypeRepository serviceTypes, Guid tenantId, Guid serviceTypeId, CancellationToken cancellationToken)`, con el código
     y el texto que hoy están en línea, y el handler como se describió en Diseño.
3. **La ruta, de punta a punta.** (CA-1, CA-2, CA-4)
   - Pruebas, en `ProjectStoryAddDeleteApiTests`:
     - `ANewStoryInABlankProjectKeepsTheServiceTypeSent` (reemplaza a `ANewStoryInABlankProjectHasNoMarkNorServiceType`): 201, `HU-1`, `outOfScope` falso,
       `serviceTypeId` el sembrado, `serviceTypeName` «Desarrollo» y auditoría `["title", "serviceTypeId"]`; otro `GET` del detalle trae lo mismo. Conserva
       lo que la vieja afirmaba de la segunda historia: `HU-2` y `outOfScopeCount` 0. Evidencia: `projects_story_created_blank.json`.
     - `ANewStoryInABlankProjectTakesTheDefaultServiceType`: cuerpo `{ title }`, el del frontend viejo; con «Desarrollo» y «Soporte» (por defecto),
       201 con «Soporte». Evidencia: `projects_story_created_blank_default_type.json`.
     - `ABlankProjectWithoutADefaultServiceTypeIs422`: se siembra uno por defecto y se archiva por la API; `{ title }` responde 422
       `service_type_required`, `errors` sólo `serviceTypeId`, y el tablero sigue en versión 1. Evidencia:
       `projects_story_blank_service_type_required.json`.
     - `AServiceTypeOfAnotherTenantIs422InABlankProject`: el tipo se crea por la API en `OtherTenantId`; 422 `service_type_not_found` y ninguna
       historia. Evidencia: `projects_story_blank_service_type_not_found.json`.
   - Cambio: `isDefault` en `SeedServiceTypeAsync`. En `AnyStoryOfABlankProjectWithoutTimeCanBeDeleted`,
     `ABlankProjectAndOneWithoutTheRequirementAreNeverBlocked` y `ANewStoryInABlankProjectCreatedByTheRouteHasNoMark` se manda un tipo sembrado; la
     última afirma ese id en vez de `null`. No se espera más código de producción.

### Bloque 2: completar (pasos 4 a 7)

4. **El agregado edita el tipo.** (CA-3)
   - Pruebas, en `ProjectStoryTests`. En su alcance, «Talleres con el cliente» trae `ServiceTypeA` y «Capacitación» no trae:
     - `CompletingTheServiceTypeOfAStoryWithoutOneIsAnEdit`: sobre «Capacitación», devuelve `[ServiceType]`; una fila `Edited`; la versión sube uno.
     - `AMissingServiceTypeKeepsTheSavedOne`: `null` más otro título devuelve sólo `[Title]`, y el tipo guardado sigue.
     - `AnotherServiceTypeOnAQuotedStoryIsFromQuotedScope`: sobre «Talleres», y sobre «Capacitación» ya completada; código
       `projects.story.from_quoted_scope`, campo `ServiceTypeId`. El título que venía en la misma edición no se aplicó, y la versión no sube.
     - `TheSameServiceTypeOnAQuotedStoryIsNotAChange`: lista vacía, sin actividad ni versión nueva.
     - `AnAddedStoryCanChangeItsServiceType`: una agregada con `ServiceTypeA` pasa a otro.
   - Cambio: `StoryEdit(..., Guid? ServiceTypeId = null)`, `StoryEditField.ServiceType`, la rama en `ProjectStory.Edit` y
     `public void EnsureStoryAcceptsServiceType(Guid storyId, Guid? serviceTypeId)`, llamada por `EditStory` antes de `story.Edit`. Mensaje del campo:
     «El tipo de servicio de una historia cotizada no se cambia.»
5. **El cuerpo y el handler del `PUT`.** (CA-3, CA-4)
   - Pruebas:
     - `ProjectStoryValidatorTests.AnEmptyServiceTypeIdIsMarkedOnItsField`: `Guid.Empty` marca `ServiceTypeId`; ausente es válido.
     - `ProjectStoriesHandlerTests.EditingEveryFieldAuditsAllSevenContractNamesInOrder` (era `…AllSix…`): los seis nombres y, al final, `serviceTypeId`.
     - `ProjectStoriesHandlerTests.AnUnusableServiceTypeIsServiceTypeNotFound` (teoría: inventado, archivado, de otra empresa): sin guardar ni auditar.
     - `ProjectStoriesHandlerTests.AnUnknownServiceTypeOnATypedQuotedStoryIsFromQuotedScope`: un id inventado sobre una historia cotizada con tipo
       responde `from_quoted_scope`, no `service_type_not_found`.
     - `ProjectStoriesHandlerTests.AnArchivedServiceTypeAlreadySavedDoesNotBlockTheEdit`: se reenvía el guardado, ya archivado, con otro título;
       guarda y audita sólo `["title"]`.
     - `ValidationErrorKeyTests` queda en rojo hasta agregar la línea del snapshot, que se escribe a mano.
   - Cambio: `UpdateProjectStoryRequest(..., Guid? ServiceTypeId = null)`, la regla `NotEqual(Guid.Empty)` con su `When`, `IServiceTypeRepository` en el
     constructor de `UpdateProjectStoryHandler`, las dos comprobaciones en el orden de Diseño y `StoryEditField.ServiceType => "serviceTypeId"`.
6. **El detalle muestra lo completado.** (CA-3)
   - Pruebas, en `ProjectStoryDetailComposerTests`:
     - `ACompletedQuotedStoryShowsItsServiceType`: con el ítem sin tipo, trae el id y el nombre, y `QuotedItem.ServiceTypeName` sigue `null`.
     - `AQuotedStoryWithItsOwnServiceTypeKeepsItInTheQuotedItem`: `ServiceTypeId` `null` y el nombre en `QuotedItem`, como hoy.
     - `AStoryWithoutServiceTypeStillOpens`: una historia sin tipo compone con los dos campos en `null`.
   - Cambio: la expresión de `addedServiceTypeId` en `ProjectStoryDetailComposer`: el tipo de la historia si el ítem ubicado no trae uno.
7. **La ruta, de punta a punta, y los documentos.** (CA-3, CA-4)
   - Pruebas, en `ProjectStoryServiceTypeApiTests`:
     - `AnOldBlankStoryWithoutServiceTypeOpensAndIsCompleted`: se crea la historia y se le pone `service_type_id = NULL` por SQL, porque ya ninguna ruta
       la deja así. El `GET` responde 200 con `null`; un `PUT` con el cuerpo viejo, sin el campo, responde 200 y sigue `null`; otro con el tipo
       responde 200 con id y nombre, y un `GET` posterior lo trae. Evidencia, del último `PUT`: `projects_story_service_type_completed.json`.
     - `AQuotedStoryWithoutServiceTypeIsCompletedOnce`: el plan del seed con «Capacitación» sin tipo (`SetPlanAsync` antes de crear el proyecto). Se completa
       y el detalle muestra el tipo; reenviarlo responde 200 sin subir la versión; otro distinto responde 422. Sin evidencia propia.
     - `ATypedQuotedStoryIsFromQuotedScope`: `HU-1` con otro tipo real; 422 `from_quoted_scope`, `errors` sólo `serviceTypeId`, versión 1. Evidencia:
       `projects_story_update_from_quoted_scope.json`.
     - `AServiceTypeOfAnotherTenantIs422WhenCompleting`: 422 `service_type_not_found` y la historia sigue sin tipo. Evidencia:
       `projects_story_update_service_type_not_found.json`.
   - Cambio: no se espera código de producción; si alguna nace en verde, se dice, y el RED es el de los pasos 4 a 6. Después, `README.md`,
     `.claude/rules/projects.md` y los comentarios de los DTO.

Las siete evidencias las deja `ProjectsApiHarness.SendAsync(..., evidenceFile: "<prueba>.json")`, que llama a `ApiEvidence.WriteAsync`
(`tests/Shared/ApiEvidence.cs`), en `TestResults/evidencia`:

- `projects_story_created_blank.json`
- `projects_story_created_blank_default_type.json`
- `projects_story_blank_service_type_required.json`
- `projects_story_blank_service_type_not_found.json`
- `projects_story_service_type_completed.json`
- `projects_story_update_from_quoted_scope.json`
- `projects_story_update_service_type_not_found.json`

Al final de cada bloque se corren completos los proyectos unitario y de arquitectura, y las clases de integración tocadas. En el bloque 2 se suma
`ProjectStoryApiTests`, que no cambia y prueba que el `PUT` viejo sigue igual. El gate lo corre la sesión que cierra la rama.

## 7. Atajos prohibidos

Se aplica la regla de `docs/atajos.md` del plugin; en esta tarjeta no hay ningún atajo aprobado. Los que tientan:

- Copiar en el `PUT` el bloque del 422 `service_type_not_found` en vez de extraerlo.
- Validar el tipo o decidir `from_quoted_scope` en el endpoint, o sólo en el handler sin que el agregado lo garantice.
- Buscar un tipo por id sin `tenantId`, o traer la lista entera para filtrarla en memoria.
- Tomar «el primer tipo» o «el único» cuando no hay uno por defecto, o crear uno.
- Poner el tipo por defecto en un proyecto con cotización, o en el `PUT`.
- Tratar `null` en el `PUT` como «quitar el tipo», que es lo que significa en `epicId` y `dueDate`.
- Una migración que rellene o que ponga `NOT NULL`, o rellenar al leer.
- Cambiar la foto `QuotedScope` o `quotedItem` al completar una historia cotizada.
- Arreglar las pruebas que se rompen quitándoles la afirmación del tipo, o sembrar un tipo por defecto en el harness para todas.
- Regenerar el snapshot sin leer qué línea cambió.
- Evidencia tomada a mano: sale sólo de las pruebas nombradas.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los nombres de los ayudantes de las pruebas y de las variables, y si las teorías se escriben como `[Theory]` o como un recorrido.
- Si `EnsureStoryAcceptsServiceType` se apoya en una propiedad de `ProjectStory`; si es pública y calculada, con su `Ignore` en `ProjectsDbContext`,
  como `Key`.
- El texto exacto del campo en `from_quoted_scope`, tuteando y sin prometer otra vía.
- Cómo se arma el plan del seed con un ítem sin tipo, sin cambiar lo que `SeedPlan` da por defecto.
- La redacción de la regla nueva y de los párrafos del README, sin repetir este spec.
