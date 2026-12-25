# 808 - Un `page` enorme desborda la paginación

Plan cerrado para implementar. Las líneas citadas son de `develop` en `137c73f36`. Tarjeta: <https://trello.com/c/rznKGGXW>.
Rama: `fix/page-overflow-808`.

Rutas cortas: `<M>.Application` = `src/Modules/<M>/Modules.<M>.Application`, `<M>.UnitTests` = `tests/Modules/<M>/Modules.<M>.UnitTests`,
`TI` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`.

Risk: bajo. Sólo acota un número de página que ninguna lista real alcanza, pero toca diecisiete módulos. Cambio de contrato menor: en 16
listas una página imposible pasa a ser el 422 que ya daba `page < 1`. No cambia rutas, permisos, códigos de error, datos ni migraciones.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> **Deuda.** Viene de https://trello.com/c/3d79rhsH. Necesidad: https://trello.com/c/8WD1W2Sy.
> Es anterior a esa tarjeta: lo vio su revisión de seguridad. Se dedujo leyendo el código, no se reprodujo.
>
> **Pendientes:**
> - [ ] `NormalizePage` sólo pone el mínimo, así que `(page - 1) * pageSize` puede desbordar el entero, dar un desplazamiento negativo y
>   terminar en 500 — `src/Modules/Quotations/Modules.Quotations.Application/ListQuotations.cs:88` (`QuotationPaging`), y el mismo
>   patrón en Catalog, Customers, Platform, Purchases, Reporting, Suppliers, Wholesale, Wms, ApiAccess, Payroll y Projects. `Invoicing`
>   ya lo resuelve con un tope (`InvoicingPaging.NormalizePage`, `MaxPage`): es el código a imitar. No se hizo porque toca módulos ajenos
>   a esa rama.
>
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación:

- **CA-1** Una prueba pide `page=2147483647` en una lista de Quotations y muestra primero el fallo; con el arreglo responde 200 con una
  página vacía.
- **CA-2** Cada `NormalizePage` sin tope queda acotado, con una prueba unitaria por módulo; los que resulten no desbordar se nombran con
  su motivo.

Ampliación del 2026-12-25, pedida por la sesión que coordina: la 808 es una tarjeta `Deuda:` y, por la regla «Sin cadenas» del flujo, no
puede generar otra. Las 16 listas que desbordan detrás de un validador (§2.5) se corrigen en esta misma rama.

- **CA-3** (de la ampliación) Esas 16 listas rechazan con 422 en `page` la primera página cuyo salto podría no caber en un `int`, con una
  prueba unitaria por validador.

Prototipo: ninguno
Necesidad: https://trello.com/c/8WD1W2Sy
Evidencia: ninguna

## 2. Diseño

Términos: ninguno.

### 2.1 Lo verificado en el código

- **La aritmética no avisa.** Ningún `.props`, `.targets` ni `.csproj` fija `CheckForOverflowUnderflow`: el `int` da la vuelta en
  silencio.
- **No siempre da 500.** Con `page=2147483647` el salto es −100 si `pageSize` es 50, −200 si es 100 y −400 si es 200: Postgres rechaza un
  `OFFSET` negativo y sale 500. Con 25 da 2147483598, positivo, y la página sale vacía. Y con `page=85899347` y `pageSize=50` da 4: responde
  200 con filas que no son de esa página. El tope arregla los tres casos.
- **En memoria tampoco da 500.** `ListProductReviewsHandler` (Purchases) hace `Skip` sobre una lista: con un salto negativo devuelve la
  primera página como si fuera la 2147483647.
- **La respuesta lleva la página usada.** Todos los handlers que pasan por un `NormalizePage` devuelven la variable ya normalizada, no `query.Page`.
- **Ninguna prueba actual afirma una página mayor que el tope** en las listas que cambian. Las de `page` enorme que existen son de
  Customers (anomalías, 422), Shopify (422), Siigo, Store, Wholesale (productos), Payroll y Projects, y ninguna pasa por el código que
  cambia. Tampoco hay una que mande una página enorme a las 16 listas con validador, ni una que afirme el mensaje «La página empieza en
  1.» de Hr.
- **Otras cuentas con la página.** No hay `HasMore` ni total de páginas calculado con ella en estos módulos. Las dos que existen no se
  ven afectadas: `CopilotReportTools` ya limita la página a 50, y el ciclo de Siigo usa la página que devuelve su API.

### 2.2 El cambio

Cada clase de paginado gana la constante de `InvoicingPaging` y su `NormalizePage` pasa a acotar por los dos lados:

```csharp
public const int MaxPage = int.MaxValue / MaxPageSize;

