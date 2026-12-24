# Cotización de proyecto: precio, plan de pagos y PDF (rebanada 4)

Tarjeta: Trello 493 (<https://trello.com/c/WqTDchNn>), «[backend] Cotización de proyecto: precio, plan de pagos y PDF». Rebanada 4 de 6
de la necesidad <https://trello.com/c/UvP1xZpE>. Rama: `feature/projects-quotation-pricing` (desde `develop` `01a3f6775`, con las
rebanadas 2 y 3 ya mergeadas). Habilita la tarjeta <https://trello.com/c/OadOwnJp>. Base: spec `2026-12-14-proyectos-cotizacion-design.md`
§4.1, §5 y §6 y plan `2026-12-14-proyectos-cotizacion.md` «Rebanada 4» (rama local `feature/proyectos-cotizacion`, `5a1480796`),
contrastados con el código de `develop`; donde difieren, manda el código y la diferencia se nombra abajo. Migraciones: **una, aditiva**,
en Quotations (`AddProjectPlanPricing`: una columna `jsonb` nula en `quotations.quotations`). Sin corte.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> El líder pone precio antes de IVA, por fase o global, y arma el plan de pagos; el sistema calcula el IVA de cada cobro y la vista del
> cliente. Rebanada 4 de 6.

Contrato de la tarjeta (prefijo `/api/v1/tenants/{tenantId}/projects`, propuesto; todo exige `projects.manage`):

- `PUT /quotations/{id}/pricing` y `POST /quotations/{id}/pricing/preview` (mismo cuerpo, no escribe): `{ pricingMode: PerPhase|Global,
  globalPrice, defaultServiceTypeId, billingMode: Fixed|Executed, rates[{ roleId, hourlyRate }], phases[{ id, optional, price }], items[{
  id, serviceTypeId, value }], support { days, price, serviceTypeId }, milestones[], billingAccount, validUntil, pricesCurrency }`.
- Hito: `{ id, name, trigger: Approval|PhaseDelivery|Closing|Date, phaseId, date, unit: Percent|Amount, amount }`.
- `pricing` en la respuesta: lo anterior, el sugerido por fase e ítem, cada hito con `base`, `taxableBase`, `exemptBase` y `taxAmount`,
  y `totals { base, taxableBase, exemptBase, tax, total, totalWithOptional, suggested }`.
- `POST /quotations/{id}/ready` · `GET`, `PUT /quotations/{id}/client-view` `{ showPhasePrices, showHours }` · `POST
  /quotations/{id}/pdf` (en `Ready`, `Sent` y `Approved`).
- Errores 422: `quotation.project.pricing_incomplete`, `quotation.project.stage_invalid`, `quotation.project.service_type_invalid`,
  `validation.failed` (`Milestones`, `PricesCurrency`…).
- No cambia el precio con IVA incluido de las cotizaciones de noviembre ni la huella de los PDF guardados.

Reglas de cálculo de la tarjeta (detalle en el §5 del spec base):

- Precios antes de IVA. El IVA sale del catálogo, por el tipo de servicio de cada ítem. Una línea por variante; redondeo fijo a dos
  decimales.
- Los porcentajes van sobre el total sin opcionales y sin soporte. El IVA de cada hito sale de lo que falta por asignar: el último toma el
  resto.
- El soporte con valor agrega su propio hito al cierre. Por ejecutado sólo admite un anticipo.

Términos de la tarjeta:

- **Plan de pagos** e **Hito** (`ProjectMilestone`): cobros acordados de un proyecto y cada uno de ellos. _Evitar:_ cuota. — nuevo

Criterios de aceptación (copiados de la tarjeta):

- **CA-1.** Caso del prototipo: total 68.000.000; con opcional 77.500.000; gravado 7.000.000; exento 61.000.000; IVA 1.330.000; con IVA
  69.330.000.
- **CA-2.** 40/30/30: 27.200.000, 20.400.000 y 20.400.000; IVA 532.000, 399.000 y 399.000.
- **CA-3.** Fase 1 por 12.000.000 y el resto al 82,35 %: IVA 760.000 y 570.000.
- **CA-4.** La vista previa y el guardado dan lo mismo. Cambiar la tarifa en Configuración no mueve una cotización guardada.
- **CA-5.** Un plan que no cuadra marca `Milestones`; precios en otra moneda marcan `PricesCurrency`.
- **CA-6.** La vista del cliente y el PDF nunca traen tarifas, sugerido, comentarios ni lo que pidió el cliente.

Fuera de esta rebanada (de la tarjeta): aprobar (5), enviar (6), cobrar los hitos (entrega 3). Decisiones pendientes del owner según la
tarjeta: ninguna.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas «4 · Cotización: precio y pagos (líder)» y «5 · Cotización: vista del cliente».
Necesidad: https://trello.com/c/UvP1xZpE
Evidencia: API

## 2. Diseño

### Términos

Términos nuevos de la tarjeta (mandan; `docs/glosario.md` todavía no los tiene y los suma el commit `docs:` del cierre en `develop`):
**Plan de pagos** e **Hito** (`ProjectMilestone`). En código, prosa y mensajes nunca «cuota». Términos del glosario que se usan:
**Cotización de proyecto** (`Quotation` con `ProjectPlan`), **Alcance** (`ProjectPlanScope`), **Fase** (`ProjectPlanPhase`), **Ítem**
(`ProjectPlanItem`), **Fase opcional** (`Optional`), **Líder** (`Lead`), **Rol** (`ProjectRole`), **Tarifa** (`HourlyRate`), **Tipo de
servicio** (`ServiceType`), **Empresa** (`Company`: la facturadora de la cuenta de cobro; se evita «compañía»). «Soporte» en esta
tarjeta es el soporte posterior del proyecto (`ProjectSupport`: días y precio), no el módulo `support` ni el «Soporte de la incapacidad»
del glosario.

| Término | Nombre en código | Capa / módulo | Patrón |
| --- | --- | --- | --- |
| Precio del líder (modalidad, cobro, tarifas congeladas, foto de tipos, soporte, plan de pagos, vista del cliente) | `ProjectPricing` (nuevo, record), `Quotation.ProjectPricing`, columna `project_plan_pricing jsonb` | Quotations.Domain + Infrastructure | Foto `jsonb` que sólo escribe el agregado, como `ProjectPlan` (`ConfigureProjectPlan`) |
| Modalidad | `ProjectPricingMode { Global, PerPhase }` (existe, `ProjectScope.cs`) | Quotations.Domain | Enum por nombre; se reutiliza el de noviembre |
| Forma de cobro | `ProjectBillingMode { Fixed, Executed }` (nuevo) | Quotations.Domain | Enum por nombre |
| Hito | `ProjectMilestone(Guid Id, string Name, ProjectMilestoneTrigger Trigger, Guid? PhaseId, DateOnly? Date, ProjectMilestoneUnit Unit, decimal Amount)`, `enum ProjectMilestoneTrigger { Approval, PhaseDelivery, Closing, Date }`, `enum ProjectMilestoneUnit { Percent, Amount }` (nuevos) | Quotations.Domain | Valor dentro de la foto |
| Tarifa congelada | `ProjectRoleRate(Guid RoleId, string Name, decimal HourlyRate)` (nuevo) en `ProjectPricing.Rates` | Quotations.Domain | Foto (spec base §4.1 `rates[]`) |
| Foto del tipo de servicio | `ProjectServiceTypeSnapshot(Guid Id, string Name, Guid VariantId, Guid ProductId, int TaxPercentage, ProductKind Kind, SalesUnit SalesUnit)` (nuevo) en `ProjectPricing.ServiceTypes` | Quotations.Domain | Foto, como `ProjectServiceLine` de noviembre |
| Soporte | `ProjectSupport(int Days, decimal? Price, Guid? ServiceTypeId)` (nuevo) | Quotations.Domain | Valor |
| Vista del cliente (ajustes) | `ProjectClientViewSettings(bool ShowPhasePrices, bool ShowHours)` (nuevo) | Quotations.Domain | Valor |
| Reparto del precio | `ProjectPricingMath.Distribute(decimal price, IReadOnlyList<decimal> suggested)` (nuevo, estático) | Quotations.Domain | Función pura |
| Líneas del documento | `ProjectPlanLines.Build(ProjectPlan plan, ProjectPricing pricing, IReadOnlySet<Guid> acceptedOptionalPhaseIds)` → `ProjectPlanLine(Guid VariantId, Guid ProductId, decimal Base, int TaxPercentage, ProductKind Kind, SalesUnit SalesUnit)` (nuevo) | Quotations.Domain | Función pura; el agregado las convierte en `QuotationItem` |
| IVA de cada hito | `ProjectMilestoneAllocation.Allocate(ProjectPlan plan, ProjectPricing pricing, IReadOnlySet<Guid> acceptedOptionalPhaseIds, bool itemizesVat)` → `ProjectMilestoneAmounts(IReadOnlyList<ProjectMilestoneAmount> Milestones, ProjectMilestoneAmount? Support)`, `ProjectMilestoneAmount(Guid? Id, decimal Base, decimal TaxableBase, decimal ExemptBase, decimal TaxAmount)` (nuevo) | Quotations.Domain | Función pura |
| Lo que falta para la vista del cliente | `ProjectPricingGapCode` (nuevo) y `ProjectPricingIncompleteException : DomainException, IHasProblemExtensions` (nuevo) | Quotations.Domain | Calco de `ProjectPlanGapCode` y `ProjectPlanScopeIncompleteException` |
| Pasos que comparten guardar y vista previa | `ProjectPricingApplication` (nuevo, `internal static`) | Quotations.Application | Calco de `QuotationEditsApplication` / `ProjectScopeApplication` |
| Tipos de servicio de la configuración | `IProjectServiceTypeDirectory` → `ProjectServiceTypeFacts(Guid Id, string Name, Guid VariantId, bool IsDefault, bool Archived)` (puerto nuevo) → `ProjectServiceTypeDirectory` (Bootstrapper, sobre `IServiceTypeRepository` de Projects) | Quotations.Application / Bootstrapper | Puerto con adaptador en el composition root, como `IProjectRoleDirectory` → `ProjectRoleDirectory` |
| Vista del cliente (pantalla 5, PDF y, en la rebanada 6, la página pública) | `ProjectClientView.Build(...)` → `ProjectClientViewDto` (nuevo) | Quotations.Application | Compositor puro, como `ProjectQuotationComposer` |
| PDF de la cotización con plan | `ExportProjectQuotationPdfHandler` (nuevo) sobre `IQuotationPdfProvider`; `QuotationPdfProjectPlan` (nuevo) en `QuotationPdfDocument` | Quotations.Application + Infrastructure (`quotation.typ`) | Calco de `ExportQuotationPdfHandler` y de `QuotationPdfScope` |

