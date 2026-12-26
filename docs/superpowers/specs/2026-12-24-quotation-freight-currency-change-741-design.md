# Cotización: guardar el valor del envío escrito junto con el cambio de moneda (741)

Tarjeta: https://trello.com/c/DsI78BmF (viene de https://trello.com/c/b3elzJkL). Modifica D-F15 y R15 de
`2026-10-17-flete-design.md`, después de la 735.

## 1. Qué y por qué

En «Editar cotización», al cambiar la cuenta a otra moneda la pantalla borra el valor del envío y dice «vuelve a
escribirlo». Si la persona lo escribe y guarda en esa misma edición, el backend lo pone en 0 porque el guardado cambia la
moneda, y la pantalla sólo dice «Cambios guardados.». El envío queda sin cobrar y nadie se entera.

Criterios de aceptación:

- CA-1. Un valor de envío que viaja en el guardado que cambia la moneda, escrito para la moneda nueva, se guarda, o la
  pantalla avisa que no se guardó.
- CA-2. El valor guardado en la moneda anterior nunca pasa a la nueva.

Necesidad: ninguna. Prototipo: no aplica, sin pantalla. Evidencia: ninguna.

## 2. Diseño

El cuerpo dice en qué moneda se escribió el valor, igual que `project.pricesCurrency` lo hace con los precios de un
proyecto (`ProjectScopeRequest.PricesCurrency`, spec 2026-11-26 §6.5).

- **Contrato** (Application, `ShippingRequest` en `QuotationsDtos.cs`): campo opcional nuevo `freightCurrency`, la moneda
  en la que la pantalla tiene escritos `freightChargeMode` y `freightAmount`. No se guarda ni vuelve en la respuesta: el
  documento ya trae `currency`. Se compara sin espacios y sin distinguir mayúsculas, como `pricesCurrency`.
- **Application** (`QuotationEditsApplication.ApplyAsync`, el paso que comparten guardado y vista previa): si el guardado
  cambia la moneda y `freightCurrency` es la moneda en la que queda el documento, el `shipping` del cuerpo se aplica entero,
  como en cualquier otro guardado. Si falta o es otra, pasa lo de hoy.
- **Domain** no cambia: `ApplyBillingAccount` sigue limpiando lo guardado antes de que se aplique el cuerpo, así que un valor
  viejo sólo podría volver por el cuerpo. `ShippingResolver` tampoco cambia.
- Mismas rutas, permisos y códigos de error. Sin migración.

**Cambio de contrato, para registrar en el cierre:** `shipping.freightCurrency`, opcional y aditivo. Motivo: con sólo modo y
valor, el backend no puede saber en qué moneda se escribió un número. El `ShippingRequest` lo comparten la creación y los
pedidos; ahí el campo se acepta y no se lee, porque un pedido no cambia de moneda y una cotización nueva ya nace en la de su
cuenta.

### Qué mandan los clientes viejos

Verificado en `qep-frontend` (`develop` local, 666af1677):

- El editor limpia modo y valor al cambiar de moneda **desde el primer commit que mandó `shipping`** (7b440c384,
  2026-10-17). Ese mismo día 5feba6536 sólo movió la regla a `clearChargeOnCurrencyChange`. No aparece ninguna versión del
  editor que reenvíe el valor viejo.
- La limpieza del backend (e310baf38) es de unas horas antes, cuando el editor todavía no mandaba el envío.
- `toShippingRequest` manda un `Charged` sin valor como `null` y 0 desde 4c0a183d6 (2026-10-18). Antes viajaba `Charged` con 0.
- El merge de la 736 (cb158904b) no está en este PC y no se revisó.

Ninguno manda `freightCurrency`, así que todos reciben exactamente lo de hoy: ningún 200 pasa a 422.

### Casos

«Guardado» es lo que había en COP y el cambio es COP → USD, salvo que diga otra cosa.

