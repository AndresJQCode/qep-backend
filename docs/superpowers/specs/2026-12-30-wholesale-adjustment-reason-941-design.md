# 941 - Pedido mayorista 2: motivo del ajuste por línea

- **Tarjeta:** 941 (`[backend]`), https://trello.com/c/wrXiakh9 · **Clase:** compleja · **Rebanada:** 2 de 3
- **Rama:** `feature/wholesale-adjustment-reason-941` (sale de `develop` `bb2452cbd`)
- **Habilita:** https://trello.com/c/PomMYSEq (frontend 942)

## Qué y por qué

El mayorista puede explicar por qué cambió o quitó una línea del pedido, y el distribuidor lo lee en su orden de compra. Hoy el
distribuidor sólo ve la cantidad confirmada, sin razón.

Contrato aprobado por el owner (2026-12-30), bajo `/api/v1/tenants/{tenantId}`:

- `PUT /orders/{id}` (`quotations.order.manage`): acepta `wholesaleReasons: [{ variantId, reason }]`. Ausente conserva lo guardado.
- `GET /orders/{id}` (`quotations.order.read`): devuelve `wholesaleAdjustments: [{ variantId, name, requestedQuantity, reason }]`, con las
  líneas quitadas incluidas.
- `GET /purchases/orders/{id}` (`purchases.order.read`): cada línea trae `changeReason: string | null`.
- Evento `quotations.order.wholesale-approved.v1`: lleva el motivo de las líneas finales y el de las quitadas.
- Errores: motivo de más de 200 caracteres, 422 en el campo del motivo; `wholesaleReasons` en un pedido no mayorista, 422
  `order.wholesale.source_invalid`.
- No cambian los permisos, `POST /orders/{id}/approve` ni el congelamiento al aprobar.

Criterios de aceptación, copiados de la tarjeta (la numeración es de este spec):

- **CA-1.** El motivo es opcional, se recorta y acepta hasta 200 caracteres; vacío es sin motivo.
- **CA-2.** Aplica a líneas que pidió el distribuidor con cantidad o precio cambiado, o quitadas.
- **CA-3.** El motivo y la cantidad pedida sobreviven a varias ediciones antes de aprobar.
- **CA-4.** Si una línea vuelve a lo pedido, su motivo se borra.
- **CA-5.** Al aprobar, el motivo llega a la línea correcta de la orden de compra, también a las rechazadas.
- **CA-6.** Un pedido creado, o un evento publicado, antes del cambio sigue funcionando, sin motivo.
- **CA-7.** La migración sólo añade: no borra ni reescribe datos.

Fuera de esta rebanada: el aviso al distribuidor (3) y el motivo en el PDF (aplazado).

Prototipo: no

Necesidad: https://trello.com/c/hnycqkiI

Evidencia: ninguna

## Diseño

**Término** (de la tarjeta; `docs/glosario.md` se pone al día al cerrar la rama, no en ella):

- **Motivo del ajuste** (`changeReason`): Explicación del mayorista sobre una línea que cambió o quitó. _Evitar:_ nota, observación.

La idea central: el pedido guarda **lo que pidió el distribuidor** en su propia tabla, una fila por línea pedida, y el motivo vive en
esa fila. «Ajustada» no se guarda: se calcula comparando lo pedido con las líneas de hoy. Así una línea quitada no pierde nada, y un pod
viejo que edita el pedido sin conocer la tabla no la desactualiza.

### Piezas

| Capa | Pieza | Patrón y cambio |
| --- | --- | --- |
| `Modules.Quotations.Domain` | `OrderRequestedLine` (nueva) | Entidad hija de `Order`, como `OrderParty`. Sólo `Order` la crea y la muta |
| `Modules.Quotations.Domain` | `Order` | `RequestedLines`, `CaptureRequestedLines`, `WholesaleAdjustments`, `SetChangeReasons`, `DropSettledChangeReasons`; `AddItem` recupera el vínculo de una línea pedida |
| `Modules.Quotations.Infrastructure` | `quotations.order_requested_lines` | Tabla nueva, con cascada desde `orders`; la carga `OrderRepository.WithAggregate` |
| `Modules.Quotations.Application` | `WholesaleReasonEdits` (nuevo) | Ayudante estático compartido por guardado y vista previa, como `OrderGiftEdits` |
| `Modules.Quotations.Application` | `IOrderEdits.WholesaleReasons` y `OrderEditsValidator` | Bloque opcional de la edición; `null` es «no lo toques», como `Gifts` |
| `Modules.Quotations.Application` | `OrderDto`, `OrderMapping`, `OrderResponseComposer`, `OrderDetailResponse` | `WholesaleAdjustments` en la raíz del detalle, junto a `Wholesale` |
| `Modules.Quotations.*` | `WholesaleOrderEvents` y `QuotationLifecycleEventPublisher` | `lines[].changeReason` y `removedLines[]`, campos opcionales al final |
| `Modules.Purchases.*` | Lector del evento, `WholesaleApproval`, `PurchaseOrder.ApplyWholesalerApproval`, `PurchaseOrderLine.ChangeReason`, `PurchaseOrderLineDto` | El motivo baja con la confirmación y se guarda en `purchase_order_lines.change_reason` |

No hay permiso, ruta, puerto entre módulos ni evento nuevos. `ApproveWholesaleOrderHandler` no cambia.

### Dónde y cuándo se guarda lo pedido

`quotations.order_requested_lines`, clave primaria `(order_id, variant_id)`:

| Columna | Tipo | Qué es |
| --- | --- | --- |
| `order_id` | `uuid`, FK a `orders` con cascada | El pedido |
| `variant_id` | `uuid` | La variante pedida; sin FK, como `order_items.variant_id` |
| `source_purchase_order_line_id` | `uuid NOT NULL` | La línea de la orden de compra: a ella llega el motivo |
| `product_name` | `varchar(QuotationProductSnapshot.NameMaxLength) NOT NULL` | Foto del nombre: la línea quitada ya no está para decirlo |
| `requested_quantity` | `numeric(10,2) NOT NULL` | Cantidad pedida |
| `requested_unit_price` | `numeric(14,2) NOT NULL` | Precio con IVA con que nació la línea |
| `position` | `integer NOT NULL` | Orden en que se pidió |
| `change_reason` | `varchar(200) NULL` | El motivo |

- **Pedido nuevo:** `Order.CreateFromWholesale` llama a `CaptureRequestedLines()` después de `Build`. Va en la misma transacción que el
  pedido.
