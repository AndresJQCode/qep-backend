# Cotización de proyecto: deuda del precio y del plan de pagos (pendientes de la revisión de 493)

Tarjeta: Trello 514, «[backend] Deuda: cotización de proyecto, precio y plan de pagos (pendientes de la revisión de 493)». Rama
`feature/projects-quotation-debt`, desde `develop` `2b2e0a9a0` (con la rebanada 4, `feature/projects-quotation-pricing`, ya mergeada).
Spec de origen: `docs/superpowers/specs/2026-12-15-proyectos-cotizacion-precio-design.md` (el `2026-12-14-proyectos-cotizacion-design.md` y su
plan no están en `develop`: se trabaja con el código, que manda). **Sin migraciones.**

## 1. Qué y por qué

Pendientes de la tarjeta (copia fiel) y lo que se verificó en el código de `develop`:

1. «Lista» (`MarkProjectReady`) no revalida el plan de pagos: tras devolver a estimación y borrar una fase, puede pasar a `Ready` con hitos de
   monto que ya no suman, o un hito `PhaseDelivery` apuntando a la fase borrada, y la base del último hito (toma el resto) puede quedar
   negativa. **Verificado:** `Quotation.MarkProjectReady` (`Quotation.cs:860`) sólo mira `ProjectPricingGaps()`, que no llama
   `ProjectMilestoneAllocation.Validate`; la validación del plan sólo corre al guardar (`ProjectPricingApplication.cs:65`). **Lo de la base
   negativa ya no aplica:** `Bag.Subtract` y `Bag.Take` recortan a 0 y `Snapshot` filtra lo que no es positivo, así que la base de un hito
   nunca es negativa; lo que sí pasa es que el último quede en 0 y los demás muestren menos de lo pedido.
2. El IVA del último hito sale por diferencia contra el IVA del documento y, con bases patológicamente pequeñas, podría dar centavos
   negativos. **Verificado** (`ProjectMilestoneAllocation.cs:87`): una fase con un ítem gravado al 19 % de 0,12 y cuatro hitos de monto de
   0,03 dan IVA `[0,01; 0,01; 0,01; −0,01]` (cada uno redondea 0,0057 a 0,01 y el documento tiene 0,02).
3. Con `ShowPhasePrices=false` la tabla de líneas del PDF puede dejar deducir el precio de cada fase (`quotation.typ:416`,
   `Quotation.RebuildProjectPlanLines`). **Decisión de producto del owner, pendiente: no se implementa en esta tarjeta.** Este spec no
   inventa la regla; queda abierta en la tarjeta.
4. Olor: el cálculo de hitos se repite en `ProjectQuotationComposer.cs:206-208` y `ProjectClientViews.AmountsOf` (`ProjectClientViews.cs:24`);
   el IVA del documento (`lines.Sum(line => ProjectPlanLines.TaxOf(...))`) se repite en `ProjectPricingTotals.cs:27` y
   `ProjectMilestoneAllocation.cs:55-56`. **Verificado**, y hay una cuarta copia en las pruebas: `ProjectPricingFixtures.ClientViewOf` llama
   `Allocate` con `itemizesVat: true` fijo.
5. Olor: `QuotationPdfProvider.cs:82` pide `GetDisplayNameAsync` del tenant sin que el mapper del PDF imprima `CompanyName`
   (**verificado**: `QuotationPdfDocumentMapper.PlanFor` no lo lee; el emisor del PDF sale de la empresa facturadora, línea 325);
   `ProjectQuotationComposer.cs:114` llama `PricingOf` por cada fila de la lista sólo para leer `SuggestedTotal` (**verificado**: eso además
   corre `Allocate` y `ProjectPricingTotals.Of` por fila).
6. Olor: `StubProjectServiceTypeDirectory.ListCalls` (`QuotationsTestDoubles.cs:2261`) no lo afirma ninguna prueba. **Verificado**, y lo
   mismo pasa con `StubProjectRoleDirectory.ListCalls` (línea 2249), que se limpia en el mismo paso.
7. Pruebas que no se escribieron: vigencia anterior a hoy en la zona del tenant (D-13, 422 `ValidUntil`); módulo `projects` apagado (403
   `tenancy.module_not_enabled`) en las rutas nuevas; modalidades `Global` y cobro `Executed` por HTTP. **Verificado**: ninguna de
   `ProjectPricingApiTests` ni `ProjectClientViewApiTests` las cubre.

Criterios de aceptación (copiados de la tarjeta):

