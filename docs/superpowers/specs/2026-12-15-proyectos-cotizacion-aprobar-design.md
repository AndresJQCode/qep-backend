# Cotización de proyecto: aprobarla a mano (rebanada 5 de 6)

Tarjeta 495 «[backend] Cotización de proyecto: aprobarla a mano». Rama `feature/projects-quotation-approve`, desde `develop`
`2b2e0a9a0` (ya trae la rebanada 4, precio). Spec base: `2026-12-14-proyectos-cotizacion-design.md` (§5 plan de pagos, §6, §7) y
plan `2026-12-14-proyectos-cotizacion.md` (rebanada 5), los dos en `origin/feature/proyectos-cotizacion`. Lo mergeado en `develop`
manda sobre el plan viejo; los nombres de este spec salen del código de `2b2e0a9a0`.

## 1. Qué y por qué

Copia literal de la tarjeta:

> **Qué y por qué:** El cliente dice que sí por teléfono, en una reunión o por otro medio, y el líder lo registra. La aprobación
> congela los montos que después se cobran. Necesidad: https://trello.com/c/UvP1xZpE. Rebanada 5 de 6. Prototipo:
> https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa «5 · Cotización: vista del cliente» (en la ronda no se abre el Design).
>
> **Contrato** (prefijo /api/v1/tenants/{tenantId}/projects, propuesto):
> - POST /quotations/{id}/approve con If-Match { approvedOn, channel: Phone|Meeting|WhatsApp|Email|Other, acceptedOptionalPhaseIds[] }:
>   projects.manage. Desde Ready sin enviar y desde Sent.
> - El detalle trae approval { approvedOn, channel, recordedBy, acceptedOptionalPhaseIds }, o null.
> - Evento quotations.project-quotation.approved.v1, con los campos de quotations.quotation.sent.v1.
> - Errores 422: quotation.project.stage_invalid, quotation.project.pricing_incomplete, quotation.quotation.not_editable (ya existe),
>   validation.failed; 412 si otra persona la cambió o la aprobó primero.
>
> **Términos:** ninguno.
>
> **Criterios de aceptación:**
> - CA-1. Aprobar congela base gravada, base exenta e IVA de cada hito, con la foto de tarifas y tasas aunque el catálogo haya cambiado.
> - CA-2. Una fase opcional aceptada suma su propio hito con la entrega de esa fase; los demás hitos no cambian.
> - CA-3. No se crea pedido. El negocio del embudo se gana y su foto queda Approved, sin pedido.
> - CA-4. Dos aprobaciones a la vez dejan una. Una aprobada no se edita, anula, vence ni convierte.
> - CA-5. Una fecha futura, en la zona de la empresa, marca su campo.
>
> **Fuera:** aprobación del cliente por enlace (6); crear proyecto; cobros y factura. **Orden de despliegue:** sólo con la rebanada 2
> en producción. **Habilita:** https://trello.com/c/lILKbh8V. **Decisiones pendientes del owner:** ninguna.
>
> Nota: QuotationStatus.Approved ya existe en el enum (lo escribirá esta rebanada).

(Los números CA-1 a CA-5 son de este spec, para citarlos en los pasos.)

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL (mesa «5 · Cotización: vista del cliente»; no se abre en la ronda)

Necesidad: https://trello.com/c/UvP1xZpE

Evidencia: API

Archivos de evidencia (contrato `{ prueba, peticion, respuesta }` del plugin, en `TestResults/evidencia/`, escritos por
`tests/Shared/ApiEvidence.cs` vía `QuotationsApiHarness.SendAsync(..., evidence: "<nombre>.json")`; datos de seed del harness):

| Archivo | Prueba que lo deja | Qué muestra |
| --- | --- | --- |
| `projects_quotation_approved.json` | `ProjectApprovalApiTests.ApprovingFromReadyAndFromSentFreezesTheMilestones` | `POST …/approve` desde `Ready` → 200, `status: Approved`, `approval`, hitos congelados, `ETag` |
| `projects_quotation_approved_from_sent.json` | la misma prueba, la cotización en `Sent` | `POST …/approve` desde `Sent` → 200 |
| `projects_quotation_approved_with_optional_phase.json` | `ProjectApprovalApiTests.AcceptingTheOptionalPhaseAddsItsMilestone` | el hito de «App móvil» al final, los otros tres iguales |
| `projects_quotation_approved_snapshot.json` | `ProjectApprovalApiTests.ApprovingUsesTheSnapshotAfterTheCatalogTaxChanged` | el detalle tras cambiar la tasa del catálogo: hitos de antes |
| `projects_quotation_approve_twice_412.json` | `ProjectApprovalApiTests.TwoApprovalsAtOnceLeaveOne` | la segunda: 412 `concurrency.conflict` |
| `projects_quotation_approved_not_editable.json` | `ProjectApprovalApiTests.AnApprovedQuotationCannotBeEditedVoidedExpiredNorConverted` | `POST …/void` de una aprobada → 422 `quotation.quotation.not_editable` |
| `projects_quotation_approve_future_date.json` | `ProjectApprovalApiTests.AFutureDateMarksItsField` | 422 `validation.failed`, `errors.approvedOn` |
| `projects_quotation_approve_link_channel.json` | `ProjectApprovalApiTests.LinkIsNotAChannelForAPerson` | 422 `validation.failed`, `errors.channel` |
| `projects_quotation_approve_stage_invalid.json` | `ProjectApprovalApiTests.ApprovingOutsideReadyOrSentIsRejected` | 422 `quotation.project.stage_invalid` desde `Pricing` |
| `projects_quotation_approve_pricing_incomplete.json` | `ProjectApprovalApiTests.ApprovingWithGapsIsPricingIncomplete` | 422 `quotation.project.pricing_incomplete` con `missing` |
| `pipeline_deal_won_by_approved_quotation.json` | `QuotationEventsWorkerTests.AnApprovedProjectQuotationWinsItsDealThroughTheWorker` | `GET /pipeline/deals/{id}`: negocio ganado, cotización `Approved`, `orderId: null` |

Contrato final (lo que se implementa):

- `POST /api/v1/tenants/{tenantId}/projects/quotations/{quotationId}/approve`, política `projects.manage`, `If-Match` obligatorio
  (428 sin él, 412 con versión vieja). Cuerpo `{ "approvedOn": "2026-12-15", "channel": "Phone", "acceptedOptionalPhaseIds": [] }`.
  Respuesta 200: el `ProjectQuotationDto` con su `ETag` (la versión sube en 1).
- `ProjectQuotationDto.approval`: `{ approvedOn, channel, recordedBy, acceptedOptionalPhaseIds }` o `null`. Viaja a todo lector
  (`projects.read`): no trae montos. `recordedBy` es el `MemberId` de quien la registró (nulo sólo en la aprobación por enlace de la
  rebanada 6).
- `allowedActions` suma `Approve` (al final del vocabulario).
- `pricing.milestones` de una aprobada son los congelados (los del líder más el de cada fase opcional aceptada); `pricing.totals`
  del documento aprobado.
- Evento `quotations.project-quotation.approved.v1`, payload igual al de `sent.v1` (`SentPayload`: `tenantId`, `quotationId`,
  `quotationNumber`, `clientId`, `advisorMemberId`, `total`, `currency`, `occurredAt`).