### Lo verificado en el código

- **El plan y los campos de precio ya existen a medias.** `ProjectPlanPhase.Price`, `ProjectPlanItem.ServiceTypeId` y `ProjectPlanItem.Value`
  viven en la foto `project_plan` desde la rebanada 2 (D-5 de su spec) y nadie los escribe; `ProjectPlanScope.WithPricingOf` los conserva
  por id en cada `PUT /scope`. `ProjectPlan` **no** tiene tarifas, modalidad, hitos, soporte ni vista del cliente: el spec base §4.1 los
  pedía y la rebanada 2 no los construyó.
- **El `pricing` de hoy lee la tarifa vigente.** `ProjectQuotationComposer.PricingOf` calcula rates y sugeridos con `IProjectRoleDirectory.ListAsync`
  (la configuración), así que hoy cambiar la tarifa en Configuración **sí** mueve el sugerido de toda cotización (contra CA-4).
  `ProjectPlanPricingDto(Rates, SuggestedTotal, Phases, Items)`, `ProjectRoleRateDto`, `ProjectPhasePricingDto(PhaseId, Optional, Hours,
  Suggested, Price)` y `ProjectItemPricingDto(ItemId, ServiceTypeId, Value)` existen; el sugerido de un rol es `Math.Round(horas × tarifa,
  2, AwayFromZero)` (D-19).
- **Una cotización con plan nace sin líneas, sin cuenta y sin vigencia** (`Quotation.CreateProjectPlan`: `ProjectScope = null`,
  `ProjectPricingMode = null`, `QuotationParties.Empty`, `billingAccount: null`). `EnsurePlanStage` exige `Draft` y la etapa;
  `StageInvalid()` da `quotation.project.stage_invalid`.
- **La línea guarda el precio con IVA incluido.** `QuotationItem` recibe `unitPrice` con IVA, lo pasa por `VatIncludedLine.ChargedListPrice`
  (que aplica la `PriceRounding` del documento) y saca `TaxAmount = Round(total × t / (100 + t), 2)` y `Subtotal = total − TaxAmount`. La
  tasa efectiva es la del producto sólo si `ChargesVat` y `TaxCountries.ItemizesTaxIn(currency, country)`; si no, 0 (`QuotationItem.Apply`).
  En COP la regla por defecto es de pesos enteros (`PriceRounding.LegacyFor`): movería la base que escribe el líder. Por eso el spec base
  fija `PriceRounding(2, Nearest)` en estas cotizaciones; con dos decimales, `Round(base × (100 + t)/100, 2)` devuelve `Subtotal == base`
  para t en 0..100 (lo amarra una `Theory`).
- **Cambiar la cuenta cambia la moneda.** `Quotation.ApplyBillingAccount` (privado) fija `Currency = CurrencyFor(cuenta)`, borra la regla de
  redondeo guardada y reprecia las líneas: en un proyecto de noviembre borra los precios (`ProjectScope.WithoutPrices`); en uno estándar
  exige `repricing`. Las retenciones del cliente se vuelven a resolver con `ReResolveMunicipal` cuando cambia la empresa. Lo arma la
  aplicación con `QuotationBillingAccountResolver.ResolveAsync` y `MunicipalContexts.ResolveAsync` (`QuotationEditsApplication`).
  Noviembre ignora en silencio precios escritos en otra moneda (`ProjectScopeApplication.ApplyAsync`, `PricesCurrency`); esta tarjeta los
  rechaza con `validation.failed` en `PricesCurrency`.
- **El IVA y la variante de un tipo de servicio salen del catálogo.** `ServiceType` (Projects) guarda `Variant` (`ServiceVariantSnapshot`:
  variante, producto, nombre, código), `IsDefault` e `IsArchived`; `IServiceTypeRepository.ListAsync(tenantId)` filtra por tenant. La tasa,
  si está activa y si es servicio salen de `IQuotationProductPricingLookup.FindManyAsync` (`QuotationVariantPricingRef.TaxPercentage`,
  `IsActive`, `Kind`). Quotations no referencia Projects (`QuotationsLayerTests`); Bootstrapper ya ve los dos (`ProjectRoleDirectory`).
- **Los códigos.** `quotation.project.stage_invalid` y `validation.failed` existen. `quotation.project.pricing_incomplete` y
  `quotation.project.service_type_invalid` **no existen**: son nuevos (constantes en `ProjectErrors`). `quotation.project.service_invalid`
  (noviembre) no se reutiliza: es otro contrato.
- **El PDF sale de la respuesta de la pantalla.** `QuotationPdfProvider.EnsureCurrentAsync` arma el documento con
  `IQuotationResponseComposer.ComposeAsync(quotation.ToDto())` y `QuotationPdfDocumentMapper.From`, y regenera sólo si
  `QuotationPdf.IsStaleFor(version, logo, numberFormat, contentFingerprint)`. La huella (`QuotationPdfSectionsBuilder.Fingerprint`) es de las
  secciones configurables y del idioma, no de la cotización. `quotation.typ` ya pinta «Alcance» desde `data.scope` (`QuotationPdfScope`,
  noviembre). `ExportQuotationPdfHandler` (`POST /quotations/{id}/pdf`) llama `ProjectPlanGuard.EnsureNone`: una con plan responde
  `quotation.project.plan_required`.
- **Estados.** `QuotationStatus.Approved` existe (rebanada 2) y nadie lo escribe; `Sent` sólo lo escribirá la rebanada 6. El PDF de esta
  rebanada se prueba en `Ready`; `Sent` y `Approved` se cubren en la unitaria de la regla.
- **Acceso.** `ProjectQuotationAccess.EnsureManagerAsync` exige `projects.manage` y el módulo `projects`; `ProjectQuotationLoader.LoadAsync`
  da 404 a una sin plan (D-15 de la rebanada 2); la lectura sin rastreo para un cálculo previo es `IQuotationRepository.FindUntrackedAsync`
  (`PreviewQuotationHandler`).
- **Historial y acciones.** `QuotationHistoryEventType` se guarda como texto y crece al final (`ScopeSubmitted`, `ReturnedToEstimation`);
  `QuotationChangeSummary` tiene sus textos; `ProjectQuotationActions.For` arma `allowedActions[]` por nombre.
- **Evidencia.** `tests/Shared/ApiEvidence.cs` (`ApiEvidence.WriteAsync`), usado por `ProjectQuotationScopeApiTests`.

### Piezas por capa

**Quotations.Domain** (`src/Modules/Quotations/Modules.Quotations.Domain/`)

- `ProjectPricing.cs` (nuevo): los records y enums de la tabla de términos, más:
  - `sealed record ProjectPricing(ProjectPricingMode Mode, decimal? GlobalPrice, Guid? DefaultServiceTypeId, ProjectBillingMode
    BillingMode, IReadOnlyList<ProjectRoleRate> Rates, IReadOnlyList<ProjectServiceTypeSnapshot> ServiceTypes, ProjectSupport Support,
    IReadOnlyList<ProjectMilestone> Milestones, ProjectClientViewSettings ClientView)` con igualdad por valor de sus listas (como
    `ProjectPlanScope`).
  - `ProjectPricingLimits`: `MaxPrice = ProjectScopeLimits.MaxPrice`, `MaxHourlyRate = 999_999_999_999.99m` (repite
    `ProjectRole.MaxHourlyRate`), `Milestones = 30`, `MilestoneNameMaxLength = 120`,
    `MaxSupportDays = 3650`, `PercentTolerancePerMilestone = 0.01m` (por ciento del total).
  - `ProjectClientViewSettings.Default` = `(ShowPhasePrices: true, ShowHours: false)`.
- `ProjectPricingMath.cs` (nuevo): `Distribute` reparte en proporción al sugerido, redondea cada parte a dos decimales (`AwayFromZero`) y
  deja el residuo en la última; con suma de sugeridos 0, partes iguales con el mismo residuo.
- `ProjectPlanLines.cs` (nuevo): una línea por variante usada, con la suma de los valores de sus ítems (fases no opcionales, más las
  opcionales aceptadas, más los ítems sueltos) y del soporte con precio. Un ítem sin `ServiceTypeId` toma `DefaultServiceTypeId`. Dos tipos
  con la misma variante caen en la misma línea. Orden: el de la primera aparición en el alcance; el soporte al final si su variante es
  nueva.
- `ProjectMilestoneAllocation.cs` (nuevo): el algoritmo del spec base §5, con la base de cada tasa **efectiva** (0 si `itemizesVat` es
  falso): (1) hitos `Amount` con `PhaseId` toman la mezcla de tasas de esa fase, hasta agotar cada bolsa; (2) los demás `Amount`, después
  los `Percent` en orden, toman la mezcla de lo que queda; (3) el último toma el resto, base e IVA. La parte gravada de un hito por tasa es
  `Round(base × bolsa_t / restante, 2)` (la última tasa toma la diferencia), su IVA `Σ Round(gravado_t × t / 100, 2)`, y el último hito toma
  `IVA del documento sin soporte − Σ IVA anteriores`. El soporte con precio va aparte con su propio `ProjectMilestoneAmount` (`Id = null`),
  base = precio e IVA con la tasa de su tipo. Una fase opcional aceptada agrega su hito propio con su precio y su IVA y no mueve los demás
  (la usa la rebanada 5; se construye y se prueba aquí porque el plan base la pone en 4.2). `IVA del documento` = suma de los `TaxAmount`
  de las líneas que arma `ProjectPlanLines` (misma fórmula que `VatIncludedLine`), para que `Σ hitos + soporte == Quotation.TaxAmount`.
- `ProjectMilestoneAllocation.Validate(plan, pricing)` → lista de `(string Field, string Message)`: porcentajes y montos que no suman la base
  sin opcionales ni soporte (el último `Percent` absorbe la diferencia si no pasa de `0,01 % × total × hitos por porcentaje`), un
  `PhaseDelivery` a una fase opcional o inexistente, más de un hito o un hito que no es `Approval` en `Executed`. La aplicación la convierte
  en `ValidationException` (campo `Milestones` o `Milestones[i].<Campo>`).
- `ProjectPricingGap.cs` (nuevo): `enum ProjectPricingGapCode { BillingAccountMissing, ValidUntilMissing, PriceMissing,
  ServiceTypeMissing, ItemValuesUnbalanced, MilestonesMissing }` (vocabulario cerrado, por nombre; un valor nuevo va al final),
  `ProjectPricingGap(Code, Guid? PhaseId, int Count)` y `ProjectPricingIncompleteException` (código `pricing_incomplete`, `missing` con
  `ProjectPlanGapView`, la misma forma del 422 de `scope_incomplete`).
