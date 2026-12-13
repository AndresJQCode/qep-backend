# Exportaciones a Excel con permiso de Storage y servicio compartido

Tarjeta: Trello 382, `[backend] Exportación a Excel compartida y URLs de descarga con permiso de Storage`.
Rama: `fix/export-storage-permissions`. Plan cerrado: el implementador lo sigue al pie de la letra.

## 1. Qué y por qué

Copia literal del pedido (tarjeta 382):

> Qué pasa: La exportación a Excel (storage, evento, worker de correo y plantilla) está copiada en Customers, Catalog,
> Suppliers y Wms, con unas 700 a 900 líneas repetidas. Seguridad: 3 de las 4 exportaciones (Customers, Catalog,
> Suppliers) entregan una URL prefirmada de 24 h sin pasar por los permisos de Storage. Sólo Wms registra un
> `FileResource` con permiso. Quien recibe el enlace, por ejemplo reenviado por correo, descarga el archivo sin sesión
> durante 24 h. Arreglo propuesto: 1. Primero, y aparte: que las 3 exportaciones registren su `FileResource` como Wms, o
> que acorten la vigencia. 2. Después, un servicio compartido de exportación con el patrón de Wms. Archivos en
> Bootstrapper: CustomerExportStorage.cs, ProductExportStorage.cs, SupplierExportStorage.cs, WmsExportStorage.cs,
> ExportFileStorage.cs.

Criterios de aceptación:

1. **Seguridad (prioridad, bloque 1).** Customers, Catalog y Suppliers registran su Excel como `FileResource` con
   permiso, como Wms, y la descarga pasa por los permisos de Storage (`POST /tenants/{tenantId}/files/{fileId}/download-url`):
   sin sesión, sin `storage.file.read` o sin el permiso de lectura del módulo dueño no se descarga. Ningún correo ni
   aviso de la campana de esas exportaciones lleva una URL prefirmada de 24 h reenviable sin sesión. Como el código
   muestra que Wms tiene el mismo hueco en su correo (sección 2), el criterio se aplica también a Wms.
2. **Duplicación (bloque 2, y la parte de almacenamiento en el bloque 1).** Un servicio compartido con el patrón de Wms
   reemplaza las cuatro copias del almacenamiento (`ServerExportFileStore`), y una plantilla y un worker base
   compartidos reemplazan las cuatro copias de correo (`ExportReadyEmail`, `ExportReadyDeliveryWorker`).
3. **Mismo comportamiento observable, salvo lo de seguridad.** Mismos endpoints, status, códigos de error, nombres de
   evento, `TemplateRef`, asuntos y textos de los correos, nombres de archivo y vencimiento mostrado. Lo único que
   cambia es lo que enumera la sección 2, «Contratos que cambian».

Prototipo: ninguno.
Necesidad: ninguna (tarjeta de revisión técnica).
Evidencia: API

## 2. Diseño

### Lo que dice el código y difiere de la tarjeta (manda el código)

- **Wms también manda la URL prefirmada por correo.** `WmsExportStorage.UploadAsync` registra el `FileResource`, pero
  además firma una URL de `Storage:ExportUrlHours` (24 h por defecto) y `ExportStockHandler` la publica en
  `wms.export-ready.v1` (`WmsEventPublisher.PublishExportReady`, campo `downloadUrl`). `WmsExportDeliveryWorker` la pone
  en el correo y `ExportsInAppConsumer.ReadyData` la guarda en la campana. Copiar «el patrón de Wms» tal cual deja el
  mismo enlace reenviable. Este spec cierra el hueco en las cuatro.
- **Hay una quinta copia con el mismo hueco: `ExportFileStorage.cs`** (exportaciones encoladas de cotizaciones y
  pedidos, `quotations.export-ready.v1`). Queda **fuera de alcance**: el job corre en `ExportJobWorker` sin
  `IExecutionContext`, y su permiso depende del tipo (`quotations.quotation.read` u `orders.order.read`), que pediría un
  tipo de dueño por tipo de export. Se propone una tarjeta aparte (sección 8).
- La vigencia no es fija de 24 h: es `Storage:ExportUrlHours` (`StorageOptions`, 1 a 168, 24 por defecto).
  `FileResource.ExportDownloadWindow` sí es fija (24 h) y es la que manda en `IssueDownloadUrlHandler`.
- Las «700 a 900 líneas» no se midieron; las copias reales son 4 adaptadores de Bootstrapper (~50 líneas cada uno),
  4 plantillas de correo (~60) y 4 workers de correo (~70).

### Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón del repo |
| --- | --- | --- |
| `FileOwnerType.CustomerExport = 16`, `ProductExport = 17`, `SupplierExport = 18` | `Modules.Storage.Domain` (`FileResourceEnums.cs`) | Tipo de dueño persistido por nombre en `character varying(20)`: **sin migración** (como `WmsExport`) |
| `ServerGeneratedFiles.OwnerTypes` con los 4 exports | `Modules.Storage.Domain` | `POST /files` con esos tipos responde `422 storage.file.owner_type_invalid` (`CreateUploadSession`) |
| `FileResource.EnsureNotExpired` aplica a todo `ServerGeneratedFiles` | `Modules.Storage.Domain` | `422 storage.file.expired` pasadas 24 h, como `WmsExport` |
| `FileOwnerModules.ByOwnerType` y `RequiredPermissionByOwnerType` | `Modules.Storage.Application` | Módulo `customers` / `catalog` / `suppliers` y permiso literal `customers.customer.read` / `catalog.product.read` / `suppliers.supplier.read`, amarrado por prueba a la constante del módulo (precedente `StockExportDownloadTests.StorageRequiresTheWmsExportPermissionByItsLiteral`) |
| `ServerExportFileStore` | `Bootstrapper` | Adaptador del composition root: sube a `exports/`, registra el `FileResource` `Available` y guarda con `IStorageUnitOfWork` (el cuerpo actual de `WmsExportStorage`, sin firmar URL) |
| `CustomerExportStorage`, `ProductExportStorage`, `SupplierExportStorage`, `WmsExportStorage` | `Bootstrapper` | Un adaptador por puerto de módulo (los puertos se quedan en cada `Application`: ningún módulo referencia Storage); cada uno delega en `ServerExportFileStore` |
| Puertos `I<Modulo>ExportStorage` y `<Modulo>ExportUpload(DateTimeOffset ExpiresAt)` | `Application` de cada módulo | Puerto en Application con adaptador en Bootstrapper |
| Handlers `ExportCustomersHandler`, `ExportProductsHandler`, `ExportSuppliersHandler` | `Application` | Igual que `ExportStockHandler`: `fileId = Guid.CreateVersion7()` antes de subir, lo publican en el evento y lo devuelven |
| Publicadores de evento | `Infrastructure` de cada módulo | Outbox del módulo; payload con `fileId` en vez de `downloadUrl` |
| `AccountLinks.ExportDownload` | `Modules.Notifications.Application` | Enlaces de correo contra `Notifications:AppBaseUrl` (precedente `SupportTask`, `HrEmployee`) |
| `ExportReadyLink.Resolve` | `Modules.Notifications.Application` | Lee el payload por nombre con `JsonDocument`; con `fileId` arma el enlace a la SPA, sin él usa `downloadUrl` (mensajes encolados antes del despliegue y Quotations) |
| `ExportReadyEmail` + `ExportReadyEmailText` | `Modules.Notifications.Application` | Plantilla inmutable; las cuatro plantillas quedan como envoltorios con su `TemplateRef` |
| `ExportReadyDeliveryWorker` (abstracta) | `Modules.Notifications.Infrastructure.Messaging` | Subclase de `OutboxDeliveryWorker` con `IOptions<NotificationsOptions>` (precedente `PasswordResetDeliveryWorker`); los cuatro workers quedan como subclases con su `Consumer`, `EventName` y `TemplateRef` |
| `ExportsInAppConsumer` | `Modules.Notifications.Infrastructure.InApp` | Guarda el enlace de `ExportReadyLink` y el `fileId` |

