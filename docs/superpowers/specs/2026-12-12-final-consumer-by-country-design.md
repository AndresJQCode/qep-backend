# Consumidor final por país de la empresa facturadora

Rama `feature/final-consumer-by-country`. Plan cerrado: el implementador no decide nada fuera de la sección 8.

## 1. Qué y por qué

Tarjeta, copiada tal cual:

> «Consumidor final» hoy es la figura colombiana fija: `Modules.Quotations.Domain.FinalConsumer` (`Name = "Consumidor final"`, `IdentificationNumber = "222222222222"`), que leen `QuotationPdfDocumentMapper.cs:256-259` y `OrdersExportProcessor.cs:470,490`, y su copia `Modules.Pos.Domain.PosFinalConsumer` (`PosSale.cs:132-134`). Nada mira el país: una empresa facturadora con `Company.Country = "ES"` factura a consumidor final con un NIT colombiano. En España no hay NIF genérico: se usa la factura simplificada, que no identifica al comprador hasta 400 € IVA incluido (3.000 € en las actividades del art. 4.1 del RD 1619/2012); por encima hace falta factura completa con NIF. Viene de https://trello.com/c/y1clFWqs (pedido del owner, 2026-12-11).
>
> Contrato propuesto (lo actual, verificado en develop; lo nuevo, propuesta):
> - Regla por país de la empresa facturadora (cotización/pedido: la empresa de la cuenta de cobro; POS: `CashSession.CompanyId`): CO → `Consumidor final` + `222222222222` (como hoy). ES → `Consumidor final`, sin documento (null), documento rotulado «Factura simplificada» en el PDF. Otro país → sin documento, sin límite. Sin empresa facturadora → regla de CO (sin regresión).
> - Campo nuevo en la respuesta de cotización, pedido (`OrderDetail.order`) y vistas previas, junto a `billsToFinalConsumer`: `finalConsumer: { name: string, identificationNumber: string | null, simplifiedInvoice: bool } | null` (null cuando `billsToFinalConsumer` es false). El frontend lo lee tolerante: ausente = backend viejo.
> - POS: venta sin cliente en caja de empresa no CO guarda `CustomerIdentificationNumber = null` (el frontend ya pinta «Sin documento»).
> - Errores nuevos (nombres propuestos; tú decides el final y lo dejas escrito en el spec): 422 `quotations.final_consumer.over_simplified_limit` al guardar/convertir/aprobar una cotización o pedido `billsToFinalConsumer` de empresa ES en EUR cuyo total pase el límite; 422 `pos.sale.final_consumer_over_limit` en la venta del POS. Extensiones `limit` y `currency`.
> - Lo que no cambia: `billsToFinalConsumer` en request y respuesta; el flujo de Siigo (`SiigoOrderSource.cs:100`, Colombia).
> - Reemplazar las constantes `FinalConsumer` y `PosFinalConsumer` por una resolución por país en un solo lugar.
> Requisitos: el frontend pinta lo que mande `finalConsumer` y traduce los 422 por `code`; no calcula el límite.
> Decisiones del owner ya dadas como recomendación: (1) límite 400 € o 3.000 €: campo de la empresa facturadora `simplifiedInvoiceLimit` con default 400 € y opción 3.000 €; mientras no exista, 400 €. (2) Cotización sin empresa facturadora: regla de CO. (3) Países distintos de CO y ES: sin documento y sin límite. Confirmar los límites con un asesor fiscal antes de desplegar.

Prototipo: ninguno (spec del frontend en qep-frontend rama feature/final-consumer-by-country, commit 94c00700)
Necesidad: https://trello.com/c/y1clFWqs
Evidencia: API

### Criterios de aceptación

- **C1. Colombia no cambia.** Con empresa facturadora `CO`, el consumidor final sale `Consumidor final` + `222222222222` en la respuesta, el PDF, el Excel de pedidos y la venta del POS sin cliente.
- **C2. Sin país se aplica la regla de CO.** Una cotización o un pedido sin cuenta de cobro, una cuenta con `Country` null (documentos anteriores al plan P1) y una caja abierta antes de este trabajo (sin país congelado) resuelven como `CO`.
- **C3. España.** Con empresa `ES`, el consumidor final sale `Consumidor final` sin documento (`identificationNumber: null`) y `simplifiedInvoice: true`; el PDF imprime «Factura simplificada» bajo el nombre y no imprime renglón «NIT»; la celda «Identificación facturación» del Excel queda vacía.
- **C4. Otro país.** Con empresa de otro país (p. ej. `CR`, `US`): sin documento, `simplifiedInvoice: false`, sin límite.
- **C5. Contrato `finalConsumer`.** `QuotationResponse` y `OrderResponse` (y por lo tanto el detalle, `OrderDetail.order`, y las vistas previas `POST /quotations/preview`, `POST /quotations/{id}/preview`, `POST /orders/preview`, `POST /orders/{id}/preview`) traen `finalConsumer: { name, identificationNumber, simplifiedInvoice }`, `null` cuando `billsToFinalConsumer` es `false`. Las vistas previas **no** rechazan por el límite.
- **C6. Límite en la cotización.** Una cotización `billsToFinalConsumer` de empresa `ES` en moneda `EUR` con `total > 400` responde 422 `quotation.billing.final_consumer_over_limit` con las extensiones `limit` (400) y `currency` (`"EUR"`) al crear, guardar (`PUT`), enviar (marcar enviada y por WhatsApp) y convertir en pedido (también en la vista previa de conversión, que comparte `EnsureConvertibleToOrder`). `total == 400` pasa.
- **C7. Límite en el pedido.** Un pedido `billsToFinalConsumer` de empresa `ES` en `EUR` con `total > 400` responde 422 `order.billing.final_consumer_over_limit` (mismas extensiones) al crear un pedido manual, guardar ediciones (`PUT /orders/{id}`), agregar ítems (`POST /orders/{id}/items`), marcar pagado y facturar.
- **C8. POS.** Una venta sin cliente en una caja de empresa no `CO` guarda `CustomerIdentificationNumber = null` y la respuesta trae `customer.identificationNumber: null`. En una caja `ES` en `EUR`, una venta sin cliente con `total > 400` responde 422 `pos.sale.final_consumer_over_limit` con `limit` y `currency`. Con cliente identificado no hay límite.
- **C9. Un solo lugar.** `Modules.Quotations.Domain.FinalConsumer` y `Modules.Pos.Domain.PosFinalConsumer` dejan de existir; la regla por país vive en `BuildingBlocks.Domain` y la usan Quotations y Pos.
- **C10. Lo que no cambia.** `billsToFinalConsumer` en request y respuesta; Siigo (`SiigoOrderSource.cs:100`, `SiigoIdentificationTypes.FinalConsumerIdentification`, que es el NIT genérico de la DIAN y sigue siendo de Siigo).