- **(a)** «Lista» rechaza (422) un plan de pagos que no cuadra o con un hito de entrega huérfano, con prueba.
- **(b)** El IVA del último hito nunca es negativo, con prueba de propiedad.
- **(c)** [criterio del PDF: pendiente de decisión del owner, fuera].
- **(d)** Un solo lugar calcula los hitos y el IVA del documento; las pruebas existentes siguen en verde.
- **(e)** Existen las tres pruebas de API/unitarias que faltan.

Prototipo: ninguna
Necesidad: https://trello.com/c/UvP1xZpE
Evidencia: API

`API` porque el 422 de «Lista» gana un valor nuevo en `missing[]` (`MilestonesInvalid`, ver §2.1): el frontend tiene que rotularlo.

## 2. Diseño

Todo vive en el módulo **Quotations**. Dominio: `ProjectMilestoneAllocation`, `ProjectPlanLines`, `ProjectPricingGap` y el agregado
`Quotation`. Aplicación: `ProjectQuotationComposer`, `ProjectClientView(s)`, `ProjectPricingTotals`, `QuotationPdfProvider`. Términos del
glosario: **Plan de pagos** e **Hito** (`ProjectMilestone`), **Fase opcional**, **Cotización de proyecto**, **Líder**.

### 2.1 «Lista» revalida el plan de pagos (pendiente 1, criterio a)

- `ProjectPricingGapCode` gana **un valor al final**: `MilestonesInvalid` («el plan de pagos ya no cuadra con el alcance: no suma el total sin
  opcionales ni soporte, un hito de entrega apunta a una fase que no existe o es opcional, o en `Executed` no es un solo anticipo»). El
  enum ya dice «vocabulario cerrado que viaja por nombre; un valor nuevo va al final».
- `Quotation.ProjectPricingGaps()` lo agrega, después de `MilestonesMissing`, cuando hay precio, `pricing.Milestones.Count > 0` y
  `ProjectMilestoneAllocation.Validate(plan, pricing)` trae algún problema. Un solo hueco `(MilestonesInvalid, PhaseId: null, Count: 1)`,
  aunque `Validate` traiga varios: la pantalla lo pinta como una fila y el detalle por campo ya lo da el guardado.
- Como `MarkProjectReady` ya lanza `ProjectPricingIncompleteException` con `ProjectPricingGaps()`, «Lista» responde `422
  quotation.project.pricing_incomplete` con `missing[]` que incluye `MilestonesInvalid`, sin cambiar nada. Y como el detalle arma `missing[]`
  con la misma función (D-8 del spec de precio), el líder lo ve en la pantalla antes de pulsar «Lista».
- `ApplyProjectPricing` ya valida el plan antes de aplicar (en la aplicación), así que tras guardar nunca hay `MilestonesInvalid`; el único
  camino que lo produce es cambiar el alcance tras devolver a estimación.
- **Código de error:** se usa el que existe (`quotation.project.pricing_incomplete`), **no** se crea uno. Lo nuevo es un valor del
  vocabulario de `missing[]`: es cambio de contrato y se registra como tal en el cierre, con su tarjeta `[frontend]` (rótulo del valor
  nuevo).
- **Descartadas:** (i) reusar `MilestonesMissing` — el camino corto: la pantalla diría «cobro fijo sin hitos» a un plan que sí tiene hitos;
  (ii) lanzar `validation.failed` con el mapa `errors` de `Validate` desde «Lista» — «Lista» no tiene formulario, y la pantalla lee la lista
  «Para dejarla lista» de `missing[]`, no un mapa por campo; (iii) validar en el handler `MarkProjectReadyHandler` — la regla es del
  agregado, como el resto de los huecos, y el detalle necesita la misma lista.

### 2.2 El IVA de los hitos se reparte en centavos por mayor residuo (pendiente 2, criterio b)

**Regla decidida:** en cobro `Fixed` con al menos un hito, el IVA del documento sin opcionales (`IVA₀ = ProjectPlanLines.DocumentTax(líneas
del plan sin opcionales)`) se reparte entre los hitos (en el orden del líder) y el soporte con precio (al final) con
`ProjectPricingMath.Distribute(IVA₀, pesos)`, donde el peso de cada uno es su IVA **sin redondear**: `Σ parte_t × t / 100` sobre las partes
por tasa que ya calcula `Take` (en centavos), y `precio × t / 100` en el soporte.

Motivo: es la misma regla con la que ya se reparte la base desde `3ffb5ad2e` («never leave a negative part when splitting a project price»):
`Distribute` trabaja en centavos, da a cada parte el piso de su cuota y los centavos que sobran, de a uno, a las de mayor fracción. Así:

- ninguna parte es negativa (`IVA₀ ≥ 0` y los pesos son `≥ 0`), y una de peso 0 (un hito todo exento) no recibe IVA;
- `Σ hitos + soporte == IVA₀ == Quotation.TaxAmount` exacto, el invariante del spec de precio;
- con montos redondos (el prototipo, CA-1 a CA-3) el resultado es idéntico al de hoy: los pesos ya son centavos exactos y su suma es `IVA₀`
  (comprobado a mano en `FortyThirtyThirty`, `AFixedPhaseAndTheRestByPercentNeverExceedTheDocumentVat`, `AnAmountBeyondItsPhaseSpillsIntoTheRest`
  — 780.357,14 sale igual — y `SupportWithPriceGetsItsOwnClosingAmount`).

Con los 4 hitos de 0,03 sobre 0,12 al 19 %: pesos 0,0057 cada uno, `IVA₀ = 0,02`, cuotas de 0,5 centavos, empate → los dos centavos van a
los dos últimos (el desempate de `Distribute` es «a igual fracción, a la última»): `[0; 0; 0,01; 0,01]`.

Fuera del reparto, sin cambio de regla:

- **`Executed`**: el anticipo toma su parte y su IVA es `Σ Round(parte_t × t / 100, 2)` (no hay «último» que cierre); no puede ser negativo.
- **`Fixed` sin hitos** (antes de escribirlos): el soporte con su `Round(precio × t / 100, 2)`, como hoy.
- **Fases opcionales aceptadas** (las usa la rebanada 5): su IVA total es `DocumentTax(con las aceptadas) − IVA₀`, que es `≥ 0` porque
  `TaxOf` no baja al crecer la base, y se reparte entre ellas con `Distribute` por su IVA sin redondear. Así una opcional aceptada **no
  mueve** los hitos ni el soporte (regla del spec de precio §2), y la suma cierra con el documento con las aceptadas.

**Descartadas:** (i) `Math.Max(0, resto)` en el último — el camino corto: rompe `Σ hitos + soporte == IVA del documento`; (ii) repartir el
IVA del documento **con** las opcionales entre todos — cumple los dos invariantes pero una opcional aceptada movería un centavo de otro
hito; (iii) dejar soporte y opcionales con su redondeo propio y repartir sólo el resto entre los hitos — ese resto puede salir en −0,01
cuando los hitos casi no tienen base gravada (el soporte se redondea solo y el documento por variante), y `Distribute` lo pasaría negativo.

### 2.3 Un solo lugar para los hitos y el IVA del documento (pendiente 4, criterio d)

- `ProjectPlanLines.DocumentTax(IEnumerable<ProjectPlanLine> lines, bool itemizesVat)` (público, estático, función pura): `Σ TaxOf(base,
  itemizesVat ? tasa : 0)`. Lo llaman `ProjectPricingTotals.Of` y `ProjectMilestoneAllocation.Allocate`; nadie más suma `TaxOf` a mano.
- `Quotation.AllocateProjectMilestones()` (público, en el agregado, junto a `ProjectPricingGaps()`): `ProjectMilestoneAllocation.Allocate(plan,
  pricing, ∅, ItemizesVat)` con el `ItemizesVat` privado que ya usan las líneas (`ChargesVat && ItemizesTax`), o `ProjectMilestoneAmounts([],
  null)` sin precio. Es el único que decide con qué IVA se reparten los hitos del documento.
- `ProjectQuotationComposer.PricingOf` y `ProjectClientView.Build` la llaman. `ProjectClientView.Build` **pierde** el parámetro `amounts`
  (lo saca del agregado que ya recibe), `ProjectClientViews.AmountsOf` se borra y `ProjectPricingFixtures.ClientViewOf` deja de llamar
  `Allocate`.
- **Descartada:** dejar `AmountsOf` como helper de aplicación y que el composer lo llame — mantiene la regla «qué IVA usa el documento»
  fuera del agregado, que es quien la conoce (`RebuildProjectPlanLines` usa el mismo `ItemizesVat`).

### 2.4 Lecturas de más (pendiente 5)

- **PDF:** `QuotationPdfProvider` deja de llamar `GetDisplayNameAsync` y arma la vista con `ProjectClientView.Build(quotation, string.Empty,
  response.Client?.Name)`, con un comentario: el PDF no imprime `CompanyName` porque su emisor sale de la empresa facturadora
  (`QuotationPdfDocumentMapper`, `account.CompanyName`). El `CompanyName` de la vista es el de la consola, que la sigue leyendo en
  `ProjectClientViews.ComposeAsync`. **Descartadas:** imprimirlo (decisión de producto: el PDF ya tiene emisor) y partir
  `ProjectClientView.Build` en dos tipos (más superficie para un solo campo que el mapper no lee).
