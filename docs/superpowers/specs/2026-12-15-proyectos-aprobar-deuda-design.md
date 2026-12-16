# Deuda de «aprobar cotización de proyecto a mano» (pendientes de la revisión de 495)

Tarjeta 517 — `[backend] Deuda: aprobar cotización de proyecto a mano (pendientes de la revisión de 495)`. Rama
`feature/projects-approve-debt`, parte de `develop` `62add502a`.

## 1. Qué y por qué

Pendientes de la revisión final de la tarjeta 495, copiados tal cual de la tarjeta:

- Un `approved.v1` repetido vuelve a ganar un negocio que alguien reabrió a mano: `DealQuotationStatus.Approved` no tiene la guarda que `Converted` tiene con `OrderCancelledAt` — src/Modules/Pipeline/Modules.Pipeline.Application/QuotationEventsProcessor.cs (`ApplyApprovedAsync`).
- `QuotationsDbContext`: el bloque ValueConverter/ValueComparer de `ProjectApproval` es la tercera copia del de `ProjectPlan` y `ProjectPricing`; extraer un helper genérico `JsonbOf<T>()`. Toca el mapeo de las otras dos columnas; sin cambiar el modelo EF (no debe generarse migración nueva: compruébalo con la prueba de snapshot/migraciones del repo).
- `Quotation.ApproveProject`: la rama `recordedBy is null` (copia lo que hace `Touch`) y el caso `ProjectApprovalChannel.Link => "enlace"` de `QuotationChangeSummary.ProjectApproved` no los usa nada hoy; los necesita la rebanada 6 (aprobación del cliente por enlace, tarjeta backend 497 en curso por otra sesión). Reemplazar la rama por `Touch(recordedBy ?? UpdatedBy, ...)` o quitarla.  NOTA: la 497 usará esa rama; no la quites si eso rompe a la 497: prefiere reemplazarla por Touch(recordedBy ?? UpdatedBy, …) con prueba que cubra recordedBy nulo, y deja el caso Link intacto.
- Probar el render real del PDF de una aprobada con fase opcional aceptada (hoy sólo se prueba el payload al stub de qcode-pdf). Una ronda automática NO puede llamar a servicios externos ni pedir permisos: si no hay una costura de prueba en el repo que renderice el PDF localmente, di en el spec «no aplica en ronda: requiere qcode-pdf real» y propón qué prueba automática SÍ cubre el criterio (p. ej. aserción más fuerte sobre el payload: 4 hitos y total congelado) y márcalo como pendiente de prueba manual para el owner.

Corrección contra el código (gana el código): `ApplyApprovedAsync` no vive en `QuotationEventsProcessor.cs` sino en
`src/Modules/Pipeline/Modules.Pipeline.Application/QuotationEvents.cs`, clase `QuotationEventApplier`; el procesador
(`Modules.Pipeline.Infrastructure/Messaging/QuotationEventsProcessor.cs`) sólo lo llama.

Criterios de aceptación:

- **CA-1.** Un `approved.v1` repetido no gana un negocio reabierto a mano. Decisión de este spec (la tarjeta la delega): **no lo
  gana**, copiando la forma de la guarda de `Converted` con `OrderCancelledAt`, y el motivo queda escrito en `.claude/rules/pipeline.md`.
- **CA-2.** Existe un solo helper de mapeo `jsonb` en `QuotationsDbContext` y lo usan las tres columnas (`project_plan`,
  `project_plan_pricing`, `project_approval`) y también `project_scope` (cuarta copia, de cotizaciones y pedidos); la prueba de
  snapshot `TheModelHasNoChangesPendingAMigration` sigue verde y no se genera migración.
- **CA-3.** `ApproveProject` no duplica `Touch`: la rama sin persona (`recordedBy` nulo, la que usará la 497) pasa por `Touch` y
  tiene su prueba; el caso `ProjectApprovalChannel.Link => "enlace"` de `QuotationChangeSummary` queda intacto.
