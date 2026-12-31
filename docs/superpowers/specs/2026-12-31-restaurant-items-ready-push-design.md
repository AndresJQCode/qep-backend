# 982 - Restaurante: avisar al celular del mesero cuando sus platos están listos

- **Tarjeta:** https://trello.com/c/V3C7IvXf (`[backend]`, rebanada 5 de 6) · **Clase:** compleja
- **Rama:** `feature/restaurant-items-ready-push-982` · **Habilita:** https://trello.com/c/5Fvknktt
- **Parte de:** el spec 909 (`2026-12-30-restaurant-kitchen-909-design.md`) y el push de mensaje entrante
  (`2026-12-04-push-mensaje-entrante-design.md`). Lo que no se nombra aquí sigue como allá.

## Qué y por qué

Cuando cocina marca un plato listo, quien envió la comanda recibe un aviso en su celular: «Mesa 7: platos listos». Hoy la única señal es
el cambio en el salón, y hay que estar mirándolo.

**Prototipo:** https://claude.ai/artifact/9hC3c71YrxiFeorJHxjomP, mesa `6-aviso`.

Necesidad: https://trello.com/c/lIma5Lxu

Evidencia: ninguna

**Pedido literal del owner** (2026-12-31, comentario de la necesidad):

> quiero que en la app el camarero pueda abrir mesa para mesa restaurante, analiza bien que la ui sea muy amigable para el camarero y
> fácil de usar si perder en diseño

Sobre el aviso no hay frase propia: la pregunta P2 («aviso de platos listos») quedó sin contestar, se tomó la recomendación y el owner
respondió `APROBADO` al conjunto el mismo día.

**Criterios de aceptación** (de la tarjeta):

| CA | Criterio | Pasos |
| --- | --- | --- |
| CA-1 | Marcar listo un plato de la comanda de Laura crea un envío para Laura, y ninguno para los demás meseros | 1, 7, 10 |
| CA-2 | Repetir «listo» sobre el mismo plato no crea otro envío | 1, 7, 10 |
| CA-3 | Entregado antes de enviar, módulo apagado, membresía inactiva o sin permiso: no se envía y queda el motivo | 6, 8, 9 |
| CA-4 | Los push de WMS y de Mensajería siguen iguales, con sus pruebas en verde | 3, 4, 5, 9 |
| CA-5 | El token del celular y el nombre de la mesa no van a los logs | 10 |

Escenarios de la tarjeta: ninguno. De la necesidad habilita E10 (cocina marca listo, llega «Mesa 7: platos listos» y al tocarlo se abre
la cuenta).

**Fuera de esta rebanada:** mostrar el aviso (Android), la campana de la web, avisar a otros meseros o a caja.

## Diseño

```
POST /items/{id}/ready → MarkCheckItemReadyHandler ─(misma transacción)─► platform.outbox_messages  pos.check-item.ready.v1
NotificationsDeliveryWorker (una vuelta)
  ├─ RestaurantPushConsumer (InAppOutboxConsumer, sólo push) ─► notifications.push_deliveries (0 o 1 fila para el mesero)
  └─ PushDeliveryProcessor ─► compuerta por kind → ¿le queda algo listo? y nombre de la mesa → dispositivos → FCM
```

### Piezas

| Pieza | Capa | Patrón del repo |
| --- | --- | --- |
| `ICheckItemEventPublisher`, `CheckItemEvents`, `CheckItemReadyEvent` | Pos.Application/Restaurant | Puerto de eventos de integración, como `IPosSaleEventPublisher` |
| `CheckItemEventPublisher` | Pos.Infrastructure/Persistence/Restaurant | Proyección de escritura del outbox (`PosOutboxMessage`) |
| `IReadyItemsReader` y `ReadyItemsReader` | Pos.Application / Pos.Infrastructure | Lector sin rastreo, como `IKitchenBoardReader` |
| `RestaurantPushEvents` | Notifications.Application | Copia del nombre del evento, con prueba de paridad, como `ProjectTimerEvents` |
| `RestaurantPushConsumer` | Notifications.Infrastructure/InApp | `InAppOutboxConsumer` sólo push, como `ConversationsPushConsumer` |
| `PushDelivery.RestaurantCheckId`, `PushKinds.RestaurantItemsReady`, `PushSkipReasons.NothingReady` | Notifications.Domain | Tercer destino de una entrega |
| `IPushRecipientGate` con un caso y un método más | Notifications.Application; adaptador en Bootstrapper | Compuerta por `kind` |
| `FcmMessages.ForRestaurantCheck` | Notifications.Infrastructure/Push | Una rama de `Build` por destino |

Notifications no referencia Pos ni al revés: el evento se lee por nombre y la consulta entra por `IPushRecipientGate`, que Bootstrapper
adapta con `IReadyItemsReader`. No hay referencia nueva entre módulos ni prueba de `tests/ArchitectureTests/` que cambie.

### Contrato del push (FCM HTTP v1, sólo datos, sin bloque `notification`)

| Clave de `data` | Valor | Siempre |
| --- | --- | --- |
| `kind` | `RestaurantItemsReady` | sí |
| `tenantId` | guid, formato `D` | sí |
| `checkId` | guid de la cuenta de mesa, formato `D` | sí |
| `tableName` | nombre vigente de la mesa, una línea, hasta 40 caracteres | sí |

