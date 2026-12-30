# Cotizaciones y pedidos — guía de integración para el frontend

Contrato leído del código (`src/Modules/Quotations/`), no de un spec aparte. Ante cualquier
diferencia con la respuesta real de la API, **gana la API** y este documento se corrige.

## Antes de la primera llamada

- Todas las rutas cuelgan del tenant: `/api/v1/tenants/{tenantId}/…`.
- **Los permisos del módulo están temporalmente desactivados** (a pedido, mientras se prueba
  manualmente) — ver `QuotationEndpoints.cs`/`OrderEndpoints.cs`/`QuotationsAuthorization.cs`,
  todos marcados `TEMPORAL`. Hoy sólo hace falta estar autenticado; **no construir la UI
  asumiendo 403 por falta de permiso específico**, porque va a volver a exigirse antes de
  producción (`quotations.quotation.read/manage`, `quotations.order.read/manage`). El
  aislamiento por tenant (403 si el tenant no coincide) sí sigue activo siempre.
- Métodos que mutan llevan `X-Qep-Client: web` (CSRF), igual que el resto de la API.
- Errores: `ProblemDetails` con `code` en la raíz — ver
  [README § Verificación](../README.md) y `docs/integracion-imagenes-de-producto.md` para el
  formato exacto.

## Estados

```
Quotation.status: Draft → Sent → Converted
                              ↘ Voided (desde Draft o Sent)
                              ↘ Expired (job automático, sólo desde Sent)
                  Draft → Sent por dos caminos: `/send` (QEP la manda por WhatsApp; historial `Sent`)
                                                o `/mark-sent` (el asesor ya la mandó por fuera; historial `MarkedSent`)

Order.status:        Pending → Approved → Invoiced
                     Invoiced → Approved (revertir la facturación; no anula nada fuera de QEP)
                     Pending | Approved → Cancelled (con motivo; la cotización sigue Converted)
Order.paymentStatus: FullPaymentReceived | PartialPaymentReceived | PaymentPending
Order.source:        Quotation | Manual | Shopify   (de dónde nació; no cambia)
```

Editar (encabezado o líneas) sólo funciona en `Draft`/`Sent`. `Converted`, `Voided` y `Expired`
son de sólo lectura (422 `quotation.quotation.not_editable`), sin excepciones.

**El pedido tiene sus propios datos** (spec 2026-10-15): cliente, asesor, cuenta de cobro, partes,
líneas y totales. Convertir **copia** la cotización al pedido; desde ahí son independientes. Mientras
el pedido sigue `Pending`, `PUT /orders/{orderId}` y `POST /orders/{orderId}/items` editan **las
líneas del pedido**, y la cotización `Converted` no cambia. Un pedido puede no tener cotización:
el manual (`POST /orders`, `source: "Manual"`) y el de una integración (`source: "Shopify"`) traen
`quotationId: null`.

## Endpoints

**El pedido se direcciona por su propio id.** De la cotización cuelgan sólo dos cosas: convertirla
en pedido (`POST /quotations/{id}/order`) y leer el pedido que salió de ella
(`GET /quotations/{id}/order`) — ahí todavía no hay un `orderId` que usar. Todo lo demás
—aprobar, anular, facturar, revertir la facturación, comprobantes, productos, editar y el cálculo
previo— va por
`/orders/{orderId}/…`, porque quien llega desde el listado de pedidos tiene el id del pedido y no
el de su cotización. Un `orderId` que no existe en el tenant responde **404
`order.order.not_found`** en todas ellas. Las rutas viejas `/quotations/{id}/order/...` **no
quedaron como alias**, pero la respuesta depende de si el segmento viejo existía: las seis con
segmento propio (`/approve`, `/cancel`, `/proofs`, `/proofs/{proofId}`, `/items`, `/preview`)
responden **404**, porque ese segmento ya no existe. `PUT /quotations/{id}/order` es distinto: ese
path —sin segmento adicional— sigue vivo, porque de ahí cuelgan `GET` (leer) y `POST`
(convertir); el `PUT` que se mudó a `/orders/{orderId}` responde ahí **405**, no 404.

Todo lo que cuelga de `/quotations/{id}/items...` sigue siendo de la cotización, no del pedido.