public static int NormalizePage(int page) => Math.Clamp(page, 1, MaxPage);
```

Con el tamaño máximo, `(MaxPage - 1) * MaxPageSize` cabe en un `int`; con uno menor cabe con más razón. Los repositorios no cambian.

| Módulo | Clase | Listas que la usan | Tamaño máximo real | `MaxPage` |
| --- | --- | --- | --- | --- |
| Quotations | `QuotationPaging` | cotizaciones, pedidos, cotizaciones de proyecto | 200 | 10737418 |
| Catalog | `ProductPaging` | productos (50 si trae variantes) | 200 | 10737418 |
| Customers | `CustomerPaging` | clientes | 200 | 10737418 |
| Platform | `RequestFailurePaging` | registro de fallas | 100 | 21474836 |
| Purchases | `PurchaseOrderPaging` | órdenes, productos por revisar, catálogo del proveedor (§2.3) | 200 | 10737418 |
| Reporting | `ReportPaging` | los cinco reportes, con sus fuentes en `src/Bootstrapper` | 200 | 10737418 |
| Suppliers | `SupplierPaging` | proveedores | 200 | 10737418 |
| Wholesale | `DistributorPaging` | distribuidores | 200 | 10737418 |
| Wms | `WmsPaging` | sus trece listas, incluidas las que leen Catalog, Quotations y Purchases por Bootstrapper | 200 | 10737418 |

En Wms, saldos y series ya calculan el salto en `long` y no desbordan; comparten la clase, así que también quedan acotadas y su `page` de
respuesta pasa a ser el tope. `WarehouseTaskRepository` vuelve a llamar `NormalizePage` y eso no cambia el valor.

### 2.3 Dos normalizaciones escritas a mano que entran

Tienen la misma causa y el mismo comportamiento (recortan en silencio), pero no pasan por un `NormalizePage`:

- **Purchases, `ListSupplierCatalogHandler`** (`ListSupplierCatalog.cs:94`): `Math.Max(1, query.Page)`, con tope de 200. Llega sin acotar a
  `ProductRepository` por `WholesaleOffers`. Pasa a usar `PurchaseOrderPaging.NormalizePage`; las constantes de tamaño no se tocan.
- **Storage, `ListFilesHandler`** (`ListFiles.cs:47`): `Math.Max(query.Page, 1)`, con tope de 100 y 20 por defecto. Con `page=2147483647`
  el salto es −40. Pasa a `Math.Clamp(query.Page, 1, MaxPage)`, con `MaxPageSize = 100` y `MaxPage` como constantes privadas del handler
  (`MaxPage` = 21474836). La regla del tamaño (fuera de rango vale 20) queda igual.

### 2.4 Los `NormalizePage` que no desbordan y no cambian

| Módulo | Por qué no desborda | Qué lo prueba hoy |
| --- | --- | --- |
| ApiAccess (`ApiKeyRequestPaging`) | `ApiKeyRequestRepository.cs:51` calcula el salto en `long` y lo limita a `int.MaxValue` | Nada; esta rama agrega la afirmación (paso 9) |
| Payroll (`LeaveRequestInboxPaging`) | `LeaveRequestRepository.cs:32`, igual | `PayrollLeaveReviewApiTests.APageBeyondTheLastIsEmptyEvenWhenHuge` |
| Projects (`ProjectTimeEntryPaging`) | `ProjectsRepositories.cs:220`, igual | `ProjectTimeEntriesBillingApiTests`, con `page=2147483647&pageSize=100` |

Cada una tiene un solo consumidor. La de ApiAccess se respalda sin contenedor ni host nuevos: `ApiKeyRequestsApiTests` (en las pruebas de
integración de Messaging) ya pagina esa lista en `TheTotalMatchesTheFilterAcrossPages`.

### 2.5 Las 16 listas con validador

Su validador sólo pide `Page >= 1`, así que una página enorme llega al salto. El arreglo es el que ya usan Shopify, Tenancy y Geography:

```csharp
RuleFor(query => query.Page).InclusiveBetween(1, MaxPage);
```

`MaxPage = int.MaxValue / MaxPageSize` va junto al `MaxPageSize` de cada lista. En las de Pos el tamaño es hoy un número suelto en la regla:
cada validador gana su `MaxPageSize` con el mismo valor.

| Módulo | Validador | Tamaño máximo | `MaxPage` | Dónde va la constante |
| --- | --- | --- | --- | --- |
| Catalog | `ListPriceListOverridesValidator` | 100 | 21474836 | el validador |
| Buyers | `ListBuyerOrdersQueryValidator` | 50 | 42949672 | el validador |
| Pos | `ListCashSessionsValidator` | 100 | 21474836 | el validador |
| Pos | `ListPosSalesValidator` | 100 | 21474836 | el validador |
| Pos | `SearchPosProductsValidator` | 60 | 35791394 | el validador |
| Loans | `ListLoansValidator` | 100 | 21474836 | `ListLoansQuery` |
| Loans | `ListLoanInstallmentsValidator` | 100 | 21474836 | `ListLoanInstallmentsQuery` |
| Support | `ListTicketsValidator` | 100 | 21474836 | `ListTicketsQuery` |
| Hr | `ListEmployeesQueryValidator` | 100 | 21474836 | `ListEmployeesQuery` |
| Hr | `ListEmployeeActivityQueryValidator` | 100 | 21474836 | usa la de `ListEmployeesQuery`, como ya hace con el tamaño |
| Hr | `GetMedicalExamOverviewQueryValidator` | 100 | 21474836 | `GetMedicalExamOverviewQuery` |
| Messaging | `ListCampaignsValidator` | 100 | 21474836 | el validador |
| Messaging | `ListCampaignRecipientsValidator` | 100 | 21474836 | usa la de `ListCampaignsValidator`, como ya hace con el tamaño |
| ServiceContracts | `ListChargesValidator` | 100 | 21474836 | `ListChargesQuery` |
| ServiceContracts | `ListServicesValidator` | 100 | 21474836 | `ListServicesQuery` |
| ServiceContracts | `ListPriceReviewsValidator` | 100 | 21474836 | `ListPriceReviewsQuery` |

Comprobado en las 16:

- **El validador corre.** Los 16 son públicos, su ensamblado se registra con `AddValidatorsFromAssembly…` en Bootstrapper, y cada handler
  llama `ValidateAndThrowAsync` antes de consultar.
- **El 422 ya existe.** Hoy `page=0` da `validation.failed` con la clave `page`: FluentValidation la llama `Page` y `ApiExceptionHandler` la
  pasa a camelCase. Por eso las unitarias afirman `Page`.
- **En memoria no da 500.** Servicios y revisiones de precio (ServiceContracts) hacen `Skip` sobre una lista: con un salto negativo responden
  la primera página. También entran.
- **Nadie más les pasa una página libre.** El copiloto llama a préstamos, cuotas, servicios y cobros por estos mismos queries, con 20 filas y
  página de 1 a 50. `AiAgentSources` busca productos de Pos y `HrMedicalExamsReminderProcessor` lee los exámenes, los dos con página 1.
  `ListServicesHandler` pide al repositorio la página 1 con `int.MaxValue` filas: el salto es 0. La API externa no expone ninguna.
- **No hay más.** Busqué todas las reglas sobre `Page` del repo. Las otras dos que sólo piden `>= 1` son de Siigo (vínculos y buscador de
  productos), y su handler ya acota la página.

Los tres mensajes de Hr dicen «La página empieza en 1.», que sería falso por arriba: pasan a «La página va de 1 a {MaxPage}.», como el
mensaje vecino del tamaño.

**Ya acotadas, no cambian:** Invoicing y las rutas viejas de Siigo que delegan en él; Siigo productos; Hr, historial de parámetros legales
(`Math.Clamp`); Store (`ClampPage`); Wholesale, productos de una lista; y Geography, Shopify, Tenancy y las anomalías de Customers, con 422.

Con esto no queda ninguna lista paginada por número que desborde.

### 2.6 Lo que ve el cliente

- **Listas que recortan (§2.2 y §2.3).** Una página mayor que el tope pasa de 500, o de filas equivocadas, a 200 con `items` vacío, el
  `total` real y `page` con el tope, el valor que se usó. Lo pide la tarjeta y es lo que ya hace Invoicing.
- **Listas con validador (§2.5): cambio de contrato menor.** Una página mayor que el tope pasa a 422 `validation.failed` con `errors.page`.
  Antes daba 500, filas equivocadas o, si el salto cabía, una página vacía. No hay código nuevo. El tope es el del tamaño máximo, así
  que también rechaza páginas que con un `pageSize` chico sí cabrían; ninguna lista real llega ahí.

Hasta el tope nada cambia.

### 2.7 Decisiones tomadas

Decisión tomada: un `MaxPage` por módulo, dentro de su clase de paginado; alternativa: un helper compartido en `BuildingBlocks`, que hoy no existe y sería arquitectura nueva (`ReportPaging` documenta que la duplicación es a propósito); se deshace con: revertir el commit del módulo.

Decisión tomada: ApiAccess, Payroll y Projects no se tocan, porque su repositorio ya limita el salto; alternativa: ponerles también el tope, que no arregla nada y cambia el `page` que responden; se deshace con: agregar las mismas dos líneas en su clase de paginado.

Decisión tomada: entran el catálogo del proveedor (Purchases) y la lista de archivos (Storage), que recortan en silencio igual que un `NormalizePage`; alternativa: dejarlos como pendiente, con el 500 vivo en un módulo que la tarjeta sí nombra; se deshace con: revertir su commit.

Decisión tomada: las 16 listas con validador entran en esta rama y responden 422 `validation.failed` en `page` por encima de `MaxPage`, con `InclusiveBetween(1, MaxPage)` como Shopify, Tenancy y Geography; alternativa: recortar en silencio y responder una página vacía, que en la misma lista daría 422 por abajo y 200 por arriba; se deshace con: volver a `GreaterThanOrEqualTo(1)` en el validador.

Decisión tomada: `MaxPage` sale del tamaño máximo de cada lista, no del `pageSize` pedido; alternativa: validar el producto de los dos, que da un límite distinto en cada petición y no es lo que hace el repo; se deshace con: cambiar la regla del validador.

Decisión tomada: los tres mensajes de Hr pasan a «La página va de 1 a {MaxPage}.»; alternativa: dejar «La página empieza en 1.», falso cuando la página es muy grande; se deshace con: restaurar el texto.

### 2.8 Descartadas

- **Camino corto:** atrapar el error de Postgres, o acotar sólo Quotations. Lo primero tapa el síntoma y deja vivas las filas equivocadas;
  lo segundo no cumple CA-2.
- Calcular el salto en `long` en cada repositorio, como ApiAccess: son más de veinte consultas en vez de una línea por módulo, y la próxima
  lista volvería a olvidarlo.
- Responder 422 desde `NormalizePage`: la tarjeta pide 200 con página vacía, y estas listas recortan en silencio.
- Dejar las 16 listas para otra tarjeta: la regla «Sin cadenas» no lo permite.
- Activar `CheckForOverflowUnderflow`: cambia toda la solución y sólo convierte el desborde en otro 500.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| `MaxPage`, su `<summary>` y `NormalizePage` | `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPaging.cs` |
| `MaxPage` e `InclusiveBetween` en un validador | `src/Modules/Shopify/Modules.Shopify.Application/ShopifyOrders.cs` (`ListShopifyOrdersValidator`) |
| Tope dentro de un handler | `src/Modules/Wholesale/Modules.Wholesale.Application/ListWholesaleProducts.cs` |
| Prueba unitaria de una clase de paginado | `tests/Modules/Reporting/Modules.Reporting.UnitTests/ReportPagingTests.cs` |
| Prueba unitaria por el handler | `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/ListWholesaleProductsTests.cs` |
| Prueba unitaria de un validador de lista | `tests/Modules/Support/Modules.Support.UnitTests/ListTicketsValidatorTests.cs` |
| Prueba HTTP | `TI/QuotationListApiTests.cs` (`ListPaginatesResults`); la afirmación, en `SiigoInvoiceBatchApiTests.AHugePageIsClampedAndComesBackEmpty` |
| Handler de archivos con sus dobles | `tests/Modules/Storage/Modules.Storage.UnitTests/PaymentProofPublicUrlTests.cs` (`ListAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal de RED y GREEN; nada inventado; los `.cs` se editan con la herramienta de edición; el
  implementador no corre el gate; `docs/estado.md` sólo se toca en `develop`; conventional commits con el trailer `Session:`.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica va en unitarias y sólo CA-1 usa host; host compartido; Kiri con
  `-e DOCKER_HOST=npipe://./pipe/kiri` antes de cualquier `--`; `$env:Seed__Enabled = "false"`.
