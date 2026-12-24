# Totales que no caben en la columna y cuatro avisos de facturación de proyectos (753)

Tarjeta: https://trello.com/c/45gukbXt (viene de https://trello.com/c/DsI78BmF). Rutas cortas: `Q` = `src/Modules/Quotations/Modules.Quotations`,
`TQ` = `tests/Modules/Quotations/Modules.Quotations`, `I` = `src/Modules/Invoicing/Modules.Invoicing`,
`TI` = `tests/Modules/Invoicing/Modules.Invoicing`, `P` = `src/Modules/Projects/Modules.Projects`, `TP` = `tests/Modules/Projects/Modules.Projects`.

## 1. Qué y por qué

Pedido literal:

> 753 - [backend] Deuda: el total de una cotización o un pedido que no cabe en la columna responde 500, y cuatro avisos de facturación de
> proyectos por verificar

Pendientes de la tarjeta:

1. Guardar una cotización cuyo total no cabe en `numeric(14,2)` responde 500 (visto con un envío de 999.999.999.999 COP y un producto de
   100.000 COP). Falta ver cantidades y precios grandes, y los pedidos.
2. Ver si el precio de envío de la tienda (`shippingPrice`) necesita el tope `ShippingDetails.MaxFreightAmount`.
3. Verificar cuatro avisos de `/code-review` sobre facturación de proyectos. Pueden ser falsos.

Criterios de aceptación, literales:

- **CA-1.** Un total que no cabe responde un 422 con un código o campo claro, en cotizaciones y pedidos, con prueba; nunca un 500.
- **CA-2.** El precio de envío de la tienda tiene un tope comprobado con prueba, o queda explicado por qué no lo necesita, y el comentario dice lo
  cierto.
- **CA-3.** Cada aviso queda corregido con una prueba que lo reproduce, o descartado con su evidencia en el código.

Necesidad: ninguna.
Prototipo: ninguno.
Evidencia: ninguna.

## 2. Diseño

### 2.1 Lo verificado: las columnas

`Q.Infrastructure/Persistence/QuotationsDbContext.cs`. El mayor valor de `numeric(14,2)` es 999.999.999.999,99 y el de `numeric(10,2)`, 99.999.999,99.

| Tabla | Columnas | Precisión |
| --- | --- | --- |
| `quotations`, `orders` | `subtotal`, `tax_amount`, `discount_amount`, `total`, `retention_amount`, `net_total`, `freight_amount` | (14,2) |
| `quotations`, `orders` | `tax_percentage` | (5,2) |
| `quotation_items`, `order_items` | `quantity` | (10,2) |
| `quotation_items`, `order_items` | `unit_price`, `discount_amount`, `subtotal`, `tax_amount` | (14,2) |
| `order_items` | `unit_cost` | (18,2), copia de un costo de Catalog con la misma precisión: siempre cabe |
| `order_payment_proofs` | `amount` | (14,2) |
| retenciones del documento | `base_amount`, `amount` | (14,2): la base no pasa del subtotal y cada monto está dentro de `retention_amount` |

Hoy sólo tienen tope el envío escrito por HTTP (`ShippingRequestValidator`, tarjeta 741) y los precios de un proyecto. El resto llega a Postgres
(`22003`) y sale como 500, porque `QuotationsUnitOfWork.SaveChangesAsync` sólo traduce concurrencia e índices únicos. Hay tres formas de pasarse:

- **El total,** aunque cada parte quepa: el caso de la tarjeta, o 99.999.999 unidades de 100.000.
- **Un importe que no se ve en el total:** un regalo de 99.999.999 unidades de 100.000 suma 0 al total y unos 8,4 billones a `discount_amount`.
- **Un intermedio de C#:** la cantidad no tiene tope y `cantidad × precio` en `VatIncludedLine.Compute` lanza `OverflowException` (también 500, también
  en la vista previa). `CentDistribution.Distribute` multiplica centavos por peso: con tarifas y horas en su máximo (10^12 × 10^4) y un precio
  grande pasa de 7,9 × 10^28.

### 2.2 El punto único: `EnsureAmountsFit`

El patrón ya existe en Pos: `PosSale.EnsureAmountsFit`, `PosLimits.MaxAmount` y `pos.sale.total_too_large`, con el mismo 422 en la vista previa y en el cobro.

**Domain.**

- `DocumentAmountLimits` (nuevo): `MaxAmount = 999_999_999_999.99m`, `MaxQuantity = 99_999_999.99m` y
  `internal static void EnsureFit(string errorPrefix, params ReadOnlySpan<decimal> amounts)`, que lanza `{errorPrefix}.total_too_large` si el valor absoluto
  de alguno pasa de `MaxAmount`. `ShippingDetails.MaxFreightAmount` y `ProjectScopeLimits.MaxPrice` pasan a valer `DocumentAmountLimits.MaxAmount`.
- `Quotation.EnsureAmountsFit()` y `Order.EnsureAmountsFit()`, públicos: revisan `Subtotal`, `DiscountAmount`, `TaxAmount`, `Total`, `RetentionAmount` y
  `NetTotal`. Basta el encabezado: subtotal y descuento de una línea caben en su suma, y su IVA no pasa de su subtotal (la tasa no pasa del 100 %),
  también con excedente de IVA, donde el encabezado lo pone en 0.