El flujo nuevo, igual para los cuatro: el handler arma el Excel → `ServerExportFileStore` lo sube a
`exports/tenants/{tenantId:N}/{carpeta}/{fileId:N}.xlsx` y registra el `FileResource` (`Available`, dueño del
export) → el handler publica `<evento>` con `fileId` y guarda su auditoría → Notifications manda el correo con
`{AppBaseUrl}/exports/{fileId:D}?tenantId={tenantId:D}` → la SPA (tarjeta `[frontend]`) pide
`POST /files/{fileId}/download-url` con la sesión de la persona y recibe una URL prefirmada de
`Storage:PresignedUrlMinutes` (5 min). Las carpetas: `customers`, `catalog`, `suppliers` y `wms` (la de Wms no cambia).

El vencimiento que se muestra (`ExpiresAt` de la respuesta HTTP, del evento y del correo) pasa a ser
`ahora + FileResource.ExportDownloadWindow` (24 h), que es la regla que de verdad corta la descarga. Con el valor de
producción (`ExportUrlHours = 24`) no cambia nada visible.

### Contratos que cambian (se registran; no piden aprobación)

- **HTTP, aditivo:** `POST /tenants/{tenantId}/customers/export`, `/products/export` y `/suppliers/export` agregan
  `fileId` (guid) a su `202`. Motivo, para el comentario del DTO: la pantalla puede ofrecer «Descargar» por
  `download-url` desde el historial sin depender del correo; el enlace sigue sin viajar en la respuesta.
- **HTTP, Storage:** `POST /files/{fileId}/download-url`, `GET /files` y las rutas por id aceptan los tipos
  `CustomerExport`, `ProductExport` y `SupplierExport`, con el permiso extra del módulo dueño (`403 authorization.denied`
  sin él, `403 tenancy.module_not_enabled` con el módulo apagado, `422 storage.file.expired` pasadas 24 h).
  `POST /files` con esos tipos: `422 storage.file.owner_type_invalid`.
- **Outbox:** `customers.export-ready.v1`, `catalog.product-export-ready.v1` y `suppliers.export-ready.v1` cambian
  `downloadUrl` por `fileId`; `wms.export-ready.v1` quita `downloadUrl`. Los nombres de evento no cambian de versión:
  el único consumidor es Notifications, y `ExportReadyLink` sigue leyendo los mensajes viejos.
- **Correo:** el enlace pasa de URL prefirmada a `{AppBaseUrl}/exports/{fileId}?tenantId={tenantId}`. Exige sesión y
  una ruta nueva en `qep-frontend`. Asunto y textos, iguales.
- **Campana (`GET` de avisos, kind `ExportReady`):** `downloadUrl` trae el enlace a la SPA para los cuatro exports y
  aparece la clave `fileId` (`null` en Quotations y en avisos viejos).
- **Comportamiento:** un rol personalizado con el permiso de lectura del módulo pero sin `storage.file.read` deja de
  poder bajar su export. Las plantillas sembradas que tienen `customers.customer.read`, `catalog.product.read` o
  `suppliers.supplier.read` (`admin`, `Advisor`, `Billing` en `QepServiceCollectionExtensions.cs`) ya traen
  `storage.file.read`.
- **Despliegue:** sin la ruta `/exports/{fileId}` del frontend, el enlace del correo abre una ruta inexistente de la
  SPA. El backend y el frontend salen juntos.

### Lo que no cambia

Migraciones: ninguna (no hay `CHECK` sobre `owner_type` y el nombre más largo, `SupplierExport`, tiene 14 caracteres).
Pruebas de `tests/ArchitectureTests`: ninguna se modifica, no hay referencias nuevas entre módulos (Bootstrapper ya
referencia a todos). `CompositionRootTests` sigue buscando `WmsExportDeliveryWorker` por nombre, y la clase se
conserva. Si `.\scripts\test-feature.ps1` avisa «Requiere autorización del owner», se registra en el comentario de cierre.

### Alternativas descartadas

- **Acortar la vigencia (camino corto de la tarjeta):** el enlace sigue siendo reenviable sin sesión mientras vive. No
  cumple el criterio 1.
- **Registrar el `FileResource` y dejar la URL prefirmada en el correo (copiar Wms tal cual):** deja el hueco abierto
  en las cuatro (ver arriba).
- **Un `GET` en la API que redirige a la URL firmada, enlazado desde el correo:** rompe dos patrones. Emitir un
  enlace es un comando auditado (`IssueDownloadUrlCommand`, `POST`), y los enlaces de correo van a la SPA
  (`AccountLinks`). Además, sin sesión respondería un `401` JSON en vez de llevar al login.
- **Un puerto único de exportación en `BuildingBlocks`:** rompe «puerto en Application de cada módulo, adaptador en
  Bootstrapper». Los cuatro adaptadores finos cuestan pocas líneas y conservan el límite.
