# 756 - Dejar de aceptar cotizaciones y pedidos de proyecto del modelo viejo (sin plan)

Plan cerrado para implementar. Las líneas citadas son de `develop` en `98c418600`. Tarjeta: <https://trello.com/c/4yza6aBV>.

Rutas cortas: `Q.` = `src/Modules/Quotations/Modules.Quotations.`, `TU` = `tests/Modules/Quotations/Modules.Quotations.UnitTests`,
`TI` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`. «De noviembre» es una cotización `Kind = Project` sin
`ProjectPlan`; «con plan» es la **Cotización de proyecto** del glosario.

## 1. Qué y por qué

Se retira el modelo de noviembre: la cotización de proyecto que se crea por `/quotations` con `kind = Project` y un bloque `project`
con precio, y el pedido que nace de ella. La reemplazó la cotización con plan (`/projects/quotations`).

Criterios de aceptación:

- **CA-1** Ninguna ruta crea ni guarda una cotización de proyecto sin plan.
- **CA-2** Crear, aprobar y enviar una cotización con plan funciona igual que hoy, y abrirla por /quotations/{id} sigue dando `plan_required`.
- **CA-3** Las cotizaciones y los pedidos normales no cambian, salvo los campos retirados.
- **CA-4** No queda código sin uso del modelo de noviembre.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

Pedido literal del owner (2026-12-24, por chat): «para que queremos que acepte modelo viejo ?», «crea las dos tarjetas». Confirmó además
que en producción no hay cotizaciones de proyecto.

### Lo verificado en el código, donde la tarjeta se queda corta

- **`items_not_allowed` e `incomplete` también los lanza el agregado ante una cotización con plan** (`Quotation.EnsureManualLines`,
  `EnsureProjectComplete`), como red detrás de `ProjectPlanGuard`. No se puede borrar esa red: pasa a `plan_required`.
- **`ProjectPlanGuard` deja pasar a las de noviembre**: mira `HasProjectPlan`, no `Kind`. Sin cambiarla, una fila histórica se guardaría como
  normal.
- **También mueren** `pricingMode` en la fila de `GET /quotations` y la sección «Alcance» de noviembre en el PDF (`data.scope`).
- **`project_scope` y `project_pricing_mode` no los usa el plan.** El suyo vive en `project_plan`, `project_plan_pricing` y
  `project_approval`, y el modo, dentro de `project_plan_pricing`. `kind` de cotizaciones **sí** sigue vivo, también en SQL crudo
  (`DeletedVariantLineStore.cs:37`). `kind` de pedidos no lo lee ningún SQL crudo.
- **Fuera del módulo casi nadie lo consume.** `WmsOrderReader` pasa `kind: null`. Copiloto, borrador de la IA, Pipeline, Wholesale, Store,
  Siigo, API externa y eventos no leen `kind` ni `project`. El informe de cotizaciones filtra `project_stage` y no cambia.
- **El frontend visible todavía usa el contrato viejo.** Leído el 2026-12-24 en su `develop` local (`d38655b1e`) y en su `origin/develop`
  (`6500de4a4`): `/projects/quotes` pide `kind=Project`, la ficha del cliente pide `kind=All`, y `quote-edit-draft.ts` manda `project`. No crea
  con `kind = Project` (tarjeta 737). Las tarjetas 754 y 755 no están en esas ramas. Los lectores toleran la ausencia (`quoteKindOf`,
  `readProjectScope`), así que no se rompe, pero esa lista mostraría cotizaciones normales. Ver «Despliegue».

## 2. Diseño

### Contrato, antes y después

Prefijo `/api/v1/tenants/{tenantId}`.

| Dónde | Antes | Después |
| --- | --- | --- |
| `POST /quotations` y `…/preview`, `kind` | `Standard`, `Project` o ausente; otro, 422 en `errors.kind` | `Standard` (sin distinguir mayúsculas) o ausente; `Project`, vacío u otro, `422 validation.failed` en `errors.kind`, con el módulo `projects` prendido o apagado |
| `POST`, `PUT /quotations` y sus vistas previas, `project` | se valida y se aplica | no existe; si llega, se ignora como cualquier campo desconocido |
| `GET /quotations`, `POST /quotations/export`, `kind` | `Standard` por defecto, `Project`, `All` | no existe; si llega, se ignora. Siempre salen las `Standard` |
| `GET /orders`, `POST /orders/export`, `kind` | todos por defecto | no existe; si llega, se ignora. Salen todos |
| Respuestas de cotización y de pedido | `kind`, `project`; la fila de cotizaciones, además `pricingMode` | sin esos campos. El `kind` de cada **línea** (`Physical`, `Service`) se queda |
| `/quotations/{id}` de una con plan | `422 quotation.project.plan_required` | igual |
| `/quotations/{id}` de una de noviembre | se atiende | `422 quotation.project.plan_required` |
| `PUT /orders/{id}` y vista previa sin líneas | admitido en un pedido de proyecto | `422` en `items`, como en cualquier pedido |
| Códigos | `quotation.project.service_invalid`, `.items_not_allowed`, `.incomplete`, `order.project.items_locked` | desaparecen |

### Por capa

**Domain**

- `Quotation.Create` pierde el parámetro `kind` y siempre crea `Standard`. `CreateProjectPlan` llama al constructor privado con
  `QuotationKind.Project`: es el único camino a ese tipo (CA-1).
- `Quotation.EnsureNoProjectPlan()` pasa a rechazar `Kind == QuotationKind.Project`, con el mismo código y mensaje. Reemplaza a
  `EnsureManualLines` (en `AddItem`, `UpdateItemQuantity`, `RemoveItem`) y a `EnsureProjectComplete` (en `EnsureSendable`,
  `EnsureConvertibleToOrder`), en el mismo lugar. `CanBeConvertedToOrder` cambia `!ProjectIsIncomplete` por `Kind != QuotationKind.Project`: para
  una con plan ya daba `false`.
- `Order` pierde `Kind`, `ProjectScope` y `EnsureLinesEditable`. `Order.RequiresShipping` queda sólo por líneas.

**Application**

- `kind` se valida con una regla de FluentValidation compartida, `IsStandardQuotationKind()`, y no en el handler: así el 422 trae el campo.
  Un solo `RuleFor`, para que el snapshot conserve una línea `kind`. Mensajes: con `Project`, «Las cotizaciones de proyecto se crean desde
  Proyectos.»; con otro valor, «El tipo de cotización debe ser Standard.»
- `CreateQuotationHandler`, `PreviewNewQuotationHandler`, `ListQuotationsHandler` y `ExportQuotationsHandler` dejan de recibir `ITenantModules`.
  El 403 del permiso sigue antes del 422.
- `ProjectPlanGuard` usa `Kind` en sus dos sobrecargas; `QuotationHeader` queda en `QuotationHeader(QuotationKind Kind)`.
  `ProjectModuleGuard.EnsureAsync` no cambia, así que con el módulo apagado sigue saliendo `403 tenancy.module_not_enabled`.

**Infrastructure**

- `QuotationRepository.FilteredQuery` conserva `ProjectStage == null` (línea 284) y fija `Kind == QuotationKind.Standard`, el filtro por defecto de
  hoy.
- EF: ver el punto siguiente.
- `quotation.typ` pierde el bloque `data.scope`. La plantilla viaja embebida en el ensamblado con su mapper, así que un pod nunca mezcla versiones.
  Un PDF ya emitido no se regenera.

### Columnas que quedan sin uso

No hay migración, y el snapshot del modelo no se toca. Las cuatro columnas quedan como **propiedades sombra**, con el mismo nombre, tipo y default
que ya tiene `QuotationsDbContextModelSnapshot.cs`:

| Columna | Mapeo nuevo | Qué inserta el código nuevo |
| --- | --- | --- |
| `quotations.project_scope`, `orders.project_scope` | `Property<string?>("ProjectScope")`, `jsonb` | `NULL` (ya es nula) |
| `quotations.project_pricing_mode` | `Property<string?>("ProjectPricingMode")`, `text`, con su `CHECK` | `NULL` (ya es nula) |
| `orders.kind` | `Property<string>("Kind")`, `text`, `IsRequired()`, `HasDefaultValue("Standard")`, con su `CHECK` | nada: es `NOT NULL` y la base pone `Standard` |

- EF no genera un `DropColumn` ahora ni en la próxima migración: modelo y snapshot siguen iguales (`TheModelHasNoChangesPendingAMigration`).
- EF sólo escribe lo modificado: guardar una fila histórica conserva su `project_scope`.
- **Pods viejos durante el rollout:** leen y escriben las mismas columnas. Un pod viejo todavía puede crear una de noviembre; el nuevo responde
  `plan_required` por ella. Por eso el conteo se repite al final.
- Borrar las columnas es otra tarjeta, con decisión del owner. Se anota en «Migraciones de contrato pendientes» de `docs/estado.md` **al mergear**,
  en `develop`, no en esta rama.

### Filas históricas, si las hubiera

| Camino | Qué pasa |
| --- | --- |
| Las quince rutas por id de `/quotations/{id}` (leer, historial, guardar, líneas, enviar, PDF, anular, convertir) | `422 plan_required`, o `403` con el módulo apagado. Nunca se guarda ni da 500 |
| `/projects/quotations/{id}` | `404 quotation.quotation.not_found`, como hoy (`ProjectQuotationLoader`) |
| Lista y Excel de cotizaciones | no sale; el informe de cotizaciones la sigue contando |
| `DELETE /quotations/{id}` | sin cambio: un borrador nunca enviado se elimina de forma lógica |
| Vencimiento automático | sin cambio |
| Pedido `kind = 'Project'` | se atiende como un pedido normal, sin el candado de líneas. Su línea es un servicio, así que `requiresShipping` sigue en `false` |

El mensaje de `plan_required` («úsala desde Proyectos») no es exacto para una de noviembre: allá tampoco se abre. Se acepta porque el conteo previo tiene
que dar cero; un código propio sería conservar el modelo viejo.

### Exportaciones en cola

`export_jobs.filters` es JSON y `ExportJobFilters.Read` ignora los campos desconocidos, así que `Kind` se quita de los dos records. Un trabajo viejo con
`"Kind":"Standard"` o `"All"` sale con las mismas filas, porque no hay proyectos. Con `"Project"` no puede quedar uno en cola si el conteo da cero:
pedirlo ya respondía `*.export.empty`. Un pod viejo que tome un trabajo nuevo lee `Kind` nulo, que es su valor por defecto.

### Qué vive y qué muere

| Vive (por el plan) | Muere |
| --- | --- |
| `QuotationKind`, a archivo propio | `ProjectScope`, `ProjectPhase`, `ProjectItem`, `ProjectServiceLine`, `ProjectScopeLimits` (Domain) |
| `ProjectPricingMode`, a `ProjectPricing.cs` | `Quotation.ProjectScope`, `.ProjectPricingMode`, `.ReplaceProjectScope`, `AssignProjectScope`, `ProjectIsIncomplete`; `QuotationItem.ChangeUnitPrice` |
| `ProjectPricingLimits.MaxPrice`, ahora desde `DocumentAmountLimits.MaxAmount` (mismo valor) | `ProjectScopeRequest`, `ProjectPhaseRequest`, `ProjectItemRequest`, `ProjectScopeDto`, `ProjectPhaseDto`, `ProjectItemDto`, `ProjectScopeRequestValidator`, `QuotationKindNames`, `QuotationKindRules` |
| `SaveProjectScopeRequest`, `SubmitProjectScope`, `ProjectPlanScope*`, `ProjectPlanLimits`: otro modelo, nombre parecido | `ProjectScopeApplication`, `ProjectOrderLines`, `ProjectIgnoredShipping`, `OrderEditsValidation`, `ShippingRequestValidator.Accepts` |
| `ProjectPlanGuard`, `ProjectModuleGuard.EnsureAsync`, `HasProjectPlan` | `ProjectModuleGuard.IsEnabledAsync`, `QuotationKindFilter`, `QuotationListing.ParseKind` y `ApplyModuleAsync`, `OrderListing.ParseKind` |
| `DeletedVariantLineStore` (`q.kind = 'Project'` y `Kind == Standard`): congela la línea del borrador con plan | `QuotationChangeSummary.ProjectChanged` y `QuotationHeaderSnapshot.ProjectScope`. Las filas de historial ya escritas son texto y se siguen leyendo |
| Rama `HasProjectPlan` de `ApplyBillingAccount` y de `UsePriceRounding` | Ramas `ProjectScope is { }` de esos dos métodos y las `isProject` de `QuotationEditsApplication` y de los dos recálculos |
| `QuotationPdfProjectPlan` y el bloque `data.projectPlan` | `QuotationPdfScope`, `QuotationPdfScopePhase`, `QuotationPdfScopeItem` y el bloque `data.scope` |
| `ProjectErrors`, los demás códigos | `ServiceInvalid`, `ItemsNotAllowed`, `Incomplete`, `ItemsLocked`, `ItemsLockedMessage` |

Las plantillas de alcance (`Modules.Projects`) sólo citan el modelo viejo en comentarios. No hay seed que lo use.

### Despliegue

1. Antes: contar en producción, sólo lectura. Los dos deben dar **cero**; si no, se frena y se avisa al owner.

   ```sql
   SELECT count(*) FROM quotations.quotations WHERE kind = 'Project' AND project_stage IS NULL;
   SELECT count(*) FROM quotations.orders WHERE kind = 'Project';
   ```

2. El frontend con las tarjetas 754 y 755 va **antes** que este backend.
3. Al terminar el rollout, cuando no quede un pod viejo, repetir el conteo.

### Decisiones

Decisión tomada: las columnas sin uso quedan como propiedades sombra, sin migración; alternativa: desmapearlas con una migración de `Up` vacío; se deshace con: volver a mapearlas a propiedades del dominio, porque los datos siguen en la base.
Decisión tomada: una cotización de noviembre responde `quotation.project.plan_required` en `/quotations/{id}`, con la guarda por `Kind`; alternativa: un código y un mensaje propios para ella; se deshace con: volver la guarda a `HasProjectPlan` o agregar el código.
Decisión tomada: un pedido histórico de proyecto se atiende como un pedido normal, sin candado de líneas; alternativa: conservar `Order.Kind` y el candado; se deshace con: mapear de nuevo `orders.kind` y restaurar `EnsureLinesEditable`.
Decisión tomada: el bloque `project` que llegue se ignora; alternativa: responder 422 en `project`; se deshace con: declarar el campo en los cuatro cuerpos con una regla `Null()`.
Decisión tomada: el parámetro `kind` de listar y exportar se ignora si llega; alternativa: responder 422 cuando no sea `Standard`; se deshace con: declarar el parámetro y validarlo.
Decisión tomada: se retira también `pricingMode` de la fila de cotizaciones; alternativa: dejarlo siempre en `null`; se deshace con: agregar el campo a `QuotationListItemResponse`.

Por qué se ignora `project`: quien lo manda para crear manda también `kind = Project`, que da 422, y en una cotización de proyecto la guarda responde
antes de aplicar nada. Rechazarlo obligaría a conservar en el contrato un campo del modelo que se retira. El parámetro `kind` sólo filtra lecturas.

### Alternativas descartadas

- **El camino corto: rechazar sólo `kind = Project` al crear y dejar lo demás.** Una fila histórica se seguiría guardando (CA-1) y queda el modelo entero sin
  uso (CA-4).
- **Quitar las propiedades y generar la migración.** EF escribe `DropColumn` en el `Up`, que borra datos y está prohibido.
- **Una migración con el `Up` vacío que saque las columnas del snapshot.** La base tendría columnas que el modelo no conoce, y quien las borre después no
  recibiría ayuda de EF. El precedente del repo son las sombras.
- **Convertir las filas de noviembre a `Standard` o a un plan.** Pisa datos guardados y el owner confirmó que no hay.
- **Aceptar `kind = Project` y crear una normal.** La tarjeta lo prohíbe.

## 3. Código a imitar

- Propiedades sombra: `Q.Infrastructure/Persistence/QuotationsDbContext.cs`, `customer_with_retention` y `party_with_retention` (líneas 195-204 y 897-904).
- Regla de validación compartida: `Q.Application/DocumentAmountRules.cs` (`IsLineQuantity`).
- Guarda en cada handler por id: `Q.Application/GetQuotation.cs`, líneas 25-27.
- Prueba por todas las rutas: `TI/ProjectPlanNovemberRoutesApiTests.cs` (`Routes`, `CallAsync`).
- Sembrar una fila de noviembre por SQL: `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/QuotationsReportProjectPlansApiTests.cs`, líneas 143-150;
  con `QuotationsApiHarness.ExecuteSqlAsync`.
- Un filtro guardado viejo: `TU/QuotationsExportProcessorTests.cs` (`AStoredStatusThatNoLongerExistsIsDefinitive`).
- Mapeo sin base de datos: `TU/QuotationsDbContextMappingTests.cs`.

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` nunca borra datos (no hay migración); TDD con RED y GREEN literales; el implementador no corre el gate; `docs/estado.md` no se toca en la
  rama; un 422 de campo sale del validador; los `.cs` se editan con la herramienta de edición; commits con la línea `Session:` y sin `Co-Authored-By`.
