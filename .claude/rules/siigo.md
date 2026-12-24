---
paths:
  - "src/Modules/Siigo/**"
  - "tests/Modules/Siigo/**"
  - "src/Bootstrapper/SiigoInvoicingProvider.cs"
  - "src/Bootstrapper/SiigoInvoicingGateway.cs"
  - "src/Bootstrapper/SiigoOrderSource.cs"
  - "src/Bootstrapper/SiigoBilledPartyReader.cs"
  - "src/Bootstrapper/SiigoProjectChargeInput.cs"
  - "src/Bootstrapper/SiigoGeographyLookup.cs"
  - "src/Bootstrapper/SiigoForeignCityInbox.cs"
---

# Siigo (facturación de pedidos)

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

**Las facturas, las tandas, el candado del pedido, la resolución, la anulación y el envío por WhatsApp son de Facturación electrónica**
(spec 2026-12-15): sus reglas están en [`invoicing.md`](invoicing.md). Aquí queda lo que es propio de Siigo: su configuración, el
cuerpo de la factura, sus errores y su API. Las rutas viejas de Siigo responden desde `Invoicing` por `SiigoInvoicingGateway`.

- **La vista previa y la disponibilidad resuelven con `SiigoInvoiceSupport.ResolveTargetAsync`** (empresa y conexión asignada) y
  comparten con la emisión la moneda y la configuración, que sólo viven en `SiigoInvoicingOperations` (orden en [`invoicing.md`](invoicing.md)).

- **Dos credenciales: `CredentialsAsync` para emitir, `CredentialsForIssuedAsync` para lo ya emitido** (spec 2026-12-15 cambiar de
  proveedor). La primera exige la conexión `Active`; la segunda admite también `Paused` (`ResolveForSetupAsync`) y la usan sellado,
  consulta y PDF. `PrepareAsync` para emitir, `SendAsync` y `EnsureConnectionUsableAsync` no la usan.
- **Con facturas vigentes, cambiar la conexión a otra cuenta de Siigo es 409 `integrations.connection.has_invoices`**, con o sin
  `confirmSiigoAccountChange` (`SiigoCredentialChangeGuard`): sus ids de factura no existen en la cuenta nueva. Se mira antes y otra
  vez, ya con el candado de la asignación, antes de borrar la configuración. La misma cuenta con otra clave no cambia.
  **Con facturas vigentes la prueba es la factura, no los ids guardados** (spec 2026-12-16): `ISiigoAccountChange.HoldsAnyInvoiceAsync`
  consulta con las credenciales nuevas las 3 emitidas más recientes (`Created`, `Stamped`, `StampRejected`; tres y no una porque con
  «Enviar a la DIAN» apagado una factura creada se puede borrar en Siigo). Ve alguna: misma cuenta, aunque una forma de pago guardada
  esté desactivada. No ve ninguna, o sólo hay facturas en envío o por confirmar: 409. `Unrecognized` (falla de Siigo) no prueba nada y
  no es «otra cuenta». Dos límites: si las más recientes ya eran de otra cuenta, ningún cambio pasa (la salida es otra conexión), y sin
  facturas vigentes una conexión sin ids guardados cambia de cuenta sin aviso.
- **`siigo.settings.price_mode` decide cómo viaja el precio del ítem:** `BaseWithDiscount` (de fábrica) manda el precio de lista y `discount`; `DiscountedPrice`
  manda el precio ya descontado (`Subtotal / cantidad`) y `discount: 0`. El total no cambia entre modos, y un `priceMode` ausente en el `PUT …/document` conserva el guardado.
- **«Enviar a la DIAN» (`send_to_dian`) nace apagado y prenderlo lo decide quien configura.** No hay empresa de pruebas de Siigo:
  cada factura sale contra la cuenta real, y una emitida a la DIAN no se borra. Con el interruptor apagado la factura queda creada y
  sin emitir, y una persona la revisa en Siigo. Una prueba o un seed nunca lo prende.
- **En `POST /v1/customers`, `id_type` es texto (`"13"`), no `{ "code": "13" }`:** el objeto sólo viene en las respuestas. Con el objeto Siigo
  responde `invalid_type` en `id_type` y no se crea ningún cliente (producción, 2026-11-24 y 25). Una prueba unitaria que fija la forma
  del cuerpo no la valida contra Siigo: la documentación de la petición es la que manda.
