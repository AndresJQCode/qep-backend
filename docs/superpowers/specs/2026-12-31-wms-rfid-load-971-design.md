# 971 - WMS: probar el tope de cuerpo y la carga de las etiquetas RFID

- **Tarjeta:** 971 (`[backend]`), https://trello.com/c/YoVEjJao · **Viene de:** 967, https://trello.com/c/Obn2qhsI
- **Rama:** `feature/wms-rfid-load-971` (sale de `develop` `330b2776a`)

## Qué y por qué

Pedido literal de la tarjeta:

> La 967 creó `POST /wms/rfid-tags/lookup` y `POST /wms/rfid-tags`. Funcionan y tienen pruebas, pero dos comportamientos sólo están comprobados leyendo el código.
> Pendientes:
> - Probar el 413 real del tope de 128 KB — `src/Modules/Wms/Modules.Wms.Api/RfidTagEndpoints.cs` (`TagsBodyMaxBytes`). No se hizo porque el tope lo aplica Kestrel y las pruebas de integración usan `TestServer`, que lo ignora: hoy sólo está probado que las dos rutas llevan el metadato (`RfidTagRoutesTests`). Hay que levantar la API con Kestrel.
> - Probar la carga — `src/Modules/Wms/Modules.Wms.Application/Warehousing/AssignRfidTags.cs`. Catalog se consulta antes del candado por empresa para no pedir otra conexión con él puesto, porque con muchas peticiones en espera se agotaba el pool del pod. No se hizo porque exige una prueba con un pool pequeño y peticiones simultáneas. Tampoco se midió un lote de 500 EPC: las pruebas de punta a punta llegan a 200.
>
> Criterios de aceptación:
> - CA-1: Un cuerpo de más de 128 KB a cada ruta, contra Kestrel, responde 413; queda escrito en el README qué cuerpo trae esa respuesta, y el lote válido más grande (500 EPC de 124 caracteres) pasa.
> - CA-2: Con un pool más chico que la cantidad de peticiones simultáneas de una misma empresa, con etiquetas de otra variante y sin `reassign`, todas responden y ninguna vence esperando conexión.
> - CA-3: El tiempo de asociar 500 EPC nuevos queda medido y escrito en la tarjeta.
>
> Decisiones pendientes del owner: ninguna.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

Por lectura, el código actual cumple los tres criterios: no se planea ningún cambio en `src/`. Son pruebas de caracterización; pasan a
la primera y el RED de cada una se saca con una mutación temporal (ver «Pasos»).

## Diseño

Sólo pruebas y documentación. Tres hosts propios sin workers (`new QepApiFactory(cadena, pooled: true)` sobre `StartDatabaseAsync()`),
uno por prueba.

**Kestrel.** `WebApplicationFactory.UseKestrel(0)` (.NET 10, paquete 10.0.16) escucha en `http://127.0.0.1:<puerto libre>` y se llama
antes de usar la fábrica. `ConfigureWebHost` del harness corre igual, así que el stub de autenticación, los headers y la ausencia de
CSRF no cambian. Lo que falla es `CreateUntrackedClient` (`tests/Shared/TestHostPool/PooledLease.cs`): usa `factory.Server`, que con
Kestrel lanza `NotSupportedException`, y por ahí pasan todos los ayudantes de `WmsApiHarness`. Se le agrega la rama de Kestrel: resuelve
`IServer` de `factory.Services`; si no es `TestServer`, el handler de abajo es un `SocketsHttpHandler` sin cookies ni redirecciones
propias. El resto de la cadena no cambia, y `ClientOptions.BaseAddress` ya trae la dirección real (la fábrica la actualiza al arrancar).

**El 413.** El enrutador pasa el metadato a Kestrel y la excepción sale al leer el cuerpo. El binder de minimal APIs la atrapa, pone el
estado que trae y no la relanza, tampoco en Development. Por eso no llega a `ApiExceptionHandler`: se espera un **413 con el cuerpo
vacío, sin `code` ni problem+json**. El binder corre antes que `IdempotencyKeyFilter` y después de la autorización: 403 gana a 413, y
413 gana a 428. Hay dos caminos y se prueban los dos: `Content-Length` declarado (se corta sin leer) y `Transfer-Encoding: chunked` (se
corta al pasar del tope). El cuerpo es JSON válido de un EPC relleno con espacios hasta 131 073 bytes: sin tope no daría 413. La petición
lleva `Expect: 100-continue`: el cliente espera a que el servidor conteste antes de mandar el cuerpo. No evita que lo escriba (lo hace
en los dos caminos); el 413 le llega igual: 1000 peticiones seguidas, 500 de ellas chunked, sin un solo reset (2026-12-31).

