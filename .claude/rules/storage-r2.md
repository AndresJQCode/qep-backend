---
paths:
  - "src/Modules/Storage/**"
  - "tests/Modules/Storage/**"
  - "src/Bootstrapper/*ExportStorage.cs"
  - "src/Bootstrapper/SystemUploadCompletion.cs"
  - "ops/r2-*.json"
---

# Storage y Cloudflare R2

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **`AWSSDK.S3` 4.x contra R2 falla con 500 por dos causas distintas, y arreglar una deja viva la otra.** El síntoma llega
  al cliente como `server.unexpected`, porque `ApiExceptionHandler` no mapea `AmazonS3Exception`. Verificado 2026-08-18 contra
  `awssdk.core/4.0.100.2`.

  | Mensaje de R2 | Causa | Arreglo |
  | --- | --- | --- |
  | `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER not implemented` | La v4 calcula un CRC32 y lo manda en un **trailer** HTTP; R2 no implementa trailers | En `AmazonS3Config`: `RequestChecksumCalculation` y `ResponseChecksumValidation` en `WHEN_REQUIRED` (`StorageInfrastructureExtensions.CreateR2Client`) |
  | `STREAMING-AWS4-HMAC-SHA256-PAYLOAD not implemented` (sin `TRAILER`) | El SDK firma el cuerpo en chunks (`aws-chunked`) cuando la carga va por `InputStream` | **Por request**, en el `PutObjectRequest`: `UseChunkEncoding = false` y `DisablePayloadSigning = true` |

  Los miembros son `WHEN_REQUIRED` / `WHEN_SUPPORTED`, en mayúsculas con guión bajo (`ConstantClass`, no un enum de C#:
  `WhenRequired` no compila). El segundo arreglo no tiene variable de entorno ni propiedad global, así que **todo
  `PutObjectRequest` nuevo contra R2 necesita las dos líneas** (`DisablePayloadSigning` manda `UNSIGNED-PAYLOAD`: la
  integridad la da TLS y el llamador verifica el ETag). La subida del navegador funciona igual mal configurada, porque va por
  URL prefirmada y no pasa por el SDK: el fallo aparece recién en `POST /files/{id}/complete`, la primera escritura que hace el
  backend con el cliente S3.
- **El CORS de R2 va en el bucket privado (`Storage:R2:Bucket`), no en el público (`Storage:R2:PublicBucket`).** El `PUT`
  prefirmado del navegador apunta al privado (`staging/`); el público sólo recibe copias servidor a servidor
  (`PUT /files/{id}/publication`) y el navegador no le habla. Aplicárselo al público no rompe ni arregla nada: un `<img src>` no
  dispara preflight. Ante un error de CORS en la subida, antes de tocar código verifica **a qué bucket** está aplicada la
  política (el hostname del error lo dice) y que cada origen sea `esquema://host:puerto` exacto, sin barra final ni path, y
  entradas separadas del array, no un string con comas: R2 compara literal. Los tres archivos de `ops/` se parecen y sólo dos
  sirven para la subida: `r2-cors.example.json` (dashboard) y `r2-cors.aws.json` (AWS CLI), con `PUT` y los dos headers que
  van firmados en la URL, `Content-Type` **e** `If-None-Match`; `r2-cors-public.example.json` (`GET`/`HEAD`, sin headers) es del
  bucket público y **no sirve** (se aplicó el equivocado dos veces, 2026-08-18). Se aplica con
  `npx wrangler r2 bucket cors set <bucket> --file <json> --force` (OAuth, no el token de R2); `set` reemplaza todas las
  reglas, así que lee antes con `cors list`. Un archivo versionado no configura nada: alguien tiene que empujarlo.
  - `No 'Access-Control-Allow-Origin' header is present` es política ausente o bucket equivocado; `Request header field X is
    not allowed` es `AllowedHeaders` incompleto.
  - **`AccessDenied` no es CORS ni firma** (`SignatureDoesNotMatch` e `InvalidAccessKeyId` tienen códigos propios): la clave
    existe y la firma valida, pero el token no puede escribir en ese bucket, por alcance o por permiso. Un token acotado al
    nombre de un bucket no sigue al renombrado (2026-08-19, `lulo-crm-private` a `qep-private`). Las claves son
    `Storage:R2:AccessKeyId` y `Storage:R2:SecretAccessKey`.
