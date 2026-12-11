# `detail` genérico en los 500: diseño

Tarjeta: <https://trello.com/c/xu5Te1k7> · Rama: `fix/server-error-generic-detail` · Base: `develop` `597527a51`

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta, severidad media):**

> Qué pasa: `ApiExceptionHandler` pone `Detail = exception.Message` en todo lo que no es `ValidationException`, incluidos
> los 500 inesperados. Al cliente llegan mensajes de Npgsql (tablas, restricciones), de S3/R2, el host interno de
> qcode-pdf y el cuerpo de error del compilador Typst.
> Evidencia: `src/Api/ApiExceptionHandler.cs:64`. Productores: `src/Bootstrapper/WmsPdfGateway.cs:46,59` (mete
> `exception.Message` y el cuerpo de error de Typst en un `WmsDomainException`); `QCodePdfRenderer` de Quotations, que no
> captura red ni timeout y sale 500.
> Arreglo propuesto: Para status ≥ 500 (y para excepciones que no son de dominio), `Detail` lleva un texto genérico. El
> mensaje completo sigue en el log y en `platform.request_failures`, que ya guardan `exception.ToString()`. Revisar también
> que los `DomainException` de los gateways de PDF no envuelvan texto de infraestructura.
> Ojo con el contrato: El frontend no debería depender del `Detail` de un 500. Verificarlo en `qep-frontend` antes de cerrar.

**Lo verificado en `develop` `597527a51`:**

- `ApiExceptionHandler.TryHandleAsync` (`src/Api/ApiExceptionHandler.cs:77`) arma
  `Detail = exception is ValidationException ? ValidationDetail : exception.Message`. El 500 sale del brazo `_` de
  `MapException` (`server.unexpected`): toda excepción que no es de las nuestras (Npgsql, `DbUpdateException`, AWSSDK,
  `HttpRequestException`, `InvalidOperationException`…) entrega su `Message` crudo al cliente.
- El mensaje completo **no** depende del `detail`: `RequestFailureCapture.Describe` (`src/Api/RequestFailureCapture.cs:94-114`)
  guarda `exception.Message` en `message` y `exception.ToString()` en `detail` de `platform.request_failures`, y
  `LogUnhandledException(logger, exception)` deja la excepción entera en el log. Cambiar el `detail` de la respuesta no
  pierde nada del diagnóstico.
- **502 y 503 no filtran infraestructura.** Se revisaron todos los productores de `UpstreamServiceException` y
  `ServiceUnavailableException` (Siigo, Coordinadora, Shopify, Integrations, Messaging, Store/Turnstile, Wms/IA, Purchases):
  sus mensajes son textos fijos escritos por nosotros; lo variable que interpolan son códigos propios
  (`TransientReason` = `timeout` | `network` | `http_<n>`, `exception.Kind`, `exception.Failure`, códigos de error de
  Siigo, nunca sus mensajes). Varios están escritos para la persona en español (`ExternalSendFailure.Unconfirmed`,
  `IntelligenceAiRunner`). Por eso se conservan (ver D-2).
- **Gateways de qcode-pdf:** `SupportPdfRenderer` y `PurchaseOrderPdfRenderer` ya cumplen (capturan red y timeout, loguean
  la excepción y el status, y la excepción lleva sólo el status). `WmsPdfGateway` mete `exception.Message` de
  `HttpRequestException` (trae host y puerto) y el cuerpo del 400 de Typst en el `WmsDomainException` (422).
  `QCodePdfRenderer` mete el cuerpo del 400 en el `QuotationsDomainException` (422) y no captura red ni timeout (500).
- Otros `DomainException` que envuelven un `.Message` (Grep `\{\w+\.Message\}` en `src/`): todos re-envuelven mensajes de
  nuestro dominio (`CustomersDomainException`, `HrDomainException`, `MessagingDomainException` de
  `BillingTemplateProvisioning`, `FlowFormatException`) o corren en trabajadores sin respuesta HTTP (exportes, webhooks de
  Shopify). Ninguno lleva texto de red, Npgsql o S3 al cliente: quedan fuera.
