# 808 - Un `page` enorme desborda la paginación

Plan cerrado para implementar. Las líneas citadas son de `develop` en `137c73f36`. Tarjeta: <https://trello.com/c/rznKGGXW>.
Rama: `fix/page-overflow-808`.

Rutas cortas: `<M>.Application` = `src/Modules/<M>/Modules.<M>.Application`, `<M>.UnitTests` = `tests/Modules/<M>/Modules.<M>.UnitTests`,
`TI` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`.

Risk: bajo. Sólo acota un número de página que ninguna lista real alcanza. No cambia rutas, permisos, códigos de error, datos ni
migraciones.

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
- **La respuesta lleva la página usada.** Todos los handlers de esta lista devuelven la variable ya normalizada, no `query.Page`.
- **Ninguna prueba actual afirma una página mayor que el tope** en las listas que cambian. Las de `page` enorme que existen son de
  Customers (anomalías, 422), Shopify (422), Siigo, Store, Wholesale (productos), Payroll y Projects, y ninguna pasa por el código que
  cambia.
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
| ApiAccess (`ApiKeyRequestPaging`) | `ApiKeyRequestRepository.cs:51` calcula el salto en `long` y lo limita a `int.MaxValue` | Lectura del código; no hay prueba con una página enorme |
| Payroll (`LeaveRequestInboxPaging`) | `LeaveRequestRepository.cs:32`, igual | `PayrollLeaveReviewApiTests.APageBeyondTheLastIsEmptyEvenWhenHuge` |
| Projects (`ProjectTimeEntryPaging`) | `ProjectsRepositories.cs:220`, igual | `ProjectTimeEntriesBillingApiTests`, con `page=2147483647&pageSize=100` |

Cada una tiene un solo consumidor.

### 2.5 Las demás cuentas de página del repo

**Ya acotadas:**

- Invoicing (`InvoicingPaging`) y las rutas viejas de Siigo de tandas y llamadas fallidas, que delegan en él.
- Siigo, vínculos y buscador de productos: `Math.Min` y `Math.Clamp` contra su `MaxPage`.
- Hr, historial de parámetros legales: `Math.Clamp(query.Page, 1, int.MaxValue / pageSize)`.
- Store (`ClampPage`, 10000) y Wholesale, productos de una lista (100000).
- Geography, Shopify, Tenancy y las anomalías de Customers: su validador responde 422 por encima de `MaxPage`.

**Desbordan y quedan como pendiente nombrado.** Son 16 listas cuyo validador sólo pide `Page >= 1`:

| Módulo | Listas |
| --- | --- |
| Catalog | precios propios de una lista (`ListPriceListOverridesQuery`) |
| Buyers | pedidos del comprador (`ListBuyerOrdersQuery`), que pagina en Quotations |
| Pos | cajas, ventas y productos |
| Loans | préstamos y cuotas |
| Support | tickets |
| Hr | empleados, actividad de un empleado y exámenes médicos |
| Messaging | campañas y destinatarios |
| ServiceContracts | cobros, y en memoria servicios y revisiones de precio |

No entran por dos razones. La tarjeta pide los `NormalizePage` sin tope y éstas no tienen uno. Y no llevan el mismo arreglo: aquí una página
fuera de rango es 422 con su campo, así que lo que sigue el patrón del repo (`InclusiveBetween(1, MaxPage)`, como Shopify y Tenancy) es
un 422 nuevo, no una página vacía. El comentario de cierre las nombra para que salga su tarjeta.

### 2.6 Lo que ve el cliente

Una página mayor que el tope pasa de 500, o de filas equivocadas, a 200 con `items` vacío, el `total` real y `page` con el tope, el valor
que se usó. Lo pide la tarjeta y es lo que ya hace Invoicing. Hasta el tope nada cambia.

### 2.7 Decisiones tomadas

Decisión tomada: un `MaxPage` por módulo, dentro de su clase de paginado; alternativa: un helper compartido en `BuildingBlocks`, que hoy no existe y sería arquitectura nueva (`ReportPaging` documenta que la duplicación es a propósito); se deshace con: revertir el commit del módulo.

Decisión tomada: ApiAccess, Payroll y Projects no se tocan, porque su repositorio ya limita el salto; alternativa: ponerles también el tope, que no arregla nada y cambia el `page` que responden; se deshace con: agregar las mismas dos líneas en su clase de paginado.

Decisión tomada: entran el catálogo del proveedor (Purchases) y la lista de archivos (Storage), que recortan en silencio igual que un `NormalizePage`; alternativa: dejarlos como pendiente, con el 500 vivo en un módulo que la tarjeta sí nombra; se deshace con: revertir su commit.

Decisión tomada: las 16 listas con validador `Page >= 1` quedan como pendiente nombrado; alternativa: agregarles el tope al validador en esta rama, un 422 nuevo en ocho módulos que la tarjeta no pide; se deshace con: otra tarjeta que cambie una regla por validador.

### 2.8 Descartadas

- **Camino corto:** atrapar el error de Postgres, o acotar sólo Quotations. Lo primero tapa el síntoma y deja vivas las filas equivocadas;
  lo segundo no cumple CA-2.
- Calcular el salto en `long` en cada repositorio, como ApiAccess: son más de veinte consultas en vez de una línea por módulo, y la próxima
  lista volvería a olvidarlo.
- Responder 422 desde `NormalizePage`: la tarjeta pide 200 con página vacía, y estas listas recortan en silencio.
- Activar `CheckForOverflowUnderflow`: cambia toda la solución y sólo convierte el desborde en otro 500.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| `MaxPage`, su `<summary>` y `NormalizePage` | `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPaging.cs` |
| Tope dentro de un handler | `src/Modules/Wholesale/Modules.Wholesale.Application/ListWholesaleProducts.cs` |
| Prueba unitaria de una clase de paginado | `tests/Modules/Reporting/Modules.Reporting.UnitTests/ReportPagingTests.cs` |
| Prueba unitaria por el handler | `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/ListWholesaleProductsTests.cs` |
| Prueba HTTP | `TI/QuotationListApiTests.cs` (`ListPaginatesResults`); la afirmación, en `SiigoInvoiceBatchApiTests.AHugePageIsClampedAndComesBackEmpty` |
| Handler de archivos con sus dobles | `tests/Modules/Storage/Modules.Storage.UnitTests/PaymentProofPublicUrlTests.cs` (`ListAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal de RED y GREEN; nada inventado; los `.cs` se editan con la herramienta de edición; el
  implementador no corre el gate; `docs/estado.md` sólo se toca en `develop`; conventional commits con el trailer `Session:`.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica va en unitarias y sólo CA-1 usa host; host compartido; Kiri con
  `-e DOCKER_HOST=npipe://./pipe/kiri` antes de cualquier `--`; `$env:Seed__Enabled = "false"`.
