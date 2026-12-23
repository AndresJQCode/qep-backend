# Eliminar un pedido sin consecuencias (`DELETE /orders/{orderId}`)

Tarjeta 606 (Trello, `[backend]`). Rebanada 2 de 3. Rama `feature/order-delete-606`, parte de `develop` `74e9e2fd4`.
Habilita la tarjeta frontend <https://trello.com/c/rZVgKaxB> (607).

Sigue el diseño de la 604, `docs/superpowers/specs/2026-12-22-quotation-delete-604-design.md`, ya en `develop`. Lo que ese spec decidió
se cita como «604 § x» y no se vuelve a argumentar.

Risk: medio. Una lectura que olvide el filtro muestra un pedido eliminado, y una reserva o una guía que se escape queda apuntando a un
pedido que nadie ve. Lo mitigan la tabla de lectores de § 2.6, las guardas de § 2.3 y una prueba por cada una.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> Qué y por qué: Permitir eliminar un pedido que aún no tiene consecuencias (sin factura, pago ni preparación), con borrado lógico y
> auditoría, y avisar a Pipeline para que quite su foto. Necesidad: https://trello.com/c/0hGXUt9w. Rebanada 2 de 3. Prototipo: ninguno.
> Necesidad: https://trello.com/c/0hGXUt9w. Evidencia: API (decide tú con los criterios; es API).
>
> Contrato aprobado por el owner (2026-12-21), bajo /api/v1/tenants/{tenantId}:
>
> - Ruta (propuesto): DELETE /orders/{orderId} con OrdersPermissions.OrderManage e If-Match (428 sin él, 412 con versión vieja). Responde 204.
> - Errores: 409 quotations.order.not_deletable (propuesto) si el pedido no está Open, si su Source es Shopify, o si tiene factura
>   (InvoicedAt), pago registrado o está preparado (OrderFulfillmentStatus.Prepared). 403 sin permiso o de otro tenant, nunca 404.
> - Efecto: borrado lógico (columna nueva de solo agregado; el Up no borra datos), auditoría atómica en la misma transacción y evento
>   quotations.order.deleted.v1; Pipeline quita la foto del pedido en pipeline.deal_orders. El payload es contrato de los dos lados (regla
>   de quotations-pos-catalog.md).
> - Nota para el spec: verificar si un pedido Open sin preparar puede tener guía de Coordinadora o reserva de inventario (WMS); si es así,
>   es otro motivo del 409 y se agrega aquí.
> - No cambia: anular pedidos (OrderCancel), archivar, y las lecturas existentes, que no muestran los eliminados.
>
> Términos: ninguno.
>
> Criterios de aceptación: (1) Pedido Open de origen Quotation o Manual, sin factura, pago ni preparación → 204 y deja de aparecer en la
> lista. (2) Shopify, facturado, pagado, preparado, archivado o anulado → 409 quotations.order.not_deletable. (3) Sin permiso u otro tenant
> → 403. (4) Sin If-Match 428; versión vieja 412. (5) Pipeline quita el pedido de su negocio tras el evento. (6) Auditoría en la misma
> transacción. (7) La migración sólo agrega la columna y no borra datos.
>
> Fuera: eliminar cotizaciones (604), unidades mínimas en 0 (608). Habilita: https://trello.com/c/rZVgKaxB (frontend 607).

Los criterios de la tarjeta se citan en § 6 como **CA-1** a **CA-7**, con su mismo número. La nota del contrato y sus «no cambia» agregan:

- **CA-8** Un pedido con guía viva de Coordinadora, ya entregado a la bodega (`HandedToOutbound`) o con factura electrónica en curso responde el
  mismo 409. Uno con sólo una reserva abierta del WMS sí se elimina, y el evento libera la reserva (DP-2).
- **CA-9** Ninguna lista, lectura, exporte, informe, búsqueda ni conteo muestra los eliminados (tabla de § 2.6).
- **CA-10** Anular y archivar se comportan igual que hoy.

Prototipo: ninguno
Necesidad: https://trello.com/c/0hGXUt9w
Evidencia: API

### Decisiones de producto (respondidas)

El owner respondió «aprobado» en la tarjeta el 2026-12-22: valen las tres recomendaciones. **DP-1:** 409 para `Store` y `Wholesale`. **DP-2:**
la reserva simple del WMS **no** bloquea; sólo bloquea el pedido que ya está en manos de la bodega (`HandedToOutbound`), y el evento libera la
reserva. **DP-3:** no se tocan la cotización de origen ni el negocio. La tabla queda como registro de lo que se preguntó.

| Id | Qué falta decidir | Lo que hace este spec | Si el owner elige otra |
| --- | --- | --- | --- |
| **DP-1** | Los orígenes `Store` y `Wholesale`: el 409 sólo nombra Shopify, y el criterio 1 sólo permite `Quotation` y `Manual` | 409 para los dos. El comprador de la tienda y el distribuidor ya ven ese pedido desde su lado; anular sí les avisa | Cambia la condición de origen en `Order.CanBeDeleted`; hay que revisar además las filas «clave externa» y «comprador» de § 2.6, y `Wholesale` necesita avisar a Compras |
| **DP-2** | Con `wms` prendido, **todo** pedido con un producto físico que maneja inventario queda reservado segundos después de crearse. Seguir la nota al pie de la letra deja esos pedidos sin poder eliminarse | Bloquea sólo `HandedToOutbound`; el evento libera la reserva simple (§ 2.5) | Respondida: es lo aprobado |
| **DP-3** | Qué pasa con lo que el pedido ya había movido: la cotización de origen y el negocio ganado | Nada. La cotización sigue `Converted`, sin pedido y sin poder convertirse otra vez; el negocio sigue en `Ganado` con su monto. Anular, en cambio, anula la cotización y reabre el negocio | Son dos cambios aparte: llamar `OriginQuotationVoiding` (con otro texto de historial) o devolver la cotización a `Sent`, y `ReopenAsync` en el aplicador |

## 2. Diseño

### 2.1 Lo verificado en el código

