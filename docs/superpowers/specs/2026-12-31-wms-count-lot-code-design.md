# 997 - WMS: contar por código de lote en una tarea «Contar» sin lote

- **Tarjeta:** 997 (`[backend]`), https://trello.com/c/nhpsOwZX
- **Rama:** `feature/wms-count-lot-code-997` (sale de `develop`, `5232d81a0`, con la 988 y la 991 adentro)
- **Viene de:** https://trello.com/c/cGzpoCCd y del cierre en 0 sin lote de `2026-12-31-wms-rfid-count-limits-design.md` (991)

Rutas: `App/` es `src/Modules/Wms/Modules.Wms.Application/`; `UT/` es `tests/Modules/Wms/Modules.Wms.UnitTests/`; `IT/`,
`tests/Modules/Wms/Modules.Wms.IntegrationTests/`.

## Qué y por qué

En una tarea «Contar» de un producto por lote que no dice cuál, si en el slot sí hay unidades el operario no puede registrarlas: `count` pide
`lotId` (guid) y la etiqueta sólo trae el código. Con aceptar el código, lo escanea y cuenta, sin ver existencias.

| Criterio | Pasos |
| --- | --- |
| **CA-1.** Con el `lotCode` de un lote existente de ese dueño y producto, el conteo se registra igual que con su `lotId`: misma respuesta, mismo lote en la línea y misma diferencia propuesta. | 3, 5 |
| **CA-2.** Un código que no existe para ese dueño y producto responde 422 con un código que la app distingue, y no registra nada. | 3, 5 |
| **CA-3.** Sin lote y con cantidad mayor que 0 sigue 422 `wms.lot.required`; un `lotCode` en blanco es «sin lote». | 3 |
| **CA-4.** Ni la respuesta ni el error dicen cuánto se esperaba ni qué lotes hay. | 3, 5 |
| **CA-5.** Contar con `lotId` y los cuerpos ya encolados (sin `lotCode`) no cambian, tampoco su hash de idempotencia. | 1, 3 |
| **CA-6.** Un `lotCode` mal formado, o junto con `lotId`, responde 422 `validation.failed` con `errors.lotCode`. | 2 |

Prototipo: ninguno

Necesidad: https://trello.com/c/wGTCYyvJ

Evidencia: ninguna

## Diseño

Cambio sólo en Application: sin migración, ruta, permiso, código de error, puerto ni módulo nuevos.

| Pieza | Capa | Patrón |
| --- | --- | --- |
| `CountTaskLineRequest.LotCode`, último y opcional, con `JsonIgnore` si es nulo | Application, `Tasks` | `SubmitRfidCountRequest.Placements` |
| `CountTaskLineCommand.LotCode`, último y opcional; `From` lo pasa tal cual | Application, `Tasks` | `From` de hoy |
| Reglas de `lotCode` en `CountTaskLineValidator` | Application, `Tasks` | `RecordReceiptCountValidator` |
| `TaskLotRules.FindByCodeAsync` | Application, `Tasks` | `TaskLotRules.EnsureLotAsync`, sobre `ILotRepository.FindAsync` |
| Resolver el código en `CountTaskLineHandler.ApplyAsync` | Application, `Tasks` | El handler que ya tiene las reglas de lote |

### Contrato

`POST /api/v1/tenants/{tenantId}/wms/tasks/{id}/lines/{lineId}/count`, mismos permisos y misma respuesta. Cuerpo:
`{ leaseToken, locationId, lotId?, quantityCounted, occurredAt, deviceId, lotCode? }`.

| Línea | `lotId` | `lotCode` | Resultado |
| --- | --- | --- | --- |
| Cualquiera | como sea | nulo, ausente, vacío o sólo espacios | Como hoy |
| Cualquiera | presente | con texto | 422 `validation.failed`, `errors.lotCode` |
| Cualquiera | nulo | más de 64 caracteres sin los espacios de los extremos, o con el carácter nulo (`\0`) | 422 `validation.failed`, `errors.lotCode` |
| Sin lote | nulo | existe para ese dueño y variante | Igual que con su `lotId`, también con 0 |
| Sin lote | nulo | no existe para ese dueño y variante | 422 `wms.lot.not_found`, también con 0 |
| Con lote fijo | nulo | el de la línea | 200 |
| Con lote fijo | nulo | otro, exista o no | 422 `wms.task.lot_mismatch` |
| De variante por serie | nulo | cualquiera | 422 `wms.serial.required`, como hoy |
| De variante sin seguimiento | nulo | cualquiera | Lo mismo que con `lotId`: si el lote existe se cuenta con él; si no, 422 `wms.lot.not_found` |

