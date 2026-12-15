# Límite de factura simplificada: endpoints de ítems de cotización y camino de facturación de Siigo

Rama `fix/simplified-invoice-limit-gaps` (sale de `develop` `2aae494da`). Tarjeta: https://trello.com/c/AzqIwsbN. Plan cerrado: el
implementador no decide nada fuera de la sección 8. Sin migración. Sin cambio de contrato: mismos códigos
(`quotation.billing.final_consumer_over_limit`, `order.billing.final_consumer_over_limit`) y mismas extensiones (`limit`,
`currency`) que dejó `docs/superpowers/specs/2026-12-12-final-consumer-by-country-design.md`.

## 1. Qué y por qué

Tarjeta, copiada tal cual (criterios de aceptación):

> 1. Endpoints de ítems de cotización (QuotationEndpoints.cs ~458 y ~479): AddQuotationItem.cs, BatchUpdateQuotationItems.cs y
>    UpdateQuotationItem cambian el total y persisten sin llamar a quotation.EnsureFinalConsumerWithinLimit(). Una cotización ES a
>    consumidor final puede quedar guardada sobre 400 €; enviar y convertir sí la frenan. El XML doc del método dice «Lo llaman
>    quienes escriben o avanzan».
> 2. ExternalOrderInvoicingService.GetForInvoicingAsync (~36-39) repite las guardas de InvoiceOrderHandler pero no
>    order.EnsureFinalConsumerWithinLimit(). Único consumidor: SiigoOrderSource (Colombia): riesgo bajo, pero los dos caminos deben
>    quedar iguales.
> 3. Limpieza: SpanishFinalConsumerRowOverTheLimit() está copiado en MarkOrderPaidHandlerTests y OrderInvoicingHandlerTests: moverlo
>    a OrderBuilders. Y un comentario desplazado en OrderTests.cs (el de «Con cuenta, el cálculo previo…» quedó sobre
>    SpanishAccount).
>
> Cómo: TDD, una prueba por camino (cotización ES en EUR sobre 400 € por cada endpoint de ítems → 422
> `quotation.billing.final_consumer_over_limit`; facturar por el servicio externo → 422 `order.billing.final_consumer_over_limit`).
> Sin cambio de contrato: mismos códigos.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: API

### Criterios de aceptación

- **C1. Ítems de cotización.** Una cotización `billsToFinalConsumer` con cuenta de cobro de empresa `ES` en `EUR` cuyo total, ya
  recalculado, pase de 400 responde 422 `quotation.billing.final_consumer_over_limit` (extensiones `limit` = 400 y `currency` =
  `"EUR"`) en `POST /quotations/{id}/items`, `PUT /quotations/{id}/items/{itemId}` y `POST /quotations/{id}/items/batch`, y no se
  persiste nada: la cotización conserva sus líneas, su total y su versión.
- **C2. Servicio externo.** `ExternalOrderInvoicingService.GetForInvoicingAsync` lanza `order.billing.final_consumer_over_limit`
  para un pedido `billsToFinalConsumer` de empresa `ES` en `EUR` guardado sobre el tope, en el mismo orden de guardas que
  `InvoiceOrderHandler` (después de `EnsureCanInvoice`, antes de `BilledPersonTypeRequired`).
- **C3. Limpieza.** `SpanishFinalConsumerRowOverTheLimit` vive una sola vez, en `OrderBuilders` (`QuotationsTestDoubles.cs`), y lo
  usan `MarkOrderPaidHandlerTests`, `OrderInvoicingHandlerTests` y la prueba nueva de C2. El comentario «Con cuenta, el cálculo
  previo es el de siempre…» de `OrderTests.cs` vuelve a la prueba que describe, `APreviewWithAnAccountTakesTheAccountCurrency`
  (lo dejó desplazado `bf6ba2830`).

### Verificado en el código (2026-12-11, `2aae494da`)