| Del contrato | En el código |
| --- | --- |
| `OrdersPermissions.OrderManage` | `quotations.order.manage`, con su política ya registrada |
| «Open» | `OrderStatus.Open`; los otros son `Archived` y `Cancelled`: con «no Open» quedan cubiertos archivado y anulado |
| `Source` | `OrderSource`: `Quotation`, `Manual`, `Shopify`, `Store`, `Wholesale` (ver DP-1) |
| `InvoicedAt` | `Order.InvoicedAt`, leído por `Order.IsInvoiced` |
| «pago registrado» | No hay un campo con ese nombre. Es `PaymentStatus != PaymentPending` **o** algún comprobante en `PaymentProofs`: un comprobante puede existir con el pago aún en `PaymentPending`. Es la lectura que ya hace `Order.CanBeCancelledByBuyer` |
| Preparado | `OrderFulfillmentStatus.Prepared`, leído por `Order.IsPrepared` |
| Guía de Coordinadora | **Sí puede haberla:** `CoordinadoraGuideBuilder` sólo rechaza el pedido anulado, no exige prepararlo. La guía viva es `CoordinadoraShipment.IsLive` (`Pending`, `Created`, `Unknown`) |
| Reserva de inventario | **Sí puede haberla:** `DocumentStockMachine` reserva con `quotations.order.created.v1`, y una regla `Auto` puede además pasar el pedido a la bodega (`HandedToOutbound`) |
| Foto en `pipeline.deal_orders` | Sólo la tienen los pedidos **sin** cotización. El que nació de una cotización está en `pipeline.deal_quotations.order_id` (D-4) |

### 2.2 Piezas

| Pieza | Capa | Patrón del repo | Nombre |
| --- | --- | --- | --- |
| Ruta | `Modules.Quotations.Api` | minimal API del grupo `Orders` | `MapDelete("/{orderId:guid}", DeleteOrderAsync)` |
| Caso de uso | `Modules.Quotations.Application` | CQ propio (`ICommand<bool>`) | `DeleteOrderCommand`, `DeleteOrderHandler` |
| Regla y mutación | `Modules.Quotations.Domain` | agregado con versión | `Order.DeletedAt`, `CanBeDeleted`, `Delete(DateTimeOffset)` |
| Lo que sólo saben otros módulos | puerto en Application, adaptador en Bootstrapper | como `IExternalInvoiceStatus` | `IOrderDeletionBlockers`, `OrderDeletionBlockers` |
| Columna | `Modules.Quotations.Infrastructure` | migración aditiva | `quotations.orders.deleted_at`, `AddOrderDeletedAt` |
| Auditoría atómica | puerto y adaptador **de la 604** | recorder propio sobre `audit.entries` | `IQuotationAuditRecorder.Record` |
| Evento | puerto existente | outbox transaccional | `IQuotationLifecycleEventPublisher.PublishOrderDeleted` |
| Consumo en Pipeline | `Modules.Pipeline.*` | reclamo del outbox con inbox | `OrderDeletedFact`, `TryReadOrderDeleted`, `ApplyOrderDeletedAsync` |
| Consumo en el WMS | `Modules.Wms.Application` | tabla de eventos del inventario básico | una fila en `InventoryEventPayloads` |

No hay permiso, política, worker, singleton, módulo ni referencia entre proyectos nueva: `MultiReplicaInventory`, los lock files y
`tests/ArchitectureTests/` no cambian. La referencia de Quotations a Audit la agregó la 604. El handler y el adaptador se registran a mano en
`QuotationsRegistration.cs`; si faltan, compila y la ruta responde 500.

### 2.3 El caso de uso, en orden

1. El endpoint exige la política y lee `If-Match` con `QuotationsPreconditions.RequireVersion` (428).
2. `QuotationsAuthorization.EnsureAuthorized` con `OrderManage` revalida tenant y permiso (403), antes de tocar el repositorio.
3. `IOrderRepository.FindByIdAsync` y `OrderNotFound.ById` si no está en este tenant o ya se eliminó (D-3).
4. 409 `quotations.order.not_deletable` (`ResourceConflictException`) si `!order.CanBeDeleted`, si
   `IExternalInvoiceStatus.HasOpenInvoiceAsync` o si `IOrderDeletionBlockers.AnyAsync`. Los dos puertos se preguntan sólo cuando el agregado ya dijo
   que sí.
5. `order.Version != ExpectedVersion`: `RequestConcurrencyException` `concurrency.conflict` (412), después del 409, como la 604.
6. `order.Delete(now)`, `auditRecorder.Record(..., "quotation.order.deleted", order.Id, now)`, `lifecycleEvents.PublishOrderDeleted(order, now)` y
   **un solo** `SaveChangesAsync`. El endpoint responde `Results.NoContent()`.

`CanBeDeleted` es: `Source` es `Quotation` o `Manual`, `DeletedAt is null` y el pedido está intacto. «Intacto» es la condición que hoy tiene
`CanBeCancelledByBuyer` (abierto, `PaymentPending`, sin comprobantes, sin preparar y sin facturar): se extrae a una propiedad privada y la usan las
dos, para que no haya dos copias de la regla. `CanBeCancelledByBuyer` no cambia de resultado.

`Delete` escribe `DeletedAt` y `UpdatedAt` y sube `Version`. No cambia `Status`. `Order` no tiene `UpdatedBy`: quién lo eliminó lo dice la auditoría.
Si `CanBeDeleted` es falso lanza `InvalidOperationException`: es la red del agregado.

**`OrderDeletionBlockers`** (Bootstrapper) responde `true` con una guía viva o con el pedido en manos de la bodega:

- Coordinadora: `CoordinadoraDbContext.Set<CoordinadoraShipment>()` con ese tenant y pedido y estado `Pending`, `Created` o `Unknown`. `IsLive`
  no está mapeado, así que los tres estados se escriben en la consulta.
- WMS: una fila de `DocumentStockStates` de ese pedido en `HandedToOutbound`. Una reserva abierta sola no bloquea (DP-2).

Va con EF tipado, como `AiOrderStatusReader`: los dos contextos son públicos y un renombre rompe la compilación, no la ejecución. **No mira si el
módulo está prendido:** la guía existe en Coordinadora y la salida en la base aunque el módulo se apague, y negar el borrado es el lado
seguro porque anular sigue disponible.

**Carreras.** `Version` es token de concurrencia: editar, pagar, preparar, facturar, anular o archivar a la vez deja un solo ganador, y el otro
recibe 412 sin auditoría ni evento. Lo de otros módulos no sube esa versión: la reserva, llegue antes o después, la libera § 2.5; la guía o la factura
que nazcan entre la consulta y el guardado quedan como un límite aceptado (D-6).