- **El documento sale a Siigo sin separadores y el NIT sin dígito de verificación** (`SiigoCustomerMapper.Identification`; owner,
  2026-11-25; Siigo rechazó con 400 la búsqueda de una identificación con puntos). CC: sólo dígitos. NIT: se quita un guion con un solo
  dígito al final o, sin él, el décimo dígito de un número que empiece por 8 o 9 y cuadre con el algoritmo de la DIAN; un guion en otra
  parte no corta nada. CE y pasaporte: sólo letras y dígitos ASCII. Lo guardado en QEP no cambia, y un reenvío manda los bytes ya
  guardados, con la forma que tenían. Si Siigo ya tiene un cliente con otra forma del documento, la búsqueda no lo encuentra y la
  siguiente factura armada intenta crear otro.
- **Las retenciones no van todas en el mismo lugar:** ReteFuente se manda en los `taxes` de **cada ítem** (después del IVA) y ReteICA
  en `retentions` de la factura. Sólo se manda el id del vínculo: el monto lo calcula Siigo. ReteIVA y autorretención no se mandan
  (decisión pendiente, V-7).
- **El total que propone Siigo sólo se usa para absorber redondeo** (owner, 2026-11-25). Cuando los pagos no suman, Siigo rechaza con
  `invalid_total_payments` y el total esperado. Si es el único error, la fila no tiene envíos sin respuesta y la diferencia es de hasta
  un peso (`SiigoInvoiceBuilder.Tolerance`), `SiigoPaymentRounding` propone la petición con el último pago ajustado y Invoicing la manda
  **una vez más** con **otra `Idempotency-Key`**, guardada antes de salir y auditada como `invoicing.invoice.payments_adjusted`; la
  falla del primer envío queda en `invoicing.call_failures` con la clave anterior. Motivo: Siigo redondea de una forma que no siempre se puede
  predecir (POB959, un centavo; POB916). Más de un peso es configuración del impuesto o la tasa: queda `Rejected`
  (`invoicing.invoice.totals_mismatch`; `siigo.invoice.totals_mismatch` en las rutas viejas) y no se tapa. Un envío sin respuesta nunca
  se ajusta, porque cambiar la clave podría duplicar.
- **`error_detail` guarda los códigos de error de Siigo, no sus mensajes.** Siigo repite en el mensaje los valores que rechaza
  (documento, dirección, nombre del cliente) y la fila se guarda y se devuelve en el `GET`. La excepción es `invalid_total_payments`,
  cuyo mensaje es el total esperado. Lo amarra `SiigoNoLeakTests` (precedente: encontró que el mensaje se guardaba completo).
- **Los errores de servicio de Siigo llegan como un 400, no como un 5xx** (catálogo «Manejo de errores» de su documentación; ejemplo real:
  `{"Status":400,"Errors":[{"Code":"documents_service","Message":"Your request could not be completed…"}]}`). `documents_service`,
  `payment_types_service`, `general_service`, `service_unavailable` y `request_timeout` son una caída de Siigo, no un dato mal enviado
  (`SiigoApiErrors.IsServiceUnavailable`: sólo si **todos** los errores son de esos; uno de otro tipo manda). El adaptador lo entrega como
  `ProviderOutage`: la factura queda **por confirmar**, aun en el primer intento, con `invoicing.invoice.provider_service`
  (`siigo.invoice.siigo_service` en las rutas viejas; la pantalla debe decir que es un problema de Siigo, no de la plataforma).
  Al sellar, es un 503 `siigo.unavailable` y la factura sigue `Created`; una lectura (listas, cliente, PDF) responde 502 con
  `siigo.invoice.siigo_service`. **No se reintenta solo** (owner, 2026-11-24): con la API caída el usuario puede crear la factura
  directamente en Siigo, y un reintento la duplicaría. `unhandled_error` **no** entra: es un fallo sin clasificar.
- **`SiigoApiErrors.InvoiceNotFoundCodes` está vacía a propósito:** al confirmar una anulación ningún 404 cuenta como «borrada» (un 404
  pelado también es una ruta o una `BaseUrl` mal armada) hasta tener la respuesta real de Siigo, que queda en `invoicing.call_failures` como
  `InvoiceRead`; se llena sólo con esa evidencia y su prueba.
- **Con `siigo` o `invoicing` prendido se entra a las rutas y a la configuración de Siigo, y el permiso `invoicing.settings.manage`
  habilita TODA esa configuración** (su descripción lo dice:
  `TheInvoicingSettingsPermissionNamesTheSiigoSettingsWhileThePoliciesAreEquivalent`). Es una equivalencia transitoria hasta la rebanada
  7: `SiigoAuthorization`, `SiigoRegistration` y `ServiceTypeComposer` (Projects, códigos de Siigo) la repiten en sus propias claves,
  porque la lista de `SiigoAuthorization` es interna de Siigo. Cuando salga, se quitan junto con la de Invoicing.
