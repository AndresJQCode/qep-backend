# 998 - WMS: la novedad `SyncConflict` no guarda más texto del que midió el validador

- **Tarjeta:** 998 (`[backend]`, Deuda), https://trello.com/c/kFnqbFTN
- **Rama:** `feature/wms-sync-conflict-text-caps-998` (sale de `develop`, `18b9e82d3`, con la 997 adentro)
- **Viene de:** https://trello.com/c/nhpsOwZX y `2026-12-31-wms-count-lot-code-design.md` (997)

Rutas: `App/` es `src/Modules/Wms/Modules.Wms.Application/`; `UT/` es `tests/Modules/Wms/Modules.Wms.UnitTests/`; `IT/`,
`tests/Modules/Wms/Modules.Wms.IntegrationTests/`.

## Qué y por qué

Pedido literal de la tarjeta:

> Cuando una acción del operario llega con el reclamo perdido, `TaskIncidentRecorder` guarda el comando entero en `raw_payload` (jsonb) de la
> novedad `SyncConflict`. Los validadores miden el texto recortado, pero el comando lleva el crudo: un valor corto con megabytes de espacios a los
> lados pasa la validación y se guarda completo. Anterior a la 997, que lo corrigió sólo para `lotCode`.
>
> Pendientes:
> - `deviceId` en las acciones del operario: se mide con `Trim()` y viaja crudo; tampoco rechaza el carácter nulo (`\0`), que PostgreSQL no admite
>   — `OperatorTaskGuard.cs:74` (`MustBeADeviceId`). No se hizo porque lo usan todas las acciones del operario y la disponibilidad, fuera de los
>   archivos de la 997.
> - `overrideReason` de `confirm`: mismo caso — `ConfirmTaskLine.cs:54`.

| Criterio | Pasos |
| --- | --- |
| **CA-1.** Con el reclamo perdido, un `deviceId` o un `overrideReason` con espacios de más queda recortado en `raw_payload`, con una prueba que falle hoy. Referencia: `CountTaskLineCommand.From` recorta `lotCode`. | 2, 5 |
| **CA-2.** Un `deviceId` o un `overrideReason` con `\0` responde 422 `validation.failed`, no 500. | 3, 5 |
| **CA-3.** El hash de idempotencia de los cuerpos ya encolados no cambia (sale del DTO, no del comando). | 1 |
| **CA-4** (ampliación de este plan). Lo mismo para los demás textos libres que llegan a esa novedad: `note` y `serials` se guardan recortados; `note`, `serials` y `scannedCode` con `\0` responden 422. | 2, 3 |
| **CA-5** (ampliación de este plan). `note` y `rawCode` de la novedad suelta, y `lotCode`, `serial` y `rawCode` del conteo de recepción, con `\0` responden 422 `validation.failed` en su campo, no 500. | 3 |

Prototipo: ninguno

Necesidad: https://trello.com/c/wGTCYyvJ

Evidencia: ninguna

## Diseño

Cambio sólo en Application: sin migración, ruta, permiso, código de error, puerto ni módulo nuevos.

| Pieza | Capa | Patrón |
| --- | --- | --- |
| Cada `From` recorta los textos que su validador mide recortados | Application, `Tasks` y `Control` | `CountTaskLineCommand.From` (`lotCode`) |
| `SerialValidationExtensions.Trimmed`, la lista de series recortada | Application, `Inventory` | Extensión junto a `MustBeSerials` |
| `TextRules.HasNoNullCharacter`, el predicado del `\0`, y `MustNotHaveNullCharacter`, la regla de un texto | Application, raíz | `QuantityColumnRules` (regla de columna compartida) |
| Un eslabón más en la regla que ya existe de cada campo | Application | `HandlingUnitIds` en `DispatchOutboundOrderValidator` (dos `Must` en un `RuleFor`) |

### Qué textos llegan a `raw_payload`

`RecordSyncConflictAsync` sólo lo llama `OperatorLineRunner.RunCoreAsync`, y a éste llegan doce comandos. Todos son `RawCommand: command`.

| Comando (`action`) | `deviceId` | Otros textos libres |
| --- | --- | --- |
| `confirm` | sí | `overrideReason`, `serials` |
| `short` | sí | `note`, `serials` |
| `count` | sí | `lotCode` (ya hecho en la 997) |
| `location-full` | sí | `note` |
| `wrong-item` | sí | `note`, `scannedCode` |
| `take`, `pack`, `unpack` | sí | `serials` |
| `deliver`, `open-box`, `close-box`, `finish` | sí | ninguno |

