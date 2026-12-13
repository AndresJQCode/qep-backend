# Exportaciones encoladas de cotizaciones y pedidos con permiso de Storage

Tarjeta: Trello <https://trello.com/c/bderHqpC>, `[backend] ExportFileStorage (cotizaciones y pedidos): mismo hueco de URL
prefirmada de 24 h`. Origen: el resto de la tarjeta T8vJLaml (spec
`docs/superpowers/specs/2026-12-12-export-storage-permissions-design.md`, merge `587c30d0c`), que es el patrón.
Rama: `fix/export-file-storage-permissions`. Plan cerrado: el implementador lo sigue al pie de la letra.

## 1. Qué y por qué

Copia literal del pedido (tarjeta bderHqpC):

> Las exportaciones encoladas de cotizaciones y pedidos (src/Bootstrapper/ExportFileStorage.cs y su evento) siguen
> entregando una URL prefirmada de 24 h sin pasar por los permisos de Storage, como hacían clientes, productos,
> proveedores y WMS antes de esa tarjeta. Sin sesión, quien reciba el enlace descarga el archivo. Quedó aparte porque el
> permiso depende del tipo de export y el job corre sin contexto de ejecución; hay que decidir cómo se resuelve el
> permiso del dueño. Aplicar el patrón de ServerExportFileStore (tipos de dueño nuevos en FileOwnerType/FileOwnerModules,
> fileId en el evento, enlace a /exports/{fileId} de la SPA; la ruta SPA la cubre la tarjeta [frontend] hermana
> https://trello.com/c/iocvTa5Z). Revisar también los comentarios «Calcado de CustomerExportStorage» de
> ExportFileStorage.cs, que ya son falsos. Decisiones que pueden salir: qué permiso exige cada tipo de export de
> Quotations/Orders.

Criterios de aceptación:

1. **Sin URL prefirmada reenviable.** Exportar cotizaciones (`POST /api/v1/tenants/{tenantId}/quotations/export`) o
   pedidos (`POST /api/v1/tenants/{tenantId}/orders/export`) deja el Excel en el bucket privado bajo `exports/` y lo
   registra como `FileResource` `Available` con dueño `QuotationExport` u `OrderExport`. Ni el evento
   `quotations.export-ready.v1`, ni el correo, ni el aviso de la campana llevan una URL prefirmada.
2. **Enlace a la SPA.** El evento lleva `fileId`; el correo y la campana llevan
   `{Notifications:AppBaseUrl}/exports/{fileId}?tenantId={tenantId}` (`AccountLinks.ExportDownload`, vía
   `ExportReadyLink`), y la campana guarda además el `fileId`.
3. **Descarga con permiso.** `POST /api/v1/tenants/{tenantId}/files/{fileId}/download-url` exige `storage.file.read` más
   `quotations.quotation.read` (cotizaciones) o `quotations.order.read` (pedidos), con el módulo `quotations` u `orders`
   encendido; pasadas 24 h responde `422 storage.file.expired`. Sin el permiso del módulo: `403 authorization.denied`, y
   `GET /files` no lo lista.
4. **El `202` no cambia** (ver sección 2: el archivo todavía no existe cuando se responde; desviación del patrón,
   registrada).
5. **Comentarios corregidos:** los «Calcado de CustomerExportStorage» de `ExportFileStorage.cs` y todo comentario que
   diga que Quotations manda URL prefirmada (`ExportReadyLink`, `ExportsInAppConsumer`, `QuotationsExportReadyDeliveryWorker`,
   `IExportFileStorage`, `IExportJobProcessor`, README).
6. **Pruebas** que cubren lo anterior, con RED y GREEN literales.

Prototipo: ninguno.
Necesidad: ninguna (tarjeta técnica).
Evidencia: API

## 2. Diseño

### Lo que dice el código (manda sobre la tarjeta)

- **El permiso no hace falta en el job.** El job no decide quién descarga: sólo registra el archivo con su tipo de dueño.
  El permiso se evalúa al descargar, en Storage, con la sesión de quien abre el enlace
  (`FileOwnerPermissionGuard.EnsureCallerMayAccess` y `FileOwnerModuleGuard`, `FileOwnerModules.cs`). El tipo de dueño
  sale de `ExportJob.Kind` (`ExportJobKind.Quotations` / `Orders`), así que «el job corre sin `IExecutionContext`» no
  bloquea nada. `ServerExportFileStore` tampoco lo necesita: depende de `IObjectStorage`, `IFileResourceRepository`,
  `IStorageUnitOfWork` e `IClock`, y `StorageDbContext` no lee contexto de ejecución.
- **El permiso de pedidos es `quotations.order.read`, no `orders.order.read`** (el spec de origen lo nombró mal):
  `OrdersPermissions.OrderRead` en `src/Modules/Quotations/Modules.Quotations.Application/OrdersPermissions.cs`.
- **El patrón del `202` no aplica tal cual.** Clientes, productos, proveedores y saldos arman el Excel dentro del request
  y por eso su `202` lleva el `fileId` de un archivo que ya existe. Aquí el `202` sale al encolar
  (`ExportQuotationsHandler`, `ExportOrdersHandler`) y el archivo lo arma `ExportJobWorker` después: no hay `fileId` que
  devolver, y un id anticipado respondería `404` en `download-url` hasta que el job termine. El `202`
  (`ExportJobAcceptedResponse(JobId, RequestedAt)`) no cambia; su comentario D5 («ni enlace porque el canal de entrega es
  el correo») sigue siendo cierto.
- **`Storage:ExportUrlHours` queda sin consumidor.** Hoy sólo lo lee `ExportFileStorage`. Se retira (paso 2.2) para no
  dejar una opción muerta que el README sigue describiendo.

### Decisiones de permiso por tipo de export

Regla del patrón, verificada en el código: el permiso extra del archivo es **el mismo que exige el endpoint que pidió la
exportación** (`customers/export` → `CustomersPermissions.CustomerRead`, `suppliers/export` → `SuppliersPermissions.Read`,
`wms/stock/export` → `WmsPermissions.StockExport`, y así quedaron en `RequiredPermissionByOwnerType`).

| Tipo de dueño | Módulo (`TenantModuleKeys`) | Permiso extra | Motivo |
| --- | --- | --- | --- |
| `QuotationExport = 19` | `Quotations` | `quotations.quotation.read` | `QuotationEndpoints.cs:28-29`: `/quotations/export` exige `QuotationsPermissions.QuotationRead` («son los mismos datos» que el listado) |
| `OrderExport = 20` | `Orders` | `quotations.order.read` | `OrderEndpoints.cs:49-50`: `/orders/export` exige `OrdersPermissions.OrderRead` |

No se crea ningún permiso. Las plantillas sembradas con esos permisos (`admin`, `Advisor`, y `Billing` sólo con
`OrderRead`, en `QepServiceCollectionExtensions.cs`) ya traen `storage.file.read`. Los nombres caben en
`character varying(20)` (`QuotationExport` tiene 15): **sin migración**.

### Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón del repo |
| --- | --- | --- |
| `FileOwnerType.QuotationExport = 19`, `OrderExport = 20` | `Modules.Storage.Domain` (`FileResourceEnums.cs`) | Tipo de dueño por nombre, como `CustomerExport`; entran en `ServerGeneratedFiles.OwnerTypes` (`POST /files` → `422 storage.file.owner_type_invalid`; `EnsureNotExpired` → `422 storage.file.expired` a las 24 h, que ya usa `ServerGeneratedFiles.Includes`) |
| `FileOwnerModules.ByOwnerType` y `RequiredPermissionByOwnerType` | `Modules.Storage.Application` | Literales de la tabla de arriba, amarrados por prueba a las constantes de Quotations (precedente `CustomerExportDownloadTests.StorageRequiresTheCustomersReadPermissionByItsLiteral`) |
| Puerto `IExportFileStorage.UploadAsync(Guid tenantId, Guid fileId, ExportJobKind kind, string fileName, string filePath, CancellationToken)` → `ExportFileUpload(DateTimeOffset ExpiresAt)` | `Modules.Quotations.Application` | Puerto en Application, adaptador en Bootstrapper (Quotations no referencia Storage: `QuotationsLayerTests`) |
| `ExportFileStorage` (adaptador) | `Bootstrapper` | Adaptador fino que lee el temporal y delega en `ServerExportFileStore.StoreAsync`, como `CustomerExportStorage`; mapea `kind` → (`QuotationExport`, carpeta `quotations`) u (`OrderExport`, carpeta `orders`) |
| `QuotationsExportProcessor` y `OrdersExportProcessor` | `Modules.Quotations.Application` | Como `ExportStockHandler`/`ExportCustomersHandler`: `var fileId = Guid.CreateVersion7();` antes de subir, lo pasan al puerto y lo devuelven en `ExportJobResult` |
| `ExportJobResult(string FileName, int RowCount, Guid FileId, DateTimeOffset ExpiresAt)` | `Modules.Quotations.Application` | `FileId` reemplaza a `DownloadUrl`, en la misma posición |
| `ExportJobEventPublisher.PublishReady` | `Modules.Quotations.Infrastructure.Persistence` | Outbox del módulo; payload con `Guid fileId` en lugar de `string downloadUrl`, misma posición; nombre de evento sin cambio |
| `QuotationsExportReadyDeliveryWorker` | `Modules.Notifications.Infrastructure.Messaging` | Constructor con `IOptions<NotificationsOptions>` (como `ExportReadyDeliveryWorker`); el enlace sale de `ExportReadyLink.Resolve`. No se vuelve subclase de `ExportReadyDeliveryWorker`: su plantilla necesita `kind` e idioma, que la base no tiene |
| `ExportsInAppConsumer` | `Modules.Notifications.Infrastructure.InApp` | Ya resuelve el enlace y el `fileId` por `ExportReadyLink` para cualquier evento; sólo cambia el comentario |

Flujo nuevo: `POST /…/export` encola el job (sin cambio) → `ExportJobRunner` despacha al procesador → el procesador arma
el Excel, genera `fileId`, y `ExportFileStorage` → `ServerExportFileStore` lo sube a
`exports/tenants/{tenantId:N}/{quotations|orders}/{fileId:N}.xlsx` y registra el `FileResource` (guardado con la unidad
de trabajo de Storage, antes del evento) → el runner completa el job y publica `quotations.export-ready.v1` con
`fileId` → Notifications manda el correo con el enlace a la SPA → la SPA (tarjeta iocvTa5Z) pide `download-url` con la
sesión. `ExpiresAt` pasa a ser `ahora + FileResource.ExportDownloadWindow` (24 h).

**Reintentos (D9 cambia).** Hoy la clave lleva el id del job y un reintento pisa el mismo objeto. Con `FileResource`, el id
del archivo no puede repetirse: si el guardado del runner falla después de que Storage guardó la fila, el reintento
chocaría con la PK y el job terminaría en `Failed`. Por eso cada intento genera su propio `fileId`, igual que el patrón.
Un intento cuyo guardado falla deja una fila `Available` sin correo que vence a las 24 h y un objeto que borra la regla
`expire-exports` del bucket: el mismo residual aceptado en `ServerExportFileStore` («una fila sin correo vence sola; nunca
un correo con un archivo que no se puede descargar»).

### Contratos que cambian (se registran; no piden aprobación)

- **Outbox `quotations.export-ready.v1`:** `downloadUrl` (string) se cambia por `fileId` (guid). Mismo nombre de evento:
  el único consumidor es Notifications, y `ExportReadyLink` sigue entregando los mensajes viejos con `downloadUrl`.
- **HTTP, Storage:** `POST /files/{fileId}/download-url`, `GET /files` y las rutas por id aceptan `QuotationExport` y
  `OrderExport`, con el permiso extra (`403 authorization.denied`), el módulo (`403 tenancy.module_not_enabled`) y el
  vencimiento (`422 storage.file.expired`). `POST /files` con esos tipos: `422 storage.file.owner_type_invalid`.
- **HTTP, export de cotizaciones y pedidos:** sin cambio (ver «Lo que dice el código»; desviación del patrón registrada).
- **Correo:** el enlace pasa de URL prefirmada a `{AppBaseUrl}/exports/{fileId}?tenantId={tenantId}`. Exige sesión y la
  ruta de la tarjeta `[frontend]` iocvTa5Z (la misma que ya piden los otros cuatro exports). Asunto y textos, iguales.
- **Campana (kind `ExportReady`):** para cotizaciones y pedidos, `downloadUrl` trae el enlace a la SPA y `fileId` deja de
  ser `null`.
- **Clave del objeto:** de `exports/tenants/{t}/jobs/{jobId}.xlsx` a `exports/tenants/{t}/{quotations|orders}/{fileId}.xlsx`.
  Sigue bajo `exports/` (regla de lifecycle).
- **Comportamiento:** un rol personalizado con `quotations.quotation.read` u `quotations.order.read` pero sin
  `storage.file.read` deja de poder bajar su export. Y quien pidió el export y ya no es miembro activo recibe el correo
  (decisión del owner en `.claude/rules/tenancy-y-servicios.md`: «el runner de exportaciones puede mandarle el Excel a un
  miembro ya quitado») pero ya no puede descargar: es consecuencia directa del criterio 1, no una regla nueva.
- **Configuración:** se retira `Storage:ExportUrlHours` (paso 2.2). Un valor que siga en el entorno de despliegue se
  ignora (el binder no falla por claves de más).
- **Despliegue:** backend y frontend juntos, igual que el spec de origen.

### Lo que no cambia

Migraciones: ninguna (no hay `CHECK` sobre `owner_type`; `export_jobs` no gana columnas). `tests/ArchitectureTests`: no
se toca (Bootstrapper ya referencia Quotations y Storage). `ExportJobAcceptedResponse`, nombres de evento, `TemplateRef`,
asuntos y textos del correo, nombres de archivo, auditoría (`quotation.quotation.exported` / `quotation.order.exported`)
y `quotations.export-failed.v1`: sin cambio. Si `.\scripts\test-feature.ps1` avisa «Requiere autorización del owner»,
se registra en el comentario de cierre.

### Alternativas descartadas

- **`fileId` = id del job:** conserva D9 pero rompe el reintento (PK duplicada en `storage.file_resources` → `Failed`) o
  obliga a un método nuevo en el dominio de Storage para reescribir tamaño y hash de una fila. Más superficie que el
  residual de 24 h que el patrón ya acepta.
- **Agregar `fileId` al `202`:** el archivo no existe al responder; el id daría `404` hasta el fin del job y empujaría a la
  pantalla a sondear Storage.
- **Resolver el permiso en el job o guardar el `subjectId` como dueño:** el permiso es de quien descarga, no de quien
  pidió; Storage ya lo evalúa con la sesión.
- **Un solo tipo de dueño `QuotationsExport` para los dos:** obligaría a elegir un permiso para ambos y dejaría a
  `Billing` (pedidos sí, cotizaciones no, decisión del owner 2026-10-01) sin sus pedidos o con las cotizaciones.
- **Volver `QuotationsExportReadyDeliveryWorker` subclase de `ExportReadyDeliveryWorker`:** su plantilla recibe `kind` e
  idioma; cambiar la base para él amplía el cambio sin quitar duplicación real.
- **Dejar `Storage:ExportUrlHours` sin consumidor:** opción muerta que el README sigue explicando.

## 3. Código a imitar

| Pieza nueva o cambiada | Archivo a imitar |
| --- | --- |
| Tipos de dueño y mapas | `src/Modules/Storage/Modules.Storage.Domain/FileResourceEnums.cs` (`CustomerExport`…`SupplierExport`) y `src/Modules/Storage/Modules.Storage.Application/FileOwnerModules.cs` |
| Adaptador `ExportFileStorage` | `src/Bootstrapper/CustomerExportStorage.cs` (delegación en `ServerExportFileStore`) |
| `fileId` generado antes de subir | `src/Modules/Wms/Modules.Wms.Application/Inventory/ExportStock.cs` y `src/Modules/Customers/Modules.Customers.Application/ExportCustomers.cs` |
| Payload con `fileId` | `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerExportEventPublisher.cs` |
| Worker con `IOptions<NotificationsOptions>` y `ExportReadyLink` | `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/ExportReadyDeliveryWorker.cs` (`ParsePayload`) |
| Pruebas de descarga por Storage | `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerExportDownloadTests.cs` |
| Correr el job y leer el outbox en Quotations | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationExportApiTests.cs` (`TheWorkerTurnsTheRequestIntoTheWorkbookTheEventAndTheEmail`, `RunExportJobAsync`, `OutboxMessagesAsync`) |
| Sembrar pedidos | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderExportApiTests.cs` (`CreateOrderAsync`, privado hoy: se mueve al harness) |
| Evidencia de API | `ApiEvidence.WriteAsync` en `CustomerExportDownloadTests` (`tests/Shared/ApiEvidence.cs`, ya enlazado para `*.IntegrationTests`) |
| Enlace a la SPA en una prueba de Notifications | `DeliveryWorkersCharacterizationTests.EachExportEmailLinksToTheAppAndNotToTheBucket` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (permisos y módulos verificados arriba); el `Up`
  nunca borra datos (aquí no hay migración); commits con `Session:` y `Co-Authored-By:`; no imprimir secretos.
- `CLAUDE.md` § Convenciones del backend: BFF (el motivo de no cambiar el `202` va en el comentario de
  `ExportJobAcceptedResponse`); aislamiento de tenant (403, y el 404 de otro tenant que ya da Storage); auditoría y outbox
  en la misma transacción (el runner no cambia ese orden); sin permisos nuevos.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición, nunca con `Set-Content`; `git diff --cached`
  sin mojibake; `dotnet build` sin pipe; `Api.exe` o la API del debugger bloquean las pruebas de integración.
- `CLAUDE.md` § Verificación y CLAUDE.md del workspace («Presupuesto de pruebas»): el implementador no corre el gate;
  integración filtrada por nombre; nunca dos corridas de integración a la vez; RED de compilación sin contenedores; en
  Windows `-e DOCKER_HOST=npipe://./pipe/kiri`; pruebas en primer plano.