- Las rutas: `QuotationEndpoints.cs:99` (`POST …/items`), `:110` (`POST …/items/batch`), `:118` (`PUT …/items/{itemId}`), `:126`
  (`DELETE …/items/{itemId}`). Los números de línea de la tarjeta (~458, ~479) son de los métodos que las atienden.
- `AddQuotationItemHandler` (`AddQuotationItem.cs:97-100`), `UpdateQuotationItemHandler` (`UpdateQuotationItem.cs:104-107`) y
  `BatchUpdateQuotationItemsHandler` (`BatchUpdateQuotationItems.cs:176-182`) recalculan con `QuotationPricingRecalculation.ApplyAsync`
  y guardan sin llamar a `EnsureFinalConsumerWithinLimit`.
- **También `RemoveQuotationItemHandler` (`RemoveQuotationItem.cs:78-81`), que la tarjeta no nombra:** su propio comentario dice que
  quitar una línea mueve el tramo de las que agrupan con ella y puede hacer caer el mínimo de compra; las que quedan pueden perder
  el descuento y el total puede subir. Se incluye (sección 2, desviación registrada).
- Los callers ya hechos que sirven de modelo: `SaveQuotation.cs:117`, `CreateQuotation.cs:123`, `AddOrderItems.cs:122` y
  `SaveOrderEdits.cs:503` (los dos últimos, justo después del recálculo y antes de guardar), `InvoiceOrder.cs:67`, `MarkOrderPaid.cs:43`.
- `ExternalOrderInvoicingService.GetForInvoicingAsync` (`ExternalOrderInvoicingService.cs:36-39`): `EnsureCanInvoice`,
  `BilledPersonTypeRequired`, `BilledCustomerFieldsRequired`; falta el límite.
- `SiigoInvoiceSupport.LoadAsync` llama `ISiigoOrderSource.GetAsync` → `GetForInvoicingAsync` **antes** de su chequeo de moneda
  (`InvoiceCurrencyUnsupported`, sólo `COP`). Lo usan `IssueSiigoInvoice.cs:187`, `PreviewSiigoInvoice.cs:31` y
  `SiigoInvoiceAvailability.cs:41`; este último sólo atrapa tres códigos de Siigo, así que hoy un 422 de `EnsureCanInvoice` ya sube
  tal cual desde la disponibilidad. El código nuevo sigue ese mismo camino.
- `SpanishFinalConsumerRowOverTheLimit` está copiado idéntico en `MarkOrderPaidHandlerTests.cs:292-301` y
  `OrderInvoicingHandlerTests.cs:207-216`. `OrderBuilders` (`QuotationsTestDoubles.cs:1782-1816`) recibe `tenantId`, `advisorId` y
  `now` por parámetro.
- `OrderTests.cs:271` (comentario) queda sobre `SpanishAccount` (`:272`); la prueba que describe está en `:329`.

### Desviaciones registradas (sin bloqueo)

- **`DELETE /quotations/{id}/items/{itemId}` también exige el límite**, aunque la tarjeta nombra tres rutas: es la cuarta ruta de
  ítems que recalcula y guarda, y quitar una línea puede subir el total (arriba). Mismo código, sin cambio de contrato.
- **Siigo, efecto visible:** con el límite en `GetForInvoicingAsync`, un pedido `ES` en `EUR` sobre el tope responde 422
  `order.billing.final_consumer_over_limit` en la vista previa, la disponibilidad y la emisión de Siigo, donde antes llegaba al
  chequeo de moneda (`siigo.invoice.currency_unsupported` o `available: false`). Es el mismo comportamiento que ya tienen las demás
  guardas del pedido (`EnsureCanInvoice` también corre antes de la moneda). Siigo es colombiano y factura sólo en `COP`: ningún tenant
  real llega ahí con `EUR`.

## 2. Diseño

### 2.1 Ítems de cotización (Quotations, capa Application)