### Verificado en el código (2026-12-11, rama recién salida de `develop`, `14e2b1caf`)

- `src/Modules/Quotations/Modules.Quotations.Domain/FinalConsumer.cs` y `src/Modules/Pos/Modules.Pos.Domain/PosFinalConsumer.cs`: las dos constantes; `PosTypesTests.cs:36-39` las compara.
- Lectores: `QuotationPdfDocumentMapper.BillingFor` (`:251-260`), `OrdersExportProcessor.BilledNameFor` (`:470`) y `BilledIdentificationFor` (`:490`), `PosSale.Create` (`:132-134`).
- El país ya está congelado en la cuenta de cobro: `QuotationBillingAccount.Country` (ISO alfa-2, mayúsculas, **null** en cuentas armadas sin él), en la cotización (`Quotation.BillingAccount`) y en el pedido (`Order.BillingAccount`, `OrderMapping.cs:43`). Lo llena `QuotationBillingAccountVerifier`/`Resolver` desde `QuotationCompanyRef.Country`. **No hace falta migración en Quotations.**
- La caja **no** congela el país: `CashSession` tiene `CompanyId`, `CompanyName`, `CompanyTaxId`, `CompanyDocumentType`, `CompanyAddress`, `CompanyPhone`, `CompanyChargesVat` y `Currency`; `PosCompanyRef` y `PosCompanySnapshot` no traen país; `src/Bootstrapper/PosCompanyLookup.cs` no lo mapea.
- `pos.sales.customer_identification_number` ya es nullable (`PosDbContext.cs:137`, `PosSale.CustomerIdentificationNumber` es `string?`) y `PosCustomerResponse.IdentificationNumber` es `string?`.
- «Aprobar» en el código: no hay aprobación de cotización. En el pedido, `approve` es `ApproveWholesaleOrderCommand` (sólo pedidos mayoristas, que nunca facturan a consumidor final: `CreateFromWholesale` no recibe `BillsToFinalConsumer`) y la «aprobación» por permiso `OrderApprove` es **marcar pagado** (`MarkOrderPaidHandler`, que ya exige los datos de facturación con `BilledPersonTypeRequired`). La tarjeta se lee como marcar pagado y facturar.
- `Order.Preview` y `Order.CreateManual` pasan los dos por `Build` → `EnsureCreatable` (`Order.cs:889`): la regla nueva **no** va en `EnsureCreatable`, o la vista previa lanzaría.
- Las vistas previas de cotización y pedido responden con los mismos compositores que el detalle (`QuotationEndpoints.cs:326,393`, `OrderEndpoints.cs:452,566`): el campo nuevo llega a ellas sin trabajo aparte.
- 422 con extensiones: `ApiExceptionHandler.cs:105-112` copia `IHasProblemExtensions.ProblemExtensions` sin pisar `code`; precedente en un dominio: `Modules.Wms.Domain/Inventory/SerialException.cs`.
- El PDF rotula el documento de una parte con «NIT» fijo (`quotation.typ:336`).

### Desviaciones del contrato de la tarjeta (registradas, sin bloqueo)

- **Códigos de error.** La tarjeta propone `quotations.final_consumer.over_simplified_limit`. El repo nombra los errores de facturación por agregado y en singular: `quotation.billing.final_consumer_conflict` y `order.billing.final_consumer_conflict` (`Quotation.cs:1599`, `Order.cs:2805`). Quedan **`quotation.billing.final_consumer_over_limit`**, **`order.billing.final_consumer_over_limit`** y **`pos.sale.final_consumer_over_limit`** (este último, como lo propuso la tarjeta). El frontend los traduce por `code`: la tarjeta `[frontend]` lleva los tres.
- **Límite configurable por empresa.** Se aplica la parte «mientras no exista, 400 €» de la decisión (1): 400 € como constante en un solo lugar (`FinalConsumers`). El campo `simplifiedInvoiceLimit` de la empresa queda fuera de esta rama (ver sección 8): toca el contrato de Companies, su migración, la pantalla de empresas y dos copias congeladas más (cuenta de cobro y caja), y la elección 400/3.000 la tiene que hacer quien conoce la actividad de cada empresa.
- **El límite sólo con moneda `EUR`.** Con empresa `ES` y documento en otra moneda (hoy posible: `OrderWithholdingsApiTests.CreateSpanishCompanyAsync` usa una cuenta en COP) no se compara: no hay tasa de cambio en el dominio. El documento igual sale sin NIT y con «Factura simplificada».

**Antes de desplegar:** confirmar con un asesor fiscal el tope de 400 € y si aplica 3.000 € a alguna empresa.

## 2. Diseño

### 2.1 La regla por país: `BuildingBlocks.Domain`

- **Pieza:** `src/BuildingBlocks/BuildingBlocks.Domain/Identification/FinalConsumers.cs`, namespace `BuildingBlocks.Domain.Identification`, junto a `DocumentTypesByCountry` (misma carpeta, mismo tipo de regla: una tabla por país).
  - `public sealed record FinalConsumerIdentity(string Name, string? IdentificationNumber, bool SimplifiedInvoice, decimal? Limit, string? LimitCurrency)`, con el método `void EnsureWithinLimit(decimal total, string currency, string code)`: lanza `FinalConsumerOverLimitException` cuando `Limit` no es null, `currency` es igual a `LimitCurrency` (ordinal, sin distinguir mayúsculas) y `total > Limit`.
  - `public static class FinalConsumers` con `const string Name = "Consumidor final"`, `const string ColombianIdentificationNumber = "222222222222"`, `const decimal SpanishSimplifiedInvoiceLimit = 400m`, `const string SpanishLimitCurrency = "EUR"` y `static FinalConsumerIdentity For(string? country)`: país recortado y en mayúsculas; vacío o null → regla de `CO`; `"CO"` → (`Name`, `222222222222`, false, null, null); `"ES"` → (`Name`, null, true, 400, `"EUR"`); cualquier otro → (`Name`, null, false, null, null).
