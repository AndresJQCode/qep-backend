# Anular un pedido anula su cotización de origen

Tarjeta `[backend]` de Lulo CRM: <https://trello.com/c/iKzOnmia>. Rama `feature/cancel-order-voids-quotation`, desde `develop`
`9400fbd8e`. Rebanada 1 de 7 de la necesidad <https://trello.com/c/KQ8sv9Sn>.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> **Qué y por qué.** El owner decidió que cotizaciones y pedidos nunca se eliminan, sólo se anulan, y que «si se anula un pedido, se
> anula la cotización». Hoy `CancelOrderHandler` (`Modules.Quotations.Application/CancelOrder.cs`) no toca la cotización, que queda
> `Converted`, y `Quotation.Void` (`Quotation.cs:1266`) exige `EnsureEditable` (sólo Draft/Sent), así que una convertida no se puede
> anular. Necesidad: https://trello.com/c/KQ8sv9Sn. Rebanada 1 de 7.
>
> **Contrato aprobado por el owner (2026-12-07):**
> - Rutas: `POST /api/v1/tenants/{tenantId}/orders/{orderId}/cancel`, permiso `quotations.order.cancel` — ya existe, cambia: si el
>   pedido tiene `quotationId`, en la misma unidad de trabajo la cotización pasa a `Voided` por un camino de dominio nuevo que acepta
>   `Converted` (y `Sent`, por las convertidas antes de 2026-09-13 sin backfill). Respuesta `OrderResponse`, igual.
> - Aplica a toda anulación de un pedido con cotización: la manual, `CancelFromPlatform` y la cancelación mayorista.
> - Historial de la cotización: entrada `Voided` con detalle «Anulada: se anuló el pedido {número}.» (o un valor nuevo de
>   `QuotationHistoryEventType` al final, guardado como texto; decide el spec).
> - Campos: ninguno nuevo. `GET` de la cotización muestra `status: "Voided"`.
> - Errores: los de hoy (`order.order.*`). Si la cotización ya estaba `Voided`, no falla.
> - Lo que no cambia: pedidos sin cotización; eventos `quotations.order.cancelled.v1` y `wholesale-cancelled.v1`; no se toca lo
>   anulado antes (sin backfill).

**Criterios de aceptación** (copiados de la tarjeta):

1. Anular un pedido con cotización `Converted` deja la cotización `Voided` con su entrada de historial.
2. Anular un pedido sin cotización (Manual, Shopify, Store) funciona igual que hoy.
3. Si la anulación del pedido falla (p. ej. `order.order.already_invoiced`), la cotización no cambia.

**Fuera de esta rebanada:** el copy del diálogo (frontend, misma rebanada).

**Decisiones pendientes del owner:** ninguna.

Prototipo: no hay.

Necesidad: https://trello.com/c/KQ8sv9Sn

Esta decisión del owner **reemplaza** la «decisión 3» del spec 2026-09-16 (anular un pedido no toca la cotización), que hoy amarra
`OrderCancelAndInvoiceApiTests.CancelAPendingOrderReturnsItCancelledWithWhoWhenAndWhy` (afirma `"Converted"`). Esa prueba cambia en el
paso 5.

## 2. Diseño

### 2.1 Lo verificado en el código

