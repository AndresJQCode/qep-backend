# Cuatro pruebas de integración intermitentes (tarjeta 579)

Tarjeta: <https://trello.com/c/c0miBxVY>. Rama: `fix/flaky-integration-tests-579`, desde `develop` `08027a3c1`.

## 1. Qué y por qué

Criterios de aceptación (copiados de la tarjeta):

- Cada prueba tiene su causa escrita en esta tarjeta.
- Cada una pasa en tres corridas seguidas de la suite completa, o queda aislada de lo que la hacía intermitente.

Prototipo: no aplica
Necesidad: ninguna
Evidencia: ninguna (no cambia UI ni API)

Copia literal del pedido:

> 579 - [backend] Deuda: cuatro pruebas de integración intermitentes (roja ajena)
> Pendientes:
> - `Modules.Messaging.IntegrationTests.ExternalApiSurfaceTests.TheKeyLimitIsSharedAcrossTwoHosts` y `TheIpLimitIsSharedAcrossTwoHosts` (tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ExternalApiSurfaceTests.cs ~182-230): en la suite completa esperaban `TooManyRequests` y recibieron `OK`; repetidas solas pasan las dos. Averiguar qué las hace depender del orden o de la carga.
> - `Modules.Wms.IntegrationTests.Availability.AutoAssignmentEngineTests.LosingTheSignalReleasesTheOfferAndItGoesToSomeoneElse` (AutoAssignmentEngineTests.cs:364): falló con `Npgsql.NpgsqlException : Received unknown response H for SSLRequest` en `WmsApiHarness.SeedTenantAsync` (WmsApiHarness.cs:91); repetida sola pasa. Parece de infraestructura (la conexión llegó a otro proceso), no confirmado.
> - `Modules.Quotations.IntegrationTests.WmsOrderPackedConsumerTests.AFailedPackedEventWaitsForTheRetryCurveAndIsAppliedWhenItsClaimExpires` (WmsOrderPackedConsumerTests.cs:348-371): `Assert.True()` falló en la suite completa y pasó repetida sola. Probable dependencia del tiempo.
> Por qué son ajenas: fallaron en la suite completa del 2026-12-19 (commit 8bf1d3959, 60 rojas, en el Mac con Docker Desktop) y pasaron aisladas.
> Criterios de aceptación:
> - Cada prueba tiene su causa escrita en esta tarjeta.
> - Cada una pasa en tres corridas seguidas de la suite completa, o queda aislada de lo que la hacía intermitente.
> Decisiones pendientes del owner: ninguna.
> Prototipo: no aplica. Necesidad: ninguna. Términos: ninguno.

**Qué criterio se cumple.** Un agente no puede correr tres veces la suite completa en este PC: el owner la corre a mano
en el Mac, y en horas de trabajo no se lanza en el PC (`CLAUDE.md` § Verificación). Por eso este plan apunta a la segunda
rama del criterio: cada prueba **queda aislada** de lo que la hacía intermitente. Las tres corridas seguidas quedan como
verificación del owner en la próxima suite del Mac.

## 2. Diseño

### 2.1 Messaging: `TheKeyLimitIsSharedAcrossTwoHosts` y `TheIpLimitIsSharedAcrossTwoHosts`

**Causa A (confirmada en el código): las requests pueden correr antes de que el host tenga Valkey, y entonces cada host
cuenta en su memoria.**

- `src/Bootstrapper/Valkey/ValkeyConnection.cs:98-122`: `StartAsync` espera el primer connect con un tope de 2 s
  (`StartupConnectTimeout`). Pasado el tope, el host arranca igual y el connect sigue en segundo plano
  (`AttachWhenConnectedAsync`); mientras tanto `Multiplexer` es `null`.
- `src/Bootstrapper/Valkey/ValkeyGateway.cs:34-37`: sin multiplexer conectado, `TryAsync` vuelve al instante con
  `Fallback(NotConnected)`. Lo mismo si la operación pasa de `OperationTimeoutMs` (líneas 44-59).
- `src/Bootstrapper/Valkey/RateLimiting/ValkeyFixedWindowRateLimiter.cs:96-99`: sin éxito, la partición usa un
  `FixedWindowRateLimiter` **de memoria, por host**.
