# 677 — Facturación electrónica: emitir la factura legal de un cobro de proyecto

- Tarjeta: <https://trello.com/c/s2ITrPtA>. Habilita: <https://trello.com/c/8ItPojCQ> (frontend).
- Rama: `feature/project-charge-invoice-lot-731`, encima de la 731. Parte de los puertos como los deja
  `docs/superpowers/specs/2026-12-23-project-charge-invoice-debt-731-design.md`.
- **No se despliega antes de que <https://trello.com/c/W6oTry22> (675) esté en producción:** un servidor viejo no sabe leer una factura sin pedido.

En las rutas de este documento, `src/Modules/<M>/Modules.<M>` se abrevia así: `P` Projects, `I` Invoicing y `G` Siigo; `B` es `src/Bootstrapper` y `BB`,
`src/BuildingBlocks/BuildingBlocks`. `I.Application/X.cs` es `src/Modules/Invoicing/Modules.Invoicing.Application/X.cs`. `T<M>` es
`tests/Modules/<M>/Modules.<M>` y `TB`, `tests/Bootstrapper/Bootstrapper.UnitTests`.

## 1. Qué y por qué

Emitir desde QEP la factura legal de un cobro, sin hacerla por fuera y copiar el número. Rebanada 21 de 21.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas 14 (Prefactura) y 15 (Cobros)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Contrato aprobado por el owner (2026-12-22), literal: bajo `/api/v1/tenants/{tenantId}/projects/{id}/charges/{chargeId}/electronic-invoice`, con `invoicing.invoice.issue` y `projects.billing.manage`.

- `POST …/issue`, `POST …/stamp`, `POST …/resolve`, `POST …/annulment` y `GET …/pdf`.
- Mismo cuerpo y mismos códigos `invoicing.invoice.*` que los pedidos.
- 422 `projects.charge.invoice_electronic` (rebanada 3) al tocar a mano una factura electrónica.
- 422 `projects.charge.purchase_order_required` al emitir sin orden de compra vigente cuando el proyecto la exige.
- Lo que no cambia: las facturas de pedidos y la factura escrita a mano.

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) Dos clics, o dos réplicas, dejan una sola factura.
- (CA-2) Al crearse la factura el cobro queda facturado; al confirmarse la anulación vuelve a cobrable.
- (CA-3) Con una factura por confirmar no se anula el cobro ni se escribe otra a mano.
- (CA-4) El cobro facturado así entra al informe de ventas (15) una sola vez.
- (CA-5) La factura sale por el total de la vista previa.
- (CA-6) La factura se envía por correo al cliente según el ajuste de Siigo, igual que la de un pedido.
- (CA-7) Con la orden de compra exigida y sin una vigente, no se emite.
- (CA-8) Si el proveedor no contesta, queda por confirmar y no se reintenta a ciegas.

Fuera de esta rebanada: facturar cobros en tanda; mandar la factura por WhatsApp; avisar al operador la ciudad del exterior sin vincular de un cobro (la bandeja sólo conoce pedidos; el faltante sí sale en `missing`).

Decisiones pendientes del owner: ninguna. Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

**Facturación electrónica** (Invoicing): emisión y seguimiento de las facturas legales de pedidos y de **Cobros** de proyectos. Entra a `docs/glosario.md`. **Cobro**, **Prefactura** y **Proveedor de facturación** no cambian.
«Por confirmar» es una factura `Pending` con `UnansweredAt`, como en los pedidos.

### 2.2 Lo verificado en el código

- `Invoice.PendingForProjectCharge` y `IX_invoices_tenant_project_charge` (una vigente por cobro) existen; el choque del índice ya es 409 `invoicing.invoice.already_exists`. La auditoría de la factura ya lleva `projectChargeId`.
- Un pedido no tiene ruta de emisión: se emite con `POST /invoicing/batches` y el worker corre `IssueInvoiceHandler`. `payments` elige una forma de pago por comprobante, y un cobro no tiene comprobantes.
- `StampInvoiceHandler`, `ResolveInvoiceHandler`, `ConfirmInvoiceAnnulmentHandler` y `GetInvoicePdfHandler` mezclan lo que es de la factura con lo que es del pedido (tandas, flete, marca).
- `InvoiceSupport.IsKind` rechaza `ProjectCharge` a propósito: a la de un cobro no se llega por las rutas de un pedido. Se queda así.
- `ProjectInvoiceSource.Electronic` existe y nadie lo escribe. `RemoveInvoice` y `SetInvoice` ya responden `invoice_electronic` sobre una electrónica, y `RemovePayment` funciona con ella.
- El informe de ventas cuenta cobros de `projects.project_charges` por `invoice_issued_on`; no lee `invoicing.invoices`.
- En los pedidos, la marca manual y la emisión no comparten candado: queda una carrera angosta entre `HasOpenInvoiceAsync` y el guardado. Para los cobros se cierra.
- `SiigoPreparationMode.Issue` crea el cliente y también anota la ciudad del exterior con `input.OrderId`: con un cobro ensuciaría una bandeja que sólo conoce pedidos.

### 2.3 Quién es dueño de qué

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| Handlers de `…/ProjectCharges/` | `I.Application`, CQ propio | Orquestan: autorizan, toman el candado, llaman al proveedor y marcan el cobro |
| `InvoiceSender`, `InvoiceTaxSubmission`, `InvoiceAnnulmentCheck` | `I.Application/Invoices`, extraídos | Lo que es de la factura y no de su origen; los usan pedidos y cobros |
| `IInvoicingProjectCharges` | puerto de `I.Application` | Foto (731), acceso, versión, marcar y soltar el cobro |
| `IProjectChargeElectronicInvoicing` | puerto de `P.Application`, implementado allí | Autoriza y cambia el agregado, con auditoría en el mismo guardado |
| `IProjectChargeElectronicInvoices` | puerto que consume `P.Application`; adaptador en `B` | Qué cobros tienen una factura electrónica vigente |
| `ProjectChargeInvoiceLock` | `BB.Infrastructure`, como `InvoicingAssignmentLock` | El candado que toman los dos módulos |

