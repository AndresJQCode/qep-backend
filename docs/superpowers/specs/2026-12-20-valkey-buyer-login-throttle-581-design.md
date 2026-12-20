# El Valkey de prueba que no conecta en el Mac (tarjeta 581) — diseño

Repo: `qep-backend` · Rama: `fix/valkey-buyer-login-throttle-581` · Base: `develop` `36bee335c` ·
Tarjeta: 581 - [backend] Deuda: ValkeyBuyerLoginThrottleTests no conecta al Valkey de prueba en el Mac (roja ajena)

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta, tal como llegó en el encargo):**

> «581 - [backend] Deuda: ValkeyBuyerLoginThrottleTests no conecta al Valkey de prueba en el Mac (roja ajena)». Las 10
> pruebas de `Bootstrapper.UnitTests.Valkey.ValkeyBuyerLoginThrottleTests` fallaron con `Valkey de prueba no conectó en 30 s.`
> (`tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyTestServer.cs:47`, `WaitConnectedAsync`) en test-feature.ps1 sobre
> el Mac (Docker Desktop, 2026-12-19, 1854 pruebas: 10 fallan). En una segunda corrida del gate, mismo Mac y motor, pasaron
> todas: es intermitente, sospecha de arranque del contenedor con la máquina cargada. Criterio: `dotnet test
> tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~ValkeyBuyerLoginThrottleTests"` en verde en el Mac
> con Docker Desktop, o la causa documentada en `.claude/rules/pruebas-y-entorno-local.md` si es del entorno. Averiguar
> primero si las demás clases `Valkey*` que usan `ValkeyTestServer` comparten el problema.

**Criterios de aceptación:**

1. `dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~ValkeyBuyerLoginThrottleTests"` en
   verde en el Mac con Docker Desktop.
2. Si la causa resulta del entorno, queda documentada en `.claude/rules/pruebas-y-entorno-local.md`. Como hoy no se puede
   confirmar (§ 2.1), el plan deja escrito lo que se sabe, lo que es hipótesis y cómo leer el diagnóstico nuevo la próxima
   vez que pase.
3. Antes de arreglar, saber si las demás clases `Valkey*` que usan `ValkeyTestServer` comparten el problema. La respuesta,
   leída en el código, está en § 2.1.

Prototipo: no aplica
Necesidad: ninguna
Evidencia: ninguna. Todo vive bajo `tests/` y en una regla del repo: ningún endpoint, contrato ni código de producción cambia.

## 2. Diseño

### 2.1 Lo que dice el código

**Cómo arranca y cómo conecta hoy.**

- `ValkeyBuyerLoginThrottleTests` tiene **12** pruebas. **10** usan el contenedor del fixture de clase
  (`IClassFixture<ValkeyAclServer>`, uno por clase, con la ACL de producción). Las otras **2**
  (`WithValkeyDownTheMemoryFallbackCountsAndLocks` y `ClearAlsoForgetsTheAttemptsCountedInTheMemoryFallback`) arrancan su
  propio contenedor con el mismo `ValkeyTestServer.StartAsync(withProductionAcl: true, …)`.
- El contenedor arranca por `tests/Shared/ValkeyStartup.cs`: tope de 75 s por intento, un reintento con contenedor nuevo y el
  log de cada intento en la excepción. La espera de listo es un `valkey-cli ping` **dentro del contenedor**
  (`UntilCommandIsCompleted`). Nada comprueba que el puerto publicado responda **desde el host**, que es por donde conecta la
  prueba (`container.Hostname:GetMappedPublicPort(6379)`).
- Cada prueba arma su `Harness`: un `ValkeyConnection` de producción con `abortConnect=false`, cuyo `StartAsync` espera el
  primer connect sólo 2 s (`StartupConnectTimeout`) y lo deja seguir en segundo plano. Después,
  `ValkeyTestServer.WaitConnectedAsync` sondea `Multiplexer.IsConnected` cada 50 ms durante 30 s y falla con un
  `Assert.True` cuyo mensaje sólo dice «no conectó en 30 s». No dice si el contenedor sigue vivo, si Valkey responde dentro,
  si el puerto responde desde el host ni en qué estado quedó el cliente.