- **Pedido sin captura** (creado antes del cambio, o por un pod viejo durante el rollout): se captura al editarlo, antes de tocar sus
  líneas, **sólo si nadie le ha cambiado las líneas todavía**, es decir, si su historial no tiene un `ItemsChanged`. Entonces las líneas de
  hoy son lo pedido. La fila se guarda con esa edición; si la edición no cambia nada, no se guarda y se intenta en la siguiente.
- **Pedido sin captura y ya editado:** lo pedido no se conoce en Quotations. Sigue como hoy: `wholesaleAdjustments` vacío, el motivo que
  llegue no se guarda y al aprobar viaja `null` (CA-6). No se inventa una cantidad pedida con la ya cambiada.
- **Aprobado o anulado sin captura:** no se captura; no es editable. `wholesaleAdjustments` vacío.

### Qué es una línea ajustada

`Order.WholesaleAdjustments` recorre `RequestedLines` en su orden y compara con la línea pagada de la misma variante:

- no está: **quitada**;
- `Quantity` o `UnitPrice` distintos de lo pedido: **cambiada**;
- iguales: no es un ajuste y no sale, aunque la fila tenga un motivo viejo guardado.

Todo lector del motivo (respuesta y evento) pasa por ahí. Es la garantía de que un motivo nunca se ve en una línea que está como se pidió.

Casos:

- **Varias líneas de la misma variante:** no pueden existir en un pedido mayorista. `Order.AddItemCore` rechaza la segunda pagada
  (`order.item.duplicate_product`) y un mayorista no admite regalos. Por eso la clave es la variante.
- **Precio y redondeo:** `RequestedUnitPrice` se toma de `OrderItem.UnitPrice`, ya redondeado. `Order.UsePriceRounding` rehace los precios de
  todas las líneas cuando el tenant cambia su regla; ahí mismo se aplica la regla al precio pedido (`VatIncludedLine.ChargedListPrice`). Sin
  eso, cambiar el redondeo marcaría como ajustadas líneas que nadie tocó.
- **Moneda:** un pedido nunca cambia de moneda después de creado; el precio pedido está en la del pedido y no se guarda aparte.
- **Quitada y vuelta a agregar:** hoy la línea nueva pierde `SourcePurchaseOrderLineId`, así que la orden de compra quedaría con la
  original rechazada y una `Added` aparte. `Order.AddItem` recupera el vínculo si la variante está en `RequestedLines`. Entra con el precio de
  lista de hoy (D-5): si es el pedido y la cantidad también, vuelve a lo pedido y su motivo se borra; si no, queda como cambiada.
- **Línea que agregó el mayorista:** no está en `RequestedLines`; nunca es un ajuste ni lleva motivo.

### El bloque `wholesaleReasons`

- **Ausente o `null`:** conserva los motivos guardados. **Presente, también `[]`:** es la lista entera deseada, como `Gifts`; una línea
  ajustada que no venga queda sin motivo.
- **Validación** (`OrderEditsValidator`, 422 `validation.failed`): `variantId` no vacío; motivo de hasta 200 caracteres **ya recortado**, con el
  error en `errors["wholesaleReasons[i].reason"]`, donde `i` es la posición en la lista que mandó la pantalla; una variante repetida, en
  `errors["wholesaleReasons"]`, como en `items`.
- **Origen:** presente, aunque sea `[]`, en un pedido que no es mayorista es 422 `order.wholesale.source_invalid`, antes de tocar nada. Uno
  aprobado, preparado o cerrado responde antes el código de siempre (`ExternalOrderErrors.NotEditable`).
- **Se ignora, sin error,** el motivo de una línea sin cambio, de una que agregó el mayorista o de una variante que no está en el pedido.
- **Orden al guardar:** guardas y `If-Match` de siempre → origen y captura → líneas y regalos → `DropSettledChangeReasons` y
  `SetChangeReasons` → el resto. Los motivos van después de las líneas porque se deciden contra cómo quedaron.

### Concurrencia, historial y auditoría

- **`If-Match`** no cambia: versión distinta es 412, antes de escribir. Dos personas que editan motivos a la vez: la segunda recibe 412.
- **Un `PUT` que sólo cambia motivos es un cambio:** `SetChangeReasons` sube `Version` una vez si algún motivo cambió y el handler no toma la
  salida de «nada cambió». Mandar los mismos motivos no cambia nada: misma versión, sin historial.
- **No publica `quotations.order.edited.v1`:** ese evento reemplaza la reserva del WMS y las líneas no cambiaron. Con cambio de líneas se
  publica como hoy.
- **Historial:** una entrada `ItemsChanged` por línea cuyo motivo cambió, sin el texto del motivo. Un motivo que se borra porque la línea volvió
  a lo pedido no deja entrada propia: ya la deja el cambio de la línea.
- **Auditoría:** una acción `quotation.order.wholesale_reason_changed` por guardado, sin el texto.

### Vista previa

`PreviewOrderEditsRequest` hereda el campo. Pasa por la misma validación, el mismo ayudante y el mismo compositor, sobre la copia sin rastreo:
trae los `wholesaleAdjustments` que dejaría el guardado y no escribe nada.

### El evento y la orden de compra

`quotations.order.wholesale-approved.v1` suma, al final:

- `lines[].changeReason`: `string | null`, sólo en una línea que es un ajuste.
- `removedLines[]`: `{ sourcePurchaseOrderLineId, changeReason }`, todas las quitadas, con motivo o sin él.

Purchases confirma como hoy. Cada línea final lleva su motivo a `Confirm`; las que faltan se confirman en 0 con el motivo de `removedLines` por
id de línea. Una `Added` siempre queda sin motivo. Un id de `removedLines` que no es de la orden, o de una línea que sí llegó, se ignora.

El distribuidor lo ve cuando la orden queda confirmada; antes de aprobar, `changeReason` es `null` en todas sus líneas.

**Congelamiento:** `Order.IsEditable` ya cierra el pedido aprobado y `SetChangeReasons` exige `EnsureEditable`. El detalle sigue mostrando los
ajustes y motivos con que se aprobó.

### Compatibilidad durante el rollout

| Situación | Qué pasa |
| --- | --- |
| Pod viejo edita un pedido con captura | No toca la tabla; el ajuste se calcula igual en el pod nuevo |
| Pod viejo deja una línea como se pidió y su motivo sigue guardado | No se ve ni viaja; la próxima edición en un pod nuevo lo limpia |
| Pod viejo crea un pedido | Queda sin captura y sigue la regla de arriba |
| Pod viejo aprueba | El evento sale sin motivos; la orden se confirma sin ellos |
| Pod viejo consume un evento nuevo | Lee por nombre e ignora los campos: confirma sin motivo |
| Pod nuevo consume un evento viejo | Campos ausentes: `changeReason` nulo |

