# 913 - Restaurante 5: dividir la cuenta de mesa

- **Tarjeta:** https://trello.com/c/zkDrpz9K (`[backend]`, rebanada 5 de 8) · **Clase:** compleja (dinero e inventario)
- **Rama:** `feature/restaurant-split-913` · **Habilita:** https://trello.com/c/zPKpHXCK
- **Parte de:** el spec 911 (`2026-12-30-restaurant-charge-911-design.md`), ya en la rama. Lo que no se nombra aquí sigue como allá.

## Qué y por qué

> Cobrar una cuenta por partes: cada persona paga sus platos, o todos pagan partes iguales.

Necesidad: https://trello.com/c/JIcuaSjm
Evidencia: ninguna

**Contrato aprobado por el owner (2026-12-28),** literal de la tarjeta, bajo `/api/v1/tenants/{tenantId}`, errores de negocio en 422:

> - `POST /restaurant/checks/{id}/charge` acepta `items` (plato y cantidad); sin ellos, cobra todo lo que falte por pagar.
> - `GET /restaurant/checks/{id}/split?parts=n`, permiso `pos.sale.create`: monto por persona calculado en el servidor.
> - Errores: `restaurant.split.item_already_paid`, `restaurant.split.parts_invalid`.
> - Lo que no cambia: máximo 5 pagos por venta y un solo pago en efectivo por venta.

**Decisiones aprobadas:** por platos, una venta y un tiquete por persona. En partes iguales, una sola venta con varios pagos.

**Criterios de aceptación:**

| CA | Criterio | Pasos |
| --- | --- | --- |
| CA-1 | Las partes iguales suman exacto el total, también cuando no divide exacto | 2, 8, 9 |
| CA-2 | Un plato o unidad ya pagado no se cobra dos veces, aunque dos cajas cobren a la vez | 1, 5, 9, 10 |
| CA-3 | De un plato con cantidad 2 se puede cobrar 1 | 1, 5, 9 |
| CA-4 | La mesa se libera con el último pago, no antes | 1, 5, 9, 10 |
| CA-5 | Una cuenta con una parte pagada no se puede liberar sin cobrar el resto | 1, 9 |

Escenarios de la tarjeta: ninguno. De la necesidad habilita E8 (dividir por platos) y E9 (partes iguales). Fuera: 3D (6).

## Diseño

**Términos de la tarjeta** (mandan sobre el glosario; los dos ya están en `docs/glosario.md`):

- **Cuenta de mesa** (`TableCheck`): consumo abierto de una **Mesa** hasta que se cobra. _Evitar:_ pedido, factura.
- **Plato** (`CheckItem`): producto pedido en una **Cuenta de mesa**, también una bebida.

Todo vive en el módulo Pos.

### Contrato HTTP

**`POST /restaurant/checks/{checkId}/charge`** suma un campo opcional al cuerpo de la 911:

```json
{
  "id": "0199…01", "cashSessionId": "0199…02", "customerId": null,
  "items": [{ "itemId": "0199…a1", "quantity": 1 }],
  "expectedTotal": 18500, "tipAmount": 0,
  "payments": [{ "method": "Card", "amount": 18500 }]
}
```

- `itemId` es el `id` del plato que trae `GET /checks/{id}`.
- **Sin `items` (ausente o `null`)** cobra todo lo que falte. **`[]` es 422 `validation.failed`:** una pantalla sin nada elegido no puede
  terminar cobrando la cuenta entera.
- **`expectedTotal` es el total de lo que se cobra en esta venta,** sin propina: lo elegido, o lo que falta si no hay `items`. En una cuenta
  sin pagos y sin `items` es el total de la cuenta, como en la 911.
- Responde el tiquete de esa venta. El cuerpo de la respuesta no cambia.

**`GET /restaurant/checks/{checkId}/split?parts=n`** · `pos.sale.create` · 200:

```json
{
  "checkId": "0199…", "currency": "COP", "total": 43000, "suggestedTipAmount": 4025,
  "parts": [
    { "amount": 14334, "suggestedTipAmount": 1342 },
    { "amount": 14333, "suggestedTipAmount": 1342 },
    { "amount": 14333, "suggestedTipAmount": 1341 }
  ]
}
```

`total` es lo que falta por pagar, sin propina. No guarda nada: es un cálculo. Se puede pedir con platos sin entregar; cobrar los rechaza.

**Campos que se suman** (al final del record; ninguno cambia de nombre ni de tipo):

| DTO | Campos |
| --- | --- |
| `TableCheckDetailDto`, `TableCheckSummaryDto` (salón) | `decimal PaidTotal`, `decimal RemainingTotal` |
| `CheckItemDto` | `decimal PaidQuantity`, `decimal RemainingQuantity`, `decimal RemainingTotal`, `decimal SuggestedTipPerUnit` |

- `total` sigue siendo lo consumido. `paidTotal + remainingTotal = total` siempre.
- `suggestedTipAmount` de la cuenta pasa a ser **sobre lo que falta**. Sin pagos da lo mismo que en la 911; en una cuenta cerrada es 0.
- Un plato cancelado tiene `paidQuantity`, `remainingQuantity` y `remainingTotal` en 0.

**Errores de `charge`.** Los de la 911 en su orden; cambian estos puntos:

| # (911) | Código | Estado | Cuándo |
| --- | --- | --- | --- |
| 3 | `validation.failed` | 422 | `items` vacío, con más de 200 platos o con uno repetido (clave `items`); sin `itemId`, o `quantity` ≤ 0, mayor que 99.999 o con más de 2 decimales (claves `items[i].itemId`, `items[i].quantity`) |
| 7 | `restaurant.check.closed` | 422 | La cuenta ya se cobró entera o se liberó |
| 7a | `restaurant.check.not_found` | 404 | Un plato no existe o es de otra cuenta |
| 7b | `restaurant.item.already_cancelled` | 422 | Un plato elegido está cancelado |
| 7c | `restaurant.split.item_already_paid` | 422 | Se pide más de lo que falta de un plato, también si no falta nada; trae `errors["items[i].quantity"]` por cada uno |
| 8 | `restaurant.check.pending_items` | 422 | Alguno **de los platos que se cobran** está sin entregar |
| 10 | `restaurant.check.total_changed` | 422 | `expectedTotal` no es el total de lo que se cobra |