- **Excepción:** `src/BuildingBlocks/BuildingBlocks.Domain/Identification/FinalConsumerOverLimitException.cs`: `public sealed class FinalConsumerOverLimitException(string code, decimal limit, string currency) : DomainException(code, ...), IHasProblemExtensions`, con `ProblemExtensions = { ["limit"] = limit, ["currency"] = currency }`. Un solo tipo con el código por parámetro: el código es del agregado que lo lanza, las extensiones son las mismas en los tres. `ApiExceptionHandler` ya la responde 422 con `code` y las dos extensiones; no se toca.
- **Por qué en `BuildingBlocks.Domain`:** Quotations y Pos no se ven entre sí, y la regla del repo dice que una regla compartida por los dos no se copia en cada módulo (`.claude/rules/quotations-pos-catalog.md`, `SnapshotText`). Todos los `Modules.*.Domain` ya referencian `BuildingBlocks.Domain`: ninguna referencia nueva entre proyectos.

### 2.2 Quotations (Domain → Application)

- **Agregados.** `Quotation` y `Order` ganan:
  - `public FinalConsumerIdentity? FinalConsumer => BillsToFinalConsumer ? FinalConsumers.For(BillingAccount?.Country) : null;` (sin columna; se calcula del país ya congelado en la cuenta).
  - `public void EnsureFinalConsumerWithinLimit() => FinalConsumer?.EnsureWithinLimit(Total, Currency, "<código del agregado>");` con `quotation.billing.final_consumer_over_limit` en `Quotation` y `order.billing.final_consumer_over_limit` en `Order`, como constantes `public const string` en cada agregado (junto a donde hoy viven los otros códigos de facturación).
  - Se borra `Modules.Quotations.Domain.FinalConsumer.cs`; los comentarios que la nombran (`Quotation.cs:1592`, `QuotationPdfDocument.cs:148`, `OrdersExportColumnCatalog.cs:132`, `QuotationsDtos.cs` en `BillsToFinalConsumer`) pasan a nombrar `FinalConsumers.For` y la regla por país.
- **Dónde se exige** (mismo patrón que `EnsureBillingIdentified`: el armado y la vista previa no lo exigen, quien escribe o avanza sí):
  - `Quotation.EnsureSendable()` y `Quotation.EnsureConvertibleToOrder()` lo llaman al final (cubren marcar enviada, enviar por WhatsApp, convertir y la vista previa de conversión).
  - `CreateQuotationHandler` (`CreateQuotation.cs:120`) y `SaveQuotationHandler` (`SaveQuotation.cs:115`) lo llaman justo después de `EnsureBillingIdentified()`.
  - `Order.CreateManual` lo llama sobre el pedido que devuelve `Build` (no en `EnsureCreatable`, que también corre en `Order.Preview`).
  - `SaveOrderEditsHandler` (`SaveOrderEdits.cs`) y `AddOrderItemsHandler` (`AddOrderItems.cs`) lo llaman después de `OrderPricingRecalculation.ApplyAsync` y antes de `SaveChangesAsync`: es ahí donde el total ya es el nuevo.
  - `MarkOrderPaidHandler` (`MarkOrderPaid.cs:41-44`) e `InvoiceOrderHandler` (`InvoiceOrder.cs:65-68`) lo llaman junto a `BilledPersonTypeRequired`: un pedido guardado antes del despliegue por encima del tope no se marca pagado ni se factura como simplificada.
  - `Order.FromQuotation` no lo llama: la cotización ya pasó por `EnsureConvertibleToOrder` con el mismo total.
- **Contrato (BFF).** `FinalConsumerDto(string Name, string? IdentificationNumber, bool SimplifiedInvoice)` en `QuotationsDtos.cs` y su par `FinalConsumerResponse` con los mismos campos (el seam de `QuotationResponseComposer`: ningún `*Response` referencia un `*Dto`). `QuotationDto`, `OrderDto`, `QuotationResponse` y `OrderResponse` ganan `FinalConsumer` al lado de `BillsToFinalConsumer`; lo llenan `QuotationMapping.ToDto` y `OrderMapping.ToDto` desde `aggregate.FinalConsumer`, y lo copian `QuotationResponseComposer` y `OrderResponses.ToResponse`. `Limit` no viaja: el frontend no calcula el tope (lo dice el 422). El motivo va escrito en el DTO: *«Viaja resuelto porque el nombre y el documento dependen del país de la empresa facturadora, que la pantalla no tiene en la cuenta de cobro; `null` sin consumidor final para que la pantalla no adivine. `SimplifiedInvoice` dice si el documento se rotula «Factura simplificada».»* El comentario actual de `BillsToFinalConsumer` («Nombre y NIT no viajan: son constantes…») se corrige.
- **PDF.** `QuotationPdfParty` gana `string DocumentNote = ""` (default vacío como `TaxId`). `QuotationPdfDocumentMapper.BillingFor` recibe el `FinalConsumerResponse?` de la respuesta (`quotation.FinalConsumer` / `header.FinalConsumer`) en vez del bool, y arma la parte con su nombre, `TaxId = IdentificationNumber ?? ""` y `DocumentNote = SimplifiedInvoice ? "Factura simplificada" : ""`. En `quotation.typ`, `parte(valor)` imprime `#if valor.documentNote != "" [\ #valor.documentNote]` bajo el nombre. Sin NIT no sale el renglón «NIT» (la plantilla ya lo omite con `taxId == ""`).
- **Excel de pedidos.** `OrdersExportProcessor.BilledNameFor` usa `order.FinalConsumer!.Name` y `BilledIdentificationFor` usa `order.FinalConsumer!.IdentificationNumber ?? string.Empty` en la rama `BilledPartySource.FinalConsumer`.

### 2.3 Pos (Domain → Application → Infrastructure → Bootstrapper)

