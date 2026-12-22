# Cotización de proyecto: día de corte y exigir el anticipo

Tarjeta 637 (Trello, `[backend]`). Rebanada 4 de 21, primera de dos tarjetas de backend. Rama
`feature/project-quotation-cut-advance-637`, desde `develop` `44ba7e1a5`. Habilita <https://trello.com/c/JDMFqFZz>.

Risk: bajo. Cambio aditivo en una ruta que ya existe. Lo delicado es que el frontend de hoy, que no manda los campos, no los borre: lo
cubren los pasos 4 y 7.

## 1. Qué y por qué

Copia literal de la tarjeta:

> **Qué y por qué.** Las dos condiciones se acuerdan en el precio de la cotización: qué día se corta el cobro por horas y si el trabajo
> espera el anticipo. Rebanada 4 de 21, primera de dos tarjetas de backend.
>
> **Contrato aprobado por el owner (2026-12-22, https://trello.com/c/fU1UAO7s):** bajo `/api/v1/tenants/{tenantId}`.
> - `PUT /projects/quotations/{id}/pricing` (ya existe, cambia): suma `cutDay` (1 a 28; `null` = último día del mes) y `advanceRequired`
>   (booleano).
> - Los dos campos salen también en el detalle de la cotización de proyecto y en `POST …/pricing/preview` (ya existen, cambian).
> - Errores: 422 `validation.failed` en `cutDay` y en `advanceRequired`.
> - Un campo ausente en el PUT conserva su valor: el frontend viejo no los borra.
> - Lo que no cambia: precios, plan de pagos, PDF y enlace público de la cotización.
>
> **Fuera de esta rebanada:** el bloqueo del tablero (tarjeta siguiente) y el corte mensual (10).
>
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación, numerados para citarlos en la sección 6:

- **CA-1.** `cutDay` se acepta sólo en «por lo ejecutado»; fuera de 1 a 28 responde 422 en su campo.
- **CA-2.** `advanceRequired` sólo se acepta si hay un hito que se cobra al aprobar.
- **CA-3.** Una cotización anterior vale «no exige anticipo».
- **CA-4.** Una cotización aprobada no cambia.
- **CA-5** (del contrato). Un campo ausente en el PUT conserva su valor.
- **CA-6** (del contrato). Precios, plan de pagos, PDF y enlace público no cambian.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 4 (Precio)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: API

## 2. Diseño

Sin migración, rutas, permisos, eventos, códigos de error ni referencias entre módulos nuevos. Todo ocurre en el módulo Quotations.

### Términos (copiados de la tarjeta)

- **Anticipo** (`Advance`): hito que se cobra al aprobar la cotización; en «Por lo ejecutado» se descuenta de los cobros siguientes.
  _Evitar:_ abono, cuota inicial. Nuevo.
- **Corte** (`BillingCut`): día del mes en que las horas sin cobrar pasan a un Cobro en borrador. Nuevo.

Del glosario: **Cotización de proyecto** (`Quotation` con `ProjectPlan`), **Plan de pagos** e **Hito** (`ProjectMilestone`), **Líder**
(`Lead`). La rama no toca `docs/glosario.md`: lo pone al día quien cierra la rama.

### Cómo dice el código las dos condiciones

- «Por lo ejecutado» es `ProjectBillingMode.Executed` (`billingMode: "Executed"`).
- «Un hito que se cobra al aprobar» es un `ProjectMilestone` con `Trigger == ProjectMilestoneTrigger.Approval`, en `Fixed` o en `Executed`,
  por porcentaje o por monto.

`billingMode` y `milestones` son obligatorios en cada PUT, así que el validador comprueba las dos reglas con sólo el cuerpo.

### Dónde se guardan

En `ProjectPricing`, la foto `jsonb` de la columna `quotations.quotations.project_plan_pricing`, como dos parámetros opcionales al final del
record: `int? CutDay = null` y `bool AdvanceRequired = false`. Una foto anterior, sin esas claves, se lee con esos valores (CA-3). El modelo
de EF no cambia y **no hay migración**: `TheModelHasNoChangesPendingAMigration` tiene que seguir en verde sin crear ninguna.

`ProjectPricing` escribe su propia igualdad: `Equals` y `GetHashCode` incluyen los dos campos.

### Piezas

| Pieza | Capa | Nombre |
| --- | --- | --- |
| Topes del día | `Modules.Quotations.Domain` | `ProjectPricingLimits.MinCutDay = 1`, `MaxCutDay = 28` |
| Estado guardado | `Modules.Quotations.Domain` | `ProjectPricing.CutDay`, `ProjectPricing.AdvanceRequired` |
| Edición | `Modules.Quotations.Domain` | `ProjectPricingEdit.CutDay`, `ProjectPricingEdit.AdvanceRequired` (opcionales, al final) |
| Reglas | `Modules.Quotations.Domain`, funciones puras | `ProjectBillingTerms` |
| Lectura de `cutDay` | `Modules.Quotations.Application` | `ProjectCutDayChoice` |
| Cuerpo | `Modules.Quotations.Application` | `SaveProjectPricingRequest.CutDay`, `SaveProjectPricingRequest.AdvanceRequired` |
| 422 por campo | `Modules.Quotations.Application` | dos reglas en `ProjectPricingValidator` |
| Respuesta | `Modules.Quotations.Application` | `ProjectPlanPricingDto.CutDay`, `ProjectPlanPricingDto.AdvanceRequired` |

Firmas:

```csharp
// Domain, ProjectBillingTerms.cs
public static class ProjectBillingTerms
{
    public static bool AdmitsCutDay(ProjectBillingMode mode);                       // mode == Executed
    public static bool HasAdvance(IReadOnlyList<ProjectMilestone> milestones);      // alguno con Trigger Approval
    public static int? KeptCutDay(ProjectPricing? saved, ProjectBillingMode mode);  // el guardado si AdmitsCutDay; si no, null
    public static bool KeptAdvanceRequired(ProjectPricing? saved, IReadOnlyList<ProjectMilestone> milestones); // el guardado && HasAdvance
    public static void Ensure(ProjectPricingEdit edit);                             // red del dominio: ArgumentException
}

// Application, ProjectCutDayChoice.cs
internal readonly record struct ProjectCutDayChoice(bool Keeps, int? Day)
{
    // Undefined → (true, null); Null → (false, null); entero (TryGetInt32) → (false, n); lo demás → false.
    public static bool TryRead(JsonElement value, out ProjectCutDayChoice choice);
}

// Application, ProjectPricingContract.cs, en el cuerpo del record SaveProjectPricingRequest
[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
public JsonElement CutDay { get; init; }
public bool? AdvanceRequired { get; init; }

// Application, ProjectPlanPricingDto: después de BillingMode
int? CutDay,
bool AdvanceRequired,
```

`cutDay` es `JsonElement` porque el contrato distingue ausente (conserva) de `null` (último día del mes). Es una propiedad y no un parámetro
del constructor, porque un `JsonElement` por defecto en el constructor hace responder 500 a `/openapi/v1.json`. `advanceRequired` no tiene
esa ambigüedad: `bool?`, y nulo conserva.

### El flujo del PUT y de la vista previa

1. `ProjectPricingValidator`, con las claves `CutDay` y `AdvanceRequired` (`ApiExceptionHandler` las baja a camelCase):
   - `CutDay`, con `Cascade(CascadeMode.Stop)`: ausente o `null` pasa. Lo que no sea un entero de 1 a 28 falla con «El día de corte va de 1 a
     28; déjalo vacío para cortar el último día del mes.». Un número válido con un `BillingMode` que se lee y no es `Executed` falla con «El
     día de corte sólo aplica cuando se cobra por lo ejecutado.». Si `BillingMode` no se lee, sólo se marca `billingMode`.
   - `AdvanceRequired`: `true` sin ningún hito cuyo `Trigger` sea `Approval` (con el `IsTrigger` que ya existe) falla con «Para exigir el
     anticipo, agrega un hito que se cobre al aprobar.». `false` y nulo pasan siempre.
2. `ProjectPricingApplication.ToEdit` recibe también `quotation.ProjectPricing` y resuelve los valores. `CutDay` es
   `ProjectBillingTerms.KeptCutDay(...)` si `Keeps`, y si no `Day`. `AdvanceRequired` es
   `request.AdvanceRequired ?? ProjectBillingTerms.KeptAdvanceRequired(...)`.
3. `Quotation.ApplyProjectPricing` llama `ProjectBillingTerms.Ensure(edit)` junto a `ProjectPlanPricer.Price`, antes de asignar nada, y copia
   los dos valores al `ProjectPricing` nuevo.
4. `ProjectQuotationComposer.PricingOf` devuelve `pricing?.CutDay` y `pricing?.AdvanceRequired ?? false`.

La vista previa usa los mismos pasos, así que da lo mismo. `SetProjectClientView` usa `with` y conserva los dos campos sin tocarlo.

### Aprobada (CA-4)

No necesita código nuevo. Los dos únicos escritores de `ProjectPricing` (`ApplyProjectPricing` y `SetProjectClientView`) exigen `Draft`. Un
PUT bien formado sobre una aprobada responde el 422 `quotation.project.stage_invalid` de hoy. Por eso `ProjectApproval` no copia los campos:
siguen legibles en `ProjectPricing`, igual que `BillingMode`.

### Alternativas descartadas

- **Camino corto: `int? CutDay` en el cuerpo.** Ausente y `null` llegan iguales: o el frontend viejo borra el día, o nadie puede volver al
  último día del mes.
- **Camino corto: `BillingMode` y `Milestones` mirados sólo en el handler o en el endpoint.** El 422 de campo es del validador.
- **Dos columnas nuevas con valor por defecto.** Partiría en dos la foto del precio, que tiene un solo escritor, para datos que nadie
  consulta por SQL. El precedente de un dato opcional dentro de la foto es `ProjectPlan.EstimationTaskId`.
- **Copiar los campos a `ProjectApproval`.** Duplica un dato que ya no puede cambiar.
- **Responder 422 cuando un valor conservado deja de aplicar.** El frontend viejo no muestra el campo: su usuario no podría corregirlo.
- **Mostrar las condiciones en la vista del cliente o el PDF.** El contrato dice que no cambian.

### Precisiones sobre el contrato

El contrato no fija estos puntos. El owner los ve en Code Review.

- **D-1. No hay migración.** El precio vive en `jsonb`. Durante el despliegue, un pod viejo que guarde el precio o la vista del cliente de un
  borrador escribiría la foto sin los campos nuevos. No hay pérdida real si el backend sale antes que el frontend: nadie los manda todavía.
  Una aprobada no corre ese riesgo, porque nadie reescribe su precio.
- **D-2. Un valor conservado que ya no aplica se limpia.** Si el PUT no manda `cutDay` y pasa a `Fixed`, queda en `null`. Si no manda
  `advanceRequired` y quita el hito de aprobación, queda en `false`. Mandarlos de forma explícita en esos casos sí es 422.
- **D-3. `cutDay: null` en `Fixed` se acepta** y no significa nada: en `Fixed` no hay corte. `advanceRequired: false` se acepta siempre.
- **D-4. `advanceRequired: null` conserva,** como ausente: el contrato sólo le da significado a `null` en `cutDay`.
- **D-5. Un `cutDay` que no es entero (`"15"`, `1.5`) es 422 en `cutDay`.** Un `advanceRequired` que no es booleano es el 400 de cuerpo
  ilegible que ya da la API.
- **D-6. En el detalle los campos van dentro de `pricing`,** junto a `billingMode`. Sin `projects.manage` `pricing` sigue en `null`. También
  salen en toda ruta que devuelve el mismo DTO, como `POST …/approve/preview`.
- **D-7. Sin precio guardado** salen `cutDay: null` y `advanceRequired: false`.

## 3. Código a imitar

Rutas bajo `src/Modules/Quotations/` salvo que se diga otra.

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| Propiedad `JsonElement` del cuerpo | `Modules.Quotations.Application/QuotationsDtos.cs` (`OperationCityId`) |
| `ProjectCutDayChoice` | `Modules.Quotations.Application/OperationCityChoices.cs` |
| Ausente conserva, `null` quita, número reemplaza | `src/Modules/Catalog/Modules.Catalog.Application/UpdateTaxRate.cs` |
| Campo opcional en una foto `jsonb` | `Modules.Quotations.Domain/ProjectPlan.cs` (`EstimationTaskId`) |
| `ProjectBillingTerms` | `Modules.Quotations.Domain/ProjectPlanPricer.cs` (función pura, `ArgumentException` como red) |
| Reglas del validador | `Modules.Quotations.Application/ProjectQuotationValidators.cs` (`ProjectPricingValidator`) |
| Prueba del esquema y de ausente, nulo y número | `tests/Modules/Catalog/Modules.Catalog.UnitTests/UpdateTaxRateRequestTests.cs` |
| Prueba de una foto anterior | `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs` (el caso con `StoredPlanJson`) |
| Pruebas HTTP con evidencia | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectPricingApiTests.cs` |

## 4. Reglas del repo que aplican

De `CLAUDE.md`:

- **Validador de FluentValidation para el 422 de campo,** con el mapa `errors`. Ningún status HTTP se arma a mano en un handler.
- **Backend for frontend:** el motivo de una decisión discutible se escribe en el DTO.
- **Aislamiento de tenant, doble capa; 403, nunca 404.** Ya está en la ruta y en `ProjectQuotationAccess.EnsureManagerAsync`: no se toca.
- **El `Up` de una migración nunca borra datos.** Esta tarjeta no lleva migración; si EF pide una, algo se salió del plan: para y avisa.
- **TDD con evidencia literal** de RED y GREEN. El implementador no corre el gate.
- **Mensajes en español colombiano, tuteando.** Los `.cs` se editan con la herramienta de edición, nunca con `Set-Content`.
- **Commits:** conventional commits en inglés, con la línea `Session:` que traiga el encargo.

De `.claude/rules/`:

- `quotations-pos-catalog.md`: `project_plan_pricing` sólo la escribe el agregado, con el conversor `QuotationsDbContext.Jsonb<T>`. La vista
  previa y el guardado comparten `ProjectPricingApplication`. La vista del cliente y el PDF nunca ganan datos internos.
- `build-y-despliegue.md`: pods viejos y nuevos conviven durante el despliegue (D-1). Backend antes que frontend.
- `pruebas-y-entorno-local.md`: la lógica se prueba con unitarias; el host con Postgres, sólo para el HTTP y la base.

Concurrencia: el PUT ya exige `If-Match` (412 y 428) y no cambia. La vista previa sigue sin él.

`tests/ArchitectureTests`: `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey` compara contra
`ValidationErrorKeys.snapshot.txt`, que gana dos líneas. `test-feature.ps1` avisará «Requiere autorización del owner» por tocar esa carpeta:
no frena el merge, pero se nombra en el comentario de cierre.

## 5. Archivos

Crear:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Quotations/Modules.Quotations.Domain/ProjectBillingTerms.cs` | Cuándo valen el día de corte y exigir el anticipo, y qué se conserva |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectCutDayChoice.cs` | Lee `cutDay`: ausente, nulo, entero o ilegible |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectBillingTermsTests.cs` | Pruebas de dominio de las condiciones |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/SaveProjectPricingRequestTests.cs` | Forma del cuerpo y su esquema de OpenAPI |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectPricingTermsApiTests.cs` | Pruebas HTTP contra Postgres, con evidencia |

Modificar:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPricing.cs` | Topes, campos del estado y de la edición, igualdad |
| `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` | `ApplyProjectPricing` valida y copia los dos valores |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectPricingContract.cs` | Los dos campos del cuerpo, con su motivo |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationValidators.cs` | Las dos reglas de `ProjectPricingValidator` |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectPricingApplication.cs` | `ToEdit` resuelve lo ausente con lo guardado |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationDtos.cs` | Los dos campos de `ProjectPlanPricingDto` y su nota BFF |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs` | Llena los dos campos |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | Las dos claves nuevas |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationValidatorsTests.cs` | Casos de los dos campos |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationHandlerTests.cs` | Conservar, reemplazar y limpiar por el handler |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectPricingSupport.cs` | Ayudante `WithTerms` |
| `README.md` | § Cotización de proyecto (precio y plan de pagos): cuerpo del PUT, reglas y persistencia |

`docs/estado.md`, su registro y `docs/glosario.md` no van en la rama.

## 6. Pasos

Dos bloques, un implementador. Cada paso es un commit. Primero la prueba en rojo, después el cambio. Si el fallo esperado es de compilación,
el RED es la salida del build.

### Bloque A: sin contenedores

```powershell
dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests --filter "FullyQualifiedName~<prueba o clase>"
```

1. **Reglas y estado del dominio** (CA-1, CA-2, CA-3, CA-4, CA-6). Pruebas en `ProjectBillingTermsTests`, con `ProjectPricingFixtures` y
   `Edit(...) with { CutDay = …, AdvanceRequired = … }`:
   - `TheCutDayAndTheAdvanceAreStoredWithThePricing`: `Executed`, un hito `Approval` del 20 %, día 15 y anticipo exigido quedan en
     `quotation.ProjectPricing`.
   - `ACutDayOutsideItsRangeOrInFixedBillingIsRejected` (teoría: 0 y 29 en `Executed`, 15 en `Fixed`): `ArgumentException`, y ni la versión
     ni `ProjectPricing` cambian.
   - `AnAdvanceWithoutAnApprovalMilestoneIsRejected`: lo mismo con `AdvanceRequired` y sólo un hito `Closing`.
   - `APricingStoredBeforeTheTermsRequiresNoAdvance`: un JSON literal de `ProjectPricing` sin las dos claves se lee con `CutDay` nulo y
     `AdvanceRequired` falso.
   - `PricingsThatDifferOnlyInATermAreNotEqual`: `Initial` contra `Initial with { CutDay = 15 }` y contra
     `Initial with { AdvanceRequired = true }`.
   - `ChangingTheClientViewKeepsTheTerms`: después de `SetProjectClientView` siguen 15 y verdadero.
   - `AnApprovedQuotationKeepsItsTerms`: se arma con empresa y vigencia, `MarkProjectReady` y `ApproveProject`. Otro `ApplyProjectPricing` con
     día 20 lanza `quotation.project.stage_invalid`, y siguen 15, verdadero y la misma versión.
   - `TheTermsDoNotChangeWhatTheClientSees`: la misma cotización, con la misma lista de hitos, antes y después de guardar las condiciones.
     El JSON de `ProjectPricingFixtures.ClientViewOf(...) with { Version = 0 }` es idéntico, y también `Subtotal`, `TaxAmount` y `Total`.

   Cambio: `ProjectBillingTerms`, `ProjectPricing.cs` y `ApplyProjectPricing`.
2. **Forma del cuerpo** (CA-5). Pruebas en `SaveProjectPricingRequestTests`:
   - `ItsJsonSchemaCanBeExported`: el esquema trae `cutDay` y `advanceRequired`.
   - `AbsentNullAndNumberStayDistinct`: `{}`, `{"cutDay":null}` y `{"cutDay":15}` dan `Undefined`, `Null` y `Number`.
   - `TheCutDayIsReadAsKeepLastDayOrADay`: los tres casos por `ProjectCutDayChoice.TryRead`, y `"15"`, `1.5` y `true` devuelven falso.

   Cambio: `ProjectPricingContract.cs` y `ProjectCutDayChoice`.
3. **422 por campo** (CA-1, CA-2). Pruebas en `ProjectQuotationValidatorsTests`:
   - `ACutDayOutOfItsRulesMarksCutDay` (teoría): `0`, `29`, `-1`, `1.5` y `"15"` en `Executed`, y `15` en `Fixed`. Una sola falla, en `CutDay`.
   - `ACutDayWithAnUnknownBillingModeOnlyMarksBillingMode`: `BillingMode = "Other"` con día 15.
   - `RequiringAnAdvanceWithoutAnApprovalMilestoneMarksAdvanceRequired`: sólo un hito `Closing`, y también sin hitos.
   - `TermsWithinTheirRulesPass` (teoría): 1, 28, nulo y ausente en `Executed`; nulo en `Fixed`; anticipo exigido con un hito `Approval` en
     `Fixed` y en `Executed`; no exigido y sin hitos.

   Cambio: `ProjectPricingValidator`. Después corre `ValidationErrorKeyTests` del proyecto `tests/ArchitectureTests/ArchitectureTests`, que
   falla, y agrega al snapshot estas dos líneas en su orden (la primera antes de `billingMode`, la segunda después):

   ```
   Modules.Quotations.Application.ProjectPricingValidator | . | advanceRequired
   Modules.Quotations.Application.ProjectPricingValidator | . | cutDay
   ```
4. **Conservar, reemplazar y limpiar** (CA-5, CA-3). Pruebas en `ProjectQuotationHandlerTests`, con `NewPricingHandler` y
   `PricingRequest() with { … }`. Afirman sobre `saved.Pricing`:
   - `AnAbsentTermKeepsWhatWasSaved`: guarda 15 y verdadero; un segundo guardado sin los campos devuelve 15 y verdadero.
   - `ANullCutDayGoesBackToTheLastDayOfTheMonth`: tras guardar 15, `cutDay` nulo devuelve nulo y el anticipo sigue exigido.
   - `AKeptCutDayIsClearedWhenTheBillingBecomesFixed`: segundo guardado en `Fixed` sin `cutDay` devuelve nulo, sin error.
   - `AKeptAdvanceIsClearedWithItsMilestone`: segundo guardado en `Fixed` con un solo hito `Closing` del 100 % y sin `advanceRequired`
     devuelve falso, sin error.
   - `AFirstPricingWithoutTermsRequiresNoAdvance`: nulo y falso.

   Cambio: `ToEdit`, `ProjectPlanPricingDto` y `ProjectQuotationComposer`.

Al final del bloque: la clase completa de cada archivo de pruebas tocado, más
`QuotationsDbContextMappingTests.TheModelHasNoChangesPendingAMigration` y
`QuotationsDbContextMappingTests.TheProjectJsonbColumnsKeepTheirTypeAndCompareByContent`.

### Bloque B: integración filtrada por nombre

Antes de correr, comprueba que no haya otro `testhost`. En Windows, con Kiri:

```powershell
dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter "FullyQualifiedName~ProjectPricingTermsApiTests" -e DOCKER_HOST=npipe://./pipe/kiri
```

Ayudante en `ProjectPricingSupport`: `WithTerms(object body, params (string Name, object? Value)[] terms)`. Serializa el cuerpo de `PricingBody`
a un `JsonObject` y le pone sólo los campos dados, para poder omitirlos. Los cuerpos `Executed` llevan un solo hito,
`ProjectPrototype.Milestone("Anticipo", "Approval", null, "Percent", 20m)`. La clase usa `SharedQuotationsHost`, como `ProjectPricingApiTests`.

5. **Guardar, previsualizar y leer** (CA-1, CA-2, CA-6). `TheCutDayAndTheAdvanceTravelInTheSaveThePreviewAndTheDetail`: vista previa, PUT y GET con
   `cutDay` 15 y `advanceRequired` verdadero. Los tres los devuelven, el `pricing` de la vista previa es igual al del guardado, y los totales
   son los de siempre: base 68.000.000, IVA 1.330.000. Deja `projects_quotation_pricing_terms_preview.json`,
   `projects_quotation_pricing_terms_saved.json` y `projects_quotation_pricing_terms_detail.json`.
6. **Los 422** (CA-1, CA-2). En las dos pruebas, el código es `validation.failed`, `errors` sólo trae el campo esperado y la versión no cambia:
   - `ACutDayOutsideItsRulesMarksCutDay`: 29 en `Executed` deja `projects_quotation_pricing_cut_day_out_of_range.json`; 15 en `Fixed` deja
     `projects_quotation_pricing_cut_day_fixed.json`. La vista previa con 29 responde lo mismo.
   - `AnAdvanceWithoutAnApprovalMilestoneMarksAdvanceRequired`: `Fixed` con un hito `Closing` del 100 %. Deja
     `projects_quotation_pricing_advance_without_milestone.json`.
7. **El frontend viejo no los borra** (CA-5). `ABodyWithoutTheTermsKeepsThem`: guarda 15 y verdadero, y repite el PUT sin los campos. Siguen iguales.
   Deja `projects_quotation_pricing_terms_kept.json`.
8. **Cotización anterior** (CA-3). `AQuotationPricedBeforeTheTermsRequiresNoAdvance`: guarda un precio y quita las claves con `ExecuteSqlAsync`
   (`SET project_plan_pricing = project_plan_pricing - 'cutDay' - 'advanceRequired'`). El GET devuelve nulo y falso. Deja
   `projects_quotation_pricing_terms_before.json`.
9. **Aprobada** (CA-4). `AnApprovedQuotationKeepsItsTerms`: guarda 15 y verdadero con `AccountOf(company)` e `InDays(30)`, pasa por `/ready` y
   `/approve`. Un PUT con día 20 responde 422 `quotation.project.stage_invalid`, y el GET sigue en 15, verdadero y la misma versión. Deja
   `projects_quotation_pricing_terms_approved.json` con el PUT rechazado.
10. **Documentación.** Actualiza `README.md` con el cuerpo, las reglas, D-1 y D-2. No lleva prueba.

Los pasos 5 a 9 comprueban por HTTP lo que el bloque A ya construyó y pueden nacer en verde. Dilo así en el reporte, sin fingir un RED.

Al final del bloque corre una vez las clases completas `ProjectPricingTermsApiTests` y `ProjectPricingApiTests`.

Evidencia esperada en `TestResults/evidencia/`, escrita por `ApiEvidence.WriteAsync` a través del parámetro `evidence`:

| Archivo | Prueba |
| --- | --- |
| `projects_quotation_pricing_terms_preview.json` | `TheCutDayAndTheAdvanceTravelInTheSaveThePreviewAndTheDetail` |
| `projects_quotation_pricing_terms_saved.json` | `TheCutDayAndTheAdvanceTravelInTheSaveThePreviewAndTheDetail` |
| `projects_quotation_pricing_terms_detail.json` | `TheCutDayAndTheAdvanceTravelInTheSaveThePreviewAndTheDetail` |
| `projects_quotation_pricing_cut_day_out_of_range.json` | `ACutDayOutsideItsRulesMarksCutDay` |
| `projects_quotation_pricing_cut_day_fixed.json` | `ACutDayOutsideItsRulesMarksCutDay` |
| `projects_quotation_pricing_advance_without_milestone.json` | `AnAdvanceWithoutAnApprovalMilestoneMarksAdvanceRequired` |
| `projects_quotation_pricing_terms_kept.json` | `ABodyWithoutTheTermsKeepsThem` |
| `projects_quotation_pricing_terms_before.json` | `AQuotationPricedBeforeTheTermsRequiresNoAdvance` |
| `projects_quotation_pricing_terms_approved.json` | `AnApprovedQuotationKeepsItsTerms` |

## 7. Atajos prohibidos

La tarjeta no trae atajos aprobados. Los que tienta:

- Declarar `cutDay` como `int?` y tratar ausente y `null` igual.
- Pasar `JsonElement` como parámetro del constructor del record.
- Resolver «ausente conserva» sólo en `SaveProjectPricingHandler`: la vista previa daría otra cosa. Va en `ProjectPricingApplication`.
- Dejar las reglas sólo en el validador, sin la red del dominio, o armar el 422 a mano en el endpoint.
- Olvidar `Equals` y `GetHashCode` de `ProjectPricing`.
- Limpiar en silencio un valor **explícito** que no aplica: eso es 422. Sólo se limpia uno conservado.
- Copiar el snapshot entero desde `ValidationErrorKeys.actual.txt` sin mirar: el diff son dos líneas.
- Crear una migración, aunque salga vacía.
- Cambiar `ProjectClientView`, `quotation.typ` o las rutas públicas.
- Editar pruebas existentes para que pasen. Ninguna debería cambiar de resultado, salvo la del snapshot.
- Adelantar el bloqueo del tablero o el corte mensual.
- Evidencia tomada a mano.
- Datos reales en una captura o un .json: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- La redacción de los comentarios XML y la redacción final de los tres mensajes, sin cambiar lo que dicen y tuteando.
- Los nombres de los ayudantes privados de las pruebas y cómo se reparten los casos de una teoría.
- El orden de las comprobaciones dentro de `ProjectBillingTerms.Ensure`.
- Unir dos pasos seguidos del bloque A en un commit si uno no compila sin el otro.

Lo demás está cerrado. Si algo del código contradice este plan, para y repórtalo en vez de improvisar.
