# Editar una cotización o un pedido no cambia la tasa de impuesto ya guardada

Tarjeta: <https://trello.com/c/yesjYXZx> — `[backend] tasa de impuestos`. Rama: `fix/keep-document-tax-on-edit` (desde
`develop` `2a495abdf`). Deshace la regla del merge `780e78f18` (`feature/current-tax-on-edit`, spec
`docs/superpowers/specs/2026-12-08-current-tax-on-edit-design.md`, tarjeta <https://trello.com/c/bIwnUllU>).

## 1. Qué y por qué

Pedido del owner, literal (descripción de la tarjeta):

> «en otra tarjeta se solicitó que al cambiar el valor de un impuesto ejemplo el iva, que se estaba usando en una cotización
> en estado borrardor entonces que se actualizara con el iva nuevo si se edita la cotización, hice pruebas y no funcionó
> entonces no entiendo que cambio se hizo pero revisando como funcioan shopify el no modifica los ivas nuevos de los pedidos
> así estén en borrador  entonces la idea dejarlos así como shopify»

Decisión de producto (ya tomada por el owner en la tarjeta): editar una cotización o un pedido, incluido el borrador, **no**
cambia la tasa de impuesto ya guardada en sus líneas ni en el envío, como Shopify. Se vuelve al comportamiento anterior a
`780e78f18` y se quita el refresco `CurrentTaxRefresh` de todas las rutas de edición.

Criterios de aceptación:

1. Cotización (`Draft` o `Sent`) armada con «IVA 19»; la tasa pasa a 20 % (la de los productos y la del envío). Guardar sólo
   las notas deja cada línea en 19 % (`taxAmount` 19.159,66 sobre 120.000) y el envío en 19 % (`freightTaxAmount` 1.915,97);
   el total no cambia (252.000).
2. Lo mismo en un pedido editable al guardar la edición; un pedido preparado sigue sin poder editarse y conserva sus tasas.
3. Producto reasignado a otra tasa (19 → 5): al editar el documento, su línea existente conserva el 19 %.
4. Las rutas de una línea (agregar, cambiar cantidad, quitar, lote), el cambio de cliente de una cotización y agregar líneas a
   un pedido no tocan la tasa de las demás líneas ni la del envío. Una línea **nueva** toma la tasa que su producto tiene hoy,
   como antes de `780e78f18`: el documento puede quedar con dos porcentajes, igual que en Shopify.
5. La vista previa (cotización y edición de pedido) da lo mismo que el guardado, con las tasas guardadas.
6. Guardar un pedido sin cambios vuelve a ser «nada cambió»: sin versión nueva ni escritura.
7. `README.md`, `docs/integracion-cotizaciones-y-pedidos.md` y los comentarios del dominio dicen la regla nueva.
8. Sin cambios de rutas, campos, códigos de error, permisos ni migración.

Prototipo: no aplica.

Necesidad: no aplica.

## 2. Diseño

### Lo verificado en el código (`develop` `2a495abdf`)

- `780e78f18` es aditivo: agrega `CurrentTaxRefresh` (Application), `Quotation/Order.RefreshTaxPercentages` y
  `FreightCarriesVat`, `QuotationItem/OrderItem.RefreshProductTax`, `ShippingResolver.CurrentFreightTaxPercentageAsync`, y
  llama al refresco en `QuotationEditsApplication.ApplyAsync`, `AddQuotationItemHandler`, `UpdateQuotationItemHandler`,
  `BatchUpdateQuotationItemsHandler`, `RemoveQuotationItemHandler`, `ChangeQuotationClientHandler`, `SaveOrderEditsHandler`
  (con `taxesChanged` en «nada cambió»), `PreviewOrderEditsHandler` y `AddOrderItemsHandler`.
- **Nada se construyó encima.** `git log 780e78f18..develop` sobre los 15 archivos de `src/` y los 9 de `tests/` que tocó
  está vacío. Sólo `README.md` recibió commits después (otras secciones). Ningún otro archivo usa `FreightCarriesVat`,
  `RefreshProductTax`, `RefreshTaxPercentages` ni `CurrentFreightTaxPercentageAsync`.
- `QuotationsApiHarness.AssignProductTaxRateAsync` (de `780e78f18`) se conserva: lo usa la prueba del criterio 3.

### Comportamiento por ruta: antes de `780e78f18`, hoy y después

| Ruta | Antes de `780e78f18` | Hoy | Después |
|---|---|---|---|
| Guardar/preview de cotización: notas, partes, empresa, detal, piso, retenciones | las líneas existentes conservan la tasa (`ApplyChargesVat` usa la guardada) | todas releen | como antes |
| Línea nueva (guardar, `AddQuotationItem`, lote, `AddOrderItems`, guardar pedido, regalo nuevo, servicio nuevo de proyecto) | toma la vigente | toma la vigente y además mueve las otras | toma la vigente; las otras no se tocan |
| Quitar línea (guardar, `RemoveQuotationItem`, lote) | las demás conservan | todas releen | como antes |
| **Cambio de cantidad** de una línea existente (guardar cotización `QuotationItemEdits.cs:98-107`, `UpdateQuotationItemHandler` `UpdateQuotationItem.cs:62-84`, guardar pedido no mayorista `OrderItemEdits.cs:124-131`) | **la línea tocada relee la tasa vigente** | todas releen | como antes: sólo la tocada relee (ver «Reportado») |
| Cambio de cantidad mayorista y de regalo existente (`OrderItemEdits.ApplyWholesaleChanges`, `OrderGiftEdits.cs:67`) | conserva la guardada | relee | como antes |
| **Cambio de moneda** por empresa en otra moneda (`QuotationEditsApplication.cs:91-107`, `ResolveManyAsync`) | **reprecia todas las líneas, tasa incluida** | igual + refresco | como antes (ver «Reportado») |
| Envío sin cambios de modo ni valor (`ShippingResolver.ResolveAsync`, paso 6) o `shipping` ausente | conserva `FreightTaxPercentage` | relee | como antes |
| Envío con modo o valor nuevo; empresa sin IVA → con IVA (`NeedsFreightTaxRateFor`, `QuotationEditsApplication.cs:130`, `OrderEdits.cs:369`) | toma la tasa vigente del envío | igual | como antes: es un cobro nuevo, como una línea nueva |
| Cambio de cliente (`ChangeQuotationClientHandler`) | no toca tasas | todas releen | como antes |
| Pedido de proyecto, no editable, conversión, PDF, exportación, integración | no toca | no toca | no toca |

### Reportado, sin cambiar (decisión pendiente del owner)

Dos rutas ya reemplazaban la tasa guardada de una línea existente **antes** de `780e78f18`, y esta rama las deja como estaban:

- **Cambiar la cantidad** de una línea existente (cotización y pedido no mayorista) relee precio por escala **y tasa** del
  catálogo para esa línea. El comentario de `UpdateQuotationItem.cs:62-64` lo dice a propósito («la tasa del producto pudo
  cambiar desde que se agregó la línea»). Con la regla «como Shopify», cambiar de 1 a 3 unidades movería esa línea a la tasa
  nueva y dejaría las demás en la vieja.
- **Cambiar a una empresa en otra moneda** reprecia todas las líneas en la moneda nueva, tasa incluida.

La prueba `ChangingTheQuantityOfOneLineKeepsTheOtherLineRate` afirma el comportamiento actual de la línea tocada con un
comentario que remite a esta sección, para que un cambio futuro sea explícito.

### Por qué «no funcionó» en las pruebas del owner (una línea)

En el frontend, la vista previa no se pide con el borrador limpio (`use-quote-edit-preview.ts:12`,
`use-order-edit-preview.ts:11` de `qep-frontend` `develop`), así que al abrir el editor se ven las tasas viejas hasta cambiar
algo; además `780e78f18` se mergeó el mismo día, y una API levantada antes no lo traía. No hay en el backend una ruta de
edición que no llamara al refresco.

### Piezas

| Pieza | Capa / módulo | Qué se hace |
|---|---|---|
| Llamadas a `CurrentTaxRefresh.RefreshAsync` | Application, Quotations | Se quitan de los nueve caminos de edición; en `SaveOrderEditsHandler` sale `taxesChanged` de «nada cambió». |
| Dependencias que sólo servían al refresco | Application, Quotations | `ShippingResolver` sale de los constructores de `AddQuotationItemHandler`, `UpdateQuotationItemHandler`, `BatchUpdateQuotationItemsHandler`, `RemoveQuotationItemHandler` y `AddOrderItemsHandler`; `IQuotationProductPricingLookup` y `ShippingResolver` salen de `ChangeQuotationClientHandler`. `SaveOrderEditsHandler` y `PreviewOrderEditsHandler` ya tenían `ShippingResolver` antes: se queda. |
| `CurrentTaxRefresh` | Application, Quotations | Se borra el archivo. |
| `ShippingResolver.CurrentFreightTaxPercentageAsync` | Application, Quotations | Se borra; `FreightTaxPercentageAsync` vuelve a su cuerpo anterior (lee y lanza `{prefix}.freight_tax_rate_missing`). El comentario del paso 6 vuelve a decir que conserva la foto. |
| `RefreshTaxPercentages`, `FreightCarriesVat` (cotización y pedido), `RefreshProductTax` (las dos líneas) | Domain, Quotations | Se borran: sin llamadores quedan como código muerto. |
| Comentarios de `QuotationItem.TaxPercentage` y `Quotation.FreightTaxPercentage` | Domain, Quotations | Vuelven a decir «foto»; además nombran las dos rutas que releen la de una línea (cantidad y moneda). |
| Documentación | `README.md`, `docs/integracion-cotizaciones-y-pedidos.md` | Regla nueva (§ 5). |

Patrón: el mismo de antes de `780e78f18`, que sigue vigente en los handlers (la tasa se resuelve sólo donde se resuelve la
línea, con `QuotationProductPricingResolver`). No hay pieza nueva.

### Alternativas descartadas

- **Camino corto: `git revert -m 1 780e78f18`.** Revierte también `docs/estado.md`, `docs/estado/registro-2026-12.md` y el spec
  viejo (prohibido tocarlos en la rama), choca con los commits posteriores de `README.md`, borra
  `AssignProductTaxRateAsync` y no deja pruebas RED que defiendan la regla nueva.
- **Dejar el refresco y apagarlo con una bandera o un `if`:** deja código muerto y una regla que nadie usa.
- **Conservar `CurrentTaxRefresh` sin llamadas «por si vuelve»:** código muerto; el historial de Git lo guarda.
- **Cambiar también las rutas de cantidad y moneda:** es decisión de producto que el owner no tomó; se reporta.

## 3. Código a imitar

| Pieza | Referencia |
|---|---|
| Handlers y `ShippingResolver` como quedan | La versión de cada archivo en `780e78f18^1` (`git show 780e78f18^1:<ruta>`): es el estado al que se vuelve, línea por línea, en los archivos de `src/` |
| Pruebas de rutas de cotización | `tests/Modules/Quotations/Modules.Quotations.UnitTests/CurrentTaxOnQuotationRoutesTests.cs` (mismos fixtures, aserción invertida) |
| Pruebas de rutas de pedido | `tests/Modules/Quotations/Modules.Quotations.UnitTests/CurrentTaxOnOrderRoutesTests.cs` (`WholesaleOrderFixtures`, `CountingUnitOfWork`) |
| Pruebas de integración | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/CurrentTaxOnEditApiTests.cs` (`SetUpAsync`, `CreateAsync`, `CreateOrderAsync`, `RaiseRatesTo20Async`, `SaveAsync`, `SaveOrderAsync`) |
| Prueba del envío sin cambios | `ShippingResolverTests.SavingWithUnchangedFreightDoesNotRereadTheTaxRate` (comentario como en `780e78f18^1`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; la autoridad es el código (se corrigen README y
  `docs/integracion-cotizaciones-y-pedidos.md`); commits con `Session:`/`Co-Authored-By:`; la rama no toca `docs/estado.md`
  ni `docs/estado/`; sin migración.
- `CLAUDE.md` § Convenciones del backend: el mapeo de errores es central (`src/Api/ApiExceptionHandler.cs`); el código
  `{prefix}.freight_tax_rate_missing` sigue igual; los handlers siguen revalidando tenant y permiso.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (o `git checkout 780e78f18^1 -- <ruta>`,
  que no reescribe codificación), nunca `Set-Content`; rutas absolutas del worktree y `git status --short` también en el
  checkout principal; `dotnet build | tail` no es un verde.
- `CLAUDE.md` § Verificación y `CLAUDE.md` del workspace § Presupuesto de pruebas: el implementador corre unitarias e
  integración filtrada (`--filter "FullyQualifiedName~KeepDocumentTaxOnEdit"`), nunca el gate; una corrida de integración a
  la vez; motor Kiri en Windows (`-e DOCKER_HOST=npipe://./pipe/kiri`).
- `.claude/rules/quotations-pos-catalog.md`: «La regla sólo baja al documento en
  `QuotationPricingRecalculation`/`OrderPricingRecalculation`» — no cambia, esas clases no tocan la tasa. «Un pedido tiene
  datos propios»: editar un pedido edita `order_items`.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica va en `*.UnitTests`; Postgres sólo para lo que toca la base (aquí el
  adaptador real del catálogo en los criterios 1-3 y 5); el harness presta host (`SharedQuotationsHost`).
- `.claude/rules/sql-entre-modulos.md`: no aplica a producción (no hay SQL nuevo); el helper de prueba
  `AssignProductTaxRateAsync` ya existe y no cambia.
- `qcode-dev-ai` `docs/atajos.md`: ver § 7.

## 5. Archivos

Producción (todos con `git log 780e78f18..develop -- <ruta>` vacío):

- Modificar `src/Modules/Quotations/Modules.Quotations.Application/QuotationEditsApplication.cs` — quitar la llamada al
  refresco antes de `TaxUnitRefresh`.
- Modificar `.../Application/AddQuotationItem.cs`, `UpdateQuotationItem.cs`, `BatchUpdateQuotationItems.cs`,
  `RemoveQuotationItem.cs` — quitar el parámetro `ShippingResolver` y la llamada.
- Modificar `.../Application/ChangeQuotationClient.cs` — quitar `IQuotationProductPricingLookup`, `ShippingResolver` y la
  llamada.
- Modificar `.../Application/SaveOrderEdits.cs` — quitar la llamada y `taxesChanged` de «nada cambió».
- Modificar `.../Application/PreviewOrderEdits.cs` — quitar la llamada.
- Modificar `.../Application/AddOrderItems.cs` — quitar el parámetro `ShippingResolver` y la llamada.
- Modificar `.../Application/ShippingResolver.cs` — borrar `CurrentFreightTaxPercentageAsync`, restaurar
  `FreightTaxPercentageAsync` y el comentario del paso 6.
- Borrar `.../Application/CurrentTaxRefresh.cs`.
- Modificar `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` — borrar `FreightCarriesVat` y
  `RefreshTaxPercentages`; comentario de `FreightTaxPercentage`.
- Modificar `.../Domain/Order.cs` — borrar `FreightCarriesVat` y `RefreshTaxPercentages`.
- Modificar `.../Domain/QuotationItem.cs` — borrar `RefreshProductTax`; comentario de `TaxPercentage` (foto; relee al cambiar
  cantidad o moneda).
- Modificar `.../Domain/OrderItem.cs` — borrar `RefreshProductTax`.

Documentación:

- Modificar `README.md` (§ envío, líneas ~2514-2519) — la tasa del envío y la de cada producto son la foto guardada en el
  documento; cambiar o reasignar una tasa no cambia cotizaciones ni pedidos guardados, tampoco al editarlos (como Shopify);
  una línea nueva toma la vigente, y también la línea cuya cantidad cambia (no mayorista ni regalo), el cambio de moneda y un
  envío con modo o valor nuevo.
- Modificar `docs/integracion-cotizaciones-y-pedidos.md` (línea ~131) — `freightTaxPercentage: // foto de la tasa al fijar el
  envío; editar no la cambia. 0 fuera de COP`.

Pruebas:

- Crear `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/KeepDocumentTaxOnEditApiTests.cs` y borrar
  `CurrentTaxOnEditApiTests.cs` — los criterios 1, 2, 3 y 5 de punta a punta (renombre con aserciones invertidas; sus
  helpers privados se mueven con él).
- Crear `tests/Modules/Quotations/Modules.Quotations.UnitTests/KeepTaxOnQuotationRoutesTests.cs` y borrar
  `CurrentTaxOnQuotationRoutesTests.cs` — criterio 4 en cotizaciones.
- Crear `tests/Modules/Quotations/Modules.Quotations.UnitTests/KeepTaxOnOrderRoutesTests.cs` y borrar
  `CurrentTaxOnOrderRoutesTests.cs` — criterios 2, 4 y 6 en pedidos.
- Borrar `tests/Modules/Quotations/Modules.Quotations.UnitTests/TaxPercentagesRefreshTests.cs` y `CurrentTaxRefreshTests.cs` —
  prueban código que se borra.
- Modificar `tests/Modules/Quotations/Modules.Quotations.UnitTests/ShippingResolverTests.cs` — borrar
  `TheCurrentFreightRateIsTheTenantPercentage`, `TheCurrentFreightRateIsNullWithoutAConfiguredRate` y
  `TheCurrentFreightRateIsNullWhenTheRateIsInactive`; restaurar el comentario de
  `SavingWithUnchangedFreightDoesNotRereadTheTaxRate`.
- Modificar `tests/Modules/Quotations/Modules.Quotations.UnitTests/BatchUpdateQuotationItemsHandlerTests.cs` — constructor sin
  `ShippingResolver`; conteo de lecturas de 3 a 2 y de 2 a una (`Assert.Equal([kept], Assert.Single(catalog.ManyLookups))`),
  con los comentarios de `780e78f18^1`.
- Modificar `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderStockEventsTests.cs` — constructor de
  `AddOrderItemsHandler` sin `ShippingResolver`.
- `QuotationsApiHarness.cs` no cambia.

## 6. Pasos

Cifras de referencia (de la spec `2026-12-08-current-tax-on-edit`): línea de 120.000 COP con IVA incluido al 19 % → IVA
19.159,66; envío cobrado de 12.000 al 19 % → IVA 1.915,97; total de la cotización de prueba 252.000.

### Bloque 1 — Cotizaciones

1. **RED** `KeepTaxOnQuotationRoutesTests` (copia de `CurrentTaxOnQuotationRoutesTests` con los constructores de hoy; catálogo
   al 20 %, cotización con V1 y V2 al 19 %). Helper `AssertLineAt(quotation, variant, int rate)` que compara
   `(TaxPercentage, ProductTaxRate)`:
   - `ChangingTheQuantityOfOneLineKeepsTheOtherLineRate` (`UpdateQuotationItemHandler`, V1 a 3): V2 en (19, 19). V1 en
     (20, 20), con el comentario «comportamiento anterior a 780e78f18; decisión pendiente del owner (spec § 2, Reportado)».
   - `AddingALineKeepsTheExistingOnes` (`AddQuotationItemHandler`, V3): V1 y V2 en 19; V3 en 20.
   - `RemovingALineKeepsTheRest` (`RemoveQuotationItemHandler`, quita V1): V2 en 19.
   - `ABatchKeepsTheExistingLines` (`BatchUpdateQuotationItemsHandler`, alta V3): V1 y V2 en 19; V3 en 20.
   - `ChangingTheClientKeepsEveryLineAndTheFreight` (`ChangeQuotationClientHandler`, envío `Charged` 12.000 al 19 %, tasa del
     envío del tenant 20): líneas en 19 y `(FreightTaxPercentage, FreightTaxAmount)` = (19, 1.915,97m).
   RED: compila y falla por aserción en las cuatro últimas y en la de V2 de la primera (hoy quedan en 20). Borrar
   `CurrentTaxOnQuotationRoutesTests.cs`.
2. **RED** `KeepDocumentTaxOnEditApiTests` (integración, parte de cotización; renombre de `CurrentTaxOnEditApiTests`):
   - `EditingOnlyTheNotesOfAQuotationKeepsEveryLineAndTheFreightRate` (criterio 1): tras `RaiseRatesTo20Async`, `PUT` con sólo
     `notes` distinto → 200; cada ítem `(TaxPercentage, TaxAmount)` = (19, 19.159,66m); `FreightTaxAmount` 1.915,97m; `Total`
     252.000m.
   - `ThePreviewOfAQuotationEditKeepsTheStoredRates` (criterio 5): ítems del preview en 19; preview y guardado iguales en
     `Subtotal`, `TaxAmount`, `FreightTaxAmount`, `RetentionAmount`, `NetTotal`, `Total` y `TaxPercentage` por ítem.
   - `AProductReassignedToAnotherRateKeepsItsStoredRateOnEdit` (criterio 3): `CreateTaxRateAsync("IVA 5", 5)` +
     `AssignProductTaxRateAsync(FirstProductId, …)`; guardado de sólo notas → ese ítem en (19, 19.159,66m).
   - `AQuotationSavesWithItsStoredRatesWithoutAnActiveFreightRate` (antes `AnUnchangedFreightSavesWithoutAnActiveFreightRate`):
     tasa a 20 y `ClearFreightTaxRateAsync`; guardado de sólo notas → 200, ítems en 19, `FreightTaxAmount` 1.915,97m.
   RED: las tres primeras fallan por aserción (hoy 20); la cuarta falla en la aserción de los ítems.
3. **GREEN** (cotizaciones): quitar la llamada en `QuotationEditsApplication.ApplyAsync`; quitar parámetro y llamada en
   `AddQuotationItemHandler`, `UpdateQuotationItemHandler`, `BatchUpdateQuotationItemsHandler`, `RemoveQuotationItemHandler`;
   quitar `IQuotationProductPricingLookup`, `ShippingResolver` y la llamada en `ChangeQuotationClientHandler`. Las firmas
   vuelven a las de `780e78f18^1`, por ejemplo:
   ```csharp
   public sealed class ChangeQuotationClientHandler(
       IQuotationRepository repository, IQuotationsUnitOfWork unitOfWork, IQuotationAuditPublisher auditPublisher,
       IQuotationCustomerLookup customerLookup, IQuotationWithholdingLookup withholdingLookup, ITenantClock tenantClock,
       IMembershipDirectory membershipDirectory, ITenantDirectory tenantDirectory, /* … resto igual */)
   ```
   Ajustar los constructores en `KeepTaxOnQuotationRoutesTests` y `BatchUpdateQuotationItemsHandlerTests` (conteos 2 y
   `Single`, comentarios de `780e78f18^1`). Pasan el paso 1, el 2 (filtrado) y `BatchUpdateQuotationItemsHandlerTests`.

### Bloque 2 — Pedidos

4. **RED** `KeepTaxOnOrderRoutesTests` (copia de `CurrentTaxOnOrderRoutesTests`, catálogo al 20 %, líneas al 19 %):
   - `SavingOnlyTheNotesKeepsPaidLinesAndGifts`: línea pagada V1 y regalo V2 → las dos en 19.
   - `ASaveWithNoChangesIsNotPersisted` (criterio 6, invierte `ASaveWhoseOnlyEffectIsTheCurrentRateIsPersisted`): cuerpo igual
     al pedido → `unitOfWork.Saves` 0, `order.Version` igual, la línea en 19.
   - `AWholesaleOrderKeepsItsStoredRate`: `Wholesale(Line(V1, 2m, 11_900m, 19))` con la misma cantidad →
     `(Quantity, UnitPrice, TaxPercentage)` = (2m, 11.900m, 19).
   - `AddingItemsKeepsTheExistingLines` (`AddOrderItemsHandler`, alta V3): V1 en 19, V3 en 20.
   RED: falla por aserción. Borrar `CurrentTaxOnOrderRoutesTests.cs`.
5. **RED** `KeepDocumentTaxOnEditApiTests` (parte de pedido):
   - `EditingOnlyTheNotesOfAnEditableOrderKeepsEveryLineAndTheFreightRate` (criterio 2): ítems (19, 19.159,66m),
     `FreightTaxAmount` 1.915,97m, `Total` 252.000m.
   - `ThePreviewOfAnOrderEditKeepsTheStoredRates` (criterio 5): ítems del preview en 19 y totales iguales al guardado.
   - `APreparedOrderKeepsItsRate`: se conserva tal cual (ya pasa; protege el criterio 2).
   RED: las dos primeras fallan por aserción. Borrar `CurrentTaxOnEditApiTests.cs`.
6. **GREEN** (pedidos): quitar la llamada y `taxesChanged` en `SaveOrderEditsHandler` (la condición vuelve a terminar en
   `&& !taxUnitsChanged)`); quitar la llamada en `PreviewOrderEditsHandler`; quitar parámetro y llamada en
   `AddOrderItemsHandler`. Ajustar constructores en `KeepTaxOnOrderRoutesTests` y `OrderStockEventsTests`. Pasan los pasos 4 y
   5 (filtrado).

### Bloque 3 — Código muerto y documentación

7. **Borrado guiado por el build** (sin prueba nueva: no cambia comportamiento; la evidencia es el build verde y la suite
   unitaria de Quotations en verde): borrar `CurrentTaxRefresh.cs`, `TaxPercentagesRefreshTests.cs`, `CurrentTaxRefreshTests.cs`
   y las tres pruebas `TheCurrentFreightRate…` de `ShippingResolverTests`; borrar `CurrentFreightTaxPercentageAsync` y
   devolver a `FreightTaxPercentageAsync` su cuerpo de `780e78f18^1`:
   ```csharp
   public async Task<int> FreightTaxPercentageAsync(Guid tenantId, string errorPrefix, CancellationToken cancellationToken)
   ```
   borrar `RefreshTaxPercentages` y `FreightCarriesVat` de `Quotation` y `Order`, y `RefreshProductTax` de `QuotationItem` y
   `OrderItem`. `ShippingResolverTests.ChargedWithoutTaxRateIsRejected` y `SavingWithUnchangedFreightDoesNotRereadTheTaxRate`
   siguen verdes sin tocar su cuerpo.
8. **Comentarios y documentación** (sin prueba): paso 6 de `ShippingResolver.ResolveAsync` y comentario de
   `SavingWithUnchangedFreightDoesNotRereadTheTaxRate` como en `780e78f18^1`; `Quotation.FreightTaxPercentage` y
   `QuotationItem.TaxPercentage` (foto; nombra las rutas de cantidad y moneda); `README.md` y
   `docs/integracion-cotizaciones-y-pedidos.md` según § 5. Comprobar con `git grep -n "CurrentTaxRefresh\|RefreshTaxPercentages\|siguen a la vigente"`
   que no queda referencia fuera de `docs/superpowers/specs/` y `docs/estado/`.

Cobertura: criterio 1 → paso 2; 2 → pasos 4 y 5; 3 → paso 2; 4 → pasos 1 y 4; 5 → pasos 2 y 5; 6 → paso 4; 7 → paso 8;
8 → todo el diff (sin migración ni cambio de contrato; `ArchitectureTests` sin tocar).

## 7. Atajos prohibidos

- `git revert -m 1 780e78f18` entero, o revertir `docs/estado.md`, `docs/estado/` o la spec vieja.
- Dejar `CurrentTaxRefresh` o `RefreshTaxPercentages` sin llamadores, o apagarlos con una bandera o un `if`.
- Cambiar por cuenta propia las rutas de cantidad o de moneda (§ 2, Reportado).
- Conservar pruebas que afirman el refresco cambiándoles sólo el nombre, o borrar las de integración sin reemplazo: los
  criterios 1, 2, 3 y 5 se prueban contra el adaptador real del catálogo.
- Esperados calculados con la fórmula del código: los esperados son los literales del § 6.
- Simular el agregado o los handlers en las pruebas: sólo los puertos, como las vecinas.
- Tocar `QuotationsApiHarness.AssignProductTaxRateAsync`, `QuotationPricingRecalculation` u `OrderPricingRecalculation`.
- Silenciar avisos o usar `!`/casts para que compile.

## 8. Lo que queda al criterio del implementador

- Si restaura cada archivo de `src/` con `git checkout 780e78f18^1 -- <ruta>` (sólo los que `git log 780e78f18..HEAD -- <ruta>`
  deja vacío) o lo edita a mano; el resultado debe ser idéntico a `780e78f18^1` salvo los comentarios del dominio del paso 8.
- Nombres de los helpers privados de las pruebas y si las clases de prueba nuevas nacen con `git mv` del archivo viejo.
- El texto exacto de los comentarios y de los dos documentos corregidos.
- Si `ASaveWithNoChangesIsNotPersisted` también afirma `order.Version` o sólo `Saves`.