- `ProjectErrors`: `PricingIncomplete = "quotation.project.pricing_incomplete"`, `ServiceTypeInvalid =
  "quotation.project.service_type_invalid"` (nuevos).
- `Quotation`:
  - `ProjectPricing? ProjectPricing { get; private set; }` (columna aparte, ver D-1).
  - `void ApplyProjectPricing(ProjectPricingEdit edit, QuotationBillingAccount? billingAccount, DateOnly? validUntil, MunicipalContext
    municipal, IReadOnlyList<ProjectServiceTypeSnapshot> serviceTypes, MemberId by, DateTimeOffset now)`: exige plan, `Draft` y etapa
    `Pricing` o `Ready` (si no `StageInvalid`); aplica la cuenta (ver abajo), `ReResolveMunicipal`, `ValidUntil`; escribe `Optional` y
    `Price` de cada fase y `ServiceTypeId` y `Value` de cada ítem en el alcance (reparte con `Distribute` lo que venga sin valor); guarda
    `ProjectPricing`; fija `PriceRounding(2, Nearest)` y rehace las líneas (`RebuildProjectPlanLines`); en `Ready` con huecos vuelve a
    `Pricing`; `Touch`. `ProjectPricingEdit` (nuevo) es el cuerpo ya validado (modo, global, por defecto, cobro, tarifas, fases, ítems,
    soporte, hitos).
  - La cuenta: `ApplyBillingAccount` gana una rama para el plan (como la de `ProjectScope`): cambia `Currency` sin repreciar ni borrar,
    porque las líneas se rehacen enseguida desde el plan; el flete queda en cero como hoy.
  - `void MarkProjectReady(MemberId by, DateTimeOffset now)`: `Draft` y `Pricing` (si no `StageInvalid`); con huecos
    `ProjectPricingIncompleteException`; si no, rehace las líneas (el alcance pudo cambiar tras devolver a estimación), pasa a `Ready` y
    `Touch`.
  - `void SetProjectClientView(ProjectClientViewSettings settings, MemberId by, DateTimeOffset now)`: `Draft` y `Pricing` o `Ready`.
  - `IReadOnlyList<ProjectPricingGap> ProjectPricingGaps()`: sin empresa, sin vigencia, fase (`PerPhase`) o global (`Global`) sin precio,
    ítems sin tipo y sin tipo por defecto, fase cuyos ítems no suman su precio (pasa tras devolver a estimación), `Fixed` sin hitos.
  - `void EnsureProjectPricingStage()`: plan, `Draft` y etapa `Pricing` o `Ready`; si no, `StageInvalid`. No cambia nada (como
    `EnsureAcceptsTasks`).
  - `void EnsureProjectPdfAvailable()`: `Draft` con etapa `Ready`, o `Sent`, o `Approved`; si no, `StageInvalid`.
  - `UsePriceRounding` no cambia la regla de una cotización con plan (la de dos decimales manda; red del dominio).

**Quotations.Application** (`src/Modules/Quotations/Modules.Quotations.Application/`)

- `IProjectServiceTypeDirectory.cs` (puerto nuevo): `ListAsync(Guid tenantId, CancellationToken)` → todos los tipos del tenant, archivados
  incluidos.
- `ProjectPricingContract.cs` (nuevo): `SaveProjectPricingRequest` con todos los campos nulos (un cuerpo incompleto es un 422 de campo, no un
  error de lectura) y sus partes (`ProjectRoleRateRequest`, `ProjectPhasePriceRequest`, `ProjectItemPriceRequest`, `ProjectSupportRequest`,
  `ProjectMilestoneRequest`), `billingAccount` con la forma de noviembre (`QuotationBillingAccountRequest`), `SaveProjectClientViewRequest(bool?
  ShowPhasePrices, bool? ShowHours)`.
- `ProjectPricingValidator` y `ProjectClientViewValidator` (FluentValidation, en `ProjectQuotationValidators.cs`, mensajes en español
  tuteando): modo y cobro no nulos; precios de 0 a `MaxPrice` con dos decimales; tarifas de 0 a `ProjectRole.MaxHourlyRate` repetido como
  `ProjectPricingLimits.MaxHourlyRate` y amarrado por paridad; un rol, fase o ítem repetido; hitos: hasta 30, nombre 1 a 120, `trigger` y
  `unit` válidos, `PhaseDelivery` con `PhaseId`, `Date` con `Date`, `Percent` de 0,01 a 100 con dos decimales, `Amount` mayor que 0; soporte
  con días de 0 a 3650; `PricesCurrency` no vacío; `ValidUntil` no nulo **no** se exige al guardar (lo exige «lista»).
- `ProjectPricingApplication.cs` (nuevo, `internal static`): los pasos que comparten guardar y vista previa, en orden:
  1. Etapa: `quotation.EnsureProjectPricingStage()` antes de leer nada caro (el agregado lo repite al aplicar).
  2. Cuenta: `QuotationBillingAccountResolver.ResolveAsync(…, quotation.Currency)`; moneda resultante `quotation.CurrencyFor(cuenta)`; si
     `PricesCurrency` no es esa moneda → `ValidationException` en `PricesCurrency` (CA-5), antes de tocar nada.
  3. Forma contra el alcance: las fases y los ítems del cuerpo son exactamente los del alcance (si no, `Phases` o `Items`); `PerPhase`
     con ítems sueltos en el alcance → `PricingMode`; `Global` con una fase `optional: true` → `Phases[i].Optional`; en una fase con
     precio, todos los ítems con valor que no suman el precio → `Phases[i].Price`, algunos con valor y otros sin → `Items[i].Value`;
     `rates` debe traer cada rol con horas del alcance → `Rates`; un rol que no es de la configuración → `Rates[i].RoleId`.
  4. Tipos: `IProjectServiceTypeDirectory.ListAsync` + `IQuotationProductPricingLookup.FindManyAsync` sobre las variantes. Un tipo que ya
     está en la foto guardada conserva su foto (como el servicio de noviembre: uno archivado después no bloquea el documento); uno nuevo
     tiene que existir en el tenant, no estar archivado y apoyarse en una variante activa de tipo `Service`, si no `422
     quotation.project.service_type_invalid` con `errors` en su campo (`Items[i].ServiceTypeId`, `DefaultServiceTypeId` o
     `Support.ServiceTypeId`).
  5. Tarifas: el nombre de cada rol se toma de `IProjectRoleDirectory`; la tarifa, del cuerpo.
  6. Hitos: `ProjectMilestoneAllocation.Validate` sobre el plan resultante → `ValidationException` en `Milestones…` (CA-5).
  7. Municipio: `MunicipalContexts.ResolveAsync` con `OperationCityChoice.Company`, como el alta de noviembre.
  8. `quotation.ApplyProjectPricing(...)`.
- `SaveProjectPricing.cs` (nuevo): `SaveProjectPricingCommand(TenantId, QuotationId, ExpectedVersion, Request)` →
  `ProjectQuotationDto`: `EnsureManagerAsync` → validador → `ProjectQuotationLoader` → versión (`RequestConcurrencyException`) →
  `ProjectPricingApplication` → auditoría `quotation.project.pricing_saved` → `SaveChangesAsync` → compositor.
- `PreviewProjectPricing.cs` (nuevo): `PreviewProjectPricingCommand(TenantId, QuotationId, Request)` → `ProjectPlanPricingDto`: lo mismo
  sobre `FindUntrackedAsync` (más la guarda de plan de `ProjectQuotationLoader`), sin auditoría, sin historial y sin guardar.
- `MarkProjectReady.cs` (nuevo): `MarkProjectReadyCommand(TenantId, QuotationId, ExpectedVersion)` → `ProjectQuotationDto`; historial
  `QuotationHistoryEventType.MarkedReady` (valor nuevo al final) con `QuotationChangeSummary.ProjectMarkedReady()` («La cotización quedó
  lista para enviar.») y auditoría `quotation.project.marked_ready`.
- `ProjectClientView.cs` (nuevo): `ProjectClientView.Build(Quotation quotation, string tenantName, string? customerName,
  ProjectMilestoneAmounts amounts)` → `ProjectClientViewDto` y sus partes. Trae número, nombre del proyecto, empresa (`tenantName`),
  cliente, vigencia, moneda, modalidad y forma de cobro, fases (nombre, marca opcional, precio sólo con `ShowPhasePrices` salvo las
  opcionales, que lo traen siempre, horas sólo con `ShowHours`), ítems (texto, detalle y horas sólo con `ShowHours`), ítems sueltos,
  supuestos, exclusiones, hitos (nombre, disparador, fase por nombre, fecha, base, IVA y total), soporte (días, precio, IVA) y totales
  (`base`, `tax`, `total`, `totalWithOptional`), más `settings { showPhasePrices, showHours }`. **Nunca** tarifas, sugeridos, roles,
  comentarios, `clientRequest`, estimador, tareas ni tipos de servicio.
- `GetProjectClientView.cs` y `SaveProjectClientView.cs` (nuevos): `GET` con `EnsureManagerAsync`; `PUT` con `If-Match`, validador,
  `SetProjectClientView`, auditoría `quotation.project.client_view_changed`; los dos devuelven `ProjectClientViewDto` con la versión.
- `ExportProjectQuotationPdf.cs` (nuevo): `ExportProjectQuotationPdfCommand(TenantId, QuotationId)` → `QuotationPdfExportDto` (existe):
  `EnsureManagerAsync` → carga → `EnsureProjectPdfAvailable` → `IQuotationPdfProvider.EnsureCurrentAsync` → `SaveChangesAsync` → URL firmada
  (`QuotationPdfFileName.For(QuotationPdfKind.Quotation, …)`).
- `QuotationPdfProvider`: con `quotation.HasProjectPlan`, arma `ProjectClientView.Build` (nombre del tenant por
  `ITenantDirectory.GetDisplayNameAsync`, el cliente ya viene en la respuesta) y lo pasa al mapper. La huella no cambia (D-9).
- `QuotationPdfDocument`: parámetro opcional al final `QuotationPdfProjectPlan? ProjectPlan = null` (fases, ítems con detalle, marca
  «Opcional», precios y horas según la vista, plan de pagos con rótulo del disparador ya escrito en español, soporte, supuestos y
  exclusiones). `QuotationPdfDocumentMapper.From` gana el parámetro opcional `ProjectClientViewDto? projectView = null`.
