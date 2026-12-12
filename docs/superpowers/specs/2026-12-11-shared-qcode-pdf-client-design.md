# Un solo cliente de `qcode-pdf` en BuildingBlocks, con una sola política de error

Tarjeta: <https://trello.com/c/FTLRQiWL> · Rama: `fix/shared-qcode-pdf-client` · Fecha: 2026-12-11 · Módulos: BuildingBlocks,
Bootstrapper, Quotations, Support, Purchases y Wms (sólo su puerto de Bootstrapper).

## 1. Qué y por qué

Pedido, copiado de la tarjeta «[backend] Un solo cliente de qcode-pdf en BuildingBlocks (hoy hay 4 copias con errores
distintos)»:

> Hay 4 clientes HTTP de qcode-pdf (Purchases `PurchaseOrderPdfRenderer`, Support `SupportPdfRenderer`, Quotations
> `QCodePdfRenderer`, Wms) y divergieron en errores: Purchases responde 502; Support y Wms 422; Quotations 422 si el servicio
> contesta pero 500 si no contesta (QCodePdfRenderer.cs:61 no captura red ni timeout). Quotations y Wms devuelven el cuerpo del
> error de Typst en el mensaje. Arreglo propuesto: un cliente compartido en BuildingBlocks.Infrastructure con timeout,
> resiliencia y una sola política de error (502 `pdf.unavailable` o equivalente); el cuerpo de Typst va al log, no a la
> respuesta; cada módulo conserva su puerto en Application y su adaptador sólo arma la plantilla.

**Lo que dice el código hoy (verificado leyendo, en `develop` = `bdcd40cbc`).** Parte de la tarjeta ya no es cierta, y manda
el código:

| Copia | Archivo | Excepción y status de hoy | Red/timeout | Cuerpo vacío | Cuerpo de Typst |
|---|---|---|---|---|---|
| Purchases | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Pdf/PurchaseOrderPdfRenderer.cs:56-89` | `UpstreamServiceException` → **502** `purchases.order.pdf_render_failed` | capturados (502) | falla (502) | no se lee |
| Support | `src/Modules/Support/Modules.Support.Infrastructure/Pdf/SupportPdfRenderer.cs:62-92` | `SupportDomainException` → **422** `support.reply.document_render_failed` | capturados (422) | falla (422) | no se lee |
| Quotations | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Pdf/QCodePdfRenderer.cs:71-100` | `QuotationsDomainException` → **422** `quotation.pdf.render_failed` | **capturados (422)**: las líneas 73-84 ya lo hacen (arreglo del 2026-12-11, `.claude/rules/quotations-pos-catalog.md:139-141`) | **no falla**: devuelve 0 bytes | no se lee |
| Wms | `src/Bootstrapper/WmsPdfGateway.cs:33-80` (puerto `IWmsPdfGateway`, `WmsPorts.cs:456`) | `WmsDomainException` → **422** `wms.label.render_failed` | capturados (422) | **no falla** | no se lee |

Así que la divergencia real es: tres status distintos para la misma falla (502 contra 422), dos copias que aceptan un PDF
vacío, cuatro `HttpClient` construidos a mano (`new HttpClient { Timeout = … }` en `PurchasesInfrastructureExtensions.cs:60`,
`SupportInfrastructureExtensions.cs:71`, `QuotationsInfrastructureExtensions.cs:125` y `QepServiceCollectionExtensions.cs:3508`),
sin `IHttpClientFactory`, sin quitar los loggers de `HttpClient` (que escriben cabeceras, y la clave viaja en `X-Api-Key`) y
sin bloquear redirecciones. Además, en el envío de cotización y de pedido una falla del PDF con otro tipo de excepción quedaría
tapada por `quotation.send.failed` / `order.send.failed` (`SendQuotation.cs:236-255`, `SendOrder.cs:203-212`).

Criterios de aceptación:

1. **Un solo cliente.** Toda llamada a `POST {BaseUrl}/pdf` de `qcode-pdf` sale por `IQCodePdfClient`
   (`BuildingBlocks.Application.Pdf`), implementado una sola vez por `QCodePdfClient` (`BuildingBlocks.Infrastructure.Pdf`).
   Ningún adaptador de módulo recibe `HttpClient`, arma un `HttpRequestMessage` hacia `qcode-pdf` ni captura excepciones de
   transporte: sólo arma plantilla, datos, nombre de archivo, assets, destino y código de falla.
2. **Una sola política de error.** Respuesta no 2xx, red caída, tiempo agotado y cuerpo vacío son
   `UpstreamServiceException(<código del módulo>, <mensaje fijo>)`, que `ApiExceptionHandler` responde **502 «Bad gateway»**.
   Una cancelación del llamador sigue siendo cancelación. El mensaje (que viaja como `detail`) es uno de cuatro textos fijos:
   `qcode-pdf responded <status>.`, `qcode-pdf could not be reached.`, `qcode-pdf did not answer before the timeout.`,
   `qcode-pdf returned an empty document.` Nunca el host, el puerto ni el texto de la excepción de transporte.
3. **El cuerpo del error nunca se lee.** Ni el `detail` de la respuesta ni el log llevan el cuerpo que devuelve `qcode-pdf`
   (`{error, details}` del compilador, que puede repetir nombre, NIT o dirección del cliente). El log es un `Warning` con el
   status (o el tipo de falla) y el código del módulo que pidió el documento.
4. **Contrato por módulo, con prueba de integración por módulo:**
   - Quotations: `POST /quotations/{id}/pdf`, `POST /orders/{id}/pdf`, `POST /quotations/{id}/send`,
     `POST /quotations/{id}/mark-sent` y `POST /orders/{id}/send` pasan de 422 a **502 `quotation.pdf.render_failed`**.
   - Support: `POST /support/tickets/{id}/replies` con `formal` pasa de 422 a **502 `support.reply.document_render_failed`**
     cuando falla `qcode-pdf`. Cuando falla el bucket privado (`SupportFormalReplies.cs:175-182`) sigue siendo 422 con el mismo
     código (fuera de alcance, ver «Contrato que cambia»).
   - Wms: `POST /wms/warehouses/{id}/locations/labels`, `POST /wms/handling-units/labels` y
     `POST /wms/receipts/{id}/handling-units/labels` pasan de 422 a **502 `wms.label.render_failed`**.
   - Purchases: `GET /purchases/orders/{id}/pdf` sigue en **502 `purchases.order.pdf_render_failed`** (sin cambio de contrato).
   Los códigos no cambian: sólo el status de los tres primeros módulos.
