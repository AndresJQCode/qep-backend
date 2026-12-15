# Cotización de proyecto: cambiar el estimador con `support` apagado

Tarjeta: Trello 512, «[backend]». Corrección sobre la rebanada 3 (spec
[`2026-12-15-proyectos-cotizacion-tareas-design.md`](2026-12-15-proyectos-cotizacion-tareas-design.md), decisión D-11). Rama:
`fix/project-quotation-estimator-support-off`, desde `develop` `01a3f6775`. Migraciones: **ninguna** (la columna espejo
`project_estimation_task_id` ya existe y es nula). Frontend sin cambios.

## 1. Qué y por qué

Si un espacio de trabajo apaga el módulo `support` con una cotización de proyecto que ya tiene tarea de estimación, el estimador queda
trabado: la tarea no se puede reasignar (las rutas de tareas responden `quotation.project.tasks_unavailable`) y la cabecera tampoco lo deja
cambiar. Hoy, verificado en el código:

- `UpdateProjectQuotationHandler` (`src/Modules/Quotations/Modules.Quotations.Application/UpdateProjectQuotation.cs`, línea 45): con
  `ProjectPlan.EstimationTaskId` y otro `estimatorMemberId` lanza `ValidationException` en `EstimatorMemberId` («Cambia el responsable de la
  tarea de estimación en Tareas.») sin mirar si `support` está prendido.
- `Quotation.UpdateProjectPlanHeader` (`src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`, línea 645) repite la regla como red
  (`InvalidOperationException`).
- `ProjectQuotationComposer.ComposeAsync` (`src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs`) manda
  `tasksAvailable` según el módulo (`ProjectTaskAvailability.IsAvailableAsync`) pero `estimationTaskId` siempre como está guardado.

Contrato (de la tarjeta, sin campos nuevos): `PUT /api/v1/tenants/{tenantId}/projects/quotations/{id}` (`projects.manage`, `If-Match`).

- Con `support` apagado acepta otro `estimatorMemberId` aunque haya tarea de estimación. Siguen `422 quotation.project.member_invalid` y `412`.
- En toda respuesta que devuelve el detalle (`ProjectQuotationDto`), con `support` apagado `estimationTaskId` viaja `null`, nunca ausente.
- No cambia: con `support` prendido el `422 validation.failed` de hoy y el `estimationTaskId` real; `tasksAvailable`; las rutas de tareas
  siguen dando `quotation.project.tasks_unavailable` con el módulo apagado.

Criterios de aceptación (copiados de la tarjeta):

- **(a)** Con `support` apagado y tarea de estimación, el líder cambia el estimador con un `PUT` y el detalle trae al nuevo; el nuevo edita
  el alcance; el anterior recibe 403 si no tiene `projects.manage`.
- **(b)** Al prender `support` de nuevo tras ese cambio, el detalle trae `estimationTaskId` `null`, la tarea vieja sigue en «Tareas» con su
  `origin`, reasignarla ya no mueve al estimador y en «En estimación» se puede generar otra tarea de estimación.
- **(c)** Al prender `support` sin haber cambiado el estimador, el detalle trae el `estimationTaskId` de antes y el candado vale otra vez.
- **(d)** Con `support` prendido, el `PUT` con otro estimador sigue dando el 422 de hoy.

Fuera: `allowedActions` de tareas y conteos de tareas.

Prototipo: ninguno (sin pantalla nueva)
Necesidad: https://trello.com/c/UvP1xZpE
Evidencia: API

## 2. Diseño

### Requisitos decididos (de la tarjeta)

1. Cambiar el estimador con `support` apagado **desenlaza** la tarea de estimación de la cotización en el mismo guardado:
   `ProjectPlan.EstimationTaskId` y su espejo `Quotation.ProjectEstimationTaskId` (columna `project_estimation_task_id`) quedan `null`.
2. Guardar la cabecera con `support` apagado **sin** cambiar el estimador no desenlaza nada.
3. Con `support` apagado, `estimationTaskId` viaja `null` en el detalle.