| Método | Ruta | Body | Notas |
|---|---|---|---|
| `GET` | `/quotations` | — (query: `clientId`, `advisorId`, `status`, `createdFrom`, `createdTo`, `page`, `pageSize`) | Paginado, sin líneas |
| `GET` | `/quotations/{id}` | — | Con líneas |
| `POST` | `/quotations` | `CreateQuotationRequest` (con `items`, `globalScaleFloor`, `isRetail` opcionales) | 201, arranca en `Draft` con las líneas que traiga |
| `POST` | `/quotations/preview` | `CreateQuotationRequest` | 200 `QuotationResponse` calculado **sin persistir** y sin gastar número: `id` vacío, `quotationNumber: ""`, `version: 0`. La vigencia ausente vuelve resuelta |
| `PATCH` | `/quotations/{id}` | `UpdateQuotationRequest` | Reemplaza el encabezado entero (no PATCH parcial pese al verbo) |
| `POST` | `/quotations/{id}/items` | `AddQuotationItemRequest` | Descuento se calcula solo por escala de la variante |
| `PUT` | `/quotations/{id}/items/{itemId}` | `UpdateQuotationItemRequest` | Re-resuelve el descuento para la nueva cantidad |
| `DELETE` | `/quotations/{id}/items/{itemId}` | — | |
| `POST` | `/quotations/{id}/send` | `SendQuotationRequest` | El PDF ya se subió a Storage antes de este llamado (ver abajo) |
| `POST` | `/quotations/{id}/mark-sent` | — (sin body) | 200 `QuotationResponse` en `Sent`. Marca como enviada una cotización que el asesor ya le hizo llegar al cliente por fuera de QEP (su propio WhatsApp, un correo). Genera y guarda el PDF, pero no lo publica ni manda nada. Deja en el historial `eventType: "MarkedSent"` (no `Sent`) y publica el mismo evento de envío para el embudo. Exige `quotations.quotation.manage`. 422 `quotation.quotation.not_draft`, `quotation.quotation.valid_until_required`, `quotation.billing.account_required`, `quotation.billing.identification_required`, `quotation.billing.person_type_required` y los del cliente (`quotation.quotation.client_not_found`, `client_incomplete`, `client_cuc_missing`, `client_inactive`) |
| `POST` | `/quotations/{id}/void` | — (sin body) | |
| `DELETE` | `/quotations/{id}` | — | 204 sin cuerpo. Elimina un borrador que nunca salió (borrado lógico: la fila queda con `deleted_at`; el número no se reutiliza). Exige `quotations.quotation.manage` e `If-Match` con `version` (428 sin él, 412 `concurrency.conflict` con una versión vieja). Deja la auditoría `quotation.quotation.deleted` en la misma transacción y publica `quotations.quotation.deleted.v1` para que Pipeline quite el vínculo con el negocio. Después, el detalle, la lista, el historial, el Excel y el informe no la muestran: el `GET` da 404 `quotation.quotation.not_found`, como un id inexistente. 409 `quotations.quotation.not_deletable` si no es `Draft`, tiene `sentAt`, tiene pedido derivado o es una cotización con plan de proyecto. 403 sin permiso o con la ruta de otro tenant |
| `GET` | `/quotations/{id}/order` | — | 200 `OrderDetailResponse`, el mismo de `GET /orders/{orderId}`. 404 si no se convirtió todavía |
| `POST` | `/quotations/{id}/order` | `ConvertQuotationToOrderRequest` | 201 `OrderDetailResponse` (el mismo de `GET /orders/{orderId}`: la pantalla dibuja el resumen sin pedir nada después) + `Location`. Copia la cotización a un pedido en `Pending` (`source: "Quotation"`) y la deja en `Converted`, en una sola operación. Las notas del pedido son un solo campo: `notes` las reemplaza tal cual; `null` u omitido hereda las de la cotización; `""` (o en blanco) deja el pedido sin notas |

Y los del pedido, siempre por su `orderId` (el `id` que devuelve la conversión, el listado
`GET /orders` o el detalle `GET /orders/{orderId}`):