- `.claude/rules/quotations-pos-catalog.md`: guarda de plan después de la del módulo; las de plan no salen en la lista; una columna `jsonb` del proyecto usa
  `Jsonb<T>` (las sombras son texto crudo y no lo usan); cambiar `quotation.typ` no regenera los PDF emitidos.
- `.claude/rules/build-y-despliegue.md` y README «Migraciones con pods viejos y nuevos»: expand/contract; quitar columnas va en otra versión.
- `.claude/rules/sql-entre-modulos.md`: ninguna columna leída por nombre cambia.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre, y `-e DOCKER_HOST=npipe://./pipe/kiri` en Windows.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.39.0/docs/atajos.md`: «Pruebas»; nada de probar que una clase no existe.

## 5. Archivos

Son las únicas rutas permitidas. Un archivo que falte y que el compilador exija se agrega sólo para que compile, y se nombra en el informe.

**Crear**

- `Q.Domain/QuotationKind.cs`: el enum, con su comentario al día.
- `Q.Application/QuotationKindRules.cs`: `IsStandardQuotationKind()`.

**Borrar**

- `Q.Domain/ProjectScope.cs`: el modelo de noviembre (antes, mover los dos enums).
- `Q.Application/ProjectScopeContract.cs`: cuerpo, respuesta y validador del bloque `project`.
- `Q.Application/ProjectScopeApplication.cs`: aplicarlo.
- `Q.Application/ProjectOrderLines.cs`: el candado del pedido.
- `TI/ProjectQuotationsApiTests.cs` y `TI/ProjectOrdersApiTests.cs`: sólo prueban lo retirado; lo vivo se rescata en el paso 2.
- `TU/ProjectScopeTests.cs`, `TU/ProjectScopeContractTests.cs`, `TU/ProjectScopeRequestValidatorTests.cs`, `TU/ProjectOrderLinesTests.cs`: ídem; las reglas de `kind`
  pasan a `CreateQuotationValidatorTests`.

**Modificar, Domain**

- `Q.Domain/Quotation.cs`: `Create` sin `kind`, guarda por `Kind`, fuera el alcance de noviembre.
- `Q.Domain/QuotationItem.cs`: fuera `ChangeUnitPrice`.
- `Q.Domain/Order.cs`: fuera `Kind`, `ProjectScope` y el candado.
- `Q.Domain/ProjectErrors.cs`: fuera cuatro códigos y un mensaje; resumen y `PlanRequired` al día.
- `Q.Domain/ProjectPricing.cs`: recibe `ProjectPricingMode`; `MaxPrice` y el comentario de `ProjectServiceTypeSnapshot`.
- `Q.Domain/ProjectPlan.cs`: el comentario que cita `ProjectScope`.

**Modificar, Application**

- `Q.Application/CreateQuotation.cs`, `PreviewNewQuotation.cs`: regla de `kind`, sin `project` ni módulo.
- `Q.Application/SaveQuotation.cs`, `PreviewQuotation.cs`: sin `project` ni `ProjectIgnoredShipping`.
- `Q.Application/QuotationEdits.cs`: fuera `IQuotationEdits.Project`, su regla y `ProjectIgnoredShipping`.
- `Q.Application/QuotationEditsApplication.cs`: fuera las ramas `isProject`.
- `Q.Application/QuotationDraftBuilder.cs`: `QuotationDraftInput` sin `Kind`; `ResolvedEdits` sin `Project`.
- `Q.Application/QuotationPricingRecalculation.cs`, `OrderPricingRecalculation.cs`: fuera la salida temprana de proyecto.
- `Q.Application/QuotationChangeSummary.cs`: fuera `ProjectChanged` y el campo de la foto.
- `Q.Application/AddQuotationItem.cs`, `BatchUpdateQuotationItems.cs`, `RemoveQuotationItem.cs`, `UpdateQuotationItem.cs`: fuera la llamada a `EnsureManualLines`.
- `Q.Application/ProjectPlanGuard.cs`, `ProjectModuleGuard.cs`: guarda por `Kind`; fuera `IsEnabledAsync`; comentarios al día.
- `Q.Application/IQuotationRepository.cs`, `IOrderRepository.cs`: sin parámetro `kind`, sin `QuotationKindFilter`, `QuotationHeader` de un campo.
- `Q.Application/ListQuotations.cs`, `ExportQuotations.cs`, `QuotationListing.cs`, `QuotationsExportProcessor.cs`: sin `kind`, `pricingMode` ni módulo.
- `Q.Application/ListOrders.cs`, `ExportOrders.cs`, `OrderListing.cs`, `OrdersExportProcessor.cs`: sin `kind`.
- `Q.Application/QuotationsDtos.cs`, `OrdersDtos.cs`: cuerpos y respuestas.
- `Q.Application/QuotationMapping.cs`, `OrderMapping.cs`, `QuotationResponseComposer.cs`, `OrderResponseComposer.cs`: sin esos campos; `isComplete` sin la condición de proyecto.
- `Q.Application/QuotationPdfDocument.cs`, `QuotationPdfDocumentMapper.cs`: fuera `Scope`.
- `Q.Application/AddOrderItems.cs`, `OrderEdits.cs`, `SaveOrderEdits.cs`, `PreviewOrderEdits.cs`: fuera el candado y `OrderEditsValidation`; se valida y después se carga el pedido.
- `Q.Application/ShippingResolver.cs`: fuera `ShippingRequestValidator.Accepts` y la instancia `Rules`.
- `Q.Application/ProjectQuotationLoader.cs`: sólo el comentario, si queda inexacto.

**Modificar, Api, Infrastructure y otros módulos**

- `Q.Api/QuotationEndpoints.cs`, `Q.Api/OrderEndpoints.cs`: parámetros, comandos y filas.
- `Q.Infrastructure/Persistence/QuotationsDbContext.cs`: propiedades sombra; fuera `ConfigureProject` para el alcance; los `CHECK` se quedan.
- `Q.Infrastructure/Persistence/QuotationRepository.cs`, `OrderRepository.cs`: filtros, `FindHeaderAsync` y `FindIdsRequiringShippingAsync` de pedidos.
- `Q.Infrastructure/Pdf/quotation.typ`: fuera el bloque `data.scope`; se conserva el del plan.
- `src/Bootstrapper/WmsOrderReader.cs`: sin `kind: null`.
- `src/Modules/Projects/Modules.Projects.Application/ServiceTypes.cs`, `ProjectTimeEntries.cs`, `src/Modules/Projects/Modules.Projects.Domain/ScopeTemplate.cs`: comentarios que
  citan clases borradas. El de `ScopeTemplate` pasa a `ProjectPlanLimits`.

**Modificar, pruebas**

- `TI/ProjectPlanNovemberRoutesApiTests.cs`: rechazo de `kind`, forma de las respuestas, fila de noviembre por SQL, lista y Excel.
- `TI/ProjectQuotationsMigrationTests.cs`: columnas retiradas; envío en listas con una de plan.
- `TI/ProductDeletionApiTests.cs`: la línea congelada del borrador de proyecto.
- `TI/ProjectQuotationApprovedApiTests.cs`: sin `?kind=All`.
- `TI/QuotationDeleteApiTests.cs`, `TI/QuotationExportApiTests.cs`, `TI/OrderDeleteApiTests.cs`, `TI/OrderExportApiTests.cs`: firmas del repositorio.
- `TU/CreateQuotationValidatorTests.cs`: reglas de `kind`.
- `TU/CreateQuotationHandlerTests.cs`, `TU/PreviewNewQuotationHandlerTests.cs`, `TU/ExportQuotationsHandlerTests.cs`: constructores y filtros guardados.
- `TU/ListQuotationsHandlerTests.cs`: constructor; fuera `ListReportsAProjectQuotationAsCompleteOnlyWithItsPrice` y su ayudante.
- `TU/QuotationsExportProcessorTests.cs`, `TU/OrdersExportProcessorTests.cs`: trabajo viejo con `Kind`.
- `TU/QuotationsTestDoubles.cs`: dobles de los dos repositorios.
- `TU/QuotationTests.cs`, `TU/OrderTests.cs`, `TU/QuotationPricingRecalculationTests.cs`, `TU/QuotationEditsCurrencyChangeTests.cs`: fuera las de noviembre y sus ayudantes.
- `TU/ProjectPlanQuotationTests.cs`: red del agregado; tres pruebas dejan de construir una de noviembre.
- `TU/QuotationsDbContextMappingTests.cs`: sombras; el caso de `ProjectScope` sale de `TheProjectJsonbColumnsKeepTheirTypeAndCompareByContent`.
- `TU/QuotationPdfDocumentMapperTests.cs`, `TU/OrderPdfDocumentMapperTests.cs`, `TU/QuotationTemplateTests.cs`: fuera `Scope`, también en `RootFor`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CopilotDocumentToolsTests.cs`: `QuotationListItemDto` sin `Kind` ni `PricingMode`.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: 81 líneas menos.