- **Lista:** `ProjectQuotationComposer` extrae `SuggestedTotalOf(scope, pricing, catalog)` (privado, estático): el sugerido por rol con la
  tarifa congelada o la de la configuración, la misma cuenta que hoy suma `rates`. `PricingOf` la usa para `SuggestedTotal` y
  `ComposeRowsAsync` la llama en vez de `PricingOf(...).SuggestedTotal`. Sin cambio de contrato.

### 2.5 Dobles y pruebas (pendientes 6 y 7, criterio e)

- `ListCalls` se borra de `StubProjectServiceTypeDirectory` y de `StubProjectRoleDirectory`. **No** se reemplaza por una prueba que cuente
  llamadas: contar llamadas a un colaborador interno es una prueba acoplada (`atajos.md` § Pruebas), y lo que importa
  (`AServiceTypeAlreadyPhotographedIsNotRevalidated`) ya se afirma por la salida.
- Las pruebas que faltan van por HTTP en `ProjectPricingApiTests` (§6, bloque C).

### 2.6 Fuera de esta tarjeta

- Pendiente 3 (precio de fase deducible en el PDF con `ShowPhasePrices=false`): decisión de producto del owner, abierta.
- `ChargesVat && ItemizesTax` se repite en `ProjectQuotationComposer.cs:205` y `ProjectClientView.cs:22` para los **totales**: no lo pide la
  tarjeta y no se toca.

## 3. Código a imitar

- **Reparto en centavos por mayor residuo:** `ProjectPricingMath.Distribute` (`src/Modules/Quotations/Modules.Quotations.Domain/ProjectPricingMath.cs`,
  commit `3ffb5ad2e`). Se **reusa**, no se copia.
- **Hueco nuevo del precio:** `Quotation.ProjectPricingGaps` y `ProjectPricingIncompleteException` (`ProjectPricingGap.cs`); la prueba de
  dominio `ProjectPlanQuotationTests.ReadyNamesWhatIsMissing` y `SavingWithGapsInReadyGoesBackToPricing`.
- **Prueba de propiedad con semilla fija:** `ProjectMilestoneAllocationTests.ThePartsAlwaysAddUpToTheDocument` con `RandomPlan` y
  `ExpectedDocumentTax` (el IVA del documento sacado aparte, por tasa).
- **Flujo devolver → cambiar alcance → pasar a precio por HTTP:** `ProjectPricingApiTests.ReturningFromReadyKeepsThePricing`; el 422 con
  evidencia, `ProjectPricingApiTests.ReadyNamesWhatIsMissing` (`evidence:` de `SendAsync`).
- **Módulo apagado:** `ProjectQuotationPlanApiTests.AnotherTenantIs403AndTheModuleOffIs403ModuleNotEnabled` (`DisableModuleAsync(...,
  TenantModuleKeys.Projects)` y `ProblemAsync(..., HttpStatusCode.Forbidden, "tenancy.module_not_enabled")`).
- **422 por campo del guardado:** `ProjectPricingApiTests.AnUnbalancedPlanMarksMilestones` (`errors` con una sola clave).

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con RED y GREEN literales; **no inventar** códigos (se usa `pricing_incomplete`; lo nuevo es un valor de `missing[]`,
  nombrado como cambio de contrato); BFF: el motivo de cada forma va en el DTO (la nota de `ProjectPlanGapDto` nombra el valor nuevo y por
  qué existe); 422 central en `ApiExceptionHandler` (nada se arma a mano); doble capa de tenant (403, nunca 404); commits con `Session:` y
  `Co-Authored-By:`; las ramas de feature **no** tocan `docs/estado.md`.
- `CLAUDE.md` § Gotchas: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`/`Out-File` (mojibake en las tildes);
  revisar `git diff --cached` sin mojibake; el subagente usa rutas absolutas del worktree y corre `git status --short` también en el checkout
  principal; `dotnet build ... | tail` no sirve como verificación.
- `CLAUDE.md` § Verificación: el implementador corre sólo pruebas filtradas por nombre, **nunca** `.\scripts\test-feature.ps1`; integración
  en Windows con `-e DOCKER_HOST=npipe://./pipe/kiri`; antes de una corrida de integración, mirar si ya hay un `testhost`/`dotnet test` de
  otra sesión y esperar.
- `.claude/rules/quotations-pos-catalog.md`: la cotización con plan fija `PriceRounding(2, Nearest)` y rehace sus líneas desde el plan
  (`ProjectPlanLines`) en `ApplyProjectPricing` y `MarkProjectReady`; el viñeta del IVA de los hitos («el último toma el resto») **se
  reescribe** con la regla de §2.2; la vista del cliente y el PDF nunca traen tarifas ni sugerido (`NeverCarriesRatesSuggestionsCommentsNorTheRequest`).
