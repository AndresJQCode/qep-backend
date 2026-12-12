# Efectos externos antes o fuera del commit — diseño

Rama: `fix/external-effects-after-commit`. Tarjeta `[backend]` del tablero Lulo CRM. Spec de una tarjeta de revisión: plan
cerrado, sin código de producción.

**Pedido literal (texto de la tarjeta):**

> [backend] Efectos externos antes o fuera del commit: WhatsApp de cotización, Siigo, pedido mayorista y HTTP dentro de transacción
> Origen: revisiones de Quotations, Siigo/Shopify y Purchases, 2026-12-11. Severidad media. Reportado por los revisores; VERIFICAR CADA CASO en el código.
> Casos:
> 1. SendQuotation / SendOrder (Quotations): mandan el WhatsApp antes de guardar. Con un doble clic llegan dos mensajes y el segundo falla. Un error de persistencia se reporta como «no se pudo enviar» aunque el mensaje ya llegó, y el 412 de concurrencia queda envuelto en quotation.send.failed.
> 2. IssueSiigoInvoice: pasa el CancellationToken del request al guardado que sigue al 2xx de Siigo. Si el request se cancela, la factura queda creada en Siigo y la fila en Pending, y hay que resolverla a mano.
> 3. TransitionPurchaseOrder (Purchases): crea o cancela el pedido en el mayorista antes del commit local.
> 4. HTTP con transacción y advisory lock abiertos: EnsureCustomerAsync de Siigo y LinkShopifyStore.
> Arreglo propuesto: un mismo criterio para todos: persistir la intención primero y hacer el efecto externo por outbox, o después del commit con idempotencia. Usar CancellationToken.None para el guardado que sigue a un efecto externo exitoso. Sacar el HTTP de la transacción. Se puede partir en una tarjeta por módulo al tomarla.

## Verificación de cada caso en el código

| Caso | ¿Real? | Evidencia |
| --- | --- | --- |
| 1a. `SendQuotationHandler` manda antes de guardar | **Sí** | `SendQuotation.cs`: `whatsAppSender.SendQuotationAsync` (l. 166) va antes de `quotation.Send` y `SaveChangesAsync` (l. 186-232), los dos con el token del request. `Quotation` tiene token de concurrencia, así que el segundo clic choca al guardar: `QuotationsUnitOfWork` traduce `DbUpdateConcurrencyException` a `RequestConcurrencyException` (l. 118-122). El `catch` de la l. 236 sólo deja pasar `QuotationsDomainException`, así que el 412 sale como 422 `quotation.send.failed` («(Persistence)»). Con el mismo `catch`, un fallo de base posterior al envío también sale como `quotation.send.failed`, aunque la línea de tiempo diga «el mensaje salió pero no pudimos registrar el envío» (`QuotationChangeSummary`, l. 91-92). |
| 1b. `SendOrderHandler` manda antes de guardar | **Sí, con matiz** | `SendOrder.cs`: `SendOrderAsync` (l. 144) va antes del historial y de `SaveChangesAsync` (l. 160-201). El pedido se lee sin rastreo y enviar no sube `Order.Version` (doc de la clase, l. 28-29), así que el segundo clic **no** falla: llegan dos mensajes y quedan dos entradas `Sent`. El `catch` de la l. 203 envuelve igual cualquier fallo de base en `order.send.failed`. |
| 2. `IssueSiigoInvoiceHandler` guarda con el token del llamador después del 2xx | **Sí** | `IssueSiigoInvoice.cs`: `ApplyAsync` (l. 301-382) guarda la fila `Created`, `Rejected` o la `Transient` con `cancellationToken`. Ese token no es de un request HTTP sino del apagado del worker (`SiigoInvoiceBatchWorker`, l. 187-193), pero el efecto es el descrito: con la factura ya creada en Siigo, un apagado entre la respuesta y el guardado deja la fila `Pending` con su reclamo. Al vencer el reclamo, `RecoverInterruptedSend` la deja **por confirmar** y la resuelve una persona. El guardado de la petición ajustada por redondeo (l. 290) también registra una respuesta de Siigo con ese token. |
| 3. `TransitionPurchaseOrderHandler` crea o anula el pedido del mayorista antes del commit | **No, como defecto: es el diseño** | El efecto va primero a propósito y tiene sus dos defensas: `IWholesaleOrderIntake.SubmitAsync` es idempotente por la clave de la orden (D-8, `PurchasesWholesaleOrderIntake`, l. 17-19: un reintento adopta el pedido que ya existe), y anular o borrar un borrador vinculado anula el pedido que haya dejado un envío sin guardar (M1, `WholesalePorts.cs` l. 121-126, `DeletePurchaseOrder.cs` l. 35-40). Un evento de aprobación que llega con la orden en borrador vuelve más tarde (`RetryLater`, `mayorista-compras.md`). Además, la llamada no es HTTP: va al módulo Wholesale en otro scope del mismo proceso. Lo único que sí aplica del criterio es la ventana del token (ver Bloque 1, paso 1.3). |
| 4a. `EnsureCustomerAsync` de Siigo con transacción y advisory lock abiertos | **Sí, pero por diseño del módulo** | `PrepareAsync` (l. 116-143) abre la transacción, toma `LockOrderAsync` y llama a `FindCustomerAsync` y `CreateCustomerAsync` (l. 232-245) antes del commit. No es un descuido: el candado por pedido envuelve también el HTTP de `StampSiigoInvoiceHandler` (l. 47-87) y el de la anulación (`ConfirmSiigoAnnulment`, l. 72). Es lo que serializa las operaciones sobre un documento legal. **Queda para otra tarjeta** (ver «Fuera de esta rama»). |
| 4b. `LinkShopifyStore` con HTTP dentro del candado | **No: el diseño lo exige** | `.claude/rules/shopify.md` (l. 21-32, spec 2026-11-12 D3): el refresh token de Shopify **rota**, y el canje y el reenlace toman el candado `ShopifyTokenLock` «**antes** de llamar a Shopify o de cargar la conexión». Si el refresco (`EnsureFreshInstallTokenAsync`, l. 289-329) saliera del candado, dos enlaces gastarían el mismo refresh token. El perfil y los webhooks del reenlace (l. 133-139) van con el candado de la conexión, cuyo único competidor es `ShopifyTokenRefreshWorker`, que usa la variante que no espera y salta esa conexión. Una conexión nueva no abre transacción (`FindRelinkAsync`, l. 236-239). No se cambia. |