- `GET /pipeline/deals/{id}`: `quotations[].status` puede valer `Approved` (valor nuevo de `DealQuotationDto.Status`).

## 2. Diseño

### Capas y piezas

| Pieza | Capa / módulo | Patrón |
| --- | --- | --- |
| `ProjectApprovalChannel` (enum: `Link, Phone, Meeting, WhatsApp, Email, Other`) y `ProjectApproval` (record) | `Modules.Quotations.Domain`, archivo nuevo `ProjectApproval.cs` | Foto `jsonb`, igual que `ProjectPricing` (D-1 de la rebanada 4) |
| `Quotation.ApproveProject(...)` y `Quotation.EnsureProjectApprovable()` | `Quotation.cs` | Transición del agregado, como `MarkProjectReady` |
| `ApproveProjectQuotationCommand`/`Handler` | `Modules.Quotations.Application`, archivo nuevo `ApproveProjectQuotation.cs` | Caso de uso con auditoría, historial y outbox en la transacción, como `MarkProjectReadyHandler` + `ReturnProjectToEstimationHandler` |
| `ApproveProjectQuotationRequest` + `ApproveProjectQuotationValidator` | `ProjectQuotationDtos.cs` / `ProjectQuotationValidators.cs` | FluentValidation, como `ReturnToEstimationValidator` |
| `ProjectQuotationApprovalDto` y `ProjectQuotationDto.Approval` | `ProjectQuotationDtos.cs` | BFF |
| `ProjectQuotationAction.Approve` | `ProjectQuotationActions.cs` | `allowedActions[]` |
| `ProjectQuotationEventNames.Approved` + `IQuotationLifecycleEventPublisher.PublishProjectApproved` | Application + `QuotationLifecycleEventPublisher.cs` (Infrastructure) | Outbox en la misma transacción |
| Columna `project_approval jsonb` | `QuotationsDbContext.ConfigureProjectPlan` + migración `AddProjectQuotationApproval` | Aditiva, nula, sin default |
| `DealQuotationStatus.Approved`, `QuotationEventApplier.ApplyApprovedAsync`, `QuotationEventsProcessor.ApprovedEvent` | Pipeline (Domain, Application, Infrastructure) + migración `AllowApprovedDealQuotations` | Consumidor del outbox con reclamo (`ClaimedOutboxConsumer`), mismo camino que `converted` |

Glosario: **Cotización de proyecto** (`Quotation` con `ProjectPlan`), **Líder**, **Fase opcional** (`Optional`), **Plan de pagos** e
**Hito** (`ProjectMilestone`), **Tarifa**, **Tipo de servicio**. La tarjeta no trae términos nuevos: `docs/glosario.md` no cambia.

### Qué hace aprobar (`Quotation.ApproveProject`)

Firma: `public void ApproveProject(DateOnly approvedOn, ProjectApprovalChannel channel, IReadOnlySet<Guid> acceptedOptionalPhaseIds,
MemberId? recordedBy, DateTimeOffset occurredAt)`.

1. `EnsureProjectApprovable()` (pública, no cambia nada; la llama también el handler antes de validar campos):
   - sin plan → `quotation.project.plan_required` (`RequireProjectPlan`);
   - `Status` fuera de `Draft`/`Sent` (`Approved`, `Voided`, `Expired`, `Converted`) → `quotation.quotation.not_editable` (mismo
     código y mensaje que `EnsureEditable`; reutiliza ese método);
   - `Draft` con etapa distinta de `Ready`, o `Sent` con etapa distinta de `Ready` → `quotation.project.stage_invalid` (`StageInvalid()`);
   - `ProjectPricingGaps()` con huecos → `ProjectPricingIncompleteException` (`quotation.project.pricing_incomplete`, con `missing`),
     igual que `MarkProjectReady`.
2. Red del dominio: un id de `acceptedOptionalPhaseIds` que no es una fase opcional del plan → `ArgumentException` (la aplicación ya
   lo convirtió en `validation.failed`; mismo criterio que el `ArgumentException` de tipos de servicio en `ApplyProjectPricing`).
3. Rehace las líneas desde el plan **con las fases aceptadas**: `RebuildProjectPlanLines` gana el parámetro
   `IReadOnlySet<Guid> acceptedOptionalPhaseIds` (los dos llamadores actuales pasan un conjunto vacío). `ProjectPlanLines.Build` ya
   lo recibe. El total del documento (y el del evento) incluye las fases aceptadas.
4. Congela el plan de pagos: `ProjectMilestoneAllocation.Allocate(plan, ProjectPricing, accepted, itemizesVat)` con
   `itemizesVat = ChargesVat && ItemizesTax` (lo mismo que hoy usan `ProjectQuotationComposer` y `ProjectClientViews.AmountsOf`).
   Cada hito del líder se guarda con su definición (`Id`, `Name`, `Trigger`, `PhaseId`, `Date`, `Unit`, `Amount`) y sus montos
   (`Base`, `TaxableBase`, `ExemptBase`, `TaxAmount`); cada fase aceptada suma su hito al final (`Allocate` ya los pone al final, con
   `Id` = id de la fase): `Name` = nombre de la fase, `Trigger` = `PhaseDelivery`, `PhaseId` = id de la fase, `Unit` = `Amount`,
   `Amount` = su base. El soporte con precio se congela aparte (`ProjectMilestoneAmount` de `Allocate`).
5. `ProjectApproval = new ProjectApproval(approvedOn, channel, recordedBy?.Value, occurredAt, [.. accepted ordenados como en el plan],
   milestones, support)`; `Status = QuotationStatus.Approved`; `Touch(recordedBy ?? UpdatedBy, occurredAt)` sube la versión una vez.
   La etapa del plan queda en `Ready` (el CHECK `CK_quotations_project_stage` no cambia).

**Cómo se congelan tarifas y tasas.** No se relee el catálogo ni la configuración: las tarifas ya están congeladas en
`ProjectPricing.Rates` (primer guardado de precio, D-2 de la rebanada 4) y las tasas en `ProjectPricing.ServiceTypes`
(`ProjectServiceTypeSnapshot.TaxPercentage`, foto del guardado de precio). Aprobar calcula con esas fotos y guarda el resultado; de ahí
en adelante el detalle, la vista del cliente y el PDF leen los montos de `ProjectApproval` y no recalculan (`Allocate` no se vuelve a
llamar para una aprobada). La entrega 3 cobra esos números.

### Persistencia: `project_approval jsonb`, aparte de `project_plan`

`Quotation.ProjectApproval` (`ProjectApproval?`) se mapea en `ConfigureProjectPlan` a la columna `project_approval` `jsonb`, nula y
sin default, con el mismo conversor y comparador por JSON que `project_plan_pricing` (`ProjectPlanJson`, enums por nombre). Va aparte
de `project_plan` por el mismo motivo que el precio (D-1 de la rebanada 4): `Quotation.ReassignEstimator` vale «en cualquier estado y
etapa» y reescribe `project_plan` cuando Soporte reasigna la tarea de estimación; un pod de la rebanada 4 que lo haga sobre una
aprobada perdería la aprobación si viviera dentro del plan. Una columna que el pod viejo no mapea, EF no la toca al guardar.