El código se compara como hoy lo hace `FindAsync`: exacto, con mayúsculas y minúsculas, después de quitar los espacios de los extremos (`Lot.Create`
los quita al guardar).

**Por qué 422 y no el 404 de hoy.** Un `lotId` ajeno responde 404 `wms.lot.not_found`, y eso no cambia. La app de bodega, leída en
`qep-android` (`develop`, `TasksApi.toTaskError` y `ConfirmationSender`), trata un 404 con ese código como «sin veredicto»: lo reintenta y frena la cola.
Con 422 y el mismo código lo toma como rechazo definitivo (`Rejections.kt` ya lo tiene en `FINAL`). Es además lo que pide la tarjeta: un 422,
reusando el código. En el repo ya hay un `…not_found` que sale como 422 cuando el dato viene en el cuerpo (`RenderLocationLabels.cs`).

**A ciegas.** El detalle es fijo: «Ese código de lote no existe para este producto. Revisa la etiqueta y vuelve a escanear.». No repite el código, no
lista lotes y no dice cantidades. Lo que se deduce es que ese código está o no registrado para el producto en la empresa, no que haya
existencias en el slot: un lote registrado sin saldo ahí también responde 200. Hace falta tener tomada la tarea, porque todo pasa después del
permiso del tipo y del lease.

### Orden de las comprobaciones

Todo como hoy; lo nuevo va en negrita:

1. Permiso de la ruta → validador (**con `lotCode`**).
2. `OperatorLineRunner`: clave, membresía, candados, tarea, permiso del tipo, lease, línea.
3. Tipo de tarea → quien reportó no cuenta → ubicación → serie.
4. **Si hay `lotCode`, se busca el lote.** Sin lote fijo y sin resultado: 422 `wms.lot.not_found`.
5. Lote fijo contra lo escaneado, **por id o por código**: 422 `wms.task.lot_mismatch`.
6. Sin lote: la regla de `wms.lot.required` y el cierre en 0. Con un código resuelto hay lote, así que no se mira el saldo.
7. `EnsureLotAsync`, sólo para un `lotId` del cuerpo (el resuelto por código ya cumple dueño y variante).
8. `task.RecordCount`, sin cambio.

**Candados:** ninguno nuevo. `FindAsync` es un `SELECT` sin `FOR UPDATE`, igual que `GetManyAsync`, con la fila de la tarea ya tomada. El orden de
`.claude/rules/wms.md` queda igual y `count` sigue sin tomar `count-key`.

### Idempotencia y `SyncConflict`

- **El hash sale del DTO enlazado, no del comando:** `IdempotencyKeyFilter` llama a `RequestHasher.Hash(método, ruta, IIdempotentRequest)`, que
  serializa `CountTaskLineRequest` con `JsonSerializerOptions.Web`. Un campo nulo nuevo agregaría `"lotCode":null`, cambiaría el hash y un
  reintento que cruce el despliegue recibiría 409 `wms.idempotency_key_reused`. Con `JsonIgnore(WhenWritingNull)` el texto es el de hoy.
- **La novedad `SyncConflict` guarda el comando** (`OperatorLineRequest.RawCommand` → `raw_payload`, sin `leaseToken`); no se hashea ni se compara:
  la repetición la detecta `operation_key`. Por eso el comando no lleva `JsonIgnore`. Con el código adentro, el supervisor ve qué escaneó el
  operario; un conteo viejo sólo suma `"lotCode": null`. Nadie lee ese campo del payload de un `count`.

### Despliegue

Aditivo, sin migración. Un pod viejo **ignora** `lotCode`: con cantidad mayor que 0 responde `wms.lot.required`, y con 0 en un slot vacío
cierra sin lote. Por eso la app que lo manda sale después de que el backend esté desplegado completo; va en la tarjeta de `[android]`.