| # | Guardado | `shipping` del cuerpo | Queda |
|---|---|---|---|
| 1 | cualquiera | sin `freightCurrency`, o con otra moneda | Lo de hoy: `OnDelivery` y 0 si el cuerpo trae `OnDelivery`; si no, `null` y 0 |
| 2 | cualquiera | ausente | Lo de hoy: `OnDelivery` guardado se conserva con 0; lo demás, `null` y 0 |
| 3 | `Charged` 15000 | `Charged` 12.50, `USD` | `Charged` 12.50, tasa 0 |
| 4 | `Charged` 15000 | `Charged` 15000, `USD` | `Charged` 15000: la persona lo escribió para USD, aunque el número coincida |
| 5 | `OnDelivery` 15000 | `Charged` 15000, `USD` | `Charged` 15000, por lo mismo |
| 6 | cualquiera | `Charged` 0, `USD` | 422 `quotation.quotation.freight_amount_required`, como sin cambio de moneda |
| 7 | `Free` o cualquiera | `Free`, `USD` | `Free` y 0 |
| 8 | `OnDelivery` 15000 | `OnDelivery` 12.50, `USD` | `OnDelivery` 12.50, informativo: no suma |
| 9 | `OnDelivery` 15000 | `OnDelivery` 0, `USD` | `OnDelivery` y 0 |
| 10 | cualquiera | `null` y 0, `USD` | `null` y 0: el `null` explícito también quita un `OnDelivery` |
| 11 | USD → COP, `Charged` 12.50 | `Charged` 15000, `COP` | `Charged` 15000 con la tasa vigente del tenant |
| 12 | USD → COP | `Charged` 15000.50, `COP` | 422 `quotation.quotation.freight_amount_invalid` |
| 13 | Proyecto | cualquiera | Se ignora entero, como hoy |

### Bordes

- **a) Distinguir lo nuevo de lo reenviado.** Lo dice `freightCurrency`, no el número. Por eso el valor igual por
  coincidencia (casos 4 y 5) se guarda y no queda límite conocido ahí. El límite es otro: el backend le cree a la etiqueta,
  igual que con `pricesCurrency`. Es seguro porque la pantalla vacía el borrador en cada cambio de moneda.
- **b) `Charged` con 0.** Sin etiqueta sigue siendo 200 con `null` y 0. Con etiqueta, el dominio responde
  `freight_amount_required`; el frontend no lo provoca, porque manda `null` y 0. Nunca queda un `Charged` en 0.
- **c) `Free`.** Con la etiqueta es una elección hecha después del cambio y se guarda. Sin ella se limpia, como hoy.
- **d) `OnDelivery`.** Sigue la regla de la 735; con la etiqueta, además, conserva el valor nuevo.
- **e) Modo apagado y tasa.** `ShippingResolver` recibe el estado ya limpiado y la moneda nueva:
  - Un `OnDelivery` guardado y apagado después se conserva. Un `Charged` o `Free` apagado que llega con la etiqueta responde
    `freight_charge_mode_disabled`: el cambio de moneda lo quitó y se está eligiendo otra vez.
  - USD → COP con empresa colombiana que cobra IVA: el valor limpiado es 0, así que siempre lee la tasa vigente; si falta,
    `freight_tax_rate_missing`. COP → USD con esa empresa: tasa 0, sin leerla.
  - Los pesos enteros los valida `ShippingDetails.Validated` contra la moneda nueva.
- **f) Vista previa y guardado** pasan por el mismo `ApplyAsync`: dan lo mismo.
- **g) Proyectos.** El envío del cuerpo se sigue ignorando sin leerlo.
- **Sin cambio de moneda** `freightCurrency` no se lee. El verificador de la cuenta exige que la moneda del cuerpo sea la de
  la cuenta registrada, así que pantalla y backend coinciden en la moneda resultante.

### Alternativas descartadas

- **Comparar modo y valor con lo guardado antes de `UpdateDetails`** (la recomendación de la tarjeta, y el camino corto:
  no necesita al frontend). Adivina: un número igual por coincidencia se pierde otra vez sin aviso, que es justo este bug
  (20 USD → 20 EUR es verosímil). Además un cliente que redondee al pasar a COP convierte 12.50 en 13, que «difiere» de lo
  guardado y entraría como nuevo. El repo ya resolvió este mismo problema con la moneda en el cuerpo.