## 1. Qué y por qué

Un mensaje de WhatsApp que ya salió no se deshace. Una factura creada en Siigo tampoco. Hoy hay caminos que cumplen el efecto
externo y después pierden el registro local, o lo registran mal: dos mensajes por un doble clic, un «no se pudo enviar» cuando
sí se envió, una factura creada que queda por confirmar porque el worker se apagó en el peor momento. Esta rama aplica el
criterio de la tarjeta a los casos que resultaron reales: el efecto queda protegido por una intención guardada antes (un lease
del envío) y el guardado que registra un efecto ya cumplido no se cancela.

**Criterios de aceptación**

- **CA1.** Dos «Enviar» de la **misma cotización** a la vez mandan **un** mensaje. El que llega segundo, mientras el primero
  está en curso, responde 409 `quotation.send.in_progress`, no llama a `qcode-pdf` ni a WhatsApp y no anota falla en la línea de
  tiempo.
- **CA2.** Lo mismo con el **pedido**: un mensaje, y el segundo responde 409 `order.send.in_progress` sin agregar entrada al
  historial.
- **CA3.** Un envío que termina, salga bien o mal, **suelta** su lease: el siguiente «Enviar» del mismo documento sale sin
  esperar a que venza. Un proceso que muere a mitad de envío deja el lease, que vence solo.
- **CA4.** Si el mensaje ya salió y el guardado falla (base caída o 412 de concurrencia), la respuesta es 422
  `quotation.send.unrecorded` (u `order.send.unrecorded`), con la excepción original como `InnerException`. Nunca
  `quotation.send.failed` u `order.send.failed`. La cotización conserva la anotación `SendFailed(Persistence)`, que ya dice que
  el mensaje salió.
- **CA5.** Un fallo **antes** de que el mensaje salga (PDF, R2, destinatario, el proveedor de WhatsApp) sigue respondiendo como
  hoy: código de dominio tal cual, o `*.send.failed` con su paso.
- **CA6.** Una cancelación del request que llega **después** de que el proveedor aceptó el mensaje no impide guardar: la
  cotización queda `Sent` con su historial, su auditoría y su evento; el pedido queda con su entrada `Sent`.
- **CA7.** En la emisión de Siigo, una cancelación del llamador que llega después de que Siigo respondió no impide guardar esa
  respuesta. Con 2xx, la fila queda `Created` y el pedido se marca. Con rechazo o falla transitoria, la fila queda como el
  resultado lo diga. Pasa igual con la petición ajustada por redondeo, que se guarda antes de reenviarse.
- **CA8.** Si la cancelación llega entre la factura del pedido y la de flete, la de flete **no sale**, se suelta su reclamo sin
  quedar sin respuesta (`MarkTransient(null, …)`) y la cancelación se relanza.
- **CA9.** En Compras, el guardado que sigue a `SubmitAsync` o `CancelAsync` del mayorista, ya cumplidos, no se cancela con el
  token del request (`TransitionPurchaseOrder` y `DeletePurchaseOrder`).