### Decisiones

- Decisión tomada: un código que no existe responde 422 con el código `wms.lot.not_found`; alternativa: 404 con ese código, como el `lotId` ajeno, o un código nuevo; se deshace con: el `throw` de `CountTaskLineHandler`; fuente: la tarjeta (pide 422 y reusar el código), `TaskLotRules.cs`, `RenderLocationLabels.cs` y `ConfirmationSender.kt` y `Rejections.kt` de `qep-android`, que reintentan el 404.
- Decisión tomada: `lotId` y `lotCode` juntos son 422 `validation.failed` en `lotCode`; alternativa: que gane `lotId`, o aceptarlos si coinciden; se deshace con: esa regla del validador; fuente: la tarjeta («alternativa a `lotId`») y `CreatePutawayTaskRequest`, que exige uno solo de dos.
- Decisión tomada: un `lotCode` en blanco es «sin lote»; alternativa: 422 `validation.failed`; se deshace con: el `IsNullOrWhiteSpace` del handler; fuente: `ReceivingCountRules.cs` y `ProposeAdjustment.cs`.
- Decisión tomada: se quitan los espacios de los extremos y se compara exacto; alternativa: ignorar mayúsculas; se deshace con: otra consulta en `LotRepository`; fuente: `Lot.Create`, el índice único de `wms.lots` y los demás usos de `FindAsync`: `l1` y `L1` son dos lotes.
- Decisión tomada: con lote fijo, un código que no es el de la línea es `wms.task.lot_mismatch` aunque no exista; alternativa: `wms.lot.not_found`; se deshace con: el orden de los pasos 4 y 5; fuente: `CountTaskLine.cs`, que hoy responde así a un `lotId` cualquiera sin buscarlo.
- Decisión tomada: una variante sin seguimiento con `lotCode` se trata como con `lotId`; alternativa: 422 `wms.lot.not_allowed`; se deshace con: una rama en el handler; fuente: el requisito («igual que con su `lotId`») y que `count` hoy no responde ese código.
- Decisión tomada: un `lotCode` con `\0` es 422 `validation.failed`; alternativa: dejarlo pasar; se deshace con: esa condición del validador; fuente: PostgreSQL lo rechaza en `text` (22021) y en `jsonb`, y saldría como 500; `SearchMessages.cs` ya lo filtra.
- Decisión tomada: `JsonIgnore` en el DTO y no en el comando; alternativa: en los dos; se deshace con: el atributo; fuente: `IdempotencyKeyFilter.cs`, `RequestHasher.cs` y `TaskIncidentRecorder.RecordSyncConflictAsync`.

Alternativas de diseño descartadas:

- Una ruta para buscar lotes: le mostraría al operario qué lotes espera el sistema. La descarta la tarjeta.
- Resolver el código en el endpoint o antes de la transacción: revelaría si existe a quien no tiene tomada la tarea.
- Crear el lote si no existe: un conteo no da de alta lotes, y la tarjeta pide un error.

## Código a imitar

| Pieza nueva | Archivo |
| --- | --- |
| `LotCode` en el DTO | `App/Control/RfidCountDtos.cs` (`SubmitRfidCountRequest.Placements`) |
| Validación del código | `App/Inbound/RecordReceiptCount.cs` (`LotCode`, largo después del `Trim`) y `src/Modules/Messaging/Modules.Messaging.Application/SearchMessages.cs` (`\0`) |
| `FindByCodeAsync` | `App/Tasks/TaskLotRules.cs` (`EnsureLotAsync`) |
| 422 con un código `…not_found` | `App/Warehousing/RenderLocationLabels.cs` |
| Blanco es nulo, y `Trim` | `App/Inbound/ReceivingCountRules.cs` |
| Prueba del hash | `UT/Control/RfidCountValidatorTests.cs` (`ABodyWithoutPlacementsKeepsItsHash`) |
| Pruebas del handler con dobles | `UT/Tasks/OperatorTaskHandlersTests.cs` |
| Pruebas del validador | `UT/Tasks/CreateMoveTaskValidatorTests.cs` |
| Pruebas HTTP | `IT/Tasks/TaskCountRecordingApiTests.cs` (`CountingALotLineUsesTheScannedLot`) |

## Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; no inventar códigos; texto libre con validador y mapa `errors`; aislamiento por empresa en cada consulta;
  textos tuteando; `Session:` en cada commit; los `.cs` se editan con la herramienta de edición.
- `.claude/rules/wms.md`: el `Count` es a ciegas; `count` no toma `count-key`; un campo nuevo en un DTO cambia el hash de un reintento viejo; el recibo va
  antes de guardar; «Contar en 0 sin lote».
- `.claude/rules/pruebas-y-entorno-local.md`: un handler con dobles va en `UnitTests`; un host con Postgres, sólo para lo que toca la base o el HTTP;
  `RentAsync()`.
- `docs/glosario.md`: «lote» no tiene entrada y este cambio no introduce un término; no se toca.

## Archivos

Crear:

- `UT/Tasks/CountTaskLineHandlerTests.cs`: las reglas de lote del handler con dobles en memoria.
- `UT/Tasks/CountTaskLineRequestTests.cs`: el validador de `lotCode` y el hash de un cuerpo sin él.

Modificar:

- `App/Tasks/TaskDtos.cs`: `LotCode` en `CountTaskLineRequest` y su comentario.
- `App/Tasks/CountTaskLine.cs`: comando, `From`, validador y handler.
- `App/Tasks/TaskLotRules.cs`: `FindByCodeAsync`.
- `UT/Tasks/TaskWorld.Reads.cs`: `FakeLots.FindAsync` (hoy lanza `NotSupportedException`) y el seguimiento de la variante en `FakeProfiles`.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: la clave `lotCode` de `CountTaskLineValidator`, entre `deviceId` y `occurredAt`.
- `IT/Tasks/TaskApiSupport.cs`: `CountByCodeBody`, aparte de `CountBody`, que queda sin `lotCode` a propósito: es el cuerpo viejo.
- `IT/Tasks/TaskCountRecordingApiTests.cs`: contar por código y el código que no existe, por HTTP.
- `README.md`: la fila de `count`; los códigos al contar (`wms.lot.not_found` en 422 por `lotCode`; 404 por `lotId`); el punto «Cerrar en 0 sin lote».
- `.claude/rules/wms.md`: junto a «Contar en 0 sin lote», la regla de `lotCode` y su `JsonIgnore`.

No se tocan `LotRepository`, `TaskEndpoints.cs` (el 422 ya está declarado), `OperatorLineRunner`, el dominio ni los códigos de error. `docs/estado.md` y su registro
no van en la rama.

## Pasos

Un solo bloque y un implementador. Cada paso es RED y luego GREEN, con evidencia literal, y cierra con su commit. Un RED de compilación se prueba con el build.

**1. El campo no cambia el hash** (CA-5). Primero, en `CountTaskLineRequestTests`:

- `ABodyWithoutLotCodeKeepsItsHash`, con el literal independiente, calculado con el cuerpo de hoy:

```csharp
var body = new CountTaskLineRequest(
    Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"), null, 2.5m,
    new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero), "zebra-01");
Assert.Equal(
    "634df2f33644a563736ac2512a30b07198dbdda8a8bfe66b8483243c774954e7", RequestHasher.Hash("POST", "/wms/tasks/count", body));
```

- `ABodyWithALotIdKeepsItsHash`: lo mismo con `LotId` `33333333-3333-3333-3333-333333333333` →
  `a0c184ccfaf32d2f246d68563f94fb34e971244e7aea34cac0e2d6166f98a1e2`.
- `AnotherLotCodeIsAnotherOperation`: el cuerpo con `LotCode: "L1"` y con `LotCode: "L2"` no dan el mismo hash. No compila: es el RED.

Las dos primeras pasan **antes** de tocar el DTO (córrelas y guarda la salida: prueban que el literal es el de hoy). Después agrega el campo **sin** el
atributo y guarda su fallo; con el atributo, las tres en verde:

```csharp
public sealed record CountTaskLineRequest(
    Guid LeaseToken, Guid LocationId, Guid? LotId, decimal QuantityCounted, DateTimeOffset? OccurredAt, string? DeviceId,
    // Ausente cuando no viene, para que el hash de un conteo sin «lotCode» sea el de antes del campo.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? LotCode = null) : IIdempotentRequest;
```