- `CashSession` congela el país de la empresa al abrir, como ya congela `CompanyChargesVat` (spec 2026-11-17 R4) y el tipo de documento: propiedad `public string? CompanyCountry { get; private set; }`, columna `pos.cash_sessions.company_country varchar(2)` **nullable**. `PosCompanySnapshot` y `PosCompanyRef` ganan `string? Country = null` (al final, con default, para que lo construido sin él compile). `src/Bootstrapper/PosCompanyLookup.ToRef` mapea `company.Country`; `OpenCashSessionHandler` lo pasa al snapshot; `CashSession.Open` lo guarda en mayúsculas.
- **Migración** `AddCashSessionCompanyCountry` en `Modules.Pos.Infrastructure/Persistence/Migrations`: `Up` = sólo `AddColumn<string>(company_country, nullable: true, maxLength: 2)`; `Down` = `DropColumn`. No borra ni pisa nada (regla dura del `Up`). **Aditiva, sin corte:** un pod viejo abre cajas sin país (null), que venden con la regla de `CO`, igual que hoy. Una caja ya abierta al desplegar queda null hasta cerrarse: una empresa `ES` con caja abierta sigue con el NIT colombiano hasta su próximo turno (registrado en el comentario de la migración).
- `PosSale.Create`: con `customer is null`, `var finalConsumer = FinalConsumers.For(session.CompanyCountry);` → `CustomerName = finalConsumer.Name`, `CustomerIdentificationNumber = finalConsumer.IdentificationNumber`; y después de calcular `total`, `finalConsumer.EnsureWithinLimit(total, session.Currency, PosSale.FinalConsumerOverLimitCode)` con `public const string FinalConsumerOverLimitCode = "pos.sale.final_consumer_over_limit"`. Con cliente identificado, nada cambia. La vista previa del POS no lo exige: no sabe si la venta llevará cliente (`PreviewPosSale` no recibe `CustomerId`).
- Se borra `Modules.Pos.Domain/PosFinalConsumer.cs` y la prueba de paridad `PosTypesTests.cs:33-40` (ya no hay dos copias que atar).

### 2.4 Alternativas descartadas