- `.claude/rules/storage-r2.md` (carga con `src/Bootstrapper/*ExportStorage.cs`; `ExportFileStorage.cs` no calza el glob,
  léela igual): URL en un `href` con `WebUtility.HtmlEncode`, cruda en texto plano (la plantilla ya lo hace con el enlace
  nuevo); `AbsoluteUri` deja de aplicar en `ExportFileStorage` porque ya no firma.
- `.claude/rules/quotations-pos-catalog.md`: `OrdersExportProcessor` no lee el formato del tenant (D-R8): no se toca su
  armado de filas, sólo la subida.
- `.claude/rules/tenancy-y-servicios.md`: el glosario de España (`QuotationsExportKindText`, `QuotationsExportProcessor`)
  no cambia; la decisión «el runner puede mandarle el Excel a un miembro ya quitado» se registra en la sección 2.
- `.claude/rules/pruebas-y-entorno-local.md`: hosts compartidos (`SharedQuotationsHost`) y `OutboxBaseline`; el bucket
  de Quotations es `QepApiFactory.ObjectStorage` del harness propio (no `Qep.Testing.InMemoryObjectStorage`).
- `.claude/rules/sql-entre-modulos.md`: no aplica: la fila de Storage se guarda por su repositorio, no por SQL crudo.
- `.claude/rules/infra-valkey-sesiones.md`: no aplica (no hay caché de permisos nueva; Storage usa el `IExecutionContext`
  de siempre).
