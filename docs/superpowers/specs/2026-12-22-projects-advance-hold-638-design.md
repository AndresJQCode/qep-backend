# Proyectos: bloquear «En progreso» hasta que se pague el anticipo

Tarjeta 638 (Trello, `[backend]`). Rebanada 4 de 21, segunda de dos tarjetas de backend. Rama `feature/project-advance-block-638`, desde
`develop` `d6daf5dd5`, que ya trae la 635 (merge `392a9824d`) y la 637 (merge `ee5c5cee0`). Habilita la tarjeta frontend 639:
<https://trello.com/c/JDMFqFZz>.

Risk: medio. Cambia una escritura que usa todo el equipo (mover historias) y pone un monto en el tablero. Lo mitigan que sólo bloquea con la
exigencia puesta, que el monto sale únicamente con `projects.billing.manage` y las pruebas de los pasos 1, 6, 8 y 9. La migración sólo crea una
tabla.

## 1. Qué y por qué

Copia literal de la tarjeta:

> **Qué y por qué.** Si la cotización exige el anticipo, ninguna historia pasa a «En progreso» hasta que se pague o se quite la exigencia con
> motivo. Rebanada 4 de 21, segunda de dos tarjetas de backend.
>
> **Contrato aprobado por el owner (2026-12-22):** bajo `/api/v1/tenants/{tenantId}`.
> - `GET /projects/{id}` (ya existe, cambia): suma `billingMode` y `advanceHold` {`percent`, `amount`, `waivable`}. `advanceHold` `null` = nada
>   bloquea; `percent` y `amount` `null` = quien consulta no tiene `projects.billing.manage`.
> - `GET /projects` (ya existe, cambia): suma `waitingAdvance` por fila y el filtro.
> - `POST …/stories/{storyId}/move` (ya existe, cambia): 422 `projects.project.advance_unpaid`, en el campo `column`, al mover hacia «En
>   progreso».
> - `POST /projects/{id}/advance-requirement/waive` {`reason`} con `projects.billing.manage` (propuesto). 422
>   `projects.project.advance_not_pending`; 422 `validation.failed` en `reason`.
> - Lo que no cambia: registrar tiempo, y mover entre las demás columnas.
>
> **Fuera de esta rebanada:** el descuento del anticipo en los cobros por horas (11).
>
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación, numerados para citarlos en la sección 6:

- **CA-1.** Con el anticipo pendiente, registrar tiempo (cronómetro o a mano) sigue respondiendo como hoy.
- **CA-2.** Marcar pagado el anticipo quita el bloqueo sin otro paso; quitar ese pago lo vuelve a poner.
- **CA-3.** Quitar la exigencia pide motivo y queda en la auditoría.
- **CA-4.** Nunca hay pausa automática del proyecto.
- **CA-5.** Un proyecto en blanco, o de una cotización sin la exigencia, nunca se bloquea.
- **CA-6** (del contrato). Con el anticipo pendiente, mover hacia «En progreso» da 422 en `column`; entre las demás columnas, como hoy.
- **CA-7** (del contrato). La lista trae `waitingAdvance` por fila y se filtra por él.
- **CA-8** (del contrato). El tablero trae `billingMode` y `advanceHold`, con montos sólo para quien tiene `projects.billing.manage`.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas 7 (Proyectos), 8 (Tablero), 8b (Tablero con anticipo pendiente) y 15 (Cobros)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: API

## 2. Diseño

### La regla

El **anticipo** de un proyecto son los hitos congelados con disparador `Approval`. El proyecto **espera el anticipo** cuando se cumplen las tres:

1. la cotización lo exige (`ProjectPricing.AdvanceRequired`, tarjeta 637);
2. nadie quitó la exigencia en este proyecto;
3. algún hito del anticipo no tiene un cobro `Paid` (tarjeta 635).

Nada de esto se guarda como estado: se calcula al leer. Por eso pagar desbloquea y quitar el pago vuelve a bloquear sin otro paso (CA-2). Lo único
que se guarda es que se quitó la exigencia.

### Precisiones del contrato

**Desviaciones del contrato aprobado: ninguna.** Rutas, permiso, campos y códigos son los de la tarjeta. No hay permisos nuevos ni atajos. Lo que
sigue es lo que el contrato no fija; el owner lo ve en Code Review.

- **D-1. La exigencia se lee de la cotización y no se copia al proyecto.** Vive en `project_plan_pricing`, y una cotización aprobada no se edita
  (CA-4 de la 637). Los hitos se leen de `ProjectApproval`, lo congelado, nunca de `ProjectPricing.Milestones`.
- **D-2. Con dos hitos al aprobar, los dos son el anticipo.** El modelo lo permite. Hay que pagar todos para desbloquear; `amount` y `percent` suman
  los de todos, también los ya pagados.
- **D-3. `amount` es la base antes de IVA,** como manda la regla común de la necesidad («dinero antes de IVA, salvo `taxAmount` y `total`»).
- **D-4. `percent` puede ser `null` con `amount` lleno:** es un anticipo acordado por monto (o uno de los hitos lo es). No se deriva un porcentaje
  que nadie acordó, como ya hace `GET …/billing`. Lo que dice «sin permiso» es `amount` en `null`.
- **D-5. `waivable` es `true` si quien consulta tiene `projects.billing.manage`.** Si `advanceHold` viene, el anticipo está pendiente, así que el
  permiso es lo único que falta saber. No se agrega nada a `allowedActions`.
- **D-6. Sólo se bloquea la entrada a «En progreso», desde cualquier columna,** también al devolver una historia desde «En revisión» o «Hecha». Pasar
  de «Por hacer» a «En revisión» no se bloquea: el contrato deja libres las demás columnas. Una historia que ya estaba en «En progreso» se queda
  ahí y se puede sacar. Mover a la misma columna sigue sin hacer nada, también en «En progreso».