| Método | Ruta | Body | Notas |
|---|---|---|---|
| `GET` | `/orders` | — (query: `clientId`, `advisorId`, `status`, `paymentStatus`, `convertedFrom`, `convertedTo`, `clientCuc`, `clientName`, `orderNumber`, `source`, `timeZone`, `fulfillmentStatus`, `invoiced`, `wholesaleApproval`, `page`, `pageSize`) | Paginado, `OrdersPageResponse`. `clientName` busca por «contiene» en el nombre o la razón social del cliente, sin distinguir mayúsculas ni tildes y sin comodines; en blanco no filtra. `fulfillmentStatus` es `NotPrepared` o `Prepared` (otro valor → 422 `order.order.fulfillment_status_invalid`); `invoiced` es `true` o `false` (otro valor → 422 `order.order.invoiced_invalid`); `wholesaleApproval` es `Pending` o `Approved` (otro valor → 422 `validation.failed` en `WholesaleApproval`). `source` es `Quotation`, `Manual` o `Shopify` (sin él, todos; otro valor → 422 `order.order.source_invalid`). `convertedFrom`/`convertedTo` cortan por la fecha del pedido, que ya es un día del tenant. `timeZone` se acepta y no mueve el corte; con un rango de fechas, una zona que no es IANA → 422 `order.time_zone_invalid` |
| `POST` | `/orders` | `CreateOrderRequest` | 201 `OrderDetailResponse` + `Location`. Pedido manual, sin cotización, en `Pending`. Exige `quotations.order.manage` y cliente completo con CUC |
| `POST` | `/orders/preview` | `CreateOrderRequest` (los comprobantes pueden ir sin `fileId`; `billingAccount` puede ir `null`) | 200 `OrderDetailResponse` calculado **sin persistir** y sin gastar número de pedido. Sin `billingAccount` se precia en la moneda por defecto del tenant, como una cotización sin cuenta, y `order.billingAccount` y `billingAccount` vuelven `null` |
| `GET` | `/orders/{orderId}` | — | 200 `OrderDetailResponse`: el pedido con sus datos, el cliente y el asesor resueltos, las líneas, la cotización de origen (si la hay) y el historial |
| `POST` | `/orders/{orderId}/approve` | — (sin body) | 200 `OrderResponse` en `Approved`. Sólo desde `Pending`; exige `quotations.order.approve` (admin y facturación, no el asesor: `quotations.order.manage` no alcanza) |
| `POST` | `/orders/{orderId}/cancel` | `CancelOrderRequest` | 200 `OrderResponse` en `Cancelled`. Desde `Pending` o `Approved`; exige `quotations.order.cancel` (sólo admin). Conserva `approvedAt`/`approvedBy` |
| `POST` | `/orders/{orderId}/invoice` | — (sin body) | 200 `OrderResponse` en `Invoiced`, con `invoicedAt`/`invoicedBy`. Sólo desde `Approved`; no exige el pago completo. Exige `quotations.order.invoice` (admin y facturación: `quotations.order.approve` no alcanza). Es sólo el estado: QEP no emite la factura |
| `POST` | `/orders/{orderId}/uninvoice` | — (sin body) | 200 `OrderResponse` de vuelta en `Approved`, con `invoicedAt`/`invoicedBy` en `null`. Sólo desde `Invoiced`; mismo permiso que facturar. No anula nada fuera de QEP |
| `POST` | `/orders/{orderId}/proofs` | `AddOrderPaymentProofsRequest` | 200 `OrderResponse`. Suma comprobantes y corrige monto o archivo de los ya cargados. Sólo con el pedido en `Pending` |
| `DELETE` | `/orders/{orderId}/proofs/{proofId}` | — | 200 `OrderResponse`. Quita un comprobante y recalcula `paymentStatus`. Sólo con el pedido en `Pending` |
| `POST` | `/orders/{orderId}/send` | `SendOrderRequest` **opcional**: `{ "recipient": "Customer" \| "Billing", "connectionId": uuid? }`; sin cuerpo o sin `recipient`, `Customer`; `connectionId` elige la conexión cuando hay varias disponibles para pedidos (spec 2026-11-09 D8), con las mismas reglas que la cotización | 200 `OrderDetailResponse`, con la entrada nueva en `history` (`eventType: "Sent"`, `details`: «Enviado por WhatsApp al cliente.» o «… a facturación.»). Manda el PDF del pedido por WhatsApp: al teléfono del cliente o al de la facturación propia del pedido. En `Pending`, `Approved` o `Invoiced`; no cambia el pedido (ni estado ni `version`). Exige `quotations.order.manage`. No exige cliente completo: basta que exista y tenga teléfono |
| `POST` | `/orders/{orderId}/items` | `AddOrderItemsRequest` | 200 `OrderDetailResponse`. Sólo con el pedido en `Pending`; suma líneas al pedido y recalcula `paymentStatus` contra el total nuevo |
| `PUT` | `/orders/{orderId}` | `SaveOrderEditsRequest` + header `If-Match: "<order.version>"` | 200 `OrderDetailResponse` + `ETag`. Guarda de una vez productos (lista completa), comprobantes (`add`/`update`/`removeIds`) y notas; `paymentStatus` lo deriva el servidor. Sin cambios reales responde 200 con la misma `version`. Sin `If-Match` → 428; versión vieja → 412 |
| `POST` | `/orders/{orderId}/preview` | `SaveOrderEditsRequest` (sin `fileId` en `add`) | 200 `OrderDetailResponse` recalculado **sin persistir**. `order.version` es la guardada; los comprobantes nuevos vuelven con `id`/`fileId` sintéticos que no se deben usar |
| `POST` | `/orders/export` | — (mismos filtros del listado por query string, `source` y `timeZone` incluidos) | 202: el Excel del listado llega por correo |
| `DELETE` | `/orders/{orderId}` | — + header `If-Match: "<order.version>"` | 204 sin cuerpo. Elimina un pedido que todavía no tiene consecuencias (borrado lógico: desaparece de listas y detalle, y su número no se reutiliza). Exige `quotations.order.manage` (428 sin `If-Match`, 412 `concurrency.conflict` con una versión vieja). Sólo `source` `Quotation` o `Manual`, `Open`, con el pago `PaymentPending`, sin comprobantes, sin preparar, sin facturar, sin factura en curso, sin guía viva de Coordinadora y sin estar ya en manos de la bodega; si no, 409 `quotations.order.not_deletable`. La cotización de origen queda `Converted`. Una segunda llamada responde 404 `order.order.not_found` |

## Formas de los DTOs

