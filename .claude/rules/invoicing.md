---
paths:
  - "src/Modules/Invoicing/**"
  - "tests/Modules/Invoicing/**"
  - "src/Bootstrapper/Invoicing*.cs"
  - "src/Bootstrapper/ProjectChargeInvoiceSource.cs"
  - "src/Bootstrapper/ProjectChargeElectronicInvoices.cs"
  - "src/Bootstrapper/IntegrationsConnectionInvoiceUsage.cs"
  - "src/Bootstrapper/SiigoInvoicingGateway.cs"
  - "src/Bootstrapper/SiigoInvoicingProvider.cs"
  - "src/Bootstrapper/SiigoLegacyCodes.cs"
---

# Facturación electrónica (facturas y tandas)

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md); lo que es de un
proveedor concreto (cuerpo de la factura, retenciones, redondeo, cliente, ciudades) está en [`siigo.md`](siigo.md).

## Puerto y proveedores

- **`Invoicing` es dueño de facturas, tandas y estados; el proveedor sólo se ve por `IInvoicingProvider`** (spec 2026-12-15). Ni
  `src/Modules/Invoicing` nombra a un proveedor (`InvoicingLayerTests.InvoicingSourceNeverNamesSiigo`, salvo las migraciones) ni compara
  su clave: los adaptadores y los alias de acceso viven en Bootstrapper. Las rutas viejas `…/siigo-invoice` y `…/siigo/invoice-batches`
  responden igual porque `SiigoInvoicingGateway` mapea los DTO y traduce cada código con la tabla `SiigoLegacyCodes`: un código
  `invoicing.*` nuevo necesita su gemelo ahí (`SiigoLegacyCodesTests`). Se retira con la rebanada 7.
- **Lo que vuelve a hablar de una factura que ya existe usa el proveedor y la conexión de la fila** (`Invoice.ProviderKey`,
  `ConnectionId`, `InvoiceSupport.ProviderOf`): reenviar, sellar, anulación, PDF y WhatsApp. La asignación vigente de la empresa sólo
  se lee al armar una factura nueva. Un proveedor que ya no está registrado es 409 `invoicing.connection_unavailable`. Lo fijan
  `InvoiceProviderPinningTests` e `IssueInvoiceProviderPinningTests`; `SecondProviderInvoicingTests` recorre lo demás con un proveedor
  de pruebas.
- **Consultar lo emitido admite la conexión pausada; emitir no** (spec 2026-12-15 cambiar de proveedor). PDF, envío a la DIAN,
  consulta de anulación y WhatsApp salen con una conexión `Active` o `Paused`; preparar, mandar y reenviar exigen `Active`. En
  Siigo son `SiigoInvoiceSupport.CredentialsForIssuedAsync` y `CredentialsAsync`: un proveedor nuevo separa las dos igual. Lo fijan
  `PausedConnectionInvoicesApiTests`.
- **Los plazos son del proveedor y se copian a la factura** (`stale_after`, `send_lease`, `missing_resolution_delay`): un cambio de
  plazos no mueve las filas que ya salieron. El lease del worker (`InvoiceBatchWorker.Lease`, 12 min) no se renueva y tiene que ser
  mayor que el `SendLease` de **todo** proveedor registrado (`CompositionRootTests.TheBatchLeaseOutlastsEveryProviderSendLease`).
- **Los `error_code` guardados antes del cambio siguen diciendo `siigo.invoice.*`:** son datos de un documento legal y no se
  reescriben. Lo que compara un código guardado usa `InvoicingErrorCodes.SameReason`, no igualdad.
- **La disponibilidad, la vista previa y la emisión miran las precondiciones en un solo orden:** pedido → empresa de la cuenta de cobro →
  conexión asignada → lo que decide el Proveedor de facturación (moneda y configuración) → sólo en la disponibilidad, las credenciales.
  La moneda es del Proveedor de facturación, así que no se pregunta antes de saber cuál factura. Una ruta nueva (las neutras de la
  tarjeta 503) sigue el mismo orden.
  Lo fija `AvailabilityPreviewAndIssueAnswerTheSameCodeForTheSameOrder`.
- **`InvoicePreparationMode.Preview` es de la vista previa y no escribe en el Proveedor de facturación**
  (`APreviewPreparationThroughTheProviderPortNeverWritesInSiigo`). Puede dejar en QEP los avisos que el pedido necesita para quedar listo.
  Lo usa la vista previa neutra; la vieja usa su gemelo de Siigo.