**Modificar, documentos**

- `README.md`: viñeta «Pedidos de proyecto» (línea 2221), «Qué es» (7282) y «Las rutas de noviembre no ven estas cotizaciones» (hacia la 7325).
- `.claude/rules/quotations-pos-catalog.md`: viñeta de `ProjectPlanGuard` (215-228) y la de las columnas `jsonb` (300-302).

Sin cambio a propósito: `QuotationsDbContextModelSnapshot.cs`, toda migración, `DeletedVariantLineStore.cs`, `QuotationsReportProjectPlansApiTests.cs` (sigue
cubriendo la fila histórica en el informe) y `docs/estado.md`.

## 6. Pasos

Cada paso es un commit que compila. RED de comportamiento cuando la prueba compila; si no, la salida del build. Los borrados se cubren con el build y las
pruebas vivas.

### Bloque 1: entrada y guardas (CA-1, CA-2)

**Paso 1. `refactor(quotations): reject the November project kind on creation`**

1. Primero, en `TU/CreateQuotationValidatorTests.cs`:
   - `AProjectOrUnknownKindIsAFieldErrorInCreationAndPreview` (`"Project"`, `"project"`, `"Budget"`, `""`, `"1"`): los validadores de crear y de vista previa dan un
     solo error, en `Kind`. `Project` dice «Las cotizaciones de proyecto se crean desde Proyectos.»
   - `AStandardOrAbsentKindIsValid` (`null`, `"Standard"`, `"standard"`).