- `ProjectQuotationComposer`:
  - `PricingOf` usa `ProjectPricing.Rates` cuando existe (un rol con horas que no está en la foto, posible tras devolver a estimación,
    toma la tarifa de la configuración hasta el próximo guardado) y la configuración cuando no (sin precio guardado todavía).
  - Suma el sugerido por ítem (`Σ Round(horas × tarifa, 2)` de sus roles) y los campos nuevos de `pricing` (abajo), con los montos de
    `ProjectMilestoneAllocation` y `ProjectPlanLines`.
  - `missing[]` en `Pricing` y `Ready` trae los huecos de precio (`ProjectPricingGaps`); en `Estimating`, los del alcance como hoy.
  - `ProjectQuotationActions.For` suma al final `SavePricing` (gestor, `Draft`, `Pricing` o `Ready`), `MarkReady` (gestor, `Draft`,
    `Pricing`), `EditClientView` (gestor, `Draft`, `Pricing` o `Ready`) y `ExportPdf` (gestor y `EnsureProjectPdfAvailable` cumple).
- `ProjectQuotationDtos.cs` (todo aditivo, parámetros nuevos al final con valor por defecto, cada uno con su nota BFF):
  - `ProjectPlanPricingDto` suma `string? PricingMode`, `decimal? GlobalPrice`, `Guid? DefaultServiceTypeId`, `string? BillingMode`,
    `ProjectSupportPricingDto Support`, `IReadOnlyList<ProjectMilestonePricingDto> Milestones`, `QuotationBillingResponse? BillingAccount`
    (existe; la arma `QuotationResponseComposer.ToBillingResponse`, la misma de la cotización de noviembre), `DateOnly? ValidUntil`,
    `string PricesCurrency` (la moneda del documento, la que la pantalla manda de vuelta), `ProjectPricingTotalsDto Totals`.
  - `ProjectItemPricingDto` suma `decimal Hours` y `decimal Suggested`.
  - `ProjectMilestonePricingDto(Guid Id, string Name, string Trigger, Guid? PhaseId, DateOnly? Date, string Unit, decimal Amount, decimal
    Base, decimal TaxableBase, decimal ExemptBase, decimal TaxAmount)`.
  - `ProjectSupportPricingDto(int Days, decimal? Price, Guid? ServiceTypeId, ProjectMilestoneAmountDto? Milestone)`: el hito del
    soporte viaja aquí y no en `milestones[]` (desviación 2).
  - `ProjectPricingTotalsDto(decimal Base, decimal TaxableBase, decimal ExemptBase, decimal Tax, decimal Total, decimal TotalWithOptional,
    decimal Suggested)`, siempre presente y en cero sin precio. `Base` es antes de IVA sin opcionales y con soporte; `Total` es con IVA;
    `TotalWithOptional` es **antes de IVA** con las opcionales (como el prototipo: 77.500.000); `Suggested` incluye las opcionales (D-19).
- `ProjectClientViewDtos.cs` (nuevo): `ProjectClientViewDto` y partes, con nota BFF («lo que ve el cliente; nunca tarifas, sugerido,
  comentarios ni lo que pidió el cliente: el backend no los manda»).

**Quotations.Infrastructure**

- `QuotationsDbContext.ConfigureProjectPlan`: `ProjectPricing` en `project_plan_pricing` (`jsonb`, nula, sin default), con el mismo
  conversor y comparador por JSON que `project_plan` (`ProjectPlanJson`).
- Migración `AddProjectPlanPricing` (`dotnet ef migrations add AddProjectPlanPricing --project
  src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations`). **`Up` = un
  `AddColumn` nulo.** Sin `UPDATE`, `DELETE`, `DROP` ni conversión. `Down` = `DropColumn`.
- `Pdf/quotation.typ`: si `data.projectPlan != none`, la sección «Alcance» pinta el plan (fases con «Opcional», precio y horas según la
  vista, ítems con su detalle, ítems sueltos) y después «Plan de pagos» (tabla: hito, cuándo, base, IVA, total), «Soporte» (días y valor) y
  «Supuestos» / «Exclusiones»; si no, la de noviembre tal cual. Todo texto del tenant como cadena (`[#x]`), nunca `eval`.

**Quotations.Api**

- `ProjectQuotationEndpoints`, todas con `RequireAuthorization(QuotationsPermissions.ProjectManage)`:
  `PUT /{quotationId:guid}/pricing` (`If-Match`, 200 con el detalle y `ETag`), `POST /{quotationId:guid}/pricing/preview` (sin `If-Match`,
  200 con `ProjectPlanPricingDto`), `POST /{quotationId:guid}/ready` (`If-Match`, 200 con el detalle y `ETag`),
  `GET /{quotationId:guid}/client-view` (200 con `ETag`), `PUT /{quotationId:guid}/client-view` (`If-Match`, 200 con `ETag`) y
  `POST /{quotationId:guid}/pdf` (sin `If-Match`, 200 con `QuotationPdfExportDto`).

**Bootstrapper**

- `ProjectServiceTypeDirectory.cs` (nuevo) → `IProjectServiceTypeDirectory`, sobre `IServiceTypeRepository.ListAsync`.
- `Registration/QuotationsRegistration.cs`: los handlers, validadores y el adaptador nuevos, a mano.

### Decidida sin bloquear

El contrato no fija esto; se implementa así y se nombra en el comentario de cierre. Ninguna es de producto.

1. **D-1. El precio del líder va en una columna aparte, `project_plan_pricing`, no dentro de `project_plan`.** Durante el rollout un pod de
   la rebanada 3 todavía reescribe `project_plan` (cabecera, reasignación del estimador por el consumidor de Soporte, que corre en
   cualquier etapa): con campos nuevos adentro los perdería sin error al serializar. Una columna que su modelo no conoce no la toca. Es el
   mismo motivo por el que `project_plan` no fue dentro de `project_scope` (spec base §4). Los campos que ya viven en el alcance
   (`Price`, `ServiceTypeId`, `Value`) se quedan ahí: el pod viejo los conoce.
2. **D-2. Las tarifas se congelan en el primer `PUT /pricing`**, con las del cuerpo (la pantalla las precarga con `pricing.rates`). Antes
   de eso el detalle sigue mostrando la tarifa de la configuración (como la rebanada 2). El spec base las congelaba al crear; la rebanada 2
   no lo hizo, y congelarlas ahora sería un relleno de datos en las cotizaciones vivas (un `UPDATE` en el `Up`, prohibido).
3. **D-3. Fotos de tipos de servicio:** la tasa, la variante y el producto de cada tipo usado se guardan al guardar el precio. Un tipo ya
   fotografiado no se revalida al volver a guardar (uno archivado después no bloquea); uno nuevo sí. La vista previa usa la misma regla, así
   que da lo mismo que el guardado (CA-4).
4. **D-4. Redondeo fijo `PriceRounding(2, Nearest)`** en toda cotización con plan, sea cual sea la regla del tenant: la base que escribe
   el líder es la que factura (spec base §5). Lo dice una regla nueva en `quotations-pos-catalog.md`.
5. **D-5. Reparto:** en una fase con precio, ítems todos sin valor → `Distribute` en proporción al sugerido; todos con valor → deben
   sumar el precio; mezcla → `validation.failed` en el ítem sin valor. En `Global`, lo mismo con `globalPrice` sobre todos los ítems y las
   fases quedan sin precio propio.
6. **D-6. El cuerpo nombra exactamente las fases y los ítems del alcance.** El líder sí cambia `optional` de una fase (la mesa 4 lo
   dibuja); el texto, el detalle y las horas no se tocan desde aquí.
7. **D-7. Plan sin cuadrar:** el guardado y la vista previa lo rechazan siempre que haya hitos; un plan `Fixed` **sin** hitos se guarda
   (el líder pone precio antes de repartirlo) y lo frena «lista» con `MilestonesMissing`.
8. **D-8. `missing[]` en `Pricing`/`Ready` habla del precio** (`BillingAccountMissing`, `ValidUntilMissing`, `PriceMissing`,
   `ServiceTypeMissing`, `ItemValuesUnbalanced`, `MilestonesMissing`), con la misma forma `{ code, phaseId, count }`. Guardar con huecos
   estando en `Ready` la devuelve a `Pricing` (spec base §5).
9. **D-9. La huella del PDF no cambia.** `QuotationPdfSectionsBuilder.Fingerprint` sigue igual (CA de la tarjeta: «ni la huella de los
   PDF guardados»); el PDF de una cotización con plan se regenera por su `Version`, que sube con cada guardado de precio, de vista o de
   etapa. Lo amarra una prueba con el hash literal de un contenido conocido.
10. **D-10. Vista del cliente por defecto:** `showPhasePrices: true`, `showHours: false`. Las fases opcionales muestran su precio siempre:
    el cliente lo necesita para aceptarlas y `totalWithOptional` ya lo revela.
11. **D-11. Sin logo en `ProjectClientViewDto`** en esta rebanada: la consola ya lo dibuja en su marco y el PDF lo toma del tenant como
    siempre; lo suma la rebanada 6 con la página pública.
12. **D-12. Historial:** «lista para enviar» deja fila (`MarkedReady`, como `ScopeSubmitted`); guardar el precio y la vista del cliente no
    (se guardan mientras se trabaja, como el alcance, D-12 de la rebanada 2) y sí se auditan. `MarkedReady` es un valor nuevo de un enum
    guardado como texto: el mismo riesgo de rollout que `ScopeSubmitted` (un pod viejo que lea esa fila falla hasta que termine el
    despliegue), aceptado igual que en la rebanada 2.
13. **D-13. Vigencia:** `validUntil` anterior a hoy en la zona del tenant (`ITenantClock`) es `validation.failed` en `ValidUntil`; nula se
    guarda y la frena «lista».
14. **D-14. Hitos:** hasta 30 por plan; nombre de 1 a 120.
15. **D-15. Retenciones:** el documento las calcula como siempre sobre sus líneas; no cambian el plan de pagos (los hitos van antes de
    retenciones, spec base §5). La vista del cliente no las trae; el PDF las imprime en su bloque de totales de siempre.
16. **D-16. El informe de cotizaciones** (que ya cuenta las de plan, D-16 de la rebanada 2) empieza a ver su total cuando tienen líneas.

### Desviaciones del contrato

El contrato está «propuesto»; lo que difiere se lista aquí y en el comentario de cierre:

1. **Campos nuevos en `pricing`** que la tarjeta no nombra: `pricesCurrency` (la moneda del documento), `items[].hours` e
   `items[].suggested`, `validUntil` y `billingAccount` ya resuelta.
2. **El hito del soporte viaja en `pricing.support.milestone`**, no en `milestones[]`: no tiene id ni se edita, y mezclarlo obligaría a
   la pantalla a distinguirlo por otro campo.