7a y 7b reutilizan códigos que el código ya da para un plato (`TableCheckErrors.ItemNotFound`, `CheckItem.Cancel`): el contrato no trae otros.

**Errores de `split`,** en orden: 403 `authorization.denied`; 403 `tenancy.module_not_enabled`; 404 `restaurant.check.not_found`; 422
`restaurant.check.closed`; 422 `restaurant.split.parts_invalid`, con `errors.parts`. `parts_invalid` sale cuando:

1. falta `parts`, o no está entre 2 y 99 (`RestaurantLimits.MinSplitParts` y `MaxGuests`);
2. lo que falta no alcanza para que cada parte sea mayor que 0 (2 pesos entre 3, o una cuenta sin consumo).

Un `parts` que no es un entero (`abc`, `2.5`) es el 400 de enlace de ASP.NET, como en las demás rutas.

**Errores de rutas que ya existen:** cancelar un plato con algo pagado da `restaurant.split.item_already_paid` (sin campo). Liberar una
cuenta con algo pagado da `restaurant.check.has_items`, como hoy.

### Lo pagado de cada plato (`Modules.Pos.Domain/Restaurant`)

```csharp
// CheckItemInputs.cs
public sealed record CheckItemSelection(CheckItemId ItemId, decimal Quantity);
/// Lo que una venta paga de un plato: la cantidad y su importe ya redondeado.
public sealed record CheckItemCharge(CheckItem Item, decimal Quantity, decimal Amount);

// CheckItem.cs
public decimal PaidQuantity { get; private set; }
public decimal PaidAmount { get; private set; }
internal decimal UnpaidQuantity => Quantity - PaidQuantity;
internal decimal UnpaidAmount => LineTotal - PaidAmount;
internal decimal AmountOf(decimal quantity);                    // ver «Redondeo»
internal void Pay(decimal quantity, decimal amount);
internal void ReturnPayment(decimal quantity, decimal amount);  // al anular la venta

// SplitException.cs: DomainException, IHasFieldErrors
public const string ItemAlreadyPaidCode = "restaurant.split.item_already_paid";
public const string PartsInvalidCode = "restaurant.split.parts_invalid";

// TableCheck.cs
public decimal PaidTotal { get; private set; }                  // Σ PaidAmount de los activos, en RecalculateTotals
public decimal RemainingTotal => Status == TableCheckStatus.Open ? Total - PaidTotal : 0m;
public decimal RemainingQuantityOf(CheckItem item);             // 0 si la cuenta no está abierta o el plato está cancelado
public decimal RemainingAmountOf(CheckItem item);               // igual
public bool HasItem(CheckItemId id);
public decimal RemainingNetTotal(Func<int, int> effectiveTaxPercentage);   // reemplaza a NetTotal
public IReadOnlyList<CheckItemCharge> SelectForCharge(          // reemplaza a EnsureChargeable; no cambia nada
    IReadOnlyList<CheckItemSelection>? selection, string currency, decimal expectedTotal);
public bool Charge(IReadOnlyList<CheckItemCharge> charges, MemberId member, DateTimeOffset now);  // true si cerró la cuenta
public bool ReturnPayment(PosSale sale);                        // false si la cuenta ya no está abierta
```

- `SelectForCharge` mira, en orden: abierta, cancelados, ya pagados, pendientes entre lo elegido, moneda y total. Con `selection` nula toma
  cada plato activo con cantidad por pagar. Devuelve siempre en el orden de `ActiveItems()`, no en el del cuerpo: es el orden del tiquete.
- `Charge` paga y, **si no queda cantidad por pagar en ningún plato activo**, cierra como hoy (`Charged`, `ClosedAt`, `ClosedBy`). Se mira la
  cantidad y no el importe: un plato de precio 0 también falta.
- **Invariante:** una cuenta abierta con algo pagado siempre tiene algo por cobrar. Un plato con algo pagado nunca está cancelado, y se pagó
  ya entregado.

**Qué venta pagó qué.** `PosSaleLine` suma `CheckItemId? CheckItemId` (nulo en mostrador y en las ventas de la 911). Con
`sales.table_check_id`, la línea dice plato, cantidad e importe; `check_items` guarda sólo el acumulado. No sale por HTTP: ninguna pantalla lo
pide. Una venta de la 911 pagó su cuenta entera, así que tampoco hace falta reconstruirla.

**Cuentas cobradas por la 911, sin relleno.** Quedan con `paid_*` en 0 y `Charged`. La regla «una cuenta que no está abierta no debe nada»
(`RemainingTotal`, `RemainingQuantityOf`) las muestra pagadas: el DTO calcula `paidTotal = total − remainingTotal` y
`paidQuantity = quantity − remainingQuantity` (0 si está cancelado), nunca lee `PaidQuantity` directo.

### Redondeo

El importe de un plato es `Round2(cantidad × precio)`, y en cantidades partidas las partes no siempre suman eso (0,5 + 0,5 de 33,33). Regla:

> Al pagar la cantidad que falta de un plato se cobra **todo el importe que falta**. Al pagar menos, `Round2(cantidad × precio)`, sin pasar de
> lo que falta.

```csharp
AmountOf(q) => q == UnpaidQuantity ? UnpaidAmount : Math.Min(VatIncludedLine.Round(q * UnitPrice), UnpaidAmount);
```

| Plato | Cobros | Importes | Suma |
| --- | --- | --- | --- |
| 1 × 33,33 | 0,5 y 0,5 | 16,67 y 16,66 | 33,33 |
| 1 × 33,35 | 0,33, 0,33 y 0,34 | 11,01, 11,01 y 11,33 | 33,35 |
| 2 × 0,01 | cuatro de 0,5 | 0,01, 0,01, 0 y 0 | 0,02 |
| 2 × 18.500 | 1 y 1 | 18.500 y 18.500 | 37.000 |

Nunca es negativo y el último siempre cierra exacto, también si en medio se anuló una venta. Con cantidades enteras no hay residuo.

