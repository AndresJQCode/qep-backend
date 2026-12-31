# 911 - Restaurante 4: cobrar la cuenta de mesa con propina

- **Tarjeta:** https://trello.com/c/uWym6xsk (`[backend]`, rebanada 4 de 8) · **Clase:** compleja
- **Rama:** `feature/restaurant-charge-911` · **Habilita:** https://trello.com/c/nUT2KG2P
- **Parte de:** los specs 905, 907 y 909 (`2026-12-30-restaurant-*-design.md`), ya en la rama
- **Sigue:** la rebanada 5 (https://trello.com/c/zkDrpz9K), que no se construye aquí

## Qué y por qué

> El cajero cobra la cuenta con su caja abierta: nace una venta del POS, con propina voluntaria aparte, y la mesa queda libre.

Necesidad: https://trello.com/c/JIcuaSjm
Evidencia: ninguna

**Contrato aprobado por el owner (2026-12-28),** literal de la tarjeta, bajo `/api/v1/tenants/{tenantId}`, errores de negocio en 422:

> - `POST /restaurant/checks/{id}/request-bill`, permiso `restaurant.table.serve`. propuesto
> - `POST /restaurant/checks/{id}/charge`, permiso `pos.sale.create` (el permiso ya existe, no cambia): `id`, `cashSessionId`,
>   `customerId` opcional, `tipAmount`, pagos y total esperado. propuesto
> - `/restaurant/settings` suma `suggestedTipPercentage`. propuesto
> - Venta del POS (`PosSaleResponse`): suma `tipAmount`. ya existe, cambia
> - Resumen de caja (sesión abierta y cierre): suma `tipTotals` por medio, y `expectedCash` incluye la propina en efectivo. ya existe,
>   cambia
> - Errores nuevos: `restaurant.check.pending_items` (platos sin entregar), `restaurant.check.total_changed`,
>   `restaurant.check.currency_mismatch`, `restaurant.tip.invalid` (campo propina).
> - Lo que no cambia: los `pos.session.*` y `pos.sale.*`, `POST /pos/sales` y los eventos `pos.sale.created.v1` y
>   `pos.sale.voided.v1` que consume el inventario.

**Decisiones aprobadas:** propina sugerida de 10 %, configurable de 0 a 10 %, sobre el valor sin impuestos; se puede cambiar o quitar.
No suma a ventas. Se cobra el precio fijado al enviar cada plato. Anular la venta no reabre la mesa. Venta y cierre de mesa van en una
sola transacción.

**Criterios de aceptación:**

| CA | Criterio | Pasos |
| --- | --- | --- |
| CA-1 | La venta y el cierre de la mesa ocurren juntos o no ocurre ninguno | 3, 7, 10, 11 |
| CA-2 | Repetir el cobro con el mismo `id` no cobra dos veces | 7, 10, 11 |
| CA-3 | Los pagos cubren total más propina; la propina no entra en el total de ventas ni en los impuestos | 1, 2, 7, 10 |
| CA-4 | El efectivo esperado incluye la propina pagada en efectivo, y anular la venta la descuenta | 2, 5, 10 |
| CA-5 | Una venta de mostrador lleva propina 0 y se comporta como hoy | 1, 5, 6, 10 |
| CA-6 | Con platos sin entregar responde `restaurant.check.pending_items`; si el total cambió, `restaurant.check.total_changed` | 3, 7, 11 |
| CA-7 | El inventario se descuenta una sola vez, al cobrar | 7, 10, 11 |

Escenarios de la tarjeta: ninguno. De la necesidad habilita E6 (cobrar con propina) y E7 (sin caja abierta). Fuera: dividir la cuenta
(5) e impuesto al consumo.

## Diseño

**Términos de la tarjeta** (mandan sobre el glosario):

- **Cuenta de mesa** (`TableCheck`): consumo abierto de una **Mesa** hasta que se cobra. _Evitar:_ pedido, factura.
- **Propina** (`Tip`): valor voluntario que se cobra aparte de la venta. _Evitar:_ servicio.

`Propina` todavía no está en `docs/glosario.md`: se agrega. Todo vive en el módulo Pos.

### Contrato HTTP

**`POST /restaurant/checks/{checkId}/charge`** · `pos.sale.create` · 201 con `Location: …/pos/sales/{id}`, o 200 al repetir.

```json
{
  "id": "0199…01", "cashSessionId": "0199…02", "customerId": null,
  "expectedTotal": 43000, "tipAmount": 4300,
  "payments": [{ "method": "Cash", "tendered": 50000 }]
}
```

- `expectedTotal` es el total de la cuenta que vio el cajero, **sin** propina. `payments` tiene la forma de `POST /pos/sales`; en tarjeta
  y transferencia, `amount` es lo que se cobra con ese medio, propina incluida.
- `expectedTotal` y `tipAmount` son obligatorios: ausente no es 0 (422 `validation.failed`). Sin propina se manda `0`.
- Responde `PosSaleResponse`, el tiquete, como `POST /pos/sales`.

**`POST /restaurant/checks/{checkId}/request-bill`** · `restaurant.table.serve` · sin cuerpo · 200 `TableCheckDto`, como mover y liberar.

**Campos que se suman** (siempre al final del record; ninguno cambia de nombre ni de tipo):

| DTO | Campo |
| --- | --- |
| `PosSaleResponse` | `decimal TipAmount` |
| `PosOpenSessionResponse`, `PosSessionSummaryResponse` | `IReadOnlyList<PosPaymentTotalResponse> TipTotals`: los tres medios siempre, en cero si no hubo |
| `PosSessionSummaryResponse` | `IReadOnlyList<PosPaymentTotalResponse> VoidedAfterCloseTipTotals`, con la misma forma |
| `RestaurantSettingsDto` | `decimal SuggestedTipPercentage` |
| `TableCheckDetailDto` | `bool BillRequested`, `decimal SuggestedTipPercentage`, `decimal SuggestedTipAmount` |
| `TableCheckDto`, `TableCheckSummaryDto` | `bool BillRequested` |

El `status` de una cuenta suma el valor `Charged`.

**Errores de `charge`,** en el orden en que se miran:

| # | Código | Estado | Cuándo |
| --- | --- | --- | --- |
| 1 | `authorization.denied` | 403 | Otro tenant, sin permiso o sin membresía activa |
| 2 | `tenancy.module_not_enabled` | 403 | Capacidad `restaurant` apagada |
| 3 | `validation.failed` | 422 | Forma del cuerpo |
| 4 | `pos.sale.id_conflict` | 422 | El `id` ya es de otra venta (de mostrador, de otra cuenta o con otro contenido) |
| 5 | `pos.session.not_open`, `pos.sale.session_mismatch` | 422 | Sin caja abierta, o no es la del cajero |
| 6 | `restaurant.check.not_found` | 404 | La cuenta no existe en el tenant |
| 7 | `restaurant.check.closed` | 422 | Ya se cobró o se liberó |
| 8 | `restaurant.check.pending_items` | 422 | Algún plato en `Sent` o `Ready` |
| 9 | `restaurant.check.currency_mismatch` | 422 | La caja está en otra moneda que la cuenta |
| 10 | `restaurant.check.total_changed` | 422 | `expectedTotal` no es el total de hoy |
| 11 | `pos.sale.customer_not_allowed` (403), `pos.sale.customer_*` | 422 | Los de `POST /pos/sales` |
| 12 | `restaurant.tip.invalid` | 422 | Negativa, con más de 2 decimales o mayor que 100.000.000; trae `errors.tipAmount` |
| 13 | `pos.sale.*` de líneas, tope del consumidor final y pagos | 422 | Los de hoy; una cuenta sin platos da `pos.sale.lines_required` |
| 14 | `pos.sale.discount_not_allowed` | 403 | Total 0 sin `pos.sale.discount`, como en el POS |
| 15 | `concurrency.conflict` | 412 | La caja cambió mientras se cobraba; se reintenta con el mismo `id` |

`request-bill`: 404 `restaurant.check.not_found` y 422 `restaurant.check.closed`.

**Por qué el paso 2 va en el handler.** `pos.sale.create` exige la capacidad `pos`, no `restaurant` (`PosRegistration`): la política sola
dejaría cobrar con el restaurante apagado. Se usa `TenantModuleGuard.EnsureEnabledAsync(…, TenantModuleKeys.Restaurant, …)`, hecho para
este caso. El permiso no cambia.

### Propina en la venta (`Modules.Pos.Domain`)

```csharp
// Restaurant/Tip.cs
public static class Tip
{
    public const string InvalidCode = "restaurant.tip.invalid";
    public static void EnsureValid(decimal amount);        // 0 a PosLimits.MaxCashAmount, máximo 2 decimales; si no, TipException
    // Siempre hacia abajo: la sugerencia nunca pasa del porcentaje.
    public static decimal Suggest(decimal netTotal, decimal percentage, PriceRounding rule);
}
public sealed class TipException : DomainException, IHasFieldErrors   // FieldErrors["tipAmount"], en español

// PosSale.cs
public decimal TipAmount { get; }           // en la moneda de la venta
public TableCheckId? TableCheckId { get; }  // de qué cuenta salió; nula en mostrador
public static PosSale Create(/* lo de hoy */, decimal tipAmount = 0m, TableCheckId? tableCheckId = null);

// PosPayment.cs
public decimal TipAmount { get; }           // la parte de este pago que es propina
public decimal PaidAmount => Amount + TipAmount;   // no se guarda
```

`Subtotal`, `TaxAmount`, `Total` y `TaxBreakdown()` no ven la propina. El tope del consumidor final compara `Total`, sin propina. La
propina se guarda aparte y no como una línea: una línea entraría en ventas, impuestos, reportes e inventario.

**Reglas de pago.** `BuildPayments(saleId, total, tip, inputs)` usa `due = total + tip` donde hoy usa `total`, con los mismos códigos:
tarjeta o transferencia no pasan de `due`, el efectivo cubre lo que falte y `ChangeAmount = tendered − efectivo que falta`. La rama
«total 0» pasa a ser «`due` 0». Con propina 0, `due == total`: el mostrador queda igual.

**Reparto entre medios.** El contrato trae una sola propina y varios pagos. La regla:

> Los pagos cubren primero la venta: tarjetas y transferencias en el orden en que llegaron, y el efectivo de último. Lo que cada pago
> trae por encima de lo que faltaba de la venta es propina.

```text
restante = total
por cada pago (tarjetas y transferencias en su orden; al final el efectivo):
    aplicado = min(pagado, restante);  propina del pago = pagado − aplicado;  restante −= aplicado
```

Son sumas y restas de importes con 2 decimales, sin divisiones: Σ `Amount` = `Total` y Σ `TipAmount` = propina, exactas. El efectivo va
de último porque el caso corriente es «la cuenta con tarjeta y la propina en efectivo», y la regla lo clasifica bien sin preguntar. La
posición guardada de cada pago sigue siendo la del cuerpo.

Con venta 43.000 y propina 4.300:

| Pagos | Reparto (venta / propina) | Cambio |
| --- | --- | --- |
| Tarjeta 47.300 | 43.000 / 4.300 | 0 |
| Efectivo, recibido 50.000 | 43.000 / 4.300 | 2.700 |
| Tarjeta 43.000 y efectivo, recibido 5.000 (en cualquier orden) | Tarjeta 43.000 / 0; efectivo 0 / 4.300 | 700 |
| Tarjeta 20.000 y efectivo, recibido 30.000 | Tarjeta 20.000 / 0; efectivo 23.000 / 4.300 | 2.700 |
| Tarjeta 20.000 y transferencia 27.300 | Tarjeta 20.000 / 0; transferencia 23.000 / 4.300 | 0 |
| Transferencia 45.000 y efectivo, recibido 2.300 | Transferencia 43.000 / 2.000; efectivo 0 / 2.300 | 0 |

`expectedCash` no depende del reparto: siempre sube en todo el efectivo que quedó en la caja (`Amount + TipAmount` de efectivo).

**En la respuesta,** `payments[].amount` es `PaidAmount`. Así Σ `payments[].amount` = `total + tipAmount`, el valor de la tarjeta es el
que se cobró en el datáfono y `tendered − amount` sigue siendo el cambio. En mostrador es el `amount` de hoy.

### Caja (`CashSession`)

Seis acumulados nuevos: `CashTipTotal`, `CardTipTotal`, `TransferTipTotal` y `VoidedAfterCloseCashTipTotal`,
`VoidedAfterCloseCardTipTotal`, `VoidedAfterCloseTransferTipTotal`.

| Momento | Efecto |
| --- | --- |
| `RegisterSale` | Suma la propina de cada pago a su medio. `SalesTotal`, `CashTotal`, `CardTotal` y `TransferTotal` reciben sólo venta |
| `LiveExpectedCash` | `OpeningFloat + CashTotal + CashTipTotal`; `Close` congela ese valor |
| `RegisterVoid`, caja abierta | Resta exactamente lo que sumó, propina incluida |
| `RegisterVoid`, caja cerrada | El arqueo firmado no cambia; la propina se suma a los tres `VoidedAfterClose…TipTotal` |

`AmountsByMethod` pasa a recibir qué importe leer (`Func<PosPayment, decimal>`) y se usa dos veces, en vez de copiar el `switch`. Se
conserva Σ `paymentTotals` = `salesTotal`. `VoidedAfterCloseTotal` y sus `paymentTotals` siguen siendo sólo ventas.

`PosSale.Void` no cambia: conserva la propina como historia y no toca la cuenta, que sigue `Charged`.

### Cuenta de mesa (`TableCheck`)

```csharp
// Estado nuevo: TableCheckStatus.Charged. Se guarda como texto de 10 y sin CHECK: no pide migración.
public static readonly PriceRounding FixedPrices;   // new(2, Nearest): un precio ya fijado no se vuelve a redondear
public DateTimeOffset? BillRequestedAt { get; }

public IReadOnlyList<CheckItem> ActiveItems();                       // sin cancelados: por comanda y, en ella, por posición
public decimal NetTotal(Func<int, int> effectiveTaxPercentage);      // Σ VatIncludedLine.Compute(…, FixedPrices).Subtotal
public void EnsureChargeable(string currency, decimal expectedTotal); // closed → pending_items → currency_mismatch → total_changed
public void Charge(MemberId member, DateTimeOffset now);             // EnsureOpen; Charged, ClosedAt, ClosedBy
public bool RequestBill(DateTimeOffset now);                         // EnsureOpen; false si ya estaba pedida
```

- **Pendiente** es un plato activo en `Sent` o `Ready`, también el que no pasa por cocina: se marca entregado.
- `ActiveItems` es un método y no una propiedad para que EF no lo tome por otra relación. `RecalculateTotals` lo usa.
- `Release` responde `restaurant.check.closed` sobre una cuenta `Charged`; hoy diría `has_items`. Repetir sobre una liberada sigue en
  200. Mover, enviar y cancelar ya caen en `EnsureOpen`.
- La cuenta cobrada sale del índice parcial `status = 'Open'`: la mesa queda libre. Conserva `ItemsCount` y `Total`.

**Pedir la cuenta es una marca, no un estado.** `Open` sostiene el índice de una cuenta por mesa, `ListOpenAsync` y `EnsureOpen`.

- Repetir responde 200 sin efecto. Se puede pedir con platos pendientes o sin consumo; cobrar no exige haberla pedido.
- **Enviar otra comanda quita la marca** (`SendRound`): la mesa siguió consumiendo y la cuenta que se llevó ya no sirve. Cancelar,
  entregar y mover la conservan.
- Avisa a `restaurant:floor`; a cocina no.

### Qué líneas lleva la venta

Una línea por plato activo, en el orden de `ActiveItems()`, con la foto del plato (variante, producto, código, nombre, cantidad, precio) y
descuento 0. La nota no viaja.

- **Sin catálogo.** No se leen productos ni se validan precio, tasa o estado: un producto desactivado o que cambió de precio después de
  enviarlo se cobra igual.
- **Redondeo.** `PosSaleLine.Create` vuelve a redondear el precio con la regla que recibe. Se le pasa `TableCheck.FixedPrices`, que sobre
  2 decimales es la identidad, y no la regla vigente del tenant: si cambió desde el envío, movería el precio que el cliente vio. La venta
  guarda esa regla.
- **Impuestos.** `session.EffectiveTaxPercentage(item.TaxPercentage)`: la tasa guardada, o 0 si la empresa de la caja no cobra IVA. El
  precio ya incluye el impuesto, así que el total no cambia y `sale.Total == check.Total` siempre.
- **Costo.** El vigente al cobrar, por `IPosVariantCostLookup`, como toda venta (spec 2026-11-10 §4.2).
- **Variantes repetidas.** No se agrupan: dos platos iguales son dos líneas, como ya permite el POS. El evento lleva un `lineId` por línea
  y el inventario descuenta cada una.
- **Tope.** `SendKitchenRoundHandler` ya limita la cuenta a `PosLimits.MaxLines` platos activos: siempre cabe en una venta.

### Camino común de la venta (`Modules.Pos.Application`)

De `CreatePosSaleHandler` se extrae `PosSaleCheckout`, que usan los dos cobros:

```csharp
public sealed record PosSaleCheckoutRequest(
    Guid TenantId, PosSaleId SaleId, Guid CashSessionId, MemberId Cashier, string Fingerprint,
    IReadOnlyList<PosPaymentRequest> Payments, Guid? CustomerId);

/// Lo que cambia entre los dos cobros.
public sealed record PosSaleDraft(IReadOnlyList<PosSaleLineInput> Lines, PriceRounding Rounding)
{
    public decimal TipAmount { get; init; }
    public TableCheckId? TableCheckId { get; init; }
    public Action<PosSale, DateTimeOffset>? OnRegistered { get; init; }  // antes de guardar, en la misma transacción
    public Func<Task>? OnCommitted { get; init; }                        // después del commit y antes de armar la respuesta
}

public sealed class PosSaleCheckout(/* sesiones, ventas, números, unidad de trabajo, candado, auditoría, eventos, cajeros, clientes,
    tenants, contexto, relojes */)
{
    public Task<PosSaleCreation> RunAsync(
        PosSaleCheckoutRequest request,
        Func<CashSession, CancellationToken, Task<PosSaleDraft>> prepare,
        CancellationToken cancellationToken);
}
```

`RunAsync` conserva, en su orden y con sus comentarios, los pasos de hoy: transacción → candado del `id` → repetición → caja → **`prepare`** →
cliente → `PosSale.Create` → total en cero → número → `RegisterSale` → evento → auditoría `pos.sale.created` → `OnRegistered` → guardar →
commit → `OnCommitted`; y el `catch` que limpia, relee una vez y decide entre repetición, `id_conflict` o el error original.

En `CreatePosSaleHandler` quedan permiso, validador, cajero, huella y un `prepare` con las líneas del catálogo, el descuento y la regla de
redondeo. El orden de los errores no cambia. Las reglas de cada pago del validador pasan a `PosPaymentRules`, que usan los dos.

`PosSaleCheckout` es una clase concreta sin interfaz, registrada en `AddPosModule`; precedente, `RestaurantRealtimeAccess`.

### Cobrar (`ChargeTableCheckHandler`)

```csharp
public sealed record ChargeTableCheckCommand(
    Guid TenantId, Guid CheckId, Guid Id, Guid CashSessionId, decimal? ExpectedTotal, decimal? TipAmount,
    IReadOnlyList<PosPaymentRequest> Payments, Guid? CustomerId = null) : ICommand<PosSaleCreation>;
```

1. `PosAuthorization.EnsureAuthorized(SaleCreate)`, `TenantModuleGuard`, validador, `PosCashierResolver` y huella.
2. `checkout.RunAsync` con este `prepare`:
   1. `checks.FindWithRoundsAsync(…, forUpdate: true)`; nulo → `TableCheckErrors.NotFound`.
   2. `check.EnsureChargeable(session.Currency, expectedTotal)`. Sin comandas, `check.Currency` es nula y no se compara.
   3. Costos y líneas; borrador con `TableCheck.FixedPrices`, propina e id de la cuenta.
   4. `OnRegistered`: `check.Charge(cashier, now)` y auditoría `restaurant.check.charged`, recurso `table_check`, campos `sale:{id}` y
      `tip:{0.##}`.
   5. `OnCommitted`: `realtime.FloorChangedAsync(tenantId, checkId)`. A cocina no: no queda nada pendiente, como al liberar.

La repetición reconocida no vuelve a auditar, publicar ni avisar.

**Idempotencia por `id`.** El `id` es el de la venta y comparte `PK_sales` y candado con el mostrador. La huella es
`PosSaleFingerprint.ComputeCharge(command)`: SHA-256 del JSON
`["table-check", checkId, cashSessionId, expectedTotal, tipAmount, [[method, amount, tendered, reference], …]]`, más `customerId` sólo si
viene. El primer elemento la separa de la de mostrador, cuyo primer elemento es un uuid. `expectedTotal` y `tipAmount` van con todos sus
decimales, sin recortar a 2: una propina inválida no puede pasar por repetición de una válida. `Compute` y sus literales no cambian.

| Caso | Respuesta |
| --- | --- |
| Mismo `id` y contenido, aunque la caja ya esté cerrada o la venta anulada | 200 con la venta como está hoy |
| Mismo `id`, otra propina, pagos, cuenta, caja, cliente o total esperado | `pos.sale.id_conflict` |
| `id` de una venta de mostrador, o al revés | `pos.sale.id_conflict` |
| Otro `id` sobre una cuenta ya cobrada | `restaurant.check.closed` |

### Concurrencia

**Orden de candados:** `id` de la venta (consultivo) → salón → cuenta → consecutivo → caja. Cobrar toma `id`, cuenta, consecutivo y caja;
**no** toma el salón, como liberar.

| Operación | Qué toma |
| --- | --- |
| `POST /pos/sales` | `id` → consecutivo → caja (versión, al guardar) |
| Abrir, mover, guardar el salón | salón → cuenta |
| Enviar, cancelar, listo, entregado, liberar, pedir la cuenta | cuenta |
| Cerrar la caja, anular | venta (sólo anular) → caja |

Ninguna toma dos en orden contrario, así que no hay ciclo. La caja se lee antes de esperar la cuenta y no se bloquea: si cambió en ese
rato, lo dice su `Version`.

| Carrera | Resultado |
| --- | --- |
| El mismo cobro dos veces | 201 y 200; una venta |
| Dos cajeros cobran la misma cuenta | 201 y `restaurant.check.closed` |
| Enviar contra cobrar | Envío primero: `pending_items`. Cobro primero: el envío recibe `closed` |
| Cancelar contra cobrar | Cancelación primero: `total_changed`. Cobro primero: la cancelación recibe `closed` |
| Vender en el mostrador o cerrar la caja mientras el cobro espera la cuenta | El cobro da 412 y no guarda nada: ni venta, ni número, ni evento, ni cierre. Reintentar con el mismo `id` sirve si la caja sigue abierta |
| Quitar la mesa del salón contra cobrar | Se guarda si ya leyó la cuenta cerrada; si no, `restaurant.table.in_use`. Los dos valen |

### Propina sugerida

**Configuración.** `RestaurantSettings` suma `SuggestedTipPercentage`, 10 por defecto, con
`bool ChangeSuggestedTip(decimal percentage, DateTimeOffset now)`; `Replace` no cambia. Sin fila, leer da 10.

- `UpdateRestaurantSettingsCommand` y su request suman al final `decimal? SuggestedTipPercentage = null`. **Ausente o nulo conserva el
  guardado**: un cliente de la 909 no lo pisa. Si viene, va de 0 a 10 con máximo 2 decimales (`validation.failed`, clave
  `suggestedTipPercentage`).
- La auditoría lista sólo los campos que cambiaron. Si nada cambió, no escribe ni audita.
- `GetRestaurantSettingsHandler` devuelve el porcentaje también en su salida temprana de «sin exclusiones».

**Quién la calcula.** El servidor, en `TableCheckDetailDto`: `GET /settings` pide `restaurant.layout.manage`, que ni el cajero ni el mesero
tienen, y la pantalla no debe calcular impuestos.

- Base: `check.NetTotal(…)`, el subtotal que tendrá la venta, con la tasa de la **caja abierta de quien pregunta**
  (`PosSellingCurrency.ResolveContextAsync`); sin caja abierta, con la tasa guardada del plato.
- Se redondea hacia abajo a los decimales de la regla de la moneda de la cuenta (`ITenantPriceRounding`), máximo 2: en COP, pesos enteros.
- Sin comandas es 0 y no se leen redondeo ni caja.
- Ejemplo: 2 hamburguesas de 18.500 al 8 % y una limonada de 6.000 sin impuesto. Total 43.000, base 40.259,26, sugerida 4.025. En una caja
  sin IVA la base es 43.000 y la sugerida 4.300.

`TableCheckDetails` deja de ser estática y pasa a clase inyectada (salón, configuración, cajas, membresías, moneda, redondeo, reloj y
contexto), con `BuildAsync(check, ct)`; `TableNameAsync` sigue estática para `MarkCheckItemReady`. Así enviar, cancelar, entregar y leer
devuelven la misma sugerencia. En esos handlers reemplaza a `floors` y `tenantClock` donde sólo servían para la respuesta.

La sugerida no se valida al cobrar: el cajero puede mandar cualquier propina válida.

### Lo que la propina no toca

| Sitio | Por qué queda fuera |
| --- | --- |
| Informe de pedidos y ventas | `OrdersReportSource.SalesBranch` lee `subtotal`, `tax_amount` y `total` |
| Margen | `MarginReportSource.SalesBranch` lee `sale_lines` |
| Lista de ventas | `PosSaleListItemResponse.Total` es la venta |
| Inventario | `PosSaleCreatedEvent` lleva líneas y cantidades, sin importes. No se toca `IPosSaleEventPublisher.cs` |
| Factura electrónica | Ni Invoicing ni Siigo leen ventas del POS; factura es sólo de pedidos |

### Persistencia

Migración `AddRestaurantCharge` (Pos), sólo aditiva: su `Up` trae `AddColumn`, un `CreateIndex` y un `AddForeignKey`. No borra, no acorta y
no pisa datos.

| Tabla | Columnas |
| --- | --- |
| `sales` | `tip_amount numeric(14,2)` no nula `DEFAULT 0`; `table_check_id uuid` nula |
| `sale_payments` | `tip_amount numeric(14,2)` no nula `DEFAULT 0` |
| `cash_sessions` | `cash_tip_total`, `card_tip_total`, `transfer_tip_total`, `voided_after_close_cash_tip_total`, `voided_after_close_card_tip_total`, `voided_after_close_transfer_tip_total`: `numeric(14,2)` no nulas `DEFAULT 0` |
| `table_checks` | `bill_requested_at timestamptz` nula |
| `restaurant_settings` | `suggested_tip_percentage numeric(4,2)` no nula `DEFAULT 10` |

- **`suggested_tip_percentage` lleva `.HasDefaultValue(10m).HasSentinel(10m)`.** Sin el sentinel EF omite el 0 del `INSERT` y la base
  guarda 10: quien quita la sugerencia en su primer guardado la vería volver. Es el caso de `company_charges_vat`.
- FK `(tenant_id, table_check_id)` → `table_checks`, `Restrict`, con el índice que EF crea para ella. **No es único:** la rebanada 5 trae
  varias ventas por cuenta. No declares otro índice sobre esas columnas.
- `PaidAmount` se ignora en el mapeo.

**No cambian, comprobado:** el purgador borra `sales` antes que `table_checks`, que es lo que pide la FK nueva; la sonda de usuarios ya
mira `ClosedBy`, que ahora también es quien cobró, y `CashierId`; el uso de variante ya cuenta `sale_lines` y `check_items`.

### Rollout

- Un pod viejo inserta ventas y cajas sin nombrar las columnas nuevas: toman 0. El mostrador funciona durante el despliegue.
- Un pod viejo no sabe leer `Charged`, y al anular o cerrar una caja con propinas las ignoraría. Vale el aviso de la 909: `restaurant` se
  prende **después de terminar el rollout**, y hoy está apagada (`docs/estado.md`). Si estuviera prendida, se despliega con el salón
  cerrado.

### Lo que queda listo para la rebanada 5

`table_check_id` admite varias ventas, `Charge` está separado de `EnsureChargeable`, el borrador recibe las líneas ya elegidas y la huella
puede sumar `items` sólo cuando vengan. La cantidad pagada de cada plato no se guarda aquí: antes de la 5 una cuenta se cobra entera, así
que su columna nace allá con 0 y no necesita relleno.

### Decisiones

Decisión tomada: `charge` comprueba la capacidad `restaurant` en el handler con `TenantModuleGuard`; alternativa: confiar en la política; se deshace con: quitar la llamada; fuente: `PosRegistration` (`pos.sale.create` sólo exige `pos`) y CA-6 de la 905.

Decisión tomada: extraer `PosSaleCheckout` y usarlo en los dos cobros; alternativa: que `charge` llame a `CreatePosSaleHandler`, o copiarlo; se deshace con: volver a meter el cuerpo en el handler; fuente: `CreatePosSale.cs`, cuya transacción se abre adentro y cuyas líneas se validan contra el catálogo.

Decisión tomada: la propina se guarda en la venta y, repartida, en cada pago; alternativa: sólo en la venta, o como una línea; se deshace con: dejar de escribir las columnas; fuente: `tipTotals` del contrato, y `SalesBranch` de los dos reportes, que sumarían una línea.

Decisión tomada: los pagos cubren primero la venta, electrónicos en su orden y efectivo de último, y el excedente es propina; alternativa: repartir en proporción, o pedir la propina por pago; se deshace con: cambiar el reparto en `BuildPayments`; fuente: el contrato (un solo `tipAmount`), y que la proporción deja centavos por repartir y clasifica mal «cuenta con tarjeta, propina en efectivo».

Decisión tomada: `payments[].amount` de la respuesta incluye la propina de ese pago; alternativa: sólo lo aplicado a la venta, o un campo nuevo por pago; se deshace con: devolver `Amount`; fuente: `pos-ticket.tsx` del frontend, que imprime ese valor junto a lo cobrado, y que el contrato sólo suma `tipAmount` a la venta.

Decisión tomada: la propina va de 0 a 100.000.000 con 2 decimales; alternativa: limitarla al total o al 10 %; se deshace con: cambiar `Tip.EnsureValid`; fuente: `PosLimits.MaxCashAmount` («topes contra errores de digitación, no reglas de negocio») y que la tarjeta dice que se puede cambiar; una digitación errada ya choca con los pagos.

Decisión tomada: una propina inválida es error de dominio con campo, y la ausente es `validation.failed`; alternativa: todo en el validador; se deshace con: mover la regla; fuente: el contrato (`restaurant.tip.invalid`, campo propina) y `CloseCashSessionValidator` («ausente no es 0»).

Decisión tomada: `voidedAfterCloseTipTotals` se suma al resumen de caja; alternativa: no decirlo, o meterla en `voidedAfterClosePaymentTotals`; se deshace con: quitar el campo; fuente: CA-4 y spec 2026-12-08: sin él, el dinero devuelto de una caja cerrada no se explica, y mezclarlo rompe que esos totales sumen `voidedAfterCloseTotal`. No está en el contrato: es aditivo.

Decisión tomada: la sugerencia viaja calculada en `TableCheckDetailDto`, con su porcentaje; alternativa: que la pantalla lea la configuración y calcule; se deshace con: quitar los dos campos; fuente: el permiso de `GET /settings` y «backend for frontend» en `CLAUDE.md`. No está en el contrato: es aditivo.

Decisión tomada: la sugerencia usa el IVA de la caja abierta de quien pregunta y redondea hacia abajo; alternativa: la tasa guardada siempre, o al más cercano; se deshace con: cambiar la tasa o el modo en `TableCheckDetails` y `Tip.Suggest`; fuente: `PosSellingCurrency`, que ya hace lo mismo en la vista previa, y el tope aprobado del 10 %.

Decisión tomada: la venta guarda la regla de redondeo fija de 2 decimales y no la del tenant; alternativa: la vigente al cobrar; se deshace con: pasar `ITenantPriceRounding`; fuente: `PosSaleLine.Create`, que redondea otra vez el precio, y la decisión aprobada del precio fijado.

Decisión tomada: el orden es pendientes, moneda y total; alternativa: total primero; se deshace con: reordenar `EnsureChargeable`; fuente: una comanda recién enviada cambia el total y deja pendientes, y lo que hay que resolver primero es entregar.

Decisión tomada: pedir la cuenta es una marca con fecha, visible como `billRequested`, y otra comanda la quita; alternativa: un estado nuevo, o conservarla; se deshace con: no limpiarla en `SendRound`; fuente: el índice y las consultas que filtran `status = 'Open'`.

Decisión tomada: liberar una cuenta cobrada responde `restaurant.check.closed`; alternativa: dejar `has_items`; se deshace con: quitar la comprobación en `Release`; fuente: `TableCheck.EnsureOpen`.

Decisión tomada: `sales.table_check_id` con FK, sin guardar el plato en cada línea; alternativa: sin FK, o sumar `sale_lines.check_item_id`; se deshace con: quitar la FK; fuente: las dos tablas son del mismo módulo, y nada lee hoy el plato de una línea.

Decisión tomada: `suggestedTipPercentage` ausente en el `PUT` conserva el guardado; alternativa: volver a 10, o exigirlo; se deshace con: `NotNull` en el validador; fuente: los clientes de la 909, que sólo mandan las categorías.

**Descartado:**

- **Llamar a `POST /pos/sales` desde el cobro (camino corto):** daría `price_changed` y `product_inactive`, y la mesa se cerraría en otra
  transacción.
- **Bloquear la caja con `FOR UPDATE`:** cambiaría cómo se serializa el POS; `Version` ya decide.
- **Cerrar la mesa con un consumidor del evento de venta:** rompe CA-1.
- **Sumar la propina a `CashTotal`:** `paymentTotals` dejaría de sumar `salesTotal`.

## Código a imitar

| Pieza | Archivo |
| --- | --- |
| `PosSaleCheckout` | `src/Modules/Pos/Modules.Pos.Application/CreatePosSale.cs` |
| `ChargeTableCheck` y `RequestTableCheckBill` | `Restaurant/OpenTableCheck.cs` y `Restaurant/ReleaseTableCheck.cs`, en el mismo proyecto |
| `TipException` | `src/Modules/Pos/Modules.Pos.Domain/Restaurant/CheckItemException.cs` |
| Acumulados de caja y sus columnas | `VoidedAfterClose…` en `CashSession.cs` y `PosDbContext.cs` |
| Valor por defecto con sentinel | `CompanyChargesVat` en `PosDbContext.ConfigureCashSession` |
| Clase de aplicación inyectada | `RestaurantRealtimeAccess` en `Restaurant/RestaurantRealtime.cs` |
| Guarda de capacidad | `src/Modules/Hr/Modules.Hr.Application/HrAuthorization.cs` |
| Tasa de la caja de quien pregunta | `src/Modules/Pos/Modules.Pos.Application/PreviewPosSale.cs` |
| Carrera con el candado del `id` | `PosSaleApiTests.ARetryWhileTheFirstSendIsInFlightWaitsForItAndLeavesOneSale` |
| Carrera con la cuenta retenida | `RestaurantRoundsApiTests.SendingWhileReleasingNeverLeavesItemsInAReleasedCheck` |
| Evento en el outbox | `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosSaleOutboxTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: `Up` sin borrar datos, TDD con evidencia literal, línea `Session:` y sin `Co-Authored-By`.
- `CLAUDE.md`, «Convenciones del backend»: backend para el frontend con el motivo en el DTO, doble capa de autorización, errores de base
  por nombre de índice, auditoría y outbox en la misma transacción.
- `.claude/rules/quotations-pos-catalog.md`: candados salón → cuenta, contadores en `RecalculateTotals`, avisos justo después del commit,
  ningún índice de EF sobre las columnas de una FK.
- `.claude/rules/sql-entre-modulos.md`: los reportes leen `pos.sales` por nombre; no se renombra ninguna columna.
- `.claude/rules/build-y-despliegue.md`: migración aditiva, generada con el factory de diseño.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica en unitarias; esperas filtradas por `current_database()`.
- `CLAUDE.md`, «Verificación»: pruebas filtradas, sin gate; en Windows la integración lleva `-e DOCKER_HOST=npipe://./pipe/kiri`.

## Archivos

`P` = `src/Modules/Pos`, `T` = `tests/Modules/Pos`.

**Crear**

| Archivo | Responsabilidad |
| --- | --- |
| `P/Modules.Pos.Domain/Restaurant/Tip.cs` | Validar y sugerir la propina; `TipException` |
| `P/Modules.Pos.Application/PosSaleCheckout.cs` | El camino común de una venta y sus dos records |
| `P/Modules.Pos.Application/PosPaymentRules.cs` | Las reglas de forma de los pagos, para los dos validadores |
| `P/Modules.Pos.Application/Restaurant/ChargeTableCheck.cs` | Comando, validador y handler del cobro |
| `P/Modules.Pos.Application/Restaurant/RequestTableCheckBill.cs` | Comando y handler de pedir la cuenta |
| `P/Modules.Pos.Infrastructure/Persistence/Migrations/<fecha>_AddRestaurantCharge.cs` | La migración (designer y snapshot son derivados) |
| `T/Modules.Pos.UnitTests/PosSaleTipTests.cs` | Propina, reparto y caja |
| `T/Modules.Pos.UnitTests/Restaurant/TableCheckChargeTests.cs` | Reglas de la cuenta y sugerencia |
| `T/Modules.Pos.UnitTests/Restaurant/ChargeTableCheckHandlerTests.cs` | El cobro con dobles |
| `T/Modules.Pos.UnitTests/Restaurant/RequestTableCheckBillHandlerTests.cs` | Pedir la cuenta, con dobles |
| `T/Modules.Pos.IntegrationTests/RestaurantChargeScene.cs` | `RestaurantScene` con empresa, cajero, caja abierta y platos entregados |
| `T/Modules.Pos.IntegrationTests/RestaurantChargePersistenceTests.cs` | Ida y vuelta de lo nuevo |
| `T/Modules.Pos.IntegrationTests/RestaurantChargeApiTests.cs` | Rutas y efectos |
| `T/Modules.Pos.IntegrationTests/RestaurantChargeRaceTests.cs` | Carreras |

**Modificar**

| Archivo | Cambio |
| --- | --- |
| `P/Modules.Pos.Domain/PosSale.cs`, `PosPayment.cs`, `CashSession.cs` | Propina, reparto, cuenta de origen y acumulados |
| `P/Modules.Pos.Domain/Restaurant/TableCheck.cs`, `RestaurantEnums.cs` | Lo de «Cuenta de mesa»; `Charged` |
| `P/Modules.Pos.Domain/Restaurant/RestaurantSettings.cs`, `RestaurantLimits.cs` | Porcentaje; 10 por defecto y 10 como máximo |
| `P/Modules.Pos.Application/CreatePosSale.cs`, `PosSaleFingerprint.cs` | Usar `PosSaleCheckout` y `PosPaymentRules`; `ComputeCharge` |
| `P/Modules.Pos.Application/PosDtos.cs`, `PosSaleResponses.cs`, `PosSessionMapping.cs` | Campos nuevos, con su motivo |
| `P/Modules.Pos.Application/Restaurant/RestaurantDtos.cs`, `FloorMapping.cs`, `TableCheckDetails.cs` | Campos nuevos y la sugerencia |
| `P/Modules.Pos.Application/Restaurant/SendKitchenRound.cs`, `CancelCheckItem.cs`, `MarkCheckItemServed.cs`, `GetTableCheck.cs` | Usar `TableCheckDetails` inyectada |
| `P/Modules.Pos.Application/Restaurant/GetRestaurantSettings.cs`, `UpdateRestaurantSettings.cs` | Porcentaje |
| `P/Modules.Pos.Application/Restaurant/RestaurantPermissions.cs` | Comentario de `TableServe`: también pide la cuenta |
| `P/Modules.Pos.Infrastructure/Persistence/PosDbContext.cs` | Mapeo |
| `P/Modules.Pos.Api/RestaurantEndpoints.cs` | Dos rutas y el campo del `PUT` |
| `src/Bootstrapper/Registration/PosRegistration.cs` | Dos handlers, `PosSaleCheckout`, `TableCheckDetails` y las descripciones de `table.serve` («…, pedirla, …») y `layout.manage` («… y la propina sugerida») |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | Derivado: líneas de `ChargeTableCheckValidator` y `suggestedTipPercentage` |
| `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/AuthorizationCatalogApiTests.cs` | Las dos descripciones |
| `T/Modules.Pos.UnitTests/CreatePosSaleHandlerTests.cs`, `PosTestDoubles.cs` | Construir el handler con `PosSaleCheckout`; ninguna afirmación cambia |
| `T/Modules.Pos.UnitTests/PosSaleFingerprintTests.cs`, `SaleReadAndVoidHandlersTests.cs`, `RegisterHandlersTests.cs` | Huella del cobro; campos nuevos en cero |
| `T/Modules.Pos.UnitTests/Restaurant/RestaurantTestDoubles.cs` | Cajas, ventas y `TableCheckDetails` en `RestaurantWorld` |
| `T/Modules.Pos.UnitTests/Restaurant/KitchenHandlersTests.cs`, `KitchenRoundHandlersTests.cs`, `RestaurantRealtimeTests.cs`, `RestaurantSettingsTests.cs` | Constructores; avisos de cobrar y pedir; porcentaje |
| `T/Modules.Pos.IntegrationTests/RestaurantSeed.cs`, `PosTenantDataPurgerTests.cs` | Una venta atada a una cuenta, para probar el purgador con la FK |
| `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportPosApiTests.cs` | La propina no entra en el informe |
| `docs/glosario.md` | **Propina** (`Tip`) |
| `README.md` | Rutas (15 → 17 operaciones), propina en la caja, y este spec |
| `.claude/rules/quotations-pos-catalog.md` | Orden de candados con el cobro, reparto de la propina, `PosSaleCheckout`, capacidad en `charge` |

No se tocan `IPosSaleEventPublisher.cs`, `VoidPosSale.cs`, `PosTenantDataPurger.cs`, `PosUserReferenceProbe.cs`,
`CatalogVariantUsageChecker.cs`, los lectores de reportes, las plantillas de roles ni `docs/estado.md`.

## Pasos

Un commit por paso. **Tres bloques, un implementador cada uno:** A (1 a 5) dominio y datos; B (6 a 9) aplicación; C (10 a 12) HTTP,
carreras y documentación. La prueba va primero; si el RED es de compilación, basta la salida del build.

### Bloque A

**1. Propina en la venta** (CA-3, CA-5). `PosSaleTipTests`:

- `PaymentsCoverTheSaleFirstAndTheRestIsTip`: `Theory` con las seis filas de «Reparto entre medios», y el caso de efectivo primero en el
  cuerpo; valores literales de venta, propina y cambio.
- `TheTipStaysOutOfTheSaleTotals`: total 43.000 e impuestos iguales con y sin propina.
- `PaymentsMustCoverTheTotalPlusTheTip`: tarjeta 43.000 con propina 4.300, `payment_insufficient`; tarjeta 47.301,
  `payment_exceeds_total`.
- `AnInvalidTipIsRejected`: `Theory` −1, 0,001 y 100.000.001; `restaurant.tip.invalid` con `tipAmount` en `FieldErrors`.
- `TheFinalConsumerLimitIgnoresTheTip`: empresa ES, venta de 400 EUR con propina 40.

`PosSaleTests` queda en verde sin tocarla.

**2. Propina en la caja** (CA-3, CA-4). En `PosSaleTipTests`, base 100.000:

- `TheTipIsExpectedCashButNotSales`: efectivo con propina; ventas y `CashTotal` 43.000, `CashTipTotal` 4.300, esperado 147.300. Con
  tarjeta, el esperado sigue en 100.000.
- `VoidingWhileOpenTakesTheTipBack`: todo vuelve a cero y el esperado a 100.000.
- `VoidingAfterCloseReportsTheTipApart`: `ExpectedCash` sigue en 147.300; `VoidedAfterCloseTotal` 43.000 y
  `VoidedAfterCloseCashTipTotal` 4.300.

**3. Cuenta de mesa** (CA-1, CA-6). `TableCheckChargeTests`:

- `PendingItemsBlockTheCharge`: `Theory` `Sent`, `Ready` y una bebida que salta cocina sin entregar; un cancelado no bloquea.
- `TheChecksRunInOrder`: cerrada, pendiente, moneda y total, con cada combinación de dos.
- `ChargingClosesTheCheck`: `Charged`, quién y cuándo; después, enviar, cancelar, mover, liberar y pedir la cuenta dan `closed`.
- `RequestingTheBillIsAMark`: `true` y luego `false`; otra comanda la quita; cancelar y mover la conservan.
- `TheSuggestedTipIsOnTheNetTotal`: base 40.259,26 y sugerida 4.025; sin IVA, 4.300; en USD, dos decimales hacia abajo; 0 % da 0.

**4. Porcentaje.** `RestaurantSettingsTests`, entidad: `TheSuggestedTipStartsAtTen` y `ChangingTheSuggestedTipKeepsTheExclusions`.

**5. Persistencia** (CA-4, CA-5). `RestaurantChargePersistenceTests`:

- `AChargeComesBackAsSaved`: venta con cuenta y propina, pagos, caja y marca de cuenta pedida.
- `ASuggestedTipOfZeroIsSavedOnTheFirstInsert`: guarda 0 y lee 0. En rojo sin el sentinel: esa es su evidencia.
- `RowsOfAnOldPodHaveNoTip`: `INSERT` por SQL sin las columnas nuevas; propinas en 0 y cuenta nula.
- `PosTenantDataPurgerTests`, con la venta atada a la cuenta en `RestaurantSeed`.

`dotnet ef migrations add AddRestaurantCharge --project src/Modules/Pos/Modules.Pos.Infrastructure --context PosDbContext -o Persistence/Migrations`,
y se lee entera: si el `Up` trae un `Drop` o un `Alter`, el mapeo está mal.

### Bloque B

**6. Extraer `PosSaleCheckout`** (CA-5). Refactor: `CreatePosSaleHandlerTests`, `PosSaleFingerprintTests` y `PosSaleEventsTests` en verde
antes y después; sólo cambia cómo se construye el handler. Luego, con su prueba primero, los campos de respuesta: `tipAmount` 0 y
`tipTotals` con los tres medios en cero para el mostrador (`SaleReadAndVoidHandlersTests`, `RegisterHandlersTests`).

**7. Cobrar** (CA-1, CA-2, CA-3, CA-6, CA-7). `ChargeTableCheckHandlerTests`:

- `ChargingCreatesTheSaleAndClosesTheCheck`: tiquete con total 43.000, propina 4.300 y `payments[0].amount` 47.300; un guardado y un
  commit; auditorías `pos.sale.created` y `restaurant.check.charged`; un evento con una línea por plato activo.
- `TheFixedPriceIsCharged`: el catálogo está vacío y la regla del tenant cambió; el precio es el del plato.
- `ACompanyWithoutVatChargesNoTax`, `RepeatedVariantsAreSeparateLines` y `CancelledItemsAreNotCharged`.
- `ARepeatAnswersTheSameSale`: también con la caja cerrada; una venta, un evento, un aviso.
- `TheSameIdWithOtherContentConflicts`: `Theory` propina, pagos, cuenta, cliente y total esperado, más un `id` de mostrador.
- `ARejectedChargeChangesNothing`: `Theory` sin caja, caja ajena, pendientes, otra moneda, total cambiado, propina inválida y pago
  insuficiente; sin venta, número, evento ni aviso, y la cuenta abierta.
- `LosingTheSaveIsAConflictOrARepeat`: `OnSave` lanza 412; si el ganador es el mismo cobro, 200.
- `WithRestaurantOffItIsForbidden` (`tenancy.module_not_enabled`) y `WithoutSaleCreateItIsForbidden`, sin lecturas.
- `AZeroTotalNeedsTheDiscountPermission`.

En `PosSaleFingerprintTests`: `AChargeNeverLooksLikeACounterSale` y `ATipWithThreeDecimalsIsAnotherContent`.

**8. Pedir la cuenta y avisar.** `RequestTableCheckBillHandlerTests`: `RequestingIsAuditedOnce` (`restaurant.check.bill_requested`,
`table_check`), `RepeatingChangesNothing`, `AClosedCheckIsRejected`, `ACashierWithoutServeIsForbidden`. En `RestaurantRealtimeTests`, filas
`charge` y `requestBill` (sólo `floor`, después del commit) y sus repeticiones en `WhatChangesNothingTellsNobody`.

**9. Sugerencia y configuración.** En `KitchenRoundHandlersTests`: `TheCheckCarriesTheSuggestedTip`, `Theory` sin caja (4.025), con caja
sin IVA (4.300), con 5 % (2.012) y sin comandas (0). En `RestaurantSettingsTests`:

- `APutWithoutTheTipKeepsIt`: guardado 5, el `PUT` manda sólo categorías, sigue 5.
- `OnlyTheChangedFieldsAreAudited`, `WithoutARowTheTipIsTen` y `AnInvalidPercentageIsRejected` (−1, 10,01 y 5,555).

### Bloque C

**10. HTTP** (CA-1 a CA-5, CA-7). `RestaurantChargeApiTests`:

- `ChargingFreesTheTable` (E6): 201 con `Location`; repetir da 200; `GET /floor` da la mesa libre; `GET /pos/register` da `expectedCash`
  147.300, `salesTotal` 43.000 y `tipTotals` en efectivo 4.300; la mesa se puede volver a abrir.
- `WithoutARegisterTheCheckStaysOpen` (E7).
- `TheInventoryEventIsPublishedOnce`: una fila `pos.sale.created.v1` por la venta, sin propina en el cuerpo.
- `VoidingDoesNotReopenTheTable`: caja abierta y cerrada; esperado, `voidedAfterCloseTipTotals` y la cuenta `Charged`.
- `ADeactivatedProductIsStillCharged` y `ACounterSaleCarriesNoTip`.
- `AWaiterRequestsTheBillButCannotCharge`: `billRequested` en la cuenta y en el salón; `charge` da 403.
- `AnotherTenantIsForbidden` (ruta ajena, 403; cuenta ajena en la propia, 404) y `WithRestaurantOffTheRoutesAreForbidden`.

En `OrdersReportPosApiTests`: `ATipDoesNotEnterTheReport`, con `tip_amount` puesto por SQL; filas y resumen iguales a antes.

Cambio: endpoints, registros, descripciones y el snapshot. Para éste corre `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey` y
copia `ValidationErrorKeys.actual.txt`; las líneas de `CreatePosSaleValidator` no pueden cambiar.

**11. Carreras** (CA-1, CA-2, CA-6, CA-7). `RestaurantChargeRaceTests`, siempre con un candado retenido por la prueba y `WaitUntilAsync`:

- `TheSameChargeTwiceAtOnceChargesOnce`: retiene el candado consultivo del `id`; dos en espera; 201 y 200, una venta, un evento.
- `TwoCashiersChargingAtOnceChargeOnce`: retiene la cuenta; el primero en la fila 201, el segundo `closed`.
- `ChargingAndChangingTheCheckAreServedInOrder`: `Theory` enviar o cancelar, primero o después, con los resultados de la tabla.
- `ARegisterThatMovesMeanwhileRejectsTheCharge`: `Theory` vender en mostrador o cerrar la caja. Con el cobro esperando la cuenta, la otra
  petición termina bien; al soltar, 412, cuenta `Open`, sin venta, cierre ni evento, y sin hueco en la numeración. Tras vender, reintentar
  con el mismo `id` da 201.
- `ChargingAndSellingDoNotBlockEachOther`: dos cajeros, uno cobra una cuenta y otro vende en mostrador; se retiene la fila de
  `sale_number_counters`, los dos hacen fila (`WaitingOnAsync(database, "sale_number_counters")`) y al soltar los dos dan 201.

Nacen en verde. Su RED: rompe a propósito `forUpdate: true` en el cobro, copia el fallo y deshazlo con Edit.

**12. Documentación.** `README.md`, `docs/glosario.md` y la regla. Al final, build de `src/Api`, las clases tocadas una vez y
`.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos.

Comandos: `dotnet test tests/Modules/Pos/Modules.Pos.UnitTests --filter "FullyQualifiedName~<Prueba>"` y, para integración,
`dotnet test tests/Modules/Pos/Modules.Pos.IntegrationTests --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri`.

## Atajos prohibidos

- Copiar el cuerpo de `CreatePosSaleHandler` en el cobro, o llamar al handler de mostrador con precios esperados inventados.
- Dos transacciones, o cerrar la cuenta después del commit.
- Guardar la propina como línea, sumarla a `Total` o a `CashTotal`, o repartirla en la respuesta y no en el dominio.
- Validar los platos contra el catálogo al cobrar, o pasar la regla de redondeo vigente.
- Leer la cuenta antes de su candado, tomar el salón después de la cuenta o bloquear la caja.
- Mirar el estado de la cuenta antes que la repetición: un reintento recibiría `closed` por su propio cobro.
- Dejar la capacidad `restaurant` sólo a la política.
- Omitir el sentinel del porcentaje, o tratar su ausencia en el `PUT` como 10.
- Cambiar los literales de `PosSaleFingerprintTests` o las afirmaciones de `CreatePosSaleHandlerTests` para que pasen.
- Un índice único sobre `table_check_id`.
- Probar las carreras con `Task.WhenAll` a secas, `Task.Delay` fijo o aceptando cualquier resultado.

## Lo que queda al criterio del implementador

- Nombres de miembros privados, comentarios y textos de los mensajes (los de campo, en español con tuteo).
- Cómo reparte `PosSaleCheckout` sus pasos en métodos privados y la forma de `PosPaymentRules`, si las claves de error no cambian.
- El orden de los parámetros de los constructores y cómo arma cada `Theory` sus datos.
- La forma de `RestaurantChargeScene`, si reutiliza `RestaurantScene` y `PosApiHarness`.