- Con eso, la prueba (cupo 2) cuenta 1 en el host A, 1 en el B y 2 en el A: la tercera sale `200`. Es exactamente el
  síntoma de la tarjeta. Sola, el contenedor y el host conectan en menos de 2 s y pasa; con la suite completa en el Mac
  (60 rojas, Docker Desktop cargado), el connect o una operación pasan del tope.
- La prueba no comprueba en ningún momento que las requests se contaron en Valkey: asume la precondición. El comentario de
  `ExternalApiSurfaceTests.cs:66-68` ya vio el caso del tope por operación y lo atacó subiendo `OperationTimeoutMs` a
  2000; el del connect quedó abierto.
- Qué variante (connect de arranque o una operación lenta) pasó el 2026-12-19 no se puede saber sin el log de esa corrida:
  **hipótesis** la del connect, porque cada prueba arranca su Valkey (`ValkeyTestServer.StartAsync`) justo antes de los
  dos hosts.

**Causa B (confirmada en el código, menos probable): la ventana se corta con el reloj real.**
`ValkeyFixedWindowRateLimiter.cs:86-88` alinea la ventana al minuto Unix con `TimeProvider.GetUtcNow()`. La prueba se
aleja del corte con `AwayFromTheMinuteBoundaryAsync` (líneas 232-241: si faltan menos de 10 s, espera al minuto
siguiente). Si las tres requests tardan más de esos ≥10 s con la máquina cargada, caen en dos ventanas y la tercera sale
`200`.

**Arreglo.**

1. **Esperar por estado, no por tiempo, a que los dos hosts tengan Valkey** antes de la primera request: un registrador
   de métricas de la prueba, filtrado por `Meter.Scope` del `IMeterFactory` de cada host (patrón de
   `WebhookDiscardRecorder`), lee el gauge `qep.valkey.connected` (`ValkeyMetrics.cs:38-41`) con
   `MeterListener.RecordObservableInstruments()` hasta que valga 1 en los dos hosts, con un tope y un mensaje que nombra
   el host que no conectó. El mismo registrador escucha `qep.valkey.fallbacks` del área `rate_limiting`.
2. **Afirmar la precondición** al final de cada prueba: cero respaldos del área `rate_limiting` en los dos hosts. Si una
   operación pasa del tope por carga, la prueba falla diciendo «el limitador cayó a memoria» y no «esperaba 429, llegó
   200», que es lo que hizo perder la pista.
3. **Fijar el reloj de la ventana en los dos hosts**: un `TimeProvider` que sólo sobrescribe `GetUtcNow()` con el inicio
   de un minuto; lo demás (timestamps, timers) lo resuelve la clase base con el reloj real, como el
   `FixedClock : TimeProvider` de `SharedRateLimitPartitionsTests.cs:118-121`. Se crea **una vez** en `ArrangeAsync`
   cuando hay Valkey y esa misma instancia se registra en `ConfigureTestServices`; el segundo host la hereda porque
   `WithWebHostBuilder` encadena la configuración (calcularla dentro de la lambda daba a cada host su propia ventana). Con eso
   `AwayFromTheMinuteBoundaryAsync` sobra y se borra. Cada prueba tiene su propio contenedor de Valkey, así que dos pruebas
   con el mismo inicio de ventana no comparten clave.