5. **El envío no esconde la falla del PDF.** `SendQuotationHandler` y `SendOrderHandler` relanzan una
   `UpstreamServiceException` tal cual (después de registrar la falla con su etapa, como hoy), en vez de envolverla en
   `quotation.send.failed` / `order.send.failed`.
6. **Tiempo, reintentos y transporte.** Cada módulo conserva su tope de tiempo: 30 s para Quotations y Wms (lo de hoy),
   `Support:Pdf:TimeoutSeconds` y `Purchases:Pdf:TimeoutSeconds` para los otros dos. Sin reintentos automáticos. El cliente
   HTTP nombrado no sigue redirecciones y no tiene los loggers de `HttpClient`.
7. **El contrato con `qcode-pdf` no cambia.** Mismo cuerpo `{ source, data, filename, assets? }`, `data` en camelCase
   (`JsonSerializerDefaults.Web`), `assets` ausente cuando no hay logo, `X-Api-Key` en cabecera, URL con `BaseUrl` recortado y
   sin `/` final. Las pruebas de plantilla (`QuotationTemplateTests`, `SupportFormalReplyTemplateTests`) y las de forma del
   request de `QCodePdfRendererTests` siguen verdes con las mismas afirmaciones.
8. **Configuración intacta.** Siguen las secciones `Quotations:Pdf`, `Support:Pdf` y `Purchases:Pdf` con sus validadores; Wms
   sigue leyendo `Quotations:Pdf`. Ningún cambio en `k8s/` ni en variables del pipeline.
9. **OpenAPI.** Cada ruta del criterio 4 declara `.ProducesProblem(StatusCodes.Status502BadGateway)`. El
   `.ProducesProblem(422)` que ya declaren se queda: esas rutas tienen otros 422 (validación o dominio).
10. **Documentación corregida.** README (§ «Generación del PDF», la tabla de respuestas de Soporte y la sección de etiquetas
    de Wms) y `.claude/rules/quotations-pos-catalog.md:138-141` dicen 502 donde hoy dicen 422.

Prototipo: no aplica: backend
Necesidad: https://trello.com/c/FTLRQiWL
Evidencia: API

## 2. Diseño

### Piezas, capa y patrón

| Pieza | Capa / proyecto | Patrón del repo que sigue |
|---|---|---|
| `IQCodePdfClient`, `QCodePdfRequest`, `QCodePdfTarget`, `QCodePdfAsset` | `BuildingBlocks.Application` (carpeta y namespace `Pdf`) | puerto compartido en BuildingBlocks.Application, como `IImageOptimizer` (`BuildingBlocks.Application/Imaging/IImageOptimizer.cs`) |
| `QCodePdfClient` | `BuildingBlocks.Infrastructure` (carpeta y namespace `Pdf`) | adaptador único compartido, como `ImageSharpImageOptimizer`; cliente nombrado por `IHttpClientFactory` con `HttpClientName`, `ConfigureClient` y `CreatePrimaryHandler` estáticos, como `CloudflareTurnstileVerifier` |
| Registro DI | `src/Bootstrapper/QepServiceCollectionExtensions.cs`, junto al de `IImageOptimizer` (líneas 116-122) | `AddHttpClient(name, configure).ConfigurePrimaryHttpMessageHandler(...).RemoveAllLoggers()` como `StoreInfrastructureExtensions.cs:50-52`; `AddSingleton<IQCodePdfClient, QCodePdfClient>()` |
| `QCodePdfRenderer` (Quotations), `SupportPdfRenderer` (Support), `PurchaseOrderPdfRenderer` (Purchases) | Infrastructure de cada módulo, en su carpeta `Pdf` | adaptador del puerto del módulo (`IQuotationPdfRenderer`, `ISupportFormalReplyRenderer`, `IPurchaseOrderPdfRenderer`), que ahora sólo arma el `QCodePdfRequest` y delega |
| `WmsPdfGateway` | `src/Bootstrapper` (se queda ahí) | adaptador de Bootstrapper para un puerto de Wms que necesita config de otro módulo (`WmsPorts.cs:453-459`, `WmsLayerTests`): ahora delega en `IQCodePdfClient` con el destino de `Quotations:Pdf` |
| Paso del error en el envío | `Modules.Quotations.Application/SendQuotation.cs` y `SendOrder.cs` | el «error que ya se explica solo sale tal cual» que ya usan con `QuotationsDomainException` |
| 502 | `src/Api/ApiExceptionHandler.cs:209-210` (sin cambios) | mapeo central: `UpstreamServiceException` → 502 |

### Forma del puerto

```csharp
namespace BuildingBlocks.Application.Pdf;

public interface IQCodePdfClient
{
    Task<byte[]> RenderAsync(QCodePdfRequest request, CancellationToken cancellationToken);
}

// Adónde y con qué clave: cada módulo conserva su sección de configuración (criterio 8).
public sealed record QCodePdfTarget(string BaseUrl, string ApiKey, TimeSpan Timeout);

public sealed record QCodePdfAsset(string FileName, byte[] Content);

// FailureCode: el código que lleva la UpstreamServiceException si qcode-pdf no devuelve el PDF (el del módulo, que la pantalla
// ya traduce). Data se serializa con JsonSerializerDefaults.Web: es el contrato con la plantilla (`json(sys.inputs.data)`).
public sealed record QCodePdfRequest(
    QCodePdfTarget Target, string FailureCode, string Source, object Data, string FileName, IReadOnlyList<QCodePdfAsset> Assets);
```

Los nombres son decisión de este spec (no existían); el implementador puede ajustar la forma (por ejemplo, `Assets` opcional)
sin cambiar lo que transporta.

### `QCodePdfClient`, en una lista

