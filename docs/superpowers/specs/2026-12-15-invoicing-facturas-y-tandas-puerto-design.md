# Facturación electrónica: facturas, tandas y worker detrás del puerto del proveedor (rebanada 2 de 7)

- Fecha: 2026-12-15
- Tarjeta: 502 — «[backend] Facturación electrónica: facturas y tandas detrás del puerto del proveedor»
- Rama: `feature/invoicing-port-and-batches` (worktree `qep-backend-worktrees/invoicing-port`, desde `develop` `62add502a`)
- Spec anterior: [`2026-12-15-invoicing-proveedor-por-empresa-design.md`](2026-12-15-invoicing-proveedor-por-empresa-design.md) (rebanada 1)
- Estado: plan cerrado (los specs no piden aprobación, decisión del owner del 2026-12-06)

## 1. Qué y por qué

Copia literal del pedido (tarjeta):

> Qué y por qué. Pasar facturas, tandas y el worker de Siigo al módulo `Invoicing`, detrás de un puerto que Siigo implementa. No
> cambia nada en pantalla: existe porque las rebanadas 3 a 6 no pueden existir sin ella. Necesidad: https://trello.com/c/5uc6XOmg.
> Rebanada 2 de 7.
>
> Contrato aprobado por el owner (2026-12-15):
> - Rutas, campos y errores de `/orders/{orderId}/siigo-invoice…` y `/siigo/invoice-batches…` (ya existe, no cambia): responden igual,
>   ahora leyendo del módulo común.
> - Puerto del proveedor (propuesto, interno): preparar (con faltantes), enviar con clave de idempotencia, enviar a la DIAN, consultar
>   (si existe, si está anulada, sus errores) y obtener el PDF. Cada proveedor declara su plazo seguro de reenvío; vencido, no se
>   reenvía y resuelve una persona.
>
> Arquitectura aprobada: `Invoicing` es dueño de facturas, tandas y estados. Siigo conserva su configuración (documento, impuestos,
> pagos, vendedores, productos) y `ISiigoApi`. Se unen en `Bootstrapper`.
>
> Verificado en el código (develop):
> - Reglas a conservar, todas: `.claude/rules/siigo.md` (candado del pedido, guardar antes de enviar, `ToConfirm`, la de flete,
>   anulación todo o nada, marca del pedido después del commit).
> - Plazos de hoy en `SiigoInvoice`: `StaleAfter` 24 h, `SendLease` 8 min, `MissingResolutionDelay` 10 min.
> - SQL crudo que nombra las tablas viejas y hay que mover con ellas: `Bootstrapper/SiigoOpenInvoiceCheck.cs`, la purga del espacio de
>   trabajo (`SiigoTenantDataPurger`) y `CompanyUsageChecker`. `ProjectsSiigoCodes` lee `siigo.variant_links`, que se queda en Siigo.
> - Alegra (documentación leída 2026-12-15): `POST /invoices` con `Idempotency-Key` de 24 h (repetir da 303 con la original; 409 si
>   sigue en curso), envío posterior a la DIAN con `POST /invoices/{id}/open` o `POST /invoices/stamp`, un envío fallido deja la factura
>   en borrador con 400, y el PDF llega como URL. El puerto tiene que admitir esas respuestas sin nombrar a ningún proveedor.
>
> Despliegue (aprobado por el owner, P8): ventana corta sin emitir. `siigo.invoices` registra documentos legales: la migración no borra
> ninguna fila y se comprueba con conteos por estado antes y después. El comentario de cierre trae los pasos de la ventana.
>
> Criterios de aceptación:
> - CA-1 Las pruebas de hoy de emisión, tanda, resolución, sellado, anulación, PDF y WhatsApp pasan sobre el módulo común.
> - CA-2 Un segundo proveedor ficticio, sólo en pruebas, recorre las mismas: éxito, rechazo, sin respuesta, reenvío, plazo vencido y PDF.
> - CA-3 La migración conserva todas las facturas, tandas e ítems, con sus ids, estados y claves de idempotencia.
> - CA-4 Cada factura guarda su proveedor y su conexión, y se consulta con ellos aunque la empresa cambie de asignación.
> - CA-5 `Invoicing` no contiene el texto «siigo» fuera de la migración.
>
> Fuera de esta rebanada: rutas nuevas (3 y 4), llamadas fallidas (6), integrar Alegra.
> Decisiones pendientes del owner: ninguna.

Criterios de aceptación de este spec (los de la tarjeta, tal cual):

- **CA-1.** Las pruebas de hoy de emisión, tanda, resolución, sellado, anulación, PDF y WhatsApp pasan sobre el módulo común.
- **CA-2.** Un segundo proveedor ficticio, sólo en pruebas, recorre las mismas: éxito, rechazo, sin respuesta, reenvío, plazo vencido y
  PDF.
- **CA-3.** La migración conserva todas las facturas, tandas e ítems, con sus ids, estados y claves de idempotencia.
- **CA-4.** Cada factura guarda su proveedor y su conexión, y se consulta con ellos aunque la empresa cambie de asignación.
- **CA-5.** `Invoicing` no contiene el texto «siigo» fuera de la migración.

Prototipo: ninguno (sin cambio en pantalla)

Necesidad: https://trello.com/c/5uc6XOmg

Evidencia: ninguna

Motivo de `ninguna` (contrato de `qcode-dev-ai/docs/evidencia.md`: `API` es «crea o cambia un endpoint o su contrato»): esta rebanada no
crea rutas (eso es 3 y 4) y las de `/orders/{orderId}/siigo-invoice…` y `/siigo/invoice-batches…` responden lo mismo, byte a byte en
forma, campos y códigos. La prueba de que no cambian no es un `.json` nuevo sino que las clases de integración de hoy pasan **sin tocar
sus aserciones** (CA-1, paso 2.4). El puerto es interno.

**Corrección a la tarjeta (gana el código):** `CompanyUsageChecker` no nombra `siigo.invoices`, `siigo.invoice_batches` ni
`siigo.invoice_batch_items` (sólo `siigo.settings.company_id` e `invoicing.company_providers`; `src/Bootstrapper/CompanyUsageChecker.cs`
líneas 51-53). Las facturas no guardan empresa, así que no hay nada que mover ahí: el checker no cambia en esta rebanada. Los dos lectores
crudos que sí nombran las tablas son `SiigoOpenInvoiceCheck` y `SiigoTenantDataPurger`, y además `QueueDoorbellInterceptor`
(`"siigo.invoice_batch_items"`) y el reclamo SQL de `SiigoInvoiceBatchWorker`.

## 2. Diseño

### Glosario

| Término | Nombre en código | Dónde |
| --- | --- | --- |
| Facturación electrónica | `Invoicing` (módulo y esquema `invoicing`) | `src/Modules/Invoicing/` |
| Proveedor de facturación (`InvoicingProvider`): Servicio externo con el que una Empresa emite sus facturas (evitar «proveedor» a secas). | `IInvoicingProvider` (puerto), `ProviderKey` en la factura | `Modules.Invoicing.Application` |
| Tanda de facturación (`InvoiceBatch`): Grupo de pedidos que se mandan a facturar juntos. | `InvoiceBatch`, `InvoiceBatchItem` | `Modules.Invoicing.Domain` |
| Factura (la fila de un documento legal pedido al proveedor) | `Invoice` | `Modules.Invoicing.Domain`, tabla `invoicing.invoices` |
| Conexión (la cuenta del proveedor en Integraciones) | `ConnectionId` en la factura | `invoicing.invoices.connection_id` |

`docs/glosario.md` ya tiene **Facturación electrónica** y **Proveedor de facturación**; entra **Tanda de facturación** con la definición
de la tarjeta.

### Qué se mueve y qué se queda

| Pieza de hoy (Siigo) | Después | Capa y patrón |
| --- | --- | --- |
| `SiigoInvoice` (dominio, 507 líneas) | `Invoice` en `Modules.Invoicing.Domain` | Agregado con sus transiciones, igual que hoy |
| `SiigoInvoiceKind`, `SiigoInvoiceStatus` | `InvoiceKind`, `InvoiceStatus` (mismos nombres de valor: `Order`/`Freight`, `Pending`…`Annulled`) | Dominio |
| `SiigoIdempotencyKey` | `InvoiceIdempotencyKey` (mismo algoritmo: base32 de los 16 bytes del id, 26 caracteres) | Dominio |
| `SiigoInvoiceBatch`, `SiigoInvoiceBatchItem`, `SiigoInvoiceBatchItemStatus`, `SiigoBatchItemState` | `InvoiceBatch`, `InvoiceBatchItem`, `InvoiceBatchItemStatus`, `InvoiceBatchItemState` | Dominio |
| `SiigoResolveTooEarlyException` | `InvoiceResolveTooEarlyException` | Dominio |
| Códigos `siigo.invoice.*` e `siigo.invoice_batch.*` | `InvoicingErrorCodes` con `invoicing.invoice.*` e `invoicing.invoice_batch.*` (ver «Códigos») | Dominio |
| `IssueSiigoInvoiceHandler`, `StampSiigoInvoiceHandler`, `ResolveSiigoInvoiceHandler`, `ConfirmSiigoAnnulmentHandler`, `GetSiigoInvoicePdfHandler`, `SendSiigoInvoiceWhatsAppHandler`, `GetSiigoInvoicesHandler`, `CreateSiigoInvoiceBatchHandler`, `GetSiigoInvoiceBatchHandler`, `ListSiigoInvoiceBatchesHandler`, `SiigoOrderMark`, `SiigoSavedInvoice`, `SiigoInvoiceBatchViews` | Los mismos casos de uso en `Modules.Invoicing.Application/Invoices/` y `…/Batches/` (`IssueInvoiceHandler`, `StampInvoiceHandler`, …), con las mismas reglas; hablan con el proveedor sólo por `IInvoicingProvider` | Aplicación (CQ propio) |
| `ISiigoInvoiceRepository`, `ISiigoInvoiceBatchRepository` y sus implementaciones | `IInvoiceRepository`, `IInvoiceBatchRepository` (Invoicing) | Repositorio + `IInvoicingUnitOfWork` |
| `ISiigoUnitOfWork.LockOrderAsync` y `SiigoInvoiceLock` | `IInvoicingUnitOfWork.LockOrderAsync` e `InvoiceLock` (mismo espacio de candado, ver «Candado») | Infraestructura |
| `SiigoInvoiceBatchWorker`, `SiigoInvoiceBatchOptions` (`Siigo:Batches`) | `InvoiceBatchWorker`, `InvoiceBatchOptions` (`Invoicing:Batches`, mismo `PollSeconds` = 5) en `Modules.Invoicing.Infrastructure/Batches/` | Hosted service con timbre, `SKIP LOCKED` y lease |
| `ISiigoBatchItemInvoker` + `SiigoBatchItemInvoker` (Bootstrapper) | `IInvoiceBatchItemInvoker` (Invoicing) + `InvoicingBatchItemInvoker` (Bootstrapper) | Puerto + adaptador; sigue instalando `DelegatedExecutionContext` |
| `ISiigoInvoiceWhatsApp` + `SiigoInvoiceWhatsApp` (Bootstrapper) | `IInvoiceWhatsApp` (Invoicing) + `InvoicingInvoiceWhatsApp` (Bootstrapper, reenvía a `IInvoiceWhatsAppDelivery` de Quotations) | Puerto + adaptador |
| Métodos de pedido de `ISiigoOrderSource` (`GetVersionAsync`, `MarkInvoicedAsync`, `IsMarkedInvoicedAsync`, `UnmarkInvoicedAsync`, `ListLabelsAsync`) | `IInvoicingOrders` (Invoicing) + `InvoicingOrders` (Bootstrapper, sobre `IExternalOrderInvoicing`); el `provider` que va a Quotations es `Invoice.ProviderKey` (hoy `"siigo"`, el mismo valor que `SiigoOrderSource.Provider`) | Puerto + adaptador |
| `SiigoOpenInvoiceCheck` (Bootstrapper, SQL crudo) | `InvoicingOpenInvoiceCheck` (Bootstrapper, SQL crudo sobre `invoicing.invoices`) | Adaptador de `IExternalInvoiceStatus` |
| Tablas de facturas y tandas en `SiigoTenantDataPurger` | `InvoicingTenantDataPurger` (ya existe) suma `invoices`, `invoice_batches`, `invoice_batch_items` y el conteo `Invoices` | `ITenantDataPurger` |
| `DoorbellQueues.SiigoInvoice = "siigo_invoice"` y `["siigo.invoice_batch_items"]` en `QueueDoorbellInterceptor` | `DoorbellQueues.Invoicing = "invoicing"` y `["invoicing.invoice_batch_items"]`; `InvoicingDbContext` lleva el interceptor | Timbre (BuildingBlocks) |
| `AdvisoryLockNamespaces.SiigoInvoice` | `AdvisoryLockNamespaces.OrderInvoice`, **mismo valor** `20261119` | BuildingBlocks |