**Lo confirmado con los datos de la tarjeta y el código:**

- Fallaron exactamente las **10** pruebas del fixture, y el gate entero tuvo **10** rojas. Por lo tanto, las 2 pruebas con
  contenedor propio de la misma clase **pasaron**, y también las demás clases `Valkey*` de la corrida. Es una deducción por
  conteo, no una lectura del `.trx`.
- **El arranque del contenedor no es lo que falló.** Si `ValkeyStartup` hubiera fallado, el fixture habría lanzado
  `El Valkey de prueba no arrancó tras 2 intentos…`, no la aserción de `WaitConnectedAsync`. El contenedor del fixture pasó su
  `valkey-cli ping` interno.
- **No es la ACL ni las opciones del cliente.** Las 2 pruebas con contenedor propio usan la misma ACL, la misma cadena
  (`asQep: true`) y el mismo `ValkeyConnection`, y pasaron.
- **No es un arranque lento.** La clase corre en serie, así que ese contenedor quedó inalcanzable desde el cliente durante unos
  5 minutos (10 × 30 s), mientras otros contenedores nuevos sí respondían. Un reenvío de puertos que sólo tarda en levantar
  se habría recuperado dentro de alguna de las diez esperas.

**Hipótesis (no se puede reproducir aquí: es intermitente y nadie leyó el contenedor mientras fallaba):**

- **H1 — el contenedor del fixture murió o se detuvo después del arranque**, por ejemplo matado dentro de la VM de Docker
  Desktop con la máquina cargada. Lo delataría un estado distinto de `Running` y su código de salida.
- **H2 — Valkey vivo, pero el puerto publicado de ese contenedor no llega desde el host.** El reenvío de puertos de Docker
  Desktop en el Mac nunca levantó para ese contenedor, o se cayó. Lo delataría un `valkey-cli ping` interno que responde y
  un `PING` desde el host que no. Es la hipótesis que mejor encaja con «uno roto, los demás sanos». Docker Desktop acepta la
  conexión TCP en el host antes de llegar al contenedor, así que un connect TCP que funciona no prueba nada: hace falta una
  respuesta del protocolo. Esto último es conducta conocida de Docker Desktop, pero no está medida en este repo.
- **H3 — el cliente quedó trabado en el proceso de pruebas** (StackExchange.Redis sin poder reconectar, o el thread pool
  ahogado con la máquina cargada), con el contenedor y el puerto sanos. Lo delatarían el `GetStatus()` del multiplexer y los
  contadores del thread pool.

**Criterio 3: ¿lo comparten las demás clases?** Sí, todas están expuestas, aunque en esa corrida sólo cayó esta.

- Las 13 clases de `Bootstrapper.UnitTests` con Valkey real arrancan un contenedor por clase con el mismo `ValkeyStartup`.
  Con `ValkeyAclServer`: `ValkeyAclTests`, `ValkeyAclCompatibilityTests`, `ValkeyRealtimePresenceTests` y
  `ValkeyBuyerLoginThrottleTests`. Con `ValkeyPlainServer`: `ValkeyGatewayTests`, `ValkeySessionCacheTests`,
  `ValkeyBuyerSessionCacheTests`, `ValkeyRateLimiterTests`, `SharedRateLimitPartitionsTests`, `ValkeyPresenceTests`,
  `ValkeyAppMemberPresenceTests`, `LegalParameterCacheTests`, `QueueDoorbellTests` y `QueueSamplerWorkerTests`.
- Las 7 clases de `*.IntegrationTests` que usan `tests/Shared/ValkeyTestServer.cs` arrancan por el mismo `ValkeyStartup`:
  `CachedSessionTests`, `CachedAuthorizationTests`, `ApiKeyTouchGateTests`, `EngineEndToEndTests.Doorbells`,
  `CachedBuyerSessionTests`, `ExternalApiSurfaceTests` y `DeliveryDoorbellTests`.