```ts
type CreateQuotationRequest = {
  clientId: string;
  validUntil: string | null;        // "yyyy-MM-dd"
  paymentMethod: string | null;
  taxPercentage: number | null;     // default 19.00 si se omite
  notes: string | null;
  overrides: { billingName, billingAddress, deliveryAddress, deliveryCity } | null; // todos string | null
};
// UpdateQuotationRequest: mismos campos, sin clientId (no se puede cambiar el cliente de una cotización)

// Spec 2026-10-17 (flete): lo acepta también el cuerpo de crear/guardar/previsualizar cotización y pedido,
// como `shipping`. Ausente = "no lo toques" (en recogida en tienda se limpia). Nada es obligatorio.
type ShippingRequest = {
  carrierId: string | null;
  freightChargeMode: "Charged" | "OnDelivery" | "Free" | null;
  freightAmount: number;            // con IVA incluido; entero en COP
};
// La contraentrega no va en `shipping`: es un medio de pago del documento (spec 2026-12-05). El cuerpo de crear/guardar/
// previsualizar cotización y pedido trae `paymentMode`; ausente, al crear nace "Prepaid" y al editar se conserva.
// Un `shipping.cashOnDelivery` que llegue se ignora. Las respuestas traen `paymentMode` a nivel del documento, nunca null.
type PaymentMode = "Prepaid" | "CashOnDelivery";
// Las respuestas devuelven `shipping` siempre, también en recogida:
type ShippingResponse = {
  isStorePickup: boolean;
  carrier: { id: string; name: string } | null;   // el nombre es la foto al elegirla
  chargeMode: "Charged" | "OnDelivery" | "Free" | null;
  freightAmount: number;
  freightTaxPercentage: number;     // foto de la tasa al fijar el envío; editar no la cambia. 0 fuera de COP
  freightSubtotal: number;
  freightTaxAmount: number;
};

// Spec 2026-10-20 §4: una línea vende una **variante**. Un producto sin opciones manda el id de su
// variante por defecto, que es el mismo del producto. Ver docs/superpowers/plans/2026-10-20-variantes-handoff.md.
type AddQuotationItemRequest = { variantId: string; quantity: number };
type UpdateQuotationItemRequest = { quantity: number };

type SendQuotationRequest = { pdfFileId: string };

type ConvertQuotationToOrderRequest = {
  paymentStatus: "FullPaymentReceived" | "PartialPaymentReceived" | "PaymentPending";
  notes: string | null;
  // `paidOn` (2026-10-08) es la fecha del soporte de pago que escribe quien adjunta el comprobante,
  // como fecha ISO sin hora (`"2026-10-06"`). Se guarda con el comprobante y es la que el Excel de
  // pedidos muestra en `Fecha Pago N`; sin ella el comprobante queda con `paidOn: null` y el Excel
  // cae a la fecha de subida. Que sea obligatoria es decisión pendiente. Mismo campo en
  // `POST /orders/{orderId}/proofs` y en `proofs.add` de `PUT /orders/{orderId}`. Al corregir un
  // comprobante que ya existe (`updatedProofs[]` y `proofs.update[]`) también viaja junto al
  // `amount`, y reemplaza la guardada: null o ausente la borra, no es un PATCH parcial.
  paymentProofs: { fileId: string; amount: number; paidOn?: string | null }[]; // vacío sólo permitido si paymentStatus = PaymentPending
};

type QuotationResponse = {
  id: string; quotationNumber: string; clientId: string; advisorId: string;
  status: "Draft" | "Sent" | "Voided" | "Expired" | "Converted";
  createdAt: string; validUntil: string | null; paymentMethod: string | null;
  subtotal: number; taxPercentage: number; taxAmount: number; discountAmount: number; total: number;
  notes: string | null;
  billingNameOverride: string | null; billingAddressOverride: string | null;
  deliveryAddressOverride: string | null; deliveryCityOverride: string | null;
  createdBy: string; updatedBy: string | null; updatedAt: string;
  sentAt: string | null; pdfFileId: string | null;
  // Las tres preguntas que la pantalla no reimplementa. `hasChangesSinceSent` (se editó después
  // del último envío) ya está adentro de `canBeConvertedToOrder`; viaja aparte para que el
  // detalle pueda decir *por qué* no se ofrece convertir, en vez de esconder el botón callado.
  canBeSent: boolean; hasChangesSinceSent: boolean; canBeConvertedToOrder: boolean;
  // `variantId` es lo que el guardado manda de vuelta; `productId`, el producto dueño de la variante.
  // `productName` es el nombre visible de la variante («Camiseta – M»), `productCode` su Code.
  items: { id, variantId, productId, productCode, productName, quantity, unitPrice, discountPercentage, discountAmount, subtotal, position }[];
};

type CancelOrderRequest = { reason: string }; // obligatorio, se recorta, máx. 500

// Spec 2026-10-15 §5.2: el mismo cuerpo que la pantalla arma para una cotización, más el estado de
// pago y los comprobantes. Precio, descuento por escala y tasa los resuelve el backend.
type CreateOrderRequest = {
  clientId: string;
  paymentMethod: string | null;
  notes: string | null;
  isRetail: boolean;
  globalScaleFloor: number | null;
  parties: QuotationPartiesRequest | null; // null: facturación y envío con los datos del cliente
  // Obligatoria en POST /orders (422 validation.failed, errors.billingAccount). En /orders/preview puede ir
  // null: la pantalla pinta el precio antes de elegir la empresa que factura.
  billingAccount: { companyId: string; bankName: string; accountNumber: string; currency: string } | null;
  items: { variantId: string; quantity: number }[]; // al menos uno, sin variantes repetidas
  paymentStatus: "FullPaymentReceived" | "PartialPaymentReceived" | "PaymentPending";
  paymentProofs: { fileId: string; amount: number; paidOn?: string | null }[]; // vacío sólo con PaymentPending
};

type OrderResponse = {
  id: string; orderNumber: string;
  source: "Quotation" | "Manual" | "Shopify";
  quotationId: string | null;          // null en un pedido manual o de una integración
  externalReference: string | null;    // "#1001" en uno de Shopify
  clientId: string; advisorId: string;
  status: "Pending" | "Approved" | "Cancelled" | "Invoiced";
  paymentStatus: string; paymentMethod: string | null; currency: string;
  isRetail: boolean; globalScaleFloor: number | null;
  billingUsesBusinessName: boolean; isStorePickup: boolean; billsToFinalConsumer: boolean;
  billingWithRetention: boolean | null; billingVatSurplus: boolean | null;
  customerVatSurplus: boolean;         // el valor efectivo: con consumidor final es false
  subtotal: number; taxPercentage: number; taxAmount: number; discountAmount: number;
  total: number; retentionAmount: number; netTotal: number;
  notes: string | null;                // sin tope de largo
  // null sólo en el cálculo previo sin cuenta (POST /orders/preview); un pedido guardado siempre la trae.
  billingAccount: { companyId: string; bankName: string; accountNumber: string; currency: string } | null;
  parties: QuotationPartyResponse[];   // las líneas no viajan acá: van en OrderDetailResponse.items
  convertedAt: string; convertedBy: string; // en un pedido manual o externo: cuándo y quién lo creó
  approvedAt: string | null; approvedBy: string | null;
  cancelledAt: string | null; cancelledBy: string | null; cancellationReason: string | null;
  invoicedAt: string | null; invoicedBy: string | null; // null si no está facturado
  ritualCollectionSyncId: string | null;
  createdAt: string; updatedAt: string;
  version: number; // el If-Match de PUT /orders/{orderId}
  // `uploadedAt` es el instante de la subida; `paidOn` la fecha del soporte que mandó el frontend
  // al adjuntar (2026-10-08), o null si no la trajo.
  paymentProofs: { id, fileId, amount, uploadedAt, paidOn: string | null }[];
};

type AddOrderItemsRequest = { toAdd: { variantId: string; quantity: number }[] }; // al menos uno

// Spec 2026-10-15 §6.2: la cotización ya no viaja. `items` son las líneas del pedido con su producto
// resuelto (mismo QuotationItemResponse de la cotización); `sourceQuotation` es null sin cotización.
type OrderDetailResponse = {
  order: OrderResponse;
  client: QuotationClientResponse | null;
  advisorName: string | null; advisorEmail: string | null;
  billingAccount: QuotationBillingResponse | null;
  items: QuotationItemResponse[];
  sourceQuotation: { id: string; quotationNumber: string } | null;
  history: { id: string; eventType: string; eventAt: string; memberId: string | null; memberName: string | null; details: string | null }[];
  availableFloors: number[];
};

type OrderListItemResponse = {
  id: string; orderNumber: string;
  quotationId: string | null; quotationNumber: string | null;
  clientId: string; clientName: string | null; advisorId: string; advisorName: string | null;
  status: string; paymentStatus: string; paymentMethod: string | null;
  convertedAt: string; currency: string; total: number;
  source: string; externalReference: string | null;
};
```

