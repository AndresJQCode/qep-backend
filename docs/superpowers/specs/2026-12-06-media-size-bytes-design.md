# `media.sizeBytes` en los mensajes de Mensajería

- **Fecha:** 2026-12-06
- **Rama:** `feature/media-size-bytes` (desde `develop`)
- **Necesidad:** <https://trello.com/c/t8mQmp4f> (tarjeta Android de origen)
- **Contrato HTTP:** cambia, sólo para **sumar** un campo opcional (`media.sizeBytes`). Ninguna ruta, permiso ni código de error cambia.
- **Arquitectura:** sin cambio. Ninguna referencia nueva entre módulos, ninguna prueba de `tests/ArchitectureTests/` tocada.
- **Migración:** no. La columna `messaging.message_media.size_bytes` (`bigint`, nullable) existe desde `20261010003115_InitialMessaging`
  y ya está mapeada (`MessagingDbContext`, `media.Property(value => value.SizeBytes).HasColumnName("size_bytes")`).

## 1. Qué y por qué

Copia literal del pedido (descripción de la tarjeta):

> Qué y por qué. El rediseño de la app Android muestra la burbuja de documento con nombre, tipo y tamaño («Factura_10233.pdf · PDF · 220 KB»).
> `MediaDto` no expone el tamaño, aunque está guardado en `messaging.message_media.size_bytes`; la alternativa (leer `Content-Length` de
> `GET messaging/media/{id}`) obliga a descargar por cada burbuja. Viene de https://trello.com/c/t8mQmp4f.
> Contrato propuesto (verificado en el código): Hoy `public sealed record MediaDto(string Url, string MimeType, string? FileName, string? Caption);`
> en Modules.Messaging.Application/MessagingDtos.cs L122. Rutas que lo devuelven: GET /api/v1/tenants/{t}/messaging/conversations/{cid}/messages,
> los envíos (.../messages/media, .../messages/audio), búsqueda y tiempo real. Sin permiso nuevo. Campo nuevo: `media.sizeBytes: long | null`.
> Nulo = tamaño desconocido (p. ej. archivos públicos del chatbot o importados sin copia). Errores: ninguno nuevo. No cambia: url, mimeType,
> fileName, caption. Requisitos: que llegue también en los eventos de tiempo real del mensaje, para que la burbuja recién recibida muestre el
> tamaño. Decisiones pendientes del owner: ninguna.

### Lo que el código dice hoy (verificado en esta rama)

- **Un solo sitio construye `MediaDto`:** `MessageMapping.ToDto` (`Modules.Messaging.Application/MessagingSupport.cs` L253), desde
  `MessageRow.Media` (`MessageMediaRow(MimeType, FileName, PublicUrl)`, `IMessageQueries.cs` L31). Todas las rutas pasan por ahí:
  - hilo `GET …/conversations/{cid}/messages` (`ListMessages.cs` L72), con la fila de `MessageQueries.RowProjection`;
  - búsqueda `GET …/messaging/search` (`SearchMessages.cs` L104-105): `MessageSearch.cs` L100 usa la **misma** `RowProjection`, y el
    `MessageHitDto` copia el `Media` del `MessageDto`;
  - envíos `POST …/messages/media` (`SendMediaMessage.cs` L249-250) y `POST …/messages/audio` (`SendAudioMessage.cs` L172-173): arman la
    fila a mano con `new MessageMediaRow(...)` y la pasan por `OutboundGuards.ToDtoAsync`;
  - idempotencia (repetir `clientId` o un envío en vuelo): `OutboundGuards.ExistingRow` (`OutboundGuards.cs` L237) desde
    `ExistingOutbound`, que sale del SQL crudo de `OutboundMessages.ClaimAsync` (L79-88) y `FindByClientIdAsync` (L122-131).