**Se queda en Siigo** (es del proveedor): `SiigoSettings` y sus vínculos, `ISiigoApi` y `SiigoApiClient`, `SiigoInvoiceBuilder`,
`SiigoCustomerMapper`, `SiigoPaymentRounding`, `SiigoApiErrors`, `SiigoForeignCityAnnotation`, `ISiigoOrderSource.GetAsync` (la foto del
pedido para armar), `PreviewSiigoInvoiceHandler` (arma un borrador de Siigo y no toca facturas), `siigo.call_failures` (rebanada 6),
`ProjectsSiigoCodes`, los DTO de las rutas viejas (`SiigoInvoiceDto`, `SiigoInvoiceBatchDto`, `SiigoInvoiceBatchItemDto`…, sin sus
fábricas `From(SiigoInvoice…)`), `SiigoEndpoints` sin cambios de rutas, políticas ni `RequireVersion`, y los validadores de los cuerpos
viejos (`IssueSiigoInvoiceValidator`/`SiigoPaymentChoiceRules`, `CreateSiigoInvoiceBatchValidator`, `ListSiigoInvoiceBatchesValidator`):
son los que dan las claves del 422 de hoy (`payments[0].siigoPaymentTypeId`).

**Eventos y outbox:** Siigo no publica eventos de facturas hoy (verificado: `SiigoDbContext` proyecta `platform.outbox_messages` pero
ningún caso de uso de facturas publica). No se mueve nada de outbox.

### El puerto `IInvoicingProvider` (se amplía el de la rebanada 1)

En `Modules.Invoicing.Application/InvoicingPorts.cs`. Los records nuevos van en `InvoicingProviderContracts.cs` del mismo proyecto. Ningún
nombre, código o comentario nombra a un proveedor.

```csharp
public interface IInvoicingProvider
{
    string Key { get; }
    string Name { get; }

    /// Los plazos del proveedor. Se copian a la factura al crearla (ver «Plazos»).
    InvoiceTimings Timings { get; }

    // De la rebanada 1, sin cambios:
    Task<IReadOnlyList<InvoicingConnectionRef>> ListConnectionsAsync(Guid tenantId, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken ct);
    Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken ct);

    // Nuevos:
    // Revisión previa al merge: un reenvío la llama antes de reclamar la fila, para que con la conexión inutilizable (409) quede igual.
    Task EnsureConnectionUsableAsync(Guid tenantId, Guid connectionId, CancellationToken ct);
    Task<InvoicePreparation> PrepareAsync(InvoicePreparationRequest request, CancellationToken ct);
    Task<InvoiceSendResult> SendAsync(InvoiceSendRequest request, CancellationToken ct);
    Task<InvoiceStampResult> SendToTaxAuthorityAsync(InvoiceProviderRef invoice, CancellationToken ct);
    Task<InvoiceLookupResult> LookupAsync(InvoiceProviderRef invoice, CancellationToken ct);
    Task<InvoicePdf> GetPdfAsync(InvoiceProviderRef invoice, CancellationToken ct);
}
```

`ListOpenInvoicesAsync` **sale del puerto** (desviación 1): las facturas ya son de Invoicing, así que `AssignmentWriter` lee las abiertas de
su propio `IInvoiceRepository.ListOpenByConnectionAsync`, con el mismo mapeo (`Pending` → `Sending`, `Unknown` → `ToConfirm`) y el número
de pedido por `IInvoicingOrders.ListLabelsAsync`. `SiigoInvoicingFacts.ListOpenInvoicesAsync` se borra.

Records (todos `sealed record` en `Modules.Invoicing.Application`):

- `InvoiceTimings(TimeSpan SafeResendWindow, TimeSpan SendLease, TimeSpan MissingResolutionDelay)`: `SafeResendWindow` es el plazo seguro
  de reenvío de la tarjeta (hoy `StaleAfter`); `SendLease`, cuánto dura el reclamo de un envío; `MissingResolutionDelay`, cuánto se espera
  tras el último envío sin respuesta para aceptar «no existe». Vive en **Domain** (`Modules.Invoicing.Domain/InvoiceTimings.cs`) porque la
  factura lo guarda.
- `InvoicePaymentChoice(InvoiceKind Kind, Guid ProofId, string ProviderPaymentTypeId)`.
- `InvoicePreparationRequest(Guid TenantId, Guid ConnectionId, Guid OrderId, IReadOnlyList<InvoicePaymentChoice> Payments, InvoicePreparationMode Mode)`.
  `InvoicePreparationMode`: `Issue` (corre **dentro** del candado del pedido y puede escribir en el proveedor lo que la factura necesita antes
  de salir —Siigo: buscar y crear el cliente—; nunca crea la factura) o `Check` (sin escribir nada en el proveedor; la usa la vista previa
  de Siigo por dentro, no Invoicing).
- `InvoicePreparation` (unión): `Ready(IReadOnlyList<PreparedInvoice> Drafts, long OrderVersion)` (la versión del pedido con la que se armaron), `NotReady(IReadOnlyList<InvoiceMissing> Missing)`,
  `TotalsMismatch(decimal QepTotal, decimal ComputedTotal)`, `Refused(InvoicePreparationRefusal Reason)` (`CurrencyUnsupported`,
  `NotConfigured`: la conexión no tiene configuración, hoy `no_connection`).
- `PreparedInvoice(InvoiceKind Kind, string Payload, decimal Total)`: `Payload` es el cuerpo exacto que el proveedor mandará, opaco para
  Invoicing (hoy el JSON de `POST /v1/invoices`); lleva datos del cliente y se guarda en `request_json`.
- `InvoiceMissing(string Code, string? Reference, string? Label)`: el faltante, con los códigos de hoy (`variant_unlinked`…), que no nombran
  al proveedor.
- `InvoiceSendRequest(Guid TenantId, Guid ConnectionId, string Payload, string IdempotencyKey)`.
- `InvoiceSendResult` (unión):
  - `Created(string ProviderInvoiceId, string Number, decimal Total, string? TaxAuthorityId)` — también la respuesta «ya existía con esa
    clave» (el 303 de Alegra). `TaxAuthorityId` no nulo = ya salió a la DIAN (`Stamped`), como el CUFE de hoy.
  - `Rejected(InvoiceRejection Kind, string ErrorDetail, decimal? ExpectedPaymentsTotal, string? AdjustedPayload)` con `InvoiceRejection`:
    `Data`, `PaymentsTotal` (pagos que no suman), `ProviderOutage` (error de servicio del proveedor: no dice si quedó creada),
    `CredentialsRejected`. `ErrorDetail` son sólo códigos del proveedor, nunca su mensaje (regla de `error_detail`), salvo el total esperado.
    `AdjustedPayload`: la petición con los pagos corregidos cuando la diferencia es de redondeo (hoy `SiigoPaymentRounding.Adjust`); el
    proveedor la propone y **Invoicing decide** si la usa (sólo sin envíos sin respuesta, una vez, con otra clave).
  - `NoAnswer(InvoiceNoAnswerReason Reason, bool MayHaveLeft)` con `Timeout`, `Network`, `RateLimited`, `Unavailable`, `InProgress` (el 409
    de Alegra: la misma clave sigue en curso). `MayHaveLeft` en `false` sólo cuando la petición seguro no salió (hoy `partner_id_missing` y
    `auth_without_token`, `SiigoInvoiceSupport.LeftQep`).
- `InvoiceProviderRef(Guid TenantId, Guid ConnectionId, string ProviderInvoiceId)`: **siempre** sale de la fila (`Invoice.ConnectionId`,
  `Invoice.ProviderInvoiceId`) y el proveedor se elige por `Invoice.ProviderKey`, nunca por la asignación vigente de la empresa (CA-4).
- `InvoiceStampResult` (unión): `Stamped(string? TaxAuthorityId)`, `Rejected(string ErrorCode, string ErrorDetail)` (la DIAN la rechazó; en
  Alegra, el 400 que la deja en borrador), `NoAnswer(InvoiceNoAnswerReason Reason)` (hoy 503 `siigo.unavailable`).
- `InvoiceLookupResult` (unión): `Found(bool Annulled, bool AcceptedByTaxAuthority, IReadOnlyList<string> ErrorCodes)`, `Deleted`,
  `Unrecognized(int? Status)`. Falla cerrado como hoy: lo que no se entiende es `Unrecognized` y no libera nada.
- `InvoicePdf(ReadOnlyMemory<byte> Content)`: el puerto entrega bytes. Un proveedor que da una URL (Alegra) la descarga dentro de su
  adaptador, con su propio plazo: QEP nunca guarda el PDF (regla de Siigo, que pasa a Invoicing) y la URL no sale del adaptador.
- `InvoicingConnectionUnavailableException : ResourceConflictException` (409 `invoicing.connection_unavailable`, el motivo en el mensaje):
  la lanza el adaptador cuando la conexión no se puede usar (pausada, credenciales ilegibles…), antes de llamar al proveedor.

**Siigo como proveedor.** `SiigoInvoicingProvider` (Bootstrapper, existe desde la rebanada 1) implementa lo nuevo delegando en un servicio
público de Siigo, `SiigoInvoicingOperations` (`Modules.Siigo.Application/Invoicing/`), que contiene lo que hoy está dentro de
`IssueSiigoInvoiceHandler`, `StampSiigoInvoiceHandler`, `ConfirmSiigoAnnulmentHandler` y `SiigoInvoiceSupport` y que es de Siigo: cargar la
foto del pedido y la configuración por conexión (`FindByConnectionForInvoiceAsync`), armar con `SiigoInvoiceBuilder`, la ciudad del exterior
(sólo en `Issue`), el cliente (`FindCustomerAsync`/`CreateCustomerAsync`, sólo en `Issue`), `CreateInvoiceAsync` y su clasificación
(`ErrorCodeOf`, `IsServiceUnavailable`, `LeftQep`, `SiigoPaymentRounding.Adjust`), `StampInvoiceAsync` + `GetStampErrorsAsync`,
`GetInvoiceAsync` (con `InvoiceNotFoundCodes` vacía a propósito) y `GetInvoicePdfAsync`. Devuelve records propios de Siigo; el adaptador
los traduce a los del puerto (Siigo no ve Invoicing). `Timings` de Siigo: `SiigoInvoicingTimings.Value = (24 h, 8 min, 10 min)` en
`Modules.Siigo.Application`; `SiigoTimeoutBudgetTests` pasa a medir contra ese valor.

### Plazos por proveedor: se guardan en la factura