- **Sólo se registra el alias de acceso que un caso de uso consulta:** el de `invoice.issue`, el de `calls.read` (lo consulta la ruta
  vieja de fallas por el gateway; la política de `…/invoicing/call-failures` sólo acepta `invoicing.calls.read`) y el del módulo
  (`InvoicingAccessRegistrationTests`). La asignación usa a propósito la autorización sin alias.
- **Las rutas viejas autorizan y validan dos veces hasta que se retiren (511), y se van juntas:** las doce fachadas que reciben
  `ISiigoInvoicing` (`SiigoInvoiceAvailabilityHandler`, `GetSiigoInvoicesHandler`, `StampSiigoInvoiceHandler`,
  `ResolveSiigoInvoiceHandler`, `ConfirmSiigoAnnulmentHandler`, `GetSiigoInvoicePdfHandler`, `SendSiigoInvoiceWhatsAppHandler`,
  `CreateSiigoInvoiceBatchHandler`, `GetSiigoInvoiceBatchHandler`, `ListSiigoInvoiceBatchesHandler`, `ListSiigoCallFailuresHandler`,
  `GetSiigoCallFailureHandler`), `ISiigoInvoicing`,
  `SiigoInvoicingGateway`, `SiigoLegacyCodes`, `SiigoPaymentChoiceRules` y los validadores viejos, y los alias de `InvoicingAccess`.
  **Una ruta nueva no pasa por una fachada que autorice antes que el caso de uso.**
- **El `Down` de `MoveInvoicesFromSiigo` se frena** si hay facturas de otro Proveedor de facturación o ítems de tanda abiertos, antes de tocar nada.

- **Las rutas `…/electronic-invoices` y `/invoicing/batches` y todo DTO de Invoicing devuelven códigos neutros:** un código guardado se
  lee por `InvoicingStoredCodes`, con los alias de `SiigoLegacyCodes.StoredAliases()` registrados en Bootstrapper. La tabla es biyectiva
  (`AStoredCodeRoundTripsToItself`), así que las rutas viejas vuelven al código de siempre (`ElectronicInvoicesParityApiTests`).
- **Todo código `siigo.*` que lance Siigo se traduce en `SiigoInvoicingProvider.Translate`** (mismo tipo de excepción, así que mismo
  status): uno nuevo sin su caso sale tal cual por las rutas neutras.

## Factura de un cobro de proyecto (tarjeta 676)

- **La disponibilidad y la vista previa de un cobro pasan por `ProjectChargeInvoiceReader`,** el único camino: junta **toda** la lista (no se detiene en
  el primer problema ni lanza 422) y compara la factura armada con el total del cobro **sin tolerancia** (`totals_mismatch`). Un cobro que no está
  `Confirmed` da un solo código. Consultar no escribe ni en el proveedor ni en QEP: `PrepareProjectChargeAsync` arma en modo `ReadOnly`.
- **El cobro se lee una sola vez y esa instantánea (`InvoicingProjectCharge`) viaja hasta el proveedor** (tarjeta 731): el adaptador del proveedor no
  vuelve a leer el cobro, así que una anulación en medio no deja la factura mezclada. Quien emite después de leer (la 677) usa la sobrecarga
  `ReadAsync(tenantId, charge, ct)` con la instantánea que ya tiene. Un dato nuevo del cobro que el proveedor necesite entra en la instantánea.
- **`invoicing` y `projects` exigen `orders`** (`TenantModuleKeys`), así que una empresa con Proyectos puede prender `invoicing`; la dependencia no se
  toca. Las rutas de la factura de un cobro son de Invoicing aunque cuelguen de `/projects`, con la política
  `InvoicingPolicies.ProjectChargeInvoice`, que exige los dos permisos.
- **Todo lo que escribe sobre la factura de un cobro toma el candado del cobro** (tarjeta 677, `ProjectChargeInvoiceLock`, clave
  `invoicing.project-charge:{tenant}:{charge}`): emitir, sellar, resolver y anular aquí (`LockProjectChargeAsync`), y en Proyectos anular el cobro,
  anular su prefactura, escribirle la factura a mano y marcar su pago (tarjeta 753: con el candado pregunta si la factura que lleva está
  anulada, porque soltar el cobro va sin él). Orden sin ciclo: **cobro → asignación compartida**. La marca del cobro (otro `DbContext`) va después del commit y
  sin candado: nunca se sostienen los dos a la vez.
