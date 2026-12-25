# 777 - Cotizaciones de proyecto: total, envío, vigencia, atraso y búsqueda por cliente en la lista

Plan cerrado para implementar. Las líneas citadas son de `develop` en `fcd4191b9`. Tarjeta: <https://trello.com/c/3d79rhsH>.
Rama: `feat/project-quotation-list-777`.

Rutas cortas: `Q.` = `src/Modules/Quotations/Modules.Quotations.`, `TU` = `tests/Modules/Quotations/Modules.Quotations.UnitTests`,
`TI` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`.

Risk: medio. Cambia el contrato de una lectura (sólo suma) y agrega una columna generada, cuya migración reescribe
`quotations.quotations` con la tabla bloqueada. No cambia permisos ni escrituras, y ningún `Up` borra datos.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> La lista de cotizaciones de proyecto no dice cuánto vale cada una, cuándo se envió ni si está vencida. Hoy
> `ProjectQuotationListItemDto` no trae total, envío ni vigencia; la búsqueda mira número y nombre del proyecto, pero no el cliente, y
> el orden es fijo por creación.

Contrato propuesto en la tarjeta (lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):

> - `GET /api/v1/tenants/{tenantId}/projects/quotations` — ya existe, cambia. Permiso y campos actuales no cambian.
> - Campos nuevos por fila:
>   - `total`: `{ amount, currency } | null`. Nulo sin precio guardado o sin `projects.manage`.
>   - `sentAt`: instante o nulo si no se ha enviado.
>   - `validUntil`: fecha o nulo.
>   - `overdue`: `true` si pasó la fecha prometida y la cotización no se ha enviado, aprobado ni anulado.
>   - `expired`: `true` si está enviada y pasó su vigencia.
> - `search` también encuentra por nombre del cliente.
> - `sort` nuevo y opcional: `created` (por defecto, como hoy), `promised` y `validUntil`; los nulos van al final. Un valor desconocido
>   da 422 en `sort`.
> - `overdue` y `expired` se deciden con la zona horaria del tenant.

Criterios de aceptación:

- **CA-1** Una cotización enviada nunca sale con `overdue`.
- **CA-2** Un miembro sin `projects.manage` recibe `total: null`.
- **CA-3** Los totales salen en la misma consulta de la página, sin una consulta por fila.
- **CA-4** La paginación es estable con cualquier orden (desempate por id).

Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesa `3-cotizacion`
Necesidad: https://trello.com/c/8WD1W2Sy (rebanada 5 de 8)
Evidencia: ninguna

Habilita <https://trello.com/c/Z8OEJZqy>. Fuera de esta rebanada: la respuesta del cliente (792) y el seguimiento (796).

## 2. Diseño

Términos: ninguno.

### 2.1 Lo verificado en el código

- **Total.** `SearchProjectPlansAsync` ya trae el agregado con `project_plan`, `project_plan_pricing`, `project_approval`, la moneda y la
  cuenta de cobro: el total se calcula en memoria, sin otra consulta. El detalle lo arma con `ProjectPricingTotals.Of` (desde el plan) y,
  si está aprobada, con `ProjectClientViews.FrozenTotals`. La columna `quotations.total` puede quedar vieja: devolver a estimación y
  cambiar el alcance no rehace las líneas hasta el siguiente precio o «lista».
- **Precio guardado.** `ProjectPricing != null` no basta: `SetProjectClientView` lo crea con `ProjectPricing.Initial`, sin ningún precio.
- **Envío.** `SentAt` lo escribe `SendProject` en cada envío y reenvío. Si el proveedor rechaza el correo, `RevertProjectSend` devuelve
  `Status` y `SentAt` a lo que había: `Draft` y nulo en el primer envío, `Sent` y la fecha anterior en un reenvío. Ninguna otra
  transición vuelve a `Draft`, así que `Draft` equivale a «no se ha enviado, aprobado ni anulado».
- **Vencimiento.** `QuotationExpirationProcessor` sí toma las de proyecto: pasa de `Sent` a `Expired` cuando `ValidUntil` es anterior a
  «hoy» del tenant. Entre la medianoche y el barrido la fila sigue en `Sent`. El día de la vigencia todavía vale.
- **Fecha prometida.** Sólo existe dentro del `jsonb` `project_plan` (`promisedOn`, camelCase, `yyyy-MM-dd`); no tiene columna.
  `ValidUntil` sí la tiene (`valid_until`).
- **«Hoy».** `ITenantClock.GetAsync(tenantId, ct)` da un `TenantCalendar` con `Today` en la zona del tenant y no cae a UTC.
- **Cliente.** El módulo no lee tablas de Customers: el NIT y el CUC se resuelven a ids por `IQuotationCustomerLookup` y se filtra por
  `ClientId`. `ICustomerRepository.FindIdsByNameAsync(tenantId, term, cap, ct)` ya busca por nombre (ILIKE escapado, índice
  `IX_customers_name_trgm`).
- **Composer.** `ComposeRowsAsync` no consulta por fila: una llamada a clientes, una a asesores y una a roles por página.
- **Orden de hoy.** `CreatedAt` descendente y `QuotationNumber` descendente, con índice `IX_quotations_tenant_created_at_number`.

### 2.2 Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `Quotation.HasProjectPrice()` | Domain, consulta pura | Hay precio escrito de los que suman: global o fase según el modo, soporte o valor de ítem |
| `Quotation.IsProjectOverdue(DateOnly today)` | Domain, consulta pura | `Status == Draft` y `ProjectPlan.PromisedOn < today` |
| `Quotation.IsPastValidity(DateOnly today)` | Domain, consulta pura | `Status == Expired`, o `Sent` con `ValidUntil < today` |
| `ProjectPricingTotals.Of(Quotation)` | Application, `internal static` | El único cálculo del total: el del plan, o el congelado si está aprobada |
| `ProjectQuotationSort` | Application, enum | `Created`, `Promised`, `ValidUntil` |
| `ProjectQuotationAmountDto` | Application, DTO | `Amount` y `Currency` |
| `IQuotationCustomerLookup.SearchIdsByNameAsync` | Puerto en Application, adaptador en Bootstrapper | Término a ids de cliente, reutilizando `FindIdsByNameAsync` |
| `SearchProjectPlansAsync` (cambia) | Puerto en Application, EF en Infrastructure | Recibe los ids de cliente y el orden |
| `quotations.project_promised_on` | Infrastructure, propiedad sombra generada | Permite ordenar por fecha prometida |
| `ListProjectQuotationsHandler` (cambia) | Application | Interpreta `sort`, resuelve los clientes y pide «hoy» |

Firmas:

```csharp
// Q.Domain/Quotation.cs — métodos, no propiedades: EF no los mapea y no hace falta Ignore
public bool HasProjectPrice();
public bool IsProjectOverdue(DateOnly today);
public bool IsPastValidity(DateOnly today);