- **CA10.** La migración nueva es aditiva: su `Up` sólo crea una tabla y no borra ni reescribe datos. La tabla nueva tiene
  `tenant_id` y entra en `QuotationsTenantDataPurger` (`TenantDeletionCoverageTests` en verde).

Prototipo: no aplica
Necesidad: no aplica (tarjeta de revisión)
Evidencia: ninguna — los criterios se cubren con pruebas unitarias y de integración. No hay pantalla nueva; los códigos
nuevos los dibuja el frontend en su tarjeta.

Risk: medio. Toca el envío de cotizaciones y pedidos, que se usa todo el día. Una falla del lease bloquearía «Enviar» hasta su
vencimiento. La parte de Siigo y Compras sólo cambia qué token se usa al guardar.

## 2. Diseño

### Bloque 1 — Siigo y Compras: el guardado que sigue a un efecto cumplido no se cancela

- **Capa:** Application de cada módulo. Sin migración y sin contrato nuevo.
- **Siigo (`IssueSiigoInvoiceHandler`).** Todo lo que registra una respuesta de Siigo corre con `CancellationToken.None`:
  `ApplyAsync` completo (la lectura de `GetVersionAsync`, `SaveChangesAsync` y `TryMarkAsync`) y el guardado de la petición
  ajustada en `CreateAsync`. Es la regla que el módulo ya usa en el corte por apagado («guarda ese resultado con
  `CancellationToken.None` y relanza la cancelación», `siigo.md`). En `SendAsync`, antes de mandar la siguiente fila, si el
  token ya está cancelado, se sueltan los reclamos de las filas que no salieron (`MarkTransient(null, now)`), se guarda con
  `None` y se relanza `OperationCanceledException`. La llamada a Siigo sigue con el token del llamador: si se corta en vuelo,
  aplica la regla vigente (envío sin respuesta, por confirmar).
- **Compras (`TransitionPurchaseOrderHandler`, `DeletePurchaseOrderHandler`).** Cuando el handler ya llamó a
  `IWholesaleOrderIntake.SubmitAsync` o `CancelAsync` con éxito, el `SaveChangesAsync` que sigue va con `CancellationToken.None`.
  Los caminos sin efecto en el mayorista (orden externa, recibir) no cambian. El correo posterior (`emailDelivery`) no cambia.

### Bloque 2 — Quotations: el lease del envío (infraestructura)

- **Patrón:** lease con token, el de `IShopifyReconcileLeases` (`TryAcquireAsync` con `UPDATE … RETURNING` y `ReleaseAsync` sólo
  si el lease sigue siendo el tomado). Lo que cambia es dónde vive: en una **tabla propia**, no en una columna del agregado.
- **Puerto (Application):** `IDocumentSendLeases`, en `Modules.Quotations.Application`.
  - `Task<DateTimeOffset?> TryAcquireAsync(Guid tenantId, SendLeaseDocument kind, Guid documentId, TimeSpan duration, CancellationToken)`:
    devuelve el vencimiento tomado, que hace de token, o `null` si otro envío tiene un lease vigente.
  - `Task ReleaseAsync(Guid tenantId, SendLeaseDocument kind, Guid documentId, DateTimeOffset leaseUntil, CancellationToken)`.
  - `SendLeaseDocument` es un enum `Quotation | Order` y se guarda por nombre, como todo enum del repo.
- **Adaptador (Infrastructure):** `DocumentSendLeases` sobre `QuotationsDbContext`, con SQL crudo y autocommit, fuera de la
  transacción del handler:
  `INSERT … ON CONFLICT (tenant_id, document_kind, document_id) DO UPDATE SET lease_until = … WHERE document_send_leases.lease_until IS NULL OR document_send_leases.lease_until < now() RETURNING lease_until`.
  La liberación deja `lease_until` en `NULL` o borra la fila, siempre con la condición `lease_until = {token}`.
- **Tabla:** `quotations.document_send_leases (tenant_id uuid, document_kind text, document_id uuid, lease_until timestamptz null)`,
  con PK `(tenant_id, document_kind, document_id)`. Migración `AddDocumentSendLeases`, generada con el factory de diseño. El
  `Up` crea la tabla y nada más; el `Down` la borra.
- **Purga:** `QuotationsTenantDataPurger` borra las filas del tenant.
- **Duración:** una constante del handler (`SendLeaseDuration`) mayor que el peor envío completo: `qcode-pdf` + R2 + Zenvia o
  Meta, con los plazos que hoy tengan configurados esos clientes. Su comentario dice de dónde sale el número.

### Bloque 3 — Quotations: los handlers de envío

Orden nuevo en `SendQuotationHandler` y `SendOrderHandler`:

1. Lo que hoy va **fuera** del `try` (autorización, `EnsureSendable`, persona de facturación, contacto, canal y, en el pedido,
   el asesor) sigue igual.
2. **Lease**, todavía fuera del `try`: si `TryAcquireAsync` devuelve `null`, `ResourceConflictException`
   (`quotation.send.in_progress` / `order.send.in_progress`), igual que `shopify.store.sync_in_progress` en `ReconcileStore`.
   No anota falla: es un envío que nunca empezó, como los demás que van fuera del `try`.
3. `try { … } finally { ReleaseAsync(…, CancellationToken.None) }`, como `ReconcileStore` (l. 165-169).
4. Dentro, todo igual hasta que el proveedor acepta el mensaje. Una variable `delivered` se pone en `true` justo después de
   `SendQuotationAsync` / `SendOrderAsync`.
5. **Después del envío:** `Send`, historial, auditoría, `PublishSent`, la elección de canal recordada y su transacción
   (`BeginTransactionAsync`, `RememberAsync`, `SaveChangesAsync`, `CommitAsync`) van todos con `CancellationToken.None`.
6. **Clasificación del error:** con `delivered`, cualquier excepción que no sea de dominio sale como
   `QuotationsDomainException("quotation.send.unrecorded" | "order.send.unrecorded", …, exception)`. Sin `delivered`, se mantiene
   lo de hoy (`*.send.failed` con su paso). En la cotización, `RecordFailureAsync` se sigue llamando en los dos casos: la
   anotación de `Persistence` ya dice que el mensaje salió.

El lease no toca el agregado: `Quotation.Version` y `Order.Version` no cambian por tomarlo. Así enviar un pedido sigue sin
mover su versión (H5), y la cotización no sube dos veces la suya.

### Alternativas descartadas

- **Outbox para el WhatsApp** (persistir `Sent` y que un procesador mande el mensaje): cambia el producto. Hoy «Enviar»
  significa que el mensaje llegó, y si el proveedor falla la cotización sigue en borrador y la persona reintenta el mismo
  botón (`SendQuotation.cs`, l. 150-154). Con outbox, la falla llegaría después de responder, y eso es decisión del owner, no
  de una tarjeta de revisión.
- **Lease como columna del agregado** (`quotations.quotations.send_lease_until` y `quotations.orders.send_lease_until`, igual
  que `shopify.stores.reconcile_lease_until`): las dos tablas tienen lectores con SQL crudo (`DeletedVariantLineStore`,
  `OrdersReportSource`, `WholesaleDistributorOrders`, `CustomerMergeReferences`…). Una columna mapeada obliga a revisar cada
  `FromSql` (`quotations-pos-catalog.md`, l. 52-55). Además, mapearla en `Order` contradice «enviar no cambia el pedido».
- **Reclamo por el `Version` del agregado** (`BeginSend` que sube la versión): en el pedido rompe H5, y en la cotización la
  versión subiría dos veces por envío.
- **Advisory lock de transacción durante el envío:** deja una transacción abierta mientras corre el HTTP, que es justo el caso
  4 de esta tarjeta.
- **Dejar pasar el 412 crudo después del envío** (lo que la tarjeta sugiere literalmente): la pantalla diría «cambió, recarga»
  y la persona reenviaría, con un segundo mensaje. `*.send.unrecorded` dice lo que importa: el mensaje salió. El 412 viaja
  como `InnerException`.
- **Camino corto: sólo `CancellationToken.None` en el guardado de Quotations, sin lease.** Arregla CA6 pero no CA1 ni CA2.
  Seguirían saliendo dos mensajes por doble clic.
- **Camino corto: un `catch` de `RequestConcurrencyException` que devuelva la cotización como si nada.** Esconde el fallo.
  Lo prohíbe `atajos.md` («un `catch` que traga el error»).

### Fuera de esta rama (otra tarjeta)

- **Siigo: HTTP con el candado del pedido** (caso 4a): `EnsureCustomerAsync` en la emisión, y por la misma causa el sellado
  (`StampSiigoInvoiceHandler`) y la anulación (`ConfirmSiigoAnnulment`). **Motivo:** el candado por pedido envuelve a propósito
  el HTTP de los tres handlers. Es lo que impide duplicar un documento legal (`siigo.md`: el candado y la clave «evitan
  duplicados al repetir o recuperar un lease»). Sacar el cliente de la transacción pide partir `PrepareAsync` en dos tramos con
  el candado, y volver a decidir qué pasa si otra emisión arma filas en medio. Eso merece un spec propio, con sus carreras y
  pruebas contra la base, y hoy sólo cuesta una conexión ocupada hasta 30 s por llamada; no hay datos incorrectos. **Mismo
  hallazgo del caso 2, también fuera:** `StampSiigoInvoiceHandler` guarda el sellado de la DIAN con el token del request
  (l. 85-86). Se propone la tarjeta `[backend]` «Siigo: HTTP con el candado del pedido y guardado tras el sellado».