- **Caminos que anulan un pedido** (todos en `Modules.Quotations.Application`):
  1. `CancelOrderHandler.HandleAsync` (`CancelOrder.cs`) → `Order.Cancel`. Lo usa `POST …/orders/{orderId}/cancel`
     (`OrderEndpoints.cs:82`, `:606`). Anula pedidos de cualquier origen, también `Wholesale` (el mayorista anula el suyo).
  2. `ExternalOrderService.CancelAsync` (`IExternalOrderWriter.cs:714`) → `Order.CancelFromPlatform`. Lo llama sólo
     `ShopifyOrderWriter` (`src/Bootstrapper/ShopifyOrderWriter.cs:90`).
  3. `WholesaleOrderGateway.CancelByBuyerAsync` (`IWholesaleOrderGateway.cs:229`) → `Order.CancelByWholesaleBuyer`. Lo llama
     `PurchasesWholesaleOrderIntake` (`src/Bootstrapper/PurchasesWholesaleOrderIntake.cs:112`) cuando el distribuidor anula su orden.
  4. `BuyerOrderGateway.CancelAndSaveAsync` (`IBuyerOrderGateway.cs:222`) → `Order.CancelByBuyer`: el comprador de la tienda
     (`POST /orders/{orderId}/cancel` de `PublicBuyerEndpoints.cs:169`).

  No hay otro: `grep` de `.Cancel(`, `CancelFromPlatform`, `CancelByBuyer` y `PublishOrderCancelled(` en `src/` da sólo esos cuatro.
- **Qué pedidos tienen `QuotationId`:** sólo los que crea `Order.FromQuotation` (`Order.cs:558`, `OrderSource.Quotation`). El otro
  constructor (`Order.cs:844`, Manual/Shopify/Store/Wholesale) pasa `null`. Así que hoy sólo el camino 1 llega con cotización; en los
  caminos 2, 3 y 4 el cableado es la regla del contrato («toda anulación»), y no se puede ejercitar de punta a punta.
- **La cotización siempre existe:** `orders.quotation_id` tiene FK a `quotations` con `OnDelete(Restrict)`
  (`QuotationsDbContext.cs:959-961`) y es 1:1 (`IX_orders_quotation`, `:913-916`).
- **Estados posibles de la cotización de un pedido:** `Converted` (desde 2026-09-13), `Sent` (convertidas antes, sin backfill:
  `QuotationStatus.cs:13-14`), y `Expired` si una de esas `Sent` venció después (`QuotationExpirationProcessor.cs:43-44` filtra por
  `Sent` y vigencia, sin mirar si tiene pedido). `Voided` sólo si ya la anuló esta misma regla. `Draft` no debería darse (convertir la
  saca del borrador), pero el código no lo impide en datos viejos.
- **Concurrencia:** `Quotation.Version` y `Order.Version` son token de concurrencia. Las dos mutaciones van en el mismo
  `SaveChangesAsync` del mismo `QuotationsDbContext` (el mismo patrón que `ConvertQuotationToOrderHandler`, que muta cotización y crea
  pedido en una unidad de trabajo): un conflicto en cualquiera de las dos deshace ambas. Una convertida es de sólo lectura, así que en
  la práctica sólo choca con otra anulación del mismo pedido, que ya frena la versión del pedido.
- **PDF de la cotización:** subir `Version` la marca como desactualizada (`QuotationPdf.IsStaleFor`); no se regenera nada aquí.
- **Auditoría:** anular a mano publica `quotation.quotation.voided` (`VoidQuotation.cs:50`). Se reutiliza la misma acción.
- **Eventos:** `IQuotationLifecycleEventPublisher` no tiene evento de cotización anulada y Pipeline no escucha ninguno; el contrato
  dice que los eventos no cambian, así que no se publica nada nuevo.

### 2.2 Piezas

1. **Dominio** (`Modules.Quotations.Domain/Quotation.cs`): método nuevo
   `public bool VoidForCancelledOrder(MemberId? voidedBy, DateTimeOffset occurredAt)`.
   - `Converted` o `Sent` → pasa a `Voided`, `UpdatedAt = occurredAt`, `UpdatedBy = voidedBy` sólo si no es `null` (mismo criterio que
     `Expire`: sin persona detrás no se pisa el último editor humano), `Version++`, devuelve `true`.
   - `Voided` → no hace nada y devuelve `false` (el contrato: «si ya estaba `Voided`, no falla»).
   - `Expired` o `Draft` → no hace nada y devuelve `false`. Ver §2.4: fuera del contrato, y lanzar ahí sería un error nuevo que frena
     la anulación del pedido.
   - Patrón: método de transición que devuelve `bool` sin lanzar cuando no aplica, como `Order.ArchiveIfSettled` (`Order.cs:1714`) y
     `Order.CancelByWholesaleBuyer` (`Order.cs:1816`). `Void` (manual) **no cambia**: sigue exigiendo `EnsureEditable` y
     `VoidRejectsAConvertedQuotation` sigue verde.
