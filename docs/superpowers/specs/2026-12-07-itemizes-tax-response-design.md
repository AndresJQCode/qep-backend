# `itemizesTax` en las respuestas de cotización y pedido — diseño

Tarjeta: https://trello.com/c/C8XAin1z · Rama: `feature/itemizes-tax-response` (desde `develop` 5ccbbacf0) · Habilita:
https://trello.com/c/qrWZyVkE

## 1. Qué y por qué

Copia literal del pedido (tarjeta):

> Título: [backend] `itemizesTax` en las respuestas de cotización y pedido
> Qué y por qué: La pantalla tiene que saber si el documento discrimina IVA para pintar línea, envío y totales igual que
> el backend. Desde el merge 5ccbbacf0 la regla depende del país de la empresa facturadora, y la cotización no lo manda:
> `QuotationResponse.billingAccount` es `QuotationBillingResponse` (`QuotationsDtos.cs`), sin `country`. Resolverlo con
> `GET /catalog/tax-rate-options` no alcanza: exige `catalog.tax_rate.read` y obligaría a encadenar llamados. Viene de
> https://trello.com/c/qrWZyVkE.
> Contrato:
> - Rutas: ninguna nueva ni cambio de permisos.
> - Campos: `itemizesTax: boolean`, nunca nulo, en `QuotationResponse` (`QuotationsDtos.cs`) y `OrderResponse`
>   (`OrdersDtos.cs`). Valor: `TaxCountries.ItemizesTaxIn(Currency, BillingAccount?.Country)`
>   (`BuildingBlocks.Domain/Taxes/TaxCountries.cs`). Debe llegar en toda respuesta que devuelva esos dos tipos:
>   lecturas, vista previa, crear, editar, conversión y acciones del pedido.
> - Errores: ninguno nuevo.
> - No cambia: montos, regla de IVA, `chargesVat`, migraciones (no hace falta ninguna).
> Decisiones pendientes: ninguna. Documento guardado antes del cambio (EUR de empresa ES con IVA 0): el campo sigue la
> regla vigente (true) y los montos quedan como están.

Criterios de aceptación: pruebas de EUR con empresa ES → true; EUR con empresa CO → false; COP sin empresa → true;
USD → false. (y el campo llega en todas las respuestas listadas arriba)

Prototipo: no hay (la tarjeta no trae línea Prototipo).

Necesidad: https://trello.com/c/KQ8sv9Sn

Verificado en el código (develop 5ccbbacf0):

- **El país ya está congelado, no hace falta migración.** `QuotationBillingAccount.Country`
  (`Modules.Quotations.Domain/QuotationBillingAccount.cs:43`) es la foto del país de la empresa, persistida en
  cotizaciones y pedidos (migración `20261117061623_OptionalBillingAccountAndChargesVat`). Null en una cuenta armada sin
  él: ahí `ItemizesTaxIn` cae a la regla de Colombia (sólo COP), igual que el cálculo.
- **Un solo constructor por respuesta.** `QuotationResponse` sólo se arma en `QuotationResponseComposer.ComposeAsync`
  (`QuotationResponseComposer.cs:83`); `OrderResponse` sólo en `OrderResponses.ToResponse` (`OrderResponseComposer.cs:181`),
  al que llegan `ComposeAsync` (detalle) y `ComposeOrderAsync` (acciones). Bootstrapper y los demás módulos no construyen
  ninguno de los dos (sólo registran handlers). En pruebas hay dos construcciones a mano:
  `QuotationsTestDoubles.cs:956` y `OrderPdfDocumentMapperTests.cs:269`.
- **Un solo mapeo por DTO.** `QuotationDto` sólo sale de `QuotationMapping.ToDto` y `OrderDto` de `OrderMapping.ToDto`;
  las vistas previas (`PreviewQuotation`, `PreviewNewQuotation`, `PreviewOrder`, `PreviewOrderEdits`) devuelven
  `ToDto() with { … }`, así que heredan el campo.
- Todas las rutas de `QuotationEndpoints` y `OrderEndpoints` que producen esos tipos pasan por los dos compositores.
  `QuotationConversionPreviewResponse` (vista previa de la conversión) no es ninguno de los dos tipos: queda fuera.
- **`itemizesTax` no es lo efectivo de una línea.** El dominio grava con `ChargesVat && ItemizesTaxIn(...)`
  (`Quotation.cs:1012-1013`, `Order.cs:272-273`). El contrato pide sólo la regla de moneda y país; `chargesVat` ya viaja
  en `billingAccount.chargesVat` y no cambia. La pantalla combina los dos.