2. Y en `TI/ProjectPlanNovemberRoutesApiTests.cs`, con JSON crudo:
   - `CreatingWithKindProjectIsRejectedInKindAndCreatesNothing`: `POST /quotations` y `/preview` con `kind: "Project"` y un bloque `project` dan 422 `validation.failed` con
     `errors.kind`; la lista queda vacía; con `projects` apagado, lo mismo y no 403.
   - `AProjectBlockWithoutKindIsIgnored`: `POST` con `project` y sin `kind` da 201 y una cotización sin líneas, igual que sin el bloque.
3. Cambio: `public static IRuleBuilderOptions<T, string?> IsStandardQuotationKind<T>(this IRuleBuilder<T, string?> rule)`, usada con `RuleFor(command => command.Kind)` y sin
   `OverridePropertyName`. Fuera el bloque `project` de los cuatro cuerpos, comandos y validadores, de `IQuotationEdits`, de `QuotationDraftBuilder` y de
   `QuotationEditsApplication`; fuera `ProjectIgnoredShipping`, `ProjectScopeApplication.ApplyAsync` y `ITenantModules` en los dos handlers de creación.
4. Se borran `ProjectQuotationsApiTests`, `ProjectOrdersApiTests`, `ProjectScopeRequestValidatorTests`, `ANovemberProjectQuotationStillSavesAndConverts` y
   `AProjectIgnoresAnUnknownFreightModeWithTheCurrencyChange`; de `ProjectScopeContractTests`, `TheRequestBecomesTheDomainScope`. `TheNovemberListCustomerHistoryAndExcelLeaveOutPlanQuotations` siembra ya su fila de noviembre por SQL.