- `public const string HttpClientName = "qcode-pdf";` `ConfigureClient` deja `client.Timeout = Timeout.InfiniteTimeSpan`: el
  tope lo pone cada llamada con un `CancellationTokenSource` enlazado y `CancelAfter(request.Target.Timeout)`, como el
  timeout por llamada de los clientes de IA (`AiInfrastructureExtensions.cs:46-53`).
- `CreatePrimaryHandler()` devuelve `SocketsHttpHandler { AllowAutoRedirect = false }`: la clave viaja en `X-Api-Key` y un 3xx
  no debe llevarla a otro host (mismo motivo que `CloudflareTurnstileVerifier.cs:35-36`).
- Arma el cuerpo con un `Dictionary<string, object?>` (`source`, `data`, `filename` y `assets` sólo si hay alguno), como hoy
  `QCodePdfRenderer.cs:50-62`.
- Política de error: la del criterio 2. El cuerpo de una respuesta no 2xx no se lee; la respuesta se desecha.
  `TaskCanceledException`/`OperationCanceledException` con el token del llamador vivo es «tiempo agotado»; con el token del
  llamador cancelado, se relanza.
- Logs con `[LoggerMessage]` (tres: rechazo con `{StatusCode}` y `{FailureCode}`, inalcanzable con la excepción y
  `{FailureCode}`, tiempo agotado con `{FailureCode}`; el cuerpo vacío usa el de rechazo). La excepción de transporte va al log
  (ahí sí puede ir el host interno, como hoy en `WmsPdfGateway.cs:57-59`), nunca al mensaje.
- Sin estado: `IHttpClientFactory` y `ILogger`. Singleton.

### Alternativas descartadas

- **El camino corto: dejar las cuatro copias y sólo cambiar el tipo de excepción en Support, Quotations y Wms.** Arregla el
  status pero deja cuatro políticas que vuelven a divergir (ya pasó: dos no rechazan el PDF vacío) y cuatro `HttpClient` sin
  factory ni protección de la clave. Es el atajo de «copiar y pegar en vez de parametrizar» (`docs/atajos.md`); no hay
  aprobación del owner para tomarlo.
- **Un código nuevo común (`pdf.unavailable`, como proponía la tarjeta).** La pantalla ya traduce los códigos de cada módulo
  (`qep-frontend/src/features/support/services/support.api.ts:1962`, `qep-frontend/src/features/wms/utils/wms-errors.ts:24`,
  leídos en `develop`): un código nuevo obligaría a cambiar cuatro diccionarios del frontend y perdería de qué documento se
  trata. El código lo pone el módulo; el cliente sólo lo transporta.
- **Mantener 422.** `DomainException` → 422 es «el pedido no cumple una regla de negocio» (`ApiExceptionHandler.cs:213-214`).
  Que el servicio de PDF no conteste no es culpa del pedido; el repo ya tiene el tipo exacto para eso
  (`ApplicationExceptions.cs:64-69`: «un servicio externo respondió algo que no reconocemos, falló o no respondió») y Purchases
  ya lo usa.
- **Llevar el cuerpo de Typst al log (lo que proponía la tarjeta).** El repo decidió lo contrario por datos personales
  (`quotations-pos-catalog.md:139-141`; comentarios en las cuatro copias): el compilador repite textos del documento (cliente,
  NIT, dirección, solicitante de un ticket). El diagnóstico de plantilla va por el MCP `validate_typst` o por las pruebas de
  plantilla con `TYPST_BIN`.
- **Reintentos automáticos (Polly / `Microsoft.Extensions.Http.Resilience`).** El render es idempotente, pero: el repo no
  reintenta dentro de los clientes HTTP (`SiigoApiClient.cs:19`, `CoordinadoraApiClient.cs:17`, `ClaudeModelClient.cs:26`);
  un reintento tras un tiempo agotado duplica la espera (30 s → 60 s) de alguien que está mirando la pantalla, y `qcode-pdf` ya
  corta la compilación a los 15 s; un 4xx (plantilla rota, clave mala) no cambia al reintentar. Y sería un paquete nuevo en
  `Directory.Packages.props` con regeneración de los 152 lock files. El 502 le dice a la pantalla que puede ofrecer «intenta
  de nuevo».
- **Una sola sección de configuración `QCodePdf`.** Cambia nombres de variables en `k8s/prod-configMap.yaml` y en el Secret
  (acción de despliegue, del owner) sin ganar nada: las tres secciones ya apuntan a los mismos tokens
  (`SupportPdfOptions.cs:4-8`, `PurchasesPdfOptions.cs:3-9`). Se pasa el destino por llamada.
- **Mover `WmsPdfGateway` a `Modules.Wms.Infrastructure`.** Necesitaría leer `Quotations:Pdf`, que Wms no puede ver
  (`WmsLayerTests.NoLayerReferencesTheModulesBehindThePorts`). Se queda en Bootstrapper, ahora de diez líneas.
- **Cliente tipado (`AddHttpClient<IQCodePdfClient, QCodePdfClient>`).** Un cliente tipado es transitorio y los adaptadores
  de los módulos son singletons (`MultiReplicaInventory.cs:379-388`): quedaría un `HttpClient` cautivo. Con
  `IHttpClientFactory.CreateClient(HttpClientName)` por llamada, el singleton es seguro (mismo patrón que
  `CloudflareTurnstileVerifier`, `MetaGraphClient`, `ShopifyGraphQlTransport`).

## 3. Código a imitar