- `docs/estado.md` y su registro: no se tocan en la rama.

## 5. Archivos

### Bloque 1: Storage, Quotations y Bootstrapper

- `src/Modules/Storage/Modules.Storage.Domain/FileResourceEnums.cs` (modificar): `QuotationExport = 19`, `OrderExport = 20`
  con su comentario; los dos en `ServerGeneratedFiles.OwnerTypes`; el `summary` de `ServerGeneratedFiles` los nombra.
- `src/Modules/Storage/Modules.Storage.Application/FileOwnerModules.cs` (modificar): los dos en `ByOwnerType` y en
  `RequiredPermissionByOwnerType`; el comentario nombra cotizaciones y pedidos.
- `src/Modules/Quotations/Modules.Quotations.Application/IExportFileStorage.cs` (modificar): firma nueva del puerto y
  `ExportFileUpload(DateTimeOffset ExpiresAt)`; comentarios sin «firma su enlace».
- `src/Modules/Quotations/Modules.Quotations.Application/IExportJobProcessor.cs` (modificar): `ExportJobResult` con
  `Guid FileId` en lugar de `string DownloadUrl`.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationsExportProcessor.cs` y `OrdersExportProcessor.cs`
  (modificar): generan `fileId`, lo pasan con `Kind` al puerto y lo devuelven.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/ExportJobEventPublisher.cs` (modificar): payload con
  `fileId`.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationsDtos.cs` (modificar): sólo el comentario de
  `ExportJobAcceptedResponse` (por qué no lleva `fileId`).
- `src/Bootstrapper/ExportFileStorage.cs` (modificar): delega en `ServerExportFileStore`; sin `IOptions<StorageOptions>`,
  `IClock` ni firma; comentario de clase nuevo.
- `src/Bootstrapper/ServerExportFileStore.cs` (modificar): sólo el `summary` (suma cotizaciones y pedidos).
- `tests/Modules/Storage/Modules.Storage.UnitTests/FileOwnerModulesTests.cs` (modificar): casos del paso 1.1.
- `tests/Modules/Storage/Modules.Storage.UnitTests/ServerGeneratedExportExpiryTests.cs` (modificar): dos `InlineData`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsExportProcessorTests.cs` y `OrdersExportProcessorTests.cs`
  (modificar): el resultado y la subida con `fileId` y `kind`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ExportTestDoubles.cs` (modificar): `RecordingExportFileStorage`
  (graba `FileId` y `Kind`) y `StubExportJobProcessor` con la firma nueva.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ExportJobRunnerTests.cs` (modificar): la aserción de
  `result.DownloadUrl` pasa a `FileId`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ExportFileStorageTests.cs` (reescribir): el adaptador real
  registra el `FileResource` del tipo y la carpeta que tocan.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsExportDownloadTests.cs` (crear): descarga por
  Storage de cotizaciones y pedidos, y payload del evento.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs` (modificar): helper
  `ExportedFileKeyAsync(factory, jobId)`, y reciben, movidos sin cambios desde las clases que hoy los tienen privados,
  `CreateOrderAsync` (de `OrderExportApiTests.cs:1012`) y `CurrentRange()` (`OrderExportApiTests.cs:467` y
  `QuotationExportApiTests.cs:375`, si son iguales; si difieren, se mueve el de cada clase con nombre propio).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ExportTestProcessors.cs`,
  `ExportJobRunnerIntegrationTests.cs`, `QuotationExportApiTests.cs`, `OrderExportApiTests.cs`,
  `ProjectOrdersApiTests.cs`, `ProjectQuotationsApiTests.cs`, `QuotationProductSnapshotApiTests.cs` (modificar): leen la
  clave con `ExportedFileKeyAsync` en vez de `jobs/{jobId}`, y el payload con `fileId`; lo que afirman no cambia.