- **Lo que entra se revisa al entrar,** antes de multiplicar, en `QuotationItem.Compute` y `OrderItem.Compute`: cantidad mayor que `MaxQuantity`, con el código
  de siempre (`quotation.item.quantity_invalid`, `order.item.quantity_invalid`); precio unitario mayor que `MaxAmount`, antes y después de redondearlo,
  `quotation.quotation.total_too_large` u `order.order.total_too_large`. Con esos dos topes ningún producto pasa de 10^20.
  `ShippingDetails.Validated` rechaza un envío mayor que `MaxFreightAmount` con `freight_amount_invalid`, y `OrderPaymentProof` (`Create` y `UpdateAmount`)
  un monto mayor que `MaxAmount` con `order.payment_proof.amount_invalid`.

**Application.** Se llama donde el guardado y su vista previa comparten el cálculo, con el resultado ya completo:

- Al final de `QuotationPricingRecalculation.ApplyAsync` y `OrderPricingRecalculation.ApplyAsync`, también en sus salidas tempranas: el cuerpo actual pasa a un
  método privado y el público lo llama y después revisa. Queda antes de `EnsureFinalConsumerWithinLimit`.
- Las ediciones de cotización (`QuotationEditsApplication`: crear, guardar y sus vistas previas) son la excepción: después del recálculo
  todavía cambian los porcentajes de retención y la UVT, así que llaman `QuotationPricingRecalculation.RecalculateAsync` (`internal`, sin
  la comprobación) y `EnsureAmountsFit` al final, después de `TaxUnitRefresh`. En los pedidos el recálculo ya corre después de las
  retenciones.
- Al final de `ProjectPricingApplication.ApplyAsync` y `ProjectApprovalApplication.ApplyAsync`, que no pasan por ahí, y en
  `PublicProjectApprovals.ApplyLinkApproval`, el paso que comparten aprobar por el enlace público y su vista previa.

**Infrastructure, la red.** `QuotationsUnitOfWork.SaveChangesAsync` llama `EnsureAmountsFit()` en cada `Quotation` y `Order` `Added` o `Modified` del
`ChangeTracker`, antes de guardar. Esa clase ya dice por qué es el lugar: «Pasan por aquí todos los caminos de escritura». La regla sigue siendo del
dominio; aquí sólo se garantiza que nadie la salte (integraciones, conversión, un caso de uso nuevo).

**Por qué no se lanza dentro de `RecalculateTotals`.** Se ejecuta en cada paso de una edición. Una línea con 9.999.999 unidades de 100.000 cabe
(999.999.900.000). Si la persona corrige la cantidad a 9 y agrega un envío de 200.000 en el mismo guardado, el envío se aplica primero, el total intermedio es
1.000.000.100.000 y saldría un 422 sobre un documento que termina en 1.100.000.

**Validadores.** `DocumentAmountRules` (nuevo, Application) con dos extensiones de FluentValidation: `IsLineQuantity()` (mayor que 0 y hasta `MaxQuantity`) y
`IsPaymentProofAmount()` (mayor que 0 y hasta `MaxAmount`). Reemplazan el `GreaterThan(0m)` repetido, y el formulario recibe el campo. El precio unitario de
una línea mayorista (`OrderEditsValidator`) gana el tope `MaxAmount`.

**`CentDistribution` (BuildingBlocks).** Los pesos sólo importan en proporción: si su suma pasa de 10^14 se dividen todos por el mismo factor para que sume
10^14. Por debajo de eso nada cambia, ni un centavo.

### 2.3 Quién escribe, y qué pasa

| Camino | Dónde se frena | Qué ve quien llama |
| --- | --- | --- |
| Crear, guardar y previsualizar cotización; agregar, cambiar, quitar o lote de líneas; cambio de moneda | Validador y recálculo | 422, el mismo en vista previa y guardado |
| Pedido propio (crear y previsualizar), agregar líneas, guardar y previsualizar ediciones, regalos | Igual | Igual |
| Cotización de proyecto con bloque `project` | Sus validadores de hoy y el recálculo | Campo del precio, como hoy; el total, con código |
| Precio del líder y su vista previa | `ProjectPricingApplication` | 422 `quotation.quotation.total_too_large`: 900.000.000.000 más IVA del 19 % son 1.071.000.000.000 |
| Aprobar un proyecto con fases opcionales, y su vista previa | `ProjectApprovalApplication` | 422 con el mismo código |
| Aprobar por el enlace público, y su vista previa | `PublicProjectApprovals.ApplyLinkApproval` | El mismo 422; nada queda aprobado |
| Convertir a pedido | Copia de lo que ya cabía; validador del comprobante y unidad de trabajo | 422; `copies.RollbackAsync` borra las copias de los comprobantes y el número no se gasta |
| Vista previa de la conversión | Sin cambios: copia importes que ya cabían | Nada nuevo |
| Pedido y carrito de la tienda (`StoreOrderGateway`) | Recálculo | `StoreOrdersAdapter` ya traduce todo rechazo del motor a «línea no disponible» (422) y deja el código real en el log |
| Pedido mayorista | Recálculo | `PurchasesWholesaleOrderIntake`: 409 `purchases.order.wholesaler_rejected`, y el código al log. Es una petición, no un worker |
| Cotización del agente de IA (`IExternalQuotationWriter`) | Recálculo | `AiQuotationDrafts` devuelve `Rejected(código)`; la sesión sigue |
| Alta desde Shopify | Línea, envío o unidad de trabajo | `ShopifyOrderWriter` devuelve `Rejected(código)`; la fila queda `Waiting` con `order_rejected` y el código a la vista |
| Edición desde Shopify | Igual | `ShopifyOrderEdit.HoldRejected`: el cambio queda `Pending` para una persona |
| Borrar una variante (`QuotationVariantDeletion`) | Recálculo | Quita líneas de borradores que cabían; si aun así no cupiera, falla el borrado con 422, no con 500 |
| Vencimiento de cotizaciones, eventos de WMS y Soporte, pagar, archivar, anular | Unidad de trabajo o nada | No cambian importes |
| POS | No aplica: ya tiene su tope | Nada nuevo |