- **El tiempo real no lleva `MediaDto`, y la descripción de la tarjeta en eso está vieja.** `MessagingEvent` (`IMessagingNotifier.cs` L23)
  sólo trae ids; `MessagingHubEventSink` (L6-10) manda `inboundMessage { conversationId, messageId }` y `conversationChanged
  { conversationId }`, y el cliente relee por HTTP «donde sigue la autorización». El hub de la app (`MessagingRealtimeEvents.InboundMessageAlert`)
  también es sólo ids, a propósito («the text of the message never leaves the server through a notice»). El requisito de tiempo real se
  cumple con la relectura del hilo, que ya trae `sizeBytes`: no hay evento que tocar.
- **De dónde sale `size_bytes`:**
  - saliente (adjunto, nota de voz, PDF de cotización o de Soporte, programado, archivo de chatbot): `OutboundMessages.UpsertMediaAsync`
    (L303-310) escribe `OutboundMedia.SizeBytes`, que es `long` obligatorio. **El archivo del chatbot sí trae tamaño**
    (`BotOutbound.cs` L155 pasa `stored.SizeBytes`): la tarjeta lo daba por nulo y no lo es;
  - entrante de WhatsApp o Instagram, y el historial de coexistencia: `InboundIngestion.InsertMediaAsync` (L339) **no** escribe
    `size_bytes`; lo escribe `MediaCopyProcessor.CopyOneAsync` (L46-52) al copiar a R2. Antes de la copia, si la copia falla o si se rinde,
    queda `NULL`.
- **Sin fila de medio** (`message_media` ausente): `row.Media` es `null` y `media` viaja `null`, como hoy. No cambia.

### Criterios de aceptación

1. Todo `media` de un `MessageDto` (hilo, búsqueda, respuesta de los envíos de adjunto y de nota de voz, y la de un `clientId` repetido)
   trae `sizeBytes`: el número de `messaging.message_media.size_bytes`, o `null` si la columna es `NULL`.
2. Un entrante cuyo medio todavía no se copió viaja con `sizeBytes: null`; después de la copia, con el largo que escribió la copia.
3. La respuesta del envío trae el mismo número que queda guardado en `size_bytes` (el del `OutboundMedia` del borrador).
4. `url`, `mimeType`, `fileName` y `caption` no cambian. No hay ruta, permiso ni código de error nuevo.
5. Tiempo real: sin cambio (sólo ids); la burbuja recién notificada obtiene `sizeBytes` al releer el hilo.

Prototipo: no aplica (sin pantalla en backend).
Necesidad: https://trello.com/c/t8mQmp4f

## 2. Diseño

Todo vive en el módulo **Messaging**; no se toca otro módulo.

| Pieza | Capa | Patrón |
| --- | --- | --- |
| `MediaDto` suma `long? SizeBytes` (posicional y **sin** valor por defecto), con un `<summary>` que explica el motivo BFF | Application (`MessagingDtos.cs`) | DTO de respuesta; el porqué del campo va en el DTO (regla BFF del `CLAUDE.md`) |
| `MessageMediaRow` suma `long? SizeBytes` (posicional y sin valor por defecto) | Application (`IMessageQueries.cs`) | fila de lectura del puerto `IMessageQueries` |
| `MessageMapping.ToDto` pasa `row.Media.SizeBytes` al `MediaDto` | Application (`MessagingSupport.cs`) | mapeo central único fila → DTO |
| `MessageQueries.RowProjection` lee `message.Media.SizeBytes` | Infrastructure (`MessageQueries.cs`) | proyección EF; la búsqueda la hereda |
| `ExistingOutbound` suma `long? MediaSizeBytes`; el SQL de `ClaimAsync` y `FindByClientIdAsync` selecciona `mm.size_bytes AS "MediaSizeBytes"`; `ExistingRow` (la clase privada) suma la propiedad; `OutboundGuards.ExistingRow` la pasa | Application + Infrastructure (`IOutboundMessages.cs`, `OutboundMessages.cs`, `OutboundGuards.cs`) | lectura de idempotencia, el mismo camino que ya trae `MediaFileName` |
| `SendMediaMessage` y `SendAudioMessage` arman su `MessageMediaRow` con el tamaño del `OutboundMedia` del borrador | Application | respuesta del envío = lo guardado |
| README § Mensajería, párrafo «Medios»: una frase sobre `media.sizeBytes` y cuándo es `null` | docs | el README describe los contratos HTTP |