- **D-7. Orden de errores al mover:** los de hoy (403, 422 de `column`, 404, 412, 422 `projects.project.paused`) y, al final,
  `advance_unpaid`. `MoveStory` no sale de `allowedActions`: se puede mover a las demás columnas.
- **D-8. Un cobro anulado no es un pago.** Anular el hito del anticipo deja el proyecto bloqueado; para seguir se quita la exigencia, con motivo.
- **D-9. Quitar la exigencia vale para siempre en ese proyecto.** El contrato no trae una ruta para volver a ponerla. Si después se paga y se quita
  el pago, no se bloquea.
- **D-10. `waive` responde 204 sin cuerpo.** El resultado es siempre el mismo (`advanceHold` pasa a `null`), y devolver el tablero se lo mostraría a
  quien tiene cobros y no `projects.read`.
- **D-11. `waive` no pide `If-Match` ni sube la versión del proyecto.** El contrato no trae 412 ni 428 en esa ruta, y la decisión de arquitectura 1
  de la necesidad es que cobrar no choque con quien mueve historias. Un segundo intento, o dos a la vez, da `advance_not_pending`.
- **D-12. `advance_not_pending` cubre todo lo que no espera anticipo:** proyecto en blanco, cotización sin la exigencia, ya pagado o ya quitada. No
  marca campo. Orden: 403, 422 de `reason`, 404 `projects.project.not_found`, `advance_not_pending`.
- **D-13. El motivo se guarda en Proyectos y no viaja a la auditoría,** que sólo lleva nombres de campos (regla de la 635). La auditoría dice quién,
  cuándo y sobre qué proyecto; el motivo queda en `project_advance_waivers`. Tope de 500 caracteres, medido recortado.
- **D-14. Se puede quitar la exigencia con el proyecto pausado,** como cobrar y pagar (D-17 de la 635). Si está pausado, mover da `paused` primero.
- **D-15. El filtro es el parámetro `waitingAdvance`, `true` o `false`,** y se combina con `status` y `q`. `false` trae los que no esperan; vacío o
  ausente es «sin filtro». Otro valor es 422 `validation.failed` en `waitingAdvance`, como `status`, y no el 400 del binding. No toca
  `quotationsWithoutProject`.
- **D-16. `waitingAdvance` lo ve cualquiera con `projects.read`,** en cualquier estado del proyecto. Es un sí o no, sin dinero.
- **D-17. `billingMode` lo ve cualquiera con `projects.read`** (`Fixed` o `Executed`, por nombre). Un proyecto en blanco es `Executed`. Sale en todas
  las rutas que devuelven el tablero, porque comparten compositor; `advanceHold` también.
- **D-18. Una cotización sin plan congelado:** el tablero falla como ya falla `GET …/billing` (`ProjectBillingPlanReader` lanza; es un dato roto que
  aprobar no puede producir). La lista no se cae por una fila: esa sale con `waitingAdvance: false`.
- **D-19. Mover y quitar el pago a la vez no se candadea.** Si el movimiento gana, queda una historia en «En progreso» con el anticipo sin pagar, que
  es el mismo resultado de quitar el pago un segundo después.

### Términos (copiados de la tarjeta)

- **Anticipo** (`Advance`): **Hito** que se cobra al aprobar la cotización; en **Por lo ejecutado** se descuenta de los cobros siguientes.
  _Evitar:_ abono, cuota inicial.

Ya está en `docs/glosario.md`. La rama no toca el glosario.

### Piezas

| Pieza | Capa | Nombre y patrón |
| --- | --- | --- |
| La regla 1-2-3 | `Modules.Projects.Domain`, función pura | `ProjectAdvance.IsPending` |
| Bloqueo al mover | `Modules.Projects.Domain` | `Project.MoveStory` suma `bool advancePending`, como `RemoveStory` recibe `hasTime` |
| Exigencia quitada | `Modules.Projects.Domain` | `ProjectAdvanceWaiver`, fuera del agregado, como `ProjectCharge` |
| Códigos | `Modules.Projects.Domain` | `ProjectsErrorCodes.AdvanceUnpaid` y `AdvanceNotPending` |
| Exigencia en el plan | `Modules.Projects.Application`, puerto | `ProjectsBillingPlan.AdvanceRequired` y `AdvanceMilestones`; `IProjectsBillingPlanSource.FindManyAsync` |
| Pagos y exigencias quitadas | `Modules.Projects.Application`, puertos | `IProjectChargeRepository.ListPaidMilestonesAsync`; `IProjectAdvanceWaiverRepository` |
| Lectura compartida | `Modules.Projects.Application` | `ProjectAdvanceReader`: la usan mover, tablero, lista y quitar la exigencia |
| Caso de uso | `Modules.Projects.Application` | `WaiveProjectAdvanceCommand`, su handler y `WaiveProjectAdvanceValidator` |
| Respuestas | `Modules.Projects.Application` | `ProjectAdvanceHoldDto`; campos nuevos en `ProjectBoardDto` y `ProjectListItemDto` |
| Adaptador | `Bootstrapper` | `ProjectsBillingPlanSource`: LINQ tipado, sin decidir nada |
| Persistencia | `Modules.Projects.Infrastructure` | tabla `project_advance_waivers` y migración `AddProjectAdvanceWaivers` |
| Ruta | `Modules.Projects.Api` | un `MapPost` y el parámetro `waitingAdvance` en `ProjectsEndpoints` |

Firmas:

```csharp
// Domain, ProjectAdvance.cs
public static class ProjectAdvance
{
    // required && !waived && algún hito fuera de los pagados. Sin hitos: false (no se bloquea por algo que no se puede pagar).
    public static bool IsPending(bool required, bool waived, IReadOnlyCollection<Guid> milestoneIds, IReadOnlySet<Guid> paidMilestoneIds);
}

// Domain, ProjectAdvanceWaiver.cs: TenantId, ProjectId, Reason (recortado, 1 a 500), WaivedAt
public static ProjectAdvanceWaiver Create(Guid tenantId, Guid projectId, string reason, DateTimeOffset now);

// Domain, Project.cs
public bool MoveStory(Guid storyId, StoryColumn column, bool advancePending, Guid actorMemberId, DateTimeOffset now);

// Application, ProjectsPorts.cs
public sealed record ProjectPaidMilestone(Guid ProjectId, Guid MilestoneId);
Task<IReadOnlyDictionary<Guid, ProjectsBillingPlan>> FindManyAsync(Guid tenantId, IReadOnlyCollection<Guid> quotationIds, CancellationToken ct);
Task<IReadOnlyList<ProjectPaidMilestone>> ListPaidMilestonesAsync(Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken ct);
public interface IProjectAdvanceWaiverRepository
{
    Task<IReadOnlySet<Guid>> ListProjectIdsAsync(Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken ct);
    void Add(ProjectAdvanceWaiver waiver);
}

// Application, ProjectAdvances.cs
public sealed record ProjectPendingAdvance(decimal? Percent, decimal Amount);
Task<ProjectPendingAdvance?> FindPendingAsync(Guid tenantId, Guid projectId, ProjectsBillingPlan plan, CancellationToken ct);
Task<IReadOnlySet<Guid>> ListWaitingAsync(Guid tenantId, IReadOnlyList<ProjectListRow> rows, CancellationToken ct);
```

- **`AdvanceMilestones`** son los hitos del plan con `Trigger == ProjectMilestoneTrigger.Approval`. **Desviación por la tarjeta 681 (mergeada
  después de este spec):** el disparador ya cruza el puerto como enum, traducido por nombre en `ProjectsBillingPlanSource.TriggerOf`; por eso no
  existe `ProjectsBillingPlan.ApprovalTrigger` ni `ProjectAdvanceTriggerParityTests` (la paridad la cubre `ProjectsBillingPlanSourceTests`).
  Los pasos y archivos de abajo que los nombran quedan sustituidos por esta nota.
- **`AdvanceRequired` no lleva valor por defecto** en `ProjectsBillingPlan`: quien arme un plan sin decirlo no compila.
- **Los pagos se buscan por proyecto e hito, nunca sólo por hito.** Los ids de hito salen de la foto de la cotización y nada garantiza que no se
  repitan entre cotizaciones; en la siembra se repiten.
- **Sin la exigencia no hay consultas de más:** `FindPendingAsync` responde `null` antes de leer cobros y exigencias quitadas.
- **La lista** pide los planes en un solo lote y filtra en memoria. Puede hacerlo porque `GET /projects` no pagina.
- **Mover** sólo lee el plan si la columna pedida es «En progreso» y la historia no está ya ahí. La regla la aplica el agregado.

### Orden de cada escritura

`POST …/advance-requirement/waive`: política y `ProjectsAuthorization.EnsureAsync` con `BillingManage` (403); validador (422 `reason`); proyecto
(404); plan y `FindPendingAsync`, 422 `advance_not_pending` si es `null`; alta de `ProjectAdvanceWaiver`, auditoría y guardado en el mismo
`SaveChanges`; 204.

`Project.MoveStory`: pausado; historia del agregado; misma columna, devuelve `false`; «En progreso» con `advancePending`, 422 `advance_unpaid` con
`Column`; mover, actividad y versión. Falla antes de tocar nada.

Texto del 422 al mover: «El proyecto espera el anticipo. Márcalo pagado o quita la exigencia en Cobros.»

### Tabla y migración

`AddProjectAdvanceWaivers` crea `projects.project_advance_waivers`. Su `Up` tiene una sola operación, `CreateTable`; no agrega columnas, no corre SQL
y no borra nada:

| Columna | Tipo |
| --- | --- |
| `project_id` | `uuid`, llave primaria (`PK_project_advance_waivers`) y llave foránea a `projects.projects` con `ON DELETE CASCADE` |
| `tenant_id` | `uuid` |
| `reason` | `varchar(500)` |
| `waived_at` | `timestamptz` |

- La llave primaria por proyecto separa dos intentos a la vez. `ProjectsUnitOfWork` traduce esa violación, por nombre, a 422
  `advance_not_pending`.
- `CASCADE` porque la fila no significa nada sin su proyecto y porque el purgador de un pod viejo no conoce la tabla: borra los proyectos y con
  `NO ACTION` fallaría. El purgador nuevo la borra de forma explícita, como exige `TenantDeletionCoverageTests`.
- No guarda quién: queda en la auditoría, y así `ProjectsUserReferenceProbe` no cambia.

**Rollout.** Es aditiva. Un pod viejo no conoce el bloqueo y deja mover mientras dura el despliegue; no corrompe nada. El backend va antes que el
frontend.

### Auditoría

Por `IProjectsAuditPublisher`: acción `projects.project.advance_waived`, recurso `project` con el id del proyecto, campos `advanceRequirement` y
`advanceWaivedReason`. Nunca el motivo ni el monto. Un movimiento bloqueado no audita, como los demás 422.

### Alternativas descartadas

- **Camino corto: una columna `waiting_advance` en el proyecto que pagar y quitar el pago actualicen.** Es un estado duplicado que se desincroniza,
  y sube la versión del tablero con cada pago.