**Ningún consumidor queda reintentando sin fin.** Hoy un desborde en Shopify es una `DbUpdateException` que gasta los 8 intentos de
`ShopifyWebhookDeliveryWorker` y cierra la entrega con error. Con el cambio es una regla del pedido: no se reintenta como falla, y la conciliación vuelve a
mirar las filas en espera como con cualquier `order_rejected`. Si lo que no cabe es el total del propio espejo (`shopify.orders.total_price`, también (14,2)),
sigue valiendo el tope de 8 intentos: no se toca. Los eventos salen en el mismo guardado, así que Pipeline (columnas (14,2)) nunca recibe un total que no le cabe.

### 2.4 Precio de envío de la tienda (CA-2)

**Sí lo necesita.** `shipping_price` es `numeric(14,2)` (`StoreDbContext.cs:229`) y `OnlineStore.IsValidShippingPrice` revisa signo, pesos enteros y decimales, pero
no el tope: 1.000.000.000.000 responde 500 al guardar los ajustes. El comentario de `ValidateShippingPrices` afirma una copia que no está.

`OnlineStore` gana `public const decimal MaxShippingPrice = 999_999_999_999.99m` (Store no ve Quotations: copia declarada, como la regla que ya copia). Mismo código
y campo de hoy: `store.settings.shipping_price_invalid` en `currencies[i].shippingPrice`. El mensaje suma «y no puede pasar de 999.999.999.999,99», y el
comentario nombra `ShippingDetails.MaxFreightAmount`.

### 2.5 Los cuatro avisos (CA-3)

**A-1. Un cobro resuelto con `exists` no se podría liberar nunca. DESCARTADO: es cierto, y es una decisión tomada y documentada, no un defecto.**

- El camino: `Invoice.ResolveExists` (`I.Domain/Invoice.cs:460`) deja la fila `Created` sin `ProviderInvoiceId`; `IsAnnulmentVerifiable` (`Invoice.cs:136`) lo exige, así
  que `InvoiceAnnulmentCheck.AnnulAsync` (`InvoiceAnnulmentCheck.cs:26`) responde `invoicing.invoice.annulment_unverifiable`.
- Es deliberado: sin ese id no hay qué consultar en el proveedor, y soltar el cobro con la factura viva permite facturarlo dos veces. Lo dice
  `README.md` («Una factura resuelta con `exists` no se puede anular desde QEP»), `.claude/rules/invoicing.md` («Falla cerrado») y el spec
  `2026-11-25-siigo-anular-factura-design.md`. Los pedidos se comportan igual y `SiigoInvoiceAnnulmentApiTests` lo fija (línea 215).
- La pantalla no lo ofrece: `ProjectChargeInvoiceView` pone `canConfirmAnnulment` en `false`.
- Otra vía (por ejemplo, buscar por número) es producto y ya está anotada como decisión pendiente 2 de ese spec. Aquí no se construye.

**A-2. Carrera entre marcar pagado y anular. CONFIRMADO.**

- El camino: `ConfirmProjectChargeInvoiceAnnulmentHandler` toma el candado del cobro, `EnsureCanReleaseInvoiceAsync` ve el cobro sin pagar y se consulta al
  proveedor. `ProjectChargeWriter.SetPaymentAsync` (`P.Application/ProjectCharges.cs:691`) **no toma ese candado**, a diferencia de anular el cobro y de
  escribirle la factura a mano: si el pago entra en ese rato, la factura queda `Annulled`, `ReleaseElectronicInvoice` lanza `projects.charge.paid`,
  `TryReleaseAsync` lo traga y el cobro queda **pagado con una factura anulada**. Es justo lo que `EnsureCanReleaseInvoiceAsync` quiere impedir.
- No duplica una factura y se ve (`orderUnmarkFailed`), pero para salir hay que quitar el pago, y un anticipo ya descontado no lo deja
  (`projects.charge.advance_applied`).
- **Arreglo.** Pagar toma el candado del cobro. Con eso solo quedaría la ventana entre el commit de la anulación y soltar el cobro, que va sin candado; por eso, ya
  con el candado, también pregunta si la factura que lleva está anulada:
  - `IProjectChargeElectronicInvoices.ListAnnulledNumbersAsync(Guid tenantId, Guid chargeId, CancellationToken) : Task<IReadOnlySet<string>>`: los números de las
    facturas anuladas de ese cobro; vacío si tiene una vigente, o con Facturación electrónica apagada (nadie podría terminar de soltarlo). El adaptador lo saca de
    `IInvoiceRepository.ListAnnulledProjectChargeNumbersAsync`.
  - `ProjectCharge.EnsureInvoiceInForce(IReadOnlySet<string> annulledInvoices)`: en uno facturado (`CanMarkPaid`) que lleva una de esas facturas electrónicas, 422
    `projects.charge.not_invoiced`, el código que esa ruta ya da a un cobro sin factura. Corregir la fecha o la nota de uno ya pagado no lo mira.
  - Se llama desde `SetPaymentAsync`, antes de `SetPayment`. `ProjectInvoiceGateReader` expone la lectura, para no cambiar el constructor del escritor.