- **Un `AccessDenied` uniforme (incluido `ListBuckets`) casi siempre es el filtro de IP del token (Client IP Address
  Filtering), no permisos ni código** (2026-09-01: se perdió tiempo rotando credenciales). La pista es que en la misma máquina
  `wrangler r2 bucket list` funciona, porque usa OAuth de la cuenta y no el token de API. Una IP residencial rota sola, así que
  esto se rompe sin que nadie toque el token. Compara con la IP de salida (`curl.exe https://www.cloudflare.com/cdn-cgi/trace`);
  en desarrollo conviene un token **sin** filtro de IP y reservar el filtro para producción, que sale por otra IP. Si
  `aws s3api put-object` con las credenciales del CLI sí escribe, el bucket está bien y el problema es el token del backend.
- **Una URL prefirmada se toma de `Uri.AbsoluteUri`, nunca de `Uri.ToString()`.** `ToString()` desescapa el query
  (`%20` vuelve espacio, `%22` comilla) y deja una URL inválida por RFC 3986 en `response-content-disposition`. Un navegador la
  normaliza y descarga igual, así que los consumidores web nunca lo mostraron; un cliente HTTP estricto la rechaza (2026-09-06:
  a Meta, que descartó el mensaje de WhatsApp entero sin dejar un error en ningún log). Al aseverar sobre una URL firmada, mide
  `AbsoluteUri`, **no** `.Query` (conserva el escapado siempre, así que no puede ver el defecto) ni
  `Uri.UnescapeDataString(...)` (borra la diferencia entre un espacio literal y un `%20`).
- **Una URL prefirmada dentro de un `href` de un correo HTML se escapa con `WebUtility.HtmlEncode`**
  (`ExportReadyEmail`); en el cuerpo de texto plano va **cruda**, porque escaparla la rompe. Sus parámetros
  `X-Amz-*` se separan con `&`, y si llega cortada en el primer `&` o con `&amp;` literal R2 responde
  `400 InvalidArgument / Authorization`: es query string rota, **no** un problema de credenciales ni de permisos.
- **Eliminación de empresa en Storage: la guarda va por clase** (tarjeta 623). Quien **registra algo nuevo** o **decide solo** qué borrar
  pregunta `ITenantDeletionState`: `PaymentProofMoveProcessor` (marca el mensaje procesado sin mover,
  `AnAttachedProofOfATenantBeingDeletedIsNotMoved`), `StagingCleanupProcessor` en sus tres pasadas (la de subidas abandonadas excluye
  antes del `LIMIT`, `ManyAbandonedUploadsOfATenantBeingDeletedDoNotHoldBackTheOthers`), `UnreferencedFileSweep`
  (`AFileOfATenantBeingDeletedIsKeptAndTheOthersAreReleased`) y `HrDocumentOrphanSweep`, que no hereda de la base
  (`AnOrphanOfATenantBeingDeletedIsKept`). No pierden nada al saltarla: `StorageTenantDataPurger` se lleva filas y objetos. Quien
  **ejecuta un retiro que otro módulo ya pidió** queda eximido (`PaymentProofDetachProcessor`, `ProductImageReleaseProcessor` y los
  consumidores de retiro): saltarlo puede dejar pública una copia (`ADetachedCopyOfATenantBeingDeletedIsStillDeleted`,
  `AReleasedImageOfATenantBeingDeletedIsStillPurged`). Por lo mismo la pregunta no va en `UnreferencedFileReleaser` ni en
  `HrDocumentPurge`, que comparten barridos y retiros.
  **El retiro de un comprobante sin fila** (tarjeta 716): si la purga de la empresa se llevó la fila antes de que alguien registrara la
  copia pública, `PaymentProofDetachProcessor` borra la copia que nombra el evento sólo si ninguna `IPublicObjectReferenceProbe` la
  referencia, y sin sondas no borra: sin fila también puede ser el archivo de otra empresa
  (`TheCopyOfADetachedProofWhoseRowWasPurgedWithItsTenantIsDeleted`, `ADetachedCopyWithoutARowThatIsStillReferencedIsKept`,
  `WithoutPublicProbesTheCopyWithoutARowIsKept`).
- **Completar una subida de sistema pasa por `SystemUploadCompletion`** (Bootstrapper, tarjeta 731): `CompleteAsync` tiene el único `switch` sobre
  `SystemUploadOutcome` (un valor desconocido es «no existe») y `CompleteWithFileAsync` además lee el archivo verificado. Un adaptador nuevo sobre
  `IStorageSystemUploads` le pasa sus respuestas, no traduce el resultado por su cuenta.