### 2.4 Migración

`AddOrderDeletedAt`: un solo `AddColumn`, `deleted_at timestamp with time zone NULL` en `quotations.orders`. Sin default, relleno, `UPDATE`,
`DROP` ni índice. El `Down` quita la columna.

- **Es aditiva** (expand/contract): el código viejo no conoce la columna y la deja en `NULL`.
- **Mientras convivan pods viejos y nuevos**, uno viejo muestra y deja editar un eliminado, y lo mismo pasa si se vuelve a una versión anterior. No se
  pierde ningún dato. El botón sale después, con la 607. Un worker viejo de Pipeline o del WMS no reclama el evento nuevo: lo toma uno nuevo.
- `IX_orders_tenant_number` no cambia: el número queda gastado. `IX_orders_quotation` tampoco: la cotización sigue `Converted` (DP-3).
- Ningún `FromSql` lee la entidad `Order` (los `ExecuteSql` sobre `quotations.orders` no la materializan): no hay lista de columnas que ampliar.

### 2.5 Evento y consumidores

`quotations.order.deleted.v1`, correlación el id del pedido, camelCase:

```json
{ "tenantId": "…", "orderId": "…", "quotationId": null, "version": 4, "occurredAt": "…" }
```

`quotationId` es `null` en un pedido manual. `version` es la que dejó `Delete`: el WMS ordena y descarta con ella. No lleva número, cliente ni
total.

**Pipeline**, `ApplyOrderDeletedAsync`:

1. Sin el módulo `pipeline`, `false`: procesado sin efecto.
2. Sin `quotationId`: busca la foto en `deal_orders`. Sin foto no hace nada, lo que cubre el mensaje repetido. Con foto, la quita con
   `IDealOrderRepository.Remove` (nuevo); una foto suelta seguiría ofreciéndose en `ListUnlinkedByCustomerAsync`.
3. Con `quotationId`: `DealQuotation.ClearOrder(orderId, now)` (nuevo) deja `OrderId` y `OrderCancelledAt` en `null` sólo si el pedido vigente es
   ese. La foto de la cotización, su estado `Converted` y la principal no cambian.
4. Si había negocio enlazado, audita `pipeline.deal.order_unlinked` (constante nueva `PipelineAuditActions.OrderUnlinked`, pareja de
   `OrderLinked`).

El negocio no se borra, no cambia de etapa ni de monto y no se reabre (DP-3), igual que la 604 § 2.4. El evento se suma a la lista de
`QuotationEventsProcessor`. Pipeline no lleva migración.

**WMS.** El contrato sólo nombra a Pipeline, y este consumo se agrega para no dejar inventario apartado sin dueño (D-5): el WMS reserva por
evento, segundos después de crear el pedido, así que eliminarlo antes pasa el 409 y la reserva nacería después para un pedido que nadie ve. En
`InventoryEventPayloads.Events` se agrega `quotations.order.deleted.v1` como `InventoryEventKind.OrderCancelled`, sin líneas. La máquina ya hace lo
que falta: con la reserva abierta la libera, con el pedido en la bodega cancela su salida y, si llega antes que el `created`, su versión mayor
deja sin efecto al que llega tarde. No cambia `DocumentStockMachine`, `InventoryEventApplier` ni ningún `CHECK`.

### 2.6 Quién lee pedidos

Barrido hecho sobre `src/` por `.Orders`, `Set<Order>`, `QuotationsDbContext`, `IOrderRepository` y SQL crudo con `quotations.orders` o
`quotations.order_*`. El repositorio parte de una consulta privada única, `Live` (`dbContext.Orders.Where(o => o.DeletedAt == null)`), como
`QuotationRepository`.

**Excluyen los eliminados (cambian):**

| Lector | Qué alimenta |
| --- | --- |
| `OrderRepository.FindByIdAsync`, `FindUntrackedByIdAsync` | detalle, edición, estados, envío, PDF, facturación, guía de Coordinadora, `WmsOrderReader`, `WmsOrderPackedApplier` |
| `OrderRepository.FindByQuotationIdAsync`, `FindByQuotationIdsAsync` | `GET /quotations/{id}/order`, la lista de cotizaciones, el 409 de la 604 |
| `OrderRepository.Filtered` | lista, Excel (`AnyForExportAsync`, `ListForExportAsync`), conteo por aprobar, pedidos por preparar del WMS, copiloto |
| `OrderRepository.FindOrderNumbersAsync`, `FindIdsRequiringShippingAsync`, `CountByBrowserIpAsync` (la fila y sus pares) | datos de las filas de las listas |
| `OrderRepository.ListPaymentProofsForExportAsync`, `ListItemsForExportAsync`, `ListPartiesForExportAsync`, `ListHistoryAsync` | Excel e historial |
| `OrderRepository.SearchByBuyerAsync`, `FindByBuyerAsync` | la cuenta del comprador; hoy un pedido de la tienda no se elimina, pero usan `Live` para que no haya una excepción que recordar |
| `QuotationsTenantDataPurger.CountAsync` (`Orders`) | vista previa de eliminar empresa |
| `AiOrderStatusReader` (Bootstrapper, LINQ) | lo que el agente de IA le dice al cliente de sus pedidos |
| `OrdersReportSource.OrdersBranch` (Bootstrapper, SQL) | informe de pedidos y su resumen |
| `CatalogVariantUsageChecker.SalesLinesUsageSql` (Bootstrapper, SQL) | variante en uso |
| `CompanyUsageChecker.UsageSql` (Bootstrapper, SQL) | compañía en uso |
| `CustomerDeletionReferences.FindBlockersAsync` (Bootstrapper, SQL) | bloqueo de borrar cliente por pedidos |
| `CustomerMergeReferences.CountAsync` (Bootstrapper, SQL) | vista previa de la fusión |

**No cambian, y por qué:**