### Bloque 2: Notifications, configuración y documentación

- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/QuotationsExportReadyDeliveryWorker.cs`
  (modificar): `IOptions<NotificationsOptions>` y `ExportReadyLink.Resolve`; comentario de clase.
- `src/Modules/Notifications/Modules.Notifications.Application/ExportReadyLink.cs` (modificar): comentario sin «y los de
  Quotations».
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/ExportsInAppConsumer.cs` (modificar): comentario
  de `ReadyData`.
- `src/Modules/Notifications/Modules.Notifications.Application/QuotationsExportReadyEmailTemplate.cs` (modificar): sólo el
  comentario que habla de la firma de R2.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/DeliveryWorkersCharacterizationTests.cs`
  (modificar): payload de Quotations con `fileId`, `InlineData` de Quotations en el enlace a la SPA y prueba de mensaje
  viejo.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppExportsTests.cs` (modificar): prueba nueva de la
  campana de Quotations.
- `src/Modules/Storage/Modules.Storage.Infrastructure/StorageOptions.cs`, `StorageOptionsValidator.cs`,
  `src/Api/appsettings.json`, `src/Api/appsettings.example.json` (modificar): se retira `ExportUrlHours`.
- `tests/Modules/Storage/Modules.Storage.UnitTests/StorageOptionsValidatorTests.cs` (modificar): se borra
  `ExportUrlHoursOutOfRangeFails`.
- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationFileLookup.cs` y
  `src/Modules/Quotations/Modules.Quotations.Infrastructure/QuotationsOptions.cs` (modificar): sus comentarios dejan de
  comparar con `ExportUrlHours`.
- `README.md` (modificar): fila de `Storage:ExportUrlHours` (línea ~139, se quita), tabla «Archivos que piden un permiso
  extra» (dos filas), § «Reportes exportados (`exports/`)» (los seis exports registran `FileResource`; ya no hay camino
  aparte ni «Pendiente») y el párrafo de `--expire-days` (cubre `FileResource.ExportDownloadWindow`, 24 h).
- Cualquier otra prueba que deje de compilar o de pasar sólo por la firma o la clave nueva (por ejemplo
  `ExportEmailLanguageTests.cs`) se ajusta sin cambiar lo que afirma.

## 6. Pasos

Commits: uno por paso, convencional en inglés, con las líneas `Session:` y `Co-Authored-By:` que pase quien lanza al
implementador. Integración siempre filtrada (`--filter "FullyQualifiedName~<Prueba>"`) con
`-e DOCKER_HOST=npipe://./pipe/kiri`; la clase completa sólo al final de cada bloque, una a la vez.

Evidencia (`TestResults/evidencia/`, con `ApiEvidence.WriteAsync`, datos de seed del harness; contrato de
`qcode-dev-ai/docs/evidencia.md`):

| Archivo | Prueba que lo deja |
| --- | --- |
| `Exportacion_cotizaciones_descarga_por_storage_200.json` | `QuotationsExportDownloadTests.TheQuotationsExportIsDownloadableThroughStorageWithTheQuotationReadPermission` |
| `Exportacion_cotizaciones_sin_permiso_403.json` | `QuotationsExportDownloadTests.ACallerWithoutQuotationReadCannotDownloadTheQuotationsExport` |
| `Exportacion_pedidos_descarga_por_storage_200.json` | `QuotationsExportDownloadTests.TheOrdersExportIsDownloadableThroughStorageWithTheOrderReadPermission` |

### Bloque 1: el archivo queda en Storage (criterios 1, 3, 4 y parte de 5)

**Paso 1.1. Tipos de dueño y permisos en Storage.**
Pruebas primero (RED: no compila, `FileOwnerType.QuotationExport` no existe; evidencia: salida del build):

- `FileOwnerModulesTests`:
  - Nueva `QuotationAndOrderExportsBelongToTheirModules`: `ModuleOf(QuotationExport)` es `TenantModuleKeys.Quotations` y
    `ModuleOf(OrderExport)` es `TenantModuleKeys.Orders`.
  - `OnlyTheServerGeneratedExportsRequireAnExtraPermission`: `RequiredPermissionOf(QuotationExport)` es
    `"quotations.quotation.read"` y `RequiredPermissionOf(OrderExport)` es `"quotations.order.read"`; la lista `exports`
    suma `QuotationExport, OrderExport` al final.
  - `EveryOwnerTypeIsUploadableByMembersOrDeliberatelyNot`: la lista de `ServerGeneratedFiles` suma los dos al final.
  - `SystemOwnedAndPermissionedFilesAreNotReferenceableByOtherModules`: la lista no cambia.
  - `OwnerTypesDisabledInListsTheOnesWhoseModuleIsOff`: con `orders` apagado se agrega `OrderExport` al final; con
    `TenantModuleSet.Empty`, `QuotationExport, OrderExport` al final.
  - `OwnerTypesDisabledInExcludesProductsWhenCatalogIsOff`: se agregan `QuotationExport, OrderExport` al final
    (`quotations` y `orders` dependen de `catalog` en `TenantModuleKey.cs`).
  - `AFileWhoseModuleIsOffIsForbidden`: `InlineData(QuotationExport, "quotations")` y `InlineData(OrderExport, "orders")`.
- `ServerGeneratedExportExpiryTests.AServerGeneratedExportExpiresAfterTwentyFourHours`: `InlineData(QuotationExport)` e
  `InlineData(OrderExport)`.