- `.claude/rules/`, por los módulos tocados: `quotations-pos-catalog.md` (también Pos), `customers.md`, `mayorista-compras.md`, `wms.md`,
  `storage-r2.md`, `buyers-store.md`, `soporte-tickets.md`, `rrhh.md`, `messaging.md` y `tenancy-y-servicios.md` (ServiceContracts). Loans
  no tiene regla propia. Se leen antes de editar; este cambio no toca nada de lo que regulan.
- `CLAUDE.md`, sobre los errores: el status no se arma en el handler; el 422 sale del validador y lo mapea `ApiExceptionHandler`.

## 5. Archivos

**Modificar en `src`, bloques A y B** (en los nueve primeros: `MaxPage`, su `<summary>` y el `Math.Clamp`)

- `Quotations.Application/ListQuotations.cs`: `QuotationPaging`.
- `Catalog.Application/ListProducts.cs`: `ProductPaging`; `MaxPage` sale de `MaxPageSize` (200), no de `MaxPageSizeWithVariants`.
- `Customers.Application/ListCustomers.cs`: `CustomerPaging`.
- `Platform.Application/ListRequestFailures.cs`: `RequestFailurePaging`.
- `Purchases.Application/PurchaseOrderPaging.cs`: `PurchaseOrderPaging`.
- `Reporting.Application/ReportPaging.cs`: `ReportPaging`.
- `Suppliers.Application/ListSuppliers.cs`: `SupplierPaging`.
- `Wholesale.Application/DistributorPaging.cs`: `DistributorPaging`.
- `Wms.Application/WmsPaging.cs`: `WmsPaging`.
- `Purchases.Application/ListSupplierCatalog.cs`: la página sale de `PurchaseOrderPaging.NormalizePage`.
- `Storage.Application/ListFiles.cs`: constantes privadas y `Math.Clamp`.