- **Un solo evento genérico `exports.ready.v1`:** cambia el contrato del outbox, el inbox de cada consumidor y la
  campana, y no reduce duplicación que el worker base no reduzca ya.
- **Incluir Quotations:** fuera de alcance (ver arriba).

## 3. Código a imitar

| Pieza nueva o cambiada | Archivo a imitar |
| --- | --- |
| `ServerExportFileStore` | `src/Bootstrapper/WmsExportStorage.cs` (subida, `FileResource.CreatePendingUpload`, `CompleteUpload`, `MarkClean`, `files.Add`, `storageUnitOfWork.SaveChangesAsync`) |
| Adaptadores finos | `src/Bootstrapper/WmsExportStorage.cs` (mismo puerto y mismo registro en `QepServiceCollectionExtensions.cs`, línea ~3137) |
| Tipos de dueño y mapas | `src/Modules/Storage/Modules.Storage.Domain/FileResourceEnums.cs` (`WmsExport`) y `src/Modules/Storage/Modules.Storage.Application/FileOwnerModules.cs` |
| Handlers con `fileId` | `src/Modules/Wms/Modules.Wms.Application/Inventory/ExportStock.cs` (líneas 103-126) |
| Publicadores | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsEventPublisher.cs` (`PublishExportReady`) |
| `AccountLinks.ExportDownload` | `src/Modules/Notifications/Modules.Notifications.Application/AccountLinks.cs` (`SupportTask`) |
| Worker con `IOptions<NotificationsOptions>` | `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/PasswordResetDeliveryWorker.cs` |
| `ExportReadyDeliveryWorker` | `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/CustomerExportDeliveryWorker.cs` (el cuerpo de `DeliverAsync` que se sube a la base) |
| `ExportReadyEmail` | `src/Modules/Notifications/Modules.Notifications.Application/CustomerExportEmailTemplate.cs` |
| Pruebas de descarga por Storage | `tests/Modules/Wms/Modules.Wms.IntegrationTests/StockExportDownloadTests.cs` |
| Evidencia de API | `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrFileDownloadPermissionApiTests.cs` (`ApiEvidence.WriteAsync`) |
| `AppBaseUrl` en una prueba de Notifications | `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/WholesaleInvitationNotificationTests.cs` (`settings:`) |
| Doble de bucket compartido | `tests/Shared/ApiEvidence.cs` y su `Compile Include` en `tests/Directory.Build.props` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el `Up` nunca borra datos (aquí no hay
  migración); commits con `Session:` y `Co-Authored-By:`; no imprimir secretos.
- `CLAUDE.md` § Convenciones del backend: BFF con el motivo escrito en el DTO; aislamiento de tenant (403, nunca 404,
  salvo el 404 de otro tenant que ya da Storage); auditoría y outbox en la misma transacción; un permiso nuevo necesita
  constante y política (aquí no se crea ninguno: se reusan permisos existentes como literal).
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición, nunca con `Set-Content`; revisar
  `git diff --cached` sin mojibake; `dotnet build` sin pipe; `Api.exe` corriendo bloquea las pruebas de integración.
- `CLAUDE.md` § Verificación: el implementador no corre el gate; integración filtrada por nombre de prueba.
- `CLAUDE.md` (workspace, «Presupuesto de pruebas»): nunca dos corridas de integración a la vez; RED de compilación
  sin contenedores; subagentes en primer plano.
- `.claude/rules/storage-r2.md`: URL prefirmada por `Uri.AbsoluteUri`, nunca `ToString()`; URL en un `href` con
  `WebUtility.HtmlEncode`, cruda en el texto plano (aplica igual al enlace nuevo).
- `.claude/rules/pruebas-y-entorno-local.md`: harness y hosts compartidos; los eventos del outbox de pruebas anteriores
  se descartan (`OutboxBaseline`); el bucket de las pruebas no existe y se sustituye `IObjectStorage`.
- `.claude/rules/sql-entre-modulos.md`: no aplica: no se lee ni se escribe ninguna tabla de otro módulo por nombre
  (el `FileResource` se guarda por el repositorio de Storage, como hoy en `WmsExportStorage`).
- `.claude/rules/customers.md`, `quotations-pos-catalog.md`, `mayorista-compras.md`, `wms.md`: se leyeron; ninguna
  regla toca exportaciones a Excel ni `FileResource` de export.
- `docs/estado.md` y su registro: no se tocan en la rama (se actualizan en `develop` al mergear).

## 5. Archivos

### Bloque 1

Storage:

- `src/Modules/Storage/Modules.Storage.Domain/FileResourceEnums.cs` (modificar): `CustomerExport = 16`,
  `ProductExport = 17`, `SupplierExport = 18`, con su comentario; los tres entran en `ServerGeneratedFiles.OwnerTypes`.
- `src/Modules/Storage/Modules.Storage.Domain/FileResource.cs` (modificar): `EnsureNotExpired` usa
  `ServerGeneratedFiles.Includes(OwnerType)`; el comentario de `ExportDownloadWindow` deja de decir «de WMS».
- `src/Modules/Storage/Modules.Storage.Application/FileOwnerModules.cs` (modificar): los tres tipos en `ByOwnerType`
  (`Customers`, `Catalog`, `Suppliers`) y en `RequiredPermissionByOwnerType` (literales de la sección 2).
- `tests/Modules/Storage/Modules.Storage.UnitTests/FileOwnerModulesTests.cs` (modificar): casos de los pasos 1.1.
- `tests/Modules/Storage/Modules.Storage.UnitTests/ServerGeneratedExportExpiryTests.cs` (crear): vencimiento de los
  cuatro exports.

Bootstrapper:

- `src/Bootstrapper/ServerExportFileStore.cs` (crear): subida + registro del `FileResource`.
- `src/Bootstrapper/WmsExportStorage.cs`, `CustomerExportStorage.cs`, `ProductExportStorage.cs`,
  `SupplierExportStorage.cs` (modificar): delegan en `ServerExportFileStore`; sin `IOptions<StorageOptions>` ni firma.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` (modificar): `services.AddScoped<ServerExportFileStore>();`
  junto a los registros de los adaptadores (líneas ~3133-3137).

Módulos productores:

- `src/Modules/Customers/Modules.Customers.Application/ICustomerExportStorage.cs`, `ExportCustomers.cs`,
  `ICustomerExportEventPublisher.cs`, `CustomersDtos.cs` (`ExportCustomersResponse`);
  `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerExportEventPublisher.cs`;
  `src/Modules/Customers/Modules.Customers.Api/CustomerEndpoints.cs` (modificar).