### Lo verificado en el código

- **El espejo se escribe solo.** `Quotation.AssignProjectPlan` (privado) copia `plan.EstimationTaskId` a `ProjectEstimationTaskId` en cada
  cambio del plan. Un `plan with { EstimationTaskId = null }` deja la columna en `null` en el mismo guardado, sin tocar EF.
- **Cada cambio del agregado sube la versión una vez** (`Touch` hace `Version++`). Dos métodos de dominio en el mismo `PUT` subirían dos.
- **Lo que depende del enlace se apaga solo al quitarlo:** `ProjectEstimationTaskReassignedApplier` busca por
  `IQuotationRepository.FindByEstimationTaskAsync` (el espejo): con `null` no encuentra la cotización y reasignar la tarea vieja no mueve al
  estimador (b). `CreateProjectQuotationTaskHandler` sólo rechaza otra tarea de estimación si `EstimationTaskId` no es `null` (b).
  `ReplaceProjectPlanScope` sólo marca `EstimationStartedAt` con tarea; `ReturnProjectToEstimationHandler` y el evento `scope-submitted`
  sólo publican con `ProjectEstimationTaskId`. La tarea vieja no se toca en Soporte: conserva su `origin` y sale en `GET /tasks` con
  `isEstimation: false` (`ProjectQuotationTaskMapping.ToDto` compara contra el plan).
- **Las respuestas con detalle pasan todas por `ProjectQuotationComposer.ComposeAsync`:** `CreateProjectQuotation`, `GetProjectQuotation`,
  `UpdateProjectQuotation`, `SaveProjectScope`, `SubmitProjectScope`, `ReturnProjectToEstimation` y `VoidProjectQuotation`. La fila de la
  lista (`ProjectQuotationListItemDto`) no lleva `estimationTaskId`.
- **`ProjectTaskAvailability.IsAvailableAsync`** es la única regla de «`support` prendido» (sin conjunto de módulos, como el stub, cuenta
  como prendido). `TenantModules` memoiza por scope, así que el handler y el compositor la piden sin un segundo viaje a la base.
- **La serialización no omite nulos** (no hay `DefaultIgnoreCondition` global): un `Guid?` en `null` viaja como `"estimationTaskId": null`.

### Piezas por capa

**Domain** (`Modules.Quotations.Domain`, patrón: el agregado decide y la aplicación le pasa el hecho que no puede saber)

- `Quotation.UpdateProjectPlanHeader(ProjectPlanHeader header, MemberId leadId, MemberId updatedBy, DateTimeOffset occurredAt, bool
  tasksAvailable)`: parámetro nuevo, **obligatorio** (sin valor por defecto, para que ningún llamador olvide decidir). Con tarea de estimación
  y otro estimador:
  - `tasksAvailable == true` → la red de hoy (`InvalidOperationException`), sin cambios.
  - `tasksAvailable == false` → un solo `AssignProjectPlan(plan with { …cabecera…, EstimatorMemberId = nuevo, EstimationTaskId = null,
    EstimationStartedAt = null })` y un solo `Touch`: la versión sube una vez y el espejo queda en `null`.
  - Mismo estimador: nada del enlace cambia, con o sin `support`.
  - `EstimationStartedAt` vuelve a `null` porque describe a la tarea desenlazada (D-12: «una vez por tarea»); la próxima tarea de
    estimación lo marca de nuevo.

**Application** (`Modules.Quotations.Application`)

- `UpdateProjectQuotationHandler`: calcula `tasksAvailable` con `ProjectTaskAvailability.IsAvailableAsync(tenantModules, …)` (ya recibe
  `ITenantModules`). El `ValidationException` de D-11 se lanza sólo si `tasksAvailable`. Le pasa `tasksAvailable` a
  `UpdateProjectPlanHeader`. El orden de las guardas no cambia: permiso, validador, carga, `412`, D-11 (sólo prendido), miembros activos
  (`422 quotation.project.member_invalid`), dominio. Auditoría (`quotation.project.updated`) e historial (`ProjectHeaderChanged`, que ya
  marca el estimador) como hoy.