En las filas cuarta y quinta el motivo no llega a la orden. No pasa en la práctica si el frontend 942 sale cuando no quede ningún pod
viejo, porque antes nadie puede escribir un motivo. WMS y Notifications también leen ese evento por nombre y no cambian.

### Qué ven los demás consumidores

- **Toda respuesta con `OrderDetailResponse`** (`PUT`, `items`, `send`, `buyer-account`…) trae `wholesaleAdjustments`: comparten compositor. En un
  pedido no mayorista es `[]`. `/approve` y las demás que responden `OrderResponse` no lo traen.
- **Portal de compradores y tienda:** usan `BuyerOrderDetail`, armado campo a campo (`BuyerOrdersAdapter`); no cambia.
- **PDF y envío del pedido:** arman el documento con el mismo compositor, pero no imprimen `wholesaleAdjustments`; no cambian.
- **API externa y Excel:** no usan `OrderDetailResponse` ni la tabla nueva; no cambian.
- **PDF y correo de la orden de compra:** no imprimen `changeReason` (aplazado).

### Decisiones

`Decisión tomada: lo pedido y el motivo van en una tabla propia, quotations.order_requested_lines, con una fila por línea pedida; alternativa: columnas en order_items más otra tabla para las quitadas; se deshace con: una migración que quite la tabla, previa aprobación del owner; fuente: Order.RemoveItem borra la fila de order_items, y con dos lugares cada lectura tendría que unirlos.`

`Decisión tomada: que una línea esté ajustada se calcula al leer y no se guarda; alternativa: una marca o una fila por ajuste; se deshace con: agregar la columna y mantenerla en cada edición; fuente: expand/contract de .claude/rules/build-y-despliegue.md: un pod viejo que edita dejaría la marca mal.`

`Decisión tomada: un pedido sin captura se captura en su primera edición si su historial no tiene ItemsChanged, y si ya fue editado se queda sin ajustes ni motivos; alternativa: leer lo pedido de purchases.purchase_order_lines con un puerto nuevo; se deshace con: agregar ese puerto en Bootstrapper y llamarlo desde WholesaleReasonEdits; fuente: SaveOrderEditsHandler y AddOrderItemsHandler dejan ItemsChanged en todo cambio de líneas, CA-6 acepta «sin motivo», y el hueco se agota con los pedidos por aprobar del día del despliegue.`

`Decisión tomada: no se rellena la tabla en la migración; alternativa: un INSERT … SELECT de los pedidos por aprobar; se deshace con: una migración aditiva posterior; fuente: la captura al editar cubre los mismos pedidos y además los que cree un pod viejo después de la migración.`

`Decisión tomada: wholesaleReasons presente es la lista entera deseada y lo que falte queda sin motivo; alternativa: actualizar sólo las variantes mencionadas; se deshace con: recorrer sólo las claves recibidas en SetChangeReasons; fuente: Gifts e Items del mismo cuerpo son estado deseado completo (OrdersDtos.cs).`

`Decisión tomada: el motivo de una línea sin cambio, agregada por el mayorista o ajena al pedido se ignora sin error; alternativa: 422; se deshace con: una regla en WholesaleReasonEdits con un código nuevo; fuente: el contrato aprobado enumera los errores y éste no está, y la pantalla no recibe el precio pedido, así que no puede saber que una línea volvió a él.`

`Decisión tomada: un variantId repetido en wholesaleReasons es 422 validation.failed en wholesaleReasons; alternativa: que gane el último; se deshace con: quitar la regla; fuente: OrderEditsValidator ya lo hace con Items y Gifts.`

`Decisión tomada: wholesaleReasons presente y vacío en un pedido no mayorista también es order.wholesale.source_invalid; alternativa: aceptar []; se deshace con: mirar Count en vez de null; fuente: el contrato dice «wholesaleReasons en un pedido no mayorista», sin excepción.`

`Decisión tomada: wholesaleAdjustments trae todas las líneas ajustadas, también las que no tienen motivo (reason null), y es [] y no null cuando no hay; alternativa: sólo las que tienen motivo; se deshace con: filtrar en OrderResponseComposer; fuente: la pantalla de la 942 pinta el campo Motivo en cada línea cambiada y las quitadas, y necesita requestedQuantity; colecciones completas en CLAUDE.md § Convenciones del backend.`

`Decisión tomada: no se agrega requestedUnitPrice a la respuesta; alternativa: mandarlo para que la pantalla compare el precio; se deshace con: un campo opcional más en OrderWholesaleAdjustmentDto; fuente: el contrato aprobado enumera los cuatro campos.`

`Decisión tomada: una línea pedida que se quitó y se vuelve a agregar recupera su SourcePurchaseOrderLineId; alternativa: dejarla como agregada, que es lo de hoy; se deshace con: quitar esa línea de Order.AddItem; fuente: PurchaseOrder.ApplyWholesalerApproval la confirmaría en 0 y crearía otra Added, contra CA-4 y CA-5.`

`Decisión tomada: esa línea entra con el precio de lista de hoy; alternativa: con el precio pedido; se deshace con: usar RequestedUnitPrice en OrderItemEdits y AddOrderItems; fuente: D-5, toda línea nueva toma el precio de lista del distribuidor o el escrito a mano.`

`Decisión tomada: la vista previa acepta wholesaleReasons con las mismas reglas del guardado; alternativa: ignorarlo; se deshace con: no pasarlo en PreviewOrderEditsAsync; fuente: PreviewOrderEditsRequest hereda de SaveOrderEditsRequest y IOrderEdits es «mismo cuerpo para el guardado y el cálculo previo».`

`Decisión tomada: un PUT que sólo cambia motivos no publica quotations.order.edited.v1; alternativa: publicarlo; se deshace con: sumar los motivos a la condición de PublishOrderEdited; fuente: ese evento sólo lleva líneas y cantidades, y SaveOrderEditsHandler no lo publica si las líneas no cambian.`

`Decisión tomada: el historial usa ItemsChanged y la auditoría una acción nueva, quotation.order.wholesale_reason_changed, las dos sin el texto del motivo; alternativa: un tipo de historial nuevo y copiar el texto; se deshace con: cambiar el resumen en OrderChangeSummary; fuente: el frontend ya conoce ItemsChanged, HistoryGrouping separa los renglones por salto de línea, y NotesChanged tampoco copia la nota.`

`Decisión tomada: el evento lleva las quitadas en removedLines, aparte de lines; alternativa: mandarlas en lines con cantidad 0; se deshace con: moverlas y subir la versión del evento; fuente: un pod viejo de Compras, y el WMS, leerían una línea final de más.`

