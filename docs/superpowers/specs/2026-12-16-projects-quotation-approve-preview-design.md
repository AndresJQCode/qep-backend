# Cotización de proyecto: total antes de aprobar y quién registró la aprobación

Tarjeta 526 — `[backend] Cotización de proyecto: total antes de aprobar y quién registró la aprobación`. Rama
`feature/projects-quotation-approve-preview`, parte de `develop` `a6f8c7e16`. Modelo de implementación: sonnet.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> La pantalla «Marcar aprobada» debe mostrar el total que resulta según las fases opcionales que el cliente aceptó, y una aprobada
> debe decir quién la registró. El contrato actual no da ninguno de los dos y el frontend no calcula dinero ni cruza ids. Viene de
> https://trello.com/c/lILKbh8V.
>
> Contrato (propuesto; lo que ya existe verificado en 62add502a), prefijo /api/v1/tenants/{tenantId}/projects/quotations:
> - Ruta nueva POST /{id}/approve/preview { acceptedOptionalPhaseIds: string[] }, projects.manage, sin If-Match, no escribe. Responde
>   la misma forma que POST /{id}/pricing/preview (ProjectPlanPricingDto), calculada con lo que se congelaría al aprobar con esa
>   selección (ProjectMilestoneAllocation y los totales congelados): milestones y totals finales, con IVA.
> - Errores: los de estado de approve (422 quotation.quotation.not_editable, quotation.project.stage_invalid,
>   quotation.project.pricing_incomplete con missing), 422 validation.failed en acceptedOptionalPhaseIds (no opcional, repetida o
>   vacía), 404 quotation.quotation.not_found, 403 sin permiso o módulo.
> - Campo nuevo en el detalle: approval.recordedByName: string | null, resuelto como leadName (nombre o correo); null en la aprobación
>   por enlace o si el miembro ya no existe. Hoy solo viaja approval.recordedBy (id).
> - Lo que no cambia: POST /{id}/approve, pricing.totals de una aprobada, pricing/preview.
>
> Requisitos: el total de la vista previa es exactamente el que queda congelado al aprobar con la misma selección (una prueba lo
> compara). Decisiones pendientes del owner: ninguna.

Criterios de aceptación:

1. **CA-1.** `POST /{id}/approve/preview` con `{ acceptedOptionalPhaseIds }` responde `200` con un `ProjectPlanPricingDto` (la misma
   forma que `POST /{id}/pricing/preview`) cuyos `milestones`, `support.milestone` y `totals` son los que quedarían congelados al
   aprobar con esa selección: el hito de cada fase opcional aceptada al final y los totales con IVA del documento aprobado.
2. **CA-2.** El total de la vista previa es exactamente el que queda congelado al aprobar con la misma selección: una prueba compara
   la vista previa con la respuesta de `POST /{id}/approve` y con el detalle releído.
3. **CA-3.** La vista previa no escribe: no sube la versión, no cambia el estado, no deja historial, auditoría ni evento, y no lleva
   `If-Match`.
4. **CA-4.** Errores de la vista previa: los de estado de aprobar (`422 quotation.quotation.not_editable`,
   `quotation.project.stage_invalid`, `quotation.project.pricing_incomplete` con `missing[]`), antes que los de campo;
   `422 validation.failed` en `acceptedOptionalPhaseIds` (lista que falta, id vacío, repetido, o fase que no es opcional de esta
   cotización); `404 quotation.quotation.not_found`; `403` sin `projects.manage`, de otro tenant (`authorization.denied`) o con el
   módulo apagado (`tenancy.module_not_enabled`).
5. **CA-5.** El detalle trae `approval.recordedByName`: el nombre de quien registró la aprobación, o su correo si la membresía no
   tiene nombre (la misma regla que `leadName`); `null` en la aprobación por enlace y si la membresía ya no está en el tenant.
6. **CA-6.** No cambian `POST /{id}/approve` (cuerpo, `If-Match`, errores; su respuesta, que es el detalle, gana `recordedByName`),
   `pricing.totals` de una aprobada ni `POST /{id}/pricing/preview`.

Prototipo: no aplica: backend
Necesidad: https://trello.com/c/UvP1xZpE
Evidencia: API