- **Camino corto: dejar las dos constantes y poner un `if (country == "ES")` en cada lector** (PDF, Excel, POS). No: es la duplicación que la tarjeta pide quitar, y Quotations y Pos divergen sin que nada se ponga rojo (precedente `SnapshotText`).
- **Mover `FinalConsumer` a un módulo y referenciarlo desde el otro.** No: Quotations y Pos no se referencian entre sí (`tests/ArchitectureTests`).
- **Leer el país de Companies en cada venta del POS** (`IPosCompanyLookup.FindAsync` en `CreatePosSaleHandler`). No: la caja congela la empresa emisora al abrir (spec POS decisión 7, `PosCompanySnapshot`); una consulta por venta además rompe ese criterio y suma un viaje.
- **Validar el límite en `RecalculateTotals` o en `EnsureCreatable`.** No: corre también en las vistas previas, y un 422 mientras la persona arma el documento le quita a la pantalla el `finalConsumer` que necesita mostrar (mismo motivo por el que `EnsureBillingIdentified` no está en `UpdateDetails`).
- **Campo `simplifiedInvoiceLimit` en la empresa ya en esta rama.** Descartado por ahora: ver sección 1, desviaciones, y sección 8.
- **Una excepción por módulo** (`QuotationsDomainException` con extensiones, otra en Pos). No: serían tres copias del mismo par `limit`/`currency`; `DomainException` + `IHasProblemExtensions` en `BuildingBlocks.Domain` ya es el patrón (`SerialException`).

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
|---|---|
| `FinalConsumers` (regla por país compartida) | `src/BuildingBlocks/BuildingBlocks.Domain/Identification/DocumentTypesByCountry.cs` |
| `FinalConsumerOverLimitException` (422 de dominio con extensiones) | `src/Modules/Wms/Modules.Wms.Domain/Inventory/SerialException.cs` |
| `Quotation`/`Order.EnsureFinalConsumerWithinLimit` y su llamada en los handlers | `Quotation.EnsureBillingIdentified` (`Quotation.cs:1633`) y sus llamadas en `CreateQuotation.cs:120` y `SaveQuotation.cs:115` |
| La exigencia en marcar pagado y facturar | `BilledPersonTypeRequired.EnsureSatisfiedAsync` en `MarkOrderPaid.cs:42` e `InvoiceOrder.cs:66` |
| `FinalConsumer` en DTO y respuesta, con su motivo BFF | `QuotationBillingResponse` y `QuotationResponseComposer.ToBillingResponse` (`QuotationResponseComposer.cs:416-431`); `IsStorePickup`/`BillsToFinalConsumer` en `QuotationsDtos.cs:885-892` |
| Prueba de contrato del campo | `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationFinalConsumerContractTests.cs` |
| `QuotationPdfParty.DocumentNote` y el renglón de la plantilla | `QuotationPdfParty.TaxId` + `parte(valor)` en `quotation.typ:334-339`; prueba `QuotationTemplateTests.TheTemplatePrintsThePartyTaxIdFromItsOwnField` |
| Excel | `OrdersExportProcessor.BilledIdentificationFor` y `OrdersExportProcessorTests.cs:1040-1085` |
| `CashSession.CompanyCountry` congelado y su columna | `CashSession.CompanyChargesVat`, `PosDbContext.cs:56-61` |
| Migración aditiva de la caja | `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/Migrations/20261117064236_AddCashSessionCompanyChargesVat.cs` |
| Prueba de migración de la caja | `tests/Modules/Pos/Modules.Pos.IntegrationTests/CashSessionChargesVatMigrationTests.cs` |
| Adaptador hacia Companies | `src/Bootstrapper/PosCompanyLookup.cs` (y `QuotationCompanyLookup.cs`, que ya mapea `company.Country`) |
| Evidencia API | `tests/Shared/ApiEvidence.cs`, usado en `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrFileDownloadPermissionApiTests.cs` |
| Caja en EUR en una prueba | `PosSaleApiTests.cs:539-551` (`UPDATE tenancy.tenants SET default_currency = 'EUR'` antes de abrir) |
| Empresa española en una prueba | `OrderWithholdingsApiTests.CreateSpanishCompanyAsync` (`:612-631`), con cuenta en `EUR` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: capas Domain → Application → Infrastructure → Api; BFF con el motivo del campo escrito en el DTO; las colecciones y los campos de forma fija viajan siempre (`finalConsumer` viaja `null`, no se omite); 422 de dominio con código vía `DomainException` y mapeo central en `src/Api/ApiExceptionHandler.cs`; ningún status armado a mano.
- `CLAUDE.md` § Reglas duras: el `Up` de una migración nunca borra datos (la de Pos sólo agrega una columna nullable); TDD con RED y GREEN literales; no inventar (códigos y campos quedan escritos aquí); commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición, nunca con `Set-Content` de PowerShell 5.1; `dotnet build | tail` esconde el exit code.
- `.claude/rules/quotations-pos-catalog.md`: «No copies la regla en un módulo —la copia de Pos ya se retiró una vez—: Quotations y Pos no se ven entre sí» (`SnapshotText` en `BuildingBlocks.Domain`); `Pos` necesita la capacidad `pos` en pruebas (`PosApiHarness.EnablePosAsync`).
- `.claude/rules/customers.md`: la tabla por país de documentos vive una sola vez en `BuildingBlocks.Domain/Identification` (`DocumentTypesByCountry`): `FinalConsumers` va a su lado.
- `.claude/rules/build-y-despliegue.md`: toda migración es expand/contract y el handoff dice si es aditiva (lo es: sección 2.3); las migraciones se generan con `dotnet ef migrations add AddCashSessionCompanyCountry --project src/Modules/Pos/Modules.Pos.Infrastructure --context PosDbContext -o Persistence/Migrations`.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva va en `*.UnitTests`; un host con Postgres sólo para HTTP y base; endurecer una regla de dominio rompe pruebas de integración que arman cuerpos a mano (barrer las que facturan a consumidor final con empresa `ES` en `EUR` y totales > 400); `$env:Seed__Enabled = "false"`.
- `.claude/rules/siigo.md`: el flujo de Siigo es colombiano y no cambia; el Excel de pedidos lo importa `ritual-botanico-backend` para empresas colombianas, cuyo contenido no cambia (C1).
- `.claude/rules/tenancy-y-servicios.md`: un tenant con país `ES` nace en `EUR` (`TenantCurrencies.ForCountry`), que es el caso normal de la caja española.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.33.0/docs/evidencia.md`: evidencia API en `TestResults/evidencia/<prueba>.json`, sólo datos de seed, con `ApiEvidence.WriteAsync`.

## 5. Archivos

**BuildingBlocks**

- `src/BuildingBlocks/BuildingBlocks.Domain/Identification/FinalConsumers.cs` (nuevo): `FinalConsumers.For(country)`, `FinalConsumerIdentity` y su `EnsureWithinLimit`.
- `src/BuildingBlocks/BuildingBlocks.Domain/Identification/FinalConsumerOverLimitException.cs` (nuevo): 422 de dominio con `limit` y `currency`.

**Quotations**

- `src/Modules/Quotations/Modules.Quotations.Domain/FinalConsumer.cs` (borrar).
- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`: `FinalConsumer`, `EnsureFinalConsumerWithinLimit`, código `quotation.billing.final_consumer_over_limit`, llamadas en `EnsureSendable` y `EnsureConvertibleToOrder`, comentario de `EnsureBillingIsConsistent`.
- `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs`: `FinalConsumer`, `EnsureFinalConsumerWithinLimit`, código `order.billing.final_consumer_over_limit`, llamada en `CreateManual`.
- `src/Modules/Quotations/Modules.Quotations.Domain/OrdersExportColumnCatalog.cs`: comentario de `billing_*` con la regla por país.
- `src/Modules/Quotations/Modules.Quotations.Application/CreateQuotation.cs` y `SaveQuotation.cs`: exigir el límite tras `EnsureBillingIdentified`.
- `src/Modules/Quotations/Modules.Quotations.Application/SaveOrderEdits.cs` y `AddOrderItems.cs`: exigir el límite tras el recálculo.
- `src/Modules/Quotations/Modules.Quotations.Application/MarkOrderPaid.cs` e `InvoiceOrder.cs`: exigir el límite junto a `BilledPersonTypeRequired`.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationsDtos.cs`: `FinalConsumerDto`, `FinalConsumerResponse`, campo en `QuotationDto` y `QuotationResponse` con su motivo BFF; corrige el comentario de `BillsToFinalConsumer`.
- `src/Modules/Quotations/Modules.Quotations.Application/OrdersDtos.cs`: campo en `OrderDto` y `OrderResponse`.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationMapping.cs` y `OrderMapping.cs`: llenan el DTO desde el agregado.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationResponseComposer.cs` y `OrderResponseComposer.cs` (`OrderResponses.ToResponse`): copian DTO → respuesta.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfDocument.cs`: `QuotationPdfParty.DocumentNote` y su comentario; corrige el de `TaxId`.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfDocumentMapper.cs`: `BillingFor` desde `FinalConsumerResponse`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Pdf/quotation.typ`: renglón `documentNote` en `parte(valor)`.
- `src/Modules/Quotations/Modules.Quotations.Application/OrdersExportProcessor.cs`: nombre y documento desde `order.FinalConsumer`.

**Pos y Bootstrapper**

- `src/Modules/Pos/Modules.Pos.Domain/PosFinalConsumer.cs` (borrar).
- `src/Modules/Pos/Modules.Pos.Domain/PosCompanySnapshot.cs`: `Country`.
- `src/Modules/Pos/Modules.Pos.Domain/CashSession.cs`: `CompanyCountry` congelado en `Open`.
- `src/Modules/Pos/Modules.Pos.Domain/PosSale.cs`: consumidor final por país y límite con `pos.sale.final_consumer_over_limit`.
- `src/Modules/Pos/Modules.Pos.Application/IPosCompanyLookup.cs`: `PosCompanyRef.Country`.
- `src/Modules/Pos/Modules.Pos.Application/OpenCashSession.cs`: pasa el país al snapshot.
- `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/PosDbContext.cs`: columna `company_country` (máx. 2).
- `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/Migrations/<timestamp>_AddCashSessionCompanyCountry.cs` (+ `.Designer.cs` y `PosDbContextModelSnapshot.cs`): `Up` sólo `AddColumn` nullable.
- `src/Bootstrapper/PosCompanyLookup.cs`: mapea `company.Country`.