5. Snapshot: correr `EveryValidatorRuleKeepsItsHttpKey`, que falla y deja `ValidationErrorKeys.actual.txt` en su `bin`; comprobar que la diferencia son sólo las 81 líneas
   de `project` y de `ProjectScopeRequestValidator`, y copiarlo encima conservando el salto de línea.

**Paso 2. `fix(quotations): answer plan_required for any project quotation by id`**

1. Primero, en `TI/ProjectPlanNovemberRoutesApiTests.cs`: `ANovemberRowIsNotServedNorChangedByAnyGuardedRoute`. Crea una cotización normal con una línea, la vuelve de noviembre con
   `UPDATE … SET kind = 'Project', project_pricing_mode = 'Global', project_scope = …`, y recorre `Routes` dentro de una sola prueba (`CallAsync` recibe el id). Todas dan
   `422 quotation.project.plan_required`; al final, `version`, `status`, `project_scope` y sus líneas no cambiaron y no hay pedido. RED: hoy `get` responde 200.
2. En `TU/ProjectPlanQuotationTests.cs`: `APlanQuotationRejectsManualLinesSendingAndConversion`. `AddItem`, `UpdateItemQuantity`, `RemoveItem`, `EnsureSendable` y
   `EnsureConvertibleToOrder` lanzan `ProjectErrors.PlanRequired`, y `CanBeConvertedToOrder` es `false`. RED: hoy lanzan `ItemsNotAllowed` e `Incomplete`.
