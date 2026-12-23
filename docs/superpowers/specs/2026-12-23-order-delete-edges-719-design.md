# Bordes de eliminar un pedido: WMS, Pipeline e historial de tandas

Tarjeta 719 (<https://trello.com/c/IEisX4TZ>), deuda de la 606. Rama `fix/order-delete-edges-719`, desde `develop` `f2c173400`.
Contexto: `docs/superpowers/specs/2026-12-22-order-delete-606-design.md` (citado como «606 § x»).

Risk: bajo. Sin migración, contrato HTTP ni payload nuevo. Lo más delicado es el candado de Pipeline: se toma primero y uno solo por mensaje.

## 1. Qué y por qué

Pedido de la tarjeta, literal (criterios de aceptación):

> - Un `created` procesado cuando el pedido ya está eliminado no crea una salida, con una prueba que lo fuerza.
> - Procesar `deleted` a la vez que `created` o `converted` no deja en Pipeline un enlace a un pedido eliminado, con una prueba; o el spec registra por qué se acepta.
> - El historial de tandas muestra el número y el cliente de un pedido eliminado, sin que ese pedido vuelva a salir en otras lecturas.
> - El motivo de una salida cancelada por un borrado dice que el pedido se eliminó.
> - Los dos comentarios nombran la cantidad correcta de eventos.

Prototipo: ninguno. Necesidad: https://trello.com/c/0hGXUt9w. Evidencia: ninguna.

## 2. Diseño

1. **WMS, liberación automática** (`OutboundAutoRelease`). El evento se escribe en la transacción que crea el pedido, así que un `null` de
   `IWmsOrderReader.GetAsync` sólo puede ser un pedido eliminado (o de otro tenant): se omite con `Skip` y devuelve `false`, como un pedido que ya no está
   abierto. El pedido queda `Reserved` y el `deleted`, que llega detrás, libera la reserva.
2. **WMS, motivo** (`InventoryEventApplier`). `ParsedInventoryEvent` suma `bool IsDeletion = false`, que `InventoryEventPayloads.TryParse` prende con
   `quotations.order.deleted.v1`. El aplicador elige entre «El pedido se anuló en Quotations.» y «El pedido se eliminó en Quotations.». `InventoryEventKind`,
   `DocumentStockMachine` y sus transiciones no cambian.
3. **Pipeline, carrera y reintento** (cierra también 606 D-7). Puerto nuevo `IOrderDeletionGate` en Application, con
   `Task<bool> EnterAsync(Guid tenantId, Guid orderId, CancellationToken)`: toma un candado de transacción por pedido y dice si el pedido ya se eliminó. Su adaptador en Infrastructure,
   `OrderDeletionGate`, corre `pg_advisory_xact_lock(AdvisoryLockNamespaces.PipelineOrder, hashtext(orderId))` y **después**, en otra sentencia, pregunta si
   en `platform.outbox_messages` hay un `quotations.order.deleted.v1` con `correlation_id` = id del pedido (índice
   `IX_outbox_messages_correlation_occurred`) y con el `tenantId` del payload igual al del mensaje. Pipeline ya lee esa tabla. El `deleted` se confirma en el outbox junto con el borrado, y el outbox
   sólo lo purga Buyers, y sólo sus propios eventos: es la marca persistente que 606 D-7 pedía, sin migración.
   - El adaptador exige la transacción en curso: sin ella lanza `InvalidOperationException`, porque el candado se soltaría al terminar la
     sentencia.
   - `ApplyOrderCreatedAsync` (sin cotización): eliminado → no hace nada, devuelve `true`. No nace un negocio por un pedido que ya nadie ve.
   - `converted` (con `OrderId`): eliminado → se aplica igual pero con `OrderId = null`. La cotización sigue `Converted` y gana su negocio, como en 606 DP-3.
   - `ApplyOrderDeletedAsync`: entra al candado y no usa la respuesta. Si el otro mensaje va primero, espera su commit y ve la foto; si va
     primero el `deleted`, el otro ve la marca al entrar.
   - El candado va justo después de `IsEnabledAsync`, antes de aprovisionar y de leer fotos. Es uno solo por mensaje: no hay orden que invertir.
     Con READ COMMITTED (el nivel de la transacción del worker), la sentencia posterior al candado ve lo confirmado mientras esperaba.
4. **Historial de tandas.** `OrderRepository.FindNumbersAndClientsAsync` lee `dbContext.Orders` y no `Live`. Su único consumidor es
   `ExternalOrderInvoicingService.ListLabelsAsync` (tandas, incluido su alta en `CreateInvoiceBatchHandler`, y el aviso de facturas
   abiertas). Sólo sirve para mostrar, nunca para decidir si el pedido existe. Ninguna otra lectura cambia. Se
   documenta en `IOrderRepository`, `IExternalOrderInvoicing.ListLabelsAsync` y en 606 § 2.6.
5. **Comentarios.** `WmsInventoryEventsProcessor`: «doce eventos». `InventoryEvent.cs`: el enum tiene once tipos para doce eventos, porque
   `order.deleted` entra como `OrderCancelled`: el comentario lo dice así. `InventoryEventPayloads` ya está bien.

Alternativas descartadas:

- Tabla de pedidos eliminados en Pipeline: migración, purgador y cobertura de borrado de empresa para un dato que el outbox ya tiene.
- Puerta por documento como la del WMS: cambia el consumidor genérico de BuildingBlocks por un solo evento.
- Sólo el candado: no cubre el `created` que se reintenta después del `deleted`.
- Un `InventoryEventKind.OrderDeleted`: copiaría las transiciones de `OrderCancelled` (606 § 2.8).
- Que `Live` deje de filtrar o un método gemelo en el repositorio: el método tiene un solo consumidor.

## 3. Código a imitar

- Constante del candado: `PurchaseOrderDraft` en `AdvisoryLockNamespaces.cs`; la nueva es `PipelineOrder = 20261138`.
- Candado en Infrastructure: `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchaseOrderDraftLock.cs`.
- Omisión en la liberación: el `Skip` de «the order is …» en `OutboundAutoRelease.cs`.
- Pruebas: `AnOrderAlreadyPreparedInQuotationsIsNotAutoReleased`, `ADeletedEventCancelsTheOutboundOrder`, `ADeletedOrderLeavesItsDealThroughTheWorker`,
  `TwoReplicasApplyAMessageOnce` y `WithProvisionerHook` (pausa un mensaje a mitad).

## 4. Reglas del repo que aplican

`CLAUDE.md` (TDD, capas, mensajes en español con tuteo), `.claude/rules/wms.md`, `.claude/rules/pipeline.md`, `.claude/rules/invoicing.md`,
`.claude/rules/quotations-pos-catalog.md`.

## 5. Archivos

Modificar:

- `src/BuildingBlocks/BuildingBlocks.Application/AdvisoryLockNamespaces.cs`
- `src/Modules/Wms/Modules.Wms.Application/Outbound/OutboundAutoRelease.cs`
- `src/Modules/Wms/Modules.Wms.Application/Inventory/InventoryEventApplier.cs`, `InventoryEventPayloads.cs`
- `src/Modules/Wms/Modules.Wms.Domain/Inventory/InventoryEvent.cs` y
  `src/Modules/Wms/Modules.Wms.Infrastructure/Messaging/WmsInventoryEventsProcessor.cs` (sólo comentarios)
- `src/Modules/Pipeline/Modules.Pipeline.Application/PipelinePorts.cs`, `QuotationEvents.cs`
- `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/PipelineInfrastructureExtensions.cs`
- `src/Modules/Quotations/Modules.Quotations.Application/IOrderRepository.cs`, `IExternalOrderInvoicing.cs`
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/OrderRepository.cs`
- `.claude/rules/quotations-pos-catalog.md`, `sql-entre-modulos.md` y `wms.md`
- `.claude/rules/pipeline.md` (el «límite aceptado» se reemplaza) y el spec de la 606 (D-7 y § 2.6 apuntan aquí)
- Pruebas: `OutboundAutoReleaseTests.cs`, `OutboundSourceEventsTests.cs`, `QuotationEventApplierTests.cs`, `PipelineFakes.cs`, `QuotationEventsWorkerTests.cs`,
  el arnés de Pipeline (`InsertOutboxAsync` acepta un `correlationId` opcional), `OrderDeleteApiTests.cs`, y las unitarias del WMS que correspondan.
  También `DealOrdersApiTests.cs`, `CustomerMergeAcrossModulesApiTests.cs` y `PipelineTenantDataPurgerTests.cs`, que llaman al aplicador
  y ahora abren la transacción.

Crear: `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/OrderDeletionGate.cs`.

## 6. Pasos

1. `ADeletedOrderIsNotAutoReleased` (WMS): regla `Auto`, un pedido que el lector no encuentra y su `created` → `Reserved`, sin salida; luego el `deleted` v2 →
   `Released`, sin reservas abiertas. Hacerla pasar con § 2.1.
2. En `ADeletedEventCancelsTheOutboundOrder`, afirmar el motivo «El pedido se eliminó en Quotations.», y que una anulación conserva el suyo. § 2.2.
3. Pipeline, unitarias con un `IOrderDeletionGate` falso: `ACreatedOfADeletedOrderDoesNothing`, `AConvertedOfADeletedOrderWinsWithoutTheOrder`.
   Que el `deleted` entra al candado lo prueban las concurrentes del paso 5.
4. Pipeline, integración: `ACreatedRetriedAfterTheDeletedLeavesNoOrder` y su gemela con `converted` (el `deleted` ya está en el outbox y procesado).
5. Pipeline, integración: `ADeletedWaitsForAConcurrentCreatedAndClearsIt` y su gemela con `converted`: un mensaje se pausa con el candado tomado, el
   `deleted` se inserta y se procesa en otra réplica, la prueba comprueba que espera en `pg_locks`, se suelta el primero, y al final no queda el pedido enlazado.
   Además, `ADeletedOfAnotherTenantDoesNotMarkTheOrder` y `TheOrderGateDemandsATransaction`.
6. `OrderDeleteApiTests`: `FindNumbersAndClientsAsync` devuelve vivo y eliminado; las demás lecturas siguen sólo con el vivo; `ListLabelsAsync` da número y cliente del
   eliminado, y nada de otro tenant.
7. Comentarios y documentos.

## 7. Atajos prohibidos

- Ordenar los mensajes con esperas (`Task.Delay`) en vez de comprobar el candado.
- Quitar `Live` de otra lectura, o tocar `DocumentStockMachine`.
- Mapear `correlation_id` en `PipelineOutboxRecord` si cambia el snapshot del modelo: usa SQL parametrizado.
- Aceptar el límite de Pipeline sólo en el texto.

## 8. Lo que queda al criterio del implementador

Nombres privados, el texto del `Skip` y cómo se pausa el primer mensaje en las pruebas concurrentes.