- Android: prioridad alta, `collapse_key` = `checkId`, TTL de **10 minutos**.
- El `tag` de la notificación (`checkId`) lo pone la app, porque el mensaje no trae bloque `notification`.
- Nunca viajan platos, precios, nombres de personas, `taskId`, `warehouseId`, `conversationId`, `contactName` ni `notificationId`.
- `tableName` pasa por la misma regla de una línea del contacto: cualquier tramo de espacios o saltos queda en un espacio, se recorta y no
  parte un par sustituto. El salón ya exige nombre no vacío de hasta 40 caracteres (`ReplaceFloorLayoutValidator`), pero admite un salto de línea.
  Si aun así llegara vacío, viaja `Mesa`: la app descarta un mensaje incompleto y el mesero no se enteraría.

### Evento de outbox

`pos.check-item.ready.v1`, `CorrelationId` = `checkId`, `OccurredAt` = el `now` del caso de uso. Payload en camelCase, sólo ids:

```json
{ "tenantId": "uuid", "checkId": "uuid", "itemId": "uuid", "waiterId": "uuid", "occurredAt": "2026-12-31T18:05:00+00:00" }
```

`waiterId` es `KitchenRound.WaiterId` de la comanda **de ese plato**, no `TableCheck.WaiterId` (quien abrió la mesa). Es una
**membresía**: `MemberId` sale de `PosCashierResolver`, y `push_deliveries.member_id` y `push_devices.member_id` también son membresías.
No hay que traducir nada.

Se publica dentro de `if (check.MarkItemReady(...))`, antes de `SaveChangesAsync`: sale con el plato y su auditoría, o no sale. Repetir
«listo» devuelve `false` y no publica. Un plato que no pasa por cocina responde `invalid_status` antes de llegar ahí.

### De evento a envío: `RestaurantPushConsumer`

`Consumer` = `notifications.push.restaurant`. `BuildAsync` devuelve `[]`, `RunsHookWithoutEntries` devuelve `true`, y `OnInsertedAsync`:

1. Con `Push:Provider = off`, no escribe nada.
2. Lee del payload `tenantId`, `checkId`, `itemId` y `waiterId`.
3. Escribe a lo sumo una fila, con esta sentencia (`created` = `now` en UTC, `since` = `created - GroupingWindow`,
   `dedupeKey` = `restaurant-item-ready:{itemId:D}`, `GroupingWindow` = 15 s):

```sql
INSERT INTO notifications.push_deliveries
    (id, tenant_id, member_id, kind, restaurant_check_id, dedupe_key, status, attempts, claimed_until, created_at)
SELECT {id}, {tenantId}, {waiterId}, {kind}, {checkId}, {dedupeKey}, 'Pending', 0,
       (SELECT max(recent.created_at) + {GroupingWindow} FROM notifications.push_deliveries AS recent
         WHERE recent.tenant_id = {tenantId} AND recent.member_id = {waiterId} AND recent.restaurant_check_id = {checkId}
           AND recent.status IN ('Pending', 'Sent') AND recent.created_at > {since}),
       {created}
 WHERE NOT EXISTS (
        SELECT 1 FROM notifications.push_deliveries AS waiting
         WHERE waiting.tenant_id = {tenantId} AND waiting.member_id = {waiterId} AND waiting.restaurant_check_id = {checkId}
           AND waiting.status = 'Pending' AND waiting.attempts = 0)
ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING
```

**Agrupación.** El primer aviso de una cuenta sale en la misma vuelta, sin esperar. Los siguientes de esa cuenta y ese mesero, dentro
de los 15 s de creado el anterior, esperan en **una** fila con `claimed_until` a futuro, el mecanismo que ya usan `RetryAt` y
`DeferForPresence`. Los que llegan mientras esa fila espera no crean otra. Cuando sale, se vuelve a mirar qué queda listo: si el mesero ya
entregó todo, no suena. El bucle despierta con el timbre del outbox o a los 30 s, así que el segundo aviso puede tardar hasta unos 45 s
después del primero; el primero ya lo mandó a cocina por esa mesa.

**Por qué no se pierde un plato.** Sólo se omite la fila si hay otra que **nadie ha reclamado** (`attempts = 0`). El reclamo suma el
intento antes de preguntar qué está listo, y el plato quedó guardado en la misma transacción que su evento: si la sentencia vio la
otra fila sin reclamar, esa fila preguntará después y verá este plato. Una fila ya reclamada (`attempts >= 1`) pudo haber preguntado antes,
y por eso no tapa a la nueva. No quites la condición de `attempts`.

### Quién recibe y cuándo se revalida

El destinatario lo fija Pos en el evento. Notifications revalida todo en cada intento, justo antes de enviar, en este orden:

| Orden | Condición | Quién la mira | Si no se cumple |
| --- | --- | --- | --- |
| 1 | Membresía activa en ese tenant | `IPushRecipientGate.SkipReasonAsync` | `Skipped`, `member_inactive` |
| 2 | Módulo `restaurant` prendido | igual | `Skipped`, `module_off` |
| 3 | `restaurant.table.serve` en sus roles de hoy | igual | `Skipped`, `forbidden` |
| 4 | Le queda en esa cuenta abierta algún plato listo sin entregar, de **sus** comandas | `IPushRecipientGate.FindReadyTableAsync` | `Skipped`, `nothing_ready` (nuevo) |
| 5 | Tiene algún dispositivo, por tenant y miembro | `PushDeliveryProcessor`, sin cambio | `Skipped`, `no_device` |

La fila 4 trae también el nombre de la mesa, de la misma lectura:

```csharp
// Notifications.Application/Push/IPushSender.cs
Task<PushReadyTable?> FindReadyTableAsync(Guid tenantId, Guid memberId, Guid checkId, CancellationToken cancellationToken);
public sealed record PushReadyTable(string TableName);

// Pos.Application/Restaurant/IReadyItemsReader.cs
/// El nombre de hoy de la mesa si a ese mesero le queda algún plato listo en esa cuenta abierta; null si no.
Task<string?> FindTableNameAsync(Guid tenantId, TableCheckId checkId, MemberId waiter, CancellationToken cancellationToken);
```

`ReadyItemsReader` es una consulta EF sin rastreo: cuenta por tenant e id, `Status == Open`, con alguna comanda de `WaiterId == waiter` que
tenga un plato en `CheckItemStatus.Ready`, y el nombre de `DiningTable` con *left join* (la foto `TableName` si la mesa ya no está), la regla
de `TableCheckDetails.TableNameAsync` para una cuenta abierta. No toma candados. No uses `ready_items_count`: cuenta los de todos.

Si esa consulta **falla**, no se atrapa: la fila conserva su reclamo y se reintenta a los 2 minutos, hasta 3 intentos. No es como el nombre
del contacto, porque sin ella no se sabe si el aviso todavía es cierto.

La **presencia no se mira** (la condición de hoy sólo cubre filas con campana o conversación, y no se toca).

### Casos

| Caso | Resultado |
| --- | --- |
| Platos de la misma cuenta, comandas de Laura y de Andrés | Un evento por plato con su propio mesero; cada fila y cada agrupación son de un mesero. A Laura no le suena por un plato de Andrés |
| Laura entregó lo suyo y queda uno listo de Andrés | A Laura, `nothing_ready` |
| Repetir «listo», también dos a la vez | Un evento: el candado de la cuenta y `MarkItemReady` = `false` |
| Deshacer «listo» | No existe en el dominio: `Ready` sólo pasa a `Served` o `Cancelled`. Por eso la llave es el plato |
| Cancelar o entregar antes de enviar | `nothing_ready` si era lo último listo de ese mesero; si le queda otro, se envía |
| Cuenta movida o mesa renombrada | Sale el nombre vigente al enviar |
| Cuenta liberada o cobrada | `nothing_ready`: ya no está abierta |
| Varios celulares | Se envía a todos (hasta 10); con uno aceptado queda `Sent` |
| Ninguno | `no_device` |
| Token inválido | `DeleteDevice` borra ese dispositivo; si todos lo eran, `all_devices_dead` |
| Quien marca listo es el mismo mesero | También se le avisa: el criterio no lo exceptúa |
| Fallo transitorio de FCM | Reintento a los 30 y 60 s, y cada uno revalida los cinco puntos: tarde nunca es falso |
| Backend caído un rato | El evento se toma si tiene menos de 24 h (`MaxEventAge`), y sólo sale si el plato sigue listo |
| Empresa en eliminación | Sin fila; las que ya existían no se tocan y las borra el purgador |
| `Provider = off` | El evento se escribe y se marca procesado; ninguna fila |

**Un fallo del consumidor no bloquea a nadie:** tiene su propio reclamo, sus intentos (3) y su inbox, y `InAppOutboxConsumer` aísla
cada mensaje. Marcar listo sólo depende de escribir en el outbox, como ya depende de la auditoría.

### Qué se guarda, logs y retención

- `notifications.push_deliveries` gana `restaurant_check_id uuid NULL`. Guarda ids, `kind`, estado, motivo, intentos y fechas. **El nombre
  de la mesa no se guarda** ni ahí ni en el outbox: sólo pasa por memoria hacia FCM.
- Logs: `LogPushSender` y `FcmPushSender` suman `CheckId` a sus mensajes, que siguen sólo con ids. Nadie registra un `PushMessage` entero,
  porque su `ToString` trae el nombre.
- Retención: la de hoy por `created_at` (`PurgeDeliveriesAsync`, 90 días). Purga de empresa: `NotificationsTenantDataPurger` borra por
  `tenant_id`, y `TenantOutboxPurge` borra el evento por su `tenantId`. No nace nada que purgar aparte.

### Migración `AddRestaurantPushDeliveries` (Notifications)

`Up`: quita `CK_push_deliveries_target`, agrega `restaurant_check_id` nullable y vuelve a poner el `CHECK`, más amplio:

```sql
(task_id IS NOT NULL AND warehouse_id IS NOT NULL) OR conversation_id IS NOT NULL OR restaurant_check_id IS NOT NULL
```

Revisión del `Up`: sin `DELETE`, `UPDATE`, `DROP` de tabla o columna ni conversión. Toda fila que cumplía el `CHECK` viejo cumple el nuevo.
Es aditiva. El `Down` (sólo rollback manual) quita el `CHECK`, borra las filas que sólo tienen `restaurant_check_id`, quita la columna y repone el
`CHECK` anterior. Sin índice nuevo: las subconsultas entran por `UX_push_deliveries_dedupe` (`tenant_id`, `member_id`).

### Rollout

Producción corre con `replicas: 1` y `maxSurge: 1`: hay un rato con un pod viejo y uno nuevo.

- **Marcar listo en el pod viejo:** no escribe evento y ese plato no avisa. Lo ve en el salón, como hoy.
- **Evento con un pod viejo:** no lo conoce y no lo reclama. Lo toma el nuevo.
- **Fila nueva reclamada por un pod viejo:** la compuerta vieja trata el `kind` como tarea de WMS. Sin `wms` la deja en `Skipped`
  (`module_off`) y ese aviso se pierde; con `wms`, `FcmMessages.Build` lanza, la fila queda reclamada 2 minutos y la retoma el nuevo. Se
  acepta: dura lo que el rollout, no afecta otros envíos y el salón sigue mostrando la mesa. Igual en un rollback.