Cambio (GREEN): los dos valores del enum con el comentario («Spec 2026-12-12 (export-file-storage-permissions): el Excel
de cotizaciones / pedidos que arma `ExportJobWorker`. Lo genera el servidor (`ServerGeneratedFiles`) y se descarga por
download-url con el permiso del endpoint que lo pidió. Se persiste por nombre en character varying(20), así que no hay
migración.»), los dos en `ServerGeneratedFiles` y los mapas de `FileOwnerModules`. Corre `Modules.Storage.UnitTests`
completo.

**Paso 1.2. El puerto, los procesadores y el evento llevan `fileId`.**
Pruebas primero (RED: no compila):

- `QuotationsExportProcessorTests` (la prueba de la línea ~135 que hoy compara `RecordedUpload` y `ExportJobResult`): la
  subida grabada trae `TenantId`, `Kind == ExportJobKind.Quotations`, `FileId != Guid.Empty`, `FileId != job.Id`, el
  nombre y la ruta; el resultado es `new ExportJobResult("cotizaciones-2026-09-12-1030.xlsx", 1, <el FileId grabado>, StubExportJobProcessor.LinkExpiresAt)`.
- `OrdersExportProcessorTests` (la de la línea ~1722, que hoy afirma `storage.Upload!.JobId == job.Id`): afirma
  `Kind == ExportJobKind.Orders`, `FileId != Guid.Empty`, `FileId != job.Id`, y que `result.FileId` es el `FileId`
  grabado.
- Nueva en `QuotationsExportProcessorTests`, `EachRunUploadsANewFile`: procesar dos veces el mismo job graba dos
  `FileId` distintos (el reintento ya no pisa el archivo anterior).
- `ExportJobRunnerTests` (línea ~45): afirma `result.FileId` en vez de `DownloadUrl`.
- `ExportJobRunnerIntegrationTests` (línea ~45): el payload tiene `fileId` igual al `FileId` del procesador de prueba
  (`SucceedingExportProcessor` devuelve un guid fijo que la prueba conoce) y **no** tiene la propiedad `downloadUrl`.

Cambio (GREEN):

- `IExportFileStorage.UploadAsync(Guid tenantId, Guid fileId, ExportJobKind kind, string fileName, string filePath, CancellationToken cancellationToken)`
  → `Task<ExportFileUpload>`; `public sealed record ExportFileUpload(DateTimeOffset ExpiresAt);`. Comentario: «hasta
  cuándo Storage emite la descarga: el correo dice el vencimiento».
- `ExportJobResult(string FileName, int RowCount, Guid FileId, DateTimeOffset ExpiresAt)`; comentario: «el archivo
  registrado en Storage; el enlace lo arma Notifications».
- Procesadores: `var fileId = Guid.CreateVersion7();` justo antes de `storage.UploadAsync(job.TenantId, fileId, Kind, fileName, workbook.Complete(), …)`,
  y `new ExportJobResult(fileName, rowCount, fileId, upload.ExpiresAt)`. Comentario: un id por intento, porque la fila de
  Storage no admite repetirlo (sección 2, «Reintentos»).
- `ExportJobEventPublisher.ExportReadyPayload`: `Guid fileId` en la posición de `string downloadUrl`.
- `ExportFileStorage` (provisional para compilar; el paso 1.3 lo termina): firma nueva.
- Dobles: `RecordingExportFileStorage` graba `RecordedUpload(TenantId, FileId, Kind, FileName, FilePath)` y devuelve
  `new ExportFileUpload(StubExportJobProcessor.LinkExpiresAt)`; `StubExportJobProcessor` y `ExportTestProcessors` arman
  `ExportJobResult` con un guid.

Corre `Modules.Quotations.UnitTests` completo y, filtrada, `ExportJobRunnerIntegrationTests`.

**Paso 1.3. `ExportFileStorage` registra el `FileResource`.**
Pruebas primero:

- `ExportFileStorageTests` (reescrita; host propio con `StartDatabaseAsync()` + `new QepApiFactory(cs)` como hoy, bucket
  `factory.ObjectStorage`):
  - `[Theory]` `TheExportIsStoredAsAnAvailableFileOfItsKind` con
    `(ExportJobKind.Quotations, "QuotationExport", "quotations")` y `(ExportJobKind.Orders, "OrderExport", "orders")`:
    tras `UploadAsync(tenantId, fileId, kind, "cotizaciones-2026-09-12-1530.xlsx", path)`, el bucket tiene
    `exports/tenants/{tenantId:N}/{carpeta}/{fileId:N}.xlsx` con los bytes escritos; hay una fila en
    `storage.file_resources` con `id = fileId`, `owner_type` igual al literal y `status = 'Available'`; `ExpiresAt` está
    entre `UtcNow + 23 h` y `UtcNow + 25 h`.
  - Se borran `UploadsUnderTheExportsPrefixWithTheJobIdAndSignsForExportUrlHours` y
    `ARetryOfTheSameJobOverwritesTheSameObject` (D9 queda reemplazado; ver sección 2).