## 2. Diseño

Todo vive en el módulo **Quotations** (Proyectos usa su ruta `/projects/quotations`). Términos del glosario (`docs/glosario.md`) y su
nombre en código: **Cotización de proyecto** (`Quotation` con `ProjectPlan`), **Fase opcional** (`ProjectPlanPhase.Optional`),
**Plan de pagos** e **Hito** (`ProjectMilestone`, congelado como `ProjectApprovedMilestone` dentro de `ProjectApproval`), **Líder**
(`Lead`, `LeadMemberId`/`LeadName` en el DTO).

### Vista previa de la aprobación

| Pieza | Capa | Patrón del repo |
| --- | --- | --- |
| `PreviewProjectApprovalRequest(IReadOnlyList<Guid>? AcceptedOptionalPhaseIds)` | Application (`ProjectQuotationDtos.cs`) | Cuerpo con campos nulos para que lo incompleto sea un 422 de campo, como `ApproveProjectQuotationRequest` |
| `PreviewProjectApprovalValidator` | Application (`ProjectQuotationValidators.cs`) | FluentValidation con la regla compartida `AcceptedOptionalPhaseRules.MustBeTheAcceptedOptionalPhases()` (la usan ya aprobar a mano y por enlace) |
| `PreviewProjectApprovalQuery` + `PreviewProjectApprovalHandler` (`IQueryHandler<…, ProjectPlanPricingDto>`) | Application (`PreviewProjectApproval.cs`) | El de `PreviewProjectPricingHandler`: agregado leído **sin rastreo** (`ProjectQuotationLoader.LoadUntrackedAsync`), los mismos métodos de dominio que la escritura aplicados en memoria y `ProjectQuotationComposer.ComposePricingAsync`; sin `IQuotationsUnitOfWork`, historial, auditoría ni evento |
| `POST /{quotationId:guid}/approve/preview` | Api (`ProjectQuotationEndpoints.cs`) | Igual que `pricing/preview`: `RequireAuthorization(QuotationsPermissions.ProjectManage)`, sin `QuotationsIfMatch`, `Results.Ok` sin `ETag` |
| Registro del handler | Bootstrapper (`Registration/QuotationsRegistration.cs`) | `services.AddScoped<IQueryHandler<…>, …>()` junto a `ApproveProjectQuotationHandler`; el validador entra solo por `AddValidatorsFromAssemblyContaining` |

Orden del handler, el mismo de `ApproveProjectQuotationHandler` sin la versión: `ProjectQuotationAccess.EnsureManagerAsync` (403 de
tenant, permiso y módulo) → `validator.ValidateAndThrowAsync` → `LoadUntrackedAsync` (404) → `quotation.EnsureProjectApprovable()`
(los 422 de estado, antes que los de campo) → `ProjectAcceptedPhases.EnsureOptionalOf` (422 en `acceptedOptionalPhaseIds`) →
`quotation.ApproveProject(calendar.Today, ProjectApprovalChannel.Other, accepted, previewedBy, calendar.UtcNow)` **en memoria** →
`composer.ComposePricingAsync`.

Por qué así: la regla de `.claude/rules/quotations-pos-catalog.md` dice que los hitos salen **sólo** de
`Quotation.AllocateProjectMilestones()` y que una aprobada lee lo congelado en `ProjectApproval`. Llamar `ApproveProject` sobre el
agregado sin rastreo hace que la vista previa recorra exactamente el código que congela (`RebuildProjectPlanLines`,
`ProjectMilestoneAllocation.Allocate`, `ProjectApproval`) y que `PricingOf` lea esa foto por la rama de aprobada
(`ProjectClientViews.FrozenTotals`): CA-2 se cumple por construcción y lo amarra una prueba. La fecha (`calendar.Today`, de
`ITenantClock`), el medio (`Other`) y `previewedBy` (`QuotationAdvisorResolver.ResolveAsync`, como en `PreviewProjectPricingHandler`)
no entran en ningún monto y `ComposePricingAsync` no los devuelve: sólo satisfacen la firma. El comentario del handler lo dice.
`ApproveProject` ya repite `EnsureProjectApprovable` y su `ArgumentException` de fase no opcional no se alcanza, porque la
aplicación los corta antes con el código de siempre.