- **Camino corto: pausar el proyecto mientras espera.** Lo prohíbe CA-4 y bloquearía registrar tiempo.
- **Camino corto: comprobar el anticipo sólo en `MoveProjectStoryHandler`.** Saca la regla del agregado, donde están las demás de mover.
- **Copiar la exigencia al crear el proyecto.** Dos fuentes para un dato que ya es inmutable, y un pod viejo crearía proyectos sin ella.
- **Columnas de la exigencia quitada en `projects.projects`.** Escribirlas usa el token de versión del tablero: quien cobra chocaría con quien mueve
  historias (D-11).
- **Leer `advanceRequired` con SQL sobre el `jsonb`.** Rompe en silencio si la propiedad cambia de nombre; el adaptador es LINQ tipado por eso.
- **Sumar la exigencia a `IProjectsQuotationSource`.** Ese puerto no lleva dinero, y el anticipo son hitos con monto.
- **Un evento de outbox al quitar la exigencia.** Nadie lo consume.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| Regla como función pura | `src/Modules/Quotations/Modules.Quotations.Domain/ProjectBillingTerms.cs` (tarjeta 637) |
| Dato externo que decide una regla del agregado | `src/Modules/Projects/Modules.Projects.Domain/Project.cs` (`RemoveStory` con `hasTime`; el error con campo, en `AddStory`) |
| `ProjectAdvanceWaiver` | `src/Modules/Projects/Modules.Projects.Domain/ProjectCharge.cs` (vida fuera del agregado, `NormalizeReason`) |
| Lectura compartida | `src/Modules/Projects/Modules.Projects.Application/ProjectBillingPlanReader.cs` |
| Lectura en lote del adaptador | `src/Bootstrapper/ProjectsBillingPlanSource.cs` (`FindAsync`) y `src/Bootstrapper/OrdersReportSource.cs` (`quotationIds.Contains(quotation.Id)`) |
| Comando con motivo y auditoría | `src/Modules/Projects/Modules.Projects.Application/ProjectChargeInvoicePayment.cs` (tarjeta 635) y `ProjectCharges.cs` (`VoidProjectChargeHandler`) |
| Validador del motivo | `src/Modules/Projects/Modules.Projects.Application/ProjectWriteRules.cs` (`ChargeReason`) |
| Filtro con 422 | `src/Modules/Projects/Modules.Projects.Application/ProjectReads.cs` (`ParseStatus`) y `src/Modules/Catalog/Modules.Catalog.Api/ProductEndpoints.cs` (`ParseVisibleInStore`) |
| Consultas de cobros | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectChargeRepository.cs` |
| Llave traducida por nombre | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs` (`RolePrimaryKey`) |
| Ruta con 204 | `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (`DeleteScopeTemplateAsync`) |
| Paridad entre módulos | `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectPricingLimitsParityTests.cs` |
| Prueba de la migración | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` (`TheProjectChargesUpOnlyCreatesTheTwoChargeTables`) |
| Pruebas HTTP con evidencia | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargeInvoicePaymentApiTests.cs` |

## 4. Reglas del repo que aplican

De `CLAUDE.md`:

- **El `Up` nunca borra datos.** Se revisa y se le informa al owner antes del merge, aunque no borre.
- **Aislamiento de tenant, doble capa.** 403, nunca 404; todo método de repositorio y de puerto recibe `tenantId`.
- **Un permiso nuevo necesita dos mitades.** No hay permiso nuevo: `projects.billing.manage` está en `ProjectsPermissions.BillingManage` y su
  política en `AddProjectsModulePolicies`.
- **Texto libre lleva validador aunque el dominio valide.** Aplica a `reason`.
- **Ningún status a mano en un handler:** `src/Api/ApiExceptionHandler.cs` ya responde 422 con `errors` y no cambia.
- **Auditoría en la misma transacción,** y probada, no sólo el status.
- **Traducir errores de base va en Infrastructure,** por nombre de restricción.
- **Backend for frontend:** el motivo de `billingMode`, `advanceHold` y `waitingAdvance` va en el DTO. Los enums viajan por nombre.
- **TDD con evidencia literal** de RED y GREEN. El implementador no corre el gate. Los `.cs` se editan con la herramienta de edición.
- **Textos al usuario en español colombiano, tuteando;** los mensajes de excepción, en inglés.

De `.claude/rules/` y de las pruebas:

- `.claude/rules/projects.md`: dice que el tablero no muestra dinero (`TheBoardRoutesStillCarryNoMoney`). El contrato aprobado abre **una** excepción,
  `advanceHold` con `projects.billing.manage`. La regla se actualiza con esa excepción y la prueba se refuerza, no se relaja (paso 8). El dinero
  sigue saliendo sólo por `IProjectsBillingPlanSource` y de lo congelado, y el adaptador no decide.
- `.claude/rules/build-y-despliegue.md`: migración aditiva, generada con
  `dotnet ef migrations add AddProjectAdvanceWaivers --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations`.
- `.claude/rules/sql-entre-modulos.md`: no se agrega SQL entre módulos; el lote es LINQ sobre `QuotationsDbContext`.
- `.claude/rules/pruebas-y-entorno-local.md`: los permisos se piden por `X-Permissions`. En Windows, una corrida a mano lleva
  `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `tests/ArchitectureTests`: `ValidationErrorKeys.snapshot.txt` suma una línea (`WaiveProjectAdvanceValidator | . | reason`) y es el único archivo que
  cambia ahí; se nombra en el comentario de cierre. `CompositionRootTests` exige el handler registrado en el commit que crea el comando.
  `ProjectsLayerTests` y `PermissionPolicyCoverageTests` siguen en verde sin cambios.
