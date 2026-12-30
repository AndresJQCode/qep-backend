# 927 - Deuda del restaurante: salón y cuentas de mesa

- **Tarjeta:** https://trello.com/c/5oKmg5NS (`[backend]`) · **Viene de:** https://trello.com/c/FOLkOZ6l (905)
- **Rama:** `chore/restaurant-debt-927` · **Clase:** normal
- **Spec de origen:** `docs/superpowers/specs/2026-12-30-restaurant-floor-design.md`

## Qué y por qué

Cierra lo que dejó la revisión de la 905: la auditoría de una cuenta no dice en qué mesa pasó, un salón con piezas de más valida
una por una las que sobran, `MoveTo` tiene un parámetro muerto y hay carreras y errores sin prueba. No cambia rutas, permisos,
códigos de error, esquema ni migraciones.

Criterios de aceptación, copiados de la tarjeta:

- **CA-1.** La auditoría de mover nombra el cambio de mesa.
- **CA-2.** Con más piezas que el tope sólo se reporta el error del tope.
- **CA-3.** `MoveTo` no tiene parámetros sin uso.
- **CA-4.** Hay pruebas para los cuatro casos de concurrencia y errores: mover contra liberar a la vez, dos cuentas moviéndose a
  la misma mesa, y `restaurant.check.id_conflict` y `restaurant.check.closed` por HTTP.

Necesidad: https://trello.com/c/JIcuaSjm

Evidencia: ninguna

## Diseño

Términos del glosario: **Salón** (`Floor`), **Mesa** (`DiningTable`), **Cuenta de mesa** (`TableCheck`).

### Auditoría de abrir, mover y liberar (`Modules.Pos.Application/Restaurant`)

Los tres handlers llenan el `changedFields` que hoy va vacío. No cambian `IPosAuditPublisher`, la forma del payload ni las acciones.

| Acción | `changedFields` |
| --- | --- |
| `restaurant.check.opened` | `["tableId:<id de la mesa>"]` |
| `restaurant.check.moved` | `["tableId:<id de la mesa anterior>-><id de la mesa nueva>"]` |
| `restaurant.check.released` | `["tableId:<id de la mesa que queda libre>"]` |

- Los `Guid` van con su formato por defecto, como el `resourceId`.
- Mover guarda la mesa anterior en una variable **antes** de `check.MoveTo(table)`: después ya se perdió. Liberar lee
  `check.TableId`, que es la mesa donde está hoy, no `OpenedTableId`.
- Va en línea en cada handler: es una cadena por acción y no pide un ayudante.
- Se mantiene la regla de la 905: una repetición o una acción sin efecto no audita.
- `changedFields` se guarda como `jsonb` sin interpretar (`AuditProjectionWorker.ParsePayload`), así que ningún consumidor cambia.
  Las filas de auditoría ya guardadas quedan como están.

`Decisión tomada: auditar la mesa en las tres acciones (abrir, mover y liberar), no sólo en mover; alternativa: sólo mover, que es lo que exige el criterio; se deshace con: volver a [] en OpenTableCheck y ReleaseTableCheck; fuente: el pendiente de la tarjeta nombra las tres, y sin la mesa de apertura y de cierre el rastro de la cuenta queda incompleto.`

`Decisión tomada: formato tableId:<id> y tableId:<anterior>-><nueva>; alternativa: sólo el nombre del campo, ["tableId"], como Loans o Hr; se deshace con: cambiar la cadena en los tres handlers; fuente: Pos ya manda valores en changedFields (CreatePosSale.AuditFields, discount:…) y ChangeTenantStatus audita status:{from}->{to}. Sólo el nombre del campo no diría cuál mesa.`

`Decisión tomada: la mesa va por id, sin su nombre; alternativa: incluir TableName; se deshace con: sumar otra entrada a changedFields; fuente: DiningTable.Name es texto libre hasta 40 caracteres y puede traer el nombre de una persona, y la auditoría va sin datos personales. Costo aceptado: el id de una mesa ya quitada del salón no se resuelve a un nombre desde la auditoría.`