- `src/Modules/Catalog/Modules.Catalog.Application/IProductExportStorage.cs`, `ExportProducts.cs`,
  `IProductExportEventPublisher.cs`, `CatalogDtos.cs` (`ProductExportResponse`);
  `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/ProductExportEventPublisher.cs`;
  `src/Modules/Catalog/Modules.Catalog.Api/ProductEndpoints.cs` (modificar).
- `src/Modules/Suppliers/Modules.Suppliers.Application/ISupplierExportStorage.cs`, `ExportSuppliers.cs`,
  `ISupplierExportEventPublisher.cs`, `SuppliersDtos.cs` (`ExportSuppliersResponse`);
  `src/Modules/Suppliers/Modules.Suppliers.Infrastructure/Persistence/SupplierExportEventPublisher.cs`;
  `src/Modules/Suppliers/Modules.Suppliers.Api/SupplierEndpoints.cs` (modificar).
- `src/Modules/Wms/Modules.Wms.Application/Inventory/IWmsExportStorage.cs`, `Inventory/ExportStock.cs`,
  `Inventory/IWmsEventPublisher.cs`; `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsEventPublisher.cs`
  (modificar): sin `DownloadUrl`.

Notifications:

- `src/Modules/Notifications/Modules.Notifications.Application/AccountLinks.cs` (modificar): `ExportDownload`.
- `src/Modules/Notifications/Modules.Notifications.Application/ExportReadyLink.cs` (crear).
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/CustomerExportDeliveryWorker.cs`,
  `ProductExportDeliveryWorker.cs`, `SupplierExportDeliveryWorker.cs`, `WmsExportDeliveryWorker.cs` (modificar): el
  enlace sale de `ExportReadyLink.Resolve`.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/ExportsInAppConsumer.cs` (modificar).
- `src/Modules/Notifications/Modules.Notifications.Application/InApp/InAppNotificationMapper.cs` (modificar): `fileId`
  en las claves de `ExportReady`.

Pruebas del bloque 1:

- `tests/Shared/InMemoryObjectStorage.cs` (crear): el doble de bucket que hoy es privado en `StockExportDownloadTests`,
  movido tal cual (namespace `Qep.Testing`, `internal sealed`).
- `tests/Directory.Build.props` (modificar): su `Compile Include` en el grupo de `*.IntegrationTests`.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/StockExportDownloadTests.cs` (modificar): usa el doble compartido y
  suma la prueba del payload.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/StockExportApiTests.cs` (modificar): el doble del puerto con la firma
  nueva.
- `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerExportDownloadTests.cs` (crear).
- `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerExportApiTests.cs` (modificar): doble con la firma
  nueva; `ExportResponse` con `FileId`.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductExportDownloadTests.cs` (crear).
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductExportApiTests.cs` (modificar): ídem.
- `tests/Modules/Suppliers/Modules.Suppliers.IntegrationTests/SupplierExportDownloadTests.cs` (crear).
- `tests/Modules/Suppliers/Modules.Suppliers.IntegrationTests/SupplierExportApiTests.cs` (modificar): ídem.
- `tests/Modules/Suppliers/Modules.Suppliers.UnitTests/ExportSuppliersHandlerTests.cs` (modificar): dobles con la firma
  nueva.
- `tests/Modules/Notifications/Modules.Notifications.UnitTests/ExportReadyLinkTests.cs` (crear).
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/DeliveryWorkersCharacterizationTests.cs`
  (modificar): payloads con `fileId` y las pruebas nuevas del enlace.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppExportsTests.cs` (modificar): claves con
  `fileId` y la prueba nueva.
- Cualquier otra prueba que deje de compilar o de pasar sólo por la firma o por la clave nueva (por ejemplo
  `InAppNotificationEndpointsTests.cs`), se ajusta sin cambiar lo que afirma.

Documentación:

- `README.md` (modificar): § «Archivos que piden un permiso extra» (los cuatro tipos y sus permisos) y § «Reportes
  exportados (`exports/`)» (clientes, productos, proveedores y saldos registran `FileResource`; el correo lleva el
  enlace a la SPA; `ExportUrlHours` queda sólo para cotizaciones y pedidos).

### Bloque 2

- `src/Modules/Notifications/Modules.Notifications.Application/ExportReadyEmail.cs` (crear): `ExportReadyEmailText` y
  `ExportReadyEmail.Render`.
- `src/Modules/Notifications/Modules.Notifications.Application/CustomerExportEmailTemplate.cs`,
  `ProductExportEmailTemplate.cs`, `SupplierExportEmailTemplate.cs`, `WmsExportEmailTemplate.cs` (modificar): envoltorios
  que conservan `TemplateRef` y la firma de `Render`.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/ExportReadyDeliveryWorker.cs` (crear).
- Los cuatro `*ExportDeliveryWorker.cs` (modificar): subclases de `ExportReadyDeliveryWorker`.
- `tests/Modules/Notifications/Modules.Notifications.UnitTests/ExportReadyEmailTests.cs` (crear).
- Las pruebas existentes de las plantillas (`CustomerExportEmailTemplateTests.cs`, `ProductExportEmailTemplateTests.cs`,
  `SupplierExportEmailTemplateTests.cs`, `WmsExportEmailTemplateTests.cs`) y `DeliveryWorkersCharacterizationTests.cs`
  no se tocan: son la red del refactor.

## 6. Pasos

Commits: uno por paso, convencional en inglés, con las líneas `Session:` y `Co-Authored-By:` que pase quien lanza al
implementador. Integración siempre filtrada (`--filter "FullyQualifiedName~<Prueba>"`), con
`-e DOCKER_HOST=npipe://./pipe/kiri` en Windows; la clase completa sólo al final de cada bloque.

Evidencia (`TestResults/evidencia/`, con `ApiEvidence.WriteAsync`, datos de seed del harness):

| Archivo | Prueba que lo deja |
| --- | --- |
| `Exportacion_clientes_202_con_fileId.json` | `CustomerExportDownloadTests.TheExportAnswersWithTheFileIdOfAnAvailableFile` |
| `Exportacion_clientes_descarga_por_storage_200.json` | `CustomerExportDownloadTests.TheExportIsDownloadableThroughStorageWithTheCustomersReadPermission` |
| `Exportacion_clientes_sin_permiso_403.json` | `CustomerExportDownloadTests.ASameTenantCallerWithoutCustomersReadCannotDownloadTheExport` |
| `Exportacion_productos_descarga_por_storage_200.json` | `ProductExportDownloadTests.TheExportIsDownloadableThroughStorageWithTheProductReadPermission` |
| `Exportacion_proveedores_descarga_por_storage_200.json` | `SupplierExportDownloadTests.TheExportIsDownloadableThroughStorageWithTheSupplierReadPermission` |