- **CA-4.** El PDF de una aprobada con fase aceptada lleva 4 hitos y el total congelado. **No aplica en ronda: requiere qcode-pdf
  real** (el repo no tiene costura que renderice el PDF localmente: `QuotationPdfExportApiTests.WithRealQCodePdf` usa el
  renderizador real contra `QCodePdfStubHandler`, que sólo captura el request). Lo cubre en automático una aserción más fuerte
  sobre el payload (4 hitos con base, IVA y total, y `data.total` congelado). **Queda pendiente de prueba manual para el owner:**
  exportar el PDF de una aprobada con la fase opcional aceptada contra `qcode-pdf` real y ver los 4 hitos y el total
  78.830.000 (con los datos de `ProjectPricingSupport`) o el que dé su cotización.

Prototipo: ninguno
Necesidad: https://trello.com/c/UvP1xZpE
Evidencia: ninguna

## 2. Diseño

Nada cambia lo que se ve ni crea endpoint, contrato, permiso, tabla ni migración.

**Pieza 1 — Guarda del `approved.v1` repetido (Pipeline, Domain + Application).**
- `DealQuotation.MarkApproved` (`Modules.Pipeline.Domain/DealQuotation.cs`) pasa de `void` a `bool`: devuelve `true` sólo cuando
  la foto **entra** a `Approved` (venía de `Sent`, o es recién creada); `false` si ya estaba `Approved` (aprobación repetida) o es
  `Converted` (no la toca). Mismo patrón que `MarkOrderCancelled`, que devuelve `false` cuando el aviso no cambia el hecho, y que
  `OrderCancelledAt`: el hecho que decide si se vuelve a ganar vive en la foto, no en el negocio.
- `QuotationEventApplier.ApplyQuotationAsync` (`Modules.Pipeline.Application/QuotationEvents.cs`) guarda ese resultado y el paso 5
  gana con `Approved` sólo si es la primera aprobación. Con `Converted` la condición sigue siendo `snapshot.OrderCancelledAt is null`.
  Forma: una variable `canWin` (o el nombre que elijas) que vale `snapshot.OrderCancelledAt is null` para `Converted` y el
  `bool` de `MarkApproved` para `Approved`, y la condición de `Win` queda
  `deal.PrimaryQuotationId == fact.QuotationId && !deal.IsClosed && canWin`. El resto del camino (foto, enlace, principal, monto)
  no cambia: un `approved` repetido sigue refrescando la foto y el monto como un `converted` repetido.
- **Por qué no gana:** un `approved.v1` repetido es el mismo hecho reentregado (reintento del outbox o del inbox), no una
  aprobación nueva: la cotización aprobada es terminal en Quotations (`EnsureEditable`) y no se puede volver a aprobar. Si el asesor
  reabrió el negocio a mano después de la aprobación, esa decisión es posterior al hecho y un reintento no la puede pisar — mismo
  razonamiento que `AConvertedArrivingAfterTheCancellationKeepsItAndDoesNotWinAgain`. Consecuencia aceptada: si la primera
  aprobación dejó la foto suelta (cliente con varios negocios abiertos, paso 3) y después alguien la enlaza, un `approved` repetido
  tampoco gana ese negocio; lo gana el asesor a mano, como cualquier decisión sobre una foto suelta.
- `.claude/rules/pipeline.md`: la viñeta de `Approved` suma la regla y el nombre de la prueba nueva.

**Pieza 2 — Un helper de mapeo `jsonb` (Quotations, Infrastructure).**
- En `QuotationsDbContext` (`Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs`), un método privado estático
  genérico `Jsonb<T>(PropertyBuilder<T?> property) where T : class` que aplica `HasColumnType("jsonb")` y `HasConversion` con el
  `ValueConverter<T?, string?>` (nulo ↔ nulo) y el `ValueComparer<T?>` por JSON que hoy se copia cuatro veces. Es el patrón de
  `RelocationProposalModel.Jsonb<T>` / `ComparerOf<T, TConcrete>` de Wms, adaptado a propiedades nulas. El nombre de la tarjeta
  (`JsonbOf<T>()`) es indicativo: se usa `Jsonb<T>` como en Wms.