**En la venta.** `PosSaleLine.Create` recalcula `cantidad × precio` y daría 16,67 las dos veces. `PosSaleLineInput` suma al final
`decimal? FixedLineTotal = null` y `CheckItemId? CheckItemId = null`. Con `FixedLineTotal`, los importes salen de
`VatIncludedLine.Compute(1m, fixedLineTotal, 0m, tasa, rounding)`: la misma fórmula, con el importe como precio de una unidad. `Quantity` y
`UnitPrice` guardan los reales. Un `FixedLineTotal` negativo o con descuento es un error de programación (`ArgumentException`). El cobro de mesa
lo manda **siempre**; en una línea entera da lo mismo que hoy. Así `sale.Total` es igual a la suma de lo elegido.

El impuesto se extrae por línea en cada venta: entre dos tiquetes puede diferir un céntimo del de la cuenta entera. El total no.

`RemainingNetTotal` usa la misma fórmula sobre `RemainingAmountOf`, para seguir siendo el subtotal de la venta que cobraría lo que falta.

### Cómo calcula la pantalla sin dividir

El navegador sólo multiplica, suma y compara. Esto va en el comentario de `CheckItemDto` y en la tarjeta del frontend:

- **Total de lo elegido** (`expectedTotal`): por plato, si elige `remainingQuantity` completo, `remainingTotal`; si no,
  `min(redondear2(cantidad × unitPrice), remainingTotal)`. Con cantidades enteras es `cantidad × unitPrice`.
- **Propina sugerida de lo elegido:** Σ `cantidad × suggestedTipPerUnit`, recortada hacia abajo a los decimales de la moneda.
  `SuggestedTipPerUnit` = `Tip.Suggest(neto de una unidad, porcentaje, TableCheck.FixedPrices)`: ya trae descontado el impuesto con el IVA de
  la caja de quien pregunta. Dos hamburguesas y la limonada: 2 × 1.712,96 + 600 = 4.025,92 → 4.025, igual que la cuenta.
- El servidor no valida la sugerida; sí el `expectedTotal`.

### Partes iguales

```csharp
// Restaurant/EvenSplit.cs
public static class EvenSplit
{
    /// Suma exacta y siempre igual: las unidades que sobran van de a una a las primeras partes.
    public static IReadOnlyList<decimal> Of(decimal total, int parts, PriceRounding rule);
}
```

```text
decimales = min(rule.Decimals, 2);  si total trae más decimales que eso → 2
unidad    = 10^-decimales
base      = piso(total / parts / unidad) × unidad
sobran    = (total − base × parts) / unidad        // entero, menor que parts
parte[i]  = base + (i < sobran ? unidad : 0)
```

| Total | Partes | Resultado |
| --- | --- | --- |
| COP 90.000 | 3 | 30.000 × 3 (E9) |
| COP 43.000 | 3 | 14.334, 14.333, 14.333 |
| USD 10,00 | 3 | 3,34, 3,33, 3,33 |
| COP 16.666,50 | 2 | 8.333,25 × 2 |
| COP 2 | 3 | `parts_invalid` |

La regla es la de la moneda de la cuenta (`ITenantPriceRounding`), la misma de la propina sugerida.

**Propina.** `amount` nunca la incluye: E9 es «$90.000 sin propina» y da $30.000. `suggestedTipAmount` de cada parte sale de `EvenSplit` sobre la
sugerida de lo que falta, y ahí una parte puede ser 0. La pantalla muestra la propina **por persona**, que se puede cambiar o quitar en cada una
—es voluntaria—, y al cobrar manda `tipAmount` = la suma. Nadie divide una propina escrita a mano: se escribe ya por persona.

**Al cobrar** es un `charge` sin `items`: `expectedTotal` = `total`, y un pago por persona de `amount` más su propina. Las que pagan en efectivo
van sumadas en el único pago en efectivo. Por eso `parts` no se limita a 5: ocho personas, cinco en efectivo y tres con tarjeta, son cuatro
pagos. Con más de 5 pagos responde el `validation.failed` de hoy. El tope de 99 es el de comensales; no se usa el `guestCount` de la cuenta
porque puede haber llegado más gente.

`GetTableCheckSplitHandler` revalida `pos.sale.create` y la capacidad `restaurant` con `TenantModuleGuard`, por lo mismo que `charge`. Lee sin
candado. `TableCheckDetails` expone lo que hoy hace en privado:

```csharp
public sealed record TipContext(decimal Percentage, PriceRounding Rounding, Func<int, int> EffectiveTax);
public Task<TipContext> TipContextAsync(TableCheck check, CancellationToken cancellationToken);  // sin comandas no lee caja ni redondeo
```

### Cobrar (`ChargeTableCheckHandler`)

`ChargeTableCheckCommand` suma al final `IReadOnlyList<ChargeItemRequest>? Items = null`, con
`public sealed record ChargeItemRequest(Guid ItemId, decimal Quantity)`. En `PrepareAsync`:

1. Cuenta con candado (igual). Con `items`: `check.EnsureOpen()` y, si `!check.HasItem(id)`, `TableCheckErrors.ItemNotFound(id)`.
2. `charges = check.SelectForCharge(selection, session.Currency, expectedTotal)`.
3. Costos sólo de esas variantes; una línea por `charge`, con `FixedLineTotal = Amount` y `CheckItemId`.
4. `OnRegistered`: `closed = check.Charge(charges, cashier, now)`. Auditoría `restaurant.check.charged` con `sale:` y `tip:`; si no cerró, suma
   `remaining:{0.##}`.
5. `OnCommitted`: `FloorChangedAsync`, cierre o no. A cocina no: lo pagado ya estaba entregado.

`PosSaleCheckout` no cambia: candado del `id`, repetición, caja, número, evento y 412 son los mismos. El evento de inventario sale de las líneas
de la venta, así que cada una descuenta sólo lo suyo.

**`pending_items` mira sólo lo que se cobra.** Quien se va antes paga lo suyo aunque a otro le falte el postre. La mesa no se cierra con platos
sin entregar: cerrar exige haberlos pagado todos, y pagar exige que estén entregados.