| Lector o escritor | Motivo |
| --- | --- |
| `OrderRepository.FindNumbersAndClientsAsync` (cambió con la tarjeta 719) | Sólo sirve para mostrar (historial de tandas, aviso de facturas abiertas y alta de la tanda), nunca para decidir si el pedido existe: un eliminado conserva su número y su cliente. Ver `2026-12-23-order-delete-edges-719-design.md` § 2.4 |
| `FindByExternalKeyAsync`, `CountBySourceSinceAsync`, `ClearBrowserIpAsync` | Idempotencia, tope diario y privacidad: tienen que ver todas las filas. Esos orígenes no se eliminan (DP-1); si un día se eliminan, así es como deben quedar |
| `ListByWholesaleBuyerAsync`, `WholesaleDistributorOrders` | Sólo `Wholesale`, que no se elimina; soltar o contar el vínculo necesita todas las filas |
| `LinkStoreOrdersByBillingEmailAsync` | Sólo `Store`, que no se elimina |
| `ListPaymentProofFilesInUseAsync`, el conteo `Payments` del purgador | Un eliminado no tiene comprobantes: el filtro sería código muerto |
| `MarginReportSource` | Sólo cuenta `FullPaymentReceived`; un eliminado no tiene pago |
| `CityCorrectionInsights` | Sus pedidos vienen de Shopify, que no se elimina |
| `CustomerMergeReferences.MoveAsync` | Mueve también los eliminados: ninguna fila queda apuntando a un cliente fusionado (604 § 2.5) |
| `QuotationsTenantDataPurger.PurgeAsync`, `QuotationUserReferenceProbe`, `OrderBrowserIpPurgeProcessor` | Purga y retención: la fila existe |
| `DeletedVariantLineStore.BackfillProductSnapshotsAsync` | Mantenimiento de escritura; nada de eso se muestra |
| `OrderNumberGenerator`, `ExportLoadSeeder` | No leen pedidos para mostrarlos |

### 2.7 Discrepancias entre el contrato y el código

- **D-1. Prefijo del código.** Los del pedido empiezan por `order.order.`; el contrato pide `quotations.order.not_deletable`, y se usa tal cual (604 D-1).
- **D-2. 409 y no 422.** Las transiciones del pedido rechazan con 422 (`QuotationsDomainException`). El contrato pide 409, así que lo lanza el handler,
  como `order.order.external_invoice_pending` en `CancelOrderHandler`.
- **D-3. «Nunca 404».** Vale para el tenant: la ruta de otro tenant es 403 antes de leer. Un id que no está en el propio tenant (inexistente, ya
  eliminado o de otra empresa) es `404 order.order.not_found`, igual para los tres (604 D-4).
- **D-4. «Quita la foto en `deal_orders`» no alcanza al pedido de una cotización.** Ese pedido no deja foto ahí. Para cumplir el criterio 5 en los dos
  orígenes se limpia su `OrderId` en `deal_quotations`; si no, el negocio seguiría enlazando a un pedido que responde 404.
- **D-5. El WMS también consume el evento** (§ 2.5). Es lo que libera la reserva simple (DP-2) y cubre la carrera con el `created`.
- **D-6. La factura en curso también es 409.** El contrato nombra `InvoicedAt`, que sólo queda cuando la factura ya se creó. Una factura saliendo o sin
  resolver no lo tiene, y eliminar el pedido la dejaría sin dueño: es la misma pregunta que ya hace anular. La guía y la factura se consultan sin
  candado compartido, igual que hoy al anular; cerrar esa ventana de milisegundos pide un protocolo entre módulos que esta tarjeta no abre.
- **D-7. Un `created` o un `converted` atrasado en Pipeline.** Si ese mensaje falla y se reintenta **después** de procesar el `deleted`, vuelve a crear la
  foto o a poner el pedido. `ApplyOrderWithoutQuotationCancelledAsync` tiene hoy el mismo límite. Cerrarlo pide una marca persistente en Pipeline, con
  migración: queda anotado y no se hace aquí. **Cerrado después (tarjeta 719, sin migración):** la marca es el `deleted` del outbox y un
  candado por pedido ordena los mensajes; ver `2026-12-23-order-delete-edges-719-design.md` § 2.3.

**Consecuencias que el owner debe ver en «Code Review»:**

- Los números de pedido, que hoy no tienen huecos, muestran uno por cada eliminado.
- La fila oculta conserva los datos de las partes aunque se borre su cliente; se van al eliminar la empresa (604 § 2.6).
- Un pedido ya enviado al cliente por WhatsApp se puede eliminar: el contrato no lo cuenta como consecuencia.

### 2.8 Alternativas descartadas

- **Borrado físico, estado `Deleted`, `HasQueryFilter` global, auditar por outbox:** 604 § 2.7, por las mismas razones.
- **Reutilizar `quotations.order.cancelled.v1`.** Reabriría el negocio y diría «anulado» de un pedido que ya no existe.
- **Un `InventoryEventKind.OrderDeleted` propio.** Tendría las mismas transiciones que `OrderCancelled`, copiadas.
- **Que Quotations consulte `wms.*` o `coordinadora.*` por SQL (camino corto).** No ve esos módulos: el puerto con adaptador en Bootstrapper es el patrón.
- **Dos puertos, uno por módulo.** El handler hace una sola pregunta y responde un solo código.
- **Ampliar `IExternalInvoiceStatus` con guías y reservas.** Cambiaría lo que hoy frena anular y facturar.
- **Tratar como reservado todo pedido con `wms` prendido.** Bloquearía también servicios y productos que no manejan inventario.
- **Entrada en `order_history`.** Nadie la puede leer (604 § 2.7).

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| Endpoint | `DeleteQuotationAsync` en `src/Modules/Quotations/Modules.Quotations.Api/QuotationEndpoints.cs` |
| Comando y handler | `src/Modules/Quotations/Modules.Quotations.Application/DeleteQuotation.cs`; la factura en curso, `CancelOrder.cs` de la misma carpeta |
| Regla y mutación | `CanBeDeleted` y `Delete` en `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`; la condición, `CanBeCancelledByBuyer` en `Order.cs` |
| Puerto y adaptador | `src/Modules/Quotations/Modules.Quotations.Application/IExternalInvoiceStatus.cs` y `src/Bootstrapper/InvoicingOpenInvoiceCheck.cs`; el EF tipado, `AiOrderStatusReader` en `src/Bootstrapper/AiAgentSources.cs` |
| Migración | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/20261222074827_AddQuotationDeletedAt.cs` |
| Consulta `Live` | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationRepository.cs` |
| Publicación | `PublishDeleted` y `PublishOrderCancelled` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs` |
| Lectura del payload | `TryReadQuotationDeleted` y `OptionalGuid` en `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/QuotationEventPayloads.cs` |
| Aplicador | `ApplyDeletedAsync` en `src/Modules/Pipeline/Modules.Pipeline.Application/QuotationEvents.cs` |
| Limpiar el pedido de la foto | `MarkOrderCancelled` en `src/Modules/Pipeline/Modules.Pipeline.Domain/DealQuotation.cs` |
| Evento en el WMS | la fila de `quotations.order.cancelled.v1` en `src/Modules/Wms/Modules.Wms.Application/Inventory/InventoryEventPayloads.cs` |
| Prueba de API con evidencia | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationDeleteApiTests.cs` |
| Prueba con un puerto sustituido | `CancellingAnOrderWithAnOpenExternalInvoiceIs409AndLeavesItOpen` en `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderExternalInvoicingApiTests.cs` |
| Prueba de migración | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationDeletedAtMigrationTests.cs` |
| Prueba de handler | `tests/Modules/Quotations/Modules.Quotations.UnitTests/DeleteQuotationHandlerTests.cs` |
| Prueba del worker de Pipeline | `ADeletedQuotationLeavesItsDealThroughTheWorker` en `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/QuotationEventsWorkerTests.cs` |
| Prueba del WMS | `AConsoleCancelReleases` y `ACancelDeliveredBeforeItsCreatedLeavesNothingReserved` en `tests/Modules/Wms/Modules.Wms.IntegrationTests/BasicInventoryEndToEndTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con RED y GREEN literales; el `Up` nunca borra datos; doble capa de aislamiento de tenant (403); ningún status HTTP a mano en
  un handler; auditoría y outbox en la misma transacción; textos en español tuteando; rutas absolutas del worktree.