Tampoco van el mesero (`WaiterName`) ni los comensales: el actor ya viaja en `actorId`.

### Topes del salón (`ReplaceFloorLayoutValidator`)

El validador queda en dos partes dentro del mismo constructor:

1. **Primero, los tres topes:** `RuleFor` de `Zones`, `Tables` y `Elements` con su `Must(...)`, su `WithMessage` y su
   `OverridePropertyName` de hoy, sin el `NotNull`.
2. **Después, `When(command => WithinLimits(command.Layout), () => { … })`** con todo lo demás: medidas del local, `NotNull` de las
   tres listas, los tres `RuleForEach` y el `Custom` de los `id` repetidos. Las reglas de adentro no cambian, sólo se indentan.

Ayudantes privados, que usan las reglas del tope y el `When` para que la cuenta viva en un solo sitio:

```csharp
private static bool WithinLimits(FloorLayoutRequest layout) =>
    Fits(layout.Zones, RestaurantLimits.MaxZones)
    && Fits(layout.Tables, RestaurantLimits.MaxTables)
    && Fits(layout.Elements, RestaurantLimits.MaxElements);

// Una lista ausente la reporta NotNull, no el tope.
private static bool Fits<TPiece>(IReadOnlyCollection<TPiece>? pieces, int max) => pieces is null || pieces.Count <= max;
```

Con dos listas pasadas del tope salen los dos errores de tope y nada más. Dentro de los topes, la respuesta es la misma de hoy.

`Decisión tomada: un tope excedido corta todas las demás reglas del cuerpo, también las de otras listas y las medidas; alternativa: cortar sólo las piezas de la lista excedida; se deshace con: un When por lista; fuente: el criterio dice «sólo se reporta el error del tope», y el Custom de ids recorre las tres listas juntas.`

Descartadas: `ClassLevelCascadeMode = Stop` (camino corto: con un local angosto escondería los errores de las piezas, y hoy el
formulario los recibe juntos); `DependentRules` (cuelga de una sola regla y habría que anidar tres); cortar en el endpoint o en el
handler (saca la regla de forma del validador).

### `TableCheck.MoveTo` (`Modules.Pos.Domain/Restaurant`)

La firma queda `public bool MoveTo(DiningTable table)`. En `MoveTableCheckHandler`, `var now = clock.UtcNow;` pasa a la primera
línea de adentro del `if`, porque sólo lo usa la auditoría.

`Decisión tomada: quitar el parámetro; alternativa: usarlo para guardar una fecha de último movimiento; se deshace con: devolver el parámetro; fuente: el criterio, y una columna nueva no la pide nadie (la fecha del movimiento ya queda en occurredAt de la auditoría).`

### Pruebas de concurrencia (`Modules.Pos.IntegrationTests`)

No dependen de la suerte: una conexión aparte retiene un candado, las peticiones se forman detrás, la prueba confirma en
`pg_stat_activity` que están esperando y sólo entonces suelta con `RollbackAsync`.

- **Mover contra liberar:** se retiene la fila de la cuenta con `SELECT 1 FROM pos.table_checks WHERE id = @id FOR UPDATE`. Se lanza
  la primera petición, se espera a que haya 1 en la fila, se lanza la segunda y se espera a que haya 2. Postgres atiende esa fila
  en orden de llegada, así que cada caso tiene un solo resultado esperado.
- **Dos cuentas a la misma mesa:** se retiene la tabla con `LOCK TABLE pos.table_checks IN SHARE MODE`. Ese modo deja pasar los
  `SELECT … FOR UPDATE` y el `HasOpenAsync`, y frena el `UPDATE`: las dos peticiones ya pasaron la consulta previa con la mesa
  libre, y al soltar decide el índice `IX_table_checks_one_open_per_table`. Retener las filas no sirve: las dos esperarían antes de
  la consulta previa y a veces el choque saldría por ahí, sin tocar el índice.