- `ProjectQuotationComposer.ComposeAsync`: `tasksAvailable ? plan.EstimationTaskId : null` en el último argumento del DTO. Patrón BFF del
  repo (CLAUDE.md, «backend for frontend»): la pantalla deja de bloquear el estimador por el `null`, sin conocer la regla del módulo.
- `ProjectQuotationDto` (`ProjectQuotationDtos.cs`): sólo la nota BFF de `EstimationTaskId` («`null` también con `support` apagado: la
  cabecera deja cambiar el estimador y guardarlo desenlaza la tarea»). La firma no cambia.

**Infrastructure / Api / Bootstrapper:** sin cambios (el espejo ya está mapeado; el `ApiExceptionHandler` ya mapea todo lo que sale).

### Decidido sin bloquear

- **Sin acción de auditoría ni línea de historial nuevas para el desenlace.** La tarjeta no las pide; el cambio queda en
  `quotation.project.updated` y en la línea de historial que ya registra el cambio de estimador. Una acción nueva sería un contrato inventado.
- **Sin evento a Soporte.** Con `support` apagado no hay a quién avisar y la tarea vieja debe quedar intacta (b).

### Cambio de contrato (se registra en el cierre)

Cambia el comportamiento HTTP, sin campos nuevos: con `support` apagado el `PUT` de cabecera acepta otro estimador (antes `422
validation.failed`) y el detalle trae `estimationTaskId: null` aunque haya tarea guardada. Es la desviación de D-11 que pide la tarjeta; D-11
sigue intacta con `support` prendido. No cambia la arquitectura ni toca `tests/ArchitectureTests/`.

### Decisiones abiertas

Ninguna.

### Alternativas descartadas

- **Un método de dominio aparte (`UnlinkEstimationTask`) llamado antes de `UpdateProjectPlanHeader`:** dos `Touch` suben la versión dos veces
  en un `PUT` con `If-Match`, o un método público sin `Touch` deja cambiar el agregado sin versión.
- **Dejar el enlace y sólo quitar el 422 con `support` apagado:** dos escritores del estimador al volver `support` (la cabecera y la
  reasignación de la tarea); la tarjeta pide desenlazar.
- **Desenlazar al apagar o prender el módulo (reacción en Tenancy):** escritura cruzada entre módulos y no es «en el mismo guardado».
- **Desenlazar con SQL en Infrastructure o tocar el espejo a mano:** salta el agregado; `AssignProjectPlan` ya mantiene el espejo.
- **Ocultar `estimationTaskId` omitiéndolo:** la tarjeta pide `null`, nunca ausente (CLAUDE.md: un campo, no una omisión).
- **Decidir en el compositor con un campo nuevo (`estimatorLocked`):** la tarjeta prohíbe campos nuevos y el frontend no cambia.
- **Parámetro opcional `tasksAvailable = true`:** un llamador nuevo heredaría el candado sin decidirlo.

## 3. Código a imitar

