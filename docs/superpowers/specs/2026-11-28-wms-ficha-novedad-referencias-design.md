# WMS: la ficha de una novedad trae la URL de la evidencia y los números del ajuste y del conteo

Fecha: 2026-11-28. Estado: **aprobado por el owner en conversación (2026-11-28), con la ficha del ajuste incluida.** Tarjeta: <https://trello.com/c/TUn0ncxt>.
La pide el frontend de la bandeja de novedades (W2, <https://trello.com/c/aNG815Iw>).

## Por qué

La ficha de una novedad cuenta las fotos pero no puede mostrarlas. Además enlaza el ajuste y el conteo de verificación
sólo por id, sin número ni estado. Por la regla BFF, el frontend no arma esos datos.

## Lo verificado en el código (develop `42f29f599`)

- **Evidencia sin URL:** `IncidentEvidenceDto(FileId, Kind, RawValue)` está en `Incidents/IncidentDtos.cs:31`.
  `IWmsEvidenceLookup` (WMS → Storage, adaptado en `Bootstrapper/WmsEvidenceLookup.cs`) sólo dice qué ids son evidencia
  del tenant.
- **Ajuste y conteo sólo por id:** `IncidentDto` trae `AdjustmentId` y `VerificationTaskId`.
  - La tarea de origen ya viaja con número (`SourceTaskNumber`) y la compone `IncidentDtoComposer` con
    `IWarehouseTaskRepository`. Es el precedente.
  - No existe `GET /wms/adjustments/{id}`.
- **Firmar URLs:** Storage tiene `IObjectStorage.CreatePresignedDownloadUrlAsync`. Otros módulos ya devuelven URLs
  firmadas de lectura con un adaptador en Bootstrapper; el precedente es `QuotationFileLookup`.

## Diseño

### Contrato (sólo agrega campos)

- **`IncidentEvidenceDto.Url`** (`string?`): URL firmada de lectura de la foto.
  - Es `null` si el archivo todavía no terminó de subirse o ya no existe.
  - Vence con el plazo por defecto de Storage (`PresignedUrlMinutes`, hoy 5 minutos y configurable), como las demás URLs
    firmadas de lectura de la consola (`IssueDownloadUrl`). Al implementar se vio que no eran 15 minutos.
  - `POST /adjustments` pasa a devolver `Location` hacia `/adjustments/{id}`, ahora que esa ruta existe.
- **`IncidentDto` suma cuatro campos,** planos como `SourceTaskNumber`:
  - `AdjustmentNumber` y `AdjustmentStatus` (`Proposed`, `Approved`, `Posted` o `Rejected`, con su nombre), nulos si no
    hay ajuste;
  - `VerificationTaskNumber` y `VerificationTaskStatus` (el nombre del estado de la tarea), nulos si no hay conteo.
- **La fila de la bandeja (`IncidentSummaryDto`) no cambia:** la ficha es la que enlaza.
- **Sin rutas ni permisos nuevos.** Un frontend viejo ignora los campos.

### Cómo se arma

- `IWmsEvidenceLookup` gana `ReadUrlsAsync(tenantId, fileIds)`, que devuelve `fileId → url` sólo de los archivos
  `WmsEvidence` del tenant que están disponibles. Lo implementa el mismo adaptador de Bootstrapper sobre
  `IObjectStorage`, y se pide en una sola llamada por ficha.
- **El ajuste y la tarea de verificación se leen en el compositor,** en una lectura cada uno, con `tenantId`. Un id que no
  se encuentra deja número y estado en `null`, en vez de romper la ficha.
- **Sólo la ficha (`GET /incidents/{id}`) firma URLs.** Las respuestas de las acciones (revisar, resolver, rechazar)
  devuelven la misma ficha y también las traen, para que la pantalla no pierda las fotos al repintar.

### La ficha del ajuste (decisión del owner, 2026-11-28)

- **`GET /wms/adjustments/{id}`** devuelve el mismo `AdjustmentDto` que ya viaja en la lista (`AdjustmentDtoComposer`),
  para que el enlace de la novedad abra el ajuste y no la lista.
- **Permiso y errores:** el mismo permiso de la lista de ajustes (`WmsAuthorization` con el tenant). Un id de otro tenant
  o inexistente da 404 `wms.adjustment.not_found` (`WmsNotFound.Adjustment`), con el mismo criterio que la ficha de una
  novedad.

## Lo que no entra

- **La nota de la tarjeta sobre `CanBeRejected`:** el código sólo deja rechazar `SyncConflict` y el frontend sigue al
  código. Esto no lo cambia.

## Pruebas (TDD)

- **Unitarias del compositor:**
  - evidencia con y sin URL;
  - ajuste y conteo con número y estado;
  - un id que no se encuentra da `null`.
- **Integración, filtrada por nombre** (`IncidentApiTests`):
  - la ficha de una `CountVariance` con su ajuste trae número y estado;
  - la ficha de una novedad con verificación trae el número de la tarea;
  - una evidencia subida trae URL.

## Entrega

Comentar el contrato final en la tarjeta del frontend (W2, `aNG815Iw`).