Migración `AddProjectQuotationApproval` (Quotations), generada con el factory de diseño (regla `build-y-despliegue`): `Up` =
`AddColumn project_approval jsonb NULL`. **El `Up` no borra, no reescribe ni convierte nada**: ninguna fila cambia. `Down` = `DropColumn`
(permitido en el `Down`). Antes del merge se revisa el `Up` y se le informa el resultado al owner (regla dura).

`ProjectApprovalChannel` ya trae `Link` aunque esta rebanada no lo escribe: lo escribirá la rebanada 6, y un pod de la 5 tiene que
poder leer una fila con `Link` (un valor de enum desconocido dentro del `jsonb` rompe la lectura de toda la cotización). Es el mismo
patrón «el lector sale antes que el escritor» que `QuotationStatus.Approved` (D-16 de la rebanada 2). La API lo rechaza como medio de
una persona.

### Caso de uso (`ApproveProjectQuotationHandler`)

Orden, imitando `ReturnProjectToEstimationHandler` y `MarkProjectReadyHandler`:

1. `ProjectQuotationAccess.EnsureManagerAsync`: **doble capa** — la ruta ya exige la política `projects.manage`; el handler revalida
   tenant de la ruta y permiso (`QuotationsAuthorization.EnsureAuthorized`, 403 nunca 404) y la capacidad `projects`
   (`403 tenancy.module_not_enabled`). El permiso y su política **ya existen** (`QuotationsPermissions.ProjectManage`, política
   registrada en la rebanada 2, amarrada por `ProjectsPermissionsParityTests`): no hay permiso nuevo.
2. `validator.ValidateAndThrowAsync(command.Request)` (`ApproveProjectQuotationValidator`):
   - `ApprovedOn` obligatorio;
   - `Channel` obligatorio y uno de `Phone`, `Meeting`, `WhatsApp`, `Email`, `Other` (por nombre exacto, como los demás enums del
     contrato); `Link` y cualquier otro → mensaje «Elige cómo te dijo que sí el cliente: Phone, Meeting, WhatsApp, Email u Other.»;
   - `AcceptedOptionalPhaseIds` obligatorio (la colección viaja completa, vacía si no aceptó ninguna), sin `Guid.Empty`, sin repetidos
     y a lo sumo `ProjectPlanLimits.Phases`.
3. `ProjectQuotationLoader.LoadAsync` (404 `quotation.quotation.not_found` si no es de plan).
4. `quotation.Version != command.ExpectedVersion` → `RequestConcurrencyException("concurrency.conflict", …)` → 412.
5. `quotation.EnsureProjectApprovable()`: los 422 de estado van antes que los de campo (no tiene sentido marcar la fecha de una
   cotización que no se puede aprobar).
6. **Fecha futura en la zona de la empresa:** `var calendar = await tenantClock.GetAsync(command.TenantId, ct)`; si
   `ApprovedOn > calendar.Today` → `ValidationException([new ValidationFailure(nameof(ApproveProjectQuotationRequest.ApprovedOn),
   "La fecha de aprobación no puede ser posterior a hoy.")])`. Es el patrón de `CreateProjectQuotationTaskHandler` con `DueOn`
   (`ProjectQuotationTasks.cs`) y de `Order.ChangeOrderDate` («hoy en el calendario del tenant»): `ITenantClock`
   (`Modules.Tenancy.Application`), nunca `IClock.UtcNow.Date`. El mapa `errors` sale en camelCase (`approvedOn`).
7. Fases: cada id tiene que ser de una fase **opcional** del plan; si no → `ValidationException` en `AcceptedOptionalPhaseIds`
   («Sólo puedes aceptar fases opcionales de esta cotización.»), como `ProjectPricingApplication` valida contra el alcance.
8. `recordedBy = await QuotationAdvisorResolver.ResolveAsync(...)`, `now = clock.UtcNow`, `quotation.ApproveProject(...)`.
9. En la misma unidad de trabajo, antes de `SaveChangesAsync`:
   - historial `QuotationHistoryEventType.Approved` (ya existe, sin uso) con `QuotationChangeSummary.ProjectApproved(channel)`
     («Aprobada por el cliente (<medio>).», sin montos: el historial los omite, spec base §6);
   - `lifecycleEvents.PublishProjectApproved(quotation, now)` → outbox (`QuotationsOutboxMessage`, mismo `SaveChanges`);
   - **auditoría en el handler**: `auditPublisher.Publish(tenantId, executionContext.SubjectId, "quotation.project.approved",
     quotation.Id.ToString(), "success", now)`, como `quotation.project.marked_ready`.
10. `unitOfWork.SaveChangesAsync`: si otra aprobación o edición ganó entre la carga y el guardado, el token de concurrencia `Version`
    (`IsConcurrencyToken` en `QuotationsDbContext`) da `DbUpdateConcurrencyException` y `QuotationsUnitOfWork` la traduce a
    `RequestConcurrencyException` → 412. Así **dos aprobaciones a la vez dejan una**: la segunda no deja historial, auditoría ni
    evento (todo iba en la transacción que se cayó).
11. `composer.ComposeAsync` y el endpoint pone el `ETag`.

Ningún status HTTP se arma en el handler: los mapea `src/Api/ApiExceptionHandler.cs`.

**No se crea pedido.** El handler no toca `Order` ni publica `converted.v1` ni `order.created.v1`. `Quotation.EnsureConvertibleToOrder`
ya rechaza `Approved` (`quotation.quotation.status_not_convertible`) y las rutas de noviembre ni llegan (`ProjectPlanGuard`,
`422 quotation.project.plan_required`).

**Una aprobada no se edita, anula, vence ni convierte** sin código nuevo: `UpdateProjectPlanHeader` y `Void` pasan por
`EnsureEditable` (`not_editable`); precio, alcance, vista del cliente y «lista» por `EnsurePlanStage`/`EnsureProjectPricingStageCore`
(exigen `Draft`: `stage_invalid`); `Expire` sólo toma `Sent` y `QuotationExpirationProcessor` sólo barre `Sent`; convertir, arriba.
Las pruebas de CA-4 lo fijan para que nadie lo afloje.

### Detalle, vista del cliente y PDF

- `ProjectQuotationComposer`: `Approval` = `ProjectQuotationApprovalDto(approvedOn, channel.ToString(), recordedBy,
  acceptedOptionalPhaseIds)` o `null`, para todo lector. Con aprobación, `pricing.milestones` y `pricing.support.milestone` salen de
  `ProjectApproval` (no de `Allocate`), incluido el hito de cada fase aceptada, y `pricing.totals` refleja el documento aprobado
  (las fases aceptadas suman a `base`, `tax` y `total`; `totalWithOptional` no cambia). Sin `projects.manage`, `pricing` sigue `null`.
- `ProjectClientViews.AmountsOf`: con aprobación devuelve los montos congelados (vista y PDF de una `Approved`, que
  `EnsureProjectPdfAvailable` ya admite).
- `ProjectQuotationActions.For`: `Approve` si `canManage` y (`Draft` con etapa `Ready`, o `Sent`). Va al final del enum para no
  mover el orden del vocabulario.

### Evento