3. Cambio: `EnsureNoProjectPlan` por `Kind`, en lugar de `EnsureManualLines` y `EnsureProjectComplete`; `ProjectPlanGuard`; `QuotationHeader`; fuera las cuatro llamadas a
   `ProjectScopeApplication.EnsureManualLines` y los códigos `ServiceInvalid`, `ItemsNotAllowed` e `Incomplete`.
4. `EnsureNoProjectPlanRejectsOnlyPlanQuotations` queda con la estándar y la de plan; `ThePlanTransitionsNeedAPlan` y `ASendWithoutAPlanIsPlanRequired` usan una estándar.
5. Desde aquí una de noviembre no se envía ni se convierte, así que se ajustan en este commit las pruebas que lo hacían: se borran `ManualLinesAreRejectedOnAProject`,
   `AProjectWithoutItsScopeOrItsLineIsIncomplete` y `SendingOrConvertingAnIncompleteProjectSaysIncomplete` (`QuotationTests`), las tres de pedidos de proyecto de `OrderTests` y
   `ProjectOrderLinesTests`. En `ProjectQuotationsMigrationTests`, `AProjectScopeRoundTripsThroughJsonb` queda sólo con la cotización, y `AProjectNeverRequiresShippingInTheListQueries`
   usa una cotización de `CreateProjectPlan` y, en pedidos, uno con línea física y otro con línea de servicio.