**El pool.** Antes de la transacción, cada petición abre y suelta conexiones una por una (módulos, recibo, membresía, Catalog, lectura
sin candado). Desde `BeginTransactionAsync` retiene una sola hasta el commit. Con 24 peticiones y `MaxPoolSize = 8`:

1. La prueba toma el candado de la empresa desde una conexión **ajena al pool del host** (la cadena sin tope es otro pool).
2. Lanza las 24 y espera a que 8 transacciones estén en cola detrás del candado: el pool está agotado y las otras 16 esperan conexión.
3. Suelta el candado. Quien lo recibe termina con la conexión que ya tiene, y la suelta para la siguiente.

Si Catalog se consultara bajo el candado, quien lo recibe pediría una novena conexión que nadie puede soltar, y vencería el `Timeout`.
Así el RED no depende del orden de llegada. El host no corre workers ni listeners, y nada más gasta ese pool; un par del pool de pruebas
usa hasta 4 conexiones y el candado de arranque va sin pool, así que 8 alcanza para arrancar.

**La medida.** Un `Stopwatch` alrededor del POST, después de uno de calentamiento, escrito con `TestOutputHelper`. Sin umbral.

Decisiones:

- Decisión tomada: levantar Kestrel con `UseKestrel(0)` y enseñarle `CreateUntrackedClient`; alternativa: una fábrica aparte o un `Process` con la API; se deshace con: quitar la rama del helper; fuente: XML docs de `Microsoft.AspNetCore.Mvc.Testing` 10.0.16, `WebApplicationFactory.cs` de `release/10.0` y `PooledLease.cs`.
- Decisión tomada: documentar el 413 sin cuerpo, tal como sale; alternativa: darle problem+json con un `code` propio, que es un contrato nuevo que la tarjeta no pide; se deshace con: una tarjeta que lo agregue; fuente: `RequestDelegateFactory.cs` de `release/10.0`, `ApiExceptionHandler.cs` y `Program.cs` (no hay `UseStatusCodePages`).
- Decisión tomada: pool de 8, 24 peticiones y `Timeout = 30` (la cola se espera hasta 10 s; con 15 quedaban unos 5 s para drenar y una máquina cargada daba un 500 falso, hallazgo de la revisión); alternativa: un pool de 2 o 3, más cerca de lo que el arranque necesita, o un `Timeout` corto, que vence por carga de la máquina; se deshace con: cambiar las constantes de la prueba; fuente: `WmsTestPoolTests` (4 conexiones por par), `StartupLock.cs` y `replicas-multiples-design.md` (100 por pod, sin tope propio).
- Decisión tomada: retener el candado desde afuera hasta ver el pool lleno; alternativa: sólo `Task.WhenAll`, que puede pasar con el defecto puesto; se deshace con: no aplica, es la prueba; fuente: `ReceivingLateCountLockTests.cs` y `AdvisoryLockQueue.cs`.
- Decisión tomada: medir dentro de la prueba del lote más grande, que corre siempre; alternativa: un arnés apagado como `MessagingReportSummaryMeasurement`, que nadie volvería a correr; se deshace con: quitar las líneas del cronómetro; fuente: ese archivo.

Límite conocido, fuera de esta tarjeta: si entre la lectura sin candado y el candado otra petición asocia el mismo EPC a otra variante,
el handler sí consulta Catalog bajo el candado (diseño de la 967). Con el pool agotado en ese instante, esa petición puede vencer. CA-2
habla de etiquetas RFID que ya eran de otra variante, y ahí no pasa. Se nombra en el comentario de cierre.

## Código a imitar