**Huella.** `ComputeCharge` agrega, después de los pagos y antes del cliente, `[[itemId, quantity], …]` **sólo si vienen `items`**, en el orden
del cuerpo. Un arreglo no se confunde con el cliente, que es texto. Sin `items` es byte a byte la de la 911 y su repetición se sigue
reconociendo. La repetición se mira antes que la cuenta: reintentar un cobro parcial da 200 aunque el plato ya esté pagado —por él mismo— o la
cuenta cerrada.

**Cajas distintas.** La cuenta tiene una sola moneda: una caja en otra da `currency_mismatch`, también en un cobro parcial. Una caja con IVA y
otra sin IVA pueden cobrar partes de la misma cuenta: el precio incluye el impuesto, así que cambia el desglose de cada tiquete y no el total.
El tope del consumidor final se mira por venta, sin cambios. Una venta en total 0 pide `pos.sale.discount`, como hoy, salvo la que cierra una
cuenta con pagos en la que todo lo que falta vale 0.

### Una cuenta con una parte pagada

| Acción | Qué pasa |
| --- | --- |
| Liberar | `restaurant.check.has_items` |
| Mover, pedir la cuenta, marcar entregado | Igual que hoy; lo pagado viaja con la cuenta |
| Enviar otra comanda | Se acepta; sube lo que falta y quita la marca de cuenta pedida |
| Cancelar un plato sin pagos | Se acepta. **Si con eso no queda nada por pagar y algo se pagó, la cuenta se cierra sola** como `Charged` |
| Cancelar un plato pagado, entero o a medias | `restaurant.split.item_already_paid` |

**Cierre al cancelar.** Con la hamburguesa pagada y la pasta cancelada no queda nada que cobrar ni se puede liberar: la mesa quedaría atascada.
`CancelItem` cierra en la misma transacción, con quien canceló en `ClosedBy`; la respuesta trae `status: "Charged"`, y se audita además
`restaurant.check.charged` con `cancelledItem:{id}`. Sin ningún pago, cancelarlo todo deja la cuenta abierta y liberable, como hoy.

**Cancelar lo pagado a medias.** La salida existe: anular esa venta devuelve el plato y entonces se cancela, o se cobra lo que falta.

### Anular una venta parcial (`VoidPosSaleHandler`)

> Con la cuenta **abierta**, anular devuelve a «por pagar» lo que esa venta pagó. Con la cuenta **cerrada** no la toca: «Anular la venta no
> reabre la mesa».

Se devolvió el dinero y el inventario, y los platos siguen consumidos: si quedaran pagados, la mesa se cerraría sin cobrarlos. Volver a cobrarlos
no es doble cobro, y descuenta otra vez el inventario que el evento de anulación repuso.

El handler pasa a abrir una transacción:

1. `sales.FindTableCheckIdAsync(tenantId, saleId)`: método nuevo de `IPosSaleRepository`, una proyección que **no** rastrea la venta.
2. Si tiene cuenta, `checks.FindWithRoundsAsync(…, forUpdate: true)`.
3. **Después del candado** lee la venta y la caja, y sigue como hoy: `Void`, `RegisterVoid`, evento y auditoría.
4. `check?.ReturnPayment(sale)`: por cada línea con `CheckItemId`, resta su cantidad y su `LineTotal`, y recalcula. Si devolvió, la auditoría
   `pos.sale.voided` lleva `check:{id}`.
5. Guarda, commit y, si devolvió, `FloorChangedAsync`.

El orden importa: `PosSale` no tiene versión y la caja se lee fresca, así que leer la venta antes de esperar el candado dejaría restar dos veces.
Leída después, la segunda anulación ve `already_voided`. No pide la capacidad `restaurant`: anular tiene que servir aunque se apague. Una venta de
mostrador no bloquea ninguna cuenta y se comporta como hoy.

### Concurrencia

Orden de candados, sin cambios: `id` → salón → cuenta → consecutivo → caja. Anular toma cuenta → caja (al guardar): no hay ciclo.

| Carrera | Resultado |
| --- | --- |
| Dos cajas cobran el mismo plato | 201 y `item_already_paid`; si el primero cerró la cuenta, `closed` |
| Dos cajas cobran platos distintos | 201 y 201; la segunda cierra si ya no falta nada |
| Una cobra un plato y otra «todo lo que falta» | Plato primero: `total_changed`. Todo primero: `closed` |
| El mismo cajero cobra dos partes a la vez | 201 y 412 por la versión de la caja; se reintenta con el mismo `id` |
| Cancelar contra cobrar el mismo plato | Cancelar primero: `already_cancelled`. Cobrar primero: `item_already_paid` |
| Anular la primera venta contra cobrar lo último | Cobro primero: queda `Charged`. Anulación primero: el plato vuelve y la cuenta sigue abierta |
| Anular dos veces la misma venta | 200 y `pos.sale.already_voided`; se devuelve una vez |

### Lo que no cambia, comprobado

| Sitio | Por qué |
| --- | --- |
| Reportes | `OrdersReportSource` y `MarginReportSource` leen `sales` y `sale_lines` guardados, sin recalcular `cantidad × precio`. Dos tiquetes son dos ventas |
| Purga | Ninguna tabla nueva; `check_item_id` no tiene FK |
| Sonda de usuarios | Quien cobró una parte es `sales.cashier_id`; quien cerró, `closed_by` |
| Uso de variante | `CatalogVariantUsageChecker` ya cuenta `sale_lines` y `check_items` |
| Cocina | Lo pagado ya estaba entregado |
| Eventos de inventario | `IPosSaleEventPublisher.cs` no se toca |

### Persistencia

Migración `AddTableCheckSplit` (Pos): su `Up` trae **sólo cuatro `AddColumn`**. No borra, no acorta y no pisa datos; sin `UPDATE`.

| Tabla | Columna |
| --- | --- |
| `check_items` | `paid_quantity numeric(10,2)` y `paid_amount numeric(14,2)`, no nulas `DEFAULT 0` |
| `table_checks` | `paid_total numeric(14,2)` no nula `DEFAULT 0`: el salón lista las cuentas sin cargar sus platos |
| `sale_lines` | `check_item_id uuid` nula, sin FK ni índice |