| Pieza | Imitar |
| --- | --- |
| Desenlace en `UpdateProjectPlanHeader` (un `plan with` y un `Touch`) | `Quotation.AssignEstimationTask` y `ReplaceProjectPlanScope` en `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` |
| `tasksAvailable` en el handler | `ProjectQuotationTaskGuard.EnsureAvailableAsync` en `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationTasks.cs` (usa `ProjectTaskAvailability`) |
| Campo condicionado en el compositor | `canManage ? PricingOf(…) : null` en `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs` |
| Pruebas de dominio | `WithAnEstimationTaskTheHeaderCannotChangeTheEstimator` en `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs` |
| Pruebas del handler con `support` apagado | `WithSupportOffTasksAreUnavailable` y `WithAnEstimationTaskAnotherEstimatorInTheHeaderIsAValidationError` en `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationHandlerTests.cs` (`FixedTenantModules.WithoutSupport`) |
| Integración (a), (c) | `WithSupportOffTheQuotationWorksAndTasksAreUnavailable` y `WithAnEstimationTaskTheHeaderKeepsTheEstimator` en `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationTasksApiTests.cs` (`DisableModuleAsync`/`EnableModuleAsync` de `QuotationsApiHarness`) |
| Integración (b) | `ReassigningTheEstimationTaskHandsTheScopeToTheNewAssignee` en `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsSupportEventsConsumerTests.cs` (`ReassignAsync`, `DrainAsync`) |
| Evidencia | `ApiEvidence.WriteAsync` vía `SendAsync(…, evidence: "<nombre>.json")` de `ProjectQuotationPlanApiTests` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (sin códigos, campos ni acciones de auditoría nuevas); la autoridad
  es el código; commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones del backend: BFF (la nota del DTO explica el `null`); ningún status HTTP armado a mano
  (`src/Api/ApiExceptionHandler.cs`); doble capa de tenant y permiso sin cambios (`ProjectQuotationAccess.EnsureManagerAsync`).
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`; rutas absolutas del worktree.
- `.claude/rules/quotations-pos-catalog.md`, bullet «El estimador de una cotización con tarea de estimación lo escribe el consumidor…»: hoy
  dice que la cabecera nunca lo cambia. **Se corrige** en esta rama: con `support` apagado la cabecera lo cambia y desenlaza la tarea; se
  suma `WithSupportOff…` a las pruebas que lo amarran.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre mientras se itera, sin correr el gate (lo corre quien cierra).
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.36.0/docs/atajos.md`: lista base de atajos y de pruebas inútiles.

## 5. Archivos

| Archivo | Acción | Responsabilidad |
| --- | --- | --- |
| `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` | modificar | `UpdateProjectPlanHeader` con `bool tasksAvailable`: red con `support` prendido, desenlace con apagado; actualizar su `<summary>` y nombrar el desenlace en el de `ProjectEstimationTaskId` («sólo lo escribe `AssignProjectPlan`» sigue siendo cierto) |
| `src/Modules/Quotations/Modules.Quotations.Application/UpdateProjectQuotation.cs` | modificar | calcular `tasksAvailable`, condicionar el 422 de D-11 y pasarlo al dominio |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs` | modificar | `estimationTaskId` `null` con `support` apagado |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationDtos.cs` | modificar | nota BFF de `EstimationTaskId` |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs` | modificar | pruebas de dominio nuevas; la existente pasa `tasksAvailable: true` |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationHandlerTests.cs` | modificar | pruebas del handler y del compositor con `support` apagado; `NewComposer` recibe el `ITenantModules` (por defecto `Simulated`) |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationTasksApiTests.cs` | modificar | integración de (a) y (c) |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsSupportEventsConsumerTests.cs` | modificar | integración de (b) |
| `.claude/rules/quotations-pos-catalog.md` | modificar | corregir el bullet del estimador con tarea de estimación |

Los demás llamadores de `UpdateProjectPlanHeader` (sólo pruebas hoy) se ajustan para compilar.

## 6. Pasos

Un bloque, un implementador. Cada paso: RED (la prueba falla por la razón esperada; si es de compilación, la evidencia es la salida del
build), GREEN y commit propio.

1. **Dominio: desenlazar con `support` apagado.**
   - RED: en `ProjectPlanQuotationTests`, `WithTasksOffAnotherEstimatorUnlinksTheEstimationTask`: plan con `AssignEstimationTask`, un
     `ReplaceProjectPlanScope` con horas (marca `EstimationStartedAt`), luego `UpdateProjectPlanHeader(Header(otro), Lead, Lead, t,
     tasksAvailable: false)`; afirma `ProjectPlan.EstimationTaskId == null`, `ProjectEstimationTaskId == null`, `EstimationStartedAt ==
     null`, `ProjectEstimatorId == otro` y la versión subió **una** vez. Y `WithTasksOffTheSameEstimatorKeepsTheEstimationTask`: mismo
     estimador, otro nombre, `tasksAvailable: false`; afirma que `EstimationTaskId` y el espejo siguen siendo el id de la tarea. Falla por
     compilación (el parámetro no existe).
   - Cambio: el parámetro obligatorio y la rama del desenlace en `Quotation.UpdateProjectPlanHeader`. `WithAnEstimationTaskTheHeaderCannotChangeTheEstimator`
     pasa `tasksAvailable: true` y sigue afirmando la `InvalidOperationException` (criterio d, red del dominio). El handler pasa `true`
     provisional sólo para compilar en este paso (el paso 2 lo reemplaza).