**2. El validador** (CA-6). Primero, en `CountTaskLineRequestTests`, armando el comando con `CountTaskLineCommand.From`:

- `ALotCodeIsOptional`: nulo, `""` y `"   "` son válidos, también con `lotId`.
- `ALotCodeHasAtMostSixtyFourCharactersAfterTrimming`: 64 con espacios a los lados, válido; 65, error en `LotCode`.
- `ALotCodeWithANullCharacterIsInvalid`: `"L\01"` escrito como `"L" + '\0' + "1"` → error en `LotCode`.
- `TheLotIdAndItsCodeDoNotTravelTogether`: los dos con valor → un error, en `LotCode`.
- `ValidationErrorKeyTests` falla hasta agregar la línea al snapshot.

Cambio: `string? LotCode = null` al final de `CountTaskLineCommand` (así `QuantityColumnValidatorTests` compila igual), `From` lo pasa, y en el validador las
tres reglas sobre `command.LotCode`, con mensaje propio y en el estilo de los vecinos. El comando guarda el texto crudo; el `Trim` es del handler.

**3. El handler** (CA-1 a CA-5). Primero, en `CountTaskLineHandlerTests`, con `TaskWorld`, `WmsPermissions.CountPerform` agregado a `Permissions`, una
tarea `Count` tomada por `TaskWorld.Member` y la variante por lote, salvo que se diga otra cosa:

- `AScannedCodeCountsAsItsLot`: lote `L1`; `" L1 "` y 7 → línea `Done`, con el id de L1 y 7 contados.
- `AZeroWithAKnownCodeKeepsTheLot`: `L1` y 0 → la línea cierra **con** el lote, no «sin lote».
- `AnUnknownCodeIsRejectedWithoutSayingWhatThereIs`: existe `L1`; `"X"` con 7 y con 0 → `WmsDomainException` `wms.lot.not_found`; el mensaje no contiene
  `L1` ni dígitos; la tarea sigue `InProgress` y no hay `save` en `Log`.
- `TheCodeIsCaseSensitive`: existe `L1`; `"l1"` → `wms.lot.not_found`.
- `ABlankCodeIsNoLot`: `"  "` y 7 → `wms.lot.required`.
- `ALineWithALotOnlyAdmitsItsCode`: línea con `L1`; `"L1"` cuenta; `"L2"` (existe) y `"X"` (no existe) → `wms.task.lot_mismatch`.
- `AVariantWithoutTrackingCountsWithTheCodeOfAnExistingLot`: sin seguimiento; `L1` existente → la línea queda con L1; `"X"` → `wms.lot.not_found`.
- `ASerialVariantIsRejectedBeforeLookingAtTheCode`: por serie, `"X"` → `wms.serial.required`.
- `TheLocationIsCheckedBeforeTheCode`: otra ubicación y `"X"` → `wms.task.location_mismatch`.
- `ALotIdOfAnotherVariantIsStillNotFound`: `lotId` ajeno → `ResourceNotFoundException` `wms.lot.not_found` (regresión: pasa desde el inicio).

`IStockReadQueries` va `null!` donde no se consulta, como ya hacen las pruebas vecinas: con un lote resuelto el saldo no se lee. `FakeLots.FindAsync` filtra
`world.Lots` por empresa, dueño, variante y código exacto, como `LotRepository`.

Cambio:

```csharp
// TaskLotRules: el lote con ese código, del mismo dueño y variante; nulo si no existe. No bloquea nada.
public static async Task<Guid?> FindByCodeAsync(
    ILotRepository lots, Guid tenantId, Guid ownerId, Guid variantId, string code, CancellationToken cancellationToken);

// CountTaskLineHandler.ApplyAsync, después de la comprobación de serie:
var code = string.IsNullOrWhiteSpace(command.LotCode) ? null : command.LotCode.Trim();
var scanned = code is null
    ? command.LotId
    : await TaskLotRules.FindByCodeAsync(
        lots, command.TenantId, task.OwnerId.Value, line.RequireVariant(), code, cancellationToken);
if (code is not null && scanned is null && line.LotId is null)
{
    throw new WmsDomainException(
        WmsErrorCodes.LotNotFound, "Ese código de lote no existe para este producto. Revisa la etiqueta y vuelve a escanear.");
}

if (line.LotId is { } fixedLot && (code is not null || scanned is not null) && scanned != fixedLot.Value)
{
    // TaskLotMismatch, con el mensaje de hoy.
}

var lot = line.LotId?.Value ?? scanned;
```