Sin FK porque la clave de `check_items` es `(tenant_id, id)` y `sale_lines` no tiene `tenant_id`; ya es así con `variant_id`. Las propiedades
calculadas se ignoran en el mapeo, como `LineTotal`.

**Rollout.** Un pod de la 911 cobraría entera una cuenta con partes pagadas, y al anular no devolvería. Vale el aviso de siempre: `restaurant` se
prende **después de terminar el rollout**, y hoy está apagada.

### Decisiones

Decisión tomada: el acumulado pagado vive en el plato (`paid_quantity`, `paid_amount`) y cada línea de venta guarda su `check_item_id`; alternativa: una tabla de pagos por plato, o sumar las ventas en cada lectura; se deshace con: dejar de escribir las columnas; fuente: `TableCheck.RecalculateTotals` (contadores bajo el candado de la cuenta) y `sale_lines`, que ya trae cantidad e importe.

Decisión tomada: la última cantidad de un plato cobra todo el importe que falta y las anteriores redondean con tope; alternativa: aceptar que la suma difiera un céntimo, o prohibir cantidades partidas; se deshace con: cambiar `CheckItem.AmountOf`; fuente: CA-1, `quantity numeric(10,2)` y `VatIncludedLine.Round`.

Decisión tomada: la línea de venta acepta un importe fijado (`FixedLineTotal`); alternativa: ajustar el precio unitario, o una línea de ajuste; se deshace con: quitar el parámetro; fuente: `PosSaleLine.Create`, que recalcula, y los reportes, que sumarían un ajuste como producto.

Decisión tomada: `items` vacío, repetido o con cantidad inválida es `validation.failed`; alternativa: tratar `[]` como «todo» y sumar repetidos; se deshace con: cambiar el validador; fuente: `SendKitchenRoundValidator` y que cobrar de más por una pantalla sin selección no se nota hasta el arqueo.

Decisión tomada: pedir más de lo que falta es `item_already_paid`, un plato cancelado `restaurant.item.already_cancelled` y uno de otra cuenta 404 `restaurant.check.not_found`; alternativa: un solo código; se deshace con: cambiar `SelectForCharge`; fuente: la lista cerrada del contrato, `CheckItem.Cancel` y `TableCheckErrors.ItemNotFound`.

Decisión tomada: `pending_items` mira sólo los platos que se cobran; alternativa: exigir entregada toda la cuenta; se deshace con: filtrar sobre `ActiveItems()`; fuente: «cada persona paga sus platos» de la tarjeta y CA-4, que se cumple porque cerrar exige pagarlos todos.

Decisión tomada: cancelar un plato con algo pagado responde `item_already_paid`; alternativa: cancelar sólo lo que falta; se deshace con: permitirlo en `CheckItem.Cancel`; fuente: `CheckItem`, que tiene un solo estado y una sola cantidad, y que anular la venta da la salida.

Decisión tomada: cancelar lo último que faltaba cierra la cuenta como `Charged`; alternativa: permitir liberarla; se deshace con: quitar el cierre en `CancelItem`; fuente: CA-4, CA-5 y que `Released` significa «sin consumo» en `TableCheck.Release`.

Decisión tomada: anular una venta con la cuenta abierta devuelve sus platos a «por pagar»; alternativa: dejarlos pagados; se deshace con: quitar `ReturnPayment` del handler; fuente: «Anular la venta no reabre la mesa» (sólo habla de una cuenta cerrada) y el evento `pos.sale.voided.v1`, que repone el inventario.

Decisión tomada: anular abre transacción y lee la venta después del candado de la cuenta; alternativa: confiar en la versión de la caja; se deshace con: volver a la lectura directa; fuente: `VoidPosSale.cs` y `PosSale`, sin versión propia.

Decisión tomada: las cuentas cobradas por la 911 se leen como pagadas por su estado; alternativa: rellenar con `UPDATE` en la migración; se deshace con: agregar el relleno; fuente: la regla del `Up` en `CLAUDE.md` y que un pod viejo podría cobrar después de la migración.

Decisión tomada: `split` devuelve por parte el monto sin propina y la propina sugerida, y la propina a mano se escribe por persona; alternativa: un parámetro `tipAmount`; se deshace con: agregarlo; fuente: el contrato (`?parts=n`), E9 («sin propina») y el criterio «el navegador no divide» de la 914.

Decisión tomada: `parts` va de 2 a 99 y cada parte tiene que ser mayor que 0; alternativa: máximo 5; se deshace con: cambiar `RestaurantLimits`; fuente: la 914 («aunque haya más de una persona pagando en efectivo») y `MaxGuests`. Los topes de pago no cambian (máximo 5 pagos por venta y un solo efectivo, con los efectivos sumados): si más de 5 personas pagan con medios distintos, el cobro responde 422 `validation.failed` en `payments`.

Decisión tomada: cerrar una cuenta con pagos en la que todo lo que falta vale 0 no pide `pos.sale.discount`; alternativa: exigirlo y dejar la mesa sin cómo cobrarse ni liberarse para ese cajero; se deshace con: quitar `PosSaleDraft.SettlesPaidCheck`; fuente: la revisión de la rama, `has_items` y `parts_invalid`.

Decisión tomada: las unidades que sobran van de a una a las primeras partes, en la unidad de la moneda; alternativa: todo a la última; se deshace con: cambiar `EvenSplit.Of`; fuente: CA-1 y `PriceRounding`.

Decisión tomada: la cuenta y el salón suman lo pagado y lo que falta, y el plato su propina por unidad; alternativa: que la pantalla los calcule; se deshace con: quitar los campos; fuente: «backend for frontend» en `CLAUDE.md` y que la propina depende del impuesto. No está en el contrato: es aditivo.

**Descartado:**

- **Partir el plato en dos filas al cobrar una parte (camino corto):** cambiaría la comanda, rompería `KitchenRound.IsReplayOf` y cocina vería
  platos nuevos.