2. **Texto del historial** (`Modules.Quotations.Application/QuotationChangeSummary.cs`):
   `public static string VoidedByOrderCancellation(string orderNumber) => Trim($"Anulada: se anuló el pedido {orderNumber}.");`, al
   lado de `ConvertedToOrder`.
3. **Tipo de evento del historial:** se reutiliza `QuotationHistoryEventType.Voided`; **no** se agrega un valor. El frontend ya
   traduce `Voided`, y el detalle dice el motivo; un valor nuevo obligaría a tocar el diccionario del frontend sin que la pantalla gane
   nada que el detalle no dé.
4. **Paso compartido de aplicación** (`Modules.Quotations.Application/OriginQuotationVoiding.cs`, nuevo, `internal static`):
   carga la cotización del pedido, la anula por el camino de dominio, escribe el historial y audita, sin guardar (guarda quien llama).
   Firma:

   ```csharp
   internal static class OriginQuotationVoiding
   {
       public const string AuditAction = "quotation.quotation.voided";

       /// <summary>Si el pedido nació de una cotización, la anula en la misma unidad de trabajo (decisión del owner 2026-12-07). No
       /// guarda. Devuelve true si la anuló; false si el pedido no tiene cotización o la cotización no cambió.
       /// <paramref name="auditActorId"/> null audita como integración.</summary>
       public static async Task<bool> ApplyAsync(
           IQuotationRepository quotations,
           IQuotationAuditPublisher auditPublisher,
           Guid tenantId,
           Order order,
           MemberId? voidedBy,
           Guid? auditActorId,
           DateTimeOffset now,
           CancellationToken cancellationToken);
   }
   ```

   - `order.QuotationId is null` → `false`, sin consultar el repositorio.
   - `quotations.FindAsync(tenantId, order.QuotationId.Value, …)` nulo → `InvalidOperationException` (la FK `Restrict` lo hace
     imposible; precedente: `WholesaleOrderGateway`, «The external key was taken, but no committed order carries it.»).
   - `quotation.VoidForCancelledOrder(voidedBy, now)` en `false` → devuelve `false` sin historial ni auditoría.
   - En `true`: `quotations.AddHistoryEntry(QuotationHistoryEntry.Create(QuotationHistoryEntryId.New(), quotation.Id,
     QuotationHistoryEventType.Voided, voidedBy, QuotationChangeSummary.VoidedByOrderCancellation(order.OrderNumber), now))` y la
     auditoría: `auditActorId is { } actor ? auditPublisher.Publish(tenantId, actor, AuditAction, quotation.Id.ToString(), "success",
     now) : auditPublisher.PublishByIntegration(tenantId, AuditAction, quotation.Id.ToString(), "success", now)`.
   - `VoidQuotationHandler` pasa a usar `OriginQuotationVoiding.AuditAction` en vez del literal (mismo valor).
   - Patrón: `OrderAutoArchive` (`OrderAutoArchive.cs`), paso compartido `internal static` que varios casos de uso llaman antes de su
     propio `SaveChangesAsync`, con la variante de actor de auditoría por parámetro.