`Decisión tomada: el tope de 200 se repite como constante en los dos módulos; alternativa: una constante compartida en BuildingBlocks; se deshace con: moverla; fuente: Purchases no referencia Quotations y el contrato entre los dos es el evento, leído por nombre.`

### Alternativas descartadas

- **Camino corto: una columna `change_reason` en `order_items`.** La fila de una línea quitada se borra y con ella su motivo y lo pedido.
- **Reconstruir lo pedido desde el historial.** Es texto congelado con el formato regional del tenant, no un dato.
- **Leer lo pedido de Compras en cada `GET`.** Cruza de tenant en cada lectura y se pierde si el distribuidor se elimina.
- **Un `jsonb` en `orders`.** El repo guarda las partes del pedido en tablas hijas; perdería la precisión y las claves.
- **Validar y limpiar en el endpoint o en el compositor.** La regla es del pedido: va en el dominio.
- **Borrar el motivo dentro de `UpdateItemQuantity` o `ChangeItemUnitPrice`.** Un mismo guardado cambia primero la cantidad y después el
  precio: entre los dos pasos la línea puede coincidir con lo pedido y perdería el motivo sin haber vuelto.

## Código a imitar

| Pieza nueva | Modelo |
| --- | --- |
| `OrderRequestedLine` y su mapeo | `src/Modules/Quotations/Modules.Quotations.Domain/OrderParty.cs` y `ConfigureOrderParty` en `QuotationsDbContext.cs` |
| `WholesaleReasonEdits` | `src/Modules/Quotations/Modules.Quotations.Application/OrderGiftEdits.cs` |
| Campo opcional de la edición | `Gifts` en `OrdersDtos.cs`, `OrderEdits.cs`, `SaveOrderEdits.cs` y `OrderEndpoints.cs` |
| Recorte y tope del motivo en el dominio | `Order.NormalizeCancellationReason` en `Order.cs` |
| `OrderWholesaleAdjustmentDto` y su paso por el compositor | `OrderWholesaleState` → `OrderWholesaleDto` en `OrdersDtos.cs`, `OrderMapping.WholesaleOf` y `OrderResponseComposer.cs` |
| `RemovedLines` del evento | `WholesaleOrderEvents.ApprovedLines` en `IWholesaleOrderGateway.cs` |
| Campos opcionales en el lector de Compras | `ReadTotalsPhoto` en `WholesaleOrderEventPayloads.cs` |
| `PurchaseOrderLine.ChangeReason` | `ConfirmedListUnitPrice` en `PurchaseOrderLine.cs` y su migración `20261217230145_AddConfirmedListUnitPrice.cs` |
| Prueba de la migración | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderDeletedAtMigrationTests.cs` |
| `SaveOrderEditsWholesaleReasonTests` | `NewHarness` de `tests/Modules/Quotations/Modules.Quotations.UnitTests/SaveOrderEditsGiftTests.cs` |
| `WholesaleReasonApiTests` | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderAvailableQuantityApiTests.cs` |
| Punta a punta | `ApprovedWithChangesComesBackAsConfirmedWithChanges` en `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/WholesaleOrderEventsTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`: BFF (el motivo de cada forma se escribe en el DTO), «el `Up` de una migración nunca borra datos», validador además del
  dominio, auditoría en la misma transacción, TDD y la línea `Session:` en cada commit.
- `.claude/rules/mayorista-compras.md`: qué es «Por aprobar», la orden vinculada, el consumidor de los eventos de vuelta y el pedido que
  perdió a su distribuidor.
- `.claude/rules/quotations-pos-catalog.md`: el pedido edita `order_items`; la regla de redondeo del documento.
- `.claude/rules/build-y-despliegue.md`: expand/contract y las migraciones con el factory de diseño, sin `--startup-project`.
- `.claude/rules/sql-entre-modulos.md`: no aplica SQL nuevo entre módulos; léela sólo para confirmar que nadie lee por nombre lo que cambia.
- `.claude/rules/pruebas-y-entorno-local.md`: las reglas van en unitarias; el host con Postgres, para persistencia, HTTP y punta a punta.

## Archivos

Producción, Quotations (`src/Modules/Quotations/`):

- `Modules.Quotations.Domain/OrderRequestedLine.cs` (crear): la línea pedida, su motivo y los records `OrderWholesaleAdjustment` y
  `OrderChangeReasonEdit`.
- `Modules.Quotations.Domain/Order.cs`: captura, ajustes, motivos, redondeo del precio pedido y vínculo recuperado en `AddItem`.
- `Modules.Quotations.Domain/WholesaleOrderErrors.cs`: `ChangeReasonTooLong`.
- `Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs`: `ConfigureOrderRequestedLine`.
- `Modules.Quotations.Infrastructure/Persistence/OrderRepository.cs`: `Include` en `WithAggregate`.
- `Modules.Quotations.Infrastructure/Persistence/Migrations/<fecha>_AddOrderRequestedLines.cs` (crear, con su `.Designer.cs`) y
  `QuotationsDbContextModelSnapshot.cs`: sólo `CreateTable`.
- `Modules.Quotations.Infrastructure/Persistence/QuotationsTenantDataPurger.cs`: sólo el comentario de la cascada; la tabla no lleva
  `tenant_id`, como `order_parties`.
- `Modules.Quotations.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs`: los campos nuevos del evento.
- `Modules.Quotations.Application/WholesaleReasonEdits.cs` (crear): origen, captura y aplicación de los motivos.
- `Modules.Quotations.Application/OrderEdits.cs`: `IOrderEdits.WholesaleReasons` y las reglas del validador.
- `Modules.Quotations.Application/SaveOrderEdits.cs`: el campo del comando, la llamada al ayudante, el historial y la auditoría.
- `Modules.Quotations.Application/PreviewOrderEdits.cs`: el campo de la consulta y la misma llamada.
- `Modules.Quotations.Application/AddOrderItems.cs`: captura antes de agregar y limpieza al final.
- `Modules.Quotations.Application/OrderChangeSummary.cs`: el texto del historial.
- `Modules.Quotations.Application/OrdersDtos.cs`: `WholesaleReasonRequest`, `OrderWholesaleAdjustmentDto` y los campos nuevos.
- `Modules.Quotations.Application/OrderMapping.cs` y `OrderResponseComposer.cs`: llenan `WholesaleAdjustments`.
- `Modules.Quotations.Application/IWholesaleOrderGateway.cs`: `WholesaleApprovedLineData.ChangeReason` y `WholesaleOrderEvents.RemovedLines`.
- `Modules.Quotations.Api/OrderEndpoints.cs`: pasa el campo al comando y a la consulta.

