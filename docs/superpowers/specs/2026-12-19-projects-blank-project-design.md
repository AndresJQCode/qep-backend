# Proyectos: proyecto en blanco

Tarjeta 563 — `[backend] Proyectos: proyecto en blanco`. Rama `feature/projects-blank-project`, parte de `develop` `f61a459b1`.
Rebanada 4 de 8 de la entrega 2 de Proyectos; se apoya en la rebanada 1
(`docs/superpowers/specs/2026-12-19-projects-from-quotation-design.md`), la 2
(`docs/superpowers/specs/2026-12-19-projects-story-detail-edit-move-design.md`) y la 3
(`docs/superpowers/specs/2026-12-19-projects-story-out-of-scope-delete-epics-design.md`), las tres ya en `develop`.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> 563 - [backend] Proyectos: proyecto en blanco
> **Qué y por qué.** Crear un proyecto sin cotización detrás, con cliente obligatorio (P3, P12), para trabajos que no pasaron por una
> cotización de proyecto. Necesidad: https://trello.com/c/Xz3nDjlk. Rebanada 4 de 8.
> **Prototipo:** https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa «7 · Lista de proyectos» (botón «Nuevo proyecto en blanco»).
> **Contrato aprobado por el owner (2026-12-18, https://trello.com/c/Xz3nDjlk):** base `/api/v1/tenants/{tenantId}/projects`. Todo
> propuesto.
> - Rutas:
>   - `POST /projects` (`projects.manage`): `{name, customerId, responsibleMemberId}` → 201 con el proyecto `Active`, sin épicas ni
>     historias, `quotationId: null`. El cliente se valida por un puerto propio (adaptador en Bootstrapper); se guarda su nombre para la
>     lista.
>   - `GET /projects/{id}` de un proyecto en blanco: `quotationId` y `quotationNumber` `null`; `allowedActions` sin la de ver el alcance
>     cotizado; `quoted-scope` responde 404 `projects.project.no_quoted_scope` (ya en la rebanada 1).
> - Errores: 422 `projects.project.customer_required` (campo `customerId`); 422 `projects.project.customer_not_found` (campo
>   `customerId`; inactivo cuenta como no encontrado); 422 `projects.project.responsible_not_eligible` (campo `responsibleMemberId`);
>   validación de `name`.
> - Lo que no cambia: crear desde cotización (rebanada 1); historia nueva en un proyecto en blanco sin marca ni tipo de servicio
>   (rebanada 3).
> **Términos:**
> - **Proyecto en blanco**: proyecto sin cotización detrás; su cliente es obligatorio. — nuevo
> - **Proyecto** (`Project`): trabajo que ejecuta el alcance cotizado de una cotización de proyecto aprobada, o uno en blanco. — nuevo
> **Criterios de aceptación:**
> - `POST /projects` con nombre, cliente y responsable crea un proyecto sin épicas ni historias que aparece en `GET /projects` sin
>   cotización.
> - Sin cliente responde 422 `projects.project.customer_required`; con un cliente de otro tenant o inactivo, 422
>   `projects.project.customer_not_found`.
> - Sin `projects.manage` responde 403. Auditoría de la creación.
> **Fuera de esta rebanada:** fase opcional después (5), pausar (6).
> **Habilita:** https://trello.com/c/9vzdev5e (tarjeta [frontend])
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación (copiados de la tarjeta):

1. **CA-1.** `POST /projects` con nombre, cliente y responsable crea un proyecto sin épicas ni historias que aparece en `GET /projects`
   sin cotización.
2. **CA-2.** Sin cliente responde 422 `projects.project.customer_required`; con un cliente de otro tenant o inactivo, 422
   `projects.project.customer_not_found`.
3. **CA-3.** Sin `projects.manage` responde 403. Auditoría de la creación.

Fuera de esta rebanada: fase opcional después (5), pausar (6).

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa «7 · Lista de proyectos» (botón «Nuevo proyecto en blanco»).
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: API

## 2. Diseño

Casi todo vive en `Modules.Projects` (Domain → Application → Infrastructure → Api), más un adaptador nuevo en `Bootstrapper` y dos
adaptadores existentes de Clientes que aprenden la tabla nueva de referencias (ver «Integridad con Clientes»). **Ningún módulo gana una
referencia de proyecto nueva**: `Bootstrapper` ya referencia `Modules.Customers.Infrastructure` (`LoansCustomerLookup`) y
`Modules.Projects.Application`; `Modules.Projects.Infrastructure` ya referencia `BuildingBlocks.Infrastructure` (donde vive
`CustomerReferenceWrites`). `ProjectsLayerTests` no cambia y tiene que seguir en verde. **No hay migración**: las columnas que un
proyecto en blanco deja vacías (`quotation_id`, `quotation_number`, `quoted_scope`) ya son anulables desde `AddProjects`, y el índice
único `IX_projects_tenant_quotation` ya filtra `quotation_id IS NOT NULL`.

Términos de la tarjeta (mandan sobre el glosario):

- **Proyecto en blanco** (`Project` con `QuotationId == null`, creado por `Project.CreateBlank`): proyecto sin cotización detrás; su
  cliente es obligatorio. — nuevo (el paso 9 lo agrega a `docs/glosario.md`; hoy no está)
- **Proyecto** (`Project`): trabajo que ejecuta el alcance cotizado de una cotización de proyecto aprobada, o uno en blanco. — ya en
  `docs/glosario.md` con este mismo texto

Términos que ya existen y se usan: **Responsable del proyecto** (`ResponsibleMemberId`), **Alcance cotizado** (`QuotedScope`),
**Épica** (`ProjectEpic`), **Historia** (`ProjectStory`), **Fuera del alcance cotizado** (`OutOfScope`), **Cliente** (`Customer`, en
Projects una foto: `Project.CustomerId` + `Project.CustomerName`).

### Lo que ya está y no cambia

Verificado en el código de `develop` `f61a459b1`:

- `GET /projects` (`ListProjectsHandler`, `ProjectRepository.ListAsync`) ya lee `QuotationId`/`QuotationNumber` anulables
  (`ProjectListRow`, `ProjectListItemDto`) y `ListQuotationIdsWithProjectAsync` ya filtra `QuotationId != null`: un proyecto en blanco
  aparece con `quotationId`/`quotationNumber` `null` y no saca a ninguna cotización de `quotationsWithoutProject`. Sin cambio de código.
- `GET /projects/{id}` (`GetProjectHandler` + `ProjectBoardComposer`) ya manda `QuotationId`/`QuotationNumber` tal cual (nulos).
- `GET /projects/{id}/quoted-scope` (`GetProjectQuotedScopeHandler`) ya responde 404 `projects.project.no_quoted_scope` con
  `QuotedScope is null`.
- `Project.AddStory` / `RemoveStory` (rebanada 3) ya tratan `QuotationId is null` como proyecto en blanco: historia sin marca ni tipo
  de servicio, y cualquier historia sin tiempo se puede borrar.
- La política `projects.manage` ya está registrada (`ProjectsRegistration.AddProjectsModulePolicies`); no hay permiso nuevo.
- El código `projects.project.responsible_not_eligible` ya existe (`ProjectsErrorCodes.ResponsibleNotEligible`) y su chequeo es
  `IProjectsMemberDirectory.IsEligibleAsync`; se reusa tal cual.

### Dominio (`Modules.Projects.Domain`)

- `Project.CreateBlank(Guid tenantId, string name, Guid responsibleMemberId, Guid customerId, string customerName, DateTimeOffset now)`
  (nuevo, en `Project.cs`): `Id = Guid.CreateVersion7()`, `Name = NormalizeName(name)` (el mismo que `CreateFromQuotation`),
  `Status = Active`, `CustomerId = customerId` (`Guid.Empty` → `ArgumentException`: la red; el 422 con código lo da antes el handler),
  `CustomerName = SnapshotText.Fit(customerName, CustomerNameMaxLength)`, `QuotationId`, `QuotationNumber` y `QuotedScope` `null`,
  `ResponsibleMemberId`, `LastStoryNumber = 0`, `Version = 1`, `CreatedAt = UpdatedAt = now`, sin épicas ni historias y sin actividad
  pendiente (no hay historias, así que no hay actor que pedir). El `<summary>` de la clase suma «o uno en blanco» (el término de la
  tarjeta).
- `ProjectsErrorCodes.cs` (modificar): `CustomerRequired = "projects.project.customer_required"`,
  `CustomerNotFound = "projects.project.customer_not_found"`. `CustomerNotFound` vive en Domain porque lo usan Application (la
  consulta previa) e Infrastructure (la carrera con el borrado del cliente, abajo), como `QuotationHasProject`.

### Aplicación (`Modules.Projects.Application`)

Puerto nuevo en `ProjectsPorts.cs`, calco de `ILoansCustomerLookup.FindAsync` y del criterio de `IProjectsQuotationSource` («no decide
nada»):

```csharp
/// <summary>Lo que Proyectos lee de un cliente. El adaptador vive en Bootstrapper (Projects.Application no ve Customers) y no decide
/// nada: que un inactivo cuente como no encontrado lo decide el caso de uso. Un fusionado llega inactivo (Customer.ApplyMergedInto).</summary>
public sealed record ProjectsCustomerFacts(Guid Id, string Name, bool IsActive);

public interface IProjectsCustomerLookup
{
    /// <summary><c>null</c> si no existe en el tenant (uno de otro tenant no se alcanza).</summary>
    Task<ProjectsCustomerFacts?> FindAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken);
}
```

Caso de uso nuevo, en un archivo nuevo `BlankProjects.cs`:

| Pieza | Qué hace |
| --- | --- |
| `CreateBlankProjectCommand(Guid TenantId, CreateBlankProjectRequest Request)` → `ProjectBoardDto` | — |
| `CreateBlankProjectValidator : AbstractValidator<CreateBlankProjectRequest>` | `Name` y `ResponsibleMemberId` con **las mismas reglas y mensajes** que `CreateProjectFromQuotationValidator` («Escribe el nombre del proyecto.», «El nombre del proyecto admite hasta 200 caracteres.», «Elige el responsable del proyecto.»), **extraídas** a `ProjectWriteRules` (`internal static class`, extensiones `ProjectName<T>()` y `ResponsibleMember<T>()` sobre `IRuleBuilder`, calco de `ProjectStoryRules.StoryTitle`) y usadas por los dos validadores. `CustomerId` **no** va en el validador: el contrato le da su propio código (`customer_required`), y `ValidationException` siempre sale `validation.failed`. Claves: `name`, `responsibleMemberId`. |
| `CreateBlankProjectHandler` | En este orden: `ProjectsAuthorization.EnsureAsync(…, ProjectsPermissions.Manage, …)` (otra empresa en la ruta o sin permiso → 403 `authorization.denied`; módulo apagado → 403 `tenancy.module_not_enabled`) → validador (422 `validation.failed`) → `CustomerId` nulo o `Guid.Empty` → `ProjectsDomainException(ProjectsErrorCodes.CustomerRequired, …, { ["CustomerId"] = ["Elige el cliente del proyecto."] })` → `IProjectsCustomerLookup.FindAsync` nulo **o** `!IsActive` → `ProjectsDomainException(ProjectsErrorCodes.CustomerNotFound, …, { ["CustomerId"] = ["Ese cliente no existe o está inactivo; elige otro."] })` → `IProjectsMemberDirectory.IsEligibleAsync` falso → `ProjectsDomainException(ProjectsErrorCodes.ResponsibleNotEligible, …, { ["ResponsibleMemberId"] = ["Elige a alguien que pueda trabajar en proyectos."] })` (mismo mensaje que la rebanada 1, **extraído** a una fábrica compartida, no copiado) → `Project.CreateBlank(…, facts.Name, clock.UtcNow)` → `IProjectRepository.Add` → auditoría → `IProjectsUnitOfWork.SaveChangesAsync` → `ProjectBoardComposer.ComposeAsync`. |

- Auditoría por `IProjectsAuditPublisher` (no `IAuditRecorder`: su entrada se acumula en `TenancyDbContext` y se perdería sin error,
  ver el `<summary>` de `CreateProjectFromQuotationHandler`): acción `ProjectsAuditActions.ProjectCreated` (`projects.project.created`,
  la misma que crear desde cotización: es el mismo hecho), recurso `ProjectsAuditActions.Resources.Project`, `resourceId` el id del
  proyecto, `"success"`, campos `["name", "customerId", "responsibleMemberId"]`, en el mismo `SaveChanges` que el proyecto.
- Sin `ProjectsCaller`: crear un proyecto en blanco no deja actividad (no hay historias), así que no pide membresía activa; la auditoría
  lleva `executionContext.SubjectId`, como todo el módulo.
- DTO nuevo en `ProjectBoardDtos.cs`, con su motivo BFF en el `<summary>`:

  ```csharp
  /// Todo anulable: un campo ausente responde 422 con su clave en errors (name, customerId, responsibleMemberId) y no un 400 del binding.
  public sealed record CreateBlankProjectRequest(string? Name, Guid? CustomerId, Guid? ResponsibleMemberId);
  ```

- La respuesta es el `ProjectBoardDto` que ya devuelve `POST /from-quotation` (tablero vacío, `version` 1, `allowedActions` de
  `ProjectBoardActions.For`): la pantalla abre el tablero del proyecto recién creado sin otro viaje. El `<summary>` de `ProjectBoardDto`
  suma que en un proyecto en blanco `QuotationId`/`QuotationNumber` viajan `null` y que la pantalla decide «Ver alcance cotizado» por
  `QuotationId` (no hay acción para eso, ver desviaciones).

### Infraestructura (`Modules.Projects.Infrastructure`)

- `ProjectsUnitOfWork.SaveChangesAsync` (modificar): el `dbContext.SaveChangesAsync` del `try` pasa a
  `CustomerReferenceWrites.SaveHoldingAsync(dbContext, CustomerReferenceWrites.Collect(dbContext.ChangeTracker, ProjectCustomer), notFound, ct)`
  con `private static readonly CustomerReferenceSource ProjectCustomer = new(typeof(Project), nameof(Project.CustomerId), ProjectsErrorCodes.CustomerNotFound)`
  y `notFound` = `ProjectsDomainException(reference.NotFoundCode, …, { ["CustomerId"] = ["Ese cliente no existe o está inactivo; elige otro."] })`
  (calco de `LoansUnitOfWork` y `SchedulingUnitOfWork`). `Collect` sólo junta proyectos **nuevos** o con `CustomerId` modificado: mover,
  editar, agregar o borrar historias y épicas no toman el candado. Aplica a toda alta de proyecto, en blanco o desde cotización (ver
  «Integridad con Clientes»). Las ramas `catch` existentes no cambian.
- Sin cambios en `ProjectsDbContext`, `ProjectRepository`, `ProjectsTenantDataPurger` ni migraciones.

### API (`ProjectsEndpoints`)

En el grupo `/api/v1/tenants/{tenantId:guid}/projects`:

| Ruta | Política | Handler del endpoint | Produce |
| --- | --- | --- | --- |
| `POST /` | `ProjectsPermissions.Manage` | `CreateBlankProjectAsync(Guid tenantId, CreateBlankProjectRequest request, …)` → `Results.Created($"/api/v1/tenants/{tenantId}/projects/{created.Id}", created)` | 201 `ProjectBoardDto`; 403, 422 |

Sin `If-Match` (es un alta, como `POST /from-quotation`). `POST /` no choca con `GET /` ni con `POST /from-quotation`.

### Bootstrapper

- `ProjectsCustomerLookup(CustomersDbContext customers) : IProjectsCustomerLookup` (nuevo, `src/Bootstrapper/ProjectsCustomerLookup.cs`),
  calco de `LoansCustomerLookup.FindAsync`: proyección tipada `AsNoTracking()` de `Id`, `Name`, `IsActive` filtrando
  `TenantId == tenantId && Id == new CustomerId(customerId)`. Es LINQ sobre el modelo de Customers, no SQL crudo: no lee columnas por
  nombre y no suma entrada a `sql-entre-modulos`. No decide nada.
- `ProjectsRegistration` (modificar): `CreateBlankProjectHandler` y `CreateBlankProjectValidator` a mano en `AddProjectsModule`;
  `IProjectsCustomerLookup` → `ProjectsCustomerLookup` en `AddProjectsModuleAdapters`.

### Integridad con Clientes

Un proyecto en blanco es la primera fila de Proyectos cuya referencia al cliente no protege nadie más: el de un proyecto desde
cotización ya lo protege su cotización (el borrado de clientes se bloquea con `quotations`). Sin esto, borrar el cliente dejaría el
proyecto con un `customer_id` colgando y fusionarlo lo dejaría apuntando al fusionado. `.claude/rules/customers.md` lo fija: «Otra
referencia sin FK declara su `ReferenceLock`, no copia el protocolo», y todos los módulos que guardan un cliente como referencia de
negocio (Quotations, Loans, ServiceContracts, Support, Scheduling) bloquean su borrado «en cualquier estado» y se mueven en la fusión.
Esta rebanada aplica ese precedente; no decide producto nuevo:

1. **Escritor:** el candado compartido en `ProjectsUnitOfWork` (arriba). Si el borrado gana la carrera, el alta espera su commit, ve el
   cliente borrado y responde 422 `projects.project.customer_not_found` sin guardar nada.
2. **Borrado:** `CustomerDeletionBlockReasons.Projects = "projects"` (nuevo, en `BulkDeleteCustomers.cs`), en `Ordered` después de
   `SchedulingAppointments` y antes de `BlockedContact` (que sigue último: es el único que se resuelve desbloqueando).
   `CustomerDeletionReferences.FindBlockersCoreAsync` suma
   `SELECT DISTINCT customer_id AS "Value" FROM projects.projects WHERE tenant_id = {tenantId} AND customer_id = ANY({ids})`: cualquier
   proyecto, en cualquier estado, bloquea (incluye los de cotización, que ahora traen `["quotations", "projects"]`). El `<summary>`
   («Lo que lee por nombre») suma `projects.projects.customer_id`.
3. **Fusión:** `CustomerMergeReferences.MoveCoreAsync` suma
   `UPDATE projects.projects SET customer_id = {survivorId} WHERE tenant_id = {tenantId} AND customer_id = ANY({ids})`, sin subir
   `version` (F15, como `loans.loans`) y antes de la de Shopify, que sigue última. La foto `customer_name` no se toca (precedente:
   `pos.sales`). `CountAsync` no cambia: sumar una columna cambiaría la vista previa de la fusión del frontend (precedente escrito en ese
   mismo archivo para Billing). Esto cierra también el hueco de la rebanada 1: hoy un proyecto desde cotización se queda con el id del
   fusionado.

### Desviaciones del contrato (se nombran en el comentario de cierre)

- **No hay acción «ver el alcance cotizado» que quitar** (`src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs`,
  `ProjectBoardAction`): las rebanadas 1 a 3 nunca la crearon, y el frontend decide el botón por `quotationId`
  (`qep-frontend` `develop`, `src/features/projects/pages/project-board-page.tsx:124`). `allowedActions` de un proyecto en blanco es la
  misma lista que la de uno desde cotización para el mismo usuario y nunca trae una acción de alcance cotizado; lo fija una prueba
  (paso 5). Agregar `ViewQuotedScope` cambiaría el contrato del tablero de los proyectos con cotización.
- **Orden de los 422** (`BlankProjects.cs`): `validation.failed` (nombre, responsable) sale antes que `customer_required`, y éste antes
  que `customer_not_found` y `responsible_not_eligible`. Un cuerpo sin nombre y sin cliente marca primero `name`; al corregirlo, marca
  `customerId`. No se pueden juntar: `ValidationException` siempre responde `validation.failed`, y el contrato pide su propio código
  para el cliente.
- **El borrado de clientes gana el motivo `projects`** (`BulkDeleteCustomers.cs`, `CustomerDeletionReferences.cs`): cambia la respuesta
  de `POST /customers/bulk-delete` (valor nuevo en `blocked[].reasons`). El frontend ya muestra un motivo desconocido tal cual
  (`qep-frontend` `src/features/customers/types/customer-bulk-delete.ts`, `describeBlockReasons`); la etiqueta («tiene proyectos») va a
  la tarjeta `[frontend]`. Motivo: la sección «Integridad con Clientes».
- **La fusión de clientes mueve `projects.projects.customer_id`** (`CustomerMergeReferences.cs`), también para los proyectos desde
  cotización. Sin cambio de contrato.
- **Toda alta de proyecto toma el candado compartido del cliente** (`ProjectsUnitOfWork.cs`), también `POST /from-quotation`: una
  sentencia más por alta. Una carrera con el borrado responde 422 `projects.project.customer_not_found` (en un alta desde cotización no
  puede pasar: el borrado lo bloquea la cotización).
- **Un cliente desactivado entre la consulta y el guardado se guarda igual**: el candado cubre la existencia, no `IsActive`. Es el mismo
  límite de todos los escritores de `CustomerReferenceLock`.
- **`ProjectPersistenceTests.NewProject` pasa a pedir un cliente sembrado**: con el candado, un `customerId` inventado responde
  `customer_not_found` al guardar. Es un cambio para que las pruebas existentes sigan pasando, no cambia lo que afirman.

### Revisión de migraciones

No hay migración en esta rebanada: ningún `Up` nuevo que revisar. La sesión que cierra lo dice así al owner («sin migraciones»).

### Decisiones abiertas

Ninguna para el owner. Para la sesión que cierra: la etiqueta del motivo `projects` del borrado de clientes («tiene proyectos») va a la
tarjeta `[frontend]` https://trello.com/c/9vzdev5e o a una tarjeta `[frontend]` nueva, con el contrato de `POST /customers/bulk-delete`
(`blocked[].reasons`).

### Alternativas descartadas

- **Camino corto: SQL crudo `SELECT name, is_active FROM customers.customers` en el adaptador.** Suma una lectura por nombre (entrada en
  `sql-entre-modulos`, renombrar compila y rompe) cuando la proyección tipada sobre `CustomersDbContext` (`LoansCustomerLookup`) ya existe.
- **Reusar `IQuotationCustomerLookup` o `ICustomerRepository` completos.** Cargan libreta de direcciones, ciudades y tasas para leer un
  nombre y un booleano; y el puerto de Quotations es de otro módulo.
- **Que el adaptador devuelva `null` para un inactivo.** Pondría la regla «inactivo cuenta como no encontrado» en Bootstrapper; el
  adaptador no decide (criterio de `ProjectsQuotationSource`).
- **`CustomerId` en el validador.** Saldría `validation.failed`, no `customer_required`.
- **No tocar Clientes (dejar el proyecto en blanco colgando al borrar o fusionar).** Rompe `.claude/rules/customers.md` y el precedente
  de todos los módulos con referencia de negocio al cliente.
- **Candado sólo para proyectos en blanco.** `CustomerReferenceSource` no admite un filtro por fila; agregarlo sería cambiar
  `BuildingBlocks` (patrón nuevo) para ahorrar un candado consultivo por alta.
- **Contar los proyectos en la vista previa de la fusión.** Cambia `CustomerMergeReferenceCounts` y la pantalla de fusión; el precedente
  de Billing lo dejó fuera.
- **Nombre del cliente en vivo.** Decisión de la rebanada 1 (foto `customer_name`, precedente `ServiceVariantSnapshot`); la lista busca
  por ella.
- **Acción nueva `ViewQuotedScope`.** Ver desviaciones.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| `Project.CreateBlank` | `src/Modules/Projects/Modules.Projects.Domain/Project.cs` (`CreateFromQuotation`, `NormalizeName`, `SnapshotText.Fit`) |
| `IProjectsCustomerLookup` y `ProjectsCustomerFacts` | `src/Modules/Loans/Modules.Loans.Application/ILoansCustomerLookup.cs`, `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs` (`IProjectsQuotationSource`) |
| `ProjectsCustomerLookup` (Bootstrapper) | `src/Bootstrapper/LoansCustomerLookup.cs` (`FindAsync`) |
| `CreateBlankProjectHandler` | `src/Modules/Projects/Modules.Projects.Application/ProjectsFromQuotation.cs` (`CreateProjectFromQuotationHandler`) |
| `ProjectWriteRules` (reglas compartidas de validador) | `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (`ProjectStoryRules.StoryTitle`) |
| Endpoint `POST /` con `Location` | `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (`CreateFromQuotationAsync`) |
| Registro de handler, validador y adaptador | `src/Bootstrapper/Registration/ProjectsRegistration.cs` |
| Candado compartido del cliente en la unidad de trabajo | `src/Modules/Loans/Modules.Loans.Infrastructure/Persistence/LoansUnitOfWork.cs`, `src/Modules/Scheduling/Modules.Scheduling.Infrastructure/Persistence/SchedulingUnitOfWork.cs` |
| Prueba del candado contra el borrado | `tests/Modules/Loans/Modules.Loans.IntegrationTests/CustomerReferenceLockApiTests.cs` (`CreatingALoanWaitsForTheDeletionAndThenFails`, `WithoutADeletionNothingChanges`) |
| Cliente sembrado por SQL en pruebas | `tests/Modules/Loans/Modules.Loans.IntegrationTests/LoansApiHarness.cs` (`SeedCustomerAsync`) |
| Motivo nuevo de bloqueo del borrado | `src/Bootstrapper/CustomerDeletionReferences.cs` (`SchedulingAppointments`), `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerDeletionAcrossModulesTests.cs` (`Blockers`, `SeedBlockerAsync`) |
| Tabla nueva en la fusión | `src/Bootstrapper/CustomerMergeReferences.cs` (`loans.loans`, `scheduling.appointments`), `tests/Bootstrapper/Bootstrapper.UnitTests/CustomerMergeReferencesTests.cs` (`ReferenceColumns`, réplicas), `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/CustomerMergeAcrossModulesApiTests.cs` (`TheRealAdapterRunsAgainstTheMigratedSchema`, `InsertLoanAsync`) |
| Pruebas de alta por la API con evidencia | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsFromQuotationApiTests.cs` |
| Dobles de puertos en unitarias | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` (`FakeProjectsQuotationSource`, `FakeProjectsMemberDirectory`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Aislamiento de tenant, doble capa»: política `ProjectsPermissions.Manage` en `POST /` y
  `ProjectsAuthorization.EnsureAsync` en el handler; otra empresa en la ruta es 403, nunca 404. Todo método del puerto nuevo recibe
  `tenantId`; un cliente de otro tenant no se alcanza y responde 422 `customer_not_found` (el código del contrato), no 404.
- `CLAUDE.md`, «Un permiso nuevo necesita dos mitades»: no hay permiso nuevo; `projects.manage` y su política ya están en
  `ProjectsRegistration`.
- `CLAUDE.md`, «Las APIs se construyen como backend for frontend»: la respuesta es el tablero entero (la pantalla lo abre), `null`
  explícito en `quotationId`/`quotationNumber`, motivo escrito en el `<summary>` de `CreateBlankProjectRequest` y de `ProjectBoardDto`.
- `CLAUDE.md`, «Un caso de uso con texto libre lleva validador de FluentValidation aunque el dominio ya valide» y «Ningún status HTTP se
  arma a mano»: `name` en el validador; `customer_required`, `customer_not_found` y `responsible_not_eligible` como
  `ProjectsDomainException` con campo; mapeo central en `src/Api/ApiExceptionHandler.cs` (`IHasFieldErrors` → mapa `errors`).
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeyTests.cs`: el validador nuevo suma dos líneas a
  `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (`CreateBlankProjectValidator | . | name` y
  `| . | responsibleMemberId`); la extracción de reglas no cambia las de `CreateProjectFromQuotationValidator`. Se regenera desde
  `ValidationErrorKeys.actual.txt` y se revisa línea por línea. Tocarlo puede disparar «Requiere autorización del owner» del gate: no
  frena, se nombra en el cierre.
- `CLAUDE.md`, «Traducir errores de base va en Infrastructure»: la carrera con el borrado del cliente la traduce `ProjectsUnitOfWork`
  (`notFound` de `CustomerReferenceWrites`), no Application.
- `CLAUDE.md`, «Auditoría y outbox en la misma transacción»: `IProjectsAuditPublisher` en el mismo `SaveChanges` (que ahora corre bajo
  el candado); la prueba afirma la fila de auditoría, no sólo el 201.
- `CLAUDE.md`, «Convenciones del backend» y `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: Projects lee el cliente
  por un puerto propio con adaptador en Bootstrapper; ninguna referencia nueva entre módulos y ninguna prueba de arquitectura cambia.
- `.claude/rules/customers.md`, «`CustomerReferenceLock` serializa el borrado contra quien referencia al cliente» y «Otra referencia sin
  FK declara su `ReferenceLock`, no copia el protocolo»: `ProjectsUnitOfWork` usa `CustomerReferenceWrites` (fachada de `ReferenceLock`);
  exige `READ COMMITTED` (la transacción por defecto; `SaveHoldingAsync` abre una si no hay). El paso 9 suma Projects a la lista de
  quienes toman el candado.
- `.claude/rules/sql-entre-modulos.md`: `CustomerDeletionReferences` y `CustomerMergeReferences` leen y escriben
  `projects.projects (tenant_id, customer_id)` por nombre. Renombrar esas columnas compila y deja el borrado o la fusión de clientes en
  500 (`42703`); lo amarran `CustomerDeletionAcrossModulesTests` y `CustomerMergeAcrossModulesApiTests.TheRealAdapterRunsAgainstTheMigratedSchema`
  (esquema migrado). El paso 9 suma esa entrada.
- `.claude/rules/tenancy-y-servicios.md`, «Eliminar una empresa»: no hay tabla nueva; `ProjectsTenantDataPurger` no cambia.
- `.claude/rules/pruebas-y-entorno-local.md`, «El stub de desarrollo concede sólo los permisos de tenancy»: cada cliente pide
  `projects.*` (y los de clientes para sembrar, desactivar y borrar) por `X-Permissions`. Quién es elegible se calcula con los roles de
  la base: los miembros se siembran con roles reales (`ProjectsQuotationSeed.SeedMembersAsync`).
- `CLAUDE.md`, «`docs/estado.md` se actualiza en `develop`, al mergear»: la rama no lo toca.
- `CLAUDE.md`, «Cómo se escriben los mensajes» (tuteo en los mensajes de § 2) y «Edita los `.cs` con la herramienta de edición» (sin
  mojibake en «Elige el cliente del proyecto.», «Ese cliente no existe o está inactivo; elige otro.»).

## 5. Archivos

Dominio (`src/Modules/Projects/Modules.Projects.Domain/`):

- `Project.cs` (modificar): `CreateBlank` y el `<summary>` con «o uno en blanco».
- `ProjectsErrorCodes.cs` (modificar): `CustomerRequired`, `CustomerNotFound`.

Aplicación (`src/Modules/Projects/Modules.Projects.Application/`):

- `BlankProjects.cs` (nuevo): `CreateBlankProjectCommand`, `CreateBlankProjectValidator`, `CreateBlankProjectHandler`.
- `ProjectsFromQuotation.cs` (modificar): `CreateProjectFromQuotationValidator` usa `ProjectWriteRules`; el 422 de responsable no
  elegible sale de la fábrica compartida.
- `ProjectWriteRules.cs` (nuevo): reglas `ProjectName` y `ResponsibleMember` y la fábrica del `ProjectsDomainException` de responsable no
  elegible, compartidas por las dos altas.
- `ProjectsPorts.cs` (modificar): `IProjectsCustomerLookup` y `ProjectsCustomerFacts`.
- `ProjectBoardDtos.cs` (modificar): `CreateBlankProjectRequest`; `<summary>` de `ProjectBoardDto`.

Infraestructura (`src/Modules/Projects/Modules.Projects.Infrastructure/`):

- `Persistence/ProjectsUnitOfWork.cs` (modificar): guardar con el candado compartido del cliente.

API: `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (modificar): `POST /`.

Bootstrapper y Clientes:

- `src/Bootstrapper/ProjectsCustomerLookup.cs` (nuevo): adaptador de `IProjectsCustomerLookup`.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs` (modificar): handler, validador y adaptador.
- `src/Modules/Customers/Modules.Customers.Application/BulkDeleteCustomers.cs` (modificar): `CustomerDeletionBlockReasons.Projects` en
  `Ordered`.
- `src/Bootstrapper/CustomerDeletionReferences.cs` (modificar): el `SELECT` de `projects.projects` y el `<summary>`.
- `src/Bootstrapper/CustomerMergeReferences.cs` (modificar): el `UPDATE` de `projects.projects` y el `<summary>`.

Pruebas:

- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTests.cs` (modificar): `CreateBlank`.
- `tests/Modules/Projects/Modules.Projects.UnitTests/CreateBlankProjectValidatorTests.cs` (nuevo): el validador.
- `tests/Modules/Projects/Modules.Projects.UnitTests/CreateBlankProjectHandlerTests.cs` (nuevo): orden de los errores, foto del nombre y
  auditoría.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` (modificar): `FakeProjectsCustomerLookup`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsBlankApiTests.cs` (nuevo): `POST /` y las lecturas de un proyecto en
  blanco.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsCustomerReferencesApiTests.cs` (nuevo): candado contra el borrado y
  motivo `projects` en el borrado de clientes.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs` (modificar): `SeedCustomerAsync(factory, tenantId,
  name, active = true)` (copia de `LoansApiHarness.SeedCustomerAsync` con `is_active`), `CreateBlankProjectAsync` (el `POST /` de las
  pruebas) y el `<summary>` de `InsertBlankProjectAsync` (deja de decir que ninguna ruta escribe ese estado; sigue siendo la siembra por
  SQL de las pruebas de la rebanada 3).
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsQuotationSeed.cs` (modificar): `CreateCustomerAsync` con el tenant
  como parámetro (hoy fijo en `TenantId`), si el implementador lo usa para el otro tenant.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPersistenceTests.cs` (modificar): `NewProject` recibe el id de un
  cliente sembrado.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsTenantDataPurgerTests.cs` (modificar): siembra un cliente por empresa
  para `NewProject`.
- `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerDeletionAcrossModulesTests.cs` (modificar): filas `project` en
  `Blockers` y en `SeedBlockerAsync`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CustomerMergeReferencesTests.cs` (modificar): réplica de `projects.projects` en
  `ReferenceColumns`, y su `version` en la prueba de que sólo la de campañas sube.
- `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/CustomerMergeAcrossModulesApiTests.cs` (modificar): un proyecto por SQL del
  fusionado, del que queda y del otro tenant.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (modificar): las dos claves del validador nuevo.

Documentación: `README.md` (modificar: sección «Proyectos (proyecto en blanco)» después de la de la rebanada 3), `docs/glosario.md`
(modificar: **Proyecto en blanco**), `.claude/rules/customers.md` (modificar: Projects entre los que toman `CustomerReferenceLock`),
`.claude/rules/sql-entre-modulos.md` (modificar: `projects.projects (tenant_id, customer_id)` en el borrado y la fusión de clientes).
`docs/estado.md` no se toca en la rama.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso (conventional commits en inglés). RED antes que GREEN con evidencia
literal de ambos; un RED que falla por compilación se evidencia con la salida del build. Las de integración se corren filtradas por
clase o por nombre, una clase a la vez:
`dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter "FullyQualifiedName~<Clase>"` (en Windows, más
`-e DOCKER_HOST=npipe://./pipe/kiri`). El implementador **no** corre el gate.

Datos de seed (inventados, fijos, los de `ProjectsQuotationSeed`; ninguno real): «Lina Líder» (`admin`), «Walter Trabajador» (sólo
`projects.work`), «Ada Asesora» (`advisor`), «Sara Suspendida» (`admin`, `Suspended`); el cliente «Verde Esencial S.A.S.» por la API de
clientes (`CreateCustomerAsync` con el cliente de Lina); para la cotización, `SetUpApprovedAsync` («Portal de pacientes»). Clientes por
SQL con `ProjectsApiHarness.SeedCustomerAsync`: «Cliente de otra empresa» en `OtherTenantId`, «Clínica Norte» (sin cotización, para el
borrado) y los de `NewProject`. Proyecto en blanco: «Mantenimiento del portal», responsable Walter.

Archivos de evidencia esperados en `TestResults/evidencia/` (los deja `ProjectsApiHarness.SendAsync(…, evidenceFile:)`, que llama
`ApiEvidence.WriteAsync`; sólo datos de seed):

| Archivo | Prueba que lo deja |
| --- | --- |
| `projects_create_blank.json` | `ProjectsBlankApiTests.CreatingABlankProjectReturnsItActiveWithoutEpicsNorStories` |
| `projects_list_with_blank.json` | `ProjectsBlankApiTests.TheBlankProjectIsListedWithoutQuotation` |
| `projects_board_blank.json` | `ProjectsBlankApiTests.TheBlankBoardHasNoQuotationNorQuotedScopeAction` |
| `projects_blank_quoted_scope_not_found.json` | `ProjectsBlankApiTests.TheBlankBoardHasNoQuotationNorQuotedScopeAction` |
| `projects_create_blank_customer_required.json` | `ProjectsBlankApiTests.WithoutCustomerItIsCustomerRequired` |
| `projects_create_blank_customer_other_tenant.json` | `ProjectsBlankApiTests.ACustomerOfAnotherTenantOrInactiveIsCustomerNotFound` |
| `projects_create_blank_customer_inactive.json` | `ProjectsBlankApiTests.ACustomerOfAnotherTenantOrInactiveIsCustomerNotFound` |
| `projects_create_blank_responsible_not_eligible.json` | `ProjectsBlankApiTests.AResponsibleWithoutWorkNorManageIsNotEligible` |
| `projects_create_blank_name_required.json` | `ProjectsBlankApiTests.TheNameIsValidated` |
| `projects_create_blank_forbidden.json` | `ProjectsBlankApiTests.WithoutProjectsManageCreatingIs403` |
| `projects_customer_delete_blocked.json` | `ProjectsCustomerReferencesApiTests.ACustomerWithABlankProjectCannotBeDeleted` |

### Bloque 1 — dominio, puerto y caso de uso

**Paso 1 — `Project.CreateBlank` (CA-1).** Pruebas primero, unitarias en `ProjectTests`:

- `CreatingABlankProjectHasNoQuotationEpicsNorStories`: `CreateBlank(tenant, "  Mantenimiento del portal  ", walter, cliente,
  "Verde Esencial S.A.S.", now)` → `Name` «Mantenimiento del portal», `Status` `Active`, `Version` 1, `CustomerId` y `CustomerName` los
  dados, `QuotationId`, `QuotationNumber` y `QuotedScope` `null`, `Epics` y `Stories` vacías, `LastStoryNumber` 0, `OutOfScopeCount` 0,
  `StoriesDone` 0, `PullActivity()` vacía, `CreatedAt == UpdatedAt == now`.
- `ABlankProjectNeedsANameAndACustomer`: nombre vacío o de 201 caracteres → `ArgumentException`; `Guid.Empty` como cliente →
  `ArgumentException`; un nombre de cliente de 250 caracteres queda en 200.
- `TheFirstStoryOfABlankProjectIsHU1WithoutMarkNorServiceType`: `AddStory("Ajustar el formulario de citas", null, <tipo>, actor, now)`
  → `Key` `HU-1`, `OutOfScope` falso, `ServiceTypeId` `null`, `Version` 2 (lo de la rebanada 3, ahora sobre un proyecto en blanco real).

RED: no compila (`CreateBlank`). Cambio: `Project.CreateBlank`, `<summary>` de `Project`.

**Paso 2 — validador y reglas compartidas (CA-1).** Pruebas primero, `CreateBlankProjectValidatorTests`: `Name` nulo, vacío, sólo
espacios o de 201 → error en `Name` con los mensajes de § 2; 200 pasa; `ResponsibleMemberId` nulo o `Guid.Empty` → error en
`ResponsibleMemberId`; `CustomerId` nulo **no** da error de validador (lo responde el handler con su código). Las de
`CreateProjectFromQuotationValidatorTests` siguen verdes con las reglas extraídas. RED: no compila. Cambio: `CreateBlankProjectRequest`,
`ProjectWriteRules`, `CreateBlankProjectValidator`, `CreateProjectFromQuotationValidator` sobre las reglas extraídas. Regenera
`ValidationErrorKeys.snapshot.txt` y revisa que sólo sume `CreateBlankProjectValidator | . | name` y `| . | responsibleMemberId`.

**Paso 3 — el caso de uso (CA-1, CA-2, CA-3).** Pruebas primero, unitarias en `CreateBlankProjectHandlerTests` con
`FakeProjectsCustomerLookup` y `FakeProjectsMemberDirectory` (puertos hacia otros módulos: el borde), `FakeProjectRepository`,
`FakeProjectsUnitOfWork` y `FakeProjectsAuditPublisher`:

- `AMissingCustomerIsCustomerRequired`: `CustomerId` nulo y `Guid.Empty` → `ProjectsDomainException` `projects.project.customer_required`
  con clave `CustomerId`; nada agregado, auditado ni guardado.
- `AnUnknownOrInactiveCustomerIsCustomerNotFound`: el doble sin el cliente, y con el cliente `IsActive = false` →
  `projects.project.customer_not_found` con clave `CustomerId`; nada guardado.
- `AResponsibleWhoCannotWorkIsNotEligible`: cliente activo, responsable no elegible → `projects.project.responsible_not_eligible` con
  clave `ResponsibleMemberId`.
- `TheNameIsCheckedBeforeTheCustomer`: nombre vacío y sin cliente → `ValidationException` con `Name` (no `customer_required`).
- `ABlankProjectKeepsTheCustomerNameAndIsAudited`: cliente «Verde Esencial S.A.S.» activo y Walter elegible → el DTO trae
  `QuotationId`/`QuotationNumber` `null`, `CustomerName` «Verde Esencial S.A.S.», `Epics` y `Stories` vacías; el repositorio tiene el
  proyecto; una entrada `projects.project.created` con campos `["name", "customerId", "responsibleMemberId"]`; un guardado.
- `WithoutProjectsManageItIsForbidden`: contexto sólo con `projects.read` → `RequestForbiddenException` `authorization.denied`
  (`ProjectsAuthorization.Denied`), nada guardado.

RED: no compila (`CreateBlankProjectHandler`, `IProjectsCustomerLookup`). Cambio: `IProjectsCustomerLookup` y `ProjectsCustomerFacts`,
`ProjectsErrorCodes.CustomerRequired`/`CustomerNotFound`, `CreateBlankProjectHandler`, la fábrica compartida del 422 de responsable
(usada también por `CreateProjectFromQuotationHandler`; `ProjectFromQuotationHandlerTests` sigue verde).

### Bloque 2 — API, adaptador y lecturas

**Paso 4 — `POST /projects` (CA-1, CA-3).** Pruebas primero, integración en `ProjectsBlankApiTests` (cliente por la API, miembros del
seed):

- `CreatingABlankProjectReturnsItActiveWithoutEpicsNorStories`: con `CreateManager`, `POST /projects`
  `{name: "Mantenimiento del portal", customerId, responsibleMemberId: Walter}` → 201, `Location` `/api/v1/tenants/{t}/projects/{id}`,
  cuerpo con `status` `Active`, `version` 1, `customerId`, `customerName` «Verde Esencial S.A.S.», `quotationId` y `quotationNumber`
  `null` (la propiedad existe con `null`), `responsibleMemberId` y `responsibleName` «Walter Trabajador», `epics` y `stories` `[]`,
  `outOfScopeCount`, `storiesDone` y `storiesTotal` 0, `allowedActions` `["CreateStory", "CreateEpic", "RenameEpic"]`;
  `GET /projects/{id}` devuelve el mismo cuerpo; `CountAuditEntriesAsync(factory, "projects.project.created", id)` es 1. Deja
  **`projects_create_blank.json`**.
- `TheNameIsValidated`: `name: ""` → 422 `validation.failed` con `errors` exactamente `name` (deja
  **`projects_create_blank_name_required.json`**); 201 caracteres → `errors.name`. Ningún proyecto creado.
- `WithoutProjectsManageCreatingIs403`: `CreateReader` y `CreateWorkerClient(Walter)` → 403 `authorization.denied` (deja
  **`projects_create_blank_forbidden.json`** el del worker); el manager pidiendo `/tenants/{OtherTenantId}/projects` → 403. La lista
  sigue vacía.

RED: 404/405 de la ruta (salida de la prueba). Cambio: `ProjectsCustomerLookup`, la ruta `POST /`, el registro del handler, el validador
y el adaptador; `SeedCustomerAsync` y `CreateBlankProjectAsync` en el harness.

**Paso 5 — cliente y responsable (CA-2).** Pruebas primero, en `ProjectsBlankApiTests`:

- `WithoutCustomerItIsCustomerRequired`: sin `customerId` → 422 `projects.project.customer_required` con `errors` exactamente
  `customerId` (deja **`projects_create_blank_customer_required.json`**); `customerId: "00000000-0000-0000-0000-000000000000"` → el
  mismo 422. Ningún proyecto creado.
- `ACustomerOfAnotherTenantOrInactiveIsCustomerNotFound`: «Cliente de otra empresa» (sembrado en `OtherTenantId`) → 422
  `projects.project.customer_not_found` con `errors.customerId` (deja **`projects_create_blank_customer_other_tenant.json`**); el cliente
  del seed desactivado por `POST /customers/{id}/deactivate` → el mismo 422 (deja **`projects_create_blank_customer_inactive.json`**);
  un id inventado → el mismo 422. Ningún proyecto creado.
- `AResponsibleWithoutWorkNorManageIsNotEligible`: «Ada Asesora» → 422 `projects.project.responsible_not_eligible` con
  `errors.responsibleMemberId` (deja **`projects_create_blank_responsible_not_eligible.json`**); «Sara Suspendida» → el mismo 422.

RED: lo que falle de la cadena (si el paso 4 ya la dejó entera, estas pruebas pasan a la primera: el RED de esta lógica es el del
paso 3 y se dice así en el reporte, sin inventar un rojo). Cambio: el que haga falta.

**Paso 6 — un proyecto en blanco en las lecturas (CA-1).** Pruebas primero, en `ProjectsBlankApiTests`:

- `TheBlankProjectIsListedWithoutQuotation`: con `SetUpApprovedAsync` (cotización aprobada «Portal de pacientes» sin proyecto) se crea
  el proyecto en blanco; `GET /projects` con el manager → una fila «Mantenimiento del portal» con `quotationId` y `quotationNumber`
  `null`, `customerName` «Verde Esencial S.A.S.», `responsibleName` «Walter Trabajador», `status` `Active`, `storiesDone`,
  `storiesTotal` y `epicsTotal` 0; `quotationsWithoutProject` sigue trayendo «Portal de pacientes». Deja
  **`projects_list_with_blank.json`**. `q=esencial` (el cliente) y `q=mantenimiento` (el proyecto) → la fila.
- `TheBlankBoardHasNoQuotationNorQuotedScopeAction`: con un cliente `projects.read` + `projects.work` + `projects.manage`,
  `GET /projects/{blank}` → `quotationId`/`quotationNumber` `null` y `allowedActions` `["MoveStory", "EditStory", "CreateStory",
  "CreateEpic", "RenameEpic"]`, igual a la del proyecto creado desde la cotización del seed con el mismo cliente (deja
  **`projects_board_blank.json`**); `GET /projects/{blank}/quoted-scope` → 404 `projects.project.no_quoted_scope` (deja
  **`projects_blank_quoted_scope_not_found.json`**).
- `ANewStoryInABlankProjectCreatedByTheRouteHasNoMark`: `POST /projects/{blank}/stories` con `CreateManagerMemberClient(Lina)`,
  `If-Match: "1"` y un `serviceTypeId` inventado → 201 `HU-1`, `outOfScope` falso, `serviceTypeId` `null` (lo que no cambia de la
  rebanada 3, ahora sobre un proyecto creado por la ruta).

RED: si pasan a la primera (las lecturas ya existen, § 2), el reporte lo dice así: son pruebas de regresión sobre un estado nuevo, y su
rojo de control es comentar el `POST /` (no se commitea). Cambio: ninguno esperado; si una falla, el arreglo va en su capa.

### Bloque 3 — integridad con Clientes y documentación

**Paso 7 — candado compartido y motivo `projects` en el borrado (CA-1).** Pruebas primero:

- `ProjectsCustomerReferencesApiTests.CreatingABlankProjectWaitsForTheDeletionAndThenFails` (calco de
  `Modules.Loans.IntegrationTests.CustomerReferenceLockApiTests.CreatingALoanWaitsForTheDeletionAndThenFails`, con su calentamiento):
  «Clínica Norte» sembrada; el candado exclusivo tomado a mano en otra conexión; el `POST /projects` no responde dentro de la ventana;
  se borra el cliente y se confirma → 422 `projects.project.customer_not_found`; `projects.projects` sin filas de ese cliente (lo guardado
  es lo que se prueba).
- `ProjectsCustomerReferencesApiTests.WithoutADeletionTheProjectIsSaved`: sin candado tomado, el mismo `POST` → 201.
- `ProjectsCustomerReferencesApiTests.ACustomerWithABlankProjectCannotBeDeleted`: proyecto en blanco de «Clínica Norte» (sin cotización)
  → `POST /customers/bulk-delete` `{customerIds: [Clínica Norte]}` con los permisos que pide esa ruta (`CustomerEndpoints.cs:83`) → 200
  con `deleted` vacío y `blocked` `[{customerId, name: "Clínica Norte", reasons: ["projects"]}]`; el cliente sigue (`GET` del cliente
  200). Deja **`projects_customer_delete_blocked.json`**.
- `CustomerDeletionAcrossModulesTests.EachBlockerIsFound`: filas nuevas `{ "project", [Projects] }` y
  `{ "quotation+project", [Quotations, Projects] }`; `SeedBlockerAsync("project")` inserta una fila en `projects.projects` (columnas no
  nulas de `AddProjects`, `quotation_id` `NULL`).
- `ProjectPersistenceTests` y `ProjectsTenantDataPurgerTests`: `NewProject` con un cliente sembrado (`SeedCustomerAsync` por tenant);
  siguen afirmando lo mismo.

RED: el `POST` responde 201 sin esperar (no hay candado) y `reasons` llega vacío / el cliente se borra. Cambio: `ProjectsUnitOfWork` con
`CustomerReferenceWrites`, `CustomerDeletionBlockReasons.Projects` en `Ordered`, el `SELECT` en `CustomerDeletionReferences`.

**Paso 8 — la fusión mueve el proyecto.** Pruebas primero:

- `CustomerMergeReferencesTests.EveryTableOfTheListMovesToTheSurvivor`: réplica mínima `projects.projects (id, tenant_id, customer_id,
  version)` en `CreateReplicaTablesAsync`, fila en `AddReferencesAsync` y `("projects.projects", "customer_id")` en `ReferenceColumns`;
  las dos filas terminan con el que queda. `AnotherTenantsRowsStayPut` cubre el otro tenant por la misma lista. `OnlyTheCampaignsVersionMoves`
  suma la `version` del proyecto, que no sube.
- `CustomerMergeAcrossModulesApiTests.TheRealAdapterRunsAgainstTheMigratedSchema`: un proyecto por SQL del fusionado, otro del que mira
  (bystander) y otro del fusionado en el otro tenant (calco de `InsertLoanAsync`); tras la fusión, el del fusionado tiene el id del que
  queda y su `version` y `customer_name` no cambian; los otros dos siguen igual.

RED: la fila del proyecto sigue con el fusionado. Cambio: el `UPDATE` en `CustomerMergeReferences.MoveCoreAsync` (antes del de Shopify)
y su `<summary>`.

**Paso 9 — arquitectura y documentación.** `dotnet test tests/ArchitectureTests --filter
"FullyQualifiedName~ProjectsLayerTests|FullyQualifiedName~ValidationErrorKey|FullyQualifiedName~CustomersLayerTests"` en verde sin
tocar ninguna prueba de arquitectura (si alguna pide una referencia nueva, el diseño está mal: se para y se revisa, no se relaja).
README, sección «Proyectos (proyecto en blanco)»: `POST /projects` (permiso, cuerpo, 201 con el tablero y `Location`), los cuatro 422
y su orden, que no hay migración, el adaptador `ProjectsCustomerLookup`, el candado compartido en toda alta de proyecto, el motivo
`projects` del borrado de clientes y la fusión que mueve `projects.projects.customer_id`. `docs/glosario.md`: **Proyecto en blanco**
con la definición de la tarjeta, en orden alfabético. `.claude/rules/customers.md`: Projects en la lista de quienes toman el candado.
`.claude/rules/sql-entre-modulos.md`: la entrada de `projects.projects (tenant_id, customer_id)` en `CustomerDeletionReferences` y
`CustomerMergeReferences`, con las pruebas que la amarran. Commit `docs(projects): …`.

Cobertura de criterios: CA-1 → pasos 1, 2, 3, 4, 6 (y 7 para que el cliente de un proyecto en blanco no quede colgando); CA-2 → pasos
3, 5; CA-3 → pasos 3 (403 y auditoría), 4 (403 por la API y fila de auditoría).

## 7. Atajos prohibidos

- Leer `customers.customers` con SQL crudo desde el adaptador, o referenciar `Modules.Customers.*` desde `Modules.Projects.*`.
- Que el adaptador filtre los inactivos (la regla es del caso de uso), o devolver 404 por un cliente de otro tenant.
- Poner `CustomerId` en el validador (sale `validation.failed`, no `customer_required`), o armar el 422 a mano en el endpoint.
- Copiar las reglas de `name`/`responsibleMemberId` o el 422 de responsable no elegible en vez de extraerlos.
- Crear el proyecto en blanco con `CreateFromQuotation` y un origen falso, o dejarle épicas o historias.
- Usar `IAuditRecorder`, o probar sólo el 201 sin la fila de auditoría.
- Saltarse `CustomerReferenceWrites` (copiar el protocolo del candado, tomarlo sólo en Application o en el handler), o «arreglar»
  `NewProject` quitando el candado o tragando `customer_not_found`.
- Dejar el proyecto en blanco fuera del borrado o de la fusión de clientes; mover `customer_name` en la fusión; subir `version` en la
  fusión; tocar `CustomerMergeReferenceCounts`.
- Agregar una acción `ViewQuotedScope` a `ProjectBoardAction` o cambiar `allowedActions` de los proyectos con cotización.
- Una migración (no hace falta ninguna).
- Ajustar lo que afirma una prueba existente; sólo cambian las fijaciones nombradas en § 5 (`NewProject`, purgador, réplicas y listas de
  Clientes) para que sigan pasando o cubran la tabla nueva.
- Simular en integración el repositorio, el `DbContext`, el adaptador de clientes o el directorio de miembros: los dobles sólo en las
  unitarias y sólo de los puertos hacia otros módulos.
- Pruebas tautológicas (el esperado calculado con `ProjectBoardActions`, `ProjectWriteRules` o el compositor): los esperados son los
  literales del seed («Mantenimiento del portal», «Verde Esencial S.A.S.», `["projects"]`, las listas de acciones escritas).
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los textos de los `<summary>` y de los `message` en inglés de las excepciones, siempre que los visibles en español tuteen y sean los de
  § 2.
- La forma de `ProjectWriteRules` (extensiones de `IRuleBuilder` o validador hijo) y de la fábrica del 422 de responsable, mientras las
  claves y los mensajes no cambien.
- Si `CreateBlankProjectHandler` vive en `BlankProjects.cs` o junto a `CreateProjectFromQuotationHandler`, mientras quede en
  `Modules.Projects.Application`.
- Cómo se siembra el cliente del otro tenant (SQL con `SeedCustomerAsync` o la API de clientes con `CreateCustomerAsync`
  parametrizado), mientras sea un cliente real de `OtherTenantId`.
- El orden de los commits dentro de un paso y si `CreateBlankProjectAsync` del harness devuelve el id o el cuerpo.