- Sólo 4 clases pasan por `WaitConnectedAsync` y fallarían con este mismo mensaje: `ValkeyBuyerLoginThrottleTests`,
  `ValkeySessionCacheTests`, `ValkeyBuyerSessionCacheTests` y `ValkeyAclCompatibilityTests`. Las demás verían el mismo
  contenedor roto como otro síntoma (un `RedisConnectionException`, un respaldo contado, un `IsConnected` falso), sin pista
  de la causa.

### 2.2 Qué hace el plan

Dos piezas, las dos en el patrón que el repo ya usa para el Valkey de prueba (`ValkeyStartup`: un núcleo sin Docker que se
prueba con dobles, reintento con contenedor nuevo y la evidencia en el mensaje):

**A. Listo es responder desde el host (ataca H2 en el arranque, para todas las clases).** `ValkeyStartup` suma una segunda
espera después de `container.StartAsync`: un `PING` desde el proceso de pruebas a `Hostname:GetMappedPublicPort(Port)` por
socket crudo (`System.Net.Sockets`, sin StackExchange.Redis, porque el archivo se enlaza en todos los `*.IntegrationTests`).
Cuenta como listo cualquier respuesta RESP: `+PONG`, o un error como `-NOAUTH` con `user default off`. Es el mismo criterio
que ya usa la espera interna con `valkey-cli` (su `<summary>`). Un connect rechazado, una conexión aceptada sin respuesta o un
cierre sin datos no cuentan, y se reintenta cada ~250 ms hasta `HostReadyTimeout`. Si no responde, el intento falla con
`TimeoutException`, que nombra el host, el puerto y el último error de la sonda. El reintento que ya existe toma un
contenedor nuevo y el log del intento fallido viaja en el reporte.

- `internal static async Task WaitHostReadyAsync(string host, int port, TimeSpan timeout, CancellationToken ct)` en
  `ValkeyStartup`, pública para las pruebas como el núcleo de hoy.
- `internal static readonly TimeSpan HostReadyTimeout = TimeSpan.FromSeconds(20);`, con su `<summary>`. Un reenvío sano
  responde en menos de un segundo, y 20 s aguantan una máquina cargada. Si no responde en 20 s, un contenedor nuevo sale más
  barato que seguir esperando, y se sabe por el reporte.
- El núcleo genérico `StartAsync<T>` recibe un delegado más, `ready: Func<T, CancellationToken, Task>`, que corre después de
  `start` dentro del mismo `try`. Así una falla de la sonda se reintenta y se reporta igual que una de arranque. La
  sobrecarga con Docker le pasa `(c, t) => WaitHostReadyAsync(c.Hostname, c.GetMappedPublicPort(Port), HostReadyTimeout, t)`.
  El mensaje final dice los dos topes: 75 s de arranque y 20 s de respuesta desde el host.

**B. Diagnóstico cuando el cliente no conecta (distingue H1, H2 y H3 la próxima vez).** `ValkeyTestServer.WaitConnectedAsync`
recibe el contenedor y, si a los 30 s no conectó, falla con `Assert.Fail` y un reporte, no con el mensaje mudo:

- **Núcleo sin Docker:** `internal static async Task WaitConnectedAsync(Func<bool> isConnected, Func<Task<string>> diagnose,
  TimeSpan timeout, CancellationToken ct)`. Sondea igual que hoy. Si vence el tope, llama `diagnose` **una vez** y falla con
  `"Valkey de prueba no conectó en {timeout} s.\n{diagnóstico}"`. Si `diagnose` lanza, el mensaje dice
  `(no se pudo diagnosticar: …)` y la falla sigue siendo la de conexión, igual que `ValkeyStartup` con el log.
