# 907 - Restaurante 2: comandas y platos de la cuenta de mesa

- **Tarjeta:** https://trello.com/c/BSttIP2Z (`[backend]`, rebanada 2 de 8) · **Clase:** compleja
- **Rama:** `feature/restaurant-rounds-907` · **Habilita:** https://trello.com/c/W4wOURsP
- **Parte de:** `docs/superpowers/specs/2026-12-30-restaurant-floor-design.md` (905, ya en `develop`)

## Qué y por qué

> El mesero agrega platos a la cuenta y los envía juntos en una comanda; un encargado puede cancelar uno ya enviado.

Necesidad: https://trello.com/c/JIcuaSjm
Evidencia: ninguna

**Contrato aprobado por el owner (2026-12-28),** literal de la tarjeta, bajo `/api/v1/tenants/{tenantId}`, errores de negocio en 422:

> - `GET /restaurant/products` y `GET /restaurant/categories`, permiso `restaurant.table.serve`. Llevan la misma forma que
>   `/pos/products` y `/pos/categories`, que exigen `pos.sale.create` y el mesero no lo tiene.
> - `GET /restaurant/checks/{id}`, permiso `restaurant.table.read`: comandas, platos (`note` puede ser nula: sin nota), estados y
>   totales.
> - `POST /restaurant/checks/{id}/rounds` (`id`, platos con `variantId`, `quantity`, `note`), permiso `restaurant.table.serve`.
> - `POST /restaurant/items/{id}/cancel` (`reason`), permiso `restaurant.item.cancel`.
> - Errores: `restaurant.check.closed`, `restaurant.item.product_unavailable`, `restaurant.item.already_cancelled`,
>   `restaurant.item.reason_required`.
> - Lo que no cambia: `/pos/products`, `/pos/categories` y sus permisos.
>
> **Decisiones aprobadas:** el precio queda fijo al enviar el plato. El inventario se descuenta al cobrar, no al enviar. Sin
> modificadores con precio, combos ni descuentos.

**Criterios de aceptación:**

| CA | Criterio | Pasos |
| --- | --- | --- |
| CA-1 | Reenviar una comanda con el mismo `id` no la duplica | 2, 3, 5, 8 |
| CA-2 | Un cambio de precio en el catálogo no altera lo ya enviado | 2, 5, 8 |
| CA-3 | Cancelar un plato exige motivo, lo saca del total y lo conserva visible como cancelado | 2, 6, 8 |
| CA-4 | Sin `restaurant.item.cancel`, cancelar responde 403 | 1, 6, 8 |
| CA-5 | Un producto inactivo o sin precio responde `restaurant.item.product_unavailable` | 5, 8 |
| CA-6 | Una cuenta con platos ya no se puede liberar (`restaurant.check.has_items`) | 2, 8 |

Escenarios: ninguno. Fuera de esta rebanada: marcar listo o entregado y tiempo real (3), cobro y propina (4), división (5).

## Diseño

**Términos de la tarjeta** (mandan sobre el glosario):

- **Comanda** (`KitchenRound`): platos de una **Cuenta de mesa** enviados juntos. _Evitar:_ orden, ronda.
- **Cuenta de mesa** (`TableCheck`): consumo abierto de una **Mesa** hasta que se cobra. _Evitar:_ pedido, factura.
- **Plato** (`CheckItem`): producto pedido en una **Cuenta de mesa**, también una bebida.

Todo vive en el módulo Pos, en las carpetas `Restaurant` que ya existen.

### Dominio (`Modules.Pos.Domain/Restaurant`)

`TableCheck` sigue siendo la raíz: comandas y platos son entidades hijas y sólo cambian a través de ella.

```csharp
// RestaurantIds.cs
public readonly record struct KitchenRoundId(Guid Value);                 // lo pone el cliente
public readonly record struct CheckItemId(Guid Value) { public static CheckItemId New(); } // Guid.CreateVersion7

// RestaurantEnums.cs. La rebanada 3 suma Ready y Served; se guarda como texto y no lleva CHECK, así que no pide migración.
public enum CheckItemStatus { Sent, Cancelled }

// CheckItemInputs.cs
public sealed record CheckItemInput(Guid VariantId, Guid ProductId, string ProductCode, string ProductName,
    decimal Quantity, decimal UnitPrice, int TaxPercentage, string? Note);          // ya resuelto contra el catálogo
public sealed record RequestedCheckItem(Guid VariantId, decimal Quantity, string? Note); // lo que pidió el cliente

// TableCheck.cs (se agrega)
public string? Currency { get; }          // nula hasta la primera comanda; después no cambia
public decimal Total { get; }             // suma de los platos sin cancelar
public IReadOnlyList<KitchenRound> Rounds // copia ordenada por Position, como Floor.Tables; campo _rounds
public KitchenRound? FindRound(KitchenRoundId id);
public KitchenRound SendRound(KitchenRoundId id, IReadOnlyList<CheckItemInput> items, string currency,
    PriceRounding rounding, MemberId waiter, string waiterName, DateTimeOffset now);
public CheckItem CancelItem(CheckItemId id, string? reason, MemberId member, DateTimeOffset now);

// KitchenRound.cs: TenantId, Id, CheckId, Position (1..n), WaiterId, WaiterName, SentAt, Items (ordenados por Position)
public bool IsReplayOf(IReadOnlyList<RequestedCheckItem> requested);

// CheckItem.cs: TenantId, Id, RoundId, Position, VariantId, ProductId, ProductCode, ProductName, Quantity, UnitPrice,
// TaxPercentage, Note, Status, CancelReason, CancelledAt, CancelledBy
public decimal LineTotal => VatIncludedLine.Round(Quantity * UnitPrice);  // derivado, no se guarda
public static string? NormalizeNote(string? note);                        // recorta; vacía es nula

// CheckItemException.cs: DomainException + IHasFieldErrors, con constructor privado y dos fábricas
public static CheckItemException ProductUnavailable(IReadOnlyCollection<int> itemIndexes); // errors["items[i].variantId"]
public static CheckItemException ReasonRequired();                                         // errors["reason"]
```

