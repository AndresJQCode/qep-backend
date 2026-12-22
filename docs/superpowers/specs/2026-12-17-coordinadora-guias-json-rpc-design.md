# Coordinadora: el servidor de guías habla JSON-RPC, no SOAP — diseño

Tarjeta: [531 - [backend] Coordinadora: el servidor de guías habla JSON-RPC, no SOAP](https://trello.com/c/OW8ROKHy).
Rama: `feature/coordinadora-json-rpc` (desde `develop`). Corrige el spec
[`2026-11-21-integracion-coordinadora-design.md`](2026-11-21-integracion-coordinadora-design.md) (§3, §5, §8 y §9) y cierra
V-1, V-2 y V-3 de ese spec con el contrato que el owner probó en Postman.

## 1. Qué y por qué

El cliente de guías de Coordinadora manda un sobre SOAP 1.2 (`Guias_generarGuia`) y Coordinadora contesta un error genérico: la
guía queda `Unknown` con `errorCode: "fault_0"` y `errorDetail: null`. El spec de 2026-11-21 supuso SOAP copiando un cliente PHP
público; el owner probó el mismo endpoint por JSON-RPC 2.0 y funciona. Esta tarjeta pasa `generarGuia` e `imprimirRotulos` a
JSON-RPC con el contrato probado, guarda y registra el mensaje de error de Coordinadora, y quita el SOAP.

Prototipo: no aplica: sin UI
Necesidad: ninguna
Evidencia: ninguna — no cambian rutas, DTO ni códigos de error hacia el frontend (§ «No cambia» del pedido). Lo único que el
frontend puede ver distinto son valores dentro de estructuras que ya existen: el texto de `errorDetail`, que ahora llega lleno, y
un código nuevo, `collect_on_delivery_unsupported`, en la lista abierta `details.missing` del 422 `coordinadora.shipment.not_ready`
que ya existe. `coordinadora-missing.ts` lo pinta con su rama `default` (CA-11).

### Criterios de aceptación

- **CA-1 — generarGuia por JSON-RPC.** `CreateGuideAsync` hace `POST` a `Coordinadora:GuidesUrl` con `Content-Type: application/json`
  y el cuerpo `{"jsonrpc":"2.0","id":0,"method":"Guias.generarGuia","params":{…}}`. `params` lleva `id_cliente` (número JSON),
  `usuario` y `clave` (SHA-256 en hexadecimal minúsculo de la contraseña de guías). Nada sale como `application/soap+xml` ni con
  sobre XML. Si el `clientId` de la conexión no es numérico, no se llama a Coordinadora y la guía queda `Rejected` con
  `errorCode` `client_id_invalid` y un `errorDetail` que lo explica.
- **CA-2 — el cuerpo de generarGuia es el del contrato.** `params` lleva exactamente estos campos, más las credenciales del CA-1:
  `nombre_remitente`, `direccion_remitente`, `telefono_remitente`, `ciudad_remitente`, `nit_remitente`, `nit_destinatario`,
  `div_destinatario` (`""`), `nombre_destinatario`, `direccion_destinatario`, `ciudad_destinatario`, `telefono_destinatario`,
  `valor_declarado` (número), `codigo_cuenta` (número), `codigo_producto` (número), `nivel_servicio` (número), `contenido`,
  `referencia`, `observaciones`, `estado` (`"IMPRESO"`), `detalle[]` (`ubl`, `alto`, `ancho`, `largo`, `peso`, `unidades`,
  `referencia`, `nombre_empaque`), `recaudos` (arreglo; `[]` sin recaudo), `margen_izquierdo` y `margen_superior` (número `0`),
  `atributo1_nombre` y `atributo1_valor` (texto vacío), `notificaciones` (arreglo) y `atributos_retorno` (`{}`). No salen
  `codigo_remision`, `fecha`, `id_remitente`, `id_rotulo`, `linea`, `cuenta_contable`, `centro_costos`, `usuario_vmi`,
  `formato_impresion`, `nro_doc_radicados` ni `nro_sobre`.
- **CA-3 — la respuesta de generarGuia.** Con `error: null` y `result.codigo_remision` la guía queda `Created` con ese número. Si
  `result.pdf_rotulo` trae un PDF en base64, se guarda como rótulo (`LabelPdf`); vacío o ilegible, la guía queda `Created` sin
  rótulo guardado (se pide en vivo, CA-7). `result.pdf_guia` no se guarda (§2, decisión pendiente (c)).
- **CA-4 — un rechazo trae el mensaje de Coordinadora.** *(Corregido por el
  [spec de la deuda](2026-12-17-coordinadora-deuda-json-rpc-design.md), D-1: un `error` con HTTP 5xx ya no es un rechazo, es «sin respuesta» y
  deja la guía `Unknown`; sólo 2xx y 4xx.)* Un `error` JSON-RPC no nulo, con HTTP 2xx o 4xx, o un
  `result.error: true` es un rechazo: la guía queda `Rejected`, el pedido queda libre, `errorCode` = el `code` del error (o
  `error`) y `errorDetail` = su `message` (o `result.errorMessage`), recortado a 200 caracteres y sin ninguna credencial. Sin
  `message` no se vuelca el objeto del error: `errorDetail` queda vacío.
- **CA-5 — una falla sin respuesta no se reenvía.** Red, timeout, 5xx sin `error` JSON-RPC, un 3xx, un 4xx sin JSON, un cuerpo
  ilegible o un `result` sin `codigo_remision` dejan la guía `Unknown` (la resuelve una persona), con exactamente **una** llamada a
  Coordinadora.
- **CA-6 — log sin secretos.** Cada rechazo y cada falla sin respuesta de las operaciones de guías escriben un log `Warning` con la
  operación, el `ConnectionId`, el código o el motivo y, en un rechazo, la **longitud** del mensaje, nunca el mensaje (puede repetir
  nombre, teléfono y dirección del destinatario). El `code` externo sólo entra si casa con `^[A-Za-z0-9_.-]{1,32}$`; si no, va el
  literal `error`. También escriben el log los rechazos locales por `clientId` no numérico (`client_id_invalid`, en generarGuia y en
  imprimirRotulos), con el motivo literal. El mensaje completo, limpio de credenciales, sin caracteres de control y recortado a 200,
  va sólo a `errorDetail`. El log nunca lleva el cuerpo de la petición ni el de la respuesta, `usuario`, `clave`, la contraseña, el
  `apikey` ni un PDF. Sólo un `error` que es un objeto JSON es un rechazo: `false`, `""` o `0` no lo son.
- **CA-7 — el rótulo en vivo por imprimirRotulos.** `GET …/coordinadora-shipment/label` sin rótulo guardado llama
  `{"jsonrpc":"2.0","id":<id_cliente como número>,"method":"Guias.imprimirRotulos","params":{"id_rotulo":<labelFormat de la configuración, texto>,"codigos_remisiones":[<guía>],"usuario":…,"clave":…}}`.
  `result.rotulos` en base64 es el PDF. `result.error: true` o un `error` JSON-RPC es `422 coordinadora.carrier_rejected` con el
  código de Coordinadora (sin su mensaje, que llegaba al log: tarjeta 595); sin `rotulos` legible, `503 coordinadora.unavailable`. Si la configuración no tiene `labelFormat`, es
  `422 coordinadora.settings.value_invalid`, que nombra el campo, y no se llama a Coordinadora. Con un `clientId` no numérico es
  `409 coordinadora.connection_unavailable`, también sin llamar. Con rótulo guardado no se llama a Coordinadora.
- **CA-8 — rastreo y anulación sin contrato.** `TrackAsync` y `CancelGuideAsync` no llaman a Coordinadora: `POST …/track` y
  `POST …/cancel` responden `503 coordinadora.unavailable`, con un mensaje que dice que la operación no tiene contrato verificado
  (V-5) —en `/cancel` también, sin decir que Coordinadora no contestó—, y la fila no cambia: sigue `Created`, sin `tracking_*` nuevos.
- **CA-9 — sin SOAP.** `CoordinadoraSoap.cs`, `CoordinadoraOptions.GuidesNamespace` y `EffectiveGuidesNamespace()`, la clave
  `GuidesNamespace` de `appsettings.example.json` y su `UseSetting` del harness desaparecen. Nada en `src/` ni en `tests/` nombra
  `soap` (sin distinguir mayúsculas), y `ConfigurationExampleTests` sigue en verde.
- **CA-10 — documentación corregida.** El spec de 2026-11-21 (§3, §5.2, §5.3, §5.4, §5.5, §8 y §9), la sección «Integración con
  Coordinadora» del `README.md` y `.claude/rules/coordinadora.md` describen el contrato JSON-RPC, sin SOAP: V-1 desaparece, V-2 y
  V-3 quedan resueltas, V-5 sigue abierta.
- **CA-11 — recaudo sin forma conocida.** Con `collectOnDelivery` prendido y el pedido contraentrega, el armador no arma la guía:
  devuelve el faltante `collect_on_delivery_unsupported` (422 `not_ready` en el `POST`, `ready: false` en el `preview`) y nada sale a
  Coordinadora. El contrato probado sólo dice que `recaudos` es un arreglo, no la forma de sus elementos. Mandar `[]` despacharía
  un contraentrega sin recaudo.

### Copia del pedido (descripción de la tarjeta, fiel)

```text
Qué y por qué. Pasar el cliente de guías de Coordinadora de SOAP 1.2 a JSON-RPC 2.0. Hoy `CreateGuideAsync` manda un envelope SOAP (`Guias_generarGuia`) a `Coordinadora:GuidesUrl` y Coordinadora responde con un error genérico: la guía queda `Unknown` con `errorCode: "fault_0"` y `errorDetail: null`. El spec (§5) supuso SOAP porque copió el cliente PHP público `saulmoralespa/coordinadora-webservice-php`; nunca se llamó al servidor. El owner probó el mismo endpoint por Postman y funciona por JSON-RPC. Viene de card 179 (validar contrato V-1 a V-5): esta tarjeta cierra V-1, V-2 y V-3 con el contrato real.
Estado: por construir. Módulo `Coordinadora` ya en develop (merge 74b91ccf6). Spec a corregir: docs/superpowers/specs/2026-11-21-integracion-coordinadora-design.md (§5 y §9).
Contrato (probado por el owner en Postman contra https://guias.coordinadora.com/ws/guias/1.6/server.php; valores de ejemplo, sin credenciales):
Todas las llamadas: POST, Content-Type: application/json, cuerpo {"jsonrpc":"2.0","id":<ver cada una>,"method":"Guias.<operación>","params":{…}}. La autenticación va dentro de `params`: `usuario` y `clave` (SHA-256 en hexadecimal de la contraseña). El `id_cliente` va en `params` en generarGuia y como `id` del JSON-RPC en imprimirRotulos.
1. Guias.generarGuia (id: 0). params:
 - id_cliente (número), usuario, clave.
 - Remitente: nombre_remitente, direccion_remitente, telefono_remitente, ciudad_remitente (8 dígitos), nit_remitente.
 - Destinatario: nit_destinatario, div_destinatario (""), nombre_destinatario, direccion_destinatario, ciudad_destinatario, telefono_destinatario.
 - Envío: valor_declarado (número), codigo_cuenta (número), codigo_producto (número), nivel_servicio (número), contenido, referencia, observaciones, estado ("IMPRESO").
 - detalle[]: ubl, alto, ancho, largo, peso, unidades, referencia, nombre_empaque.
 - recaudos: ARREGLO ([] sin recaudo). Cierra V-3: hoy se manda como texto.
 - margen_izquierdo y margen_superior: número (0). atributo1_nombre y atributo1_valor: texto. notificaciones[]: {tipo_medio:"1", destino_notificacion:<correo>}. atributos_retorno: {}.
 - Respuesta: result.codigo_remision (la guía), result.id_remision, result.pdf_guia (PDF base64), result.pdf_rotulo (puede venir vacío), result.referencia, result.url_terceros. error: null si salió bien. Cierra V-2 para la guía: el PDF viene en pdf_guia.
2. Guias.imprimirRotulos (id: <id_cliente>). params: id_rotulo (texto, "58" en el ejemplo), codigos_remisiones (arreglo de números de guía), usuario, clave. Respuesta: result.error (bool), result.errorMessage, result.rotulos (PDF base64) y result.rotulosRd. Cierra V-2 para el rótulo.
3. Guias.rastreoSimple, Guias.anularGuia: SIN contrato todavía (V-5 sigue abierta). NO se implementan en esta tarjeta; hoy van por SOAP: decidir qué se hace con ellas (ver abajo, «lo que debes decidir»).
Diferencias entre el GuideBody actual (CoordinadoraGuideBuilder.cs:136) y el contrato probado:
 - Hoy se manda y no está en el contrato: codigo_remision, fecha, id_remitente, id_rotulo, linea, cuenta_contable, centro_costos, usuario_vmi, formato_impresion.
 - Hoy div_destinatario va "0" y nit_destinatario cae a "0" sin identificación; el contrato usa "" y un NIT real. Confirmar con una guía real qué acepta sin documento (decisión pendiente del owner).
 - Falta mandar notificaciones, atributos_retorno y los márgenes numéricos.
Errores: un `error` JSON-RPC o result.error:true es rechazo del servidor y trae mensaje: guardarlo en `errorDetail` y en el log. Hoy el mensaje se descarta (fault_<tipo>, errorDetail null) y el módulo no escribe ningún log. errorCode y errorDetail ya llegan al frontend (pinta errorDetail ?? errorCode). La regla «nunca reenviar una guía» no cambia: sin idempotencia, una falla sin respuesta (red, timeout, 5xx, ilegible) deja la guía Unknown y la resuelve una persona.
No cambia: rutas del backend, DTO y comportamiento del frontend (/coordinadora-shipment, estados Pending|Created|Unknown|Rejected|Failed|Cancelled, «Resolver»). El AGS (Cotizador.*) ya va por JSON-RPC. Sin cambio de contrato HTTP hacia el frontend.
Requisitos:
 - Cliente de guías por JSON-RPC y cuerpo de generarGuia como arriba. Pruebas con un doble que devuelva las dos respuestas de este contrato.
 - id_rotulo: decidir de dónde sale. Recomendación: de la configuración de la conexión (LabelFormat ya existe), sin valor por defecto inventado.
 - Guardar el mensaje de error de Coordinadora en errorDetail y escribir un log sin credenciales ni PDFs.
 - Corregir el spec: §5 (sin SOAP), §9 (V-1 desaparece, V-3 resuelta como arreglo, V-2 resuelta, V-5 abierta) y el README de la integración.
 - Quitar Coordinadora:GuidesNamespace y CoordinadoraSoap cuando ya nada los use.
 - Rematar con la card 179 (guía real de prueba, rótulo, rastreo, anular): FUERA de esta tarjeta, la hace el owner/otra ronda.
Decisiones pendientes del owner: (a) curl/respuestas Postman de rastreoSimple y anularGuia (sin ellos quedan sin implementar); (b) qué manda Coordinadora como nit_destinatario/div_destinatario sin documento.
```

## 2. Diseño

Todo queda dentro del módulo `Coordinadora`, en las capas que ya tiene. No hay migración, ni puerto nuevo, ni módulo nuevo.

**Infrastructure — `Modules.Coordinadora.Infrastructure/Api/CoordinadoraApiClient.cs`** (cliente tipado de `ICoordinadoraApi`, el
mismo `HttpClient` nombrado `coordinadora`, sin loggers de `HttpClient` y sin redirecciones):

- Un solo camino JSON-RPC para los dos servidores. El transporte (`SendAsync`) y la lectura de `error`/`result` que hoy usa
  `QuoteAsync` se comparten con las guías: un helper privado arma `{"jsonrpc":"2.0","id":…,"method":…,"params":…}` y otro
  clasifica la respuesta. `SendAsync` deja de consultar `CoordinadoraSoap`: un 5xx es transitorio salvo que el cuerpo sea un
  `error` JSON-RPC (`LooksLikeJsonRpcError`, que ya existe).
- Constantes: `CreateGuideMethod = "Guias.generarGuia"` (`id` `0`) y `PrintLabelsMethod = "Guias.imprimirRotulos"` (`id` = id_cliente).
  Las constantes `Guias_*` de SOAP desaparecen.
- **`clave` (decisión iii):** `GuidesPasswordHash` (ya existe: `Convert.ToHexStringLower(SHA256.HashData(UTF8(password)))`) se
  calcula en cada llamada y sólo se escribe en `params`. No se guarda en `request_json` (el armador no conoce credenciales), no
  entra en ninguna excepción ni en el log, y el limpiador del CA-4 la reemplaza por `***` si Coordinadora la devuelve en un mensaje.
- **`id_cliente` (decisión iv):** `CoordinadoraCredentials.ClientId` es texto (el campo de Integrations acepta
  `^[0-9A-Za-z_-]{1,32}$`). El cliente lo convierte con `long.TryParse(…, NumberStyles.None, CultureInfo.InvariantCulture)`. En
  `generarGuia` va como `params.id_cliente` (número) y en `imprimirRotulos` como el `id` del sobre JSON-RPC (número). Si no es
  numérico no se llama: `CreateGuideAsync` devuelve `Rejected("client_id_invalid", …)` (nada salió, así que liberar el pedido es
  seguro) y `PrintLabelAsync` lanza `ResourceConflictException(CoordinadoraErrorCodes.ConnectionUnavailable, …)`, la misma
  excepción que usa `CoordinadoraShipmentSupport.CredentialsAsync`. No se endurece el patrón del campo en Integrations: es otro
  módulo y una conexión ya guardada dejaría de validar.
- **`CreateGuideAsync`:** toma el `params` sin credenciales que armó `CoordinadoraGuideBuilder` (`CoordinadoraGuideRequest.Json`) y
  le agrega `id_cliente`, `usuario` y `clave`, como `QuoteAsync` agrega `nit`/`apikey`/`clave` a `p`. La clasificación:
  `error` no nulo → `Rejected` (CA-4); `result.error` verdadero → `Rejected` con `result.errorMessage`; `result.codigo_remision`
  con texto → `Created(número, pdf_rotulo decodificado o null)`. Todo lo demás (sin cuerpo JSON, 5xx, 3xx, 4xx sin JSON, `result`
  sin número, red, timeout) → `Transient` (CA-5). Un `pdf_rotulo` que no decodifica no degrada una guía creada: queda `null`.
- **`pdf_guia` no se guarda** [decisión del diseño]. El dominio tiene un solo PDF, `LabelPdf`, y la pantalla lo descarga como
  rótulo. Guardar el PDF de la guía como rótulo entregaría otro documento con el nombre del rótulo, y guardarlo aparte necesita
  una columna, una migración y una ruta nueva, que ya es un contrato. Queda como decisión pendiente del owner (c).
- **`PrintLabelAsync(credentials, labelId, guideNumber, ct)`:** firma nueva del puerto, que ahora recibe `labelId`. Arma
  `params` con `id_rotulo` = `labelId` (texto), `codigos_remisiones` = `[guideNumber]`, `usuario` y `clave`, y usa el id_cliente
  numérico como `id` del sobre. El elemento de `codigos_remisiones` va como **texto** [decisión del diseño]: el pedido dice
  «arreglo de números de guía» sin dar el tipo JSON, el número de guía del dominio es texto (`GuideNumber`, y `resolve` acepta
  `^[0-9A-Za-z-]+$`), y el tipo se confirma en la tarjeta 179. Lectura: `rotulos` en base64 → bytes; `result.error` verdadero o
  `error` JSON-RPC → `CoordinadoraDomainException(CarrierRejected, …)` sólo con el código seguro; sin respuesta o sin PDF →
  `ServiceUnavailableException(Unavailable, …)`, igual que hoy.
- **Rastreo y anulación (decisión i):** sin contrato JSON-RPC y con el servidor que no responde SOAP, no hay un camino verdadero.
  Conservar el SOAP sólo para esas dos mantendría un código que ya se sabe que falla (`fault_0`) y obligaría a dejar
  `CoordinadoraSoap` y `GuidesNamespace`. Inventar `Guias.rastreoSimple`/`Guias.anularGuia` por analogía viola «no inventar». Se
  elige **dejarlas sin implementar, con un error explícito y sin llamar a Coordinadora**: `TrackAsync` lanza
  `ServiceUnavailableException(CoordinadoraErrorCodes.Unavailable, "Coordinadora tracking (Guias.rastreoSimple) has no verified JSON-RPC contract yet (V-5).")`
  y `CancelGuideAsync` devuelve `CoordinadoraCancelOutcome.Transient("contract_pending")`, que el handler ya traduce a 503. El
  puerto, los handlers y las rutas no cambian, y la fila no se toca: una guía `Created` no pasa a `Cancelled` sin que
  Coordinadora la haya anulado. `RecipientFieldFragments` y el rastreo aplanado se borran con el SOAP: no queda quién los use.
- **Log (decisión v):** el cliente recibe `ILogger<CoordinadoraApiClient>` y pasa a `internal sealed partial class` con métodos
  `[LoggerMessage]`. Esto no choca con `RemoveAllLoggers()`, que quita sólo los handlers de log del `HttpClient` (los que
  escribirían el cuerpo), ni con `CompositionRootTests.TheCoordinadoraHttpClientsHaveNoLoggersAndNoRedirects`. Eventos:
  - `LogCallRejected` (Warning): operación, `ConnectionId`, `code` filtrado y la longitud del mensaje, **nunca el mensaje**.
  - `LogCallFailed` (Warning): operación, `ConnectionId` y motivo (`timeout`, `network`, `http_502`, `invalid_response`…).
  - `LogCallNotSent` (Warning): operación, `ConnectionId` y motivo (`client_id_invalid`) cuando nada salió.

  El mensaje de Coordinadora puede repetir datos del destinatario (regla del módulo): **corrección posterior al plan** (revisión de
  seguridad): el plan lo ponía en el log porque la tarjeta pide «guardarlo en `errorDetail` y en el log», pero el log sólo lleva su
  longitud y el mensaje (limpio de credenciales, sin caracteres de control y recortado a 200) va sólo a `errorDetail`. La regla
  `.claude/rules/coordinadora.md` lo dice.
- **El limpiador del mensaje:** un helper privado del cliente reemplaza por `***` cualquier aparición de `GuidesUser`,
  `GuidesPassword`, el hash de la `clave`, `ApiKey` y `ApiPassword` (`StringComparison.Ordinal`, ignorando los valores vacíos) y
  recorta a 200. Se aplica al mensaje antes de construir el `Rejected` o la excepción, y antes del log. Así `errorDetail`
  (columna `varchar(200)`, `CoordinadoraShipment.ErrorDetailMaxLength`; `MarkRejected` ya recorta con `CoordinadoraText.Cap`) y el
  log reciben el mismo texto. `errorCode` sigue recortado a 100 por `MarkRejected`.
- **`CoordinadoraOptions`:** sale `GuidesNamespace` y `EffectiveGuidesNamespace()`. Quedan `AgsUrl` y `GuidesUrl`; el comentario
  de `GuidesUrl` dice JSON-RPC 2.0.
- **`CoordinadoraSoap.cs` se borra.** `CoordinadoraSoap.Number`, que usa `FreightTotalOf` en la cotización, pasa al cliente como
  helper privado estático, con la misma cultura invariante.

**Application:**

- **`Shipments/CoordinadoraGuideBuilder.GuideBody` (decisión vi)** arma sólo los campos del CA-2, en el orden del contrato.
  - Números JSON: `valor_declarado` (pesos enteros), `nivel_servicio`, `margen_izquierdo` = `0` y `margen_superior` = `0`.
  - `codigo_cuenta` y `codigo_producto` van como número si el texto guardado es todo dígitos y cabe en `long`. Si no, van como
    texto tal cual y el rechazo de Coordinadora llega a `errorDetail` (CA-4). No se agrega validación nueva al `PUT` de la
    configuración: no la pide la tarjeta y cambiaría el 422 de una pantalla que ya existe.
  - `detalle[]` conserva sus tipos de hoy (texto), porque el contrato no los da. Lo mismo `ciudad_*` y los `telefono_*`.
  - `recaudos` = `[]`. Con el recaudo que aplicaría (`CashOnDelivery && CollectOnDelivery`) el armador devuelve `NotReady` con
    `collect_on_delivery_unsupported` (CA-11), una constante nueva en `CoordinadoraMissing`.
  - `notificaciones` = `[]` [decisión del diseño]: el contrato pide `{tipo_medio:"1", destino_notificacion:<correo>}`, pero
    `CoordinadoraRecipientInput` no trae correo, y traerlo cambia el puerto de Quotations y decide que Coordinadora le escriba al
    cliente, que es decisión de producto (pendiente (d)).
  - `atributos_retorno` = `{}`; `atributo1_nombre` y `atributo1_valor` = `""`.
  - `div_destinatario` = `""` (contrato). `nit_destinatario` conserva el comportamiento de hoy: los dígitos de la identificación,
    o `"0"` si no hay. Qué acepta Coordinadora sin documento es la decisión pendiente (b) del owner, registrada y sin inventar.
  - Se quitan `codigo_remision`, `fecha`, `id_remitente`, `id_rotulo`, `linea`, `cuenta_contable`, `centro_costos`, `usuario_vmi`,
    `formato_impresion`, `nro_doc_radicados` y `nro_sobre`. Los dos últimos no salen en la lista de diferencias de la tarjeta,
    pero tampoco en el contrato probado, que enumera `params` completo: manda el contrato.
- **`Shipments/CoordinadoraShipmentReads.GetCoordinadoraLabelHandler` (decisión ii):** sólo cuando no hay `LabelPdf` lee la
  configuración con `ICoordinadoraSettingsRepository.FindAsync(tenantId, shipment.ConnectionId)` (lectura: nunca la crea). Si la
  fila no existe o `LabelFormat` está vacío, lanza
  `CoordinadoraDomainException(CoordinadoraErrorCodes.SettingsValueInvalid, "Set the Coordinadora label id ('labelFormat', sent as id_rotulo) in the connection settings to print the label.")`.
  Es un 422 con un código que ya existe, antes de pedir credenciales y sin llamar a Coordinadora. Sin valor por defecto: el `"58"`
  del ejemplo de Postman es de la cuenta del owner, no un valor universal. Si no, llama `PrintLabelAsync(credentials, settings.LabelFormat, …)`.
  El campo `labelFormat` del DTO y su columna `label_format` (50) no cambian de nombre; cambia su significado, de `formato_impresion`
  a `id_rotulo`, y así se documenta en `CoordinadoraSettings.LabelFormat` y en el spec viejo §5.2. `MissingForShipping` no lo
  exige: generar la guía no usa `id_rotulo`.

**Lo que no cambia:** las rutas, los DTO, los estados, `CreateCoordinadoraShipmentHandler` (ya guarda `Rejected.Message` en
`ErrorDetail` y `Transient` como `Unknown`), las auditorías, el candado, la regla de no reenvío y el AGS (`QuoteAsync`).

**Alternativas descartadas:**

- **Camino corto: cambiar sólo `CreateGuideAsync` a JSON-RPC y dejar el resto en SOAP «por compatibilidad».** Mantiene código que
  se sabe que falla y deja `CoordinadoraSoap` y `GuidesNamespace` vivos contra el requisito de quitarlos. No hay
  `Atajo aprobado por el owner` en la tarjeta.
- **Implementar `Guias.rastreoSimple` y `Guias.anularGuia` por analogía con `imprimirRotulos`.** Inventa un contrato (V-5 sigue
  abierta). Una anulación inventada que «funcione» contra un servidor que contesta otra cosa podría dejar la fila `Cancelled` con
  la guía viva en Coordinadora.
- **Un código de error nuevo (`coordinadora.operation_unavailable`) para rastreo y anulación.** Es más preciso, pero cambia el
  contrato hacia el frontend, que la tarjeta prohíbe. Se usa `coordinadora.unavailable` con el motivo en el mensaje.
- **Un `id_rotulo` por defecto (`"58"` o `"0"`).** Inventado: el valor depende de la cuenta. Hoy el SOAP manda `"0"` y no se sabe
  que sirva.
- **Guardar `pdf_guia` como `LabelPdf`.** Entregaría otro documento con el nombre de rótulo (ver arriba).
- **Validar que el `clientId` sea numérico en el adaptador de Bootstrapper o en Integrations.** Pone una regla del contrato de
  Coordinadora fuera del cliente que lo conoce, o toca otro módulo. El cliente es el único lugar que sabe que va como número.
- **Mandar `recaudos: []` siempre.** Despacharía un pedido contraentrega sin recaudo, una obligación financiera.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| Sobre JSON-RPC con credenciales dentro de `params` y clasificación de `error`/`result` | `src/Modules/Coordinadora/Modules.Coordinadora.Infrastructure/Api/CoordinadoraApiClient.cs` (`QuoteAsync`, `JsonText`, `LooksLikeJsonRpcError`) |
| Cliente HTTP tipado con `ILogger` y `[LoggerMessage]` en una clase `partial` | `src/BuildingBlocks/BuildingBlocks.Infrastructure/Pdf/QCodePdfClient.cs` |
| Prueba unitaria del cliente con un `HttpMessageHandler` falso | `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraApiClientTests.cs` (`CoordinadoraHttpStub`) |
| Logger que captura entradas en una prueba unitaria | `tests/Bootstrapper/Bootstrapper.UnitTests/ExternalApiCallLogWriterTests.cs` (`CapturingLogger`) |
| Error JSON-RPC sin `message` que no vuelca el objeto | `CoordinadoraApiClientTests.AJsonRpcErrorWithoutMessageNeverEchoesTheRequest` |
| Doble de red de las pruebas de integración, por método JSON-RPC | `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/FakeCoordinadoraApi.cs` (`OperationOf` ya lee `method`) |
| Handler que lee la configuración de la conexión sin crearla | `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CoordinadoraShipmentSupport.cs` (`LoadAsync` → `ICoordinadoraSettingsRepository.FindAsync`) |
| 422 de configuración con el código que ya existe | `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraSettings.cs` (`Invalid` → `SettingsValueInvalid`) |
| 409 de conexión inutilizable | `CoordinadoraShipmentSupport.CredentialsAsync` (`ResourceConflictException(ConnectionUnavailable, …)`) |
| Faltante nuevo del armador | `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CoordinadoraMissing.cs` y su uso en `CoordinadoraGuideBuilder.Build` |
| Prueba del cuerpo armado | `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraGuideBuilderTests.cs` (`AReadyOrderBuildsTheGuideWithTheContractFields`) |
| Prueba de punta a punta del rótulo | `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraShipmentApiTests.cs` (líneas 32-40) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **no inventar** (`id_rotulo` sin valor por defecto; rastreo y anulación sin contrato no se
  implementan; la forma de `recaudos[]` y el correo de `notificaciones` no se suponen). **La autoridad es el código** (el spec viejo
  y el README se corrigen). **TDD** con evidencia literal de RED y GREEN. **Commits** con `Session:` y `Co-Authored-By:`.
  **Nunca imprimir un secreto** (el log y las pruebas nunca muestran claves reales).
- `CLAUDE.md` § Convenciones del backend: **ningún status HTTP a mano en un handler**; el 422, el 409 y el 503 salen de
  excepciones con códigos que ya existen, mapeadas en `src/Api/ApiExceptionHandler.cs`. **Backend for frontend:** el contrato
  hacia `qep-frontend` no cambia, y `errorDetail` llega lleno porque la pantalla ya pinta `errorDetail ?? errorCode`.
- `CLAUDE.md` § Gotchas generales: edita los `.cs` con la herramienta de edición, nunca con `Set-Content`/`Out-File`. Un
  subagente en un worktree usa rutas absolutas y `Set-Location` al inicio de cada llamada. `dotnet build | tail` esconde el exit
  code. `Api.exe` corriendo bloquea el build de la integración.
- `.claude/rules/coordinadora.md`:
  - **No hay reenvío de una guía** (CA-5).
  - `request_json`, `error_detail` y `label_pdf` llevan datos del destinatario.
  - El cliente `coordinadora` **no tiene loggers de `HttpClient` ni sigue redirecciones** (se conserva; el `ILogger` propio no
    escribe cuerpos).
  - **El recaudo nace apagado**, y ninguna prueba ni seed lo prende salvo la prueba del CA-11, que lo prende en memoria para
    probar el bloqueo.
  - **Una cuenta por tenant.**
  - La regla misma se corrige: su primera viñeta y la mención de `CoordinadoraSoap.IsClientFault` describen el SOAP.
- `.claude/rules/pruebas-y-entorno-local.md`: **la lógica nueva va en pruebas unitarias**, y un host con Postgres sólo para lo
  que toca la base o el HTTP (el rótulo con la configuración y el `Rejected` visible en el `GET`). Lo que activa una integración
  externa se fija en el harness. En Windows, la integración a mano lleva `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `CLAUDE.md` § Verificación y § Ejecución de planes por bloques: el implementador corre build, unitarias e integración
  **filtrada por nombre**, y nunca `.\scripts\test-feature.ps1`. Ese gate lo corre la sesión que cierra la rama. Nunca dos
  corridas de integración a la vez (`Get-Process testhost, dotnet` antes de lanzarla).
- `docs/estado.md` y su registro **no se tocan en la rama**: se actualizan en `develop`, al mergear.

## 5. Archivos

Producción:

- `src/Modules/Coordinadora/Modules.Coordinadora.Infrastructure/Api/CoordinadoraApiClient.cs` — guías por JSON-RPC (`generarGuia`,
  `imprimirRotulos`), id_cliente numérico, limpiador del mensaje, log con `[LoggerMessage]`, rastreo y anulación sin llamar,
  `Number` traído de `CoordinadoraSoap`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Infrastructure/Api/CoordinadoraSoap.cs` — **se borra**.
- `src/Modules/Coordinadora/Modules.Coordinadora.Infrastructure/Api/CoordinadoraOptions.cs` — sin `GuidesNamespace` ni
  `EffectiveGuidesNamespace()`; comentarios a JSON-RPC.
- `src/Modules/Coordinadora/Modules.Coordinadora.Infrastructure/CoordinadoraInfrastructureExtensions.cs` — sólo comentarios (el
  registro del cliente tipado ya resuelve el `ILogger`); quita la mención del `xmlns`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/ICoordinadoraApi.cs` — `PrintLabelAsync` recibe `labelId`; comentarios
  de `CoordinadoraGuideRequest`, `CoordinadoraGuideOutcome`, `CoordinadoraTracking` y del puerto, sin SOAP y con el estado de V-5.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CoordinadoraGuideBuilder.cs` — `GuideBody` del CA-2,
  `recaudos` como arreglo, el faltante del CA-11 y el comentario de la clase.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CoordinadoraMissing.cs` — constante
  `CollectOnDeliveryUnsupported = "collect_on_delivery_unsupported"` y su línea en el comentario.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CoordinadoraShipmentReads.cs` — `GetCoordinadoraLabelHandler`
  lee `LabelFormat` y lo pasa como `labelId`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CoordinadoraShipmentWrites.cs` — sólo los comentarios de
  rastreo y anulación (sin contrato, 503).
- `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraSettings.cs` — el comentario de `LabelFormat` dice `id_rotulo`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraShipment.cs` — el comentario de `LabelPdf` dice `pdf_rotulo`.
- `src/Api/appsettings.example.json` — quita `Coordinadora:GuidesNamespace`.

Pruebas:

- `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraApiClientTests.cs` — pruebas JSON-RPC de guías, rótulo,
  rastreo, anulación y log; se borran las de SOAP (`TheGuideGoesBySoap12…`, `AClientFaultIsARejectionEvenWithHttp500`,
  `AServerFaultOnCreateIsTransientNotARejection`, `TheLabelIsTheFirstPdfInTheAnswer…`, `AFaultOnAReadIsCarrierRejected…`,
  `TrackingReadsTheKnownFieldsOrFlattensTheBody`, `CancellingIsAcceptedWithoutFault…`, `TheNamespaceDefaultsToTheGuidesUrl…`) y
  las helpers `Soap`/`Fault`. El constructor del cliente recibe un logger capturador.
- `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraGuideBuilderTests.cs` — el cuerpo del CA-2 y el faltante
  del CA-11.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/FakeCoordinadoraApi.cs` — `CreateGuide = "Guias.generarGuia"`,
  `GuideCreated` y un `LabelPrinted` nuevo como respuestas JSON-RPC del contrato (`codigo_remision`, `pdf_guia`, `pdf_rotulo`;
  `rotulos`), un `JsonRpcError(code, message)`, y sin `Soap()` ni el regex `Guias_`.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraShipmentApiTests.cs` — la primera prueba deja de
  esperar el PDF de `pdf_guia` como rótulo. Pruebas nuevas: rechazo con mensaje visible en el `GET`, rótulo en vivo con
  `id_rotulo` y rótulo sin `labelFormat`.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraApiHarness.cs` — quita
  `UseSetting("Coordinadora:GuidesNamespace", …)`.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraShipmentWorld.cs` — si hace falta, un helper para
  guardar `labelFormat` en la configuración del mundo (por el `PUT` real).

Documentación:

- `docs/superpowers/specs/2026-11-21-integracion-coordinadora-design.md` — §3 (guías por JSON-RPC, contrato probado), §5.2 (fila
  `label_format` = `id_rotulo`), §5.3 (campos del CA-2), §5.4 paso 5 (rechazo = `error` JSON-RPC o `result.error`), §5.5 (rótulo
  con `id_rotulo`; rastreo y anulación responden 503 hasta V-5), §8 (sin `GuidesNamespace`) y §9 (V-1 desaparece, V-2 y V-3
  resueltas, V-5 abierta). Cada cambio enlaza este spec.
- `README.md` § «Integración con Coordinadora» — párrafo «Contrato», la configuración (`GuidesNamespace`), filas de `/label`,
  `/track` y `/cancel`, «Seguridad» (log) y la tabla «Lo que se mira en la primera guía real».
- `.claude/rules/coordinadora.md` — primera viñeta (contrato JSON-RPC, V-5 y V-4 abiertas) y la de «No hay reenvío» (rechazo =
  `error` JSON-RPC o `result.error`, no `IsClientFault`); la viñeta del log y de `error_detail`.

## 6. Pasos

Tres bloques, un implementador por bloque (`CLAUDE.md` § Ejecución de planes por bloques). Cada paso es un commit. El RED de una
firma que no existe es un error de compilación (evidencia: la salida del build). Ningún RED levanta contenedores: los pasos 1 a 9
son unitarios, filtrados por nombre
(`dotnet test tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests --filter "FullyQualifiedName~<Prueba>"`).

### Bloque A — el cliente (Infrastructure, unitarias)

1. **RED** `TheGuideGoesByJsonRpcWithTheCredentialsInsideParams`: con el doble contestando el `result` del contrato, afirma
   `POST` al `GuidesUrl`, `Content-Type` `application/json`, `jsonrpc` `"2.0"`, `id` `0`, `method` `"Guias.generarGuia"`,
   `params.id_cliente` número `777`, `params.usuario`, `params.clave` = `GuidesPasswordHash(…)`. Afirma también que los campos del
   `CoordinadoraGuideRequest` llegan intactos dentro de `params` y que el cuerpo no contiene la contraseña, el `apikey` ni `Envelope`.
   **GREEN:** el sobre JSON-RPC de guías en `CoordinadoraApiClient`. (CA-1)
2. **RED** `ANonNumericClientIdIsRejectedWithoutCallingCoordinadora`: con `ClientId = "abc"`, `CreateGuideAsync` devuelve
   `Rejected` con código `client_id_invalid` y `_api.Requests` queda vacío. **GREEN:** la conversión con `long.TryParse`. (CA-1)
3. **RED** `ACreatedGuideKeepsTheLabelPdfAndNotTheGuidePdf` (teoría): `pdf_rotulo` = PDF A y `pdf_guia` = PDF B → `Created`
   con `LabelPdf` = A. Con `pdf_rotulo` `""` o base64 roto → `Created` con `LabelPdf` `null` y el mismo número. **GREEN:** la lectura
   de `result` de generarGuia. (CA-3)
4. **RED** `AJsonRpcErrorOnCreateIsARejectionWithItsMessage` (teoría, HTTP 200 y 500), `AResultErrorOnCreateIsARejection`
   (`result.error: true`, `errorMessage`) y `ARejectionMessageNeverCarriesTheCredentials`: Coordinadora devuelve un mensaje que
   contiene `usuario.guias` y el hash; el `Rejected.Message` los trae como `***` y mide 200 o menos. Otra prueba,
   `AJsonRpcErrorWithoutMessageOnCreateNeverEchoesTheRequest`, afirma que sin `message` el mensaje es vacío. **GREEN:** clasificación
   y limpiador. (CA-4)
5. **RED** `AFailureWithoutAnswerOnCreateIsTransientAndNothingIsResent` (teoría): red → `network`, timeout → `timeout`, 502 HTML →
   `http_502`, 302 → `http_302`, 403 texto → `http_403`, 200 HTML → `invalid_response`, 200 con `result` sin `codigo_remision` →
   `invalid_response`. Cada caso, una sola petición. **GREEN:** `SendAsync` sin `CoordinadoraSoap`. (CA-5)
6. **RED** `ARejectionIsLoggedWithItsMessageAndWithoutSecretsOrBodies` y `AFailureWithoutAnswerIsLoggedWithItsReason`, con un
   logger capturador. Afirman: un Warning con la operación, el `ConnectionId`, el código o el motivo y la longitud del mensaje (no el
   mensaje). Ninguna
   entrada contiene la contraseña, el hash, `usuario.guias`, el `apikey`, un nombre del destinatario del cuerpo enviado ni
   `JVBERi0`. RED de compilación: el constructor todavía no recibe `ILogger`. **GREEN:** el `ILogger<CoordinadoraApiClient>` y los
   `[LoggerMessage]`. (CA-6)
7. **RED** `TheLabelGoesByJsonRpcWithTheClientIdAsIdAndTheLabelId`: `PrintLabelAsync(Credentials, "58", "12345678901", …)` manda
   `id` número `777`, `method` `"Guias.imprimirRotulos"`, `params.id_rotulo` `"58"`, `params.codigos_remisiones` `["12345678901"]`,
   `usuario` y `clave`, y devuelve los bytes de `result.rotulos`. Pruebas de la misma tanda:
   - `ALabelResultErrorIsCarrierRejectedWithItsMessage`: `result.error: true` → `CoordinadoraDomainException` `CarrierRejected`
     con `errorMessage`.
   - `ALabelWithoutRotulosIsUnavailable`: 503.
   - `ALabelWithANonNumericClientIdIsAConnectionConflictWithoutCalling`: 409, sin peticiones.

   RED de compilación por la firma nueva del puerto. **GREEN:** `PrintLabelAsync` por JSON-RPC. (CA-7, parte del cliente)
8. **RED** `TrackingIsNotSentUntilItsContractExists` (lanza `ServiceUnavailableException` `Unavailable`, mensaje con `V-5`, sin
   peticiones) y `CancellingIsNotSentUntilItsContractExists` (`Transient` `contract_pending`, sin peticiones). **GREEN:** los dos
   métodos sin red. (CA-8)
9. **RED/GREEN de borrado:** borra `CoordinadoraSoap.cs`, `GuidesNamespace`/`EffectiveGuidesNamespace()`, la clave de
   `appsettings.example.json`, el `UseSetting` del harness y las pruebas SOAP de la lista de §5. Evidencia:
   - `dotnet build` de la solución en verde;
   - `ConfigurationExampleTests` filtrada en verde (falla si el ejemplo documenta una clave que `CoordinadoraOptions` ya no tiene);
   - una búsqueda de `soap` (sin distinguir mayúsculas) en `src/` y `tests/` sin resultados de Coordinadora. Nota: la búsqueda
     literal da un falso positivo en `tests/Modules/ServiceContracts/.../ServiceContractApiTests.cs` (otro módulo): el nombre
     `CreateAlwaysGeneratesTheFirstChargeSoAPauseAndResume…` contiene «SoAP» por casualidad y no se toca.

   (CA-9)

### Bloque B — el armador y el rótulo (Application, unitarias + integración filtrada)

10. **RED** en `CoordinadoraGuideBuilderTests`:
    - `AReadyOrderBuildsTheGuideWithTheContractFieldsOnly` reescribe la prueba actual. Afirma el **conjunto exacto** de nombres de
      propiedad del CA-2 (sin credenciales); `valor_declarado`, `nivel_servicio` y los márgenes como `JsonValueKind.Number`;
      `codigo_cuenta`/`codigo_producto` como número con los códigos numéricos de `CompleteInput()`; `div_destinatario` `""`;
      `recaudos`, `notificaciones` y `detalle` como arreglos; y `atributos_retorno` como objeto vacío.
    - `TheRecipientNitKeepsItsDigitsOrZero`: comportamiento de hoy, decisión pendiente (b). *(Quedó escrita en el
      [spec de la deuda](2026-12-17-coordinadora-deuda-json-rpc-design.md), paso 11, como teoría `"900123456-7"` → `"900123456"` y `null` → `"0"`.)*
    - `ACollectOnDeliveryOrderIsNotReadyUntilTheRecaudoShapeIsKnown`: `Settings(collect: true)` con `Order(cashOnDelivery: true)` →
      `NotReady` con `collect_on_delivery_unsupported`. Con el interruptor prendido y un pedido que no es contraentrega → `Ready`
      con `recaudos` `[]`.

    Si `CompleteInput()` no trae códigos numéricos, la prueba lo dice en un literal propio, sin tocar el helper compartido.
    **GREEN:** `GuideBody` y el faltante. (CA-2, CA-11)
11. **Doble de integración:** `FakeCoordinadoraApi` contesta JSON-RPC (`GuideCreated` con `pdf_guia` y `pdf_rotulo` distintos,
    `LabelPrinted`, `JsonRpcError`). La primera prueba de `CoordinadoraShipmentApiTests` pasa a afirmar que `/label` devuelve los
    bytes de `pdf_rotulo`. Corre filtrada por nombre: `CoordinadoraShipmentApiTests` con `--filter` de cada prueba que toca el
    doble, una corrida de integración a la vez, con `-e DOCKER_HOST=npipe://./pipe/kiri`. (CA-3 de punta a punta)
12. **RED** `ARejectedGuideShowsCoordinadorasMessage` (integración): el doble contesta
    `{"jsonrpc":"2.0","error":{"code":0,"message":"Ciudad de destino no valida"},"id":0}`. El `POST` responde `Rejected`, el `GET`
    trae `errorCode` `"0"` y `errorDetail` `"Ciudad de destino no valida"`, y un segundo `POST` arma una fila nueva: el pedido quedó
    libre. Debería pasar ya con el bloque A; si pasa al primer intento, se deja como prueba de regresión y la evidencia es el
    GREEN. (CA-4 de punta a punta)
13. **RED** `TheLiveLabelSendsTheConfiguredLabelId` y `TheLiveLabelWithoutLabelFormatIs422AndNothingIsSent` (integración, con el
    doble devolviendo `pdf_rotulo` vacío):
    - con `labelFormat` `"58"` guardado por el `PUT` real, `/label` devuelve los `rotulos` del doble, y la llamada
      `Guias.imprimirRotulos` lleva `id_rotulo` `"58"`;
    - sin `labelFormat`, `/label` responde `422 coordinadora.settings.value_invalid` y `CallsTo("Guias.imprimirRotulos")` es 0.

    RED de compilación si el handler todavía llama la firma vieja; si no, RED por el 200/503. **GREEN:**
    `GetCoordinadoraLabelHandler` lee la configuración. Cierra el bloque la clase `CoordinadoraShipmentApiTests` completa, una vez.
    (CA-7)

### Bloque C — documentación

14. Corrige el spec de 2026-11-21 (§3, §5.2, §5.3, §5.4, §5.5, §8, §9), la sección del `README.md` y `.claude/rules/coordinadora.md`
    según §5, en un commit `docs(coordinadora): …`. Verificación:
    - una búsqueda de `SOAP`, `GuidesNamespace` y `Guias_` en esos tres archivos sólo deja menciones históricas marcadas como
      tales, por ejemplo «el spec de 2026-11-21 supuso SOAP»;
    - V-1 ya no figura como pendiente;
    - V-2 y V-3 figuran como resueltas, con este spec enlazado;
    - V-5 sigue abierta.

    (CA-10)

Cobertura: CA-1 → 1, 2; CA-2 → 10; CA-3 → 3, 11; CA-4 → 4, 12; CA-5 → 5; CA-6 → 6; CA-7 → 7, 13; CA-8 → 8; CA-9 → 9;
CA-10 → 14; CA-11 → 10.

## 7. Atajos prohibidos

- **Dejar el SOAP «por compatibilidad»** para rastreo, anulación o como respaldo de `generarGuia`, o dejar `CoordinadoraSoap` o
  `GuidesNamespace` sin uso. Se borran (CA-9).
- **Inventar el contrato de `Guias.rastreoSimple` o `Guias.anularGuia`**, por analogía o a partir del cliente PHP. Quedan sin
  llamar hasta que el owner pase sus respuestas (pendiente (a)).
- **Marcar `Cancelled` una guía sin respuesta de Coordinadora**, o guardar un `tracking_*` inventado.
- **Inventar un `id_rotulo` por defecto** (`"58"`, `"0"`, el `ServiceLevel`…). Sin `labelFormat` es 422 y no se llama.
- **Inventar la forma de un elemento de `recaudos[]`** o mandar `[]` en un pedido contraentrega con el interruptor prendido (CA-11).
- **Inventar el correo de `notificaciones`** (el de la empresa, el del usuario que genera la guía, uno fijo).
- **Cambiar el `nit_destinatario` sin documento** a otro valor antes de la decisión (b).
- **Loguear el cuerpo** de la petición o de la respuesta, `usuario`, `clave` o su hash, la contraseña, el `apikey`, un PDF o el
  objeto entero del error. Tampoco quitar `RemoveAllLoggers()` para «ver» la llamada.
- **Reenviar la guía** ante red, timeout, 5xx o un cuerpo ilegible, o liberar el pedido en esos casos (CA-5).
- **Volcar el `error` JSON-RPC sin `message`** a `errorDetail`: su `data` puede ecoar los `params`.
- **Guardar `pdf_guia` como rótulo** o agregar una columna o ruta para él sin decisión del owner (c).
- **Un código de error nuevo** hacia el frontend para rastreo, anulación o `labelFormat` faltante. Se usan los que existen.
- **Endurecer el patrón de `clientId` en Integrations** o validar en el adaptador de Bootstrapper.
- **Un doble del puerto `ICoordinadoraApi` en las pruebas de integración.** El doble es de red (`FakeCoordinadoraApi`), para que
  cada prueba ejerza el cliente real.
- **Pruebas tautológicas:** el hash esperado sale de un literal conocido (`ThePasswordHashIsSha256InLowercaseHex` ya lo tiene), y
  el cuerpo esperado se escribe a mano, no se arma con el mismo armador.
- **Tocar `docs/estado.md`** en la rama.

## 8. Lo que queda al criterio del implementador

- La forma interna de los helpers JSON-RPC (un método genérico `CallAsync(method, id, params)` o dos métodos) y sus nombres,
  siempre que `QuoteAsync` siga pasando sus pruebas sin cambios.
- Los nombres exactos de los eventos `[LoggerMessage]`, sus `EventId` y si además se registra un `Information` al crear la guía
  (sin datos del destinatario: sólo operación, `ConnectionId` y número de guía).
- Si el limpiador del mensaje vive como método privado del cliente o en una clase `internal static` del mismo proyecto.
- Cómo lee `result` cuando `codigo_remision` llega como número JSON en vez de texto: se acepta y se convierte a texto invariante.
- Los textos de los mensajes en inglés de las excepciones, siempre que nombren el campo (`labelFormat`/`id_rotulo`) o la
  verificación (`V-5`) y no lleven valores de credenciales.
- Si el helper de integración que guarda `labelFormat` usa el `PUT` de configuración o el que ya use el mundo para completarla.

**Decisiones pendientes del owner, registradas** (ninguna frena esta tarjeta):

- **(a)** Las respuestas de `Guias.rastreoSimple` y `Guias.anularGuia` (curl o Postman). Hasta entonces `/track` y `/cancel`
  responden 503 sin llamar.
- **(b)** Qué acepta Coordinadora como `nit_destinatario` sin documento. Hoy se manda `"0"`, con `div_destinatario` `""` del
  contrato.
- **(c)** Si el PDF de la guía (`pdf_guia`) se guarda y se ofrece aparte del rótulo. Necesita columna, migración y ruta.
- **(d)** Si Coordinadora notifica al destinatario por correo (`notificaciones`), y con qué correo. Hoy va `[]`.
- **(e)** La forma de un elemento de `recaudos[]`, para el recaudo contraentrega (sigue apagado de fábrica). Se confirma con la
  tarjeta 179.
- El tipo JSON del elemento de `codigos_remisiones` (texto en esta entrega) y de `detalle[]` (texto): se confirman en la tarjeta 179.

**Para el cierre (no es del implementador):** el texto del campo en el frontend («Formato de impresión del rótulo (opcional)»,
`qep-frontend/src/features/coordinadora/components/coordinadora-settings-form.tsx`) ya no describe `labelFormat`, que ahora es el
id de rótulo y hace falta para imprimir en vivo. También puede convenir una traducción para `collect_on_delivery_unsupported`. Es
una tarjeta `[frontend]` de texto, sin cambio de contrato, que crea la sesión que cierra la rama.