- `QuotationsExportDownloadTests` (nueva, `IClassFixture<SharedQuotationsHost>`, `factory = await sharedHost.StartTestAsync()`).
  Un helper `ExportedAsync(kind)` registra el tenant con `RegisterTenantAsync(factory, ManagerPermissions)`, siembra una
  cotización (`CreateActiveCustomerAsync` + `CreateQuotationAsync`) o un pedido (`CreateOrderAsync`, movido al harness:
  sección 5), hace `POST /api/v1/tenants/{tenantId}/{quotations|orders}/export?{CurrentRange()}`, corre `RunExportJobAsync(factory)` (debe dar
  `Completed`) y toma el `fileId` del único `quotations.export-ready.v1` de `OutboxMessagesAsync`. Casos (cliente de
  descarga con `CreateClient(factory, ownerUserId.ToString(), tenantId.ToString(), …permisos)`):
  - `TheQuotationsExportIsDownloadableThroughStorageWithTheQuotationReadPermission`: con `StoragePermissions.FileRead` y
    `QuotationsPermissions.QuotationRead`, `POST /api/v1/tenants/{tenantId}/files/{fileId}/download-url` responde `200` y
    el cuerpo contiene `{fileId:N}.xlsx`. Deja `Exportacion_cotizaciones_descarga_por_storage_200.json`.
  - `ACallerWithoutQuotationReadCannotDownloadTheQuotationsExport`: sólo con `StoragePermissions.FileRead`, `403` con
    código `authorization.denied`, y `GET /files?pageSize=100` no contiene el `fileId`. Deja
    `Exportacion_cotizaciones_sin_permiso_403.json`.
  - `TheOrdersExportIsDownloadableThroughStorageWithTheOrderReadPermission`: igual con `OrdersPermissions.OrderRead`.
    Deja `Exportacion_pedidos_descarga_por_storage_200.json`.
  - `OrderReadDoesNotOpenAQuotationsExport`: con `FileRead` y `OrderRead` (el perfil de `Billing`), el export de
    cotizaciones da `403 authorization.denied`.
  - `AnExpiredQuotationsExportIsAGracefulError`: `UPDATE storage.file_resources SET created_at = now() - interval '3 days'`
    (con `ExecuteSqlAsync`) y la descarga responde `422 storage.file.expired`.
  - `AnotherTenantCannotResolveTheQuotationsExport`: desde un segundo tenant (`RegisterTenantAsync` con `FileRead` y
    `QuotationRead`), `404`.
  - `TheReadyEventCarriesTheFileIdAndNoPresignedLink`: el payload tiene `fileId` y **no** tiene `downloadUrl`; hay una
    fila en `storage.file_resources` con ese id y `owner_type = 'QuotationExport'`.
  - `StorageRequiresTheQuotationReadPermissionByItsLiteral` y `StorageRequiresTheOrderReadPermissionByItsLiteral`:
    `Assert.Equal(QuotationsPermissions.QuotationRead, FileOwnerModules.RequiredPermissionOf(FileOwnerType.QuotationExport))`
    y lo mismo con `OrdersPermissions.OrderRead` / `OrderExport`.

RED: `ExportFileStorageTests` falla (no hay fila, la clave es `jobs/`) y las de descarga dan `404`. Evidencia: corrida
filtrada.

Cambio (GREEN):

- `ExportFileStorage(ServerExportFileStore store)`: lee el temporal con `File.ReadAllBytesAsync` (se conserva el
  comentario de por qué bytes), mapea `kind` con un `switch` (`Quotations` → `(FileOwnerType.QuotationExport, "quotations")`,
  `Orders` → `(FileOwnerType.OrderExport, "orders")`, otro → `ArgumentOutOfRangeException`) y devuelve
  `new ExportFileUpload(await store.StoreAsync(tenantId, fileId, ownerType, folder, fileName, content, cancellationToken))`.
  Comentario de clase nuevo, sin «Calcado de CustomerExportStorage», sin `ExportUrlHours` ni `AbsoluteUri`: adapta el
  puerto de Quotations a `ServerExportFileStore`; registra el `FileResource` del tipo del job; la descarga va por
  `download-url` con el permiso del endpoint que lo pidió; un id por intento.
- `QuotationsApiHarness.ExportedFileKeyAsync(WebApplicationFactory<Program> factory, Guid jobId)`: toma el
  `quotations.export-ready.v1` cuyo `CorrelationId` es `jobId.ToString("D")`, lee su `fileId` y devuelve el
  `storage_key` de `storage.file_resources` con ese id (SQL con `ExecuteSqlAsync`/`NpgsqlCommand`, como el harness ya hace).
- Las pruebas de la sección 5 que leían `exports/tenants/{t:N}/jobs/{jobId:N}.xlsx` usan
  `await ExportedFileKeyAsync(factory, accepted.JobId)`; `QuotationExportApiTests.TheWorkerTurnsTheRequestIntoTheWorkbookTheEventAndTheEmail`
  afirma `fileId` en el payload (y que no hay `downloadUrl`) en vez de la URL de `r2.test`.
- `ServerExportFileStore` (`summary`): «clientes, productos, proveedores, saldos de WMS, cotizaciones y pedidos».
- `ExportJobAcceptedResponse` (comentario): agrega que no lleva `fileId` porque el archivo lo arma el worker después; el
  correo y la campana lo traen.

Fin del bloque 1: `Modules.Storage.UnitTests` y `Modules.Quotations.UnitTests` completos; de integración, una a la vez,
las clases `ExportFileStorageTests`, `QuotationsExportDownloadTests`, `ExportJobRunnerIntegrationTests`,
`QuotationExportApiTests`, `OrderExportApiTests` (y filtradas por nombre las pruebas tocadas de
`ProjectOrdersApiTests`, `ProjectQuotationsApiTests`, `QuotationProductSnapshotApiTests`). Después,
`git status --short` en el worktree y en el checkout principal.

### Bloque 2: correo, campana, configuración y documentación (criterios 2 y 5)

**Paso 2.1. El correo y la campana de cotizaciones y pedidos llevan el enlace a la SPA.**
Pruebas primero:

- `DeliveryWorkersCharacterizationTests`:
  - `PayloadFor("quotations.export-ready.v1", …)` deja de escribir `downloadUrl` y escribe `fileId = fileId ?? Guid.CreateVersion7()`.
  - `EachExportEmailLinksToTheAppAndNotToTheBucket` suma
    `[InlineData("quotations.export-ready.v1", QuotationsExportReadyEmailTemplate.TemplateRef)]`: el `TextBody` contiene
    `$"https://qep.example/exports/{fileId:D}?tenantId={tenantId:D}"` y no contiene `X-Amz-`.
  - Nueva `ALegacyQuotationsExportMessageStillSendsItsPresignedLink`: payload de `quotations.export-ready.v1` con
    `downloadUrl = "https://r2.test/exports/cotizaciones.xlsx?X-Amz-Signature=abc"` y sin `fileId`; el correo lleva esa
    URL.