`ProjectQuotationEventNames.Approved = "quotations.project-quotation.approved.v1"`.
`IQuotationLifecycleEventPublisher.PublishProjectApproved(Quotation quotation, DateTimeOffset occurredAt)`; la implementación en
`QuotationLifecycleEventPublisher` reutiliza `SentPayload` con los mismos campos que `PublishSent` (correlación: id de la cotización).
`total` es el del documento aprobado, con las fases aceptadas.

### Pipeline: el negocio se gana sin pedido

- `DealQuotationStatus` suma `Approved` (al final). `DealQuotation` lo escribe al aplicar `approved` y, como `Converted`, **no vuelve
  a `Sent`**: un `sent` tardío (o repetido) no pisa una `Approved`. `OrderId` queda `null`.
- `QuotationEventApplier.ApplyApprovedAsync(QuotationFact fact, DateTimeOffset now, CancellationToken ct)` comparte el camino de
  `ApplyConvertedAsync` (`ApplyQuotationAsync`): el booleano `converted` pasa a un modo (`Sent`, `Converted`, `Approved`) o
  equivalente. Pasos 1 a 4 iguales (foto, desenlace por cliente, enlace o negocio nuevo con `DealSource.Quotation`, principal y
  monto); paso 5: la principal de un negocio abierto **se gana** (`deal.Win`, auditoría `DealWon`), igual que con `converted`.
  Sin foto previa crea la foto y el negocio y lo gana (aprobar desde `Ready` sin enviar no tuvo `sent`). Un `approved` repetido no
  cambia nada (el negocio ya está cerrado). El guardián de terminal (`!converted && snapshot?.Status == Converted`) pasa a cubrir
  `Approved`.
- `QuotationEventsProcessor`: `internal const string ApprovedEvent = "quotations.project-quotation.approved.v1"`, sumado a la lista
  de nombres del `ClaimedOutboxOptions` y un `case ApprovedEvent when QuotationEventPayloads.TryReadQuotation(...)` →
  `applier.ApplyApprovedAsync`. El payload es el de `sent.v1`, así que el lector no cambia.
- `PipelineDbContext`: `CK_deal_quotations_status` pasa a `status IN ('Sent','Converted','Approved')`. Migración
  `AllowApprovedDealQuotations` (Pipeline): `Up` = `DropCheckConstraint` + `AddCheckConstraint` con el valor nuevo; **ninguna fila se
  toca** (spec base §7: «se quita y se crea con un valor más»). `Down` = vuelve al CHECK viejo (fallaría con filas `Approved`: el
  rollback manual tendría que tratarlas, y el `Down` sí puede borrarlas si el owner lo decide).
- No hay worker nuevo ni singleton nuevo: `MultiReplicaInventory` no cambia.

### Riesgo de rollout (pods viejos) — aviso para el despliegue

- **Quotations:** sin riesgo. Un pod de la rebanada 4 no mapea `project_approval` (no lo lee ni lo pisa) y ya conoce
  `QuotationStatus.Approved` (rebanada 2). Por eso el orden de despliegue de la tarjeta: la rebanada 2 en producción antes.
- **Pipeline:** `DealQuotationStatus` se guarda como texto (`HasConversion<string>`). Un pod sin esta versión que lea una fila
  `deal_quotations` con `Approved` (detalle del negocio con `DealDetailBuilder`, resumen del cliente con `CustomerSummary`) falla al
  materializarla. La fila sólo aparece después de que un pod nuevo aprueba y otro pod nuevo consume el evento (un pod viejo no reclama
  `approved.v1`: no está en su lista). Por la regla de `build-y-despliegue` («una migración que rompe al código viejo se despliega con
  corte»), **este cambio no es aditivo para los lectores viejos de Pipeline**: se despliega con corte (`Recreate` o el backend a cero
  réplicas), o sin aprobar ninguna cotización mientras convivan pods viejos. Lo decide el owner al desplegar (los despliegues ya son
  suyos); no es decisión de producto. Después de la primera aprobación no se vuelve a una versión anterior a esta.

### Alternativas descartadas

1. **Guardar la aprobación dentro de `project_plan`** (`ProjectPlan.ApprovedMilestones`, `AcceptedOptionalPhaseIds`, como decía el
   plan viejo). Camino corto (sin columna ni migración), pero un pod de la rebanada 4 que reasigne el estimador de una aprobada
   reescribe el plan y borra la aprobación sin error. Rompe el patrón D-1 que el repo ya tomó para el precio.
2. **Columnas sueltas `approved_at`, `approval_channel`, `approval_recorded_by`** (spec base §4). No caben los hitos congelados (una
   lista) sin otra tabla, y partir la foto en columnas y `jsonb` es inventar una forma nueva; `project_plan_pricing` ya fija la
   forma. Desviación del spec base, no del contrato de la tarjeta.
3. **Recalcular los hitos al leer una aprobada** (sin congelar). Más corto, pero viola CA-1: un cambio de cuenta facturadora, de
   regla o un arreglo en `ProjectMilestoneAllocation` movería montos ya aprobados que la entrega 3 cobra.
4. **Dejar la foto de Pipeline en `Converted` con `OrderId = null`** para no tocar el enum ni el CHECK. Evita el riesgo de rollout,
   pero contradice CA-3 («su foto queda Approved») y le miente a la pantalla del embudo (diría «convertida» sin pedido). Descartada;
   el riesgo se maneja con el despliegue con corte.
5. **Validar la fecha futura en el validador** con `DateTime.Today` o `IClock`. No conoce la zona de la empresa: entre las 19:00 y la
   medianoche de Bogotá daría «mañana» por bueno o «hoy» por futuro. Va en el handler con `ITenantClock`.
6. **Validar la fecha en el dominio con un código propio** (como `order.order_date.in_future`). El contrato pide `validation.failed`
   con el campo marcado; el dominio no sabe de campos.

### Desviaciones y avisos para el owner (se repiten en el comentario de cierre, para «Code Review»)

- **Desviación del contrato de la tarjeta:** ninguna; se cumple tal cual.
- **Desviación del spec base §4 y del plan viejo:** la aprobación vive en la columna `project_approval jsonb`, no en
  `approved_at`/`approval_channel`/`approval_recorded_by` ni dentro de `project_plan`. Motivo: alternativas 1 y 2.
- **Aviso de despliegue:** el valor `Approved` en `pipeline.deal_quotations` no lo lee un pod sin esta versión: despliegue con corte
  o sin aprobaciones mientras convivan pods viejos («Riesgo de rollout»). La rebanada 2 tiene que estar en producción antes.
- **`approvedOn` no se compara con `validUntil`:** el contrato no lo pide. Una `Expired` no se aprueba (`not_editable`); una `Sent`
  con la vigencia pasada que el barrido aún no venció sí. Otra regla sería otra tarjeta.
- **`Sent` sólo existe por SQL hasta la rebanada 6:** la aprobación desde `Sent` se prueba sembrando el estado.
- **Contrato nuevo para el frontend:** `approval`, `Approve` en `allowedActions`, el hito de la fase aceptada y `Approved` en
  `DealQuotationDto.Status` del embudo; van en la tarjeta `[frontend]` que se crea o se comenta al cerrar.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `ApproveProjectQuotation.cs` (comando + handler) | `src/Modules/Quotations/Modules.Quotations.Application/ReturnProjectToEstimation.cs` (validador + evento + historial + auditoría) y `MarkProjectReady.cs` |