Cómo queda cada texto:

| Texto | Hoy | Queda |
| --- | --- | --- |
| `deviceId`, `overrideReason`, `note` | Se mide recortado, se guarda crudo, `\0` sale como 500 | Recortado en `From`; `\0` es 422 |
| `serials` | Igual, por elemento | Cada una recortada en `From`; `\0` es 422 |
| `scannedCode` | `MaximumLength(128)` mide el crudo: no pasa de 128. `\0` sale como 500 | No se recorta; `\0` es 422 |
| `lotCode` | Hecho | Sólo cambia a usar el predicado compartido |
| `incidentType` | Tiene que ser exactamente un nombre del enum | Sin cambio |

El `\0` **no** lo quita `Trim()`: `char.IsWhiteSpace('\0')` es falso. Por eso la regla funciona igual sobre el texto ya recortado, también con el `\0` en los
extremos, y un `deviceId` que sea sólo `\0` no es «en blanco»: lo rechaza la regla nueva.

### Los demás usos de `deviceId` y los textos que van con él

- **`POST /rfid-counts`** tiene el mismo defecto por otro camino: `RfidCount.Create` guarda `command.DeviceId` sin recortar en `varchar(64)`, y uno de 60
  caracteres con 10 espacios delante pasa el validador y desborda la columna (500). Se recorta en `SubmitRfidCountCommand.From`.
- **`claim`, `next`, `PUT /me/availability`, extensión de turno, `POST /incidents` y despacho** no guardan el comando, y el dominio o el handler ya recortan
  (`WarehouseTask.RequiredDevice`, `OperatorAvailability.NormalizeDevice`, `OperatorShift.Extend`, `Incident.Report`, `LedgerActor` del despacho). No se
  tocan; reciben la regla del `\0` por `MustBeADeviceId`.
- **`POST` del conteo de recepción** (`RecordReceiptCountValidator`) no usa `MustBeADeviceId` porque ahí el dispositivo es opcional. `ReceiptCount.Record` e
  `Incident.Report` ya lo recortan y su `LateCount` arma un payload propio sin él; sólo le falta el `\0`.
- **Los demás textos de esas dos rutas** (CA-5): `note` y `rawCode` en `ReportIncidentValidator`; `lotCode`, `serial` y `rawCode` en
  `RecordReceiptCountValidator`. No llegan a `SyncConflict` y el dominio ya los recorta (`Incident.Report`, `ReceiptCount.Record`; `serial`, su `From`), así
  que no se recortan: sólo les falta el `\0`, que hoy sale como 500.
- **Las demás rutas con texto libre** (ampliación pedida en la revisión): resolver y rechazar una novedad (`note`, `lotCode`), proponer
  (`note`, `lines[].lotCode`, `lines[].capturedUom`) y rechazar (`note`) un ajuste, cancelar (`reason`) y aceptar en corto (`note`) un pedido
  de salida, el despacho (`carrierName`, `trackingNumber`), crear un movimiento o un almacenamiento (`note`) y el motivo del supervisor al
  pausar, asignar y cancelar una tarea o una línea. Tampoco se recortan. En `lines[].serials` de proponer un ajuste el `\0` ya lo rechaza
  `MustBeSerials`.

### Contrato

Ninguna ruta, campo ni código nuevo. Cambia una respuesta: un texto con `\0` pasa de 500 a 422 `validation.failed` con la clave del campo en `errors`
(`deviceId`, `overrideReason`, `note`, `serials`, `scannedCode`; en `POST /incidents`, también `rawCode`; en el conteo de recepción, `lotCode`, `serial` y `rawCode`; en las demás rutas, `reason`, `note`, `lotCode`, `carrierName`, `trackingNumber`, `lines[0].lotCode` y `lines[0].capturedUom`, según el cuerpo). Para la cola de la app es mejor: un 500 se reintenta y la frena.

Los DTO de la petición **no se tocan**: `IdempotencyKeyFilter` hashea el DTO enlazado (`RequestHasher`), con sus espacios. Lo que cambia es el comando, que
nadie hashea. Tampoco se corrigen las novedades ya guardadas.

Orden de las comprobaciones: el de hoy. El permiso de la ruta va antes del validador, y el validador antes del reclamo; un cuerpo con `\0` nunca deja novedad.