5. **Los cuatro caminos** llaman `OriginQuotationVoiding.ApplyAsync` **después** de que el dominio del pedido aceptó la anulación y
   **antes** del `SaveChangesAsync`, con el actor de cada uno:

   | Camino | `voidedBy` | `auditActorId` |
   |---|---|---|
   | `CancelOrderHandler` | `cancelledBy` (membresía de quien actúa) | `executionContext.SubjectId` |
   | `ExternalOrderService.CancelAsync` | `by` (la membresía que manda Shopify) | `null` (integración, como su propia auditoría) |
   | `WholesaleOrderGateway.CancelByBuyerAsync` | `null` | `Guid.Empty` (como su propia auditoría, D-22) |
   | `BuyerOrderGateway.CancelAndSaveAsync` | `null` | `null` (integración, como su propia auditoría) |

   Cada clase recibe `IQuotationRepository` por constructor (ya registrado en DI; `ConvertQuotationToOrderHandler` lo usa junto con
   `IOrderRepository` en la misma unidad de trabajo).

   Como el dominio del pedido lanza antes (facturado, ya anulado, archivado, preparado, motivo) y el chequeo de factura de Siigo
   (`HasOpenInvoiceAsync`) va antes del dominio, una anulación que falla nunca llega a tocar la cotización (criterio 3), y lo que
   sí se tocó en memoria no se guarda porque la excepción corta antes del `SaveChangesAsync`.

### 2.3 Alternativas descartadas

- **Camino corto: relajar `Quotation.Void` para que acepte `Converted`.** Abre la anulación manual de una convertida
  (`POST …/quotations/{id}/void`) y deja una cotización `Voided` con su pedido vivo; rompe `VoidRejectsAConvertedQuotation`, que es
  regla vigente.
- **Anular la cotización en un consumidor de `quotations.order.cancelled.v1`.** Otra transacción: el contrato pide la misma unidad de
  trabajo, y el criterio 3 dejaría de ser atómico.
- **Mover la regla al agregado `Order`.** `Order` no carga la cotización (referencia blanda por id); hacerlo sería acoplar dos
  agregados en el dominio.
- **Repetir las cinco líneas (buscar, anular, historial, auditar) en cada camino.** Cuatro copias que divergen; el repo extrae este tipo
  de paso (`OrderAutoArchive`, `OrderStateAction`).
- **Cablear sólo `CancelOrderHandler`**, porque hoy sólo ahí llega un pedido con cotización. El contrato aprobado nombra los otros
  caminos; dejarlos fuera es desviarse del contrato.
- **Valor nuevo `VoidedByOrder` en `QuotationHistoryEventType`.** Ver §2.2 punto 3.

### 2.4 Lo que el contrato no nombra y este spec decide

- **Cotización `Expired` o `Draft` con pedido** (datos anteriores a 2026-09-13): la anulación del pedido sigue y la cotización **no se
  toca** (sin historial ni auditoría). El contrato acepta sólo `Converted` y `Sent`, y dice que los errores son «los de hoy»; lanzar ahí
  sería un error nuevo. Se registra en el comentario de cierre para que el owner lo vea en «Code Review».

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| `Quotation.VoidForCancelledOrder` | `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs` (`ArchiveIfSettled`, `CancelByWholesaleBuyer`) y `Quotation.cs` (`Expire`, para `UpdatedBy` sin persona) |
| `QuotationChangeSummary.VoidedByOrderCancellation` | `src/Modules/Quotations/Modules.Quotations.Application/QuotationChangeSummary.cs` (`ConvertedToOrder`) |
| `OriginQuotationVoiding` | `src/Modules/Quotations/Modules.Quotations.Application/OrderAutoArchive.cs` |
| Historial y auditoría de la anulación | `src/Modules/Quotations/Modules.Quotations.Application/VoidQuotation.cs` |
| Dos agregados en una unidad de trabajo | `src/Modules/Quotations/Modules.Quotations.Application/ConvertQuotationToOrder.cs` |
| Pruebas de dominio | `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationTests.cs` (`VoidRejectsAConvertedQuotation`, `MoveTo`) |
| Pruebas del paso compartido y del handler con dobles | `tests/Modules/Quotations/Modules.Quotations.UnitTests/MarkQuotationSentHandlerTests.cs` y `WholesaleOrderEditsTests.cs` (`CancellingAWholesaleOrderPublishesWholesaleCancelled`); dobles en `QuotationsTestDoubles.cs` (`StubQuotationRepository`, `RecordingQuotationAuditPublisher`) y `ExportTestDoubles.cs` (`CountingQuotationsUnitOfWork`) |
| Prueba de integración | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderCancelAndInvoiceApiTests.cs`; historial por `GET …/history` como `QuotationMarkSentApiTests.HistoryAsync`; pedido manual como `BilledCustomerFieldsApiTests.CreateManualOrderAsync` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; la autoridad es el código; commits con `Session:` y
  `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones del backend: «Auditoría y outbox en la misma transacción» (la auditoría de la cotización va en el mismo
  `SaveChangesAsync`); «Aislamiento de tenant, doble capa» (`FindAsync` recibe `tenantId`); ningún status HTTP a mano.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador corre unitarias e integración filtrada por nombre, nunca el gate.