- Sin migración: no hay columna ni `Up` nuevo (regla «el `Up` nunca borra datos» no se activa).
- `atajos.md` del plugin: §7 de este spec.

## 5. Archivos

Producción (`src/Modules/Quotations/`):

- `Modules.Quotations.Domain/ProjectPlanLines.cs` — `DocumentTax`.
- `Modules.Quotations.Domain/ProjectMilestoneAllocation.cs` — reparto de §2.2, `DocumentTax`, comentario de la clase.
- `Modules.Quotations.Domain/ProjectPricingGap.cs` — `MilestonesInvalid` al final, con su `<summary>`.
- `Modules.Quotations.Domain/Quotation.cs` — `ProjectPricingGaps()` (hueco nuevo y su `<summary>`), `AllocateProjectMilestones()`, comentario de
  `MarkProjectReady`.
- `Modules.Quotations.Application/ProjectPricingTotals.cs` — usa `DocumentTax`.
- `Modules.Quotations.Application/ProjectQuotationComposer.cs` — `quotation.AllocateProjectMilestones()`, `SuggestedTotalOf`.
- `Modules.Quotations.Application/ProjectClientView.cs` — `Build` sin `amounts`.
- `Modules.Quotations.Application/ProjectClientViews.cs` — se borra `AmountsOf`.
- `Modules.Quotations.Application/QuotationPdfProvider.cs` — sin `GetDisplayNameAsync` para la vista.
- `Modules.Quotations.Application/ProjectQuotationDtos.cs` — nota BFF de `ProjectPlanGapDto` (el valor `MilestonesInvalid`).
- `Modules.Quotations.Application/MarkProjectReady.cs` — sólo el comentario, si nombra los huecos.

Pruebas:

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectMilestoneAllocationTests.cs`
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs`
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPricingFixtures.cs` — `ClientViewOf` sin `Allocate`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs` — sin `ListCalls`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectPricingApiTests.cs`
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs` — `ProjectPrototype`: alcance sin una fase y cuerpo
  `Global`.

Documentación:

- `README.md` — fila `POST /ready` (línea ~6945: el valor nuevo de `missing[]`) y viñeta «Plan de pagos» (líneas ~6961-6965: la regla del
  IVA de §2.2).
- `.claude/rules/quotations-pos-catalog.md` — viñeta de la cotización con plan (líneas ~224-235): regla del IVA de los hitos y `MilestonesInvalid`.
- Este spec.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso (conventional commits en inglés, con las líneas `Session:` y
`Co-Authored-By:` que le pase quien lo lanza). Comandos (desde el worktree, PowerShell, `Set-Location` al worktree en cada llamada):

```powershell
dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests/Modules.Quotations.UnitTests.csproj --filter "FullyQualifiedName~<Prueba>"
dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests/Modules.Quotations.IntegrationTests.csproj --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri
```

Un RED que es error de compilación se evidencia con la salida del build (no levanta contenedores). Un paso que es refactor sin cambio de
comportamiento no tiene RED: su red son las pruebas existentes que nombra, en verde antes y después.

### Bloque A — dominio (pasos 1 a 5)

1. **IVA del documento en un solo lugar.** Prueba primero: `ProjectPlanQuotationTests.TheDocumentVatOfThePlanIsTheTaxOfTheQuotation` —
   tras `Price(quotation, _prices.Edit(FortyThirtyThirty()), Account(), ...)`, `ProjectPlanLines.DocumentTax(ProjectPlanLines.Build(plan,
   pricing, ∅), itemizesVat: true)` es `1_330_000m` y es igual a `quotation.TaxAmount`; con `Account(chargesVat: false)` e `itemizesVat: false`,
   0 (RED: no compila). Cambio: `ProjectPlanLines.DocumentTax`; `ProjectPricingTotals.Of` y `Allocate` la usan. Siguen en verde
   `ProjectMilestoneAllocationTests` y `ProjectPlanQuotationTests`.
2. **El IVA de ningún hito es negativo (ejemplo resuelto a mano).** Prueba primero:
   `ProjectMilestoneAllocationTests.TheVatOfTheLastMilestoneIsNeverNegative` — una fase con un solo ítem de 0,12 del tipo de implantación
   (19 %), cuatro hitos `Amount` de 0,03 (`Approval`, `Closing`, `Closing`, `Closing`), sin soporte: bases `[0,03; 0,03; 0,03; 0,03]`, IVA
   `[0; 0; 0,01; 0,01]`, suma 0,02 (hoy da `[0,01; 0,01; 0,01; −0,01]`: RED por valor). Cambio: el reparto de §2.2 en `Allocate` (pesos sin
   redondear, `ProjectPricingMath.Distribute`, soporte al final, sólo en `Fixed` con hitos).