Reglas:

- **`SendRound`**: si la cuenta no está `Open`, `restaurant.check.closed`. Fija `Currency` si es nula. `UnitPrice` se guarda como
  `VatIncludedLine.ChargedListPrice(input.UnitPrice, rounding)`, y el nombre con
  `SnapshotText.Fit(nombre, PosSaleLine.ProductNameMaxLength)`. Termina en `RecalculateTotals()`.
- **`CancelItem`**, en este orden: cuenta cerrada → `restaurant.check.closed`; plato cancelado →
  `restaurant.item.already_cancelled`; motivo vacío o en blanco → `restaurant.item.reason_required`. Guarda el motivo recortado, quién
  y cuándo, y termina en `RecalculateTotals()`. Un `id` que no es de la cuenta es un error de programación
  (`InvalidOperationException`): el handler ya lo buscó.
- **`RecalculateTotals()`** (privado): `ItemsCount` y `Total` salen de los platos con `Status != Cancelled`. Llama a
  `PosSale.EnsureAmountsFit(precios, Total, 0, 0, Total)`: lo que no cabe en `numeric(14,2)` responde el 422 que ya existe
  (`pos.sale.total_too_large`) y no un 500.
- **`Release` no cambia:** ya rechaza con `ItemsCount > 0`. `MoveTo` y `Open` tampoco se tocan.
- **`IsReplayOf`** compara en orden variante, cantidad y nota normalizada, y también el número de platos. Ni el precio ni el estado
  cuentan: una comanda con un plato cancelado sigue siendo la misma.

### Persistencia (esquema `pos`)

Migración `AddKitchenRounds`, sólo aditiva: dos tablas nuevas y dos columnas nuevas. Su `Up` no borra, no acorta ni pisa datos.

| Tabla | Clave | Columnas |
| --- | --- | --- |
| `table_checks` (suma) | | `currency varchar(3)` nula; `items_total numeric(14,2)` no nula, `DEFAULT 0` (`TableCheck.Total`) |
| `kitchen_rounds` | `PK_kitchen_rounds (tenant_id, id)` | `check_id`, `position`, `waiter_id`, `waiter_name varchar(320)`, `sent_at` |
| `check_items` | `PK_check_items (tenant_id, id)` | `round_id`, `position`, `variant_id`, `product_id`, `product_code varchar(60)`, `product_name varchar(200)`, `quantity numeric(10,2)`, `unit_price numeric(14,2)`, `tax_percentage integer`, `note varchar(200)` nula, `status varchar(16)`, `cancel_reason varchar(500)`, `cancelled_at` y `cancelled_by` nulos |

- FK `kitchen_rounds (tenant_id, check_id)` → `table_checks (tenant_id, id)` y `check_items (tenant_id, round_id)` →
  `kitchen_rounds (tenant_id, id)`, las dos en cascada, como las piezas del salón. EF crea sus índices.
- `IX_check_items_variant` sobre `(tenant_id, variant_id)`: lo usa la consulta de uso de variante de Catalog.
- Sin FK a `catalog` ni a `tenancy`: son fotos, como `sale_lines`. `ValueGeneratedNever` en las claves.
- `position` no lleva índice único: la fija el agregado bajo el candado de la cuenta.
- `items_total` usa `HasDefaultValue(0m)`: un pod viejo puede seguir abriendo cuentas durante el rollout.

Al crear tablas y miembros nuevos hay que extender también:

- **`PosTenantDataPurger`**: `check_items` y `kitchen_rounds` en `Tables` y en `PurgeAsync`, antes de `table_checks`.
- **`PosUserReferenceProbe`**: `kitchen_rounds.waiter_id` y `check_items.cancelled_by`.
- **`PosUnitOfWork`**: el 23505 de `PK_kitchen_rounds` se traduce por nombre a `restaurant.check.id_conflict`.
- **`CatalogVariantUsageChecker`** (Bootstrapper): `SalesLinesUsageSql` suma `check_items` por `tenant_id` y `variant_id`, sin filtrar
  estado. Sin esto, un `PUT` de producto borraría una variante que una cuenta abierta todavía debe cobrar.

**Repositorios:**

```csharp
// ITableCheckRepository
Task<TableCheck?> FindWithRoundsAsync(Guid tenantId, TableCheckId id, bool forUpdate, CancellationToken ct);
Task<TableCheckId?> FindIdByItemAsync(Guid tenantId, CheckItemId itemId, CancellationToken ct); // proyección, sin tracking
// IFloorRepository
Task<string?> FindTableNameAsync(Guid tenantId, Guid tableId, CancellationToken ct);
```

`FindWithRoundsAsync` con `forUpdate: true` toma primero el `FOR UPDATE` de la cuenta (el `FindAsync` que ya existe) y **después**
carga comandas y platos en otra consulta, como `FloorRepository`: así ve lo que dejó quien soltó el candado. Con `false` usa **una
sola** consulta con `Include(Rounds).ThenInclude(Items)`, para que el total y los platos sean de la misma foto. `FindAsync` y
`ListOpenAsync` siguen sin cargar platos.

### Aplicación (`Modules.Pos.Application/Restaurant`)

Cada handler empieza con `PosAuthorization.EnsureAuthorized` y no lee nada antes.

**`SendKitchenRoundCommand(TenantId, CheckId, Id, Items)`** → `KitchenRoundSending(TableCheckDetailDto Check, bool Created)`:

