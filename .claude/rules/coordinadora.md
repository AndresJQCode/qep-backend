---
paths:
  - "src/Modules/Coordinadora/**"
  - "tests/Modules/Coordinadora/**"
  - "src/Bootstrapper/Coordinadora*.cs"
  - "src/Modules/Integrations/**/Coordinadora/**"
---

# Coordinadora (guías de un pedido)

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **Los dos servidores de Coordinadora hablan JSON-RPC 2.0** (el AGS y el de guías; spec 2026-12-17). El spec de 2026-11-21 supuso SOAP 1.2
  para guías copiando un cliente PHP público y Coordinadora contestaba un error genérico (`fault_0`): no se vuelve a SOAP ni se «prueba»
  otro protocolo sin contrastar con Postman. **Siguen abiertas** V-4 (que el AGS acepte `Cotizador.cotizar` con `params: {"p": {…}}` y la
  forma de su `result`) y V-5: `Guias.rastreoSimple` **no tiene contrato verificado y el cliente no la llama**
  (`/track` responde 503 y la fila no cambia). No se inventa su contrato por analogía: se espera a las respuestas de Postman del owner.
  `Guias.anularGuia` sí se llama (contrato del owner, spec 2026-12-21): `id` = `id_cliente` y en `params` sólo `codigo_remision`, `usuario` y
  `clave`. **El único éxito verificado es `result: true` con 2xx**; `result: false` u otra cosa **no es un rechazo** sino «sin respuesta» (503,
  la fila sigue `Created`), y un rechazo sigue siendo sólo un `error` objeto o `result.error: true`. La llamada y el guardado van con
  `CancellationToken.None`, y dentro del candado del pedido (`LockOrderAsync`): dos `/cancel` a la vez llaman una sola vez y el segundo da 404. Tampoco se inventa el `id_rotulo` (es el `labelFormat` de la configuración, sin valor por defecto: sin él
  el rótulo en vivo es 422 y no se llama; en el código es `LabelId` y sólo se imprime con un valor numérico, un `PDF` viejo es 422; el JSON
  `labelFormat` y la columna `label_format` conservan el nombre, y la columna sólo se renombra con expand/contract), ni la forma de un elemento de `recaudos[]` (con el recaudo prendido el armador devuelve
  `collect_on_delivery_unsupported`), ni el correo de `notificaciones`. El portal `developers.coordinadora.com` (REST, OAuth2) no se usó.
- **Falta saber qué contesta Coordinadora al anular una guía ya anulada, o una que no se puede anular** (DP-1 del spec 2026-12-21). Hay un
  caso trabado: si Coordinadora anuló y la respuesta se perdió, la fila sigue `Created`; `/resolve` sólo acepta `Unknown`, así que, si al
  repetir `/cancel` contesta un error, **no hay salida manual** hasta tener ese contrato. No se inventa una ni se toma un error por «ya anulada».
- **El texto libre de un rechazo no va en el mensaje de una excepción** (anular, rótulo y cotización): `ApiExceptionHandler` lo escribe en el log y
  `platform.request_failures` lo guarda. El mensaje lleva sólo el `code` seguro.
- **Con `ubl` automática (`packagingType = 0`) el código de producto es `"0"` exacto.** Coordinadora rechazó `Guias.generarGuia` el 2026-12-17
  (tenant QCode) con «El codigo de producto para la ubl cero debe de ser cero» (guía `Rejected`, `errorCode` `-1`) porque la configuración
  guardó `ubl 0` con otro producto. La regla es `CoordinadoraSettings.ProductCodeFitsPackaging` y la aplican el validador del `PUT` (422
  `validation.failed` con `errors.productCode`) y `CoordinadoraSettings.Update` (`coordinadora.settings.product_code_must_be_zero`); sin
  `productCode` no se restringe (la configuración queda `sender_incomplete`) y con `packagingType = 1` tampoco. El armador **no corrige ni fuerza**
  el valor: manda lo guardado, y una fila vieja con la combinación mala no se migra ni se borra (sólo el siguiente `PUT` la rechaza).
  `"00"` no cuenta como cero mientras no se verifique con Coordinadora (la cotización manda `producto` como texto tal cual).
- **El nivel de servicio es una lista cerrada: `1`, `22` y `26`** (`serviceLevel`, `nivel_servicio`; `CoordinadoraSettings.AllowedServiceLevels`, una sola
  fuente para `Update` y el validador del `PUT`: 422 `validation.failed` con `errors.serviceLevel` y, si el validador se salta, el dominio
  `coordinadora.settings.service_level_not_allowed`). **Sale del desplegable que el owner pegó el 2026-12-17, no de la documentación de Coordinadora.**
  Los nombres (Estándar, Recaudo contra entrega, Entrega mismo día) los pone el frontend y el backend no los devuelve ni los nombra en el código. **No se
  asume relación del `22` con `collectOnDelivery` ni con `collect_on_delivery_unsupported`.** Una fila vieja con otro nivel (antes valía 0-99) no se
  migra ni se borra, sin `CHECK`: se lee igual y el armador y el cotizador mandan lo guardado; sólo el siguiente `PUT` la rechaza. Decisión pendiente
  del owner (DP-1): si la lista completa de Coordinadora tiene más niveles; si aparecen, se agregan a `AllowedServiceLevels` y aquí.