- `OrderResponse.BillingAccount` ya es `QuotationBillingAccountDto`, que trae `Country`; el pedido igual lleva el campo,
  por simetría con la cotización y para que la pantalla no repita la regla.

## 2. Diseño

Todo en el módulo `Quotations`; la regla sigue viviendo en `TaxCountries.ItemizesTaxIn` (BuildingBlocks.Domain).

| Pieza | Capa | Patrón |
| --- | --- | --- |
| `Quotation.ItemizesTax` y `Order.ItemizesTax` | Domain | Propiedad derivada de solo lectura junto a `ChargesVat` (`Quotation.cs:990`, `Order.cs:254`): `public bool ItemizesTax => TaxCountries.ItemizesTaxIn(Currency, BillingAccount?.Country);`. Sin columna. |
| `QuotationDto.ItemizesTax` / `OrderDto.ItemizesTax` | Application | Parámetro posicional al final con default, que el mapeo escribe siempre (precedente `OrderDto.DeliveryEditable` ← `Order.IsEditable`). |
| `QuotationMapping.ToDto` / `OrderMapping.ToDto` | Application | Copian la propiedad del agregado. |
| `QuotationResponse.ItemizesTax` / `OrderResponse.ItemizesTax` | Application | Parámetro al final con default `false` y XML doc BFF con el motivo (la pantalla pinta línea, envío y totales sin conocer la tabla de países). |
| `QuotationResponseComposer.ComposeAsync` / `OrderResponses.ToResponse` | Application | Copian `ItemizesTax` del DTO, con argumento nombrado como `PaymentMode:`. |

Se serializa `itemizesTax` (camelCase por la configuración de JSON que ya usan todas las respuestas).

Alternativas descartadas:

- **Camino corto: calcularlo en el compositor desde `quotation.Currency` y `quotation.BillingAccount?.Country`.** No: un
  dato de negocio derivado sale del agregado y viaja por el DTO (`CanBeSent`, `DeliveryEditable`, `CustomerVatSurplus`); el
  compositor sólo resuelve lo de presentación (nombres, contactos).
- Agregar `country` a `QuotationBillingResponse` y dejar la regla al frontend: duplica la tabla de países en el cliente,
  contra la regla BFF del repo.
- Exponer el `ItemizesVat` privado del dominio (incluye `ChargesVat`): cambia el significado pedido por el contrato.
- Guardar el valor en una columna: el país ya está congelado y la regla es pura; pediría migración.

## 3. Código a imitar

| Pieza nueva | Archivo |
| --- | --- |
| Propiedades `ItemizesTax` del dominio | `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` → `ChargesVat` (línea 990) |
| Campo al final de los DTO y su mapeo | `src/Modules/Quotations/Modules.Quotations.Application/OrdersDtos.cs` → `OrderDto.DeliveryEditable` y su línea en `OrderMapping.ToDto` |
| Campo al final de las respuestas | `src/Modules/Quotations/Modules.Quotations.Application/OrdersDtos.cs` → `OrderResponse.DeliveryEditable` / `PaymentMode` |
| Pruebas de dominio | `tests/Modules/Quotations/Modules.Quotations.UnitTests/BillingCountryVatTests.cs` |
| Pruebas de compositor | `tests/Modules/Quotations/Modules.Quotations.UnitTests/CompanyWithoutBankAccountComposerTests.cs` |
| Prueba de integración | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/CompanyVatApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: BFF — el motivo del campo se escribe en el DTO; una colección o bandera que la
  pantalla necesita viaja resuelta.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (el valor es exactamente
  `TaxCountries.ItemizesTaxIn(Currency, BillingAccount?.Country)`); el `Up` de una migración no borra datos (aquí no hay
  migración).
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (sin mojibake); `dotnet build | tail` oculta
  el exit code.
- `CLAUDE.md` § Cómo se escriben los mensajes: XML doc en español, tuteando.
- `.claude/rules/quotations-pos-catalog.md`: el payload de los eventos de Quotations es contrato con Pipeline — esta
  tarjeta no toca eventos ni el outbox.