1. Permiso `TableServe`, validador, membresía (`PosCashierResolver`) y nombre (`FindWaiterNameAsync`), como `OpenTableCheck`.
2. Transacción y `FindWithRoundsAsync(forUpdate: true)`; sin cuenta, `TableCheckErrors.NotFound`.
3. **Repetición,** antes que la cuenta cerrada y que el catálogo: si `FindRound(id)` existe y `IsReplayOf`, responde la cuenta como
   está hoy, con `Created = false`, sin guardar ni auditar. Si existe con otro contenido, `TableCheckErrors.RoundIdConflict()`.
4. Cuenta cerrada: `restaurant.check.closed`, antes de ir al catálogo. La comprobación es un método público de `TableCheck`
   (`EnsureOpen()`) que `SendRound` y `CancelItem` también usan.
5. Tope: `ItemsCount + Items.Count > PosLimits.MaxLines` lanza `ValidationException` con el campo `Items`.
6. Moneda `check.Currency ?? ITenantDefaultCurrency`; variantes con `IPosProductLookup.FindManyAsync`. Las que no aparecen o tienen
   `PosProductMapping.UnsellableReason` se juntan en un solo `CheckItemException.ProductUnavailable(índices)`.
7. Redondeo con `ITenantPriceRounding`, `check.SendRound(...)`, auditoría, `SaveChangesAsync` y commit.

**`CancelCheckItemCommand(TenantId, ItemId, Reason)`** → `TableCheckDetailDto`: permiso `ItemCancel`, validador, membresía,
transacción, `FindIdByItemAsync` (nulo → 404), `FindWithRoundsAsync(forUpdate: true)`, `CancelItem`, auditoría, guardar y commit. El
plato se lee por primera vez **después** del candado: dos cancelaciones a la vez dan una 200 y una `already_cancelled`.

**`GetTableCheckQuery(TenantId, CheckId)`** → `TableCheckDetailDto`, permiso `TableRead`, sin transacción. Sirve también para una
cuenta liberada.

**`SearchRestaurantProductsQuery`** (`TenantId, Search, Page, PageSize, CategoryId`) y **`ListRestaurantCategoriesQuery`**, permiso
`TableServe`. El primero arma un `SearchPosProductsQuery` y lo valida con el `IValidator<SearchPosProductsQuery>` que ya existe: los
topes no se repiten. El armado de las dos respuestas sale de los handlers de Pos a métodos compartidos
(`PosProductMapping.ToPage` y `PosCategoryMapping.ToResponse`), sin cambiar lo que `/pos` responde ni sus permisos.

**Validadores.** `SendKitchenRoundValidator`: `Id` no vacío; `Items` de 1 a `PosLimits.MaxLines`; por plato, no nulo, `VariantId` no
vacío, `Quantity` mayor que 0, hasta `PosLimits.MaxQuantity` y con `HasValidScale`; `Note` recortada hasta
`RestaurantLimits.ItemNoteMaxLength` (200) y sin `\0`. `CancelCheckItemValidator`: motivo recortado hasta
`PosLimits.VoidReasonMaxLength` y sin `\0`. El motivo vacío **no** se valida ahí: taparía `restaurant.item.reason_required`.

**Respuesta.** `TableCheckDetails.BuildAsync(check, floors, tenantClock, ct)` arma la cuenta para los tres casos de uso (precedente:
`PosSaleResponses.BuildAsync`).

**Auditoría,** por `IPosAuditPublisher` en la misma transacción:

| Acción | Recurso | `changedFields` |
| --- | --- | --- |
| `restaurant.round.sent` | `kitchen_round`, id de la comanda | `check:{checkId}`, `items:{cantidad de platos}` |
| `restaurant.item.cancelled` | `check_item`, id del plato | `check:{checkId}`, `item:{productCode}:{quantity:0.##}` (cultura invariante) |

El motivo no viaja en la auditoría: es texto libre y ya queda en el plato.

### Concurrencia

| Carrera | Qué la cierra |
| --- | --- |
| La misma comanda dos veces a la vez | `FOR UPDATE` de la cuenta: la segunda espera, relee y es repetición |
| El mismo `id` en dos cuentas del tenant | `PK_kitchen_rounds` → `restaurant.check.id_conflict` |
| Enviar contra liberar | Las dos bloquean la cuenta: gana el envío y liberar da `has_items`, o gana liberar y enviar da `closed` |
| Enviar contra mover | El mismo candado. Enviar no toma el del salón, así que no invierte el orden salón → cuenta |
| Dos cancelaciones, o cancelar contra enviar | El mismo candado: el total se recalcula con lo último guardado |

No hace falta el `catch` con `ResetAsync` de `OpenTableCheck`: allá no hay fila que bloquear antes de abrir; aquí la cuenta ya existe.

### API (`RestaurantEndpoints.cs`)

| Ruta | Política | Respuesta |
| --- | --- | --- |
| `GET /products` (`search`, `page` = 1, `pageSize` = 40, `categoryId`) | `TableServe` | 200 `PosPage<PosCatalogProductResponse>` |
| `GET /categories` | `TableServe` | 200 `PosCategoriesResponse` |
| `GET /checks/{checkId:guid}` | `TableRead` | 200 `TableCheckDetailDto`, 404 |
| `POST /checks/{checkId:guid}/rounds` | `TableServe` | 201 con `Location` de la cuenta, 200 al repetir; `TableCheckDetailDto` |
| `POST /items/{itemId:guid}/cancel` | `ItemCancel` | 200 `TableCheckDetailDto`, 404 |

Entradas: `{ "id", "items": [{ "variantId", "quantity", "note" }] }` y `{ "reason" }`. La respuesta:

```json
{
  "id": "0198…c1", "tableId": "0198…b1", "tableName": "Mesa 4", "guestCount": 3, "status": "Open",
  "openedAt": "2026-12-30T18:05:00+00:00", "openedAtLocal": "2026-12-30T13:05:00-05:00",
  "waiterName": "Laura Gómez", "hasItems": true,
  "currency": "COP", "total": 6000,
  "rounds": [
    {
      "id": "0198…e1", "waiterName": "Laura Gómez",
      "sentAt": "2026-12-30T18:10:00+00:00", "sentAtLocal": "2026-12-30T13:10:00-05:00",
      "items": [
        { "id": "0198…f1", "variantId": "…", "productName": "Hamburguesa", "quantity": 2, "unitPrice": 18500,
          "lineTotal": 37000, "note": "sin cebolla", "status": "Cancelled", "cancelReason": "cliente cambió",
          "cancelledAt": "2026-12-30T18:12:00+00:00", "cancelledAtLocal": "2026-12-30T13:12:00-05:00" },
        { "id": "0198…f2", "variantId": "…", "productName": "Limonada", "quantity": 1, "unitPrice": 6000,
          "lineTotal": 6000, "note": null, "status": "Sent", "cancelReason": null, "cancelledAt": null,
          "cancelledAtLocal": null }
      ]
    }
  ]
}
```

`rounds` va en el orden de envío y los platos en el orden del cuerpo. Un plato cancelado conserva su `lineTotal` para pintarlo tachado,
pero no suma en `total`. `currency` es nula mientras no se haya enviado nada. El comentario del DTO explica por qué el total viene
calculado.

| Código | Estado | Cuándo |
| --- | --- | --- |
| `restaurant.check.closed` | 422 | Enviar o cancelar en una cuenta que no está abierta |
| `restaurant.item.product_unavailable` | 422 | Variante inactiva, sin precio en la moneda de la cuenta o inexistente; `errors["items[i].variantId"]` por cada una |
| `restaurant.item.already_cancelled` | 422 | Cancelar dos veces el mismo plato |
| `restaurant.item.reason_required` | 422 | Motivo ausente o en blanco; `errors.reason` |
| `restaurant.check.id_conflict` (existe) | 422 | El `id` de la comanda ya es de otra comanda |
| `restaurant.check.not_found` (existe) | 404 | La cuenta o el plato no existen en el tenant de la ruta |
| `authorization.denied` | 403 | Ruta de otro tenant, sin permiso o sin membresía activa |

Una ruta de otro tenant es siempre 403, nunca 404. Un `id` ajeno en la ruta propia responde el mismo 404 que uno inexistente, como en
la 905.

### Permiso y roles

Falta `restaurant.item.cancel`; los demás existen. Lleva sus dos mitades en `PosRegistration`: `PermissionDefinition` («Cancelar
platos», «Permite cancelar, con un motivo, un plato ya enviado.», categoría `Pos`, riesgo `high`, `RequiredModules:
[ModuleKeys.Restaurant]`, `Shape = ("restaurant.item", "Platos del restaurante", "cancel")`) y `AddPolicy`.
`PermissionVocabulary.ActionLabels` suma `["cancel"] = "Cancelar"`.

Lo recibe `admin`, que se define en código y por eso llega a todos los tenants. **Mesero, Cocina y Cajero no lo reciben** y sus
plantillas no cambian: la tarjeta lo reserva a un encargado, y el tenant se lo da a quien quiera desde la pantalla de roles. La
descripción de `restaurant.table.serve` pasa a «Permite abrir, mover y liberar la cuenta de una mesa, y enviar sus comandas.».

### Nombre de la mesa (D-22 de la 905)

Se resuelve **leyendo**: con la cuenta abierta, `tableName` de `TableCheckDetailDto` sale del salón (`FindTableNameAsync`) y sólo cae a
`table_checks.table_name` si la mesa no está. Una mesa con cuenta abierta no se puede quitar, así que ese respaldo no se usa en la
práctica. Una cuenta cerrada muestra la foto. No se toca `PUT /layout`, que está cambiando la rama 927. La rebanada 3 usa la misma
lectura para la pantalla y la impresión de cocina.

### Lo que queda listo para las rebanadas 3, 4 y 5

- **3 (listo, entregado):** estados nuevos en un enum guardado como texto. `CancelItem` rechaza sólo lo ya cancelado.
- **4 (cobro):** el plato guarda variante, producto, código, nombre, cantidad, precio ya redondeado y la tasa del producto; la venta
  le aplica `EffectiveTaxPercentage` de la caja, que no cambia el total porque el precio trae el IVA. `Currency` permite
  `currency_mismatch`, `Total` permite `total_changed`, y el tope de 200 platos cabe en `PosLimits.MaxLines`. El cobro no debe volver a
  redondear `unit_price` con la regla vigente.
- **5 (división):** el plato conserva `quantity` y un `unit_price` por unidad: basta sumar una columna con la cantidad pagada.

### Decisiones

Decisión tomada: `ItemsCount` cuenta sólo platos sin cancelar, así que una cuenta con todo cancelado sí se libera; alternativa: contar también los cancelados; se deshace con: quitar el filtro en `RecalculateTotals`; fuente: CA-5 de la 905 («liberar sólo si no hubo consumo») y que, de lo contrario, esa mesa no se podría liberar ni cobrar.

Decisión tomada: cancelar anula el plato completo con toda su cantidad; alternativa: cancelar unidades sueltas; se deshace con: un `quantity` opcional en el cuerpo; fuente: el contrato sólo manda `reason`.

Decisión tomada: reusar `restaurant.check.id_conflict` cuando el `id` de comanda ya es de otra y `restaurant.check.not_found` (404) cuando el plato no existe; alternativa: códigos propios de comanda y de plato; se deshace con: cambiar el código en `TableCheckErrors` y `PosUnitOfWork`; fuente: la lista cerrada de errores de la tarjeta y los códigos que ya usa `TableCheckErrors`.

Decisión tomada: comparar el contenido de la comanda repetida contra sus platos guardados; alternativa: columna con huella SHA-256 como `PosSaleFingerprint`; se deshace con: sumar la columna; fuente: los datos comparados no cambian después de enviar, y tragarse un contenido distinto perdería platos en silencio.