- La app vieja que reciba el `kind` nuevo es asunto de https://trello.com/c/5Fvknktt; el backend sale primero.

**Límite de FCM a tener presente** (documentación «Throttling and quotas», leída el 2026-12-31): los mensajes con `collapse_key` admiten
una ráfaga de 20 por app y dispositivo, y después uno cada 3 minutos; y cada token maneja 4 llaves a la vez. La agrupación baja el número de
envíos. Si en un turno muy cargado los avisos llegan tarde, la salida es quitar `CollapseKey` sólo en esta rama: la app ya reemplaza por `tag`.

### Decisiones

Decisión tomada: el primer aviso sale de inmediato y los siguientes de la misma cuenta y mesero se agrupan 15 s; alternativa: un envío por plato, o esperar siempre unos segundos; se deshace con: escribir `claimed_until` nulo y quitar el `NOT EXISTS`; fuente: `PushDeliveryProcessor.ClaimAsync`, `NotificationsDeliveryWorker` (despierta hasta 30 s después, así que esperar siempre enfría el plato) y el límite de 20 mensajes colapsables de FCM.

Decisión tomada: «queda algo listo sin entregar» se mira por mesero dentro de la cuenta; alternativa: por cuenta, con `ready_items_count`; se deshace con: quitar el filtro de `WaiterId` en `ReadyItemsReader`; fuente: la regla «lo recibe sólo quien envió la comanda»: por cuenta, a Laura le sonaría por un plato de Andrés.

Decisión tomada: la presencia no detiene este aviso; alternativa: esperar 45 s y omitirlo si tiene QEP abierto, como una conversación; se deshace con: sumar `RestaurantCheckId` a la condición de presencia de `PushDeliveryProcessor`; fuente: la tarjeta de Android («con esa cuenta abierta en pantalla no se muestra» lo decide la app), que el salón abierto no suena, y el precedente de la urgente libre de WMS.

Decisión tomada: también se le avisa si quien marca listo es el mismo mesero; alternativa: excluir al actor, como WMS; se deshace con: no publicar cuando `member == round.WaiterId`; fuente: CA-1, que no trae excepción.

Decisión tomada: TTL de 10 minutos; alternativa: los 30 de una tarea; se deshace con: cambiar `FcmMessages.RestaurantTimeToLive`; fuente: `FcmMessages`; un celular que vuelve a tener red media hora después recibiría un aviso de platos ya entregados, y FCM no revalida.

Decisión tomada: el nombre de la mesa se lee al enviar y no viaja en el evento ni se guarda; alternativa: la foto en el evento; se deshace con: agregarlo al payload; fuente: `TableCheckDetails.TableNameAsync`, `KitchenBoardReader` y el precedente de `contactName`.

Decisión tomada: un nombre vacío viaja como `Mesa`; alternativa: omitir la clave o no enviar; se deshace con: quitar la constante; fuente: `ReplaceFloorLayoutValidator` (hoy no puede pasar) y la tarjeta de Android, que descarta un mensaje incompleto.

Decisión tomada: columna propia `restaurant_check_id` y `CHECK` ampliado; alternativa: guardar la cuenta en `conversation_id` o en `dedupe_key`; se deshace con: el `Down`; fuente: `AddConversationPushDeliveries`, y que `conversation_id` prende la presencia y la búsqueda del contacto.

Decisión tomada: la consulta de lo listo entra por un método más de `IPushRecipientGate`; alternativa: un puerto nuevo de Notifications; se deshace con: moverlo a su interfaz; fuente: `.claude/rules/wms.md`, que pide usar el puerto existente, y `ListConversationReadersAsync`.

Decisión tomada: un evento por plato, `pos.check-item.ready.v1`, con puerto propio; alternativa: uno por comanda, o sumarlo a `IPosSaleEventPublisher`; se deshace con: renombrarlo antes de desplegar; fuente: `MarkCheckItemReadyHandler` marca de a uno, e `IPosSaleEventPublisher` es el contrato de la venta con el WMS.

Decisión tomada: `nothing_ready` como motivo único de entregado, cancelado, liberado o cobrado; alternativa: un motivo por caso, o reusar `read`; se deshace con: devolver el motivo desde la lectura; fuente: `PushSkipReasons`, y que para el mesero es lo mismo: no hay nada que recoger.

**Descartado:**

- **Llamar a `IPushSender` o escribir en `push_deliveries` desde el handler (camino corto):** ata marcar listo a otro módulo y a FCM, y se
  salta el outbox que la tarjeta exige.
- **Sumar el evento a `ConversationsPushConsumer` o a `WmsInAppConsumer`:** un fallo de un módulo gastaría los intentos del otro.
- **Un temporizador o un worker para agrupar:** `claimed_until` ya lo hace, sin estado por pod ni entrada en `MultiReplicaInventory`.
- **SQL crudo desde Bootstrapper sobre `pos.check_items`:** un renombre compilaría y rompería; el lector de Pos es EF tipado.
- **Entrada en la campana:** fuera de la rebanada.

### Desviaciones al implementar

- `AFailedReadIsRetriedAndNotSent` pone detrás de `SwitchablePort` a `IReadyItemsReader` y no a `IPushRecipientGate`: la compuerta
  apagada fallaría ya en `SkipReasonAsync` y la prueba seguiría en verde aunque alguien atrapara la falla de la lectura de lo listo.
- `CheckItemEvents.Ready` es una fábrica pública, como `PosSaleEvents.Created`: el publicador y el doble de las unitarias arman el
  mismo payload, con la regla de qué mesero va en un solo sitio.