El bloque de `LotRequired` no cambia. `EnsureLotAsync` sigue corriendo sólo con `line.LotId is null && command.LotId is { }`.

**4. Lo que ve el supervisor si se perdió el reclamo** (CA-1, no se pierde lo escaneado). Primero, en `CountTaskLineHandlerTests`,
`ALostClaimKeepsTheScannedCode`: otro `leaseToken` y `"L1"` → `TaskLeaseLostException`, y la única novedad de `world.Incidents` es `SyncConflict` con
`lotCode` `L1` y `action` `count` en `RawPayload`, sin `leaseToken`. Pasa con el cambio del paso 2; su RED se muestra quitando `LotCode` de `From`. Commit junto con el paso 3.

**5. De punta a punta** (CA-1, CA-2, CA-4). Primero, en `TaskCountRecordingApiTests`, con `ArrangeLotCountingAsync` (10 de L1):

- `CountingByLotCodeIsTheSameAsByItsId`: `CountByCodeBody(…, 7, "L1")` → 200; la línea de la respuesta trae el id de L1, y la línea del ajuste, −3 y ese lote.
  Los mismos valores que afirma `CountingALotLineUsesTheScannedLot` con el `lotId`.
- `ACodeThatIsNotOfThatProductIs422`: un lote `L2` de **otra** variante de la empresa; `"L2"` y 7 → 422 `wms.lot.not_found`; el `detail` no tiene dígitos; el
  cuerpo no contiene el id de L1 ni el de L2; la tarea sigue `InProgress` y no hay ajustes. Prueba el filtro real del repositorio.

Con el paso 3 hecho pasan sin más código de producto: su RED es contra el commit anterior al paso 3 (o con la resolución del código quitada a mano), y se guarda.
`CountByCodeBody(Guid token, Guid location, decimal counted, string lotCode)` manda sólo `lotCode`, sin `lotId`.

Al final: `TaskCountRecordingApiTests` y `TaskSyncConflictApiTests` completas, `Modules.Wms.UnitTests` y `ArchitectureTests`.

**6. Documentación** (README y `.claude/rules/wms.md`), en un commit `docs:`. Sin prueba: no hay comportamiento.

## Atajos prohibidos

- Agregar el campo sin `JsonIgnore`, o recalcular el literal de la prueba del hash para que pase: rompe los conteos ya encolados.
- Consultar `WmsDbContext` o escribir otra consulta de lotes: ya está `ILotRepository.FindAsync`.
- Copiar las comprobaciones de lote en una rama para `lotCode`: se resuelve a un id y sigue el camino de hoy.
- Validar el largo o el `\0` en el handler o en el endpoint: va en el validador, o el formulario no recibe `errors`.
- Atrapar el `ResourceNotFoundException` de `EnsureLotAsync` para volverlo 422, o cambiar el 404 del `lotId`.
- Poner el código escaneado, los lotes que hay o el saldo en el mensaje «para ayudar».
- Seguir como «sin lote» cuando el código no existe: con 0 cerraría la tarea y escondería lo que el operario sí escaneó.
- Agregar `lotCode: null` a `CountBody`: las pruebas de hoy dejarían de ser las del cuerpo viejo.
- Una prueba que afirme cuántas veces se llamó a `FindAsync`.

## Lo que queda al criterio del implementador

- Cómo expone `TaskWorld` el seguimiento de la variante, y si la tarea `Count` con lote fijo sale de un ayudante nuevo o se arma en la prueba.
- Una regla con tres condiciones o tres reglas en el validador, y el texto de sus mensajes.
- Nombres de variables locales y agrupar casos en `Theory`.
- La redacción de README y de `wms.md`, mientras digan lo de «Contrato», el motivo del 422 y el `JsonIgnore`.
