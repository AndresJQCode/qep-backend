# WMS salidas: totales y conteo de placas en la ficha del pedido — diseño (backend)

Fecha: 2026-12-02. Estado: **aprobado por el owner el 2026-12-02** por chat («Aprobado los tres»), con D-1 a D-4 según la recomendación (§9).
Repo: `qep-backend`, rama `feature/wms-totales-salida` (desde `develop` `57da3cdca`). Tarjeta: <https://trello.com/c/mw2zI6OQ>.
Cliente: consola, W3 T7 (<https://trello.com/c/riSExIhn>), leída en `qep-frontend` `develop` `e70c0e2f`. Su spec:
`qep-frontend/docs/superpowers/specs/2026-12-02-wms-w3-salidas-t7-design.md` §3.1, §3.2 y §8.

## 1. Pedido literal (tarjeta)

> Qué: agregar al final de `OutboundOrderDto` (lista y detalle) `handlingUnitCount` y los totales del pedido de unidades tomadas, en la mano, en empaque y empacadas.
>
> Por qué: la ficha del pedido de salida del frontend (W3 T7, https://trello.com/c/riSExIhn) no puede pintar esos números sin sumar en el navegador, y la regla BFF lo prohíbe. Hoy `quantityTaken/InHand/Picked/Packed/Waived` sólo existen por línea y `handlingUnitCount` no llega.
>
> Verificado: frontend en `develop` (merge 4ae6d727) lee los campos por línea y deja sin pintar los totales; spec en `docs/superpowers/specs/2026-12-02-wms-w3-salidas-t7-design.md` (qep-frontend). Contrato base: backend `5d2e850ec`.
>
> Contrato propuesto (campos nuevos, al final del DTO, nullable para no romper): `handlingUnitCount: int`, `quantityTakenTotal`, `quantityInHandTotal`, `quantityPickedTotal`, `quantityPackedTotal` (decimales, mismas unidades que las líneas).
>
> Decisiones pendientes (recomendación): nombres de campo como arriba; sumar sólo líneas no canceladas. No bloquea W3, que ya está mergeada.

## 2. Lo verificado en el código, y dónde se equivoca la tarjeta

`Application/`, `Domain/`, `Api/` e `Infrastructure/` son los proyectos `Modules.Wms.*` de `src/Modules/Wms/`.

| La tarjeta dice | El código dice |
| --- | --- |
| `OutboundOrderDto` es el de «lista y detalle» | La lista devuelve `OutboundOrderSummaryDto` (`Application/Outbound/OutboundDtos.cs:35` y `:64`); `OutboundOrderDto` (`:102`) es la ficha y las acciones |
| Las cantidades «sólo existen por línea» y `handlingUnitCount` «no llega» | Cierto sólo en la ficha. La lista ya trae `QuantityPicked`, `QuantityInHand`, `QuantityPacked` y `HandlingUnitCount` (`OutboundDtos.cs:55-59`; `OutboundOrderComposer.cs:188-192`) y la consola los pinta (`outbound-orders-page.tsx:87-89`). El spec del frontend (§8, puntos 1 y 2) sí lo dice bien |
| Nombres `quantity…Total` | El mismo total se llama `quantityPicked` en la lista, y los de T5 van sin sufijo en la ficha (`OutboundDtos.cs:113-116`). Además la consola lee la ficha con el parser de la lista (`wms-outbound.api.ts`, `parseOrder` → `parseSummary`): con esos nombres, el valor ya llega a su modelo |
| Nullable «para no romper» | No hace falta: un campo nuevo no rompe, y en la lista son no nulos. La consola lee la **ausencia** como `null` (`numOrNull`) |
| «Sumar sólo líneas no canceladas» | Ya es la regla de los totales de T5 (`OutboundOrderComposer.cs:269-277`) y de lo entregado (`:262-263`), pero **no** de `QuantityPacked`, que se suma crudo (`:190`) |

Otros dos hallazgos en el mismo cálculo:

- **La lista hace N+1 para contar placas:** una consulta por cada pedido con `PackedAt` (`OutboundOrderComposer.cs:155-159`). Con
  `MaxPageSize = 200` (`Application/WmsPaging.cs:9`) son hasta 200.
- **`HandlingUnitCount` de la lista es 0 después de despachar:** cuenta placas no `Closed` (`:136-140`) y el despacho las cierra todas.
  También es 0 mientras se empaca, aunque la ficha ya liste placas, porque sólo mira pedidos con `PackedAt`.

## 3. Contrato

Al final de `OutboundOrderDto`, después de `CrossDockWaitingSince`, todos **no nulos**:

| Campo | Tipo | Significado exacto | De dónde sale |
| --- | --- | --- | --- |
| `quantityTaken` | decimal | `quantityInHand + quantityPicked`: lo que ya salió hacia empaque. Incluye lo cruzado que llegó a empaque (T8, `ApplyCrossDock`), que no pasó por un `Pick` | Suma de las líneas |
| `quantityInHand` | decimal | Lo que un operario tiene ahora en la mano | Reservas abiertas del pedido en una ubicación `HANDLING` (`InHandOf`) |
| `quantityPicked` | decimal | «En empaque»: lo entregado en una estación. **Es acumulado, no un saldo:** no baja al empacar, alistar ni despachar | `outbound_order_lines.quantity_picked` |
| `quantityPacked` | decimal | Lo que quedó en placas **al terminar el empaque** (`finish`). Es 0 mientras se empaca, aunque ya haya unidades en cajas | `outbound_order_lines.quantity_packed` |
| `quantityWaived` | decimal | Lo que el supervisor renunció con `accept-short` (D-4) | `outbound_order_lines.quantity_waived` |
| `handlingUnitCount` | int | Cuántas placas tiene el pedido o, ya despachado, con cuántas salió (D-2, §4) | `handling_units` y `reservations` |

- **No se suman entre sí:** en el flujo normal, `packed` está contenido en `picked`, y `picked` en `taken`.
- **Relación con los totales de T5:** `requested = allocated + awaiting + short + waived`, sin lo cancelado. Lo tomado, lo entregado y lo
  empacado son parte de `allocated`, que tampoco baja al despachar.
- **Cada total es la suma de las líneas no canceladas.** `LineCount` sigue contando también las canceladas; no se toca.
- **Unidades mezcladas:** cada línea va en la unidad base de su variante (`BaseUom`), así que el total puede sumar `EA` con `KG`. No es una
  cantidad física: sirve para comparar el avance contra `quantityRequested`, que ya suma igual. Se mantiene por consistencia y el
  encabezado se pinta **sin unidad**, como hoy; la cantidad exacta es la de la línea.
- **Nulabilidad:** 0 es un valor real («nada todavía»). Ausente sólo significa una respuesta de un backend anterior.
- El motivo BFF se escribe en el comentario del DTO.

`OutboundOrderSummaryDto` (lista) **no gana campos** (D-1). Cambian valores suyos que ya existen: `handlingUnitCount` (D-2) y
`quantityPacked` y `quantityInHand` de un pedido cancelado (D-3).

**Rutas que devuelven `OutboundOrderDto`** (`Api/OutboundEndpoints.cs`), bajo `/api/v1/tenants/{tenantId}/wms`: `POST /outbound-orders`,
`GET /outbound-orders/{id}` y `POST /outbound-orders/{id}/allocate`, `/dispatch`, `/accept-short` y `/cancel`. Las seis usan
`OutboundOrderComposer.ComposeAsync`. No cambian permisos, rutas, cuerpos ni códigos de error.

**Respuestas repetidas:** liberar y despachar guardan su JSON en el recibo de idempotencia y lo devuelven tal cual
(`Api/IdempotencyKeyFilter.cs:129`). El reintento de una operación anterior al despliegue llega **sin** los campos. Es inocuo: la consola lo
lee como ausente y el siguiente `GET` los trae.

## 4. Qué placas cuentan

Los estados reales son `Building`, `Active` y `Closed`. «Despachada» y «anulada» no existen: ambas terminan en `Closed`. Tampoco hay placas
anidadas: `HandlingUnit` no tiene padre y `HandlingUnitKind` sólo tiene `Box`.

| Pedido | `handlingUnitCount` (recomendación D-2) |
| --- | --- |
| Antes de terminar el empaque | Las no `Closed`, abiertas y vacías incluidas: las mismas de `handlingUnits` |
| `Packed`, `Staged` | Las no `Closed`, que son las `Active` por despachar (`finish` cierra las vacías) |
| `Shipped` | **Las que salieron**: las placas distintas de las reservas `Consumed` del pedido. `handlingUnits` sigue vacía |
| `Cancelled` | Las no `Closed` que esperan su devolución; baja a 0 cuando la devolución las vacía |

**Por qué las reservas y no las placas `Closed`:** entre las cerradas están las vacías que cerraron el empacador, `finish` o un reverso, y
esas no salieron. El despacho exige que el contenido de cada placa sea igual a sus reservas y consume cada una con su placa
(`Application/Outbound/DispatchOutboundOrder.cs:184-219`), así que el conteo coincide con el `handlingUnitCount` de
`wms.shipment.dispatched.v1`. La reserva conserva su `handling_unit_id` al consumirse y no encontré ningún proceso que borre reservas. Sólo se
consulta para pedidos `Shipped`, porque `demand_id` es el pedido de Quotations y un pedido de salida cancelado puede compartirlo con su reemplazo.

## 5. Líneas y pedidos cancelados

Una línea cancelada, o cualquier línea de un pedido cancelado, aporta 0 a los totales nuevos. Una sola función por cantidad alimenta la línea,
la ficha y la lista, para que no diverjan. Dos casos que hoy no cumplen y cierra D-3:

- **Empacado:** un pedido cancelado después de `finish` muestra `quantityPacked > 0` junto a `quantityPicked = 0`.
- **En la mano:** un pedido de salida cancelado y vuelto a liberar comparte `OrderId` y `OrderLineId` con el nuevo. `InHandOf`
  (`OutboundOrderComposer.cs:255-260`) busca por esos ids y no mira el estado, así que el **cancelado** mostraría lo que el operario lleva para el
  **nuevo**. Sale de leer el código; la prueba RED lo confirma antes de corregir. `allocations` de esa ficha tiene el mismo origen y queda
  **fuera**: si se confirma, va en tarjeta aparte.

## 6. Coste

- **Ficha y acciones:** los totales salen de líneas y reservas ya cargadas, y el conteo reutiliza las placas ya leídas. Sólo un pedido
  `Shipped` paga una consulta más.
- **Lista:** se quita el N+1. Quedan como máximo **dos** consultas agrupadas por página: placas no `Closed` por `source_id` de los no
  despachados, y placas distintas de reservas `Consumed` por `demand_id` de los `Shipped`. Ambas reciben `tenantId` y la lista de ids.
- Los índices ya existen: `IX_handling_units_source (tenant_id, source_type, source_id)` e `IX_reservations_demand (demand_type, demand_id)`.
- **Sin migración, columnas, eventos, candados ni referencias nuevas entre módulos.** Los pedidos ya despachados quedan bien sin relleno.

## 7. Clientes y orden de despliegue

- **Android:** ninguna rama de `qep-android` presente en el checkout (locales y remotas traídas) nombra `outbound-orders` en Kotlin, y su
  cliente usa `ignoreUnknownKeys = true` (`ApiClient.kt:25`). No le afecta.
- **Consola:** tolera los campos desde hoy. Le falta pintarlos en el encabezado y leer `quantityTaken` y `quantityWaived` a nivel de pedido:
  tarjeta `[frontend]` al cerrar esta rama.
- **Orden:** backend primero, frontend después. Al revés tampoco se rompe si la consola no dibuja lo ausente. Con pods viejos y nuevos a la
  vez, los campos pueden aparecer o no por unos minutos. El rollback es revertir el código.

## 8. Pruebas (RED antes que GREEN)

Integración, en las clases `Outbound*ApiTests` que ya cubren cada flujo:

1. Toma y entrega parciales: `taken`, `inHand` y `picked` de la ficha son la suma de sus líneas; `inHand` y `picked`, iguales a los de la lista.
2. Empacando: `handlingUnitCount` incluye la placa abierta en ficha y lista, y `quantityPacked` es 0. Tras `finish`, es lo empacado y la
   placa vacía ya no cuenta.
3. Despacho de dos placas con una tercera cerrada vacía antes: la respuesta, el `GET` y la lista dicen 2, igual que el evento, y
   `handlingUnits` está vacía. Amplía `TheOrderShowsItsBoxesShippingAndPartial`.
4. `accept-short`: `quantityWaived` cuadra la igualdad de §3.
5. Una línea cancelada por `Adjust` no suma. Un pedido cancelado después de empacar da 0 empacado en línea, ficha y lista.
6. Cancelar, volver a liberar y tomar: el cancelado muestra 0 en la mano; el nuevo, lo tomado.
7. La lista mezcla pedidos en empaque, empacados, despachados y cancelados con el conteo correcto, y los comandos SQL del conteo no crecen con
   los pedidos. Un pedido de otro tenant nunca aporta.
8. Contrato: el JSON de la ficha trae los seis nombres, sin `null`.

## 9. Decisiones del owner

- **D-1. Nombres y lugar.** *Recomendación:* los nombres de la lista (`quantityPicked`, no `quantityPickedTotal`), no nulos y sólo en la ficha. La
  lista no gana `quantityTaken` ni `quantityWaived`, que su pantalla no pinta. *Alternativa:* los nombres `…Total` de la tarjeta, con dos nombres
  para el mismo dato y más trabajo en la consola.
- **D-2. Qué cuenta `handlingUnitCount`.** *Recomendación:* la tabla de §4, en ficha **y** lista. Cambia lo que la lista muestra hoy: pasa de 0
  a las placas reales mientras se empaca y después del despacho. *Alternativa:* copiar en la ficha la regla de hoy (vivas y sólo con `PackedAt`):
  no cambia la lista, pero da 0 tras despachar, que es la brecha que reportó el frontend.
- **D-3. Lo cancelado en 0.** *Recomendación:* `quantityPacked` y `quantityInHand` de lo cancelado valen 0 en línea, ficha y lista, como ya pasa
  con `quantityPicked`. *Alternativa:* aplicarlo sólo a los totales nuevos: no toca valores de hoy, pero la ficha y la lista se contradicen.
- **D-4. `quantityWaived` del pedido.** *Recomendación:* incluirlo. En un despacho parcial los cuatro totales que el encabezado ya pinta no
  cierran (pedido 10, asignado 8, en espera 0, faltante 0), y la regla BFF pide explicarlo con un campo. *Alternativa:* dejarlo sólo por línea,
  con el aviso de despacho parcial que ya existe.

## 10. Fuera de alcance

Desglose por unidad de medida, placas anidadas, lo que hay en cajas antes de `finish`, `LineCount`, `TaskDto` y la pantalla.

Risk: bajo. Sólo lectura, campos aditivos y sin migración; lo sensible es el cambio de valores que la lista ya muestra (D-2 y D-3).