`Invoice` guarda los tres plazos del proveedor con que nació (`stale_after`, `send_lease`, `missing_resolution_delay`, columnas `interval
NOT NULL`) y sus métodos (`IsBeingSent`, `CanResend`, `IsStale`, `MissingAvailableAt`, `OffersResolution`) los leen de la fila. Motivos: la
regla «vencido, no se reenvía y resuelve una persona» vale para la clave que se mandó con los plazos de ese momento; la factura se sigue
leyendo aunque la empresa cambie de proveedor (CA-4); y las firmas de dominio no cambian (las pruebas de hoy se mueven sin reescribirse).
`Invoice.PendingFor(...)` recibe `InvoiceTimings`. Las filas migradas toman los de Siigo (24 h, 8 min, 10 min) con el `DEFAULT` del `ADD
COLUMN` (ver «Migración»).

El lease del worker (`InvoiceBatchWorker.Lease`, 12 min) tiene que ser mayor que el `SendLease` de **todo** proveedor registrado:
`CompositionRootTests.TheBatchLeaseOutlastsEveryProviderSendLease` lo amarra resolviendo `IEnumerable<IInvoicingProvider>`.

### Esquema `invoicing.*` y la migración de datos

Las tres tablas se **mueven en el mismo lugar** (no se copian): `ALTER TABLE … SET SCHEMA` conserva filas, ids, índices, `CHECK`, la FK
`invoice_batch_items → invoice_batches` en cascada y el índice parcial `IX_invoices_tenant_order_kind` con su filtro. Precedente:
`RenameToOrders` de Quotations (`RenameTable(..., newSchema: ...)`).

Migración `MoveInvoicesFromSiigo` del `InvoicingDbContext` (`Up`, SQL en un bloque `DO $$ … $$`, todo en la transacción de la migración):

1. **Guardas, que abortan sin cambiar nada** (`RAISE EXCEPTION` con el conteo; la ventana las evita antes):
   - `siigo.invoice_batch_items` con algún ítem `Pending` o `Sending`: la ventana es «sin emitir» y el worker tiene que estar drenado (un
     ítem a medias guarda `payments_json` con la forma vieja y su reclamo apunta a la tabla vieja).
   - `siigo.invoices` con alguna fila `Pending`, `unanswered_at IS NULL` y `error_code IN ('siigo.invoice.timeout',
     'siigo.invoice.network', 'siigo.invoice.rate_limited', 'siigo.invoice.siigo_service')`: son las filas del despliegue de
     `AddSiigoBackgroundInvoicing` que el dominio trata como sin respuesta por su código. Invoicing ya no reconoce esos códigos (CA-5); el
     paso de la ventana corre antes el `BackfillSql` de esa migración, que la regla de Siigo ya pide al owner.
   - `invoicing.invoices` ya existe: no hace nada (repetible).
   - `siigo.invoices` no existe: aborta con «Siigo debe migrar antes que Invoicing» (`Program.cs` ya inicializa Siigo antes).
2. `ALTER TABLE siigo.invoices SET SCHEMA invoicing`, igual `invoice_batches` e `invoice_batch_items`.
3. `ALTER TABLE invoicing.invoices RENAME COLUMN siigo_invoice_id TO provider_invoice_id` y `siigo_total TO provider_total` (sin
   pérdida: el tipo y los valores no cambian).
4. `ALTER TABLE invoicing.invoices ADD COLUMN provider_key varchar(40) NOT NULL DEFAULT 'siigo'`, `ADD COLUMN stale_after interval NOT NULL
   DEFAULT interval '24 hours'`, `send_lease … DEFAULT interval '8 minutes'`, `missing_resolution_delay … DEFAULT interval '10 minutes'`, y
   después `ALTER COLUMN … DROP DEFAULT` de las cuatro (las filas nuevas las llena el dominio). Un `ADD COLUMN` con `DEFAULT` llena las filas
   existentes sin un `UPDATE` y no pisa ningún valor guardado.
5. Índice `IX_invoices_tenant_connection_status (tenant_id, connection_id) WHERE status IN ('Pending','Unknown')` para
   `ListOpenByConnectionAsync` (lo que frena cambiar el proveedor).

`connection_id`, `idempotency_key`, `request_json`, `status`, `error_code`, `error_detail`, `cufe` y el resto quedan con su nombre y su valor.
**Ningún `UPDATE`, `DELETE`, `TRUNCATE` ni `DROP` en el `Up`.** Los `error_code` guardados siguen diciendo `siigo.invoice.*`: son datos de
un documento legal y no se reescriben (ver «Códigos»).

`Down` (sólo rollback manual): quita el índice nuevo, `DROP COLUMN` de las cuatro columnas nuevas, renombra las dos columnas de vuelta y
`SET SCHEMA siigo` de las tres tablas. Conserva todas las filas, incluidas las emitidas después del despliegue.

**Siigo suelta las entidades de su modelo** con la migración `HandInvoicesToInvoicing` del `SiigoDbContext`, **sin operaciones** en `Up`
ni `Down` (sólo actualiza el snapshot): generada con `dotnet ef migrations add` y vaciada a mano, porque EF propondría `DropTable`. Corre
antes que la de Invoicing (`Program.cs`, `RunUnderStartupLockAsync`, orden que ya existe).

`InvoicingDbContext` mapea `invoices`, `invoice_batches`, `invoice_batch_items` con los nombres de columna de arriba, las mismas
restricciones e índices (`IX_invoices_tenant_order_kind`, `IX_invoices_tenant_order`, `IX_invoice_batches_tenant_created`,
`IX_invoice_batch_items_batch_order`, `IX_invoice_batch_items_claim`, `IX_invoice_batch_items_tenant_order_open`) y el
`QueueDoorbellInterceptor`. El snapshot de Invoicing tiene que coincidir con el esquema que dejó el SQL: `InvoicingDbContextMappingTests`
(nuevo, `HasPendingModelChanges() == false`) y `SiigoDbContextMappingTests` lo amarran.

### Columnas de proveedor y conexión por factura (CA-4)

`Invoice.ProviderKey` (`provider_key`, `varchar(40)`, la misma longitud que `CompanyInvoicingProvider.ProviderKeyMaxLength`) y
`Invoice.ConnectionId` (ya existía) se fijan al crear la fila con lo que diga la asignación **en ese momento** y no cambian nunca. Todo lo que
vuelve a hablar con el proveedor sobre una fila existente —reenviar (`ResumeAsync`), sellar, consultar la anulación, el PDF y el WhatsApp—
resuelve el proveedor con `ProviderKey` y le pasa `ConnectionId` de la fila; la asignación vigente de la empresa sólo se lee al **armar una
factura nueva**. Un `ProviderKey` que ya no tiene proveedor registrado responde 409 `invoicing.connection_unavailable` (no un 500).

### Códigos de error y las rutas viejas

- **Invoicing escribe y lanza sólo códigos `invoicing.*`.** `InvoicingErrorCodes` suma, con el mismo sufijo que los de hoy:
  `invoicing.invoice.not_ready`, `.totals_mismatch`, `.payments_exceed_total`, `.payments_mismatch`, `.currency_unsupported`,
  `.no_company`, `.no_connection`, `.already_exists`, `.state_invalid`, `.resolve_too_early`, `.not_found`, `.annulment_unverifiable`,
  `.not_annulled`, `.annulment_unclear`, `.timeout`, `.network`, `.rate_limited`, `.unavailable`, `.interrupted`, `.freight_pending`,
  `.freight_not_created`, `.freight_unconfirmed`, `.resolved_missing`, `.rejected`, `.order_rejected`, y con nombre neutro
  `invoicing.invoice.provider_service` (hoy `siigo_service`), `invoicing.invoice.annulled_by_provider` (hoy `annulled_in_siigo`),
  `invoicing.invoice.deleted_by_provider` (hoy `deleted_in_siigo`), `invoicing.connection_unavailable`, `invoicing.unavailable`, y los
  `invoicing.invoice_batch.size`, `.orders`, `.not_found`, `.forbidden`, `.order_in_progress`.
- **Las filas viejas conservan sus `siigo.invoice.*`.** Donde el dominio compara un código guardado (el ítem de tanda frente a la de flete,
  `InvoiceBatchItemDto.From`) usa `InvoicingErrorCodes.SameReason(stored, code)`, que compara lo que sigue al primer punto (`invoice.freight_pending`):
  así una fila de antes y una de después dicen lo mismo, sin que Invoicing escriba «siigo». Las tres razones renombradas (`provider_service`,
  `annulled_by_provider`, `deleted_by_provider`) no se comparan en ningún lugar salvo `UnrecordedAttemptAt`, y las filas viejas que lo
  necesitarían las frena la guarda de la migración.
- **La traducción a las rutas viejas vive en Bootstrapper**, en `SiigoLegacyCodes` (tabla explícita `invoicing.* → siigo.*`, con los tres
  renombres a mano y `invoicing.connection_unavailable → siigo.connection_unavailable`, `invoicing.unavailable → siigo.unavailable`). Un código
  que no empieza por `invoicing.` (los ya guardados `siigo.*`, los de Quotations, `authorization.denied`, `validation.failed`,
  `concurrency.conflict`) pasa igual. `SiigoLegacyCodesTests.EveryInvoicingCodeHasItsSiigoTwin` recorre por reflexión las constantes de
  `InvoicingErrorCodes` (menos las de asignación de la rebanada 1, que tienen su propio contrato) y exige pareja; `TheTwinsAreTheCodesOfToday`
  compara la tabla con las constantes de `SiigoErrorCodes` más los dos literales de hoy (`siigo.invoice.rejected`, `siigo.invoice.order_rejected`).

### Cómo se mantienen idénticas las rutas viejas

`SiigoEndpoints` **no cambia**: mismas rutas, políticas (`siigo.invoice.issue` acepta también `invoicing.invoice.issue`, rebanada 1),
`RequireVersion` y DTO. Sus handlers de facturas y tandas quedan como **fachada** delgada en `Modules.Siigo.Application/Invoicing/`:

1. `SiigoAuthorization.EnsureAsync` (tenant, permiso o su equivalente, módulo `siigo` o `invoicing`), como hoy.
2. El validador de hoy del cuerpo (mismas claves del 422).
3. Un puerto nuevo de Siigo, `ISiigoInvoicing` (en `SiigoPorts.cs`), con un método por ruta: `ListAsync`, `StampAsync`, `ResolveAsync`,
   `ConfirmAnnulmentAsync`, `GetPdfAsync`, `SendWhatsAppAsync`, `CreateBatchAsync`, `GetBatchAsync`, `ListBatchesAsync`, y
   `IsOrderQueuedAsync` (la disponibilidad, `SiigoInvoiceAvailabilityHandler`, que se queda en Siigo y hoy lee el repositorio de tandas).
   Recibe y devuelve los tipos de Siigo de hoy (`SiigoInvoiceDto`, `SiigoInvoiceBatchDto`, `SiigoPaymentChoice`…).

El adaptador `SiigoInvoicingGateway` (Bootstrapper, ve los dos módulos) despacha el comando de Invoicing por `IRequestDispatcher`, mapea el
DTO neutro (`InvoiceDto.ProviderTotal → SiigoInvoiceDto.SiigoTotal`, `InvoiceBatchItemDto.ProviderErrors → SiigoErrors`, cada `ErrorCode`
por `SiigoLegacyCodes`) y traduce las excepciones de Invoicing a sus gemelas de Siigo con el código traducido (mismo tipo de error, mismo
status por `ApiExceptionHandler`, mismas extensiones): `InvoiceNotReadyException → SiigoInvoiceNotReadyException`,
`InvoiceTotalsMismatchException → SiigoInvoiceTotalsMismatchException`, `InvoiceResolveTooEarlyException → SiigoResolveTooEarlyException`,
`InvoiceAnnulmentRejectedException → SiigoAnnulmentRejectedException`, `InvoiceBatchOrderInProgressException →
SiigoInvoiceBatchOrderInProgressException`, y `DomainException`/`ResourceConflictException`/`ResourceNotFoundException` genéricas con el
código traducido. Es una traducción en el borde, como `SiigoUnitOfWork.Translate` con las violaciones de base: un `Translate(Exception) →
Exception?` probado sin base, y lo que no reconoce sube tal cual. Un mapa de `IHasFieldErrors` conserva sus claves.