3. **`totals.totalWithOptional` es antes de IVA** (77.500.000 del prototipo) mientras `totals.total` es con IVA (69.330.000).
4. **Más códigos y claves de `validation.failed`** que los que lista la tarjeta: `Phases`, `Phases[i].Price`, `Phases[i].Optional`,
   `Items`, `Items[i].Value`, `PricingMode`, `Rates`, `Rates[i].RoleId`, `ValidUntil` (D-5, D-6, D-13); y `404 quotation.quotation.not_found`
   en todas las rutas nuevas con un id sin plan (`ProjectQuotationLoader`).
5. **`missing[]` del detalle cambia de vocabulario en `Pricing` y `Ready`** (D-8): antes estaba vacío ahí.
6. **`allowedActions[]` suma** `SavePricing`, `MarkReady`, `EditClientView` y `ExportPdf`.
7. **`PUT /client-view` y `GET /client-view` devuelven la vista del cliente con `ETag`**, no el detalle.
8. **Prueba de arquitectura modificada** (aviso «Requiere autorización del owner (registrado, no frena)» de `.\scripts\test-feature.ps1`):
   `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` gana las claves de `ProjectPricingValidator` y
   `ProjectClientViewValidator`. Ninguna referencia nueva entre módulos: Bootstrapper ya referencia Projects y Quotations.

### Decisiones abiertas

Ninguna de producto.

### Alternativas descartadas

- **Camino corto: guardar el precio dentro de `project_plan`.** Un pod de la rebanada 3 lo borraría al reescribir el plan durante el
  rollout (D-1).
- **Camino corto: seguir leyendo la tarifa vigente en el detalle.** Rompe CA-4.
- **Camino corto: una sola línea con el total, como noviembre.** El IVA sale por tipo de servicio; una línea con una tasa daría otro IVA.
- **Camino corto: dejar la regla de redondeo del tenant.** En COP redondea a pesos el precio con IVA y la base deja de ser la escrita.
- **Camino corto: calcular el IVA de cada hito con la mezcla del documento entero.** Con fase 1 por monto daría 1.855.294 y la suma no
  cerraría con el IVA del documento (CA-3).
- **Camino corto: que la pantalla arme la vista del cliente y oculte tarifas y sugeridos.** CA-6 exige que el backend no los mande.
- **Camino corto: reutilizar `POST /quotations/{id}/pdf` de noviembre.** Pide `quotations.quotation.read`, que no protege precios de
  proyecto, y la guarda de plan lo prohíbe a propósito.
- **Camino corto: aceptar en silencio precios en otra moneda**, como noviembre. La tarjeta pide `validation.failed` en `PricesCurrency`.
- **Leer `projects.service_types` con SQL crudo desde Quotations.** El puerto con adaptador en Bootstrapper es el patrón
  (`IProjectRoleDirectory`).
- **Copiar el armado de cuenta y retenciones de `QuotationEditsApplication`.** Se reutilizan `QuotationBillingAccountResolver` y
  `MunicipalContexts`.
- **Una página de PDF aparte (`project.typ`).** Duplicaría encabezado, partes, totales, retenciones y secciones configurables; se adapta
  «Alcance» de `quotation.typ`, como pide el spec base.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `ProjectPricing` y sus records con igualdad por valor | `ProjectPlanScope` / `ProjectPlanPhase` en `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPlan.cs` |
| `ProjectPricingGapCode` y `ProjectPricingIncompleteException` | `ProjectPlanGapCode` y `ProjectPlanScopeIncompleteException` en `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPlan.cs` |
| `ApplyProjectPricing`, `MarkProjectReady`, `SetProjectClientView` | `SubmitProjectScope` y `ReplaceProjectScope` en `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` |
| Rama del plan en `ApplyBillingAccount` | la rama `ProjectScope` del mismo método en `Quotation.cs` |
| Líneas por variante con precio con IVA | `ReplaceProjectScope` / `AddItemCore` en `Quotation.cs`; fórmula en `src/BuildingBlocks/BuildingBlocks.Domain/Pricing/VatIncludedLine.cs` |
| Columna `project_plan_pricing` | `ConfigureProjectPlan` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs` |
| Migración aditiva | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/20261215113336_AddProjectEstimationTask.cs` |
| `ProjectPricingApplication` (pasos compartidos) | `src/Modules/Quotations/Modules.Quotations.Application/QuotationEditsApplication.cs` y `ProjectScopeApplication.cs` |
| `SaveProjectPricing`, `MarkProjectReady`, `SaveProjectClientView` | `src/Modules/Quotations/Modules.Quotations.Application/SubmitProjectScope.cs` y `SaveProjectScope.cs` |
| `PreviewProjectPricing` | `src/Modules/Quotations/Modules.Quotations.Application/PreviewQuotation.cs` (`FindUntrackedAsync`) |
| Validadores | `ProjectPlanScopeValidator` en `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationValidators.cs` |
| `IProjectServiceTypeDirectory` / `ProjectServiceTypeDirectory` | `src/Modules/Quotations/Modules.Quotations.Application/IProjectRoleDirectory.cs` y `src/Bootstrapper/ProjectRoleDirectory.cs` |
| Tipo nuevo resuelto contra el catálogo | `ResolveServiceAsync` en `src/Modules/Quotations/Modules.Quotations.Application/ProjectScopeApplication.cs` |
| `ProjectClientView` y DTO con notas BFF | `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs` y `ProjectQuotationDtos.cs` |
| `ExportProjectQuotationPdfHandler` | `src/Modules/Quotations/Modules.Quotations.Application/ExportQuotationPdf.cs` |
| Plan en el PDF | `QuotationPdfScope` en `QuotationPdfDocument.cs`, `ScopeFor` en `QuotationPdfDocumentMapper.cs`, sección «alcance» de `src/Modules/Quotations/Modules.Quotations.Infrastructure/Pdf/quotation.typ` |
| Endpoints con `If-Match` y `ETag` | `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs` (`submit-scope`) |
| Unitarias del dominio | `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs` y `ProjectPlanScopeTests.cs` |
| Unitarias de handlers con dobles de puertos | `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationHandlerTests.cs` y `QuotationsTestDoubles.cs` |
| Plantilla | `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationTemplateTests.cs` |
| Huella | `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationPdfSectionsTests.cs` |
| Integración de la cotización con plan y evidencia | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationScopeApiTests.cs`, `QuotationsApiHarness.cs` (`SaveProjectRolesAsync`, `SeedProjectPlanAsync`), `tests/Shared/ApiEvidence.cs` |
| Cuenta en USD y empresa sin IVA | `CreateAccountAsync` de `ProjectQuotationsApiTests.cs` y `CreateCompanyAsync` de `CompanyVatApiTests.cs` |
| PDF capturado por el doble de `qcode-pdf` | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationPdfExportApiTests.cs` y `tests/Shared/QCodePdfStub.cs` |
| Migración con filas viejas | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationsMigrationTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras:
  - **El `Up` de una migración nunca borra datos:** `AddProjectPlanPricing` sólo agrega una columna nula; se revisa y se informa al owner
    antes del merge. D-2 descarta congelar tarifas con un relleno por esto.
  - **TDD obligatorio** con RED y GREEN literales; **no inventar** (lo no fijado va en «Decidida sin bloquear» y las diferencias en
    «Desviaciones»); **la autoridad es el código**; commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones del backend:
  - **BFF:** `totals`, `support` y `milestones` siempre presentes (en cero o vacíos); hitos con base e IVA calculados por el backend; enums
    por nombre (`PerPhase`, `Fixed`, `PhaseDelivery`, `Percent`); `missing[]` y `allowedActions[]` los calcula el backend; el motivo en
    cada DTO (en especial `totalWithOptional` antes de IVA y el hito del soporte aparte).
  - **Aislamiento de tenant, doble capa, 403 nunca 404:** política `projects.manage` en cada ruta y `ProjectQuotationAccess.EnsureManagerAsync`
    en cada handler; otro tenant es 403; los puertos reciben `tenantId`.
  - **Un permiso nuevo necesita dos mitades:** no hay permiso nuevo (`projects.manage` ya tiene política).
  - **Texto libre con validador aunque el dominio valide:** `ProjectPricingValidator` (nombres de hitos) y `ProjectClientViewValidator`;
    ningún status a mano en un handler; los 422 de dominio salen por `ApiExceptionHandler`.
  - **Traducir errores de base en Infrastructure:** no aplica, no hay índices nuevos.
  - **Auditoría y outbox en la misma transacción:** cada guardado audita en su `SaveChanges`; las pruebas afirman la auditoría y el
    historial, no sólo el status.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (las tildes de `quotation.typ` y de los mensajes);
  `dotnet build … | tail` esconde el exit code; rutas absolutas del worktree y `git status --short` también en el checkout principal.
- `.claude/rules/quotations-pos-catalog.md`:
  - **Un handler nuevo de `/quotations/{id}` llama `ProjectPlanGuard.EnsureNone`:** no aplica a las rutas nuevas (son de `/projects`), y
    `POST /quotations/{id}/pdf` de noviembre sigue respondiendo `plan_required` (lo amarra `ProjectPlanNovemberRoutesApiTests`).
  - **La regla de redondeo vive en dos columnas y sólo baja en `QuotationPricingRecalculation`:** una cotización con plan no pasa por ahí;
    fija `PriceRounding(2, Nearest)` en `ApplyProjectPricing` (D-4) y se documenta como excepción en la misma regla.
  - **`quotation.typ` nunca hace `eval` de datos del tenant:** los textos del plan van como cadena; `TheTemplateNeverEvaluatesData` y
    `EveryFieldTheTemplateReadsExistsInThePayload` siguen verdes.
  - **Cambiar `quotation.typ` no regenera ningún PDF ya emitido** y **un dato nuevo del PDF desde la configuración entra en la huella:**
    el plan es dato de la cotización (lo cubre su `Version`), no de la configuración; la huella no cambia (D-9).
  - **`qcode-pdf`** compila la plantilla en cada `POST`: la prueba de plantilla corre con `TYPST_BIN` y se mira el PNG.
  - **`CountProjectPlansByRoleAsync` lee `project_plan` por nombres camelCase:** D-1 no toca `project_plan`, así que la ruta no cambia.
- `.claude/rules/build-y-despliegue.md`: **expand/contract** (columna nula, sin corte; un pod viejo no la lee ni la escribe, D-1);
  migración con el factory de diseño del módulo; ningún hosted service nuevo (`MultiReplicaInventory` no cambia); lock files si cambian
  referencias.
- `.claude/rules/sql-entre-modulos.md`: no aplica entrada nueva: el adaptador lee Projects por su repositorio (`IServiceTypeRepository`),
  no por SQL.