**Pruebas**

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/FinalConsumersTests.cs` (nuevo): la tabla por país y el límite.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationTests.cs` y `OrderTests.cs`: identidad resuelta y límite en las transiciones.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/CreateQuotationHandlerTests.cs`, `MarkOrderPaidHandlerTests.cs`, `OrderInvoicingHandlerTests.cs`: el 422 en cada handler.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationFinalConsumerContractTests.cs` y `OrderResponseComposerTests.cs`: el campo `finalConsumer` en el JSON.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationPdfDocumentMapperTests.cs`, `OrderPdfDocumentMapperTests.cs`, `QuotationTemplateTests.cs`: PDF por país (reemplaza los usos de `FinalConsumer.*`).
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrdersExportProcessorTests.cs`: Excel por país (reemplaza los usos de `FinalConsumer.*`).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/FinalConsumerByCountryApiTests.cs` (nuevo): HTTP de cotización y pedido, con evidencia.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs`: helper de empresa con país, tipo de documento y moneda por parámetro (generaliza `CreateCompanyWithBankAccountAsync` con `country`/`documentType` opcionales, default `CO`/`NIT`).
- `tests/Modules/Pos/Modules.Pos.UnitTests/PosTypesTests.cs`: quita la paridad de constantes.
- `tests/Modules/Pos/Modules.Pos.UnitTests/PosSaleTests.cs`, `CashSessionTests.cs`, `RegisterHandlersTests.cs`: consumidor final por país, límite y país congelado.
- `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosApiHarness.cs`: `CreateCompanyAsync` con `country`/`documentType` opcionales (default `CO`/`NIT`).
- `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosFinalConsumerApiTests.cs` (nuevo): HTTP de la venta, con evidencia.
- `tests/Modules/Pos/Modules.Pos.IntegrationTests/CashSessionCompanyCountryMigrationTests.cs` (nuevo): una caja anterior a la columna queda sin país y vende con la regla de `CO`.

## 6. Pasos

Carpeta de evidencia: `TestResults/evidencia` (relativa a la raíz del worktree; la escribe `ApiEvidence.WriteAsync`).

Archivos de evidencia esperados (los nombra cada paso que los deja):

- `Quotations_preview_final_consumer_es.json`
- `Quotations_save_final_consumer_es_over_limit.json`
- `Orders_detail_final_consumer_co.json`
- `Orders_create_final_consumer_es_over_limit.json`
- `Pos_sale_final_consumer_es_without_document.json`
- `Pos_sale_final_consumer_es_over_limit.json`

Cada tarea es un commit `feat(...)`/`refactor(...)`/`test(...)` con RED y GREEN literales en la tarjeta. El RED de compilación no levanta contenedores; la integración corre en GREEN filtrada por nombre de prueba.

### Bloque A — la regla y el dominio de Quotations (un implementador)

**A1. `FinalConsumers` en `BuildingBlocks.Domain`** (C1–C4, C9).
- RED, en `FinalConsumersTests.cs`:
  - `ColombiaKeepsTheGenericNit`: `For("CO")` da `Consumidor final`, `222222222222`, `SimplifiedInvoice == false`, `Limit == null`.
  - `ABlankOrNullCountryUsesTheColombianRule`: `For(null)`, `For("")`, `For(" co ")` dan lo mismo que `"CO"`.
  - `SpainHasNoDocumentAndASimplifiedInvoiceUpTo400Euros`: `For("es")` da `IdentificationNumber == null`, `SimplifiedInvoice == true`, `Limit == 400m`, `LimitCurrency == "EUR"`.
  - `AnotherCountryHasNoDocumentAndNoLimit`: `For("CR")` y `For("US")` dan `null`, `false`, `Limit == null`.
  - `OverTheSpanishLimitThrowsWithLimitAndCurrency`: `For("ES").EnsureWithinLimit(400.01m, "EUR", "x.code")` lanza `FinalConsumerOverLimitException` con `Code == "x.code"` y `ProblemExtensions` `limit = 400m`, `currency = "EUR"`.
  - `TheSpanishLimitIsInclusive`: 400m en `EUR` no lanza.
  - `TheSpanishLimitOnlyAppliesInEuros`: 5000m en `COP` no lanza.
  - `NoOtherCountryHasALimit`: `For("CO").EnsureWithinLimit(1_000_000m, "EUR", "x")` no lanza.
- GREEN: crear `FinalConsumers.cs` y `FinalConsumerOverLimitException.cs` (sección 2.1).

**A2. Identidad y límite en `Quotation` y `Order`** (C2, C3, C6, C7, C9).
- RED, en `QuotationTests.cs`:
  - `ASpanishFinalConsumerQuotationResolvesWithoutDocument`: cuenta con `Country = "ES"` y `BillsToFinalConsumer` → `quotation.FinalConsumer` sin documento y simplificada.
  - `AFinalConsumerQuotationWithoutBillingAccountUsesTheColombianRule`: sin cuenta → `222222222222`.
  - `AnAccountWithoutCountryUsesTheColombianRule`: cuenta con `Country = null` → `222222222222`.
  - `AQuotationNotBilledToTheFinalConsumerHasNone`: `FinalConsumer == null`.
  - `SendingASpanishFinalConsumerQuotationOverTheLimitIs422`: EUR, total > 400 → `EnsureSendable` lanza con `quotation.billing.final_consumer_over_limit`.
  - `ConvertingASpanishFinalConsumerQuotationOverTheLimitIs422`: igual con `EnsureConvertibleToOrder`.
- RED, en `OrderTests.cs`:
  - `CreatingAManualSpanishFinalConsumerOrderOverTheLimitIs422`: `Order.CreateManual` lanza con `order.billing.final_consumer_over_limit`.
  - `TheManualOrderPreviewDoesNotEnforceTheLimit`: `Order.Preview` con los mismos datos no lanza y `FinalConsumer.SimplifiedInvoice` es `true`.
  - `AColombianFinalConsumerOrderKeepsTheGenericNit`.