- **Casos 3 y 4b:** no son defectos (ver la tabla de verificación). Sólo se aplica CA9.
- **`InvoiceWhatsAppDelivery` (factura de Siigo por WhatsApp):** no está en la tarjeta. No guarda estado después de enviar
  (sólo audita), así que el doble clic manda dos mensajes y no falla nada. Si se quiere el lease ahí, va en otra tarjeta.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| `IDocumentSendLeases` (puerto) | `src/Modules/Shopify/Modules.Shopify.Application/ShopifyRepositories.cs` (`IShopifyReconcileLeases`, l. 276-288) |
| `DocumentSendLeases` (SQL crudo, token de lease) | `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyRepositories.cs` (`ShopifyReconcileLeases`, l. 399-421) |
| `INSERT … ON CONFLICT` en Quotations | el adaptador de `IWhatsAppChannelChoiceStore.RememberAsync` (Quotations.Infrastructure) |
| Tomar el lease → 409, liberar en `finally` con `None` | `src/Modules/Shopify/Modules.Shopify.Application/ReconcileStore.cs` (l. 103-107 y 165-169) |
| Entidad y configuración EF de la tabla | cualquier tabla chica de `QuotationsDbContext` con PK compuesta |
| Migración aditiva | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/` (la más reciente que sólo crea tabla) |
| Purga de la tabla nueva | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsTenantDataPurger.cs` |
| Guardar con `None` lo que ya pasó afuera | `SiigoInvoiceBatchWorker.CloseCutShortAsync` y `SendQuotationHandler.RecordFailureAsync` (l. 281-284) |
| Prueba con el doble de la base que respeta el token | `tests/Modules/Siigo/Modules.Siigo.UnitTests/IssueSiigoInvoiceHandlerTests.cs` (`FakeUnitOfWork`, `OnSave`) |
| Prueba de envío con doble de WhatsApp | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WhatsAppTestDoubles.cs` (`RecordingWhatsAppSender`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` nunca borra datos** (la migración sólo crea); TDD con RED y GREEN; no inventar (los
  cuatro códigos nuevos se definen en este spec y se registran como cambio de contrato).
- `CLAUDE.md` § Convenciones: ningún status HTTP a mano en el handler (`ResourceConflictException` → 409 y
  `QuotationsDomainException` → 422, mapeo central de `ApiExceptionHandler`); todo método de repositorio recibe `tenantId`;
  backend for frontend (el motivo de `*.send.unrecorded` se escribe en el comentario del handler).
- `CLAUDE.md` § «Specs, planes y contratos no piden aprobación»: el contrato nuevo se registra en el comentario de cierre y la
  tarjeta `[frontend]` se crea con `qcode-dev-ai:entregar-al-otro-repo`.
- `CLAUDE.md` § Gotchas: los `.cs` se editan con la herramienta de edición, nunca con `Set-Content`; un subagente en worktree
  usa rutas absolutas.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract (aditiva; los pods viejos envían sin lease durante el
  rollout) y generada con el factory de diseño (`dotnet ef migrations add AddDocumentSendLeases --project src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations`).
- `.claude/rules/quotations-pos-catalog.md`: «Un `FromSql` crudo debe listar todas las columnas mapeadas» (por eso tabla
  aparte); el payload de los eventos de Quotations es contrato con Pipeline (`PublishSent` no cambia de forma).
- `.claude/rules/tenancy-y-servicios.md` (l. 116-119): toda tabla nueva con `tenant_id` va en el purgador de su módulo.
- `.claude/rules/siigo.md`: el corte por apagado guarda con `CancellationToken.None` y relanza; la de flete que no salió
  suelta su reclamo sin quedar sin respuesta; una factura por confirmar no se reintenta sola; `SiigoTimeoutBudgetTests` no
  cambia.
- `.claude/rules/mayorista-compras.md`: D-8 (idempotencia del envío) y M1 (anular un borrador vinculado) siguen como están.
- `.claude/rules/shopify.md` (l. 21-32): el candado del token se toma antes de llamar a Shopify. Por eso 4b no se toca.
- `.claude/rules/pruebas-y-entorno-local.md`: hosts compartidos (`SharedQuotationsHost`). El freno del doble de WhatsApp es
  por prueba y no puede quedar puesto para las demás.
- `CLAUDE.md` § estado: `docs/estado.md` no se toca en la rama; se actualiza en `develop` al mergear.

## 5. Archivos

**Bloque 1**

- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/IssueSiigoInvoice.cs` — `ApplyAsync` y el guardado ajustado con `None`; corte entre filas que suelta reclamos y relanza.
- `tests/Modules/Siigo/Modules.Siigo.UnitTests/IssueSiigoInvoiceHandlerTests.cs` — pruebas nuevas; `FakeUnitOfWork` respeta el token cancelado, como EF, y el doble de la API puede cancelar al responder.
- `src/Modules/Purchases/Modules.Purchases.Application/TransitionPurchaseOrder.cs` — guardado con `None` después de un efecto cumplido en el mayorista.
- `src/Modules/Purchases/Modules.Purchases.Application/DeletePurchaseOrder.cs` — lo mismo después de `CancelAsync`.
- `tests/Modules/Purchases/Modules.Purchases.UnitTests/LinkedPurchaseOrderHandlersTests.cs` — pruebas nuevas de CA9.
- `tests/Modules/Purchases/Modules.Purchases.UnitTests/LinkedPurchasesFakes.cs` — el doble del mayorista puede cancelar al responder (si hace falta).
- `.claude/rules/siigo.md` — una línea: todo guardado que registra una respuesta de Siigo va con `CancellationToken.None`.

**Bloque 2**

- `src/Modules/Quotations/Modules.Quotations.Application/IDocumentSendLeases.cs` — puerto y enum `SendLeaseDocument`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/DocumentSendLeases.cs` — adaptador con SQL crudo.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs` — entidad y configuración de `document_send_leases`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/<ts>_AddDocumentSendLeases.cs` (+ `.Designer.cs` y el snapshot) — crea la tabla.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/QuotationsInfrastructureExtensions.cs` — registra el adaptador (scoped).
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsTenantDataPurger.cs` — purga la tabla.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/DocumentSendLeasesTests.cs` — el adaptador contra Postgres.

**Bloque 3**

- `src/Modules/Quotations/Modules.Quotations.Application/SendQuotation.cs` — lease, `delivered`, guardado con `None` y `quotation.send.unrecorded`.
- `src/Modules/Quotations/Modules.Quotations.Application/SendOrder.cs` — lo mismo con `order.send.*`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/SendQuotationHandlerTests.cs` — pruebas nuevas y constructor con el lease.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/SendOrderHandlerTests.cs` — ídem.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs` — doble del lease y unidad de trabajo que respeta el token o falla al guardar.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WhatsAppTestDoubles.cs` — `RecordingWhatsAppSender` con freno opcional por prueba.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationSendVoidApiTests.cs` — doble clic y liberación del lease (cotización).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderSendApiTests.cs` — ídem (pedido).
- `.claude/rules/quotations-pos-catalog.md` — una regla: el envío toma el lease de `document_send_leases`, y lo que va después del envío usa `None` y responde `*.send.unrecorded`.

## 6. Pasos

Cada paso es su propio commit (conventional commits en inglés, con los trailers `Session:` y `Co-Authored-By:`). En RED se
espera fallo de aserción, o de compilación cuando la prueba nombra una pieza que todavía no existe. La evidencia es la salida
literal. Mientras se itera, la integración va filtrada por nombre.

**Bloque 1 — Siigo y Compras** (un implementador)

- **1.1 (CA7).** Prueba primero: `AnInvoiceSiigoCreatedIsSavedEvenIfTheCallerIsStopping`. El doble de la API responde
  `Created()` y cancela el `CancellationTokenSource` del llamador. `FakeUnitOfWork` lanza `OperationCanceledException` si el token
  que recibe está cancelado. Afirma que hubo un guardado con la fila en `Created` (captado en `OnSave`) y que el pedido se
  marcó (`Orders.Marks` contiene `FV-1-123`). Variantes `[Theory]` con `Rejected("invalid_type")` y
  `Transient("timeout")`: el guardado captado lleva `Rejected` o `Pending` con `UnansweredAt`. Cambio: `ApplyAsync` recibe y
  usa `CancellationToken.None`.
- **1.2 (CA7, CA8).** Pruebas primero:
  - `TheAdjustedRequestIsSavedEvenIfTheCallerIsStopping`: el primer intento responde `Mismatch(…)` y cancela; afirma que se
    guardó la petición ajustada (pagos con el total de Siigo).
  - `AStopAfterTheOrderInvoiceLeavesTheFreightUnsentAndUnclaimed`: dos filas `Pending` (pedido y flete); la del pedido
    responde `Created()` y cancela. Afirma un solo `POST` de factura, la del pedido guardada `Created`, la de flete con
    `SendingSince` nulo y sin `UnansweredAt`, y que el handler lanza `OperationCanceledException`.

  Cambio: el guardado ajustado con `None`; en `SendAsync`, la comprobación del token antes de cada fila, la liberación de los
  reclamos restantes con `None` y el relanzamiento.
- **1.3 (CA9).** Pruebas primero en `LinkedPurchaseOrderHandlersTests`:
  - `SendingALinkedOrderSavesEvenIfTheRequestIsCancelledAfterTheWholesalerAccepted`: el doble del mayorista cancela al
    responder `SubmitAsync`, y la unidad de trabajo respeta el token. Afirma que la orden queda guardada `Sent` con el pedido
    vinculado.
  - Lo mismo para cancelar una orden `Sent` vinculada y para `DeletePurchaseOrder` de un borrador vinculado.

  Cambio: el `SaveChangesAsync` con `None` cuando hubo efecto en el mayorista.
- **1.4.** Documentación: la línea nueva en `.claude/rules/siigo.md`, en un commit `docs:`.

Revisión del bloque 1.

**Bloque 2 — el lease** (un implementador; los bloques 2 y 3 pueden ir juntos)

- **2.1 (CA1, CA2, CA3: base).** Prueba primero, integración contra Postgres en `DocumentSendLeasesTests`:
  - `ASecondAcquireWhileTheFirstIsAliveGetsNothing`: el primer `TryAcquireAsync` devuelve vencimiento y el segundo `null`.
  - `AReleasedLeaseCanBeTakenAgain`.
  - `AnExpiredLeaseCanBeTakenAgain`: duración mínima y espera, o una fila sembrada con `lease_until` en el pasado.
  - `ReleasingWithAnotherTokenLeavesTheLease`: no suelta el de otro.
  - `LeasesAreSeparatedByTenantAndKind`: misma id con `Quotation` y `Order`, o en otro tenant, no chocan.

  RED por compilación (el puerto no existe). Cambio: puerto, adaptador, entidad, configuración EF, registro en DI y migración
  `AddDocumentSendLeases`. Antes del commit se revisa que el `Up` generado sólo tenga `CreateTable` (y su PK), y se anota el
  resultado para el owner (regla dura del CLAUDE.md).
- **2.2 (CA10).** Prueba primero: correr `TenantDeletionCoverageTests` (`NoTableIsPendingAnyMore`) con la tabla nueva; debe
  fallar por la tabla sin purga. Más una prueba del purgador (o un caso del test que ya tenga `QuotationsTenantDataPurger`)
  que afirme que se borran las filas del tenant y se conservan las de otro. Cambio: la purga en `QuotationsTenantDataPurger`.

**Bloque 3 — los handlers**

- **3.1 (CA1, CA3).** Pruebas primero:
  - Unitaria en `SendQuotationHandlerTests`, `ASendAlreadyInProgressIs409AndSendsNothing`: el doble del lease responde
    `null`. Afirma `ResourceConflictException` con código `quotation.send.in_progress`, cero mensajes en el doble del sender,
    cero llamadas al PDF y ninguna entrada en el registro de fallas.
  - Integración en `QuotationSendVoidApiTests`, `TwoSendsAtOnceDeliverOneMessageAndTheSecondIs409`: el freno del
    `RecordingWhatsAppSender` retiene el primer envío; el segundo `POST …/send` responde 409 `quotation.send.in_progress`; al
    soltar el freno, el primero responde 200 y el doble registró un solo mensaje.
  - Integración, `AFailedSendDoesNotBlockTheNextOne`: el sender falla una vez, el siguiente «Enviar» responde 200 de
    inmediato.

  Cambio: lease antes del `try` y `finally` con `ReleaseAsync(…, None)`.
- **3.2 (CA4, CA5, CA6).** Pruebas primero, unitarias:
  - `AFailureToSaveAfterTheMessageLeftIsUnrecorded`: la unidad de trabajo lanza `RequestConcurrencyException` al guardar.
    Afirma `QuotationsDomainException` con código `quotation.send.unrecorded`, `InnerException` del tipo original, un mensaje
    en el sender y la anotación `SendFailed` con el paso `Persistence` en el registro de fallas.
  - `ADatabaseFailureAfterTheMessageLeftIsUnrecorded`: lo mismo con una excepción genérica de la base.
  - `AFailureBeforeTheMessageLeftIsStillSendFailed`: el PDF lanza. Código `quotation.send.failed` y cero mensajes (protege
    CA5).
  - `TheSaveAfterTheMessageLeftIgnoresTheRequestCancellation`: el sender cancela el token del request al aceptar, y la unidad
    de trabajo lanza si el token está cancelado. Afirma que la respuesta es la cotización `Sent`, con el evento `Sent`
    publicado y la entrada de historial.
  - `TheRememberedChannelIsSavedEvenIfTheRequestIsCancelledAfterTheMessageLeft`: con `Remember` (varios canales y elección),
    afirma que la elección quedó recordada.

  Cambio: `delivered`, el guardado con `None` y la clasificación del `catch`.
- **3.3 (CA2, CA3, CA4, CA5, CA6, pedido).** Las mismas pruebas en `SendOrderHandlerTests` y `OrderSendApiTests`, con
  `order.send.in_progress`, `order.send.unrecorded` y `order.send.failed`. En la integración, el doble clic deja **una**
  entrada `Sent` en el historial del pedido. Cambio: el mismo patrón en `SendOrderHandler`.
- **3.4.** Documentación: la regla nueva en `.claude/rules/quotations-pos-catalog.md`, en un commit `docs:`.

Revisión del bloque 3. Al cerrar la rama (sesión que cierra, no el implementador): `.\scripts\test-feature.ps1`; revisión de
los `Up` nuevos para el owner; tarjeta `[frontend]` con el contrato (abajo).

**Cobertura:** CA1 → 2.1, 3.1 · CA2 → 2.1, 3.3 · CA3 → 2.1, 3.1, 3.3 · CA4 → 3.2, 3.3 · CA5 → 3.2, 3.3 · CA6 → 3.2, 3.3 ·
CA7 → 1.1, 1.2 · CA8 → 1.2 · CA9 → 1.3 · CA10 → 2.1, 2.2.

**Contrato HTTP que cambia** (se registra en el cierre; tarjeta `[frontend]`):

- `POST /api/v1/tenants/{tenantId}/quotations/{id}/send`: nuevo **409** `quotation.send.in_progress`. Un fallo después de que
  el mensaje salió pasa de 422 `quotation.send.failed` a 422 `quotation.send.unrecorded`.
- `POST /api/v1/tenants/{tenantId}/orders/{id}/send`: nuevo **409** `order.send.in_progress`; 422 `order.send.unrecorded`
  donde antes salía `order.send.failed` después del envío.
- El frontend ya mapea `quotation.send.failed` y `order.send.failed` (`quotes.api.ts`, `orders.api.ts`,
  `*-send-failure-dialog.tsx`); los dos nuevos necesitan su texto. Para `unrecorded`, el de la línea de tiempo: «el mensaje
  salió pero no pudimos registrar el envío. Revisa con el cliente antes de reintentar».

## 7. Atajos prohibidos

- Un `catch` que trague `RequestConcurrencyException` u otro fallo de base y devuelva 200 como si se hubiera guardado.
- `Task.Run` o un «fire and forget» para mandar el WhatsApp o para guardar después: el resultado tiene que verse en la
  respuesta.
- Quitar el `CancellationToken` del request en todo el handler. `None` va **sólo** en lo que sigue a un efecto ya cumplido
  (y en la liberación del lease): la llamada al proveedor, al PDF y a Siigo sigue cancelable.
- Reintentar el envío de WhatsApp o la creación de la factura dentro del handler para «arreglar» el fallo.
- Un lease en memoria (`ConcurrentDictionary`, `SemaphoreSlim`) en vez de la base: con dos réplicas no protege nada, y además
  rompe `MultiReplicaInventory`.
- Un advisory lock de transacción abierto durante el envío: es el defecto del caso 4.
- Poner el lease en una columna del agregado, o subir `Order.Version` para reclamar.
- Liberar el lease con el token del request: si el request se cortó, el lease quedaría hasta vencer.
- Un `Up` que borre o reescriba datos.
- Cambiar el diseño de 3 o 4b «porque la tarjeta lo dice»: la verificación mostró que son diseño documentado.
- Pruebas que afirmen el orden de las llamadas internas o el token exacto que recibió un método. Se afirma lo que se ve: qué
  quedó guardado, qué respondió, cuántos mensajes salieron.
- Un `[Fact(Skip=…)]` o un `Thread.Sleep` largo para la carrera del doble clic. Se usa el freno del doble.

## 8. Lo que queda al criterio del implementador

- El valor exacto de `SendLeaseDuration`, siempre que cubra el peor envío y diga de dónde sale.
- Si la liberación deja `lease_until` en `NULL` o borra la fila (en los dos casos, condicionada al token).
- El nombre de la entidad EF de la tabla y si el enum se guarda con conversión explícita o con la convención del módulo.
- Cómo se arma el freno del `RecordingWhatsAppSender` (un `TaskCompletionSource` por prueba, o similar), siempre que no quede
  puesto para otras pruebas del host compartido.
- Cómo el doble de la API de Siigo o del mayorista cancela al responder, y cómo `FakeUnitOfWork` modela EF ante un token
  cancelado, siguiendo el estilo de los dobles vecinos.
- El texto en inglés de los mensajes de las excepciones nuevas (los códigos son los de este spec).
- Si los bloques 2 y 3 los hace un solo implementador (recomendado: son los mismos archivos de Quotations).