- La ventana de agrupación cuenta desde `COALESCE(completed_at, created_at)` de las filas `Pending` o `Sent`, y no desde
  `created_at`: una fila que esperó y salió tarde dejaba que la siguiente sonara casi de inmediato. Cambia la sentencia de «De evento
  a envío» y la columna `since` se compara con esa misma expresión.
- Antes del `INSERT` el consumidor toma `pg_advisory_xact_lock(AdvisoryLockNamespaces.RestaurantReadyPush, hashtext(tenantId:waiterId:checkId))`,
  dentro de la transacción del gancho: sin él, dos réplicas con dos platos a la vez creaban dos avisos inmediatos.

## Código a imitar

| Pieza nueva | Imita |
| --- | --- |
| Puerto, constantes y payload del evento | `src/Modules/Pos/Modules.Pos.Application/IPosSaleEventPublisher.cs` |
| `CheckItemEventPublisher` | `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/PosSaleEventPublisher.cs` |
| `ReadyItemsReader` | `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/Restaurant/KitchenBoardReader.cs` (el *left join* de la mesa) |
| `RestaurantPushEvents` y su paridad | `src/Modules/Notifications/Modules.Notifications.Application/ProjectTimerEvents.cs`, `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectTimerEventParityTests.cs` |
| `RestaurantPushConsumer` | `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/ConversationsPushConsumer.cs` |
| Fábrica y columna de `PushDelivery` | `PushDelivery.CreateForConversation` y `NotificationsDbContext.ConfigurePushDeliveries` |
| Migración | `…/Persistence/Migrations/20261205040651_AddConversationPushDeliveries.cs` |
| Rama de FCM | `FcmMessages.ForConversation` y `ContactName` |
| Compuerta | `src/Bootstrapper/PushRecipientGate.cs` |
| Pruebas de integración del push | `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/ConversationPushTests.cs` (su `Rig`) |
| Prueba de logs | `tests/Modules/Pos/Modules.Pos.IntegrationTests/RestaurantRoundDraftNoLeakTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`: el `Up` nunca borra datos; TDD; capas; aislamiento por tenant en doble capa; outbox en la misma transacción; edita los
  `.cs` con la herramienta de edición.
- `.claude/rules/wms.md`: el camino del push. Orden del re-chequeo, agregar el `kind` a la compuerta, dispositivos por tenant **y** miembro,
  el token nunca en logs, `RunsHookWithoutEntries` exige un gancho idempotente, cuerpo fijo porque `INVALID_ARGUMENT` borra el dispositivo.
- `.claude/rules/quotations-pos-catalog.md`: candados del salón y la cuenta; el plato se lee después del candado; los avisos en vivo van tras
  el commit y no cambian.
- `.claude/rules/build-y-despliegue.md`: expand/contract, migración con el factory de diseño, un argumento calculado en un log rompe el build.
- `.claude/rules/infra-valkey-sesiones.md`: el consumidor entra al bucle que ya escucha `DoorbellQueues.Outbox`; no abre otro.
- `.claude/rules/sql-entre-modulos.md`: no hay SQL entre módulos nuevo, a propósito.
- `.claude/rules/pruebas-y-entorno-local.md` y `CLAUDE.md` § Verificación: integración filtrada por nombre; el RED puede ser de compilación.
- `docs/glosario.md`: plato, comanda, cuenta de mesa, mesero. No hay términos nuevos.

## Archivos

`N/` = `src/Modules/Notifications/`, `P/` = `src/Modules/Pos/`, `T/` = `tests/Modules/`.

**Crear**

| Archivo | Responsabilidad |
| --- | --- |
| `P/Modules.Pos.Application/Restaurant/ICheckItemEventPublisher.cs` | Puerto, nombre del evento y su payload |
| `P/Modules.Pos.Application/Restaurant/IReadyItemsReader.cs` | Puerto de lectura de lo listo de un mesero |
| `P/Modules.Pos.Infrastructure/Persistence/Restaurant/CheckItemEventPublisher.cs` | Escribe el evento en el outbox |
| `P/Modules.Pos.Infrastructure/Persistence/Restaurant/ReadyItemsReader.cs` | La consulta y el nombre vigente |
| `N/Modules.Notifications.Application/RestaurantPushEvents.cs` | Copia del nombre del evento |
| `N/Modules.Notifications.Infrastructure/InApp/RestaurantPushConsumer.cs` | Del evento a la fila, con la agrupación |
| `N/Modules.Notifications.Infrastructure/Persistence/Migrations/*_AddRestaurantPushDeliveries.cs` y su `Designer` | Columna y `CHECK` |
| `T/Pos/Modules.Pos.UnitTests/Restaurant/CheckItemEventsTests.cs` | Cuándo se publica y qué lleva |
| `T/Pos/Modules.Pos.IntegrationTests/RestaurantReadyItemsReaderTests.cs` | El lector contra Postgres |
| `T/Notifications/Modules.Notifications.IntegrationTests/RestaurantPushTests.cs` | Consumidor, envío, motivos, punta a punta y logs |
| `tests/Bootstrapper/Bootstrapper.UnitTests/CheckItemReadyEventParityTests.cs` | Paridad del nombre |

**Modificar**