- **Frontend (`qep-frontend`, rama `develop`, verificada con `git branch --show-current`):** `ApiError`
  (`src/lib/api-client.ts:58-68`) toma `message = problem.detail ?? problem.title ?? 'Request failed…'`. Las funciones
  genéricas `describeHrFailure` (`features/hr/services/hr.api.ts:1120-1128`), `describePayrollFailure`
  (`features/payroll/utils/payroll-failures.ts:112-116`) y `describeSchedulingError`
  (`features/scheduling/utils/scheduling-errors.ts:68-71`) **muestran el `detail` de cualquier error**, 500 incluido: hoy
  esas pantallas le pintan a la persona el texto de Npgsql. Ninguna pantalla decide por el texto de un 500: las que lo
  nombran deciden por `code` (`server.unexpected` sólo aparece en pruebas y en `request-log`, que lee
  `platform.request_failures`, no la respuesta). `wms-errors.ts` declara que el `detail` de Wms «is never shown»;
  `quotation.pdf.render_failed` no tiene copia propia y cae al `detail`. Conclusión: ninguna pantalla depende del `detail`
  de un 500, y el texto genérico en español mejora lo que hoy ven esas tres pantallas.

**Criterios de aceptación:**

1. Una excepción que no es de las nuestras (brazo `_` de `MapException`, `500 server.unexpected`) responde con un `detail`
   fijo, en español y tuteando, que no contiene nada del `Message` de la excepción.
2. Ese 500 sigue llevando `code` = `server.unexpected`, `title`, `instance` y `traceId` como hoy.
3. El mensaje completo no se pierde: la fila de `platform.request_failures` guarda el `Message` en `message` y el
   `ToString()` en `detail`, y el log sigue registrando la excepción en `Error` (evento 5000).
4. Los 4xx (incluido el 422 de dominio), el 502 y el 503 conservan su `detail` = `exception.Message`; el
   `422 validation.failed` conserva su texto fijo.
5. `WmsPdfGateway` no lleva al cliente el mensaje de transporte (host, puerto) ni el cuerpo de error de Typst: el
   `WmsDomainException` (`wms.label.render_failed`, 422) lleva sólo un texto fijo y, si hubo respuesta, el status. El
   detalle de red (la excepción) queda en el log; el cuerpo del 400 no se lee ni se loguea.
6. `QCodePdfRenderer` no lleva al cliente el cuerpo de error de Typst: el `QuotationsDomainException`
   (`quotation.pdf.render_failed`, 422) lleva sólo el status. Una caída de red o un timeout del servicio también son
   `quotation.pdf.render_failed`, no un 500; una cancelación del llamador sigue siendo cancelación.
7. Una petición HTTP real que termina en 500 deja la evidencia del contrato nuevo (ver Pasos).

Prototipo: no aplica
Necesidad: no aplica (tarjeta de la revisión del backend 2026-12-11)
Evidencia: API

**Cambio de contrato HTTP (se registra; no bloquea, decisión del owner 2026-12-06):**

| Respuesta | `detail` antes | `detail` después |
| --- | --- | --- |
| `500 server.unexpected` | `exception.Message` (Npgsql, S3, red…) | `Ocurrió un error inesperado en el servidor. Intenta de nuevo en unos minutos.` |
| `502` / `503` | `exception.Message` | sin cambio |
| `422 wms.label.render_failed` | `qcode-pdf was unreachable: <mensaje de red>` / `qcode-pdf responded <n>: <cuerpo Typst>` | `qcode-pdf could not be reached to render the labels.` / `qcode-pdf did not answer before the timeout.` / `qcode-pdf responded <n>.` |
| `422 quotation.pdf.render_failed` | `qcode-pdf responded <n>: <cuerpo Typst>` | `qcode-pdf responded <n>.` / `qcode-pdf could not be reached to render the quotation.` |
| Red o timeout de qcode-pdf al dibujar una cotización | `500 server.unexpected` | `422 quotation.pdf.render_failed` |

## 2. Diseño

### D-1. El `detail` se decide por el brazo que mapeó la excepción, en `ApiExceptionHandler` (capa Api)

`ApiExceptionHandler` es el único lugar donde se arma un status HTTP (regla del repo: mapeo central). Se agrega una
constante `UnexpectedDetail` al lado de `ValidationDetail` y un método privado estático
`DetailFor(Exception exception, int status)`:

- `ValidationException` → `ValidationDetail` (como hoy).
- `status == StatusCodes.Status500InternalServerError` → `UnexpectedDetail`.
- todo lo demás → `exception.Message`.

Se decide por `== 500` y no por `>= 500` a propósito: el único 500 que produce `MapException` es el brazo `_`, que es
exactamente «excepción que no es de dominio ni de aplicación». 502 y 503 son excepciones nuestras con mensaje curado
(D-2). El comentario de la constante dice el motivo, como el de `ValidationDetail` (regla BFF: el motivo se escribe).

El log y `RecordAsync` no cambian: siguen recibiendo la `exception` original.

### D-2. 502 y 503 conservan su mensaje

Verificado productor por productor (sección 1): son textos fijos escritos por nosotros, con códigos propios interpolados,
y algunos ya están escritos para la persona. Volverlos genéricos borraría información útil (qué servicio no contestó) sin
cerrar ninguna fuga. Si un productor futuro mete texto de infraestructura en un 502/503, el error es de ese productor, como
el de los gateways de PDF de D-3.

### D-3. Los gateways de qcode-pdf siguen el patrón de `SupportPdfRenderer` / `PurchaseOrderPdfRenderer` (Infrastructure)

`WmsPdfGateway` (Bootstrapper) y `QCodePdfRenderer` (Quotations.Infrastructure) reciben un `ILogger<T>` y dos
`[LoggerMessage]` (`LogUnreachable(ILogger, Exception)` y `LogRejected(ILogger, int statusCode)`), capturan
`HttpRequestException` y el `TaskCanceledException` con el token del llamador vivo, y la excepción de dominio lleva sólo un
texto fijo con el status. La clase pasa a `sealed partial` por los `[LoggerMessage]`.

- **Ni Wms ni Quotations leen ni loguean el cuerpo del 400** (`LogRejected(ILogger, int statusCode)`, sólo el status), como
  Support y Purchases. Corrección de la revisión: una versión anterior de este spec lo logueaba en Wms «porque la etiqueta
  sólo lleva códigos», y era falso: `HandlingUnitLabelRenderer` también manda `customerName`, `supplierName`, `orderNumber`
  y `purchaseOrderNumber`, y el error del compilador puede repetirlos; la cotización lleva nombre, NIT y dirección. El diagnóstico de plantilla sigue por `QuotationTemplateTests` con `TYPST_BIN` o
  el MCP `validate_typst` (`.claude/rules/quotations-pos-catalog.md`).
- **Quotations captura red y timeout** → `QuotationsDomainException("quotation.pdf.render_failed", …)`, como Support
  (`support.reply.document_render_failed`, 422) y Wms (`wms.label.render_failed`, 422). Mismo código que el 400, mismo
  status (422) que ya tiene; la unificación en BuildingBlocks es otra tarjeta y no se adelanta acá.
- El registro DI cambia en los dos `new`: `QuotationsInfrastructureExtensions.AddPdfRenderer` y el
  `AddSingleton<IWmsPdfGateway, WmsPdfGateway>` de `QepServiceCollectionExtensions` pasan
  `sp.GetRequiredService<ILogger<…>>()`, como `PurchasesInfrastructureExtensions`.

### D-4. Evidencia por HTTP real, con el helper de evidencia compartido

La evidencia sale de una prueba de integración que provoca un 500 real (un `IApiKeyRepository` decorado cuyo
`CountActiveAsync` lanza una `InvalidOperationException` con un texto centinela con forma de error de Npgsql) en
`POST /api/v1/tenants/{tenantId}/api-keys`. Vive en `Modules.Messaging.IntegrationTests`, que ya tiene el host con
`developer` activo y el decorador de `IApiKeyRepository` (`ExternalApiAuthTests`). Es `POST` porque `ShouldCapture` no
graba los `GET`, y la prueba necesita la fila para el criterio 3.

`ApiEvidence` hoy es interno de `Modules.Wms.IntegrationTests`. Se mueve a `tests/Shared/ApiEvidence.cs` (namespace
`Qep.Testing`) y se enlaza para todo `*.IntegrationTests` desde `tests/Directory.Build.props`, igual que
`NoConfigReload.cs` y `MigratedPostgres.cs`. Wms lo sigue usando con `using Qep.Testing;`.