| Fecha futura con la zona de la empresa | `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationTasks.cs` (`tenantClock.GetAsync(...).Today`, `ValidationFailure` en `DueOn`) |
| Fases contra el plan → `validation.failed` | `src/Modules/Quotations/Modules.Quotations.Application/ProjectPricingApplication.cs` |
| `ApproveProjectQuotationValidator` | `ReturnToEstimationValidator` y `ProjectPricingValidator` en `ProjectQuotationValidators.cs` |
| `Quotation.ApproveProject` / `EnsureProjectApprovable` | `Quotation.MarkProjectReady`, `EnsurePlanStage`, `EnsureEditable` en `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` |
| `ProjectApproval.cs` (record con igualdad por listas) | `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPricing.cs` (`Equals`/`GetHashCode` por `SequenceEqual`) |
| Mapeo `project_approval` | `ConfigureProjectPlan` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs` (`project_plan_pricing`) |
| Migración `AddProjectQuotationApproval` | `20261215174858_AddProjectPlanPricing.cs` |
| `PublishProjectApproved` | `PublishSent` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs` |
| Ruta `/approve` | `VoidAsync` / `MarkReadyAsync` en `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs`; cuerpo como `ReturnToEstimationAsync` |
| Registro del handler | `MarkProjectReadyHandler` en `src/Bootstrapper/Registration/QuotationsRegistration.cs` |
| `ApplyApprovedAsync` | `ApplyConvertedAsync` / `ApplyQuotationAsync` en `src/Modules/Pipeline/Modules.Pipeline.Application/QuotationEvents.cs` |
| Migración `AllowApprovedDealQuotations` | `CK_quotations_project_stage` en `20261215100217_AddProjectQuotationPlan.cs` (CHECK con `AddCheckConstraint`/`DropCheckConstraint`) |
| Pruebas HTTP con evidencia | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectPricingApiTests.cs` (`ACompletePlanGoesReady`) y `ProjectPricingSupport.cs` |
| Siembra de `Sent` por SQL | `ExecuteSqlAsync` de `ProjectQuotationApprovedApiTests.cs` |
| Migración aditiva | `ProjectQuotationsMigrationTests.ThePricingMigrationOnlyAddsANullableColumn` |
| Unitarias del agregado y del handler | `ProjectPlanQuotationTests.cs`, `ProjectQuotationHandlerTests.cs` (`FixedTenantClock` de `QuotationsTestDoubles.cs`) |
| Pipeline | `QuotationEventApplierTests.AConvertedPrimaryWinsTheDeal`, `ConvertedWithoutSentCreatesTheDealAndWinsIt`, `ALateSentAfterTheConvertedChangesNothing`, `ARepeatedConvertedChangesNothing`; `QuotationEventsWorkerTests.SentConvertedAndCancelledFlowThroughTheWorker` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` (raíz del repo): TDD con RED y GREEN literales; no inventar; **el `Up` nunca borra datos** y se revisa antes del merge;
  doble capa tenant + permiso con 403; un caso de uso con texto libre/campos lleva validador; status HTTP sólo en
  `ApiExceptionHandler`; auditoría y outbox en la misma transacción; APIs BFF (colecciones completas, enums por nombre, motivo en el
  DTO); commits con `Session:` y `Co-Authored-By:`; edición de `.cs` sólo con la herramienta de edición (nunca `Set-Content`);
  `dotnet build` sin pipe; ejecución por bloques.
- `.claude/rules/quotations-pos-catalog.md`: el payload de los eventos de Quotations es contrato con Pipeline (camelCase, leído por
  nombre; se cambia en los dos lados); `Approved` existe antes de que alguien lo escriba (D-16); una cotización con plan rehace sus
  líneas desde el plan con `PriceRounding(2, Nearest)` y su precio vive aparte de `project_plan` para que un pod viejo no lo pise;
  el IVA de cada hito sale de lo que falta por asignar; la vista del cliente y el PDF nunca traen tarifas ni sugerido; un handler
  nuevo de `/projects/quotations` usa `ProjectQuotationLoader` (404 sin plan).
- `.claude/rules/pipeline.md`: el negocio que crea un evento conserva al asesor aunque esté inactivo; orden del historial por ordinal.
- `.claude/rules/build-y-despliegue.md`: expand/contract con pods viejos; migraciones con el factory de diseño
  (`dotnet ef migrations add <Nombre> --project src/Modules/<Modulo>/Modules.<Modulo>.Infrastructure --context <Modulo>DbContext -o Persistence/Migrations`);
  despliegue con corte cuando rompe al código viejo; `MultiReplicaInventory` (no cambia).
- `.claude/rules/pruebas-y-entorno-local.md`: harness compartido, una corrida de integración a la vez, filtrada por nombre mientras se
  itera.
- `docs/glosario.md`: términos ya definidos; esta tarjeta no agrega.

## 5. Archivos

Crear:

- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectApproval.cs`: `ProjectApprovalChannel`, `ProjectApprovedMilestone` y
  `ProjectApproval` (foto de la aprobación, igualdad por listas).
- `src/Modules/Quotations/Modules.Quotations.Application/ApproveProjectQuotation.cs`: `ApproveProjectQuotationCommand` y su handler.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/<timestamp>_AddProjectQuotationApproval.cs` (+
  `.Designer.cs`): columna `project_approval jsonb NULL`.
- `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/Migrations/<timestamp>_AllowApprovedDealQuotations.cs` (+
  `.Designer.cs`): CHECK de `deal_quotations.status` con `Approved`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectApprovalApiTests.cs`: CA-1 a CA-5 por HTTP, con la evidencia.

Modificar:

- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`: `ProjectApproval`, `ApproveProject`, `EnsureProjectApprovable`,
  `RebuildProjectPlanLines` con fases aceptadas.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationDtos.cs`: `ApproveProjectQuotationRequest`,
  `ProjectQuotationApprovalDto`, `ProjectQuotationDto.Approval` (al final, opcional, como `EstimationTaskId`).
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationValidators.cs`: `ApproveProjectQuotationValidator`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationActions.cs`: `Approve`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs`: `approval` e hitos/totales congelados.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectClientViews.cs`: `AmountsOf` con los montos congelados.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationChangeSummary.cs`: `ProjectApproved(ProjectApprovalChannel)`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationEventNames.cs`: `Approved`.
- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationLifecycleEventPublisher.cs`: `PublishProjectApproved`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs`: su implementación.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs`: mapeo de `project_approval`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/QuotationsDbContextModelSnapshot.cs`: lo regenera EF.
- `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs`: `POST /{quotationId:guid}/approve`.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: registro del handler.
- `src/Modules/Pipeline/Modules.Pipeline.Domain/PipelineEnums.cs`: `DealQuotationStatus.Approved`.
- `src/Modules/Pipeline/Modules.Pipeline.Domain/DealQuotation.cs`: escribir `Approved` sin pedido; no volver a `Sent`.
- `src/Modules/Pipeline/Modules.Pipeline.Application/QuotationEvents.cs`: `ApplyApprovedAsync` en el camino de `converted`.
- `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/QuotationEventsProcessor.cs`: `ApprovedEvent`, lista y `case`.
- `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineDbContext.cs`: CHECK con `Approved`.
- `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/Migrations/PipelineDbContextModelSnapshot.cs`: lo regenera EF.
- `src/Modules/Pipeline/Modules.Pipeline.Application/PipelineDtos.cs`: comentario de `DealQuotationDto.Status` (vale `Approved`).
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs`: transición `ApproveProject`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationHandlerTests.cs`: fecha en la zona de la empresa y fases.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationValidatorsTests.cs`: validador.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationActionsTests.cs`: `Approve`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationsMigrationTests.cs`: la migración sólo agrega.
- `tests/Modules/Pipeline/Modules.Pipeline.UnitTests/QuotationEventApplierTests.cs`: las cuatro reglas de `approved`.
- `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/QuotationEventsWorkerTests.cs`: el evento por el worker y el CHECK.
- `.claude/rules/quotations-pos-catalog.md`: regla nueva de la aprobación (foto en `project_approval`, no se recalcula, `Link` ya
  legible, no crea pedido).