- **Sobrecarga de los harness:** `WaitConnectedAsync(ValkeyConnection connection, IContainer container, CancellationToken ct)`,
  con el tope de 30 s que ya existe (no cambia) y un `DiagnoseAsync(container, connection)` que arma, en este orden:
  1. el estado del contenedor (`container.State`) y, si no es `Running`, `GetExitCodeAsync()` (H1);
  2. si corre, el `valkey-cli -p 6379 ping` interno por `ExecAsync`, con su código de salida y su salida;
  3. un `WaitHostReadyAsync` con tope corto (2 s): «responde desde el host» o el error de la sonda (H2);
  4. el cliente: `connection.Multiplexer is null` («el connect no terminó») o `Multiplexer.GetStatus()`, más
     `ThreadPool.ThreadCount` y `ThreadPool.PendingWorkItemCount` (H3);
  5. el log del contenedor (`GetLogsAsync`), como en `ValkeyStartup`.

  La cadena de conexión no se imprime. La clave de la ACL de prueba no es un secreto (lo dice `ValkeyTestServer`), pero el
  reporte no la necesita.
- Los 4 harness que la llaman (`ValkeyBuyerLoginThrottleTests`, `ValkeySessionCacheTests`, `ValkeyBuyerSessionCacheTests` y
  `ValkeyAclCompatibilityTests`) le pasan el contenedor: el del fixture (`server.Container`) o el propio de la prueba.

**C. Documentación.** La viñeta del Valkey de prueba en `.claude/rules/pruebas-y-entorno-local.md` dice ahora que listo es
responder desde el host y cómo se lee el diagnóstico de `WaitConnectedAsync` (qué línea apunta a H1, H2 o H3). También anota
el episodio del 2026-12-19 como **causa no confirmada**, con lo que sí se descartó (§ 2.1). Si la próxima falla deja el
diagnóstico, la causa se escribe ahí y, si hace falta otro arreglo (por ejemplo para H1 o H3), se abre su tarjeta.

**Cómo cumple el criterio 1.** Con A, un contenedor cuyo puerto no responde desde el host (H2 en el arranque) se reemplaza
antes de que corra la primera prueba, y queda el rastro en el reporte. Con B, si vuelve a fallar por H1, por H3 o por un
reenvío que se cae después del arranque, la falla dice cuál fue. El verde del criterio se comprueba en el Mac con Docker
Desktop (paso 6). Una corrida verde no demuestra que la intermitencia desapareció, y el cierre lo dice así.

### 2.3 Alternativas descartadas

- **Subir el tope de 30 s de `WaitConnectedAsync` (el camino corto):** el contenedor estuvo inalcanzable unos 5 minutos
  seguidos. Con 60 o 120 s fallaría igual, sólo que más lento y igual de mudo.
- **Una espera que sólo abra el puerto TCP desde el host** (de Testcontainers o propia): en Docker Desktop el proxy del host
  acepta el connect antes de llegar al contenedor (H2), así que daría «listo» en el caso que se quiere atrapar. Hace falta
  una respuesta RESP.
- **`Testcontainers.Redis`:** su espera es un `PING` sin usuario que con `user default off` nunca responde (ya descartado en
  el `<summary>` de `ValkeyStartup`).
- **Un contenedor por prueba en vez del fixture de clase:** pasar de 1 a 12 contenedores por clase con la máquina ya cargada
  suma arranques y exposición. Que las 2 pruebas con contenedor propio pasaran no prueba que sea más seguro: sólo dice cuál
  contenedor estaba roto.
- **Un fixture de colección compartido por varias clases:** un contenedor roto tumbaría 13 clases en vez de una.
- **Reemplazar el contenedor del fixture a mitad de clase cuando deja de responder:** sin saber si muere (H1) o pierde el
  reenvío después de arrancar, sería un reintento ciego que esconde la causa. Se decide con el diagnóstico de B, en otra
  tarjeta si hace falta.
- **Crear otro `ValkeyConnection` cuando el primero no conecta:** taparía H3 y cambiaría lo que la prueba ejerce, que es el
  `ValkeyConnection` de producción con su reconexión.