- `.claude/rules/quotations-pos-catalog.md`: «El payload de los eventos de Quotations es contrato con Pipeline» (no se toca
  `PublishOrderCancelled` ni su payload); «Un pedido tiene datos propios y puede no tener cotización» (convertir copia; la cotización
  `Converted` queda congelada: este cambio no la edita, sólo cambia su estado).
- `.claude/rules/pipeline.md`: Pipeline sigue reabriendo el negocio por `quotations.order.cancelled.v1`; nada nuevo le llega.
- `.claude/rules/mayorista-compras.md` y `.claude/rules/shopify.md`: sus caminos de anulación conservan su auditoría y sus eventos tal
  cual; sólo se les suma la llamada.
- `.claude/rules/siigo.md`: la guarda de factura abierta (`HasOpenInvoiceAsync`) sigue antes de todo.
- `.claude/rules/sql-entre-modulos.md`: ningún SQL crudo de otro módulo lee `quotations.quotations.status` (verificado); no aplica
  cambio ahí.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.23.0/docs/atajos.md`: la regla del camino largo.

## 5. Archivos

Producción:

- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` — modificar: `VoidForCancelledOrder`.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationChangeSummary.cs` — modificar: `VoidedByOrderCancellation`.
- `src/Modules/Quotations/Modules.Quotations.Application/OriginQuotationVoiding.cs` — crear: el paso compartido.
- `src/Modules/Quotations/Modules.Quotations.Application/CancelOrder.cs` — modificar: inyecta `IQuotationRepository`, llama el paso;
  el `<summary>` deja de decir que no toca la cotización.
- `src/Modules/Quotations/Modules.Quotations.Application/IExternalOrderWriter.cs` — modificar: `ExternalOrderService` inyecta
  `IQuotationRepository` y `CancelAsync` llama el paso.
- `src/Modules/Quotations/Modules.Quotations.Application/IWholesaleOrderGateway.cs` — modificar: `WholesaleOrderGateway` inyecta
  `IQuotationRepository` y `CancelByBuyerAsync` llama el paso.
- `src/Modules/Quotations/Modules.Quotations.Application/IBuyerOrderGateway.cs` — modificar: `BuyerOrderGateway` inyecta
  `IQuotationRepository` y `CancelAndSaveAsync` llama el paso.
- `src/Modules/Quotations/Modules.Quotations.Application/VoidQuotation.cs` — modificar: usa `OriginQuotationVoiding.AuditAction`.

Pruebas:

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationTests.cs` — modificar: pruebas de `VoidForCancelledOrder`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationChangeSummaryTests.cs` — modificar: el texto nuevo.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OriginQuotationVoidingTests.cs` — crear: el paso compartido.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/CancelOrderVoidsQuotationTests.cs` — crear: `CancelOrderHandler` con
  cotización (éxito y fallos).
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/WholesaleOrderEditsTests.cs` — modificar: el constructor de
  `CancelOrderHandler` recibe el repositorio de cotizaciones.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/WholesaleOrderGatewayTests.cs` — modificar: el constructor de
  `WholesaleOrderGateway` recibe el repositorio de cotizaciones.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/BuyerOrderGatewayTests.cs` — modificar: su ayudante `Gateway(...)` construye
  `BuyerOrderGateway` con `new(...)` (línea 96) y recibe el repositorio de cotizaciones.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderStockEventsTests.cs` — modificar: su ayudante `ExternalWriter(...)`
  construye `ExternalOrderService` con `new(...)` (línea 156) y recibe el repositorio de cotizaciones.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/WholesaleCrossTenantGuardTests.cs` — modificar: su ayudante `Gateway(...)`
  construye `WholesaleOrderGateway` con `new(...)` (líneas 17-25) y recibe el repositorio de cotizaciones.