- **El `If-Match` del `PUT /siigo/connections/{id}/company` se compara otra vez en el espejo** (tarjeta 516): la versión viaja por
  `AssignmentStep.ExpectedConnectionVersion` → `InvoicingAssignmentChange.ExpectedConnectionVersion` (opaca para Invoicing; en el primer
  cambio que toca la conexión) hasta `SiigoCompanyMirror`, que la compara contra lo que relee dentro de la transacción. Sin eso, un cambio
  de la configuración entre la lectura del handler y el espejo daba 200 en vez de 412.
- **El cliente HTTP `siigo` no tiene loggers (`RemoveAllLoggers`).** Con los defaults de .NET 10 su log ya redacta headers y queries,
  así que quitarlo no filtra un sentinela, y por eso `SiigoNoLeakTests` exige además que no haya **ninguna** línea de su categoría.
- **El cliente de Siigo no corta con `HttpClient.Timeout` (está en `Timeout.InfiniteTimeSpan`): cada llamada lleva su plazo**
  (`SiigoApiClient.SendAsync`, `CancellationTokenSource` enlazado que cubre el envío y la lectura del cuerpo). `POST v1/invoices` usa
  `InvoiceCreateTimeout` (120 s, lo que Siigo recomienda para crear documentos) y todo lo demás, incluido el `/auth` previo a la
  factura, `DefaultTimeout` (30 s); no se configuran. **Una petición nueva tiene que pasar un plazo:** sin él no la corta nada. El
  vencimiento del plazo es `timeout`; una cancelación de quien llama sube como `OperationCanceledException`. Si subes un plazo,
  `SiigoTimeoutBudgetTests` exige que cuatro llamadas generales más dos facturas (lo más que pasa sin renovar un reclamo) quepan en
  `SiigoInvoicingTimings.Value.SendLease`, y que ése y cuatro generales más cuatro facturas (cada una reenviada por redondeo) quepan
  en el lease del worker (`InvoiceBatchWorker.Lease`), que no se renueva.
- **Una llamada a Siigo que falla deja su curl y la respuesta en `invoicing.call_failures`** (specs 2026-11-21 y 2026-12-16). Una fila por llamada fallida,
  lecturas y escrituras: el `curl.exe` de la petición (token y `access_key` enmascarados, `SiigoCurl.Build`) y lo que contestó Siigo, atada a la
  factura por la `Idempotency-Key` (creación) o el id de Siigo (sellado). **Una llamada buena no se guarda nunca:** la respuesta de `/auth`
  trae el token. Las escribe `SiigoApiClient` por `ISiigoCallFailureLog`, que implementa `SiigoInvoicingCallFailureLog` (Bootstrapper)
  sobre `IInvoicingCallFailureLog`; lo que se enmascara sale de `SiigoCallFailureMasks`, la misma fuente que declara
  `SiigoInvoicingProvider.CallFailures`. El vencimiento a 7 días está en [`invoicing.md`](invoicing.md). La ruta vieja responde por
  `SiigoInvoicingGateway` sólo con las filas de Siigo. Se leen con `siigo.calls.read`
  (de fábrica `admin` y `billing`, éste por decisión del owner del 2026-11-25; soporte recibe un rol personalizado) en `GET …/siigo/call-failures` (sin curl ni cuerpo) y `…/{id}` (con ellos):
  llevan datos del cliente. El log de requests (`platform/request-log`) conserva sólo la excepción, ligada por `TraceId`; no lleva el curl.
- **Un regalo viaja como obsequio** (spec 2026-11-21): el ítem lleva `price: 0`, `discount: 0`, `tax_base` (el precio de lista **sin IVA**,
  `ListUnitPrice × 100 / (100 + IVA)` a **2 decimales**: la documentación de Siigo da a `tax_base` «máximo 11 enteros y 2 decimales», y con 6
  Siigo rechazó con `invalid_amount` en `items[n].tax_base`; sin IVA es el precio de lista tal cual) y `taxpayer: "Company"`, con el IVA en `taxes` si lo
  hay y **sin retenciones** (no tiene base). No suma al `computedOrderTotal`: el total sin IVA del regalo es 0 y los pagos no cambian. Un regalo
  de una variante o un IVA sin vincular sale como faltante igual que una línea pagada. **No está probado contra una factura real de Siigo:**
  verifícalo con `send_to_dian` apagado antes de confiar en `tax_base` y `taxpayer`.