### `approval.recordedByName`

| Pieza | Capa | Patrón del repo |
| --- | --- | --- |
| `ProjectQuotationApprovalDto` gana `string? RecordedByName`, justo después de `RecordedBy` | Application (`ProjectQuotationDtos.cs`) | Nombre ya resuelto al lado de su id, como `LeadMemberId`/`LeadName` y `EstimatorMemberId`/`EstimatorName` (nota BFF en el DTO: la pantalla no cruza ids) |
| `ProjectQuotationComposer.ComposeAsync` suma `approval.RecordedBy` (si no es nulo) al lote de `advisors.FindAsync` que ya pide líder y estimador, y `ApprovalOf` resuelve `people.GetValueOrDefault(recordedBy)?.Label` | Application | «Una llamada a cada puerto por documento» (doc del compositor); `QuotationAdvisor.Label` = `DisplayName ?? Email`, la regla de `leadName` |

`null` sale solo: la aprobación por enlace guarda `RecordedBy` nulo, y una membresía que ya no es del tenant no aparece en el
diccionario de `QuotationAdvisorLookup` (`ListByIdsAsync` filtra por tenant). La página pública no cambia: usa
`PublicProjectApprovalDto`, otro tipo, y su prueba ya prohíbe `recordedBy`.

### Alternativas descartadas

- **Camino corto: calcular en el handler con `ProjectMilestoneAllocation.Allocate` y `ProjectPricingTotals.Of` a mano**, sin pasar por
  `ApproveProject` — descartada: duplica el armado de hitos congelados y totales de `Quotation.ApproveProject` y `PricingOf`, rompe
  «los hitos salen sólo de `AllocateProjectMilestones()`» y dos caminos pueden divergir (justo lo que CA-2 prohíbe). Sin
  `Atajo aprobado por el owner` en la tarjeta.
- **Método de dominio nuevo `PreviewProjectApproval` que devuelva montos sin mutar** — descartada: el compositor dibuja desde el
  agregado, así que habría que duplicar `PricingOf` para un agregado sin aprobación; `pricing/preview` ya fijó el patrón de mutar
  en memoria un agregado sin rastreo.
- **Reutilizar `ApproveProjectQuotationRequest` con fecha y medio opcionales** — descartada: su validador los exige, y aflojarlo
  cambia el contrato de `POST /approve` (CA-6).
- **Un `GET` con las fases en la query** — descartada: el contrato pide `POST` con cuerpo, como `pricing/preview`; una lista de ids
  en la query no tiene precedente en el módulo.
- **Resolver `recordedByName` en el frontend con la lista de miembros** — descartada por la tarjeta: el frontend no cruza ids (BFF).

## 3. Código a imitar