- **Leer `OOMKilled` con `docker inspect` por el CLI:** pide manejar `DOCKER_HOST` para Kiri (`MigratedPostgres.CliDockerHost`,
  que no se compila en `Bootstrapper.UnitTests`). Para H1 alcanzan el estado y el código de salida (137 = matado).

## 3. Código a imitar

| Pieza | Imitar |
| --- | --- |
| Núcleo sin Docker con delegados, reintento, log en el reporte y «no se pudo leer…» | `tests/Shared/ValkeyStartup.cs` (`StartAsync<T>`, `SafeDisposeAsync`) |
| Pruebas del núcleo con un contenedor falso | `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyStartupTests.cs` (`FakeContainer`, `RunAsync`, `SiNoSePuedeLeerElLogIgualReintentaYLoDice`) |
| Prueba con Valkey real del arranque | `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyStartupDockerTests.cs` |
| Criterio de «responde» aunque la respuesta sea `NOAUTH` | `<summary>` de `ValkeyStartup.NewBuilder` (la espera con `valkey-cli` sin `-e`) |
| `ExecAsync` de un `valkey-cli ping` interno | `ValkeyStartupDockerTests.AValkeyThatListensWithoutLoggingToStdoutIsReady` |
| Lectura del log del contenedor | `ValkeyStartup.StartAsync(Func<ContainerBuilder>…)`, `readLogs` (`GetLogsAsync(ct: CancellationToken.None)`) |
| Harness que conecta con el `ValkeyConnection` de producción | `ValkeyBuyerLoginThrottleTests.Harness.StartAsync` |
| Comentario que dice qué se midió y cuándo | `<summary>` de `ValkeyTestServer.OperationTimeoutMs` y `ClockSkew` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; «No inventar» (las hipótesis se nombran como
  hipótesis); «La autoridad es el código»; commits con la línea `Session:`; nunca `main` ni push.
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias y la integración filtrada por nombre; nunca el gate ni
  la suite completa. Las pruebas con Docker de este plan son las de `Bootstrapper.UnitTests` filtradas por clase.
- `CLAUDE.md` § Gotchas generales: los `.cs` se editan con la herramienta de edición (sin BOM ni mojibake); un build con pipe
  esconde el exit code; un subagente en un worktree usa rutas absolutas.
- `CLAUDE.md` § Cómo se escriben los mensajes: los mensajes de las excepciones y los comentarios van en español colombiano,
  tuteando si se dirigen al lector (los de `ValkeyStartup` ya están en español).
- `.claude/rules/pruebas-y-entorno-local.md`: la viñeta «El Valkey de prueba arranca por `tests/Shared/ValkeyStartup.cs`»
  (se actualiza en este plan); «Una corrida completa que se ve rota puede ser la máquina, no el código» (no se declara la
  causa sin evidencia); motor de contenedores: Docker Desktop en el Mac, y en Windows `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/infra-valkey-sesiones.md`, «Un comando nuevo contra Valkey tiene que pasar la ACL de producción»: la sonda
  manda un `PING` sin usuario contra el contenedor de prueba, nunca desde el código de producción. Es lo mismo que ya hace
  la espera interna con `valkey-cli`, y `TheClientSendsNothingTheAclDenies` hace `ACL LOG RESET` antes de medir, así que la
  sonda no le mete ruido.