- **Aplicar siempre el cuerpo**, porque el frontend ya limpia: un cliente que reenvíe 15000 COP lo guardaría como 15000 USD.
- **Comparar cuando falte la etiqueta:** dos reglas para lo mismo, y la segunda con los problemas de arriba.
- **Que el aviso pida guardar primero:** obliga a guardar dos veces y no arregla el contrato.

Decisión tomada: el cuerpo declara la moneda del envío con `shipping.freightCurrency`, opcional; alternativa: comparar con lo
guardado; se deshace con: un commit que quite el campo, sin datos que migrar.

Decisión tomada: sin `freightCurrency`, o con otra moneda, el valor se descarta como hoy, sin error; alternativa: responder
422; se deshace con: un commit.

Decisión tomada: `freightCurrency` sólo se lee si el guardado cambia la moneda; alternativa: conservar lo guardado cuando no
coincide, como en proyectos; se deshace con: un commit.

### Lo que falta fuera de este repo

CA-1 se cumple en el backend con esta rama, pero **la persona lo nota sólo cuando el frontend mande el campo**. Va en una
tarjeta `[frontend]`: `toShippingRequest` (`src/features/quotes/utils/shipping-draft.ts`) agrega
`freightCurrency: currency`, la moneda que ya recibe, y `ShippingRequest` gana el campo. El orden de despliegue no importa: un
backend anterior ignora el campo y un frontend anterior recibe lo de hoy.

Términos: ninguno nuevo.

## 3. Código a imitar

- `src/Modules/Quotations/Modules.Quotations.Application/ProjectScopeContract.cs` (`PricesCurrency` y su `<param>`) y
  `ProjectScopeApplication.cs` (la comparación con `quotation.Currency`).
- Pruebas: `QuotationEditsCurrencyChangeTests.cs` (unitarias, entra por `ApplyAsync`) y
  `ChangingCurrencyKeepsOnDeliveryWithoutItsAmount` en `QuotationShippingApiTests.cs` (vista previa, guardado y `GET`).

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con RED y GREEN literales; `.cs` sólo con la herramienta de edición; el motivo de una forma del contrato
  se escribe en el DTO; commits con `Session:`.
- `.claude/rules/quotations-pos-catalog.md`: el envío se resuelve después del encabezado.
- `docs/estado.md` y el registro no se tocan en la rama.

## 5. Archivos