// Q.Application
public enum ProjectQuotationSort { Created, Promised, ValidUntil }
public sealed record ProjectQuotationAmountDto(decimal Amount, string Currency);

public sealed record ListProjectQuotationsQuery(
    Guid TenantId, string? Search, string? Stage, string? Status, Guid? LeadMemberId, string? Sort, int Page, int PageSize)
    : IQuery<ProjectQuotationPage>;

Task<IReadOnlySet<Guid>> SearchIdsByNameAsync(Guid tenantId, string term, CancellationToken cancellationToken);

Task<(IReadOnlyList<Quotation> Items, int Total)> SearchProjectPlansAsync(
    Guid tenantId, string? search, IReadOnlyCollection<Guid>? searchClientIds, ProjectQuotationStage? stage,
    QuotationStatus? status, MemberId? leadId, ProjectQuotationSort sort, int page, int pageSize, CancellationToken cancellationToken);

public Task<IReadOnlyList<ProjectQuotationListItemDto>> ComposeRowsAsync(
    Guid tenantId, IReadOnlyList<Quotation> quotations, DateOnly today, CancellationToken cancellationToken);

internal static ProjectTotalsFacts Of(Quotation quotation); // sobrecarga en ProjectPricingTotals
```

`ProjectQuotationListItemDto` suma al final, después de `Version`: `ProjectQuotationAmountDto? Total`, `DateTimeOffset? SentAt`,
`DateOnly? ValidUntil`, `bool Overdue`, `bool Expired`. Su `<summary>` dice por qué `overdue` y `expired` viajan resueltos (nota BFF:
la pantalla no conoce la zona del tenant ni sabe si el barrido ya corrió).

### 2.3 Cuánto vale cada fila

`total.amount` es el mismo número que `pricing.totals.total` del detalle: base más IVA, sin retenciones y sin fases opcionales; una
aprobada suma las opcionales aceptadas, desde lo congelado. `total.currency` es `Quotation.Currency`. Es nulo si
`ProjectQuotationAccess.CanSeePricing` es falso o si `HasProjectPrice()` es falso.

El detalle, la vista del cliente y la fila llaman la misma sobrecarga nueva; así desaparecen las dos copias de «totales, y si hay
aprobación los congelados» (`ProjectQuotationComposer.TotalsOf` y `ProjectClientView.Build`).

### 2.4 `overdue` y `expired` por estado

| Estado | `overdue` | `expired` |
| --- | --- | --- |
| `Draft` | `promisedOn < hoy` (nulo es `false`) | `false` |
| `Sent` | `false` | `validUntil < hoy` (nulo es `false`) |
| `Expired` | `false` (sí se envió) | `true` |
| `Approved`, `Voided`, `Converted` | `false` | `false` |

El mismo día de la fecha prometida o de la vigencia todavía no cuenta. `EnsureStillValidAsync` (`PublicProjectApproval.cs`) pasa a usar
`IsPastValidity`, para que la lista y el enlace del cliente no tengan dos reglas; una `Expired` ya respondía el mismo 409 cerrado.

`sentAt` es el último envío y se conserva al anular, aprobar o vencer. Mientras el correo está saliendo, la fila puede verse enviada un
instante y volver atrás si el proveedor lo rechaza; el detalle ya se comporta así.

### 2.5 Búsqueda y orden

Con `search` no vacío, el handler resuelve los ids y el repositorio filtra `número ILIKE, nombre ILIKE o ClientId en ids`. Sin término no
se consulta a Customers. El adaptador recorta el término, devuelve vacío si queda en blanco y pasa `int.MaxValue` como tope: un tope
menor dejaría fuera cotizaciones sin avisar, y los filtros por NIT y CUC tampoco lo tienen.

| `sort` | Orden |
| --- | --- |
| ausente, vacío o `created` | `CreatedAt` desc, `QuotationNumber` desc (igual que hoy) |
| `promised` | sin fecha al final, fecha prometida asc, `Id` asc |
| `validUntil` | sin fecha al final, vigencia asc, `Id` asc |

El valor se interpreta con `ParseName<ProjectQuotationSort>(query.Sort, "sort")`, el mismo de `stage` y `status`: no distingue mayúsculas,
rechaza números y da `422 validation.failed` con `errors.sort`.

### 2.6 La columna generada y su migración

`AddQuotationPromisedOn` agrega `project_promised_on text NULL GENERATED ALWAYS AS (project_plan ->> 'promisedOn') STORED`. Es `text`
porque convertir a `date` no es inmutable en Postgres y no se admite en una columna generada; el formato ISO ordena igual que la fecha.
Va como propiedad sombra con `HasComputedColumnSql(..., stored: true)`; su nombre es una constante del `DbContext`. La fila sigue
leyendo `plan.PromisedOn`: la columna sólo ordena.

- **Aditiva, expand/contract.** Un pod viejo la ignora y, como la calcula la base, lo que él escriba también queda bien ordenado. El `Up`
  no trae `UPDATE`, `DELETE`, `TRUNCATE` ni `DROP`; el `Down` quita la columna.
- **Costo.** Agregar una columna generada y almacenada reescribe la tabla con `ACCESS EXCLUSIVE`: mientras dura, las lecturas y escrituras
  de cotizaciones esperan. El tamaño de la tabla en producción no se midió; el comentario de cierre lo dice.
- **Sin índice nuevo.** El filtro por tenant ya usa índice, y lo que se ordena son las cotizaciones de proyecto de un tenant.

### 2.7 Desviaciones del contrato

1. **`created` desempata por número, no por id.** El contrato pide «como hoy» y hoy es el número. `IX_quotations_tenant_number` lo hace
   único por tenant, así que el orden es total y la paginación estable (CA-4), y se conserva el índice que ya lo sirve. `promised` y
   `validUntil` sí desempatan por id.
2. **`expired` también es `true` con el estado `Expired`.** El contrato dice «enviada y pasó su vigencia», y eso es lo que el barrido
   convierte en `Expired`. Con sólo `Sent`, la marca se apagaría sola al correr el barrido.

### 2.8 Decisiones tomadas

Decisión tomada: `total` es el total del detalle (con IVA, sin opcionales no aceptadas), calculado desde el plan; alternativa: la columna `quotations.total`, que queda vieja al devolver a estimación; se deshace con: cambiar la fuente en `ComposeRowsAsync`.

Decisión tomada: hay precio guardado si alguien escribió uno de los que suman al total (el global en `Global` o el de alguna fase en `PerPhase` y, en cualquier modo, el del soporte o el valor de un ítem: `ProjectPlanLines` suma esos dos solos), así que haber guardado sólo la vista del cliente, o un precio en blanco, da `total: null`; alternativa: `ProjectPricing != null`, que mostraría 0; se deshace con: cambiar `HasProjectPrice`.

Decisión tomada: `promised` y `validUntil` ordenan ascendente, lo más urgente primero, sin parámetro de sentido; alternativa: descendente o un `sortDirection`; se deshace con: cambiar dos `OrderBy` del repositorio.

Decisión tomada: la fecha prometida se ordena por una columna generada por la base; alternativa: un espejo escrito por el agregado, como `project_name`, que exige un `UPDATE` de relleno y queda viejo si un pod anterior guarda durante el despliegue; se deshace con: el `Down`, que quita una columna derivada sin perder datos.

Decisión tomada: la búsqueda mira `Customer.Name`, el mismo nombre que pinta la fila; alternativa: también la razón social, que traería filas sin coincidencia visible; se deshace con: ampliar el método del adaptador.

Decisión tomada: se reutiliza `FindIdsByNameAsync` sin tope efectivo; alternativa: un método nuevo gemelo de `SearchIdsByCucAsync` en `ICustomerRepository`, que duplica la consulta; se deshace con: cambiar una línea del adaptador.

### 2.9 Descartadas

- **Camino corto:** ordenar y buscar en memoria sobre la página, o traer todas las cotizaciones del tenant. Rompe la paginación y el total.
- `JOIN` por SQL crudo a `customers.customers`: cruza el límite entre módulos cuando ya existe el puerto.
- Ordenar con `FromSql` sobre `project_plan ->> 'promisedOn'`: evita la migración, pero obliga a repetir en SQL los filtros.
- Calcular el atraso en el frontend: no conoce la zona del tenant ni el estado del barrido.
- Inyectar `ITenantClock` en el composer: lo usan muchos otros casos de uso que no necesitan «hoy». Lo pide el handler, como
  `ListQuotationsHandler`.

### 2.10 Lo que no cambia

Permisos, módulo, otros endpoints, eventos, auditoría, historial y versiones. Quien tiene `projects.read` ya ve `clientName` en la fila,
así que buscar por ese nombre no le muestra nada nuevo. El aislamiento es el de hoy: política, handler y `tenantId` en cada consulta.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| Consultas puras del agregado | `Q.Domain/Quotation.cs` (`ProjectPricingGaps`, `AllocateProjectMilestones`) |
| Total del plan y congelado | `Q.Application/ProjectPricingTotals.cs`, `Q.Application/ProjectClientViews.cs` |
| Resolver un texto a ids de cliente | `Q.Application/ListQuotations.cs`, `Q.Application/QuotationListing.cs` (`ResolveClientIdsByNitAsync`) |
| Método del adaptador | `src/Bootstrapper/QuotationCustomerLookup.cs` (`SearchIdsByCucAsync`) |
| `ITenantClock` en un handler de lista | `Q.Application/ListQuotations.cs` |
| Interpretar `sort` con su 422 | `Q.Application/ListProjectQuotations.cs` (`ParseName`) |
| Columna generada como propiedad sombra | `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogDbContext.cs` (`PriceListNormalizedName`) y su uso en `PriceListRepository.cs` |
| Prueba de migración | `TI/ProjectQuotationsMigrationTests.cs` (`TheEstimationTaskMigrationOnlyAddsANullableColumn`) |
| Contador de comandos SQL | `TI/OrderRepositorySplitQueryTests.cs` (`CommandCounter`) |
| Pruebas HTTP de la lista | `TI/ProjectQuotationPlanApiTests.cs` (`TheListFiltersBySearchStageStatusAndLead`) |
| Cotización lista, enviada y con otra vigencia | `TI/ProjectPricingSupport.cs` (`ReadyAsync`), `TI/SendProjectQuotationApiTests.cs` (`SetClientEmailAsync`, `SentAsync`), `TI/PublicProjectApprovalApiTests.cs` (`SetValidUntilAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; el `Up` nunca borra datos; aislamiento de tenant; APIs como backend for frontend con el motivo
  en el DTO; editar los `.cs` con la herramienta de edición; el implementador no corre el gate; `docs/estado.md` sólo se toca en `develop`.