- La espera usa `WaitUntilAsync`, que hoy es privado en `PosSaleApiTests`: se **mueve** a `PosApiHarness` como `public static`, sin
  cambiar su cuerpo. `PosSaleApiTests` ya importa el harness con `using static` y sus dos llamadas no cambian.
- El conteo es un ayudante privado nuevo de `RestaurantChecksApiTests`:

  ```sql
  SELECT count(*) FROM pg_stat_activity
  WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%table_checks%'
  ```

`Decisión tomada: carreras deterministas reteniendo un candado; alternativa: sólo Task.WhenAll, como TwoWaitersAtOnceOnlyOneOpensTheTable; se deshace con: quitar la conexión que retiene; fuente: PosSaleApiTests.ARetryWhileTheFirstSendIsInFlightWaitsForItAndLeavesOneSale y CustomerDataConsentsServiceTests.TwoConcurrentRecordsOfTheSameReplyKeepOneRow. Con WhenAll a secas la prueba puede pasar sin que las peticiones se crucen.`

### Convivencia con la 907

`feature/restaurant-rounds-907` (https://trello.com/c/BSttIP2Z) trabaja en paralelo sobre `TableCheck` y sus pruebas; al escribir este
spec no tenía commits propios. Para que el merge no choque: no se reordenan miembros de `TableCheck`, no se tocan `Release`, `Open`,
`ItemsCount`, los repositorios, `RestaurantEndpoints.cs` ni los DTO, y las pruebas nuevas van al final de su clase. El único cruce
esperable es de compilación: si la 907 suma llamadas a `MoveTo(table, now)`, quien mergee de segundo les quita el segundo argumento.

## Código a imitar

| Pieza | Archivo |
| --- | --- |
| Valores en `changedFields` del POS | `src/Modules/Pos/Modules.Pos.Application/CreatePosSale.cs` (`AuditFields`) |
| Formato `campo:anterior->nuevo` | `src/Modules/Tenancy/Modules.Tenancy.Application/ChangeTenantStatus.cs` |
| `When(..., () => { … })` en un validador | `src/Modules/Pos/Modules.Pos.Application/CreatePosSale.cs` (reglas de `payment`) |
| Retener, esperar y soltar | `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosSaleApiTests.cs` (`ARetryWhileTheFirstSendIsInFlightWaitsForItAndLeavesOneSale`) |
| `LOCK TABLE … IN SHARE MODE` para llegar al índice | `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerDataConsentsServiceTests.cs` (`TwoConcurrentRecordsOfTheSameReplyKeepOneRow`) |
| Errores de las cuentas por HTTP | `tests/Modules/Pos/Modules.Pos.IntegrationTests/RestaurantChecksApiTests.cs` (`MovingToAnOccupiedTableIsRejected`) |

## Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal de RED y GREEN; auditoría en la misma transacción; conventional commits con
  `Session: Despachador qep-backend` como último párrafo y sin `Co-Authored-By`; los `.cs` se editan con la herramienta de edición.
- `.claude/rules/quotations-pos-catalog.md`: los candados del restaurante van siempre salón → cuenta. Este cambio no los toca.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica va en unitarias y sólo lo que toca base o HTTP en integración; una espera
  sobre `pg_stat_activity` filtra por `current_database()`; el Postgres de prueba arranca con el harness.
- `CLAUDE.md` § Verificación: el implementador filtra por nombre de prueba y no corre el gate; en Windows la integración lleva
  `-e DOCKER_HOST=npipe://./pipe/kiri`.

## Archivos

| Archivo | Cambio |
| --- | --- |
| `src/Modules/Pos/Modules.Pos.Domain/Restaurant/TableCheck.cs` | `MoveTo` sin `now` |
| `src/Modules/Pos/Modules.Pos.Application/Restaurant/MoveTableCheck.cs` | Audita la mesa anterior y la nueva; `now` dentro del `if` |
| `src/Modules/Pos/Modules.Pos.Application/Restaurant/OpenTableCheck.cs` | Audita la mesa que se abrió |
| `src/Modules/Pos/Modules.Pos.Application/Restaurant/ReleaseTableCheck.cs` | Audita la mesa que quedó libre |
| `src/Modules/Pos/Modules.Pos.Application/Restaurant/ReplaceFloorLayout.cs` | Los topes van primero y cortan lo demás |
| `tests/Modules/Pos/Modules.Pos.UnitTests/Restaurant/TableCheckTests.cs` | Llamadas a `MoveTo` sin `Now` |
| `tests/Modules/Pos/Modules.Pos.UnitTests/Restaurant/TableCheckHandlersTests.cs` | Prueba de la mesa en la auditoría |
| `tests/Modules/Pos/Modules.Pos.UnitTests/Restaurant/ReplaceFloorLayoutValidatorTests.cs` | Pruebas de los topes |
| `tests/Modules/Pos/Modules.Pos.IntegrationTests/RestaurantChecksApiTests.cs` | Los cuatro casos de CA-4 |
| `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosApiHarness.cs` | Recibe `WaitUntilAsync` |
| `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosSaleApiTests.cs` | Pierde su copia privada de `WaitUntilAsync` |

## Pasos

Un commit por paso.

1. **`MoveTo` sin `now` (CA-3).** Quita `Now` de las cuatro llamadas a `MoveTo` en `TableCheckTests`
   (`MoveToChangesTheTableButNotTheOpenedTable`, `MovingToTheSameTableReturnsFalse`, `MovingAReleasedCheckIsRejected` e
   `IsReplayOfComparesTheOpenedTableAndTheWaiter`). El RED es de compilación (falta el argumento `now`). Luego cambia la firma y la
   llamada del handler.
2. **La mesa en la auditoría (CA-1).** Prueba nueva `EachAuditEntryNamesTheTable` en `TableCheckHandlersTests`: abre en
   `floor.Tables[0]`, mueve a `floor.Tables[1]` y libera, con el mismo montaje de `EachActionAuditsOnce`. Afirma que los
   `ChangedFields` de las tres entradas, en orden, son exactamente `tableId:<primera>`, `tableId:<primera>-><segunda>` y
   `tableId:<segunda>`. Que liberar diga la segunda prueba que no se usa `OpenedTableId`. RED: llegan listas vacías. Luego cambia los
   tres handlers.
3. **Los topes cortan lo demás (CA-2).** En `ReplaceFloorLayoutValidatorTests`:
   - `OverTheCapOnlyTheCapIsReported`, `Theory` con `zones` (31), `tables` (201) y `elements` (301). La lista excedida lleva todas
     sus piezas con `Id = Guid.Empty` y nombre de 41 caracteres, y el local va con `WidthM = 1.99m`. Afirma que los `PropertyName` de
     los errores son exactamente `[<lista>]`. RED: salen cientos de errores.
   - `TwoListsOverTheCapReportBothCaps`: 201 mesas y 301 elementos dan exactamente `tables` y `elements`.
   - `AtTheCapThePiecesAreStillValidated`: 200 mesas, la última con `Seats = 0`, dan exactamente un error, `tables[199].seats`
     (comparado sin distinguir mayúsculas, como `EachRuleFailsOnItsField`). Nace en verde: protege el borde del tope.

   Luego reordena el validador. `EachRuleFailsOnItsField` y `AValidLayoutPasses` siguen en verde sin tocarlas.
4. **Errores por HTTP (CA-4).** En `RestaurantChecksApiTests`:
   - `ReusingTheIdOfAnotherOpeningIsRejected`: con la cuenta abierta por el dueño en la Mesa 1, el mismo `id` en la Mesa 2 (dueño) y
     el mismo `id` en la Mesa 1 (otro mesero, con `InviteMemberAsync` como en `TwoWaitersAtOnceOnlyOneOpensTheTable`) responden 422
     `restaurant.check.id_conflict`. Queda 1 cuenta y la Mesa 2 sigue `Free`.
   - `MovingAReleasedCheckIsRejected`: abre, libera y mueve a la Mesa 2; responde 422 `restaurant.check.closed` y las dos mesas
     quedan `Free`.
5. **Carreras (CA-4).** Mueve `WaitUntilAsync` al harness y escribe en `RestaurantChecksApiTests`:
   - `MovingAndReleasingAtOnceAreServedOneAfterTheOther`, `Theory` con `releaseFirst` `true` y `false`:
     - `true`: liberar responde 200 y mover 422 `restaurant.check.closed`; 0 auditorías `restaurant.check.moved`.
     - `false`: mover responde 200 y liberar 200 con `Status` `Released` y `TableName` `Mesa 2`; 1 auditoría
       `restaurant.check.moved`.
     - En los dos: 1 auditoría `restaurant.check.released` (`AuditCountAsync`) y las dos mesas `Free` en `GET /floor`.
   - `TwoChecksMovingToTheSameTableOnlyOneArrives`: salón con una tercera mesa (`"Mesa 3"`, `x` 9) y una cuenta abierta en cada una de
     las otras dos. Las dos se mueven a la tercera; con las 2 esperando, se suelta. Una responde 200 y la otra 422
     `restaurant.table.occupied`. En `GET /floor` la tercera mesa tiene la cuenta que ganó, la que perdió sigue en su mesa y la otra
     mesa queda `Free`; hay 1 auditoría `restaurant.check.moved`.

Las pruebas de los pasos 4 y 5 cubren un comportamiento que ya existe, así que nacen en verde. Para tener su RED, rompe a propósito el
código, copia el fallo y deshazlo con Edit antes de commitear:

| Prueba | Qué se rompe |
| --- | --- |
| `ReusingTheIdOfAnotherOpeningIsRejected` | `TableCheck.IsReplayOf` devuelve `true` |
| `MovingAReleasedCheckIsRejected` (HTTP) | Se quita el chequeo de `Status` en `MoveTo` |
| `MovingAndReleasingAtOnce…` | `forUpdate: false` en `MoveTableCheck` (cae el caso `true`) y, aparte, en `ReleaseTableCheck` (cae el caso `false`: responde `Mesa 1`) |
| `TwoChecksMovingToTheSameTable…` | El valor de `OneOpenPerTableIndex` en `PosUnitOfWork` |

Si alguna prueba de los pasos 4 y 5 falla sin romper nada, encontró un defecto real: repórtalo con la salida literal antes de tocar
los candados.

Comandos: `dotnet test tests/Modules/Pos/Modules.Pos.UnitTests --filter "FullyQualifiedName~<Prueba>"` y, para integración,
`dotnet test tests/Modules/Pos/Modules.Pos.IntegrationTests --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri`.
Al final, una vez, `FullyQualifiedName~RestaurantChecksApiTests` y las dos pruebas de `PosSaleApiTests` que usan `WaitUntilAsync`
(`ARetryWhileTheFirstSendIsInFlightWaitsForItAndLeavesOneSale` y `TheRetryAnswers200WithTheOriginalSaleEvenIfThePriceChangedMeanwhile`).

## Atajos prohibidos

- Auditar sólo mover, o poner el nombre de la mesa, el mesero o los comensales en `changedFields`.
- Callar el parámetro con un descarte (`_ = now`) o una supresión en vez de quitarlo.
- `ClassLevelCascadeMode = Stop`, o filtrar los errores después de validar.
- Sincronizar las carreras con `Task.Delay` fijo, reintentos, o una afirmación que acepte cualquier resultado.
- Copiar `WaitUntilAsync` en vez de moverlo.
- Dejar commiteada una de las roturas de la tabla de RED.
- Reordenar o «limpiar» `TableCheck` y los handlers de paso: choca con la 907.

## Lo que queda al criterio del implementador

- Los nombres de los ayudantes privados y de las variables, y si la conexión que retiene el candado se extrae a un ayudante de la clase.
- Cómo arma cada `Theory` sus datos.
- El texto de los comentarios, cortos y en español.