Sin cambio: `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ExternalOrderServiceTests.cs` (líneas 417 y 849) construye
`ExternalOrderService` con `ActivatorUtilities.CreateInstance`, que resuelve `IQuotationRepository` del contenedor. Ningún otro sitio de
la solución construye por constructor `CancelOrderHandler`, `ExternalOrderService`, `WholesaleOrderGateway` ni `BuyerOrderGateway`
(verificado con búsqueda en `src/` y `tests/`).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderCancelAndInvoiceApiTests.cs` — modificar: la cotización queda
  `Voided` con su historial y auditoría; la facturada no cambia; el pedido manual se anula igual.

No hay migración: `status` y `event_type` ya se guardan como texto y los valores existen.

## 6. Pasos

Un bloque, un implementador; cada paso con su commit. RED de compilación con la salida del build; la integración corre en GREEN,
filtrada por nombre.

**Paso 1. Dominio: `VoidForCancelledOrder`.** Pruebas primero, en `QuotationTests.cs` (con `ConvertibleSentQuotation()` y `MoveTo`):

- `VoidForCancelledOrderVoidsAConvertedQuotation`: convertida → devuelve `true`, `Status == Voided`, `Version` sube 1, `UpdatedBy` es el
  miembro pasado, `UpdatedAt` el instante pasado.
- `VoidForCancelledOrderVoidsALegacySentQuotation`: una `Sent` (convertida antes de 2026-09-13) → `true` y `Voided`.
- `VoidForCancelledOrderWithoutMemberKeepsTheLastEditor`: convertida, `voidedBy: null` → `Voided` y `UpdatedBy` igual al de antes.
- `VoidForCancelledOrderIsANoOpOnAVoidedQuotation`: `Sent` → `VoidForCancelledOrder` → otra vez: la segunda devuelve `false` y
  `Version` no cambia.
- `VoidForCancelledOrderLeavesAnExpiredQuotationAlone` y `VoidForCancelledOrderLeavesADraftAlone`: devuelven `false`, estado y
  `Version` iguales.
- `VoidRejectsAConvertedQuotation` (existente) sigue verde sin tocarla.

RED: el build falla por el método que no existe. GREEN: el método de §2.2.1.

**Paso 2. Texto del historial.** Prueba primero en `QuotationChangeSummaryTests.cs`:
`VoidedByOrderCancellationNamesTheOrder`: `VoidedByOrderCancellation("PED-2026-0007")` es exactamente
`"Anulada: se anuló el pedido PED-2026-0007."`. RED de compilación; GREEN con el método.

**Paso 3. Paso compartido `OriginQuotationVoiding`.** Pruebas primero, en `OriginQuotationVoidingTests.cs`, con `StubQuotationRepository`
y `RecordingQuotationAuditPublisher`, y un pedido hecho con `Order.FromQuotation` sobre una cotización convertida (como
`OrderTests.cs:179`):

- `ApplyVoidsTheOriginQuotationAndRecordsHistoryAndAudit`: devuelve `true`; cotización `Voided`; una entrada de historial con
  `EventType == Voided`, `MemberId` = el miembro, `Details == "Anulada: se anuló el pedido {order.OrderNumber}."`; auditoría
  `("quotation.quotation.voided", actor)` en `Entries`.
- `ApplyWithoutAuditActorAuditsAsIntegration`: `auditActorId: null` → la acción está en `Actions` y **no** en `Entries` (no pasó por
  `Publish`).
- `ApplyDoesNothingForAnOrderWithoutQuotation`: pedido manual (`Order` sin cotización, como `WholesaleOrderEditsTests.Manual`) →
  `false`, sin historial ni auditoría, y la cotización del stub no cambió.
- `ApplyOnAnAlreadyVoidedQuotationWritesNothing`: cotización ya anulada por `VoidForCancelledOrder` → `false`, sin historial ni auditoría.
- `ApplyLeavesAnExpiredQuotationWithoutHistory`: `Sent` vencida con `Expire` → `false`, sigue `Expired`, sin historial.

RED de compilación; GREEN con la clase de §2.2.4. En el mismo commit, `VoidQuotationHandler` usa `OriginQuotationVoiding.AuditAction`
(las pruebas de `QuotationSendVoidApiTests` que afirman `"quotation.quotation.voided"` no cambian).

**Paso 4. `CancelOrderHandler` y los otros tres caminos.** Pruebas primero, en `CancelOrderVoidsQuotationTests.cs`, construyendo el
handler como `WholesaleOrderEditsTests` y con `CountingQuotationsUnitOfWork`:

- `CancellingAConvertedOrderVoidsItsQuotationInTheSameSave`: pedido `FromQuotation` → el pedido queda `Cancelled`, la cotización
  `Voided` con su entrada de historial, auditorías `quotation.order.cancelled` y `quotation.quotation.voided`, y `Saves == 1`.
- `CancellingAnInvoicedOrderLeavesTheQuotationConverted`: pedido pagado y facturado → lanza `order.order.already_invoiced`; la
  cotización sigue `Converted`, `Version` igual, sin historial, `Saves == 0`. (Criterio 3.)
- `CancellingWithAnOpenExternalInvoiceLeavesTheQuotationConverted`: `IExternalInvoiceStatus` que responde `true` → lanza
  `ResourceConflictException` con `OrderStateErrors.ExternalInvoicePending`; la cotización sigue `Converted`. (Criterio 3.)
- `CancellingAManualOrderDoesNotTouchQuotations`: pedido manual → `Cancelled`, sin historial de cotización ni auditoría
  `quotation.quotation.voided`. (Criterio 2.)

RED de compilación (el constructor no recibe `IQuotationRepository`). GREEN: inyectar `IQuotationRepository` en `CancelOrderHandler`,
llamar `OriginQuotationVoiding.ApplyAsync(quotationRepository, auditPublisher, command.TenantId, order, cancelledBy,
executionContext.SubjectId, now, cancellationToken)` después de los eventos y antes de `SaveChangesAsync`; actualizar el `<summary>`.
Actualizar los constructores en `WholesaleOrderEditsTests.cs` (con `new StubQuotationRepository(...)` o un doble que nunca se consulta).

En el mismo paso, cablear `ExternalOrderService.CancelAsync`, `WholesaleOrderGateway.CancelByBuyerAsync` y
`BuyerOrderGateway.CancelAndSaveAsync` con los actores de la tabla de §2.2.5 (`ExternalOrderService`: `voidedBy: by`,
`auditActorId: null`; `WholesaleOrderGateway`: `voidedBy: null`, `auditActorId: Guid.Empty`), y ajustar los constructores en
`WholesaleOrderGatewayTests.cs`, `BuyerOrderGatewayTests.cs`, `OrderStockEventsTests.cs` y `WholesaleCrossTenantGuardTests.cs`. Sus pruebas de hoy son la prueba del criterio 2 en esos orígenes, y
deben seguir verdes sin cambiar lo que afirman: `WholesaleOrderGatewayTests` y `BuyerOrderGatewayTests` (unitarias), y filtradas por nombre las de anulación de `ExternalOrderServiceTests` y
`StoreOrderGatewayTests` (`--filter "FullyQualifiedName~ExternalOrderServiceTests&FullyQualifiedName~Cancel"` y el equivalente para
`StoreOrderGatewayTests`).

**Paso 5. Integración por HTTP.** En `OrderCancelAndInvoiceApiTests.cs`:

- Modificar `CancelAPendingOrderReturnsItCancelledWithWhoWhenAndWhy`: la cotización ahora es `"Voided"` (y el comentario de arriba deja
  de citar la «decisión 3»: la reemplaza la decisión del owner del 2026-12-07).
- Nueva `CancelAConvertedOrderVoidsItsQuotationWithAHistoryEntry`: convertir, anular → `GET …/quotations/{id}` con `status: "Voided"`;
  `GET …/quotations/{id}/history` trae una entrada `eventType: "Voided"` con `details == $"Anulada: se anuló el pedido
  {order.OrderNumber}."` y `memberId` no nulo; en el outbox hay `platform.audit.recorded.v1` con acción `quotation.quotation.voided` y
  entidad = id de la cotización; sigue habiendo exactamente un `quotations.order.cancelled.v1`. (Criterio 1.)