- **`InvoiceSender` es el único camino del envío** (petición ajustada por redondeo y registro del resultado), el de pedidos y el de cobros;
  `InvoiceTaxSubmission` e `InvoiceAnnulmentCheck` son los del sellado y la anulación. Una factura nueva no copia ese recorrido.
- **El cobro se marca y se suelta por el puerto `IInvoicingProjectCharges`** (el agregado de Proyectos, no SQL). Si falla, la factura queda
  guardada, la respuesta lo dice (`orderMarkFailed` u `orderUnmarkFailed`) y repetir la acción reintenta sólo eso.
  El cobro se nombra con `InvoicingProjectChargeKey` (tarjeta 739): un método nuevo del puerto la recibe y no vuelve a los tres ids sueltos.

## Llamadas fallidas

- **Cada Proveedor de facturación escribe sus fallas por `IInvoicingCallFailureLog`** (`invoicing.call_failures`, spec 2026-12-16); sólo se
  guarda lo que falla. El escritor usa su propio `DbContext`, toma el tenant del `IExecutionContext` (sin tenant no escribe), no propaga
  sus errores y en cada escritura borra hasta 200 filas de más de 7 días, de todos los tenants y de todos los proveedores (sin worker).
- **El enmascarado es del adaptador y lo que enmascara se declara:** `IInvoicingProvider.CallFailures` (operaciones y máscaras) es
  obligatorio y no admite listas vacías. Invoicing no lee ni arma un `curl`. `MultiProviderCallFailuresApiTests` recorre los proveedores
  registrados y exige cada marcador en lo guardado.
- **`provider` y `operation` se validan contra lo declarado** desde el handler (422 con campo, nunca cero filas en silencio), y una fila de
  un proveedor que ya no está registrado se nombra con su clave.

## Origen de una factura

- **Una factura nace de un pedido o de un Cobro de proyecto, nunca de los dos ni de ninguno** (spec 2026-12-22, tarjeta 675):
  `order_id` o `project_charge_id`, con `CK_invoices_source` en la base. La de un cobro es `InvoiceKind.ProjectCharge` y nace por
  `Invoice.PendingForProjectCharge`; en ella `OrderVersion` guarda la versión del cobro. `Invoice.OrderId` es anulable: cada lector decide
  qué hace una factura sin pedido (nada de `!` ni `.Value` sin comprobar). Las reglas que miran `Kind == InvoiceKind.Order` (marca del
  pedido, anulación, recuperación de una tanda) la dejan por fuera a propósito, y las rutas de un pedido no aceptan ese `kind`
  (`InvoiceSupport.IsKind`). Una abierta **sí frena** el cambio de Proveedor de facturación, y una vigente impide borrar su conexión.
  Su entrada en el 409 se nombra por `IInvoicingProjectChargeLabels`, que **no autoriza**: con `IInvoicingProjectCharges` (403, 404 y
  `ProjectId` en la clave) el 409 se volvería otro error para quien no ve Proyectos.

## Registro legal y candados

- **`invoicing.invoices` es el registro de un documento legal: su única purga es la eliminación de la empresa**
  (`InvoicingTenantDataPurger`, spec 2026-12-09, decisión del owner del 2026-12-08). Una fila `Created` o `Stamped` es una factura que
  existe en el proveedor; borrarla aquí no la borra allá ni en la DIAN. Las migraciones que mueven estas tablas no borran filas, y su
  `Down` no se corre salvo el rollback manual de la ventana.
- **Una factura viva bloquea la marca manual y la anulación del pedido** (`IExternalInvoiceStatus`): todo estado menos `Rejected`,
  `Failed` y `Annulled`. Es SQL crudo sobre `invoicing.invoices` en Bootstrapper (`InvoicingOpenInvoiceCheck`). La misma lista está en
  los filtros de los índices `IX_invoices_tenant_order_kind` e `IX_invoices_tenant_project_charge` y en `Invoice.IsLive`: un estado
  nuevo se decide en todos. **Con `invoicing`
  y su alias `siigo` apagados no bloquea nada** (no hay pantalla para resolver); con cualquiera prendido sí. La equivalencia con
  Siigo (módulo y permisos) es transitoria hasta la rebanada 7 y se quita junta (`InvoicingAccess`, `InvoicingOpenInvoiceCheck`,
  `SiigoAuthorization`, `SiigoRegistration`, `ServiceTypeComposer`); mientras dure, `invoicing.settings.manage` habilita TODA la
  configuración de Siigo y su descripción lo dice.