6. Rescate en `TI/ProductDeletionApiTests.cs`: `DeletingAProductKeepsAndFreezesTheLineOfAProjectDraft`. Un borrador con línea, marcado por SQL con `kind = 'Project'` y
   `project_stage = 'Pricing'`, conserva la línea con `product_code` y `product_name` al borrar el producto. Protege código vivo: nace en verde, y se comprueba quitando un
   momento `OR q.kind = 'Project'`.

### Bloque 2: salidas y filtros (CA-3)

**Paso 3. `refactor(quotations): drop kind and project from the responses`**

1. Primero, en `TI/ProjectPlanNovemberRoutesApiTests.cs`: `StandardResponsesCarryNeitherKindNorProject`. Con una cotización normal convertida, el objeto raíz del detalle de la
   cotización, su fila, `order` del detalle del pedido y su fila no tienen `kind`, `project` ni `pricingMode`; cada línea **sí** conserva `kind`.
2. Cambio: DTO, mapeos, compositores y filas; `isComplete` queda en líneas, vigencia y cuenta.
3. PDF: fuera `Scope`, sus tres records, `ScopeFor` y el bloque `data.scope`. Guardan lo vivo `EveryFieldTheTemplateReadsExistsInThePayload` y
   `APlanPrintsPhasesMilestonesSupportAndAssumptions`. Se borran las dos pruebas de plantilla y las dos de mapeo del alcance de noviembre; que el texto del tenant no se evalúe
   ya lo cubre `TheTemplateNeverEvaluatesTheTextOfAProjectPlan`.

**Paso 4. `refactor(quotations): drop the kind filter from lists and exports`**

1. Primero:
   - En `TI/ProjectPlanNovemberRoutesApiTests.cs`, `TheNovemberListCustomerHistoryAndExcelLeaveOutPlanQuotations` pasa a afirmar que sin `kind`, con `?kind=Project`, `?kind=All` y
     `?kind=Other` sale sólo la estándar: ni la de plan ni la de noviembre. Lo mismo el Excel. RED: hoy `Project` y `All` traen la de noviembre y `Other` da 422.
   - En `TU/QuotationsExportProcessorTests.cs` y `TU/OrdersExportProcessorTests.cs`, `AnOldJobWithAStoredKindStillRuns` (`"All"`, `"Project"`, `"Other"`): un trabajo con ese `Kind` en
     el JSON crudo termina con sus filas. RED: hoy `"Other"` es `ExportJobDefinitiveException`.
2. Cambio: endpoints, consultas, comandos, records de filtros, `QuotationListing`, `OrderListing`, los dos repositorios y sus interfaces (en pedidos: `SearchAsync`,
   `CountAwaitingWholesaleApprovalAsync`, `AnyForExportAsync`, `ListForExportAsync`), `WmsOrderReader`, dobles y firmas en pruebas. Fuera `QuotationKindFilter`, `IsEnabledAsync` e
   `ITenantModules` de listar y exportar.

### Bloque 3: agregados, columnas y documentos (CA-3, CA-4)

**Paso 5. `refactor(quotations): retire the project order`**

1. Primero, en `TU/QuotationsDbContextMappingTests.cs`: `TheRetiredOrderColumnsStayAsShadowProperties`. En `Order`, `Kind` (`kind`, `text`, no nula, default `Standard`) y
   `ProjectScope` (`project_scope`, `jsonb`, nula) son `IsShadowProperty()`. RED: hoy son del dominio. `TheModelHasNoChangesPendingAMigration` tiene que seguir en verde.