- `TenantDeletionCoverageTests` (Tenancy): la tabla nueva entra en `ProjectsTenantDataPurger` en el mismo commit.
- Evidencia (`docs/evidencia.md` del plugin `qcode-dev-ai` 0.36.0): `.json` en `TestResults/evidencia/`, escritos por las pruebas con
  `tests/Shared/ApiEvidence.cs`, sólo con datos de seed.

## 5. Archivos

Crear:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Domain/ProjectAdvance.cs` | Cuándo está pendiente el anticipo |
| `src/Modules/Projects/Modules.Projects.Domain/ProjectAdvanceWaiver.cs` | La exigencia quitada, con su motivo |
| `src/Modules/Projects/Modules.Projects.Application/ProjectAdvances.cs` | `ProjectAdvanceReader`, comando, cuerpo, handler y validador de `waive` |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectAdvanceWaiverRepository.cs` | Adaptador del puerto |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/Migrations/<fecha>_AddProjectAdvanceWaivers.cs` y su `.Designer.cs` | La tabla |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectAdvanceTests.cs` | La regla, la entidad y el bloqueo del agregado |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectAdvanceHandlerTests.cs` | Mover, tablero, lista y quitar la exigencia |
| `tests/Modules/Projects/Modules.Projects.UnitTests/WaiveProjectAdvanceValidatorTests.cs` | El motivo |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectAdvancePersistenceTests.cs` | La tabla, su llave y la consulta de pagos contra Postgres |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectAdvanceApiTests.cs` | Pruebas HTTP con evidencia |
| `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectAdvanceTriggerParityTests.cs` | `"Approval"` es el nombre del disparador en Quotations |

Modificar:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Domain/Project.cs` | `MoveStory` con `advancePending`; el comentario de `Pause` deja de anunciar una pausa automática |
| `src/Modules/Projects/Modules.Projects.Domain/ProjectsErrorCodes.cs` | Dos códigos |
| `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs` | `AdvanceRequired`, `AdvanceMilestones`, `FindManyAsync`, `ListPaidMilestonesAsync` y el puerto de exigencias quitadas |
| `src/Modules/Projects/Modules.Projects.Application/ProjectBillingPlanReader.cs` | Un proyecto en blanco no exige anticipo |
| `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` | `MoveProjectStoryHandler` consulta el anticipo |
| `src/Modules/Projects/Modules.Projects.Application/ProjectReads.cs` | Compositor del tablero, `waitingAdvance` por fila y su filtro |
| `src/Modules/Projects/Modules.Projects.Application/ProjectBoardDtos.cs` | Los campos nuevos y su porqué; la nota de cabecera sobre dinero |
| `src/Modules/Projects/Modules.Projects.Application/ProjectPause.cs` | Sólo el comentario que anuncia la pausa automática |
| `src/Modules/Projects/Modules.Projects.Application/ProjectWriteRules.cs` | El comentario de `ChargeReason`: lo usa también `waive` |
| `src/Modules/Projects/Modules.Projects.Application/ProjectsAuditActions.cs` | `ProjectAdvanceWaived` |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` | `DbSet` y mapeo de la tabla |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs` | Lo regenera la migración |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectChargeRepository.cs` | `ListPaidMilestonesAsync` |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs` | La llave repetida es `advance_not_pending` |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsTenantDataPurger.cs` | La tabla nueva, antes que `projects` |
| `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsInfrastructureExtensions.cs` | Registro del repositorio, donde están los demás |
| `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` | `POST …/advance-requirement/waive` y el parámetro `waitingAdvance` |
| `src/Bootstrapper/ProjectsBillingPlanSource.cs` | `AdvanceRequired` y `FindManyAsync`, con el mismo mapeo que `FindAsync` |
| `src/Bootstrapper/Registration/ProjectsRegistration.cs` | `ProjectAdvanceReader` y el handler |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | Una línea |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` | Dobles de los puertos nuevos; `TestBoardComposer` con un plan `Fixed` sin hitos por defecto |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectStoriesHandlerTests.cs`, `ListProjectsValidatorTests.cs`, `ProjectReadsHandlerTests.cs`, `ProjectBillingHandlerTests.cs`, `ProjectChargesHandlerTests.cs`, `ProjectChargeInvoicePaymentHandlerTests.cs`, `ProjectStoryTests.cs`, `ProjectTests.cs` y `ProjectStoryDetailComposerTests.cs` | Sólo para compilar con las firmas nuevas |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPersistenceTests.cs` | Sólo para compilar |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsTenantDataPurgerTests.cs` | Compilar, sembrar una exigencia quitada y sumar la tabla a la lista |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsQuotationSeed.cs` | `ApproveAsync` guarda también un precio; `ApproveWithBillingAsync` y `SetUpApprovedWithBillingAsync` suman `advanceRequired` |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectBillingApiTests.cs` | `TheBoardRoutesStillCarryNoMoney` con el anticipo pendiente |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` | El `Up` sólo crea la tabla |
| `README.md` | Subsección «Anticipo obligatorio (tarjeta 638)» en «Proyectos (plan de cobro)», y los campos nuevos de la lista y del tablero |
| `.claude/rules/projects.md` | La excepción de dinero del tablero y la regla del anticipo |

`docs/estado.md`, su registro y `docs/glosario.md` no se tocan en la rama. Al mergear, la fila «3. Cobros» de `docs/estado.md` pierde «pausa
automática por anticipo vencido», que el owner descartó (P4 de la necesidad). El módulo Quotations no cambia.

## 6. Pasos

Cada paso escribe primero la prueba, la ve fallar y después hace el cambio. Un commit por paso. Las corridas van filtradas por nombre, en primer
plano, y el implementador no corre el gate. Si el RED es de compilación, la evidencia es la salida del build.

Los montos son los literales de la siembra: en `Fixed`, Anticipo de 40 % y 4000000 de base; en `Executed`, de 20 % y 2000000. El motivo de ejemplo es
«El cliente paga contra la primera entrega».