### Bloque 1: seguridad (criterio 1 y almacenamiento del criterio 2)

**Paso 1.1. Tipos de dueño, permisos y vencimiento en Storage.**
Pruebas primero (RED: no compila, `FileOwnerType.CustomerExport` no existe; la evidencia es la salida del build):

- En `FileOwnerModulesTests`:
  - `CustomerProductAndSupplierExportsBelongToTheirModules`: `ModuleOf(CustomerExport)` es `TenantModuleKeys.Customers`,
    `ModuleOf(ProductExport)` es `Catalog`, `ModuleOf(SupplierExport)` es `Suppliers`.
  - Reemplaza `OnlyTheWmsExportRequiresAnExtraPermission` por `OnlyTheServerGeneratedExportsRequireAnExtraPermission`:
    `RequiredPermissionOf` da `"wms.stock.export"`, `"customers.customer.read"`, `"catalog.product.read"` y
    `"suppliers.supplier.read"`; `RequiredPermissionByOwnerType.Keys.Order()` es
    `[WmsExport, CustomerExport, ProductExport, SupplierExport]`; `RequiredPermissionOf(WmsEvidence)` es `null`;
    `OwnerTypesLackingPermission(_ => false).Order()` es esa misma lista; `OwnerTypesLackingPermission(_ => true)` vacío.
  - `EveryOwnerTypeIsUploadableByMembersOrDeliberatelyNot`: `ServerGeneratedFiles.OwnerTypes.Order()` es
    `[WmsExport, CustomerExport, ProductExport, SupplierExport]`; la lista de subibles no cambia.
  - `SystemOwnedAndPermissionedFilesAreNotReferenceableByOtherModules`: la lista no cambia (los tres nuevos no son
    referenciables).
  - `OwnerTypesDisabledInListsTheOnesWhoseModuleIsOff`: con `orders` apagado, la lista no cambia; con
    `TenantModuleSet.Empty` se agregan al final `CustomerExport, ProductExport, SupplierExport`.
  - `OwnerTypesDisabledInExcludesProductsWhenCatalogIsOff`: se agrega `ProductExport` al final.
  - `AFileWhoseModuleIsOffIsForbidden`: tres `InlineData` nuevos: `(CustomerExport, "customers")`,
    `(ProductExport, "catalog")`, `(SupplierExport, "suppliers")`.
- En `ServerGeneratedExportExpiryTests` (nueva), con un `FileResource` creado como en `FileOwnerModulesTests.FileOf` y
  `CreatedAt = Now`:
  - `[Theory]` con los cuatro tipos, `AServerGeneratedExportExpiresAfterTwentyFourHours`: `EnsureNotExpired(Now.AddHours(24).AddSeconds(1))`
    lanza `StorageDomainException` con código `storage.file.expired`; `EnsureNotExpired(Now.AddHours(24))` no lanza.
  - `AnUploadedFileNeverExpires`: con `FileOwnerType.User`, `EnsureNotExpired(Now.AddDays(30))` no lanza.

Cambio (GREEN): los tres valores del enum con su comentario («Spec 2026-12-12: el Excel exportado de clientes /
productos / proveedores. Lo genera el servidor (`ServerGeneratedFiles`) y se descarga por `download-url` con el permiso
de lectura del módulo. Se persiste por nombre en character varying(20), así que no hay migración.»), los tres en
`ServerGeneratedFiles`, los mapas de `FileOwnerModules` y `EnsureNotExpired` con `ServerGeneratedFiles.Includes(OwnerType)`.
Actualiza el comentario de `RequiredPermissionByOwnerType` («los exports generados por el servidor»). Corre
`Modules.Storage.UnitTests` completo.

**Paso 1.2. `ServerExportFileStore` y los cuatro adaptadores.**
Pruebas primero:

- Mueve `InMemoryObjectStorage` de `StockExportDownloadTests` a `tests/Shared/InMemoryObjectStorage.cs` (sin cambiar
  su código) y enlázalo en `tests/Directory.Build.props`; `StockExportDownloadTests` lo usa con `using Qep.Testing;`.
- En `StockExportDownloadTests`, nueva `TheExportReadyEventCarriesTheFileIdAndNoPresignedLink`: tras `ExportedAsync()`,
  lee `SELECT payload::text FROM platform.outbox_messages WHERE event_name = 'wms.export-ready.v1'` (con el
  `ScalarAsync` del harness) y afirma que el JSON tiene `fileId` igual a `export.FileId` y **no** tiene la propiedad
  `downloadUrl`. RED: hoy la tiene.
- `CustomerExportDownloadTests` (nueva, modelo `StockExportDownloadTests`, harness `CustomersApiHarness`): el host se
  arma con `new QepApiFactory(database.GetConnectionString(), services => { services.RemoveAll<IObjectStorage>(); services.AddSingleton<IObjectStorage>(bucket); })`;
  siembra el tenant, una ciudad, una clasificación y un cliente (`EnsureCityAsync`, `CreateClassificationAsync`,
  `CreateCustomerAsync`) y exporta con `CreateManager`. Casos:
  - `TheExportAnswersWithTheFileIdOfAnAvailableFile`: el `202` trae `fileId` distinto de `Guid.Empty`; hay una fila
    `storage.file_resources` con ese id, `owner_type = 'CustomerExport'` y `status = 'Available'`; el bucket tiene
    `exports/tenants/{TenantId:N}/customers/{fileId:N}.xlsx`. Deja `Exportacion_clientes_202_con_fileId.json`.
  - `TheExportIsDownloadableThroughStorageWithTheCustomersReadPermission`: con un cliente de permisos
    `storage.file.read` y `CustomersPermissions.CustomerRead`, `POST /api/v1/tenants/{TenantId}/files/{fileId}/download-url`
    responde `200` y el cuerpo contiene `{fileId:N}.xlsx`. Deja `Exportacion_clientes_descarga_por_storage_200.json`.
  - `ASameTenantCallerWithoutCustomersReadCannotDownloadTheExport`: con sólo `storage.file.read`, `403` y código
    `authorization.denied`; además `GET /files?pageSize=100` no contiene el `fileId`. Deja
    `Exportacion_clientes_sin_permiso_403.json`.
  - `AnExpiredCustomerExportIsAGracefulError`: `UPDATE storage.file_resources SET created_at = now() - interval '3 days'`
    y la descarga responde `422 storage.file.expired`.
  - `AnotherTenantCannotResolveTheCustomerExport`: desde otro tenant sembrado, `404`.
  - `TheExportReadyEventCarriesTheFileIdAndNoPresignedLink`: como la de Wms, para `customers.export-ready.v1`.
  - `StorageRequiresTheCustomersReadPermissionByItsLiteral`:
    `Assert.Equal(CustomersPermissions.CustomerRead, FileOwnerModules.RequiredPermissionOf(FileOwnerType.CustomerExport))`.