- **Una cuenta por persona:** la necesidad dice que una mesa tiene una sola cuenta abierta.
- **Guardar la división en partes iguales:** es una sola venta; no hay nada que recordar.
- **Un estado «parcialmente pagada»:** el índice de una cuenta por mesa y las consultas filtran `status = 'Open'`.

## Código a imitar

| Pieza | Archivo |
| --- | --- |
| `SplitException` | `src/Modules/Pos/Modules.Pos.Domain/Restaurant/CheckItemException.cs` y `TipException` en `Tip.cs` |
| `EvenSplit` | `src/Modules/Pos/Modules.Pos.Domain/Restaurant/Tip.cs` |
| `GetTableCheckSplit` | `src/Modules/Pos/Modules.Pos.Application/Restaurant/GetTableCheck.cs`; la guarda de capacidad, en `ChargeTableCheck.cs` |
| Validación de `items` | `SendKitchenRoundValidator` en `Restaurant/SendKitchenRound.cs` |
| Transacción y candado al anular | `Restaurant/CancelCheckItem.cs` y `CheckByItem.cs` |
| `FindTableCheckIdAsync` | `TableCheckRepository.FindIdByItemAsync` |
| Columnas con valor por defecto | `TipAmount` en `PosDbContext.ConfigureSale` |
| Huella con un elemento opcional | `customerId` en `PosSaleFingerprint.Hash` |
| Carreras | `tests/Modules/Pos/Modules.Pos.IntegrationTests/RestaurantChargeRaceTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: `Up` sin borrar datos, TDD con evidencia literal, línea `Session:` y sin `Co-Authored-By`.
- `CLAUDE.md`, «Convenciones del backend»: backend para el frontend con el motivo en el DTO, doble capa de autorización, auditoría y outbox en la
  misma transacción.
- `.claude/rules/quotations-pos-catalog.md`: orden de candados, contadores en `RecalculateTotals`, `PosSaleCheckout`, avisos justo después del
  commit.
- `.claude/rules/sql-entre-modulos.md`: los reportes leen `pos.sale_lines` por nombre; no se renombra nada.
- `.claude/rules/build-y-despliegue.md` y `.claude/rules/pruebas-y-entorno-local.md`.
- `CLAUDE.md`, «Verificación»: pruebas filtradas, sin gate; en Windows la integración lleva `-e DOCKER_HOST=npipe://./pipe/kiri`.

## Archivos

`P` = `src/Modules/Pos`, `T` = `tests/Modules/Pos`.

**Crear**

| Archivo | Responsabilidad |
| --- | --- |
| `P/Modules.Pos.Domain/Restaurant/SplitException.cs` | Los dos errores nuevos, con su campo |
| `P/Modules.Pos.Domain/Restaurant/EvenSplit.cs` | Reparto exacto en partes iguales |
| `P/Modules.Pos.Application/Restaurant/GetTableCheckSplit.cs` | Consulta y handler de `split` |
| `P/Modules.Pos.Infrastructure/Persistence/Migrations/<fecha>_AddTableCheckSplit.cs` | La migración (designer y snapshot son derivados) |
| `T/Modules.Pos.UnitTests/Restaurant/TableCheckSplitTests.cs` | Pagos parciales, cierre, cancelación y devolución |
| `T/Modules.Pos.UnitTests/Restaurant/EvenSplitTests.cs` | Reparto |
| `T/Modules.Pos.UnitTests/Restaurant/SplitChargeHandlerTests.cs` | Cobrar por platos y anular, con dobles |
| `T/Modules.Pos.UnitTests/Restaurant/GetTableCheckSplitHandlerTests.cs` | `split`, con dobles |
| `T/Modules.Pos.IntegrationTests/RestaurantSplitPersistenceTests.cs` | Ida y vuelta de lo nuevo y filas viejas |
| `T/Modules.Pos.IntegrationTests/RestaurantSplitApiTests.cs` | Rutas y efectos |
| `T/Modules.Pos.IntegrationTests/RestaurantSplitRaceTests.cs` | Carreras |

**Modificar**

| Archivo | Cambio |
| --- | --- |
| `P/Modules.Pos.Domain/Restaurant/TableCheck.cs`, `CheckItem.cs`, `CheckItemInputs.cs`, `RestaurantLimits.cs` | Lo de «Lo pagado de cada plato»; `MinSplitParts = 2` |
| `P/Modules.Pos.Domain/PosSaleInputs.cs`, `PosSaleLine.cs` | `FixedLineTotal` y `CheckItemId` |
| `P/Modules.Pos.Application/Restaurant/ChargeTableCheck.cs`, `PosSaleFingerprint.cs` (raíz del proyecto) | `items` y la huella |
| `P/Modules.Pos.Application/Restaurant/CancelCheckItem.cs` | Auditar el cierre al cancelar |
| `P/Modules.Pos.Application/Restaurant/TableCheckDetails.cs`, `RestaurantDtos.cs`, `FloorMapping.cs` | Campos nuevos, `TipContextAsync` y los DTO de `split` |
| `P/Modules.Pos.Application/VoidPosSale.cs`, `IPosSaleRepository.cs` | Transacción, devolución y `FindTableCheckIdAsync` |
| `P/Modules.Pos.Infrastructure/Persistence/PosDbContext.cs`, `PosSaleRepository.cs` | Mapeo y proyección |
| `P/Modules.Pos.Api/RestaurantEndpoints.cs` | Campo `items` y ruta `split` |
| `src/Bootstrapper/Registration/PosRegistration.cs` | Registrar `GetTableCheckSplitHandler` |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | Derivado: `items`, `items[]`, `itemId` y `quantity` de `ChargeTableCheckValidator` |
| `T/Modules.Pos.UnitTests/Restaurant/TableCheckChargeTests.cs`, `ChargeTableCheckHandlerTests.cs` | Firmas nuevas; el neto se toma antes de cobrar |
| `T/Modules.Pos.UnitTests/PosSaleFingerprintTests.cs`, `PosSaleTests.cs` | Literal de la 911 y huella con `items`; línea con importe fijado |
| `T/Modules.Pos.UnitTests/SaleReadAndVoidHandlersTests.cs`, `PosTestDoubles.cs` | Constructor de anular; `FindTableCheckIdAsync` en el doble |
| `T/Modules.Pos.UnitTests/Restaurant/KitchenRoundHandlersTests.cs`, `RestaurantRealtimeTests.cs` | Campos de la cuenta; avisos de cobro parcial y de anular |
| `T/Modules.Pos.IntegrationTests/RestaurantChargePersistenceTests.cs` | `Charge` recibe lo cobrado |
| `T/Modules.Pos.IntegrationTests/RestaurantChargeScene.cs` | Cuerpo de cobro con `items` y segundo cajero, que hoy es privado de `RestaurantChargeRaceTests.cs` (también cambia) |
| `README.md` | 17 → 18 operaciones, `items`, `split`, qué pasa al anular y este spec |
| `.claude/rules/quotations-pos-catalog.md` | Lo pagado del plato, el redondeo, anular (venta después del candado) y las cuentas `Charged` de la 911 |