Decisión tomada: enviar responde 201 la primera vez y 200 al repetir, y tanto enviar como cancelar devuelven la cuenta entera; alternativa: devolver sólo la comanda o el plato; se deshace con: cambiar el DTO de la respuesta; fuente: `POST /checks` de la 905 y «una colección que se edita vuelve entera» (`CLAUDE.md`).

Decisión tomada: la moneda es la del tenant y se fija en la cuenta con la primera comanda, sin mirar la caja abierta de quien envía; alternativa: `PosSellingCurrency`, que usa la caja del usuario; se deshace con: resolver la moneda en `SendKitchenRound`; fuente: el mesero no tiene caja y `restaurant.check.currency_mismatch` de la rebanada 4 compara la moneda al cobrar.

Decisión tomada: `total` con impuestos incluidos y sin desglose; alternativa: sumar subtotal e impuesto; se deshace con: agregar campos al DTO; fuente: `CashSession.EffectiveTaxPercentage`, porque si la empresa cobra IVA sólo se sabe con la caja, al cobrar.

Decisión tomada: `quantity` sigue las reglas de la caja (mayor que 0, hasta 99.999, 2 decimales); alternativa: sólo enteros; se deshace con: una regla más en el validador; fuente: `PosLimits` y que el catálogo vende también por peso.

Decisión tomada: `note` de hasta 200 caracteres; alternativa: 500, como `PosLimits.NoteMaxLength`; se deshace con: ampliar la columna, que no pierde datos; fuente: es una indicación para cocina, y acortar después sí perdería datos.

Decisión tomada: máximo 200 platos activos por cuenta, con `validation.failed` en `items`; alternativa: sin tope; se deshace con: quitar la comprobación del handler; fuente: `PosLimits.MaxLines`, porque una cuenta más larga no se podría cobrar en una venta.

Decisión tomada: `product_unavailable` marca todos los platos que fallan en `errors["items[i].variantId"]`; alternativa: sólo el primero; se deshace con: recortar la lista de índices; fuente: `IHasFieldErrors` y `RestaurantLayoutException.NameTaken`.

Decisión tomada: un precio 0 es un precio y el plato se envía; alternativa: rechazarlo; se deshace con: una condición más al resolver platos; fuente: `PosProductMapping.UnsellableReason`, que sólo rechaza el precio ausente.

Decisión tomada: `restaurant.item.cancel` sólo va en `admin`; alternativa: dárselo también al Cajero; se deshace con: sumarlo a la plantilla, sólo para tenants nuevos; fuente: la tarjeta dice «un encargado» y ninguna plantilla sembrada lo es.

Decisión tomada: el resumen de la cuenta en `GET /restaurant/floor` suma `currency` y `total`; alternativa: dejarlo sin total; se deshace con: quitar los dos campos; fuente: D-18 de la 905, que lo aplazó hasta tener consumo, y el Recorrido de la necesidad («comensales, tiempo y total»).

Decisión tomada: el nombre de la mesa se lee del salón mientras la cuenta está abierta (cierra D-22); alternativa: refrescar `table_name` en `PUT /layout`; se deshace con: usar `check.TableName` en `TableCheckDetails`; fuente: `ReplaceFloorLayout`, que cambia en paralelo en la 927, y que así también queda al día un cambio de nombre posterior al envío.

Decisión tomada: los platos cuentan como uso de la variante en `CatalogVariantUsageChecker`; alternativa: no contarlos hasta cobrar; se deshace con: quitar su `UNION`; fuente: `pos.sale_lines` ya cuenta, y `PUT` de producto borra la variante que ninguna línea usa.

**Descartado:**

- **Dar `pos.sale.create` al mesero (camino corto):** podría cobrar, y el contrato pide permisos propios.
- **Cambiar los handlers de `/pos/products` para aceptar cualquiera de los dos permisos:** cambia lo que la tarjeta dice que no cambia.
- **`KitchenRound` como agregado aparte:** total, conteo y estado de la cuenta cambian con cada plato en la misma transacción.
- **Candado consultivo por `id`, como `IPosSaleIdLock`:** la fila de la cuenta ya serializa.
- **Calcular el total sólo al leer:** el salón tendría que cargar los platos de todas las mesas.

## Código a imitar

| Pieza | Archivo |
| --- | --- |
| `KitchenRound` y `CheckItem` (hija con foto del producto) | `src/Modules/Pos/Modules.Pos.Domain/PosSaleLine.cs` |
| Colecciones ordenadas y su carga después del candado | `src/Modules/Pos/Modules.Pos.Domain/Restaurant/Floor.cs`, `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/Restaurant/FloorRepository.cs` |
| `CancelItem` (orden de reglas y motivo) | `PosSale.Void` en `src/Modules/Pos/Modules.Pos.Domain/PosSale.cs` |
| `CheckItemException` | `src/Modules/Pos/Modules.Pos.Domain/Restaurant/RestaurantLayoutException.cs` |
| `SendKitchenRound` | `src/Modules/Pos/Modules.Pos.Application/Restaurant/OpenTableCheck.cs`; el armado de líneas, `CreatePosSale.ResolveLinesAsync` |
| `CancelCheckItem` | `src/Modules/Pos/Modules.Pos.Application/Restaurant/ReleaseTableCheck.cs` |
| `GetTableCheck` | `src/Modules/Pos/Modules.Pos.Application/Restaurant/GetFloor.cs` |
| `TableCheckDetails` | `src/Modules/Pos/Modules.Pos.Application/PosSaleResponses.cs` |
| Productos y categorías del restaurante | `src/Modules/Pos/Modules.Pos.Application/SearchPosProducts.cs`, `ListPosCategories.cs` |
| Mapeo EF y migración | `ConfigureRestaurant` y `ConfigureSaleLine` en `PosDbContext.cs`; `20261230060346_AddRestaurantFloor.cs` |
| Pruebas | `TableCheckHandlersTests.cs`, `RestaurantPersistenceTests.cs`, `RestaurantChecksApiTests.cs`, `PosCategoryApiTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: el `Up` nunca borra datos, TDD con evidencia, no inventar, línea `Session:` en cada commit.
- `CLAUDE.md`, «Convenciones del backend»: backend para el frontend con el motivo en el DTO, 403 en doble capa, permiso con dos mitades,
  validador para texto libre, errores de base traducidos en Infrastructure por nombre de índice, auditoría en la misma transacción.
- `CLAUDE.md`, «Verificación»: el implementador filtra pruebas y no corre el gate; Kiri con
  `-e DOCKER_HOST=npipe://./pipe/kiri` en Windows.