| Pieza nueva o cambiada | Archivo a imitar |
|---|---|
| `IQCodePdfClient` y records | `src/BuildingBlocks/BuildingBlocks.Application/Imaging/IImageOptimizer.cs` |
| `QCodePdfClient` (factory, handler sin redirecciones, catches, mensajes fijos) | `src/Modules/Store/Modules.Store.Infrastructure/Captcha/CloudflareTurnstileVerifier.cs` y, para cuerpo y logs, `src/Modules/Purchases/Modules.Purchases.Infrastructure/Pdf/PurchaseOrderPdfRenderer.cs` |
| `FrameworkReference` en `BuildingBlocks.Infrastructure.csproj` | `src/Modules/Store/Modules.Store.Infrastructure/Modules.Store.Infrastructure.csproj:3-6` |
| Registro DI | `src/Modules/Store/Modules.Store.Infrastructure/StoreInfrastructureExtensions.cs:46-59` y `src/Bootstrapper/QepServiceCollectionExtensions.cs:116-122` |
| `QCodePdfClientTests` | `tests/Bootstrapper/Bootstrapper.UnitTests/WmsPdfGatewayTests.cs` (handler falso, logger que captura) |
| Adaptadores de módulo adelgazados | `src/Modules/Wms/Modules.Wms.Infrastructure/Pdf/LocationLabelRenderer.cs` (arma plantilla y datos y delega) |
| Pruebas de adaptador con el cliente real sobre un handler falso | `tests/Modules/Quotations/Modules.Quotations.UnitTests/QCodePdfRendererTests.cs` (su `CapturingHandler`) |
| Archivo compartido de pruebas enlazado | `tests/Shared/ApiEvidence.cs` y su enlace en `tests/Directory.Build.props:17-18` |
| Pruebas de integración con host derivado y evidencia | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ServerErrorDetailApiTests.cs` |
| Paso del error en el envío | `src/Modules/Quotations/Modules.Quotations.Application/SendQuotation.cs:236-255` (el `if (exception is QuotationsDomainException) throw;`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; la autoridad es el código; commits con
  `Session:`/`Co-Authored-By:`; comprobar la rama antes de commitear.
- `CLAUDE.md` § Reglas duras, «Specs, planes y contratos no piden aprobación»: el contrato que cambia (422 → 502) y el aviso
  «Requiere autorización del owner» del gate no bloquean; se registran en el cierre (sección final de este spec).
- `CLAUDE.md` § Convenciones: APIs como BFF (el código del módulo se conserva porque la pantalla lo traduce); ningún status
  armado a mano: el mapeo es central en `src/Api/ApiExceptionHandler.cs`.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (nunca `Set-Content` de PowerShell 5.1);
  `dotnet build | tail` esconde el exit code; un subagente en worktree usa rutas absolutas y `Set-Location` al worktree.
- `CLAUDE.md` § Verificación y `qep/CLAUDE.md` § Presupuesto de pruebas: el RED por compilación no levanta contenedores; la
  integración se filtra por nombre de prueba; el implementador no corre el gate; Kiri con
  `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/quotations-pos-catalog.md:134-146`: `qcode-pdf` es genérico, la plantilla viaja entera, el cuerpo
  `{error, details}` no viaja al cliente ni al log. Esta regla se corrige (criterio 10).
- `.claude/rules/soporte-hub-notas-encuestas.md:53-54`: `Support:Pdf:ApiKey` es clave propia de `qcode-pdf`; el destino de
  Soporte se arma con su sección, nunca con `Quotations:Pdf`.
- `.claude/rules/wms.md` y `WmsLayerTests`: Wms no referencia Quotations; el adaptador con `Quotations:Pdf` vive en Bootstrapper.
- `.claude/rules/build-y-despliegue.md:45-53`: si un `dotnet restore` cambia algún `packages.lock.json`, se commitea junto.
- `.claude/rules/pruebas-y-entorno-local.md:181`: las pruebas nunca le pegan al `qcode-pdf` real; los harness sustituyen el
  renderer, y las pruebas nuevas sustituyen el handler primario del cliente nombrado.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` (spec 2026-10-29 D-6): todo singleton con estado o con
  fábrica tipada a interfaz está clasificado con evidencia `archivo:línea`.

## 5. Archivos

Producción:

- `src/BuildingBlocks/BuildingBlocks.Application/Pdf/IQCodePdfClient.cs` (nuevo): el puerto y sus records.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/Pdf/QCodePdfClient.cs` (nuevo): el único cliente HTTP de `qcode-pdf` y su
  política de error.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/BuildingBlocks.Infrastructure.csproj`: `FrameworkReference`
  `Microsoft.AspNetCore.App` (por `IHttpClientFactory`), con su comentario.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs`: registra el cliente nombrado y `IQCodePdfClient`; `WmsPdfGateway` pasa
  a `AddSingleton<IWmsPdfGateway, WmsPdfGateway>()` sin `new HttpClient`.
- `src/Bootstrapper/WmsPdfGateway.cs`: delega en `IQCodePdfClient` con el destino de `Quotations:Pdf`, 30 s y
  `WmsErrorCodes.LabelRenderFailed`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Pdf/QCodePdfRenderer.cs`: sólo arma la petición (plantilla,
  documento, nombre, logo como asset) y delega.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/QuotationsInfrastructureExtensions.cs`: `AddPdfRenderer` sin
  `new HttpClient`.
- `src/Modules/Quotations/Modules.Quotations.Application/SendQuotation.cs` y `SendOrder.cs`: relanzan
  `UpstreamServiceException` tal cual.
- `src/Modules/Support/Modules.Support.Infrastructure/Pdf/SupportPdfRenderer.cs`: sólo arma la petición y delega.
- `src/Modules/Support/Modules.Support.Infrastructure/SupportInfrastructureExtensions.cs`: registro sin `new HttpClient`.
- `src/Modules/Support/Modules.Support.Application/ISupportFormalReplyRenderer.cs` y
  `Replies/SupportFormalReplies.cs` (sólo comentarios): 502 cuando falla `qcode-pdf`, 422 cuando falla el bucket.
- `src/Modules/Purchases/Modules.Purchases.Infrastructure/Pdf/PurchaseOrderPdfRenderer.cs`: sólo arma la petición y delega.
- `src/Modules/Purchases/Modules.Purchases.Infrastructure/PurchasesInfrastructureExtensions.cs`: registro sin `new HttpClient`.
- `src/Modules/Wms/Modules.Wms.Application/WmsPorts.cs` (sólo el comentario de `IWmsPdfGateway`): un fallo es 502.
- `src/Modules/Quotations/Modules.Quotations.Api/QuotationEndpoints.cs`, `OrderEndpoints.cs`,
  `src/Modules/Support/Modules.Support.Api/SupportEndpoints.cs`, `src/Modules/Wms/Modules.Wms.Api/LocationEndpoints.cs`,
  `HandlingUnitEndpoints.cs`, `InboundEndpoints.cs`: `.ProducesProblem(StatusCodes.Status502BadGateway)` en las rutas del
  criterio 4.

Pruebas:

- `tests/Shared/QCodePdfStub.cs` (nuevo): `QCodePdfStubHandler` (responde un status y un cuerpo dados, lanza
  `HttpRequestException`, o espera hasta que lo cancelen; cuenta las llamadas) y `SingleClientFactory : IHttpClientFactory`
  sobre ese handler. Sólo datos de seed.
- `tests/Directory.Build.props`: enlaza `QCodePdfStub.cs` a los `*.IntegrationTests` y a los proyectos que declaren
  `<UsesQCodePdfStub>true</UsesQCodePdfStub>` (como `UsesTestHostPool`).
- `tests/Bootstrapper/Bootstrapper.UnitTests/Pdf/QCodePdfClientTests.cs` (nuevo): la política del criterio 2, 3, 6 y 7.
- `tests/Bootstrapper/Bootstrapper.UnitTests/WmsPdfGatewayTests.cs`: reescrita, afirma destino, código y forma de la petición
  de Wms; la política la cubre `QCodePdfClientTests`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/Bootstrapper.UnitTests.csproj`, `tests/Modules/Quotations/Modules.Quotations.UnitTests/*.csproj`,
  `tests/Modules/Support/Modules.Support.UnitTests/*.csproj`, `tests/Modules/Purchases/Modules.Purchases.UnitTests/*.csproj`:
  `<UsesQCodePdfStub>true</UsesQCodePdfStub>`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QCodePdfRendererTests.cs`: construye el adaptador con el cliente real
  sobre el handler falso; las de error pasan a afirmar `UpstreamServiceException`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationTemplateTests.cs` (`CapturedRequestAsync`): misma
  construcción nueva, mismas afirmaciones.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/SendQuotationHandlerTests.cs` y `SendOrderHandlerTests.cs`: prueba
  nueva del criterio 5 (y el doble de renderer de `QuotationsTestDoubles.cs` gana un modo que lanza
  `UpstreamServiceException`, si no lo tiene).
- `tests/Modules/Support/Modules.Support.UnitTests/SupportPdfRendererTests.cs` (nuevo): forma de la petición de Soporte (logo
  como asset, nombre de archivo, destino de `Support:Pdf`, código).
- `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchaseOrderPdfRendererTests.cs` (nuevo): forma de la petición de
  Compras (destino de `Purchases:Pdf`, nombre `<número>.pdf`, código).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationPdfExportApiTests.cs` y `OrderSendApiTests.cs`: 502 y
  evidencia.
- `tests/Modules/Support/Modules.Support.IntegrationTests/SupportTicketRepliesApiTests.cs`: `ARenderFailureIs422AndLeavesNothing`
  pasa a `ARenderFailureIs502AndLeavesNothing` (el doble lanza `UpstreamServiceException`); prueba nueva con el adaptador real
  y evidencia; `AStorageFailureIs422RenderFailedAndLeavesNothing` no cambia.
- `tests/Modules/Support/Modules.Support.IntegrationTests/SupportReplyDoubles.cs`: `RecordingSupportFormalReplyRenderer.Fail`
  lanza `UpstreamServiceException`.
- `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/PurchaseOrderPdfApiTests.cs`: 502 con el adaptador real y
  evidencia.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/LocationLabelApiTests.cs`: 502 con el gateway real y evidencia.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: evidencia de las filas de `IQuotationPdfRenderer`,
  `ISupportFormalReplyRenderer` e `IPurchaseOrderPdfRenderer` (ya no «HttpClient propio»; línea del registro), y las filas que
  pida `MultiReplicaInventoryTests` para `QCodePdfClient` si su escaneo lo detecta.

Documentación:

- `README.md`: § «Generación del PDF (`qcode-pdf`)» (≈ línea 4058-4090), tabla de respuestas de Soporte (≈ línea 7157) y
  etiquetas de Wms (≈ línea 7450): 502 y el cliente compartido.
- `.claude/rules/quotations-pos-catalog.md:138-141`: 502 en vez de 422.

## 6. Pasos

Reglas para todos los pasos: primero la prueba y su RED literal, después el cambio y su GREEN literal. RED por compilación =
salida de `dotnet build` del proyecto de pruebas, sin contenedores. Integración filtrada por nombre
(`--filter "FullyQualifiedName~<Prueba>"`) con `-e DOCKER_HOST=npipe://./pipe/kiri`. Cada tarea, su commit. La evidencia la
escribe `ApiEvidence.WriteAsync("<archivo>.json", request, body, response)` (`tests/Shared/ApiEvidence.cs`), que la deja en
`<raíz del worktree>/TestResults/evidencia/` con el contrato `{ prueba, peticion, respuesta }` de
`qcode-dev-ai/docs/evidencia.md`. Todos los datos son de seed del harness; el cuerpo de error de Typst que devuelve el handler
falso es un texto fijo de la prueba.

### Bloque A — el cliente compartido (un implementador)