| Archivo | Responsabilidad |
| --- | --- |
| `P/Modules.Pos.Application/Restaurant/MarkCheckItemReady.cs` | Publicar antes de guardar |
| `P/Modules.Pos.Infrastructure/PosInfrastructureExtensions.cs` | Registrar publicador y lector |
| `N/Modules.Notifications.Domain/PushDelivery.cs` | Destino, `kind`, motivo y fábrica |
| `N/Modules.Notifications.Application/Push/IPushSender.cs` | `PushMessage` y `IPushRecipientGate` |
| `N/Modules.Notifications.Infrastructure/Persistence/NotificationsDbContext.cs` y el snapshot | Columna y `CHECK` |
| `N/Modules.Notifications.Infrastructure/Push/FcmMessages.cs` | Rama de la cuenta y regla común de una línea |
| `N/Modules.Notifications.Infrastructure/Push/PushDeliveryProcessor.cs` | Preguntar lo listo y armar el mensaje |
| `N/Modules.Notifications.Infrastructure/Push/FcmPushSender.cs`, `LogPushSender.cs` | `CheckId` en los logs |
| `N/Modules.Notifications.Infrastructure/NotificationsInfrastructureExtensions.cs` | Registrar el consumidor |
| `src/Bootstrapper/PushRecipientGate.cs` | El caso nuevo y `FindReadyTableAsync` |
| `T/Pos/Modules.Pos.UnitTests/Restaurant/RestaurantTestDoubles.cs`, `KitchenHandlersTests.cs`, `RestaurantRealtimeTests.cs` | Doble del publicador y el constructor nuevo |
| `T/Notifications/Modules.Notifications.UnitTests/FcmPushSenderTests.cs`, `PushDeliveryDomainTests.cs`, `NotificationsDbContextMappingTests.cs` | Casos nuevos y el `CHECK` ampliado |
| `T/Notifications/Modules.Notifications.IntegrationTests/NotificationsMigrationTests.cs` | `Up`, `Down` y `CHECK` |
| `README.md` | «Aviso al celular» en § Restaurante: contrato, motivos y agrupación; enlace a este spec |
| `.claude/rules/wms.md` | El tercer destino de `push_deliveries`, su compuerta y que no mira presencia |
| `.claude/rules/quotations-pos-catalog.md` | El evento de listo, su `waiterId` y la condición `attempts = 0` |

`docs/estado.md` no va en la rama: se actualiza en `develop`, al mergear.

## Pasos

RED con el build o con las unitarias; la integración corre en GREEN, filtrada por nombre. Un commit por paso.

### Bloque 1: Pos avisa y el push sabe de cuentas de mesa

**1. Marcar listo publica el evento.** (CA-1, CA-2)
- Pruebas en `CheckItemEventsTests`, con `RestaurantWorld` y un `RecordingCheckItemEvents` nuevo en `RestaurantTestDoubles.cs`:
  - `MarkingReadyTellsWhoSentTheRound`: la cuenta la abrió Laura y la segunda comanda la envió otro `MemberId`. Marcar un plato de cada una
    publica dos eventos, cada uno con el mesero de **su** comanda, el `checkId`, el `itemId` y `RestaurantWorld.Now`.
  - `MarkingReadyTwicePublishesOnce`: el mismo plato dos veces; un evento. Entregado después de listo y marcado otra vez: sigue en uno.
  - `ARejectedMarkPublishesNothing`: un plato cancelado y uno con `SkipsKitchen`; `restaurant.item.invalid_status` y cero eventos.
  - `ThePayloadCarriesOnlyIds`: con el `CheckItemEventPublisher` real sobre `PosDbContextFactory`, como `PosSaleEventsTests`; el nombre es
    `pos.check-item.ready.v1`, `CorrelationId` es la cuenta y las claves del JSON son exactamente `checkId`, `itemId`, `occurredAt`, `tenantId`
    y `waiterId`.
- Cambio: `void PublishReady(KitchenRound round, CheckItem item, DateTimeOffset occurredAt)` en `ICheckItemEventPublisher`;
  `CheckItemEvents.ReadyEventName`; `CheckItemReadyEvent(Guid tenantId, Guid checkId, Guid itemId, Guid waiterId, DateTimeOffset occurredAt)`.
  El handler recibe `ICheckItemEventPublisher checkItemEvents` después de `auditPublisher`, busca la comanda (la línea `var round = …` sube) y
  llama `PublishReady` entre la auditoría y `SaveChangesAsync`. Registro en `PosInfrastructureExtensions`.

**2. Qué le queda listo a un mesero.** (CA-3)
- Pruebas en `RestaurantReadyItemsReaderTests`, sembradas como `RestaurantKitchenPersistenceTests`:
  - `OnlyTheReadyItemsOfThatWaiterCount`: una comanda de Laura y otra de Andrés en la misma cuenta. Listo sólo el de Andrés: Laura `null`,
    Andrés «Mesa 2».
  - `NothingIsLeftOnceServedCancelledOrClosed`: `Theory` con enviado, entregado, cancelado y la cuenta cerrada por SQL
    (`UPDATE pos.table_checks SET status = 'Charged'`) con el plato aún en `Ready`; todos `null`.
  - `TheNameIsTheCurrentOne`: movida a otra mesa, su nombre; renombrada, el nuevo; borrada la fila de `pos.dining_tables`, la foto.
  - `AnotherTenantSeesNothing`: el mismo `checkId` y mesero con otro `tenantId`; `null`.
- Cambio: `IReadyItemsReader.FindTableNameAsync(Guid tenantId, TableCheckId checkId, MemberId waiter, CancellationToken)`, `ReadyItemsReader` y
  su registro.

