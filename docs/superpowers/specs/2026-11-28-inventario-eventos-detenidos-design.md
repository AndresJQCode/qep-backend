# Inventario: eventos que no se pueden aplicar

Fecha: 2026-11-28. Estado: **aprobado por el owner en conversación (2026-11-28), con las cinco propuestas y el cambio en
`CompositionRootTests` autorizado.** Tarjeta: <https://trello.com/c/BU0KIZxc>.

## Por qué

El consumidor de eventos de inventario del WMS (`WmsInventoryEventsProcessor`, consumidor `wms.inventory-events`) aplica
los eventos de cada documento en orden. Un evento que falla siempre se reintenta cada 5 minutos para siempre, y el
documento deja de avanzar. Por ejemplo, cuando la ubicación general de la bodega principal quedó bloqueada o falta la
ubicación virtual `CUSTOMER`.

Hoy eso sólo deja un error en el log y la métrica `qep.wms.inventory.documents_parked`: nadie lo ve en la consola ni
puede hacer nada.

## Lo verificado en el código (develop `42f29f599`)

- **Reintentos:** `ClaimedOutboxConsumer` (WMS) reclama cada mensaje con un lease de 2 minutos y cuenta el intento al
  reclamarlo (`WmsInboxClaims.TryClaimAsync`). Después de una falla reprograma con la curva 5 s, 30 s y 5 minutos, y desde
  ahí cada 5 minutos, sin tope.
- **Puerta por documento:** al lote entra sólo el mensaje pendiente más viejo de cada documento, por
  `(version, occurred_at, id)`. Mientras uno no se procese, los siguientes del mismo documento esperan.
- **`ParkAsync`:** desde `ParkAfterAttempts` marca el documento `Parked`, pero sólo si no tenía estado real
  (`WHERE status = 'None'`). Con estado real, el documento queda frenado sólo por la puerta y no se ve en ningún lado.

## Diseño propuesto

### 1. Tope de reintentos y evento detenido

- La curva se alarga: 5 s, 30 s, 5 min, 15 min, 30 min, 1 h, 2 h, 4 h y 8 h.
- **En el intento 10 el mensaje se detiene.** Son unas 16 horas desde la primera falla: alcanza para que alguien arregle una
  causa pasajera sin que el documento quede detenido de noche.
- Al detenerse:
  - deja de reclamarse;
  - el documento queda **detenido** en una tabla nueva, `wms.inventory_event_stops`, con tenant, tipo y id del documento,
    id y nombre del evento, intentos, tipo y mensaje de la excepción (hasta 1.000 caracteres), hora, estado
    (`Stopped`, `Retried` o `Discarded`) y quién lo resolvió, con su motivo.
- **Los eventos siguientes del documento siguen esperando,** porque la puerta no cambia: nunca se aplican en desorden.
- `DocumentStockState` no se toca: se pierde el estado real del documento y la detención vive en su propia tabla.
- `ParkAsync` y `documents_parked` se reemplazan por esto, y la métrica pasa a contar documentos detenidos.

### 2. Aviso a una persona

- Cuando un documento se detiene, le llega una notificación en la campana a cada miembro del tenant con el permiso de §4.
- Es un tipo nuevo de `Notifications`, `WmsInventoryEventStopped`, con `data { stopId, documentType, documentId }`.
- WMS publica el evento `wms.inventory.event-stopped.v1` en su outbox y `Notifications` lo consume, igual que los demás
  avisos de la campana: WMS no referencia `Notifications`.

### 3. Acciones del administrador

- **Reintentar** (después de arreglar la causa): el mensaje vuelve a cero intentos y se reclama en el siguiente lote. La
  detención queda `Retried`, con quién y cuándo. Si vuelve a fallar diez veces, se detiene otra vez como una detención
  nueva.
- **Descartar**, con motivo obligatorio:
  - el mensaje se marca procesado sin efecto, así que el inventario de ese evento **no se aplica**;
  - la detención queda `Discarded`, con motivo, quién y cuándo, y se audita;
  - **los eventos siguientes del documento se aplican en orden**, porque la puerta se libera;
  - la respuesta dice qué quedó sin aplicar (documento, evento y sus líneas) para que la persona haga el ajuste a mano.
- **Ninguna acción salta un evento sin dejar rastro.**

### 4. Contrato

Rutas bajo `/api/v1/tenants/{tenantId}/wms/inventory/stopped-events`:

| Método | Ruta | Qué hace |
|---|---|---|
| `GET` | `/` | Lista paginada (`WmsPaging`), las `Stopped` primero, filtrable por `status`, con `counts` por estado |
| `GET` | `/{stopId}` | Detalle: documento, evento, intentos, error y la historia de acciones |
| `POST` | `/{stopId}/retry` | Reintenta |
| `POST` | `/{stopId}/discard` | `{ reason }` obligatorio (hasta 500 caracteres); 422 `validation.failed` sin motivo |

- **Permiso nuevo:** `wms.inventory.events.manage`, sólo en `admin`, con el módulo WMS prendido. Sirve para leer y para
  actuar: lo que se ve es un error interno y sólo tiene sentido para quien puede arreglarlo.
- **Errores:**
  - `wms.inventory_event_stop.not_found`, 404;
  - `wms.inventory_event_stop.not_stopped`, 422, cuando la detención ya se reintentó o se descartó.
- Los enums viajan con su nombre: `Stopped`, `Retried`, `Discarded`.

## Decisiones pendientes del owner

1. **El tope:** 10 intentos con la curva de §1, unas 16 horas. ¿Más o menos?
2. **A quién va el aviso:** a la campana de quienes tengan `wms.inventory.events.manage`. ¿Basta, o también correo o
   WhatsApp?
3. **Descartar:** ¿deja que los eventos siguientes del documento se apliquen? Propongo que sí, porque si no el documento
   quedaría frenado para siempre.
4. **El permiso:** `wms.inventory.events.manage`, sólo para `admin`. ¿Otro nombre, o también para otro rol?
5. **Cambio de arquitectura:** el permiso nuevo cambia `CompositionRootTests` (el conteo de permisos y la prueba de los
   permisos `wms.*`). Necesita tu autorización.

## Fuera de alcance

- Arreglar la causa: la bodega bloqueada o la ubicación que falta.
- Reprocesar eventos ya procesados.
- La pantalla, que lleva su propia tarjeta `[frontend]` cuando el contrato esté aprobado.

## Pruebas (TDD)

- **Unitarias:**
  - la curva y el tope (el intento 10 se detiene, el 9 no);
  - el estado de la detención (reintentar o descartar sólo desde `Stopped`).
- **Integración, filtrada por nombre:**
  - un evento que falla diez veces queda detenido, publica el aviso y frena los siguientes del documento;
  - reintentar después de arreglar la causa lo aplica;
  - descartar lo marca sin efecto, audita y deja pasar los siguientes;
  - 403 sin el permiso o con el módulo apagado.