- **La asignación de una empresa y la emisión se serializan con un candado de Postgres por empresa** (tarjeta 516,
  `BuildingBlocks.Infrastructure.InvoicingAssignmentLock`, clave `invoicing.company-assignment:{tenant}:{company}`).
  `IssueInvoiceHandler.BuildNewAsync` toma el **compartido** (`IInvoicingUnitOfWork.HoldCompanyAssignmentAsync`) después del candado
  del pedido y **antes de leer con qué conexión factura la empresa**, y lo sostiene hasta el commit de sus filas `Pending`. El escritor
  de la asignación (`AssignmentWriter`, `LockAssignmentsAsync`) toma el **exclusivo** de cada empresa del cambio, ordenadas por id,
  antes del primer guardado, y **vuelve a comprobar las facturas abiertas** ya con el candado. Orden sin ciclo: pedido → asignación
  compartida (emisión); asignación exclusiva → referencia de la empresa → filas de la configuración del proveedor (escritor). Un camino
  nuevo que cree facturas leyendo la asignación **tiene que tomar el compartido antes de leerla**; reanudar, la vista previa y la
  disponibilidad no lo toman. **Costo aceptado:** la emisión sostiene el compartido mientras el proveedor prepara, y una reasignación
  de esa empresa espera con el plazo de comando de Npgsql (30 s). Lo fijan
  `AReassignmentDuringAnIssueNeverLeavesAnOpenInvoiceOnTheReleasedConnection` y
  `AnIssueThatStartsDuringAReassignmentInvoicesWithTheNewConnection`.
- **El HTTP al proveedor de la preparación, del sellado y de la anulación corre dentro del candado del pedido, a propósito** (spec
  2026-12-11-siigo-stamp-token-and-lock). Preparar puede crear el cliente en el proveedor sin clave de idempotencia; el sellado no tiene
  reclamo persistido (el segundo ve la fila `Stamped` y responde 422 `invoicing.invoice.state_invalid`); la anulación decide y guarda con
  él. El envío de la factura corre después de confirmar y sin candado. Lo fijan `TwoConcurrentStampsSendToTheDianOnce` y
  `TwoConcurrentIssuesCreateTheCustomerOnce`. Sacarlo del candado es cambio de arquitectura y pide su spec.

- **Una conexión con facturas vigentes no se borra ni cambia de cuenta** (409 `integrations.connection.has_invoices`;
  `IntegrationsConnectionInvoiceUsage` en Bootstrapper, spec 2026-12-15 cambiar de proveedor). Antes de decidir toma, **exclusivo**,
  el candado de la asignación de la empresa que factura con la conexión, así que ve la factura de una emisión en curso; si la conexión
  cambió de empresa mientras esperaba es 412 `concurrency.conflict`, sin perseguir el otro candado. La lista de vigentes (todo menos
  `Rejected`, `Failed` y `Annulled`) está ahora en **seis** lugares: `Invoice.IsLive`, `InvoicingOpenInvoiceCheck`, los dos índices
  (del pedido y del cobro), este adaptador y `InvoiceRepository.ListLiveProjectChargeIdsAsync`. No depende del módulo prendido. La eliminación de la empresa no pasa por esta guarda: el purgador de Integrations
  borra las conexiones directo (`TheIntegrationsPurgeDeletesConnectionsThatHaveInvoices`).
  **Una conexión sin empresa** toma, **exclusivo**, `IntegrationConnectionReferenceLock` (el compartido lo toma `InvoicingUnitOfWork` al
  asignarla) y relee la empresa: si una asignación confirmó mientras esperaba, 412. **Orden sin ciclo:** quien asigna toma asignación →
  referencia de la empresa → referencia de la conexión; el borrado toma las ranuras de bots y después **uno** de los dos (asignación con
  empresa, referencia sin ella). Si el escritor de la asignación espera a un borrado que confirma, la conexión ya no existe y responde 422
  `invoicing.assignment.connection_invalid`.