| Pieza | Imita |
| --- | --- |
| `RfidTagTestSupport.cs` | `tests/Modules/Wms/Modules.Wms.IntegrationTests/EquipmentTestSupport.cs` |
| Retener el candado desde una conexión aparte | `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/ReceivingLateCountLockTests.cs` |
| Cadena con `MaxPoolSize` | `tests/Modules/Automations/Modules.Automations.IntegrationTests/AutomationsApiHarness.cs` (`HostConnectionString`) |
| Host propio y su cierre | `WmsApiHarness.OpenAsync`, `DisposeOnFailureAsync` y `DisposeHostAsync` |
| Escribir la medida | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/MessagingReportSummaryMeasurement.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`: RED y GREEN con evidencia literal; pruebas filtradas por nombre; el implementador no corre el gate; Kiri en Windows
  (`-e DOCKER_HOST=npipe://./pipe/kiri`); commits con `Session:`; `.cs` sólo con la herramienta de edición.
- `.claude/rules/pruebas-y-entorno-local.md`: host propio con un comentario de una línea del motivo, una base propia por prueba,
  esperas de `pg_locks` acotadas a la base actual.
- `.claude/rules/wms.md`: con `RfidTagLock` puesto no se abre otra conexión.
- `docs/glosario.md`: «Etiqueta» es la de clientes. Aquí siempre «etiqueta RFID».

## Archivos

| Archivo | Cambio |
| --- | --- |
| `tests/Shared/TestHostPool/PooledLease.cs` | `CreateUntrackedClient` acepta una fábrica con Kestrel; la rama de `TestServer` queda igual |
| `tests/Shared/AdvisoryLockQueue.cs` | `WaitBehindAsync` recibe `long count = 1`, cuántas transacciones esperar; las llamadas actuales no cambian. Si vence, el mensaje dice cuántas se encolaron de cuántas |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/RfidTagTestSupport.cs` | Nuevo. Los ayudantes que hoy son privados de `RfidTagApiTests` (`Setup`, `ArrangeTagsAsync`, `TagsUrl`, `AssignRawAsync`, `AssignAsync`, `LookupRawAsync`, `LookupAsync`, `ReadAsync`), movidos sin cambios |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/RfidTagApiTests.cs` | Usa `RfidTagTestSupport`; ninguna prueba cambia |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/RfidTagKestrelTests.cs` | Nuevo. CA-1 y CA-3 |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/RfidTagPoolTests.cs` | Nuevo. CA-2 |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsApiHarness.cs` | `OpenAsync` recibe `withoutWorkers` y `kestrel`, en `false` por defecto |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsHost.cs` | `OpenKestrelAsync`: el host propio de `RfidTagKestrelTests`, con el cierre que ya tiene `WmsHost` |
| `README.md` («Etiquetas RFID», «Tope de cuerpo») | El 413 llega sin cuerpo ni `code`, el orden frente a 403 y 428 |
| `.claude/rules/pruebas-y-entorno-local.md` | Una viñeta: un límite que aplica Kestrel se prueba con `UseKestrel(0)`, `TestServer` lo ignora |
| `.claude/rules/wms.md` | En la viñeta de las etiquetas RFID, el nombre de la prueba que cuida el pool |

Nada en `src/`, sin migraciones ni paquetes nuevos.

## Pasos

1. **Mover los ayudantes** a `RfidTagTestSupport`. Sin prueba nueva: `RfidTagApiTests` sigue en verde.
2. **CA-1, el tope.** Prueba `ABodyOverTheLimitIs413WithoutABody` en `RfidTagKestrelTests`, un host y las cuatro combinaciones (dos rutas,
   `Content-Length` y chunked), con mensaje que diga cuál falló.
   - Afirma: 413, cuerpo vacío, y `wms.rfid_tags` y `wms.operation_receipts` sin filas. La misma forma con 131 072 bytes exactos y
     `Content-Length` responde 200 en `lookup`: el tope es ése y no otro. `RfidTagRoutesTests` fija la cifra.
   - Primer RED, real: `NotSupportedException` de `factory.Server`. Cambio: la rama de Kestrel en `CreateUntrackedClient`.
   - Después pasa sin tocar `src/`. RED por mutación: subir `TagsBodyMaxBytes` a `1024 * 1024`; las cuatro dejan de dar 413. Se revierte
     con Edit.
   - Si el cuerpo no llega vacío, manda lo observado: se corrige la afirmación, el README y este spec.