Producción, Purchases (`src/Modules/Purchases/`):

- `Modules.Purchases.Domain/LinkedOrderLines.cs`: `WholesalerFinalLine.ChangeReason`.
- `Modules.Purchases.Domain/PurchaseOrderLine.cs`: `ChangeReason` y `Confirm`.
- `Modules.Purchases.Domain/PurchaseOrder.cs`: `ApplyWholesalerApproval` recibe los motivos de las quitadas.
- `Modules.Purchases.Application/WholesalePorts.cs`: `WholesaleApprovedLine.ChangeReason` y `WholesaleApproval.RemovedReasons`.
- `Modules.Purchases.Application/WholesaleOrderEventApplier.cs`: los lleva al dominio.
- `Modules.Purchases.Application/PurchasesDtos.cs` y `PurchaseOrderComposer.cs`: `PurchaseOrderLineDto.ChangeReason`.
- `Modules.Purchases.Infrastructure/Messaging/WholesaleOrderEventPayloads.cs`: lee los campos opcionales.
- `Modules.Purchases.Infrastructure/Persistence/PurchasesDbContext.cs`: la columna.
- `Modules.Purchases.Infrastructure/Persistence/Migrations/<fecha>_AddPurchaseOrderLineChangeReason.cs` (crear, con su `.Designer.cs`) y
  `PurchasesDbContextModelSnapshot.cs`: sólo `AddColumn` nulable.