- `ProductExportDownloadTests` (nueva), mismos casos con `catalog.product-export-ready.v1`, `owner_type = 'ProductExport'`,
  carpeta `catalog`, permiso `CatalogPermissions.ProductRead` y la prueba del literal. El host es
  `new CatalogApiFactory(cs).WithWebHostBuilder(b => b.ConfigureTestServices(s => { s.RemoveAll<IObjectStorage>(); s.AddSingleton<IObjectStorage>(bucket); }))`;
  para sembrar y exportar usa lo mismo que `ProductExportApiTests`. Deja
  `Exportacion_productos_descarga_por_storage_200.json` en `TheExportIsDownloadableThroughStorageWithTheProductReadPermission`.
- `SupplierExportDownloadTests` (nueva), mismos casos con `suppliers.export-ready.v1`, `owner_type = 'SupplierExport'`,
  carpeta `suppliers`, permiso `SuppliersPermissions.Read`, harness `SuppliersApiHarness` y la prueba del literal. Deja
  `Exportacion_proveedores_descarga_por_storage_200.json` en
  `TheExportIsDownloadableThroughStorageWithTheSupplierReadPermission`.

RED: las nuevas no compilan (`FileId` no existe en la respuesta) o fallan (no hay fila en `storage.file_resources`, el
payload trae `downloadUrl`). Evidencia: salida del build y, para la de Wms, la corrida filtrada.

Cambio (GREEN):

- `ServerExportFileStore` (Bootstrapper, `internal sealed`), constructor
  `(IObjectStorage objectStorage, IFileResourceRepository files, IStorageUnitOfWork storageUnitOfWork, IClock clock)`:

  ```csharp
  internal static string KeyFor(Guid tenantId, string folder, Guid fileId) =>
      $"exports/tenants/{tenantId:N}/{folder}/{fileId:N}.xlsx";

  public async Task<DateTimeOffset> StoreAsync(
      Guid tenantId, Guid fileId, FileOwnerType ownerType, string folder, string fileName, byte[] content,
      CancellationToken cancellationToken)
  ```

  Si `!ServerGeneratedFiles.Includes(ownerType)` lanza `ArgumentOutOfRangeException`. Sube con
  `"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"`, crea el `FileResource` como
  `WmsExportStorage` hoy (`CreatePendingUpload` con `ownerId = tenantId`, `CompleteUpload` con el SHA-256,
  `MarkClean`), `files.Add`, `SaveChangesAsync`, y devuelve `now.Add(FileResource.ExportDownloadWindow)`. No firma
  ninguna URL. Lleva el comentario de `WmsExportStorage` sobre el orden de guardado (la fila de Storage antes que el
  evento: una fila sin correo vence sola; nunca un correo con un archivo que no se puede bajar).
- Puertos: `ICustomerExportStorage.UploadAsync(Guid tenantId, Guid fileId, string fileName, byte[] content, CancellationToken cancellationToken)`
  → `Task<CustomerExportUpload>`, con `public sealed record CustomerExportUpload(DateTimeOffset ExpiresAt);`. Igual
  para `IProductExportStorage`/`ProductExportUpload`, `ISupplierExportStorage`/`SupplierExportUpload` y
  `IWmsExportStorage`/`WmsExportUpload` (este ya recibe `fileId`; sólo pierde `DownloadUrl`). Corrige los comentarios
  que hablan de «enlace».
- Adaptadores: cada uno recibe `ServerExportFileStore store` y hace
  `new <Modulo>ExportUpload(await store.StoreAsync(tenantId, fileId, FileOwnerType.<Tipo>, "<carpeta>", fileName, content, cancellationToken))`.
  Carpetas: `customers`, `catalog`, `suppliers`, `wms`. El comentario de clase dice que registra el `FileResource` y
  que la descarga va por `download-url` con el permiso del módulo; se borra el «no se registra como FileResource».
- Handlers: `var fileId = Guid.CreateVersion7();` antes de subir (como `ExportStock`), se pasa al puerto y al evento, y
  se devuelve: `ExportCustomersResult(Guid FileId, string FileName, int CustomerCount, DateTimeOffset ExpiresAt)`,
  `ExportProductsResult(Guid FileId, ...)`, `ExportSuppliersResult(Guid FileId, ...)`, y lo mismo en
  `ExportCustomersResponse`, `ProductExportResponse` y `ExportSuppliersResponse` (primer parámetro), con el motivo BFF
  en el comentario. Los endpoints pasan `result.FileId`.
- Publicadores: `Publish(Guid tenantId, Guid subjectId, Guid fileId, string fileName, int <count>, DateTimeOffset expiresAt, DateTimeOffset occurredAt)`;
  el payload privado cambia `string downloadUrl` por `Guid fileId`, en la misma posición. Wms:
  `PublishExportReady(Guid tenantId, Guid subjectId, Guid fileId, string fileName, int rowCount, DateTimeOffset expiresAt, DateTimeOffset occurredAt)`
  y su `ExportReadyPayload` sin `downloadUrl`.
- `QepServiceCollectionExtensions`: `services.AddScoped<ServerExportFileStore>();`.
- Los dobles de las pruebas existentes (`CapturingExportStorage`, `FakeExportStorage`, `RecordingStorage`, y el
  publicador doble de `ExportSuppliersHandlerTests`) toman la firma nueva y devuelven `new <X>ExportUpload(DateTimeOffset.UtcNow.AddHours(24))`.

Este paso deja los correos sin enlace (los workers leen `downloadUrl`); el paso 1.3 va en el mismo bloque y antes de
la corrida de clase. Corre filtradas las pruebas nuevas y `StockExportDownloadTests`, `StockExportApiTests`,
`CustomerExportApiTests`, `ProductExportApiTests`, `SupplierExportApiTests` y `ExportSuppliersHandlerTests`.