1. **Puerto, cliente y su política (criterios 1, 2, 3, 6, 7).** Primero `tests/Shared/QCodePdfStub.cs`, su enlace y
   `tests/Bootstrapper/Bootstrapper.UnitTests/Pdf/QCodePdfClientTests.cs` con:
   - `ASuccessfulAnswerReturnsItsBytes`: 200 con `%PDF` → devuelve esos bytes.
   - `ItPostsSourceDataAndFilenameWithTheKeyToThePdfRoute`: `BaseUrl = " https://pdf.test/ "` → `POST https://pdf.test/pdf`,
     `X-Api-Key` = la del destino, `source` y `filename` tal cual, `data` en camelCase (un record con `QuotationNumber` llega
     como `quotationNumber`).
   - `AssetsTravelAsBase64OnlyWhenThereAreAny`: con un asset, `assets.<nombre>` = base64 de sus bytes; sin assets, la propiedad
     no existe.
   - `ARejectionIsAnUpstreamFailureWithTheCallersCodeAndOnlyTheStatus`: 400 con cuerpo
     `{"error":"Error compilando documento Typst","details":"Comercializadora del Norte S.A.S."}` →
     `UpstreamServiceException`, `Code` = el `FailureCode` pedido, `Message` = `qcode-pdf responded 400.`, sin el texto del
     cuerpo.
   - `ARejectionLogsTheStatusAndTheCodeButNeverTheBody`: una sola entrada `Warning` con `400` y el código, sin el texto del
     cuerpo.
   - `ANetworkFailureIsAnUpstreamFailureWithoutTheTransportMessage`: `HttpRequestException("... (pdf.internal.svc:8080)")` →
     `Message` = `qcode-pdf could not be reached.`, sin `pdf.internal.svc`.
   - `ATimeoutIsAnUpstreamFailure`: handler que espera hasta que lo cancelen y `Timeout = 100 ms` → `Message` =
     `qcode-pdf did not answer before the timeout.`
   - `ACallerCancellationIsNotSwallowed`: token del llamador ya cancelado → `OperationCanceledException`.
   - `AnEmptyBodyIsAnUpstreamFailure`: 200 sin bytes → `Message` = `qcode-pdf returned an empty document.`
   - `AServerErrorIsNotRetried`: 503 → una sola llamada al handler.
   - `ThePrimaryHandlerDoesNotFollowRedirects` y `TheNamedClientLeavesTheTimeoutToEachCall`: `CreatePrimaryHandler()` con
     `AllowAutoRedirect == false`; `ConfigureClient` deja `Timeout == Timeout.InfiniteTimeSpan`.
   RED: no compila (no existen `IQCodePdfClient` ni `QCodePdfClient`). Cambio: el puerto, el cliente y la
   `FrameworkReference`. GREEN: `dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~QCodePdfClientTests"`.
   Commit `feat: shared qcode-pdf client in BuildingBlocks`.
2. **Registro y Wms por el cliente compartido (criterios 1, 2 para Wms, 6).** Reescribe
   `tests/Bootstrapper/Bootstrapper.UnitTests/WmsPdfGatewayTests.cs` con el `WmsPdfGateway` construido sobre el
   `QCodePdfClient` real y el handler falso:
   - `TheLabelsGoToTheQuotationsPdfTargetWithItsKey`: URL de `Quotations:Pdf:BaseUrl` + `/pdf` y su `ApiKey`.
   - `ARejectionIsAnUpstreamFailureWithTheLabelCode`: 400 → `UpstreamServiceException` con `wms.label.render_failed`.
   RED: no compila (el constructor de `WmsPdfGateway` todavía pide `HttpClient`). Cambio: `WmsPdfGateway` delega; registro en
   `QepServiceCollectionExtensions` del cliente nombrado (`ConfigureClient`, `CreatePrimaryHandler`, `RemoveAllLoggers`) y de
   `IQCodePdfClient`; `IWmsPdfGateway` sin fábrica. Corre `MultiReplicaInventoryTests` (ArchitectureTests, sin contenedores) y,
   si pide una fila para `QCodePdfClient` o el gateway, la agrega con su evidencia. GREEN: las dos clases filtradas.
   Commit `refactor: wms labels through the shared qcode-pdf client`.

Revisión del bloque A (una, de solo lectura) antes del bloque B.

### Bloque B — los adaptadores de los módulos (un implementador)

3. **Quotations (criterios 1, 5, 7).**
   - En `QCodePdfRendererTests`, `NewRenderer` construye `new QCodePdfRenderer(new QCodePdfClient(factory, logger), options)`;
     las tres pruebas de error afirman `UpstreamServiceException` con `quotation.pdf.render_failed` (mismo mensaje sin cuerpo ni
     host); las de forma del request no cambian sus afirmaciones. Prueba nueva `AnEmptyPdfIsAnUpstreamFailure` (hoy devuelve 0
     bytes: RED de comportamiento además del de compilación).
   - `QuotationTemplateTests.CapturedRequestAsync` con la misma construcción.
   - `SendQuotationHandlerTests.APdfServiceFailureKeepsItsCodeAndIsRecorded` y
     `SendOrderHandlerTests.APdfServiceFailureKeepsItsCode`: el doble de renderer lanza
     `UpstreamServiceException("quotation.pdf.render_failed", "qcode-pdf responded 503.")` → el handler relanza esa misma
     excepción (no `quotation.send.failed` / `order.send.failed`), y en la cotización la falla queda registrada con la etapa
     del PDF, como hoy. RED: hoy sale `QuotationsDomainException` `quotation.send.failed` / `order.send.failed`.
   Cambio: `QCodePdfRenderer` delega (destino de `Quotations:Pdf`, 30 s, el código), `AddPdfRenderer` sin `new HttpClient`, y
   `SendQuotation.cs` / `SendOrder.cs` dejan pasar `UpstreamServiceException`. GREEN: las clases filtradas. Commit
   `refactor: quotations pdf through the shared qcode-pdf client`.
4. **Support y Purchases (criterios 1, 7).** `SupportPdfRendererTests` (nuevo, Support.UnitTests):
   `TheFormalReplyGoesToTheSupportTargetWithTheLogoAsAnAsset` (URL y clave de `Support:Pdf`, `filename` de
   `SupportReplyDocument.FileNameFor`, `assets.<logo>` en base64, `data.ticketNumber`) y
   `ARejectionIsAnUpstreamFailureWithTheReplyCode` (`support.reply.document_render_failed`). `PurchaseOrderPdfRendererTests`
   (nuevo, Purchases.UnitTests): `ThePurchaseOrderGoesToThePurchasesTarget` (URL y clave de `Purchases:Pdf`,
   `filename = <número>.pdf`, sin `assets`, `data.number`) y `ARejectionIsAnUpstreamFailureWithThePurchasesCode`. RED: no
   compila (constructores con `HttpClient`). Cambio: los dos adaptadores delegan; registros sin `new HttpClient` (el tope sale
   de `TimeoutSeconds`); comentarios de `ISupportFormalReplyRenderer` y `SupportFormalReplies`; `RecordingSupportFormalReplyRenderer.Fail`
   lanza `UpstreamServiceException`. Actualiza la evidencia de las tres filas de `MultiReplicaInventory.InterfaceFactories`
   (línea real del registro, «sin estado: delega en IQCodePdfClient») y corre `MultiReplicaInventoryTests`. GREEN: las clases
   filtradas más `MultiReplicaInventoryTests`. Commit `refactor: support and purchases pdf through the shared qcode-pdf client`.