- `.claude/rules/quotations-pos-catalog.md`: el payload es contrato con Pipeline y se cambia en los dos lados y en `QuotationEventPayloadsTests`; un
  `INSERT` a mano en `quotations.orders` llena las columnas propias y copia `order_items` y `order_parties`; el recorder atómico es
  `IQuotationAuditRecorder`, no el `IAuditRecorder` de Tenancy.
- `.claude/rules/sql-entre-modulos.md`: cinco lectores en SQL crudo pasan a leer `quotations.orders.deleted_at` por nombre; las réplicas a mano de
  sus pruebas la declaran y las gemelas contra el esquema migrado siguen en verde. En `OrdersReportSource` el filtro es texto constante.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract, generada con el factory de diseño.
- `.claude/rules/pipeline.md`: el aplicador no guarda; `Converted` sigue siendo terminal para `sent`.
- `.claude/rules/wms.md`: el consumidor ordena por documento y versión; anular un pedido de salida tiene una sola ruta de dominio
  (`OutboundCancellation`), y es la que usa este evento.
- `.claude/rules/coordinadora.md`: una guía sin respuesta (`Unknown`) puede existir y cobrarse; por eso cuenta como viva.
- `.claude/rules/invoicing.md`: sin el módulo de facturación, `HasOpenInvoiceAsync` no bloquea nada; se conserva.
- `.claude/rules/tenancy-y-servicios.md`: sin tabla nueva, el purgador y `TenantDeletionCoverageTests` no cambian de lista.
- `.claude/rules/companies.md` y `.claude/rules/customers.md`: sólo cambia qué cuenta la consulta, no el candado.
- `docs/glosario.md`: ningún término nuevo.

## 5. Archivos

Rutas relativas a la raíz del worktree. `Q` = `src/Modules/Quotations/Modules.Quotations`, `P` = `src/Modules/Pipeline/Modules.Pipeline`,
`W` = `src/Modules/Wms/Modules.Wms`, `TQ` = `tests/Modules/Quotations/Modules.Quotations`.

**Crear**

- `Q.Application/DeleteOrder.cs`: comando, handler y las constantes `quotations.order.not_deletable` y `quotation.order.deleted`.
- `Q.Application/IOrderDeletionBlockers.cs`: el puerto «¿otro módulo ya tiene algo de este pedido?».
- `Q.Infrastructure/Persistence/Migrations/<fecha>_AddOrderDeletedAt.cs` y su `.Designer.cs`: la columna.
- `src/Bootstrapper/OrderDeletionBlockers.cs`: guía viva de Coordinadora y pedido en la bodega (`HandedToOutbound`), con EF tipado.
- `TQ.UnitTests/DeleteOrderHandlerTests.cs`: orden de guardas, los tres motivos del 409, auditoría y evento.
- `TQ.IntegrationTests/OrderDeleteApiTests.cs`: contrato HTTP, efecto, lecturas y evidencia.
- `TQ.IntegrationTests/OrderDeletedAtMigrationTests.cs`: el `Up` sólo agrega.

**Modificar en Quotations**

- `Q.Domain/Order.cs`: `DeletedAt`, `CanBeDeleted`, `Delete` y la condición «intacto» compartida.
- `Q.Api/OrderEndpoints.cs`: la ruta y sus `ProducesProblem` (403, 404, 409, 412, 428).
- `Q.Application/IQuotationLifecycleEventPublisher.cs`: `PublishOrderDeleted`.
- `Q.Application/IOrderRepository.cs`: documenta qué métodos no excluyen los eliminados.
- `Q.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs`: nombre del evento y su payload.
- `Q.Infrastructure/Persistence/QuotationsDbContext.cs`: mapeo de `deleted_at`.
- `Q.Infrastructure/Persistence/Migrations/QuotationsDbContextModelSnapshot.cs`: generado.
- `Q.Infrastructure/Persistence/OrderRepository.cs`: consulta `Live`.
- `Q.Infrastructure/Persistence/QuotationsTenantDataPurger.cs`: el conteo de pedidos.

**Modificar en Pipeline y WMS**

- `P.Domain/DealQuotation.cs`: `ClearOrder`.
- `P.Application/QuotationEvents.cs`: `OrderDeletedFact` y `ApplyOrderDeletedAsync`.
- `P.Application/PipelinePorts.cs`: `IDealOrderRepository.Remove` y `PipelineAuditActions.OrderUnlinked`.
- `P.Infrastructure/Persistence/PipelineRepositories.cs`: la implementación de `Remove`.
- `P.Infrastructure/Messaging/QuotationEventPayloads.cs`: `TryReadOrderDeleted`.
- `P.Infrastructure/Messaging/QuotationEventsProcessor.cs`: el evento en la lista y en el `switch`.
- `W.Application/Inventory/InventoryEventPayloads.cs`: la fila del evento.