Projects e Invoicing siguen sin referenciarse.

### 2.4 El candado

`ProjectChargeInvoiceLock`: `KeyPrefix = "invoicing.project-charge"`, `KeyFor(tenantId, chargeId)` y `Exclusive(tenantId, chargeId)` con `pg_advisory_xact_lock(hashtextextended(clave, 0))`. Exige una transacción abierta.

- Invoicing: `IInvoicingUnitOfWork.LockProjectChargeAsync(Guid tenantId, Guid chargeId, CancellationToken)`, en emitir, sellar, resolver y anular.
- Projects: `IProjectsUnitOfWork.LockChargeInvoicingAsync(Guid tenantId, Guid chargeId, CancellationToken)`, al **anular el cobro** y al **escribir la factura a mano**.

Los dos módulos usan la misma base, así que el candado los separa aunque cada uno tenga su `DbContext`: o la anulación espera y ve la fila `Pending`, o la emisión espera y lee el cobro anulado. El orden es siempre cobro → asignación de la
empresa (compartido), sin ciclo. Marcar el cobro va después del commit de la factura y no toma el candado: lo protege `version`.

### 2.5 Emitir

`IssueProjectChargeInvoiceCommand(Guid TenantId, Guid ProjectId, Guid ChargeId) : ICommand<InvoiceDto>`. En este orden:

1. `InvoiceSupport.AuthorizeAsync` (empresa, `invoicing.invoice.issue`, módulo) y `charges.EnsureAccessAsync(tenantId, projectId, chargeId)`: `projects.billing.manage` y módulo (403), y 404 del proyecto o del cobro. Después la membresía.
2. Transacción y `LockProjectChargeAsync`. `IInvoiceRepository.ListByProjectChargeAsync(tenantId, chargeId)` y `ExpireIfStale`.
3. **Con una fila vigente**, se retoma, sin leer la foto ni volver a validar:
   - `Pending` que nadie está mandando: `EnsureConnectionUsableAsync`, `RecoverInterruptedSend` (si aplica, se audita) y `BeginSend`. Salen los **mismos bytes con la misma clave**.
   - `Pending` que otra petición está mandando, o `Unknown`: se devuelve como está.
   - `Created`, `Stamped` o `StampRejected`: no se llama al proveedor; se repite sólo la marca del cobro.
4. **Sin fila vigente**, se arma, todo bajo el candado:
   - `charges.GetAsync`: la foto. Con `Blockers`, 422 (§2.8).
   - `HoldCompanyAssignmentAsync` de la empresa, y sólo entonces `ProjectChargeInvoiceReader.ReadAsync(tenantId, charge)`: la misma lista y la misma comparación exacta de la vista previa, **antes** de escribir nada en el proveedor. Si falta algo o no cuadra, 422 o 409.
   - `PrepareProjectChargeAsync` con la **misma foto** y `InvoicePreparationMode.Issue`: puede crear el cliente en el proveedor. El total se compara otra vez, sin tolerancia.
   - `Invoice.PendingForProjectCharge(…, charge.Version, memberId, now, provider.Timings)`, `BeginSend`, guardar y confirmar. La clave de idempotencia queda en la base antes de salir.
5. Fuera del candado, `InvoiceSender` manda y registra. Desde aquí se usa `CancellationToken.None`: el plazo lo pone el proveedor, y cerrar la pestaña no puede dejar una factura legal sin registrar.
6. Si quedó `Created` o `Stamped`, se marca el cobro (§2.6).

La respuesta es 200 con `InvoiceDto` aunque la factura haya quedado `Rejected` o por confirmar: es un estado, no un error de la petición, como en los pedidos.

**Si el proveedor no contesta** (CA-8), la fila queda por confirmar. Nada la reintenta solo: ni un worker ni el handler. Una persona repite «Emitir», que manda los mismos bytes con la misma clave, o la resuelve. El único reenvío automático es el
que ya existe: el proveedor **rechazó** los pagos por redondeo, así que se sabe que no la creó, y sale una vez con el ajuste. El IVA y el total del documento no cambian con ese ajuste.

### 2.6 Marcar y soltar el cobro

`ProjectCharge` gana dos métodos; la factura a mano no cambia:

- `bool MarkInvoicedElectronically(string number, DateOnly issuedOn, DateTimeOffset now)`: `Confirmed` → `Invoiced` con origen `Electronic`. **No mira el gate:** la factura ya existe, y negar la marca la dejaría escondida. El mismo número y origen, también ya pagado, devuelve `false`. En otro estado, los códigos de hoy (`not_confirmed`, `invoiced`, `paid`).
- `bool ReleaseElectronicInvoice(string number, DateTimeOffset now)`: sólo si el cobro lleva **ese** número con origen `Electronic`: `Invoiced` → `Confirmed`, borra número, fecha y origen, y guarda `InvoiceRemovedReason` («Factura electrónica {number} anulada.») e `InvoiceRemovedAt`. Pagado con ese número, 422 `projects.charge.paid`. Si no lleva ese número, devuelve `false`.