- **No hay reenvío de una guía.** Coordinadora no tiene clave de idempotencia: un timeout o un 5xx al crear deja la fila en `Unknown`
  y la resuelve una persona (`POST …/resolve`), nunca un reintento automático. Una `Pending` cuyo reclamo de 2 min venció pasa a
  `Unknown` al leerla (`ExpireIfStale`). «Reintentar la Pending» generaría dos guías que Coordinadora cobra. Por lo mismo, **sólo un `error` de JSON-RPC (con HTTP 2xx o 4xx) o un
  `result.error: true` es un rechazo** que libera el pedido; red, timeout, **todo 5xx, con o sin `error`** (el servidor pudo fallar después de crear la
  guía, y reenviarla o liberar el pedido la cobra dos veces), 3xx, 4xx sin JSON, un cuerpo ilegible, un `result` sin `codigo_remision` o con un número que
  no cumple la regla del `/resolve` (letras, dígitos o guiones, hasta 30) quedan `Unknown` (`CoordinadoraApiClient`, un solo clasificador para guías y rótulo;
  en el rótulo, un 5xx es `503 coordinadora.unavailable`). La cotización (`QuoteAsync`) no pasa por ahí y sí lee un `error` con 5xx como rechazo. El `code`
  externo sólo llega a `error_code`, al DTO, a la auditoría y al 422 del rótulo si es un identificador corto (`SafeCode`); el PDF sólo se guarda si empieza
  por `%PDF`. Y la llamada posterior al commit corre con
  `CancellationToken.None`: si el request se cancela mientras Coordinadora contesta, el número de guía se guarda igual.
- **Una cuenta de Coordinadora por tenant** (`maxConnections: 1` en el proveedor): el módulo toma «la conexión del tenant» sin que el
  pedido elija cuál. Si el proveedor pasa a admitir varias, `CoordinadoraShipmentSupport.LoadAsync` necesita un criterio para elegir.
- **El probador de la conexión no verifica credenciales:** llama `Cotizador.departamentos`, que no las lleva. Ninguna lectura barata
  del AGS ni de guías las valida sin cotizar o generar algo con una cuenta y un producto que viven en la configuración del módulo.
  Las credenciales se confirman con la primera cotización (apikey/clave) y la primera guía (usuario/clave de guías).
- **El recaudo contraentrega nace apagado** (`collect_on_delivery`): un recaudo es una obligación financiera y no hay cuenta de
  pruebas. Un seed nunca lo prende, y una prueba sólo en su propio mundo: las del bloqueo `collect_on_delivery_unsupported` (CA-9) lo prenden por el `PUT` real y en ningún otro caso. Con el interruptor prendido y un pedido contraentrega el armador no arma la guía (`collect_on_delivery_unsupported`) hasta que se conozca la forma de `recaudos[]`; `recaudos` va `[]` siempre.
- **`request_json`, `error_detail` y `label_pdf` llevan datos del destinatario** y sólo los leen los handlers del módulo: ningún `GET`
  devuelve la petición ni el rótulo salvo `…/label` (con `coordinadora.shipment.manage`). El cliente HTTP `coordinadora` y el del
  probador `integrations.coordinadora` no tienen loggers (`RemoveAllLoggers`) ni siguen redirecciones: las claves viajan en el cuerpo
  (`CompositionRootTests.TheCoordinadoraHttpClientsHaveNoLoggersAndNoRedirects`). **El log propio del cliente de guías** (`ILogger`, un
  `Warning` por rechazo o falla sin respuesta) lleva sólo la operación, el `ConnectionId`, el código (si es un identificador corto) o el
  motivo y la **longitud** del mensaje: nunca el cuerpo, `usuario`, `clave` ni su hash, la contraseña, el `apikey`, un PDF ni el texto libre
  de Coordinadora, que puede repetir nombre, teléfono y dirección del destinatario. Ese texto, limpio de credenciales (`***`), sin
  caracteres de control y recortado a 200, va sólo a `error_detail`.
- **Los dos índices de `coordinadora.shipments` van sobre las mismas columnas y se declaran con nombre.** Un segundo `HasIndex` sin
  nombre sobre `(tenant_id, order_id)` es el mismo índice y lo renombra, y `CoordinadoraUnitOfWork` traduce
  `IX_shipments_tenant_order_live` por nombre a `409 coordinadora.shipment.already_exists`: renombrarlo compila y deja la carrera en 500.
- **La ciudad va como DIVIPOLA + `000`** (`CoordinadoraCityRef.CoordinadoraCode`) y sólo si `City.CoordinadoraName` no es nulo: una
  ciudad que Coordinadora no lista es `recipient_city_not_served`, no un código inventado. El snapshot que decide eso es
  `coordinadora-cities.json` (README § Nombres de ciudad de Coordinadora).
- **El pedido no cambia por tener guía** (spec §2 y §9, P-2): el puerto `IExternalOrderShipping` de Quotations es de sólo lectura y
  `Order` no tiene número de guía. Si el owner decide escribirlo en el pedido o sacarlo en el Excel, es una columna nueva de
  Quotations con su spec, no un atajo desde este módulo.