- `ProjectScopeJson` y `ProjectPlanJson` son idénticos (`JsonSerializerDefaults.Web` + `JsonStringEnumConverter`): quedan en uno
  solo (p. ej. `ProjectJson`). Mismo serializador → mismos bytes en la base y mismo modelo EF.
- Usan el helper: `ConfigureProject` (`project_scope` de `quotations` **y** de `orders`, línea 840) y `ConfigureProjectPlan`
  (`project_plan`, `project_plan_pricing`, `project_approval`). Nombres de columna, nulabilidad y comentarios de por qué cada
  columna va aparte se conservan.

**Pieza 3 — `ApproveProject` sin copia de `Touch` (Quotations, Domain).**
- `Quotation.Touch` (privado, `Modules.Quotations.Domain/Quotation.cs`) pasa de `MemberId updatedBy` a `MemberId? updatedBy`: con
  `null` conserva `UpdatedBy` (el último editor humano), igual que ya hacen `Expire` y `VoidForCancelledOrder`. Recalcula totales,
  fecha y versión como siempre. Los demás llamadores pasan un `MemberId` no nulo y no cambian de comportamiento.
- `ApproveProject` reemplaza el `if (recordedBy is { } recorder) … else { … }` por `Touch(recordedBy, occurredAt)`. La rama sin
  persona sigue existiendo para la 497 (no se quita), ahora sin duplicar.
- `QuotationChangeSummary.ProjectApproved` y su caso `ProjectApprovalChannel.Link => "enlace"` no se tocan.

**Pieza 4 — Prueba más fuerte del PDF de una aprobada (Quotations, pruebas de integración).**
- `ProjectClientViewApiTests.AnApprovedQuotationPrintsTheFrozenMilestonesWithTheAcceptedPhase` hoy afirma sólo el `when` de los
  hitos del payload. Se suma: 4 hitos, sus `base`, `taxAmount` y `total`, y `data.total`. Valores de fuente independiente: los de
  `ProjectPlanQuotationTests.AcceptingTheOptionalPhaseAddsItsOwnMilestone` y de la vista del cliente de la misma prueba.

**Alternativas descartadas:**
- Guarda corta en Pipeline: `return true` al inicio si `effect == Approved && snapshot?.Status == Approved` — descartada: un
  `approved` repetido dejaría de refrescar la foto y el monto, a diferencia del `converted` repetido, y la regla de la tarjeta pide
  copiar la forma de la guarda de `Converted` (hecho en la foto que sólo frena el `Win`).
- Guarda por el negocio (mirar si el historial tiene un `Reopen` de usuario) — descartada: lógica de historial en el aplicador y
  acoplada al orden de los eventos; el hecho vive en la foto, como `OrderCancelledAt`.
- Ganar igual (el owner decide que sí) — descartada: pisaría una decisión humana posterior con un reintento.
- Camino corto del helper: unificar sólo las tres columnas del plan y dejar la cuarta copia (`project_scope`) — descartada:
  deja duplicación, que `atajos.md` cuenta como atajo.
- Helper compartido en `BuildingBlocks` para Wms y Quotations — descartada: pieza nueva entre módulos fuera del alcance de la
  tarjeta; las dos copias por módulo son privadas y estables.
- `Touch(recordedBy ?? UpdatedBy, …)` literal de la tarjeta — no compila: `UpdatedBy` es `MemberId?` y `Touch` pide `MemberId`.
  Ensanchar el parámetro a `MemberId?` es la forma que lo permite sin `!` ni casts.
- Quitar la rama `recordedBy` nulo — descartada: la usa la 497 (aprobación por enlace).
- Render real del PDF en la prueba — no aplica en ronda: requiere `qcode-pdf` real (servicio externo).

## 3. Código a imitar