- `.claude/rules/quotations-pos-catalog.md`: línea por `variantId`, `SnapshotText.Fit` compartido, `FromSql` con todas las columnas.
- `.claude/rules/sql-entre-modulos.md`: `CatalogVariantUsageChecker` cambia junto con sus pruebas y con esa regla.
- `.claude/rules/build-y-despliegue.md` y `.claude/rules/pruebas-y-entorno-local.md`: migración aditiva y harness de integración.

## Archivos

Rutas desde la raíz del worktree. `P` = `src/Modules/Pos`, `T` = `tests/Modules/Pos`.

**Crear**

| Archivo | Responsabilidad |
| --- | --- |
| `P/Modules.Pos.Domain/Restaurant/KitchenRound.cs` | La comanda y su reconocimiento de repetición |
| `P/Modules.Pos.Domain/Restaurant/CheckItem.cs` | El plato, su precio fijo y su cancelación |
| `P/Modules.Pos.Domain/Restaurant/CheckItemInputs.cs` | `CheckItemInput` y `RequestedCheckItem` |
| `P/Modules.Pos.Domain/Restaurant/CheckItemException.cs` | Los dos 422 que marcan un campo |
| `P/Modules.Pos.Application/Restaurant/SendKitchenRound.cs` | Comando, validador y handler de enviar |
| `P/Modules.Pos.Application/Restaurant/CancelCheckItem.cs` | Comando, validador y handler de cancelar |
| `P/Modules.Pos.Application/Restaurant/GetTableCheck.cs` | Consulta del detalle |
| `P/Modules.Pos.Application/Restaurant/TableCheckDetails.cs` | Arma `TableCheckDetailDto` con el nombre vigente de la mesa |
| `P/Modules.Pos.Application/Restaurant/SearchRestaurantProducts.cs` | Productos para el mesero |
| `P/Modules.Pos.Application/Restaurant/ListRestaurantCategories.cs` | Categorías para el mesero |
| `P/Modules.Pos.Application/PosCategoryMapping.cs` | Armado compartido de la respuesta de categorías |
| `P/Modules.Pos.Infrastructure/Persistence/Migrations/<fecha>_AddKitchenRounds.cs` | Dos tablas y dos columnas |
| `T/Modules.Pos.UnitTests/Restaurant/KitchenRoundTests.cs` | Dominio de comandas y platos |
| `T/Modules.Pos.UnitTests/Restaurant/KitchenRoundHandlersTests.cs` | Handlers de enviar, cancelar y leer |
| `T/Modules.Pos.UnitTests/Restaurant/RestaurantCatalogHandlersTests.cs` | Handlers de productos y categorías |
| `T/Modules.Pos.IntegrationTests/RestaurantRoundsPersistenceTests.cs` | Ida y vuelta, clave repetida y uso de la variante |
| `T/Modules.Pos.IntegrationTests/RestaurantRoundsApiTests.cs` | Rutas nuevas de punta a punta |

**Modificar**

| Archivo | Cambio |
| --- | --- |
| `P/Modules.Pos.Domain/Restaurant/TableCheck.cs` | Moneda, total, comandas, `EnsureOpen`, `SendRound`, `CancelItem`; comentarios que decían que nada mueve los platos. Sin tocar `MoveTo` |
| `P/Modules.Pos.Domain/Restaurant/RestaurantIds.cs`, `RestaurantEnums.cs`, `RestaurantLimits.cs` | Ids, `CheckItemStatus`, `ItemNoteMaxLength` |
| `P/Modules.Pos.Application/PosProductMapping.cs`, `SearchPosProducts.cs`, `ListPosCategories.cs` | Extraer el armado compartido, sin cambio de comportamiento |
| `P/Modules.Pos.Application/Restaurant/RestaurantPermissions.cs` | `ItemCancel` |
| `P/Modules.Pos.Application/Restaurant/RestaurantDtos.cs` | Entradas, `TableCheckDetailDto`, `KitchenRoundDto`, `CheckItemDto`, `KitchenRoundSending`; `TableCheckSummaryDto` suma `Currency` y `Total` |
| `P/Modules.Pos.Application/Restaurant/FloorMapping.cs` | Moneda y total en `ToSummary` |
| `P/Modules.Pos.Application/Restaurant/TableCheckErrors.cs` | `RoundIdConflict` e `ItemNotFound`, con códigos existentes |
| `P/Modules.Pos.Application/Restaurant/ITableCheckRepository.cs`, `IFloorRepository.cs` | Los tres métodos nuevos |
| `P/Modules.Pos.Infrastructure/Persistence/Restaurant/TableCheckRepository.cs`, `FloorRepository.cs` | Su implementación |
| `P/Modules.Pos.Infrastructure/Persistence/PosDbContext.cs` | Mapeo de tablas y columnas |
| `P/Modules.Pos.Infrastructure/Persistence/PosUnitOfWork.cs` | Traducir `PK_kitchen_rounds` |
| `P/Modules.Pos.Infrastructure/Persistence/PosTenantDataPurger.cs`, `PosUserReferenceProbe.cs` | Tablas y miembros nuevos |
| `P/Modules.Pos.Api/RestaurantEndpoints.cs` | Cinco rutas |
| `src/Bootstrapper/Registration/PosRegistration.cs` | Cinco handlers, permiso, política y descripción de `TableServe` |
| `src/Bootstrapper/Registration/AuthorizationRegistration.cs` | El permiso en `admin` |
| `src/Bootstrapper/CatalogVariantUsageChecker.cs` | `UNION` con `pos.check_items` |
| `src/Modules/Authorization/Modules.Authorization.Application/PermissionVocabulary.cs` | Etiqueta de `cancel` |
| `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` | Conteo 156 → 157, definición, política y plantillas |
| `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/AuthorizationCatalogApiTests.cs` | Permiso nuevo y descripción de `serve` |
| `tests/Bootstrapper/Bootstrapper.UnitTests/CatalogVariantUsageCheckerTests.cs` | Réplica de `pos.check_items` y su caso |
| `T/Modules.Pos.UnitTests/Restaurant/RestaurantTestDoubles.cs` | Métodos nuevos de los repositorios en memoria, productos, moneda y redondeo en `RestaurantWorld` |
| `T/Modules.Pos.IntegrationTests/RestaurantTenant.cs` | `ItemCancel` en `ManagerPermissions` |
| `T/Modules.Pos.IntegrationTests/RestaurantSeed.cs` | `SeedAsync` envía una comanda, para que las tablas nuevas tengan filas |
| `T/Modules.Pos.IntegrationTests/PosIsolationApiTests.cs` | Prueba de la retención de usuarios |
| `README.md` | Rutas del restaurante y su conteo (5 → 10), con enlace a este spec |
| `docs/glosario.md` | **Comanda** y **Plato** |
| `.claude/rules/sql-entre-modulos.md` | `pos.check_items` en la regla de `CatalogVariantUsageChecker` |