**Paso 1.3. El correo y la campana llevan el enlace a la SPA.**
Pruebas primero:

- `ExportReadyLinkTests` (nueva, unitaria):
  - `[Theory] TheExportLinkIsTheAppBaseUrlTheFileIdAndTheTenant`: `AccountLinks.ExportDownload("https://qep.example/", tenantId, fileId)`
    con guids fijos es exactamente `"https://qep.example/exports/<fileId D>?tenantId=<tenantId D>"` (literal escrito
    en la prueba; con y sin barra final).
  - `APayloadWithFileIdResolvesToTheAppLink`: `ExportReadyLink.Resolve(root, "https://qep.example")` sobre
    `{"tenantId":"…","fileId":"…","downloadUrl":"https://r2.test/x?X-Amz-Signature=abc"}` devuelve el enlace a la SPA,
    no la URL de R2.
  - `ALegacyPayloadWithoutFileIdKeepsItsDownloadUrl`: sin `fileId`, devuelve `"https://r2.test/x?X-Amz-Signature=abc"`.
  - `APayloadWithNeitherResolvesToEmpty`: sin las dos, `string.Empty`.
- En `DeliveryWorkersCharacterizationTests`:
  - `PayloadFor` de los cuatro eventos deja de escribir `downloadUrl` y escribe `fileId = Guid.CreateVersion7()`
    (Quotations no cambia).
  - Nueva `[Theory]` `EachExportEmailLinksToTheAppAndNotToTheBucket` con los cuatro eventos: con
    `settings: { ["Notifications:AppBaseUrl"] = "https://qep.example" }` (como `WholesaleInvitationNotificationTests`),
    el `TextBody` contiene `$"https://qep.example/exports/{fileId:D}?tenantId={tenantId:D}"` y no contiene `X-Amz-`.
  - Nueva `ALegacyCustomerExportMessageStillSendsItsPresignedLink`: un payload de `customers.export-ready.v1` con
    `downloadUrl` y sin `fileId` manda el correo con esa URL.
- En `InAppExportsTests`:
  - La aserción de claves de `AWmsStockExportReadyCreatesAStockEntryForTheRequesterMembership` pasa a
    `["downloadUrl", "expiresAt", "exportKind", "fileId", "fileName", "rowCount"]`, y su payload deja `downloadUrl`.
  - Nueva `ACustomerExportReadyStoresTheAppLinkAndTheFileId`: payload de `customers.export-ready.v1` con `fileId` y sin
    `downloadUrl`; la entrada trae `downloadUrl` igual al enlace a la SPA (con el `AppBaseUrl` que fije la prueba) y
    `fileId` igual al del payload.
  - `AProductExportReadyCreatesAnEntryForTheRequesterMembership` conserva su payload viejo (con `downloadUrl` y sin
    `fileId`) y su aserción: es la prueba de compatibilidad de la campana.

RED: no compila (`AccountLinks.ExportDownload` y `ExportReadyLink` no existen); luego las integradas fallan porque el
correo lleva el `downloadUrl` vacío.

Cambio (GREEN):

- `AccountLinks.ExportDownload(string appBaseUrl, Guid tenantId, Guid fileId) => $"{Trim(appBaseUrl)}/exports/{fileId:D}?tenantId={tenantId:D}"`,
  con comentario («la pantalla de la SPA que pide `download-url` con la sesión de quien abre el enlace»).
- `ExportReadyLink` (`public static class`): `public static string Resolve(JsonElement payload, string appBaseUrl)`.
  Si hay `fileId` (string guid) usa `AccountLinks.ExportDownload(appBaseUrl, tenantId, fileId)`; si no, devuelve
  `downloadUrl` o `string.Empty`. Comentario: los mensajes encolados antes de este cambio y los de Quotations traen
  `downloadUrl`.
- Los cuatro workers: constructor con `IOptions<NotificationsOptions> options` (como `PasswordResetDeliveryWorker`);
  `ParsePayload` deja de leer `downloadUrl` con `GetProperty` y guarda `ExportReadyLink.Resolve(root, options.Value.AppBaseUrl)`
  como `DownloadUrl`. El resto del worker no cambia.
- `ExportsInAppConsumer`: constructor con `IOptions<NotificationsOptions> options`; `ReadyData` escribe
  `downloadUrl = ExportReadyLink.Resolve(root, options.Value.AppBaseUrl)` (o `null` si queda vacío) y
  `fileId = <fileId del payload o null>`.
- `InAppNotificationMapper.KeysOf(ExportReady)`: agrega `"fileId"`.
- `README.md`: las dos secciones de la sección 5.

Fin del bloque 1: corre una vez las clases completas tocadas, una a la vez: `Modules.Storage.UnitTests`,
`Modules.Notifications.UnitTests`, `Modules.Suppliers.UnitTests`, y de integración `StockExportDownloadTests`,
`StockExportApiTests`, `CustomerExportDownloadTests`, `CustomerExportApiTests`, `ProductExportDownloadTests`,
`ProductExportApiTests`, `SupplierExportDownloadTests`, `SupplierExportApiTests`,
`DeliveryWorkersCharacterizationTests`, `InAppExportsTests`, `InAppNotificationEndpointsTests`. Después,
`git status --short` en el worktree y en el checkout principal.

### Bloque 2: plantilla y worker de correo compartidos (criterio 2)

**Paso 2.1. `ExportReadyEmail`.**
Prueba primero, `ExportReadyEmailTests` (nueva, unitaria; el formato con `EmailRegionalFormat` como en
`CustomerExportEmailTemplateTests`):

- `TheTextCarriesTheSubjectTheLeadTheCountAndTheLinkRaw`: con
  `new ExportReadyEmailText("Asunto de prueba", "La exportación de prueba que solicitaste ya está lista:", "1 cosa", "cosas")`,
  enlace `"https://qep.example/exports/x?tenantId=y&z=1"`, 3 filas: `Subject` es `"Asunto de prueba"`; `TextBody`
  contiene `"La exportación de prueba que solicitaste ya está lista: archivo.xlsx (3 cosas)."`, el enlace crudo y
  `"El enlace vence el "`.
- `TheHtmlEscapesTheLinkAndTheFileName`: el `HtmlBody` contiene `href="https://qep.example/exports/x?tenantId=y&amp;z=1"`
  y el nombre de archivo `<b>` escapado como `&lt;b&gt;`.
- `ASingleRowUsesTheSingularText`: con 1 fila, `TextBody` contiene `"(1 cosa)"`.