- `.claude/rules/sql-entre-modulos.md`: no aplica (no hay SQL ni columnas nuevas).
- `CLAUDE.md` § Verificación: el implementador corre integración sólo filtrada por nombre de prueba y no corre el gate.

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` | `public bool ItemizesTax` con XML doc (regla de moneda y país, sin `ChargesVat`) |
| `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs` | ídem |
| `src/Modules/Quotations/Modules.Quotations.Application/QuotationsDtos.cs` | `QuotationDto.ItemizesTax` y `QuotationResponse.ItemizesTax`, al final, con default y XML doc |
| `src/Modules/Quotations/Modules.Quotations.Application/OrdersDtos.cs` | `OrderDto.ItemizesTax` y `OrderResponse.ItemizesTax`, al final, con default y XML doc |
| `src/Modules/Quotations/Modules.Quotations.Application/QuotationMapping.cs` | `ItemizesTax: quotation.ItemizesTax` |
| `src/Modules/Quotations/Modules.Quotations.Application/OrderMapping.cs` | `ItemizesTax: order.ItemizesTax` |
| `src/Modules/Quotations/Modules.Quotations.Application/QuotationResponseComposer.cs` | `ItemizesTax: quotation.ItemizesTax` |
| `src/Modules/Quotations/Modules.Quotations.Application/OrderResponseComposer.cs` | `ItemizesTax: order.ItemizesTax` en `OrderResponses.ToResponse` |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/BillingCountryVatTests.cs` | teorías de dominio (Paso 1) |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ItemizesTaxResponseTests.cs` (nuevo) | compositores de cotización y pedido (Pasos 2 y 3) |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/CompanyVatApiTests.cs` | el campo en el JSON real (Paso 4) |

## 6. Pasos

Un solo bloque, un commit por paso.

**Paso 1 — dominio.**
RED: en `BillingCountryVatTests`:
- `[Theory] AQuotationSaysWhetherItItemizesTax(string currency, string? country, bool expected)`, con
  `("EUR","ES",true)`, `("EUR","CO",false)`, `("COP",null,true)`, `("USD","ES",false)`. `country == null` arma la
  cotización sin empresa (`NewQuotation(null, currency)`); si no, una cuenta con ese `Currency` y `Country`. Afirma
  `Assert.Equal(expected, quotation.ItemizesTax)`.
- `[Theory] AnOrderSaysWhetherItItemizesTax(...)`, mismos casos; sin empresa usa `Order.Preview(..., billingAccount: null,
  ...)` con `OrderHeader.Currency = currency`; con empresa, `Order.CreateManual`. Afirma `order.ItemizesTax`.
- Caso extra en la teoría de cotización: empresa ES en EUR con `ChargesVat = false` → `true` (el campo no mira el IVA de
  la empresa).
Falla por compilación (`ItemizesTax` no existe); la evidencia es la salida del build.
GREEN: en `Quotation` y `Order`, `public bool ItemizesTax => TaxCountries.ItemizesTaxIn(Currency, BillingAccount?.Country);`
junto a `ChargesVat`. Corre `Modules.Quotations.UnitTests` filtrado por `BillingCountryVatTests`.

**Paso 2 — respuesta de cotización.**
RED: `ItemizesTaxResponseTests` (fábricas de stubs copiadas del patrón de `CompanyWithoutBankAccountComposerTests`):
- `[Theory] TheQuotationResponseSaysWhetherTheDocumentItemizesTax(string currency, string? country, bool expected)` con los
  cuatro casos de los criterios; arma `Quotation.Create(..., account, defaultCurrency: currency, ...)` y afirma
  `response.ItemizesTax` de `QuotationResponseComposer.ComposeAsync(TenantId, quotation.ToDto(), ct)`.
- `[Fact] AQuotationPreviewKeepsItemizesTax`: `quotation.ToDto() with { Id = Guid.Empty, QuotationNumber = string.Empty,
  Version = 0 }` (la forma de `PreviewNewQuotation`) de una EUR/ES compuesta da `true`.
Falla por compilación. GREEN: `QuotationDto.ItemizesTax` (`bool ItemizesTax = false`, último parámetro), mapeo en
`QuotationMapping.ToDto`, `QuotationResponse.ItemizesTax` (`bool ItemizesTax = false`, último) y `ItemizesTax:
quotation.ItemizesTax` en `ComposeAsync`. XML doc de la respuesta: «Si el documento discrimina el IVA en su moneda
(`TaxCountries.ItemizesTaxIn` con el país congelado de la empresa). BFF: la pantalla pinta línea, envío y totales igual
que el backend sin conocer la tabla de países. No mira `billingAccount.chargesVat`: lo efectivo de una línea es los dos.
Con default sólo porque va después de los opcionales: el compositor lo escribe siempre.» Corre filtrado por
`ItemizesTaxResponseTests`.

