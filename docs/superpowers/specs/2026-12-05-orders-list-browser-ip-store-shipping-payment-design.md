# Fila de pedidos: IP del navegador con conteo, tienda, título del envío y modo de pago

- **Fecha:** 2026-12-05
- **Tarjeta:** <https://trello.com/c/2rzvUhDq> (`[backend] Fila de pedidos: IP del navegador con conteo, nombre de la tienda,
  título del envío y modo de pago`)
- **Necesidad:** https://trello.com/c/zaZkymvS
- **Prototipo:** sin enlace, no se menciona en la tarjeta.
- **Rama:** `feature/orders-list-extra-columns` (desde `develop` `8a77b151f`), worktree
  `qep-backend-worktrees/orders-list-extra-columns`.
- **Contrato HTTP:** cambia **sólo** en lo que la tarjeta trae como «Contrato aprobado por el owner (2026-12-04)»: cinco campos
  aditivos y opcionales. Ninguna ruta, filtro, orden, permiso ni código de error nuevo. Este spec implementa ese contrato sin
  desviarse (§ 8): **no pide aprobación**.
- **Arquitectura:** no cambia. Ninguna referencia nueva entre módulos: Quotations declara un puerto con adaptador en Bootstrapper
  (como `IQuotationCustomerLookup`) y Shopify usa el puerto que ya tiene hacia Quotations (`IShopifyOrderWriter`). Ninguna prueba de
  `tests/ArchitectureTests/` se modifica; sólo se **agrega** una entrada a `MultiReplicaInventory` (la exige
  `MultiReplicaInventoryTests` para todo hosted service nuevo, regla `build-y-despliegue`).
- **Migración:** sí, en Quotations, aditiva: una columna nullable y un índice parcial. El `Up` no borra ni pisa nada (§ 4).
- **Risk:** medio. Toca la ingesta de Shopify (parsers y consulta GraphQL de la conciliación), un worker nuevo que limpia un dato y la
  forma de `shipping` en la fila de la lista.

## Pedido original

> **Qué y por qué.** La tabla de pedidos del frontend suma columnas configurables por usuario («Tienda», «IP del
> navegador» con alerta de pedidos repetidos desde la misma IP, nombre de la transportadora de Shopify no reconocida y
> «Método de pago»). Los datos existen en QEP pero no viajan en la fila de `GET …/orders`. Por BFF, el conteo lo
> calcula el backend, nunca el navegador. Viene de https://trello.com/c/zaZkymvS (decisiones D-4 y D-7 a D-12,
> aprobadas por el owner el 2026-12-04 con todas las recomendaciones).
>
> **Estado: por construir.** qep-frontend, rama `feature/orders-columnas-r9` (sin push; el bloque A del frontend no
> depende de esta tarjeta). Spec: `qep-frontend/docs/superpowers/specs/2026-12-04-orders-columnas-nuevas-analisis-v3.md`
> (commit `9a6a340f`, en la rama; §4 a §6). Verificado contra `qep-backend` `develop` `b5c98e3b7`.
>
> **Contrato aprobado por el owner (2026-12-04)** — todo opcional y aditivo en `OrderListItemResponse`
> (`OrdersDtos.cs`); un backend anterior lo omite y el frontend lo lee como `null`. Sin filtros ni orden nuevos. Mismo
> permiso de la lista (`quotations.order.read`). Sin códigos de error nuevos.
> - `browserIp: string | null` (D-7). Shopify: `browser_ip`, respaldo `client_details.browser_ip`, leída en
>   `RestOrderParser` y `GraphQlOrderParser`, guardada en la columna nueva `quotations.orders.browser_ip`
>   (`varchar(45)`, nula, forma canónica de `IPAddress`). Sin relleno de los ya importados. Otros orígenes: `null`
>   (Tienda, ver D-8).
> - `browserIpOrderCount: number | null` (D-9). Pedidos del mismo tenant con la misma IP y `order_date` entre 30 días
>   antes y la del pedido, **incluido él** (1 = sólo éste); sin filtro de estado. Se calcula **al leer**, en **una
>   consulta agrupada por página** junto a `FindIdsRequiringShippingAsync` (`OrderListing.ToListItemsAsync`), sólo con
>   las filas que tienen IP; nunca N+1 ni desnormalizado en el pedido (la fecha se edita y la historia de Shopify entra
>   desordenada). `null` sin IP. Índice parcial nuevo `IX_orders_tenant_browser_ip_order_date` sobre
>   `(tenant_id, browser_ip, order_date) WHERE browser_ip IS NOT NULL`. El frontend marca la fila con `>= 2`.
> - `storeName: string | null` (D-11). Nombre de la tienda de Shopify resuelto desde el prefijo de `ExternalKey`
>   (`"{shopId}:{shopifyOrderId}"`); `null` fuera de Shopify.
> - `externalShippingTitle: string | null` (D-12, opcional). El mismo de `OrderShippingResponse` del detalle
>   (`Order.ExternalShippingTitle`), dentro de `shipping`.
> - `paymentMode: "CashOnDelivery" | "Prepaid"` (D-4, opcional, baja prioridad). Derivado de `Order.CashOnDelivery`, en
>   la fila y en el detalle; `shipping.cashOnDelivery` se conserva. Sin migración; los lectores internos (Coordinadora,
>   Siigo, Excel, PDF) no cambian.
>
> **Privacidad de la IP (D-10, aprobada):** no entra al Excel (`POST /orders/export`); se borra a los 180 días; el
> webhook `customers/redact` (hoy sólo se audita, `ShopifyWebhookDeliveryProcessor.cs`) pasa a borrar la IP de los
> pedidos que nombra. Sin permiso nuevo.
>
> **Lo que no cambia:** la consulta de la lista y su `Count`, el detalle salvo `paymentMode`, `ShippingRequest` y las
> escrituras, `paymentMethod` (texto libre).
>
> **Requisitos:** migración aditiva (columna + índice parcial; el `Up` no borra nada); pruebas del conteo en el borde
> de la ventana (día 30 y 31), con dos tenants y con filas sin IP.
>
> **Decisiones pendientes del owner:** ninguna bloqueante. Sin verificar en el spec, para que las resuelva quien la
> tome con estas recomendaciones:
> - D-8, IP de la Tienda desde `store.order_consents.visitor_ip`: recomiendo hacerla sólo si el texto de la política de
>   datos vigente cubre prevención de fraude; si no, dejar `null` y comentarlo en esta tarjeta.
> - Nombre exacto del campo de IP en GraphQL de Shopify: verificar en la documentación de la versión de API que usa el
>   conector.
> - `storeName`: si sólo existe `ShopDomain`, usarlo.

## Criterios de aceptación

Cada uno se verifica con una prueba o un comando con evidencia literal (TDD: RED antes que GREEN).

1. **CA-1. Migración aditiva.** `AddOrderBrowserIp` sólo agrega la columna `quotations.orders.browser_ip`
   (`character varying(45)`, nullable) y el índice `IX_orders_tenant_browser_ip_order_date` sobre `(tenant_id, browser_ip, order_date)`
   con filtro `browser_ip IS NOT NULL`. El `Up` no tiene `DELETE`, `TRUNCATE`, `DROP`, `UPDATE` ni conversión con pérdida; el `Down`
   quita el índice y la columna. Los pedidos que ya existían quedan con `browser_ip` en `NULL` (sin relleno).
2. **CA-2. Conteo en el borde de la ventana.** Con un pedido P de `order_date = D` e IP `X`: un pedido del mismo tenant con IP `X` y
   `order_date = D − 30` **cuenta**; uno con `order_date = D − 31` **no cuenta**; P se cuenta a sí mismo (sólo P ⇒ `1`).
3. **CA-3. Dos tenants.** Pedidos de otro tenant con la misma IP y fechas dentro de la ventana no suman al conteo (ni aparecen de
   ninguna forma en la respuesta).
4. **CA-4. Filas sin IP.** Un pedido sin IP responde `browserIp: null` y `browserIpOrderCount: null`, y no suma al conteo de los que
   sí tienen IP.
5. **CA-5. Sin filtro de estado.** Un pedido anulado o archivado con la misma IP dentro de la ventana cuenta.
6. **CA-6. Una consulta por página.** El conteo se resuelve con **una** consulta para toda la página (no una por fila), y no se
   ejecuta si ninguna fila de la página tiene IP.
7. **CA-7. Ingesta.** Un pedido de Shopify por webhook (REST) guarda `browser_ip`, o `client_details.browser_ip` si el primero falta;
   uno por conciliación (GraphQL) guarda `clientIp`. Un valor que no es IP válida entra como `null` y **no** rechaza el pedido.
8. **CA-8. `storeName`.** Un pedido de Shopify responde el nombre de su tienda; uno de otro origen responde `null`; uno cuya conexión
   ya no existe responde `null`.
9. **CA-9. `shipping.externalShippingTitle`** viaja en la fila, con el mismo valor que en el detalle.
10. **CA-10. `paymentMode`** viaja en la fila y en `order` del detalle: `CashOnDelivery` si `shipping.cashOnDelivery` es `true`,
    `Prepaid` si no. `shipping.cashOnDelivery` sigue viajando.
11. **CA-11. Excel.** `POST /orders/export` no tiene columna de IP (el catálogo de columnas no la conoce) y el archivo no contiene la IP.
12. **CA-12. Retención 180 días.** El barrido deja en `NULL` la IP de los pedidos con `converted_at` de hace más de 180 días y conserva
    la de los de 179 días; no sube `version` ni `updated_at` del pedido.
13. **CA-13. `customers/redact`.** El webhook deja en `NULL` la IP de los pedidos de QEP de ese tenant cuya clave externa es
    `"{shopId}:{id}"` para cada id de `orders_to_redact`, y sólo de ésos; sigue auditando como hoy.
14. **CA-14. Lo que no cambia.** La consulta de la lista y su `total`, `ShippingRequest`, las escrituras y `paymentMethod` siguen
    iguales: las pruebas existentes de `OrderListApiTests` y del detalle pasan sin cambios salvo las nuevas aserciones.

## 1. Lo verificado en el código

Todo contra el worktree en `8a77b151f` (mismo código que `develop`). La tarjeta cita `b5c98e3b7`; nada de lo que usa cambió entre los
dos. El spec v3 del frontend (`9a6a340f`, rama `feature/orders-columnas-r9`) **no está en este equipo** (ni en las ramas ni en los
worktrees de `qep-frontend`); el contrato se toma de la tarjeta, que lo trae literal y aprobado. El análisis anterior del frontend
(`a378b2834`, rama `feature/orders-columnas-analisis`) usa los mismos nombres de campo.

### 1.1 Lo que dice la tarjeta: vigente

| Afirmación de la tarjeta | Dónde está |
| --- | --- |
| `OrderListItemResponse` en `OrdersDtos.cs` | `Modules.Quotations.Application/OrdersDtos.cs:534`. Lo arma `OrderEndpoints.ToListItemResponse` (`Modules.Quotations.Api/OrderEndpoints.cs:290`) desde `OrderListItemDto` (`ListOrders.cs:40`), que arma `OrderMapping.ToListItemDto` (`OrderMapping.cs:120`). |
| `OrderShippingResponse` del detalle con `ExternalShippingTitle` | `OrdersDtos.cs:402-421`; se usa en `OrderResponseComposer.cs:238`. **La fila hoy usa `ShippingResponse`**, sin el título (`OrdersDtos.cs:555`, `OrderEndpoints.cs:309`); el comentario de `OrderShippingResponse` dice «la fila de la lista no lo necesita», y hay que corregirlo. |
| `OrderListing.ToListItemsAsync` y `FindIdsRequiringShippingAsync` | `OrderListing.cs:179-215`: resuelve por página clientes, asesores, números de cotización y `FindIdsRequiringShippingAsync` (`IOrderRepository.cs:55`, `OrderRepository.cs:99-118`, una consulta con `ids.Contains`). Sólo lo llama `ListOrdersHandler` (`ListOrders.cs:151`). |
| `RestOrderParser` / `GraphQlOrderParser` | `Modules.Shopify.Infrastructure/Parsing/`. Ninguno lee IP hoy (`browser_ip`, `client_details`, `clientIp` no aparecen en `src/`). |
| `Order.CashOnDelivery`, `ExternalShippingTitle`, `ExternalKey` | `Order.cs:360`, `:191`, `:148`. `ExternalKey` es `"{shopId}:{shopifyOrderId}"` y lo arma `ShopifyOrderImporter.ExternalKey(connection, id)` (`ShopifyOrderImporter.cs:282`) con `ShopifyConnectionRef.ShopId`. |
| `customers/redact` sólo se audita | `ShopifyWebhookDeliveryProcessor.cs:67-70` → `AuditComplianceAsync` con `orders_to_redact` (`:119-180`). |
| Permiso `quotations.order.read` | `OrdersPermissions.OrderRead` (`OrdersPermissions.cs:5`); lo revalida `ListOrdersHandler` (`ListOrders.cs:92`). |
| `store.order_consents.visitor_ip` | Existe: `StoreDbContext.cs:206`, `varchar(45)`, `NOT NULL` (`20261110020536_AddStoreOrderConsents.cs:22`). Es la IP del **consentimiento** de la política de datos (`StoreConsent(At, Ip, PolicyUrl, PolicySetAt)`, `StoreConsent.cs:8`), declarada por el storefront en `X-Qep-Visitor-Ip`. |

### 1.2 Lo que la tarjeta no dice y el diseño necesita

- **El espejo de Shopify guarda el snapshot entero.** `ShopifyOrderIngestion.WritePayload` serializa `ShopifyOrderSnapshot` en
  `shopify.orders.payload` (`ShopifyOrderIngestion.cs:46`) y lo releen la conciliación de filas en espera (`ReconcileStore.cs:147`),
  la detección de ediciones, las correcciones y el reintento manual. Si la IP entra al snapshot como un campo más, queda guardada en
  el espejo **sin** la retención de 180 días ni el `customers/redact`, y además entra en las comparaciones de payload. Ver § 3.2.
- **`shopify.webhook_deliveries` guarda el cuerpo crudo** (`WebhookDeliveries.cs:21-26`, `payload::jsonb`) y no hay purga de entregas
  procesadas en el módulo Shopify (sólo `DeleteByShopDomainAsync` en `shop/redact`). Ese cuerpo **ya** trae `browser_ip` hoy, junto con
  correo, teléfono y dirección. Queda fuera de alcance (§ 9), pero se avisa porque D-10 no lo cubre.
- **El nombre de la tienda vive en Integrations.** La conexión de Shopify guarda `shopId` (interno), `shopDomain` y `shopName` en sus
  `Fields` (`ShopifyFieldKeys`, `IntegrationProviders.cs:41-61`; el enlace los escribe en `LinkShopifyStore.cs:144-151`).
  `shopify.stores` guarda sólo `ShopDomain` y no el `shopId` (`ShopifyStore.cs:33`). Precedente de nombre visible:
  `GetShopifyInstall.cs:86` usa «`shopName` o, sin él, el nombre de la conexión».
- **Precedentes de barrido periódico:** `WebhookPurgeWorker` (Messaging: `DELETE` por corte en lotes de 1000, `Idempotent` en
  `MultiReplicaInventory`), `QuotationExpirationWorker` + `QuotationExpirationProcessor` (Quotations: `PeriodicTimer`, opciones en
  `QuotationsOptions`, procesador `internal` que las pruebas de integración llaman directo).
- **La API de Shopify del conector es `2026-10`** (`Shopify:App:ApiVersion`, `appsettings.json:189`). Ver § 3.3.

## 2. Contrato HTTP

### 2.1 `GET /tenants/{tenantId}/orders` — fila (`OrderListItemResponse`)

Campos nuevos al final de la fila, con default, más `shipping` que pasa de `ShippingResponse` a `OrderShippingResponse` (los mismos
campos más `externalShippingTitle`: es aditivo en el JSON). Ejemplo de una fila de Shopify contraentrega con dos pedidos de la misma
IP en la ventana:

```json
{
  "id": "6f1c…",
  "orderNumber": "PED-0123",
  "source": "Shopify",
  "externalReference": "#1001",
  "paymentMethod": "Cash on Delivery (COD)",
  "shipping": {
    "isStorePickup": false,
    "carrier": null,
    "chargeMode": null,
    "freightAmount": 12000,
    "freightTaxPercentage": 0,
    "freightSubtotal": 12000,
    "freightTaxAmount": 0,
    "cashOnDelivery": true,
    "externalShippingTitle": "Envío estándar"
  },
  "orderDate": "2026-12-04",
  "requiresShipping": true,
  "wholesale": null,
  "kind": "Standard",
  "browserIp": "203.0.113.7",
  "browserIpOrderCount": 2,
  "storeName": "Mi Tienda",
  "paymentMode": "CashOnDelivery"
}
```

Una fila de un pedido manual:

```json
{
  "source": "Manual",
  "shipping": { "…": "…", "cashOnDelivery": false, "externalShippingTitle": null },
  "browserIp": null,
  "browserIpOrderCount": null,
  "storeName": null,
  "paymentMode": "Prepaid"
}
```

| Campo | Tipo | Regla |
| --- | --- | --- |
| `browserIp` | `string \| null` | `Order.BrowserIp` tal como se guardó (forma canónica, § 3.1). `null` fuera de Shopify, en pedidos importados antes de esto, sin IP válida, purgada (§ 5) o borrada por `customers/redact` (§ 6). |
| `browserIpOrderCount` | `number \| null` | § 2.3. `null` si `browserIp` es `null`. Nunca `0`. |
| `storeName` | `string \| null` | § 3.4. `null` si `source` no es `Shopify` o si la conexión ya no existe. |
| `shipping.externalShippingTitle` | `string \| null` | `Order.ExternalShippingTitle`, el mismo valor del detalle. |
| `paymentMode` | `"CashOnDelivery" \| "Prepaid"` | `CashOnDelivery` si `Order.CashOnDelivery`; si no, `Prepaid`. Siempre presente en un backend nuevo. |

El motivo BFF de cada uno va en el `<summary>` del DTO (regla del repo): el conteo es del backend porque la pantalla sólo ve una página
de la lista y el resultado dependería de la página mirada (mismo motivo que `/reports/orders/summary`); `storeName` viaja resuelto para
que la pantalla no consulte Integrations; el título del envío viaja en `shipping` para que la celda de transportadora diga el nombre que
usó la tienda sin pedir el detalle; `paymentMode` viaja con nombre de enum para que la columna «Método de pago» no deduzca de un
booleano de envío ni del texto libre `paymentMethod`.

### 2.2 `GET /tenants/{tenantId}/orders/{orderId}` — detalle

Sólo cambia `order.paymentMode` (`OrderResponse`, parámetro nuevo al final con default), con la misma regla. Como `OrderResponse` lo
devuelven también `/approve`, `/cancel` y demás, todos lo traen (lo arma `OrderResponseComposer`). `shipping.cashOnDelivery` se
conserva. El detalle **no** trae `browserIp`, `browserIpOrderCount` ni `storeName`: la tarjeta los pide sólo en la fila («el detalle
salvo `paymentMode`» no cambia).

### 2.3 Regla de `browserIpOrderCount`

Para un pedido P con `tenant_id = T`, `browser_ip = X` (no nula) y `order_date = D`:

```
browserIpOrderCount(P) = | { O ∈ quotations.orders : O.tenant_id = T ∧ O.browser_ip = X ∧ D − 30 ≤ O.order_date ≤ D } |
```

- **Incluye a P** (1 = sólo él). **Sin filtro de estado:** anulados y archivados cuentan.
- **Día 30 cuenta, día 31 no.** Los pedidos con `order_date` posterior a `D` no cuentan para P (cuentan para sí mismos). Los del mismo
  día cuentan todos, sin mirar la hora.
- **Al leer:** la fecha del pedido se edita (`order.order_date` cambia con `PUT /orders/{id}`) y la historia de Shopify entra
  desordenada, así que nada se guarda en el pedido.
- **Una consulta por página** en `OrderListing.ToListItemsAsync`, junto a `FindIdsRequiringShippingAsync`, sólo con los ids de las filas
  que tienen IP; sin filas con IP, no se consulta. Nuevo método en `IOrderRepository`:

  ```csharp
  /// <summary>Por cada pedido de los dados que tiene IP, cuántos pedidos del tenant tienen la misma IP con fecha entre 30 días antes
  /// y la suya, él incluido (spec 2026-12-05 §2.3). Un id sin IP o de otro tenant no aparece.</summary>
  Task<IReadOnlyDictionary<Guid, int>> CountByBrowserIpAsync(
      Guid tenantId, IReadOnlyCollection<OrderId> orderIds, CancellationToken cancellationToken);
  ```

  Implementación: una subconsulta correlacionada (LINQ con `dbContext.Orders.Count(o => o.TenantId == tenantId && o.BrowserIp ==
  p.BrowserIp && o.OrderDate <= p.OrderDate && o.OrderDate >= p.OrderDate.AddDays(-30))`) o, si Npgsql no traduce `DateOnly.AddDays`,
  `SqlQuery` con este SQL (el que sea, que sea **una** sentencia):

  ```sql
  SELECT p.id AS "Id", count(o.id)::int AS "Count"
    FROM quotations.orders p
    JOIN quotations.orders o
      ON o.tenant_id = p.tenant_id
     AND o.browser_ip = p.browser_ip
     AND o.order_date BETWEEN p.order_date - 30 AND p.order_date
   WHERE p.tenant_id = {tenantId} AND p.id = ANY({ids}) AND p.browser_ip IS NOT NULL
   GROUP BY p.id
  ```

  La busca por `IX_orders_tenant_browser_ip_order_date` (prefijo `tenant_id, browser_ip`, rango en `order_date`). El `tenant_id` va en
  las dos puntas: un pedido de otro tenant nunca entra (aislamiento, regla del repo).

### 2.4 Lo que no cambia

La consulta de la lista (`OrderRepository.SearchAsync`, filtros y orden) y su `total`; `pendingWholesaleApprovals`; ningún filtro ni
orden nuevo; el permiso (`quotations.order.read`, ya revalidado en el handler); ningún código de error; `ShippingRequest` y todas las
escrituras; `paymentMethod`; el Excel (§ 7); Coordinadora, Siigo y el PDF, que siguen leyendo `CashOnDelivery`.

## 3. Ingesta y resolución

### 3.1 Dominio: `Order.BrowserIp`

- Propiedad `public string? BrowserIp { get; private set; }` y constante `BrowserIpMaxLength = 45`.
- `Order.CreateExternal` recibe `string? browserIp = null` (al final, opcional) y la guarda **normalizada**:
  `IPAddress.TryParse(valor.Trim())`; si no parsea, `null` (no lanza: una IP rara de Shopify no puede rechazar un pedido que ya se
  cobró). Si es IPv4 mapeada en IPv6 (`::ffff:203.0.113.7`), `MapToIPv4()`, para que el mismo cliente cuente junto venga como venga;
  sin `ScopeId` (`%eth0`). El texto es `IPAddress.ToString()` (IPv6 comprimida y en minúsculas): con la forma canónica la igualdad de
  texto del conteo es igualdad de dirección. Ninguna forma canónica pasa de 45 caracteres.
- **Sólo la escribe la creación.** Ninguna edición de la plataforma (`ApplyExternalEdit`), sincronización ni corrección la toca, y un
  alta repetida con la misma clave (`AlreadyExisted`) no la rellena. Así, «sin relleno de los ya importados» se cumple solo, y una IP
  purgada o borrada por `customers/redact` no vuelve con el siguiente `orders/updated`.
- `CreateFromStore`, `CreateManual`, `FromQuotation` y `CreateFromWholesale` no la reciben: `null` (D-8, § 3.5).
- Mapeo en `QuotationsDbContext`: `browser_ip`, `HasMaxLength(Order.BrowserIpMaxLength)`, y el índice parcial de § 4.

### 3.2 Shopify: parsers, snapshot y espejo

- `ShopifyOrderSnapshot` suma `BrowserIp` como **propiedad `init` fuera de los posicionales y con `[JsonIgnore]`**:
  `public string? BrowserIp { get; init; }`. Así viaja del parser al importador en memoria, pero `WritePayload` **no la escribe** en
  `shopify.orders.payload`: la IP vive en un solo lugar (`quotations.orders.browser_ip`), que es el que cubren la retención y
  `customers/redact`, y no entra en las comparaciones de payload de la detección de ediciones. Que sea propiedad y no parámetro
  posicional evita que el deserializador exija el parámetro del constructor ignorado al leer payloads viejos.
- `RestOrderParser.Parse`: `OptionalString(order, "browser_ip", "browser_ip")` y, si es `null`, `client_details.browser_ip`
  (`Find(order, "client_details")` y `OptionalString(details, "browser_ip", "client_details.browser_ip")`).
- `GraphQlOrderParser.Parse`: `OptionalString(node, "clientIp", "clientIp")` (§ 3.3).
- `ShopifyGraphQlClient.OrderQuery` suma `clientIp` a los campos del pedido. `ShopifyGraphQlClientTests` amarra que la consulta pida
  exactamente lo que lee el parser: se agrega ahí.
- El parser **no** normaliza: lo hace el dominio (§ 3.1). Una IP inválida llega como texto y el dominio la deja en `null`.
- `ShopifyOrderDraft` (`ShopifyPorts.cs:478`) suma `string? BrowserIp = null`; `ShopifyOrderImporter.Draft` pasa `snapshot.BrowserIp`;
  `ShopifyOrderWriter` (Bootstrapper) lo copia a `ExternalOrderDraft.BrowserIp` (parámetro nuevo al final, `= null`), y
  `ExternalOrderService.CreateAsync` lo pasa a `Order.CreateExternal`.
- **Límite conocido (consecuencia del `[JsonIgnore]`):** un pedido que se crea desde una fila en espera **releída del espejo** (la
  conciliación de filas en espera sin snapshot nuevo, `ReconcileStore.cs:147`, o el reintento manual) entra sin IP. Los caminos con
  snapshot fresco —webhook, conciliación por `updated_at` y «Sincronizar ahora»— sí la traen. Se acepta: la alternativa es guardar la
  IP también en el espejo y extender la retención y el redact a `shopify.orders`, que es más superficie con datos personales para un
  campo de alerta. Queda en la tarjeta como límite.

### 3.3 Nombre del campo en GraphQL (decisión no bloqueante resuelta)

**Decisión: `clientIp`.** Verificado el 2026-12-05 en la documentación del objeto `Order` del Admin GraphQL, versión **2026-10** (la que
fija `Shopify:App:ApiVersion`): `clientIp: String`, **no deprecado**, «The IP address of the customer who placed the order», sin scope
propio (basta `read_orders`, que el conector ya pide). En REST 2026-10, `browser_ip` («The IP address of the browser used by the
customer when they placed the order. Both IPv4 and IPv6 are supported.») y `client_details.browser_ip`, ninguno deprecado.

**Cómo falla con seguridad:** en GraphQL un campo que no existe en el esquema hace fallar **la consulta entera**, así que no se puede
«probar con dos alias». La versión de la API está fijada en configuración, así que el campo sólo puede desaparecer cuando alguien suba
`ApiVersion`. Por eso: (1) se deja un comentario junto a `OrderQuery` que diga que `clientIp` se verificó en 2026-10 y que al subir la
versión hay que revisarlo; (2) el parser lo lee con `OptionalString` (ausente o `null` ⇒ `null`, nunca error). No se hace configurable
el nombre: sería un segundo lugar que desincronizar para un campo verificado.

### 3.4 `storeName` (decisión no bloqueante resuelta)

**Decisión:** el nombre de la conexión de Integrations cuya `shopId` es el prefijo de la clave externa: campo `shopName` de la conexión
o, sin él, `Name` de la conexión, como `GetShopifyInstall.cs:86`; si los dos faltan, `shopDomain`. Sí existe `shopName` (lo escribe el
enlace desde `ShopifyInstall.ShopName` y lo refresca el probador), así que el respaldo a `ShopDomain` de la tarjeta queda sólo como
último recurso.

- **Puerto en Quotations.Application** (el módulo no sabe de Shopify ni de Integrations):

  ```csharp
  /// <summary>El nombre visible de la tienda de origen de pedidos externos, por su clave externa (spec 2026-12-05 §3.4). Una clave
  /// sin tienda resoluble no aparece. Adaptador en Bootstrapper.</summary>
  public interface IOrderStoreNameLookup
  {
      Task<IReadOnlyDictionary<string, string>> FindAsync(
          Guid tenantId, OrderSource source, IReadOnlyCollection<string> externalKeys, CancellationToken cancellationToken);
  }
  ```

  `OrderListing.ToListItemsAsync` junta las `ExternalKey` de las filas con `Source == Shopify` y llama una vez por página (ninguna
  fila de Shopify ⇒ no llama). `ListOrdersHandler` recibe el puerto.
- **Adaptador en Bootstrapper** (`OrderStoreNameLookup.cs`): para `OrderSource.Shopify`, saca el `shopId` de cada clave con un
  `ShopifyOrderImporter.ShopIdOf(externalKey)` nuevo, al lado de `ExternalKey(...)`, para que el formato `"{shopId}:{id}"` viva en un
  solo lugar (Shopify.Application); lee las conexiones del tenant con `IIntegrationConnectionRepository.ListAsync(tenantId)` (tope de
  20 por proveedor, sin tracking), filtra `ProviderKey == "shopify"` y empareja por `Fields["shopId"]`. Si hay más de una conexión
  con el mismo `shopId` (reenlace), gana la `Active` y, entre iguales, la más reciente (`CreatedAt`). Otro origen ⇒ diccionario vacío.
- Una conexión borrada deja `storeName` en `null`: `shopify.stores` no guarda el `shopId`, así que no hay de dónde más sacarlo. Se
  acepta; la columna queda vacía en ese pedido.
- El nombre no es dato personal del comerciante (lo muestra la pantalla de Integraciones), así que puede viajar en la fila; el perfil
  `shopProfile` **no** se lee.

### 3.5 D-8, IP de la tienda pública (decisión no bloqueante resuelta)

**Decisión: `null` para los pedidos `Store`.** La recomendación de la tarjeta era hacerla sólo si el texto de la política de datos vigente
cubre prevención de fraude. Esa política **no es de QEP sino de cada tenant**: `store.order_consents` guarda sólo la URL que el tenant
configuró (`policy_url`, `StoreConsent.PolicyUrl`), no el texto, y desde el backend no hay forma de verificar qué dice cada una. Además,
`visitor_ip` existe como **prueba del consentimiento** (cuándo y desde dónde se aceptó la política); usarla para una alerta de fraude
cambia su finalidad. Por las dos razones no se puede afirmar que la política la cubra, y la regla de la tarjeta lleva a `null`. Quien
cierre la rama lo comenta en la tarjeta.

## 4. Migración (Quotations): `AddOrderBrowserIp`

Generada con el factory de diseño (regla `build-y-despliegue`), mismo patrón que `20261118220134_AddOrderInvoiceProvider`:

```csharp
protected override void Up(MigrationBuilder migrationBuilder)
{
    migrationBuilder.AddColumn<string>(
        name: "browser_ip", schema: "quotations", table: "orders",
        type: "character varying(45)", maxLength: 45, nullable: true);

    migrationBuilder.CreateIndex(
        name: "IX_orders_tenant_browser_ip_order_date", schema: "quotations", table: "orders",
        columns: new[] { "tenant_id", "browser_ip", "order_date" },
        filter: "browser_ip IS NOT NULL");
}