**Por qué sin valor por defecto.** Con `= null` el compilador no avisa de un sitio que se olvide de pasarlo, y el campo saldría `null` sin
error justo en ese camino (el precedente es `ExistingRow`, que hoy no pasa `PublicUrl`). Obligatorio, el build lista todos los sitios.

**Por qué `long?` y no `long`.** El entrante sin copiar no tiene tamaño, y BFF pide explicar la ausencia con el valor, no inventar un `0`
(`ScheduledMediaDto` usa `?? 0`, pero ahí la columna siempre está llena; acá no).

Alternativas descartadas:

- **Camino corto: que el cliente lea `Content-Length` de `GET …/messaging/media/{id}`.** Una descarga (o un `HEAD` que hoy no existe) por
  burbuja; la tarjeta lo descarta y el BFF manda servir lo que la pantalla dibuja.
- **Camino corto: `SizeBytes = null` por defecto en `MediaDto` y `MessageMediaRow`.** Compila sin tocar los envíos ni la idempotencia y deja
  `null` en esas respuestas sin error (ver arriba).
- **Meter el `MediaDto` (o el tamaño) en el evento de tiempo real.** Rompe la decisión de que el sobre de `pg_notify` y el hub llevan sólo
  ids (autorización por HTTP, tope de 8000 bytes del canal); además el entrante recién llegado todavía no tiene tamaño.
- **Rellenar `size_bytes` en la ingesta desde el webhook.** El webhook de Meta no trae el tamaño del archivo; sólo se conoce al bajarlo.
- **Avisar por el hub cuando termina la copia** para que la burbuja recién recibida se redibuje con el tamaño: es comportamiento nuevo
  del tiempo real, fuera de este pedido. Queda como decisión pendiente del owner (§ 8, D-1).

## 3. Código a imitar

- `MediaDto.SizeBytes` con su `<summary>` BFF → `src/Modules/Messaging/Modules.Messaging.Application/MessagingDtos.cs` (los parámetros
  documentados de `MessageDto`, p. ej. `RetryDisabled` y `MediaState`; y `QuotationValidityDto.WithoutExpiry` como «la ausencia se explica con el valor»).
- `MessageMediaRow.SizeBytes` y la proyección → `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessageQueries.cs`
  (cómo entró `PublicUrl`, spec 2026-11-18).
- `ExistingOutbound.MediaSizeBytes` y el SQL de idempotencia → `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/OutboundMessages.cs`
  (cómo viaja `MediaFileName`: alias en el `SELECT`, propiedad en `ExistingRow`, argumento en `ToExisting`).
- Prueba unitaria del mapeo → `tests/Modules/Messaging/Modules.Messaging.UnitTests/MessageMappingTests.cs` (`RetryDisabledTravelsInTheDto`).
- Prueba unitaria de idempotencia → `tests/Modules/Messaging/Modules.Messaging.UnitTests/OutboundGuardsMediaTests.cs`
  (`AStoredDocumentComesBackWithItsFileNameAndCaption`).
- Pruebas unitarias de los envíos → `tests/Modules/Messaging/Modules.Messaging.UnitTests/SendMediaMessageHandlerTests.cs` y
  `SendAudioMessageHandlerTests.cs` (las aserciones `Assert.Equal(new MediaDto(...), message.Media)`).
- Integración del hilo → `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ThreadApiTests.cs`
  (`MediaLocationAndFailedMessagesHaveTheirShape`: webhook `InboundMedia`, `DrainDeliveriesAsync`, `ExecuteAsync` con un `UPDATE`).