`advisorId`/`createdBy`/`updatedBy`/`convertedBy`/`approvedBy`/`cancelledBy`/`invoicedBy` son ids de **membership** (Tenancy), no el
`subject`/usuario — son valores distintos a propósito.

## Comprobantes de pago: se suben con el flujo de Storage

El PDF de envío ya no lo sube el cliente: lo genera el backend, y `POST /quotations/{id}/send` va sin
cuerpo (un `pdfFileId` que llegue se ignora). Los comprobantes de pago sí se suben con el flujo de
Storage que ya existe (`docs/integracion-imagenes-de-producto.md`, pasos 2-4: sesión → `PUT` al
storage → `complete`):

1. `POST /files` → `{ ownerId, ownerType, name, mimeType, sizeBytes }` → trae `uploadUrl`.
   `ownerType` es `"PaymentProof"`.
2. `PUT` directo a `uploadUrl` con los bytes.
3. `POST /files/{fileResourceId}/complete` → el archivo queda `Available`.
4. Usar ese `fileResourceId` como `fileId` de cada comprobante (convert, sumar comprobantes o
   `newFileId` de un reemplazo). Cada comprobante `PaymentProof` se adjunta **una sola vez**: el mismo
   archivo repetido en un request responde `422 validation.failed`, y uno que ya usa otro comprobante
   responde `422 order.payment_proof.file_not_available`. Para corregir, sube un archivo nuevo.