- `.claude/rules/pipeline.md`: `Approved` es terminal como `Converted` y el riesgo de lectores viejos.
- `README.md` (sección de rutas de `/projects/quotations`, ~línea 6830): la ruta `approve`, `approval`, `Approve` en
  `allowedActions` y el evento.

`docs/estado.md` y su registro **no** se tocan en la rama (se actualizan en `develop` al mergear).

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por tarea. RED de compilación con la salida del build; la integración filtrada
por nombre mientras se itera (`--filter "FullyQualifiedName~<Prueba>"`) y la clase completa una vez al final del bloque. El gate
(`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.

### Bloque 1 — Dominio y persistencia (CA-1, CA-2, CA-4)

**Tarea 1.1: la transición del agregado.** Primero, en `ProjectPlanQuotationTests` (con `ProjectPricingFixtures.PricedQuotation()`
y el plan 40/30/30 de `ProjectPricingFixtures.Percent`, llevada a `Ready` con `MarkProjectReady`):

- `ApprovingFreezesEachMilestoneWithItsTaxableExemptAndTax`: desde `Draft`/`Ready` con canal `Phone` y sin fases → `Status ==
  Approved`, versión +1, `ProjectApproval.Milestones` con bases `[27.200.000, 20.400.000, 20.400.000]`, gravadas
  `[2.800.000, 2.100.000, 2.100.000]`, exentas `[24.400.000, 18.300.000, 18.300.000]` e IVA `[532.000, 399.000, 399.000]` (los
  literales de `ProjectPricingApiTests.FortyThirtyThirtyCarriesTheVatOfEachMilestone`), `ApprovedOn`, `Channel`, `RecordedBy`.
- `AcceptingTheOptionalPhaseAddsItsOwnMilestone` (CA-2): con «App móvil» aceptada → cuatro hitos, los tres primeros iguales al caso
  anterior y el último `PhaseDelivery` de esa fase con base 9.500.000, gravada 0, exenta 9.500.000 e IVA 0 (el ítem «App» va con el
  tipo por defecto «Desarrollo», exento); subtotal del documento 77.500.000 e IVA 1.330.000; la suma del IVA de los hitos es el IVA
  del documento.
- (Desde `Sent` no se prueba aquí: ningún método del agregado deja hoy una cotización con plan en `Sent`; lo cubre la integración
  de la tarea 2.2 sembrando el estado por SQL.)
- `ApprovingOutsideReadyIsStageInvalid` (`Estimating`, `Pricing`) y `ApprovingAnApprovedVoidedOrExpiredIsNotEditable`
  (`[Theory]`): códigos `quotation.project.stage_invalid` y `quotation.quotation.not_editable`; nada cambia (versión igual).
- `ApprovingWithPricingGapsIsPricingIncomplete`: un `Ready` con huecos (por la fixture) → `ProjectPricingIncompleteException`.
- `AnApprovedQuotationRejectsEveryChange` (CA-4): sobre una aprobada, `ApplyProjectPricing`, `SetProjectClientView`,
  `UpdateProjectPlanHeader`, `ReplaceProjectPlanScope`, `ReturnProjectToEstimation`, `Void`, `Expire` y `EnsureConvertibleToOrder`
  lanzan (`stage_invalid`, `not_editable`, `not_sent` o `status_not_convertible`, el que ya dé cada uno) y la versión no se mueve.
- `AnUnknownOrRequiredPhaseIsRejected`: un id que no es fase opcional → `ArgumentException`.

RED: no compila (`ApproveProject`, `ProjectApproval`, `ProjectApprovalChannel` no existen). Cambio: `ProjectApproval.cs`,
`Quotation.ApproveProject`/`EnsureProjectApprovable`, `RebuildProjectPlanLines` con fases aceptadas. Commit
`feat(quotations): approve a project quotation and freeze its milestones`.

**Tarea 1.2: la columna.** Primero:

- `ProjectQuotationsMigrationTests.TheApprovalMigrationOnlyAddsANullableColumn`: migra hasta `AddProjectPlanPricing`, siembra una
  cotización vieja y una con plan, migra al final → filas idénticas (mismo `snapshot` SQL que la de precio) y `project_approval`
  nulo en las dos; la columna existe, es `jsonb` y nula.
- `ProjectPlanQuotationTests.TheApprovalRoundTripsThroughJsonUnchanged` (o en la clase de ida y vuelta del plan que ya exista): una
  `ProjectApproval` con `Link` y `recordedBy` nulo se serializa con `ProjectPlanJson` y vuelve igual.

RED: la columna no existe (falla la prueba de migración) / no compila el mapeo. Cambio: mapeo en `ConfigureProjectPlan`, migración
`AddProjectQuotationApproval` con el factory de diseño, snapshot regenerado. Revisar el `Up` (sólo `AddColumn`). Commit
`feat(quotations): store the project approval apart from the plan`.

Cierre del bloque: build, unitarias de Quotations, `ProjectQuotationsMigrationTests` completa; revisión del bloque.

### Bloque 2 — Caso de uso, contrato HTTP y evento (CA-1 a CA-5)

**Tarea 2.1: validador, handler y acciones (unitarias).** Primero:

- `ProjectQuotationValidatorsTests.ApproveRequiresDateChannelAndPhases`: sin `approvedOn`, sin `channel`, `channel: "Link"`,
  `channel: "Fax"`, sin `acceptedOptionalPhaseIds`, con `Guid.Empty` y con repetidos → error en `ApprovedOn`, `Channel` y
  `AcceptedOptionalPhaseIds`; los cinco medios válidos pasan.
- `ProjectQuotationHandlerTests.AFutureDateInTheCompanyZoneMarksApprovedOn` (CA-5): `FixedTenantClock(2026-12-16T03:00Z,
  "America/Bogota")` (en Bogotá es 15 de diciembre, en UTC ya es 16) → `approvedOn` 2026-12-16 da `ValidationException` en
  `ApprovedOn` y no guarda nada; `approvedOn` 2026-12-15 aprueba.
- `ProjectQuotationHandlerTests.AnOptionalPhaseOfAnotherQuotationOrARequiredOneMarksThePhases`: id ajeno o de fase no opcional →
  `ValidationException` en `AcceptedOptionalPhaseIds`.
- `ProjectQuotationActionsTests.ApproveIsOfferedInReadyAndSentToWhoManages`: `Approve` con `canManage` en `Draft`/`Ready` y en
  `Sent`; no en `Pricing`, `Approved`, ni sin `canManage`.

RED: no compila. Cambio: `ApproveProjectQuotationRequest`, `ApproveProjectQuotationValidator`, `ApproveProjectQuotation.cs`,
`ProjectQuotationAction.Approve`, `QuotationChangeSummary.ProjectApproved`, `ProjectQuotationEventNames.Approved`,
`PublishProjectApproved` (interfaz e implementación), registro en `QuotationsRegistration`. Commit
`feat(quotations): approve a project quotation by hand`.

**Tarea 2.2: ruta, detalle y evidencia (integración).** Primero, en `ProjectApprovalApiTests` (nuevo, `IClassFixture<SharedQuotationsHost>`,
con `ProjectPricingSupport` y el prototipo; cada prueba lleva su cotización a `Ready` como `ACompletePlanGoesReady`):

- `ApprovingFromReadyAndFromSentFreezesTheMilestones` (CA-1): desde `Ready`, `POST …/approve` con `If-Match`, `approvedOn` = hoy en
  Bogotá (`InDays(0)`), `channel: "Meeting"`, sin fases → 200, `ETag` = versión +1, `status: "Approved"`, `approval` con los cuatro
  campos (`recordedBy` = el miembro del líder), `pricing.milestones` con los literales 40/30/30 de la tarea 1.1, historial
  `[…, "MarkedReady", "Approved"]`, auditoría `quotation.project.approved`, un mensaje `quotations.project-quotation.approved.v1` en el
  outbox de Quotations con `total` 69.330.000 y los campos de `sent.v1`. Evidencia `projects_quotation_approved.json`. Otra
  cotización en `Ready` puesta en `Sent` por SQL (`ExecuteSqlAsync`, `status = 'Sent'`) → 200; evidencia
  `projects_quotation_approved_from_sent.json`.
- `AcceptingTheOptionalPhaseAddsItsMilestone` (CA-2): con `acceptedOptionalPhaseIds: [Mobile]` → cuatro hitos, los tres primeros sin
  cambio, el cuarto de «App móvil» por 9.500.000 e IVA 0; `pricing.totals.base` 77.500.000, `tax` 1.330.000 y `total` 78.830.000;
  `approval.acceptedOptionalPhaseIds == [Mobile]`; el `total` del evento es 78.830.000. Evidencia
  `projects_quotation_approved_with_optional_phase.json`.
- `ApprovingUsesTheSnapshotAfterTheCatalogTaxChanged` (CA-1): con la cotización en `Ready`, cambia por la API la tasa de IVA de la
  variante «Implantación del portal» en Catálogo y la tarifa del rol «Desarrollo» en `PUT /projects/roles` → aprueba → hitos e IVA del
  documento iguales a los de antes del cambio (532.000/399.000/399.000; 1.330.000) y tarifa 120.000; un `GET` posterior a otro cambio
  del catálogo sigue igual. Evidencia `projects_quotation_approved_snapshot.json`.
- `ApprovingCreatesNoOrder` (CA-3): tras aprobar, cero filas en `quotations.orders` con ese `quotation_id` y ningún
  `quotations.quotation.converted.v1` ni `quotations.order.created.v1` de esa cotización en el outbox.
- `TwoApprovalsAtOnceLeaveOne` (CA-4): dos `POST …/approve` con el mismo `If-Match`, lanzados a la vez (`Task.WhenAll`) → uno 200 y
  otro 412 `concurrency.conflict`; una sola fila de historial `Approved`, una auditoría y un evento. Evidencia (la respuesta 412)
  `projects_quotation_approve_twice_412.json`. Además: con la versión vieja → 412; sin `If-Match` → 428.
- `AnApprovedQuotationCannotBeEditedVoidedExpiredNorConverted` (CA-4): sobre una aprobada, `PUT /projects/quotations/{id}` → 422
  `not_editable`; `PUT …/pricing` → 422 `stage_invalid`; `POST …/void` → 422 `not_editable` (evidencia
  `projects_quotation_approved_not_editable.json`); `POST …/approve` otra vez → 422 `not_editable`; `valid_until` en el pasado por
  SQL y el barrido (`IQuotationExpirationProcessor.ExpirePastDueQuotationsAsync`, como el `RunExpirationSweepAsync` privado de
  `QuotationExpirationApiTests`) → sigue `Approved`; `POST /api/v1/tenants/{t}/quotations/{id}/order` → 422
  `quotation.project.plan_required` y cero pedidos.
- `AFutureDateMarksItsField` (CA-5): `approvedOn = InDays(1)` → 422 `validation.failed` con `errors.approvedOn`; la versión no se
  mueve. Evidencia `projects_quotation_approve_future_date.json`.
- `LinkIsNotAChannelForAPerson`: `channel: "Link"` → 422 `validation.failed` con `errors.channel`. Evidencia
  `projects_quotation_approve_link_channel.json`.
- `ApprovingOutsideReadyOrSentIsRejected`: en `Pricing` → 422 `quotation.project.stage_invalid`. Evidencia
  `projects_quotation_approve_stage_invalid.json`.
- `ApprovingWithGapsIsPricingIncomplete`: una cotización con precio incompleto puesta en `Sent`/`Ready` por SQL → 422
  `quotation.project.pricing_incomplete` con `missing`. Evidencia `projects_quotation_approve_pricing_incomplete.json`.
- `OnlyWhoManagesApproves`: el estimador (`projects.read`) → 403; con `projects` apagado → 403 `tenancy.module_not_enabled`; otro
  tenant en la ruta → 403; el detalle para el estimador trae `approval` y `pricing: null`.

RED: 404/405 (la ruta no existe) y detalle sin `approval`. Cambio: endpoint `ApproveAsync` (`QuotationsIfMatch.Require`, `Ok` con
`ETag`), `ProjectQuotationDto.Approval`, composer y `ProjectClientViews.AmountsOf` con lo congelado. Commit
`feat(quotations): expose the approval of a project quotation`.

Cierre del bloque: `ProjectApprovalApiTests` completa una vez, más `ProjectPricingApiTests` y `ProjectClientViewApiTests` (el composer
y la vista cambiaron); revisión del bloque.

### Bloque 3 — Pipeline: el negocio se gana (CA-3)

**Tarea 3.1: el aplicador.** Primero, en `QuotationEventApplierTests`:

- `AnApprovedProjectWinsItsDealWithoutAnOrder`: con `sent` previo y negocio abierto → `ApplyApprovedAsync` gana el negocio, la foto
  queda `Approved` con `OrderId` nulo, auditoría `DealWon`.
- `AnApprovalWithoutASnapshotCreatesAndWins`: sin `sent` previo (aprobada desde `Ready`) → crea la foto, el negocio
  (`DealSource.Quotation`) y lo gana.
- `ALateSentDoesNotUndoAnApproval`: `approved` y después `sent` con otro total → foto `Approved`, monto y etapa del negocio sin
  cambio.
- `ARepeatedApprovalChangesNothing`: dos `approved` → un solo `DealWon`, nada más cambia.

RED: no compila (`ApplyApprovedAsync`, `DealQuotationStatus.Approved`). Cambio: enum, `DealQuotation`, `QuotationEventApplier`.
Commit `feat(pipeline): win the deal of an approved project quotation`.

**Tarea 3.2: el worker y el CHECK.** Primero, en `QuotationEventsWorkerTests`:

- `AnApprovedProjectQuotationWinsItsDealThroughTheWorker`: un mensaje `quotations.project-quotation.approved.v1` (literal, como
  `Sent`/`Converted` en la clase) en el outbox de plataforma → tras drenar, la fila de `pipeline.deal_quotations` tiene
  `status = 'Approved'` y `order_id` nulo (el CHECK lo acepta), el negocio está en la etapa ganada y el mensaje quedó procesado;
  `GET /api/v1/tenants/{t}/pipeline/deals/{id}` devuelve `quotations[0].status == "Approved"` y `orderId: null`. Evidencia
  `pipeline_deal_won_by_approved_quotation.json` (con `ApiEvidence.WriteAsync`).

RED: el mensaje se marca procesado sin efecto (el nombre no está en la lista) y, con el nombre, el CHECK rechaza `Approved`. Cambio:
`QuotationEventsProcessor.ApprovedEvent` (lista y `case`), CHECK en `PipelineDbContext`, migración `AllowApprovedDealQuotations` con
el factory de diseño (revisar que el `Up` sólo quita y crea el CHECK), snapshot, comentario de `DealQuotationDto.Status`. Commit
`feat(pipeline): consume the approval of a project quotation`.

**Tarea 3.3: reglas y README.** Sin prueba (documentación): `.claude/rules/quotations-pos-catalog.md`, `.claude/rules/pipeline.md`
y la sección de rutas del `README.md`, con los nombres de las pruebas que amarran cada regla. Commit
`docs: rules and routes for approving a project quotation`.

Cierre del bloque: unitarias de Pipeline y `QuotationEventsWorkerTests` completa; build de `src/Api`. La revisión fuerte de toda la
rama (subagente de sólo lectura) corre una vez, al final.

### Cobertura de criterios

| Criterio | Pruebas |
| --- | --- |
| CA-1 | 1.1 `ApprovingFreezesEachMilestoneWithItsTaxableExemptAndTax`; 2.2 `ApprovingFromReadyAndFromSentFreezesTheMilestones`, `ApprovingUsesTheSnapshotAfterTheCatalogTaxChanged` |
| CA-2 | 1.1 `AcceptingTheOptionalPhaseAddsItsOwnMilestone`; 2.2 `AcceptingTheOptionalPhaseAddsItsMilestone` |
| CA-3 | 2.2 `ApprovingCreatesNoOrder`; 3.1 las cuatro del aplicador; 3.2 `AnApprovedProjectQuotationWinsItsDealThroughTheWorker` |
| CA-4 | 1.1 `AnApprovedQuotationRejectsEveryChange`; 2.2 `TwoApprovalsAtOnceLeaveOne`, `AnApprovedQuotationCannotBeEditedVoidedExpiredNorConverted` |
| CA-5 | 2.1 `AFutureDateInTheCompanyZoneMarksApprovedOn`; 2.2 `AFutureDateMarksItsField` |
| Contrato (errores) | `ApprovingOutsideReadyOrSentIsRejected`, `ApprovingWithGapsIsPricingIncomplete`, `LinkIsNotAChannelForAPerson`, `OnlyWhoManagesApproves` |

Al cerrar: la sesión crea la tarjeta `[frontend]` que la tarjeta 495 habilita (o comenta el contrato final en
https://trello.com/c/lILKbh8V): ruta, cuerpo, `approval`, `Approve` en `allowedActions`, hitos congelados con el de la fase aceptada,
los 422/412/428 y el valor `Approved` de `DealQuotationDto.Status` en el embudo.

## 7. Atajos prohibidos

- Evidencia tomada a mano (un `curl`, un Postman o un `.json` escrito por el agente): la deja la prueba con `ApiEvidence`.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness y textos inventados.
- Guardar la aprobación dentro de `project_plan` o reescribirlo con ella (un pod viejo la pierde).
- Recalcular los hitos de una aprobada al leerla, o releer el catálogo o la configuración de roles al aprobar.
- Validar la fecha con `DateTime.Today`, `DateTime.UtcNow.Date` o `IClock` en vez de `ITenantClock`.
- Armar el 412, el 422 o el 403 a mano en el handler o el endpoint, o capturar `DbUpdateConcurrencyException` fuera de
  `QuotationsUnitOfWork`.
- Comprobar la doble aprobación sólo con la versión del `If-Match` (sin la carrera real con `Task.WhenAll`) o sólo por el status HTTP
  sin contar historial, auditoría y evento.
- Publicar el evento o la auditoría después del `SaveChangesAsync`, o fuera de la transacción.
- Crear un `Order`, reutilizar `ConvertToOrder` o publicar `converted.v1` para ganar el negocio.
- Un `UPDATE`, `DELETE` o relleno en el `Up` de cualquiera de las dos migraciones; tocar filas al cambiar el CHECK.
- Dejar la foto de Pipeline en `Converted` sin pedido para evitar el enum nuevo.
- Duplicar la regla de `EnsureEditable`/`StageInvalid` con otro texto o código, o un código de error nuevo que el contrato no nombra.
- Probar el IVA de los hitos con el valor calculado por la misma función (`Allocate`) en la prueba: los esperados son los literales de
  la tarjeta y del prototipo.
- Simular `QuotationEventApplier`, el repositorio o el `DbContext` en las pruebas de integración; dobles sólo en los bordes (reloj de
  la empresa, Soporte), como las pruebas vecinas.
- Editar `.cs` con `Set-Content`/`Out-File`; `dotnet build | tail` como prueba de build verde; `dotnet format` sobre archivos que no
  tocaste.

## 8. Lo que queda al criterio del implementador

- La forma exacta del modo en `QuotationEventApplier` (enum privado, dos booleanos o métodos) y de `DealQuotation` (parámetro de
  estado en `Refresh` o un método `MarkApproved`), mientras `Approved` y `Converted` sean terminales para `sent`.
- Cómo arma cada prueba la cotización en `Ready` (helper nuevo en `ProjectPricingSupport`, p. ej. `ReadyAsync(setup, acceptedBody)`)
  y cómo lee el outbox y la auditoría (los helpers de `QuotationLifecycleEventsApiTests`/`ProjectPricingSupport`).
- Cómo cambia la tasa de la variante en Catálogo para `ApprovingUsesTheSnapshotAfterTheCatalogTaxChanged` (por la API de Catálogo o
  el helper del harness que ya exista; no por SQL si hay API).
- Los textos de los mensajes de validación y del historial (tuteo, español colombiano), y el nombre de los helpers privados.
- El orden de las propiedades nuevas en los records, siempre que `ProjectQuotationDto.Approval` vaya al final con default `null`.