- Integración de la búsqueda → `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/MessageSearchApiTests.cs`
  (`EachHitCarriesItsConversationContactCustomerAndConnection`; el fixture ya trae la imagen `w4` con leyenda «foto del pedido»).
- Integración del envío → `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/SendMediaMessageApiTests.cs`
  (`ADocumentAnswers201AsDocumentWithItsNameAndCaptionAndConsumesTheUpload` y `ARepeatedClientIdReturnsTheStoredMessageWithoutSendingAgain`).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: «Las APIs se construyen como backend for frontend… **y el motivo se escribe en el DTO**»; «Un
  total que no cierra se explica con un campo y no con una omisión» (acá: `sizeBytes: null` viaja, no se omite).
- `CLAUDE.md` § Reglas duras: TDD obligatorio (RED antes que GREEN, con evidencia literal); «No inventar»; «La autoridad es el código».
- `CLAUDE.md` § Reglas duras: «Un cambio de arquitectura lo autoriza el owner antes del merge … un contrato HTTP que cambia (ruta,
  **campo**, código de error o permiso) sin un spec aprobado». Este spec suma un campo: necesita el `APROBADO` del owner en la tarjeta.
- `CLAUDE.md` § Reglas duras: el `Up` de una migración nunca borra datos. No aplica en la práctica: **no hay migración**; si el
  implementador ve que `dotnet ef migrations add` genera algo, es un error de mapeo y se para.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición, nunca con `Set-Content` de PowerShell 5.1 (BOM y
  mojibake); `git diff --cached` sin mojibake antes de commitear.
- `CLAUDE.md` § Gotchas generales: un subagente en un worktree usa rutas absolutas del worktree y `Set-Location` al inicio de cada llamada.
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias e integración **filtrada por el nombre de sus pruebas**; nunca el gate.
- `.claude/rules/pruebas-y-entorno-local.md`: «La lógica nueva se prueba con pruebas unitarias…; un host con Postgres, sólo para lo que de
  verdad toca la base, el HTTP o el hub» (el mapeo y los envíos van en unitarias; la proyección EF y el SQL de idempotencia, en integración).
- `.claude/rules/pruebas-y-entorno-local.md`: los harness con pool piden su par con `RentAsync()`; los hosts del pool arrancan **sin
  workers** (por eso el medio entrante queda sin copiar y la prueba siembra el tamaño con un `UPDATE`, no esperando al `MediaCopyWorker`).