No hace falta publicar (paso 5 de esa guía). Un comprobante `PaymentProof` no se promueve: espera en
`staging/` y, si es imagen, `complete` ya lo deja en WebP de hasta 2000 px, así que el `mimeType` y la
extensión del `name` de su respuesta cambian. Con `Quotations:PaymentProofs:PublicLinks` encendida, el
backend copia cada comprobante nuevo al bucket público al convertir o al sumar comprobantes, para que
el Excel de pedidos lo enlace, y segundos después Storage borra el temporal. Desde ahí
`POST /files/{id}/download-url` de ese comprobante devuelve la URL pública, que el navegador **abre**
en vez de descargar con el nombre original. Un comprobante `User` sigue como antes. La respuesta de los
endpoints de pedidos no cambia.

Reemplazar el archivo de un comprobante (`updatedProofs[].newFileId`) o quitarlo
(`DELETE /orders/{orderId}/proofs/{proofId}`) borra, segundos después, el archivo que el pedido deja de usar: su
URL pública deja de abrir y un `PaymentProof` quitado ya no se puede volver a adjuntar
(`order.payment_proof.file_not_available`). Para corregir, sube un archivo nuevo.

- PDF de envío: sólo `application/pdf`.
- Comprobante de pago: `application/pdf`, `image/jpeg`, `image/png` o `image/webp`, hasta 10 MB.

## Códigos de error propios del módulo