- Modificar `InvoiceAndRevertRejectTheWrongStateWithTheirDomainCodes`: al final, la cotización sigue `"Converted"` y su historial no
  tiene entrada `Voided`. (Criterio 3.)
- Nueva `CancelAManualOrderWorksAsBeforeWithoutQuotation`: pedido manual (como `BilledCustomerFieldsApiTests.CreateManualOrderAsync`),
  anular → 200 `Cancelled` con su motivo y `quotationId` nulo. (Criterio 2.)

Correr filtrado: `--filter "FullyQualifiedName~OrderCancelAndInvoiceApiTests"` (una clase; sin otra corrida de integración en la
máquina). Si algo de estas pruebas ya pasa en RED por el orden, se dice en el reporte.

**Paso 6. Cierre del bloque.** Unitarias de `Modules.Quotations.UnitTests` completas y `ArchitectureTests` (no debe cambiar nada).
Reporte con RED y GREEN literales de cada paso.

## 7. Atajos prohibidos

- Relajar `EnsureEditable` o `Quotation.Void` para que acepte `Converted` (abre la anulación manual de una convertida).
- Cambiar `Status` de la cotización desde Application o con SQL crudo en vez del método de dominio.
- Copiar las líneas de buscar/anular/historial/auditar en cada camino en vez del paso compartido.
- Un segundo `SaveChangesAsync` o una transacción aparte para la cotización: rompe el criterio 3.
- Anular la cotización antes de `order.Cancel…` (si el pedido falla, la cotización quedaría tocada en memoria y otra llamada del
  scope podría guardarla).