### Bloque A: la regla y lo que se guarda

1. **La regla y el bloqueo (CA-5 y CA-6).** Pruebas en `ProjectAdvanceTests`:
   - `TheAdvanceIsPendingOnlyWhileRequiredUnpaidAndNotWaived`: exigido y sin pagar, sí; sin exigir, con la exigencia quitada, pagado o sin hitos, no.
     Con dos hitos y uno pagado, sí; con los dos, no.
   - `AStoryDoesNotEnterInProgressWhileTheAdvanceIsPending`: desde `ToDo`, `InReview` y `Done`, `projects.project.advance_unpaid` con el campo
     `Column`; ni la columna, ni la versión, ni la actividad cambian.
   - `TheOtherColumnsStayFreeWhileTheAdvanceIsPending`: `ToDo` a `InReview`, `InReview` a `Done` y `InProgress` a `ToDo` pasan; `InProgress` a
     `InProgress` devuelve `false`.
   - `APausedProjectAnswersPausedBeforeTheAdvance`: `projects.project.paused`.

   Cambio: `ProjectAdvance.cs`, `Project.MoveStory` y los dos códigos. El handler pasa `false` hasta el paso 4.
2. **La exigencia quitada se guarda (CA-3).** Pruebas:
   - `ProjectAdvanceTests.TheWaiverKeepsItsTrimmedReason`: motivo recortado y fecha; en blanco o con 501 caracteres lanza.
   - `ProjectsMigrationTests.TheAdvanceWaiversUpOnlyCreatesItsTable`: una sola operación, `CreateTableOperation` sobre `project_advance_waivers`.
   - `ProjectAdvancePersistenceTests.AWaiverSurvivesTheRoundTripAndIsReadByTenant`: se lee desde otro scope por su empresa; con otra, no aparece.
   - `ProjectAdvancePersistenceTests.ASecondWaiverOfTheSameProjectIsNotPending`: el segundo guardado da `projects.project.advance_not_pending`.
   - `ProjectsTenantDataPurgerTests.ThePurgeLeavesNoProjectsRowOfTheTenantAndKeepsTheOther`: con la tabla nueva sembrada y en la lista.

   Cambio: entidad, mapeo, migración, repositorio, purgador y unidad de trabajo.
3. **El plan y los pagos se leen en lote (CA-2).** Pruebas:
   - `ProjectAdvancePersistenceTests.OnlyPaidMilestonesOfThoseProjectsAreListed`: con dos proyectos que comparten el id del hito y uno pagado, sale
     sólo el par de ése; los `Confirmed`, `Invoiced` y `Voided` y los de otra empresa no salen.
   - `ProjectAdvancePersistenceTests.ThePlansOfSeveralQuotationsAreReadAtOnce`: por `IProjectsBillingPlanSource` del host, con una cotización que
     exige el anticipo y otra que no; un id desconocido no viene. `AdvanceMilestones` trae el hito congelado y no los trampa de
     `project_plan_pricing`.
   - `ProjectAdvanceTriggerParityTests.TheAdvanceTriggerIsTheApprovalOneOfTheQuotation`: `ProjectsBillingPlan.ApprovalTrigger`,
     `ProjectMilestoneTrigger.Approval.ToString()` y el literal `"Approval"` son iguales.

   Cambio: `ProjectsPorts`, `ProjectBillingPlanReader`, `ProjectChargeRepository`, `ProjectsBillingPlanSource` y el parámetro `advanceRequired` de la
   siembra.

### Bloque B: los casos de uso (sin contenedores)

Pruebas en `ProjectAdvanceHandlerTests`, salvo donde se dice. Los pagos se logran con las transiciones de `ProjectCharge` (`Mark`, `SetInvoice`,
`SetPayment`), no con un doble que diga «pagado».

4. **Mover (CA-2, CA-4, CA-5 y CA-6).**
   - `MovingToInProgressWaitsForTheAdvance`: `advance_unpaid`, sin guardar ni auditar, y el proyecto sigue `Active`; con el cobro pagado, el mismo
     movimiento pasa; quitado el pago, otra historia vuelve a fallar.
   - `AVoidedAdvanceStillBlocks`: con el hito anulado, `advance_unpaid`.
   - `ABlankProjectOrAQuotationWithoutTheRequirementMovesFreely`: los dos casos.
   - `AStaleVersionIsAConflictBeforeTheAdvance`: `concurrency.conflict`.

   Cambio: `ProjectAdvanceReader`, su registro y `MoveProjectStoryHandler`.
5. **Quitar la exigencia (CA-3 y CA-5).**
   - `WaiveProjectAdvanceValidatorTests.TheReasonIsRequiredAndUpTo500Characters`: ausente, vacío, espacios y 501 fallan en `Reason`; 500 pasa.
   - `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey`: roja al nacer el validador; el snapshot suma una línea.
   - `WaivingTheRequirementIsAuditedAndUnblocks`: una entrada `projects.project.advance_waived` sobre el proyecto, con los dos nombres de campos y sin
     el motivo; la versión no cambia; mover pasa.
   - `WaivingWhatIsNotPendingFails`: en blanco, sin la exigencia, ya pagado y ya quitada, `advance_not_pending`, sin auditoría.
   - `AWaivedRequirementDoesNotComeBackWithThePaymentRemoved`: D-9.
   - `APausedProjectCanWaiveItsAdvance`: D-14.
   - `WaivingNeedsBillingManageInThatTenant`: sin el permiso y con otra empresa, `authorization.denied`.
   - `AnUnknownProjectIsNotFound`: `projects.project.not_found`.

   Cambio: comando, handler, validador, acción de auditoría y registro.