No se tocan `PosSaleCheckout.cs`, `IPosSaleEventPublisher.cs`, `PosTenantDataPurger.cs`, `PosUserReferenceProbe.cs`,
`CatalogVariantUsageChecker.cs`, los lectores de reportes, `docs/glosario.md` ni `docs/estado.md`.

## Pasos

Un commit por paso. **Tres bloques, un implementador cada uno:** A (1 a 4) dominio y datos; B (5 a 8) aplicación; C (9 a 11) HTTP, carreras y
documentación. La prueba va primero; si el RED es de compilación, basta la salida del build. Salvo que se diga otra cosa: 2 hamburguesas de 18.500
al 8 % y 1 limonada de 6.000 sin impuesto, entregadas, 43.000 en total.

### Bloque A

**1. Pagar por partes** (CA-2 a CA-5). `TableCheckSplitTests`:

- `PayingOneOfTwoLeavesTheOther`: paga 1 hamburguesa; pagado 18.500, falta 24.500, abierta; pagar lo que falta la cierra con quién y cuándo.
- `ThePartsOfAnItemAddUpToItsTotal`: `Theory` con las cuatro filas de «Redondeo», importes literales.
- `TheSelectionIsCheckedInOrder`: cerrada, cancelado, ya pagado, pendiente, moneda y total, con pares de dos.
- `MoreThanWhatIsLeftIsAlreadyPaid`: 3 de 2; 2 cuando falta 1; 1 cuando no falta nada. `FieldErrors` trae `items[1].quantity` cuando falla el
  segundo elegido.
- `OnlyTheChosenItemsMustBeServed`: con la limonada en `Sent`, cobra la hamburguesa; sin selección, `pending_items`.
- `APartlyPaidCheckCannotBeReleased` (`has_items`) y `APartlyPaidCheckMovesAndTakesMoreRounds`.
- `CancellingAPaidItemIsRejected`: pagado entero y a medias.
- `CancellingTheLastUnpaidItemClosesTheCheck`; sin ningún pago, cancelarlo todo la deja abierta y liberable.
- `AFreeItemStillHasToBePaid`: falta un plato de precio 0; sigue abierta.

`TableCheckChargeTests` se adapta a `SelectForCharge(null, …)` y a la firma de `Charge` sin cambiar los resultados esperados.

**2. Partes iguales** (CA-1). `EvenSplitTests`: `ThePartsAddUpExactly`, `Theory` con las cuatro primeras filas de «Partes iguales» y sus literales;
`EveryPartsCountAddsUp`, 100.001 entre 2 y 99, la suma es 100.001 y entre la mayor y la menor hay a lo sumo 1.

**3. Línea con importe fijado y devolución** (CA-2). En `PosSaleTests`: `AFixedLineTotalKeepsQuantityAndPrice`: 0,5 de 33,33 al 19 % con importe
16,66; `LineTotal` 16,66, impuesto 2,66, subtotal 14,00, y cantidad y precio intactos. En `TableCheckSplitTests`:

- `ReturningAVoidedSaleOwesItsItemsAgain`: también con 0,5 de 33,33 pagado a 16,67: vuelve a faltar 33,33.
- `ReturningOnAClosedCheckChangesNothing`: `false`, y sigue `Charged`.

**4. Persistencia.** `RestaurantSplitPersistenceTests`:

- `APartialChargeComesBackAsSaved`: `paid_quantity`, `paid_amount`, `paid_total` y el `CheckItemId` de la línea.
- `AnOldChargedCheckOwesNothing`: por SQL, una cuenta `Charged` y su plato sin nombrar las columnas nuevas; `RemainingTotal` y
  `RemainingQuantityOf` son 0.

`dotnet ef migrations add AddTableCheckSplit --project src/Modules/Pos/Modules.Pos.Infrastructure --context PosDbContext -o Persistence/Migrations`,
y se lee entera: si el `Up` trae algo distinto de cuatro `AddColumn`, el mapeo está mal.

### Bloque B

**5. Cobrar por platos** (CA-2 a CA-4). `SplitChargeHandlerTests`:

- `EachPersonGetsTheirOwnSale`: hamburguesa y luego lo que falta; dos ventas y dos números; dos eventos, cada uno sólo con lo suyo; auditoría
  con `remaining:24500` y luego sin él; un aviso al salón por cobro.
- `ThePartialSalesAddUpToTheCheck`: 1 × 33,33 en dos mitades; 16,67 y 16,66, y la suma es el total de la cuenta.
- `ARepeatOfAPartialChargeAnswersTheSameSale`: también con la cuenta ya cerrada; nada se paga dos veces.
- `TheSameIdWithOtherItemsConflicts`: otro plato, otra cantidad, y con y sin `items`.
- `ARejectedSelectionChangesNothing`: `Theory` con plato de otra cuenta (404), cancelado, ya pagado, sin entregar, otra moneda y total de la
  cuenta entera en vez del elegido.
- `AnInvalidSelectionMarksTheField`: `Theory` `[]`, repetido, cantidad 0, −1 y 0,001, y `itemId` vacío.
- `RegistersWithAndWithoutVatShareACheck`: el segundo tiquete no lleva impuesto; los totales suman 43.000.