### Decisiones

- Decisión tomada: cada `From` recorta sus textos; alternativa: recortar en `TaskIncidentRecorder` recorriendo el JSON, o un ayudante para todos los comandos; se deshace con: quitar el `?.Trim()` de cada `From`; fuente: `CountTaskLineCommand.From` y la tarjeta, que lo nombra como referencia; recortar en el recorder dejaría al comando llevando algo distinto de lo que midió el validador.
- Decisión tomada: entran también `note` y `serials` (recorte y `\0`) y `scannedCode` (`\0`); alternativa: sólo `deviceId` y `overrideReason`; se deshace con: sus líneas en `From` y en el validador; fuente: los doce comandos que llegan a `OperatorLineRunner`, con el mismo hueco en el mismo camino.
- Decisión tomada: `scannedCode` no se recorta; alternativa: recortarlo en `From`; se deshace con: un `.Trim()` en `WrongItemTaskLineCommand.From`; fuente: `WrongItemTaskLineValidator` mide el crudo con `MaximumLength(128)`, así que ya guarda a lo sumo lo que midió, y recortarlo ampliaría lo que la ruta acepta.
- Decisión tomada: la regla del `\0` se agrega como otro `.Must` dentro del `RuleFor` que ya existe, con mensaje propio; alternativa: un `RuleFor` aparte, como `lotCode`; se deshace con: separarlo y actualizar el snapshot; fuente: `ValidationErrorKeyTests` guarda una línea por `RuleFor` (`handlingUnitIds`, con dos `Must`, tiene una sola), así que el snapshot no cambia.
- Decisión tomada: la regla del `\0` se comparte (`TextRules.MustNotHaveNullCharacter`, que recibe el nombre del campo) y la lista de series usa el predicado `HasNoNullCharacter`; alternativa: repetir `Must` y `WithMessage` en cada validador; se deshace con: volver a escribirlos en cada regla; fuente: `QuantityColumnRules.cs` y la revisión. La extensión es genérica en el tipo del texto, así que sirve para `string` y `string?` sin avisos; la lista no es un texto.
- Decisión tomada: la regla del `\0` llega también a las demás rutas de WMS con texto libre de la lista de la revisión, y a `trackingNumber`, `lines[].capturedUom` y `lines[].lotCode`; alternativa: dejarlas fuera por no llegar a `SyncConflict`; se deshace con: su `.MustNotHaveNullCharacter` en cada regla; fuente: la revisión de la rama (una tarjeta Deuda no genera otra) y los validadores, que ya tenían un `RuleFor` para cada campo.
- Decisión tomada: `SubmitRfidCountCommand.From` también recorta `deviceId`; alternativa: dejarlo por no ser la novedad `SyncConflict`; se deshace con: esa línea; fuente: `RfidCount.Create`, que lo guarda crudo en `varchar(64)` y responde 500.
- Decisión tomada: los comandos cuyo dominio ya recorta (`claim`, `next`, disponibilidad, turno, novedad suelta, despacho) no se recortan en `From`; alternativa: recortar en todos por uniformidad; se deshace con: un `?.Trim()` en cada uno; fuente: `WarehouseTask.RequiredDevice`, `OperatorAvailability.NormalizeDevice`, `OperatorShift.Extend`, `Incident.Report` y `DispatchOutboundOrder.cs`.
- Decisión tomada: el `deviceId` del conteo de recepción recibe la regla del `\0`; alternativa: dejarlo fuera por no usar `MustBeADeviceId`; se deshace con: ese `.Must`; fuente: CA-2 («un `deviceId` con `\0` responde 422») y `RecordReceiptCount.cs`.
- Decisión tomada: `note` y `rawCode` de `ReportIncidentValidator`, y `lotCode`, `serial` y `rawCode` de `RecordReceiptCountValidator`, reciben la regla del `\0` en su `RuleFor`, sin recorte nuevo; alternativa: dejarlos fuera por no llegar a `SyncConflict`; se deshace con: esos cinco `.Must`; fuente: una tarjeta Deuda no genera otra, PostgreSQL rechaza el `\0` en `text` y `jsonb`, e `Incident.Report`, `ReceiptCount.Record` y `RecordReceiptCountCommand.From` ya recortan.
- Decisión tomada: la lista `photoFileIds` no se acota en la novedad; alternativa: rechazar más de 5 distintas antes de mirar el reclamo; se deshace con: esa comprobación en los tres handlers; fuente: son guid y no texto libre, ningún validador los mide (`ResolveEvidenceAsync` los acota después), y rechazar antes cambiaría un 409 que deja novedad por un 422 que la pierde.