3. **CA-1 y CA-3, el lote más grande.** Prueba `TheLargestValidBatchPassesAndReportsItsTime`, con Kestrel.
   - Asocia un EPC de calentamiento. Luego cronometra 500 EPC nuevos de 124 caracteres y otros 500 nuevos de 24, los de una etiqueta
     RFID común.
   - Afirma: 200 y `assigned = 500` en los dos lotes, y `lookup` del primero devuelve 500. Escribe los dos tiempos en milisegundos; no
     afirma ninguno.
   - Pasa a la primera. RED por mutación: bajar `TagsBodyMaxBytes` a `32 * 1024`; el lote de 124 caracteres da 413. Se revierte con Edit.
   - Se corre con `--logger "console;verbosity=detailed"` y el implementador entrega los dos tiempos literales, con el equipo y el
     motor de contenedores. Quien cierra la tarjeta los escribe en ella.
4. **CA-2, el pool.** Prueba `RequestsWaitingForTheLockDoNotStarveItsHolder` en `RfidTagPoolTests`, con `TestServer`, y `count` en
   `WaitBehindAsync`.
   - Prepara: la etiqueta RFID es de una variante; host con `MaxPoolSize = 8` y `Timeout = 30`. Una conexión de
     `database.GetConnectionString()` toma `pg_advisory_xact_lock(AdvisoryLockNamespaces.Wms, hashtext(RfidTagLock.KeyFor(tenant)))`.
   - Lanza 24 `AssignRawAsync` hacia la otra variante, sin `reassign` y cada una con su llave; espera 8 en cola; suelta el candado.
   - Afirma: las 24 responden 200, con `assigned = 0` y un conflicto con la variante original, y hay 24 recibos nuevos.
   - Al cerrar, `NpgsqlConnection.ClearPool` de la cadena con tope: `TestDatabase` sólo suelta la suya.
   - Pasa a la primera. RED por mutación en `AssignRfidTagsHandler`: comentar el primer `if (!command.Reassign)` (la carga previa), de
     modo que Catalog sólo se consulte bajo el candado. Alguna respuesta tiene que ser 500 a los ~30 s: por el pool agotado, o
     por el tope de comando (30 s) de las que esperan el candado. Se revierte
     con Edit y se comprueba con `git diff -- src` vacío.
5. **Documentación:** README y las dos reglas.
6. **Cierre:** build de `src/Api`, `dotnet test` de Wms filtrado por `FullyQualifiedName~RfidTag` (unitarias e integración), una prueba
   que ya use `WaitBehindAsync` (`OrphanUserCleanupTests` o `PositionReportsToApiTests`, filtrada) y `git diff develop -- src` vacío.
   Las tres pruebas nuevas juntas deberían tardar cerca de un minuto, sin contar el contenedor.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 2, 3, 5 |
| CA-2 | 4 |
| CA-3 | 3 (y el comentario de cierre) |

## Atajos prohibidos

- Dar por probado el 413 con `TestServer`, con el metadato o con un middleware de prueba que cuente bytes.
- Cambiar `src/` para que una prueba pase, o dejar puesta una mutación.
- Probar el pool sólo con `Task.WhenAll`, o soltar el candado tras un `Task.Delay` en vez de ver las 8 en cola.
- Tomar el candado con una conexión del pool del host: al soltarla sobra una y el defecto puede no verse.
- Subir el pool, el `Timeout` o bajar las peticiones para que pase; reintentar una respuesta fallida.
- Afirmar un tiempo máximo en la medida, o escribir en la tarjeta un tiempo que no salió de la corrida.
- Copiar los ayudantes de `RfidTagApiTests` en las clases nuevas.
- Escribir en el README el cuerpo del 413 sin haberlo visto en la prueba.

## Lo que queda al criterio del implementador

- Los nombres de las pruebas y de los ayudantes privados, y los valores de EPC.
- Cómo arma el cuerpo relleno y la petición chunked, mientras sea JSON válido y pase del tope por un byte.
- Si el arranque de los hosts propios va en un ayudante de cada clase o en `RfidTagTestSupport`.
- La redacción del README y de las reglas.
- Si el arranque no cabe en 8 conexiones, subir el pool y las peticiones guardando la proporción de 1 a 3, y decirlo en el reporte.