- `.claude/rules/companies.md`: la empresa facturadora entra por la cuenta de cobro como en noviembre (`QuotationBillingAccountResolver`);
  no hay escritor nuevo de referencias a `Company`.
- `.claude/rules/tenancy-y-servicios.md`: con el módulo `projects` apagado todas las rutas nuevas dan `403 tenancy.module_not_enabled`
  (`EnsureManagerAsync`); la columna nueva vive en una tabla ya purgada (`TenantDeletionCoverageTests` sigue verde).
- `.claude/rules/pruebas-y-entorno-local.md`: lógica nueva en `*.UnitTests`; el stub concede los permisos de `X-Permissions`; integración
  filtrada por nombre mientras se itera (Kiri en Windows, Docker Desktop en el Mac); un host compartido por clase sólo si la prueba no
  toca nada global (cambiar la tarifa del tenant sí: CA-4 usa su propio tenant).

## 5. Archivos

Producción, Quotations.Domain:

- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPricing.cs` (nuevo): records, enums y topes del precio del líder.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPricingMath.cs` (nuevo): reparto del precio en proporción al sugerido.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPlanLines.cs` (nuevo): una línea por variante desde el plan.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectMilestoneAllocation.cs` (nuevo): base e IVA de cada hito y validación del plan
  de pagos.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPricingGap.cs` (nuevo): huecos para «lista» y su excepción.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectErrors.cs`: `PricingIncomplete` y `ServiceTypeInvalid`.
- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`: `ProjectPricing`, `ApplyProjectPricing`, `MarkProjectReady`,
  `SetProjectClientView`, `ProjectPricingGaps`, `EnsureProjectPdfAvailable`, rama del plan en `ApplyBillingAccount`, guarda en
  `UsePriceRounding`.
- `src/Modules/Quotations/Modules.Quotations.Domain/QuotationHistoryEventType.cs`: `MarkedReady` al final.

Producción, Quotations.Application:

- `src/Modules/Quotations/Modules.Quotations.Application/IProjectServiceTypeDirectory.cs` (nuevo): puerto a los tipos de servicio.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectPricingContract.cs` (nuevo): cuerpos de precio y de vista.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationValidators.cs`: `ProjectPricingValidator`, `ProjectClientViewValidator`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectPricingApplication.cs` (nuevo): pasos compartidos de guardar y vista previa.
- `src/Modules/Quotations/Modules.Quotations.Application/SaveProjectPricing.cs` (nuevo): `PUT /pricing`.
- `src/Modules/Quotations/Modules.Quotations.Application/PreviewProjectPricing.cs` (nuevo): `POST /pricing/preview`.
- `src/Modules/Quotations/Modules.Quotations.Application/MarkProjectReady.cs` (nuevo): `POST /ready`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectClientView.cs` (nuevo): armado de la vista del cliente.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectClientViewDtos.cs` (nuevo): DTO de la vista con notas BFF.
- `src/Modules/Quotations/Modules.Quotations.Application/GetProjectClientView.cs` y `SaveProjectClientView.cs` (nuevos): `GET`/`PUT /client-view`.
- `src/Modules/Quotations/Modules.Quotations.Application/ExportProjectQuotationPdf.cs` (nuevo): `POST /pdf`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs`: tarifas congeladas, sugerido por ítem, `pricing`
  completo, `missing[]` por etapa.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationDtos.cs`: campos nuevos de `pricing` y sus DTO.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationActions.cs`: cuatro acciones al final.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationChangeSummary.cs`: `ProjectMarkedReady()`.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfDocument.cs`: `QuotationPdfProjectPlan` y sus partes.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfDocumentMapper.cs`: plan desde la vista del cliente.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfProvider.cs`: arma la vista del cliente para una cotización con plan.

Producción, Infrastructure, Api, Bootstrapper y documentación:

- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs`: columna `project_plan_pricing`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/<ts>_AddProjectPlanPricing.cs` (+ `.Designer.cs` y
  `QuotationsDbContextModelSnapshot.cs`): migración aditiva.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Pdf/quotation.typ`: plan, plan de pagos, soporte, supuestos y exclusiones.
- `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs`: las seis rutas.
- `src/Bootstrapper/ProjectServiceTypeDirectory.cs` (nuevo): adaptador del puerto sobre Projects.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: handlers, validadores y adaptador.
- `packages.lock.json` de los proyectos cuyas referencias cambien (si alguno cambia).
- `README.md`: «Cotización de proyecto (precio y plan de pagos)» junto a la de tareas (rutas, permisos, reglas de cálculo, redondeo fijo,
  columna aditiva).
- `.claude/rules/quotations-pos-catalog.md`: regla nueva: «una cotización con plan fija `PriceRounding(2, Nearest)` y rehace sus líneas
  desde el plan (`ProjectPlanLines`) en `ApplyProjectPricing` y `MarkProjectReady`; su precio vive en `project_plan_pricing`, aparte de
  `project_plan`, para que un pod viejo no lo pise», con las pruebas que la amarran.

Pruebas:

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPricingMathTests.cs` (nuevo): reparto.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanLinesTests.cs` (nuevo): líneas y base exacta (CA-1).
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectMilestoneAllocationTests.cs` (nuevo): CA-2, CA-3, propiedad de suma,
  validación.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs`: `ApplyProjectPricing`, `MarkProjectReady`,
  `SetProjectClientView`, huecos, PDF disponible.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationValidatorsTests.cs`: los dos validadores nuevos.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationHandlerTests.cs` (+ doble de `IProjectServiceTypeDirectory` en
  `QuotationsTestDoubles.cs`): moneda, tipo inválido, foto de tipos.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationActionsTests.cs`: las cuatro acciones nuevas.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectClientViewTests.cs` (nuevo): CA-6.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationPdfSectionsTests.cs`: huella literal.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationPdfDocumentMapperTests.cs` y `QuotationTemplateTests.cs`: plan en el PDF.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectPricingApiTests.cs` (nuevo): rutas de precio y «lista».
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectClientViewApiTests.cs` (nuevo): vista del cliente y PDF.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationsMigrationTests.cs`: la migración nueva.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs`: `SaveProjectServiceTypeAsync`, un servicio
  gravado al 19 % y otro exento, el plan del prototipo pasado a precio.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectPricingLimitsParityTests.cs` (nuevo): `MaxHourlyRate` igual a `ProjectRole.MaxHourlyRate`.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (modificada, desviación 8).

## 6. Pasos

Tres bloques, un implementador cada uno, en orden (el 2 usa el dominio del 1; el 3, las rutas del 2); cada tarea es un commit. RED de
compilación con la salida del build; integración filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`). Los montos esperados se
escriben a mano en cada prueba (son los del prototipo y los de la tarjeta), nunca se calculan con el código que se prueba.

**El caso del prototipo** (lo arma el harness y lo usan las pruebas de CA-1 a CA-4): roles «Desarrollo» 120.000 y «Diseño» 110.000
(`SaveProjectRolesAsync`); tipos «Desarrollo» (variante de servicio exenta, 0 %, por defecto) e «Implantación» (variante de servicio al
19 %); fases «Descubrimiento» 12.000.000 (ítem gravado 4.000.000 + ítem exento 8.000.000), «Construcción» 31.000.000 (un ítem, sin valor:
lo reparte el backend), «Pruebas» 16.000.000 (un ítem, sin valor), «Salida a producción» 9.000.000 (ítem gravado 3.000.000 + ítem exento
6.000.000) y «App móvil» **opcional** 9.500.000 (exenta). Empresa facturadora colombiana con IVA, COP, vigencia a 30 días.

La evidencia la escribe cada prueba nombrada con `ApiEvidence.WriteAsync("<archivo>.json", request, body, response)` en
`TestResults/evidencia/` de la raíz del worktree, al contrato `{ prueba, peticion: { metodo, ruta, cabeceras, cuerpo }, respuesta: {
status, cabeceras, cuerpo } }`, **sólo con datos de seed** del harness y textos inventados (cliente de `CreateActiveCustomerAsync`;
proyecto «Portal de pacientes»; las fases y los tipos de arriba). En una `[Theory]` la evidencia se escribe sólo en el caso nombrado.

### Bloque 1: dominio del precio (reparto, líneas, plan de pagos, etapa) — CA-1, CA-2, CA-3, CA-5 (dominio)

**Tarea 1.1: reparto y líneas.** Primero:

- `ProjectPricingMathTests.DistributesByTheSuggestionAndLeavesTheResidueInTheLast`: `Distribute(1000, [1, 2])` → `[333.33, 666.67]`;
  `Distribute(31_000_000, [1_920_000])` → `[31_000_000]`.
- `ProjectPricingMathTests.AZeroSuggestionSplitsInEqualParts`: `Distribute(100, [0, 0, 0])` → `[33.33, 33.33, 33.34]`.
- `ProjectPlanLinesTests.TheCanvasPlanAddsUp` (**CA-1**): el plan del prototipo → dos líneas: exenta base 61.000.000 e «Implantación»
  base 7.000.000; precio con IVA 8.330.000; IVA 1.330.000; suma de bases 68.000.000; con la opcional aceptada, 77.500.000.
- `ProjectPlanLinesTests.TheLineBaseIsExactlyTheWrittenValue` (`[Theory]` COP, USD, EUR × tasas 0, 5, 19, 21 × valores 0,01, 1,
  333.333,33 y 68.000.000): la línea armada con `PriceRounding(2, Nearest)` da `Subtotal == valor`.
- `ProjectPlanLinesTests.TwoServiceTypesOfTheSameVariantShareALine`, `…SupportWithPriceAddsToItsLine`, `…AnItemWithoutTypeTakesTheDefault`.

Cambio: `ProjectPricing.cs` (records, enums, topes), `ProjectPricingMath.cs`, `ProjectPlanLines.cs`.

**Tarea 1.2: plan de pagos.** Primero, en `ProjectMilestoneAllocationTests`:

- `FortyThirtyThirty` (**CA-2**): tres hitos `Percent` 40, 30 y 30 sobre el prototipo → bases 27.200.000, 20.400.000 y 20.400.000; IVA
  532.000, 399.000 y 399.000; gravado 2.800.000, 2.100.000 y 2.100.000.
- `AFixedPhaseAndTheRestByPercentNeverExceedTheDocumentVat` (**CA-3**): `PhaseDelivery` fase 1 `Amount` 12.000.000 y `Closing` `Percent`
  82,35 → bases 12.000.000 y 56.000.000; IVA 760.000 y 570.000 (y no 1.855.294).
- `ThePartsAlwaysAddUpToTheDocument`: 500 planes generados con semilla fija (tasas 0, 5, 19; montos y porcentajes al azar que cuadran) →
  `Σ base == base del documento`, `Σ IVA + IVA del soporte == IVA de las líneas`, ningún monto negativo.