RED: no compila. Cambio: `ExportReadyEmail.Render(string recipientAddress, ExportReadyEmailText text, string downloadUrl, string fileName, int count, DateTimeOffset expiresAt, EmailRegionalFormat format)`
con `public sealed record ExportReadyEmailText(string Subject, string Lead, string One, string Many);`. El cuerpo es
el de `CustomerExportEmailTemplate.Render` con `text.Subject`, `text.Lead` en lugar de «La exportación que solicitaste
ya está lista:», `count == 1 ? text.One : $"{format.Count(count)} {text.Many}"`, y `ArgumentNullException.ThrowIfNull(format)`.
Las cuatro plantillas conservan `TemplateRef` y su `Render(...)` con la misma firma, y delegan con su texto literal
copiado del archivo actual:

| Plantilla | Subject | Lead | One | Many |
| --- | --- | --- | --- | --- |
| Customer | `Tu exportación de clientes está lista` | `La exportación que solicitaste ya está lista:` | `1 cliente` | `clientes` |
| Product | `Tu exportación de productos está lista` | `La exportación que solicitaste ya está lista:` | `1 producto` | `productos` |
| Supplier | `Tu exportación de proveedores está lista` | `La exportación que solicitaste ya está lista:` | `1 proveedor` | `proveedores` |
| Wms | `Tu exportación de saldos está lista` | `La exportación de saldos que solicitaste ya está lista:` | `1 fila` | `filas` |

Verde cuando pasan las nuevas y, sin tocarlas, `CustomerExportEmailTemplateTests`, `ProductExportEmailTemplateTests`,
`SupplierExportEmailTemplateTests` y `WmsExportEmailTemplateTests`.

**Paso 2.2. `ExportReadyDeliveryWorker`.**
La red es `DeliveryWorkersCharacterizationTests` (con las pruebas del paso 1.3) y `CompositionRootTests`: no se
escribe prueba nueva porque el comportamiento no cambia; el RED de este paso es el build tras borrar los cuerpos
duplicados. Cambio: `internal abstract class ExportReadyDeliveryWorker(IServiceScopeFactory scopeFactory, IOptions<NotificationsOptions> options, ILogger logger) : OutboxDeliveryWorker(scopeFactory, logger)`
con `protected abstract string CountProperty { get; }` y
`protected abstract EmailMessage Render(string recipient, string downloadUrl, string fileName, int count, DateTimeOffset expiresAt, EmailRegionalFormat format);`.
`DeliverAsync` es el del `CustomerExportDeliveryWorker` del paso 1.3, leyendo el conteo con
`root.GetProperty(CountProperty).GetInt32()` y el enlace con `ExportReadyLink.Resolve`. Cada worker queda con su
`Consumer`, `EventName`, `TemplateRef`, `CountProperty` (`customerCount`, `productCount`, `supplierCount`, `rowCount`)
y un `Render` que llama a su plantilla. Mismo nombre de clase y mismo registro en
`NotificationsInfrastructureExtensions.cs`. Verde: `DeliveryWorkersCharacterizationTests`, `InAppExportsTests` y
`CompositionRootTests` filtradas; al final del bloque, `Modules.Notifications.UnitTests` completo y
`DeliveryWorkersCharacterizationTests` como clase. `git status --short` en el worktree y en el checkout principal.

Cobertura de criterios: criterio 1 en los pasos 1.1 a 1.3 (permiso, módulo, vencimiento, sin URL en evento ni
correo, compatibilidad); criterio 2 en 1.2 (almacenamiento) y en 2.1 y 2.2 (correo); criterio 3 en las pruebas
existentes que no cambian de aserción (plantillas, `*ExportApiTests`, caracterización).

## 7. Atajos prohibidos

- Acortar `Storage:ExportUrlHours` o la vigencia en vez de registrar el `FileResource`.
- Registrar el `FileResource` y seguir mandando la URL prefirmada en el correo o en la campana.
- Copiar el cuerpo de `WmsExportStorage` en los otros tres adaptadores en vez de usar `ServerExportFileStore`.
- Mover los puertos a `BuildingBlocks` o hacer que un `Application` de módulo referencie `Modules.Storage`.
- Escribir `"customers.customer.read"` (u otro permiso) en Storage sin la prueba que lo amarra a la constante del módulo.
- Armar el enlace del correo a mano en cada worker en vez de `AccountLinks.ExportDownload` y `ExportReadyLink`.
- Tirar los mensajes del outbox ya encolados (`downloadUrl` sin `fileId`) o romperlos con `GetProperty("fileId")`.
- Una migración, o tocar `ArchitectureTests`, para que algo compile.
- Copiar `InMemoryObjectStorage` en cada proyecto de pruebas en vez de moverlo a `tests/Shared`.
- Simular `ServerExportFileStore` o el repositorio de Storage en las pruebas de descarga: corren el adaptador y el
  endpoint reales, y sólo se sustituye el bucket.
- Cambiar asuntos, textos, `TemplateRef`, nombres de evento o nombres de clase de los workers al deduplicar.
- Evidencia tomada a mano.
- Datos reales en captura o `.json`.

## 8. Lo que queda al criterio del implementador

- Los mensajes de los commits dentro de cada paso, siempre convencionales y con los trailers.
- Los comentarios de código, en español y tuteando, siempre que digan el motivo (sección 2) donde el spec lo pide.
- Cómo siembra cada prueba de descarga su cliente, producto o proveedor, usando los helpers ya existentes del módulo.
- Si las pruebas de descarga comparten un método `ExportedAsync()` dentro de cada clase, como `StockExportDownloadTests`.

Queda para el owner o para otra tarjeta (no bloquea esta):

- **Tarjeta `[frontend]`** (la crea la sesión que cierra la rama, con `qcode-dev-ai:entregar-al-otro-repo`): ruta
  `/exports/:fileId?tenantId=` que, con sesión, llama `POST /api/v1/tenants/{tenantId}/files/{fileId}/download-url` y
  navega a la URL; sin sesión, al login y de vuelta; `403 authorization.denied` («No tienes permiso para descargar esta
  exportación»), `422 storage.file.expired` («La exportación venció. Solicítala de nuevo.»), `404`. La campana puede
  usar `fileId` en vez de `downloadUrl`. Backend y frontend se despliegan juntos.
- **Tarjeta `[backend]` aparte para Quotations** (`ExportFileStorage.cs`): mismo hueco en las exportaciones encoladas
  de cotizaciones y pedidos; necesita un tipo de dueño por tipo de export y su permiso.