2. **Handler: el 422 de D-11 sólo con `support` prendido.**
   - RED: en `ProjectQuotationHandlerTests`, `WithSupportOffAnotherEstimatorInTheHeaderUnlinksTheEstimationTask`: cotización con tarea de
     estimación, handler y compositor con `FixedTenantModules.WithoutSupport`, `PUT` con otro estimador activo; afirma que no lanza, un
     guardado (`unitOfWork.Saves == 1`), `quotation.ProjectEstimationTaskId == null`, `dto.EstimatorMemberId == otro` y
     `dto.EstimationTaskId == null`. Falla con la `ValidationException` de hoy.
   - Cambio: `ProjectTaskAvailability.IsAvailableAsync` en el handler, condicionar el 422 y pasar el valor al dominio; `NewComposer` admite el
     `ITenantModules`. `WithAnEstimationTaskAnotherEstimatorInTheHeaderIsAValidationError` (Simulated = prendido) sigue en verde (d).
3. **Compositor: `estimationTaskId` `null` con `support` apagado.**
   - RED: en `ProjectQuotationHandlerTests`, `WithSupportOffTheDetailHidesTheEstimationTask`: cotización con tarea, `GetProjectQuotationHandler`
     con `WithoutSupport`; afirma `dto.EstimationTaskId == null`, `dto.TasksAvailable == false` y que `quotation.ProjectEstimationTaskId`
     sigue siendo el id (no se desenlaza al leer). Y con `Simulated`, el mismo detalle trae el id (c, lado unitario). Falla: hoy viaja el id.
   - Cambio: `tasksAvailable ? plan.EstimationTaskId : null` en `ComposeAsync`; nota BFF en `ProjectQuotationDto`.
4. **Integración (a): el líder cambia el estimador con `support` apagado.**
   - Prueba (se escribe tras los pasos 1–3, así que la evidencia de RED es la de los pasos unitarios; se corre filtrada por nombre):
     `ProjectQuotationTasksApiTests.WithSupportOffTheLeadChangesTheEstimatorOfAQuotationWithAnEstimationTask`. Con `support` prendido genera la
     tarea de estimación de Tomás; `DisableModuleAsync(Support)`; `GET` del detalle con `estimationTaskId` `null` (evidencia
     `projects_quotation_detail_support_off_hides_estimation_task.json`); `PUT` con un estimador que no es miembro activo → `422
     quotation.project.member_invalid`; `PUT` con versión vieja → `412`; `PUT` con Camila → `200`, `estimatorMemberId` Camila,
     `estimationTaskId` `null`, versión + 1 (evidencia `projects_quotation_header_estimator_changed_support_off.json`); Camila (sólo
     `projects.read`) guarda el alcance → `200`; Tomás (sólo `projects.read`) → `403 authorization.denied` (evidencia
     `projects_quotation_scope_former_estimator_support_off_forbidden.json`).
5. **Integración (b): al volver `support`, la tarea vieja quedó suelta.**
   - Prueba: `QuotationsSupportEventsConsumerTests.AfterChangingTheEstimatorWithSupportOffTheOldTaskNoLongerMovesIt`. Mismo arranque que (a)
     hasta el `PUT` con Camila; `EnableModuleAsync(Support)`; el detalle trae `estimationTaskId` `null` (evidencia
     `projects_quotation_detail_support_back_on_unlinked.json`); `GET /tasks` lista la tarea vieja con `isEstimation: false` y el detalle de
     Soporte (`/support/tickets/{id}`) conserva su `origin` (`kind: "ProjectQuotation"`, id de la cotización); `ReassignAsync` de la tarea vieja
     a Tomás y `DrainAsync`: el estimador sigue siendo Camila y la versión no cambia; `POST /tasks` con `isEstimation: true` para Tomás →
     `201` con `isEstimation: true`, y el detalle trae el id de la tarea nueva y a Tomás de estimador.