2. Cambio: `Order` y su mapeo; fuera `ProjectOrderLines`, `EnsureLinesEditable`, `ItemsLocked`, la salida temprana del recálculo, `keepsProjectLine`, `OrderEditsValidation` y
   `ShippingRequestValidator.Accepts`. `SaveOrderEdits` y `PreviewOrderEdits` llaman `validator.ValidateAndThrowAsync` y después cargan el pedido. La regla de `Items` conserva clave y
   mensaje. `FindIdsRequiringShippingAsync` de pedidos queda sólo por líneas.
3. Vivas que lo cubren: `SaveOrderEditsValidatorTests`, `SaveOrderEditsGiftTests`, `OrderEditsApiTests` y `LineKindApiTests`.

**Paso 6. `refactor(quotations): retire the November project scope`**

1. Primero, en `TU/QuotationsDbContextMappingTests.cs`: `TheRetiredQuotationColumnsStayAsShadowProperties`, para `ProjectScope` y `ProjectPricingMode`, los dos nulos.
2. En `TI/ProjectQuotationsMigrationTests.cs`, `TheRetiredProjectColumnsAreKeptAndNeverWritten` reemplaza a `AProjectScopeRoundTripsThroughJsonb`: una cotización y un pedido sembrados por
   SQL con valores en las cuatro columnas se cargan con rastreo, se cambian (`Delete` en la cotización, `UpdateNotes` en el pedido) y se guardan: las columnas quedan idénticas. Una cotización
   y un pedido nuevos insertados por el `DbContext` quedan en `Standard` y con lo demás en `NULL`.
   Es la red de los datos guardados: puede nacer en verde, y entonces la evidencia RED del paso es la de mapeo.
3. `APlanQuotationRoundTripsThroughTheDbContext` pierde los dos `Assert.Null` de las propiedades retiradas.
4. Cambio: mover `QuotationKind` y `ProjectPricingMode`; borrar `ProjectScope.cs`, `ProjectScopeContract.cs` y `ProjectScopeApplication.cs`; limpiar `Quotation`, `QuotationItem`,
   `QuotationPricingRecalculation` y `QuotationChangeSummary`; `Create` sin `kind`. El cambio de moneda de una normal sigue escribiendo «con los precios de todas las líneas revalorizados».
5. En `TU/QuotationTests.cs` se conserva `AQuotationIsStandardByDefault`; el resto de la sección de proyectos se borra. Vivas que cubren el plan (CA-2): `ProjectPlanQuotationTests`,
   `ProjectPlanLinesTests` y las integraciones de `/projects/quotations`, sin tocar sus afirmaciones.

**Paso 7. `docs(quotations): describe the retired November project model`**

README y regla: sin `kind` ni `project`; la guarda rechaza por `Kind`, y las columnas sombra con su porqué. Al final, este grep no devuelve nada en `src` ni `tests`, fuera de `Migrations/` y de los
nombres de las propiedades sombra:
`ProjectScopeRequest|ProjectScopeDto|ProjectScopeLimits|ReplaceProjectScope|ProjectOrderLines|QuotationKindFilter|items_not_allowed|items_locked|project\.incomplete|project\.service_invalid`.
`SaveProjectScopeRequest` es del plan y sí aparece.

Cierre: build de `src/Api`, unitarias de Quotations, Bootstrapper y Projects, `ArchitectureTests`, y las clases de integración tocadas una vez por bloque.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 2, 6 |
| CA-2 | 2, 3, 6 |
| CA-3 | 3, 4, 5, 6 |
| CA-4 | 1 a 7 |

## 7. Atajos prohibidos

- Generar una migración, vaciarle el `Up` a mano o editar el snapshot del modelo. Si `TheModelHasNoChangesPendingAMigration` falla, está mal el mapeo.
- Convertir en silencio `kind = Project` en `Standard`, o validar `kind` en el endpoint o el handler.
- Borrar la red del agregado (`EnsureManualLines`, `EnsureProjectComplete`) sin poner `EnsureNoProjectPlan` en su lugar.
- Quitar `ProjectStage == null` de la lista, `QuotationKind.Project`, o `q.kind = 'Project'` de `DeletedVariantLineStore`.
- Dejar el modelo viejo como `[Obsolete]`, comentado, o con campos siempre en `null`.
- Conservar un `Create(..., kind)` público, o fijar `Kind` por reflexión, sólo para armar una de noviembre en pruebas: se siembra por SQL.
- Copiar el snapshot de claves sin revisar que sólo salgan las 81 líneas.
- Cambiar una prueba del plan para que pase, o escribir una que compruebe que una clase no existe.

## 8. Lo que queda al criterio del implementador

- El nombre interno de los ayudantes de prueba y cómo siembran la fila de noviembre, siempre por SQL.
- El orden de los parámetros que quedan en los records, sin reordenar los que ya había.
- Quitar el calificador `Domain.` donde ya no haga falta en `Quotation.cs`.
- La redacción exacta de comentarios, README y regla, en español y tuteando.
- Si el mapeo de las sombras se escribe en línea o en un ayudante compartido por `project_scope`.