- Guarda con `bool` desde el dominio: `src/Modules/Pipeline/Modules.Pipeline.Domain/DealQuotation.cs` (`MarkOrderCancelled`) y su
  uso en `src/Modules/Pipeline/Modules.Pipeline.Application/QuotationEvents.cs` (`ApplyOrderCancelledAsync`, paso 5 de
  `ApplyQuotationAsync` con `OrderCancelledAt`).
- Prueba del aplicador: `tests/Modules/Pipeline/Modules.Pipeline.UnitTests/QuotationEventApplierTests.cs`
  (`AConvertedArrivingAfterTheCancellationKeepsItAndDoesNotWinAgain`, `ARepeatedApprovalChangesNothing`).
- Prueba de la foto: `tests/Modules/Pipeline/Modules.Pipeline.UnitTests/DealQuotationTests.cs`
  (`ACancellationOfAnotherOrderChangesNothing`).
- Helper `jsonb`: `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/RelocationProposalModel.cs` (`Jsonb<T>`, `ComparerOf`).
- Prueba de mapeo: `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsDbContextMappingTests.cs`
  (`TheModelHasNoChangesPendingAMigration`).
- `MemberId?` que conserva el último editor: `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`
  (`VoidForCancelledOrder`, `Expire`).
- Prueba de dominio de la aprobación: `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs`
  (`ApprovingFreezesEachMilestoneWithItsTaxableExemptAndTax`).
- Payload del PDF: `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectClientViewApiTests.cs`
  (`APlanPrintsPhasesMilestonesSupportAndAssumptions`).

## 4. Reglas del repo que aplican

- `CLAUDE.md` — TDD con RED y GREEN literales; editar `.cs` con la herramienta de edición (nunca `Set-Content`); commits con
  `Session:` y `Co-Authored-By:`; el implementador no corre el gate; integración filtrada por nombre de prueba.
- `CLAUDE.md` § Reglas duras — el `Up` de una migración no borra datos: aquí **no hay migración**; si
  `TheModelHasNoChangesPendingAMigration` se pone roja, el helper cambió el modelo y se corrige el helper, no se genera migración.
- `.claude/rules/pipeline.md` — viñeta de `Approved` terminal para `sent`; se amplía con esta guarda.
- `.claude/rules/quotations-pos-catalog.md` — viñeta «Aprobar a mano una cotización con plan congela el plan de pagos en
  `project_approval`…» (columna propia, `Link` ya se lee aunque no se escribe) y la de `qcode-pdf` (toda falla sale 502; el
  servicio es externo).