En `PosSaleFingerprintTests`: `WithoutItemsTheChargeFingerprintIsTheOneOf911`, contra el literal
`17388b8351d0ac1392408e4781d140f759154bd9b4aae376a7fb923de6451e25`, calculado aparte para el `Charge()` por defecto; y
`TheItemsChangeTheFingerprint`. El primero nace en verde: se escribe y se corre **antes** de tocar `ComputeCharge`.

**6. Cancelar y anular** (CA-2, CA-4). En `SplitChargeHandlerTests`:

- `CancellingTheLastUnpaidItemIsAuditedAsCharged`.
- `VoidingAPartialSaleOwesItsItemsAgain`: vuelve a faltar 43.000; auditoría con `check:`; un aviso, después del commit; se vuelve a cobrar con
  otro `id`.
- `VoidingAfterTheTableClosedKeepsItClosed`: sin aviso.

`SaleReadAndVoidHandlersTests` queda en verde cambiando sólo el constructor.

**7. Lo que ve la pantalla.** En `KitchenRoundHandlersTests`: `TheCheckShowsWhatIsPaidAndWhatIsLeft`: con 1 hamburguesa pagada, cuenta 18.500 y
24.500, plato 1 y 1 con `remainingTotal` 18.500 y `suggestedTipPerUnit` 1.712,96, y sugerida 2.312; con la caja sin IVA, 1.850 y 2.450. Una cuenta
`Charged` con `paid_*` en 0 sale pagada entera. En `RestaurantRealtimeTests`, fila de cobro parcial.

**8. `split`** (CA-1). `GetTableCheckSplitHandlerTests`:

- `ThePartsAddUpToWhatIsLeft`: el ejemplo del contrato; con 1 hamburguesa pagada, reparte 24.500.
- `NinetyThousandInThreeIsThirtyEach` (E9).
- `InvalidPartsMarkTheField`: `Theory` nulo, 0, 1, 100 y una cuenta sin comandas.
- `AClosedCheckCannotBeSplit`, `WithRestaurantOffItIsForbidden` y `WithoutSaleCreateItIsForbidden`.

### Bloque C

**9. HTTP** (CA-1 a CA-5). `RestaurantSplitApiTests`:

- `PayingByItemsFreesTheTableWithTheLastOne` (E8): tras el primer cobro la mesa sigue ocupada, con `paidTotal` y `remainingTotal` en
  `GET /floor` y en la cuenta, y liberar da `has_items`; tras el segundo queda libre. Caja: dos ventas, 43.000. Dos eventos
  `pos.sale.created.v1` cuyas cantidades suman 3.
- `OneOfTwoCanBePaidAndNotAgain`: 201, luego pedir 2 da `item_already_paid` con el campo.
- `AnEvenSplitIsOneSaleWithItsPayments` (E9): `split` en 3 y un `charge` con dos tarjetas y un efectivo; un solo tiquete y la mesa libre.
- `VoidingAPartialSaleOwesItsItemsAgain`: la mesa sigue ocupada y se cobra todo de nuevo hasta cerrarla.
- `CancellingTheLastUnpaidItemFreesTheTable`.
- `SplitIsForbiddenOutsideTheRegister`: mesero, 403; otro tenant, 403; capacidad apagada, 403; cuenta ajena, 404.

Cambio: endpoints, registro y snapshot. Para éste corre `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey` y copia
`ValidationErrorKeys.actual.txt`; sólo se agregan líneas.

**10. Carreras** (CA-2, CA-4). `RestaurantSplitRaceTests`, con la cuenta retenida (`HoldCheckAsync`) y las peticiones en fila
(`WaitForLockQueueAsync`):

- `TwoRegistersChargingTheSameItemChargeItOnce`: 201 y `item_already_paid`; una venta y un evento.
- `TwoRegistersChargingDifferentItemsBothCharge`: 201 y 201; la segunda cierra.
- `CancellingAndChargingTheSameItemAreServedInOrder`: `Theory` con los dos órdenes.
- `VoidingAndChargingTheRestAreServedInOrder`: `Theory`; el cobro va por la caja del segundo cajero, para no chocar por la versión.
- `VoidingTwiceAtOnceReturnsTheItemsOnce`: 200 y `already_voided`; falta exacto, y la caja resta una vez.

Nacen en verde. Su RED: cambia a propósito `forUpdate: true` por `false` en el cobro y, para la última, lee la venta antes del candado; copia los
fallos y deshazlos con Edit.

**11. Documentación.** `README.md` y la regla. Al final, build de `src/Api`, las clases tocadas una vez, `OrdersReportPosApiTests`,
`PosTenantDataPurgerTests` y `.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos.

Comandos: `dotnet test tests/Modules/Pos/Modules.Pos.UnitTests --filter "FullyQualifiedName~<Prueba>"` y, para integración,
`dotnet test tests/Modules/Pos/Modules.Pos.IntegrationTests --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri`.

## Atajos prohibidos

- Dejar que la suma de los tiquetes difiera de la cuenta «por un céntimo», o relajar `total_changed` con una tolerancia.
- Partir el plato en dos filas, o cambiarle la cantidad.
- Calcular lo pagado en la aplicación o ajustar `paid_total` a mano, fuera de `RecalculateTotals`.
- Mirar lo ya pagado antes del candado de la cuenta, o antes que la repetición.
- Leer la venta antes del candado al anular, o reabrir una cuenta `Charged`.
- Tratar `items: []` como «todo», o ignorar un plato que no se puede cobrar y cobrar el resto.
- Agregar `items` a la huella cuando no vienen, ni siquiera como `null`.
- Un `UPDATE` de relleno en la migración, o leer `PaidQuantity` directo en el DTO.
- Limitar `parts` a 5, o meter la propina en `amount`.
- Probar las carreras con `Task.WhenAll` a secas o `Task.Delay` fijo.

## Lo que queda al criterio del implementador

- Nombres privados, comentarios y textos de los mensajes (los de campo, en español con tuteo).
- Cómo comparte `SelectForCharge` sus comprobaciones y cómo arma cada `Theory` sus datos.
- El orden de los parámetros de los constructores y la forma de la ayuda del segundo cajero en `RestaurantChargeScene`.