**3. La entrega y su migración.** (CA-4)
- Pruebas:
  - `PushDeliveryDomainTests.ACreatedRestaurantDeliveryNamesOnlyTheCheck`: `kind` `RestaurantItemsReady`, `RestaurantCheckId`, sin tarea, bodega,
    conversación ni campana, `Pending`. `TheNothingReadyReasonFitsItsColumn`: `nothing_ready`, hasta 32 caracteres.
  - `NotificationsDbContextMappingTests.APushDeliveryTargetsATaskAConversationOrARestaurantCheck` (reemplaza a `…EitherATaskOrAConversation`):
    `restaurant_check_id` nullable y el `CHECK` literal de este spec.
  - `NotificationsMigrationTests`: `ARestaurantDeliveryNeedsNoTaskNorConversation` se inserta;
    `TheRestaurantUpKeepsTheTaskAndConversationDeliveries` compara las dos filas, columna por columna, antes y después;
    `TheDownDropsOnlyTheRestaurantDeliveries` deja las otras dos y vuelve a subir. La de «sin tarea ni conversación» sigue rechazada sin tocarla.
- Cambio: `PushKinds.RestaurantItemsReady = "RestaurantItemsReady"`, `PushSkipReasons.NothingReady = "nothing_ready"`, `Guid? RestaurantCheckId`,
  `PushDelivery.CreateForRestaurantCheck(Guid tenantId, Guid memberId, Guid checkId, string dedupeKey, DateTimeOffset createdAt)`, el mapeo y la
  migración, generada con `dotnet ef` y con el `Down` editado a mano para borrar antes de reponer el `CHECK`.

**4. El mensaje de FCM.** (CA-4)
- Pruebas en `FcmPushSenderTests`; las de hoy no se tocan:
  - `FcmRestaurantMessageCarriesTheApprovedContract`: claves exactas `checkId`, `kind`, `tableName`, `tenantId` con sus valores; sin `notification`;
    prioridad alta; `CollapseKey` = la cuenta; 10 minutos.
  - `FcmRestaurantMessageKeepsTheTableNameOnOneLineAndShort`: `"Mesa\r\n7"` → `"Mesa 7"`; 60 letras → 40; 39 letras y un emoji → 39.
  - `FcmRestaurantMessageAlwaysNamesATable`: `null`, `""` y `"   "` → `"Mesa"`.
  - `FcmMessageWithTwoTargetsIsRejected`: cuenta más tarea y cuenta más conversación; `ArgumentException`.
- Cambio: `PushMessage` suma al final `Guid? CheckId = null, string? TableName = null`; `FcmMessages.ForRestaurantCheck`, `RestaurantTimeToLive`,
  `TableNameMaxLength = 40`, `TableNameFallback = "Mesa"`, y `ContactName` pasa a `OneLine(string? value, int maxLength)` para los dos. Las ramas de tarea y
  conversación exigen además `CheckId: null`. Los logs de `FcmPushSender` y `LogPushSender` suman `CheckId`.

**5. Cierre del bloque.** Unitarias de Pos y Notifications completas; `NotificationsMigrationTests`, `RestaurantReadyItemsReaderTests` y
`RestaurantKitchenApiTests` una vez. (CA-4)

### Bloque 2: el camino completo

`RestaurantPushTests` lleva su propio `Rig`, como sus vecinas: `NotificationsApiFactory` con `Push:Provider = log` y
`Entitlements:GrantDefaultModulesOnSignup = true`, `FakePushSender`, `FakePresence`, y las filas `pos` y `restaurant` en
`tenancy.tenant_modules`. Un mesero es `SeedMemberAsync` más `SeedRoleAsync` con `restaurant.table.serve` y `SetMembershipAsync`. Salón, cuenta y
comandas se siembran con `PosDbContext` y el dominio (`Floor.CreateDefault`, `TableCheck.Open`, `SendRound`). Nada llama a FCM.

**6. La compuerta.** (CA-3)
- Pruebas, con la fila insertada a mano y un plato listo del mesero:
  - `AWaiterWhoCannotServeAnymoreIsSkipped`: `Theory` con membresía `Suspended` → `member_inactive`; `restaurant` en `inactive` → `module_off`; un rol
    sin `restaurant.table.serve` → `forbidden`. Nada enviado y la fila en `Skipped` con su motivo.
- Cambio: en `PushRecipientGate`, `RequirementsOf(string kind)` devuelve módulo y permiso opcional: conversación → `Messaging` y
  `MessagingPermissions.ConversationRead`; restaurante → `Restaurant` y `RestaurantPermissions.TableServe`; cualquier otro → `Wms` sin permiso.
  `FindReadyTableAsync` llama a `IReadyItemsReader`.

**7. El consumidor.** (CA-1, CA-2)
- Pruebas, con el evento insertado en el outbox y `DrainAsync(factory, "notifications.push.restaurant")`:
  - `AReadyItemCreatesOneDeliveryForItsWaiter`: una fila, con el miembro, la cuenta, `restaurant-item-ready:{itemId}`, `Pending` y `claimed_until` nulo;
    ninguna para otro mesero del tenant.
  - `ARepublishedEventWritesNoSecondDelivery`: el mismo `itemId` en dos mensajes, con la primera fila ya `Sent`; queda una.
  - `ItemsReadyWhileOneWaitsShareItsDelivery`: dos eventos de la misma cuenta y mesero sin enviar en medio; una fila.
  - `ASecondItemAfterASentOneWaits`: tras el primer envío, otro plato; segunda fila con `claimed_until` = `created_at` de la primera + 15 s. A los
    5 s no se envía; a los 16 s, sí.
  - `AClaimedDeliveryDoesNotHideANewItem`: la primera fila `Pending` con `attempts = 1` y reclamo vigente; el segundo plato crea la suya.
  - `EachWaiterAndEachCheckHasItsOwnDelivery`: dos meseros en una cuenta y un mesero en dos cuentas; tres filas sin espera entre ellas.
  - `OffProviderWritesNoRestaurantDelivery` y `ATenantBeingDeletedGetsNoRestaurantDelivery`: cero filas y el mensaje procesado.
  - `ABrokenEventDoesNotHoldBackTheNext`: un payload sin `waiterId` y uno bueno en la misma pasada; el bueno crea su fila y el malo queda sin
    procesar.
  - `CheckItemReadyEventParityTests`: las dos constantes son iguales y valen `pos.check-item.ready.v1`.