Alternativas de diseño descartadas:

- Un tope al tamaño del cuerpo de estas rutas: no arregla que se guarde más de lo medido y es un límite nuevo que nadie pidió.
- Un middleware que quite el `\0` de todo cuerpo: cambiaría en silencio lo que mandó el usuario y afecta a todos los módulos.
- Guardar en `raw_payload` sólo algunos campos: el supervisor tiene que ver lo que llegó (DA-48).

Risk: bajo. Sin migración, contrato nuevo ni cambios en el ledger. Lo delicado es no tocar los DTO (el hash de lo ya encolado): lo cubre el paso 1.

## Código a imitar

| Pieza nueva | Archivo |
| --- | --- |
| Recortar en `From` | `App/Tasks/CountTaskLine.cs` (`LotCode`) |
| `TextRules` | `App/QuantityColumnRules.cs` |
| `Trimmed` para las series | `App/Inventory/SerialResolver.cs` (`MustBeSerials`, `ResolveAsync`) |
| Dos `Must` con mensaje en un `RuleFor` | `App/Outbound/DispatchOutboundOrder.cs` (`HandlingUnitIds`) |
| Texto del mensaje del `\0` | `App/Tasks/CountTaskLine.cs` |
| Prueba de la novedad con dobles | `UT/Tasks/CountTaskLineHandlerTests.cs` (`ALostClaimKeepsTheScannedCode`) |
| Prueba de `confirm` con dobles | `UT/Tasks/OperatorTaskHandlersTests.cs` (`AStaleTokenIs409LeaseLost`) |
| Pruebas del validador y del hash | `UT/Tasks/CountTaskLineRequestTests.cs` |
| Pruebas HTTP | `IT/Tasks/TaskSyncConflictApiTests.cs` (`AConfirmationAfterReassignmentLeavesASyncConflict`) |

## Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; texto libre con validador y mapa `errors`; textos tuteando; `Session:` en cada commit; los `.cs` se editan con la
  herramienta de edición, nunca con `Set-Content`; el implementador no corre el gate.
- `.claude/rules/wms.md`: `request_hash` sale del DTO enlazado; toda acción del operario pasa por `OperatorLineRunner`; `SyncConflict` se guarda antes del 409 y
  ese `SaveChangesAsync` no se mueve; «`count` por código de lote» (el recorte va en `From`, no en el handler).
- `.claude/rules/pruebas-y-entorno-local.md`: un handler con dobles va en `UnitTests`; `RentAsync()` y Postgres sólo para lo que toca la base o el HTTP.
- `docs/glosario.md`: «novedad», «reclamo» y «dispositivo» no tienen entrada y este cambio no introduce un término; no se toca.

## Archivos

Crear:

- `App/TextRules.cs`: el predicado del carácter nulo.
- `UT/Tasks/SyncConflictTextTests.cs`: lo que queda en `raw_payload` para los doce comandos.
- `UT/Tasks/OperatorTextValidatorTests.cs`: el `\0` en cada texto.
- `UT/Tasks/ConfirmTaskLineRequestTests.cs`: el hash de un `confirm` ya encolado.
- `UT/FreeTextNullCharacterTests.cs`: el `\0` en los textos de las demás rutas, un caso por campo.

Modificar:

- `App/Tasks/OperatorTaskGuard.cs`: `MustBeADeviceId` rechaza el `\0`.
- `App/Inventory/SerialResolver.cs`: `Trimmed` y el `\0` en `MustBeSerials`.
- `App/Tasks/ConfirmTaskLine.cs`: `From` (`OverrideReason`, `DeviceId`, `Serials`) y la regla de `OverrideReason`.
- `App/Tasks/ShortTaskLine.cs`: `From` (`Note`, `DeviceId`, `Serials`) y la regla de `Note`.
- `App/Tasks/LocationFullTaskLine.cs`: `From` (`Note`, `DeviceId`) y la regla de `Note`.
- `App/Tasks/WrongItem.cs`: `From` (`Note`, `DeviceId`) y las reglas de `Note` y `ScannedCode`.
- `App/Tasks/CountTaskLine.cs`: `From` (`DeviceId`) y el predicado compartido en la regla de `LotCode`.
- `App/Tasks/TakeTaskLine.cs`: `From` (`DeviceId`, `Serials`).
- `App/Tasks/PackTask.cs`: los cuatro `From` (`DeviceId`; `Serials` en `pack` y `unpack`).
- `App/Tasks/DeliverTask.cs` y `App/Tasks/FinishPack.cs`: `From` (`DeviceId`).
- `App/Control/SubmitRfidCount.cs`: `From` (`DeviceId`).
- `App/Inbound/RecordReceiptCount.cs`: el `\0` en las reglas de `DeviceId`, `LotCode`, `Serial` y `RawCode`.
- `App/Incidents/ReportIncident.cs`: el `\0` en las reglas de `Note` y `RawCode`.
- `App/Incidents/ResolveIncident.cs` y `RejectIncident.cs`, `App/Control/ProposeAdjustment.cs` y `RejectAdjustment.cs`,
  `App/Outbound/CancelOutboundOrder.cs`, `AcceptShortOutboundOrder.cs` y `DispatchOutboundOrder.cs`, `App/Tasks/CreateMoveTask.cs`,
  `CreatePutawayTask.cs` y `SupervisorTaskActions.cs`: el `\0` en las reglas de sus textos.
- `App/Incidents/TaskIncidentRecorder.cs`: sólo el comentario de `RecordSyncConflictAsync`.
- `UT/Tasks/OperatorTaskHandlersTests.cs`: `confirm` con el reclamo perdido, por su handler.
- `UT/Control/RfidCountValidatorTests.cs`: el dispositivo recortado.
- `IT/Tasks/TaskSyncConflictApiTests.cs`: dos pruebas, y `deviceId` y `overrideReason` opcionales en su `ConfirmRawAsync`.
- `README.md`: el punto «`SyncConflict`».
- `.claude/rules/wms.md`: una regla junto a «`count` por código de lote».

No se tocan `TaskDtos.cs` ni los demás DTO, `OperatorLineRunner`, el código de `TaskIncidentRecorder`, el dominio ni
`tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`. `docs/estado.md` y su registro no van en la rama.

## Pasos

Un solo bloque y un implementador. Cada paso es RED y luego GREEN, con evidencia literal, y cierra con su commit.

**1. El hash de lo encolado queda fijo** (CA-3). En `ConfirmTaskLineRequestTests`, `AConfirmBodyWithSpacesKeepsItsHash`:

```csharp
var body = new ConfirmTaskLineRequest(
    Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"),
    Guid.Parse("33333333-3333-3333-3333-333333333333"), null, 2.5m, "  Bin lleno  ",
    new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero), "  zebra-01  ");
Assert.Equal(
    "68d0889cb8e10d75e17748bb427941577a9887eb4b4b7bc9b8ba048b70f33de7", RequestHasher.Hash("POST", "/wms/tasks/confirm", body));
```

El literal se calculó aparte, con el JSON escrito a mano (el mismo método reproduce el literal de `count` de la 997). Es de regresión: pasa **antes** de tocar nada, y se
guarda esa salida. Si no pasa, para: el literal no se recalcula con el código. Las pruebas del hash de `count` ya existen y no se tocan.

**2. El comando lleva lo que midió el validador** (CA-1, CA-4). Primero:

- En `OperatorTaskHandlersTests`, `ALostClaimKeepsTheTrimmedTexts`: con `ClaimedByCaller` y un `ConfirmTaskLineCommand.From` con otro `leaseToken`, `OverrideReason`
  de 5000 espacios + `Bin lleno` + 2 espacios y `DeviceId` de 5000 espacios + `zebra-01` → `TaskLeaseLostException`; la única novedad de `world.Incidents`
  es `SyncConflict`, y su `RawPayload` trae `overrideReason` `Bin lleno`, `deviceId` `zebra-01`, `action` `confirm` y no trae `leaseToken`.