- `docs/atajos.md` del plugin (§ Pruebas): las pruebas nuevas entran por la interfaz (`WaitHostReadyAsync`, el núcleo de
  `WaitConnectedAsync`, el núcleo de `StartAsync<T>`). Los dobles son el borde (un socket local, un contenedor falso).

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `tests/Shared/ValkeyStartup.cs` | `WaitHostReadyAsync` (PING por socket desde el host, acepta `+`/`-` RESP), `HostReadyTimeout`, delegado `ready` en el núcleo `StartAsync<T>`, la sobrecarga con Docker que lo usa y el mensaje final con los dos topes; `<summary>` actualizado |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyStartupTests.cs` | Prueba nueva del reintento cuando falla `ready`; las existentes sólo pasan `ready: (_, _) => Task.CompletedTask` para compilar |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyStartupHostReadyTests.cs` (nuevo) | Unitarias de `WaitHostReadyAsync` contra un `TcpListener` local: responde, responde con error, acepta sin responder, nadie escucha, empieza a responder tarde |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyStartupDockerTests.cs` | Prueba nueva: el contenedor que entrega `ValkeyStartup` responde un `PING` desde el host, con y sin ACL |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyTestServer.cs` | Núcleo `WaitConnectedAsync(Func<bool>, Func<Task<string>>, TimeSpan, CancellationToken)`, sobrecarga con `IContainer` y `DiagnoseAsync`; `<summary>` con qué línea apunta a H1, H2 o H3 |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyTestServerTests.cs` (nuevo) | Unitarias del núcleo de `WaitConnectedAsync`: conecta sin diagnosticar, falla con el diagnóstico, falla aunque el diagnóstico lance |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyBuyerLoginThrottleTests.cs` | `Harness.StartAsync` recibe el contenedor (del fixture o propio) y se lo pasa a `WaitConnectedAsync`; los casos no cambian |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeySessionCacheTests.cs`, `ValkeyBuyerSessionCacheTests.cs`, `ValkeyAclCompatibilityTests.cs` | Lo mismo en sus `Harness`; los casos no cambian |
| `.claude/rules/pruebas-y-entorno-local.md` | La viñeta del Valkey de prueba: listo es responder desde el host, cómo leer el diagnóstico, y el episodio del 2026-12-19 como causa no confirmada con lo que se descartó |

Nada en `src/`.

## 6. Pasos

Todos los comandos desde el worktree, con rutas absolutas. Docker Desktop en el Mac. Una corrida con Docker a la vez. El
implementador no corre el gate.

**Bloque 1 — listo es responder desde el host (pieza A).**

1. **RED de la sonda.** Crea `ValkeyStartupHostReadyTests.cs` con un `TcpListener` en `IPAddress.Loopback`, puerto 0, para
   cada caso. Tope corto (1–2 s) en las negativas:
   - `APortThatAnswersPongIsReady`: el listener responde `+PONG\r\n` a la primera línea. Afirma que `WaitHostReadyAsync`
     termina sin lanzar.
   - `APortThatAnswersAnErrorIsAlsoReady`: responde `-NOAUTH Authentication required.\r\n` (Valkey con `user default off`).
     Afirma que termina sin lanzar.
   - `APortThatAcceptsButNeverAnswersIsNotReady`: acepta y no escribe nada (el proxy de Docker Desktop sin contenedor
     detrás). Afirma `TimeoutException` cuyo mensaje lleva `127.0.0.1:<puerto>`, y que tardó al menos el tope y menos de
     tope + 2 s.
   - `APortWithNobodyListeningIsNotReady`: abre un listener, lee el puerto y lo detiene antes de sondear. Afirma
     `TimeoutException` con el puerto y el error del connect en el mensaje.
   - `APortThatStartsAnsweringLateIsReadyWhenItAnswers`: cierra sin responder las conexiones de los primeros ~500 ms y
     después responde `+PONG`, con tope de 3 s. Afirma que termina sin lanzar.

   RED determinista: no compila (`CS0117`, `ValkeyStartup` no tiene `WaitHostReadyAsync`). Guarda la salida.
2. **GREEN de la sonda.** Implementa `WaitHostReadyAsync` y `HostReadyTimeout` (§ 2.2 A): un intento conecta, escribe
   `PING\r\n` y lee el primer byte con su propio tope corto, y vale `+` o `-`. Entre intentos espera ~250 ms hasta el tope, y
   al vencer lanza `TimeoutException` con host, puerto y último error. Verde:
   `dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~ValkeyStartupHostReadyTests"`.