6. **Integración (c): volver `support` sin cambiar el estimador restaura el candado.**
   - Prueba: `ProjectQuotationTasksApiTests.TurningSupportBackOnWithoutChangingTheEstimatorRestoresTheLock`. Tarea de estimación de Tomás;
     `DisableModuleAsync`; `PUT` con Tomás y otro nombre → `200`, `estimationTaskId` `null` en la respuesta; `EnableModuleAsync`; el detalle
     trae el `estimationTaskId` original (evidencia `projects_quotation_detail_support_back_on_linked.json`); `PUT` con Camila → `422
     validation.failed` con `errors.estimatorMemberId`.
7. **(d) y regla del repo.** `WithAnEstimationTaskTheHeaderKeepsTheEstimator` (integración) y
   `WithAnEstimationTaskAnotherEstimatorInTheHeaderIsAValidationError` (unitaria) se corren sin cambios y quedan en verde: son la regresión
   del 422 con `support` prendido. Corregir el bullet de `.claude/rules/quotations-pos-catalog.md` y sumar las pruebas nuevas a las que lo
   amarran. Commit `docs:` aparte.

Cobertura: (a) pasos 1, 2, 4; (b) pasos 1, 3, 5; (c) pasos 1, 3, 6; (d) pasos 1, 2, 7. Evidencia en `TestResults/evidencia/` del worktree,
con los cinco nombres de los pasos 4–6.

## 7. Atajos prohibidos

- Desenlazar con SQL o escribiendo `ProjectEstimationTaskId` fuera de `AssignProjectPlan`.
- Dos métodos de dominio en el mismo `PUT` (dos `Touch`) o un método público que cambie el plan sin `Touch`.
- Dar a `tasksAvailable` un valor por defecto, o leer el módulo desde el dominio.
- Repetir la regla de «`support` prendido» en vez de usar `ProjectTaskAvailability.IsAvailableAsync`.
- Omitir `estimationTaskId` (atributo `JsonIgnore`) en vez de mandarlo `null`, o sumar un campo al DTO.
- Avisar a Soporte o tocar la tarea vieja (estado, responsable u `origin`).
- Acciones de auditoría, códigos de error o líneas de historial nuevas.
- Borrar o debilitar `WithAnEstimationTaskTheHeaderKeepsTheEstimator` o `WithAnEstimationTaskAnotherEstimatorInTheHeaderIsAValidationError`
  para que pase el cambio.
- Pruebas de integración que miren la tabla para afirmar lo que el detalle ya muestra (el espejo se afirma en la unitaria de dominio, y en
  integración por su efecto: la reasignación de la tarea vieja ya no mueve al estimador).
- Correr el gate o la clase completa en cada iteración (filtrar por nombre).

## 8. Lo que queda al criterio del implementador

- El nombre exacto del parámetro de dominio (`tasksAvailable` u otro que diga lo mismo) y el texto de los `<summary>`.
- Si las pruebas de integración de (a) y (c) comparten un ayudante local para el cuerpo de cabecera (hoy `Header` es local a
  `WithAnEstimationTaskTheHeaderKeepsTheEstimator`); extraerlo a un `internal static` de la clase es válido.
- Hacer `internal` los ayudantes privados de `QuotationsSupportEventsConsumerTests` si (b) se prefiere en `ProjectQuotationTasksApiTests`.
- Si apagar y prender el módulo entre requests choca con la caché de permisos entre requests en el host de prueba, cómo refrescarla (como lo
  haga ya otra prueba del repo que alterne módulos), sin cambiar código de producción.
- El orden de los asserts y los nombres de evidencia, siempre que cada criterio tenga la suya.