**El acceso de hoy no se pierde.** Los casos de uso de Invoicing autorizan con `InvoicingAuthorization` y `invoicing.invoice.issue` en el
módulo `invoicing`. Un rol con sólo `siigo.invoice.issue`, o un tenant con `siigo` prendido y sin `invoicing` (D-6 de la rebanada 1), los
perdería. Hasta la rebanada 7 Bootstrapper registra alias: `InvoicingAccessAlias(Permission: "invoicing.invoice.issue", AcceptedToo:
SiigoPermissions.InvoiceIssue)` (igual con `settings.manage` y `calls.read`) e `InvoicingModuleAlias(TenantModuleKeys.Siigo)`.
`InvoicingAuthorization.EnsureAsync` recibe `InvoicingAccess` (servicio con `IEnumerable` de alias) y acepta el permiso o un alias, el módulo
`invoicing` o un alias. Invoicing no escribe «siigo»: el texto vive en Bootstrapper. `InvoicingBatchItemInvoker` mira lo mismo con los
permisos de quien pidió la tanda. `InvoicingOpenInvoiceCheck` bloquea con `invoicing` **o** un módulo alias prendido, y no bloquea con los
dos apagados (la regla de hoy: sin módulo no hay pantalla para resolver).

### Candado del pedido

`InvoicingUnitOfWork.LockOrderAsync` toma `pg_advisory_xact_lock(AdvisoryLockNamespaces.OrderInvoice, hashtext(orderId))`, el mismo
par de hoy (`20261119`, `SiigoInvoiceLock.Key`). Se renombra la constante y no su valor: `AdvisoryLockNamespaceTests` sigue en verde y no
hay ventana en que dos versiones tomen candados distintos para el mismo pedido. El HTTP de la emisión del cliente, el sellado y la
anulación sigue corriendo dentro del candado (regla de Siigo, spec 2026-12-11): ahora es la llamada a `PrepareAsync(Issue)`,
`SendToTaxAuthorityAsync` y `LookupAsync` dentro de la transacción de Invoicing. El `POST` de la factura sigue después del commit, sin
candado. `TwoConcurrentStampsSendToTheDianOnce` y `TwoConcurrentIssuesCreateTheCustomerOnce` lo siguen fijando.

### SQL crudo, purga y timbre

- `InvoicingOpenInvoiceCheck` (Bootstrapper, reemplaza a `SiigoOpenInvoiceCheck`): `SELECT 1 FROM invoicing.invoices WHERE tenant_id = … AND
  order_id = … AND status NOT IN ('Rejected','Failed','Annulled') LIMIT 1`, sobre la conexión del `InvoicingDbContext`. La lista de estados
  sigue igual en el filtro del índice y en `Invoice.IsLive`. Lo amarra `TheRealStatusAdapterSeesOpenInvoices` (se queda en
  `SiigoInvoiceApiTests`, con el adaptador nuevo). Va a `.claude/rules/sql-entre-modulos.md`.
- `InvoicingTenantDataPurger`: suma `invoice_batch_items`, `invoice_batches`, `invoices` (en ese orden; los ítems caen en cascada con la
  tanda) y `CountAsync` devuelve `Invoices` con `count(*) FROM invoicing.invoices`. `SiigoTenantDataPurger` las quita y deja de contar
  `Invoices`. Sigue siendo la única purga de un documento legal: la eliminación del espacio de trabajo.
- `QueueDoorbellInterceptor`: `["invoicing.invoice_batch_items"] = DoorbellQueues.Invoicing`. El canal de Valkey cambia de
  `qep:wake:siigo_invoice` a `qep:wake:invoicing`; con el corte no conviven pods viejos y nuevos. `DoorbellQueues.SiigoInvoice` se borra.
- `CompanyUsageChecker`: no cambia (ver la corrección del §1).
- `ProjectsSiigoCodes`: no cambia (`siigo.variant_links` se queda en Siigo).

### Auditoría

Invoicing audita en la misma transacción que el cambio, por `IInvoicingAuditPublisher` (ya existe, `Source = "invoicing"`), con las mismas
ocasiones y el mismo cuerpo de hoy (pedido, tipo, estado, número, código, `outcome`, `fromStatus`; nunca la petición, el cliente ni la clave).
Acciones nuevas: `invoicing.invoice.created`, `.rejected`, `.unanswered`, `.payments_adjusted`, `.resolved`, `.annulled`,
`.whatsapp_sent`, `invoicing.invoice_batch.requested`; recursos `invoice` e `invoice_batch`. Las entradas viejas no se tocan (desviación 2).

### WhatsApp

`SendInvoiceWhatsAppHandler` (Invoicing) pide el PDF a `provider.GetPdfAsync` con la fila y lo entrega por `IInvoiceWhatsApp`; el adaptador
`InvoicingInvoiceWhatsApp` reenvía a `IInvoiceWhatsAppDelivery` de Quotations (`WhatsAppChannelSelection` sigue siendo `internal` de
Quotations). `canSendWhatsApp` de la lista sale del mismo `CanSendAsync`. Nada del PDF, la URL ni el teléfono entra a logs, auditoría ni
respuestas (`SiigoNoLeakTests` sigue en verde).

### Prueba de arquitectura de CA-5

`InvoicingLayerTests.InvoicingSourceNeverNamesSiigo`: busca la raíz del worktree subiendo desde `AppContext.BaseDirectory` hasta el `.git`
(como `AdvisoryLockNamespaceTests` lee archivos) y recorre `src/Modules/Invoicing/**/*.cs` y `*.csproj`, **salvo**
`Persistence/Migrations/`; falla con la lista de archivo:línea que contengan `siigo` sin distinguir mayúsculas (código, cadenas y
comentarios). Además, `SiigoLayerTests.SiigoNoLongerOwnsInvoices`: ningún tipo de los ensamblados de Siigo se llama `SiigoInvoice`,
`SiigoInvoiceBatch`, `SiigoInvoiceBatchItem`, `SiigoInvoiceBatchWorker`, `ISiigoInvoiceRepository` ni `ISiigoInvoiceBatchRepository` (contra
«copiar en vez de mover»).

Los comentarios de la rebanada 1 que hoy nombran a Siigo dentro de Invoicing (`InvoicingAssignments.cs` 14, 160, 165;
`InvoicingAuthorization.cs` 7; `InvoicingPermissions.cs` 3; `InvoicingPorts.cs` 5, 7, 26; `CompanyInvoicingProvider.cs` 7) se reescriben en
neutro. La migración `InitialInvoicing` queda como está (excluida).

### Desviaciones (se nombran en el cierre; no frenan)

1. **`IInvoicingProvider.ListOpenInvoicesAsync` sale del puerto** (contrato interno de la rebanada 1): las facturas abiertas son de
   Invoicing.
2. **Acciones de auditoría nuevas `invoicing.*`** y recursos `invoice`/`invoice_batch` para lo que se audite desde el despliegue. La pantalla
   de auditoría no tiene etiqueta para ellas: al cerrar se crea la tarjeta `[frontend]` para sumarlas (las viejas siguen igual). Es lo
   único que puede verse distinto en una pantalla, y no en la de facturación.
3. **Códigos `invoicing.*` en las filas nuevas** (columna `error_code` y `error_code` de los ítems); las rutas viejas siguen respondiendo
   `siigo.*` por `SiigoLegacyCodes`.
4. **Renombres sin cambio de valor visible:** `AdvisoryLockNamespaces.SiigoInvoice → OrderInvoice` (mismo número); timbre `siigo_invoice →
   invoicing`; configuración `Siigo:Batches → Invoicing:Batches` (verificado: ningún `appsettings*.json` ni `k8s/` la sobreescribe).
5. **Plazos guardados por fila** (tres columnas) en vez de constantes del dominio.
6. **Guardas que abortan la migración** si hay ítems de tanda abiertos o filas del despliegue de `AddSiigoBackgroundInvoicing` sin relleno.
7. **La corrección del §1 sobre `CompanyUsageChecker`.**

### Alternativas descartadas

- **Camino corto: dejar las tablas en `siigo.*` y que Invoicing las mapee por nombre.** La tarjeta dice que Invoicing es dueño; el siguiente
  proveedor escribiría en el esquema de otro, y CA-5 prohíbe el texto en el mapeo.
- **Camino corto: copiar las filas a tablas nuevas con `INSERT … SELECT`** y dejar las viejas. Duplica documentos legales, deja dos fuentes
  que divergen y un rollback por `Down` perdería las facturas emitidas después del despliegue. `SET SCHEMA` mueve sin copiar y el `Down` las
  devuelve todas.
- **Camino corto: que Invoicing guarde y lance `siigo.invoice.*`** (o que el proveedor le dicte los códigos). Rompe CA-5 y ata los códigos
  del módulo común a un proveedor; las rutas 3 y 4 tendrían que traducir al revés.
- **Reescribir los `error_code` viejos con un `UPDATE` a `invoicing.*`.** Pisa valores guardados de un documento legal en el `Up` (regla
  dura).
- **Mover las rutas a `src/Api` o a `Invoicing.Api`.** En `Invoicing.Api` rompe CA-5 (`/siigo-invoice`); en `src/Api` duplicaría políticas,
  `RequireVersion`, validadores y DTO que ya están en `SiigoEndpoints`. La fachada de Siigo + puerto + adaptador en Bootstrapper es el patrón
  de siempre (puertos de Siigo, adaptadores en Bootstrapper) y se retira entero en la rebanada 7.
- **Traducir los códigos en `ApiExceptionHandler` con metadatos de la ruta.** Es una pieza nueva en el manejador central para algo que se va
  en la rebanada 7; la traducción en el adaptador cubre también los códigos de los DTO.
- **Pasar `InvoiceTimings` como parámetro a cada método del dominio.** Cambia ~30 llamadas y todas las pruebas de dominio, y la factura
  igual tiene que saber con qué plazos nació si la empresa cambia de proveedor.
- **Constantes de plazo en Invoicing.** La tarjeta pide que cada proveedor declare el suyo.
- **Que el puerto devuelva la URL del PDF.** Obligaría a Invoicing a descargar con un cliente HTTP propio y a manejar URLs firmadas que no
  deben salir del adaptador.
- **Quitar `UnrecordedAttemptAt` del dominio.** Sigue siendo útil para una fila que el proveedor deje con un motivo de envío y sin
  `unanswered_at`; se conserva con los códigos neutros y la guarda cubre las filas viejas.

### Decisiones abiertas