- `.claude/rules/pruebas-y-entorno-local.md`: `$env:Seed__Enabled = "false"` para correr la integración en esta máquina.
- `.claude/rules/messaging.md`: «Messaging no referencia Integrations, Customers ni Storage» (no se suma ninguna referencia).
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.23.0/docs/atajos.md`: la regla del camino largo y la lista de § 7.

## 5. Archivos

Modificar (código):

- `src/Modules/Messaging/Modules.Messaging.Application/MessagingDtos.cs` — `MediaDto` suma `long? SizeBytes` con su `<summary>` BFF.
- `src/Modules/Messaging/Modules.Messaging.Application/IMessageQueries.cs` — `MessageMediaRow` suma `long? SizeBytes`.
- `src/Modules/Messaging/Modules.Messaging.Application/MessagingSupport.cs` — `MessageMapping.ToDto` pasa `row.Media.SizeBytes`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessageQueries.cs` — `RowProjection` lee `message.Media.SizeBytes`.
- `src/Modules/Messaging/Modules.Messaging.Application/IOutboundMessages.cs` — `ExistingOutbound` suma `long? MediaSizeBytes` (y su línea en el `<summary>`).
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/OutboundMessages.cs` — los dos `SELECT` de idempotencia traen `mm.size_bytes`; `ExistingRow` y `ToExisting` lo llevan.
- `src/Modules/Messaging/Modules.Messaging.Application/OutboundGuards.cs` — `ExistingRow` pasa `existing.MediaSizeBytes` al `MessageMediaRow`.
- `src/Modules/Messaging/Modules.Messaging.Application/SendMediaMessage.cs` — la fila de la respuesta lleva `prepared.SizeBytes` (el mismo del `OutboundMedia`).
- `src/Modules/Messaging/Modules.Messaging.Application/SendAudioMessage.cs` — la fila de la respuesta lleva `media.SizeBytes` (el largo del audio guardado).
- `README.md` — § Mensajería, párrafo «Medios»: `media.sizeBytes` y cuándo viaja `null`.

Modificar (pruebas):

- `tests/Modules/Messaging/Modules.Messaging.UnitTests/MessageMappingTests.cs` — prueba nueva del mapeo con y sin tamaño.
- `tests/Modules/Messaging/Modules.Messaging.UnitTests/OutboundGuardsMediaTests.cs` — la idempotencia devuelve el tamaño guardado; las aserciones de `MessageMediaRow` pasan el tamaño.
- `tests/Modules/Messaging/Modules.Messaging.UnitTests/SendMediaMessageHandlerTests.cs` — las aserciones `new MediaDto(...)` esperan el tamaño guardado.
- `tests/Modules/Messaging/Modules.Messaging.UnitTests/SendAudioMessageHandlerTests.cs` — las aserciones `new MediaDto(...)` esperan el largo del audio.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ThreadApiTests.cs` — prueba nueva: el hilo trae `null` antes de la copia y el número después.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/MessageSearchApiTests.cs` — prueba nueva: el resultado con medio trae su tamaño.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/SendMediaMessageApiTests.cs` — aserciones de `sizeBytes` en el 201 y en el `clientId` repetido.

Cualquier otro sitio que el build marque al quitar el valor por defecto (dobles de prueba que arman `ExistingOutbound`, `MessageMediaRow`
o `MediaDto`) se ajusta en el mismo paso, pasando el tamaño real del caso y no un `null` de relleno.

Crear: ninguno. Migración: ninguna.

## 6. Pasos

Un solo bloque, un implementador. Cada paso es un commit (`feat(messaging): …` / `test(messaging): …`).

1. **Mapeo.**
   - RED: en `MessageMappingTests`, `AMediaCarriesItsStoredSizeAndNullWhenUnknown` — una fila `Document` con
     `new MessageMediaRow("application/pdf", "Factura_10233.pdf", null, 225280)` mapea a `media.SizeBytes == 225280`; la misma fila con
     `SizeBytes: null` mapea a `media.SizeBytes == null`, y `Url`, `MimeType`, `FileName` y `Caption` son los de hoy. El fallo esperado es de
     compilación (el constructor no existe): la evidencia es la salida de `dotnet build` del proyecto de unitarias.
   - GREEN: `MediaDto` y `MessageMediaRow` suman `long? SizeBytes` sin valor por defecto; `MessageMapping.ToDto` lo pasa;
     `MessageQueries.RowProjection` lo lee de `message.Media.SizeBytes`. Arreglar los sitios que el build marque en `src` (envíos e
     idempotencia, que se completan en los pasos 2 y 3: en este paso pueden pasar provisionalmente el valor correcto ya, no un `null`).
   - Cubre los criterios 1 y 4 en el mapeo.

2. **Respuesta de los envíos.**
   - RED: en `SendMediaMessageHandlerTests`, `AnImageIsCompressedUploadedToMetaStoredAsJpegSentAndItsStagingDeleted` (L63) y
     `ADocumentTravelsIntactWithAGenericMultipartNameItsRealNameInThePayloadAndTheQuotedContext` (L114) esperan
     `new MediaDto(…, SizeBytes: <largo de lo guardado>)`, tomado del `OutboundMedia` del borrador reclamado
     (`claim.Draft.Media!.SizeBytes`), y además afirman que es igual a ese valor. En `SendAudioMessageHandlerTests`,
     `AHappyVoiceNoteIsStoredUploadedSentAsVoiceAndCommittedWithTheMediaId` (L32) espera `SizeBytes` igual al largo del audio guardado.
   - GREEN: `SendMediaMessage` arma `new MessageMediaRow(prepared.MimeType, prepared.FileName, null, prepared.SizeBytes)`;
     `SendAudioMessage`, `new MessageMediaRow(mimeType, null, null, media.SizeBytes)`. Las demás aserciones `new MediaDto(...)` de esos dos
     archivos (L187, L526, L554) se actualizan con el mismo criterio.
   - Cubre los criterios 1 y 3 en la respuesta del envío.