- `PercentsThatDoNotAddUpMarkMilestones` (**CA-5**): 40/30/29 → `Validate` trae `Milestones`; 40/30/29,995 → cuadra y el último absorbe.
- `AMilestoneOfAMissingOrOptionalPhaseMarksIt` → `Milestones[i].PhaseId`.
- `ExecutedOnlyAdmitsAnAdvance`: `Executed` con un `Approval` → válido; con dos, o con un `Closing` → `Milestones`.
- `SupportWithPriceGetsItsOwnClosingAmount`: soporte 2.000.000 con «Implantación» → `Support` base 2.000.000, IVA 380.000; los demás
  hitos no cambian.
- `AnAcceptedOptionalPhaseAddsItsOwnMilestoneAndMovesNoOther`.
- `WithoutItemizedVatEverythingIsExempt`: `itemizesVat: false` → IVA 0 en todos.

Cambio: `ProjectMilestoneAllocation.cs`.

**Tarea 1.3: el agregado.** Primero, en `ProjectPlanQuotationTests`:

- `ApplyingThePricingBuildsOneLinePerVariantBeforeTaxes` (**CA-1**): cotización en `Pricing` con el plan del prototipo →
  `Subtotal` 68.000.000, `TaxAmount` 1.330.000, `Total` 69.330.000, dos líneas, `PriceRounding == (2, Nearest)`, `Version` +1, valores
  repartidos en «Construcción» y «Pruebas».
- `ATenantRoundingRuleDoesNotMoveTheBase`: después, `UsePriceRounding(new(0, Up))` → la regla sigue `(2, Nearest)` y el `Subtotal` igual.
- `ChangingTheCurrencyRebuildsTheLinesFromThePlan`: cuenta en USD → `Currency` USD, tasa efectiva 0, líneas desde el plan, flete en cero.
- `WithoutVatTheLineIsTheValue`: empresa que no cobra IVA → IVA 0 y línea igual a su base.
- `PricingOutsidePricingOrReadyIsStageInvalid`: en `Estimating` y anulada → `quotation.project.stage_invalid`.
- `ReadyNamesWhatIsMissing`: sin cuenta, sin vigencia, sin precio en una fase y `Fixed` sin hitos → `ProjectPricingIncompleteException`
  con `BillingAccountMissing`, `ValidUntilMissing`, `PriceMissing` (con su fase) y `MilestonesMissing`; completo → `Ready`, `Version` +1.
- `SavingWithGapsInReadyGoesBackToPricing`.
- `TheClientViewIsSetOnlyInPricingOrReady` y `ThePdfIsAvailableInReadySentOrApproved` (`[Theory]` por estado y etapa).
- `AGlobalPlanAdmitsNoOptionalPhase` y `APerPhasePlanAdmitsNoLooseItem` (red del dominio, `ArgumentException`).

Cambio: `ProjectPricingGap.cs`, `ProjectErrors`, `Quotation` (métodos de arriba), `QuotationHistoryEventType.MarkedReady`.

Al cerrar el bloque: unitarias de Quotations y `ArchitectureTests`.

### Bloque 2: rutas de precio, vista previa y «lista» — CA-1, CA-2, CA-3, CA-4, CA-5 (API)

**Tarea 2.1: persistencia y migración.** Primero, en `ProjectQuotationsMigrationTests`:

- `ThePricingMigrationOnlyAddsANullableColumn`: una cotización con plan de la rebanada 3 sembrada en la migración anterior → tras
  `AddProjectPlanPricing` se lee igual con `project_plan_pricing` `NULL` y su `project_plan` intacto byte a byte.
- `APricedPlanRoundTrips`: guardar con `ApplyProjectPricing` y releer → `ProjectPricing` igual (tarifas, fotos, hitos, vista) y
  `project_plan` sin campos de precio nuevos.

Cambio: `QuotationsDbContext`, migración `AddProjectPlanPricing`.

**Tarea 2.2: el puerto de tipos, los validadores y los pasos compartidos.** Primero:

- `ProjectQuotationValidatorsTests.APricingOutOfShapeIsAValidationErrorOnItsField` (`[Theory]`): modo nulo → `PricingMode`; precio
  negativo o con tres decimales → `Phases[0].Price`; 31 hitos → `Milestones`; nombre de hito vacío o de 121 → `Milestones[0].Name`;
  `PhaseDelivery` sin fase → `Milestones[0].PhaseId`; `Date` sin fecha → `Milestones[0].Date`; `Percent` 0 o 100,001 →
  `Milestones[0].Amount`; tarifa negativa → `Rates[0].HourlyRate`; sin `PricesCurrency` → `PricesCurrency`.
- `ProjectQuotationValidatorsTests.AClientViewNeedsBothFlags`.
- `ProjectQuotationHandlerTests.PricesInAnotherCurrencyArePricesCurrency` (**CA-5**): cuenta en USD y `pricesCurrency: "COP"` →
  `ValidationException` en `PricesCurrency`; la cotización no cambió.
- `ProjectQuotationHandlerTests.AnArchivedOrForeignServiceTypeIsInvalid`: tipo archivado, de otro tenant, sobre variante inactiva o que no
  es servicio → `quotation.project.service_type_invalid` con `errors["Items[0].ServiceTypeId"]`.
- `ProjectQuotationHandlerTests.AServiceTypeAlreadyPhotographedIsNotRevalidated`.
- `ProjectPricingLimitsParityTests.MaxHourlyRateMatchesTheRole`.

Cambio: `IProjectServiceTypeDirectory`, `ProjectServiceTypeDirectory` (Bootstrapper), `ProjectPricingContract`, validadores,
`ProjectPricingApplication`, registro, `ValidationErrorKeys.snapshot.txt`.

**Tarea 2.3: `PUT /pricing` y `POST /pricing/preview` (CA-1 a CA-5).** Primero, en `ProjectPricingApiTests` (gestor con
`projects.manage`, cotización del prototipo en `Pricing`):

- `SavingTheCanvasPlanReturnsItsTotals` (**CA-1**): `PUT …/pricing` con el plan del prototipo y 40/30/30 → 200; `pricing.totals { base:
  68000000, taxableBase: 7000000, exemptBase: 61000000, tax: 1330000, total: 69330000, totalWithOptional: 77500000 }`; las fases traen
  precio y sugerido, los ítems de «Construcción» y «Pruebas» su valor repartido; el documento (`GET` del detalle) tiene `version` +1;
  auditoría `quotation.project.pricing_saved`. Evidencia: `projects_quotation_pricing_saved.json`.
- `FortyThirtyThirtyCarriesTheVatOfEachMilestone` (**CA-2**): el mismo guardado → `pricing.milestones[*]` con `base` 27200000, 20400000,
  20400000 y `taxAmount` 532000, 399000, 399000.
- `APhaseAmountAndTheRestByPercent` (**CA-3**): hitos fase 1 por 12.000.000 y `Closing` 82,35 % → `taxAmount` 760000 y 570000; bases
  12000000 y 56000000. Evidencia: `projects_quotation_pricing_phase_amount_and_percent.json`.
- `ThePreviewEqualsTheSave` (**CA-4**): `POST …/pricing/preview` con el mismo cuerpo → 200 y su cuerpo es igual, campo a campo, al
  `pricing` del `PUT` que le sigue; la vista previa no cambia la `version` ni deja auditoría. Evidencia: `projects_quotation_pricing_preview.json`.
- `ARoleRateChangedInSettingsDoesNotMoveTheQuotation` (**CA-4**): guardado el precio, `PUT /projects/roles` con «Desarrollo» a 150.000 →
  el detalle trae `pricing.rates` Desarrollo 120000 y los mismos sugeridos; una cotización sin precio guardado sí muestra 150000.
  Evidencia: `projects_quotation_pricing_rates_frozen.json`.
- `AnUnbalancedPlanMarksMilestones` (**CA-5**): 40/30/29 → 422 `validation.failed`, `errors["Milestones"]`; la `version` no cambió.
  Evidencia: `projects_quotation_pricing_milestones_unbalanced.json`.
- `PricesInAnotherCurrencyMarkPricesCurrency` (**CA-5**): cuenta en USD (`CreateAccountAsync`) con `pricesCurrency: "COP"` → 422
  `validation.failed`, `errors["PricesCurrency"]`; nada guardado (`currency` sigue COP). Evidencia:
  `projects_quotation_pricing_prices_currency.json`.
- `AnUnavailableServiceTypeIs422`: tipo archivado → 422 `quotation.project.service_type_invalid`. Evidencia:
  `projects_quotation_pricing_service_type_invalid.json`.
- `PricingInEstimationIs422`: en `Estimating` → 422 `quotation.project.stage_invalid`. Evidencia:
  `projects_quotation_pricing_in_estimation.json`.
- `TheEstimatorCannotPrice`: el estimador con sólo `projects.read` → 403 en `PUT`, `preview`, `ready`, `client-view` y `pdf`; otro tenant
  → 403; sin `If-Match` → 428; versión vieja → 412. Evidencia (el 403 del `PUT`): `projects_quotation_pricing_estimator_forbidden.json`.
- `ACompanyWithoutVatChargesNoVat`: empresa sin IVA → `tax` 0 y `total` 68000000.
- `WithOnlyReadThePricingStaysNull` (CA-2 de la rebanada 2 sigue en pie): con precio guardado, el lector recibe `pricing: null` y ningún
  nombre de propiedad con `rate`, `price`, `suggested`, `total`, `value`, `milestone` ni `tax`.

Cambio: `SaveProjectPricing`, `PreviewProjectPricing`, `ProjectQuotationComposer` (tarifas congeladas, sugerido por ítem, `pricing`
completo), DTO, endpoints, harness (`SaveProjectServiceTypeAsync`, servicios gravado y exento, plan del prototipo).

**Tarea 2.4: «lista para enviar».** Primero, en `ProjectPricingApiTests`:

- `ReadyNamesWhatIsMissing`: en `Pricing` sin cuenta, sin vigencia y sin hitos → 422 `quotation.project.pricing_incomplete` con `missing`
  `[BillingAccountMissing, ValidUntilMissing, MilestonesMissing]`; el detalle trae el mismo `missing[]`. Evidencia:
  `projects_quotation_ready_incomplete.json`.
- `ACompletePlanGoesReady`: con el precio del prototipo → 200 `stage: "Ready"`, `version` +1, `allowedActions` con `ExportPdf` y sin
  `MarkReady`; historial con `MarkedReady`; auditoría `quotation.project.marked_ready`. Evidencia: `projects_quotation_ready.json`.