**Qué más lee ese `TimeProvider` (verificado en `src/`, 2026-12-20, revisión de la rama).** `SharedRateLimitPartitions` es
interno y recibe el `TimeProvider` del singleton de DI (`ValkeyServiceCollectionExtensions.cs:64`), así que el reloj fijo
cambia para todo el host. Consumidores con `GetUtcNow()`: cachés de permisos, sesiones y parámetros legales, presencia,
`LocalRealtimePresence`, throttle de login del comprador, `SiigoTokenCache`, `InvoiceBatchWorker`. Con un instante fijo una
entrada no vence; la prueba dura segundos, no tiene datos de esos módulos y de las áreas de Valkey sólo está prendida la de
limitadores. Con `GetTimestamp()`/`GetElapsedTime()` (`CampaignDispatchWorker`, `ScheduledMessageWorker`, `InvoiceBatchWorker`) y
`CreateTimer()` (`WmsWarehouseNoticeCoalescer` toma `TimeProvider.System` por su constructor) un reloj congelado haría que los
bucles «hasta gastar un intervalo» no terminaran, pero la clase base `TimeProvider` ya los resuelve con `Stopwatch` y un `Timer`
reales (comprobado con una subclase que sólo fija `GetUtcNow()`: mide 208 ms tras un `Delay` de 200 ms y dispara su timer).
`FixedWindowClock` fija sólo `GetUtcNow()`; delegar `GetTimestamp`/`CreateTimer` en `TimeProvider.System` no cambia nada (la base hace
lo mismo). **Una sola instancia para los dos hosts:** `ConfigureTestServices` corre una vez por cada host que se construye (el
segundo `WithWebHostBuilder` repite la cadena), así que calcular el minuto dentro de esa lambda daba a cada host su `windowStart`
si el minuto cambiaba entre un arranque y otro, y las claves de la ventana diferían (rojas intermitentes: 200 en la tercera request
de la clave, 401 en la de IP, con cero respaldos). `ArrangeAsync` crea el reloj una vez y registra esa instancia; se reprodujo con
una sonda que devolvía un minuto distinto en cada llamada.

El riesgo que queda: una operación de Valkey que tarde más de 2 s en plena prueba. Deja de ser una roja muda: el paso 2
la nombra. No se sube más el tope (ver alternativas).

**Alternativas descartadas.**

- Subir `OperationTimeoutMs` o `StartupConnectTimeout`: atajo; corre la ventana de carrera sin cerrarla, y
  `StartupConnectTimeout` es de producción.
- Un `Task.Delay` antes de las requests: espera fija, atajo.
- Reintentar la prueba o `[Fact(Skip=…)]`: atajos prohibidos.
- Leer la conexión con `InternalsVisibleTo` hacia `Bootstrapper` desde Messaging: abre los internos de producción a un
  proyecto de pruebas para algo que la métrica pública ya expone.
- Contar las claves `qep:rl:*` en Valkey después de las requests: detecta el respaldo pero no lo evita, y es un canal
  lateral cuando la métrica dice lo mismo.

### 2.2 Wms: `LosingTheSignalReleasesTheOfferAndItGoesToSomeoneElse`

**Qué se sabe (confirmado).**

- La falla fue en `WmsApiHarness.SeedTenantAsync:91` (`factory.Services.CreateAsyncScope()`), llamada desde `OpenAsync`
  (`WmsApiHarness.cs:145-153`) dentro de `OpenEngineAsync`: es el **primer contacto** del host con la base de un
  contenedor recién arrancado para esa prueba sola (`MigratedPostgres.StartAsync`, contenedor por prueba). Nada de lo que
  hace la prueba (`AutoAssignmentEngineTests.cs:364-383`) había corrido todavía: no hay estado compartido, ni orden, ni
  reloj en juego en esa línea.
- `Received unknown response H for SSLRequest` dice que lo que contestó en `host:puerto` no era Postgres: Npgsql manda
  primero el paquete SSLRequest y espera `S` o `N`; una `H` es el comienzo típico de `HTTP/1.1 400 …`, la respuesta de un
  servidor HTTP a bytes que no entiende.
- La espera de listo de Testcontainers para Postgres corre dentro del contenedor (por `exec`) y no pasa por el puerto
  publicado del host (**a confirmar** por el implementador en `Testcontainers.PostgreSql` 4.14.0, ver paso 2.2-a): un
  puerto publicado que no llega al Postgres no se detecta al arrancar.

**Hipótesis que quedan (no confirmadas; no reproducibles en este PC con Kiri).**

1. El puerto publicado del Mac lo contestó otro proceso con HTTP: en macOS, un socket atado a `127.0.0.1:P` puede
   convivir con el de Docker Desktop atado a `*:P`, y la conexión a `127.0.0.1:P` va al más específico. Solo, el puerto
   aleatorio es otro y pasa.
2. El contenedor murió entre el arranque y el primer contacto (presión de memoria con la suite completa) y el puerto lo
   tomó otro proceso. Hay precedente de contenedores que «desaparecen» en `DockerTransientRetry.cs:7-13`.

**Hipótesis descartadas.**