- `src/Modules/Quotations/Modules.Quotations.Application/QuotationsDtos.cs`: `ShippingRequest` gana `FreightCurrency` y su
  `<param>`, con el motivo.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationEditsApplication.cs`: aplica el cuerpo entero si viene en la
  moneda nueva; actualiza el comentario de D-F15.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationEditsCurrencyChangeTests.cs`: los casos de la tabla.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationShippingApiTests.cs`: una prueba de punta a punta.
- `docs/superpowers/specs/2026-10-17-flete-design.md`: § «Cambio de moneda», fila D-F15 y nota en el historial (R15).
- `README.md`: el campo en «El objeto `shipping`» y la viñeta del guardado que cambia la moneda.

## 6. Pasos

1. **El valor escrito para la moneda nueva se guarda (CA-1).** Unitaria `[Theory]`
   `ShippingWrittenInTheNewCurrencyIsSaved`: desde COP con lo guardado de los casos 3, 4, 5, 7, 8 y 9, el cuerpo trae
   `FreightCurrency` `"USD"`; afirma modo y valor de la tabla, y tasa 0. Una fila manda `" usd "`. RED de compilación: el
   campo no existe. GREEN:
   - `public sealed record ShippingRequest(Guid? CarrierId, string? FreightChargeMode, decimal FreightAmount, string? FreightCurrency = null)`;
     el valor por defecto deja compilar las llamadas de hoy.
   - En `ShippingRequest`:
     `internal bool IsFreightWrittenIn(string currency) => string.Equals(FreightCurrency?.Trim(), currency, StringComparison.OrdinalIgnoreCase);`
   - En `ApplyAsync`, la condición de `shippingRequest` queda
     `changesCurrency && !isProject && edits.Shipping is { } requested && !requested.IsFreightWrittenIn(quotation.Currency)`.
2. **El valor viejo no pasa (CA-2).** Unitaria `[Theory]` `ChargedShippingNotWrittenInTheNewCurrencyIsCleared`:
   `Charged` 15000 guardado y reenviado con `FreightCurrency` `null`, `""` y `"COP"`; afirma `null` y 0. Añade una fila de
   `Charged` con 0 sin etiqueta: `null` y 0, sin excepción. Fija lo que ya vale, así que nace en verde; compruébala pasando
   por un momento `edits.Shipping` tal cual al resolver, anota ese rojo y deshazlo.
3. **De USD a COP.** Generaliza el ayudante a
   `ChangeCurrencyAsync(Quotation quotation, string currency, ShippingRequest? shipping, FixedQuotationSettingsStore? settings = null, QuotationTaxRateRef? freightTaxRate = null)`.
   - `ChargedShippingWrittenInCopTakesTheCurrentFreightTaxRate`: caso 11 con tasa del 19 %; afirma tasa 19,
     `FreightSubtotal` 12605.04 y `FreightTaxAmount` 2394.96.
   - `ChargedShippingWrittenInCopNeedsTheFreightTaxRate`: sin tasa, `quotation.quotation.freight_tax_rate_missing`.
   - `ShippingWrittenInCopMustBeWholePesos`: caso 12, `quotation.quotation.freight_amount_invalid`.
4. **Reglas del dominio y del tenant con la etiqueta.**
   - `ChargedShippingWrittenInTheNewCurrencyNeedsAnAmount`: caso 6, `quotation.quotation.freight_amount_required`.
   - `ADisabledChargedModeCannotBeChosenAgainWithTheCurrencyChange`: `Charged` guardado, apagado después y reenviado con
     `"USD"`: `quotation.quotation.freight_charge_mode_disabled`.
   - `AStoredOnDeliveryThatWasDisabledLaterStays` gana el caso con etiqueta: `OnDelivery` 12.50.
   - `AProjectIgnoresAnUnknownFreightModeWithTheCurrencyChange` gana el caso con etiqueta: sin modo y sin error.
5. **De punta a punta (CA-1).** Integración `ChangingCurrencySavesTheFreightWrittenInTheNewCurrency`: con `Charged` 15000 COP
   guardado, el cuerpo cambia a la cuenta en USD y manda `Charged` 12.50 con `FreightCurrency` `"USD"`. La vista previa, el
   guardado y el `GET` responden `Charged`, 12.50 y total 37.50 (25 + 12.50). La única de integración nueva: cubre el nombre
   del campo en el JSON y la persistencia.
6. **Clientes viejos (CA-2).** `ChangingCurrencyClearsTheFreightEvenIfTheBodyResendsIt` y
   `ChangingCurrencyKeepsOnDeliveryWithoutItsAmount` pasan **sin modificarse**.
7. Documentos de la sección 5 y, al cerrar la clase de integración, `QuotationShippingApiTests` completa una vez.

## 7. Atajos prohibidos

- Aplicar el valor del cuerpo sin la etiqueta, o deducir por el número que es nuevo.
- Convertir el valor con una tasa de cambio.
- Cambiar `ShippingResolver`, `ApplyBillingAccount` o el camino de los pedidos.
- Capturar `freight_amount_required` u otro código para que un caso «pase».
- Modificar las dos pruebas del paso 6 para que queden en verde.
- Repetir la regla en `SaveQuotation` y `PreviewQuotation` en vez de dejarla en `ApplyAsync`.

## 8. Lo que queda al criterio del implementador

Los ayudantes privados de las pruebas, cómo se reparten las filas de cada `[Theory]` y la redacción de los comentarios y de
los documentos.