3. **Idempotencia (`clientId` repetido o en vuelo).**
   - RED: en `OutboundGuardsMediaTests`, `AStoredMediaComesBackWithItsStoredSize` — un `ExistingOutbound` `Document` con
     `MediaSizeBytes: 225280` da `row.Media == new MessageMediaRow("application/pdf", "Cotización mayo.pdf", null, 225280)`, y uno con
     `MediaSizeBytes: null` da `SizeBytes == null`. Las dos pruebas existentes del archivo pasan el tamaño en sus `MessageMediaRow`.
     Fallo esperado: compilación.
   - GREEN: `ExistingOutbound` suma `long? MediaSizeBytes`; `OutboundGuards.ExistingRow` lo pasa; `OutboundMessages` lo selecciona
     (`mm.size_bytes AS "MediaSizeBytes"`) en `ClaimAsync` y en `FindByClientIdAsync`, con la propiedad en `ExistingRow` y el argumento en
     `ToExisting`. Ajustar los dobles que el build marque (p. ej. el que devuelve `ExistingOutbound` en
     `ARepeatedClientIdReturnsTheStoredBubbleWithFileNameAndCaptionWithoutTouchingR2OrMeta` y en
     `ARepeatedClientIdReturnsTheStoredVoiceNoteWithoutUploading`, que pasan a esperar el tamaño).
   - Cubre el criterio 1 en la respuesta idempotente (unitaria).

4. **Integración: hilo, búsqueda y envío por HTTP** (ejercen la proyección EF y el SQL crudo, que las unitarias no ven).
   - RED (escritas antes del GREEN de los pasos 1 y 3 si el implementador prefiere; si no, se escriben aquí y se comprueba el rojo
     revirtiendo temporalmente la línea de la proyección o del `SELECT`, y se deja la evidencia):
     - `ThreadApiTests.AMediaHasNoSizeUntilItIsCopiedAndThenTheStoredOne` (pool, `RentAsync`): un `InboundMedia` documento por webhook,
       `DrainDeliveriesAsync`; el hilo trae `media.sizeBytes` con `JsonValueKind.Null` (el host del pool no corre la copia). Luego
       `UPDATE messaging.message_media SET size_bytes = 225280 WHERE message_id = @id` y el hilo trae `225280`.
     - `MessageSearchApiTests.AHitWithMediaCarriesItsSize` (pool): con el fixture de siempre, `UPDATE … size_bytes = 4096` sobre el medio de
       `w4`; `q=foto` devuelve un resultado con `media.sizeBytes == 4096`.
     - `SendMediaMessageApiTests.ADocumentAnswers201AsDocumentWithItsNameAndCaptionAndConsumesTheUpload`: afirma
       `media.sizeBytes == pdf.Length`, igual a lo que la prueba ya lee de `mm.size_bytes`.
     - `SendMediaMessageApiTests.ARepeatedClientIdReturnsTheStoredMessageWithoutSendingAgain`: afirma que `second.media.sizeBytes` es igual a
       `first.media.sizeBytes` y no es `null` (ejerce el `SELECT` de idempotencia).
   - GREEN: lo de los pasos 1 y 3. Correr **sólo** esas cuatro pruebas, filtradas por nombre, con `$env:Seed__Enabled = "false"`:
     `dotnet test tests/Modules/Messaging/Modules.Messaging.IntegrationTests --filter "FullyQualifiedName~AMediaHasNoSizeUntilItIsCopiedAndThenTheStoredOne|FullyQualifiedName~AHitWithMediaCarriesItsSize|FullyQualifiedName~ADocumentAnswers201AsDocumentWithItsNameAndCaptionAndConsumesTheUpload|FullyQualifiedName~ARepeatedClientIdReturnsTheStoredMessageWithoutSendingAgain"`.
     Antes de lanzarla, mirar que no haya otra corrida (`Get-Process testhost, dotnet -ErrorAction SilentlyContinue`).
   - Cubre los criterios 1, 2 y 3 de punta a punta; el 5 queda cubierto porque la relectura del hilo es la que trae el campo.