| Pieza nueva | Imita |
| --- | --- |
| `PreviewProjectApproval.cs` (query + handler) | `src/Modules/Quotations/Modules.Quotations.Application/PreviewProjectPricing.cs` y el orden de `src/Modules/Quotations/Modules.Quotations.Application/ApproveProjectQuotation.cs` |
| `PreviewProjectApprovalRequest` | `ApproveProjectQuotationRequest` en `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationDtos.cs` |
| `PreviewProjectApprovalValidator` | `ApprovePublicProjectQuotationValidator` en `src/Modules/Quotations/Modules.Quotations.Application/PublicProjectApproval.cs` |
| Endpoint `PreviewApprovalAsync` | `PreviewPricingAsync` en `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs` |
| Registro | `PreviewProjectPricingHandler` en `src/Bootstrapper/Registration/QuotationsRegistration.cs` |
| `RecordedByName` en el compositor | `LeadName`/`EstimatorName` en `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs` |
| Pruebas de integración | `ThePreviewEqualsTheSave` en `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectPricingApiTests.cs` y `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectApprovalApiTests.cs` |
| Prueba de fases inválidas | `AnUnknownOrRequiredPhaseIs422` en `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs` |
| Pruebas unitarias | `AFutureDateInTheCompanyZoneMarksApprovedOn` y `NewApproveHandler` en `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationHandlerTests.cs`; `StubQuotationAdvisorLookup(resolves: false)` en `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: APIs como BFF (el motivo de cada campo en el DTO), aislamiento de tenant en doble capa
  (403, nunca 404, para otro tenant), status HTTP sólo desde `src/Api/ApiExceptionHandler.cs`, validador de FluentValidation para el
  campo (`validation.failed` con el mapa `errors`).
- `CLAUDE.md` § Reglas duras: TDD con evidencia de RED y GREEN, no inventar, conventional commits con `Session:` y `Co-Authored-By:`,
  editar `.cs` con la herramienta de edición (nunca `Set-Content`), comprobar la rama antes de commitear.
- `CLAUDE.md` § Verificación y § Ejecución de planes: integración filtrada por nombre de prueba, el implementador no corre el gate,
  un bloque por implementador.
- `.claude/rules/quotations-pos-catalog.md`: «Aprobar a mano una cotización con plan congela el plan de pagos en `project_approval` …
  y no se recalcula nunca»; «los hitos salen sólo de `Quotation.AllocateProjectMilestones()`»; «Hoy» es el de `ITenantClock`; la
  vista del cliente y la página pública nunca traen datos internos (aquí: `recordedByName` no va a `PublicProjectApprovalDto`).
- `.claude/rules/pruebas-y-entorno-local.md`: harness compartido (`SharedQuotationsHost`) y motor de contenedores (Kiri en Windows).
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeyTests.cs`: todo validador nuevo agrega sus claves a
  `ValidationErrorKeys.snapshot.txt`.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.36.0/docs/evidencia.md`: los `.json` de evidencia los deja una
  prueba en `TestResults/evidencia`, con datos de seed.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.36.0/docs/atajos.md`: la regla de atajos y la sección «Pruebas».

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Quotations/Modules.Quotations.Application/PreviewProjectApproval.cs` (nuevo) | `PreviewProjectApprovalQuery` y `PreviewProjectApprovalHandler`, con su `<summary>` (por qué muta en memoria y qué no devuelve) |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationDtos.cs` | `PreviewProjectApprovalRequest` (con nota: viaja siempre, vacía si no aceptó ninguna); `RecordedByName` en `ProjectQuotationApprovalDto` y la nota BFF del `ProjectQuotationDto` sobre `Approval` |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationValidators.cs` | `PreviewProjectApprovalValidator` |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs` | `RecordedBy` en el lote de `advisors.FindAsync` y `RecordedByName` en `ApprovalOf` |
| `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs` | Ruta `POST /{quotationId:guid}/approve/preview` y `PreviewApprovalAsync` |
| `src/Bootstrapper/Registration/QuotationsRegistration.cs` | Registro del handler |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | Línea `Modules.Quotations.Application.PreviewProjectApprovalValidator \| . \| acceptedOptionalPhaseIds`, en su orden |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectApprovalPreviewApiTests.cs` (nuevo) | Pruebas HTTP de la vista previa (CA-1 a CA-4, CA-6) |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectApprovalApiTests.cs` | Prueba HTTP de `recordedByName` (CA-5) |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs` | Una aserción más en `TheClientApprovesWithAndWithoutTheOptionalPhase`: `RecordedByName` nulo en la de enlace (CA-5) |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationHandlerTests.cs` | Unitaria de `recordedByName` con la membresía que ya no está (CA-5); `NewComposer` admite el `IQuotationAdvisorLookup` |
| `README.md` § «Cotización de proyecto (aprobarla a mano)» | Fila de `POST /approve/preview` en la tabla de rutas y `recordedByName` en «Qué cambia en el detalle» |

`docs/estado.md` no se toca en la rama (se actualiza en `develop`, al mergear). Sin migración: no cambia ninguna tabla.

## 6. Pasos

Un solo bloque, un implementador, un commit por paso. Datos del prototipo de `ProjectPricingSupport` (seed del harness, textos
inventados). Las pruebas de integración se corren filtradas por nombre, una a la vez:
`dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~<Prueba>"`.
El RED que falla por compilación se evidencia con la salida del build, sin levantar contenedores.