- **La conexión de un proveedor de facturación es una conexión de Integraciones** (`integrations.connections`, spec 2026-12-16): el
  escritor exige que exista (`IntegrationConnectionReferenceLock.Protocol.Exists`), y la guarda del borrado, el purgador y la migración
  inicial ya lo daban por hecho. Un proveedor nuevo lista sólo conexiones de Integraciones. **En pruebas**, `FakeInvoicingProvider` no
  inventa su id: el harness crea su conexión por los servicios de Integraciones, con un proveedor del catálogo que ningún
  `IInvoicingProvider` liste (`external-api`), y se la entrega al doble; sin enlazar, `ListConnectionsAsync` lanza. Un 422
  `connection_invalid` en una prueba con proveedor ficticio es un enlace olvidado, no un fallo de producción.

## Envío, incertidumbre y resolución

- **La emisión guarda la petición y la clave antes de mandar** (`Pending`): un reenvío manda **los mismos bytes con la misma clave**,
  sin rearmar ni validar. Antes de tocar la fila, el reenvío comprueba la conexión (`EnsureConnectionUsableAsync`): inutilizable es 409
  y la fila no cambia. `request_json` lleva datos del cliente y sólo lo leen los handlers: ningún DTO lo devuelve, ni va a logs ni a
  auditoría. `error_detail` guarda códigos del proveedor, nunca sus mensajes.
- **Todo guardado que registra una respuesta del proveedor ya recibida va con `CancellationToken.None`** (emisión, petición ajustada
  por redondeo, sellado). Si el llamador se detiene entre la factura del pedido y la de flete, la de flete no sale, se suelta su reclamo
  y se relanza la cancelación.
- **Una factura por confirmar nunca pasa a `Rejected`** (spec 2026-11-24 §3): ni por una caída ni por un rechazo de datos en un reenvío
  (el proveedor pudo haber creado la primera). Cuenta como intento sin respuesta todo lo que pudo salir (timeout, red, 5xx, 429,
  respuesta ilegible, error de servicio y un reclamo vencido sin resultado); lo que seguro no salió (`MayHaveLeft` en `false`) no. La
  reenvía una persona con la misma clave o la resuelve («existe» o «no existe», esto último tras `MissingResolutionDelay` desde el
  último intento sin respuesta). **No hay ningún reintento solo** (owner, 2026-11-24): duplicaría.
- **Mientras la del pedido no exista en el proveedor, la de flete nunca salió** (sólo se manda después): al reanudar, su reclamo vencido
  no la marca sin respuesta, y declarar que la del pedido no existe la descarta aunque tenga `unanswered_at` o ya sea `Unknown`. Un
  camino que mande la de flete antes rompe las dos reglas y puede duplicar.
- **La de flete no se resuelve mientras la del pedido siga abierta** (`InvoiceSupport.IsFreightWaitingForTheOrder`): 422
  `invoicing.invoice.state_invalid` y `canResolve` en `false`. Una respuesta nueva con filas del pedido tiene que cruzarlo.
- **«No existe» se rechaza mientras una tanda tenga el pedido** (409 `invoicing.invoice_batch.order_in_progress`, dentro de la
  transacción que bloquea el pedido). «Existe» sí se acepta. Crear una tanda no toma ese candado, así que una creada justo entre la
  consulta y el guardado se cuela.
- **Las acciones se calculan al leer, no se guardan:** `canResend` va en `false` mientras una tanda tenga el pedido (se pregunta una vez
  con todos los ids, `ListOpenOrderIdsAsync`); `canResolve` es `Invoice.OffersResolution` (más estrecho que `IsResolvable`, que es lo que
  acepta el endpoint); `canResolveMissing` es `canResolve` sin tanda; `orderMarkFailed` sale sólo en la fila `Order` que existe en el
  proveedor y con número, y nunca con el pedido en una tanda (`InvoiceOrderMark`). Una respuesta nueva con filas del pedido tiene que
  calcularlos.
- **Lo que va después del commit no puede tumbar la respuesta** (sellar y resolver, `InvoiceSavedRead`; marcar el pedido al resolver
  «existe»): la operación ya está guardada y repetirla responde 422. Si la consulta de la tanda falla, el pedido se trata como en cola.

## Anulación

- **Soltar un pedido por una factura anulada en el proveedor se verifica, es todo o nada y guarda las filas primero** (spec
  2026-11-25). Sólo si **todas** las facturas vivas (pedido y flete) contestan anuladas pasan a `Annulled`. Falla cerrado: lo que no se
  entiende (`Unrecognized`), y una anulada que además fue aceptada por la DIAN, no cambia nada; liberar con la factura viva deja facturar
  otra vez y duplica un documento legal. Las filas se guardan con el candado del pedido y **la marca se quita después del commit**; si
  falla, `orderUnmarkFailed` lo dice y repetir la acción la reintenta sin llamar al proveedor. Una marca manual o de otro número no se
  toca. Una respuesta nueva con filas del pedido calcula `canConfirmAnnulment` y `orderUnmarkFailed`.