- **Pieza:** una línea `quotation.EnsureFinalConsumerWithinLimit();` en `AddQuotationItemHandler`, `UpdateQuotationItemHandler`,
  `BatchUpdateQuotationItemsHandler` y `RemoveQuotationItemHandler`, **después** de `QuotationPricingRecalculation.ApplyAsync` y
  **antes** de `unitOfWork.SaveChangesAsync`, con el comentario de una línea que ya usan `AddOrderItems.cs:121` y `SaveOrderEdits.cs:502`.
  Es el patrón de los handlers que escriben (spec del consumidor final §2.2, «Dónde se exige»): el dominio expone la regla y el
  handler la exige donde el total ya es el definitivo. El 422 lo arma `ApiExceptionHandler` desde `FinalConsumerOverLimitException`
  (`IHasProblemExtensions`); ningún handler arma status.
- **Nada se persiste si lanza:** el historial (`repository.AddHistoryEntry`) y la auditoría por outbox (`auditPublisher.Publish`) que
  esos handlers registran antes del recálculo quedan pendientes en la unidad de trabajo y se descartan con ella, como en
  `AddOrderItemsHandler`. No se reordena el handler.
- **`Quotation.EnsureFinalConsumerWithinLimit`, XML doc** (`Quotation.cs:436-441`): la lista de quienes lo llaman suma «las rutas de
  ítems (agregar, cambiar cantidad, quitar y la tanda)». Sin cambio de código en el dominio.
- **Fuera:** `QuotationVariantDeletion` (`QuotationVariantDeletion.cs:81-84`) también recalcula, pero corre dentro de la transacción
  del borrado de un producto del catálogo (lo abre `Bootstrapper`); un 422 ahí frenaría borrar un producto por una razón ajena al
  catálogo. Enviar y convertir siguen frenando esa cotización (`EnsureSendable`, `EnsureConvertibleToOrder`).

### 2.2 Servicio externo (Quotations, capa Application)

- **Pieza:** `order.EnsureFinalConsumerWithinLimit();` en `ExternalOrderInvoicingService.GetForInvoicingAsync`, entre
  `order.EnsureCanInvoice(...)` y `BilledPersonTypeRequired.EnsureSatisfiedAsync(...)`, con el mismo comentario que
  `InvoiceOrder.cs:66` («Un pedido guardado antes del tope no se factura como factura simplificada»). El resumen de la clase ya dice
  que repite las precondiciones de `InvoiceOrderHandler`: queda cierto sin tocarlo.
- `MarkInvoicedAsync` no lo exige: marca una factura que ya existe afuera, como hoy no exige el pago (resumen de la clase).

### 2.3 Limpieza de pruebas

- `OrderBuilders.SpanishFinalConsumerOverTheLimit(Guid tenantId, MemberId advisorId, DateTimeOffset now)` en
  `QuotationsTestDoubles.cs`, con el cuerpo y el comentario de las copias actuales (`Order.Preview`, cuenta `ES`/`EUR` derivada de
  `OrderBuilders.BillingAccount`, una línea de 500, comprobante de 1.000). Las dos copias privadas se borran y sus pruebas llaman al
  builder.
- `OrderTests.cs`: el comentario de `:271` pasa encima de `[Fact]` de `APreviewWithAnAccountTakesTheAccountCurrency`.

### 2.4 Alternativas descartadas

- **Camino corto: no tocar las rutas de ítems porque enviar y convertir ya frenan.** No: la tarjeta pide que no quede guardada sobre
  el tope, y el XML doc del método dice que lo exigen quienes escriben.
- **Exigirlo en el dominio, dentro de `Quotation.AddItem`/`UpdateItemQuantity`/`RemoveItem`.** No: ahí el total es provisional —el
  recálculo de tramos y mínimo de compra viene después (comentarios de los cuatro handlers)— y daría 422 o dejaría pasar con el
  total equivocado.
- **Exigirlo dentro de `QuotationPricingRecalculation.ApplyAsync`.** No: lo comparten `QuotationEditsApplication` (que usa también
  el cálculo previo, donde no debe lanzar: `SaveQuotation.cs:112-114`) y `QuotationVariantDeletion` (sección 2.1).