3. **Propiedad del IVA.** Prueba primero: `ProjectMilestoneAllocationTests.EveryMilestoneVatIsNonNegativeAndAddsUpToTheDocument` — semilla
   fija, ≥ 1.000 planes al azar con valores de ítem desde 0,01 (mezcla de centavos y millones), tasas 0, 5 y 19 %, de 1 a 8 hitos de monto
   que suman exacto el total (a veces atados a una fase, a veces el último por porcentaje) y soporte de 0,01 en adelante o ninguno;
   `Validate` vacío; afirma cada `TaxAmount ≥ 0` (hitos y soporte), `Base = TaxableBase + ExemptBase` y `Σ hitos + soporte ==
   ExpectedDocumentTax(plan, pricing)`. Debe fallar contra el código de antes del paso 2 (compruébalo con `git stash` del cambio del paso 2
   o ejecutándola antes de él: el RED es la salida con el contraejemplo). Cambio: ninguno si el paso 2 está bien; si falla, se corrige el
   reparto, no la prueba. Siguen en verde `ThePartsAlwaysAddUpToTheDocument`, `FortyThirtyThirty`,
   `AFixedPhaseAndTheRestByPercentNeverExceedTheDocumentVat`, `AnAmountBeyondItsPhaseSpillsIntoTheRest`, `SupportWithPriceGetsItsOwnClosingAmount`,
   `ExecutedOnlyAdmitsAnAdvance`, `WithoutItemizedVatEverythingIsExempt`.
4. **Una opcional aceptada no mueve los demás, también gravada.** Prueba primero:
   `ProjectMilestoneAllocationTests.AnAcceptedTaxableOptionalPhaseMovesNoOtherMilestone` — el plan de las pruebas con el ítem de la fase
   «App móvil» (9.500.000) facturado con el tipo de implantación (19 %), 40/30/30: con y sin la opcional aceptada, los tres hitos dan las
   mismas bases e IVA (532.000, 399.000, 399.000) y el hito de la opcional trae base 9.500.000, gravado 9.500.000 e IVA 1.805.000 (RED: con el
   código del paso 2 la opcional sale de su redondeo propio y puede no cerrar; si pasa en verde ya, se deja como amarre y el cambio es el
   del punto siguiente). Cambio: IVA de las opcionales como `DocumentTax(con aceptadas) − IVA₀`, repartido entre ellas con `Distribute`.
   Sigue en verde `AnAcceptedOptionalPhaseAddsItsOwnMilestoneAndMovesNoOther`.
5. **«Lista» revalida el plan y el agregado da los hitos.** Pruebas primero, en `ProjectPlanQuotationTests`:
   - `ReadyRejectsAPaymentPlanThatNoLongerFitsTheScope` — precio con hitos `Amount` 12.000.000 `PhaseDelivery` a «Descubrimiento» y 56.000.000
     `Closing`, cuenta y vigencia; `MarkProjectReady`; `ReturnProjectToEstimation`; `ReplaceProjectPlanScope` sin la fase «Descubrimiento»
     (el resto con estimaciones); `SubmitProjectScope`; `MarkProjectReady` lanza `ProjectPricingIncompleteException` con `missing` igual a
     `[ProjectPlanGapView("MilestonesInvalid", null, 1)]`, la etapa queda en `Pricing` y la versión no sube; `ProjectPricingGaps()` trae el
     mismo hueco (RED: no compila, el valor no existe).
   - `ReadyKeepsAPercentPlanAfterAPhaseIsRemoved` — lo mismo con `FortyThirtyThirty()` sin tocar «Construcción» (se borra otra fase que ningún
     hito nombra): «Lista» pasa a `Ready` (amarra que no hay falso positivo).
   - `TheMilestoneAmountsFollowTheVatOfTheDocument` — `quotation.AllocateProjectMilestones()` sin precio está vacío; con 40/30/30 y `Account()` da
     IVA `[532_000, 399_000, 399_000]`; con `Account(chargesVat: false)`, `[0, 0, 0]` (RED: no compila).
   Cambio: `MilestonesInvalid` al final de `ProjectPricingGapCode`; `ProjectPricingGaps()` lo agrega (§2.1); `Quotation.AllocateProjectMilestones()`.
   Siguen en verde `ReadyNamesWhatIsMissing`, `ReadyOnlyFromPricing`, `SavingWithGapsInReadyGoesBackToPricing`.

### Bloque B — aplicación y dobles (pasos 6 a 8)