6. **El tablero (CA-4 y CA-8).**
   - `TheBoardShowsTheHoldWithItsAmountsToWhoBills`: `Fixed`, `Percent` 40, `Amount` 4000000 y `Waivable` `true`; el estado sigue `Active` y
     `AllowedActions` no cambia.
   - `TheBoardShowsTheHoldWithoutAmountsToTheRest`: con `projects.manage` y `projects.work`, `Percent` y `Amount` nulos y `Waivable` `false`.
   - `AnAdvanceAgreedByAmountHasNoPercent`: D-4. `TwoApprovalMilestonesAddUp`: D-2, con 30 % y 3000000 más 10 % y 1000000 dan 40 y 4000000, también
     con uno ya pagado.
   - `TheHoldIsNullWhenNothingBlocks`: pagado, quitada, sin exigencia y en blanco; en blanco `BillingMode` es `Executed`.

   Cambio: `ProjectBoardComposer`, DTO y `TestBoardComposer`. En el mismo commit, `ApproveAsync` de la siembra guarda un `ProjectPricing` `Fixed` sin
   hitos, porque una cotización aprobada siempre tiene precio y desde aquí el tablero lo lee. `ProjectsReadApiTests` se corre completa.
7. **La lista (CA-5 y CA-7).**
   - `TheListMarksTheProjectsWaitingForTheirAdvance`: de cuatro proyectos (pendiente, pagado, sin exigencia y en blanco) sólo el primero va en `true`.
   - `ProjectsSharingAMilestoneIdAreToldApart`: pagar uno no desmarca el otro.
   - `TheListFiltersByWaitingAdvance`: `true`, `false`, vacío y combinado con `status`; `TRUE` también vale.
   - `AnotherFilterValueFailsInItsField`: `quizas` da `validation.failed` en `waitingAdvance`.
   - `AProjectWhosePlanIsMissingIsNotWaiting`: D-18.

   Cambio: `ListProjectsHandler`, `ListProjectsQuery`, `ProjectListItemDto` y el parámetro del endpoint.

### Bloque C: las rutas (integración filtrada por nombre)

Pruebas en `ProjectAdvanceApiTests`, sobre un proyecto creado con `POST /from-quotation` y la siembra con `advanceRequired`. El pago va por las rutas
de la 633 y la 635. La ruta `waive` se escribe en el paso 10; antes, las pruebas de los pasos 8 y 9 fijan por HTTP lo que construyó el bloque B, y si
nacen en verde se dice en la evidencia del RED.

8. **El tablero y el movimiento (CA-4, CA-5, CA-6 y CA-8).**
   - `TheBoardShowsTheAdvanceHold`: con `projects.read` y `projects.billing.manage`, 40, 4000000 y `waivable` `true`; con `projects.read`, `percent` y
     `amount` en `null` y `waivable` `false`. El estado es `Active`. Deja `project_board_advance_hold.json` y
     `project_board_advance_hold_without_billing.json`.
   - `MovingToInProgressIs422InColumnAndTheRestIsFree`: 422 `projects.project.advance_unpaid` con `errors.column`, y la historia y la versión siguen
     iguales; después, a `InReview`, 200. Deja `project_story_move_advance_unpaid.json` y `project_story_move_other_column.json`.
   - `AnExecutedProjectAlsoWaitsForItsAdvance`: `billingMode` `Executed`, 20 y 2000000. Deja `project_board_advance_hold_executed.json`.
   - `ABlankProjectAndOneWithoutTheRequirementAreNeverBlocked`: `advanceHold` `null` y el movimiento a `InProgress` da 200 en los dos. Deja
     `project_board_blank_without_hold.json`.
   - `ProjectBillingApiTests.TheBoardRoutesStillCarryNoMoney`: con el anticipo exigido y sin `projects.billing.manage`, ningún monto sale en la lista,
     el tablero ni el alcance; se afirma además que `advanceHold` viene, con `percent` en `null`.

   Cambio: ninguno previsto.
9. **El tiempo y el pago (CA-1, CA-2 y CA-4).**
   - `TimeIsLoggedWhileTheProjectWaits`: arrancar y detener el cronómetro y registrar a mano responden como hoy. Deja
     `project_time_entry_while_waiting_advance.json` y `project_timer_start_while_waiting_advance.json`.
   - `PayingTheAdvanceUnblocksAndRemovingThePaymentBlocksAgain`: marcar y facturar no desbloquean; pagar deja `advanceHold` en `null` y el movimiento
     da 200; `DELETE …/payment` lo devuelve y otra historia da 422. La que ya estaba en `InProgress` sigue ahí y el proyecto, `Active`. Deja
     `project_board_advance_paid.json`, `project_story_move_after_advance_paid.json` y `project_board_advance_payment_removed.json`.

   Cambio: ninguno previsto.
10. **Quitar la exigencia por HTTP (CA-3).**
    - `WaivingTheRequirementUnblocksTheBoard`: con sólo `projects.billing.manage`, 204; `advanceHold` pasa a `null`, la versión del tablero no cambia, el
      movimiento da 200 y hay una fila de auditoría. Repetirla da 422 `advance_not_pending` sin otra fila. Deja `project_advance_waived.json` y
      `project_advance_waive_not_pending.json`.
    - `WaivingWithoutAReasonIs422InReason`: `errors.reason`, y sigue bloqueado. Deja `project_advance_waive_reason_required.json`.
    - `TwoWaivesAtOnceLeaveOne`: con `Task.WhenAll`, un 204 y un 422 `advance_not_pending`, y una sola fila de auditoría.
    - `WithoutBillingManageWaivingIs403`: con `projects.read`, `projects.manage` y `projects.work`. Deja `project_advance_waive_forbidden.json`.
    - `AnotherTenantInTheRouteIs403Never404`: `authorization.denied`. Deja `project_advance_waive_other_tenant_forbidden.json`.
    - `AnUnknownProjectIs404`: `projects.project.not_found`. Deja `project_advance_waive_project_not_found.json`.

    Cambio: la ruta.