**Modificar en Bootstrapper**

- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: registra el handler y el adaptador.
- `src/Bootstrapper/AiAgentSources.cs`, `OrdersReportSource.cs`, `CatalogVariantUsageChecker.cs`, `CompanyUsageChecker.cs`,
  `CustomerDeletionReferences.cs` y `CustomerMergeReferences.cs` (sólo `CountAsync`): excluyen los eliminados.

**Modificar en pruebas**

- `TQ.UnitTests/OrderTests.cs`: reglas de `CanBeDeleted` y `Delete`.
- `TQ.UnitTests/OrderEventContractTests.cs`: el payload del evento, y que el WMS lo lee.
- `TQ.UnitTests/QuotationsTestDoubles.cs`: `PublishOrderDeleted` y un doble de `IOrderDeletionBlockers`.
- `TQ.IntegrationTests/QuotationsTenantDataPurgerTests.cs`: un caso.
- `tests/Modules/Pipeline/Modules.Pipeline.UnitTests/`: `QuotationEventPayloadsTests.cs`, `QuotationEventApplierTests.cs` y `PipelineFakes.cs` (`Remove`).
- `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/QuotationEventsWorkerTests.cs`: el evento por el worker.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/BasicInventoryEndToEndTests.cs` y `Outbound/OutboundSourceEventsTests.cs`: el evento y el adaptador real.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraShipmentApiTests.cs`: el 409 con una guía real.
- `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportApiTests.cs`: lista y resumen.
- `tests/Bootstrapper/Bootstrapper.UnitTests/`: `CatalogVariantUsageCheckerTests.cs`, `CompanyUsageCheckerTests.cs` y
  `CustomerMergeReferencesTests.cs`: `deleted_at` en la réplica de `quotations.orders` y un caso cada una.
- `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerDeletionAcrossModulesTests.cs`: un eliminado no bloquea.

**Modificar en documentación**

- `docs/integracion-cotizaciones-y-pedidos.md`: la ruta y el código de error.
- `README.md`: la ruta en la tabla de `/orders`, y el evento y su efecto en «Eventos de Quotations».
- `.claude/rules/quotations-pos-catalog.md`: el evento, `CanBeDeleted` y la regla «un lector nuevo de `quotations.orders` excluye `deleted_at`», con sus
  excepciones.
- `.claude/rules/sql-entre-modulos.md`: `deleted_at` de `quotations.orders` en los cinco lectores.
- `.claude/rules/pipeline.md`: qué quita `order.deleted` en cada tipo de foto, y el límite D-7.
- `.claude/rules/wms.md`: el evento entra como anulación, y por qué.

`docs/estado.md` no se toca en la rama: se actualiza en `develop`, al mergear.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso. RED antes que GREEN, con la salida literal de los dos. Si el fallo esperado es de
compilación, el RED es el build y no levanta contenedores. La integración se filtra por nombre de prueba.

### Bloque A: eliminar (Quotations y su adaptador)

1. **Dominio** (CA-1, CA-2). Primero, en `OrderTests`:
   - `AnUntouchedOrderCanBeDeleted`: uno manual y uno de cotización; tras `Delete`, `DeletedAt` y `UpdatedAt` son el instante dado, `Version` sube en
     uno y `Status` sigue `Open`.
   - `AnOrderWithConsequencesCannotBeDeleted`: `CanBeDeleted` es `false` para uno pagado, con un comprobante, preparado, facturado, archivado, anulado y ya
     eliminado; `Delete` lanza y no cambia nada.
   - `OnlyQuotationAndManualOrdersCanBeDeleted`: `false` para `Shopify`, `Store` y `Wholesale` intactos (DP-1).

   Cambio: `DeletedAt`, `CanBeDeleted`, `Delete` y la condición extraída. Las pruebas que ya cubren `CanBeCancelledByBuyer` siguen en verde sin tocarlas.
2. **Migración** (CA-7). Primero, `OrderDeletedAtMigrationTests.TheDeletedAtMigrationOnlyAddsANullableColumn`: siembra dos pedidos con el esquema
   anterior (`AddQuotationDeletedAt`), migra y afirma que las filas son idénticas, que `deleted_at` es `NULL` en las dos y que la columna es
   `timestamp with time zone` y nullable. Cambio: el mapeo y la migración:

   ```powershell
   dotnet ef migrations add AddOrderDeletedAt --project src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations
   ```

   Se lee el `Up` generado (un solo `AddColumn`) y `dotnet ef migrations has-pending-model-changes` no debe pedir otra.
3. **Evento** (CA-5). Primero, en `OrderEventContractTests`, `TheDeletedOrderPayloadCarriesOnlyItsIdentityAndVersion`: los campos son exactamente
   `tenantId`, `orderId`, `quotationId`, `version` y `occurredAt`, con `quotationId` `null` en uno manual y con valor en uno de cotización. Cambio:
   `PublishOrderDeleted` y su doble.
4. **Handler** (CA-2, CA-4, CA-6, CA-8). Primero, en `DeleteOrderHandlerTests`:
   - `DeletingAnUntouchedOrderRecordsTheAuditAndPublishesTheEvent`: un guardado, una entrada `quotation.order.deleted` con el actor y un evento de ese pedido.
   - `AnOrderWithAnOpenExternalInvoiceIsNotDeletable` y `AnOrderHeldByAnotherModuleIsNotDeletable`: 409 `quotations.order.not_deletable`, sin guardar,
     auditar ni publicar.
   - `AStaleVersionIsAConcurrencyConflict`: `concurrency.conflict`, sin guardar.
   - `APreparedOrderWithAStaleVersionIsNotDeletable`: gana el 409 sobre el 412.
   - `DeletingAnOrderLeavesItsQuotationConverted`: la cotización de origen no cambia (DP-3).

   Cambio: comando, handler y `IOrderDeletionBlockers`.