`IProjectChargeElectronicInvoicing` los expone con el mismo permiso y con `ExternalOrderInvoicingService` como modelo: un reintento con `DiscardPendingChanges` si `version` choca, auditoría `projects.charge.invoice_set` o `invoice_removed` en el mismo guardado, y nada si no cambió.
`issuedOn` es el día, en la zona de la empresa, del `CreatedAt` de la factura, también en un reintento de días después.

**Atomicidad.** La factura se guarda en un `DbContext` y el cobro en otro, después; no hay una transacción que cubra las dos ni al proveedor. Primero queda la factura, que es el documento legal:

- Si la marca falla, la petición no falla: `orderMarkFailed` va en `true` y repetir «Emitir» reintenta sólo la marca. Mientras tanto el cobro sigue bloqueado, porque la factura vigente lo bloquea (§2.7).
- Al anular es al revés: primero queda `Annulled` y después se suelta el cobro. Si falla, `orderUnmarkFailed`, y repetir la acción reintenta sólo eso.
- Si el cobro cambió de versión mientras el proveedor contestaba, `orderChanged`.

### 2.7 Lo que bloquea una factura vigente (CA-3)

`IProjectChargeElectronicInvoices.ListLiveAsync(Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken) : Task<IReadOnlySet<Guid>>`. El adaptador `B/ProjectChargeElectronicInvoices.cs` pregunta a
`IInvoiceRepository.ListLiveProjectChargeIdsAsync` (LINQ sin seguimiento, no SQL por nombre). Con `invoicing` y sus alias apagados responde vacío, como en los pedidos: sin pantalla para resolverla, bloquearía para siempre.

- `ProjectInvoiceGate` gana `IReadOnlySet<Guid> LiveElectronicInvoices`, sin valor por defecto. Lo llena sólo `ProjectInvoiceGateReader`, que recibe los ids de los cobros `Confirmed` que le importan a quien llama.
- `InvoiceBlockers(gate)`: en uno `Confirmed` con factura vigente, `projects.charge.invoice_electronic` va primero. Así lo dicen también la disponibilidad y la vista previa. `SetInvoice` lanza el primero de la lista.
- `CanVoid` pasa a `CanVoid(ProjectInvoiceGate gate)` y `Void(string reason, ProjectInvoiceGate gate, DateTimeOffset now)`: con factura vigente, 422 `projects.charge.invoice_electronic`.
- `ProjectChargeComposer` deja de ofrecer `Invoice` y `Void`, porque pregunta a las mismas reglas.
- `ProjectChargeWriter.VoidChargeAsync` y `SetInvoiceAsync` abren transacción → candado → gate → cobro (404, 412) → regla → guardar → confirmar. El gate se lee después del candado: antes, no vería la fila que acaba de confirmar la emisión. Sigue leyéndose antes que el cobro.

### 2.8 Lo que impide emitir

| Caso | Respuesta |
| --- | --- |
| La foto trae `Blockers` | 422 con el **primer** código de Proyectos (`purchase_order_required`, `pre_invoice_not_accepted`, `not_confirmed`, `invoiced`, `paid`, `nothing_to_bill`) y `details.missing` con la lista entera |
| Sin empresa; sin asignación o con la cuenta del proveedor sin configurar; otra moneda | 422 `invoicing.invoice.no_company`, `.no_connection` y `.currency_unsupported`, los de los pedidos |
| Conexión inutilizable | 409 `invoicing.connection_unavailable` |
| Datos del cliente o de la cuenta del proveedor | 422 `invoicing.invoice.not_ready` con `details.missing` |
| Sólo el descuadre | 422 `invoicing.invoice.totals_mismatch` con los dos valores |

El primero es una excepción nueva, `ProjectChargeNotInvoiceableException(IReadOnlyList<InvoiceMissing> missing)`, hermana de `InvoiceNotReadyException`: su código llega como dato en `Blockers`, así que Invoicing no escribe códigos de Proyectos. El orden de
la tabla es el de precedencia. Ningún código es nuevo; los `invoicing.*` ya tienen su gemelo en `SiigoLegacyCodes`.

### 2.9 Sellar, resolver, anular y bajar el PDF

Los cuatro empiezan como emitir (paso 1) y, salvo el PDF, toman el candado del cobro.

- **Sellar** `StampProjectChargeInvoiceCommand`: `Created` o `StampRejected`, con el HTTP dentro del candado, por el mismo motivo que en los pedidos: no hay reclamo persistido. Sin respuesta, 503 `invoicing.provider_unavailable` y la fila no cambia.
- **Resolver** `ResolveProjectChargeInvoiceCommand(…, string? Outcome, string? Number)`: `exists` con el número marca el cobro; `missing` lo deja cobrable, y antes del plazo es 422 `invoicing.invoice.resolve_too_early`.
- **Anular** `ConfirmProjectChargeInvoiceAnnulmentCommand`: confirma en el proveedor que la persona ya la anuló allá. Antes de consultarlo pregunta `EnsureCanReleaseInvoiceAsync`: un cobro pagado es 422 `projects.charge.paid` (primero se quita el pago, como con una factura a mano).
  Un anticipo ya descontado en otro cobro no deja quitar el pago (`advance_applied`, regla de hoy). Con la fila ya `Annulled` y el cobro todavía marcado, reintenta soltarlo.
- **PDF** `GetProjectChargeInvoicePdfQuery(…, string FallbackName)`: el de la factura actual con PDF; sin una, 404 `invoicing.invoice.not_found`.
- **Leer** `GetProjectChargeInvoiceQuery`: la vigente o, sin ella, la última (una `Rejected` tiene que verse).

`ProjectChargeInvoiceView` arma el `InvoiceDto` de todos: lee la marca con el plazo de 5 s de `InvoiceOrderMark` (`IsConfirmedAsync` pasa a recibir la lectura como `Func<CancellationToken, Task<bool>>`), calcula `canConfirmAnnulment`, y pone `queued`, `waitsForOrder` y `canSendWhatsApp` en `false`.