- Los dos órdenes quedan cerrados: si el pago gana el candado, la anulación lo ve pagado y es 422 `paid`; si gana la anulación, el pago es 422
  `not_invoiced`, o 412 si el cobro ya se soltó y cambió de versión.

**A-3. Una ciudad extranjera sin vincular bloquearía el cobro sin avisar en la bandeja. DESCARTADO: es cierto, y es un límite decidido, documentado y con prueba.**

- `SiigoInvoicingOperations.cs:191` anota sólo en `Issue` y `Preview`. El motivo está en el spec de la 676 (§2.3 y su «Decisión tomada»): la bandeja guarda un
  `order_id` (`UnresolvedForeignCityOccurrence.OrderId`), y un id de cobro ahí no es de ningún pedido.
- No es silencioso para quien factura: `SiigoInvoiceBuilder.cs:286` reporta `customer_city_unlinked`, que sale en `missing` de la disponibilidad y la vista
  previa, y en el 422 `not_ready` al emitir.
- Lo fijan `PreparingAProjectChargeCallsNobodyAndWritesNothing` e `IssuingAProjectChargeCreatesTheCustomerAndLeavesTheInboxAlone`. Que la bandeja sepa de
  cobros es una funcionalidad de Geography, no un arreglo.

**A-4. El reintento lee toda la foto sólo para ver `IsConfirmed`. CONFIRMADO.**

- `ResumeAsync` (`IssueProjectChargeInvoice.cs:109`) llama `charges.GetAsync`, que por `ProjectChargeInvoiceSource` lee el proyecto, sus líneas y, en Cotizaciones, el
  cliente y sus retenciones. El propio resumen del handler dice «Con una viva se retoma sin leer la foto». Además de costar, un error al leer datos que no se van
  a usar impide reenviar una factura cuyo cuerpo ya está guardado.
- **Arreglo.** `Task<bool> IsConfirmedAsync(key, CancellationToken)` en `IInvoicingProjectCharges` y en `IProjectChargeElectronicInvoicing`, hermano de
  `GetVersionAsync`: lee sólo el cobro (`Status == Confirmed`). `ResumeAsync` lo usa.

### 2.6 Contrato HTTP final

Sin rutas, permisos ni campos nuevos. Todo es 422 donde hoy hay 500, salvo la fila del pago.

| Caso | Código | `errors` |
| --- | --- | --- |
| Un importe de la cotización no cabe | `quotation.quotation.total_too_large` (**nuevo**) | no |
| Un importe del pedido no cabe | `order.order.total_too_large` (**nuevo**) | no |
| Cantidad mayor que 99.999.999,99 | `validation.failed` | `quantity`, `toAdd[i].quantity`, `items[i].quantity`, `gifts[i].quantity` |
| Comprobante mayor que 999.999.999.999,99 | `validation.failed` | el `amount` del comprobante, en la ruta de campo que ya usa su regla «mayor que 0» |
| Precio de línea mayorista sobre el tope | `validation.failed` | `items[i].unitPrice` |
| Precio de envío de la tienda sobre el tope | `store.settings.shipping_price_invalid` | `currencies[i].shippingPrice` |
| Pagar un cobro cuya factura electrónica ya está anulada | `projects.charge.not_invoiced` (antes 200) | no |

Sin HTTP, el dominio responde con los códigos de siempre: `*.item.quantity_invalid`, `*.freight_amount_invalid` y `order.payment_proof.amount_invalid`.

Afecta al frontend: `quotation.quotation.total_too_large` y `order.order.total_too_large` necesitan mensaje en cotizaciones y pedidos, como ya lo tiene
`pos.sale.total_too_large`. No bloquea el despliegue: hoy esa pantalla ve un 500.

Sin migración: las columnas se quedan como están. Términos nuevos: ninguno.

### 2.7 Decisiones

Decisión tomada: la regla vive en `EnsureAmountsFit()` de cada agregado, se llama al final del cálculo compartido y la unidad de trabajo la repite como red; alternativa: lanzar en `RecalculateTotals`, que rechaza ediciones cuyo resultado sí cabe; se deshace con: un commit que quite las llamadas.

Decisión tomada: un solo código por documento, `total_too_large`, para el total, el descuento, el IVA y el precio unitario, como en Pos; alternativa: un código por importe; se deshace con: separar los códigos en `EnsureFit`.

Decisión tomada: cantidad, envío y comprobante fuera de tope reutilizan sus códigos `*_invalid` del dominio, y el campo lo da el validador; alternativa: códigos nuevos; se deshace con: cambiar el código en cada comprobación.

Decisión tomada: el monto del comprobante de pago entra en el arreglo, porque es otra columna (14,2) del pedido que responde 500; alternativa: dejarlo para otra tarjeta; se deshace con: quitar su regla.

Decisión tomada: los pesos de `CentDistribution` se escalan sólo cuando suman más de 10^14; alternativa: bajar el tope de la tarifa, que cambia una regla de producto; se deshace con: quitar el factor.

Decisión tomada: el tope de la tienda es una constante propia de `OnlineStore`; alternativa: llevar el tope a BuildingBlocks, que cambiaría también Pos y Compras; se deshace con: reemplazar la constante.

Decisión tomada: pagar un cobro toma el candado de su factura y rechaza con `projects.charge.not_invoiced` si está anulada; alternativa: sólo el candado, que deja la ventana entre anular y soltar; se deshace con: volver a `ChangeChargeAsync` en `SetPaymentAsync`.