5. **Endpoint y adaptador** (CA-1 a CA-4, CA-6, CA-8, CA-10). Primero, en `OrderDeleteApiTests`, sólo con datos sembrados por el harness:

   | Prueba | Qué afirma | Evidencia que deja |
   | --- | --- | --- |
   | `DeletingAManualOrderAnswersNoContent` | 204 sin cuerpo; el `GET` siguiente da 404 y la lista ya no lo trae | `Orders_delete_manual_204.json` |
   | `DeletingAnOrderFromAQuotationAnswersNoContent` | 204; `GET /quotations/{id}/order` da 404 y la cotización sigue `Converted` | `Orders_delete_de_cotizacion_204.json` |
   | `DeletingWithoutIfMatchIsPreconditionRequired` | 428; el `GET` sigue en 200 con la misma versión | `Orders_delete_sin_if_match_428.json` |
   | `DeletingWithAStaleVersionIsAConflict` | tras editarlo, 412 `concurrency.conflict`; sigue existiendo | `Orders_delete_version_vieja_412.json` |
   | `DeletingAPaidOrderIsNotDeletable` | marcado como pagado, 409 `quotations.order.not_deletable`; sigue igual | `Orders_delete_pagado_409.json` |
   | `DeletingAPreparedOrderIsNotDeletable` | el mismo 409 | `Orders_delete_preparado_409.json` |
   | `DeletingAnInvoicedOrderIsNotDeletable` | el mismo 409 | `Orders_delete_facturado_409.json` |
   | `DeletingAShopifyOrderIsNotDeletable` | creado por `IExternalOrderWriter`, el mismo 409 | `Orders_delete_shopify_409.json` |
   | `DeletingAnArchivedOrCancelledOrderIsNotDeletable` | teoría con los dos estados, el mismo 409 | ninguna |
   | `DeletingAnOrderWithAPaymentProofIsNotDeletable` | con un comprobante parcial, el mismo 409 | ninguna |
   | `DeletingAnOrderHeldByAnotherModuleIsNotDeletable` | con el puerto sustituido por uno que dice que sí, el mismo 409 | ninguna |
   | `DeletingThroughAnotherTenantIsForbidden` | 403 `authorization.denied`; el dueño lo sigue viendo | `Orders_delete_otro_tenant_403.json` |
   | `DeletingWithoutTheManagePermissionIsForbidden` | sólo con `quotations.order.read`, 403 | `Orders_delete_sin_permiso_403.json` |
   | `DeletingTwiceIsNotFound` | la segunda da 404 `order.order.not_found` y no deja otra auditoría ni otro evento | ninguna |
   | `DeletingWritesTheAuditEntryAndTheDeletedEvent` | sin correr workers, una fila en `audit.entries` con el actor y un evento con los cinco campos | ninguna |
   | `ADeleteWhoseSaveFailsLeavesNothing` | con un guardado que falla: pedido visible, sin auditoría y sin evento | ninguna |
   | `CancellingAndArchivingStayAsTheyWere` | sin `If-Match`, los dos siguen en 200; el anulado sigue en la lista y el archivado en su filtro | ninguna |

   Los `.json` los escribe `ApiEvidence.WriteAsync` en `TestResults/evidencia`, por el camino de `QuotationDeleteApiTests.DeleteAsync`. La del puerto
   sustituido usa su propio host, fuera del pool.

   Y con los módulos reales:
   - `CoordinadoraShipmentApiTests.AnOrderWithALiveGuideIsNotDeletableUntilTheGuideIsCancelled`: con la guía creada, 409, y deja
     `Orders_delete_con_guia_409.json`; anulada la guía, 204.
   - `BasicInventoryEndToEndTests.AReservedOrderDoesNotBlockItsDeletion`: resuelve `IOrderDeletionBlockers` del contenedor; `false` tras aplicar el `created` con
     la reserva abierta (DP-2).
   - `OutboundSourceEventsTests.AnOrderHandedToTheWarehouseBlocksItsDeletion`: `true` con el pedido de salida vivo, `false` cuando esa salida se anula.

   Cambio: la ruta, `DeleteOrderAsync`, `OrderDeletionBlockers` y los registros.

### Bloque B: nadie muestra los eliminados (CA-9)

6. **Lecturas del módulo.** Primero, en `OrderDeleteApiTests`:
   - `ADeletedOrderLeavesTheListTheHistoryAndTheExport`: con uno vivo y uno eliminado del mismo cliente, la lista y sus filtros por cliente, número y estado
     traen sólo el vivo, con `total` 1; las consultas de Excel, líneas, partes, historial, números y envío no traen el eliminado aunque se pregunte por
     su id.
   - `NoRouteByIdAnswersForADeletedOrder`: teoría sobre guardar, preview, agregar línea, comprobantes, pagar, preparar, facturar, archivar, anular, enviar y
     PDF. Todas dan 404 `order.order.not_found`.
   - `ExportingOnlyDeletedOrdersHasNothingToExport`: el 422 de «sin filas» de hoy, y no encola nada.
   - `TheQuotationListShowsNoOrderAfterItsDeletion`: la fila de la cotización ya no trae el pedido.
   - `TheWarehouseAndTheAssistantNoLongerSeeADeletedOrder`: `IWmsOrderReader` no lo lista ni lo lee, e `IAiOrderStatusReader` no lo trae para su cliente.

   Y en `QuotationsTenantDataPurgerTests`, `TheCountLeavesOutDeletedOrdersAndThePurgeRemovesThem`.

   Cambio: `Live` en el repositorio, `CountAsync` del purgador y `AiOrderStatusReader`.
7. **Lecturas de Bootstrapper en SQL.** Primero:
   - `OrdersReportApiTests.ADeletedOrderIsNotReported`: ni en la lista ni en el total del resumen.
   - `CatalogVariantUsageCheckerTests.ALineOfADeletedOrderDoesNotCountAsUse`.
   - `CompanyUsageCheckerTests.ADeletedOrderDoesNotMakeTheCompanyUsed`.
   - `CustomerDeletionAcrossModulesTests.ADeletedOrderDoesNotBlockTheDeletion`: con otro vivo del mismo cliente sí bloquea.
   - `CustomerMergeReferencesTests.DeletedOrdersMoveButAreNotCounted`.

   Cambio: `deleted_at IS NULL` en los cinco lectores. Después corren las gemelas contra el esquema migrado que nombra la 604 § 6, paso 6.

### Bloque C: Pipeline y WMS sueltan el pedido (CA-5)

8. **Payload en Pipeline.** Primero, en `QuotationEventPayloadsTests`, `ADeletedOrderPayloadIsReadByName` (con y sin `quotationId`, con el mismo JSON que fija
   el paso 3), y `ABrokenPayloadIsNotRead` se amplía a `TryReadOrderDeleted`. Cambio: `OrderDeletedFact` y `TryReadOrderDeleted`.