Pruebas:

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderRequestedLinesTests.cs` (crear): el dominio.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/SaveOrderEditsWholesaleReasonTests.cs` (crear): versión, historial, auditoría y eventos.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/SaveOrderEditsValidatorTests.cs`: las reglas del bloque.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderResponseComposerTests.cs`: `WholesaleAdjustments` en la respuesta.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderEventContractTests.cs`: los campos del evento.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderRequestedLinesMigrationTests.cs` (crear): la migración sólo añade.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WholesaleReasonApiTests.cs` (crear): el contrato por HTTP.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: las claves nuevas de los dos validadores.
- `tests/Modules/Purchases/Modules.Purchases.UnitTests/WholesaleReconciliationTests.cs`, `WholesaleOrderEventPayloadsTests.cs`,
  `WholesaleOrderEventApplierTests.cs` y `PurchaseOrderComposerTests.cs`: el motivo en cada capa de Compras.
- `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/LinkedPurchasesHarness.cs`: `EditWholesaleOrderAsync` con motivos.
- `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/WholesaleOrderEventsTests.cs`: punta a punta.

Documentación:

- `.claude/rules/mayorista-compras.md`: la regla de lo pedido, la captura y el motivo.
- `README.md`, «Mayorista: órdenes de compra vinculadas»: `wholesaleReasons`, `wholesaleAdjustments`, `changeReason` y el evento.

## Pasos

Tres bloques, un commit por tarea. RED y GREEN con evidencia literal; el RED de compilación es la salida del build, sin contenedores. La
integración se filtra por nombre de prueba; cada clase de integración nueva corre completa una vez, al final de su bloque.

### Bloque 1: el pedido recuerda lo pedido

**Tarea 1. Dominio** (CA-1 a CA-4)

1. Pruebas, en `OrderRequestedLinesTests`, con `WholesaleOrderFixtures`. Base: `A` 10 × 11.900 y `B` 5 × 8.000, con `sourceLineId` conocidos:
   - `AWholesaleOrderRemembersWhatTheDistributorRequested`: `RequestedLines` es `A` (10, 11.900) y `B` (5, 8.000), en ese orden, con nombre
     `Aceite` y sin motivo; `WholesaleAdjustments` está vacío. `Manual(...)` no tiene ninguna.
   - `AChangedQuantityAChangedPriceAndARemovedLineAreAdjustments`: con una tercera línea `C`, `A` a 6, `B` a 7.500 y `C` quitada. Afirma tres
     ajustes con lo pedido (10, 5 y la de `C`) y `Removed` sólo en `C`.
   - `TheReasonAndTheRequestedQuantitySurviveSeveralEdits`: `A` a 6 con motivo «Sin existencias»; después `A` a 4 sin tocar motivos. Afirma
     `(10, "Sin existencias")` (CA-3).
   - `ALineBackToWhatWasRequestedLosesItsReason`: `A` a 6 con motivo, `A` a 10 y `DropSettledChangeReasons()`; luego `A` a 6 otra vez. Afirma que
     el ajuste vuelve con motivo `null` (CA-4). Un segundo caso, con el precio.
   - `TheReasonIsTrimmedAndBlankMeansNone`, `Theory`: `"  Sin existencias  "` queda `"Sin existencias"`; `""`, `"   "` y `null` quedan `null`.
   - `AReasonOverTwoHundredCharactersIsRejected`: 201 lanza `WholesaleOrderErrors.ChangeReasonTooLong` y no cambia nada; 200 más espacios
     alrededor se acepta.
   - `AReasonForALineThatIsNotAnAdjustmentIsIgnored`, `Theory`: línea sin cambio, línea agregada por el mayorista y variante ajena. Afirma lista
     vacía de cambios y misma `Version`.
   - `AnAdjustmentMissingFromTheListLosesItsReason`: motivos en `A` y `B`; llega sólo `A`. Afirma `B` sin motivo y un solo cambio.
   - `ChangingReasonsRaisesTheVersionOnce`: dos motivos nuevos suben `Version` en 1; repetirlos no la sube.
   - `ARemovedLineAddedAgainKeepsItsPurchaseOrderLine`: quita `B` y la agrega con 5 × 8.000. Afirma el `SourcePurchaseOrderLineId` original y
     ningún ajuste; con 5 × 8.500, un ajuste no quitado.
   - `ANewRoundingRuleDoesNotTurnUntouchedLinesIntoAdjustments`: la fixture es en COP y ya redondea a enteros, así que arma su propio
     pedido en `USD` a 10,40 (como `ApprovedOrder` de `WholesaleApprovedTotalsEventTests`) y llama `UsePriceRounding` a enteros. Afirma vacío.
   - `AnApprovedOrderKeepsItsReasonsAndRejectsNewOnes`: aprobado, los ajustes siguen y `SetChangeReasons` lanza `ExternalOrderErrors.NotEditable`.
   - `ReasonsOnAManualOrderAreRejected`: lanza `WholesaleOrderErrors.SourceInvalid`.
2. RED: no compila. Cambio:

   ```csharp
   public sealed class OrderRequestedLine
   {
       public const int ChangeReasonMaxLength = 200;
       public OrderId OrderId { get; private set; }
       public Guid VariantId { get; private set; }
       public Guid SourcePurchaseOrderLineId { get; private set; }
       public string ProductName { get; private set; }
       public decimal Quantity { get; private set; }
       public decimal UnitPrice { get; private set; }
       public int Position { get; private set; }
       public string? ChangeReason { get; private set; }
   }

   public sealed record OrderWholesaleAdjustment(
       Guid VariantId, Guid SourcePurchaseOrderLineId, string ProductName, decimal RequestedQuantity, string? ChangeReason, bool Removed);

   public sealed record OrderChangeReasonEdit(string ProductName, string? ChangeReason);

   // En Order:
   public IReadOnlyCollection<OrderRequestedLine> RequestedLines => _requestedLines;
   public IReadOnlyList<OrderWholesaleAdjustment> WholesaleAdjustments { get; }
   public bool CaptureRequestedLines();
   public void EnsureAcceptsChangeReasons();
   public void DropSettledChangeReasons();
   public IReadOnlyList<OrderChangeReasonEdit> SetChangeReasons(
       IReadOnlyDictionary<Guid, string?> reasons, MemberId updatedBy, DateTimeOffset occurredAt);
   ```

   - `CaptureRequestedLines` devuelve `false` sin tocar nada si el pedido no está por aprobar o ya tiene líneas pedidas. Toma las líneas con
     `SourcePurchaseOrderLineId`; el nombre es `ProductName ?? ProductCode ?? string.Empty`. No sube `Version`.
   - `EnsureAcceptsChangeReasons` lanza `SourceInvalid` si el origen no es `Wholesale`.
   - `SetChangeReasons` exige origen y `EnsureEditable`, normaliza y valida **todos** los motivos antes de escribir, recorre los ajustes y
     llama `Touch` una vez si algo cambió.
   - `UsePriceRounding` redondea también `UnitPrice` de cada línea pedida. `AddItem` hace `LinkPurchaseOrderLine` con la línea pedida de esa
     variante, si la hay.

Commit: `feat(quotations): keep what the distributor requested and why each line changed (941)`

**Tarea 2. Persistencia y migración** (CA-3, CA-7)

1. Prueba, en `OrderRequestedLinesMigrationTests`: `TheMigrationOnlyAddsAnEmptyTable`. Migra hasta `AddDraftCatalogRefreshTenantIndex`, inserta un
   pedido mayorista por aprobar con una línea, migra al final. Afirma que `to_jsonb` de `orders` y `order_items` es idéntico antes y después,
   que la tabla nueva existe con sus tipos y nulabilidad, y que está vacía.
2. Prueba, en `WholesaleReasonApiTests`: `ACreatedOrderStoresWhatWasRequested`. Crea con `CreateWholesaleOrderAsync` (1 × 90.000), abre otro scope y
   lee por `IOrderRepository.FindByIdAsync`. Afirma la línea pedida, con su cantidad y su precio.
3. Cambio: `ConfigureOrderRequestedLine`, con `HasKey(OrderId, VariantId)`, los dos con `ValueGeneratedNever()` (sin eso EF puede tomar una fila
   nueva por existente), acceso por campo y `OnDelete(Cascade)`; `Include(order => order.RequestedLines)` en `WithAggregate`. Genera la migración:

   ```powershell
   dotnet ef migrations add AddOrderRequestedLines --project src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations
   ```

   El `Up` queda sólo con `CreateTable`. El `Down`, con `DropTable`.
4. Comprueba `GettingAnOrderStaysWithinItsQueryBudget`: el detalle pasa de 26 a 27 sentencias y el tope es 30. No subas el tope.

Commit: `feat(quotations): store the requested lines of wholesale orders (941)`

### Bloque 2: el contrato del pedido y el evento

**Tarea 3. `wholesaleReasons` en el guardado y la vista previa** (CA-1 a CA-4)

1. Validador, en `SaveOrderEditsValidatorTests`:
   - `AReasonOverTwoHundredCharactersPointsAtItsOwnEntry`: dos motivos, el segundo de 201. Afirma un solo error, en `WholesaleReasons[1].Reason`.
   - `AReasonIsMeasuredAfterTrimming`: 200 caracteres con espacios alrededor es válido; `null` y `""` también.
   - `ARepeatedVariantInTheReasonsIsRejected`: error en `WholesaleReasons`.
   - `ReasonsAreOptional`: `null` y `[]` son válidos.
2. Handler, en `SaveOrderEditsWholesaleReasonTests`:
   - `SavingOnlyAReasonIsAChange`: pedido con `A` ya en 6; el cuerpo trae las mismas líneas y un motivo. Afirma `Version` + 1, una entrada
     `ItemsChanged` que nombra el producto y no trae el motivo, una auditoría `quotation.order.wholesale_reason_changed` y **ningún**
     `order.edited`.
   - `RepeatingTheSameReasonsChangesNothing`: misma `Version`, sin historial ni auditoría.
   - `AQuantityChangeWithItsReasonPublishesOneEdit`: `A` de 10 a 6 con motivo. Afirma un `order.edited`, el motivo guardado y las dos auditorías.
   - `AbsentReasonsKeepTheSavedOnes`: `WholesaleReasons: null` y `A` de 6 a 4. Afirma el motivo intacto.
   - `ReasonsOnAManualOrderAre422BeforeTouchingAnything`, `Theory` con una lista y con `[]`: `order.wholesale.source_invalid`, líneas y versión
     intactas.
   - `AStaleVersionWinsOverTheReasons`: versión vieja lanza `RequestConcurrencyException` y no guarda.
3. Compositor, en `OrderResponseComposerTests`:
   - `AdjustmentsTravelWithTheRequestedQuantityAndTheRemovedLines`: `A` 10 → 6 con motivo y `B` (5) quitada sin motivo. Afirma
     `[(A, "Aceite", 10, "Sin existencias"), (B, "Aceite", 5, null)]`.
   - `AnOrderWithoutAdjustmentsCarriesAnEmptyList`: mayorista intacto y manual. Afirma lista vacía, no `null`.
4. RED: no compila. Cambio:

   ```csharp
   public sealed record WholesaleReasonRequest(Guid VariantId, string? Reason);

   public sealed record OrderWholesaleAdjustmentDto(Guid VariantId, string Name, decimal RequestedQuantity, string? Reason);

   internal static class WholesaleReasonEdits
   {
       public static Task PrepareAsync(
           Order order, IReadOnlyList<WholesaleReasonRequest>? reasons, IOrderRepository orders, Guid tenantId,
           CancellationToken cancellationToken);

       public static IReadOnlyList<OrderChangeReasonEdit> Apply(
           Order order, IReadOnlyList<WholesaleReasonRequest>? reasons, MemberId updatedBy, DateTimeOffset now);
   }
   ```

   - `SaveOrderEditsRequest.WholesaleReasons` es propiedad `init`, como `Gifts`, para que la vista previa la herede.
   - `PrepareAsync` llama `EnsureAcceptsChangeReasons` si `reasons` no es `null`; después, la captura de la tarea 4. En el guardado va tras
     comparar la versión y antes de leer comprobantes; en la vista previa, tras `IsEditable`.
   - `Apply` llama `DropSettledChangeReasons` y, si hay lista, `SetChangeReasons`. Va después de los regalos y de `PublishOrderEdited`.
   - El guardado suma los cambios a la condición de «nada cambió» y escribe historial y auditoría junto a los de las líneas. Textos:
     `Cambió el motivo del ajuste de {producto}.` y `Quitó el motivo del ajuste de {producto}.`
   - `OrderDto` y `OrderDetailResponse` ganan `WholesaleAdjustments`, de último. El comentario del DTO dice por qué viaja así: la pantalla necesita lo
     pedido para saber si una línea sigue cambiada, las quitadas ya no están en `items`, y `reason` nulo es ajuste sin motivo.
   - `ValidationErrorKeys.snapshot.txt`: `wholesaleReasons`, `wholesaleReasons[]`, `reason` y `variantId` para los dos validadores.
5. HTTP, en `WholesaleReasonApiTests` (`IClassFixture<SharedQuotationsHost>`, JSON crudo). El pedido de `CreateWholesaleOrderAsync` trae una línea de
   1 × 90.000; para quitarla se agrega otro producto en el mismo `PUT`:
   - `TheReasonIsSavedAndComesBackAfterAnotherEdit`: cantidad 3 con motivo; después cantidad 2 sin el campo. El `GET` trae
     `requestedQuantity` 1 y el motivo.
   - `ARemovedLineStaysInTheAdjustmentsWithItsReason`: el `GET` la trae en `wholesaleAdjustments` y no en `items`.
   - `ATooLongReasonIs422OnItsField`: `code` `validation.failed` y la clave literal `wholesaleReasons[0].reason` en `errors`.
   - `ReasonsOnAManualOrderAre422`: `code` `order.wholesale.source_invalid`.
   - `ThePreviewShowsTheAdjustmentsAndSavesNothing`: la vista previa los trae; el `GET` siguiente, `[]` y la misma versión.

Commit: `feat(quotations): accept and show the reason of each wholesale adjustment (941)`

**Tarea 4. Pedidos sin captura y `POST …/items`** (CA-4, CA-6)

1. Pruebas, en `WholesaleReasonApiTests`. Dejan el pedido como lo deja un pod viejo, con `DELETE FROM quotations.order_requested_lines` de ese pedido:
   - `AnOrderFromBeforeTheChangeIsCapturedOnItsFirstEdit`: `GET` trae `[]`; `PUT` a 3 con motivo; `GET` trae `requestedQuantity` 1 y el motivo.
   - `AnOrderEditedBeforeTheChangeKeepsWorkingWithoutReasons`: se edita a 3, se borra la captura, `PUT` a 5 con motivo responde 200 y
     `wholesaleAdjustments` es `[]`; aprobar responde 200.
   - `AddingARemovedLineBackThroughTheItemsRouteRestoresIt`: quita la línea con motivo, la agrega con `POST …/items` en 1 y, con un `PUT` de
     precio 90.000, queda como se pidió. Afirma `[]` y `fromPurchaseOrder` en `true`.
2. Cambio: en `PrepareAsync`, si el pedido está por aprobar y `RequestedLines` está vacía, lee `ListHistoryAsync` y captura sólo si no hay un
   `ItemsChanged`. `AddOrderItemsHandler` llama `PrepareAsync(order, null, …)` antes de agregar y `DropSettledChangeReasons` después del recálculo.
   La lectura extra ocurre sólo en un pedido sin captura.

Commit: `feat(quotations): capture the requested lines of orders created before the change (941)`

**Tarea 5. El evento de aprobación** (CA-5, CA-6)

1. Pruebas, en `OrderEventContractTests`:
   - `WholesaleApprovedCarriesTheReasonsOfFinalAndRemovedLines`: `A` 10 → 6 con «Sin existencias», `B` quitada con «Descontinuado», `C` quitada sin
     motivo y `D` agregada. Afirma `changeReason` en la línea de `A`, `null` en la de `D`, y `removedLines` con los ids de línea de `B` y `C` y
     sus motivos (`"Descontinuado"` y `null`).
   - `WholesaleApprovedWithoutAdjustmentsHasNoReasons`: `changeReason` nulo y `removedLines` `[]`.
   - `WholesaleApprovedAddsVersionOccurredAtAndLineIds` sigue verde sin cambiar sus afirmaciones.
2. Cambio: `WholesaleApprovedLineData` suma `string? ChangeReason = null`, de último;
   `WholesaleOrderEvents.RemovedLines(Order order)` devuelve `IReadOnlyList<WholesaleRemovedLineData>`, con
   `WholesaleRemovedLineData(Guid SourcePurchaseOrderLineId, string? ChangeReason)`. Los dos salen de `order.WholesaleAdjustments`. En el payload,
   `changeReason` va al final de la línea y `removedLines` al final de la raíz.

Commit: `feat(quotations): send the adjustment reasons in the wholesale approval event (941)`

### Bloque 3: la orden de compra

**Tarea 6. Compras guarda y muestra el motivo** (CA-5, CA-6, CA-7)

1. Lector, en `WholesaleOrderEventPayloadsTests`:
   - `ReadsTheReasonsOfFinalAndRemovedLines`: JSON literal. Afirma los motivos de una línea final y de una quitada.
   - `AnApprovalWithoutReasonsIsReadWithoutThem`: el JSON de `ReadsAnApprovalWithANullSourceLineId`. Afirma `null` y diccionario vacío.
   - `AReasonOfAnotherTypeIsReadAsAbsent`: `changeReason: 5` y `removedLines: "x"`. Afirma que se lee, sin motivos.
2. Dominio, en `WholesaleReconciliationTests`:
   - `TheReasonReachesTheChangedAndTheRejectedLine`: dos líneas, la primera cambiada y la segunda quitada. Afirma cada motivo en la suya, y el
     estado `Changed` y `Rejected`.
   - `AReasonForAnotherLineIsIgnored`: un id ajeno en los motivos. Afirma todas en `null`.
   - `AnAddedLineHasNoReason`.
3. `WholesaleOrderEventApplierTests.TheReasonsOfTheApprovalAreSaved` y `PurchaseOrderComposerTests.TheDetailCarriesTheChangeReasonOfEachLine`: el
   motivo en la rechazada y `null` en una línea sin cambio y en una orden externa.
4. RED: no compila. Cambio:

   ```csharp
   public bool ApplyWholesalerApproval(
       IReadOnlyList<WholesalerFinalLine> lines,
       DateTimeOffset now,
       WholesalerApprovalHeader? header = null,
       IReadOnlyDictionary<Guid, string>? removedReasons = null)

   internal void Confirm(decimal quantity, decimal? unitCost, decimal? listUnitPrice = null, string? changeReason = null)
   ```

   - `WholesalerFinalLine` y `WholesaleApprovedLine` suman `string? ChangeReason = null`, de último; `WholesaleApproval` suma
     `IReadOnlyDictionary<Guid, string>? RemovedReasons = null`. Vacío o en blanco se lee como `null`.
   - `PurchaseOrderLine.ChangeReasonMaxLength = 200`, con un comentario que nombra la constante de Quotations. La columna es
     `change_reason varchar(200) NULL`.
   - `PurchaseOrderLineDto.ChangeReason`, de último. Su comentario: lo escribió el mayorista, llega con la aprobación, y `null` es sin motivo,
     externa, sin aprobar o aprobada antes del cambio.
   - La migración, con el mismo comando y el contexto `PurchasesDbContext`: `AddPurchaseOrderLineChangeReason`. El `Up`, sólo `AddColumn`.

Commit: `feat(purchases): show why the wholesaler changed or removed a line (941)`

**Tarea 7. Punta a punta, regla y README** (CA-5)

1. Pruebas, en `WholesaleOrderEventsTests`; `EditWholesaleOrderAsync` acepta motivos opcionales sin romper a quienes ya lo llaman:
   - `TheDistributorReadsWhyEachLineChanged`: `A` 2 → 3 con «Venía en caja de 3», `B` quitada con «Descontinuado» y `C` agregada. Aprueba, procesa y
     lee la orden. Afirma los motivos en `A` y `B`, `null` en `C`, y los estados `Changed`, `Rejected` y `Added`.
   - `ALineRemovedAndAddedBackConfirmsTheOriginalLine`: quita `B`, la vuelve a agregar igual y aprueba. Afirma `B` `Unchanged`, sin motivo y
     ninguna `Added`.
2. `.claude/rules/mayorista-compras.md`, una entrada: qué guarda `order_requested_lines`, que «ajustada» se calcula y no se guarda, cuándo se
   captura un pedido viejo, que todo lector del motivo pasa por `WholesaleAdjustments`, y que la limpieza va al final del guardado y no dentro
   de los mutadores.
3. `README.md`: los campos nuevos junto a «Disponible por línea» y «Aprobar».
4. GREEN del bloque: `Modules.Quotations.UnitTests`, `Modules.Purchases.UnitTests` y `ArchitectureTests` completos, y las clases de integración nuevas o
   tocadas (`WholesaleReasonApiTests`, `OrderRequestedLinesMigrationTests`, `WholesaleOrderEventsTests`).

Commits: `test(purchases): cover the adjustment reasons end to end (941)` y `docs(quotations): document the wholesale adjustment reasons (941)`

### Cobertura

| Criterio | Tareas |
| --- | --- |
| CA-1 | 1, `TheReasonIsTrimmedAndBlankMeansNone` y `AReasonOverTwoHundredCharactersIsRejected`; 3, el validador y `ATooLongReasonIs422OnItsField` |
| CA-2 | 1, `AChangedQuantityAChangedPriceAndARemovedLineAreAdjustments` y `AReasonForALineThatIsNotAnAdjustmentIsIgnored` |
| CA-3 | 1, `TheReasonAndTheRequestedQuantitySurviveSeveralEdits`; 3, `TheReasonIsSavedAndComesBackAfterAnotherEdit` |
| CA-4 | 1, `ALineBackToWhatWasRequestedLosesItsReason`; 4, `AddingARemovedLineBackThroughTheItemsRouteRestoresIt` |
| CA-5 | 5, `WholesaleApprovedCarriesTheReasonsOfFinalAndRemovedLines`; 6, `TheReasonReachesTheChangedAndTheRejectedLine`; 7, las dos |
| CA-6 | 4, las dos primeras; 6, `AnApprovalWithoutReasonsIsReadWithoutThem` |
| CA-7 | 2, `TheMigrationOnlyAddsAnEmptyTable`; 6, el `Up` sólo con `AddColumn` |

## Atajos prohibidos

Ninguno está aprobado en la tarjeta. Los que ésta tienta:

- Guardar el motivo en `order_items`: pierde el de las quitadas, que es la mitad de la tarjeta.
- Tomar como pedida la cantidad actual de un pedido que ya se editó: el distribuidor leería una cantidad que no pidió.
- Un `UPDATE` o un relleno en la migración, o un `NOT NULL` con valor por defecto en `purchase_order_lines`.
- Leer `change_reason` directo de la fila, sin pasar por `WholesaleAdjustments`: mostraría el motivo de una línea que ya volvió a lo pedido.
- Truncar en silencio un motivo largo, o validar el tope sólo en la base, que sale como 500.
- Poner el error del tope en `wholesaleReasons`, sin la posición: la pantalla no sabría qué línea marcar.
- Ignorar `wholesaleReasons` en un pedido manual en vez de responder 422.
- Publicar `quotations.order.edited.v1` por un motivo, o copiar el motivo al historial, a la auditoría o a un log.
- Emparejar los motivos de las quitadas por variante o por código en Compras: la clave es el id de la línea.
- Exigir los campos nuevos al leer el evento: uno publicado antes del cambio quedaría marcado como roto y la orden, sin confirmar.
- Subir `OrderDetailBudget` si la prueba se pone roja: sería una lectura de más, no el `Include`.
- Afirmar el ajuste esperado con `order.WholesaleAdjustments`: los esperados son literales.

## Lo que queda al criterio del implementador

- Los nombres de los métodos privados y de los parámetros, y el orden de las pruebas dentro de cada tarea.
- Cómo se arman los `Theory`, sin perder ningún caso.
- Cómo recibe los motivos `EditWholesaleOrderAsync`, mientras las llamadas actuales no cambien.
- La redacción de los comentarios, la regla y el README, en español y tuteando.

No queda a su criterio: los nombres y tipos del contrato, qué es una línea ajustada, cuándo se captura lo pedido, los campos del evento, las
migraciones ni las decisiones de «Diseño».