- Cambio: `RestaurantPushEvents.CheckItemReady`, `RestaurantPushConsumer` con la sentencia de Diseño, y su registro después de
  `ConversationsPushConsumer`.

**8. El envío.** (CA-3)
- Pruebas:
  - `TheWaiterGetsTheCheckAndTheCurrentTableName`: se mueve la cuenta después de crear la fila; el mensaje lleva `RestaurantItemsReady`, la cuenta y
    el nombre de la mesa nueva, sin tarea, conversación ni campana, a los dos celulares del mesero y a ninguno más.
  - `NothingReadyIsSkippedWithItsReason`: `Theory` con entregado y cancelado; `Skipped`, `nothing_ready`, sin envío.
  - `ATenantWithoutWmsStillGetsRestaurantPushes`: con `wms` apagado, se envía.
  - `AnotherWaitersReadyItemDoesNotCount`: Laura entregó lo suyo y queda uno listo de Andrés; a Laura `nothing_ready`.
  - `AnActiveWaiterIsPushedAnyway`: `FakePresence` conectado y activo; se envía en la primera pasada.
  - `ALateRetryAsksAgain`: el proveedor responde `Retry`, se entrega el plato, y la pasada de 31 s después termina `nothing_ready` con un solo
    intento de envío.
  - `AFailedReadIsRetriedAndNotSent`: `IPushRecipientGate` detrás de `SwitchablePort`; con la falla prendida al enviar no sale nada y la fila sigue
    `Pending`; sin ella y vencido el reclamo, se envía.
- Cambio: en `PushDeliveryProcessor.ProcessAsync`, justo después de la compuerta: si `delivery.RestaurantCheckId` tiene valor, `FindReadyTableAsync`; con
  `null`, `Skip(PushSkipReasons.NothingReady, now)`. El nombre va a `PushMessage` junto con `CheckId`. Sin `try`. La presencia, los dispositivos, los
  reintentos y los resultados no cambian.

**9. Lo de antes sigue igual.** (CA-3, CA-4) `PushDeliveryTests`, `ConversationPushTests` y `CompositionRootTests` completas, sin editarlas.

**10. De cocina al celular, y los logs.** (CA-1, CA-2, CA-5)
- Pruebas:
  - `TheKitchenMarkReachesOnlyTheWaiterWhoSentIt`: `POST …/restaurant/items/{id}/ready` dos veces, con las cabeceras del stub y
    `X-Permissions: restaurant.kitchen.operate`; las dos 200. Se drena el consumidor y se corre el procesador: una fila y un envío, el de Laura.
  - `NeitherTheTokenNorTheTableNameReachTheLogs`: el mismo camino con el `LogPushSender` real, el host en `Trace` y `CapturingLoggerProvider`; mesa
    «SENTINEL-MESA» y token «SENTINEL-TOKEN». La fila queda `Sent`, se capturó la línea de `LogPushSender` con el `checkId`, y ningún log tiene un
    centinela. Tampoco el nombre en `notifications.push_deliveries` ni en `platform.outbox_messages`. Para usar el proveedor de `tests/Shared`,
    enlázalo en el `.csproj` como hace Pos.IntegrationTests. Captura desde después de sembrar.
- Cambio: ninguno si lo anterior quedó bien. Si un log trae el nombre, se corrige ese log.

**11. Documentos.** `README.md` y las dos reglas de «Archivos». Al final, build de `src/Api` y `.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos.

## Atajos prohibidos

- Llamar a FCM, a `IPushSender` o a Notifications desde el handler de Pos, o publicar el evento después del commit.
- Usar `TableCheck.WaiterId` como destinatario, o `ready_items_count` para decidir si queda algo listo.
- Meter la cuenta en `conversation_id` o `task_id`, o quitar el `CHECK` en vez de ampliarlo.
- Dejar que la compuerta trate el `kind` como tarea de WMS.
- Guardar el nombre de la mesa en la fila o en el evento, o registrarlo, también en el mensaje de una excepción.
- Agrupar con `Task.Delay`, memoria del proceso o un worker nuevo.
- Quitar la condición `attempts = 0` para que una prueba pase.
- Atrapar la falla de la lectura de lo listo y enviar igual, o dar la fila por omitida.
- Copiar la regla de una línea en vez de compartirla entre contacto y mesa.
- Cambiar las pruebas de WMS o de Mensajería para que pasen, salvo la del texto del `CHECK`.
- Un `DELETE` o `UPDATE` en el `Up`.
- Una prueba que llame a FCM real o que simule la base, la compuerta o el lector (salvo la falla provocada con `SwitchablePort`).

## Lo que queda al criterio del implementador

- Nombres de variables, comentarios y cómo se parte `ProcessAsync` si crece, sin cambiar el orden de las revisiones.
- La forma EF de `ReadyItemsReader` (una consulta o dos), con las mismas reglas.
- Los ayudantes privados de `RestaurantPushTests` y si la siembra del restaurante va en un archivo aparte.
- El texto exacto de los logs, sólo con ids, y el del README.