- `ReturningFromReadyKeepsThePricing`: `return-to-estimation` y `submit-scope` → el precio guardado sigue (`pricing.totals.base`
  68000000).

Cambio: `MarkProjectReady`, `ProjectQuotationActions`, `QuotationChangeSummary.ProjectMarkedReady`, `missing[]` por etapa en el compositor.

Al cerrar el bloque: unitarias de Quotations y Bootstrapper, `ArchitectureTests`, `ProjectPricingApiTests`, `ProjectQuotationPlanApiTests`,
`ProjectQuotationScopeApiTests`, `ProjectPlanNovemberRoutesApiTests`, `ProjectRoleQuotationCountApiTests` y `ProjectQuotationsMigrationTests`;
revisión del `Up` de `AddProjectPlanPricing`.

### Bloque 3: vista del cliente, PDF y documentación — CA-6

**Tarea 3.1: la vista del cliente.** Primero:

- `ProjectClientViewTests.NeverCarriesRatesSuggestionsCommentsNorTheRequest` (**CA-6**): la vista serializada del prototipo no tiene, a
  ninguna profundidad, propiedades con `rate`, `suggest`, `comment`, `clientRequest`, `estimat`, `role` ni `serviceType`, y ningún valor
  de texto igual a lo que pidió el cliente sembrado.
- `ProjectClientViewTests.HidesPhasePricesAndHoursWhenAsked`: `showPhasePrices: false` → `price` nulo en las fases no opcionales y presente
  en la opcional; `showHours: false` → `hours` nulo en fases e ítems; con `true`, presentes.
- `ProjectClientViewTests.CarriesTheMilestonesAndTotals`: hitos 40/30/30 con base, IVA y total; totales 68000000, 1330000, 69330000 y
  77500000.
- `ProjectClientViewApiTests.TheLeadReadsAndChangesTheClientView` (**CA-6**): `GET …/client-view` → 200 con `ETag`, sin tarifas ni
  sugeridos ni lo que pidió el cliente (afirmado sobre el JSON crudo); `PUT …/client-view` `{ showPhasePrices: false, showHours: true }`
  con `If-Match` → 200, `version` +1, auditoría `quotation.project.client_view_changed`; un lector → 403. Evidencias:
  `projects_quotation_client_view.json` y `projects_quotation_client_view_updated.json`.

Cambio: `ProjectClientView`, `ProjectClientViewDtos`, `GetProjectClientView`, `SaveProjectClientView`, validador, endpoints.

**Tarea 3.2: el PDF.** Primero:

- `QuotationPdfSectionsTests.TheFingerprintOfAQuotationWithoutAPlanDoesNotChange`: un `PdfContent` conocido → el hash literal de hoy
  (copiado de una corrida en `develop` antes del cambio y escrito en la prueba).
- `QuotationPdfDocumentMapperTests.APlanMapsPhasesMilestonesSupportAndNotes`: la vista del prototipo → `ProjectPlan` con cinco fases (la
  última «Opcional»), tres hitos con su rótulo («Al aprobar», «Al entregar Descubrimiento», «Al cierre» o la fecha), soporte, supuestos y
  exclusiones; sin plan → `ProjectPlan` nulo y el documento igual al de hoy.
- `QuotationTemplateTests.TheTemplateCompilesWithAProjectPlan` y `EveryFieldTheTemplateReadsExistsInThePayload` (existente) con el plan;
  `TheTemplateNeverEvaluatesData` sigue verde con texto Typst en nombres de fase e ítems. Se renderiza a PNG y se mira.
- `ProjectClientViewApiTests.APlanPrintsPhasesMilestonesSupportAndAssumptions` (**CA-6**): en `Ready`, `POST …/pdf` → 200 con `url`;
  el cuerpo capturado por `QCodePdfStubHandler` trae `projectPlan` con fases, hitos y soporte, y ninguna propiedad ni valor de tarifas,
  sugeridos, comentarios ni lo que pidió el cliente. Evidencia: `projects_quotation_pdf_exported.json`.
- `ProjectClientViewApiTests.ThePdfNeedsReadyAndManage`: en `Pricing` → 422 `quotation.project.stage_invalid`; con sólo `projects.read` →
  403. Evidencia (el 403): `projects_quotation_pdf_reader_forbidden.json`.
- `ProjectPlanNovemberRoutesApiTests` (existente) sigue verde: `POST /quotations/{id}/pdf` de noviembre responde `plan_required`.

Cambio: `QuotationPdfDocument`, `QuotationPdfDocumentMapper`, `QuotationPdfProvider`, `quotation.typ`, `ExportProjectQuotationPdf`,
endpoint.

**Tarea 3.3: documentación.** Sin prueba nueva (documentación): `README.md` gana «Cotización de proyecto (precio y plan de pagos)» (rutas,
permisos, reglas de cálculo, redondeo fijo, columna aditiva, vista del cliente y PDF); `.claude/rules/quotations-pos-catalog.md` gana la
regla de §5 con las pruebas que la amarran (`ATenantRoundingRuleDoesNotMoveTheBase`, `ThePricingMigrationOnlyAddsANullableColumn`,
`ARoleRateChangedInSettingsDoesNotMoveTheQuotation`). Commit `docs(projects):`.

Al cerrar el bloque: unitarias de Quotations y Bootstrapper, `ArchitectureTests`, `ProjectClientViewApiTests`, `ProjectPricingApiTests`,
`QuotationPdfExportApiTests`, `PdfContentApiTests` y `TenantDeletionCoverageTests` (Tenancy, filtrada); revisión final del `Up`.

Cobertura: CA-1 → 1.1, 1.3, 2.3; CA-2 → 1.2, 2.3; CA-3 → 1.2, 2.3; CA-4 → 2.3 (`ThePreviewEqualsTheSave`,
`ARoleRateChangedInSettingsDoesNotMoveTheQuotation`); CA-5 → 1.2, 2.2, 2.3; CA-6 → 3.1, 3.2. Contrato sin criterio propio: `ready` y
`pricing_incomplete` → 1.3, 2.4; `stage_invalid` → 1.3, 2.3, 3.2; `service_type_invalid` → 2.2, 2.3; 403/412/428 → 2.3, 3.1, 3.2; huella
de los PDF guardados → 3.2.

Evidencia esperada (15; cada una la deja la prueba nombrada en su tarea):
`projects_quotation_pricing_saved.json`, `projects_quotation_pricing_phase_amount_and_percent.json`,
`projects_quotation_pricing_preview.json`, `projects_quotation_pricing_rates_frozen.json`,
`projects_quotation_pricing_milestones_unbalanced.json`, `projects_quotation_pricing_prices_currency.json`,
`projects_quotation_pricing_service_type_invalid.json`, `projects_quotation_pricing_in_estimation.json`,
`projects_quotation_pricing_estimator_forbidden.json`, `projects_quotation_ready_incomplete.json`, `projects_quotation_ready.json`,
`projects_quotation_client_view.json`, `projects_quotation_client_view_updated.json`, `projects_quotation_pdf_exported.json`,
`projects_quotation_pdf_reader_forbidden.json`.

## 7. Atajos prohibidos

- Guardar el precio del líder dentro de `project_plan`, o rellenar tarifas en las cotizaciones existentes con un `UPDATE` en la migración.
- Seguir leyendo la tarifa vigente de la configuración para una cotización con precio guardado.
- Una sola línea con el total (o con la tasa del tipo por defecto) en vez de una por variante con su tasa.
- Usar la regla de redondeo del tenant en estas cotizaciones, o redondear la base y no el precio con IVA.
- Calcular el IVA de los hitos con la mezcla del documento entero, o dejar que su suma no cierre con el IVA del documento.
- Duplicar en la vista previa los pasos del guardado en vez de compartir `ProjectPricingApplication`; una vista previa que escriba,
  audite o devuelva otra versión.
- Aceptar en silencio precios en otra moneda o convertirlos.
- Mandar tarifas, sugeridos, comentarios o lo que pidió el cliente en la vista del cliente o en el PDF, y esconderlos en la pantalla.
- Reutilizar la ruta de PDF de noviembre, quitar su `ProjectPlanGuard`, o cambiar `QuotationPdfSectionsBuilder.Fingerprint` de modo que
  regenere los PDF guardados.
- `eval` o markup armado con texto del tenant en `quotation.typ`.
- Leer `projects.service_types` por SQL o referenciar `Modules.Projects.*` desde `Modules.Quotations.*`: todo cruza por
  `IProjectServiceTypeDirectory` con adaptador en Bootstrapper.
- Copiar el armado de la cuenta, la moneda y las retenciones en vez de reutilizar `QuotationBillingAccountResolver` y `MunicipalContexts`.
- Armar un 422 a mano en un handler o un endpoint; un caso de uso con texto libre sin validador.
- Un `Up` con `UPDATE`, `DELETE`, `DROP` o conversión de columnas.
- Pruebas tautológicas de los montos: el esperado (68.000.000, 1.330.000, 532.000, 760.000…) se escribe a mano, nunca se calcula con
  `Distribute`, `ProjectPlanLines` o `ProjectMilestoneAllocation`.
- Pruebas que sólo miran el status HTTP sin afirmar los montos, la versión, la auditoría o el historial; dobles de clases propias en las de
  integración (roles, tipos, productos, impuestos y empresas se siembran de verdad); en las unitarias sólo se doblan los puertos del módulo.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- La partición de los archivos de Domain y Application (un caso de uso por archivo es la guía) sin cambiar los nombres públicos.
- Los textos de los mensajes de validación, de las excepciones y de los rótulos del PDF, en español y tuteando, sin repetir el valor
  enviado.
- El orden exacto de las bolsas por tasa dentro de un hito (siempre con la última tasa tomando la diferencia y el último hito el resto).
- Cómo genera `ThePartsAlwaysAddUpToTheDocument` sus 500 planes, siempre con semilla fija.
- El diseño de la tabla del plan de pagos y de la sección de soporte en `quotation.typ`, mirando el PNG, siempre sin `eval`.
- Cómo arma el harness el plan del prototipo (`SeedProjectPlanAsync` o las rutas), siempre con los montos de §6.
- Notas para el cierre (comentario de la tarjeta y handoff a <https://trello.com/c/OadOwnJp>): D-1 a D-16 con su motivo; las ocho
  desviaciones del contrato; el aviso de arquitectura de `ValidationErrorKeys.snapshot.txt`; el glosario del cierre registra «Plan de
  pagos» e «Hito» (`ProjectMilestone`, _Evitar:_ cuota); las claves de `errors` en camelCase (`milestones`, `pricesCurrency`,
  `phases[0].price`…); el `Up` sólo agrega (se informa al owner antes del merge); orden de despliegue: backend antes que frontend.