Montos esperados (literales de `ProjectApprovalApiTests`, independientes del código): sin opcionales, hitos con base
`27.200.000 / 20.400.000 / 20.400.000` e IVA `532.000 / 399.000 / 399.000`, `totals` `base 68.000.000`, `tax 1.330.000`,
`total 69.330.000`, `totalWithOptional 77.500.000`; con `Mobile` aceptada, un cuarto hito `PhaseDelivery` «App móvil» con base
`9.500.000` e IVA `0`, y `totals` `base 77.500.000`, `tax 1.330.000`, `total 78.830.000`.

### Bloque 1

**Paso 1 — la vista previa calcula lo que se congelaría (CA-1, CA-2, CA-3).**
Prueba primero, en `ProjectApprovalPreviewApiTests` (`IClassFixture<SharedQuotationsHost>`, mismo `SetUpAsync` que
`ProjectApprovalApiTests`):

- `ThePreviewEqualsWhatTheApprovalFreezes`: cotización en «lista» (`ReadyAsync`). `POST …/approve/preview`
  `{ acceptedOptionalPhaseIds: [Mobile] }` sin `If-Match` → `200`, sin cabecera `ETag`; deja
  **`projects_quotation_approve_preview.json`**. Afirma los cuatro hitos (nombres, bases, IVA, el cuarto `PhaseDelivery` con
  `phaseId = Mobile`) y `totals` con los literales de arriba. Después `GET` del detalle: misma `version`, `status` `Draft`,
  `approval` nulo; `HistoryOfAsync` sin `Approved`, `AuditActionsOfAsync` sin `quotation.project.approved`,
  `EventsOfAsync(…approved.v1…)` vacío (CA-3). Luego `POST …/approve` con la misma selección → `200`: el `pricing` de su respuesta
  es igual, en texto JSON crudo, al cuerpo de la vista previa (`GetRawText`, como `ThePreviewEqualsTheSave`), y el `pricing.totals`
  de un `GET` posterior (releído de la base) es igual por valor a los `totals` de la vista previa (CA-2).
- `WithoutOptionalPhasesThePreviewIsTheDocumentTotal`: misma cotización, `acceptedOptionalPhaseIds: []` → tres hitos y
  `total 69.330.000`; desde «enviada» (`status = 'Sent'` por SQL, como `ApprovingFromReadyAndFromSentFreezesTheMilestones`) da lo
  mismo.

RED: no compila (`PreviewProjectApprovalRequest` no existe) — evidencia, la salida del build. Cambio que la hace pasar:
`PreviewProjectApprovalRequest`, `PreviewProjectApprovalValidator`, `PreviewProjectApprovalQuery(Guid TenantId, Guid QuotationId,
PreviewProjectApprovalRequest Request) : IQuery<ProjectPlanPricingDto>`, `PreviewProjectApprovalHandler(IQuotationRepository
repository, ITenantClock tenantClock, IMembershipDirectory membershipDirectory, IExecutionContext executionContext, ITenantModules
tenantModules, IValidator<PreviewProjectApprovalRequest> validator, ProjectQuotationComposer composer)` con el orden de § 2, el
endpoint `PreviewApprovalAsync(Guid tenantId, Guid quotationId, PreviewProjectApprovalRequest request, IRequestDispatcher
dispatcher, CancellationToken cancellationToken) => Results.Ok(await dispatcher.QueryAsync(new PreviewProjectApprovalQuery(…)))`
con `.RequireAuthorization(QuotationsPermissions.ProjectManage)`, `.Accepts<PreviewProjectApprovalRequest>("application/json")`,
`.Produces<ProjectPlanPricingDto>()` y `ProducesProblem` 403, 404 y 422; el registro en `QuotationsRegistration`; la línea del
snapshot de claves. Verde: las dos pruebas filtradas y `ValidationErrorKeyTests` (arquitectura, sin contenedores).

**Paso 2 — los errores de la vista previa (CA-4).**
Pruebas primero, en `ProjectApprovalPreviewApiTests`; cada una afirma además que la cotización guardada no cambió (`StoredAsync`:
mismo `Status` y `Version`):

- `PreviewingOutsideReadyOrSentIsStageInvalid`: en «precio» (`InPricingAsync`) → `422 quotation.project.stage_invalid`; deja
  **`projects_quotation_approve_preview_stage_invalid.json`**.