- En `SyncConflictTextTests`, `NoActionStoresMoreTextThanWasMeasured`, `Theory` con el nombre de la acción (`confirm`, `short`, `count`,
  `location-full`, `wrong-item`, `take`, `deliver`, `open-box`, `pack`, `unpack`, `close-box`, `finish`). Un `switch` arma cada comando con su `From` y todos sus textos
  rodeados de 5000 espacios: dispositivo `zebra-01`, motivo `Bin lleno`, nota `Caja rota`, series `S1` y `S2`, lote `L1`; `scannedCode` va `7701` sin
  espacios, porque con ellos no pasaría su validador. Se pasa a `world.LineRunner().RunTaskAsync(new OperatorTaskRequest(...), ...)` con la tarea reclamada por `TaskWorld.Member`,
  otro `leaseToken` y una acción que falla la prueba si se llama. Afirma `TaskLeaseLostException`, `deviceId` `zebra-01` y que
  `RawPayload` no contiene dos espacios seguidos.
- En `SyncConflictTextTests`, `TheTextsOfAnActionKeepTheirValue`: el payload de `short` trae `note` `Caja rota` y `serials` `["S1","S2"]`.
- En `OperatorTextValidatorTests`, `ANullSerialIsAFieldError`: `take` con `Serials: [null!, "S1"]` → `From` no lanza y el único error es de `Serials`. Pasa hoy; falla si
  el recorte se escribe `serial.Trim()`.

Cambio, en cada `From` de la tabla:

```csharp
request.DeviceId?.Trim() ?? string.Empty,   // los doce comandos
request.OverrideReason?.Trim(),             // confirm
request.Note?.Trim(),                       // short, location-full, wrong-item
request.Serials.Trimmed(),                  // confirm, short, take, pack, unpack
```

```csharp
// SerialValidationExtensions. Un elemento nulo del cuerpo queda vacío, para que lo atrape MustBeSerials.
public static IReadOnlyList<string>? Trimmed(this IReadOnlyList<string>? serials) =>
    serials is null ? null : [.. serials.Select(serial => serial?.Trim() ?? string.Empty)];
```

En `ConfirmTaskLineCommand.From` va el comentario del porqué, como el de `LotCode`. Los `.Trim()` de los handlers y de `SerialResolver.ResolveAsync` se quedan: hay pruebas y
llamadores que arman el comando sin `From`.

**3. El carácter nulo es del campo** (CA-2, CA-4, CA-5). Primero, en `OperatorTextValidatorTests`, cada comando armado con su `From`. El `\0` se concatena en el cuerpo de la prueba
(`"zebra" + '\0'`), no en un `InlineData`:

- `ADeviceWithANullCharacterIsInvalid`: con el `\0` al principio, en medio, al final y solo → un único error, en `DeviceId`, en `confirm` y en `ChangeMyAvailabilityCommand`
  (estado `Available`, con bodega). Los demás usan la misma extensión.
- `AReceiptDeviceWithANullCharacterIsInvalid`: `RecordReceiptCountCommand` → un error, en `DeviceId`; con `null` es válido.
- `AnOverrideReasonWithANullCharacterIsInvalid`: `confirm` → un error, en `OverrideReason`.
- `ANoteWithANullCharacterIsInvalid`: `short`, `location-full` y `wrong-item` → un error, en `Note`.
- `ASerialWithANullCharacterIsInvalid`: `take` con `["S1", "S" + '\0']` → un error, en `Serials`.
- `AScannedCodeWithANullCharacterIsInvalid`: `wrong-item` → un error, en `ScannedCode`.
- `AStandaloneIncidentTextWithANullCharacterIsInvalid`: `ReportIncidentCommand` válido (`LocationMismatch`, nota `Caja rota`) con el `\0` en la nota → un error, en
  `Note`; en el código escaneado → un error, en `RawCode`; con `RawCode` nulo es válido.
- `AReceiptTextWithANullCharacterIsInvalid`: `RecordReceiptCountCommand` válido con el `\0` en uno de los tres → un único error, en `LotCode`, `Serial` o `RawCode`; con los
  tres nulos es válido.

Cambio:

```csharp
// App/TextRules.cs
/// <summary>PostgreSQL no admite el carácter nulo en text ni en jsonb: sin esta regla sale como 500. Trim() no lo quita.</summary>
internal static class TextRules
{
    /// <summary>Un nulo pasa: que sea obligatorio es otra regla.</summary>
    public static bool HasNoNullCharacter(string? text) => text is null || !text.Contains('\0', StringComparison.Ordinal);
}

// Y un eslabón más al final de cada regla existente, por ejemplo MustBeADeviceId:
.Must(TextRules.HasNoNullCharacter)
.WithMessage("El identificador del dispositivo tiene un carácter no válido.");
```