- Lanzar en `Expired`/`Draft`/`Voided`: el contrato no admite errores nuevos.
- Publicar un evento nuevo o tocar el payload de `quotations.order.cancelled.v1` / `wholesale-cancelled.v1`.
- Agregar un valor a `QuotationHistoryEventType` (ya decidido: se reutiliza `Voided`).
- Backfill de pedidos anulados antes (el contrato lo excluye).
- Borrar o debilitar `VoidRejectsAConvertedQuotation`, o dejar la prueba de integración que afirmaba `"Converted"` comentada en vez de
  corregirla.
- Correr el gate (`test-feature.ps1`) o la clase completa de otro módulo.

## 8. Lo que queda al criterio del implementador

- Los nombres de variables y el orden exacto de los `using`.
- Si el doble para «el repositorio de cotizaciones que no se consulta» es `StubQuotationRepository` con una cotización cualquiera o un
  doble nuevo que lance si lo llaman (preferible para `ApplyDoesNothingForAnOrderWithoutQuotation`), dentro de `QuotationsTestDoubles.cs`.
- Cómo arma en las pruebas unitarias un pedido facturado y uno manual, reutilizando los ayudantes que ya existen en `OrderTests.cs`,
  `OrderStatusAxesTests.cs` y `WholesaleOrderEditsTests.cs`.
- El texto de los comentarios `///`, siempre en español tuteando y citando la decisión del owner del 2026-12-07.