Ninguna. Ningún `Up` borra datos, no hay secretos nuevos y no hay decisión de producto: el contrato y la arquitectura los aprobó el owner en
la tarjeta.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `Invoice`, `InvoiceBatch`, `InvoiceBatchItem` y sus pruebas | `src/Modules/Siigo/Modules.Siigo.Domain/SiigoInvoice.cs`, `SiigoInvoiceBatch.cs` (se mueven con `git mv`) |
| Records del puerto (uniones de resultado) | `SiigoInvoiceOutcome`, `SiigoStampOutcome`, `SiigoInvoiceLookup` en `src/Modules/Siigo/Modules.Siigo.Application/ISiigoApi.cs` |
| `SiigoInvoicingOperations` | `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingFacts.cs` (servicio público de Siigo para el adaptador) |
| `SiigoInvoicingProvider` (lo nuevo) | `src/Bootstrapper/SiigoInvoicingProvider.cs` (rebanada 1) |
| Casos de uso de Invoicing | Los de `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/` que reemplazan (`IssueSiigoInvoice.cs`, `StampSiigoInvoice.cs`, …) |
| `InvoicingAccess` y alias | `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAuthorization.cs`; registro como `SiigoRegistration.AddSiigoModulePolicies` |
| `IInvoicingOrders` + `InvoicingOrders` | `ISiigoOrderSource` en `SiigoPorts.cs` y `src/Bootstrapper/SiigoOrderSource.cs` |
| `IInvoiceWhatsApp` + `InvoicingInvoiceWhatsApp` | `src/Bootstrapper/SiigoInvoiceWhatsApp.cs` |
| `IInvoiceBatchItemInvoker` + `InvoicingBatchItemInvoker` | `src/Bootstrapper/SiigoBatchItemInvoker.cs` |
| `InvoiceBatchWorker`, `InvoiceBatchOptions` | `src/Modules/Siigo/Modules.Siigo.Infrastructure/Batches/SiigoInvoiceBatchWorker.cs`, `SiigoInvoiceBatchOptions.cs` |
| Repositorios y unidad de trabajo (candado, traducción por índice) | `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoInvoiceRepository.cs`, `SiigoInvoiceBatchRepository.cs`, `SiigoUnitOfWork.cs` |
| Migración que mueve tablas | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/20260914181546_RenameToOrders.cs` (`RenameTable` con `newSchema`) y el bloque `DO $$` con `to_regclass` de `src/Modules/Invoicing/.../Migrations/20261215182831_InitialInvoicing.cs` |
| Prueba de migración hasta un punto | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingMigrationTests.cs` y `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductPricesMigrationTests.cs` |
| `InvoicingDbContextMappingTests` | `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoDbContextMappingTests.cs` |
| `SiigoInvoicingGateway` (puerto de Siigo que reenvía) | `src/Bootstrapper/SiigoCompanyAssignments.cs` |
| Traducción de excepciones sin base | `SiigoUnitOfWork.Translate` y `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoUnitOfWorkTranslationTests.cs` |
| `InvoicingOpenInvoiceCheck` | `src/Bootstrapper/SiigoOpenInvoiceCheck.cs` |
| Purga | `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoTenantDataPurger.cs` y `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingTenantDataPurgerTests.cs` |
| Proveedor ficticio de pruebas | `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/FakeSiigoApi.cs` |
| Harness de integración con tandas | `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoicingHarness.cs` (`IssueThroughBatchAsync`, `DrainAsync`) e `InvoicingApiHarness.cs` |
| Prueba que lee el código fuente | `tests/ArchitectureTests/ArchitectureTests/AdvisoryLockNamespaceTests.cs` |
| Entrada del inventario de réplicas | la de `SiigoInvoiceBatchWorker` en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` |
| Archivo de reglas del módulo | `.claude/rules/siigo.md` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` nunca borra datos** (la migración mueve, renombra columnas y agrega; las guardas sólo abortan; antes
  del merge se revisan los `Up` de `MoveInvoicesFromSiigo` y `HandInvoicesToInvoicing` y se le informa al owner); TDD con RED y GREEN
  literales; no inventar; la autoridad es el código (corrección de `CompanyUsageChecker`); commits con `Session:` y `Co-Authored-By:`; nada
  a `main`, nada de push; specs y contratos no piden aprobación (desviaciones al cierre).
- `CLAUDE.md` § Convenciones del backend: BFF (los DTO viejos no cambian; el neutro dice en su comentario por qué calcula `canResend`,
  `canResolve`…); aislamiento de tenant en doble capa (fachada de Siigo **y** caso de uso de Invoicing), 403 nunca 404; ningún status a mano
  (`ApiExceptionHandler`); traducir errores de base en Infrastructure por **nombre de índice** (`IX_invoices_tenant_order_kind` →
  `already_exists`, `IX_invoice_batch_items_tenant_order_open` → `order_in_progress`); auditoría en la misma transacción.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (nunca `Set-Content`); `dotnet build | tail` esconde el exit
  code; rutas absolutas del worktree y `git status --short` también en el checkout principal; `Api.exe` bloquea la integración.
- `CLAUDE.md` § Ejecución de planes por bloques y § Verificación: tres bloques, un implementador cada uno, commit por tarea, integración
  filtrada por nombre; la clase completa una vez por bloque; el gate lo corre quien cierra la rama.
- `.claude/rules/siigo.md`: **todas** sus reglas de facturas y tandas siguen valiendo y pasan a `.claude/rules/invoicing.md` en neutro
  (candado del pedido con el HTTP adentro, guardar antes de enviar, `CancellationToken.None` al registrar una respuesta recibida, por
  confirmar nunca pasa a `Rejected`, la de flete sólo después de la del pedido, `canResend`/`canResolve`/`canResolveMissing`/`orderMarkFailed`
  calculados al leer, anulación todo o nada con la marca quitada después del commit, `InvoiceNotFoundCodes` vacía, ningún reintento solo,
  tanda de 50 con un intento, `finished_at` leído, `error_detail` sólo códigos, `request_json` nunca sale, el PDF no se guarda, WhatsApp es de
  Quotations). Las de Siigo puro (cuerpo de la factura, retenciones, redondeo, cliente, ciudades, `id_type`, Excel de Ritual) se quedan.
- `.claude/rules/sql-entre-modulos.md`: entrada nueva para `InvoicingOpenInvoiceCheck` (`invoicing.invoices (tenant_id, order_id,
  status)`) y para la migración `MoveInvoicesFromSiigo`, que lee y mueve `siigo.invoices`, `siigo.invoice_batches`,
  `siigo.invoice_batch_items` por nombre; se corrige la de `SiigoOpenInvoiceCheck`.
- `.claude/rules/build-y-despliegue.md`: expand/contract → esta migración **rompe al código viejo** (las tablas cambian de esquema): va con
  **corte** (`Recreate` o el backend a cero réplicas); `dotnet ef migrations add <Nombre> --project src/Modules/<Modulo>/Modules.<Modulo>.Infrastructure
  --context <Modulo>DbContext -o Persistence/Migrations`; inicialización dentro de `RunUnderStartupLockAsync`; un hosted service movido se
  reclasifica en `MultiReplicaInventory` en el mismo commit; lock files de los `.csproj` que cambien de referencias.
- `.claude/rules/companies.md`: no cambia (las facturas no nombran empresa); `InvoicingUnitOfWork` conserva su `ReferenceSource` de la
  asignación.
- `.claude/rules/tenancy-y-servicios.md`: tabla con `tenant_id` → `ITenantDataPurger` (las tres pasan al purgador de Invoicing;
  `TenantDeletionCoverageTests`).
- `.claude/rules/infra-valkey-sesiones.md`: el timbre cambia de canal; con el corte no hay mezcla.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica en `*.UnitTests`; Postgres sólo para base o HTTP; Kiri en Windows con
  `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `qcode-dev-ai/docs/atajos.md`: camino largo; pruebas sin tautologías, sin acoplarse a la implementación y con dobles sólo en los bordes (el
  proveedor y `ISiigoApi` son el borde; el repositorio y el dominio, no).

## 5. Archivos

Producción, Invoicing (nuevos salvo que diga «cambia»):

- `src/Modules/Invoicing/Modules.Invoicing.Domain/Invoice.cs`: la factura (de `SiigoInvoice.cs`, con `ProviderKey`, `ProviderInvoiceId`,
  `ProviderTotal` y plazos por fila).
- `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoiceKind.cs`, `InvoiceStatus.cs`, `InvoiceIdempotencyKey.cs`, `InvoiceTimings.cs`,
  `InvoiceResolveTooEarlyException.cs`: tipos del dominio.
- `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoiceBatch.cs` (con `InvoiceBatchItem`), `InvoiceBatchItemStatus.cs`,
  `InvoiceBatchItemState.cs`: la tanda.
- `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoicingErrorCodes.cs` (cambia): los códigos de factura y tanda, y `SameReason`.
- `src/Modules/Invoicing/Modules.Invoicing.Domain/CompanyInvoicingProvider.cs` (cambia): comentario neutro.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPorts.cs` (cambia): puerto ampliado, `IInvoiceRepository`,
  `IInvoiceBatchRepository`, `IInvoicingOrders`, `IInvoiceWhatsApp`, `IInvoiceBatchItemInvoker`, `LockOrderAsync` en `IInvoicingUnitOfWork`;
  comentarios neutros.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingProviderContracts.cs`: los records y uniones del puerto.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAccess.cs`: alias de permiso y de módulo.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAuthorization.cs` (cambia): acepta alias; comentario neutro.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPermissions.cs` (cambia): comentario neutro.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAssignments.cs` (cambia): facturas abiertas del repositorio propio;
  comentarios neutros.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAuditActions.cs` (cambia): acciones y recursos de factura y tanda.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/InvoiceDto.cs`: DTO neutro con su nota BFF.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/InvoiceSupport.cs`: autorización, proveedor de la fila, `Current`,
  `IsFreightWaitingForTheOrder`, auditoría.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/IssueInvoice.cs`: emitir (comando, validador, handler).
- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/StampInvoice.cs`, `ResolveInvoice.cs`, `ConfirmInvoiceAnnulment.cs`,
  `GetInvoicePdf.cs`, `SendInvoiceWhatsApp.cs`, `GetInvoices.cs`: los demás casos de uso.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/InvoiceOrderMark.cs`, `InvoiceSavedRead.cs`: de `SiigoOrderMark` y
  `SiigoSavedInvoice`.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/InvoiceExceptions.cs`: `InvoiceNotReadyException`,
  `InvoiceTotalsMismatchException`, `InvoiceAnnulmentRejectedException`, `InvoicingConnectionUnavailableException`.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Batches/InvoiceBatches.cs`: crear, leer y listar tandas, sus DTO, vistas y
  `InvoiceBatchOrderInProgressException`.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Modules.Invoicing.Application.csproj` (cambia, si hace falta `FluentValidation` o
  `Microsoft.Extensions.Logging.Abstractions`) y su lock.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingDbContext.cs` (cambia): mapeo de las tres tablas,
  constantes de índices.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoiceRepository.cs`, `InvoiceBatchRepository.cs`: repositorios.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingUnitOfWork.cs` (cambia): `LockOrderAsync` y traducción de
  `IX_invoices_tenant_order_kind` e `IX_invoice_batch_items_tenant_order_open`.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoiceLock.cs`: la clave del candado.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingTenantDataPurger.cs` (cambia): las tres tablas y el conteo.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/Migrations/<ts>_MoveInvoicesFromSiigo.cs` (+ `.Designer.cs`,
  `InvoicingDbContextModelSnapshot.cs`): la migración.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Batches/InvoiceBatchWorker.cs`, `InvoiceBatchOptions.cs`: el worker.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/InvoicingInfrastructureExtensions.cs` (cambia): repositorios, worker, opciones.

Producción, Siigo:

- `src/Modules/Siigo/Modules.Siigo.Domain/SiigoInvoice.cs`, `SiigoInvoiceBatch.cs`, `SiigoInvoiceBatchItemStatus.cs`,
  `SiigoBatchItemState.cs`, `SiigoInvoiceKind.cs`, `SiigoInvoiceStatus.cs`, `SiigoIdempotencyKey.cs`, `SiigoResolveTooEarlyException.cs`:
  se mueven a Invoicing (`git mv`); no quedan en Siigo.
- `src/Modules/Siigo/Modules.Siigo.Domain/SiigoErrorCodes.cs` (cambia): se quedan todos los códigos (son los de las rutas viejas).
- `src/Modules/Siigo/Modules.Siigo.Application/SiigoPorts.cs` (cambia): `ISiigoInvoicing`; sale `ISiigoInvoiceRepository`; `ISiigoOrderSource`
  queda con `GetAsync`.