- GREEN: sección 2.2, «Agregados» y «Dónde se exige» para `EnsureSendable`, `EnsureConvertibleToOrder` y `CreateManual`. Borrar `FinalConsumer.cs` y cambiar sus lectores (`QuotationPdfDocumentMapper`, `OrdersExportProcessor`) a `FinalConsumers.Name`/`ColombianIdentificationNumber` sólo para que compile; el cambio por país de esos lectores es B2. Las pruebas existentes que nombran `FinalConsumer.*` pasan a `FinalConsumers.*`.

**A3. El límite en los handlers** (C6, C7).
- RED:
  - `CreateQuotationHandlerTests.CreatingASpanishFinalConsumerQuotationOverTheLimitIs422`: el handler lanza con `quotation.billing.final_consumer_over_limit` y no persiste.
  - `MarkOrderPaidHandlerTests.MarkingPaidASpanishFinalConsumerOrderOverTheLimitIs422`: pedido guardado sobre el tope → lanza `order.billing.final_consumer_over_limit`, no cambia el estado.
  - `OrderInvoicingHandlerTests.InvoicingASpanishFinalConsumerOrderOverTheLimitIs422`: igual al facturar.
- GREEN: las llamadas de la sección 2.2 en `CreateQuotation.cs`, `SaveQuotation.cs`, `SaveOrderEdits.cs`, `AddOrderItems.cs`, `MarkOrderPaid.cs` e `InvoiceOrder.cs`. `SaveQuotation`, `SaveOrderEdits` y `AddOrderItems` los cubre la integración de C1 (pruebas de abajo, B3).

Revisión del bloque A antes de seguir.

### Bloque B — contrato, PDF, Excel e integración de Quotations (un implementador)

**B1. `finalConsumer` en las respuestas** (C5).
- RED:
  - `QuotationFinalConsumerContractTests.TheResponseCarriesTheResolvedFinalConsumer`: una `QuotationResponse` de empresa `ES` serializada con `JsonSerializerDefaults.Web` trae `"finalConsumer":{"name":"Consumidor final","identificationNumber":null,"simplifiedInvoice":true}`.
  - `QuotationFinalConsumerContractTests.TheFinalConsumerIsNullWhenNotBilledToIt`: con `billsToFinalConsumer: false` la clave existe y vale `null`.
  - `QuotationFinalConsumerContractTests.AColombianResponseCarriesTheGenericNit`.
  - `OrderResponseComposerTests.TheOrderResponseCarriesTheResolvedFinalConsumer`.
- GREEN: `FinalConsumerDto`/`FinalConsumerResponse`, mapeos y compositores (sección 2.2, «Contrato»), con el motivo BFF en el DTO.

**B2. PDF y Excel por país** (C1, C3, C4).
- RED:
  - `QuotationPdfDocumentMapperTests.ASpanishFinalConsumerPrintsSimplifiedInvoiceWithoutTaxId`: `Billing.TaxId == ""` y `Billing.DocumentNote == "Factura simplificada"`.
  - `QuotationPdfDocumentMapperTests.AColombianFinalConsumerKeepsTheGenericNit`: `TaxId == "222222222222"`, `DocumentNote == ""`.
  - `OrderPdfDocumentMapperTests.ASpanishFinalConsumerOrderPrintsSimplifiedInvoice`.
  - `QuotationTemplateTests.TheTemplatePrintsThePartyDocumentNote`: la plantilla compila, `data.billing.documentNote` llega y la fuente contiene `valor.documentNote`.
  - `OrdersExportProcessorTests.ASpanishFinalConsumerLeavesTheBillingIdentificationEmpty`: `billing_name` = `Consumidor final`, `billing_identification_number` = `""`.
  - `OrdersExportProcessorTests.AnotherCountryFinalConsumerLeavesTheBillingIdentificationEmpty`.
- GREEN: `QuotationPdfParty.DocumentNote`, `BillingFor`, `quotation.typ`, `OrdersExportProcessor` (sección 2.2).

**B3. Integración de Quotations con evidencia** (C1, C3, C5, C6, C7).
Clase nueva `FinalConsumerByCountryApiTests`, con el host que usan las vecinas (`OrderWithholdingsApiTests`), empresa `ES` con cuenta `EUR` y documento `NIF` (helper del harness), y producto con precio EUR como `QuotationItemApiTests`:
- `PreviewOfASpanishFinalConsumerQuotationHasNoDocument`: `POST /quotations/preview` → 200, `finalConsumer.identificationNumber == null`, `simplifiedInvoice == true`. Deja `Quotations_preview_final_consumer_es.json`.
- `SavingASpanishFinalConsumerQuotationOverTheLimitIs422`: `PUT /quotations/{id}` con total > 400 € → 422, `code == "quotation.billing.final_consumer_over_limit"`, `limit == 400`, `currency == "EUR"`. Deja `Quotations_save_final_consumer_es_over_limit.json`.
- `AColombianFinalConsumerOrderKeepsTheGenericNit`: pedido de empresa `CO` → `GET /orders/{id}` → `order.finalConsumer.identificationNumber == "222222222222"`, `simplifiedInvoice == false`. Deja `Orders_detail_final_consumer_co.json`.
- `CreatingASpanishFinalConsumerOrderOverTheLimitIs422`: `POST /orders` → 422 `order.billing.final_consumer_over_limit`. Deja `Orders_create_final_consumer_es_over_limit.json`.
- `AddingItemsOverTheLimitToASpanishFinalConsumerOrderIs422`: `POST /orders/{id}/items` que pasa el tope → 422 con el mismo código (sin evidencia).
- `SavingEditsOverTheLimitOnASpanishFinalConsumerOrderIs422`: `PUT /orders/{id}` → 422 (sin evidencia).
- GREEN: lo de A y B1; si algo falla aquí es un hueco de A3. Barrer las pruebas de integración de Quotations que facturan a consumidor final con empresa `ES` en `EUR` (regla «endurecer una regla de dominio»).

Revisión del bloque B antes de seguir.

### Bloque C — POS (un implementador)

**C1. País congelado en la caja.**
- RED:
  - `CashSessionTests.OpeningFreezesTheCompanyCountry`: `CashSession.Open` con snapshot `Country = "es"` deja `CompanyCountry == "ES"`.
  - `RegisterHandlersTests.OpeningASessionCopiesTheCompanyCountry`: el handler de abrir caja pasa el país del `PosCompanyRef` (doble del puerto, como las vecinas).
  - `CashSessionCompanyCountryMigrationTests.ASessionOpenedBeforeTheColumnHasNoCountry`: migrar hasta la anterior, insertar una caja, migrar a la última → `company_country` es `NULL` y la caja sigue legible.