- `InAppExportsTests`, nueva `AQuotationsExportReadyStoresTheAppLinkAndTheFileId`: payload con `kind = "Orders"`,
  `fileId` y sin `downloadUrl`, con `AppBaseUrl = "https://qep.example"`; la entrada trae `exportKind = "Orders"`,
  `downloadUrl = $"https://qep.example/exports/{fileId:D}?tenantId={tenantId:D}"` y `fileId` igual al del payload.
  (Ésta pasa ya en RED por el código del spec de origen: es la red que amarra la campana; si pasa, se dice en el reporte.)
- `QuotationsExportNotificationTests.TheReadyEventDeliversOneReadyEmailToWhoAskedForTheExport` no se toca: con su payload
  viejo es la prueba de compatibilidad.

RED: la `InlineData` nueva falla (el worker exige `downloadUrl` con `GetProperty` y lanza `KeyNotFoundException`).

Cambio (GREEN): `QuotationsExportReadyDeliveryWorker` recibe `IOptions<NotificationsOptions> options` y su `ParsePayload`
(deja de ser `static`) guarda `ExportReadyLink.Resolve(root, options.Value.AppBaseUrl)` como `DownloadUrl`. Comentarios:
el de clase (enlace a la SPA; los mensajes viejos traen la URL prefirmada), `ExportReadyLink` (quita «y los de
Quotations»), `ExportsInAppConsumer.ReadyData` (quita «Quotations … keep their presigned link»), y el de
`QuotationsExportReadyEmailTemplate` que nombra la firma de R2 (el enlace ya no es de R2; el escape del `href` se
conserva). Verde: las de este paso filtradas.

**Paso 2.2. Se retira `Storage:ExportUrlHours` y se corrige el README.**
Prueba: se borra `StorageOptionsValidatorTests.ExportUrlHoursOutOfRangeFails` (su regla desaparece); el RED es el build
tras quitar la propiedad mientras la prueba la sigue usando. Cambio: fuera `ExportUrlHours` de `StorageOptions`, su
chequeo de `StorageOptionsValidator`, `src/Api/appsettings.json` y `src/Api/appsettings.example.json`; los comentarios de
`IQuotationFileLookup` y `QuotationsOptions` comparan con `FileResource.ExportDownloadWindow` o dejan de compararse;
README según la sección 5. `rg -n "ExportUrlHours" src tests README.md` queda vacío. Verde: `Modules.Storage.UnitTests`
completo y `dotnet build src/Api`.

Fin del bloque 2: `Modules.Notifications.UnitTests` completo; de integración, una a la vez,
`DeliveryWorkersCharacterizationTests`, `InAppExportsTests`, `QuotationsExportNotificationTests` y
`ExportEmailLanguageTests`. `git status --short` en el worktree y en el checkout principal.

Cobertura: criterio 1 en 1.1-1.3 (tipo de dueño, fila `Available`, evento sin `downloadUrl`) y 2.1 (correo y campana sin
URL de R2); criterio 2 en 1.2 (evento con `fileId`) y 2.1 (enlace); criterio 3 en 1.1 y 1.3 (permiso, módulo, vencimiento,
otro tenant, `Billing`); criterio 4 en las `*ExportApiTests` que no cambian de aserción sobre el `202`; criterio 5 en
1.3 y 2.1-2.2; criterio 6 en todo.

## 7. Atajos prohibidos

- Acortar la vigencia o seguir firmando una URL en `ExportFileStorage` en vez de registrar el `FileResource`.
- Registrar el `FileResource` y dejar `downloadUrl` en el evento, el correo o la campana.
- Copiar el cuerpo de `ServerExportFileStore` en `ExportFileStorage` en vez de delegar.
- Usar el id del job como `fileId` (choca en el reintento) o «arreglar» la PK duplicada con un `catch`.
- Un tipo de dueño único para cotizaciones y pedidos, o un permiso inventado (`quotations.export.read`,
  `orders.order.read`…).
- Escribir los literales de permiso en Storage sin las pruebas que los amarran a `QuotationsPermissions`/`OrdersPermissions`.
- Hacer que `Modules.Quotations.Application` referencie `Modules.Storage`, o tocar `ArchitectureTests` para que compile.
- Romper los mensajes viejos del outbox con `GetProperty("fileId")` en el worker.
- Simular `ExportFileStorage`, `ServerExportFileStore` o el repositorio de Storage en las pruebas de descarga: corren el
  procesador, el adaptador y el endpoint reales; sólo el bucket es el doble del harness.
- Copiar `CreateOrderAsync` o `CurrentRange()` en la clase nueva en vez de moverlos al harness.
- Una migración.
- Cambiar asuntos, textos, `TemplateRef`, nombres de evento o el `202`.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los mensajes de los commits, convencionales y con los trailers.
- Los comentarios de código, en español y tuteando, siempre que digan el motivo donde el spec lo pide.
- Cómo comparte cada clase su `ExportedAsync`, y si `ExportedFileKeyAsync` usa EF o SQL crudo.
- El literal exacto de los comentarios que se corrigen, siempre que dejen de decir algo falso.

Queda para el owner o para otra tarjeta (no bloquea esta):

- **Tarjeta `[frontend]` iocvTa5Z:** la ruta `/exports/:fileId?tenantId=` ya cubre estos dos exports sin cambio de
  contrato. La sesión que cierra la rama comenta en ella que cotizaciones y pedidos también la usan (y que su `403`
  puede llegar a quien tiene pedidos y no cotizaciones). Backend y frontend se despliegan juntos.
- Si algún entorno de despliegue define `Storage__ExportUrlHours`, se puede quitar de su configuración cuando se
  despliegue; no rompe nada si queda.