- Configuración local (`ConnectionStrings:QepDatabaseListener` de los user-secrets): fallaría siempre, también sola.
- Estado compartido o reloj: la línea que falla es anterior a todo el cuerpo de la prueba.
- Una prueba del mismo proceso con servidor HTTP: en `Modules.Wms.IntegrationTests` no hay ninguna
  (`HttpListener`/`TcpListener`/Kestrel real); sólo en proyectos de unidad de otros módulos, otro proceso.

**Arreglo (lo que sí se puede hacer en código): comprobar el puerto publicado al arrancar el contenedor, y cambiar de
contenedor si no contesta Postgres.** En `tests/Shared/MigratedPostgres.cs`, después de `database.StartAsync`, abrir una
`NpgsqlConnection` con `database.GetConnectionString()` y correr `SELECT 1` con un tope corto. Si falla, guardar en el
reporte el tipo y el mensaje de la excepción, el puerto y el estado del contenedor, soltarlo y arrancar **uno nuevo, una
sola vez**; si el segundo también falla, lanzar con el reporte de los dos intentos. Es el mismo patrón de
`ValkeyStartup.StartAsync<T>` (núcleo sin Docker, un reintento con contenedor nuevo, el log en el mensaje) aplicado a la
precondición que la espera de Testcontainers no cubre. Vale para todos los harness que arrancan por `MigratedPostgres`, no
sólo Wms. Esto aísla la prueba de «el puerto publicado no contesta Postgres al arrancar»; si la condición aparece después
(a mitad de la prueba), sigue siendo infraestructura y el reporte del intento ayuda a confirmarla.

**Alternativas descartadas.**

- No tocar código y dejar la causa escrita: no cumple «queda aislada».
- Reintentar `SeedTenantAsync` o la prueba: reintenta el síntoma sobre el mismo contenedor, atajo.
- Atar el puerto publicado a `127.0.0.1` (sin verificar si Testcontainers lo expone): cambiaría el arranque de todos los
  contenedores por una hipótesis sin confirmar; queda como lectura si el reporte confirma la hipótesis 1.

### 2.3 Quotations: `AFailedPackedEventWaitsForTheRetryCurveAndIsAppliedWhenItsClaimExpires`

**Causa (confirmada en el código): la ventana de 30 s de la línea 371 incluye el arranque de un host.**

- El reclamo y la reprogramación usan el reloj de la app: `ClaimedOutboxConsumer.cs:75-77` (`IClock.UtcNow` + 2 min de
  `ClaimLease`) y `ClaimedOutboxConsumer.cs:137-145` → `InboxClaims.ScheduleRetryAsync`, que escribe
  `claimed_until = now + delay` (`InboxClaims.cs:87-101`), con la curva 5 s / 30 s / 5 min
  (`QuotationsWmsEventsProcessor.cs:35-36`).
- La prueba toma `startedAt` en la línea 360, pero `interfered` (línea 358, `WithInterference` →
  `factory.WithWebHostBuilder`) es perezoso: el host derivado se **construye y arranca** en el primer
  `ProcessOnceAsync(interfered)` (línea 362, `host.Services`). Ese arranque cae dentro de la ventana.
- De las tres `Assert.True` (365, 370, 371), 365 y 370 son cotas inferiores que se cumplen siempre (`now ≥ startedAt`).
  La única que puede fallar es la **371**: `ClaimedUntil ≤ startedAt + 5 s + 30 s` ⇔ arranque del host derivado + primer
  lote ≤ 30 s. Con la suite completa en el Mac un arranque de host pasa de 30 s; solo, tarda unos segundos.
- **Latente en la misma prueba (confirmado, no es la roja de la tarjeta):** la línea 375 afirma `Attempts == 1` tras la
  segunda pasada, lo que exige que entre la reprogramación (5 s) y esa pasada pasen menos de 5 s reales. Con carga, la
  espera vence, la segunda pasada lo vuelve a procesar y sale `Attempts == 2`.

**Arreglo: reloj inyectado en el host derivado.** `WithInterference` registra en `ConfigureTestServices` un `IClock`
de la prueba con hora fija y asignable (`RemoveAll<IClock>()` + `AddSingleton<IClock>(clock)`, patrón de
`ApiKeyTouchGateTests.cs:49-57,91-92,151-154`). Sólo el procesador corre en ese host (el `client` le pega a `factory`), así
que el reloj no toca el resto de la prueba. Con la hora fija `t0`:

- las cotas pasan a igualdades: `ClaimedUntilWhileProcessing == t0 + 2 min`, `failed.ClaimedUntil == t0 + 5 s`;
- la segunda pasada, con el reloj quieto, no lo toma (línea 375, ahora determinista);
- en vez del `UPDATE … claimed_until = now() - interval '1 second'` con el reloj de Postgres (línea 377), se adelanta el
  reloj más de 5 s y la tercera pasada lo aplica. Mezclar `now()` de la base con un reloj fijo de la app sería otra
  carrera.
- `t0` se trunca a microsegundos (o a segundos): `timestamptz` guarda microsegundos y una igualdad con ticks de 100 ns no
  cierra.

**Alternativas descartadas.**

- Ampliar el `margin` de 30 s: atajo; la ventana seguiría atada al arranque del host.
- Forzar el arranque del host derivado antes de `startedAt` (`_ = interfered.Services`): achica la ventana pero la deja
  contra el reloj real, y no arregla la línea 375.
- Cambiar `ClaimedOutboxConsumer` o la curva: el código de producción está bien; la prueba es la que mide con el reloj real.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| Registrador de métricas por host (`MeterListener` filtrado por `Meter.Scope`) | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/WebhookDiscardRecorder.cs` |
| Lectura de un gauge observable en pruebas de integración | `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsGaugeReader.cs` |
| `TimeProvider` que sólo fija `GetUtcNow()` para la ventana de Valkey | `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/SharedRateLimitPartitionsTests.cs` (`FixedClock`, líneas 46 y 118-121) |
| Espera por estado con tope y mensaje | `WaitUntilAsync` en `tests/Modules/Wms/Modules.Wms.IntegrationTests/Availability/AutoAssignmentEngineTests.cs:402`; `EventuallyAsync` en `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/WholesaleApiHarness.cs:189` |
| `IClock` asignable en un host de prueba | `tests/Modules/ApiAccess/Modules.ApiAccess.IntegrationTests/ApiKeyTouchGateTests.cs` (`FakeClock`, `RemoveAll<IClock>`) |
| Arranque de contenedor con un reintento, núcleo sin Docker y log en el mensaje | `tests/Shared/ValkeyStartup.cs` y sus pruebas `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyStartupTests.cs` |
| Qué falla de Docker cuenta como pasajera | `tests/Shared/TestHostPool/DockerTransientRetry.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; no inventar; commits con la línea `Session:`.
- `CLAUDE.md` § Verificación: el implementador corre sólo su integración filtrada por nombre, nunca el gate; la suite
  completa es del Mac del owner.
- `CLAUDE.md` § Gotchas generales: un subagente en un worktree arranca con el cwd en el checkout principal (rutas
  absolutas, `Set-Location`, `git status --short` también en el principal); editar `.cs` con la herramienta de edición,
  nunca con `Set-Content`.
- `.claude/rules/pruebas-y-entorno-local.md`: el Valkey de prueba arranca por `tests/Shared/ValkeyStartup.cs`; las pruebas
  que derivan el host o tocan `IClock` llevan host propio con el comentario del motivo (las tres ya lo tienen); la
  espera de listo y el arranque rápido de `MigratedPostgres`; con Kiri, `-e DOCKER_HOST=npipe://./pipe/kiri`;
  `$env:Seed__Enabled = "false"` en esta máquina.
- `.claude/rules/infra-valkey-sesiones.md`: limitadores en Valkey con respaldo de memoria por pod.
- `.claude/rules/quotations-pos-catalog.md` y `.claude/rules/wms.md`: se leen antes de tocar sus pruebas.
- `CLAUDE.md` raíz del workspace § Presupuesto de pruebas: nunca dos corridas de integración a la vez (mirar
  `Get-Process testhost`), subagentes en primer plano.

## 5. Archivos

Todo bajo `tests/`. **No se toca código de producción ni `tests/ArchitectureTests/`.**