- `.claude/rules/quotations-pos-catalog.md`: el precio vive en `project_plan_pricing`; una aprobada no se recalcula; renombrar un campo
  del plan compila y rompe lo que lee el `jsonb` por nombre (aquí, `promisedOn`).
- `.claude/rules/projects.md`: se lee antes de tocar el módulo; esta tarjeta no cambia nada de Projects.
- `.claude/rules/sql-entre-modulos.md`: no se agrega SQL crudo entre módulos.
- `.claude/rules/build-y-despliegue.md`: expand/contract; el handoff dice que la migración es aditiva.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica va en unitarias; host compartido; Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`
  antes de cualquier `--`.

## 5. Archivos

**Modificar en `src`**

- `Q.Domain/Quotation.cs`: los tres métodos nuevos.
- `Q.Application/ProjectPricingTotals.cs`: la sobrecarga `Of(Quotation)`.
- `Q.Application/ProjectClientView.cs`: usa la sobrecarga.
- `Q.Application/ProjectQuotationComposer.cs`: `TotalsOf` usa la sobrecarga; `ComposeRowsAsync` recibe `today` y llena los campos.
- `Q.Application/ProjectQuotationDtos.cs`: cinco campos en la fila y `ProjectQuotationAmountDto`.
- `Q.Application/ListProjectQuotations.cs`: `Sort` en la consulta; el handler recibe `IQuotationCustomerLookup` e `ITenantClock`; el
  `<summary>` deja de decir que el orden es fijo.
- `Q.Application/IQuotationRepository.cs`: firma y documentación de `SearchProjectPlansAsync`.
- `Q.Application/IQuotationCustomerLookup.cs`: `SearchIdsByNameAsync`.
- `Q.Application/PublicProjectApproval.cs`: `EnsureStillValidAsync` usa `IsPastValidity`.
- `Q.Infrastructure/Persistence/QuotationRepository.cs`: búsqueda por ids de cliente y los tres órdenes.
- `Q.Infrastructure/Persistence/QuotationsDbContext.cs`: constante y propiedad sombra generada, en `ConfigureProjectPlan`.
- `Q.Infrastructure/Persistence/Migrations/QuotationsDbContextModelSnapshot.cs`: regenerado por `dotnet ef`, nunca a mano.
- `Q.Api/ProjectQuotationEndpoints.cs`: parámetro `string? sort = null` en `ListAsync`.
- `src/Bootstrapper/QuotationCustomerLookup.cs`: implementa `SearchIdsByNameAsync`.

**Crear en `src`**

- `Q.Application/ProjectQuotationSort.cs`: el enum, con el sentido de cada orden documentado.
- `Q.Infrastructure/Persistence/Migrations/<fecha>_AddQuotationPromisedOn.cs` y su `.Designer.cs`: la columna generada.

**Modificar en pruebas**

- `TU/QuotationsTestDoubles.cs` (dobles que rompe el cambio de interfaz): `StubQuotationCustomerLookup` gana `IdsByName`;
  `StubQuotationRepository` y `StubQuotationListRepository` cambian la firma, y el segundo devuelve sus cotizaciones en vez de una lista
  vacía. `StoreOrderGatewayTests` usa `ThrowingProxy` y no cambia.
- `TU/ProjectPlanQuotationTests.cs`: las reglas del dominio.
- `TU/ProjectQuotationHandlerTests.cs`: la fila, la zona horaria y el `sort` inválido.
- `TI/QuotationDeleteApiTests.cs` (461 y 469): los dos llamados a `SearchProjectPlansAsync`.
- `TI/ProjectQuotationsMigrationTests.cs`: la prueba de la migración.
- `TI/ProjectQuotationPlanApiTests.cs`: `sort` inválido en el ciclo de 422 que ya existe, y `WithOnlyReadNoRouteReturnsRatesSuggestedPricesOrTotals`.
- `TI/ProjectPricingApiTests.cs`: `WithOnlyReadThePricingStaysNull`.

**Crear en pruebas**

- `TI/ProjectQuotationListApiTests.cs`: total, envío, vigencia, búsqueda por cliente, órdenes y conteo de consultas.

**Documentos**

- `README.md` (tabla de rutas de `/projects/quotations`, `GET /`): `sort`, la búsqueda por cliente y los campos nuevos.
- `.claude/rules/quotations-pos-catalog.md`: una viñeta sobre `project_promised_on` (lee `promisedOn` por nombre; renombrarlo compila y
  apaga el orden sin error) y sobre `ProjectPricingTotals.Of(Quotation)` como único total, con las pruebas que lo amarran.

No se tocan: `docs/estado.md` ni su registro, `ICustomerRepository`, ni nada de `src/Modules/Customers` o `src/Modules/Projects`.

## 6. Pasos

Tres bloques, un implementador por bloque. En cada paso la prueba va primero; un RED de compilación se evidencia con la salida del build,
sin levantar contenedores.

Unitarias, por nombre:

```powershell
dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests --filter "FullyQualifiedName~<Prueba>"
```

Integración, por nombre y con Kiri:

```powershell
dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri
```

### Bloque A: reglas y fila (dominio y aplicación)

1. **Atraso (CA-1).** `TU/ProjectPlanQuotationTests.cs`, `OnlyADraftPastItsPromisedDateIsOverdue`. Con fecha prometida 2027-02-01:
   el 1 de febrero `false`, el 2 `true`; sin fecha `false`; enviada, aprobada y anulada, `false` el 2. Cambio: `IsProjectOverdue`.
2. **Vigencia.** Mismo archivo, `ASentQuotationIsPastItsValidityFromTheNextDay`. Con vigencia 2027-01-20: enviada `false` el 20 y `true` el
   21; `Expired` `true`; borrador, aprobada y anulada `false` el 21. Cambio: `IsPastValidity`, y `EnsureStillValidAsync` lo usa.
3. **Precio guardado.** Mismo archivo, `OnlyAWrittenPriceCountsAsAProjectPrice`. `UnpricedQuotation()` `false`; con sólo
   `SetProjectClientView` `false`; `PricedQuotation()` `true`; con `GlobalEdit()` `true`; un guardado por fase con todos los precios nulos
   `false`. Cambio: `HasProjectPrice`.
4. **Total único.** Refactor sin cambio de comportamiento: `ProjectPricingTotals.Of(Quotation)`, `ProjectQuotationComposer.TotalsOf` y
   `ProjectClientView.Build`. La red son las pruebas que ya existen: corre completas `ProjectClientViewTests` y
   `ProjectQuotationHandlerTests`, en verde antes y después, sin editar ninguna afirmación.
5. **Total de la fila (CA-2).** `TU/ProjectQuotationHandlerTests.cs`, `TheRowCarriesTheTotalOnlyForWhoManagesAndWithAPrice`. Por
   `ListProjectQuotationsHandler` con `StubQuotationListRepository`: quien gestiona ve `(69_330_000, "COP")` en `PricedQuotation()`; sin
   `projects.manage`, `null`; `UnpricedQuotation()`, `null` también para quien gestiona. Cambio: campos del DTO, `ComposeRowsAsync` con
   `today`, constructor del handler y firmas de los puertos con sus dobles. Para que todo compile, el repositorio recibe aquí su firma
   nueva (sigue ordenando por `created` hasta el bloque B), el adaptador queda ya implementado, y se corrigen los dos llamados de
   `TI/QuotationDeleteApiTests.cs`. El endpoint pasa `Sort: null` hasta el paso 9, así que nadie puede pedir un orden que no existe.
6. **Zona del tenant.** Mismo archivo, `OverdueAndExpiredFollowTheCalendarOfTheTenant`. Reloj en `2027-02-02T03:00Z`: en
   `America/Bogota` (1 de febrero) un borrador prometido para el 1 no está atrasado y una enviada con vigencia del 1 no está vencida; en
   `Asia/Tokyo` (2 de febrero) las dos marcas son `true`. La enviada nunca trae `overdue`, aunque su fecha prometida ya pasó (CA-1).
7. **`sort` inválido.** Mismo archivo, `AnUnknownSortIsRejectedInItsField`. `"Other"` y `"1"` dan `ValidationException` con la clave
   `sort`; `null`, vacío, `created` y `VALIDUNTIL` pasan. Cambio: `ProjectQuotationSort` y `ParseName`.

Commit: `feat(quotations): total, sending, validity and delay in the project quotation list (777)`.

### Bloque B: consulta, migración y HTTP

8. **Migración.** `TI/ProjectQuotationsMigrationTests.cs`, `ThePromisedOnMigrationOnlyAddsAGeneratedColumn`. Migra hasta
   `AllowZeroMinimumUnits`, siembra una estándar, un plan con `promisedOn` 2027-02-01 y otro con `null`; al terminar, los datos de antes
   son iguales, la columna vale `-`, `2027-02-01` y `-`, y `information_schema.columns.is_generated` es `ALWAYS`. Cambia después el
   `promisedOn` del `jsonb` por SQL y la columna lo sigue: es lo que haría un pod viejo. Cambio: `QuotationsDbContext` y la migración:

   ```powershell
   dotnet ef migrations add AddQuotationPromisedOn --project src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations
   ```

   Lee el `Up` generado: un solo `AddColumn` con `computedColumnSql` y `stored: true`. Si trae otra cosa, para y repórtalo.
9. **Órdenes (CA-4).** `TI/ProjectQuotationListApiTests.cs`, `EverySortPutsNullsLastAndPagesWithoutRepeatingNorSkipping`. Cinco
   cotizaciones con fecha prometida 2027-03-01, nula, 2027-02-01, 2027-02-01 y nula, y vigencias puestas por `SetValidUntilAsync` en otro
   orden, también con empate y nulas. Para `promised` y `validUntil`: el orden esperado escrito a mano (los empates, por id ascendente) y
   las páginas de a una fila, concatenadas, iguales a la lista entera. Sin `sort` y con `sort=created`: el mismo orden, de la más nueva a la
   más vieja. Cambio: el `switch` de orden en `SearchProjectPlansAsync`, con `EF.Property<string?>` para la columna sombra, y
   el parámetro `sort` del endpoint. Los ids son UUID v7: entre empatadas, el orden por id es el de creación.
10. **Búsqueda por cliente.** `TI/ProjectQuotationListApiTests.cs`, `TheSearchAlsoFindsByCustomerName`. Clientes «Clínica del Norte» y
    «Ferretería El Tornillo»: `search=norte` trae sólo las del primero, `total` cuenta lo mismo, `search=%25` no trae nada y la búsqueda por
    número y por nombre del proyecto sigue igual. Otro tenant con un cliente del mismo nombre no aparece. Cambio: el `OR` por `ClientId` en el
    repositorio.
11. **La fila de punta a punta (CA-1).** Mismo archivo, `TheRowFollowsTheQuotationFromPriceToSentExpiredAndApproved`. Con la
    prometida en el pasado (por SQL sobre el `jsonb`): sin precio, `total` nulo, `sentAt` nulo y `overdue: true`; con `ReadyAsync`,
    `total` `69330000` `COP` y `validUntil`; enviada, `sentAt` igual al guardado y `overdue: false`; con la vigencia en `InDays(-1)`,
    `expired: true` aún en `Sent`; con el estado `Expired` por SQL, `expired: true`. Otra, aprobada con la fase opcional: `78830000`.
12. **Sin permiso (CA-2).** En `WithOnlyReadThePricingStaysNull` y `WithOnlyReadNoRouteReturnsRatesSuggestedPricesOrTotals` la fila ahora
    trae la propiedad `total`, y las dos prohíben ese nombre. Primero míralas fallar. Después afirma que `total` existe y es `null` en cada
    fila y exceptúa sólo ese nombre y sólo en las filas; el detalle y la comprobación de montos en el cuerpo quedan intactos.
13. **Consultas (CA-3).** `TI/ProjectQuotationListApiTests.cs`, `ThePageTakesTheSameQueriesWithOneRowOrThree`. Tres cotizaciones con
    precio; un host propio sin workers sobre la misma base cuenta los comandos de `QuotationsDbContext`. Tras una petición de
    calentamiento, `pageSize=1` y `pageSize=3` dan el mismo conteo, mayor que cero, y las tres filas traen `total`. Un comentario de una línea
    dice por qué el host es propio.
14. **HTTP del `sort` inválido.** Suma `("?sort=Other", "sort")` al ciclo de `TheListFiltersBySearchStageStatusAndLead`. Sin
    cambio de código: fija que el error del paso 7 sale por HTTP como `422 validation.failed` con `errors.sort`.
15. **Cierre del bloque.** Corre una vez, completas y por clase: `ProjectQuotationListApiTests`, `ProjectQuotationPlanApiTests`,
    `ProjectQuotationsMigrationTests`, `ProjectPricingApiTests`, `QuotationDeleteApiTests` y `PublicProjectApprovalApiTests` (esta por
    `IsPastValidity`), y el proyecto `TU`. `dotnet build src/Api/Api.csproj` sin errores ni avisos nuevos.

Commits: `feat(quotations): add the generated promised date column (777)` y
`feat(quotations): search by customer and sort the project quotation list (777)`.

### Bloque C: documentos

16. `README.md` y `.claude/rules/quotations-pos-catalog.md`. Sin prueba: es texto. Commit
    `docs(quotations): document the project quotation list (777)`. Reporta también la salida de `.\scripts\test-feature.ps1 -DryRun` y los
    `Up` revisados.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 6, 11 |
| CA-2 | 5, 12 |
| CA-3 | 13 |
| CA-4 | 9 |

## 7. Atajos prohibidos

- Usar `quotations.total` o copiar la cuenta del total en `ComposeRowsAsync` en vez de llamar la función compartida.
- Mostrar `0` donde no hay precio, o tratar `ProjectPricing != null` como precio guardado.
- Calcular «hoy» con `DateTime.UtcNow`, `IClock` a secas o una zona fija.
- Poner las reglas de atraso y vencimiento en el composer, el endpoint o el repositorio; van en el dominio.
- Ordenar, filtrar o paginar en memoria.
- Leer `customers.customers` por SQL desde Quotations o Bootstrapper, o poner un tope silencioso a los clientes encontrados.
- Rellenar con un `UPDATE` en el `Up`, o editar a mano el snapshot de EF.
- Quitar `total` de las palabras prohibidas en general para que pasen las pruebas de «sólo lectura»: se exceptúa sólo en las filas y se
  afirma que es nulo.
- Calcular en la prueba el valor esperado con el mismo código que prueba; los totales van como literales.
- Afirmar CA-3 contando llamadas a dobles: se cuentan comandos SQL.

## 8. Lo que queda al criterio del implementador

- El nombre de la constante y de la propiedad sombra, y cómo reparte el `switch` de orden en el repositorio.
- Si el paso 4 deja `TotalsOf` como método o lo integra, mientras haya una sola cuenta.
- Los ayudantes privados de `ProjectQuotationListApiTests` y cómo siembra las fechas, siempre por la API o por SQL sobre datos de prueba.
- La redacción de los comentarios, del README y de la regla, en español con tuteo.
- Partir un commit en dos si queda más claro, sin mezclar formato con cambios funcionales.