Revisión del bloque B (una, de solo lectura).

### Bloque C — contrato HTTP, evidencia y documentación (un implementador)

En cada prueba de este bloque el host se deriva (como `ServerErrorDetailApiTests`, fuera del pool si el harness usa
`TestHostPool`), se registra el **adaptador real** del módulo si el harness lo sustituye
(`services.RemoveAll<IQuotationPdfRenderer>(); services.AddSingleton<IQuotationPdfRenderer, QCodePdfRenderer>();` y sus
equivalentes) y se cambia sólo el handler primario del cliente nombrado:
`services.AddHttpClient(QCodePdfClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler)`. Ninguna prueba sale a
la red.

5. **Quotations por HTTP (criterios 2, 3, 4, 5).**
   - `QuotationPdfExportApiTests.AQCodePdfRejectionIs502RenderFailedWithoutTheCompilerText`: el handler responde 400 con
     `{"error":"Error compilando documento Typst","details":"<nombre del cliente de seed>"}`; `POST
     /api/v1/tenants/{tenantId}/quotations/{id}/pdf` → 502, `code = quotation.pdf.render_failed`,
     `detail = qcode-pdf responded 400.`, y el texto de la respuesta no contiene el nombre del cliente. Deja
     **`Quotations_pdf_qcode_rechaza_502.json`**. RED: hoy 422.
   - `OrderSendApiTests.AnUnreachableQCodePdfIs502RenderFailedNotSendFailed`: el handler lanza `HttpRequestException`;
     `POST /api/v1/tenants/{tenantId}/orders/{id}/send` (con el canal de WhatsApp de seed que ya arman las pruebas vecinas) →
     502 `quotation.pdf.render_failed`, `detail = qcode-pdf could not be reached.` y nada enviado por el doble de WhatsApp.
     Deja **`Pedidos_envio_qcode_caido_502.json`**. RED: hoy 422.
   Cambio: `.ProducesProblem(502)` en las cinco rutas de Quotations del criterio 4. Commit
   `test: quotations pdf failures answer 502 with evidence`.
6. **Support, Purchases y Wms por HTTP (criterios 2, 4).**
   - `SupportTicketRepliesApiTests.ARenderFailureIs502AndLeavesNothing` (la de hoy, renombrada): 502
     `support.reply.document_render_failed` y nada guardado ni enviado.
   - `SupportTicketRepliesApiTests.AQCodePdfServerErrorIs502WithTheRealRenderer`: adaptador real, handler responde 503;
     `POST /api/v1/tenants/{tenantId}/support/tickets/{id}/replies` con `formal` → 502, `detail = qcode-pdf responded 503.`,
     sin respuesta ni documento guardados. Deja **`Soporte_respuesta_formal_qcode_caido_502.json`**. RED: hoy 422.
   - `PurchaseOrderPdfApiTests.AnEmptyPdfFromQCodePdfIs502RenderFailed`: adaptador real, handler responde 200 sin bytes;
     `GET /api/v1/tenants/{tenantId}/purchases/orders/{id}/pdf` → 502 `purchases.order.pdf_render_failed`,
     `detail = qcode-pdf returned an empty document.` Deja **`Compras_pdf_qcode_vacio_502.json`**. Se espera verde antes del
     cambio de este bloque (Compras ya era 502): es la prueba de que el contrato no se movió; se anota así.
   - `LocationLabelApiTests.AQCodePdfRejectionIs502LabelRenderFailed`: gateway real, handler responde 400 con un texto de
     compilador que repite el código de la ubicación de seed; `POST /api/v1/tenants/{tenantId}/wms/warehouses/{id}/locations/labels`
     → 502 `wms.label.render_failed`, `detail = qcode-pdf responded 400.`, sin el texto. Deja
     **`Wms_etiquetas_qcode_rechaza_502.json`**. RED: hoy 422.
   Cambio: `.ProducesProblem(502)` en la ruta de Soporte y las tres de Wms. Commit `test: support, purchases and wms pdf failures answer 502 with evidence`.
7. **Documentación (criterio 10).** README y `.claude/rules/quotations-pos-catalog.md` como dice § 5. Sin prueba (texto).
   Commit `docs: qcode-pdf failures answer 502 through the shared client`.

Al final del bloque C, la clase completa de cada prueba de integración tocada corre una vez (una tras otra, nunca dos
corridas de integración a la vez). El gate lo corre la sesión que cierra la rama, no el implementador.

Cobertura de criterios: 1 → pasos 1-4; 2 → 1, 2, 5, 6; 3 → 1, 5, 6; 4 → 5, 6; 5 → 3, 5; 6 → 1, 2, 4; 7 → 1, 3, 4;
8 → 2, 3, 4 (los adaptadores leen sus mismas secciones; ningún archivo de `k8s/` en el diff); 9 → 5, 6; 10 → 7.

Evidencia esperada en `TestResults/evidencia/`: `Quotations_pdf_qcode_rechaza_502.json`, `Pedidos_envio_qcode_caido_502.json`,
`Soporte_respuesta_formal_qcode_caido_502.json`, `Compras_pdf_qcode_vacio_502.json`, `Wms_etiquetas_qcode_rechaza_502.json`.

## 7. Atajos prohibidos

- Evidencia tomada a mano (un `curl` o una captura del agente): los `.json` salen sólo de las pruebas nombradas en § 6.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness; el cuerpo de error de Typst es un literal de la
  prueba.
- Dejar alguna de las cuatro copias con su propio `HttpClient` o su propio `try/catch` de transporte «porque ya funciona».
- Que el adaptador del módulo atrape la `UpstreamServiceException` del cliente y la vuelva a lanzar como su
  `DomainException` (vuelve el 422).