3. **RED del reintento por la sonda.** En `ValkeyStartupTests`:
   - `SiElContenedorArrancaPeroNoRespondeDesdeElHostReintentaConUnoNuevo`: `start` siempre bien y `ready` lanza
     `TimeoutException("no responde desde el host")` sólo en el intento 1. Afirma 2 creados, el primero soltado, el resultado
     es el segundo.
   - `SiNingunoRespondeDesdeElHostElMensajeLlevaElLogYLaSonda`: `ready` lanza siempre. Afirma `InvalidOperationException` con
     «no responde desde el host» y «log del intento 1» y «log del intento 2» en el mensaje, y que todos se soltaron.

   RED: no compila (el núcleo no tiene el parámetro `ready`). Guarda la salida.
4. **GREEN del reintento.** Agrega `ready` al núcleo, después de `start` y dentro del mismo `try`. Pásalo en la sobrecarga
   con Docker (§ 2.2 A) y en las pruebas existentes de `ValkeyStartupTests` como `(_, _) => Task.CompletedTask`. El mensaje
   final nombra los dos topes. Actualiza el `<summary>` de la clase y el de `NewBuilder` (la espera interna sigue; la del host
   se suma). Verde: `--filter "FullyQualifiedName~ValkeyStartupTests|FullyQualifiedName~ValkeyStartupHostReadyTests"`. Esta
   prueba de regresión con Docker queda verde antes y después, así que no da RED: agrega a `ValkeyStartupDockerTests`
   `TheStartedContainerAnswersAPingFromTheHost`, con un `[Theory]` con y sin ACL. Llama a `ValkeyTestServer.StartAsync` y
   luego a `WaitHostReadyAsync` con tope de 2 s contra el puerto publicado, y afirma que no lanza. Corre
   `--filter "FullyQualifiedName~ValkeyStartupDockerTests"` y build de `src/Api`; los `*.IntegrationTests` compilan el enlace.

**Bloque 2 — diagnóstico, harness y regla (piezas B y C).**

5. **RED del diagnóstico.** Crea `ValkeyTestServerTests.cs` para el núcleo de `WaitConnectedAsync`, con tope de 300 ms:
   - `WhenItConnectsItReturnsWithoutDiagnosing`: `isConnected` da `true` al tercer sondeo. Afirma que vuelve sin lanzar y que
     `diagnose` no se llamó. Llamarlo cuesta un `docker exec`, y un diagnóstico de más ensucia la salida.
   - `WhenItNeverConnectsTheFailureCarriesTheDiagnosis`: `isConnected` siempre `false` y `diagnose` devuelve
     `"estado: Exited (137)"`. Afirma `XunitException` cuyo mensaje lleva «no conectó» y `estado: Exited (137)`.
   - `WhenTheDiagnosisThrowsTheFailureStillSaysItDidNotConnect`: `diagnose` lanza `IOException("docker no responde")`. Afirma
     `XunitException` con «no conectó» y «no se pudo diagnosticar: docker no responde».

   RED: no compila (no existe la sobrecarga con delegados). Guarda la salida.
6. **GREEN, harness y criterio 1.** Implementa el núcleo, la sobrecarga con `IContainer` y `DiagnoseAsync` (§ 2.2 B, los cinco
   puntos). Cambia los 4 `Harness` para que reciban el contenedor y se lo pasen; los casos de prueba no cambian. Verde:
   `--filter "FullyQualifiedName~ValkeyTestServerTests"`. Después, en el Mac con Docker Desktop, una clase por corrida, guarda
   la salida literal de cada una:
   - `dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~ValkeyBuyerLoginThrottleTests"`
     (**criterio 1**, 12 casos);
   - lo mismo con `ValkeySessionCacheTests`, `ValkeyBuyerSessionCacheTests` y `ValkeyAclCompatibilityTests` (los otros tres
     harness tocados).

   Para ver el diagnóstico una vez sin dejarlo en el código, apunta a mano un harness a un puerto sin Valkey y copia el
   mensaje al commit; después lo reviertes. Si una corrida sale roja, no la repitas hasta que salga verde: lee el
   diagnóstico, anótalo en el commit y en el cierre, y sigue con el paso 7 con esa evidencia.