En `MustBeSerials` la condición es `serials is null || serials.All(TextRules.HasNoNullCharacter)`. En `CountTaskLineValidator` la regla de `LotCode` sólo cambia su lambda por el predicado.
Los cinco campos de CA-5 reciben el mismo eslabón, cada uno con su mensaje. `ValidationErrorKeyTests` tiene que seguir en verde **sin** tocar el snapshot; si pide una línea, quedó un `RuleFor` nuevo.

**4. El conteo por RFID** (el hermano de CA-1). Primero, en `RfidCountValidatorTests`, `TheDeviceTravelsTrimmed`: `SubmitRfidCountCommand.From` con 10 espacios + 60 caracteres
→ el validador lo acepta y `DeviceId` son los 60 caracteres. Cambio: `request.DeviceId?.Trim() ?? string.Empty`.

**5. De punta a punta** (CA-1, CA-2). Primero, en `TaskSyncConflictApiTests`, con `ArrangeReassignedAsync` y
`ConfirmRawAsync(..., string deviceId = "zebra-01", string? overrideReason = null)`:

- `AConflictStoresTheTextsTrimmed`: 5000 espacios a cada lado de los dos textos → 409 `wms.task.lease_lost`; el `raw_payload` leído de la base trae `zebra-01` y `Bin lleno`.
- `ATextWithANullCharacterIs422AndLeavesNoConflict`, `Theory` con `deviceId` y `overrideReason`: ese campo con `\0` → 422, `CodeOfAsync` `validation.failed`,
  `AvailabilityApiSupport.ErrorKeysAsync` devuelve sólo ese campo, y la tarea no tiene novedades.

Con los pasos 2 y 3 hechos pasan sin más código: su RED se corre **antes** del paso 2 (crudo guardado y 500) y se guarda. Se filtran por nombre:
`--filter "FullyQualifiedName~AConflictStoresTheTextsTrimmed|FullyQualifiedName~ATextWithANullCharacterIs422AndLeavesNoConflict"`.

Al final del bloque: `TaskSyncConflictApiTests` completa, `Modules.Wms.UnitTests` y `ArchitectureTests`.

**6. Documentación**, en un commit `docs:`. Sin prueba: no hay comportamiento.

- `README.md`, punto «`SyncConflict`»: la novedad guarda los textos sin los espacios de los extremos, y un texto con el carácter nulo responde 422 `validation.failed` y no
  deja novedad.
- `.claude/rules/wms.md`: una acción nueva del operario recorta en su `From` todo texto que el validador mida recortado, porque `OperatorLineRunner` guarda el comando entero; el `\0` va
  con `TextRules.HasNoNullCharacter` en la regla del campo; los DTO no se recortan, porque de ahí sale el hash.

## Atajos prohibidos

- Recortar en el DTO, en un `JsonConverter` o en el enlace del cuerpo: cambia el hash de lo ya encolado (409 `wms.idempotency_key_reused`).
- Recalcular el literal del hash con el código para que la prueba pase.
- Recortar en `TaskIncidentRecorder` o cortar el JSON a un largo: esconde que el comando lleva más de lo medido.
- Quitar el `\0` con `Replace` en vez de rechazarlo, o atrapar el error de PostgreSQL en el runner.
- Cambiar el validador para medir el crudo: rechazaría cuerpos encolados que hoy se aceptan.
- Arreglar sólo `confirm` porque es el que nombra la tarjeta: `deviceId` viaja en los doce comandos.
- Agregar un `RuleFor` nuevo y actualizar el snapshot para que pase.
- Escribir `serial.Trim()` sobre la lista sin mirar nulos: `[null]` pasaría de 422 a 500.
- Una prueba que compare el comando con `texto.Trim()`: el valor esperado es un literal.

## Lo que queda al criterio del implementador

- Cómo arma el `switch` de los doce comandos y qué ids usa; agrupar casos en `Theory`.
- El texto de los mensajes de `overrideReason`, `note`, `serials`, `scannedCode`, `rawCode`, `lotCode` y `serial`, en español y tuteando si se dirigen a alguien. Los mensajes en inglés que ya
  están no se traducen aquí.
- Nombres de variables locales, y si `RecordReceiptCount` se prueba en `OperatorTextValidatorTests` o en una clase de `UT/Inbound/`.
- La redacción de `README.md` y de `wms.md`, mientras digan lo del paso 6.