- `src/Modules/Siigo/Modules.Siigo.Application/ISiigoUnitOfWork.cs` (cambia): sale `LockOrderAsync`.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingOperations.cs` (nuevo): preparar, enviar, sellar, consultar y PDF
  contra `ISiigoApi`.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingTimings.cs` (nuevo): 24 h, 8 min, 10 min.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/IssueSiigoInvoice.cs`: se borra (no tiene ruta; la emisión es de Invoicing);
  `SiigoPaymentChoice` y `SiigoPaymentChoiceRules` pasan a `SiigoInvoiceBatches.cs`.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/StampSiigoInvoice.cs`, `ResolveSiigoInvoice.cs`, `ConfirmSiigoAnnulment.cs`,
  `GetSiigoInvoicePdf.cs`, `SendSiigoInvoiceWhatsApp.cs`, `GetSiigoInvoices.cs`, `SiigoInvoiceBatches.cs` (cambian): fachadas
  (autorización, validador, `ISiigoInvoicing`); los DTO se quedan sin sus fábricas.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceDto.cs` (cambia): sin `From(SiigoInvoice…)`.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceAvailability.cs` (cambia): la cola por `ISiigoInvoicing.IsOrderQueuedAsync`.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceSupport.cs` (cambia): queda lo de Siigo (credenciales, clasificación,
  detalle); sale lo de las filas.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoOrderMark.cs`, `SiigoSavedInvoice.cs`: se mueven a Invoicing.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingFacts.cs` (cambia): sale `ListOpenInvoicesAsync`.
- `src/Modules/Siigo/Modules.Siigo.Application/SiigoAuditActions.cs` (cambia): salen las acciones de factura y tanda (ya no las escribe Siigo).
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoDbContext.cs` (cambia): sin facturas ni tandas.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoInvoiceRepository.cs`, `SiigoInvoiceBatchRepository.cs`,
  `Batches/SiigoInvoiceBatchWorker.cs`, `Batches/SiigoInvoiceBatchOptions.cs`: se borran (sus reemplazos están arriba).
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoUnitOfWork.cs` (cambia): sin candado ni traducción de facturas/tandas.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoTenantDataPurger.cs` (cambia): sin las tres tablas ni el conteo.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/Migrations/<ts>_HandInvoicesToInvoicing.cs` (+ Designer y snapshot): sólo
  snapshot.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/SiigoInfrastructureExtensions.cs` (cambia): sin repositorios de facturas ni worker.

Producción, Bootstrapper, BuildingBlocks y Api:

- `src/Bootstrapper/SiigoInvoicingProvider.cs` (cambia): lo nuevo del puerto, sobre `SiigoInvoicingOperations`.
- `src/Bootstrapper/SiigoInvoicingGateway.cs` (nuevo): `ISiigoInvoicing` sobre los casos de uso de Invoicing, mapeo de DTO y `Translate`.
- `src/Bootstrapper/SiigoLegacyCodes.cs` (nuevo): la tabla `invoicing.* → siigo.*`.
- `src/Bootstrapper/InvoicingOrders.cs` (nuevo): `IInvoicingOrders` sobre `IExternalOrderInvoicing`.
- `src/Bootstrapper/InvoicingInvoiceWhatsApp.cs` (nuevo; reemplaza `SiigoInvoiceWhatsApp.cs`, que se borra).
- `src/Bootstrapper/InvoicingBatchItemInvoker.cs` (nuevo; reemplaza `SiigoBatchItemInvoker.cs`, que se borra).
- `src/Bootstrapper/InvoicingOpenInvoiceCheck.cs` (nuevo; reemplaza `SiigoOpenInvoiceCheck.cs`, que se borra).
- `src/Bootstrapper/SiigoOrderSource.cs` (cambia): sólo `GetAsync`.
- `src/Bootstrapper/Registration/InvoicingRegistration.cs` (cambia): casos de uso, validadores, alias, adaptadores nuevos.
- `src/Bootstrapper/Registration/SiigoRegistration.cs` (cambia): sin los handlers movidos; `ISiigoInvoicing`, `SiigoInvoicingOperations`.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs` (cambia): `IExternalInvoiceStatus` → `InvoicingOpenInvoiceCheck` (comentario de la
  línea 178).