- `PreviewingWithGapsIsPricingIncomplete`: «lista» con huecos sembrada por SQL como `ApprovingWithGapsIsPricingIncomplete` →
  `422 quotation.project.pricing_incomplete` con `missing[]` que contiene `MilestonesMissing` y `BillingAccountMissing`.
- `PreviewingAnApprovedQuotationIsNotEditable`: aprobada → `422 quotation.quotation.not_editable`.
- `TheStateIsRejectedBeforeThePhases`: en «precio» con `acceptedOptionalPhaseIds: [Build]` → `stage_invalid`, no `validation.failed`.
- `AnInvalidPhaseListMarksAcceptedOptionalPhaseIds`: casos «fase obligatoria» (`Build`), «fase de otra cotización»
  (`Guid.CreateVersion7()`), «id vacío» (`Guid.Empty`), «repetida» (`[Mobile, Mobile]`) y «lista que falta» (`{}`) →
  `422 validation.failed` con `errors` exactamente `["acceptedOptionalPhaseIds"]`; el caso «fase obligatoria» deja
  **`projects_quotation_approve_preview_phase_invalid.json`**.
- `AnUnknownQuotationIs404`: id que no existe → `404 quotation.quotation.not_found`.
- `OnlyWhoManagesPreviews`: el estimador → `403`; otro tenant → `403 authorization.denied`; con el módulo apagado
  (`DisableModuleAsync(…, TenantModuleKeys.Projects)`) → `403 tenancy.module_not_enabled`.

RED: las pruebas se escriben contra lo del paso 1; si alguna pasa de entrada, se registra como evidencia de que el paso 1 ya la
cubría (el orden estado → campo del handler es el de aprobar). Cambio, sólo si alguna falla: ajustar el orden del handler a § 2.
Verde: cada prueba filtrada por nombre.

**Paso 3 — quién registró la aprobación (CA-5, CA-6).**
Pruebas primero:

- Unitaria `ProjectQuotationHandlerTests.TheApprovalNamesWhoRecordedItOrNullWhenTheMemberIsGone`: aprobar con `NewApproveHandler`
  y un compositor con `StubQuotationAdvisorLookup("lider@example.com", "Líder Uno")` → `approval.RecordedByName == "Líder Uno"`;
  con `StubQuotationAdvisorLookup("lider@example.com", null)` → `"lider@example.com"`; con
  `StubQuotationAdvisorLookup(resolves: false)` → `RecordedBy == Lead` y `RecordedByName` nulo. `NewComposer` recibe el
  `IQuotationAdvisorLookup` como parámetro opcional (el actual por defecto).
- Integración `ProjectApprovalApiTests.TheApprovalCarriesTheNameOfWhoRecordedIt`: un segundo gestor sembrado con
  `SeedMemberAsync(factory, tenantId, "Laura Lider")` y un cliente con `ProjectManagerPermissions` (`CreateClient`) aprueba →
  la respuesta de `POST …/approve` trae `approval.recordedBy` = su membresía y `approval.recordedByName == "Laura Lider"`; deja
  **`projects_quotation_approved_recorded_by_name.json`**. El estimador (sólo `projects.read`) lee el detalle y también ve
  `recordedByName` (viaja a todo lector, sin montos). La respuesta de `approve` sigue con el mismo status, `ETag` y versión + 1
  (CA-6).
- Aserción nueva en `PublicProjectApprovalApiTests.TheClientApprovesWithAndWithoutTheOptionalPhase`: en la consola,
  `console.Approval.RecordedByName` es nulo; la página pública sigue sin la clave `recordedBy` (ya lo afirma) ni `recordedByName`
  (agregar a `ForbiddenKeys`).

RED: no compila (`ProjectQuotationApprovalDto` no tiene `RecordedByName`) — evidencia, la salida del build. Cambio:
`ProjectQuotationApprovalDto(DateOnly ApprovedOn, string Channel, Guid? RecordedBy, string? RecordedByName,
IReadOnlyList<Guid> AcceptedOptionalPhaseIds)`, y en `ProjectQuotationComposer.ComposeAsync` el lote
`[.. new[] { quotation.AdvisorId.Value, plan.EstimatorMemberId }.Concat(recordedBy is { } id ? [id] : []).Distinct()]` y
`ApprovalOf(quotation, people)`. Verde: la unitaria, las dos de integración filtradas por nombre, y de nuevo
`ThePreviewEqualsWhatTheApprovalFreezes` y `ThePreviewEqualsTheSave` (CA-6: `pricing/preview` no cambió).