### Alternativas descartadas

- **Camino corto: `Detail = status >= 500 ? genérico : Message`.** Borra los mensajes curados de 502/503 que las pantallas
  y la API externa ya muestran (`external.send_unconfirmed`), sin cerrar ninguna fuga (D-2).
- **Sanear el texto (quitar hosts, nombres de tabla) en vez de reemplazarlo.** Es una lista negra que nunca está completa.
- **Dejar `detail` vacío o ausente en el 500.** `ApiError` caería al `title` en inglés («Unexpected server error») en las
  tres pantallas que muestran el `detail`; un texto fijo en español es mejor para la persona.
- **No tocar los gateways y confiar en el 500 genérico.** Los gateways tiran `DomainException` (422), que conserva su
  `Message`: la fuga de Wms y del cuerpo Typst de Quotations seguiría.
- **Copiar `ApiEvidence` en Messaging.** Duplicar el helper es atajo; el repo ya enlaza ayudas comunes desde `tests/Shared`.
- **Unificar los cuatro gateways de PDF en BuildingBlocks.** Tiene tarjeta propia; acá sólo se cierra la fuga.

## 3. Código a imitar

| Pieza | Imitar |
| --- | --- |
| Constante `UnexpectedDetail` y su comentario | `ValidationDetail` en `src/Api/ApiExceptionHandler.cs:16-18` |
| Captura de red/timeout, `[LoggerMessage]`, excepción sólo con status | `src/Modules/Support/Modules.Support.Infrastructure/Pdf/SupportPdfRenderer.cs` y `src/Modules/Purchases/Modules.Purchases.Infrastructure/Pdf/PurchaseOrderPdfRenderer.cs` |
| Registro DI con logger en un `new` | `src/Modules/Purchases/Modules.Purchases.Infrastructure/PurchasesInfrastructureExtensions.cs:56-62` |
| Prueba del manejador sin contenedores | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ApiExceptionLoggingTests.cs` |
| Host con un repositorio decorado que lanza | `ExternalApiAuthTests` (`TouchThrowsRepository`, `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ExternalApiAuthTests.cs:431-477`) |
| Leer `platform.request_failures` con espera | `AnonymousRequestFailureNoiseTests.EventuallyAsync` + `CountAsync`/`ScalarAsync` de `MessagingApiHarness` |
| Escribir evidencia | `tests/Modules/Wms/Modules.Wms.IntegrationTests/ApiEvidence.cs` (se mueve, D-4) |
| Archivo de prueba compartido enlazado | `tests/Shared/NoConfigReload.cs` + su `<Compile Include … Link=…>` en `tests/Directory.Build.props` |
| Pruebas de gateway con `HttpMessageHandler` falso | `tests/Bootstrapper/Bootstrapper.UnitTests/WmsPdfGatewayTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: mapeo de errores central en `src/Api/ApiExceptionHandler.cs`; «ningún status HTTP se arma a
  mano en un handler»; BFF: el motivo de una decisión de forma se escribe en el código.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (los códigos `server.unexpected`,
  `wms.label.render_failed`, `quotation.pdf.render_failed` ya existen); commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Cómo se escriben los mensajes: el texto para la persona va en español colombiano, tuteando; los códigos no
  se traducen.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición (nada de `Set-Content`), revisar tildes en
  `git diff --cached`.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica nueva con unitarias; host con Postgres sólo para lo que toca HTTP
  real (aquí: la evidencia y el criterio 3 de punta a punta); `RentAsync()` del pool en los harness que lo tienen.
- `.claude/rules/quotations-pos-catalog.md` (qcode-pdf genérico, `400 {error, details}`): se ajusta la línea que dice que
  el 400 viaja envuelto.