7. **Regla (criterio 2).** Reescribe la viñeta «El Valkey de prueba arranca por `tests/Shared/ValkeyStartup.cs`» de
   `.claude/rules/pruebas-y-entorno-local.md`: 75 s de arranque + 20 s de respuesta desde el host, un reintento con
   contenedor nuevo, y el log y la sonda en el mensaje. Si el cliente no conecta, `WaitConnectedAsync` dice el estado del
   contenedor (H1), el ping interno contra el del host (H2) y el estado del cliente con el thread pool (H3). Y el
   2026-12-19 en el Mac: la clase del fixture con ACL cayó entera y sus 2 pruebas con contenedor propio pasaron, causa no
   confirmada. Si el paso 6 dejó un diagnóstico real, la causa se escribe aquí como confirmada. Para cerrar, `git diff --cached`
   sin mojibake y build de `src/Api` sin errores `CS`.

**Cobertura:** criterio 1 → pasos 1–6 (el verde, en el paso 6); criterio 2 → paso 7 (y el paso 6 si deja diagnóstico);
criterio 3 → § 2.1, sin paso de código.

Commits sugeridos: `test(valkey): wait until the test Valkey answers from the host` (pasos 1–4),
`test(valkey): explain why the test Valkey did not connect` (pasos 5–6) y
`docs(rules): how the test Valkey is ready and how to read its diagnosis` (paso 7). Cada uno con la línea `Session:` que pase
quien lo lanza.

## 7. Atajos prohibidos

- **Subir el tope de 30 s de `WaitConnectedAsync`**, el de 75 s de `AttemptTimeout` o el `OperationTimeoutMs` para que la
  prueba aguante más.
- **`[Retry]`, reintento o repetición ciega de la prueba o de la clase**, o correr el filtro hasta que salga verde y
  reportar sólo esa corrida.
- **Marcar `Skip`, borrar o mover a otra categoría** las pruebas de `ValkeyBuyerLoginThrottleTests` o de los otros harness.
- **Silenciar el fallo:** un `catch` que trague la falla de conexión, `WaitConnectedAsync` que vuelva sin afirmar, la sonda que
  cuente como listo un connect TCP sin respuesta, o un diagnóstico que reemplace la falla en vez de acompañarla.
- **Reemplazar el contenedor del fixture o crear otro `ValkeyConnection` a mitad de prueba** cuando no conecta (§ 2.3).
- **Tocar `src/`**: ni `ValkeyConnection.StartupConnectTimeout`, ni las opciones del cliente, ni la ACL.
- **Declarar la causa confirmada en la regla o en el cierre sin el diagnóstico que la muestre.**
- **Correr el gate o la suite completa** desde el implementador.

## 8. Lo que queda al criterio del implementador

- La forma exacta de la sonda (`TcpClient` o `Socket`, cómo lee el primer byte, el tope de cada intento y la pausa entre
  intentos, ~250 ms), mientras sólo cuente como listo una respuesta RESP `+` o `-`.
- Si `Harness.StartAsync` recibe el contenedor y arma la cadena adentro, o recibe la cadena y el contenedor; en los 4 harness
  igual.
- El formato del reporte de `DiagnoseAsync` (una línea por punto, con su rótulo), mientras salgan los cinco puntos en ese
  orden y sin la cadena de conexión.
- Cuántas líneas del log del contenedor van en el diagnóstico, si recortas un log largo.
- Los nombres de las pruebas nuevas. Los de este spec siguen el idioma de cada archivo: inglés en las clases con Docker y
  en `ValkeyTestServerTests`, español en `ValkeyStartupTests`.
- El texto de los `<summary>` y de la viñeta de la regla, en español colombiano, tuteando.