### 2.10 Lo que se extrae de los pedidos

- `InvoiceSender` (`I.Application/Invoices/InvoiceSender.cs`), con el envío, el único reenvío ajustado y el registro del resultado:
  - `Task<InvoiceSendResult> PostAsync(Invoice row, IReadOnlyCollection<Invoice> waiting, CancellationToken ct)`; `waiting` son las de flete a las que renueva el reclamo, vacía en un cobro.
  - `Task<InvoiceSendOutcome> RecordAsync(Invoice row, InvoiceSendResult result, Func<CancellationToken, Task<bool>> sourceChanged, DateTimeOffset now, CancellationToken ct)`: cambia la fila y audita; no guarda. `InvoiceSendOutcome`: `Created`, `Rejected`, `Unconfirmed`.
  - `IssueInvoiceHandler` conserva lo suyo: el orden de las filas, la de flete y la marca del pedido.
- `InvoiceTaxSubmission`: mandar a la DIAN y anotar el resultado. `InvoiceAnnulmentCheck`: consultar todas las vigentes y sólo entonces marcarlas. El nombre del archivo pasa a `InvoiceSupport.PdfFileNameOf`.

Las pruebas de los pedidos siguen en verde sin cambiar lo que afirman. La extracción va en su propio commit, antes de los cobros.

### 2.11 Siigo

`ProjectChargePreparationRequest` gana `InvoicePreparationMode Mode`. `SiigoInvoicingProvider` traduce `Preview` a `ReadOnly` e `Issue` a un modo nuevo, `SiigoPreparationMode.IssueProjectCharge`: crea el cliente como `Issue` y **no** anota la ciudad. El armador es el mismo, así que
`mail.send` sale del ajuste de Siigo (CA-6) y `stamp.send`, del suyo.

### 2.12 Contrato

Bajo `/api/v1/tenants/{tenantId}/projects/{id}/charges/{chargeId}/electronic-invoice`, con la política `InvoicingPolicies.ProjectChargeInvoice`:

| Método y ruta | Cuerpo | Respuesta |
| --- | --- | --- |
| `GET` (la base) | — | 200 `{ invoice: InvoiceDto \| null }` |
| `POST /issue` | — | 200 `InvoiceDto` |
| `POST /stamp` | — | 200 `InvoiceDto` |
| `POST /resolve` | `{ outcome: "exists" \| "missing", number }` | 200 `InvoiceDto` |
| `POST /annulment` | — | 200 `InvoiceDto` |
| `GET /pdf` | — | 200 `application/pdf` |

En una factura de cobro, `orderMarkFailed`, `orderUnmarkFailed` y `orderChanged` hablan del cobro; `kind` es `ProjectCharge`.

Desviaciones del contrato aprobado:

- **D-1. `GET …/electronic-invoice`.** Motivo: sin ella, al recargar la pantalla no se sabe que hay una factura por confirmar, rechazada o sin marcar, ni qué botones ofrecer. Los pedidos tienen la suya. Responde `null` y no 404 cuando no hay factura, para distinguirlo de un cobro inexistente.
- **D-2. `issue` no lleva cuerpo y responde 200.** Motivo: los pedidos no tienen esa ruta (es la tanda, 202) y su `payments` elige por comprobante. La forma de pago es la que muestra la vista previa.
- **D-3. `resolve` sin `kind`, y `number` de hasta 40.** Motivo: un cobro tiene una sola factura, y 40 es el tope de `ProjectCharge.InvoiceNumber`; con los 50 de un pedido, la marca fallaría siempre.
- **D-4. `annulment` devuelve una factura y no una lista;** `stamp` no lleva `kind` y `pdf` no lleva el id. El mismo motivo.
- **D-5. `Void` e `Invoice` dejan de ofrecerse** en `allowedActions` con una factura vigente. No cambia la forma; el frontend ya lee la lista.

### 2.13 Seguridad

Dos permisos en la política y otra vez en los handlers: el de emitir en `InvoiceSupport.AuthorizeAsync` y el de cobros en Projects. Todo repositorio recibe `tenantId`. Otra empresa, o uno solo de los permisos, es 403; el 404 de proyecto o cobro sólo lo ve quien ya pasó los dos.
`request_json` nunca sale en un DTO ni en un log, y la foto no se imprime. Los logs de una marca fallida llevan sólo el tipo de la excepción.

### 2.14 Base de datos, concurrencia y despliegue

- **Sin migración.** Columnas, índice y `CHECK` son de la 675 y la 635.
- **Dos réplicas** (CA-1): el candado hace fila; la segunda ve la `Pending` con su reclamo y la devuelve. El índice único queda de red (409).
- **Costo aceptado,** el mismo de los pedidos: crear el cliente, sellar y consultar la anulación ocurren con el candado tomado. Otra acción sobre **ese** cobro espera, con el plazo de comando de Npgsql.
- **Servidores viejos y nuevos a la vez.** La 675 tiene que estar en todos. Uno con la 675 y sin ésta no conoce el candado ni pregunta por la factura vigente: mientras dura el despliegue puede anular o facturar a mano un cobro con una factura en camino. El resultado es `orderMarkFailed` a la vista,
  sin segunda factura legal; se corrige quitando la factura a mano o anulando la electrónica. Se acepta por la ventana corta.
- **Volver atrás.** Después de la primera factura de un cobro no se vuelve a una imagen anterior a la 675 (ya está en el README).

### 2.15 Decisiones tomadas