- GREEN: sección 2.3 (snapshot, ref, adaptador, handler, `CashSession`, `PosDbContext`, migración generada con el factory de diseño; revisar que el `Up` sólo agregue la columna).

**C2. Consumidor final y límite en la venta** (C1, C2, C4, C8, C9).
- RED, en `PosSaleTests.cs`:
  - `ASaleWithoutCustomerInAColombianRegisterKeepsTheGenericNit`.
  - `ASaleWithoutCustomerInARegisterWithoutCountryUsesTheColombianRule`.
  - `ASaleWithoutCustomerInASpanishRegisterHasNoDocument`: `CustomerIdentificationNumber == null`, nombre `Consumidor final`.
  - `ASaleWithoutCustomerInAnotherCountryRegisterHasNoDocument`.
  - `ASaleWithoutCustomerInASpanishEuroRegisterOverTheLimitIs422`: lanza `FinalConsumerOverLimitException` con `pos.sale.final_consumer_over_limit`, `limit = 400`, `currency = "EUR"`.
  - `ASaleWithACustomerInASpanishRegisterHasNoLimit`.
- GREEN: `PosSale.Create` (sección 2.3); borrar `PosFinalConsumer.cs` y la paridad de `PosTypesTests.cs`.

**C3. Integración del POS con evidencia** (C8).
Clase nueva `PosFinalConsumerApiTests` (`PosApiHarness.EnablePosAsync`, empresa `ES`/`NIF` del harness, tenant en `EUR` antes de abrir la caja como `PosSaleApiTests.cs:539-551`, productos con precio EUR):
- `ASaleWithoutCustomerInASpanishRegisterHasNoDocument`: `POST` de la venta sin `customerId` → 201, `customer.identificationNumber == null`. Deja `Pos_sale_final_consumer_es_without_document.json`.
- `ASaleWithoutCustomerInASpanishRegisterOverTheLimitIs422`: total > 400 € → 422 `pos.sale.final_consumer_over_limit` con `limit` y `currency`. Deja `Pos_sale_final_consumer_es_over_limit.json`.
- GREEN: lo de C1–C2.

Revisión del bloque C y revisión fuerte de toda la rama al final (sesión que cierra).

### Cobertura

| Criterio | Pasos |
|---|---|
| C1 | A1, A2, B2, B3 (`Orders_detail_final_consumer_co.json`), C2 |
| C2 | A1, A2, C1 (migración), C2 |
| C3 | A1, A2, B1, B2, B3 (`Quotations_preview_final_consumer_es.json`) |
| C4 | A1, B2, C2 |
| C5 | B1, B3 |
| C6 | A2, A3, B3 (`Quotations_save_final_consumer_es_over_limit.json`) |
| C7 | A2, A3, B3 (`Orders_create_final_consumer_es_over_limit.json`) |
| C8 | C2, C3 (`Pos_sale_final_consumer_es_without_document.json`, `Pos_sale_final_consumer_es_over_limit.json`) |
| C9 | A1, A2, C2 (los dos archivos borrados; el build lo demuestra) |
| C10 | Sin cambio en `SiigoOrderSource.cs` ni en el request; B1 conserva `billsToFinalConsumer` |

**Entrega al otro repo (la hace quien cierra la rama):** tarjeta `[frontend]` con `finalConsumer` y los tres códigos finales (`quotation.billing.final_consumer_over_limit`, `order.billing.final_consumer_over_limit`, `pos.sale.final_consumer_over_limit`, extensiones `limit` y `currency`), enlazando el spec del frontend (commit 94c00700), que nombraba otro código.

## 7. Atajos prohibidos

- Dejar `FinalConsumer` y `PosFinalConsumer` y meter un `if (country == "ES")` en cada lector, o una tercera copia de la tabla por país.
- Leer el país de Companies en cada venta en vez de congelarlo en la caja.
- Validar el límite en `RecalculateTotals`, `EnsureCreatable` o en las vistas previas (rompe la pantalla mientras se arma el documento).
- Armar el 422 a mano en un endpoint o un handler, o meter `limit`/`currency` en el mensaje en vez de las extensiones.
- Un `catch` que convierta el 422 en otra cosa, o un caso especial para el total exacto de una prueba.
- Duplicar el número 400 o la moneda `EUR` fuera de `FinalConsumers`, incluido en las pruebas: las pruebas usan literales independientes (400m, `"EUR"`), no `FinalConsumers.SpanishSimplifiedInvoiceLimit` para calcular lo esperado.
- Agregar al contrato un campo con el tope (`limit` en `finalConsumer`): el frontend no calcula el límite.
- Un `Up` que haga algo más que agregar la columna nullable (ni rellenarla con `UPDATE` sobre otro esquema).
- Pruebas que simulen el agregado o `FinalConsumers` (sólo se simulan los puertos, como las vecinas), o que afirmen el valor esperado con la misma función que lo calcula.
- Evidencia tomada a mano.
- Datos reales en un .json: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- El texto del mensaje en inglés de `FinalConsumerOverLimitException` (el que va en `detail`), siempre que no imprima datos del cliente.
- El orden exacto de la llamada al límite dentro de cada handler, siempre después del recálculo de totales y antes de persistir.
- Si generaliza `CreateCompanyWithBankAccountAsync` del harness o agrega uno nuevo para la empresa española, mientras quede uno solo.
- Los nombres de las variables y la forma interna de `FinalConsumers.For` (switch o diccionario).
- Fuera de esta rama, registrado para el owner (no lo implementes): el campo `simplifiedInvoiceLimit` de la empresa facturadora con default 400 € y opción 3.000 € (decisión (1) de la tarjeta). Necesita columna en `companies.companies` con default 400 (`Up` sin borrado), su contrato en Companies, la pantalla de empresas, y congelarlo en `QuotationBillingAccount` y en `CashSession`. Hasta entonces rige la constante de `FinalConsumers`. También fuera: el rótulo «NIT» fijo de `quotation.typ:336` para una parte de facturación propia de una empresa no colombiana.