No se tocan `MoveTableCheck.cs`, `ReplaceFloorLayout.cs`, `TableCheck.MoveTo`, `RestaurantChecksApiTests.cs` (rama 927) ni
`docs/estado.md`.

## Pasos

Un commit por paso. Bloque A: 1 a 3. Bloque B: 4 a 7. Bloque C: 8 y 9. En cada paso la prueba va primero; si el RED es de compilación,
basta la salida del build.

**1. Permiso** (CA-4). Prueba primero, en `CompositionRootTests`: `EveryRestaurantPermissionRequiresExactlyTheRestaurantModule` espera
la fila de `ItemCancel` con riesgo `high`; `EveryRestaurantPermissionHasAPolicy` la incluye;
`TheRestaurantTemplatesCarryExactlyTheAgreedPermissions` afirma además que Cajero no la lleva; el conteo pasa a 157. En
`AuthorizationCatalogApiTests.TheCatalogNamesTheRestaurantPermissions`, el permiso nuevo y la descripción de `serve`. Cambio:
constante, definición, política, etiqueta y rol `admin`.

**2. Dominio** (CA-1, CA-2, CA-3, CA-6). `KitchenRoundTests`, con Hamburguesa 2 × 18.500 y Limonada 1 × 6.000:

- `SendingARoundAddsItsItemsToTheTotal`: total 43.000, `ItemsCount` 2, moneda `COP`; una segunda comanda queda con `Position` 2.
- `TheUnitPriceIsRoundedWithTheRuleAndKept`: 18.500,40 en COP sin decimales queda en 18.500.
- `CancellingAnItemTakesItOutOfTheTotalAndKeepsIt`: total 6.000, dos platos en la comanda, motivo, fecha y miembro guardados.
- `CancellingTwiceIsRejected`, `ABlankReasonIsRejected` (nulo, vacío y espacios; `errors["reason"]`).
- `AReleasedCheckTakesNoRounds`: `restaurant.check.closed`.
- `ACheckWithItemsCannotBeReleasedUntilAllAreCancelled`: `has_items` y, con todo cancelado, `Release` devuelve `true`.
- `ARoundIsAReplayOnlyWithTheSameItems`: igual con la nota sin recortar y con un plato cancelado; distinta si cambia cantidad, nota,
  variante u orden.
- `ATotalThatDoesNotFitIsRejected`: `pos.sale.total_too_large`.

**3. Persistencia** (CA-1). Pruebas primero:

- `RestaurantRoundsPersistenceTests`: `ARoundComesBackAsItWasSent` (con y sin candado; un plato cancelado incluido),
  `ReusingARoundIdInAnotherCheckIsAConflict` (`restaurant.check.id_conflict`), `TheSameRoundIdInAnotherTenantDoesNotCollide` y
  `TheCatalogUsageQueryFindsAServedVariant` (checker real del contenedor; otro tenant no la ve).
- `CatalogVariantUsageCheckerTests.CheckerFindsVariantUsedOnlyByACheckItem`, con `pos.check_items (tenant_id, variant_id)` en la réplica.
- `PosIsolationApiTests.TheUserProbeKeepsWhoSentARoundOrCancelledAnItem` y, con la semilla ampliada,
  `PosTenantDataPurgerTests.ThePurgeLeavesNoPosRowOfTheTenantAndKeepsTheOtherOne`.

Cambio: mapeo, repositorios, purgador, sonda, unidad de trabajo, checker y su regla. La migración se genera con
`dotnet ef migrations add AddKitchenRounds --project src/Modules/Pos/Modules.Pos.Infrastructure --context PosDbContext -o Persistence/Migrations`
y se lee entera: el `Up` sólo puede traer `CreateTable`, `AddColumn` y `CreateIndex`.