| `code` | HTTP | Qué pasó |
|---|---|---|
| `quotation.quotation.client_not_found` / `client_incomplete` / `client_inactive` / `client_cuc_missing` | 422 | Cliente inválido al crear (también en `/quotations/preview`) o al convertir |
| `quotation.quotation.not_editable` | 422 | La cotización no está en `Draft`/`Sent` |
| `quotation.quotation.not_draft` | 422 | `send` o `mark-sent` sobre algo que no es `Draft` |
| `quotation.quotation.not_sent` | 422 | `void`/convertir sobre algo que no es `Sent` (void también acepta Draft) |
| `quotations.quotation.not_deletable` | 409 | `DELETE /quotations/{id}` sobre algo que no es un borrador que nunca salió: no es `Draft`, tiene `sentAt`, tiene pedido derivado o tiene plan de proyecto. Lleva el prefijo `quotations.` (el contrato de la tarjeta 604), no el `quotation.` de los demás |
| `quotations.order.not_deletable` | 409 | `DELETE /orders/{orderId}` sobre un pedido que ya tiene consecuencias: no está `Open`, viene de Shopify, de la tienda o del mayorista, tiene pago o comprobantes, está preparado o facturado, tiene una factura en curso, una guía viva de Coordinadora o ya está en manos de la bodega. Gana sobre el 412 de una versión vieja |
| `quotation.quotation.changed_since_sent` | 422 | Convertir una cotización editada después de su último envío: hay que reenviarla primero |
| `quotation.quotation.pdf_not_found` / `pdf_not_available` / `pdf_not_a_pdf` | 422 | Problema con el `pdfFileId` de `send` |
| `quotation.item.product_not_found` / `product_inactive` / `product_price_unavailable` | 422 | Variante inválida (inexistente, inactiva o de un producto inactivo, o sin precio en la moneda) al agregar una línea, a la cotización o al pedido (también en `POST /quotations` y `/quotations/preview` con `items`, en `POST /orders`, y en `/orders/preview` sin cuenta, contra la moneda por defecto del tenant) |
| `quotation.item.duplicate_product` | 422 | La variante ya está en la cotización: se cambia la cantidad de su línea, no se agrega otra. Dos tallas del mismo producto sí son dos líneas (en `POST /quotations` y `/quotations/preview`, una variante repetida en `items` llega antes como `validation.failed` con `errors.items`) |
| `quotation.retail.floor_not_allowed` | 422 | Cotización detal con piso de escala global en el mismo cuerpo (`POST /quotations`, `/quotations/preview`, `PUT /quotations/{id}` y su `/preview`) |
| `order.order.client_not_found` / `client_inactive` / `client_incomplete` / `client_cuc_missing` | 422 | `POST /orders` (y su `/preview`) con un cliente que no existe en el tenant, inactivo, incompleto o sin CUC |
| `order.order.items_required` | 422 | `POST /orders` sin líneas |
| `order.item.duplicate_product` | 422 | La variante ya está en el pedido (`POST /orders`, `PUT /orders/{orderId}`, `POST /orders/{orderId}/items`): se cambia la cantidad de su línea |
| `order.billing.account_required` | 422 | Pedido de una integración (Shopify) sin cuenta de cobro (`POST /orders` sin ella responde `validation.failed` con `errors.billingAccount`) |
| `order.billing.party_incomplete` / `order.shipping.party_incomplete` | 422 | La parte de facturación o de envío del pedido quedó incompleta |
| `order.billing.identification_required` | 422 | Una parte de facturación con nombre propio sin documento de identidad |
| `order.billing.tax_profile_required` | 422 | Una parte de facturación propia sin decir si practica retención y si tiene excedente de IVA |
| `order.time_zone_invalid` | 422 | `GET /orders` o `POST /orders/export` con un `timeZone` que no es un ID IANA |
| `order.order.source_invalid` | 422 | `GET /orders` o `POST /orders/export` con un `source` que no es `Quotation`, `Manual` ni `Shopify` |
| `order.order.not_pending` | 422 | El pedido ya está `Approved`, `Invoiced` o `Cancelled`: no admite comprobantes (`/orders/{orderId}/proofs`), productos (`/orders/{orderId}/items`), edición (`PUT /orders/{orderId}` y su `/preview`) ni otra aprobación |
| `concurrency.conflict` | 412 | `PUT /orders/{orderId}` con un `If-Match` que ya no es la `version` del pedido, o cualquiera de `/approve`, `/cancel`, `/invoice` y `/uninvoice` que choca con otro cambio simultáneo sobre el mismo pedido: otra persona lo cambió. Recargar |
| `precondition.if_match_required` | 428 | `PUT /orders/{orderId}` sin `If-Match` o con un valor que no es un número positivo |
| `order.order.not_found` | 404 | El `orderId` de la ruta no existe en este tenant. Lo devuelven todas las acciones de `/orders/{orderId}/…` |
| `order.order.already_cancelled` | 422 | `POST /orders/{orderId}/cancel` sobre un pedido ya `Cancelled`, o `POST /orders/{orderId}/send` sobre un pedido anulado |
| `order.order.recipient_invalid` | 422 | `POST /orders/{orderId}/send` con un `recipient` que no es `Customer` ni `Billing` |
| `order.order.billing_phone_missing` | 422 | `POST /orders/{orderId}/send` con `recipient: "Billing"` y el pedido factura a los datos del cliente (o su parte de facturación no tiene teléfono). No ofrezcas «facturación» sin una parte de facturación propia |
| `order.whatsapp.recipient_missing` | 422 | `POST /orders/{orderId}/send`: el destinatario elegido no tiene un teléfono utilizable. Completa el teléfono del cliente o elige otro destinatario |
| `order.whatsapp.no_channel` | 422 | `POST /orders/{orderId}/send` en un tenant sin conexión disponible para pedidos (spec 2026-11-09 D6): Meta con plantilla `qep_pedido` aprobada, o Zenvia activa, habilitada por el operador y con `templateId` **y** `orderTemplateId`. Se arregla en Integraciones, no en el pedido. Llega antes de generar el PDF |
| `order.whatsapp.channel_required` | 422 | `POST /orders/{orderId}/send` con más de una conexión disponible para pedidos y sin elección guardada ni `connectionId`: hay que mandar `connectionId` (la lista sale de `GET /quotations/whatsapp-channels?document=order`). Llega antes de generar el PDF |
| `order.whatsapp.channel_already_set` | 422 | `POST /orders/{orderId}/send` con un `connectionId` distinto de la elección guardada del tenant (el mismo id se acepta). Se cambia desde Configuración |
| `order.whatsapp.channel_unavailable` | 422 | `POST /orders/{orderId}/send` con un `connectionId` que no está entre las conexiones disponibles para pedidos |
| `order.whatsapp.not_configured` | 422 | Chequeo defensivo del sender de Zenvia (la conexión llegó sin `orderTemplateId`); la selección ya no lo produce, esa conexión simplemente no está disponible para pedidos |
| `order.whatsapp.send_failed` | 422 | `POST /orders/{orderId}/send`: Zenvia o Meta rechazó el mensaje (`template_not_approved` si la plantilla de pedido de Meta dejó de estar aprobada). Se puede reintentar |
| `order.send.failed` | 422 | `POST /orders/{orderId}/send` falló por algo que no es de dominio (PDF, publicación, red, base); el mensaje nombra el paso. Se puede reintentar; si el paso es `Persistence`, el WhatsApp ya salió |
| `order.order.cancellation_reason_required` | 422 | `POST /orders/{orderId}/cancel` con el campo `reason` ausente, `null`, vacío o en blanco. Código de dominio, sin `errors`. Un request sin body no llega hasta acá: el binding lo rechaza con `400` |
| `order.order.cancellation_reason_too_long` | 422 | `POST /orders/{orderId}/cancel` con `reason` de más de 500 caracteres ya recortado. Código de dominio, sin `errors` |
| `order.order.already_invoiced` | 422 | `POST /orders/{orderId}/cancel` sobre un pedido `Invoiced`, con o sin motivo: primero se revierte la facturación |
| `order.order.not_approved` | 422 | `POST /orders/{orderId}/invoice` sobre un pedido que no está `Approved` (`Pending`, `Cancelled` o ya `Invoiced`) |
| `order.order.not_invoiced` | 422 | `POST /orders/{orderId}/uninvoice` sobre un pedido que no está `Invoiced` |
| `order.order.payment_proof_required` | 422 | `POST /quotations/{id}/order` o `POST /orders` sin comprobantes y el pago no es `PaymentPending`; en `POST /orders/{orderId}/proofs`, ni `paymentProofs` ni `updatedProofs` traen nada |
| `order.payment_proof.file_not_found` / `file_not_available` / `file_type_not_allowed` / `file_too_large` | 422 | Problema con un comprobante nuevo |
| `order.payment_proof.amount_invalid` | 422 | Un comprobante (nuevo o corregido en `updatedProofs`) con monto ≤ 0 |
| `order.payment_proof.not_found` | 422 | `updatedProofs` referencia un `proofId` que no es de este pedido |
| `quotations.carrier.not_found` | 404 | El `carrierId` de la ruta no existe en este tenant (`PUT /carriers/{carrierId}`, `activate`, `deactivate`) |
| `quotations.carrier.name_required` / `name_too_long` | 422 | El nombre de la transportadora llegó vacío o pasa de 60 caracteres. Escríbelo de nuevo, más corto si hace falta |
| `quotations.carrier.name_taken` | 422 | Otra transportadora del tenant —activa **o inactiva**— ya usa ese nombre o alguno de los externos, comparados sin mayúsculas ni tildes. Cambia el nombre, o reactiva la que ya existe |
| `quotations.carrier.too_many_external_names` / `external_name_too_long` / `external_name_duplicated` | 422 | Los nombres externos (cómo llama el ERP a la transportadora) pasan de 20, algún nombre pasa de 120 caracteres, o hay dos iguales o vacíos. Depura la lista |
| `quotations.carrier.order_mismatch` | 422 | `PUT /carriers/order` sin la lista completa de ids: el orden se manda entero, con todas las transportadoras del tenant, activas e inactivas. Recarga `GET /carriers` y reenvía |
| `quotations.freight_tax_rate.not_found` | 422 | `PUT /carriers/freight-tax-rate` con una tasa que no es de este tenant. Elige una de las del catálogo |
| `quotations.freight_tax_rate.inactive` | 422 | La tasa elegida para el IVA del envío está desactivada en Catálogo. Elige una activa |
| `quotation.quotation.shipping_not_allowed_on_pickup` / `order.order.shipping_not_allowed_on_pickup` | 422 | La entrega es recoger en tienda y el cuerpo trae transportadora o valor de envío. Quítalos, o cambia la entrega a envío |
| `quotation.quotation.freight_amount_invalid` / `order.order.freight_amount_invalid` | 422 | El valor del envío es negativo, o en COP trae decimales. Escribe pesos enteros y positivos |
| `quotation.quotation.freight_amount_required` / `order.order.freight_amount_required` | 422 | `Charged` con valor 0. Escribe el valor, o elige `Free` si el envío no se cobra |
| `quotation.quotation.freight_amount_not_allowed` / `order.order.freight_amount_not_allowed` | 422 | Un valor mayor que 0 con `Free` o sin modo de envío. Pon el modo (`Charged` u `OnDelivery`), o deja el valor en 0 |
| `quotation.quotation.freight_charge_mode_invalid` / `order.order.freight_charge_mode_invalid` | 422 | `freightChargeMode` no es `Charged`, `OnDelivery` ni `Free`: ni otra capitalización ni números |
| `quotation.quotation.freight_charge_mode_disabled` / `order.order.freight_charge_mode_disabled` | 422 | Elegir o cambiar a un `freightChargeMode` que el tenant apagó en Configuración › Transportadoras (`freightChargeModes[].isEnabled: false` en `GET /shipping-options`). Elige uno activo, o quita el modo (`null`). Un modo que el documento ya tenía y se apagó después no da este error mientras no lo cambies, y la conversión lo copia igual |
| `quotation.quotation.carrier_not_available` / `order.order.carrier_not_available` | 422 | La transportadora no existe en el tenant o está inactiva. Recarga `GET /shipping-options` y elige una de la lista. Una transportadora que el documento ya tenía y se apagó después no da este error mientras no la cambies |
| `quotation.quotation.cash_on_delivery_not_supported` / `order.order.cash_on_delivery_not_supported` | 422 | Contraentrega (`paymentMode: "CashOnDelivery"`) con una transportadora que no recauda (`supportsCashOnDelivery: false`); el error trae `errors.paymentMode`. Elige otra, o quita la contraentrega |
| `order.order.cash_on_delivery_pending_only` | 422 | Prender la contraentrega (`paymentMode`) en un pedido que ya tiene comprobantes o cuyo pago no está en `PaymentPending`; el error trae `errors.paymentMode`. Sólo se cobra contra entrega lo que todavía no se ha pagado |
| `quotation.quotation.freight_tax_rate_missing` / `order.order.freight_tax_rate_missing` | 422 | Cobrar un envío en COP (`Charged` con valor) cuando el tenant no tiene tasa de IVA del envío, o la que tenía está desactivada. Un administrador la fija en Configuración › Transportadoras |
| `validation.failed` | 422 | Errores de campo, viene con `errors` |

---

Fuente: `src/Modules/Quotations/Modules.Quotations.Api/*.cs`,
`src/Modules/Quotations/Modules.Quotations.Application/*Dtos.cs`,
`src/Api/ApiExceptionHandler.cs`.