protected override void Down(MigrationBuilder migrationBuilder)
{
    migrationBuilder.DropIndex(name: "IX_orders_tenant_browser_ip_order_date", schema: "quotations", table: "orders");
    migrationBuilder.DropColumn(name: "browser_ip", schema: "quotations", table: "orders");
}
```

- **El `Up` no borra ni pisa nada:** agrega una columna nullable (todas las filas quedan `NULL`, sin relleno) y un índice. Es
  expand/contract seguro: un pod viejo no conoce la columna y no la escribe. El índice parcial se construye sobre una columna recién
  creada y vacía; no hace falta `CONCURRENTLY`.
- **No hay `FromSql` que liste las columnas de `orders`** (los dos `FromSql` de Quotations son de `tenant_quotation_settings` y de
  `export_jobs`), así que no hay que tocar ninguno (regla `quotations-pos-catalog`).
- Ningún SQL de otro módulo lee esta columna (regla `sql-entre-modulos`): no se agrega a ningún adaptador.
- Antes del merge y del despliegue se revisa este `Up` y se le informa al owner el resultado (regla dura del repo).

## 5. Retención de 180 días (D-10)

**Mecanismo reusado:** el de `WebhookPurgeWorker` (Messaging) —barrido por corte de edad, en lotes de 1000, hasta que un lote sale
incompleto— con la forma de `QuotationExpirationWorker` (worker `BackgroundService` con `PeriodicTimer` en
`Modules.Quotations.Infrastructure`, procesador `internal` que las pruebas de integración llaman directo, intervalo en
`QuotationsOptions`). No se inventa un mecanismo nuevo.

- `Modules.Quotations.Infrastructure/Retention/OrderBrowserIpPurgeProcessor.cs` (`internal interface IOrderBrowserIpPurgeProcessor`,
  `Task<int> PurgeAsync(CancellationToken)`) y `OrderBrowserIpPurgeWorker.cs`.
- Sentencia por lote:

  ```sql
  UPDATE quotations.orders
     SET browser_ip = NULL
   WHERE id IN (SELECT id FROM quotations.orders
                 WHERE browser_ip IS NOT NULL AND converted_at < {cutoff}
                 ORDER BY id LIMIT 1000)
  ```

  con `cutoff = IClock.UtcNow − 180 días`.
- **Por `converted_at`, no por `order_date`:** `converted_at` es el instante técnico en que el pedido entró (para Shopify, el
  `created_at` del pedido allá, que es cuando se capturó la IP) y no se edita; `order_date` lo cambia el asesor. La búsqueda la sirve el
  índice parcial de § 4 (sólo contiene filas con IP).
- **No sube `version` ni `updated_at`** y no deja historial ni auditoría: no es una edición del pedido, y subir la versión le daría un 412
  al formulario de quien lo esté editando. El `UPDATE` de EF de una edición concurrente sólo escribe las columnas que cambió, así que no
  revive la IP.
- **Ventana fija, no configurable** (`RetentionDays = 180`, constante del procesador): mismo criterio que
  `PurgeRequestFailuresHandler.RetentionDays`. El intervalo sí: `Quotations:BrowserIpPurgeIntervalHours` (default 24, validado `> 0`
  en `QuotationsOptionsValidator`, en `appsettings.json`).
- Loguea sólo cuántas filas limpió (nunca una IP).
- **Dos réplicas:** correr dos veces da lo mismo (poner `NULL` lo que ya es `NULL`). Entrada en `MultiReplicaInventory` como
  `Idempotent`, con la evidencia «UPDATE … SET browser_ip = NULL por corte de edad; repetirlo no cambia nada».
- Esto **no** es una migración: la regla «el `Up` nunca borra datos» no aplica, y el borrado lo aprobó el owner (D-10).
- Efecto conocido en el conteo: un pedido de hace 170 días cuenta sólo los pares de su ventana que todavía tienen IP; los de más de 180
  días ya no. Se acepta: la alerta mira pedidos recientes.

## 6. `customers/redact` (D-10)

- `ShopifyWebhookDeliveryProcessor`, en `CustomersRedact`: lee `orders_to_redact` con el `ReadCompliance` que ya existe, arma las claves
  con `ShopifyOrderImporter.ExternalKey(connection, id)` y llama a un método nuevo de `IShopifyOrderWriter`:

  ```csharp
  /// <summary>Spec 2026-12-05 §6: borra la IP del navegador de los pedidos de QEP con esas claves externas (customers/redact). Idempotente;
  /// una clave sin pedido no hace nada. Devuelve cuántos pedidos tenían IP.</summary>
  Task<int> RedactBrowserIpAsync(Guid tenantId, IReadOnlyCollection<string> externalKeys, CancellationToken cancellationToken);
  ```

  Adaptador `ShopifyOrderWriter` (Bootstrapper), con su scope propio como los demás métodos, sobre un método nuevo de
  `IExternalOrderWriter`: `Task<int> RedactBrowserIpAsync(Guid tenantId, OrderSource source, IReadOnlyCollection<string> externalKeys,
  CancellationToken)`, que va a `IOrderRepository.ClearBrowserIpAsync(tenantId, source, externalKeys)`: un `ExecuteUpdateAsync` con
  `tenant_id`, `source` y `external_key IN (…)`, sin subir `version` (por lo mismo que § 5).
- **Orden:** primero el borrado, después la auditoría que ya existe (`AuditComplianceAsync`). Si el borrado falla, la excepción sale, la
  entrega vuelve con su lease y nada quedó auditado dos veces; el borrado es idempotente. Sin `orders_to_redact` (o vacío), no llama al
  escritor y audita igual.
- La auditoría no cambia de forma: ya guarda `shopifyOrderIds`, que dice qué se pidió borrar. No se agrega acción de auditoría nueva.
- Los pedidos son los que **nombra** el webhook (la tarjeta), no todos los del cliente.
- El comentario de la clase (`ShopifyWebhookDeliveryProcessor.cs:13`, «sólo se auditan») y la línea del README sobre los webhooks de
  cumplimiento (README § Shopify, ~línea 5556) se corrigen.

## 7. Excel de pedidos

No se agrega ninguna llave al catálogo de columnas (`OrdersExportColumnCatalog`) ni a la semilla, y `OrdersExportProcessor` no lee
`BrowserIp`. Se amarra con una prueba (CA-11) para que nadie la sume sin pasar por el owner.

## 8. Contra el contrato aprobado

| Contrato de la tarjeta | Este spec |
| --- | --- |
| `browserIp: string \| null`, `browser_ip` con respaldo `client_details.browser_ip`, en los dos parsers, `varchar(45)` nula, forma canónica, sin relleno, otros orígenes `null` | Igual (§ 3.1-3.3, § 4). La forma canónica mapea IPv4-en-IPv6 a IPv4; no cambia tipo ni nombre. |
| `browserIpOrderCount: number \| null`, ventana `[D−30, D]` incluido él, sin filtro de estado, al leer, una consulta por página, índice `IX_orders_tenant_browser_ip_order_date` parcial | Igual (§ 2.3, § 4). |
| `storeName: string \| null` desde el prefijo de `ExternalKey`, `null` fuera de Shopify | Igual (§ 3.4). |
| `externalShippingTitle` dentro de `shipping` | Igual: la fila pasa a `OrderShippingResponse`, superconjunto de `ShippingResponse` (§ 2.1). |
| `paymentMode: "CashOnDelivery" \| "Prepaid"` en la fila y el detalle, `shipping.cashOnDelivery` se conserva, sin migración | Igual (§ 2.1-2.2). |
| Sin filtros ni orden nuevos, permiso `quotations.order.read`, sin códigos de error | Igual. |
| D-10: fuera del Excel, 180 días, `customers/redact` | Igual (§ 5-7). |

**No hay desviación del contrato aprobado.** No se agrega, quita ni renombra ningún campo, ruta, permiso ni código de error.

## 9. Fuera de alcance

- **El cuerpo crudo de `shopify.webhook_deliveries`** guarda `browser_ip` (y correo, teléfono y dirección) sin purga de entregas
  procesadas en el módulo Shopify; ni la retención de 180 días ni `customers/redact` lo alcanzan. Es anterior a esta tarjeta. Se
  recomienda una tarjeta aparte (purga por corte como `WebhookPurgeWorker` de Messaging, o vaciar `payload` al procesar).
- `customers/redact` sigue sin borrar los demás datos personales del espejo y de los pedidos (nombre, teléfono, dirección): la tarjeta
  sólo pide la IP.
- La IP de la tienda pública (D-8, § 3.5) y de cualquier otro origen.
- Relleno de los pedidos de Shopify ya importados.
- `storeName` de un pedido cuya conexión se borró.
- Cualquier filtro u orden por IP, tienda o modo de pago.

## 10. Pruebas (TDD)

El implementador corre sólo build, unitarias e integración **filtrada por el nombre de sus pruebas**; nunca el gate.

### 10.1 Unitarias de Quotations (`tests/Modules/Quotations/Modules.Quotations.UnitTests/`)

- `OrderTests`: `CreateExternal` guarda la IP canónica: `" 203.0.113.7 "` → `"203.0.113.7"`; `"2001:DB8:0:0:0:0:0:1"` → `"2001:db8::1"`;
  `"::ffff:203.0.113.7"` → `"203.0.113.7"`; `"fe80::1%eth0"` → `"fe80::1"`; `"no-es-ip"`, `""` y `null` → `null` sin lanzar.
- `CreateFromStore` / `CreateManual` dejan `BrowserIp` en `null`; `ApplyExternalEdit` no la toca.
- `OrderPaymentModes` (o el mapeo): `CashOnDelivery = true` → `"CashOnDelivery"`, `false` → `"Prepaid"`.
- `ExternalOrderService.CreateAsync` pasa `BrowserIp` del borrador al pedido; con `AlreadyExisted` no escribe nada (ya cubierto, se
  agrega la aserción de que la IP del existente no cambia).

### 10.2 Unitarias de Shopify (`tests/Modules/Shopify/Modules.Shopify.UnitTests/`)

- `RestOrderParser`: lee `browser_ip`; sin él, `client_details.browser_ip`; con los dos, gana `browser_ip`; ninguno → `null`;
  `"browser_ip": null` → `null`.
- `GraphQlOrderParser`: lee `clientIp`; ausente o `null` → `null`.
- `ShopifyGraphQlClientTests`: `OrderQuery` pide `clientIp` (la prueba de contrato de campos pedidos ↔ leídos).
- `ShopifyOrderIngestion.WritePayload` **no** contiene `browserIp`; `ReadPayload` de un payload viejo sigue leyendo (sin la clave).
- `ShopifyOrderImporter`: el borrador lleva `snapshot.BrowserIp`.
- `ShopifyWebhookDeliveryProcessorTests`: `customers/redact` con `orders_to_redact: [1, 2]` llama a `RedactBrowserIpAsync` con
  `"{shopId}:1"` y `"{shopId}:2"` del tenant de la conexión **antes** de auditar; sin ids no lo llama y audita; si el escritor lanza, no
  audita y la excepción sale.

### 10.3 Integración de Quotations (`tests/Modules/Quotations/Modules.Quotations.IntegrationTests/`)

Sembrar pedidos con IP por el camino externo (`IExternalOrderWriter`) o, si hace falta fijar fechas, ajustando `order_date` por SQL en la
prueba (un `INSERT` a mano tiene que llenar las columnas propias, regla `quotations-pos-catalog`).

- `OrderListBrowserIpApiTests` (nueva) sobre `GET /orders`:
  - `ThePeerThirtyDaysBeforeCounts` y `ThePeerThirtyOneDaysBeforeDoesNot` (CA-2).
  - `AnOrderAloneCountsOne` (CA-2).
  - `AnotherTenantWithTheSameIpNeverCounts` (CA-3), con el mismo `browser_ip` y fechas dentro de la ventana en el otro tenant.
  - `AnOrderWithoutIpHasNullIpAndNullCount` y `OrdersWithoutIpDoNotAddToTheCount` (CA-4).
  - `CancelledAndArchivedPeersCount` (CA-5).
  - `ALaterDatedPeerDoesNotCountForTheEarlierOrder` (§ 2.3).
  - `TheTotalAndTheFiltersDoNotChange` (CA-14).
  - CA-6: con un interceptor de comandos de EF (o el contador del harness, si existe) que cuente las sentencias del conteo para una
    página de varias filas con IP = 1, y = 0 para una página sin IP. Si el harness no lo permite sin inventar infraestructura, se
    amarra por revisión del método (una sola llamada a `CountByBrowserIpAsync` en `ToListItemsAsync`) y se dice en la tarjeta.
- `OrderListApiTests` (existente), aserciones nuevas: `shipping.externalShippingTitle` igual que en el detalle (CA-9); `paymentMode`
  en fila y detalle (CA-10); `storeName` `null` en un pedido manual (CA-8).
- `OrderExportApiTests`: el archivo de un pedido con IP no contiene la IP y el catálogo no tiene la llave (CA-11).
- `OrderBrowserIpMigrationTests` (nueva, patrón de `OrderStatusAxesMigrationTests`): la columna y el índice parcial existen con su
  filtro; un pedido sembrado antes de la migración queda con `browser_ip` nulo (CA-1).
- `OrderBrowserIpPurgeTests` (nueva, llama al procesador directo): 181 días → `NULL`; 179 → se conserva; `version` y `updated_at` sin
  cambio; dos pasadas seguidas dan lo mismo; más de 1000 filas se limpian en una pasada (CA-12).
- `ExternalOrderService.RedactBrowserIpAsync`: limpia sólo las claves dadas del tenant y el origen dados; otra clave, otro tenant u otro
  origen con la misma clave quedan intactos; sin subir `version` (CA-13).

### 10.4 Integración de Shopify (`tests/Modules/Shopify/Modules.Shopify.IntegrationTests/`)

- Webhook `orders/create` con `browser_ip` → el pedido de QEP la tiene (por `GET /orders`); con sólo `client_details.browser_ip`,
  también; con una IP inválida, el pedido entra con `null` (CA-7).
- La conciliación (GraphQL de prueba) con `clientIp` → el pedido la tiene (CA-7).
- `storeName` de un pedido de Shopify = `shopName` de la conexión (CA-8).
- `customers/redact` con el pedido en `orders_to_redact` → la fila de la lista sale con `browserIp: null` y `browserIpOrderCount:
  null`; otro pedido de la misma tienda no nombrado conserva su IP; un `orders/updated` posterior del pedido borrado no la revive (CA-13).

### 10.5 Bootstrapper (`tests/Bootstrapper/Bootstrapper.UnitTests/`)

- `OrderStoreNameLookupTests`: `shopName` → ese; sin `shopName`, `Name` de la conexión; sin los dos, `shopDomain`; una conexión de otro
  tenant con el mismo `shopId` no se usa; dos conexiones con el mismo `shopId` → la `Active`; origen distinto de Shopify → vacío;
  una clave sin `:` o con un `shopId` desconocido no aparece.
- `ShopifyOrderImporter.ShopIdOf` es la inversa de `ExternalKey` (prueba en Shopify.UnitTests).

### 10.6 Arquitectura

- `MultiReplicaInventory`: entrada `Idempotent` para `OrderBrowserIpPurgeWorker` (`MultiReplicaInventoryTests` la exige).
- `QuotationsLayerTests`, `ShopifyLayerTests`: deben seguir en verde sin modificarlas (ninguna referencia nueva entre módulos).

## 11. Rebanado para el implementador

Tres bloques (regla «Ejecución de planes: por bloques»), un commit por tarea:

1. **Bloque A — Quotations (dato, lectura y contrato).** Dominio `BrowserIp` + normalización; mapeo y migración `AddOrderBrowserIp`;
   `ExternalOrderDraft.BrowserIp`; `CountByBrowserIpAsync`; `IOrderStoreNameLookup` (puerto) y su uso en `ToListItemsAsync`;
   `OrderListItemDto`/`OrderListItemResponse` (shipping con título, `browserIp`, `browserIpOrderCount`, `storeName`, `paymentMode`);
   `OrderResponse.PaymentMode`; prueba del Excel.
2. **Bloque B — Shopify y Bootstrapper (ingesta y nombre).** Snapshot con `BrowserIp` `[JsonIgnore]`; parsers REST y GraphQL;
   `OrderQuery` con `clientIp`; `ShopifyOrderDraft.BrowserIp` y el importador; `ShopifyOrderWriter`; `ShopifyOrderImporter.ShopIdOf`;
   adaptador `OrderStoreNameLookup` y su registro en `QepServiceCollectionExtensions`.
3. **Bloque C — Privacidad (D-10).** Procesador y worker de purga, opciones y validador, `appsettings.json`, `MultiReplicaInventory`;
   `RedactBrowserIpAsync` (repositorio, `IExternalOrderWriter`, `IShopifyOrderWriter`, adaptador) y `customers/redact` en el procesador
   de webhooks; README y comentarios.

## 12. Archivos de producción que se tocan

**Quotations**
- `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs` — `BrowserIp`, `BrowserIpMaxLength`, parámetro de `CreateExternal`,
  normalización.
- `src/Modules/Quotations/Modules.Quotations.Application/OrdersDtos.cs` — `OrderListItemResponse` (shipping `OrderShippingResponse`,
  campos nuevos con su motivo BFF), `OrderResponse.PaymentMode`, comentario de `OrderShippingResponse`, constantes `OrderPaymentModes`
  (como `WholesaleApprovals`).
- `src/Modules/Quotations/Modules.Quotations.Application/ListOrders.cs` — `OrderListItemDto` y el puerto nuevo en `ListOrdersHandler`.
- `src/Modules/Quotations/Modules.Quotations.Application/OrderListing.cs` — conteo y nombres de tienda por página.
- `src/Modules/Quotations/Modules.Quotations.Application/OrderMapping.cs` — `ToListItemDto`.
- `src/Modules/Quotations/Modules.Quotations.Application/OrderResponseComposer.cs` — `paymentMode` del detalle.
- `src/Modules/Quotations/Modules.Quotations.Application/IOrderRepository.cs` — `CountByBrowserIpAsync`, `ClearBrowserIpAsync`.
- `src/Modules/Quotations/Modules.Quotations.Application/IExternalOrderWriter.cs` — `ExternalOrderDraft.BrowserIp`,
  `RedactBrowserIpAsync` en la interfaz y en `ExternalOrderService`.
- `src/Modules/Quotations/Modules.Quotations.Application/IOrderStoreNameLookup.cs` (nuevo) — el puerto.
- `src/Modules/Quotations/Modules.Quotations.Api/OrderEndpoints.cs` — `ToListItemResponse`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/OrderRepository.cs` — las dos consultas.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs` — columna e índice.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/<ts>_AddOrderBrowserIp.cs` (+ `.Designer.cs` y
  `QuotationsDbContextModelSnapshot.cs`).
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Retention/OrderBrowserIpPurgeProcessor.cs` y
  `OrderBrowserIpPurgeWorker.cs` (nuevos).
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/QuotationsOptions.cs`, `QuotationsOptionsValidator.cs`,
  `QuotationsInfrastructureExtensions.cs` — intervalo, validación y registro.