5. **README.**
   - Sin prueba (documentación). En § Mensajería, párrafo «Medios», una frase: cada `media` trae `sizeBytes` (bytes de
     `message_media.size_bytes`); `null` mientras el entrante no se copió o si la copia se rindió; el saliente lo trae siempre.
   - Commit `docs(messaging): …`.

Al final del bloque: `dotnet build` de `src/Api` y las unitarias de `Modules.Messaging.UnitTests` completas (son rápidas). El gate
(`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama, no el implementador.

## 7. Atajos prohibidos

Base: `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.23.0/docs/atajos.md`. No hay ningún atajo aprobado en la tarjeta.

- `SizeBytes = null` por defecto en `MediaDto`, `MessageMediaRow` o `ExistingOutbound` para no tocar los envíos ni la idempotencia.
- Pasar `null` (o `0`) en la respuesta del envío o de la idempotencia en vez del tamaño guardado.
- Calcular el tamaño en `MessageMapping` o en el endpoint (p. ej. preguntando a R2) en vez de leer la columna: lógica en la capa
  equivocada y una llamada externa por burbuja.
- Meter el tamaño (o el `MediaDto`) en `MessagingEvent`, `inboundMessage` o `inboundMessageAlert`.
- Escribir `size_bytes` en la ingesta con un valor inventado, o una migración «por si acaso».
- Una prueba de integración por clase completa, el gate desde el implementador, o pruebas que sólo miran el status 201 sin afirmar `sizeBytes`.
- Esperar al `MediaCopyWorker` en una prueba del pool (no corre ahí): el tamaño se siembra con `UPDATE`.

## 8. Lo que queda al criterio del implementador

- El nombre exacto de las pruebas nuevas, si cuenta lo mismo que aquí y queda en inglés como las del archivo.
- El texto del `<summary>` de `MediaDto.SizeBytes`, si dice: es para la burbuja «nombre · tipo · tamaño» de Android sin descargar el
  archivo, y `null` = tamaño desconocido (entrante sin copiar o copia rendida), nunca `0`.
- El orden de los pasos 1-3 dentro del bloque y si el RED del paso 4 se escribe antes o después, siempre con evidencia literal de rojo y verde.
- Qué valor de tamaño usa cada prueba, mientras sea distinto de cero y salga de lo guardado (no un número que la prueba también inventa
  para el resultado esperado sin relación con el dato).

Fuera de su criterio (decisión pendiente del owner, no se implementa en esta rama):

- **D-1. El entrante recién llegado no muestra el tamaño en la primera relectura.** El `inboundMessage` sale al ingerir, y el cliente relee
  antes de que `MediaCopyProcessor` escriba `size_bytes`; nada avisa cuando la copia termina, así que la burbuja ve `sizeBytes: null` hasta
  la siguiente relectura (polling o abrir el hilo). El saliente no tiene este hueco. Opciones: (a) aceptarlo: Android muestra
  «nombre · tipo» sin tamaño cuando es `null`; (b) tarjeta aparte para que la copia emita `conversationChanged` al terminar (cambia el
  tiempo real y suma un `pg_notify` por medio copiado). Recomiendo (a) en esta tarjeta y (b) sólo si el owner la pide.