- **Un decorador o interceptor de la unidad de trabajo que valide antes de guardar.** No: lógica escondida fuera del handler, patrón
  que el repo no usa (sería cambio de arquitectura).
- **Dejar `RemoveQuotationItemHandler` fuera porque la tarjeta no lo nombra.** No: deja abierto el mismo hueco por la cuarta ruta.
- **Exigirlo en `SiigoOrderSource` o en `SiigoInvoiceSupport`.** No: la regla es del pedido de Quotations; Siigo no la conoce, y los
  dos caminos de facturación (manual y externo) deben quedar iguales en el mismo módulo.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
|---|---|
| Llamada al límite tras el recálculo en las cuatro rutas de ítems | `src/Modules/Quotations/Modules.Quotations.Application/AddOrderItems.cs:117-122` |
| Llamada al límite en `GetForInvoicingAsync` | `src/Modules/Quotations/Modules.Quotations.Application/InvoiceOrder.cs:64-71` |
| Pruebas unitarias de las rutas de ítems (handlers con dobles de puertos) | `tests/Modules/Quotations/Modules.Quotations.UnitTests/KeepTaxOnQuotationRoutesTests.cs` |
| Persistencia no llamada (`Saves == 0`) | `TokenAwareQuotationsUnitOfWork` (`QuotationsTestDoubles.cs:117`), usado en `SendQuotationHandlerTests.cs:924` |
| Prueba unitaria del servicio externo | `OrderExternalInvoicingTests.NewService` y `GetForInvoicingShipsToTheCustomersAddressAndCityWhenTheOrderHasNoShippingParty` (`OrderExternalInvoicingTests.cs:385-399, 690`) |
| Prueba del 422 sobre el pedido guardado sobre el tope | `OrderInvoicingHandlerTests.InvoicingASpanishFinalConsumerOrderOverTheLimitIs422` (`:190-203`) |
| Pruebas HTTP con evidencia | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/FinalConsumerByCountryApiTests.cs` (`SetUpAsync`, `AssertOverTheLimit`, `ApiEvidence.WriteAsync`) |
| Builder compartido de pedido | `OrderBuilders.Pending` (`QuotationsTestDoubles.cs:1793-1815`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: capas Domain → Application; 422 de dominio con código y mapeo central en
  `src/Api/ApiExceptionHandler.cs`, ningún status armado en un handler; aislamiento de tenant sin cambios (las rutas ya autorizan).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (códigos y rutas existen en el código); la autoridad es el
  código; commits con `Session:` y `Co-Authored-By:`; comprobar la rama antes de commitear.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (nunca `Set-Content`/`Out-File` de PS 5.1); un
  subagente en un worktree usa rutas absolutas y `git status --short` también en el checkout principal; `dotnet build | tail` esconde
  el exit code.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador corre build, unitarias e integración filtrada por nombre; el
  gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva se prueba en `*.UnitTests` (handler con puertos dobles); el host con
  Postgres sólo para el HTTP (`RentAsync()`); «endurecer una regla de dominio rompe las pruebas de integración que arman el cuerpo a
  mano»: barrer las que agregan ítems a una cotización `ES`/`EUR` a consumidor final; `$env:Seed__Enabled = "false"`.
- `.claude/rules/quotations-pos-catalog.md`: las líneas de cotización van por `variantId` (`AddQuotationItemRequest`, cuerpo sin
  `productId`); `UpdateQuotationItemHandler` y `RemoveQuotationItemHandler` sólo editan `Draft`/`Sent` (comentario §4.4).
- `.claude/rules/siigo.md`: el flujo de Siigo es colombiano y factura sólo en `COP`; ninguna prueba llama a Siigo (`FakeSiigoApi`), y
  esta rama no toca `src/Modules/Siigo` ni `SiigoOrderSource.cs`.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.33.0/docs/evidencia.md`: evidencia API en
  `TestResults/evidencia/<prueba>.json` con el contrato `prueba`/`peticion`/`respuesta`, escrita por la prueba
  (`tests/Shared/ApiEvidence.cs`), sólo datos de seed.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.33.0/docs/atajos.md`: la regla del camino largo y las pruebas que
  no valen (tautológicas, acopladas, dobles fuera de los bordes).

## 5. Archivos

**Producción (Quotations, Application)**

- `src/Modules/Quotations/Modules.Quotations.Application/AddQuotationItem.cs`: exigir el límite tras el recálculo.
- `src/Modules/Quotations/Modules.Quotations.Application/UpdateQuotationItem.cs`: exigir el límite tras el recálculo.
- `src/Modules/Quotations/Modules.Quotations.Application/BatchUpdateQuotationItems.cs`: exigir el límite tras el recálculo de la tanda.
- `src/Modules/Quotations/Modules.Quotations.Application/RemoveQuotationItem.cs`: exigir el límite tras el recálculo.
- `src/Modules/Quotations/Modules.Quotations.Application/ExternalOrderInvoicingService.cs`: exigir el límite en `GetForInvoicingAsync`.

**Producción (Quotations, Domain, sólo comentario)**

- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`: XML doc de `EnsureFinalConsumerWithinLimit` con las rutas de ítems.