**Paso 3 — respuesta de pedido.**
RED: en `ItemizesTaxResponseTests`:
- `[Theory] TheOrderResponseSaysWhetherTheDocumentItemizesTax(...)`, mismos cuatro casos (sin empresa con `Order.Preview`),
  por `OrderResponseComposer.ComposeOrderAsync(TenantId, order.ToDto(), ct)` (acciones del pedido).
- `[Fact] TheOrderDetailCarriesItemizesTax`: EUR/ES por `ComposeAsync(TenantId, new OrderDetailDto(order.ToDto(), null,
  []), ct)` → `response.Order.ItemizesTax == true` (detalle, crear, editar, conversión).
Falla por compilación. GREEN: `OrderDto.ItemizesTax` (último, default `false`), `ItemizesTax: order.ItemizesTax` en
`OrderMapping.ToDto`, `OrderResponse.ItemizesTax` (último, default `false`, mismo XML doc) y `ItemizesTax:
order.ItemizesTax` en `OrderResponses.ToResponse`. Corre filtrado por `ItemizesTaxResponseTests`; luego
`Modules.Quotations.UnitTests` completo (unitarias, rápidas) para ver que las construcciones a mano de
`QuotationsTestDoubles` y `OrderPdfDocumentMapperTests` siguen compilando.

**Paso 4 — el campo en el JSON.**
RED: en `CompanyVatApiTests`, `[Fact] QuotationAndOrderResponsesCarryItemizesTax`: con el fixture existente (empresa CO,
COP), crea la cotización (`CreateQuotationWithFreightAsync(fx, fx.WithVat)`), un pedido (`POST /orders` con
`fx.WithVat`) y aplica una acción de estado sin cuerpo que el pedido recién creado acepte (p. ej. `prepare` o `archive`).
En los tres cuerpos lee el JSON crudo (`JsonDocument`) y afirma que `itemizesTax` existe y es `true`
(`root.GetProperty("itemizesTax")`, `root.GetProperty("order").GetProperty("itemizesTax")`). Antes del Paso 2 fallaría
por la propiedad ausente; si se escribe después de los Pasos 2–3, la evidencia de RED es comentar la asignación del
compositor y ver el `KeyNotFoundException`, y restaurarla.
GREEN: ya cubierto por los Pasos 2–3. Corre `Modules.Quotations.IntegrationTests` filtrado por
`FullyQualifiedName~QuotationAndOrderResponsesCarryItemizesTax` (antes, `Get-Process testhost, dotnet` sin otra corrida).

Cobertura de criterios: EUR/ES → true, EUR/CO → false, COP sin empresa → true, USD → false (Pasos 1, 2, 3); llega en
lecturas, vistas previas, crear, editar, conversión y acciones (un solo constructor por tipo, Pasos 2–3, y el JSON real,
Paso 4).

## 7. Atajos prohibidos

Lista base: `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.23.0/docs/atajos.md`. En esta tarjeta:

- Calcular la regla en el compositor o en un endpoint (`quotation.Currency == "EUR"`, o `TaxCountries.ItemizesTaxIn`
  llamado desde el compositor) en vez de leer la propiedad del agregado.
- Comparar monedas con literales en vez de usar `TaxCountries.ItemizesTaxIn`.
- Reutilizar el `ItemizesVat` privado o mezclar `ChargesVat` en el campo.
- Hacer el campo `bool?` o dejarlo sin asignar en algún constructor.
- Agregar columna o migración.
- Pruebas que sólo afirman el status HTTP sin leer `itemizesTax`.

## 8. Lo que queda al criterio del implementador

- Si las teorías de dominio del Paso 1 van en `BillingCountryVatTests` o en un archivo aparte del mismo proyecto.
- Qué acción de estado usa el Paso 4, mientras responda `OrderResponse` por `ComposeOrderAsync` y el pedido recién creado
  la acepte.
- Si reescribe el `ItemizesVat` privado como `ChargesVat && ItemizesTax` (sin cambiar comportamiento); si lo hace, va en
  su propio commit `refactor:` y `BillingCountryVatTests` sigue en verde.
- La redacción final de los XML doc, en español y tuteando.