**Shopify**
- `src/Modules/Shopify/Modules.Shopify.Application/ShopifyOrderSnapshot.cs` — `BrowserIp` `[JsonIgnore]`.
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/Parsing/RestOrderParser.cs` y `GraphQlOrderParser.cs`.
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/Admin/ShopifyGraphQlClient.cs` — `clientIp` en `OrderQuery`.
- `src/Modules/Shopify/Modules.Shopify.Application/ShopifyPorts.cs` — `ShopifyOrderDraft.BrowserIp`,
  `IShopifyOrderWriter.RedactBrowserIpAsync`.
- `src/Modules/Shopify/Modules.Shopify.Application/ShopifyOrderImporter.cs` — `Draft` con la IP, `ShopIdOf`.
- `src/Modules/Shopify/Modules.Shopify.Application/ShopifyWebhookDeliveryProcessor.cs` — `customers/redact`.

**Bootstrapper y configuración**
- `src/Bootstrapper/ShopifyOrderWriter.cs` — `BrowserIp` al borrador y `RedactBrowserIpAsync`.
- `src/Bootstrapper/OrderStoreNameLookup.cs` (nuevo) — adaptador sobre `IIntegrationConnectionRepository`.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — registro del adaptador.
- `src/Api/appsettings.json` (y `appsettings.example.json` si lista `Quotations`) — `Quotations:BrowserIpPurgeIntervalHours`.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` — la entrada del worker (no es una prueba modificada: es el
  inventario que la prueba lee).

**Documentación (al cerrar)**
- `README.md` — línea de los webhooks de cumplimiento; contrato de la fila si el README lo documenta.
- Sugerido para `.claude/rules/shopify.md`: «La IP del navegador no va al espejo (`[JsonIgnore]` en `ShopifyOrderSnapshot.BrowserIp`):
  sólo vive en `quotations.orders.browser_ip`, que es lo que cubren la purga de 180 días y `customers/redact`».