9. **Aplicador.** Primero, en `QuotationEventApplierTests`:
   - `ADeletedManualOrderLeavesItsDeal`: sin foto, con el mismo monto y la misma etapa, y una auditoría `pipeline.deal.order_unlinked`.
   - `ADeletedUnlinkedOrderIsNoLongerOffered`: la foto suelta también se va, sin auditoría.
   - `ADeletedOrderOfAQuotationClearsItFromTheDeal`: la cotización sigue enlazada, principal y `Converted`, con `OrderId` `null`.
   - `ADeletionOfAnOrderThatIsNotTheCurrentOneChangesNothing`.
   - `ARepeatedOrderDeletionChangesNothing` y `AnOrderDeletionInATenantWithoutPipelineHasNoEffect` (devuelve `false`).

   Cambio: `ClearOrder`, `Remove`, `OrderUnlinked` y `ApplyOrderDeletedAsync`.
10. **Worker de Pipeline.** Primero, en `QuotationEventsWorkerTests`, `ADeletedOrderLeavesItsDealThroughTheWorker`: un `created` y un `deleted` por el outbox; el
    detalle del negocio no lista el pedido ni lo ofrece para enlazar, y drenar otra vez no cambia nada. Cambio: el evento en `QuotationEventsProcessor`.
11. **WMS.** Primero, en `BasicInventoryEndToEndTests`:
    - `ADeletedOrderReleasesItsReservation`: tras `created` y `deleted`, nada reservado y estado `Released`.
    - `ADeletionDeliveredBeforeItsCreatedLeavesNothingReserved`.

    En `OutboundSourceEventsTests`, `ADeletedEventCancelsTheOutboundOrder`. Y en `OrderEventContractTests`, el evento del publicador real lo lee
    `InventoryEventPayloads.TryParse` como `OrderCancelled`, con su versión. Cambio: la fila en `InventoryEventPayloads`.
12. **Documentación** (sin prueba): los seis archivos de § 5, en un commit `docs:`.

**Criterios y pasos:** CA-1: 1 y 5. CA-2: 1, 4 y 5. CA-3: 5. CA-4: 4 y 5. CA-5: 3, 8, 9 y 10. CA-6: 4 y 5. CA-7: 2. CA-8: 4 y 5, con la red de 11.
CA-9: 6 y 7. CA-10: 5.

**Cierre.** El implementador termina con `.\scripts\test-feature.ps1 -DryRun`. El gate lo corre la sesión que cierra la rama. Antes del merge se le informa
al owner la revisión del `Up`.

### Para registrar en el comentario de cierre

- Las decisiones DP-1, DP-2 y DP-3, como las aprobó el owner.
- 409 y no 422, y el prefijo `quotations.` del código (D-1, D-2); 404 para un id que no está en el propio tenant (D-3).
- Lo agregado al contrato: factura en curso, guía y pedido en la bodega como motivos del 409 (D-6 y la nota); limpiar el pedido en `deal_quotations` (D-4); el
  consumo del WMS (D-5).
- SQL por nombre nuevo: cinco lectores leen `quotations.orders.deleted_at`. Ninguna referencia nueva entre módulos: `OrderDeletionBlockers` lee
  Coordinadora y WMS desde Bootstrapper, que ya los referencia.
- Despliegue: aditiva, sin corte. Un pod viejo muestra y deja editar un eliminado; volver a una versión anterior lo hace reaparecer.
- Límites aceptados: la ventana entre consultar y guardar (D-6) y el `created` o `converted` atrasado en Pipeline (D-7). Huecos en la numeración.

## 7. Atajos prohibidos

- Borrar la fila con `Remove` o `DELETE` en vez de marcar `deleted_at`.
- Llamar `order.Cancel` o publicar `quotations.order.cancelled.v1` para «eliminar».
- Copiar la condición de `CanBeCancelledByBuyer` en vez de compartirla, o mirar sólo `PaymentStatus` y olvidar los comprobantes.
- Inyectar el `IAuditRecorder` de Tenancy (la entrada se pierde sin error), auditar por `IQuotationAuditPublisher` o crear un segundo recorder.
- Armar el 409 en el endpoint, lanzar `QuotationsDomainException` (sale 422) o tocar `ApiExceptionHandler`.
- Que Quotations lea `wms.*`, `coordinadora.*` o `invoicing.*`, o que escriba tablas de Pipeline.
- Bloquear por una reserva simple del WMS, o dejar de bloquear por `HandedToOutbound`: el owner ya decidió (DP-2).
- Mover la cotización de origen o reabrir el negocio «de paso» (DP-3).
- Filtrar los eliminados en memoria, en el endpoint o en el DTO; dejar un lector de § 2.6 sin filtro, o filtrar uno de los que no cambian.
- Un `HasQueryFilter` con `IgnoreQueryFilters` por todo el repo.
- Agregar el evento sólo en un lado, o probarlo sólo en uno.
- Tragar el payload roto con un `catch` nuevo.
- Un índice, un `UPDATE` o un `DROP` en la migración «de paso».
- Agregar `deleted_at` a la réplica de una prueba sin correr su gemela contra el esquema migrado.
- Una prueba que calcule el valor esperado como lo calcula el código, o que afirme cuántas veces se llamó a algo interno.
- Evidencia tomada a mano: los `.json` los escriben las pruebas.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- El texto de los mensajes de las excepciones, en el idioma de sus vecinas y sin datos del pedido.
- El nombre de `Live`, de la condición «intacto» y de los métodos privados.
- Si `OrderDeletionBlockers` hace dos consultas cortas o tres, mientras sean tipadas y pare en la primera que diga que sí.
- Cómo se siembran los estados de § 6 (por la API o por SQL), mientras salgan del harness.
- Repartir `OrderDeleteApiTests` en dos clases si crece, conservando los nombres de las pruebas y de los archivos de evidencia.
- Si una prueba nombrada ya cubre a otra, fundirlas, siempre que cada criterio y cada lector que cambia conserve la suya.

No queda a su criterio: el contrato HTTP, el payload, los motivos del 409, las dos listas de § 2.6 ni las discrepancias de § 2.7. Si algo de eso no calza al
implementar, se para y se informa.