- **Si la factura existe pero el pedido no se puede marcar** (se anuló o alguien lo marcó a mano en medio), la fila queda `Created`, el
  ítem de la tanda lleva `orderMarkFailed` y la siguiente tanda del pedido reintenta sólo la marca.

## Tandas

- **La facturación es una tanda con worker, no un bucle en el request** (`invoicing.invoice_batches` e `invoice_batch_items`,
  `InvoiceBatchWorker`, configuración `Invoicing:Batches`). No hay ruta que facture de forma síncrona. Cada pedido lo factura
  `IssueInvoiceHandler`. El worker corre **como quien pidió la tanda** (`InvoicingBatchItemInvoker` instala un
  `DelegatedExecutionContext` con los permisos que esa persona tiene al procesar *ese* pedido; es, junto al copiloto, el único que lo
  instala). El reclamo es un `UPDATE … SKIP LOCKED` de un pedido; `MaxAttempts` = 1 y tope de 50 pedidos. El timbre sale del `INSERT`
  en `invoicing.invoice_batch_items` (`QueueDoorbellInterceptor`): si renombras la tabla, el timbre calla y sólo queda la red de 30 s.
- **Una tanda puede mezclar Proveedores de facturación:** cada pedido se factura con el de su empresa cuando le toca, y uno sin
  Proveedor de facturación sale `Skipped` con `invoicing.invoice.no_connection` (`MultiProviderInvoiceBatchesApiTests`). El `provider`
  de un ítem y los `providers` de una tanda salen de la fila enlazada, nunca de la asignación vigente.
- **Un ítem recuperado (lease vencido) o cortado por el apagado nunca llama al proveedor:** toma el estado de la fila `Order` viva.
- **Un ítem no sale `Failed` mientras su factura exista o pueda existir** (`InvoicingBatchItemInvoker`): `Unknown`, por confirmar o en
  envío → `ToConfirm`; ya facturada → `Invoiced`. **Salvo que la de flete siga `Pending`:** sale `Failed` con
  `invoicing.invoice.freight_pending`, para que no quede sin mandar a la vista de nadie.
- **Con la del pedido en el proveedor, un ítem sólo sale `Invoiced` si su de flete también está allá:** lo demás se decide al leer
  (`InvoiceBatchItem.Effective`, con la de flete de `InvoiceBatchViews.FreightsAsync`, que es parámetro opcional: sin él responde
  `Invoiced`). De flete `Rejected`, `Failed` o `Annulled` → `freight_not_created`; `Unknown` → `freight_unconfirmed` sin acciones. Un
  ítem enlazado a una fila `Annulled` se lee `Failed` sin número ni acciones.
- **El `errorCode` de un ítem `ToConfirm` depende de cuál se escribió de último** (`InvoiceBatchItem.Effective`): mientras la fila no
  cambie desde que el ítem se cerró, manda el del ítem; después, el de la fila. Por eso el ítem se guarda **después** de su fila y
  cerrado no se vuelve a escribir. Cuando el que ves no es el de la fila, `siigoErrors` viaja vacío.
- **`finished_at` puede quedar vacío** si dos réplicas resuelven a la vez los dos últimos pedidos: al leer se calcula
  (`InvoiceBatch.ReadFinishedAt`); quien filtre por `finished_at` en SQL no ve esas.

## PDF y WhatsApp

- **El PDF no se guarda: se pide al proveedor de la fila en cada descarga y envío** (`InvoiceSupport.LoadPdfAsync`); sólo lo tiene una
  fila con `HasPdf`. El envío por WhatsApp es de Quotations (`IInvoiceWhatsApp` → `IInvoiceWhatsAppDelivery`):
  `WhatsAppChannelSelection` es `internal` allá y no se reimplementa. Ni el PDF, ni la URL, ni el teléfono entran a logs, auditoría ni
  respuestas (`SiigoNoLeakTests`).

## Pruebas

- Factura en integración con una tanda de uno y `DrainAsync` (`SiigoInvoicingHarness.IssueThroughBatchAsync`,
  `InvoicingOrderSeed.RunBatchOfOneAsync`). El worker no corre solo: los harness fijan `Invoicing:Batches:PollSeconds` en 3600.
