# 943 - Pedido mayorista 3: avisar al distribuidor que aprobaron su orden

- **Tarjeta:** 943 (`[backend]`) · **Rebanada:** 3 de 3
- **Rama:** `feature/wholesale-approved-notice-943` (sale de `develop` `f1c5e1793`, que ya trae la 941)
- **Habilita:** https://trello.com/c/tuHOUk4P

Abreviaturas de ruta: `P` = `src/Modules/Purchases/Modules.Purchases`, `N` = `src/Modules/Notifications/Modules.Notifications`,
`TP` = `tests/Modules/Purchases/Modules.Purchases`, `TN` = `tests/Modules/Notifications/Modules.Notifications`
(`P.Application/X.cs` es `src/Modules/Purchases/Modules.Purchases.Application/X.cs`).

## Qué y por qué

El pedido, copiado de la tarjeta:

> **Qué y por qué.** Cuando el mayorista aprueba, quien creó la orden de compra recibe un aviso en la campana que dice si hubo cambios.
> Hoy el distribuidor no se entera hasta que abre la orden. Necesidad: https://trello.com/c/hnycqkiI. Rebanada 3 de 3.
>
> **Contrato aprobado por el owner (2026-12-30, https://trello.com/c/hnycqkiI):**
> - Rutas: ninguna nueva; el aviso viaja por la campana que ya existe.
> - Campos: notificación `WholesaleOrderApproved` (propuesto) con `purchaseOrderId`, `purchaseOrderNumber`, `supplierName` y
>   `withChanges: boolean`.
> - Evento nuevo de Compras al confirmarse la orden por la aprobación del mayorista (el nombre lo fija el spec).
> - Errores: ninguno.
> - Lo que no cambia: `WholesaleOrderPendingApproval`, los permisos y `POST /orders/{id}/approve`.

Criterios de aceptación, copiados de la tarjeta (la numeración es de este spec):

- **CA-1.** El aviso sale una sola vez por orden, aunque el evento se repita, y sólo después de quedar confirmada.
- **CA-2.** Si la aprobación se ignora (otra moneda, no calza, ya confirmada), no hay aviso.
- **CA-3.** `withChanges` es verdadero si alguna línea cambió, se quitó o se agregó.
- **CA-4.** Llega sólo a quien creó la orden, en el espacio de trabajo del distribuidor.
- **CA-5.** Sin correo ni WhatsApp.

Fuera de esta rebanada: avisar cuando el mayorista anula (aplazado).

Necesidad: https://trello.com/c/hnycqkiI

Evidencia: ninguna

## Diseño

### El recorrido

1. `WholesaleOrderEventsProcessor` (Compras) lee `quotations.order.wholesale-approved.v1` y abre su transacción. No cambia.
2. `WholesaleOrderEventApplier.ApplyApprovedAsync` confirma la orden y, si de verdad la confirmó, agrega
   `purchases.order.wholesale-confirmed.v1` al outbox por `IPurchaseOrderEventPublisher`.
3. La orden, los productos creados, la auditoría, el evento y la marca del inbox se confirman en la misma transacción.
4. `PurchasesInAppConsumer` (Notifications, nuevo) lee el evento y crea una entrada `WholesaleOrderApproved` para quien creó la orden.
5. Al listar la campana, `InAppNotificationMapper` sirve los cuatro campos del contrato.

### Piezas

| Capa | Pieza | Cambio |
| --- | --- | --- |
| `P.Application` | `PurchaseOrderWholesaleConfirmedEvent` (nuevo, en `IPurchaseOrderEventPublisher.cs`) | Contrato del evento, junto a `PurchaseOrderReceivedEvent` |
| `P.Application` | `IPurchaseOrderEventPublisher.PublishWholesaleConfirmed` | Método nuevo del puerto que ya existe |
| `P.Infrastructure` | `PurchaseOrderEventPublisher` | Escribe el evento en el `PurchasesDbContext` |
| `P.Application` | `WholesaleOrderEventApplier` | Publica al confirmar |
| `N.Domain` | `InAppNotificationKind.WholesaleOrderApproved` | Valor nuevo, al final |
| `N.Application` | `IPurchaseNoticeRecipients` (nuevo) | Puerto: si esa persona puede recibir un aviso de Compras |
| `N.Application` | `IInAppNotificationNames.SupplierNamesAsync` | Método nuevo: nombres de proveedores al leer |
| `N.Application` | `InAppNotificationMapper` | Claves del tipo nuevo y su `supplierName` |
| `N.Infrastructure` | `PurchasesInAppConsumer` (nuevo) | Definición de `InAppOutboxConsumer`, consumidor `notifications.in-app.purchases` |
| `src/Bootstrapper` | `PurchaseNoticeRecipients` (nuevo) e `InAppNotificationNames` | Adaptadores hacia Tenancy y Compras |

No hay ruta, permiso, código de error, tabla ni migración nuevos.

### El evento

`purchases.order.wholesale-confirmed.v1`, un record con los parámetros en camelCase, como `PurchaseOrderReceivedEvent`:

```csharp
public sealed record PurchaseOrderWholesaleConfirmedEvent(
    Guid tenantId,
    Guid purchaseOrderId,
    string purchaseOrderNumber,
    Guid supplierId,
    Guid createdByMemberId,
    bool withChanges,
    DateTimeOffset occurredAt)
{
    public const string EventName = "purchases.order.wholesale-confirmed.v1";

    public static PurchaseOrderWholesaleConfirmedEvent From(PurchaseOrder order, DateTimeOffset occurredAt);
}
```

- `tenantId` es `order.TenantId`, el del distribuidor. `InAppOutboxConsumer` lo lee por ese nombre para no escribir en una empresa con la
  eliminación pedida.
- `withChanges` es `order.ConfirmedWithChanges`. No se recalcula.
- `occurredAt` es el `now` que recibe el aplicador (cuándo se confirmó la orden), no cuándo aprobó el mayorista. La campana descarta
  eventos de más de 24 horas (`MaxEventAge`): una aprobación que Compras aplicó tarde avisa igual.
- No lleva precios, líneas ni motivos.

**Dónde se publica.** En `ApplyApprovedAsync`, después de `LinkCatalogAsync` y junto a `Audit(...)`, antes de `SaveChangesAsync`. Todos los
caminos que ignoran o reintentan ya salieron antes: no calza y orden en borrador (`MatchAsync`), otra moneda, y ya confirmada, recibida o
cancelada (`ApplyWholesalerApproval` devuelve `false`). Con eso se cumplen CA-1 y CA-2 en Compras.

Compras ya tiene la pieza del outbox (`PurchasesOutboxRecord`, mapeada a `platform.outbox_messages` en el mismo `PurchasesDbContext`), y
`QueueDoorbellRegistration` ya cubre ese contexto con el timbre. No falta infraestructura.

### `withChanges` y `ConfirmedWithChanges`

`PurchaseOrder.ApplyWholesalerApproval` pone `ConfirmedWithChanges = _lines.Any(line => line.Status != Unchanged)` después de agregar las
líneas nuevas. `PurchaseOrderLine.Status` cubre todo CA-3:

| Caso | Estado | `withChanges` |
| --- | --- | --- |
| Cantidad distinta | `Changed` | `true` |
| Precio distinto (costo sin IVA distinto) | `Changed` | `true` |
| Quitada (confirmada en 0) | `Rejected` | `true` |
| Agregada por el mayorista | `Added` | `true` |
| Todo igual | `Unchanged` | `false` |

Dos bordes que se aceptan, porque el aviso tiene que decir lo mismo que la orden:

- Una orden enviada sin precio (lista oculta) sólo compara cantidades (D-12): no hay precio pedido con qué comparar.
- Cambiar sólo el envío o las retenciones no es cambio de líneas: `false`.

### El destinatario

`PurchaseOrder.CreatedByMemberId` ya es una membresía, no un usuario: no hay que traducirlo. El consumidor pregunta a
`IPurchaseNoticeRecipients.CanReceiveAsync(tenantId, memberId, ct)`, en un scope propio por mensaje. Devuelve `true` sólo si, al crear el
aviso, el módulo `purchases` está prendido, la membresía está activa en esa empresa y alguno de sus roles concede `purchases.order.read`.

- **Quien creó la orden ya no es miembro, está suspendido o perdió el permiso:** el mensaje se procesa sin entrada. Nadie toma su lugar
  (CA-4) y no se guarda para después.
- **La lectura falla:** la excepción sube, el mensaje queda sin procesar y `InAppOutboxConsumer` lo reintenta.

### La entrada de la campana

- `Kind`: `WholesaleOrderApproved`. `ResourceId`: el id de la orden de compra.
- `DataJson` guardado: `purchaseOrderId`, `purchaseOrderNumber`, `supplierId`, `withChanges`.
- `DedupeKey`: `purchase-order-approved:{purchaseOrderId:D}`. Una orden sólo pasa una vez de `Sent` a `Confirmed`, así que la clave es la
  orden y no el mensaje: otro mensaje del mismo hecho choca con el índice único.
- `data` que recibe la pantalla: `purchaseOrderId`, `purchaseOrderNumber`, `supplierName`, `withChanges`, siempre los cuatro. `supplierId` se
  guarda pero no se sirve, como `actorMemberId`.
- `supplierName` se resuelve al leer y es `null` si el proveedor ya no está. No debería pasar: un proveedor con órdenes no se borra.
- **No se resuelve sola.** Si el mayorista anula después, la entrada queda como estaba; avisar la anulación está aplazado.

### Otros canales

La campana no dispara correo ni WhatsApp por sí misma. Un consumidor sólo escribe una fila de push si sobrescribe `OnInsertedAsync`
(`WmsInAppConsumer`), y `PurchasesInAppConsumer` no lo hace. El escalamiento por WhatsApp o correo sale de filas propias
(`TaskNoticeEscalation`), que sólo crea Soporte. Ningún `OutboxDeliveryWorker` lee el evento nuevo. Lo único que sale es
`notificationsChanged` por el hub, con el id de la entrada, igual que en los demás avisos.

### Listas que toca un tipo nuevo

- `InAppNotificationMapper.KeysOf`: sin su rama, el `_ => []` sirve `data` vacío y nada falla. Es la única lista exhaustiva.
- `MarkResourceNotificationsReadValidator` usa `Enum.GetNames`: acepta el tipo nuevo solo.
- La columna `kind` es `varchar(64)` sin `CHECK`, y el valor va por nombre: sin migración.
- No hay preferencias por tipo, snapshot del enum ni inventario de consumidores en `tests/ArchitectureTests`.
- El frontend dibuja genérico un `kind` que no conoce (`parseNotification` en `qep-frontend`, rama `develop`): el backend puede salir antes.

### Despliegue con pods viejos y nuevos

- **El evento nuevo ante un pod viejo:** nadie lo reclama, porque cada consumidor filtra por nombre. Queda en el outbox y lo toma un pod
  nuevo dentro de las 24 horas.
- **Un pod viejo aplica la aprobación:** la orden queda confirmada sin evento, así que esa orden no avisa. Sólo pasa durante el rollout y no
  se rellena: el distribuidor la ve confirmada al abrirla, como hoy.
- **El enum nuevo ante un pod viejo:** no sabe leer la fila. La lista de la campana de ese miembro falla en ese pod hasta que se retire, y
  también en un rollback posterior al primer aviso. Es el límite que el README ya documenta para los tipos anteriores.
- **Órdenes ya confirmadas:** no avisan.

### Decisiones

`Decisión tomada: el evento se llama purchases.order.wholesale-confirmed.v1; alternativa: purchases.order.confirmed.v1; se deshace con: renombrar la constante del record y la del consumidor antes de desplegar; fuente: una orden externa también se confirma (PurchaseOrder.Confirm) y no publica nada, así que el nombre genérico prometería un hecho que no siempre sale.`

`Decisión tomada: el evento lo publica el puerto IPurchaseOrderEventPublisher que ya existe, con un método nuevo; alternativa: un publicador aparte; se deshace con: mover el método; fuente: P.Application/IPurchaseOrderEventPublisher.cs y su adaptador ya escriben en el outbox del mismo DbContext.`

`Decisión tomada: withChanges copia PurchaseOrder.ConfirmedWithChanges; alternativa: recalcularlo desde las líneas del evento del mayorista; se deshace con: cambiar la fuente en PurchaseOrderWholesaleConfirmedEvent.From; fuente: PurchaseOrder.ApplyWholesalerApproval y PurchaseOrderLine.Status cubren cantidad, precio, quitada y agregada, y es el mismo dato que muestra el detalle de la orden.`

`Decisión tomada: supplierName se resuelve al leer la campana, con supplierId guardado; alternativa: llevar el nombre en el evento y guardarlo; se deshace con: agregarlo al evento y servirlo desde lo guardado; fuente: la regla de InAppNotification e IInAppNotificationNames («the names … are resolved when it is read, never stored») y que un proveedor se puede renombrar. Además, la confirmación no pasa a depender de leer Suppliers.`

`Decisión tomada: sólo recibe el aviso quien tiene membresía activa, purchases.order.read y el módulo purchases prendido; alternativa: crear la entrada sin preguntar, como WholesaleInAppConsumer; se deshace con: quitar la pregunta en PurchasesInAppConsumer; fuente: IProjectNoticeRecipients y la regla de la tarjeta 815 en .claude/rules/projects.md; el aviso nombra una orden y un proveedor que esa persona ya no podría abrir.`

`Decisión tomada: un consumidor nuevo, notifications.in-app.purchases; alternativa: sumar el evento a WholesaleInAppConsumer; se deshace con: mover el nombre del evento y su construcción; fuente: NotificationsInfrastructureExtensions registra una definición por módulo de origen, y WholesaleInAppConsumer lee sólo eventos de Quotations dirigidos al mayorista.`

`Decisión tomada: la clave de deduplicación es la orden, no el mensaje; alternativa: record.Id; se deshace con: cambiar dedupeKey; fuente: CA-1 pide una vez por orden, y PayrollInAppConsumer usa una clave semántica por la misma razón.`

`Decisión tomada: una anulación posterior no cierra ni cambia el aviso; alternativa: resolverlo como WholesaleOrderPendingApproval; se deshace con: publicar el evento de anulación y sobrescribir ResolutionsAsync; fuente: la tarjeta aplaza avisar la anulación y el contrato no trae resolution.`

`Decisión tomada: las órdenes que confirme un pod viejo durante el rollout no avisan; alternativa: un barrido que publique lo que falte; se deshace con: agregar el barrido; fuente: la ventana es la del rollout y el README ya acepta lo equivalente en los avisos de Proyectos.`

### Alternativas descartadas

- **Camino corto: que la campana lea `quotations.order.wholesale-approved.v1`.** Puede avisar antes de que la orden esté confirmada, o
  cuando Compras la ignora; contradice CA-1 y CA-2.
- **Escribir la entrada de la campana desde Compras.** Compras no ve Notifications, y se saltaría el inbox y la deduplicación.
- **Publicar después del commit, como las fotos.** Un proceso que muere entre el commit y la publicación pierde el aviso sin rastro.
- **Que el consumidor lea la orden en Compras.** Es SQL entre módulos para un dato que el evento ya trae.
- **Un método por defecto en `IInAppNotificationNames` para no tocar los dobles.** Un adaptador sin implementar daría `null` en silencio.

## Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| `PurchaseOrderWholesaleConfirmedEvent` | `PurchaseOrderReceivedEvent` en `P.Application/IPurchaseOrderEventPublisher.cs` |
| `PublishWholesaleConfirmed` | `PublishReceived` en `P.Infrastructure/Persistence/PurchaseOrderEventPublisher.cs` |
| Publicar desde el aplicador | `P.Application/WmsInboundClosedApplier.cs` (publica por el mismo puerto antes de guardar) |
| `PurchasesInAppConsumer` | `N.Infrastructure/InApp/PayrollInAppConsumer.cs` (un destinatario, clave semántica, log sin entrada) y `CanReceiveAsync` de `ProjectsInAppConsumer.cs` (scope propio) |
| `IPurchaseNoticeRecipients` | `N.Application/InApp/IProjectNoticeRecipients.cs` |
| `PurchaseNoticeRecipients` | `src/Bootstrapper/ProjectNoticeRecipients.cs` |
| `SupplierNamesAsync` y su uso en el mapper | `ConversationContactNamesAsync` y la rama `ConversationAssigned` |
| Pruebas del aplicador | `TP.UnitTests/WholesaleOrderEventApplierTests.cs` |
| Prueba del evento en la base | `TP.IntegrationTests/PurchaseOrderReceivedOutboxTests.cs` |
| Pruebas del mapper | `TN.UnitTests/InAppPayrollKindsTests.cs` |
| Pruebas del consumidor | `TN.IntegrationTests/InAppProjectSupportTests.cs` |
| Prueba de que el puerto resuelve | `TheProjectBillingNoticeRecipientsResolve` en `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: auditoría y outbox en la misma transacción; una prueba que sólo mira el status HTTP no basta.
- `CLAUDE.md` § Verificación: el implementador corre unitarias e integración filtrada por nombre; no corre el gate.
- `.claude/rules/mayorista-compras.md`: Compras consume los eventos del mayorista con su inbox y en su transacción; un fallo al crear
  productos no frena la confirmación (X2); un evento con la orden en borrador se reintenta (X8b); la foto se copia después del commit.
- `.claude/rules/projects.md`: un aviso dirigido a una persona pregunta si puede recibirlo, el módulo se pregunta aparte con
  `ITenantWorkGuard.IsModuleEnabledAsync`, y la prueba que espera «ningún aviso» registra la empresa con el módulo prendido.
- `.claude/rules/build-y-despliegue.md`: durante el rollout conviven pods viejos y nuevos. Sin migración ni hosted service nuevos, no se toca
  `MultiReplicaInventory`.
- `.claude/rules/sql-entre-modulos.md`: no aplica SQL nuevo; el nombre del proveedor sale de `IPurchasesSupplierLookup`.
- `.claude/rules/pruebas-y-entorno-local.md`: `$env:Seed__Enabled = "false"` en las corridas de integración.
- `.claude/rules/infra-valkey-sesiones.md`: por el hub viajan ids, nunca texto.

## Archivos

Crear:

| Archivo | Responsabilidad |
| --- | --- |
| `N.Application/InApp/IPurchaseNoticeRecipients.cs` | Puerto: si una persona puede recibir un aviso de Compras |
| `N.Infrastructure/InApp/PurchasesInAppConsumer.cs` | Convierte el evento en la entrada de quien creó la orden |
| `src/Bootstrapper/PurchaseNoticeRecipients.cs` | Adaptador: módulo, membresía activa y permiso |
| `TP.UnitTests/PurchaseOrderWholesaleConfirmedEventTests.cs` | Nombre y claves del evento que escribe el publicador real |
| `TN.UnitTests/InAppPurchasesKindsTests.cs` | Claves que sirve el mapper y el nombre del proveedor |
| `TN.IntegrationTests/InAppPurchaseApprovedTests.cs` | El consumidor real: entrada, repetición, destinatario, reintento y sin push |

Modificar:

| Archivo | Cambio |
| --- | --- |
| `P.Application/IPurchaseOrderEventPublisher.cs` | Record del evento y `PublishWholesaleConfirmed`; el comentario del puerto ya no habla de un solo evento |
| `P.Infrastructure/Persistence/PurchaseOrderEventPublisher.cs` | Implementa el método; los dos comparten un ayudante privado que arma el `PurchasesOutboxRecord` |
| `P.Infrastructure/Persistence/PurchasesInbox.cs` | Comentario de `PurchasesOutboxRecord`: nombra los dos eventos |
| `P.Application/WholesaleOrderEventApplier.cs` | Recibe `IPurchaseOrderEventPublisher` y publica al confirmar |
| `N.Domain/InAppNotificationKind.cs` | `WholesaleOrderApproved` al final, con su comentario |
| `N.Application/InApp/IInAppNotificationNames.cs` | `SupplierNamesAsync` |
| `N.Application/InApp/InAppNotificationMapper.cs` | Reúne los `supplierId`, pide sus nombres y sirve las claves |
| `N.Infrastructure/NotificationsInfrastructureExtensions.cs` | Registra `PurchasesInAppConsumer` |
| `src/Bootstrapper/InAppNotificationNames.cs` | Implementa `SupplierNamesAsync` con `IPurchasesSupplierLookup.FindManyAsync` |
| `src/Bootstrapper/Registration/NotificationsRegistration.cs` | Registra `IPurchaseNoticeRecipients` |
| `TP.UnitTests/PurchaseOrderReceivedEventTests.cs` | `RecordingPurchaseOrderEvents` guarda también las confirmaciones |
| `TP.UnitTests/WholesaleOrderEventApplierTests.cs` | Pasa el grabador al aplicador; pruebas nuevas |
| `TP.IntegrationTests/Linked/WholesaleOrderEventsTests.cs` | Evento en la base y recorrido hasta la campana |
| `TN.UnitTests/InAppBillingKindsTests.cs`, `InAppDtoAndParsingTests.cs`, `InAppHrKindsTests.cs`, `InAppPayrollKindsTests.cs`, `InAppProjectsKindsTests.cs`, `InAppWmsKindsTests.cs`, `InAppWmsTaskKindsTests.cs` | Su doble de `IInAppNotificationNames` implementa el método nuevo (vacío) |
| `TN.IntegrationTests/ConversationPushTests.cs` | `ThrowingNames` implementa el método nuevo (lanza) |
| `TN.IntegrationTests/InAppTestSupport.cs` | `RegisterPurchasesOwnerAsync`, y el registro de la empresa como parámetro de `AssertRetriedUntilThePortRecoversAsync` |
| `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` | El puerto nuevo resuelve |
| `README.md` | § «Mayorista: órdenes de compra vinculadas»: el evento, el aviso y el despliegue |
| `.claude/rules/mayorista-compras.md` | Regla del aviso (abajo, paso 9) |

`docs/estado.md` y su registro no van en la rama. `docs/glosario.md` no cambia: la tarjeta no trae términos.

## Pasos

Cada paso escribe primero la prueba, la ve fallar y guarda las dos salidas. Un commit por paso.

### Bloque 1: Compras publica la confirmación

**1. El contrato y el publicador.**
- Prueba (`PurchaseOrderWholesaleConfirmedEventTests`, unitaria): `ThePublisherWritesTheConfirmationWithItsContractKeys`. Con una orden
  `SentLinkedOrder` aprobada con una cantidad distinta, llama al `PurchaseOrderEventPublisher` real sobre
  `new PurchasesDbContextFactory().CreateDbContext([])` y lee `context.Outbox.Local`. Afirma, con literales: `EventName` es
  `"purchases.order.wholesale-confirmed.v1"`; el JSON tiene exactamente `createdByMemberId`, `occurredAt`, `purchaseOrderId`,
  `purchaseOrderNumber`, `supplierId`, `tenantId` y `withChanges`; `purchaseOrderNumber` es `"OC-0007"`; `createdByMemberId` es
  `PurchaseOrderTestData.MemberId`; `withChanges` es `true`; la correlación es el id de la orden.
- Cambio: el record con `From`, `void PublishWholesaleConfirmed(PurchaseOrder order, DateTimeOffset occurredAt)` en el puerto y su
  implementación. `RecordingPurchaseOrderEvents` suma `List<PurchaseOrderWholesaleConfirmedEvent> WholesaleConfirmed`.

**2. El aplicador publica sólo cuando confirma** (CA-1, CA-2, CA-3). Pruebas en `WholesaleOrderEventApplierTests`:
- `AnApprovalPublishesTheConfirmationToTheCreatorsTenant`: aprobada tal cual, un evento con `TenantId`, el id y el número de la orden,
  `SupplierId`, `MemberId`, `withChanges` falso y `occurredAt == Later`.
- `TheConfirmationSaysWhetherAnyLineChanged`, una teoría con cinco casos: igual → `false`; cantidad 1 en vez de 2 → `true`; precio
  `9999.99m` en vez de `11900m` → `true`; línea quitada → `true`; línea agregada → `true`. En los dos últimos, las demás líneas van iguales.
- `ARepeatedApprovalPublishesNothingElse`: la misma aprobación dos veces deja un solo evento.
- `AnIgnoredOrRetriedApprovalPublishesNothing`: otra moneda, otro pedido, otro mayorista, orden cancelada y orden en borrador; cero eventos.
- `ACancellationPublishesNoConfirmation`: anular una orden enviada no publica.
- `AFailedProductCreationStillPublishesTheConfirmation`: con `_writer.Failing`, la orden queda confirmada y hay un evento (X2).
- Cambio: `IPurchaseOrderEventPublisher events` en el constructor y `events.PublishWholesaleConfirmed(order, now)` junto a `Audit(...)`.

**3. El evento en la base, en la misma transacción** (CA-1). En `WholesaleOrderEventsTests` (integración):
- `ApprovingAnOrderLeavesOneConfirmationEventEvenIfTheApprovalIsRepeated`: aprueba con cambios y procesa; hay una fila con ese
  `event_name` y `correlation_id` de la orden, y su payload trae `withChanges` verdadero y el `MemberId` del comprador. Después inserta
  otro mensaje con el mismo payload de la aprobación y un id nuevo (el `INSERT` de `ACancellationForAnUnsentDraftIsRetriedWithTheCurveAndChangesNothing`
  sirve de modelo), procesa otra vez y sigue habiendo una sola fila.
- Si el paso 2 está bien, nace en verde. Para ver su rojo, quita un momento la llamada del aplicador y vuelve a ponerla con Edit.

Cierre del bloque: `Modules.Purchases.UnitTests` completo e integración con
`--filter "FullyQualifiedName~ApprovingAnOrderLeavesOneConfirmationEvent"`.

### Bloque 2: la campana avisa

**4. El tipo, sus claves y el nombre del proveedor.** Pruebas en `InAppPurchasesKindsTests` (unitarias):
- `TheApprovedOrderServesItsFourKeysWithTheSupplierNameOfToday`: guardado con `purchaseOrderId`, `purchaseOrderNumber`, `supplierId`,
  `withChanges: true` y un `total` de más; el doble de nombres dice «Mayorista Central». Sirve exactamente `purchaseOrderId`,
  `purchaseOrderNumber`, `supplierName` y `withChanges`, con `withChanges` booleano. Ni `supplierId` ni `total` salen.
- `ASupplierThatIsGoneHasANullName`: la clave `supplierName` está y es `null`.
- `AnotherKindDoesNotAskForSupplierNames`: con una entrada de otro tipo, un doble que lanza en `SupplierNamesAsync` no rompe la lista.
- Cambio: el valor del enum al final; `Task<IReadOnlyDictionary<Guid, string>> SupplierNamesAsync(Guid tenantId, IReadOnlyCollection<Guid>
  supplierIds, CancellationToken cancellationToken)` en el puerto; en el mapper, reunir los ids, pedirlos **sólo si hay** (una consulta por
  página) y pasar el diccionario a `DataOf`. `KeysOf` devuelve `["purchaseOrderId", "purchaseOrderNumber", "withChanges"]` y `supplierName`
  lo pone el `switch` de `DataOf`. Actualiza los ocho dobles y el adaptador `InAppNotificationNames`.

**5. El puerto del destinatario.**
- Prueba (`CompositionRootTests`): `ThePurchaseNoticeRecipientsResolve`, calcada de `TheProjectBillingNoticeRecipientsResolve`.
- Cambio: `Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)` en `IPurchaseNoticeRecipients`,
  el adaptador con `TenantModuleKeys.Purchases.Value` y `PurchasesPermissions.OrderRead`, y su registro.

**6. El consumidor** (CA-1, CA-4). Pruebas en `InAppPurchaseApprovedTests` (integración). El payload se arma serializando el
`PurchaseOrderWholesaleConfirmedEvent` real y su `EventName`, para que un cambio de nombre en Compras las ponga en rojo.
- `TheCreatorOfTheOrderGetsOneEntry`: otra persona de la empresa no recibe nada. Afirma miembro, `Kind`, `ResourceId`, `DedupeKey`
  (`purchase-order-approved:{id}`), las claves guardadas y un `notificationsChanged` para esa persona. Otro mensaje con el mismo contenido
  se procesa y no agrega entrada ni aviso en vivo.
- `ACreatorWhoCannotReadPurchaseOrdersGetsNothing`: membresía suspendida, retirada, sin `purchases.order.read`, inexistente y de otra
  empresa. Cero entradas en las dos empresas y todos los mensajes procesados.
- `ATenantWithPurchasesOffGetsNothing`: con `RegisterOwnerAsync` (sin el módulo), cero entradas y mensaje procesado.
- `AFailedRecipientReadIsRetried`: `AssertRetriedUntilThePortRecoversAsync<IPurchaseNoticeRecipients>`, registrando la empresa con
  `RegisterPurchasesOwnerAsync`.
- Cambio: `PurchasesInAppConsumer` y su registro después de `ProjectsInAppConsumer`. Un payload sin una clave obligatoria lanza
  (`GetProperty`), como en los demás. Sin destinatario, un log `Information` sólo con el id del mensaje y el consumidor.
- `RegisterPurchasesOwnerAsync` prende `purchases` **y** `suppliers` (su dependencia; `catalog` ya viene): sólo con `purchases` el módulo no
  queda efectivo. Comparte un ayudante privado con `RegisterProjectsOwnerAsync`.

**7. Sin push, correo ni WhatsApp** (CA-5).
- Prueba (`InAppPurchaseApprovedTests`): `TheApprovedOrderNeverLeavesTheBell`. Host con `Notifications:Push:Provider = log`, porque con
  `off` nadie escribe filas y la prueba no diría nada. Drena el evento y afirma: una entrada en la campana y cero filas de
  esa empresa en `notifications.push_deliveries` y en `notifications.task_notice_escalations` (el WhatsApp y el correo de un aviso sin leer).
  Los correos directos los mira el paso 8, cuyo host sí corre sus workers.
- Nace en verde: fija el criterio. No necesita código.

**8. El recorrido completo** (CA-1, CA-3, CA-4). En `WholesaleOrderEventsTests` (integración):
- `TheCreatorReadsInTheBellThatTheOrderWasApprovedWithChanges`: el comprador crea y envía, el mayorista quita una línea y aprueba,
  `ProcessEventsAsync`. Ese host sí corre `NotificationsDeliveryWorker`, así que la prueba consulta
  `GET /api/v1/tenants/{comprador}/notifications` hasta que aparece la entrada, con tope de 30 segundos. Afirma `kind`, el id y el número de
  la orden, `supplierName` igual a `confirmed.Supplier.Name` y `withChanges` verdadero. La campana del mayorista no trae ningún
  `WholesaleOrderApproved`. Y en
  `notifications.inbox_messages` el mensaje del evento nuevo tiene una sola fila, la de `notifications.in-app.purchases`: ningún worker de
  correo lo reclamó (CA-5).

**9. Documentación.**
- `README.md`, en «Mayorista: órdenes de compra vinculadas», después de «Aprobar»: el evento con sus campos, el aviso con sus cuatro claves
  (`supplierName` puede ser `null`), quién lo recibe, que no hay otro canal y los tres límites del despliegue.
- `.claude/rules/mayorista-compras.md`, una viñeta: el aviso sale de `purchases.order.wholesale-confirmed.v1`, publicado sólo cuando
  `ApplyWholesalerApproval` devolvió `true`; nunca de `quotations.order.wholesale-approved.v1`; pasa por `IPurchaseNoticeRecipients`; el
  nombre del proveedor se lee al servir.

Cierre del bloque: `Modules.Notifications.UnitTests`, `Modules.Purchases.UnitTests` y `ArchitectureTests` completos; integración filtrada
por `InAppPurchaseApprovedTests` y por
`TheCreatorReadsInTheBellThatTheOrderWasApprovedWithChanges`; y una vez las clases `WholesaleOrderEventsTests` e `InAppWholesaleTests` (el
aviso del mayorista no cambia).

## Atajos prohibidos

- Colgar el aviso de `quotations.order.wholesale-approved.v1`, o ampliar `WholesaleInAppConsumer` para eso.
- Publicar después del commit, o antes de saber si `ApplyWholesalerApproval` confirmó.
- Recalcular `withChanges` en el aplicador o en el consumidor.
- Un `catch` alrededor de la publicación o de la pregunta por el destinatario: pierde el aviso sin rastro.
- Mandar el aviso a otra persona, o a los administradores, cuando quien creó la orden no puede recibirlo.
- Leer `tenancy.memberships`, `suppliers.*` o `purchases.*` con SQL desde Notifications.
- Implementar `SupplierNamesAsync` por defecto en la interfaz, o guardar el nombre del proveedor en la entrada.
- Repetir `INSERT INTO tenancy.tenant_modules` en cada prueba en vez de usar el ayudante.
- Una prueba de destinatarios con un doble de `IPurchaseNoticeRecipients`: seguiría en verde con el adaptador roto.
- Insertar el valor del enum en la mitad.

## Lo que queda al criterio del implementador

- Los nombres del ayudante privado del publicador y del de `InAppTestSupport`.
- Cómo armar los casos de la teoría del paso 2 (datos o funciones), si los cinco se leen por separado al fallar.
- El intervalo de la espera del paso 8, dentro del tope.
- La redacción de comentarios, README y regla, con lo que pide el paso 9.