**Modificar en `src`, bloque C** (`MaxPage` y la regla de `Page`)

- `Catalog.Application/PriceListOverrideHandlers.cs`: `ListPriceListOverridesValidator`.
- `Buyers.Application/BuyerOrders.cs`: `ListBuyerOrdersQueryValidator`.
- `Pos.Application/ListCashSessions.cs`, `ListPosSales.cs` y `SearchPosProducts.cs`: sus validadores, con su `MaxPageSize`.
- `Loans.Application/ListLoans.cs` y `ListLoanInstallments.cs`: el query y su validador.
- `Support.Application/Tickets/ListTickets.cs`: el query y su validador.
- `Hr.Application/ListEmployees.cs`, `ListEmployeeActivity.cs` y `MedicalExams/GetMedicalExamOverview.cs`: la regla y su mensaje.
- `Messaging.Application/Campaigns.cs`: los dos validadores y su `<summary>`, que dice «page ≥ 1».
- `ServiceContracts.Application/ListCharges.cs`, `ListServices.cs` y `ListPriceReviews.cs`: el query y su validador.

**Modificar en pruebas**

- `TI/QuotationListApiTests.cs`: la prueba HTTP de CA-1.
- `Catalog.UnitTests/ProductMappingTests.cs`: el tope, junto a la prueba de tamaño que ya está ahí.
- `Reporting.UnitTests/ReportPagingTests.cs`: el tope.
- `Purchases.UnitTests/ListProductReviewsHandlerTests.cs`: una página enorme sale vacía.
- `Purchases.UnitTests/SupplierCatalogTests.cs`: la página acotada llega al mayorista.
- `Buyers.UnitTests/BuyerOrdersHandlersTests.cs`: el tope del validador, junto a `ListRejectsPageAndPageSizeOutOfRange`.
- `Support.UnitTests/ListTicketsValidatorTests.cs`: el tope.
- `Hr.UnitTests/HrRequestValidatorsTests.cs`: el tope de los tres validadores, con su ayudante `Failed`.
- `Messaging.UnitTests/CampaignValidatorsTests.cs`: el tope de los dos, junto a `ThePagesAreBounded`.
- `ServiceContracts.UnitTests/PriceReviewValidatorTests.cs`: dos filas en la teoría que ya existe.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ApiKeyRequestsApiTests.cs`: ApiAccess con una página enorme, dentro de
  `TheTotalMatchesTheFilterAcrossPages`.

**Crear en pruebas**

- `Quotations.UnitTests/QuotationPagingTests.cs`: límites de `QuotationPaging`.
- `Customers.UnitTests/CustomerPagingTests.cs`: límites de `CustomerPaging`.
- `Platform.UnitTests/RequestFailurePagingTests.cs`: límites de `RequestFailurePaging`.
- `Suppliers.UnitTests/SupplierPagingTests.cs`: límites de `SupplierPaging`.
- `Wholesale.UnitTests/DistributorPagingTests.cs`: límites de `DistributorPaging`.
- `Wms.UnitTests/WmsPagingTests.cs`: límites de `WmsPaging`.
- `Storage.UnitTests/ListFilesHandlerTests.cs`: la página que responde la lista de archivos.
- `Catalog.UnitTests/ListPriceListOverridesValidatorTests.cs`: límites de `Page`.
- `Pos.UnitTests/PosListValidatorsTests.cs`: límites de `Page` en los tres validadores.
- `Loans.UnitTests/ListLoansValidatorTests.cs` y `ListLoanInstallmentsValidatorTests.cs`: límites de `Page`.
- `ServiceContracts.UnitTests/ListChargesValidatorTests.cs` y `ListServicesValidatorTests.cs`: límites de `Page`.

**Documentos**

- `README.md`, fila `GET /buyer/orders?page&pageSize`: el 422 dice «`page` < 1»; pasa a «`page` fuera de 1–42949672». Es la única fila de las
  16 listas que documenta el límite de `page`.

No se tocan: repositorios, fuentes de `src/Bootstrapper`, endpoints, el código de ApiAccess, Payroll y Projects, ni `docs/estado.md`.

## 6. Pasos

Tres bloques, un implementador por bloque y un commit por paso. La prueba va primero. Aquí el RED es una afirmación que falla, no un error de
compilación: las pruebas usan literales y no nombran `MaxPage`.

```powershell
dotnet test tests/Modules/<M>/Modules.<M>.UnitTests --filter "FullyQualifiedName~<Prueba>"
```

```powershell
$env:Seed__Enabled = "false"
dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter "FullyQualifiedName~AHugePageIsEmptyInsteadOfAnError" -e DOCKER_HOST=npipe://./pipe/kiri
```

La teoría `ThePageStaysInRange` lleva estas filas; la columna depende del `MaxPageSize` del módulo:

| Pedida | Esperada, tope 200 | Esperada, tope 100 |
| --- | --- | --- |
| 0 | 1 | 1 |
| −5 | 1 | 1 |
| 7 | 7 | 7 |
| 10737418 | 10737418 | 10737418 |
| 10737419 | 10737418 | 10737419 |
| 21474837 | 10737418 | 21474836 |
| 2147483647 | 10737418 | 21474836 |

### Bloque A: Quotations (CA-1)

1. **La falla por HTTP y el arreglo.** `TI/QuotationListApiTests.cs`, `AHugePageIsEmptyInsteadOfAnError`: con una cotización creada, `GET`
   de la lista con `?page=2147483647` (50 por defecto) responde 200, `Items` vacío, `Total` 1, `Page` 10737418 y `PageSize` 50. Afirma el
   estado antes de leer el cuerpo. RED esperado: 500 donde se espera 200; se guarda la salida literal, porque la tarjeta dice que la falla
   sólo se dedujo. Luego `QuotationPagingTests.ThePageStaysInRange` (tope 200), también en RED. Cambio: `QuotationPaging`. Cubre las tres
   listas del módulo.

   Si el RED no da 500, se detiene y se reporta: el diagnóstico de §2.1 estaría mal.

### Bloque B: los demás módulos (CA-2)

2. **Catalog, Customers, Suppliers y Wholesale.** `ThePageStaysInRange` (tope 200) en `ProductMappingTests`, `CustomerPagingTests`,
   `SupplierPagingTests` y `DistributorPagingTests`. Cambio: sus cuatro clases.
3. **Platform.** `RequestFailurePagingTests.ThePageStaysInRange` (tope 100). Cambio: `RequestFailurePaging`.
4. **Reporting.** `ReportPagingTests.ThePageStaysInRange` (tope 200); reemplaza a `NormalizePageFloorsAtOne`, cuyas filas conserva (suma la
   fila 1 → 1). Cambio: `ReportPaging`.
5. **Wms.** `WmsPagingTests.ThePageStaysInRange` (tope 200). Cambio: `WmsPaging`.
6. **Purchases, productos por revisar.** `ListProductReviewsHandlerTests.AHugePageIsEmptyInsteadOfTheFirstOne`: con un producto pendiente y
   `page: 2147483647, pageSize: 50`, `Items` vacío, `Total` 1 y `Page` 10737418. RED esperado: trae el producto. Cambio:
   `PurchaseOrderPaging`, que también cubre las órdenes.
7. **Purchases, catálogo del proveedor.** `SupplierCatalogTests.AHugePageIsCapped`: con `page` 2147483647 y `pageSize` 500, la respuesta
   lleva `(10737418, 200)` y la búsqueda que recibió el doble del mayorista (`Searches`), los mismos dos valores. Cambio:
   `ListSupplierCatalogHandler`.
8. **Storage.** `ListFilesHandlerTests.ThePageStaysInRange`, por el handler: 0 responde 1, 7 responde 7, y 21474837 y 2147483647 responden
   21474836, con `PageSize` 20. Cambio: `ListFilesHandler`.
9. **ApiAccess, el respaldo de §2.4.** En `ApiKeyRequestsApiTests.TheTotalMatchesTheFilterAcrossPages`, una lectura más con
   `?page=2147483647&pageSize=2`: `items` vacío y `total` 3. Usa `pageSize` par porque con uno impar el desborde da positivo. Nace en verde:
   fija un comportamiento que ya existe y no conduce ningún cambio; se reporta así, sin RED. Commit `test:`.

### Bloque C: los 16 validadores (CA-3)

En cada paso, por validador: con el tope y el resto de filtros válidos no hay errores; con el tope más uno los errores son exactamente
`["Page"]`. El RED es que el segundo caso no da ningún error.

| Tamaño máximo | Válida | Inválida |
| --- | --- | --- |
| 100 | 21474836 | 21474837 |
| 60 | 35791394 | 35791395 |
| 50 | 42949672 | 42949673 |

10. **Catalog, Pos y Buyers.** `APageWhoseOffsetDoesNotFitIsRejected` en `ListPriceListOverridesValidatorTests` (100), en
    `PosListValidatorsTests` para cajas (100), ventas (100) y productos (60), y en `BuyerOrdersHandlersTests` sobre
    `ListBuyerOrdersQueryValidator` (50). Cambio: los cinco validadores y la fila del `README.md`.
11. **Loans y ServiceContracts.** La misma prueba en `ListLoansValidatorTests`, `ListLoanInstallmentsValidatorTests`,
    `ListChargesValidatorTests` y `ListServicesValidatorTests` (100), y las filas `("all", 25, 21474836, "")` y
    `("all", 25, 21474837, "Page")` en `PriceReviewValidatorTests.TheReviewListRejectsAnUnknownStateAndAPageOutOfRange`. Cambio: los cinco
    validadores.
12. **Support y Messaging.** La misma prueba en `ListTicketsValidatorTests` y, para campañas y destinatarios, en `CampaignValidatorsTests`
    (100). La página ausente (`null`) sigue siendo válida en las de Messaging; ya lo cubre `ThePagesAreBounded`. Cambio: los tres validadores.
13. **Hr.** La misma prueba en `HrRequestValidatorsTests` para empleados, actividad y exámenes médicos (100). Cambio: las tres reglas y su
    mensaje.

No hay prueba HTTP nueva para estas listas: el camino es el mismo de hoy y sólo cambia el rango. Que `page=0` llega como 422 lo prueban
`ServiceContractApiTests` y `ServiceContractsChargeApiTests` (`ListWithABadFilterAnswers422`), y que la misma regla llega con
`errors.page`, `ShopifyInboxApiTests`.

Al final de cada bloque corren completas las unitarias de los módulos tocados. La clase `QuotationListApiTests` corre completa una vez, al
cerrar el bloque A; del paso 9 corre sólo su prueba, filtrada por nombre y con Kiri.

El comentario de cierre lleva la salida del RED de CA-1, los tres módulos de §2.4 con su motivo y el cambio de contrato menor de §2.6 con las
16 listas de §2.5. No queda ningún pendiente ni tarjeta nueva.

## 7. Atajos prohibidos

- Prueba tautológica: esperar `int.MaxValue / 200` o `QuotationPaging.MaxPage`. El valor esperado es el literal de la tabla.
- Escribir `10737418` fijo en el código en vez de derivarlo de `MaxPageSize`: si el tamaño sube, el tope dejaría de servir.
- Atrapar la excepción de Postgres o tratar `2147483647` como caso especial.
- Arreglar sólo Quotations y dar CA-2 por cumplido, u omitir la prueba de algún módulo.
- Probar CA-1 con `pageSize=25`: el desborde da positivo y la prueba pasa sin arreglo.
- Dar el RED por hecho sin la salida, porque «se ve en el código».
- Dejar alguna de las 16 listas de §2.5 para después, o cambiar de paso los tres módulos de §2.4.
- Recortar en silencio la página en una lista con validador, o poner el 422 en una que recorta: cada lista conserva su comportamiento.
- Poner el mismo tope a todos los validadores. El de Buyers y el de productos de Pos tienen otro tamaño máximo.
- Probar un validador afirmando sólo que falla: se afirma que el único error es `Page`.

## 8. Lo que queda al criterio del implementador

- La redacción del `<summary>` de cada `MaxPage`, mientras diga que evita el desborde del salto y que una página mayor se recorta (o se
  rechaza, en los validadores).
- El orden de los pasos dentro del bloque B y si `ProductMappingTests` se parte en un `ProductPagingTests`.
- Si las pruebas del bloque C son una teoría o un `[Fact]` con las dos afirmaciones, según el archivo vecino.
- Los ayudantes privados de `ListFilesHandlerTests`, con los dobles de `StorageApplicationTestDoubles.cs`.
- Los nombres de las pruebas, si el archivo vecino usa otro estilo.