- `.claude/rules/pruebas-y-entorno-local.md` — harness y Testcontainers de la prueba de integración (Kiri:
  `-e DOCKER_HOST=npipe://./pipe/kiri`).
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.36.0/docs/atajos.md` — duplicación y pruebas que no protegen.

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Pipeline/Modules.Pipeline.Domain/DealQuotation.cs` | `MarkApproved` devuelve `bool`: `true` sólo al entrar a `Approved`. |
| `src/Modules/Pipeline/Modules.Pipeline.Application/QuotationEvents.cs` | Paso 5: `Approved` gana sólo en la primera aprobación; resumen XML de `ApplyApprovedAsync` y comentario del paso 5 al día. |
| `tests/Modules/Pipeline/Modules.Pipeline.UnitTests/DealQuotationTests.cs` | Prueba nueva del `bool` de `MarkApproved`. |
| `tests/Modules/Pipeline/Modules.Pipeline.UnitTests/QuotationEventApplierTests.cs` | Prueba nueva: el `approved` repetido no gana el negocio reabierto a mano. |
| `.claude/rules/pipeline.md` | La regla y su motivo, con el nombre de la prueba. |
| `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs` | Helper `Jsonb<T>` y un solo `JsonSerializerOptions`; las cuatro propiedades lo usan. |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsDbContextMappingTests.cs` | Prueba de caracterización de las columnas `jsonb` del proyecto. |
| `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` | `Touch(MemberId?, …)` y `ApproveProject` sin la copia. |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs` | Prueba nueva de la aprobación sin persona (`recordedBy` nulo). |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectClientViewApiTests.cs` | Aserción más fuerte del payload del PDF de la aprobada con fase aceptada. |
| `.claude/rules/quotations-pos-catalog.md` | Una frase en la viñeta de aprobación: el helper `Jsonb<T>` es el único mapeo `jsonb` del proyecto, y `Touch(null)` conserva el último editor. |

## 6. Pasos

Bloque único (6 pasos chicos, un implementador, un commit por paso).

1. **CA-1, dominio.** Primero la prueba `ARepeatedApprovalReportsItWasAlreadyApproved` en `DealQuotationTests`: una foto recién
   creada (`Sent`) → `MarkApproved` devuelve `true` y queda `Approved`; la segunda llamada devuelve `false`; sobre una foto
   `Converted` (vía `Refresh(..., converted: true, ...)`) devuelve `false` y sigue `Converted`. RED: error de compilación
   (`MarkApproved` es `void`); la evidencia es la salida del build. GREEN: `MarkApproved` devuelve `bool`.
2. **CA-1, aplicador.** Primero la prueba `ARepeatedApprovalDoesNotWinADealReopenedByHand` en `QuotationEventApplierTests`:
   `ApplyApprovedAsync` gana el negocio; se reabre a mano con `deal.Reopen(bed.Pipeline, null, DealActor.ForUser(<miembro>), t)`;
   el mismo `fact` aprobado otra vez → `ApplyApprovedAsync` devuelve `true`, el negocio sigue abierto (`IsClosed == false`, misma
   `StageId` que dejó el `Reopen`, misma `Version`) y hay **un solo** `DealWon` en la auditoría. RED: el negocio vuelve a ganarse.
   GREEN: el paso 5 de `ApplyQuotationAsync` usa el `bool` de `MarkApproved` para `Approved`. Siguen verdes
   `ARepeatedApprovalChangesNothing`, `AnApprovalWithoutASnapshotCreatesAndWins`, `AnApprovedProjectWinsItsDealWithoutAnOrder`,
   `ALateSentDoesNotUndoAnApproval` y las de `Converted`. Después, la viñeta de `.claude/rules/pipeline.md`: «un `approved`
   repetido no vuelve a ganar el negocio que alguien reabrió a mano: es el mismo hecho reentregado, y `MarkApproved` dice si la
   foto entró a `Approved` ahora (como `OrderCancelledAt` para `converted`)», con el nombre de la prueba y la consecuencia
   aceptada de la foto suelta (§2).
3. **CA-2.** Primero la prueba de caracterización `TheProjectJsonbColumnsKeepTheirTypeAndCompareByContent` en
   `QuotationsDbContextMappingTests`: para `Quotation.ProjectScope`, `Order.ProjectScope`, `Quotation.ProjectPlan`,
   `Quotation.ProjectPricing` y `Quotation.ProjectApproval`, la columna es `jsonb` y nula, y el `ValueComparer` de la propiedad dice
   igual a dos instancias distintas con el mismo contenido y distinto a una con un campo cambiado (los valores de ejemplo, de los
   fixtures de pruebas vecinas o armados a mano). Se escribe y corre **en verde contra el código actual** (refactor: no hay RED
   posible sin cambiar comportamiento; la evidencia es verde antes y verde después). Cambio: helper `Jsonb<T>` y un solo
   `JsonSerializerOptions`. Verde después: esa prueba, `TheModelHasNoChangesPendingAMigration`, y en integración
   (filtradas por nombre) `TheApprovalMigrationOnlyAddsANullableColumn`, `AnApprovalByLinkIsReadFromItsOwnColumn` y
   `ApprovingFromReadyAndFromSentFreezesTheMilestones`. Ningún archivo nuevo en `Migrations/`.
4. **CA-3.** Primero la prueba `ApprovingWithoutAPersonKeepsTheLastEditor` en `ProjectPlanQuotationTests`: sobre
   `ReadyQuotation()` (el último editor es `Lead`, por `MarkProjectReady(Lead, …)`), `ApproveProject(ApprovedOn,
   ProjectApprovalChannel.Link, NoPhases, null, t)` → `Status == Approved`, `UpdatedBy == Lead`, `UpdatedAt == t`,
   `Version == antes + 1`, `ProjectApproval.RecordedBy == null`, `Total == 69_330_000m`. Pasa en verde con el código actual
   (cubre la rama que se va a reescribir); ésa es la red del refactor. Cambio: `Touch(MemberId?, …)` con `null` que conserva
   `UpdatedBy`, y `ApproveProject` llama `Touch(recordedBy, occurredAt)`. Verde después: esa prueba,
   `ApprovingFreezesEachMilestoneWithItsTaxableExemptAndTax`, `AcceptingTheOptionalPhaseAddsItsOwnMilestone` y el resto de
   `Modules.Quotations.UnitTests` (todos los llamadores de `Touch`).
5. **CA-4.** Se refuerza `AnApprovedQuotationPrintsTheFrozenMilestonesWithTheAcceptedPhase` en `ProjectClientViewApiTests`: el
   `projectPlan.milestones` del payload a `qcode-pdf` tiene 4 elementos, `base` `[27_200_000, 20_400_000, 20_400_000, 9_500_000]`,
   `taxAmount` `[532_000, 399_000, 399_000, 0]`, `total` `[27_732_000, 20_799_000, 20_799_000, 9_500_000]`, y `data.total` es
   `78_830_000` (el mismo `total` de la vista del cliente). Se espera verde con el código actual; si sale rojo es un defecto real
   del PDF de la aprobada: se para y se reporta, no se ajusta el esperado. Corre filtrada por nombre
   (`--filter "FullyQualifiedName~AnApprovedQuotationPrintsTheFrozenMilestonesWithTheAcceptedPhase"`).
6. **Cierre de documentación.** Una frase en la viñeta de aprobación de `.claude/rules/quotations-pos-catalog.md` (helper único y
   `Touch` con `null`). En el comentario de cierre de la tarjeta, la línea «Pendiente de prueba manual del owner: PDF real de una
   aprobada con fase aceptada contra `qcode-pdf` (4 hitos, total congelado)».

Cobertura: CA-1 → pasos 1 y 2; CA-2 → paso 3; CA-3 → paso 4; CA-4 → paso 5 (automático) y 6 (manual pendiente).

## 7. Atajos prohibidos

- Saltarse la guarda con un `return` temprano en el aplicador para `approved` repetido (deja de refrescar la foto y no es la
  forma de `Converted`).
- Leer el historial del negocio o el actor del último cambio de etapa desde el aplicador para decidir si se gana.
- Dejar la cuarta copia del conversor (`project_scope`) o dejar dos `JsonSerializerOptions` iguales.
- Generar o editar una migración, o tocar el `QuotationsDbContextModelSnapshot`, para que la prueba de snapshot pase.
- `Touch(recordedBy ?? UpdatedBy!.Value, …)`, `!` o casts para que compile; o quitar la rama sin persona que usará la 497.
- Tocar `QuotationChangeSummary` o el caso `ProjectApprovalChannel.Link`.
- Ajustar el valor esperado de la prueba del payload al que salga (prueba tautológica); los esperados son los literales del §6.
- Llamar a `qcode-pdf` real desde una prueba o pedir credenciales.
- Simular el repositorio o el aplicador fuera de los dobles que ya usa `ApplierBed`.

## 8. Lo que queda al criterio del implementador

- El nombre de la variable del paso 5 (`canWin`, `firstApproval`…) y si el `bool` de `MarkApproved` se guarda antes del `if` o
  se lee dentro.
- El nombre del `JsonSerializerOptions` unificado y si el helper recibe las opciones por parámetro o usa la constante.
- Cómo arma la prueba de caracterización los valores de ejemplo de cada record (helpers locales o fixtures existentes), siempre
  que cada propiedad tenga su par igual y su par distinto.
- El miembro de `DealActor.ForUser(...)` en la prueba del paso 2 (cualquier `Guid`).
- La redacción de las viñetas de las reglas, dentro de las dos líneas por idea.