| Archivo | Responsabilidad |
| --- | --- |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ValkeyConnectionRecorder.cs` (nuevo) | Por host: espera a `qep.valkey.connected = 1` con tope y cuenta `qep.valkey.fallbacks` del área `rate_limiting`. |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ExternalApiSurfaceTests.cs` | Las dos pruebas de dos hosts esperan la conexión, afirman cero respaldos y fijan el reloj de la ventana; se borra `AwayFromTheMinuteBoundaryAsync`. |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WmsOrderPackedConsumerTests.cs` | `WithInterference` con `IClock` asignable; la prueba de la curva afirma igualdades y adelanta el reloj en vez del `UPDATE` con `now()`. |
| `tests/Shared/MigratedPostgres.cs` | Comprueba el puerto publicado con `SELECT 1` tras arrancar; un contenedor nuevo si no contesta Postgres; reporte de los intentos en la excepción y, aunque el reintento acierte, cada intento fallido en stderr con el prefijo `[MigratedPostgres]`; un contenedor cuyo arranque falla o se cancela se suelta, sin reintento. |
| Prueba del núcleo del arranque de `MigratedPostgres` (nueva; ubicación al criterio del implementador, ver §8) | El reintento con contenedor nuevo y el reporte, sin Docker, como `ValkeyStartupTests`. |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyAreaTagTests.cs` (nuevo; desviación de la revisión, 2026-12-20) | Fija `ValkeyAreas.TagOf(ValkeyArea.RateLimiting) == "rate_limiting"`: `ValkeyConnectionRecorder.RateLimitingArea` copia ese valor a mano (el área es interna de Bootstrapper) y, si cambiara, `AssertNoRateLimitingFallbacks` pasaría sin afirmar nada. `Bootstrapper.UnitTests` ya ve los internos (`InternalsVisibleTo` en `Bootstrapper.csproj`). |

## 6. Pasos