**Pruebas**

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs`: `OrderBuilders.SpanishFinalConsumerOverTheLimit`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/MarkOrderPaidHandlerTests.cs`: usa el builder; borra su copia.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderInvoicingHandlerTests.cs`: usa el builder; borra su copia.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderTests.cs`: comentario devuelto a su prueba.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderExternalInvoicingTests.cs`: prueba del límite en `GetForInvoicingAsync`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationItemRoutesFinalConsumerLimitTests.cs` (nuevo): el 422 sin guardar en
  las cuatro rutas de ítems.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/FinalConsumerByCountryApiTests.cs`: tres pruebas HTTP de ítems, con
  evidencia.

## 6. Pasos

Carpeta de evidencia: `TestResults/evidencia` (relativa a la raíz del worktree; la escribe `ApiEvidence.WriteAsync`).

Archivos de evidencia esperados (los nombra el paso 4):

- `Quotations_add_item_final_consumer_es_over_limit.json`
- `Quotations_update_item_final_consumer_es_over_limit.json`
- `Quotations_batch_items_final_consumer_es_over_limit.json`

Un solo implementador, en dos bloques. Cada paso es un commit (`test(...)`, `fix(...)`) con RED y GREEN literales en la tarjeta. El
RED corre sólo unitarias (sin contenedores); la integración corre en GREEN, filtrada por nombre de prueba.

### Bloque A — servicio externo y limpieza (C2, C3)

**1. Limpieza de pruebas** (C3). Commit `test(quotations): share the spanish final consumer order builder`.
- Sin prueba nueva: es un movimiento de código de prueba. Lo protegen las dos que ya existen,
  `MarkOrderPaidHandlerTests.MarkingPaidASpanishFinalConsumerOrderOverTheLimitIs422` y
  `OrderInvoicingHandlerTests.InvoicingASpanishFinalConsumerOrderOverTheLimitIs422`: evidencia = las dos en verde antes y después
  (`--filter "FullyQualifiedName~FinalConsumerOrderOverTheLimitIs422"`).
- Cambio: `OrderBuilders.SpanishFinalConsumerOverTheLimit(tenantId, advisorId, now)` (sección 2.3); borrar las dos copias privadas;
  mover el comentario de `OrderTests.cs:271` sobre `APreviewWithAnAccountTakesTheAccountCurrency`.

**2. Límite en `GetForInvoicingAsync`** (C2). Commit `fix(quotations): enforce the simplified invoice limit for external invoicing`.
- RED: `OrderExternalInvoicingTests.GetForInvoicingASpanishFinalConsumerOrderOverTheLimitIs422`: pedido de
  `OrderBuilders.SpanishFinalConsumerOverTheLimit(TenantId, Advisor, Now)` marcado pagado en el dominio (como
  `OrderInvoicingHandlerTests:194`), servicio de `NewService(...)` → `GetForInvoicingAsync` lanza
  `BuildingBlocks.Domain.Identification.FinalConsumerOverLimitException` con `Code == "order.billing.final_consumer_over_limit"`,
  `ProblemExtensions["limit"] == 400m` y `ProblemExtensions["currency"] == "EUR"` (literales, no las constantes de `FinalConsumers`).
  Falla hoy porque devuelve la foto sin lanzar.
- GREEN: la línea de la sección 2.2. Correr además las pruebas existentes de `OrderExternalInvoicingTests` y
  `Bootstrapper.UnitTests` `SiigoOrderSourceTests` (filtradas) para ver que nada más cambia.

Revisión del bloque A.

### Bloque B — rutas de ítems de cotización (C1)

**3. Unitarias de las cuatro rutas** (C1). Commit `fix(quotations): enforce the simplified invoice limit on quotation item routes`.
- RED, en la clase nueva `QuotationItemRoutesFinalConsumerLimitTests` (mismo armado que `KeepTaxOnQuotationRoutesTests`: handler real
  con `StubQuotationRepository`, `StubQuotationProductPricingLookup`, `FixedQuotationSettingsStore`, `FixedTenantPriceRounding` y los
  demás dobles de puertos; `TokenAwareQuotationsUnitOfWork` para contar guardados). Cotización armada con `Quotation.Create` en `EUR`,
  `QuotationParties.Empty with { BillsToFinalConsumer = true }` y cuenta `Country = "ES"`, `Currency = "EUR"`; productos con precio
  `["EUR"] = 300m`, sin escalas e impuesto 0. Cada prueba afirma que lanza `FinalConsumerOverLimitException` con
  `Code == "quotation.billing.final_consumer_over_limit"`, `limit == 400m`, `currency == "EUR"`, y que `unitOfWork.Saves == 0`:
  - `AddingALineOverTheLimitIs422AndSavesNothing`: cotización con una línea de 300; `AddQuotationItemHandler` agrega otra de 300
    (total 600).
  - `RaisingAQuantityOverTheLimitIs422AndSavesNothing`: una línea de 300 a cantidad 1; `UpdateQuotationItemHandler` la pasa a 2.
  - `ABatchOverTheLimitIs422AndSavesNothing`: cotización vacía; `BatchUpdateQuotationItemsHandler` agrega dos productos de 300.
  - `RemovingALineThatLeavesTheTotalOverTheLimitIs422AndSavesNothing`: tres líneas de 300 armadas con `quotation.AddItem` (900,
    guardada antes del tope); `RemoveQuotationItemHandler` quita una (600).
  - `AddingALineUpToTheLimitSaves`: una línea de 300 más un tercer producto de precio `["EUR"] = 100m` (total 400) no lanza y
    `Saves == 1` (el tope es inclusivo en las rutas de ítems también).
  Fallan hoy porque ningún handler lanza.
- GREEN: las cuatro llamadas de la sección 2.1 y el XML doc de `Quotation.EnsureFinalConsumerWithinLimit`. Correr también
  `KeepTaxOnQuotationRoutesTests` y `BatchUpdateQuotationItemsHandlerTests` (cotizaciones colombianas: no cambian).

**4. Integración HTTP con evidencia** (C1). Commit `test(quotations): cover the simplified invoice limit on item routes over HTTP`.
- Pruebas nuevas en `FinalConsumerByCountryApiTests`, con su `SetUpAsync` (empresa `ES`, cuenta `EUR`, `NIF`, dos productos de
  300 EUR) y `CreateQuotationAsync(..., billingAccount: setup.SpanishAccount, parties: FinalConsumerParties)`. Cada una afirma 422
  con `AssertOverTheLimit(json, "quotation.billing.final_consumer_over_limit")` y, con un `GET /quotations/{id}` posterior, que las
  líneas, el total y la versión son los de antes de la petición rechazada:
  - `AddingAnItemOverTheLimitToASpanishFinalConsumerQuotationIs422`: `POST …/items` con `EurProductId` cantidad 2 sobre la cotización
    vacía. Deja `Quotations_add_item_final_consumer_es_over_limit.json`.
  - `UpdatingAnItemOverTheLimitOnASpanishFinalConsumerQuotationIs422`: `POST …/items` con cantidad 1 (201, total 300) y después
    `PUT …/items/{itemId}` con cantidad 2. Deja `Quotations_update_item_final_consumer_es_over_limit.json`.
  - `ABatchOverTheLimitOnASpanishFinalConsumerQuotationIs422`: `POST …/items/batch` con `EurProductId` y `SecondEurProductId`,
    cantidad 1 cada uno. Deja `Quotations_batch_items_final_consumer_es_over_limit.json`.
- GREEN: lo del paso 3 (si algo falla aquí, es un hueco del paso 3, no de la prueba). Se corren filtradas
  (`--filter "FullyQualifiedName~FinalConsumerByCountryApiTests"`, la clase entera una vez al final del bloque, con
  `-e DOCKER_HOST=npipe://./pipe/kiri` y `$env:Seed__Enabled = "false"`). Barrer las pruebas de integración de Quotations que agregan
  ítems a una cotización a consumidor final con cuenta `ES` en `EUR` (regla «endurecer una regla de dominio»).

