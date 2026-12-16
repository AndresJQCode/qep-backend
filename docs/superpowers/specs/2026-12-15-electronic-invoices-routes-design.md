# Facturación electrónica: rutas neutras de la factura del pedido (rebanada 3 de 7)

- Fecha: 2026-12-15
- Tarjeta: 503 — «[backend] Facturación electrónica: rutas neutras de la factura del pedido»
- Rama: `feature/electronic-invoices-routes` (worktree `qep-backend-worktrees/electronic-invoices-routes`, desde `develop` `cc392ecd6`)
- Spec anterior: [`2026-12-15-invoicing-facturas-y-tandas-puerto-design.md`](2026-12-15-invoicing-facturas-y-tandas-puerto-design.md) (rebanada 2)
- Estado: plan cerrado (los specs no piden aprobación, decisión del owner del 2026-12-06)

## 1. Qué y por qué

Copia literal del pedido (tarjeta):

> Qué y por qué. Rutas que no nombran a Siigo para facturar desde el pedido, con el proveedor en la respuesta. Necesidad:
> https://trello.com/c/5uc6XOmg. Rebanada 3 de 7.
>
> Prototipo: https://claude.ai/artifact/HU3wRGeDbtNrDJuCZhvn8X, mesas `4-despues-pedido`, `4v-despues-sin-proveedor`,
> `5-despues-plazo-vencido`.
>
> Contrato aprobado por el owner (2026-12-15, https://trello.com/c/5uc6XOmg): bajo
> `/api/v1/tenants/{tenantId}/orders/{orderId}/electronic-invoices`, con `invoicing.invoice.issue` (propuesto). Son las mismas acciones de
> `/siigo-invoice` (ya existe), con el mismo cuerpo y comportamiento:
> - `GET /availability` → los campos de hoy (`available`, `reason`, `queuedBatchId`) más `companyName` y `provider: { key, name } | null`;
>   `provider` nulo = la empresa no tiene proveedor.
> - `GET /preview`, `GET /`, `GET /{invoiceId}/pdf`, `POST /{invoiceId}/send-whatsapp`, `POST /stamp?kind=`, `POST /resolve`,
>   `POST /annulment`.
> - Cada factura lleva los campos de hoy con dos cambios: suma `provider: { key, name }` (nunca nulo: es con el que se emitió) y
>   `siigoTotal` pasa a `providerTotal`.
> - `POST /invoicing/batches` y `GET /invoicing/batches/{batchId}` (propuesto): el pedido emite y sigue con una tanda de un pedido. Cuerpo y
>   respuesta de `/siigo/invoice-batches`; cada ítem suma `provider: { key, name } | null` y `siigoErrors` pasa a `providerErrors`.
> - Errores: los de hoy con el mismo status y prefijo neutro: `siigo.invoice.*` → `invoicing.invoice.*`, `siigo.invoice_batch.*` →
>   `invoicing.batch.*`, `siigo.connection_unavailable` → `invoicing.connection_unavailable`, `siigo.unavailable` →
>   `invoicing.provider_unavailable`.
> - Lo que no cambia: las rutas `/siigo-invoice` y `/siigo/invoice-batches`, con sus nombres y códigos, hasta la rebanada 7.
>
> Fuera de esta rebanada: lista de tandas y facturar varios (4); factura de un proveedor anterior con la conexión pausada (5).
> Habilita: https://trello.com/c/J0TCYOeL. Decisiones pendientes del owner: ninguna.

Criterios de aceptación (los de la tarjeta, tal cual):

- **CA-1.** Las rutas viejas y las nuevas dan el mismo resultado sobre el mismo pedido.
- **CA-2.** Un pedido cuya empresa no tiene proveedor responde `available: false` con `provider: null` y el nombre de la empresa.
- **CA-3.** Con el plazo seguro de reenvío vencido, `canResend` es `false` y `canResolve` es `true`, según el plazo que declara el proveedor.
- **CA-4.** Con el proveedor ficticio de las pruebas, ninguna respuesta nombra a Siigo en campos ni códigos.

Prototipo: https://claude.ai/artifact/HU3wRGeDbtNrDJuCZhvn8X, mesas `4-despues-pedido`, `4v-despues-sin-proveedor`, `5-despues-plazo-vencido`

Necesidad: https://trello.com/c/5uc6XOmg

Evidencia: API

### Lo verificado en el código (develop `cc392ecd6`)

| Hecho | Dónde |
| --- | --- |
| H1. El permiso `invoicing.invoice.issue` existe (`InvoicingPermissions.InvoiceIssue`) con su política, que exige **sólo** ese permiso (sin el alias `siigo.invoice.issue`). Su `PermissionDefinition` lleva `RequiredModules: [invoicing]`. | `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPermissions.cs`; `src/Bootstrapper/Registration/InvoicingRegistration.cs` 90-99 y 119-121 |
| H2. Los casos de uso de facturas y tandas ya están en Invoicing y autorizan con `InvoicingAccess` (permiso **o** alias `siigo.invoice.issue`, módulo `invoicing` **o** alias `siigo`). | `Invoices/InvoiceSupport.cs` 14-20; `InvoicingAccess.cs`; `InvoicingRegistration.cs` 62-65 |
| H3. Las rutas viejas despachan esos casos de uso por `SiigoInvoicingGateway`, que mapea `InvoiceDto.ProviderTotal → SiigoTotal`, `InvoiceBatchItemDto.ProviderErrors → SiigoErrors` y traduce cada código con `SiigoLegacyCodes`. La traducción de excepciones (`Translate`) cubre `DomainException`, `ResourceNotFoundException`, `ResourceConflictException` y `ServiceUnavailableException`, **no** `UpstreamServiceException`. | `src/Bootstrapper/SiigoInvoicingGateway.cs` 78-98; `src/Bootstrapper/SiigoLegacyCodes.cs` |
| H4. `InvoiceDto` ya trae `ProviderTotal` y no trae proveedor. `InvoiceBatchItemDto` ya trae `ProviderErrors` y no trae proveedor. | `Invoices/InvoiceDto.cs`; `Batches/InvoiceBatches.cs` 107-122 |
| H5. Los códigos de tanda de Invoicing son `invoicing.invoice_batch.*` y el 503 es `invoicing.unavailable` (`InvoicingErrorCodes.Unavailable`); el contrato pide `invoicing.batch.*` e `invoicing.provider_unavailable`. `invoicing.invoice_batch.forbidden` e `invoicing.unavailable` se **guardan** en `invoicing.invoice_batch_items.error_code` (`InvoicingBatchItemInvoker` 62, 105-111). | `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoicingErrorCodes.cs` 27, 130-142 |
| H6. La rebanada 2 está «En `develop` sin push» (no desplegada): en producción no hay filas con códigos `invoicing.*`. Las filas de antes de la mudanza guardan `siigo.invoice.*`, `siigo.invoice_batch.*`, `siigo.unavailable` y `siigo.connection_unavailable` (no se reescriben, regla de `invoicing.md`). | `docs/estado.md` fila 31; `.claude/rules/invoicing.md` «Los `error_code` guardados…» |
| H7. `InvoiceDto.ErrorCode` e `InvoiceBatchItemDto.ErrorCode` devuelven el código **guardado** tal cual: una fila vieja sale con `siigo.invoice.*` por cualquier ruta que lea Invoicing. | `InvoiceDto.cs` 81; `InvoiceBatches.cs` 148 |
| H8. `SiigoInvoicingProvider.Translating` sólo traduce `siigo.connection_unavailable` (409) y `siigo.invoice.payments_mismatch` (422). Pasan sin traducir: `siigo.invoice.payments_exceed_total` (`SiigoInvoiceBuilder` 107), `siigo.unavailable` (503; `SiigoApiClient` 193, 341, 346, 520: cliente sin id, PDF vacío o ilegible, sin respuesta) y los 502 `siigo.invoice.siigo_service` / `siigo.unexpected_response` (`SiigoApiClient.UnexpectedAnswer`, 533). | `src/Bootstrapper/SiigoInvoicingProvider.cs` 175-189 |
| H9. `SiigoInvoicingOperations.StampAsync` devuelve `Rejected` con el código `siigo.invoice.stamp_rejected` cuando Siigo no da errores, y `StampInvoiceHandler` lo guarda en `error_code`. | `Modules.Siigo.Application/Invoicing/SiigoInvoicingOperations.cs` 130, 256-257; `Invoices/StampInvoice.cs` 72-73 |
| H10. La vista previa vieja (`PreviewSiigoInvoiceHandler`) arma con `SiigoInvoiceBuilder.Build(input, settings, null)`, **anota** la ciudad del exterior sin vincular (`SiigoForeignCityAnnotation`) y devuelve los pagos de cada borrador con `siigoPaymentTypeId`. No llama a Siigo. Orden de sus 422: moneda → empresa → conexión configurada. | `Modules.Siigo.Application/Invoicing/PreviewSiigoInvoice.cs`; `SiigoInvoiceSupport.LoadAsync` |
| H11. `InvoicePreparationMode.Check` no lo usa nadie (ni `src` ni `tests`). `SiigoPreparationMode.Check` no anota la ciudad; sólo `Issue` lo hace. `PreparedInvoice` no lleva los pagos del borrador. | `InvoicingProviderContracts.cs` 15-23, 40; `SiigoInvoicingOperations.cs` 161-166 |
| H12. La disponibilidad vieja (`SiigoInvoiceAvailabilityHandler`): moneda → empresa → configuración de la conexión de la empresa → credenciales; no arma ni llama a Siigo. `queuedBatchId` sale de `IInvoiceBatchRepository.FindOpenBatchIdAsync` (por `ISiigoInvoicing.FindQueuedBatchIdAsync`). | `Modules.Siigo.Application/Invoicing/SiigoInvoiceAvailability.cs` |
| H13. La emisión de Invoicing ya decide en otro orden: pedido → empresa (`no_company`) → asignación (`no_connection`) → `PrepareAsync`, donde el proveedor rechaza la moneda (`Refused(CurrencyUnsupported)`) o la conexión sin configuración (`Refused(NotConfigured)` → `no_connection`). | `Invoices/IssueInvoice.cs` 196-236 |
| H14. El cuerpo viejo de la tanda nombra al proveedor (`payments[].siigoPaymentTypeId`, `SiigoEndpoints` 533) y su 422 devuelve `errors["payments[0].siigoPaymentTypeId"]`. El comando de Invoicing ya se llama `ProviderPaymentTypeId` (`InvoicePaymentInput`, `IssueInvoice.cs` 11) y su validador da `payments[0].providerPaymentTypeId`. | `src/Modules/Siigo/Modules.Siigo.Api/SiigoEndpoints.cs` 533-538; `Invoices/IssueInvoice.cs` 24-44 |
| H15. El grupo `/api/v1/tenants/{tenantId}/invoicing` de `InvoicingEndpoints` exige `invoicing.settings.manage`: las tandas necesitan su propio grupo con `invoicing.invoice.issue`. | `src/Modules/Invoicing/Modules.Invoicing.Api/InvoicingEndpoints.cs` 19-22 |
| H16. Ya existen: `InvoicingProviderRefDto(Key, Name)`, `InvoiceMissingDto`, `IInvoicingCompanyDirectory.FindAsync` (nombre de la empresa), `FakeInvoicingProvider` (clave `fake`, nombre «Proveedor de pruebas», plazos 1 h / 2 min / 3 min) y `ApiEvidence.WriteAsync`. | `InvoicingDtos.cs` 7; `InvoiceExceptions.cs` 16; `InvoicingPorts.cs` 95-100; `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/FakeInvoicingProvider.cs`; `tests/Shared/ApiEvidence.cs` |
| H17. `docs/glosario.md` ya tiene **Facturación electrónica**, **Proveedor de facturación** y **Tanda de facturación**. | `docs/glosario.md` 65, 95, 121 |

## 2. Diseño

### Glosario

| Término | Nombre en código | Dónde |
| --- | --- | --- |
| **Proveedor de facturación** (`InvoicingProvider`): Servicio externo con el que una **Empresa** emite sus facturas. _Evitar:_ proveedor, a secas. | `IInvoicingProvider`; en las respuestas, `provider: { key, name }` (`InvoicingProviderRefDto`) | `Modules.Invoicing.Application` |
| **Tanda de facturación** (`InvoiceBatch`): Grupo de pedidos que se mandan a facturar juntos. | `InvoiceBatch`; rutas `/invoicing/batches` | `Modules.Invoicing.Domain`, `Modules.Invoicing.Api` |
| Factura (la fila de un documento legal pedido al proveedor) | `Invoice`, `InvoiceDto`; rutas `…/electronic-invoices` | `Modules.Invoicing.*` |
| Disponibilidad (si el pedido se puede facturar ya, y con qué) | `InvoiceAvailabilityDto` | `Modules.Invoicing.Application` |

Los dos términos de la tarjeta ya están en `docs/glosario.md` (H17): no se toca.

### Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón |
| --- | --- | --- |
| `ElectronicInvoiceEndpoints` (`MapElectronicInvoiceEndpoints`): grupo `/api/v1/tenants/{tenantId:guid}/orders/{orderId:guid}/electronic-invoices` y grupo `/api/v1/tenants/{tenantId:guid}/invoicing/batches`, los dos con `RequireAuthorization(InvoicingPermissions.InvoiceIssue)` | `Modules.Invoicing.Api` | Minimal API delgada que despacha por `IRequestDispatcher`, como `SiigoEndpoints` |
| `GetInvoiceAvailabilityQuery` / `GetInvoiceAvailabilityHandler` / `InvoiceAvailabilityDto` | `Modules.Invoicing.Application/Invoices/GetInvoiceAvailability.cs` | CQ propio; doble capa (`InvoiceSupport.AuthorizeAsync`) |
| `PreviewInvoiceQuery` / `PreviewInvoiceHandler` / `InvoicePreviewDto`, `InvoiceDraftDto`, `InvoiceDraftPaymentDto`, `InvoiceTotalsMismatchDto` | `Modules.Invoicing.Application/Invoices/PreviewInvoice.cs` | CQ propio; habla con el proveedor sólo por `IInvoicingProvider.PrepareAsync(Preview)` |
| `InvoiceDto.Provider` e `InvoiceBatchItemDto.Provider` | `Modules.Invoicing.Application` | BFF: el motivo va en el comentario del DTO |
| `InvoicingStoredCodes` + `InvoicingStoredCodeAlias(string Stored, string Code)` | `Modules.Invoicing.Application/InvoicingStoredCodes.cs` | Servicio con alias registrados desde Bootstrapper, igual que `InvoicingAccess` + `InvoicingAccessAlias` |
| Renombre de códigos (`invoicing.batch.*`, `invoicing.provider_unavailable`) y códigos nuevos (`invoicing.invoice.stamp_rejected`, `invoicing.unexpected_response`) | `Modules.Invoicing.Domain/InvoicingErrorCodes.cs` | Contrato de códigos; mapeo HTTP central en `ApiExceptionHandler` |
| Puerto ampliado: `InvoicePreparationMode.Preview` (reemplaza `Check`, sin uso), `PreparedInvoice.Payments` (`PreparedPayment`), `IInvoicingProvider.RefusalForAsync`, `InvoiceStampResult.Rejected.ErrorCode` nulable | `Modules.Invoicing.Application/InvoicingPorts.cs`, `InvoicingProviderContracts.cs` | Puerto + adaptador en Bootstrapper |
| `SiigoInvoicingProvider`: traduce **toda** excepción de Siigo con código `siigo.*` a su gemela neutra; implementa `RefusalForAsync` y los pagos del borrador | `src/Bootstrapper/SiigoInvoicingProvider.cs` | Traducción en el borde (como `SiigoUnitOfWork.Translate`) |
| `SiigoInvoicingOperations`: modo `Preview` (anota la ciudad, no crea el cliente) y `RefusalForAsync` | `Modules.Siigo.Application/Invoicing/SiigoInvoicingOperations.cs` | Servicio público de Siigo para el adaptador |
| `SiigoLegacyCodes`: gemelos nuevos y `StoredAliases()` (la tabla al revés) | `src/Bootstrapper/SiigoLegacyCodes.cs` | Tabla explícita, una sola fuente |
| `SiigoInvoicingGateway.Translate`: caso `UpstreamServiceException` | `src/Bootstrapper/SiigoInvoicingGateway.cs` | Traducción en el borde |

### Las rutas nuevas

Todas con `invoicing.invoice.issue` (H1) y la doble capa de siempre: la política y, en el handler, `InvoiceSupport.AuthorizeAsync` (tenant de
la ruta, permiso o alias, módulo o alias; 403, nunca 404). La política exige sólo el permiso nuevo, como dice el contrato: un rol que hoy
sólo tenga `siigo.invoice.issue` entra por la ruta vieja y no por la nueva. `GrantInvoicingPermissions` (rebanada 1) ya dio el permiso nuevo
a los roles que tenían el viejo; no se agrega alias a la política.

| Ruta | Despacha | Respuesta |
| --- | --- | --- |
| `GET …/electronic-invoices/availability` | `GetInvoiceAvailabilityQuery` | 200 `InvoiceAvailabilityDto` |
| `GET …/electronic-invoices/preview` | `PreviewInvoiceQuery` | 200 `InvoicePreviewDto` |
| `GET …/electronic-invoices/` | `GetInvoicesQuery` (existe) | 200 `InvoiceDto[]` |
| `GET …/electronic-invoices/{invoiceId:guid}/pdf` | `GetInvoicePdfQuery` (existe), `FallbackName` por defecto (`"factura"`) | 200 `application/pdf` |
| `POST …/electronic-invoices/{invoiceId:guid}/send-whatsapp` | `SendInvoiceWhatsAppCommand` (existe) | 204 |
| `POST …/electronic-invoices/stamp?kind=` | `StampInvoiceCommand` (existe) | 200 `InvoiceDto` |
| `POST …/electronic-invoices/resolve` (cuerpo `{ kind, outcome, number }`, el mismo de hoy) | `ResolveInvoiceCommand` (existe) | 200 `InvoiceDto` |
| `POST …/electronic-invoices/annulment` | `ConfirmInvoiceAnnulmentCommand` (existe) | 200 `InvoiceDto[]` |
| `POST /api/v1/tenants/{tenantId}/invoicing/batches` (cuerpo `{ orderIds, payments? }`) | `CreateInvoiceBatchCommand` (existe) | 202 `InvoiceBatchDto` |
| `GET /api/v1/tenants/{tenantId}/invoicing/batches/{batchId:guid}` | `GetInvoiceBatchQuery` (existe) | 200 `InvoiceBatchDto` |

Los `.Produces`/`.ProducesProblem` de cada ruta copian los de su gemela en `SiigoEndpoints` (115-220). El cuerpo de la tanda es
`ElectronicInvoiceBatchRequest(IReadOnlyList<Guid>? OrderIds, IReadOnlyList<ElectronicInvoicePaymentRequest?>? Payments = null)` con
`ElectronicInvoicePaymentRequest(string? Kind, Guid? ProofId, string? ProviderPaymentTypeId)`, opcional en el binding como el viejo (lo que
falta es 422 con `errors`) y con el mismo `MapElements` que conserva un elemento nulo para que lo rechace el validador en su campo. El de
resolver es `ElectronicInvoiceResolveRequest(string? Kind, string? Outcome, string? Number)`. **Desviación 1:** el campo del cuerpo
`siigoPaymentTypeId` se llama `providerPaymentTypeId` (ver «Desviaciones»).

`ListInvoiceBatchesQuery` (lista de tandas) **no** se publica: es de la rebanada 4.

### La disponibilidad (CA-2)

```csharp
public sealed record GetInvoiceAvailabilityQuery(Guid TenantId, Guid OrderId) : IQuery<InvoiceAvailabilityDto>;

public sealed record InvoiceAvailabilityDto(
    bool Available,
    string? Reason,
    Guid? QueuedBatchId,
    string? CompanyName,
    InvoicingProviderRefDto? Provider);
```

Nota BFF del DTO: `companyName` y `provider` van porque la pantalla del pedido dice «La empresa X no tiene proveedor» o «Facturar con Y» sin
pedir la lista de empresas ni la asignación (no tiene permiso de configuración); `provider` nulo es «sin proveedor», no un error.

`GetInvoiceAvailabilityHandler(IExecutionContext, ITenantModules, InvoicingAccess, IInvoicingOrders, IInvoicingCompanyDirectory,
ICompanyInvoicingProviderRepository, IEnumerable<IInvoicingProvider>, IInvoiceBatchRepository)`, en este orden:

1. `InvoiceSupport.AuthorizeAsync` (403).
2. `queuedBatchId = batches.FindOpenBatchIdAsync(tenant, order)`.
3. `orders.FindForInvoicingAsync` (las 422 de la marca manual, como hoy); `null` → 404 `order.order.not_found`.
4. Sin `CompanyId` → `(false, invoicing.invoice.no_company, queuedBatchId, null, null)`.
5. `companyName = companies.FindAsync(...)?.Name`.
6. Sin asignación con `ProviderKey` y `ConnectionId` → `(false, invoicing.invoice.no_connection, queuedBatchId, companyName, null)` (**CA-2**).
7. `provider` = el registrado con esa clave; no registrado → `(false, invoicing.connection_unavailable, …, companyName,
   new(key, key))`.
8. `provider.RefusalForAsync(tenant, connection, order.Currency)`: `CurrencyUnsupported` → `invoicing.invoice.currency_unsupported`;
   `NotConfigured` → `invoicing.invoice.no_connection`; los dos con `provider` lleno.
9. `provider.EnsureConnectionUsableAsync`: `InvoicingConnectionUnavailableException` → `invoicing.connection_unavailable` con `provider` lleno.
10. Si no → `(true, null, queuedBatchId, companyName, provider)`.

No escribe, no arma la factura ni llama al proveedor por HTTP, igual que hoy. **Desviación 3:** el orden es el de la emisión (H13), no el
de la ruta vieja (H12).

`RefusalForAsync` es nuevo en el puerto:

```csharp
/// <summary>Sin armar nada ni llamar al proveedor: si esa conexión podría facturar un pedido en esa moneda. <c>null</c> = sí.</summary>
Task<InvoicePreparationRefusal?> RefusalForAsync(Guid tenantId, Guid connectionId, string currency, CancellationToken cancellationToken);
```

Siigo: moneda distinta de `COP` → `CurrencyUnsupported`; la conexión sin `siigo.settings` → `NotConfigured`; si no, `null`
(`SiigoInvoicingOperations.RefusalForAsync`, sobre `ISiigoSettingsRepository`, la misma lectura que hoy hace `LoadAsync`).

### La vista previa

```csharp
public sealed record PreviewInvoiceQuery(Guid TenantId, Guid OrderId) : IQuery<InvoicePreviewDto>;
public sealed record InvoiceDraftPaymentDto(Guid? ProofId, string ProviderPaymentTypeId, decimal Value, DateOnly DueDate);
public sealed record InvoiceDraftDto(string Kind, decimal Total, IReadOnlyList<InvoiceDraftPaymentDto> Payments);
public sealed record InvoiceTotalsMismatchDto(decimal QepTotal, decimal ComputedTotal);
public sealed record InvoicePreviewDto(
    IReadOnlyList<InvoiceDraftDto> Drafts, IReadOnlyList<InvoiceMissingDto> Missing, InvoiceTotalsMismatchDto? TotalsMismatch);
```

`PreviewInvoiceHandler`: autoriza; pedido (`FindForInvoicingAsync`); sin empresa → 422 `invoicing.invoice.no_company`; sin asignación →
422 `invoicing.invoice.no_connection`; proveedor de la asignación (`InvoiceSupport.ProviderOf`, 409 si no está registrado);
`PrepareAsync(new(tenant, connection, order, [], InvoicePreparationMode.Preview))`; `Ready` → borradores con sus pagos;
`NotReady` → `missing`; `TotalsMismatch` → `totalsMismatch`; `Refused(CurrencyUnsupported)` → 422 `invoicing.invoice.currency_unsupported`;
`Refused(NotConfigured)` → 422 `invoicing.invoice.no_connection` (los mismos mapeos que `IssueInvoiceHandler`). **No** toma el candado del
pedido ni el compartido de la asignación (regla de `invoicing.md`: la vista previa no los toma).

Puerto:

- `InvoicePreparationMode.Check` (sin uso, H11) se reemplaza por `Preview`: «Se quiere mostrar la factura: no escribe nada en el
  proveedor; puede dejar en QEP los avisos que el pedido necesita para quedar listo (idempotentes, y una falla no tumba la respuesta)».
- `PreparedInvoice(InvoiceKind Kind, string Payload, decimal Total, IReadOnlyList<PreparedPayment> Payments)` con
  `PreparedPayment(Guid? ProofId, string ProviderPaymentTypeId, decimal Value, DateOnly DueDate)` (sin datos del cliente; el `ToString` sigue
  sin el `Payload`).
- Siigo: `SiigoPreparationMode.Check → Preview`; en `Preview` anota la ciudad del exterior (como `Issue`, H10) y **no** resuelve
  credenciales ni crea el cliente. `SiigoInvoicingProvider.PrepareAsync` copia `draft.Payments` (`SiigoDraftPayment`) a `PreparedPayment`.

La ruta vieja de la vista previa **no cambia** (sigue en `PreviewSiigoInvoiceHandler`).

### El proveedor en cada factura y en cada ítem

- `InvoiceDto` suma `InvoicingProviderRefDto Provider` (no nulo). Nota BFF: «la pantalla dice con qué proveedor se emitió esa factura, que
  puede no ser el que la empresa tiene hoy; no lo puede deducir». La clave es `Invoice.ProviderKey`; el nombre, `IInvoicingProvider.Name` del
  registrado con esa clave, o la clave misma si ya no está registrado (una factura vieja de un proveedor retirado se sigue leyendo).
  `InvoiceSupport.ProviderRefOf(IEnumerable<IInvoicingProvider>, string key)` lo resuelve; `InvoiceDto.From` lo recibe.
- `InvoiceBatchItemDto` suma `InvoicingProviderRefDto? Provider`: el de la fila enlazada al ítem, `null` si el ítem no tiene fila (saltado,
  o fallado antes de crearla). `InvoiceBatchDto.From` recibe el mismo resolvedor.
- `SiigoInvoicingGateway` no mapea el campo nuevo: las rutas viejas no lo traen.

### Códigos: renombres, gemelos y filas guardadas

1. **Renombres en `InvoicingErrorCodes`** (valor del contrato): `InvoiceBatchSize = "invoicing.batch.size"`, `InvoiceBatchOrders =
   "invoicing.batch.orders"`, `InvoiceBatchNotFound = "invoicing.batch.not_found"`, `InvoiceBatchForbidden = "invoicing.batch.forbidden"`,
   `InvoiceBatchOrderInProgress = "invoicing.batch.order_in_progress"`; `Unavailable` pasa a `ProviderUnavailable =
   "invoicing.provider_unavailable"`. Los nombres de las constantes de tanda no cambian.
2. **Códigos nuevos**, por la regla «prefijo neutro» del contrato: `InvoiceStampRejected = "invoicing.invoice.stamp_rejected"` (gemelo de
   `siigo.invoice.stamp_rejected`, H9) y `UnexpectedResponse = "invoicing.unexpected_response"` (502, gemelo de `siigo.unexpected_response`,
   H8). Ver desviación 2.
3. **El borde de Siigo ya no deja salir códigos `siigo.*`** (`SiigoInvoicingProvider.Translating`, con mensaje y tipo de excepción iguales,
   así que el mismo status): `SiigoDomainException(InvoicePaymentsExceedTotal)` → `InvoicingDomainException(InvoicePaymentsExceedTotal)`;
   `ServiceUnavailableException(siigo.unavailable)` → `ServiceUnavailableException(ProviderUnavailable)`;
   `UpstreamServiceException(siigo.invoice.siigo_service)` → `UpstreamServiceException(InvoiceProviderService)`;
   `UpstreamServiceException(siigo.unexpected_response)` → `UpstreamServiceException(UnexpectedResponse)`. Las dos de hoy siguen. Lo que no
   reconoce sube igual. `SiigoStampResult.Rejected.ErrorCode` y `InvoiceStampResult.Rejected.ErrorCode` pasan a `string?`: sin errores de
   Siigo va `null` (sale la constante privada de H9) y `StampInvoiceHandler` guarda `rejected.ErrorCode ?? InvoiceStampRejected`.
4. **Las rutas viejas siguen igual:** `SiigoLegacyCodes` suma los gemelos (`ProviderUnavailable → siigo.unavailable`, `InvoiceStampRejected →
   siigo.invoice.stamp_rejected`, `UnexpectedResponse → siigo.unexpected_response`; los de tanda cambian sólo de llave) y
   `SiigoInvoicingGateway.Translate` suma `UpstreamServiceException when IsInvoicing(code)`. `SiigoLegacyCodesTests.EveryInvoicingCodeHasItsSiigoTwin`
   ya exige el gemelo de toda constante nueva.
5. **Las filas guardadas se leen neutras** (H6, H7). `InvoicingStoredCodes.Neutral(string? stored)` devuelve el código vigente de un código
   guardado: el alias si lo hay, si no el mismo. Los alias vienen de dos lados:
   - **Invoicing**, sin nombrar a nadie: `invoicing.invoice_batch.{size,orders,not_found,forbidden,order_in_progress}` →
     `invoicing.batch.*` e `invoicing.unavailable` → `invoicing.provider_unavailable` (filas que pudo dejar la rebanada 2 si se desplegara
     sola).
   - **Bootstrapper**: `SiigoLegacyCodes.StoredAliases()` (la tabla al revés: cada `siigo.*` → su `invoicing.*`), registrados como
     `InvoicingStoredCodeAlias` en `AddInvoicingModuleAdapters`. Así `siigo.invoice.annulled_in_siigo` se lee
     `invoicing.invoice.annulled_by_provider` sin que Invoicing escriba «siigo».

   Se aplica en `InvoiceDto.From` (el `ErrorCode` de la fila) y en `InvoiceBatchItemDto.From` (el `ErrorCode` efectivo), con lo que **todo**
   DTO de Invoicing sale neutro y las rutas viejas lo devuelven a `siigo.*` por `SiigoLegacyCodes`. Para que la vieja no cambie, la tabla
   tiene que ser una biyección: `SiigoLegacyCodesTests.AStoredCodeRoundTripsToItself` lo amarra. Las comparaciones internas sobre lo guardado
   (`SameReason`, `Effective`) no cambian: comparan antes de mapear al DTO.

### Lo que no cambia

`SiigoEndpoints`, `PreviewSiigoInvoiceHandler`, `SiigoInvoiceAvailabilityHandler`, sus DTO y sus validadores; el dominio (`Invoice`,
`InvoiceBatch`), las tablas y las migraciones (ninguna en esta rebanada); los plazos (CA-3 los lee de la fila, ya guardados desde la
rebanada 2); la auditoría (las rutas nuevas despachan los mismos comandos, que ya auditan); `ListInvoiceBatchesQuery` y su ruta.

### Desviaciones (se nombran en el cierre; no frenan)

**Actualización al traer `develop` (tarjeta 520):** las rutas viejas ya usan el orden de la emisión, así que la desviación 3 quedó sin
efecto: un pedido en otra moneda y sin proveedor responde `no_connection` en las dos
(`AForeignCurrencyWithoutProviderIsNoConnectionOnBothRoutes`), y `RefusalForAsync` es la única comprobación de moneda y configuración de
las dos disponibilidades.

1. **`payments[].siigoPaymentTypeId` → `payments[].providerPaymentTypeId`** en el cuerpo de `POST /invoicing/batches` y en
   `drafts[].payments[]` de `GET …/preview`. El contrato dice «mismo cuerpo», pero ese campo nombra a Siigo en la respuesta de la vista
   previa y en la llave del 422 (`errors["payments[0].…"]`), lo que rompe CA-4. Es el nombre que el comando de Invoicing ya usa (H14).
2. **Dos códigos que el contrato no lista uno por uno**, sacados de su regla «prefijo neutro»: `invoicing.invoice.stamp_rejected` y
   `invoicing.unexpected_response` (502). Y los tres que la rebanada 2 ya renombró sin la palabra del proveedor:
   `siigo.invoice.siigo_service → invoicing.invoice.provider_service`, `annulled_in_siigo → annulled_by_provider`, `deleted_in_siigo →
   deleted_by_provider` (un cambio literal de prefijo los dejaría nombrando a Siigo).
3. **Orden de los motivos de `availability` y de los 422 de `preview`:** empresa → proveedor → moneda (el de la emisión desde la rebanada 2,
   H13). Un pedido en otra moneda **y** sin empresa o sin proveedor responde `no_company`/`no_connection` donde la ruta vieja dice
   `currency_unsupported`: sin proveedor no hay quién diga qué monedas factura. Es el único caso en que CA-1 no da lo mismo, y
   `ElectronicInvoicesParityApiTests` lo deja escrito.
4. **El campo `provider.name` de una factura cuyo proveedor ya no está registrado es su clave.**
5. **Puerto interno:** `Check → Preview`, `PreparedInvoice.Payments`, `RefusalForAsync`, `InvoiceStampResult.Rejected.ErrorCode` nulable.
6. **Los DTO de Invoicing salen con códigos neutros también hacia la fachada vieja**, que los vuelve a `siigo.*`: la respuesta vieja es la
   misma (biyección probada).

### Decisiones abiertas

Ninguna. No hay migraciones (ningún `Up`), secretos ni decisiones de producto: rutas, campos, permiso y códigos los aprobó el owner, y lo
que este spec agrega está en «Desviaciones».

### Alternativas descartadas

- **Camino corto: alias de rutas (mapear `/electronic-invoices` a los handlers de Siigo).** Respondería `siigoTotal`, `siigo.*` y sin
  `provider` (rompe CA-4 y el contrato), y `Invoicing.Api` tendría que referenciar Siigo.
- **Camino corto: traducir `siigo.` → `invoicing.` con un `Replace` del prefijo en la respuesta.** Deja `annulled_in_siigo` y `siigo_service`
  nombrando a Siigo, y `siigo.invoice_batch.*` no llegaría a `invoicing.batch.*`. Tabla explícita, como `SiigoLegacyCodes`.
- **Traducir los códigos guardados sólo en `Invoicing.Api`.** Dos lugares que arman DTO y la fachada vieja sin ver las filas de la
  rebanada 2 con `invoicing.invoice_batch.*`; en el DTO es un solo lugar y la vieja queda cubierta por la biyección.
- **Reescribir los `error_code` guardados con un `UPDATE`.** Pisa datos de un documento legal en un `Up` (regla dura de `CLAUDE.md`).
- **Disponibilidad con `PrepareAsync`.** Armaría la factura entera en cada apertura del pedido y lanzaría los 422 del armador
  (`payments_exceed_total`) donde hoy no hay ninguno; `RefusalForAsync` responde lo mismo que hoy sin armar.
- **Agregar `Preview` y dejar `Check`.** `Check` no lo usa nadie (H11): dos modos donde se usa uno es código muerto.
- **Política con alias `siigo.invoice.issue` en las rutas nuevas.** El contrato pide `invoicing.invoice.issue`, y el permiso nuevo ya se
  dio a los roles con el viejo.
- **Publicar también `GET /invoicing/batches` (lista).** Es de la rebanada 4.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `ElectronicInvoiceEndpoints` (grupos, `Produces`, PDF con `Results.File`, `202` con `Results.Json`, `MapElements`) | `src/Modules/Siigo/Modules.Siigo.Api/SiigoEndpoints.cs` 115-307 y 532-541; registro en `src/Api/Program.cs` 455 (`MapInvoicingEndpoints`) |
| `GetInvoiceAvailabilityHandler` | `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceAvailability.cs` y el arranque de `BuildNewAsync` en `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/IssueInvoice.cs` 189-236 |
| `PreviewInvoiceHandler` y sus DTO | `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/PreviewSiigoInvoice.cs` y `SiigoInvoiceDto.cs` 58-74 |
| `InvoicingStoredCodes` + `InvoicingStoredCodeAlias` | `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAccess.cs` y su registro en `src/Bootstrapper/Registration/InvoicingRegistration.cs` 60-65 |
| `SiigoLegacyCodes.StoredAliases()` y sus pruebas | `src/Bootstrapper/SiigoLegacyCodes.cs`; `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoLegacyCodesTests.cs` |
| Traducción nueva en `SiigoInvoicingProvider` y su prueba sin base | `SiigoInvoicingProvider.Translating`; `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoInvoicingGatewayTranslationTests.cs` |
| `RefusalForAsync` y modo `Preview` en Siigo | `SiigoInvoicingOperations.PrepareAsync` 138-185; `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoInvoicingOperationsTests.cs` |
| Pruebas unitarias de los handlers nuevos | `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/StampInvoiceHandlerTests.cs`, con `InvoicingUseCaseDoubles.cs` (`ScriptedProvider`) |
| Pruebas HTTP con el proveedor ficticio y evidencia | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/SecondProviderInvoicingTests.cs` (`Setup`, `ShiftedTime`) e `InvoicingCompaniesApiTests.cs` (`ApiEvidence.WriteAsync`) |
| Pruebas de paridad con Siigo | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoiceProviderPinningTests.cs` (`FakeSiigoApi`, `InvoicingSiigoSeed`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (los códigos y campos que no lista el contrato van como
  desviación); la autoridad es el código (H1-H17); commits con `Session:` y `Co-Authored-By:`; nada a `main` ni push; specs y contratos
  no piden aprobación (las desviaciones se registran al cierre). Ningún `Up` en esta rebanada.
- `CLAUDE.md` § Convenciones del backend: **BFF** (el motivo de `companyName`, `provider` y del código neutro va en el comentario de cada
  DTO); **aislamiento de tenant en doble capa** (política + `InvoiceSupport.AuthorizeAsync`; 403, nunca 404); **un permiso nuevo necesita
  dos mitades** (no aplica: `invoicing.invoice.issue` ya tiene las dos, H1); **ningún status a mano** (todo por `ApiExceptionHandler`);
  los enums viajan con su nombre (`Order`, `Freight`).
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición; `dotnet build | tail` esconde el exit code; rutas absolutas del
  worktree y `git status --short` también en el checkout principal; `Api.exe` bloquea la integración.
- `CLAUDE.md` § Ejecución de planes por bloques y § Verificación: tres bloques, un implementador cada uno, un commit por tarea, integración
  filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, `-e DOCKER_HOST=npipe://./pipe/kiri`), la clase completa una vez por
  bloque; el gate lo corre quien cierra la rama.
- `.claude/rules/invoicing.md`: Invoicing no nombra a un proveedor (`InvoicingSourceNeverNamesSiigo`) y los alias viven en Bootstrapper;
  un código `invoicing.*` nuevo necesita su gemelo en `SiigoLegacyCodes`; lo que habla de una factura existente usa el proveedor de la fila
  (el `provider` del DTO sale de `ProviderKey`, no de la asignación); los `error_code` guardados no se reescriben; la vista previa y la
  disponibilidad no toman el candado del pedido ni el compartido de la asignación; las acciones (`canResend`, `canResolve`…) se calculan al
  leer; `request_json`, el PDF, la URL y el teléfono no salen en ninguna respuesta.
- `.claude/rules/siigo.md`: «Ciudades del exterior: resolver es lectura, anotar es escritura, y sólo la vista previa y la emisión
  escriben» (el modo `Preview` anota; la disponibilidad no); `error_detail` guarda códigos de Siigo, no mensajes; el PDF no se guarda.
- `.claude/rules/tenancy-y-servicios.md`: sin tablas nuevas (no aplica `ITenantDataPurger`); la equivalencia transitoria de módulo y permiso
  (`InvoicingAccess`) es la de siempre en el handler, y la política nueva exige el permiso nuevo.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica en `*.UnitTests`; Postgres sólo para base o HTTP; Kiri en Windows.
- `qcode-dev-ai/docs/atajos.md`: camino largo; dobles sólo en el borde (`IInvoicingProvider`, `ISiigoApi`/`FakeSiigoApi`, el reloj); sin
  pruebas tautológicas (los valores esperados son literales del contrato: `invoicing.batch.order_in_progress`, `"Proveedor de pruebas"`).
- `qcode-dev-ai/docs/evidencia.md`: `Evidencia: API`; cada `.json` nombrado en «Pasos», dejado por una prueba automática en
  `TestResults/evidencia/` con `ApiEvidence.WriteAsync`, sólo datos de seed.

## 5. Archivos

Producción, Invoicing:

- `src/Modules/Invoicing/Modules.Invoicing.Api/ElectronicInvoiceEndpoints.cs` (nuevo): las diez rutas, los dos grupos y los cuerpos.
- `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoicingErrorCodes.cs` (cambia): renombres de tanda y `ProviderUnavailable`;
  `InvoiceStampRejected`, `UnexpectedResponse`; los alias propios de la rebanada 2 (constante interna o lista pública que lee
  `InvoicingStoredCodes`).
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingStoredCodes.cs` (nuevo): `InvoicingStoredCodeAlias` e `InvoicingStoredCodes`.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/GetInvoiceAvailability.cs` (nuevo): query, DTO y handler.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/PreviewInvoice.cs` (nuevo): query, DTO y handler.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/InvoiceDto.cs` (cambia): `Provider`; `From` recibe proveedor y código neutro.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/InvoiceSupport.cs` (cambia): `ProviderRefOf`.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/GetInvoices.cs`, `StampInvoice.cs`, `ResolveInvoice.cs`,
  `ConfirmInvoiceAnnulment.cs`, `IssueInvoice.cs`, `InvoiceSavedRead.cs` (cambian): pasan proveedor y `InvoicingStoredCodes` al DTO;
  `StampInvoice` guarda `InvoiceStampRejected` cuando el proveedor no da código.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Batches/InvoiceBatches.cs` (cambia): `InvoiceBatchItemDto.Provider`, código neutro;
  `CreateInvoiceBatchHandler` y `GetInvoiceBatchHandler` pasan el resolvedor.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPorts.cs` (cambia): `RefusalForAsync`.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingProviderContracts.cs` (cambia): `Preview`, `PreparedPayment`,
  `PreparedInvoice.Payments`, `InvoiceStampResult.Rejected.ErrorCode` nulable.

Producción, Siigo, Bootstrapper y Api:

- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingOperations.cs` (cambia): `SiigoPreparationMode.Preview` (reemplaza
  `Check`), `RefusalForAsync`, `SiigoStampResult.Rejected.ErrorCode` nulable.
- `src/Bootstrapper/SiigoInvoicingProvider.cs` (cambia): `RefusalForAsync`, pagos del borrador, modo, traducción ampliada (`Translate`
  estática interna para probarla sin base).
- `src/Bootstrapper/SiigoLegacyCodes.cs` (cambia): gemelos nuevos y `StoredAliases()`.
- `src/Bootstrapper/SiigoInvoicingGateway.cs` (cambia): `UpstreamServiceException` en `Translate`.
- `src/Bootstrapper/Registration/InvoicingRegistration.cs` (cambia): los dos handlers nuevos, `InvoicingStoredCodes` y sus alias.
- `src/Api/Program.cs` (cambia): `app.MapElectronicInvoiceEndpoints();`.

Documentación y reglas:

- `README.md` (cambia): las rutas nuevas, su permiso y la tabla de códigos neutros, junto a las de Siigo (que siguen hasta la rebanada 7).
- `.claude/rules/invoicing.md` (cambia): «Las rutas `…/electronic-invoices` y `/invoicing/batches` y los DTO de Invoicing devuelven códigos
  neutros: un código guardado se lee por `InvoicingStoredCodes`, con los alias de `SiigoLegacyCodes.StoredAliases()`; la tabla es
  biyectiva (`AStoredCodeRoundTripsToItself`)» y «Todo código `siigo.*` que lance Siigo se traduce en `SiigoInvoicingProvider`»; `paths` sin
  cambios.

Pruebas:

- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingErrorCodesTests.cs` (cambia), `InvoicingStoredCodesTests.cs` (nuevo),
  `GetInvoiceAvailabilityHandlerTests.cs` (nuevo), `PreviewInvoiceHandlerTests.cs` (nuevo), `InvoiceDtoProviderTests.cs` (nuevo),
  `InvoiceBatchItemViewTests.cs` (cambia), `StampInvoiceHandlerTests.cs` (cambia), `InvoicingUseCaseDoubles.cs` y `InvoicingTestDoubles.cs`
  (cambian: `RefusalForAsync` y pagos del borrador en `ScriptedProvider`), `InvoiceProviderContractsTests.cs` (cambia si fija el `ToString`).
- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoInvoicingOperationsTests.cs` (cambia).
- `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoLegacyCodesTests.cs` (cambia), `SiigoInvoicingGatewayTranslationTests.cs` (cambia),
  `SiigoInvoicingProviderTranslationTests.cs` (nuevo).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/FakeInvoicingProvider.cs` (cambia: `RefusalForAsync`, pagos y respuestas
  programables de preparación), `ElectronicInvoicesApiTests.cs` (nuevo: HTTP con el proveedor ficticio y la evidencia),
  `ElectronicInvoicesParityApiTests.cs` (nuevo: rutas viejas contra nuevas con Siigo), `SecondProviderInvoicingTests.cs` e
  `InvoiceProviderPinningTests.cs` (sólo si el código renombrado o el DTO las obligan a compilar).
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/*` sin cambios de aserción (las rutas viejas no cambian; si alguna cambia, es
  desviación con motivo).

## 6. Pasos

Tres bloques, un implementador cada uno, en orden; cada tarea es un commit. RED de compilación con la salida del build, sin contenedores;
integración filtrada por nombre; la clase completa una vez al final del bloque. Datos sólo del seed y del harness (nombres inventados,
NIT 900123456; ninguna empresa, producto ni conexión del seed de las pruebas con el proveedor ficticio lleva la palabra «Siigo»).
`send_to_dian` nunca se prende.

### Bloque 1: códigos neutros en el borde (sin base)

**Tarea 1.1: los códigos del contrato.** Primero, en `InvoicingErrorCodesTests`:

- `TheBatchAndProviderCodesAreTheContractOnes` (`[Theory]` con literales): `InvoiceBatchSize == "invoicing.batch.size"`, igual
  `orders`, `not_found`, `forbidden`, `order_in_progress`; `ProviderUnavailable == "invoicing.provider_unavailable"`;
  `InvoiceStampRejected == "invoicing.invoice.stamp_rejected"`; `UnexpectedResponse == "invoicing.unexpected_response"`.

RED: no compila (`ProviderUnavailable`, `InvoiceStampRejected`, `UnexpectedResponse` no existen). Cambio: valores y constantes; los usos de
`Unavailable` (`StampInvoice.cs` 78, `InvoicingBatchItemInvoker` 166, `SiigoLegacyCodes` 17) pasan a `ProviderUnavailable`; los gemelos
nuevos en `SiigoLegacyCodes` (`EveryInvoicingCodeHasItsSiigoTwin` y `TheTwinsAreTheCodesOfToday` en verde, ésta con
`siigo.invoice.stamp_rejected` y `siigo.unexpected_response` como literales de hoy).

**Tarea 1.2: las filas guardadas se leen neutras.** Primero:

- `InvoicingStoredCodesTests.AnAliasedStoredCodeReadsAsTheCurrentOne`: con el alias `("old.code.x", "invoicing.invoice.x")`,
  `Neutral("old.code.x") == "invoicing.invoice.x"`.
- `InvoicingStoredCodesTests.TheSecondSliceCodesReadAsTheContractOnes` (`[Theory]`): sin alias registrados,
  `"invoicing.invoice_batch.forbidden" → "invoicing.batch.forbidden"` (y los otros cuatro de tanda), `"invoicing.unavailable" →
  "invoicing.provider_unavailable"`.
- `InvoicingStoredCodesTests.AnUnknownOrNullCodePassesUntouched`: `"order.order.cancelled"` igual; `null` → `null`.
- `SiigoLegacyCodesTests.EveryStoredSiigoCodeReadsAsItsInvoicingTwin` (`[Theory]` con literales): `"siigo.invoice.annulled_in_siigo" →
  "invoicing.invoice.annulled_by_provider"`, `"siigo.invoice.siigo_service" → "invoicing.invoice.provider_service"`,
  `"siigo.invoice_batch.order_in_progress" → "invoicing.batch.order_in_progress"`, `"siigo.unavailable" → "invoicing.provider_unavailable"`,
  `"siigo.connection_unavailable" → "invoicing.connection_unavailable"`, `"siigo.invoice.timeout" → "invoicing.invoice.timeout"`, por
  `new InvoicingStoredCodes(SiigoLegacyCodes.StoredAliases()).Neutral(...)`.
- `SiigoLegacyCodesTests.AStoredCodeRoundTripsToItself`: para cada código de hoy de la tabla, cada código de Invoicing y tres ajenos
  (`"order.order.not_found"`, `"validation.failed"`, `"invoicing.invoice_batch.forbidden"`), `ToSiigoOrNull(Neutral(x)) == ToSiigoOrNull(x)`
  (salvo el último, que da `"siigo.invoice_batch.forbidden"`: lo que la vieja habría mostrado si la tabla lo hubiera tenido). Es la
  propiedad que deja a las rutas viejas iguales.

RED: no compila. Cambio: `InvoicingStoredCodeAlias`, `InvoicingStoredCodes` (sus alias propios + los inyectados; dos alias para el mismo
`Stored` lanzan al construir), `SiigoLegacyCodes.StoredAliases()`, registro en `InvoicingRegistration` (`AddInvoicingModule` registra el
servicio; `AddInvoicingModuleAdapters`, los alias de Siigo).

**Tarea 1.3: el borde de Siigo no deja salir `siigo.*`.** Primero, en `Bootstrapper.UnitTests`:

- `SiigoInvoicingProviderTranslationTests.EverySiigoCodeLeavesAsItsInvoicingTwin` (`[Theory]`): `SiigoDomainException(siigo.invoice.payments_exceed_total)`
  → `InvoicingDomainException` con `invoicing.invoice.payments_exceed_total`; `ServiceUnavailableException(siigo.unavailable, "m")` →
  `ServiceUnavailableException` con `invoicing.provider_unavailable` y mensaje `"m"`; `UpstreamServiceException(siigo.invoice.siigo_service)`
  → `UpstreamServiceException` con `invoicing.invoice.provider_service`; `UpstreamServiceException(siigo.unexpected_response)` → con
  `invoicing.unexpected_response`; los dos de hoy (`connection_unavailable`, `payments_mismatch`) siguen.
- `SiigoInvoicingProviderTranslationTests.AnythingElsePassesUntouched`: `ResourceNotFoundException("order.order.not_found")` y una
  `InvalidOperationException` salen como entraron.
- `SiigoInvoicingGatewayTranslationTests.AnUpstreamInvoicingCodeLeavesWithItsSiigoTwin`: `UpstreamServiceException(invoicing.unexpected_response, "m")`
  → `UpstreamServiceException(siigo.unexpected_response, "m")`; `invoicing.provider_unavailable` (503) → `siigo.unavailable`.
- `SiigoInvoicingOperationsTests.AStampRejectionWithoutErrorsHasNoCode`: Siigo rechaza el sellado y `GetStampErrorsAsync` viene vacío →
  `Rejected` con `ErrorCode` nulo.
- `StampInvoiceHandlerTests.ARejectionWithoutAProviderCodeIsStoredAsStampRejected`: el doble contesta `Rejected(null, "")` → la fila queda
  `StampRejected` con `invoicing.invoice.stamp_rejected`.

RED: no compila (`Translate` del proveedor no existe; `ErrorCode` no es nulable). Cambio: `SiigoInvoicingProvider.Translate(Exception) →
Exception?` interna y estática, usada por `Translating`; `SiigoInvoicingGateway.Translate` con el caso nuevo; nulabilidad del código de
sellado en Siigo y en el puerto; `StampInvoiceHandler`.

Al cerrar el bloque: `Modules.Invoicing.UnitTests`, `Modules.Siigo.UnitTests` y `Bootstrapper.UnitTests` completas en verde.

### Bloque 2: proveedor, disponibilidad y vista previa en Invoicing (sin base)

**Tarea 2.1: el proveedor en cada factura y en cada ítem.** Primero:

- `InvoiceDtoProviderTests.TheRowCarriesTheProviderItWasIssuedWith`: una fila con `ProviderKey = "scripted"` y el proveedor registrado con
  nombre `"Proveedor guionado"` → `Provider == new("scripted", "Proveedor guionado")`, aunque se pase otro proveedor «vigente».
- `InvoiceDtoProviderTests.AnUnregisteredProviderShowsItsKey`: sin proveedor registrado con esa clave → `Provider == new("gone", "gone")`.
- `InvoiceDtoProviderTests.AStoredLegacyCodeTravelsNeutral`: fila con `error_code` `"old.invoice.timeout"` y alias a
  `"invoicing.invoice.timeout"` → `ErrorCode == "invoicing.invoice.timeout"`.
- `InvoiceBatchItemViewTests.AnItemShowsTheProviderOfItsLinkedInvoice` y `AnItemWithoutInvoiceHasNoProvider`: `Provider` lleno con la
  clave de la fila enlazada / `null` en un `Skipped`.
- `InvoiceBatchItemViewTests.AnItemStoredWithASecondSliceBatchCodeReadsTheContractOne`: ítem `Failed` con
  `invoicing.invoice_batch.forbidden` → `ErrorCode == "invoicing.batch.forbidden"`.

RED: no compila. Cambio: `InvoiceSupport.ProviderRefOf`, `InvoiceDto.Provider` y `From(Invoice, InvoicingProviderRefDto, …)`,
`InvoiceBatchItemDto.Provider`, código neutro en los dos `From`; los handlers que arman DTO (`GetInvoices`, `StampInvoice`/`InvoiceSavedRead`,
`ResolveInvoice`, `ConfirmInvoiceAnnulment`, `IssueInvoice`, `CreateInvoiceBatch`, `GetInvoiceBatch`) reciben `IEnumerable<IInvoicingProvider>`
e `InvoicingStoredCodes`. Las pruebas existentes que construyen el DTO sólo cambian para compilar.

**Tarea 2.2: la disponibilidad (CA-2).** Primero `GetInvoiceAvailabilityHandlerTests` (doble del proveedor, `ScriptedProvider`; el
repositorio de asignaciones, el de tandas, los pedidos y las empresas con los dobles de `InvoicingUseCaseDoubles`):

- `ACompanyWithoutProviderIsNotAvailableAndNamesTheCompany` (**CA-2**): empresa «Comercial Andina» sin asignación →
  `(false, "invoicing.invoice.no_connection", null, "Comercial Andina", null)`.
- `AnOrderWithoutCompanyIsNoCompany`: `CompanyId` nulo → `("invoicing.invoice.no_company", companyName: null, provider: null)`.
- `AnAvailableOrderNamesItsProvider`: asignada a `scripted` → `(true, null, …, provider: ("scripted", "Proveedor guionado"))`.
- `TheProviderRefusalsBecomeTheirReasons` (`[Theory]`): `CurrencyUnsupported` → `invoicing.invoice.currency_unsupported`;
  `NotConfigured` → `invoicing.invoice.no_connection`; los dos con `provider` lleno.
- `AnUnusableConnectionIsConnectionUnavailable`: `EnsureConnectionUsableAsync` lanza → `invoicing.connection_unavailable`, provider lleno.
- `AnUnregisteredProviderIsConnectionUnavailable`: asignación con clave sin proveedor → `invoicing.connection_unavailable`,
  `provider == ("gone", "gone")`.
- `TheQueuedBatchTravelsInEveryAnswer`: con una tanda abierta del pedido, `QueuedBatchId` es su id en el caso disponible y en el de sin
  proveedor.
- `AnotherTenantIsForbidden`: tenant de la ruta distinto del llamador → 403 `authorization.denied`, sin tocar el repositorio.
- `SiigoInvoicingOperationsTests.RefusalForReadsCurrencyAndConfiguration`: `USD` → `CurrencyUnsupported`; conexión sin configuración →
  `NotConfigured`; configurada en `COP` → `null`; ninguna llamada a `ISiigoApi`.

RED: no compila. Cambio: `IInvoicingProvider.RefusalForAsync`, su implementación en `SiigoInvoicingOperations` + `SiigoInvoicingProvider`,
los dobles (`ScriptedProvider`, `FakeInvoicingProvider` con `Refusal` programable, de fábrica `null`), `GetInvoiceAvailability.cs` y su
registro.

**Tarea 2.3: la vista previa.** Primero:

- `PreviewInvoiceHandlerTests.AReadyOrderShowsEachDraftWithItsPayments`: el doble devuelve `Ready` con un borrador `Order` de total
  35 700 y un pago `(proofId, "5101", 35 700, 2026-12-15)` → `Drafts[0] == ("Order", 35700, [(proofId, "5101", 35700, 2026-12-15)])`,
  `Missing` vacío, `TotalsMismatch` nulo; el doble recibió `Mode == Preview` y `Payments` vacío (es el borde: la llamada es el comportamiento).
- `PreviewInvoiceHandlerTests.NotReadyAndTotalsMismatchAreAnswersNotErrors`: `NotReady([("variant_unlinked", "v1", "Aceite")])` →
  `Missing`; `TotalsMismatch(100, 98)` → `TotalsMismatch`.
- `PreviewInvoiceHandlerTests.TheRefusalsAndMissingSetupAre422` (`[Theory]`): sin empresa → `invoicing.invoice.no_company`; sin asignación
  → `invoicing.invoice.no_connection`; `Refused(CurrencyUnsupported)` → `invoicing.invoice.currency_unsupported`; `Refused(NotConfigured)`
  → `invoicing.invoice.no_connection`.
- `SiigoInvoicingOperationsTests.PreparePreviewNotesTheForeignCityAndNeverWritesInSiigo` (reemplaza `PrepareCheckNeverWritesInSiigo`,
  cuyo modo deja de existir): con una ciudad del exterior sin vincular, la bandeja recibe una anotación; ni `FindCustomerAsync` ni
  `CreateCustomerAsync` se llaman. `PrepareIssueAnnotatesAnUnlinkedForeignCityButCheckDoesNot` pierde su segunda mitad (la de `Check`) y
  pasa a llamarse `PrepareIssueAnnotatesAnUnlinkedForeignCity`: el caso cambia porque el modo cambia, y se nombra en el cierre.
- `SiigoInvoicingOperationsTests.PrepareReturnsThePaymentsOfEachDraft`: el `Ready` lleva los pagos que arma `SiigoInvoiceBuilder` (los
  mismos que fija `SiigoInvoiceBuilderTests` para ese pedido).

RED: no compila (`Preview`, `PreparedPayment`). Cambio: puerto (`Check → Preview`, `PreparedPayment`), Siigo (`SiigoPreparationMode.Preview`,
anotar en `Preview`), `SiigoInvoicingProvider` (modo y pagos), `PreviewInvoice.cs` y su registro.

Al cerrar el bloque: las tres suites unitarias completas en verde, y `InvoicingLayerTests` (Invoicing sigue sin nombrar a Siigo).

### Bloque 3: las rutas, la evidencia y la paridad (con base)

**Tarea 3.1: las rutas con el proveedor ficticio (CA-2, CA-3, CA-4) y la evidencia.** Primero, en
`Modules.Invoicing.IntegrationTests/ElectronicInvoicesApiTests.cs`, por HTTP contra la base real, con `FakeInvoicingProvider` registrado y
una empresa del seed asignada a su conexión. Cada prueba pasa todas sus respuestas por `AssertNeutral(response)`, que falla si el cuerpo o
el `Content-Disposition` contienen `siigo` sin distinguir mayúsculas (**CA-4**), y deja su `.json` en `TestResults/evidencia/` con
`ApiEvidence.WriteAsync`:

| Prueba | Qué afirma | Evidencia |
| --- | --- | --- |
| `AvailabilityWithoutProviderNamesTheCompany` (**CA-2**) | empresa del seed sin asignación: 200 `{ available: false, reason: "invoicing.invoice.no_connection", queuedBatchId: null, companyName: "<la del seed>", provider: null }` | `electronic_invoices_availability_without_provider.json` |
| `AvailabilityWithTheFakeProviderNamesIt` | 200 `available: true`, `provider: { key: "fake", name: "Proveedor de pruebas" }` | `electronic_invoices_availability_fake_provider.json` |
| `PreviewShowsTheFakeProvidersDraft` | 200 con un borrador `Order`, sus pagos con `providerPaymentTypeId` | `electronic_invoices_preview.json` |
| `ABatchOfOneIssuesWithTheFakeProvider` | `POST /invoicing/batches` 202 con el ítem `Pending` y `provider: null`; tras `DrainAsync`, `GET /invoicing/batches/{id}` 200 con el ítem `Invoiced`, `invoiceNumber: "FAKE-1"`, `provider: { key: "fake", … }`, `providerErrors: []` | `electronic_invoices_batch_create.json`, `electronic_invoices_batch_get.json` |
| `TheListCarriesTheProviderAndItsTotal` | `GET …/electronic-invoices` 200: la fila `Created` con `providerTotal: 35700`, `provider: { key: "fake", name: "Proveedor de pruebas" }` y ningún campo `siigoTotal` | `electronic_invoices_list.json` |
| `PastTheProvidersResendWindowItOffersResolveNotResend` (**CA-3**) | `NoAnswer(Timeout)`, tanda, reloj 61 min después (el plazo del ficticio es 1 h; con el de Siigo, 24 h, seguiría reenviable): la fila `Unknown`, `canResend: false`, `canResolve: true`, `awaitingConfirmation: true` | `electronic_invoices_list_past_resend_window.json` |
| `ResolvingExistsLeavesItCreated` | `POST …/resolve { outcome: "exists", number: "FAKE-77" }` 200 `Created` | `electronic_invoices_resolve_exists.json` |
| `StampingSendsItToTheTaxAuthority` | `POST …/stamp` 200 con el resultado que programó el doble | `electronic_invoices_stamp.json` |
| `ConfirmingTheAnnulmentReleasesTheOrder` | el doble contesta `Found(Annulled: true, …)`: `POST …/annulment` 200, fila `Annulled` con `errorCode: "invoicing.invoice.annulled_by_provider"` | `electronic_invoices_annulment.json` |
| `ThePdfComesFromTheFakeProvider` | `GET …/{invoiceId}/pdf` 200 `application/pdf` con `FakeInvoicingProvider.PdfBytes` y nombre `FAKE-1.pdf` (sin evidencia: es binario) | — |
| `SendingByWhatsAppAnInvoiceWithoutPdfIsNotFound` | `POST …/{id}/send-whatsapp` de una fila `Rejected` → 404 `invoicing.invoice.not_found` | `electronic_invoices_send_whatsapp_not_found.json` |
| `AnOrderAlreadyInABatchIsAConflict` | segunda tanda del mismo pedido sin drenar la primera → 409 `invoicing.batch.order_in_progress` con `details.orderIds` | `electronic_invoices_batch_order_in_progress.json` |
| `AnUnknownBatchIsNotFound` | `GET /invoicing/batches/{id ajeno}` → 404 `invoicing.batch.not_found` | `electronic_invoices_batch_not_found.json` |
| `ABadPaymentChoiceNamesTheNeutralField` | `payments: [{ kind: "Order", proofId: <id>, providerPaymentTypeId: "" }]` → 422 `validation.failed` con `errors["payments[0].providerPaymentTypeId"]` | `electronic_invoices_batch_validation.json` |
| `WithoutTheIssuePermissionItIsForbidden` | cliente con sólo `invoicing.settings.manage`: las diez rutas → 403 | — |
| `AnotherTenantsRouteIsForbidden` | tenant de la ruta ajeno → 403, nunca 404 | — |

RED: 404 en todas (las rutas no existen), con la salida literal de una filtrada. Cambio: `ElectronicInvoiceEndpoints`, `Program.cs`, y lo
que el seed necesite (empresa sin asignación y empresa asignada al ficticio en el mismo `Setup`). Si una prueba falla por algo que asuma Siigo
dentro de Invoicing, se corrige en Invoicing, nunca con un caso para el doble.

**Tarea 3.2: las rutas viejas y las nuevas dan lo mismo (CA-1).** Primero `ElectronicInvoicesParityApiTests` (Siigo con `FakeSiigoApi` e
`InvoicingSiigoSeed`, como `InvoiceProviderPinningTests`). Cada una pide lo mismo por las dos rutas y compara con
`AssertSameAsLegacy(JsonElement legacy, JsonElement neutral)`, que quita `provider` y `companyName` del nuevo, renombra `providerTotal →
siigoTotal`, `providerErrors → siigoErrors` y `providerPaymentTypeId → siigoPaymentTypeId`, traduce cada código del nuevo con su gemelo de
hoy (literal en la prueba, no con `SiigoLegacyCodes`: la prueba no recalcula lo que prueba) y exige igualdad exacta:

- `TheInvoiceListIsTheSame`: pedido emitido por una tanda de uno; `GET …/siigo-invoice` y `GET …/electronic-invoices` iguales, y el nuevo
  trae `provider: { key: "siigo", name: "Siigo" }`.
- `TheAvailabilityIsTheSame` (`[Theory]`): disponible; empresa sin proveedor (vieja `siigo.invoice.no_connection`, nueva
  `invoicing.invoice.no_connection` con `provider: null`); conexión pausada (`siigo.connection_unavailable` /
  `invoicing.connection_unavailable`).
- `TheOnlyDifferentAvailabilityIsAForeignCurrencyWithoutProvider` (**desviación 3**): pedido en `USD` con empresa sin proveedor: vieja
  `siigo.invoice.currency_unsupported`, nueva `invoicing.invoice.no_connection`.
- `ThePreviewIsTheSame`: mismos borradores, pagos y faltantes.
- `TheBatchIsTheSame`: `POST /invoicing/batches` y, tras drenar, `GET /siigo/invoice-batches/{id}` y `GET /invoicing/batches/{id}` iguales.
- `TheErrorsKeepTheirStatusWithANeutralCode` (`[Theory]`): tanda con un pedido ya en otra (409, `siigo.invoice_batch.order_in_progress` /
  `invoicing.batch.order_in_progress`); tanda inexistente (404); `resolve` «missing» antes de tiempo (422 `…resolve_too_early` con el mismo
  `details.availableAt`); `stamp` de una fila no creada (422 `…state_invalid`).
- `AStoredSiigoCodeReadsNeutralOnlyOnTheNewRoute`: fila sembrada por SQL `Annulled` con `error_code = 'siigo.invoice.annulled_in_siigo'`:
  la vieja responde ese código y la nueva `invoicing.invoice.annulled_by_provider`.
- `ASiigoOutageIsNeutralOnTheNewRoute`: `FakeSiigoApi` contesta el PDF sin contenido: vieja 503 `siigo.unavailable`, nueva 503
  `invoicing.provider_unavailable`, con el mismo `detail`.

RED: falla de aserción o 404 de la ruta nueva antes de 3.1 (si 3.1 ya está, el RED es la primera que no cuadre: se pega literal). Cambio:
lo que la comparación descubra, en el handler o el DTO que corresponda; nunca tocando la ruta vieja.

**Tarea 3.3: cierre del bloque.** Sin pruebas nuevas: corren una vez completas `ElectronicInvoicesApiTests`,
`ElectronicInvoicesParityApiTests`, `SecondProviderInvoicingTests`, `InvoiceProviderPinningTests`, y de Siigo `SiigoInvoiceApiTests`,
`SiigoInvoiceBatchApiTests`, `SiigoInvoiceAnnulmentApiTests`, `SiigoInvoiceWhatsAppApiTests`, `SiigoNoLeakTests` (las rutas viejas, sin tocar
sus aserciones), más `PermissionPolicyCoverageTests` e `InvoicingLayerTests`. Después, documentación: `README.md` y
`.claude/rules/invoicing.md` (§5), en un commit `docs:` aparte.

**Cobertura:** CA-1 → 1.2 (biyección), 1.3, 3.2; CA-2 → 2.2, 3.1; CA-3 → 3.1 (`PastTheProvidersResendWindowItOffersResolveNotResend`,
con el plazo del ficticio); CA-4 → 1.1, 1.3, 2.1, 3.1 (`AssertNeutral` en todas).

**Evidencia** (la dejan las pruebas de 3.1 al correr, en `<raíz del worktree>/TestResults/evidencia/`, contrato de
`qcode-dev-ai/docs/evidencia.md` por `ApiEvidence.WriteAsync`): `electronic_invoices_availability_without_provider.json`,
`electronic_invoices_availability_fake_provider.json`, `electronic_invoices_preview.json`, `electronic_invoices_batch_create.json`,
`electronic_invoices_batch_get.json`, `electronic_invoices_list.json`, `electronic_invoices_list_past_resend_window.json`,
`electronic_invoices_resolve_exists.json`, `electronic_invoices_stamp.json`, `electronic_invoices_annulment.json`,
`electronic_invoices_send_whatsapp_not_found.json`, `electronic_invoices_batch_order_in_progress.json`,
`electronic_invoices_batch_not_found.json`, `electronic_invoices_batch_validation.json`.

## 7. Atajos prohibidos

- Rutas nuevas que despachen los handlers o los DTO de Siigo, o un `Replace("siigo.", "invoicing.")` en la respuesta: la traducción es
  por tabla (`SiigoLegacyCodes`, `InvoicingStoredCodes`).
- Escribir «siigo» en `src/Modules/Invoicing` (alias, códigos, comentarios) o comparar `ProviderKey == "siigo"`; los alias de Siigo viven en
  Bootstrapper.
- Un caso especial para el proveedor ficticio dentro de Invoicing, o hacer pasar CA-4 cambiando el seed de una prueba de paridad.
- Tocar `SiigoEndpoints`, los handlers viejos o una aserción de `Modules.Siigo.IntegrationTests` para que la paridad cuadre.
- Un `UPDATE` (o cualquier migración) que reescriba los `error_code` guardados.
- Leer el proveedor de una factura de la asignación vigente de la empresa (el `provider` del DTO sale de la fila).
- Que la disponibilidad arme la factura, llame al proveedor por HTTP o tome el candado; que la vista previa tome el candado o el
  compartido de la asignación.
- `catch` que trague una excepción en la traducción del borde, o que cambie su tipo (y con él el status).
- Pruebas tautológicas (calcular el código esperado con `SiigoLegacyCodes` en la prueba de paridad) o con dobles fuera del borde.
- Saltarse el RED o escribir la prueba después del código.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

Decisiones tomadas en este spec (no se reabren sin motivo escrito): rutas y grupos en `Invoicing.Api`; política `invoicing.invoice.issue`
sin alias; `RefusalForAsync` para la disponibilidad; `Check → Preview`; códigos neutros en los DTO de Invoicing con `InvoicingStoredCodes`;
traducción del borde de Siigo en `SiigoInvoicingProvider`; nombre del proveedor no registrado = su clave.

Al criterio del implementador:

- Si `ElectronicInvoiceEndpoints` es un archivo nuevo o dos métodos más en `InvoicingEndpoints.cs` (con su propio `MapGroup` y política).
- Cómo pasan el proveedor y los códigos a `InvoiceDto.From` (parámetros o un pequeño objeto de lectura), mientras el DTO de todos los
  handlers salga igual.
- Dónde viven los alias propios de la rebanada 2 (constante privada de `InvoicingStoredCodes` o lista pública en `InvoicingErrorCodes`).
- El texto de los mensajes de las excepciones nuevas, en inglés como los de hoy.
- Los nombres de los helpers de prueba (`AssertNeutral`, `AssertSameAsLegacy`) y el reparto de `Setup` entre las dos clases de integración.
- Si `ValidationErrorKeys.snapshot.txt` o `PermissionPolicyCoverageTests` piden cambio (lo dicen las pruebas).

**Requiere autorización del owner** (se registra en el cierre, no bloquea, decisión del 2026-12-06): ninguna prueba de
`tests/ArchitectureTests/` se modifica a propósito; si `ValidationErrorKeys.snapshot.txt` cambia, se nombra. Sin referencias nuevas entre
módulos (`Invoicing.Api` sólo usa `Invoicing.Application`; Bootstrapper ya ve los dos).

Riesgo: medio (contrato nuevo hacia el frontend y cambio de los códigos guardados que leen las rutas viejas; mitigado con la biyección
probada y las pruebas de paridad contra las rutas viejas sin tocarlas).