- Leer el cuerpo de error de `qcode-pdf` «sólo para el log», o loguear la excepción de transporte en el mensaje al cliente.
- Agregar reintentos, Polly o `Microsoft.Extensions.Http.Resilience` (decidido en § 2).
- Cambiar los códigos de error de los módulos o crear uno común (`pdf.unavailable`).
- Mover las secciones de configuración o tocar `k8s/`.
- Probar el 502 con un doble del renderer que lanza la excepción ya armada y llamarlo evidencia: las pruebas de integración de
  § 6 pasos 5 y 6 usan el adaptador real y el cliente real; sólo el handler primario es falso.
- Afirmar en una prueba cuántas veces se llamó a algo interno; lo único que se cuenta es la llamada al borde (el handler).
- `catch` vacío, `#pragma` o casts para que compile la migración de constructores.
- Editar `.cs` con `Set-Content` / `Out-File` de PowerShell 5.1.

## 8. Lo que queda al criterio del implementador

- Nombres internos y forma exacta de los records del puerto (por ejemplo `Assets` opcional o una fábrica estática
  `QCodePdfTarget.FromSeconds`), mientras transporten lo de § 2.
- Dónde vive la constante del código `quotation.pdf.render_failed` (hoy es un literal en `QCodePdfRenderer.cs:83` y `:96`):
  una constante en el adaptador o en Quotations.Domain, siguiendo lo que ya haga el módulo con códigos parecidos.
- Si `QCodePdfStub.cs` se enlaza a los proyectos de pruebas unitarias con la propiedad `UsesQCodePdfStub` o si cada proyecto
  tiene su handler pequeño; lo que no vale es copiar el cliente en las pruebas.
- Cómo derivar el host en cada harness (fábrica propia fuera del pool o `WithWebHostBuilder`), siguiendo lo que ya hagan las
  pruebas vecinas del mismo proyecto.
- El texto de los comentarios y de los mensajes de log, en tuteo y sin datos del documento.
- Si `MultiReplicaInventoryTests` no pide fila para `QCodePdfClient`, no se agrega.

## Contrato que cambia / registro de cierre

Para el comentario de cierre de la tarjeta y para el owner en «Code Review»:

| Módulo | Rutas | Código | Antes | Después |
|---|---|---|---|---|
| Quotations | `POST /quotations/{id}/pdf`, `POST /orders/{id}/pdf`, `POST /quotations/{id}/send`, `POST /quotations/{id}/mark-sent`, `POST /orders/{id}/send` | `quotation.pdf.render_failed` | 422 | **502** |
| Support | `POST /support/tickets/{id}/replies` (formal, falla de `qcode-pdf`) | `support.reply.document_render_failed` | 422 | **502** |
| Support | misma ruta, falla del bucket privado | `support.reply.document_render_failed` | 422 | 422 (sin cambio) |
| Wms | `POST /wms/warehouses/{id}/locations/labels`, `POST /wms/handling-units/labels`, `POST /wms/receipts/{id}/handling-units/labels` | `wms.label.render_failed` | 422 | **502** |
| Purchases | `GET /purchases/orders/{id}/pdf` | `purchases.order.pdf_render_failed` | 502 | 502 (sin cambio) |

Además: Quotations y Wms ahora rechazan un PDF vacío (antes devolvían 0 bytes como éxito); en el envío de cotización y de
pedido la falla del PDF ya no puede quedar tapada por `quotation.send.failed` / `order.send.failed`.

Decisiones tomadas por delegación del owner (registradas, sin bloquear):

- **D-1.** 502 con `UpstreamServiceException` para toda falla de `qcode-pdf` (§ 2, «Mantener 422»).
- **D-2.** Se conservan los códigos de cada módulo; no hay código común (§ 2).
- **D-3.** El cuerpo de error de Typst no va al log, al contrario de lo que proponía la tarjeta: regla del repo por datos
  personales (§ 2). Las afirmaciones de la tarjeta «Quotations y Wms devuelven el cuerpo de Typst» y «QCodePdfRenderer.cs:61 no
  captura red ni timeout» ya no son ciertas en `develop` (tabla de § 1).
- **D-4.** Sin reintentos automáticos (§ 2).
- **D-5.** Timeout por llamada con el tope de cada módulo; cliente nombrado sin redirecciones ni loggers (§ 2).
- **D-6.** La falla del bucket privado de Soporte sigue en 422 con el mismo código: es otro borde (R2), fuera de esta tarjeta.
  Recomendación al owner: tarjeta aparte para decidir si también es 502, porque hoy el mismo código sale con dos status.

Avisos esperados de `.\scripts\test-feature.ps1`:

- «Requiere autorización del owner: cambió una prueba de arquitectura:
  tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs»: sólo la evidencia de tres filas de
  `InterfaceFactories` (y, si el escaneo lo pide, una fila para `QCodePdfClient`). Ninguna regla de capas se afloja.
- Aviso de cambio transversal (`src/BuildingBlocks`, `src/Bootstrapper`): el gate amplía la selección; es esperado.
- No se espera «referencia nueva entre módulos»: ningún `.csproj` de módulo gana una referencia a otro módulo (Quotations,
  Support y Purchases Infrastructure ya referencian `BuildingBlocks.Application` y `BuildingBlocks.Infrastructure`; Wms no se
  toca). `BuildingBlocks.Infrastructure` gana una `FrameworkReference` a `Microsoft.AspNetCore.App`, que no es referencia entre
  módulos.

Trabajo para el otro repo (lo crea la sesión que cierra, con `qcode-dev-ai:entregar-al-otro-repo`): tarjeta `[frontend]`
para revisar las pantallas que reciben estos códigos con 502 en vez de 422. Hoy el frontend traduce por código
(`support.api.ts:1962`, `wms-errors.ts:24`), así que el texto no debería cambiar, pero sus pruebas simulan 422
(`support.api.test.ts:1990`, `use-download-location-labels.test.tsx:69`, `routes/_authenticated/wms/warehouses/$warehouseId.test.tsx:581`)
y `quotation.pdf.render_failed` / `purchases.order.pdf_render_failed` no tienen texto propio.