Revisión del bloque B y revisión fuerte de toda la rama al final (la sesión que cierra).

### Cobertura

| Criterio | Pasos |
|---|---|
| C1 | 3 (cuatro rutas, unitarias), 4 (tres rutas por HTTP: `Quotations_add_item_final_consumer_es_over_limit.json`, `Quotations_update_item_final_consumer_es_over_limit.json`, `Quotations_batch_items_final_consumer_es_over_limit.json`) |
| C2 | 2 (unitaria; sin evidencia HTTP: `GetForInvoicingAsync` es un puerto que sólo llama Siigo, cuya emisión exige `COP` y conexión; el 422 HTTP del mismo `FinalConsumerOverLimitException` ya lo prueba `FinalConsumerByCountryApiTests`) |
| C3 | 1 |

## 7. Atajos prohibidos

- Exigir el límite antes de `QuotationPricingRecalculation.ApplyAsync` (con el total provisional) o después de `SaveChangesAsync`.
- Meterlo en `Quotation.AddItem`/`UpdateItemQuantity`/`RemoveItem`, en `QuotationPricingRecalculation.ApplyAsync` o en
  `QuotationVariantDeletion`.
- Armar el 422 a mano en un endpoint o un handler, o atrapar `FinalConsumerOverLimitException` para convertirlo en otra cosa.
- Exigirlo en Siigo (`SiigoOrderSource`, `SiigoInvoiceSupport`) en vez de en `ExternalOrderInvoicingService`, o tocar
  `src/Modules/Siigo`.
- Dejar una copia de `SpanishFinalConsumerRowOverTheLimit` en una clase de prueba, o crear un segundo builder español aparte del de
  `OrderBuilders`.
- Calcular el valor esperado con `FinalConsumers.SpanishSimplifiedInvoiceLimit` o `SpanishLimitCurrency`: las pruebas usan los
  literales 400m y `"EUR"`.
- Simular el agregado, `FinalConsumers` o un handler propio: sólo los puertos, como `KeepTaxOnQuotationRoutesTests`.
- Una prueba HTTP que sólo mire el status sin comprobar que la cotización quedó como estaba.
- Evidencia tomada a mano.
- Datos reales en una captura o un .json: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- El texto exacto del comentario de una línea junto a cada llamada, siempre que diga que el total ya es el recalculado.
- Si `QuotationItemRoutesFinalConsumerLimitTests` arma sus dobles con un helper privado por handler o en línea.
- Cómo lee la cotización tras el 422 en las pruebas HTTP (helper del harness o `GET` directo), mientras compare líneas, total y
  versión.
- Los nombres de las variables locales.