- `.claude/rules/`, por los módulos tocados: `quotations-pos-catalog.md`, `customers.md`, `mayorista-compras.md`, `wms.md` y
  `storage-r2.md`. Se leen antes de editar; este cambio no toca nada de lo que regulan.

## 5. Archivos

**Modificar en `src`** (en los ocho primeros y en `WmsPaging.cs`: `MaxPage`, su `<summary>` y el `Math.Clamp`)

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

**Modificar en pruebas**

- `TI/QuotationListApiTests.cs`: la prueba HTTP de CA-1.
- `Catalog.UnitTests/ProductMappingTests.cs`: el tope, junto a la prueba de tamaño que ya está ahí.
- `Reporting.UnitTests/ReportPagingTests.cs`: el tope.
- `Purchases.UnitTests/ListProductReviewsHandlerTests.cs`: una página enorme sale vacía.
- `Purchases.UnitTests/SupplierCatalogTests.cs`: la página acotada llega al mayorista.

**Crear en pruebas**

- `Quotations.UnitTests/QuotationPagingTests.cs`: límites de `QuotationPaging`.
- `Customers.UnitTests/CustomerPagingTests.cs`: límites de `CustomerPaging`.
- `Platform.UnitTests/RequestFailurePagingTests.cs`: límites de `RequestFailurePaging`.
- `Suppliers.UnitTests/SupplierPagingTests.cs`: límites de `SupplierPaging`.
- `Wholesale.UnitTests/DistributorPagingTests.cs`: límites de `DistributorPaging`.
- `Wms.UnitTests/WmsPagingTests.cs`: límites de `WmsPaging`.
- `Storage.UnitTests/ListFilesHandlerTests.cs`: la página que responde la lista de archivos.

No se tocan: repositorios, fuentes de `src/Bootstrapper`, endpoints, ApiAccess, Payroll, Projects, `README.md` (ya dice que lo fuera de
rango se normaliza, y no documenta un máximo de página) ni `docs/estado.md`.

## 6. Pasos

Dos bloques, un implementador por bloque y un commit por paso. La prueba va primero. Aquí el RED es una afirmación que falla, no un error de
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

Al final de cada bloque corren completas las unitarias de los módulos tocados. La clase `QuotationListApiTests` corre completa una vez, al
cerrar el bloque A.

El comentario de cierre lleva la salida del RED de CA-1, los tres módulos de §2.4 con su motivo y las 16 listas pendientes de §2.5.

## 7. Atajos prohibidos

- Prueba tautológica: esperar `int.MaxValue / 200` o `QuotationPaging.MaxPage`. El valor esperado es el literal de la tabla.
- Escribir `10737418` fijo en el código en vez de derivarlo de `MaxPageSize`: si el tamaño sube, el tope dejaría de servir.
- Atrapar la excepción de Postgres o tratar `2147483647` como caso especial.
- Arreglar sólo Quotations y dar CA-2 por cumplido, u omitir la prueba de algún módulo.
- Probar CA-1 con `pageSize=25`: el desborde da positivo y la prueba pasa sin arreglo.
- Dar el RED por hecho sin la salida, porque «se ve en el código».
- Ajustar de paso las listas pendientes de §2.5 o los tres módulos de §2.4 sin que quede en el spec.

## 8. Lo que queda al criterio del implementador

- La redacción del `<summary>` de cada `MaxPage`, mientras diga que evita el desborde del salto y que una página mayor se recorta.
- El orden de los pasos dentro del bloque B y si `ProductMappingTests` se parte en un `ProductPagingTests`.
- Los ayudantes privados de `ListFilesHandlerTests`, con los dobles de `StorageApplicationTestDoubles.cs`.
- Los nombres de las pruebas, si el archivo vecino usa otro estilo.