- `src/BuildingBlocks/BuildingBlocks.Application/AdvisoryLockNamespaces.cs` (cambia): `OrderInvoice` (mismo valor).
- `src/BuildingBlocks/BuildingBlocks.Application/QueueDoorbell.cs` (cambia): `DoorbellQueues.Invoicing`.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/QueueDoorbellInterceptor.cs` (cambia): la tabla nueva.
- `src/Modules/Quotations/Modules.Quotations.Application/IExternalInvoiceStatus.cs` (cambia): comentario con la tabla nueva.

Documentación y reglas:

- `.claude/rules/invoicing.md` (nuevo): reglas de facturas y tandas en neutro; `paths` `src/Modules/Invoicing/**`,
  `tests/Modules/Invoicing/**` y los adaptadores `src/Bootstrapper/Invoicing*.cs`.
- `.claude/rules/siigo.md` (cambia): quedan las de Siigo; las movidas dejan una línea que apunta a `invoicing.md`; `paths` sin
  `SiigoOpenInvoiceCheck.cs` ni `SiigoInvoiceWhatsApp.cs`.
- `.claude/rules/sql-entre-modulos.md` (cambia): las dos entradas del §4.
- `CLAUDE.md` (cambia): fila de `invoicing` en la tabla de reglas por módulo.
- `README.md` (cambia): sección de Facturación electrónica (tablas, worker, timbre, `Invoicing:Batches`, migración con corte) y la de Siigo.
- `docs/glosario.md` (cambia): **Tanda de facturación**.

Pruebas:

- `tests/ArchitectureTests/ArchitectureTests/InvoicingLayerTests.cs` (cambia): `InvoicingSourceNeverNamesSiigo`.
- `tests/ArchitectureTests/ArchitectureTests/SiigoLayerTests.cs` (cambia): `SiigoNoLongerOwnsInvoices`.
- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` (cambia): `OnlyTheCopilotExecutorAndTheInvoicingBatchInvokerCreateADelegatedContext`
  (renombre de la de hoy), `TheBatchLeaseOutlastsEveryProviderSendLease`, `EveryDbContextThatMapsADoorbellTableHasTheInterceptor` con
  `InvoicingDbContext`.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` (cambia): la entrada del worker pasa a `InvoiceBatchWorker`
  (corrige además «lease_until de 5 min»: es 12).
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (cambia, si `ValidationErrorKeyTests` lo pide): claves de los
  validadores de Invoicing.
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/`: `InvoiceTests.cs`, `InvoiceAwaitingConfirmationTests.cs`,
  `InvoiceBatchItemEffectiveStateTests.cs`, `InvoiceBatchTests.cs`, `InvoiceBatchReadTests.cs`, `InvoiceIdempotencyKeyTests.cs`,
  `InvoiceLockTests.cs`, `InvoicePendingReasonTests.cs`, `InvoiceBatchRecoveryTests.cs`, `InvoiceSavedQueueReadTests.cs`,
  `IssueInvoiceHandlerTests.cs`, `StampInvoiceHandlerTests.cs`, `SendInvoiceWhatsAppHandlerTests.cs`, `InvoiceTestData.cs` (se mueven desde
  `Modules.Siigo.UnitTests` con `git mv`), `InvoiceTimingsTests.cs`, `InvoicingErrorCodesTests.cs`, `InvoicingUnitOfWorkTranslationTests.cs`,
  `InvoicingAccessTests.cs`, `InvoicingTestDoubles.cs` (cambia: doble del proveedor).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingDbContextMappingTests.cs` (o en UnitTests, como Siigo): el modelo sin
  cambios pendientes.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoiceMoveMigrationTests.cs`: CA-3 y las guardas.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/FakeInvoicingProvider.cs` y `SecondProviderInvoicingTests.cs`: CA-2.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoiceProviderPinningTests.cs`: CA-4.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingTenantDataPurgerTests.cs` (cambia): facturas, tandas e ítems.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingOpenInvoicesApiTests.cs` (cambia): siembra en `invoicing.invoices`.
- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoInvoicingOperationsTests.cs` (nuevo): preparar, enviar, sellar, consultar y PDF.
- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoTimeoutBudgetTests.cs` (cambia): contra `SiigoInvoicingTimings.Value.SendLease` y
  `InvoiceBatchWorker.Lease`.
- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoInvoicingFactsTests.cs`, `SiigoUnitOfWorkTranslationTests.cs`,
  `SiigoDbContextMappingTests.cs` (cambian): sin lo movido.
- `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoLegacyCodesTests.cs` y `SiigoInvoicingGatewayTranslationTests.cs` (nuevos).
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoicingHarness.cs`, `SiigoApiHarness.cs`, `InvoiceWhatsAppHarness.cs` (cambian):
  siembran y leen por `InvoicingDbContext`/`invoicing.*`.
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoiceApiTests.cs`, `SiigoInvoiceBatchApiTests.cs`,
  `SiigoInvoiceAnnulmentApiTests.cs`, `SiigoInvoiceWhatsAppApiTests.cs`, `SiigoNoLeakTests.cs`, `SiigoForeignCityInvoiceTests.cs`,
  `SiigoInvoicingCompatibilityApiTests.cs`, `SiigoTenantDataPurgerTests.cs`: sólo cambian las líneas que siembran o leen la tabla (CA-1: sus
  aserciones no se tocan).
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoBackgroundInvoicingMigrationTests.cs`: sigue en verde (migra Siigo hasta un punto
  anterior; si migra también Invoicing, se fija la migración de Invoicing anterior a `MoveInvoicesFromSiigo`).
- `tests/Modules/Tenancy/.../TenantDeletionCoverageTests` (sin cambios esperados; tiene que seguir en verde).

## 6. Pasos

Tres bloques, un implementador cada uno, en orden; cada tarea es un commit. RED de compilación con la salida del build, sin contenedores;
integración filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, `-e DOCKER_HOST=npipe://./pipe/kiri`); la clase completa una vez
al final del bloque. Datos de prueba sólo del seed y del harness (nombres inventados, NIT 900123456), nunca datos reales. `send_to_dian`
nunca se prende en una prueba.

### Bloque 1: dominio en Invoicing, puerto y Siigo como proveedor (sin base)

**Tarea 1.1: Invoicing no nombra a Siigo (CA-5).** Primero `InvoicingLayerTests.InvoicingSourceNeverNamesSiigo` (afirma que ningún `.cs` ni
`.csproj` de `src/Modules/Invoicing`, fuera de `Persistence/Migrations/`, contiene «siigo» sin distinguir mayúsculas, y lista archivo:línea).
RED: falla con las nueve líneas de comentarios de la rebanada 1 (§2, «Prueba de arquitectura»). Cambio: reescribir esos comentarios en
neutro; renombrar `AdvisoryLockNamespaces.SiigoInvoice → OrderInvoice` (mismo valor; `AdvisoryLockNamespaceTests` en verde) y sumar
`DoorbellQueues.Invoicing = "invoicing"` (sin quitar todavía `SiigoInvoice`, que el worker viejo usa hasta el bloque 2).

**Tarea 1.2: la factura y la tanda viven en Invoicing (CA-1 dominio).** Primero se mueven con `git mv` a `Modules.Invoicing.UnitTests` las
pruebas de dominio de hoy (`SiigoInvoiceTests`, `SiigoInvoiceAwaitingConfirmationTests`, `SiigoBatchItemEffectiveStateTests`,
`SiigoInvoiceBatchTests`, `SiigoInvoiceBatchReadTests`, `SiigoIdempotencyKeyTests`, `SiigoInvoiceLockTests`, `SiigoPendingReasonTests`,
`InvoiceTestData`) renombrando tipos y códigos (`siigo.invoice.X → invoicing.invoice.X`, con los tres renombres del §2) **sin cambiar ningún
otro valor esperado**; y se escriben:

- `InvoiceTimingsTests.TheResendWindowIsTheOneTheRowWasBornWith`: una fila nacida con `InvoiceTimings(1 h, 8 min, 10 min)` no se reenvía
  (`CanResend` falso) y se ofrece resolver a la hora y un minuto; otra con 24 h sí se reenvía a esa misma hora.
- `InvoiceTimingsTests.TheSendLeaseAndTheMissingDelayAreTheRows`: `IsBeingSent` y `MissingAvailableAt` siguen los plazos de la fila
  (valores elegidos a mano: lease 2 min, espera 3 min).
- `InvoicingErrorCodesTests.SameReasonMatchesAStoredCodeOfAnyPrefix`: `SameReason("siigo.invoice.freight_pending",
  InvoicingErrorCodes.InvoiceFreightPending)` es verdadero; con `freight_not_created` es falso; con `null`, falso.
- `InvoiceBatchItemEffectiveStateTests.AnItemStoredWithAnOldFreightCodeReadsLikeANewOne`: un ítem `Failed` guardado con
  `siigo.invoice.freight_pending` y su fila con `error_detail` da `ProviderErrors` vacío, igual que uno con el código nuevo.

RED: no compila (no existen `Invoice`, `InvoiceTimings`…). Cambio: `Invoice`, `InvoiceKind`, `InvoiceStatus`, `InvoiceIdempotencyKey`,
`InvoiceTimings`, `InvoiceResolveTooEarlyException`, `InvoiceBatch`, `InvoiceBatchItem`, `InvoiceBatchItemStatus`,
`InvoiceBatchItemState`, códigos y `SameReason`. En esta tarea Siigo todavía tiene sus copias (el bloque 2 las borra y
`SiigoNoLongerOwnsInvoices` lo amarra): las pruebas movidas apuntan sólo a las de Invoicing.

**Tarea 1.3: el puerto y Siigo como proveedor (CA-1 proveedor, CA-2 contrato).** Primero, en `Modules.Siigo.UnitTests`,
`SiigoInvoicingOperationsTests` (doble de `ISiigoApi`, el borde; la configuración y el pedido con `InvoiceTestData`):

- `PrepareIssueBuildsThePayloadAndCreatesTheCustomerOnce`: cliente inexistente → `CreateCustomerAsync` una vez y `Ready` con el JSON de
  hoy (mismo que fija `SiigoInvoiceBuilderTests`); cliente existente → ninguna creación.
- `PrepareCheckNeverWritesInSiigo`: con `Check`, ni `CreateCustomerAsync` ni la bandeja de ciudades.
- `PrepareReportsNotReadyTotalsMismatchCurrencyAndNotConfigured`: los cuatro resultados con los faltantes de hoy.
- `SendMapsCreatedRejectedAndNoAnswer` (`[Theory]`): `Created` con CUFE → `Created` con `TaxAuthorityId`; rechazo de datos → `Rejected(Data)`
  con sólo códigos en el detalle; `documents_service` → `Rejected(ProviderOutage)`; credenciales rechazadas → `Rejected(CredentialsRejected)`;
  `invalid_total_payments` de 0,40 → `Rejected(PaymentsTotal)` con `AdjustedPayload` no nulo y el total esperado; de 3 pesos → sin
  `AdjustedPayload`; `timeout`/`network`/`http_429`/otro → `NoAnswer` con su razón y `MayHaveLeft` verdadero; `partner_id_missing` y
  `auth_without_token` → `MayHaveLeft` falso.
- `StampLookupAndPdfMapTheSiigoAnswers`: sellado aceptado, rechazado (con los códigos de `GetStampErrorsAsync`) y transitorio; consulta
  anulada, anulada pero aceptada por la DIAN, ilegible; el PDF devuelve los bytes del doble.
- `SiigoTimeoutBudgetTests` (cambia): mide contra `SiigoInvoicingTimings.Value.SendLease`.

RED: no compila. Cambio: records del puerto (`InvoicingProviderContracts.cs`), `IInvoicingProvider` ampliado (todavía con
`ListOpenInvoicesAsync`, que sale en 2.1), `SiigoInvoicingOperations`, `SiigoInvoicingTimings`, y en `SiigoInvoicingProvider` lo nuevo
delegando en las operaciones (la traducción de records se prueba en el bloque 2 por la integración de CA-1). Las pruebas de integración de
Invoicing de la rebanada 1 siguen en verde al cerrar el bloque.

### Bloque 2: Invoicing es dueño (tablas, casos de uso, worker y rutas viejas sobre el módulo común)

**Tarea 2.1: las tablas se mueven sin perder filas (CA-3, CA-4 guardado).** Primero, en `Modules.Invoicing.IntegrationTests`
(`IMigrator` de `InvoicingDbContext` hasta `InitialInvoicing`, con Siigo e Integrations ya migrados; filas sembradas por SQL en
`siigo.*`):

- `InvoiceMoveMigrationTests.EveryInvoiceBatchAndItemKeepsItsIdStatusAndKey` (**CA-3**): seis facturas, una por estado (`Pending` por
  confirmar, `Unknown`, `Created` sin id, `Stamped` con CUFE, `Rejected`, `Annulled`), de pedido y de flete; dos tandas con cuatro ítems
  cerrados. Tras `MoveInvoicesFromSiigo`: mismos conteos por estado y tipo que antes (la consulta de la ventana), y por cada fila los mismos
  `id`, `status`, `idempotency_key`, `request_json`, `connection_id`, `number`, `cufe`, `error_code`, `error_detail`, `provider_invoice_id`
  (= el `siigo_invoice_id` sembrado) y `provider_total`; `provider_key = 'siigo'`; plazos 24 h / 8 min / 10 min; los ítems siguen colgando
  de su tanda con su `invoice_id`; `siigo.invoices` ya no existe.
- `InvoiceMoveMigrationTests.TheCurrentInvoiceIndexStillRefusesASecondLiveInvoice`: insertar por SQL otra `Pending` del mismo pedido y tipo
  en `invoicing.invoices` choca con `IX_invoices_tenant_order_kind`.
- `InvoiceMoveMigrationTests.AnOpenBatchItemAbortsTheMoveAndChangesNothing`: con un ítem `Sending` la migración lanza y `siigo.invoices`
  sigue con sus filas.
- `InvoiceMoveMigrationTests.AnUnrecordedSendOfTheOldRolloutAbortsTheMove`: una `Pending` con `siigo.invoice.timeout` y `unanswered_at`
  nulo hace lanzar; con el `BackfillSql` de `AddSiigoBackgroundInvoicing` corrido antes, la migración pasa.
- `InvoiceMoveMigrationTests.RevertingReturnsEveryRowToSiigo`: el `Down` deja las tres tablas en `siigo` con `siigo_invoice_id` y
  `siigo_total`, los mismos conteos y una fila emitida después del `Up` incluida.
- `InvoicingDbContextMappingTests.TheModelHasNoPendingChanges` y `SiigoDbContextMappingTests` (cambia) sin cambios pendientes.
- `InvoicingUnitOfWorkTranslationTests` (sin base): `IX_invoices_tenant_order_kind` → 409 `invoicing.invoice.already_exists`;
  `IX_invoice_batch_items_tenant_order_open` → 409 `invoicing.invoice_batch.order_in_progress`; otro índice no se traduce.

RED: no compila (`InvoicingDbContext` no mapea facturas). Cambio: mapeo, repositorios, `InvoicingUnitOfWork` (candado y traducción),
`InvoiceLock`, migración `MoveInvoicesFromSiigo` y `HandInvoicesToInvoicing` de Siigo (sólo snapshot), `SiigoDbContext` sin las entidades.
`ListOpenInvoicesAsync` sale del puerto: `AssignmentWriter` lee las abiertas de `IInvoiceRepository.ListOpenByConnectionAsync`, y
`AssignInvoicingProviderHandlerTests` e `InvoicingAssignmentsTests` cambian su doble al repositorio y siguen afirmando lo mismo.
A partir de aquí Siigo deja de compilar contra sus tablas: la tarea 2.2 y la 2.3 van en el mismo bloque y la integración de CA-1 corre al
final del bloque.

**Tarea 2.2: los casos de uso y el worker en Invoicing (CA-1, CA-4).** Primero, movidas con `git mv` a `Modules.Invoicing.UnitTests` y
reescritas contra un doble de `IInvoicingProvider` (el borde) y del repositorio en memoria como hoy:

- `IssueInvoiceHandlerTests` (de `IssueSiigoInvoiceHandlerTests`): los casos de hoy (retoma la `Pending` con los mismos bytes y clave, una
  en envío no se vuelve a mandar, por confirmar en timeout, rechazo de datos en primer intento → `Rejected` y la de flete `Failed`, la de
  flete sólo después de la del pedido, ajuste por redondeo una vez y con otra clave, nunca con un envío sin respuesta, `CancellationToken.None`
  al registrar, marca del pedido y `orderMarkFailed`), más:
  - `ANewInvoiceTakesTheProviderAndConnectionOfTheAssignmentAndItsTimings` (**CA-4**): la fila nace con `ProviderKey`, `ConnectionId` y los
    `Timings` del doble.
  - `ResumingSendsThroughTheRowsProviderEvenIfTheCompanyMoved` (**CA-4**): la asignación vigente apunta a otro proveedor; el reenvío llama al
    de la fila con su conexión y no al vigente.
  - `AnUnknownProviderKeyIsConnectionUnavailable`: 409 `invoicing.connection_unavailable`, ninguna llamada.
- `StampInvoiceHandlerTests`, `SendInvoiceWhatsAppHandlerTests`, `InvoiceSavedQueueReadTests`, `InvoiceBatchRecoveryTests` (de las de
  Siigo): los mismos casos, con el proveedor de la fila.
- `InvoicingAccessTests.AnAliasPermissionAndAnAliasModuleAreEnough`: un usuario con sólo el permiso alias y un tenant con sólo el módulo
  alias pasan; sin ninguno, 403 `authorization.denied` / `tenancy.module_not_enabled`.
- `CompositionRootTests.TheBatchLeaseOutlastsEveryProviderSendLease` y
  `OnlyTheCopilotExecutorAndTheInvoicingBatchInvokerCreateADelegatedContext`.

RED: no compila. Cambio: casos de uso de `Invoices/` y `Batches/`, `InvoiceBatchWorker` con su reclamo sobre `invoicing.invoice_batch_items`
y `DoorbellQueues.Invoicing`, `InvoicingAccess` y alias en `InvoicingRegistration`, puertos y adaptadores `InvoicingOrders`,
`InvoicingInvoiceWhatsApp`, `InvoicingBatchItemInvoker`; `MultiReplicaInventory`; `QueueDoorbellInterceptor`; se borran
`DoorbellQueues.SiigoInvoice` y `SiigoBatchItemInvoker`.

**Tarea 2.3: las rutas viejas leen del módulo común (CA-1, CA-5).** Primero:

- `SiigoLegacyCodesTests.EveryInvoicingCodeHasItsSiigoTwin` y `TheTwinsAreTheCodesOfToday` (Bootstrapper.UnitTests, §2 «Códigos»).
- `SiigoInvoicingGatewayTranslationTests` (sin base): cada excepción de Invoicing de la lista del §2 sale como su gemela de Siigo con el
  código de hoy y las mismas extensiones (`details.missing`, `details.availableAt`, `details = { kind, number }`, `details.orderIds`); una que
  no reconoce sube igual; un código ya `siigo.*` no se toca.
- `SiigoLayerTests.SiigoNoLongerOwnsInvoices`.
- `InvoicingTenantDataPurgerTests.ThePurgeTakesInvoicesBatchesAndItemsAndCountsInvoices` (cambia) y `SiigoTenantDataPurgerTests` (cambia: ya
  no cuenta facturas).

RED: no compila (no existen `SiigoLegacyCodes` ni `ISiigoInvoicing`). Cambio: `ISiigoInvoicing`, `SiigoInvoicingGateway`, `SiigoLegacyCodes`,
fachadas de Siigo, `InvoicingOpenInvoiceCheck` (y su registro en Quotations), purgadores, borrado de los tipos y archivos movidos, harness de
las pruebas de integración de Siigo (sólo siembra y lectura).

**Tarea 2.4: cierre del bloque, CA-1 por HTTP.** Sin pruebas nuevas: corren una vez, completas, `SiigoInvoiceApiTests`,
`SiigoInvoiceBatchApiTests`, `SiigoInvoiceAnnulmentApiTests`, `SiigoInvoiceWhatsAppApiTests`, `SiigoNoLeakTests`,
`SiigoForeignCityInvoiceTests`, `SiigoInvoicingCompatibilityApiTests` (incluye `TheRealStatusAdapterSeesOpenInvoices`,
`TwoConcurrentStampsSendToTheDianOnce`, `TwoConcurrentIssuesCreateTheCustomerOnce`) y las clases de Invoicing. **CA-1 se da por cumplido sólo
si `git diff develop -- tests/Modules/Siigo/Modules.Siigo.IntegrationTests` no cambia ninguna aserción** (sólo harness, siembra y lectura de la
tabla); si una aserción tiene que cambiar, es una desviación que se nombra con su motivo en el cierre. También en verde
`TenantDeletionCoverageTests`, `MultiReplicaInventoryTests`, `CompositionRootTests` y `InvoicingLayerTests` (CA-5 ya con todo el código
movido).

### Bloque 3: segundo proveedor, fijación de la conexión y documentación

**Tarea 3.1: un proveedor ficticio recorre lo mismo (CA-2).** Primero `FakeInvoicingProvider` (sólo en
`Modules.Invoicing.IntegrationTests`, clave `fake`, `Timings` de 1 h / 2 min / 3 min, conexiones propias, respuestas programables por
prueba, PDF de bytes fijos) registrado en el host de prueba junto al de Siigo, y `SecondProviderInvoicingTests` contra la base real, por
`IRequestDispatcher` (no hay rutas nuevas en esta rebanada), con una empresa asignada a la conexión ficticia:

- `IssuingThroughABatchCreatesTheInvoiceAndMarksTheOrder` (éxito): tanda de un pedido + `DrainAsync` → ítem `Invoiced` con el número del
  doble, fila `Created` con `provider_key = 'fake'` y su conexión, pedido marcado con `provider = 'fake'`.
- `ARejectionLeavesTheInvoiceRejectedAndTheOrderFree` (rechazo de datos en primer intento): fila `Rejected` con `invoicing.invoice.rejected`,
  ítem `Failed`, pedido sin marca.
- `NoAnswerLeavesItToConfirmWithTheSameKey` (sin respuesta): `NoAnswer(Timeout)` → fila `Pending` por confirmar, ítem `ToConfirm`.
- `ResendingSendsTheSameBytesWithTheSameKey` (reenvío): una segunda tanda del pedido manda al doble exactamente el mismo `Payload` e
  `IdempotencyKey` y la fila queda `Created`.
- `PastTheProvidersWindowItIsNotResentAndAPersonResolves` (plazo vencido): con el reloj de prueba 1 h + 1 min después, la fila pasa a
  `Unknown`, `CanResend` falso, el doble no recibe otro envío, y «existe» con número la deja `Created`.
- `ThePdfComesFromTheFakeProvider` (PDF): `GetInvoicePdfQuery` devuelve los bytes del doble; con un `InProgress` del doble, el envío queda
  por confirmar (cubre la respuesta 409 de Alegra).

RED: no compila (no existe el doble). Cambio: sólo el doble y su registro de prueba; si alguna falla por algo que asuma Siigo dentro de
Invoicing, se corrige en Invoicing (nunca con un caso especial para el doble).

**Tarea 3.2: la factura se consulta con su proveedor aunque la empresa cambie (CA-4).** Primero `InvoiceProviderPinningTests` (base real,
dos proveedores registrados):

- `StampPdfAndAnnulmentUseTheRowsProviderAfterTheCompanyMoves`: factura `Created` con Siigo (conexión A, `FakeSiigoApi`); la empresa pasa a
  la conexión ficticia por `PUT /invoicing/companies/{id}/provider`; sellar, el PDF y la anulación llaman a `FakeSiigoApi` con la conexión A
  (lo ve el doble) y no al ficticio.
- `ANewInvoiceAfterTheMoveGoesToTheNewProvider`: tras la anulación, la siguiente tanda del pedido crea la fila con `provider_key = 'fake'`.

RED: falla si algún caso de uso resuelve el proveedor por la asignación vigente (o no compila si falta el método de prueba del harness).
Cambio: lo que haga falta en `InvoiceSupport` para que todo lo que no es «armar una nueva» lea la fila.

**Tarea 3.3: reglas y documentación.** Sin prueba nueva (no hay código de producción). `.claude/rules/invoicing.md` con las reglas movidas,
`siigo.md` podada y con su puntero, `sql-entre-modulos.md`, la fila en `CLAUDE.md`, `README.md` y **Tanda de facturación** en
`docs/glosario.md`. Al final del bloque, la clase completa de `Modules.Invoicing.IntegrationTests` una vez.

**Cobertura:** CA-1 → 1.2, 1.3, 2.2, 2.4; CA-2 → 1.3 (contrato del puerto), 3.1; CA-3 → 2.1; CA-4 → 2.1, 2.2, 3.2; CA-5 → 1.1, 2.3 (y
`InvoicingSourceNeverNamesSiigo` en verde en 2.4).

### Pasos de la ventana (van al comentario de cierre)

1. Antes: confirmar que no hay tandas abiertas ni envíos en curso: `SELECT status, count(*) FROM siigo.invoice_batch_items WHERE status IN
   ('Pending','Sending') GROUP BY status` (tiene que dar vacío) y contar las filas que frenaría la segunda guarda; si hay, correr el
   `BackfillSql` de `AddSiigoBackgroundInvoicing`.
2. Guardar los conteos: `SELECT status, kind, count(*) FROM siigo.invoices GROUP BY 1,2`, `SELECT count(*) FROM siigo.invoice_batches`,
   `SELECT status, count(*) FROM siigo.invoice_batch_items GROUP BY 1`.
3. Backend a cero réplicas (corte), desplegar la imagen nueva: Siigo migra (`HandInvoicesToInvoicing`, sin operaciones) y después Invoicing
   (`MoveInvoicesFromSiigo`) dentro del candado de arranque.
4. Repetir los conteos sobre `invoicing.*`: tienen que ser iguales.
5. Prueba de humo: `GET …/orders/{id}/siigo-invoice` de un pedido facturado y `GET …/siigo/invoice-batches`.
6. Rollback (sólo si falla): imagen anterior con el backend a cero y `dotnet ef database update <InitialInvoicing>` del `InvoicingDbContext`
   (el `Down` devuelve las tablas a `siigo` con todas sus filas); la migración vacía de Siigo no necesita revertirse.

## 7. Atajos prohibidos

- Dejar el texto «siigo» en cualquier archivo de `src/Modules/Invoicing` fuera de `Persistence/Migrations/` (código, cadena o comentario),
  o comparar `ProviderKey == "siigo"` en Invoicing: todo pasa por `IInvoicingProvider` y los alias viven en Bootstrapper.
- Copiar en vez de mover: dejar `SiigoInvoice`, `SiigoInvoiceBatch`, sus repositorios o el worker vivos en Siigo junto a los de Invoicing al
  cerrar la rama, o duplicar las reglas de emisión en la fachada de Siigo.
- Borrar y recrear filas en el `Up` (`INSERT … SELECT` + `DROP`/`DELETE`), un `UPDATE` que reescriba `error_code` u otro valor guardado, o un
  `DROP` de las tablas viejas: se mueven con `SET SCHEMA` y el borrado va sólo en `Down`.
- Dejar SQL crudo apuntando a las tablas movidas: `SiigoOpenInvoiceCheck`, `SiigoTenantDataPurger`, `QueueDoorbellInterceptor` o el reclamo
  del worker con `siigo.invoice*`.
- Resolver el proveedor o la conexión de una factura existente por la asignación vigente de la empresa (rompe CA-4).
- Probar sólo con un doble que no recorra el puerto: CA-2 corre contra la base real, por el despachador, con el worker y el repositorio de
  verdad; el doble es sólo el proveedor.
- Un caso especial para el proveedor ficticio dentro de Invoicing.
- Cambiar una aserción de las pruebas de integración de Siigo para que pase (si cambia, es desviación con motivo).
- Traducir los códigos con un reemplazo de prefijo sin tabla (`Replace("invoicing.", "siigo.")`) o un `catch` que trague la excepción en el
  adaptador.
- Quitar el HTTP del candado del pedido o mandar la de flete antes que la del pedido al mover el código.
- Bajar el lease del worker o los plazos de Siigo para que una prueba pase.
- Saltarse el RED o escribir la prueba después del código; pruebas tautológicas (afirmar lo que el doble devuelve como si fuera el
  resultado) o acopladas a la implementación.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

Decisiones tomadas en este spec (no se reabren sin motivo escrito): mover con `SET SCHEMA`; plazos por fila; códigos neutros con traducción
en Bootstrapper; fachada de Siigo con `ISiigoInvoicing`; alias de acceso en Bootstrapper; `ListOpenInvoicesAsync` fuera del puerto; mismo
valor del candado; PDF en bytes.

Al criterio del implementador:

- El reparto exacto de clases y archivos dentro de `Invoices/` y `Batches/`, los nombres de los helpers privados y de los records internos
  de `SiigoInvoicingOperations`.
- Si `PreviewSiigoInvoiceHandler` usa `SiigoInvoicingOperations` en modo `Check` o sigue armando directo con `SiigoInvoiceBuilder` (mismo
  resultado; la prueba de la vista previa de hoy manda).
- Cómo se parte `IssueSiigoInvoiceHandlerTests` entre `IssueInvoiceHandlerTests` (Invoicing) y `SiigoInvoicingOperationsTests` (Siigo), mientras
  cada caso de hoy quede en uno de los dos.
- El nombre exacto de la migración vacía de Siigo y si la de Invoicing usa `migrationBuilder.Sql` con un solo bloque o varios.
- El texto de los mensajes de las excepciones nuevas, en inglés como los de hoy (los códigos no cambian).
- Si `ValidationErrorKeys.snapshot.txt` necesita las claves de los validadores de Invoicing (lo dice `ValidationErrorKeyTests`).
- Si `InvoicingDbContextMappingTests` va en `UnitTests` (como Siigo) o en `IntegrationTests`.

**Requiere autorización del owner** (se registra en el cierre, no bloquea, decisión del 2026-12-06): pruebas de `tests/ArchitectureTests/`
modificadas o nuevas: `InvoicingLayerTests.cs` (`InvoicingSourceNeverNamesSiigo`), `SiigoLayerTests.cs` (`SiigoNoLongerOwnsInvoices`),
`CompositionRootTests.cs` (renombre del de contexto delegado, `TheBatchLeaseOutlastsEveryProviderSendLease`, interceptor de timbre),
`MultiReplicaInventory.cs` (el worker cambia de módulo), `AdvisoryLockNamespaceTests` si cambia por el renombre, y
`ValidationErrorKeys.snapshot.txt` si cambia. Referencias nuevas entre módulos: ninguna de módulo a módulo (Invoicing y Siigo siguen sin
verse; `Bootstrapper` y `Api` ya referencian los dos). La migración con corte que mueve las tablas de un documento legal (sin borrar filas)
y la renombrada de dos columnas.

Riesgo: alto (mueve el registro de documentos legales entre esquemas con corte; mitigado con `SET SCHEMA` sin copia, guardas que abortan
sin cambiar nada, conteos antes y después y un `Down` que devuelve todo).