6. **Un solo cálculo de hitos.** Refactor: `ProjectQuotationComposer.PricingOf` y `ProjectClientView.Build` usan
   `quotation.AllocateProjectMilestones()`; `Build` pierde `amounts`; se borra `ProjectClientViews.AmountsOf`; `ProjectPricingFixtures.ClientViewOf`
   y `QuotationPdfProvider` se ajustan. Red en verde: `ProjectClientViewTests` (las tres), `ProjectQuotationHandlerTests.WithoutManageThePricingIsNull`
   y `TheDetailCarriesTheNamesTheScreenDraws`, `ProjectMilestoneAllocationTests`. Criterio (d).
7. **Lecturas de más.** Refactor: el PDF arma la vista con `string.Empty` y sin `GetDisplayNameAsync` (comentario de §2.4); `SuggestedTotalOf`
   en el composer y la lista la usa. Red en verde (integración, filtradas): `ProjectQuotationPlanApiTests.WithManageTheDetailCarriesThePricing`
   (sugerido de la fila 1.940.000), `ProjectPricingApiTests.ARoleRateChangedInSettingsDoesNotMoveTheQuotation`,
   `ProjectClientViewApiTests.APlanPrintsPhasesMilestonesSupportAndAssumptions` y `ThePdfNeedsReadyAndManage`.
8. **Dobles sin contadores muertos.** Se borran `ListCalls` de `StubProjectServiceTypeDirectory` y `StubProjectRoleDirectory`. Red: el proyecto
   de unitarias compila y `ProjectQuotationHandlerTests` sigue en verde.

### Bloque C — integración y documentación (pasos 9 a 14)

9. **«Lista» por HTTP con un plan que ya no cuadra.** Prueba primero: `ProjectPricingApiTests.ReadyRejectsAPaymentPlanThatNoLongerFitsTheScope`
   — `InPricingAsync`; guardar con cuenta, `InDays(30)` y hitos `Amount` 12.000.000 `PhaseDelivery` a `Discovery` y 56.000.000 `Closing`;
   `POST /ready`; `POST /return-to-estimation`; `PUT /scope` sin la fase `Discovery`; `POST /submit-scope`; `POST /ready` con
   `evidence: "projects_quotation_ready_milestones_invalid.json"` → `422 quotation.project.pricing_incomplete`, `missing[].code` igual a
   `["MilestonesInvalid"]`; el detalle trae el mismo `missing[]`, etapa `Pricing` y la misma versión; la fila guardada no cambió. Necesita en
   `ProjectPrototype` un alcance sin `Discovery` (parámetro de `ScopeBody` o método aparte). En el bloque A ya está el cambio; el RED de esta
   prueba se toma con el bloque A revertido localmente o se documenta que el GREEN del paso 5 lo cubre y esta prueba amarra el contrato HTTP.
   **Evidencia:** deja `projects_quotation_ready_milestones_invalid.json` en `TestResults/evidencia/`. Criterio (a).
10. **D-13 por HTTP.** Prueba primero: `ProjectPricingApiTests.AValidUntilBeforeTodayInTheTenantZoneMarksValidUntil` — `PUT /pricing` con
    `validUntil = InDays(-1)` → `422 validation.failed` con `errors` de una sola clave `validUntil`, sin cambiar la versión ni las líneas; el
    mismo cuerpo con `InDays(0)` → 200 con `pricing.validUntil` igual a hoy en la zona del tenant. Prueba de algo que ya existe: si pasa en
    verde a la primera, se anota (no hay código que cambiar) y queda como amarre. Criterio (e).
11. **Módulo apagado en las rutas nuevas.** Prueba primero: `ProjectPricingApiTests.EveryPricingRouteWithTheModuleOffIs403ModuleNotEnabled` —
    cotización en `Pricing` con precio guardado; `DisableModuleAsync(..., TenantModuleKeys.Projects)`; `PUT /pricing`, `POST /pricing/preview`,
    `POST /ready`, `GET /client-view`, `PUT /client-view` y `POST /pdf` (con `If-Match` vigente donde la ruta lo pide) → todas `403
    tenancy.module_not_enabled`; la fila guardada sigue con la misma versión. Mismo criterio de «ya existe» que el paso 10. Criterio (e).