- Decisión tomada: un candado común a los dos módulos; alternativa: sólo la consulta, como en los pedidos, que deja la carrera; se deshace con: quitar dos llamadas y volver a un guardado simple.
- Decisión tomada: la anulación de un cobro pagado se rechaza antes de consultar al proveedor; alternativa: anular y quitar también el pago, que borraría un dato que alguien escribió; se deshace con: quitar `EnsureCanReleaseInvoiceAsync`.
- Decisión tomada: marcar no mira la prefactura ni la orden; alternativa: exigirlas, que esconde una factura que ya existe; se deshace con: pasarle el gate.
- Decisión tomada: emitir es síncrono; alternativa: una tanda de uno, que está fuera de la rebanada; se deshace con: encolar desde el mismo handler.
- Decisión tomada: los nombres `order…` del `InvoiceDto` se conservan; alternativa: un DTO propio, que duplica 24 campos; se deshace con: un DTO nuevo para estas rutas.
- Decisión tomada: `PendingForProjectCharge` se usa y no se borra, como pide el comentario heredado de la 683.

### 2.16 Alternativas descartadas

- Camino corto: pasar los cobros por las tandas y por `IssueInvoiceHandler` con un `if`. Mezcla dos orígenes y abre la puerta a cobros en tanda.
- Camino corto: copiar los handlers de los pedidos. La clasificación de un envío sin respuesta quedaría en dos sitios.
- Un evento del outbox que marque el cobro. Deja un rato la factura creada y el cobro cobrable, y pide un consumidor nuevo para algo que la misma petición ya sabe.
- Un estado «facturando» en `ProjectCharge`. Copia en Projects lo que sabe la fila de la factura, y las dos copias se separan cuando algo falla.
- Leer `invoicing.invoices` por SQL desde Projects. Renombrar una columna compilaría y rompería.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Emitir, retomar y registrar | `I.Application/Invoices/IssueInvoice.cs` |
| Sellar, resolver, anular y PDF | `StampInvoice.cs`, `ResolveInvoice.cs`, `ConfirmInvoiceAnnulment.cs` y `GetInvoicePdf.cs`, en la misma carpeta |
| Rutas y cuerpo | `I.Api/ElectronicInvoiceEndpoints.cs` y `I.Api/ProjectChargeInvoiceEndpoints.cs` |
| Excepción 422 con `details` | `InvoiceNotReadyException` en `I.Application/Invoices/InvoiceExceptions.cs` |
| Candado común de dos módulos | `BB.Infrastructure/InvoicingAssignmentLock.cs` y `HoldCompanyAssignmentAsync` en `I.Infrastructure/Persistence/InvoicingUnitOfWork.cs` |
| Marcar y soltar con un reintento | `src/Modules/Quotations/Modules.Quotations.Application/ExternalOrderInvoicingService.cs` |
| Consulta de la factura vigente con módulos apagados | `B/InvoicingOpenInvoiceCheck.cs` |
| Regla con gate que lee el composer | `CanInvoice(gate)` en `P.Domain/ProjectCharge.cs` y `ActionsOf` en `P.Application/ProjectChargeComposer.cs` |
| Escritura con transacción en el escritor de cobros | `GeneratePreInvoiceAsync` en `P.Application/ProjectCharges.cs` |
| Pruebas de carrera y de «sin respuesta» | `TwoConcurrentIssuesCreateOneInvoice` y `ATimeoutLeavesItPendingAndTheRetrySendsTheSameBytesAndKey` en `TSiigo.IntegrationTests/SiigoInvoiceApiTests.cs` |
| Siembra | `TInvoicing.IntegrationTests/InvoicingProjectSeed.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: doble capa y 403; auditoría en la misma transacción; validador para el texto libre; errores centralizados; TDD con evidencia; ningún secreto impreso.
- `.claude/rules/invoicing.md`: el registro es de un documento legal; el HTTP de preparar, sellar y anular va dentro del candado; la asignación se toma compartida antes de leerla; la lista de estados vigentes; Invoicing no nombra a un proveedor.
- `.claude/rules/siigo.md`: `send_to_dian` nunca se prende en una prueba; los modos de preparación; los códigos nuevos llevan gemelo.
- `.claude/rules/projects.md`: lo que impide facturar sale de `InvoiceBlockers`; las `Can…` deciden y el composer nombra; un anticipo en uso no se suelta.
- `.claude/rules/sql-entre-modulos.md`: el informe lee `invoice_issued_on` y `status` por nombre; aquí no se agrega SQL.
- `.claude/rules/build-y-despliegue.md` y `.claude/rules/pruebas-y-entorno-local.md`: convivencia en el despliegue; integración filtrada por nombre.

## 5. Archivos

**BuildingBlocks**

- `BB.Infrastructure/ProjectChargeInvoiceLock.cs` (nuevo).

**Projects**

- `P.Domain/ProjectCharge.cs`: `MarkInvoicedElectronically`, `ReleaseElectronicInvoice`, `CanVoid(gate)`, `Void` y `InvoiceBlockers`. `P.Domain/ProjectInvoiceGate.cs`: el conjunto nuevo.
- `P.Application/IProjectChargeElectronicInvoicing.cs` y `ProjectChargeElectronicInvoicing.cs` (nuevos).
- `P.Application/ProjectsPorts.cs`: `IProjectChargeElectronicInvoices` y `LockChargeInvoicingAsync`.
- `P.Application/ProjectInvoiceGateReader.cs`: recibe los ids. `ProjectCharges.cs`: `VoidChargeAsync` y `SetInvoiceAsync` con transacción. `ProjectChargeComposer.cs` y `ProjectChargeInvoicing.cs`: el gate nuevo.
- `P.Infrastructure/Persistence/ProjectsUnitOfWork.cs`: el candado. `ProjectsDbContext.cs`: se quita `Ignore(CanVoid)`, que ya no es propiedad.

**Invoicing**

- `I.Application/Invoices/InvoiceSender.cs`, `InvoiceTaxSubmission.cs` e `InvoiceAnnulmentCheck.cs` (nuevos).
- `I.Application/Invoices/IssueInvoice.cs`, `StampInvoice.cs`, `ConfirmInvoiceAnnulment.cs`, `GetInvoicePdf.cs`, `InvoiceOrderMark.cs`, `InvoiceSavedRead.cs` e `InvoiceSupport.cs`: usan lo extraído. `InvoiceDto.cs`: sólo la documentación. `InvoiceExceptions.cs`: la excepción nueva.
- `I.Application/ProjectCharges/IssueProjectChargeInvoice.cs`, `GetProjectChargeInvoice.cs`, `StampProjectChargeInvoice.cs`, `ResolveProjectChargeInvoice.cs`, `ConfirmProjectChargeInvoiceAnnulment.cs`, `GetProjectChargeInvoicePdf.cs` y `ProjectChargeInvoiceView.cs` (nuevos).
- `I.Application/InvoicingPorts.cs`: métodos de `IInvoicingProjectCharges`, `LockProjectChargeAsync`, `ListByProjectChargeAsync` y `ListLiveProjectChargeIdsAsync`. `InvoicingProviderContracts.cs`: `Mode`. `ProjectCharges/ProjectChargeInvoiceReader.cs`: pide `Preview`.
- `I.Infrastructure/Persistence/InvoicingUnitOfWork.cs` e `InvoiceRepository.cs`.
- `I.Api/ProjectChargeInvoiceEndpoints.cs`: las seis rutas.

**Siigo**

- `G.Application/Invoicing/SiigoInvoicingOperations.cs`: `IssueProjectCharge` y el modo en `PrepareProjectChargeAsync`.

**Bootstrapper**

- `InvoicingProjectCharges.cs`: los métodos nuevos. `ProjectChargeElectronicInvoices.cs` (nuevo). `SiigoInvoicingProvider.cs`: el modo.
- `Registration/ProjectsRegistration.cs` e `InvoicingRegistration.cs`: puertos, servicios, handlers y validador.

**Pruebas**

- `TB/ProjectChargeInvoiceLockTests.cs` (nuevo) y `TB/InvoicingProjectChargesTests.cs`.
- `TProjects.UnitTests/ProjectChargeElectronicInvoiceTests.cs` y `ProjectChargeElectronicInvoicingTests.cs` (nuevos); `ProjectChargeInvoiceBlockersTests.cs`, `ProjectChargesHandlerTests.cs`, `ProjectChargeInvoicePaymentHandlerTests.cs`, `ProjectChargeInvoicingTests.cs` y `ProjectsTestDoubles.cs`. Las que llaman `Void`, `CanVoid` o construyen el gate sólo cambian la llamada.
- `TProjects.IntegrationTests`: las que construyen `ProjectInvoiceGate` o llaman `Void`, sólo la llamada.
- `TInvoicing.UnitTests/InvoiceSenderTests.cs`, `IssueProjectChargeInvoiceHandlerTests.cs` y `ProjectChargeInvoiceActionsHandlerTests.cs` (nuevos); los dobles compartidos.
- `TInvoicing.IntegrationTests/ProjectChargeElectronicInvoiceApiTests.cs` (nuevo), `ProjectChargeInvoicePreviewApiTests.cs`, `InvoicingProjectSeed.cs` y `FakeInvoicingProvider.cs`.
- `TSiigo.UnitTests/SiigoInvoicingOperationsTests.cs`.
- `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportProjectApiTests.cs`.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: las líneas citadas de `ProjectCharges.cs`, que se corren. No hay worker nuevo.

**Documentos**

- `docs/glosario.md`: **Facturación electrónica**.
- `README.md`: las seis rutas y sus errores; se corrige «Todavía ninguna ruta crea la de un cobro» y «Todavía no se emite (677)»; en Proyectos, qué bloquea una factura vigente y que un cobro pagado no se suelta.
- `.claude/rules/invoicing.md`: el candado del cobro y su orden; la lista de estados vigentes está en un lugar más; `InvoiceSender` como único camino; `paths` suma `src/Bootstrapper/ProjectChargeElectronicInvoices.cs`.
- `.claude/rules/projects.md`: el gate trae la factura vigente; anular y facturar a mano toman el candado; marcar no mira el gate. `.claude/rules/siigo.md`: `IssueProjectCharge`.

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo. Si el rojo es de compilación, basta la salida del build. Las cifras son literales hechos a mano. Ninguna prueba llama a un Siigo real ni prende `send_to_dian`.

### Bloque 1 — Proyectos

**Paso 1. El agregado (CA-2, CA-3).** `ProjectChargeElectronicInvoiceTests`:

- `ACreatedInvoiceLeavesTheChargeInvoiced`: `FV-1-123` del 2026-12-23 → `Invoiced`, `Electronic`; repetirla devuelve `false` y no sube `Version`.
- `TheMarkDoesNotAskForThePreInvoiceNorTheOrder`. `AVoidedOrManuallyInvoicedChargeIsNotMarked`: `not_confirmed` e `invoiced`.
- `ReleasingLeavesItBillableWithItsReason`: `Confirmed`, sin número, con el motivo; se puede volver a marcar con otro número.
- `APaidChargeIsNotReleased`: `projects.charge.paid`. `AnotherNumberReleasesNothing`: `false`.

`ProjectChargeInvoiceBlockersTests.ALiveElectronicInvoiceIsToldFirst`: con prefactura exigida, `invoice_electronic` y `pre_invoice_not_accepted`. `ALiveElectronicInvoiceStopsVoidingAndTheManualInvoice`: `Void` y `SetInvoice` son 422 `invoice_electronic`, sin tocar nada.

**Paso 2. El gate y el candado (CA-3).**

- `ProjectChargeInvoiceLockTests`: la clave literal de un par de ids, y que cambia con la empresa y con el cobro.
- `ProjectChargesHandlerTests.VoidingAsksForTheLiveInvoiceAfterTheLock` y `ProjectChargeInvoicePaymentHandlerTests.TheManualInvoiceAsksAfterTheLock`: el doble agrega la factura vigente **al tomar el candado**; el resultado es 422 y no se guarda nada.
- `TheActionsOfAChargeWithALiveInvoiceDoNotOfferVoidNorInvoice`.
- Las pruebas de hoy de anular (soltar horas, prefactura) y de la factura a mano siguen en verde.

**Paso 3. El puerto para Facturación (CA-2).** `ProjectChargeElectronicInvoicingTests`:

- `WithoutTheBillingPermissionItIsDenied`, y los 404 de proyecto y de cobro.
- `TheDateIsTheDayOfTheCompany`: `2026-12-24T03:00Z` en Bogotá → 2026-12-23.
- `ALostVersionIsRetriedOnce`: el primer guardado choca, el segundo marca, con una sola auditoría.
- `ReleasingAuditsAndRepeatingDoesNot`.

### Bloque 2 — Facturación electrónica

**Paso 4. Extraer lo común.** `InvoiceSenderTests`: `Created`, `Rejected`, `NoAnswer` que pudo salir y que no, y `APaymentsRejectionIsResentOnceWithTheAdjustment` (dos envíos, dos claves; si la segunda no contesta, por confirmar).
`IssueInvoiceHandlerTests`, `StampInvoiceHandlerTests`, `IssueInvoiceProviderPinningTests` y las demás de pedidos siguen en verde sin cambiar lo que afirman.

**Paso 5. Emitir (CA-1, CA-5, CA-7, CA-8).** `IssueProjectChargeInvoiceHandlerTests`, con un proveedor programado:

- `TheSnapshotOfThePreviewIsTheOneThatIsSent`: una lectura del cobro; la misma foto en las dos preparaciones; la fila guarda la versión y sale con `PendingForProjectCharge`.
- `WithoutAnOrderInForceNothingIsPrepared`: 422 `projects.charge.purchase_order_required` con `details.missing`; ni proveedor ni fila. `EverythingThatBlocksIsListed`: prefactura y orden, código de la primera.
- `ADifferenceOfOneCentStopsBeforeWritingInTheProvider`: `totals_mismatch`; ninguna preparación en modo `Issue`.
- `WhatIsMissingKeepsItsCode` (`[Theory]`): cada fila de §2.8.
- `AnUnansweredInvoiceWaitsForAPerson`: por confirmar, un solo envío, cobro sin marcar. `RepeatingSendsTheSameBytesAndKey`.
- `AnInvoiceBeingSentIsReturnedAsItIs`. `ACreatedInvoiceIsOnlyMarkedAgain`: sin proveedor.
- `AMarkThatFailsDoesNotFailTheRequest`: `orderMarkFailed`, fila `Created`.
- `ClosingTheTabDoesNotLoseTheAnswer`: el token se cancela durante el envío y la fila queda `Created`.
- `AChargeThatChangedMeanwhileIsFlagged`: `orderChanged`.

**Paso 6. Las demás acciones (CA-2).** `ProjectChargeInvoiceActionsHandlerTests`:

- `StampingAcceptedKeepsTheCufe`, `StampingWithoutAnswerChangesNothing` (503).
- `ItExistsMarksTheCharge`, `ItDoesNotExistLeavesItBillable`, `TooEarlyIsRejected`, y `ANumberOver40IsAFieldError`.
- `InvoicingProjectChargesTests.TheNumberLimitIsTheOneOfTheCharge`, en Bootstrapper: el tope del validador es `ProjectCharge.InvoiceNumberMaxLength`. Invoicing no ve esa constante.
- `AConfirmedAnnulmentReleasesTheCharge`; `NotAnnulledChangesNothing`; `APaidChargeIsRejectedBeforeAskingTheProvider`; `AReleaseThatFailsIsRetriedAlone`.
- `ThePdfIsTheOneOfTheCurrentInvoice`. `ARejectedInvoiceIsStillShown` y `WithoutInvoiceItIsNull`.
- `EveryActionAsksForBothPermissions` (`[Theory]`, las seis).

### Bloque 3 — Siigo, rutas y documentos

**Paso 7. Siigo (CA-6).** `SiigoInvoicingOperationsTests`:

- `IssuingAProjectChargeCreatesTheCustomerAndLeavesTheInboxAlone`: también con una ciudad del exterior sin vincular.
- `TheMailOfAChargeFollowsTheSetting` (`[Theory]`): `mail.send` `true` y `false`.

**Paso 8. De punta a punta.** `ProjectChargeElectronicInvoiceApiTests`, contra Postgres y con `FakeSiigoApi`:

- `IssuingCreatesTheInvoiceOfThePreview` (CA-2, CA-5, CA-6): el cobro sembrado de la 676. El cuerpo que recibe Siigo tiene pagos por 1.594.266,67 y las líneas de `preview`; el cobro queda `Invoiced`, `Electronic`, con el número; `GET` devuelve la misma factura.
- `TwoClicksCreateOneInvoice` (CA-1): dos peticiones a la vez con el envío demorado; una llamada, una fila.
- `VoidingAndIssuingAtOnceNeverLeaveBoth` (CA-3): anular mientras se emite; o el cobro queda anulado sin factura, o facturado y la anulación responde 422.
- `AnUnconfirmedInvoiceBlocksTheCharge` (CA-3, CA-8): el envío vence → `awaitingConfirmation`; anular el cobro y `PUT` de la factura a mano, 422 `projects.charge.invoice_electronic`; `allowedActions` sin `Void` ni `Invoice`; repetir manda los mismos bytes y clave.
- `WithoutAnOrderInForceItIsNotIssued` (CA-7): 422 y `FakeSiigoApi` sin llamadas.
- `AConfirmedAnnulmentLeavesItBillable` (CA-2): vuelve a `Confirmed` y una segunda emisión crea otra factura.
- `TheManualRoutesDoNotTouchIt`: quitar y corregir a mano, 422 `invoice_electronic`.
- `WithOnlyOneOfTheTwoPermissionsItIs403`: las seis rutas, con uno, con el otro y desde otra empresa.
- `WithTheModuleOffALiveInvoiceDoesNotBlock`.
- `ThePdfComesFromTheProvider`.

`OrdersReportProjectApiTests.AnElectronicInvoiceIsOneSale` (CA-4): facturado así, una fila en la fecha de la factura; pagarlo no la duplica; anulada, sale.

Siguen en verde: `ProjectChargeInvoicePreviewApiTests`, `ElectronicInvoicesApiTests`, `ElectronicInvoicesParityApiTests`, `SecondProviderInvoicingTests` e `InvoicingConcurrencyApiTests`.

**Paso 9. Documentos.** Glosario, `README.md` y las tres reglas. Se comprueba con las pruebas de capas, `PermissionPolicyCoverageTests`, `CompositionRootTests`, `SiigoLegacyCodesTests` y `MultiReplicaInventoryTests`; el gate lo corre la sesión que cierra la rama.

| Criterio | Prueba principal | Pasos |
| --- | --- | --- |
| CA-1 | `TwoClicksCreateOneInvoice` | 5, 8 |
| CA-2 | `IssuingCreatesTheInvoiceOfThePreview`, `AConfirmedAnnulmentLeavesItBillable` | 1, 3, 6, 8 |
| CA-3 | `AnUnconfirmedInvoiceBlocksTheCharge`, `VoidingAndIssuingAtOnceNeverLeaveBoth` | 1, 2, 8 |
| CA-4 | `AnElectronicInvoiceIsOneSale` | 8 |
| CA-5 | `TheSnapshotOfThePreviewIsTheOneThatIsSent`, `IssuingCreatesTheInvoiceOfThePreview` | 5, 8 |
| CA-6 | `TheMailOfAChargeFollowsTheSetting` | 7, 8 |
| CA-7 | `WithoutAnOrderInForceItIsNotIssued` | 5, 8 |
| CA-8 | `AnUnansweredInvoiceWaitsForAPerson`, `AnUnconfirmedInvoiceBlocksTheCharge` | 4, 5, 8 |

## 7. Atajos prohibidos

- Copiar en los handlers del cobro el envío, el reenvío ajustado, el sellado o la consulta de la anulación.
- Mandar al proveedor antes de confirmar la fila `Pending`, o dentro de la transacción.
- Reintentar solo un envío sin respuesta, o darle otra clave.
- Preguntar por la factura vigente antes del candado, o fuera de `ProjectInvoiceGate`.
- Anular o facturar a mano sin tomar el candado «porque el índice único protege»: el índice no ve el cobro.
- Marcar el cobro con `SetInvoice`, o escribir `project_charges` desde Invoicing o Bootstrapper.
- Fallar la petición porque el cobro no se pudo marcar, o callarlo.
- Leer el cobro otra vez entre comparar el total y armar la factura.
- Escribir un código `projects.*` o el permiso de cobros en Invoicing, o nombrar a Siigo allí.
- Dejar un permiso sólo en la política o sólo en el handler, o un 404 para otra empresa.
- Usar `SiigoPreparationMode.Issue` con un cobro.
- Abrir `InvoiceSupport.IsKind` a `ProjectCharge`.
- Un valor por defecto en `LiveElectronicInvoices` o en `Mode` para no tocar las pruebas.
- Cambiar lo que afirma una prueba de los pedidos.
- Probar contra un Siigo real o con `send_to_dian` prendido.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- Los nombres de los ayudantes privados, y si lo extraído son clases registradas o estáticas, mientras haya un solo camino.
- Si `ReleaseElectronicInvoice` y la comprobación de «se puede soltar» comparten una propiedad `Can…`.
- La forma de `ProjectChargeInvoiceView` y dónde vive el cuerpo de `resolve`.
- Los textos en inglés de las excepciones y el nombre del archivo del PDF cuando no hay número.
- Cómo se provoca la carrera del paso 8, mientras no dependa de una espera fija para dar verde.

Límites sin probar contra un Siigo real, heredados de la 676: el largo máximo de la descripción de un ítem y dos líneas del mismo producto. Si Siigo los rechaza, la factura queda `Rejected` con su motivo y el cobro sigue cobrable. En un cliente del exterior con la ciudad sin vincular sale el
faltante, pero el operador no recibe aviso. Si la medianoche de la empresa cae entre armar la petición y guardar la fila, `invoice_issued_on` y la fecha del documento pueden diferir un día.

Risk: alto. Emite documentos legales y toca el camino de envío de los pedidos. Lo mitigan la clave guardada antes de salir, el candado común, el índice único, la comparación exacta antes de escribir en el proveedor y que las pruebas de los pedidos siguen sin cambiar lo que afirman.