Decisión tomada: `allowedActions` sigue ofreciendo `MarkPaid` mientras la factura anulada no se ha soltado, porque es un rato corto y la factura ya lo avisa con `orderUnmarkFailed`; alternativa: una lectura más en cada lista de cobros; se deshace con: preguntarlo en `ProjectChargeComposer`.

### 2.8 Alternativas descartadas

- **Camino corto: traducir `22003` en `QuotationsUnitOfWork`.** Una línea, pero la vista previa seguiría respondiendo 200 con un total que no se puede
  guardar, el `OverflowException` seguiría siendo 500, y Postgres no dice qué documento falló.
- **Ensanchar las columnas a (18,2).** Migración sobre tablas grandes y sus lectores (Pipeline, Compras, Reporting), y sólo corre el límite.
- **Llamarla en cada handler.** Son más de diez y uno nuevo la olvidaría.
- **Tratar el desborde dentro de `VatIncludedLine`.** La comparte Pos, que ya tiene sus topes y códigos.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| `DocumentAmountLimits` | `src/Modules/Pos/Modules.Pos.Domain/PosLimits.cs` |
| `EnsureAmountsFit` y su prueba de punta a punta | `src/Modules/Pos/Modules.Pos.Domain/PosSale.cs`; `ATotalThatDoesNotFitTheColumnIs422InThePreviewAndThePostNot500` en `PosSaleApiTests.cs` |
| Método público del agregado que se llama ya recalculado | `EnsureFinalConsumerWithinLimit` en `Q.Domain/Order.cs` |
| Regla sobre lo que está por guardarse | `SaveHoldingReferencesAsync` en `Q.Infrastructure/Persistence/QuotationsUnitOfWork.cs` |
| Tope en un validador, con campo | `Q.Application/ShippingResolver.cs` (`ShippingRequestValidator`) y `src/Modules/Purchases/Modules.Purchases.Application/PurchaseOrderWriteRules.cs` |
| Tope de la tienda | `ValidateShippingPrices` en `src/Modules/Store/Modules.Store.Domain/OnlineStore.cs` |
| Escritura de un cobro con el candado | `ChangeUnderInvoicingLockAsync` en `P.Application/ProjectCharges.cs` |
| Guarda del cobro por el número de su factura | `EnsureElectronicInvoiceReleasable` en `P.Domain/ProjectCharge.cs` |
| Consulta de facturas de un cobro y su adaptador | `ListLiveProjectChargeIdsAsync` en `I.Infrastructure/Persistence/InvoiceRepository.cs` y `src/Bootstrapper/ProjectChargeElectronicInvoices.cs` |
| `IsConfirmedAsync` | `GetVersionAsync` en `P.Application/ProjectChargeElectronicInvoicing.cs` |
| Pruebas del candado | `TheManualInvoiceAsksAfterTheLock` (`TP.UnitTests`) y `VoidingOrWritingByHandDuringAnIssueWaitsAndSeesTheOpenInvoice` (`TI.IntegrationTests`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con RED y GREEN literales; validador para el campo y dominio para el código; ningún status a mano; `.cs` sólo con la herramienta de edición;
  integración filtrada por nombre; motor Kiri en Windows.
- `.claude/rules/quotations-pos-catalog.md`: el recálculo es el paso común de guardado y vista previa; la regla de redondeo baja al documento ahí.
- `.claude/rules/invoicing.md`: todo lo que escribe sobre la factura de un cobro toma su candado; el cobro se marca y se suelta sin candado, después del commit; la
  anulación falla cerrada; el puerto recibe `InvoicingProjectChargeKey`.
- `.claude/rules/projects.md`: `void`, la factura a mano y la prefactura toman el candado antes de leer; el agregado decide.
- `.claude/rules/siigo.md`: los modos de un cobro no anotan ciudades (A-3).
- `.claude/rules/buyers-store.md`: los rechazos del motor salen a la tienda sin su código interno.
- `.claude/rules/sql-entre-modulos.md`: no aplica SQL nuevo; las consultas de este spec son LINQ del módulo dueño.
- `.claude/rules/build-y-despliegue.md`: sin migración. Mientras convivan pods viejos y nuevos, uno viejo puede marcar un pago sin el candado: es lo de hoy.
- `.claude/rules/pruebas-y-entorno-local.md`: hosts compartidos y préstamo de base en integración.
- `docs/estado.md` y su registro no se tocan en la rama.

## 5. Archivos

Crear:

- `Q.Domain/DocumentAmountLimits.cs`: los topes y `EnsureFit`.
- `Q.Application/DocumentAmountRules.cs`: `IsLineQuantity` e `IsPaymentProofAmount`.
- `TQ.UnitTests/DocumentAmountLimitsTests.cs`: unitarias de los dos agregados, las líneas, el envío y el comprobante.
- `TQ.UnitTests/DocumentAmountRulesTests.cs`: el campo de cada validador.
- `TQ.IntegrationTests/DocumentTotalOverflowApiTests.cs`: punta a punta en cotizaciones y pedidos.

Modificar, cotizaciones y pedidos:

- `Q.Domain/Quotation.cs` y `Q.Domain/Order.cs`: `EnsureAmountsFit()`.
- `Q.Domain/QuotationItem.cs` y `Q.Domain/OrderItem.cs`: topes de cantidad y precio en `Compute`.
- `Q.Domain/ShippingDetails.cs`: el tope en `Validated`, y la constante apunta a `MaxAmount`.
- `Q.Domain/ProjectScope.cs`: `MaxPrice` apunta a `MaxAmount`.
- `Q.Domain/OrderPaymentProof.cs`: el tope del monto.
- `Q.Application/QuotationPricingRecalculation.cs` y `OrderPricingRecalculation.cs`: la comprobación al final.
- `Q.Application/QuotationEditsApplication.cs`: la comprobación después de las retenciones.
- `Q.Application/ProjectPricingApplication.cs`, `ProjectApprovalApplication.cs` y `PublicProjectApproval.cs`: la comprobación al final.
- `Q.Application/AddQuotationItem.cs`, `UpdateQuotationItem.cs`, `BatchUpdateQuotationItems.cs`, `QuotationEdits.cs`, `AddOrderItems.cs`: `IsLineQuantity`.
- `Q.Application/CreateOrder.cs` y `OrderEdits.cs`: `IsLineQuantity` en líneas y regalos, `IsPaymentProofAmount` y, en `OrderEdits.cs`, el tope de `UnitPrice`.
- `Q.Application/AddOrderPaymentProofs.cs` y `ConvertQuotationToOrder.cs`: `IsPaymentProofAmount`.
- `Q.Infrastructure/Persistence/QuotationsUnitOfWork.cs`: la red antes de guardar.
- `src/BuildingBlocks/BuildingBlocks.Domain/Pricing/CentDistribution.cs`: escala los pesos enormes.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CentDistributionTests.cs`: su caso.
- `TQ.UnitTests/QuotationPricingRecalculationTests.cs` y `OrderPricingRecalculationTests.cs`: la comprobación, también en las salidas tempranas.
- `TQ.IntegrationTests/ProjectPricingApiTests.cs`, `ProjectApprovalPreviewApiTests.cs` y `PublicProjectQuotationPreviewApiTests.cs`: precio
  del líder y aprobación, a mano y por el enlace.
- `TQ.IntegrationTests/QuotationMunicipalWithholdingsApiTests.cs`: el porcentaje de retención editado en el mismo cuerpo.
- `tests/Bootstrapper/Bootstrapper.UnitTests/NoElectronicInvoicing.cs`: su doble implementa `IsConfirmedAsync`.
- `TQ.IntegrationTests/ExternalOrderServiceTests.cs`: alta y edición externas.

Modificar, tienda:

- `src/Modules/Store/Modules.Store.Domain/OnlineStore.cs`: tope, mensaje y comentario.
- `tests/Modules/Store/Modules.Store.UnitTests/OnlineStoreTests.cs` y `tests/Modules/Store/Modules.Store.IntegrationTests/StoreSettingsApiTests.cs`: sus casos.

Modificar, facturación de cobros:

- `P.Domain/ProjectCharge.cs`: `EnsureInvoiceInForce`.
- `P.Application/ProjectsPorts.cs`: `ListAnnulledNumbersAsync`, y el resumen de `LockChargeInvoicingAsync` suma el pago.
- `P.Application/ProjectInvoiceGateReader.cs`: expone esa lectura.
- `P.Application/ProjectCharges.cs`: `SetPaymentAsync` con el candado; `ChangeUnderInvoicingLockAsync` admite un cambio que no necesita el gate.
- `P.Application/IProjectChargeElectronicInvoicing.cs` y `ProjectChargeElectronicInvoicing.cs`: `IsConfirmedAsync`.
- `I.Application/InvoicingPorts.cs`: `IsConfirmedAsync` y `ListAnnulledProjectChargeNumbersAsync`.
- `I.Application/ProjectCharges/IssueProjectChargeInvoice.cs`: `ResumeAsync` sin la foto.
- `I.Infrastructure/Persistence/InvoiceRepository.cs`: la consulta.
- `src/Bootstrapper/InvoicingProjectCharges.cs` y `ProjectChargeElectronicInvoices.cs`: los adaptadores.
- `TP.UnitTests/ProjectChargeElectronicInvoiceTests.cs`, `ProjectChargeInvoicePaymentHandlerTests.cs`, `ProjectChargeElectronicInvoicingTests.cs` y
  `ProjectsTestDoubles.cs`: dominio, candado, `IsConfirmedAsync` y el doble.
- `TI.UnitTests/IssueProjectChargeInvoiceHandlerTests.cs` y `ProjectChargeInvoiceHarness.cs`: A-4 y el doble del cobro.
- `TI.UnitTests/InvoicingTestDoubles.cs`, `TI.UnitTests/InvoiceBatchReadTests.cs`, `TI.UnitTests/ProjectChargeInvoiceReaderTests.cs`,
  `tests/Bootstrapper/Bootstrapper.UnitTests/InvoicingBatchItemInvokerTests.cs` e `InvoicingProjectChargesTests.cs`: los métodos nuevos de los puertos, si su doble
  los implementa.
- `TI.IntegrationTests/ProjectChargeElectronicInvoiceApiTests.cs`: la carrera.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: sólo si se corren las líneas citadas de `ProjectCharges.cs` (308 y 497, más arriba de lo que se toca).

Documentos:

- `README.md`: los topes y los dos códigos junto a «El objeto `shipping`»; el tope de `shippingPrice`; que pagar toma el candado y puede dar `not_invoiced` en
  «Factura electrónica de un cobro» y en las rutas de pago.
- `.claude/rules/quotations-pos-catalog.md`: dónde se comprueba que un documento cabe, y por qué no en `RecalculateTotals`.
- `.claude/rules/invoicing.md` y `.claude/rules/projects.md`: pagar también toma el candado del cobro.

## 6. Pasos

Un commit por paso. Las cifras son literales, no se calculan en la prueba. Si el rojo es de compilación, basta la salida del build.

### Bloque 1: cotizaciones y pedidos (CA-1)

**Paso 1. El dominio.** `DocumentAmountLimitsTests`, en COP, empresa colombiana e IVA del 19 % salvo que diga otra cosa:

- `ADocumentThatFitsPasses`: producto de 100.000 y envío `Charged` de 999.999.899.999; total 999.999.999.999. No lanza, en cotización y en pedido.
- `ATotalThatDoesNotFitIsRejected`: el mismo producto y envío de 999.999.999.999: `quotation.quotation.total_too_large` y `order.order.total_too_large`.
- `AGiftWhoseDiscountDoesNotFitIsRejected`: un producto pagado de 100.000 y un regalo de 99.999.999 unidades de 100.000: total 100.000 y `order.order.total_too_large`.
- `TheLimitIsNotCheckedInTheMiddleOfAnEdit`: línea de 9.999.999 × 100.000, `SetShipping` de 200.000 (no lanza), cantidad a 9: `EnsureAmountsFit` pasa y el
  total es 1.100.000.
- `AQuantityOverTheColumnIsInvalid` (`[Theory]`, 100.000.000 y 10^28): `quotation.item.quantity_invalid` y `order.item.quantity_invalid`, nunca `OverflowException`.
- `AUnitPriceOverTheColumnIsRejected`: 1.000.000.000.000, y 999.999.999.999,99 con redondeo a pesos (sube a un billón): `total_too_large`.
- `AFreightOverTheColumnIsInvalid`: `ShippingDetails` de 1.000.000.000.000, `Charged` y `OnDelivery`: `quotation.quotation.freight_amount_invalid` y el de `order.order`.
- `APaymentProofOverTheColumnIsInvalid`: 1.000.000.000.000 al adjuntar y al corregir: `order.payment_proof.amount_invalid`.

GREEN: `DocumentAmountLimits`, `EnsureAmountsFit()` en los dos agregados, y los topes de `Compute`, `Validated` y `OrderPaymentProof`.

**Paso 2. El cálculo compartido.** En `QuotationPricingRecalculationTests` y `OrderPricingRecalculationTests`, `ATotalThatDoesNotFitStopsTheRecalculation`
(`[Theory]`: detal, con escalas y, en el pedido, mayorista): 99.999.999 × 100.000 da `total_too_large`. `TheLimitIsMeasuredAfterTheDiscounts`: 10.000.000 unidades de
110.000 con una escala del 10 %: 990.000.000.000 pasa. GREEN: la comprobación al final de los dos `ApplyAsync`.

**Paso 3. Los campos.** `DocumentAmountRulesTests.AQuantityOverTheColumnNamesItsField` (`[Theory]` por validador: agregar, cambiar, lote, guardar y previsualizar cotización;
crear, previsualizar, agregar, guardar y previsualizar pedido, con regalos): 100.000.000 falla en su `Quantity` y 99.999.999,99 no. Lo mismo
`APaymentProofOverTheColumnNamesItsField` con 1.000.000.000.000, y `AWholesaleUnitPriceOverTheColumnNamesItsField`. GREEN: `DocumentAmountRules` y su uso.

**Paso 4. De punta a punta.** `DocumentTotalOverflowApiTests`:

- `AQuotationWhoseTotalDoesNotFitIs422InThePreviewAndTheSave`: el caso de la tarjeta. Vista previa y guardado, 422 `quotation.quotation.total_too_large`; el `GET` sigue
  con la versión y el total de antes.
- `CreatingAQuotationWhoseTotalDoesNotFitIs422`: 99.999.999 unidades; no queda ninguna cotización.
- `AnOrderWhoseTotalDoesNotFitIs422InThePreviewAndTheSave`: al crear y al editar, `order.order.total_too_large`; el pedido siguiente toma el número que no se gastó.
- `AQuantityBeyondTheColumnIsAFieldError`: `errors["items[0].quantity"]`.
- `ACorrectedQuantityWithANewFreightIsSaved`: el caso de §2.2, 200 y total 1.100.000 en la vista previa y en el guardado.

En `ExternalOrderServiceTests`, `AnExternalOrderThatDoesNotFitIsRejectedByTheOrder`: un alta con una línea de 99.999.999 × 100.000 y una edición a esa cantidad lanzan
`QuotationsDomainException` `order.order.total_too_large` y no una `DbUpdateException`; no queda pedido ni cambia el que estaba. **Es la prueba de la red:** ese camino no
pasa por el recálculo. RED: `DbUpdateException` con `22003`. GREEN: la comprobación en `QuotationsUnitOfWork`.

### Bloque 2: proyectos y tienda (CA-1 y CA-2)

**Paso 5. El reparto.** `CentDistributionTests.EnormousWeightsDoNotOverflow`: 900.000.000.000 entre pesos 3 × 10^16 y 10^16 da 675.000.000.000 y 225.000.000.000. RED:
`OverflowException`. Las pruebas de hoy siguen sin tocarse. GREEN: el factor.

**Paso 6. El precio y la aprobación.** En `ProjectPricingApiTests`, `APriceThatDoesNotFitWithItsVatIs422InThePreviewAndTheSave`: precio global de 900.000.000.000 con IVA del
19 %, `quotation.quotation.total_too_large` en los dos y lo guardado no cambia. En `ProjectApprovalPreviewApiTests`,
`OptionalPhasesThatDoNotFitAreRejectedInThePreviewAndTheApproval`: fase obligatoria de 600.000.000.000 y opcional de 500.000.000.000, sin IVA: el precio se guarda; aprobar
con la opcional es 422 en los dos y sin ella, 200. GREEN: la comprobación al final de los dos `ApplyAsync`.

**Paso 7. La tienda.** Filas nuevas en `AShippingPriceIsValidatedLikeTheOrderFreight`: COP 999.999.999.999 vale, COP 1.000.000.000.000 no, EUR 999.999.999.999,99 vale
(como `string` y `decimal.Parse` invariante si el `double` del atributo pierde el centavo). En `StoreSettingsApiTests.AnInvalidShippingPriceIs422InThatCurrency`, la fila
1.000.000.000.000, con `currencies[0].shippingPrice`. RED: 500. GREEN: `MaxShippingPrice`, el mensaje y el comentario.

### Bloque 3: facturación de cobros (CA-3) y documentos

**Paso 8. A-4, el reintento.** `IssueProjectChargeInvoiceHandlerTests.ResendingDoesNotNeedTheSnapshotOfTheCharge`: con una `Pending` que nadie manda y la lectura de la foto
fallando (`FakeProjectCharges.GetFails`, nuevo), «Emitir» reenvía los mismos bytes y queda `Created`. RED: sale el error de la foto.
`APendingInvoiceOfAChargeNoLongerConfirmedIsNotSentAgain` conserva lo que afirma. En `ProjectChargeElectronicInvoicingTests`, `OnlyAConfirmedChargeIsConfirmed`
(confirmado, `true`; facturado y anulado, `false`; sin permiso, 403). GREEN: `IsConfirmedAsync` en los dos puertos y su uso en `ResumeAsync`.

**Paso 9. A-2, el dominio.** `ProjectChargeElectronicInvoiceTests`: `AChargeWhoseElectronicInvoiceWasAnnulledIsNotPayable` (lleva `FV-1-123` y está en la lista:
`projects.charge.not_invoiced`, sin cambios) y `OnlyItsOwnElectronicInvoiceStopsThePayment` (otro número, la misma escrita a mano, y un cobro ya pagado: no lanza). GREEN:
`EnsureInvoiceInForce`.

**Paso 10. A-2, el candado.** `ProjectChargeInvoicePaymentHandlerTests.ThePaymentAsksForTheAnnulledInvoiceAfterTheLock`: el doble agrega `FV-1-123` a las anuladas **al tomar el
candado**; el pago es 422 `not_invoiced`, `LockedCharges` tiene ese cobro y no se guarda nada. Las demás pruebas de pago siguen en verde. GREEN: el puerto, el lector y
`SetPaymentAsync`.

**Paso 11. A-2, la carrera real.** En `ProjectChargeElectronicInvoiceApiTests`:

- `PayingDuringAnAnnulmentWaitsAndIsRejected`: la anulación se detiene consultando la factura en Siigo; el pago hace fila en el candado
  (`UngrantedAdvisoryLocksAsync`). Al soltarla, la anulación da 200 y el pago 422 `projects.charge.not_invoiced` o 412; el cobro queda `Confirmed` y sin pago.
  RED: el pago termina sin esperar y el cobro queda `Paid`.
- `WithTheModuleOffAnAnnulledInvoiceDoesNotStopThePayment`: con Facturación electrónica apagada, el cobro que aún lleva la anulada se puede pagar.

**Paso 12. Documentos** de la sección 5, y al cerrar cada bloque, una sola vez, las clases de integración que tocó. A-1 y A-3 no llevan código ni prueba: su evidencia
es §2.5 y se copia al comentario de cierre.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1 a 6 |
| CA-2 | 7 |
| CA-3 | 8 a 11 (A-4 y A-2); §2.5 (A-1 y A-3) |

## 7. Atajos prohibidos

- Traducir `22003` o capturar `OverflowException` en vez de comprobar los topes.
- Lanzar desde `RecalculateTotals` o `DocumentTotals.Compute`, o recortar un importe para que quepa.
- Comprobarlo sólo en el guardado, o repetir la suma en cada handler en vez de llamar `EnsureAmountsFit`.
- Escribir el tope como literal en un validador o en una línea: sale de `DocumentAmountLimits`.
- Cambiar la precisión de una columna o agregar una migración.
- Cambiar los códigos que ya existen, o el resultado de `CentDistribution` cuando los pesos suman hasta 10^14.
- Soltar un cobro sin verificar la anulación, para «resolver» A-1, o anotar un cobro en la bandeja de ciudades con su id en `order_id`, para «resolver» A-3.
- Tragar el rechazo del pago, o sostener el candado del cobro mientras se marca o se suelta desde Invoicing.
- Una prueba de la carrera con esperas fijas en vez de mirar el candado, o una que calcule el total esperado con la misma fórmula.

## 8. Lo que queda al criterio del implementador

Los nombres de los métodos privados, cómo se reparten las filas de cada `[Theory]` y los ayudantes de las pruebas; la redacción exacta de los mensajes nuevos (español,
tuteando en los que ve una persona) y de los documentos; si `ChangeUnderInvoicingLockAsync` gana una sobrecarga o un parámetro; y si `IsLineQuantity` e
`IsPaymentProofAmount` comparten un ayudante. No queda a su criterio dónde se comprueba, los topes, los códigos ni los campos.