- **El teléfono del cliente nuevo se parte en `SiigoBilledPartyReader`** (Bootstrapper; spec 2026-11-25) con `IPhoneNumberSplitter` de
  Customers, porque Siigo no lo referencia: región `CO` por defecto (país de la parte vacío o `CO`) y, si no, el país de la parte. Lo que no
  se puede partir viaja crudo y `SiigoCustomerMapper` deja sólo dígitos: si el número queda vacío o pasa de 10, **omite `phones`** y el
  cliente se crea igual; sin indicativo utilizable el objeto no lleva la propiedad `indicative`. **No está probado contra Siigo real.**
- **La factura no lleva `additional_fields.purchase_order`.** Siigo lo rechaza con `document_settings` (`Params: ["additional_fields.purchase_order"]`) si el
  tipo de comprobante no tiene la orden de compra configurada, y Ritual Botánico factura sin él. El número del pedido ya va en `observations`.
- **Los pagos suman el total que calcula Siigo, no el de QEP.** QEP saca el IVA de un precio con IVA incluido como bruto − neto; Siigo lo redondea por
  línea desde la base ya redondeada (`ValorBase = round(cant × precio − descuento, 2)`, `IVA = round(base × % / 100, 2)`), así que su total puede
  quedar un centavo abajo y `invalid_total_payments` rechaza. `SiigoInvoiceBuilder` dimensiona los pagos con ese total (`computedOrderTotal`) y no con
  el de QEP; un saldo de hasta un peso (`Tolerance`) es redondeo y se suma al último comprobante en vez de salir como un segundo pago a crédito, y un
  comprobante que pasa por no más de un peso se recorta. Nada de esto lee el total del error de Siigo: sigue vigente la regla de arriba.
  **La retención por ítem sigue la misma regla** (2026-11-24): ReteFuente viaja en los `taxes` de cada ítem y Siigo la redondea ítem por ítem, mientras
  QEP la saca sobre la base entera; en un pedido real de 8 líneas la diferencia fue de 2 centavos (QEP 20.595.927,31 contra 20.595.927,33 de Siigo) y
  Siigo rechazó con `invalid_total_payments`. `RetentionRoundingDelta` recalcula la retención por ítem con el porcentaje del pedido
  (`SiigoWithholdingInput.Percentage`) y corrige los pagos sólo si la diferencia es de redondeo (hasta `Tolerance`); más que eso es otra base u otro
  porcentaje y se deja rechazar a la vista. ReteICA va en la factura y no se corrige: no se conoce cómo la redondea Siigo.
- **Todo pago lleva `due_date` = fecha de la factura, comprobantes incluidos** (owner, 2026-11-25). Que una forma de pago maneje
  vencimiento se configura en Siigo, y sin el campo rechaza con `parameter_required` en `payments[n].due_date` (observado con un
  comprobante). Se envía siempre, sin leer la marca de `/payment-types`: la forma de pago puede cambiar en Siigo en cualquier momento.
  **Sin probar contra Siigo:** que una forma sin vencimiento acepte el campo (a la fecha ninguna factura aceptada en producción lo había
  llevado). La documentación además admite un solo pago cuando la forma maneja vencimiento; QEP no junta pagos, así que un pedido con
  dos pagos en una de ésas puede salir rechazado.
- **El PDF de Siigo llega como `{"base64": "…"}`** (campo tomado de la documentación del SDK, no probado contra una cuenta real: si
  falla, mirar ese campo primero). La copia pública para Zenvia vive en `invoices/` del bucket público con clave aleatoria y su
  lifecycle de 1 día **se crea a mano** (`npx wrangler r2 bucket lifecycle add <bucket-publico> expire-invoices "invoices/" --expire-days 1`):
  sin esa regla las copias se quedan para siempre abiertas a quien tenga la URL. Por Meta Quotations no publica copia, pero Mensajería deja una copia **privada** del adjunto en el hilo (por tenant, misma retención que cualquier adjunto saliente); sólo Zenvia necesita la copia pública. Mandar una factura no recuerda la elección de canal del tenant.
- **`qep_siigo_call_failures_total{operation,reason}` no lleva tenant, conexión ni ruta** (cardinalidad): el tenant se busca en `invoicing.call_failures`
  o por `TraceId`. Lo suma `SiigoApiClient.RecordAsync` **antes** de la guarda de captura, así que cuentan también las fallas sin curl
  (`partner_id_missing`). Un motivo nuevo que alimente `RecordAsync` aparece solo; uno que deba sembrarse en cero para que su alerta dispare
  desde el primer evento (`increase()` toma la primera muestra como base) entra en la lista fija de `SiigoMetrics`. El log del cliente HTTP
  sigue apagado: contar no agrega líneas de log (`SiigoNoLeakTests`).