11. **La lista por HTTP (CA-7).**
    - `TheListShowsAndFiltersTheWaitingProjects`: dos proyectos con los mismos ids de hito, uno pagado; `waitingAdvance` en cada fila, y con
      `?waitingAdvance=true` y `false`, uno cada vez. Deja `projects_list_waiting_advance.json` y `projects_list_waiting_advance_filtered.json`.
    - `AnInvalidWaitingAdvanceIs422`: `errors.waitingAdvance`. Deja `projects_list_waiting_advance_invalid.json`.

    Cambio: ninguno previsto.
12. **Documentación.** `README.md`, `.claude/rules/projects.md` y los dos comentarios que anuncian la pausa automática. Sin prueba: no cambia
    comportamiento.

Al final de cada bloque se corren una vez las clases tocadas. Al final del C, también `CompositionRootTests`, `ProjectsLayerTests`,
`PermissionPolicyCoverageTests`, `ValidationErrorKeyTests` y `TenantDeletionCoverageTests`.

Archivos de evidencia esperados, todos en `TestResults/evidencia`:

- De `TheBoardShowsTheAdvanceHold`: `project_board_advance_hold.json` y `project_board_advance_hold_without_billing.json`.
- De `MovingToInProgressIs422InColumnAndTheRestIsFree`: `project_story_move_advance_unpaid.json` y `project_story_move_other_column.json`.
- De `AnExecutedProjectAlsoWaitsForItsAdvance`: `project_board_advance_hold_executed.json`.
- De `ABlankProjectAndOneWithoutTheRequirementAreNeverBlocked`: `project_board_blank_without_hold.json`.
- De `TimeIsLoggedWhileTheProjectWaits`: `project_time_entry_while_waiting_advance.json` y `project_timer_start_while_waiting_advance.json`.
- De `PayingTheAdvanceUnblocksAndRemovingThePaymentBlocksAgain`: `project_board_advance_paid.json`, `project_story_move_after_advance_paid.json` y
  `project_board_advance_payment_removed.json`.
- De `WaivingTheRequirementUnblocksTheBoard`: `project_advance_waived.json` y `project_advance_waive_not_pending.json`.
- De `WaivingWithoutAReasonIs422InReason`: `project_advance_waive_reason_required.json`.
- De `WithoutBillingManageWaivingIs403`: `project_advance_waive_forbidden.json`.
- De `AnotherTenantInTheRouteIs403Never404`: `project_advance_waive_other_tenant_forbidden.json`.
- De `AnUnknownProjectIs404`: `project_advance_waive_project_not_found.json`.
- De `TheListShowsAndFiltersTheWaitingProjects`: `projects_list_waiting_advance.json` y `projects_list_waiting_advance_filtered.json`.
- De `AnInvalidWaitingAdvanceIs422`: `projects_list_waiting_advance_invalid.json`.

Cobertura: CA-1 en el paso 9; CA-2 en 3, 4 y 9; CA-3 en 2, 5 y 10; CA-4 en 4, 6, 8 y 9; CA-5 en 1, 4, 5, 7 y 8; CA-6 en 1, 4 y 8; CA-7 en 7 y 11;
CA-8 en 6 y 8.

## 7. Atajos prohibidos

- Guardar «esperando anticipo» como estado o columna, o actualizarlo desde los handlers de pago.
- Pausar el proyecto, o impedir registrar tiempo, mientras espera.
- Repetir la regla del anticipo en cada handler, o ponerla en el endpoint, el repositorio o el adaptador.
- Bloquear en el handler sin pasar por `Project.MoveStory`.
- Dar valor por defecto a `advancePending` o a `AdvanceRequired`, para no tocar las llamadas que ya existen.
- Leer los hitos de `ProjectPricing.Milestones`, o buscar los pagos sólo por id de hito.
- Una consulta de plan, de cobros o de exigencias quitadas por fila de la lista.
- SQL crudo sobre el `jsonb` de la cotización, o referenciar Quotations desde Projects.
- Mostrar el porcentaje o el monto sin `projects.billing.manage`, o sumar otro dato de dinero al tablero.
- Relajar `TheBoardRoutesStillCarryNoMoney`, o hacer que el tablero tolere una cotización sin plan para no corregir la siembra.
- Pedir el motivo y no guardarlo, o escribirlo en la auditoría.
- Subir la versión del proyecto al quitar la exigencia.
- Auditar por `IAuditRecorder`, en otra transacción o después del commit.
- Un `DROP`, `DELETE`, `UPDATE` o `ALTER` en el `Up`.
- Editar el snapshot de claves más allá de la línea nueva.
- Agregar campos, rutas, permisos o códigos fuera del contrato, o empezar el descuento del anticipo (rebanada 11).
- Pruebas tautológicas, acopladas a la implementación o con dobles fuera de los bordes; los esperados son los literales de la sección 6.
- Evidencia tomada a mano.
- Datos reales en una captura o `.json`: sólo seed.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y si `ProjectAdvanceReader` y el caso de uso van en un archivo o en dos.
- Cómo comparten `FindAsync` y `FindManyAsync` el mapeo de la fila en `ProjectsBillingPlanSource`.
- La redacción exacta de los mensajes de excepción, los comentarios XML, el README y la regla.
- La posición de los campos nuevos dentro de `ProjectBoardDto` y `ProjectListItemDto`.
- Unir pruebas de un mismo paso si comparten la siembra, sin perder ninguna afirmación ni archivo de evidencia.