- `.claude/rules/wms.md` y `.claude/rules/build-y-despliegue.md`: sin reglas específicas que cambien acá (leídas).
- `README.md` § API externa, «Errores»: se agrega que en un `500 server.unexpected` el `detail` es un texto fijo.

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `src/Api/ApiExceptionHandler.cs` | `UnexpectedDetail` + `DetailFor(exception, status)`; el 500 no expone el `Message` |
| `src/Bootstrapper/WmsPdfGateway.cs` | `ILogger`, `[LoggerMessage]`; excepción sin mensaje de red ni cuerpo Typst; el cuerpo ni se lee |
| `src/Bootstrapper/QepServiceCollectionExtensions.cs` | Pasar `ILogger<WmsPdfGateway>` al `new WmsPdfGateway` |
| `src/Modules/Quotations/Modules.Quotations.Infrastructure/Pdf/QCodePdfRenderer.cs` | `ILogger`, captura red/timeout, excepción sólo con status |
| `src/Modules/Quotations/Modules.Quotations.Infrastructure/QuotationsInfrastructureExtensions.cs` | Pasar `ILogger<QCodePdfRenderer>` en `AddPdfRenderer` |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ApiExceptionDetailTests.cs` (nuevo) | El `detail` por status, sin contenedores |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ServerErrorDetailApiTests.cs` (nuevo) | 500 por HTTP real, fila en `request_failures` y evidencia |
| `tests/Shared/ApiEvidence.cs` (movido desde `tests/Modules/Wms/Modules.Wms.IntegrationTests/ApiEvidence.cs`) | Helper de evidencia compartido, namespace `Qep.Testing` |
| `tests/Directory.Build.props` | Enlazar `Shared/ApiEvidence.cs` en todo `*.IntegrationTests` |
| Usos de `ApiEvidence` en `tests/Modules/Wms/Modules.Wms.IntegrationTests/` | `using Qep.Testing;` (sólo para que compile) |
| `tests/Bootstrapper/Bootstrapper.UnitTests/WmsPdfGatewayTests.cs` | Casos sin fuga + logger en `GatewayFor` |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/QCodePdfRendererTests.cs` | Caso del 400 sin cuerpo + red, timeout y cancelación |
| `.claude/rules/quotations-pos-catalog.md` | La línea del 400 envuelto: el cuerpo ya no viaja al cliente |
| `README.md` | § Errores de la API externa: `detail` fijo en el 500 |

## 6. Pasos

Un solo bloque (las tareas encadenan sobre el manejador y las pruebas vecinas). Cada paso es un commit.

### Paso 1. `detail` genérico en el 500 (criterios 1, 2, 4)

**RED** — `ApiExceptionDetailTests` (nuevo, misma forma que `ApiExceptionLoggingTests`: `DefaultHttpContext`,
`CapturingLogger`, y un `CapturingProblemDetailsService : IProblemDetailsService` que guarda `context.ProblemDetails` en
`TryWriteAsync`). Helper `Task<ProblemDetails> HandleAsync(Exception exception)`.

- `AnUnexpectedExceptionAnswersAFixedDetail`: `new InvalidOperationException("23505: duplicate key value violates unique constraint \"ix_sentinel_secret\" on table \"platform.sentinel\"")`
  → `Status == 500`, `Detail == "Ocurrió un error inesperado en el servidor. Intenta de nuevo en unos minutos."` (literal en
  la prueba), `Assert.DoesNotContain("ix_sentinel_secret", Detail)`, `Extensions["code"] == "server.unexpected"`,
  `Extensions` contiene `traceId`. RED esperado: `Detail` trae el texto centinela.
- `ADomainErrorKeepsItsMessage`: una `DomainException` concreta de un módulo ya referenciado (p. ej.
  `new WmsDomainException(WmsErrorCodes.LabelRenderFailed, "Mensaje de dominio.")` o la que el proyecto ya vea) → `422`,
  `Detail == "Mensaje de dominio."`. Pasa ya en RED (protege el criterio 4).
- `AnUpstreamFailureKeepsItsMessage`: `new UpstreamServiceException("siigo.unexpected_response", "Siigo answered HTTP 500.")`
  → `502`, `Detail` igual al mensaje.
- `AServiceUnavailableKeepsItsMessage`: `new ServiceUnavailableException("store.captcha.unavailable", "Turnstile timed out.")`
  → `503`, `Detail` igual al mensaje.
- `AClientErrorKeepsItsMessage`: `new ResourceConflictException("catalog.product.code_taken", "Taken.")` → `409`,
  `Detail == "Taken."`.

Corre con `dotnet test tests/Modules/Messaging/Modules.Messaging.IntegrationTests --filter "FullyQualifiedName~ApiExceptionDetailTests"`
(no levanta contenedores). Guarda la salida del RED.

**GREEN** — en `ApiExceptionHandler`: constante `UnexpectedDetail` con comentario (el `Message` de una excepción ajena
lleva tablas, hosts o cuerpos de otros servicios; el log y `platform.request_failures` lo guardan entero; el 502/503 no
entra porque su mensaje es nuestro) y `private static string DetailFor(Exception exception, int status)`;
`Detail = DetailFor(exception, status)`.

### Paso 2. El mensaje completo sigue guardado (criterio 3)

**RED/GREEN (protección)** — en `ApiExceptionDetailTests`:

- `TheFailureRowAndTheLogKeepTheFullMessage`: mismo centinela, contexto `POST` autenticado y un `CountingFailureLog`
  (como `ApiExceptionLoggingTests.HandleMutationAsync`) → una fila con `Message` que contiene `ix_sentinel_secret` y
  `Detail` (el `ToString()`) que contiene `InvalidOperationException` y el centinela; una entrada de log `LogLevel.Error`
  con `Assert.Same(exception, entry.Exception)`.

Pasa sin cambio de producción (el paso 1 no toca `RecordAsync` ni el log). Para probar que no es tautológica, el RED se
muestra con una mutación temporal: pasar al `Describe` un `new Exception(UnexpectedDetail)` en vez de `exception` la deja
roja; se revierte antes del commit. Si el implementador prefiere, basta con que el paso 1 haya mantenido verde
`ApiExceptionLoggingTests` completo y se anote así.

### Paso 3. `WmsPdfGateway` sin texto de infraestructura (criterio 5)

**RED** — `WmsPdfGatewayTests`:

- `GatewayFor` pasa un logger (`NullLogger<WmsPdfGateway>.Instance` o un logger que captura; no compila hasta el GREEN:
  el RED es de compilación y su evidencia es la salida del build).
- `ANetworkFailureDoesNotCarryTheTransportMessage`: `HttpRequestException("No connection could be made because the target machine actively refused it. (pdf.internal.svc:8080)")`
  → `WmsDomainException` con `Code == wms.label.render_failed` y `Assert.DoesNotContain("pdf.internal.svc", error.Message)`.
- `ANonSuccessStatusIsARenderFailedDomainError` (cambia su caso): con cuerpo `"typst error"` →
  `Assert.DoesNotContain("typst error", error.Message)` y `Assert.Contains("400", error.Message)`.
- `ARejectionLogsTheStatusButNotTheBody`: con un logger que captura, el 400 deja una entrada `Warning` que contiene `400`
  y no contiene `typst error` (el cuerpo puede repetir datos de la etiqueta).
- `ATimeoutIsARenderFailedDomainError` y `ACancellationRequestedByTheCallerIsNotSwallowed` siguen verdes.

**GREEN** — `WmsPdfGateway`: `internal sealed partial class`, constructor con `ILogger<WmsPdfGateway> logger`,
`[LoggerMessage(Level = Warning, Message = "qcode-pdf could not be reached to render the labels.")] LogUnreachable(ILogger, Exception)`,
`[LoggerMessage(Level = Warning, Message = "qcode-pdf rejected the labels with status {StatusCode}.")] LogRejected(ILogger, int)`
y `LogTimeout(ILogger, Exception)`. Mensajes de la excepción: `"qcode-pdf could not be reached to render the labels."`,
`"qcode-pdf did not answer before the timeout."`, `$"qcode-pdf responded {status}."`. El comentario del 400 dice que el
cuerpo no se lee ni se loguea. Registro en `QepServiceCollectionExtensions`: tercer argumento
`sp.GetRequiredService<ILogger<WmsPdfGateway>>()`.

Corre con `--filter "FullyQualifiedName~WmsPdfGatewayTests"` en `tests/Bootstrapper/Bootstrapper.UnitTests`.

### Paso 4. `QCodePdfRenderer` sin cuerpo Typst y con red/timeout (criterio 6)

**RED** — `QCodePdfRendererTests` (RED de compilación por el logger en `NewRenderer`, más las afirmaciones):

- `RenderSurfacesACompileErrorAsADomainError` (cambia su caso): con
  `{"error":"Error compilando documento Typst","details":"unknown variable"}` → `Code == quotation.pdf.render_failed`,
  `Assert.DoesNotContain("unknown variable", error.Message)`, `Assert.Contains("400", error.Message)`.
- `RenderTurnsANetworkFailureIntoARenderFailedDomainError`: handler que lanza `HttpRequestException("… (pdf.internal.svc:8080)")`
  → `QuotationsDomainException`, `Code == quotation.pdf.render_failed`, sin `pdf.internal.svc` en el mensaje.
- `RenderTurnsATimeoutIntoARenderFailedDomainError`: handler que lanza `TaskCanceledException` con el token vivo →
  `QuotationsDomainException` con el mismo código.
- `RenderLetsACallerCancellationThrough`: token ya cancelado → `Assert.ThrowsAnyAsync<OperationCanceledException>`.

`NewRenderer` gana un parámetro opcional para un handler que lanza (o un segundo handler falso, como `FakeHandler` de
`WmsPdfGatewayTests`).

**GREEN** — `QCodePdfRenderer`: `internal sealed partial class`, `ILogger<QCodePdfRenderer> logger`, `LogUnreachable` y
`LogRejected(ILogger, int)` como `SupportPdfRenderer` (sin cuerpo), `try/catch` del `SendAsync` con el mismo filtro
(`HttpRequestException || (TaskCanceledException && !cancellationToken.IsCancellationRequested)`), mensaje
`"qcode-pdf could not be reached to render the quotation."`, y en el no-2xx `$"qcode-pdf responded {status}."` sin leer
el cuerpo. Actualizar el comentario del 400 (explica por qué el cuerpo no se lee: datos del cliente). Registro en
`AddPdfRenderer`: `sp.GetRequiredService<ILogger<QCodePdfRenderer>>()`.

Corre con `--filter "FullyQualifiedName~QCodePdfRendererTests"` en `tests/Modules/Quotations/Modules.Quotations.UnitTests`.

### Paso 5. `ApiEvidence` compartido (soporte de la evidencia)

Mover `tests/Modules/Wms/Modules.Wms.IntegrationTests/ApiEvidence.cs` a `tests/Shared/ApiEvidence.cs` con `git mv`,
namespace `Qep.Testing`, el resumen sin «Es el primer helper del repo»; agregar su `<Compile Include … Link="Shared/ApiEvidence.cs" />`
en el `ItemGroup` de `*.IntegrationTests` de `tests/Directory.Build.props`; `using Qep.Testing;` donde Wms lo usa. Sin
cambio de comportamiento: el criterio es que `dotnet build` de `Modules.Wms.IntegrationTests` y de
`Modules.Messaging.IntegrationTests` compile, y que una prueba de Wms que escribe evidencia, filtrada por nombre, siga
verde. Commit `test:` aparte.

### Paso 6. 500 por HTTP real con evidencia (criterios 1, 2, 3, 7)

**Prueba** — `ServerErrorDetailApiTests` (nuevo) en `Modules.Messaging.IntegrationTests`:

- `AnUnexpectedFailureAnswersAFixedDetailAndKeepsTheMessageInTheFailureLog`: host del pool (`RentAsync`) con `developer`
  activo, como el fixture de `ExternalApiAuthTests`/`ExternalApiEndToEndTests`; derivado con
  `WithWebHostBuilder(… ConfigureTestServices …)` que reemplaza `IApiKeyRepository` por un decorador cuyo
  `CountActiveAsync` lanza `new InvalidOperationException("23505: duplicate key value violates unique constraint \"ix_sentinel_secret\" on table \"platform.sentinel\"")`
  (el resto delega). `POST /api/v1/tenants/{tenantId}/api-keys` con el cuerpo válido de `CreateKeyAsync`
  (`name` de seed, `scopes = [MessagingScopes.TemplatesSend]`, `connectionIds = null`, `expiresAt = null`), con el cliente
  del owner.
  - Afirma `500`, `code == "server.unexpected"`, `detail ==` el literal genérico, `traceId` presente, y que el cuerpo
    entero (texto) no contiene `ix_sentinel_secret`.
  - Afirma (con `EventuallyAsync`) una fila en `platform.request_failures` con `path` = la ruta, `status_code = 500`,
    `message` que contiene `ix_sentinel_secret` y `detail` que contiene `InvalidOperationException`.
  - Escribe la evidencia con `ApiEvidence.WriteAsync("Api_500_detalle_generico.json", request, requestBody, response)`
    **antes** de las afirmaciones de la fila (para leer el cuerpo una sola vez, guarda el texto o reconstruye la
    respuesta; ver § 8). Archivo: **`Api_500_detalle_generico.json`**, en `TestResults/evidencia/` bajo la raíz del
    worktree (la carpeta con `Backend.slnx`), contrato `{ prueba, peticion, respuesta }` de
    `qcode-dev-ai/docs/evidencia.md`. Sólo datos de seed del harness; cabeceras sólo las de la lista de `ApiEvidence`.

Si el `IApiKeyRepository` del host del pool no admite reemplazo sin contaminar el pool (`pruebas-y-entorno-local.md`,
hosts compartidos), usa un host propio fuera del pool como hace `AnAnonymousPostWithoutTheClientHeaderIsRejectedByCsrfWithoutARow`.

Corre con `--filter "FullyQualifiedName~ServerErrorDetailApiTests"` (levanta Postgres: comprueba antes que no haya otra
corrida de integración con `Get-Process testhost, dotnet -ErrorAction SilentlyContinue`).

### Paso 7. Documentación

- `.claude/rules/quotations-pos-catalog.md`: la viñeta de qcode-pdf dice ahora que el 422 `quotation.pdf.render_failed`
  lleva sólo el status (el cuerpo `{error, details}` ya no viaja ni se loguea: datos del cliente), y que para ver el error
  del compilador están `QuotationTemplateTests` con `TYPST_BIN` o `validate_typst`.
- `README.md` § «Errores» de la API externa: «En un `500 server.unexpected`, `detail` es un texto fijo; el error se busca
  por `traceId`.»

Commit `docs:` aparte. `docs/estado.md` no se toca en la rama.

### Cobertura de criterios

| Criterio | Paso |
| --- | --- |
| 1 | 1, 6 |
| 2 | 1, 6 |
| 3 | 2, 6 |
| 4 | 1 |
| 5 | 3 |
| 6 | 4 |
| 7 | 6 (`Api_500_detalle_generico.json`) |

## 7. Atajos prohibidos

- `Detail = status >= 500 ? genérico : Message` (borra los 502/503 curados; D-2).
- Sanear el `Message` con regex en vez de reemplazarlo.
- Copiar `ApiEvidence` dentro de Messaging en vez de moverlo a `tests/Shared`.
- Dejar el cuerpo Typst en la excepción «sólo truncado», o pasar a `Message` la `exception.Message` de red.
- Un `catch` en `QCodePdfRenderer` que se trague la cancelación del llamador.
- Armar el status o el `detail` en un handler o en el gateway en vez de en `ApiExceptionHandler`.
- Pruebas que afirman sólo el status HTTP y no el `detail` ni la fila.
- Evidencia tomada a mano (un `curl` o una captura del agente): la deja `ServerErrorDetailApiTests`.
- Datos reales en un `.json` de evidencia: sólo datos de seed del harness.

## 8. Lo que queda al criterio del implementador

- La redacción exacta de los comentarios en el código (en español, tuteando); el texto de `UnexpectedDetail` es el de este
  spec y no se cambia sin registrarlo.
- Cómo leer el cuerpo de la respuesta una sola vez en el paso 6 (`ApiEvidence.WriteAsync` lee el contenido; si el
  `HttpContent` no se puede releer, carga el cuerpo con `LoadIntoBufferAsync` antes o afirma sobre el JSON que se lee
  después; las dos sirven).
- El logger de prueba de `WmsPdfGatewayTests` (uno propio que captura, o `FakeLogger` si el proyecto ya lo referencia).
- La `DomainException` concreta del caso 422 del paso 1, entre las que `Modules.Messaging.IntegrationTests` ya vea.
- Si el paso 2 se demuestra con la mutación temporal o con el verde sostenido de `ApiExceptionLoggingTests`.
- Host del pool o host propio en el paso 6, según admita el reemplazo de `IApiKeyRepository`.