- **`SiigoPreparationMode.ReadOnly` es el de la factura de un cobro de proyecto (tarjeta 676):** no busca ni crea el cliente, no llama a Siigo y,
  a diferencia de `Preview`, **tampoco anota la ciudad del exterior** (la bandeja sólo conoce pedidos). Límite: a un cliente del exterior sin ciudad
  vinculada le sale `customer_city_unlinked` y el operador no se entera solo.
  **`IssueProjectCharge` es el de emitirla (tarjeta 677):** busca o crea el cliente como `Issue`, y tampoco anota la ciudad.

- **Ciudades del exterior: resolver es lectura, anotar es escritura, y sólo la vista previa y la emisión escriben** (spec 2026-11-26).
  `SiigoBilledPartyReader` (lo usan los pedidos y los cobros de proyecto) resuelve con `ISiigoGeographyLookup.FindForeignCodesAsync` (sólo lee) y deja el país de Siigo (`Us`), el
  departamento y la ciudad, o un `SiigoUnlinkedCity` con el faltante `customer_city_unlinked` (sin `reference` ni `label`: el texto es
  del cliente y no se imprime). Anotar en la bandeja del operador es `ISiigoForeignCityInbox`, en otra clase, y lo llaman **sólo**
  `SiigoInvoicingOperations` al preparar, para emitir o para la vista previa (a través de `SiigoForeignCityAnnotation`). Por eso
  la vista previa **ya no es de sólo lectura**: escribe en Geography. `SiigoInvoiceAvailabilityHandler` no recibe el puerto: si se lo
  das, mirar la pantalla del pedido llena la bandeja con cada pedido visto. Un fallo al anotar deja un warning con **el tipo** de la
  excepción (nunca el texto de la ciudad) y la facturación sigue; la anotación usa el `DbContext` de Geography, así que no entra en la
  transacción de la emisión. Reanudar una factura no carga el pedido ni anota. Un país que no está en el catálogo se factura como
  `customer_city_unlinked` pero no se anota (`Reportable: false`). Lo amarran `SiigoForeignCityAnnotationTests`,
  `SiigoOrderSourceTests` y `SiigoForeignCityInvoiceTests` (incluida `TheAvailabilityCheckNeverAnnotates`).
- **`id_type` 50 (Tax ID) y 42 (NIF y NIE) no se probaron contra un Siigo real y falta que quien lleva la contabilidad los confirme.**
  El documento de NIF, NIE y Tax ID viaja como el pasaporte (sólo letras y dígitos ASCII). Antes de emitir a la DIAN, factura una de
  prueba con `send_to_dian` apagado y revisa en Siigo el país, el departamento, la ciudad y el teléfono del cliente creado. **Nunca
  prendas `send_to_dian` para probar esto.** Ninguna prueba llama a Siigo: `FakeSiigoApi` sólo comprueba lo que QEP manda.
- **El Excel de pedidos de QEP lo importa `ritual-botanico-backend` (repo aparte) para facturar en Siigo, y el acople es por
  texto literal que no se ve desde aquí.** Su `SiigoService.GetPayment` hace `formaPago.ToUpper().Contains(clave)` contra un
  diccionario por NIT y devuelve el ID de pago de Siigo; sin match lanza «Forma de pago no encontrada». Desde 2026-10-04
  (commit `b48ee7a` en `main` de ese repo) el diccionario trae una clave por cada cuenta sembrada en QEP, con el texto exacto que
  produce `OrdersExportProcessor.BankAndAccount` en mayúscula (`BANCOLOMBIA AHORROS <cuenta completa>` para Ritual, Raíces,
  Hechizo, Armonía y Human). Además el importador (`AddShippingsCommandHandler`, NPOI `GetSheet`) exige que la hoja se llame
  `MIGRACION 1`, sin tilde; con tilde rechaza el archivo. Antes de cambiar el nombre del banco, el número de cuenta de una empresa
  o el formato de `bank_account`/`payment_method_N`, avisa que hay que actualizar las claves en ese repo; un push a su `main`
  dispara el pipeline con `env=prod`. Sin cubrir: la cuenta de Panamá de Armonía (sin ID de Siigo) y Almaverde (no está en la
  semilla de QEP).