**4. Productos y categorías.** `RestaurantCatalogHandlersTests`: `AWaiterSearchesProductsWithoutTheSalePermission`,
`ProductsUseTheTenantCurrencyEvenWithAnOpenRegister` (caja abierta en EUR, tenant en COP: precio en COP y tasa del producto),
`TheSearchLimitsAreThoseOfThePos` (`pageSize` 61 → `ValidationException`), `CategoriesKeepTheirCounts` y
`WithoutServePermissionBothAreForbidden`. Las pruebas de `/pos` que ya existen siguen en verde sin cambios
(`ProductAndPreviewHandlersTests`, `PosCategoriesHandlerTests`).

**5. Enviar y leer** (CA-1, CA-2, CA-5). `KitchenRoundHandlersTests`:

- `SendingFixesTheCatalogPrice`: tras `Products.Replace` con otro precio, `GetTableCheck` conserva el enviado.
- `ReplayingARoundNeitherSavesNorAudits`: también con la cuenta ya liberada o el producto ya inactivo.
- `TheSameIdWithOtherItemsIsAConflict`.
- `UnavailableProductsAreAllNamed`: inactivo, sin precio en la moneda e inexistente; `errors` trae los tres índices y nada se guarda.
- `TheCurrencyOfTheFirstRoundIsKept`: el tenant cambia de moneda y la segunda comanda sigue con la primera.
- `MoreThanTwoHundredActiveItemsAreInvalid`, `InvalidItemsAreRejected` (lista vacía o nula, cantidad 0, tres decimales, nota de 201 y
  nota con `\0`).
- `AnUnknownCheckIsNotFound`, `WithoutThePermissionItIsForbidden` (sin ninguna lectura) y `ARoundIsAuditedOnce`.
- `ARenamedTableShowsItsCurrentName`: mesa renombrada con la cuenta abierta; con la cuenta liberada muestra la foto.

**6. Cancelar** (CA-3, CA-4). En el mismo archivo: `CancellingAnswersTheWholeCheck` (total nuevo y plato `Cancelled` con motivo),
`AMissingReasonAnswersItsCode` (`reason_required`, no `validation.failed`), `ATooLongReasonIsInvalid`, `AnUnknownItemIsNotFound`,
`AWaiterCannotCancel` (403 sin lecturas) y `ACancellationIsAuditedWithItsItem`.

**7. Total en el salón.** En `KitchenRoundHandlersTests`: `TheFloorShowsTheTotalOfEachCheck`, con `GetFloorHandler`: 43.000 y `COP`; una
cuenta sin comandas da 0 y moneda nula. Cambio: `TableCheckSummaryDto` y `FloorMapping`.

**8. HTTP** (todos los CA). `RestaurantRoundsApiTests`, con productos creados por `CreateProductAsync` y el mesero por
`InviteMemberAsync(..., WaiterPermissions, "cashier")`:

- `AWaiterSendsARoundAndReadsTheCheck`: 201 y `Location`, total, nota y nota nula; lee productos y categorías, y `/pos/products` le
  responde 403.
- `RepeatingARoundDoesNotDuplicateIt`: 201 y 200 en serie, y otra vez con `Task.WhenAll`; una sola fila por comanda.
- `APriceChangeDoesNotTouchWhatWasSent`: `UPDATE catalog.product_prices`; el total viejo se conserva y una comanda nueva usa el precio
  nuevo.
- `AnInactiveOrUnpricedProductIsUnavailable`: 422, `errors["items[0].variantId"]`.
- `CancellingNeedsAReasonAndKeepsTheItemVisible` y `CancellingTwiceAtOnceCancelsOnce` (una 200, una `already_cancelled`).
- `AWaiterCannotCancelAnItem`: 403.
- `ACheckWithItemsCannotBeReleased` y `SendingWhileReleasingNeverLeavesItemsInAReleasedCheck`: con `Task.WhenAll`, o el envío es 201 y
  liberar da `has_items`, o liberar es 200 y el envío da `closed`.
- `AnotherTenantIsForbidden`: las cinco rutas del otro tenant, 403; un `id` ajeno en la ruta propia, 404.
- `WithRestaurantOffTheRoutesAreForbidden`: las cinco rutas, 403.

Cambio: endpoints y registro de handlers.

**9. Documentación.** `README.md` y `docs/glosario.md`. Al final: build de `src/Api`, las clases tocadas una vez y
`.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos. El de `tests/ArchitectureTests/` («Requiere autorización del owner») se
esperaba: se registra en el cierre y no frena el merge.

## Atajos prohibidos

- Buscar la repetición sin el candado, o confiar sólo en la clave única.
- Tratar como repetición un `id` repetido con otros platos: se perderían en silencio.
- Aceptar precio, nombre o total del cliente, o releer el catálogo al mostrar la cuenta.
- Sumar o restar al total a mano en el handler: sale de `RecalculateTotals`.
- Borrar la fila de un plato cancelado o ajustar `items_count` por SQL.
- Copiar los topes o el armado de `/pos/products` en vez de compartirlos, o aflojar el permiso de `/pos`.
- Validar el motivo vacío en FluentValidation: taparía `restaurant.item.reason_required`.
- Crear el permiso sin su política (500 en vez de 403), o dárselo a Mesero para que pase una prueba.
- Publicar eventos de venta o mover inventario al enviar.
- Reescribir `MoveTo`, `MoveTableCheck`, `ReplaceFloorLayout` o `RestaurantChecksApiTests`.
- Probar el candado con dobles en memoria: las carreras se prueban por HTTP contra Postgres.

## Lo que queda al criterio del implementador

- Nombres de métodos privados, textos de los mensajes de error (los de campo, en español con tuteo) y comentarios.
- Cómo se reparten los dobles y ayudas de prueba, sin cambiar los que usa la 905.
- Si `CheckItemInputs.cs` queda en uno o dos archivos.
- La forma exacta de las consultas de EF, mientras el candado vaya antes que la carga y la lectura sin candado sea una sola consulta.