12. **`Global` y `Executed` por HTTP.** Pruebas primero, en `ProjectPricingApiTests`:
    - `AGlobalPriceSplitsTheMilestonesOverTheWholeScope` — `pricingMode: "Global"`, `globalPrice: 77_500_000`, todas las fases `optional:
      false` y `price: null`, ítems con valor escrito (Talleres 4.000.000 y Capacitación 3.000.000 con implantación; Levantamiento 8.000.000,
      Módulos 31.000.000, Plan de pruebas 16.000.000, Soporte inicial 6.000.000 y App 9.500.000 con el tipo por defecto), hitos 50 % `Approval`
      y 50 % `Closing` → `pricingMode` `Global`, `globalPrice` 77.500.000, fases sin precio, `totals` base 77.500.000, gravado 7.000.000,
      exento 70.500.000, IVA 1.330.000, total 78.830.000 y `totalWithOptional` 77.500.000; hitos con base `[38.750.000; 38.750.000]`, gravado
      `[3.500.000; 3.500.000]` e IVA `[665.000; 665.000]`.
    - `ExecutedBillingChargesOnlyTheAdvance` — el cuerpo del prototipo con `billing: Executed` y un solo hito 20 % `Approval` → `billingMode`
      `Executed`, el hito con base 13.600.000, gravado 1.400.000 e IVA 266.000, y los totales del documento iguales a CA-1 (base 68.000.000, IVA
      1.330.000); con dos hitos (20 % `Approval` y 10 % `Closing`) → `422 validation.failed` con `errors` de una sola clave `milestones`.
    `ProjectPrototype` gana lo que haga falta para el cuerpo `Global` (parámetros de `PricingBody` o un método `GlobalPricingBody`). Mismo
    criterio de «ya existe» que el paso 10. Criterio (e).
13. **Contrato y reglas escritos.** `ProjectPlanGapDto` (nota BFF: `MilestonesInvalid` existe porque el alcance puede cambiar tras devolver a
    estimación y la pantalla tiene que decir que el plan de pagos ya no cuadra, no que falta); `README.md` (fila `POST /ready` y viñeta «Plan
    de pagos» con la regla de §2.2 y el valor nuevo); `.claude/rules/quotations-pos-catalog.md` (la viñeta de la cotización con plan: regla
    del IVA, `MilestonesInvalid`, y las pruebas que la amarran: `TheVatOfTheLastMilestoneIsNeverNegative`,
    `EveryMilestoneVatIsNonNegativeAndAddsUpToTheDocument`, `ReadyRejectsAPaymentPlanThatNoLongerFitsTheScope`). Commit `docs:`.
14. **Cierre del bloque.** Correr una vez, filtradas por clase, `ProjectMilestoneAllocationTests`, `ProjectPlanQuotationTests`,
    `ProjectClientViewTests` y `ProjectQuotationHandlerTests` (unitarias) y `ProjectPricingApiTests` y `ProjectClientViewApiTests`
    (integración, una corrida a la vez). El gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama, no el implementador.

Cobertura de criterios: (a) pasos 5 y 9; (b) pasos 2 y 3 (y 4); (c) fuera; (d) pasos 1 y 6; (e) pasos 10, 11 y 12.

## 7. Atajos prohibidos

- Arreglar el IVA negativo con `Math.Max(0, …)` en el último hito, o con un caso especial para bases chicas: rompe `Σ hitos + soporte ==
  IVA del documento` y es arreglar el síntoma.
- Copiar el algoritmo de `Distribute` dentro de `ProjectMilestoneAllocation` en vez de llamarlo.
- Reusar `MilestonesMissing` para el plan que no cuadra, o crear un código de error nuevo para «Lista».
- Validar el plan en `MarkProjectReadyHandler` en vez del agregado (el detalle dejaría de traer el mismo `missing[]`).
- Dejar `AmountsOf` o una copia de `Allocate(..., ChargesVat && ItemizesTax)` en la aplicación o en los fixtures después del paso 6.
- Cambiar los valores esperados de una prueba existente para que pase: si una de las nombradas como «siguen en verde» se pone roja, el
  reparto está mal.
- Una prueba que calcule el IVA esperado con la misma fórmula del código (tautológica): los esperados son literales resueltos a mano o
  `ExpectedDocumentTax`, que va por tasa y no por `ProjectPlanLines`.
- Reemplazar `ListCalls` por una prueba que cuente llamadas al directorio.
- Tocar `quotation.typ` o `RebuildProjectPlanLines` por el pendiente 3.
- Correr el gate o la suite completa desde el implementador; dos corridas de integración a la vez.

## 8. Lo que queda al criterio del implementador

- El texto del `<summary>` de `MilestonesInvalid` y de los comentarios, en español y tuteando.
- Cómo arma `ProjectPrototype` el alcance sin una fase y el cuerpo `Global` (parámetros nuevos o métodos aparte), y la forma del generador
  de la prueba de propiedad del paso 3, mientras cumpla lo que el paso pide.
- Nombres de variables y de helpers privados (`SuggestedTotalOf` puede llamarse de otra forma si dice lo mismo).
- Si `ProjectMilestoneAllocation` guarda los pesos en una lista aparte o los calcula al final, mientras el orden de los pesos sea el de §2.2
  (hitos en el orden del líder y el soporte al final).
- En el paso 11, si el `If-Match` hace falta en cada ruta (manda lo que pida el endpoint, no el 428).