Antes de cualquier corrida de integración: `Get-Process testhost -ErrorAction SilentlyContinue`; si hay una, se espera.
Corridas filtradas por nombre, en primer plano:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri -- xUnit.MaxParallelThreads=4`.

**Bloque 1 — Quotations (criterio 1 y 2 para la prueba de la curva).**

1. RED determinista: sonda temporal (no se commitea) en `Interference.BeforeSaveAsync` que espera 31 s antes de lanzar
   en modo `FailFirstSave`. Con el código actual la prueba falla en la línea 371 (`Assert.True() Failure`). Pegar la
   salida literal. Si el implementador prefiere no gastar 31 s, vale la sonda equivalente: medir e imprimir
   `DateTimeOffset.UtcNow - startedAt` después de la línea 362 para mostrar que la ventana incluye el arranque del host
   derivado, y la de 31 s una sola vez.
2. GREEN: `IClock` asignable en `WithInterference`, igualdades, reloj adelantado en vez del `UPDATE`. Con la misma sonda
   de 31 s la prueba pasa (el reloj fijo no ve la demora); se quita la sonda y pasa. Corrida filtrada de la clase
   `WmsOrderPackedConsumerTests` una vez al final del bloque (la otra prueba que usa `WithInterference`,
   `APackedEventFinishedByAnotherReplicaMidwayRollsBackItsEffect`, tiene que seguir verde con el reloj fijo).
3. Commit `test(quotations): …`.

**Bloque 2 — Messaging (criterio 1 y 2 para las dos pruebas de dos hosts).**

4. RED determinista de la causa A: sonda temporal (no se commitea) que apunta el segundo host a un Valkey inalcanzable
   (`ConnectionStrings:Valkey = 127.0.0.1:1,connectTimeout=500`, como `ReadinessApiTests.cs:68`). Con el código actual
   la tercera request sale `200` y la prueba falla con «esperaba `TooManyRequests`»: es el síntoma de la tarjeta,
   reproducido. Pegar la salida.
5. GREEN: `ValkeyConnectionRecorder`, espera por el gauge, aserción de cero respaldos, `TimeProvider` de ventana fija y
   fuera `AwayFromTheMinuteBoundaryAsync`. Con la sonda del paso 4 la prueba ya no da el falso `200`: falla en la
   precondición diciendo qué host no conectó. Se quita la sonda y las dos pasan.
6. Para la causa B no hay RED barato con el reloj real; la evidencia es la lectura de `ValkeyFixedWindowRateLimiter.cs:86-88`
   y que, tras el arreglo, ninguna de las dos pruebas lee el reloj real (se borra la espera al corte). Las dos pruebas,
   filtradas, cinco veces seguidas en verde.
7. Corrida filtrada de la clase `ExternalApiSurfaceTests` una vez. Commit `test(messaging): …`.

**Bloque 3 — Wms y `MigratedPostgres` (criterio 1 y 2 para la prueba de Wms).**

8. (2.2-a) Confirmar en el paquete `Testcontainers.PostgreSql` 4.14.0 que la espera de listo no pasa por el puerto
   publicado. Si sí pasara, la hipótesis cambia: anotarlo en la tarjeta y en este spec, y seguir con el paso 9 igual
   (la comprobación sigue cubriendo un contenedor que muere justo después).
9. RED determinista del núcleo: prueba sin Docker del núcleo de arranque (estilo `ValkeyStartupTests`) donde la
   comprobación del primer contenedor falla con una `NpgsqlException` y la del segundo pasa: espera que se devuelva el
   segundo, que el primero se suelte y que, si fallan los dos, la excepción lleve el reporte de ambos intentos. Falla
   porque el núcleo no existe (error de compilación: la evidencia es el build, sin contenedores).
10. GREEN: núcleo y comprobación en `MigratedPostgres.StartAsync`. Corridas filtradas:
    `LosingTheSignalReleasesTheOfferAndItGoesToSomeoneElse` cinco veces seguidas, y una prueba de otro proyecto que arranque
    por `MigratedPostgres` (por ejemplo una de `Modules.Loans.IntegrationTests`) una vez, para ver que la comprobación no
    rompe el camino común. RED reproducible del síntoma original en este PC no hay: es la hipótesis de infraestructura del
    Mac, y se dice así en la tarjeta.
11. Commit `test(shared): …`.

**Cierre (lo hace la sesión que cierra la rama, no el implementador).**

12. Comentario en la tarjeta con la causa de cada prueba (§2), confirmada o hipótesis, y lo que quedó sin probar: las tres
    corridas seguidas de la suite completa, que corre el owner en el Mac. Cubre el criterio 1.
13. Gate `.\scripts\test-feature.ps1` y merge según `cerrar-rama`.

## 7. Atajos prohibidos

- Subir `OperationTimeoutMs`, `StartupConnectTimeout`, el `margin` de 30 s o cualquier tope o espera fija (`Task.Delay`).
- `[Fact(Skip = …)]`, `[Trait]` para sacarlas de la suite, o moverlas a otro proyecto para que no corran.
- Reintentos automáticos de la prueba o de un paso de la prueba (reintentar el `GetAsync`, el `SeedTenantAsync` o el lote).
- Desactivar el paralelismo global de xUnit o de un ensamblado.
- Relajar la aserción: aceptar `200` además de `429`, quitar la cota de la línea 371 o la de `Attempts`.
- Cambiar código de producción (`ValkeyConnection`, `ValkeyGateway`, `ClaimedOutboxConsumer`, la curva) para que la
  prueba pase.

## 8. Lo que queda al criterio del implementador

- El nombre y la forma exacta de `ValkeyConnectionRecorder` (puede ser un solo registrador con dos `IMeterFactory`) y el
  tope de la espera del gauge (con mensaje que nombre el host).
- El valor de la etiqueta del área en `qep.valkey.fallbacks`: se toma de `ValkeyAreas.TagOf` en el código, no se escribe
  de memoria.
- Si el `TimeProvider` de ventana fija vive dentro de `ExternalApiSurfaceTests` o en un archivo aparte del proyecto.
- Comprobar que fijar `TimeProvider.GetUtcNow()` en todo el host no cambia nada más del camino de la request (la
  verificación de la clave usa `IClock`); si algo depende de él, se fija sólo lo necesario y se anota.
- Dónde vive la prueba del núcleo de `MigratedPostgres` (un `*.IntegrationTests` que ya lo enlaza, por ejemplo
  `Modules.Loans.IntegrationTests` junto a `MigratedDatabaseTests.cs`, o el proyecto que le parezca más natural sin sumar
  referencias entre proyectos de pruebas) y el tope de la comprobación del puerto.
- Si el núcleo de arranque de `MigratedPostgres` reutiliza `ValkeyStartup.StartAsync<T>` (extrayéndolo a algo común) o
  replica su forma: lo primero si no suma enlaces nuevos en `tests/Directory.Build.props`.