**Paso 4 — README (contrato).** Fila nueva en la tabla de rutas de «Cotización de proyecto (aprobarla a mano)»:
`POST /approve/preview` `{ acceptedOptionalPhaseIds: [] }`, sin `If-Match`, qué devuelve (el `pricing` que quedaría congelado, con el
hito de cada opcional aceptada y los totales con IVA), los mismos 422 de estado que `approve`, `validation.failed` en
`acceptedOptionalPhaseIds`, no escribe ni audita ni sube la versión. En «Qué cambia en el detalle», `approval { approvedOn, channel,
recordedBy, recordedByName, acceptedOptionalPhaseIds }` con la regla de `recordedByName`. Commit `docs:`.

Al terminar el bloque: la clase `ProjectApprovalPreviewApiTests` completa una vez, y `git status --short` en el worktree y en el
checkout principal.

Evidencia que dejan las pruebas en `TestResults/evidencia/` (contrato de `evidencia.md`, por `ApiEvidence`/`SendAsync` del harness):

| Archivo | Prueba |
| --- | --- |
| `projects_quotation_approve_preview.json` | `ThePreviewEqualsWhatTheApprovalFreezes` |
| `projects_quotation_approve_preview_stage_invalid.json` | `PreviewingOutsideReadyOrSentIsStageInvalid` |
| `projects_quotation_approve_preview_phase_invalid.json` | `AnInvalidPhaseListMarksAcceptedOptionalPhaseIds` |
| `projects_quotation_approved_recorded_by_name.json` | `TheApprovalCarriesTheNameOfWhoRecordedIt` |

Cobertura: CA-1 y CA-2 en el paso 1; CA-3 en el paso 1; CA-4 en el paso 2; CA-5 en el paso 3; CA-6 en los pasos 3 y 4.

## 7. Atajos prohibidos

- Calcular hitos o totales en el handler o en el endpoint (`Allocate`, `ProjectPricingTotals.Of`, sumas a mano) en vez de pasar por
  `Quotation.ApproveProject` y `ComposePricingAsync`.
- Copiar `PricingOf` o `TotalsOf` en un método nuevo para la vista previa.
- Leer el agregado **con** rastreo en la vista previa, o llamar `SaveChangesAsync`, historial, auditoría o eventos.
- Omitir `EnsureProjectApprovable` antes de las fases (el estado va antes que los campos) o validar las fases a mano en vez de
  `MustBeTheAcceptedOptionalPhases` y `ProjectAcceptedPhases.EnsureOptionalOf`.
- Resolver `recordedByName` con una segunda llamada a `IQuotationAdvisorLookup` o con SQL a `tenancy`, en vez de sumarlo al lote.
- Agregar `recordedByName` a `PublicProjectApprovalDto` o a la vista del cliente.
- Cambiar el cuerpo, el `If-Match` o los errores de `POST /approve`, o aflojar `ApproveProjectQuotationValidator`.
- Pruebas tautológicas: esperar los montos calculándolos con el mismo código; los esperados son los literales de § 6 y la
  comparación contra la ruta de aprobar.
- Una prueba que sólo afirma el status HTTP de la vista previa sin afirmar que no escribió.
- Saltarse la línea del snapshot de claves de validación o desactivar `ValidationErrorKeyTests`.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- El nombre de los métodos privados de ayuda en las pruebas (`PreviewAsync`, cuerpos) y si comparte ayudantes con
  `ProjectApprovalApiTests` moviéndolos a `ProjectPricingSupport`.
- El texto del `<summary>` del handler y de las notas BFF, en español tuteando, siempre que diga por qué la fecha y el medio de la
  aprobación en memoria no importan.
- Cómo arma el cliente HTTP del segundo gestor (permisos exactos de `ProjectManagerPermissions` que ya usa el harness).
- Si el valor de `Mobile` aceptada se compara con `GetRawText` o por valor en el `GET` releído, mientras la comparación contra la
  respuesta de `approve` sea campo a campo.
