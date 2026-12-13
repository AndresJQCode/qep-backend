# Login del comprador: bloqueo por correo + IP y tope alto sólo por correo

Tarjeta: Trello `GU6Gp5AW` (<https://trello.com/c/GU6Gp5AW>), «[backend] Login del comprador: bloqueo por correo + IP y
tope alto sólo por correo (que un tercero no pueda bloquear a la víctima)». Rama: `feature/buyer-login-lockout-ip`.
Decisión del owner, 2026-12-13: opción B. Sin migraciones, sin cambio de contrato HTTP, sin cambio en el storefront.

## 1. Qué y por qué

Pedido literal de la tarjeta (resumen fiel):

> `BuyerLoginLockout` (Modules.Buyers.Application) cuenta los intentos sólo por correo (hash:
> `ValkeyKeys.BuyerLoginAttempts(emailHash)`; respaldo `MemoryBuyerLoginThrottle`): 5 intentos en 15 min y el sexto da
> `429 store.buyer.login_locked` aunque la contraseña sea correcta. Quien conozca el correo de un comprador puede dejarlo
> sin login cada 15 minutos.
> Decisión, opción B: contador principal por correo + IP (5 en 15 min, como hoy): un atacante sólo se bloquea a sí mismo.
> Tope alto sólo por correo (propuesta: 50 por hora; el valor final lo fija el spec con su motivo): frena un ataque
> distribuido desde muchas IPs contra un mismo correo. Login correcto limpia el contador correo + IP (como hoy). Definir en
> el spec si limpia también el del correo. Mismo contrato: `429 store.buyer.login_locked` con `Retry-After`. La IP del
> visitante sale del mismo lugar que hoy usa la tienda. Clave en Valkey con hash, nunca en claro. Ambos adaptadores
> (Valkey y memoria) y sus pruebas. Descartadas: A, C (Turnstile), D.

Verificado en el código (2026-12-13, rama sobre `develop` `9e74e8820`):

- `IBuyerLoginThrottle` (`src/Modules/Buyers/Modules.Buyers.Application/Ports.cs:170`) lo usan **sólo dos** caminos:
  `LoginBuyerHandler` (`LoginBuyer.cs:60` reserva, `:107` limpia con contraseña correcta, también si la cuenta no está
  verificada) y `ResetBuyerPasswordHandler` (`BuyerPasswordRecovery.cs:129`, limpia tras restablecer: «la salida del
  dueño»). `ChangeBuyerPasswordHandler` y `DeleteBuyerAccountHandler` **no** lo usan: van con sesión y el limitador
  `StorefrontCredentials`; esta tarjeta no los toca.
- La IP del login hoy es opcional: `PublicBuyerEndpoints.LoginAsync` (`:282`) pasa
  `StorefrontClient.TryGetDeclaredVisitorIp` (header `X-Qep-Visitor-Ip`, sólo con la clave del storefront y si parsea como
  IP) y la guarda en la sesión. El restablecimiento no lee IP (`ResetPasswordAsync`, `:325`, «Sin IP ni Turnstile»).
- El storefront (`qep-storefront`, rama `develop`) toma la IP del ingress o del socket (`src/middleware.ts:143`), la manda
  en `X-Qep-Visitor-Ip` en toda llamada (`src/lib/storefront-api/client.ts:144`) y rechaza el login sin IP antes de llamar
  al backend (`session-endpoint.test.ts:181`, `store.public.visitor_ip_required`).
- El endpoint sólo responde con la clave del storefront (`StorefrontKeyFilter`): sin clave nadie llega al contador.

Criterios de aceptación:

- **CA-1.** Cinco intentos de un mismo correo desde una misma IP en 15 minutos pasan; el sexto desde esa IP es
  `429 store.buyer.login_locked` con `Retry-After`, aunque traiga la contraseña correcta (como hoy).
- **CA-2.** Ese bloqueo no alcanza a otra IP: el dueño, desde su IP, entra con su contraseña aunque un tercero haya
  bloqueado su par correo + IP.
- **CA-3.** Tope por correo: **50 intentos por hora** contados desde cualquier IP; el intento 51 de la ventana, desde
  cualquier IP, es `429 store.buyer.login_locked` con `Retry-After` (lo que falta de la hora).
- **CA-4.** Un intento rechazado por el bloqueo correo + IP **no** cuenta para el tope por correo: una sola IP nunca agota
  el tope.
- **CA-5.** Atómico: de N peticiones concurrentes, como mucho 5 por par correo + IP y 50 por correo llegan a verificar la
  contraseña, en los dos adaptadores.
- **CA-6.** Login correcto limpia el contador correo + IP de esa IP y **no** el del correo.
- **CA-7.** Restablecer la contraseña limpia el contador del correo y el del par correo + IP de la IP que restablece (si el
  storefront la declara).
- **CA-8.** Sin IP declarada, el intento cuenta en un balde fijo por correo (`unknown`): nunca falla abierto.
- **CA-9.** Las claves de Valkey llevan hash, nunca el correo ni la IP en claro, y sus comandos pasan la ACL de producción.
- **CA-10.** El respaldo en memoria sigue acotado: muchas IPs no expulsan un bloqueo, y llenar la tabla de pares no deja
  sin login a otros (cae al tope por correo); sólo una tabla de correos llena de bloqueados falla cerrada con
  `FullTableRetryAfter`.
- **CA-11.** Contrato HTTP igual: mismo código, mismo `Retry-After`, mismas rutas y cuerpos.

Prototipo: ninguno

Necesidad: decisión pendiente de <https://trello.com/c/vUEqJyLS> (merge `bdcd40cbc`).

Evidencia: ninguna

## 2. Diseño

Todo queda en las piezas que ya existen; no hay capa ni patrón nuevo.

**Application (`Modules.Buyers.Application`).**

- `BuyerLoginLockout` (constantes, como hoy):
  - `MaxFailures = 5` y `Window = 15 min` pasan a ser los del par correo + IP (se conservan los nombres).
  - Nuevas `EmailMaxAttempts = 50` y `EmailWindow = TimeSpan.FromHours(1)`.
  - Nueva `UnknownVisitor = "unknown"` (el mismo literal de `StorefrontClient.VisitorIp` y del limitador `External` de
    `Program.cs`).
  - `KeyOf(email)` se queda; nueva `VisitorKeyOf(string? visitorIp)`, que devuelve la IP o `UnknownVisitor` si viene
    vacía.
  - El XML doc dice por qué 50 por hora (abajo).
- `IBuyerLoginThrottle` cambia de forma; es un puerto interno, no un contrato HTTP:
  - `Task<TimeSpan?> TryReserveAttemptAsync(string emailKey, string visitorKey, CancellationToken)`: reserva **primero**
    en el par. Si el par pasa del tope, devuelve su `Retry-After` y **no** toca el contador del correo (CA-4). Si el par
    pasa, reserva en el correo, y si éste pasa del tope devuelve el `Retry-After` del correo.
  - `Task ClearVisitorAsync(string emailKey, string visitorKey, CancellationToken)`: borra sólo el par. La usa el login
    correcto.
  - `Task ClearAfterResetAsync(string emailKey, string visitorKey, CancellationToken)`: borra el correo y el par de esa
    IP. La usa el restablecimiento.
- `LoginBuyerHandler`:
  - Reserva con `KeyOf(email)` y `VisitorKeyOf(command.VisitorIp)`.
  - Con contraseña correcta llama `ClearVisitorAsync`.
  - El 429 sigue saliendo como `RequestRateLimitedException(BuyerErrorCodes.LoginLocked, …, remaining)`: sin cambio.
- `ResetBuyerPasswordCommand` gana `string? VisitorIp` (`ResetBuyerPasswordCommand(Host, VisitorIp, Body)`) y
  `ResetBuyerPasswordHandler` llama `ClearAfterResetAsync(KeyOf(email), VisitorKeyOf(command.VisitorIp))`.

**Api (`Modules.Buyers.Api`).** `ResetPasswordAsync` pasa la IP **opcional** con el mismo
`StorefrontClient.TryGetDeclaredVisitorIp` que usa `LoginAsync`. No la exige: el contrato del restablecimiento no cambia
(sin IP sigue siendo `204`). El comentario «Sin IP ni Turnstile» se corrige: ahora lee la IP sólo para levantar el
bloqueo de esa IP.

**Bootstrapper (`Bootstrapper/Valkey`).**

- `ValkeyKeys`: `BuyerLoginAttempts(emailHash)` se reemplaza por dos claves.
  - `BuyerLoginAttemptsByVisitor(pairHash)` es `qep:buyer:loginattempts:ip:{ShortHash(emailKey + "|" + visitorKey)}`. El
    separador no es ambiguo porque la parte del visitante es una IP o `unknown` y nunca lleva `|`.
  - `BuyerLoginAttemptsByEmail(emailHash)` es `qep:buyer:loginattempts:email:{ShortHash(emailKey)}`.
  - Llevan nombres nuevos y no reusan la clave vieja, para que en el `RollingUpdate` un pod viejo (que sigue contando 5
    en 15 min en `qep:buyer:loginattempts:{hash}`) no mezcle su semántica con la nueva. La clave vieja vence sola en
    ≤ 15 min; no se borra nada.
- `ValkeyBuyerLoginThrottle`: reservar es, dentro de **un** `gateway.TryAsync(ValkeyArea.RateLimiting, …)`, el mismo
  `MULTI` + `INCR` + `EXPIRE … NX` + `PTTL` + `EXEC` de hoy, primero sobre el par (ventana 15 min) y, sólo si el par
  pasa, otro igual sobre el correo (ventana 1 h). Sin Lua (la ACL lo quita). Sin TTL, bloquea por la ventana entera de
  ese contador, como hoy. Si Valkey falla, cae a `_fallback.TryReserve(emailKey, visitorKey)`. Los `Clear*` borran
  también en el respaldo, como hoy, y en Valkey hacen `DEL` de una o de las dos claves.
- `MemoryBuyerLoginThrottle`: dos tablas acotadas con la misma regla de hoy, una de pares (tope 5, ventana 15 min) y una
  de correos (tope 50, ventana 1 h), cada una de `DefaultMaxEntries = 10_000`. Todo bajo el mismo `lock`.
  - Con la tabla llena, cada tabla barre lo vencido y luego expulsa la entrada **no bloqueada** de ventana más antigua.
    Nunca expulsa una bloqueada.
  - Si la **tabla de pares** está llena de bloqueados, el intento **no se rechaza**: se salta el par y lo decide el tope
    por correo. Así un atacante con muchas IPs no deja sin login a nadie, y tampoco abre la puerta, porque el tope por
    correo sigue rigiendo.
  - Si la **tabla de correos** está llena de bloqueados, la clave nueva falla cerrada con `FullTableRetryAfter`, como
    hoy. Llenarla cuesta 50 intentos aceptados por correo, cada uno pasando su par.

**Por qué 50 por hora.**

- Un par da como mucho 20 intentos por hora (5 cada 15 min). Una sola IP nunca llega al tope, y el atacante necesita al
  menos 3 IPs para cruzarlo.
- Un comprador honesto con casa, celular y oficina (3 IPs × 5) no se acerca.
- Acota el ataque distribuido a 1 200 intentos por correo al día.
- Más alto deja adivinar más a un ataque distribuido. Más bajo deja que menos IPs bloqueen al dueño. El tope también lo
  limpia el restablecimiento, que es la salida del dueño.

**Por qué el login correcto no limpia el contador del correo.** Mientras el tope no se pasa, el dueño entra igual. Cuando
se pasa, el dueño no puede entrar para limpiarlo. Limpiarlo en cada login correcto sólo le devolvería al ataque
distribuido sus 50 intentos cada vez que el dueño entra. El restablecimiento sí lo limpia: cambia la contraseña y deja
sin valor los intentos anteriores.

**Por qué el restablecimiento limpia sólo el par de su IP.** No hay forma de enumerar los pares de un correo en Valkey
sin `KEYS`/`SCAN` (ACL y costo). Los pares de otras IPs son de quien falló desde ellas y vencen en ≤ 15 min. El caso
normal («fallé 5 veces, pedí el enlace y lo abrí en el mismo equipo») queda resuelto.

**Sin IP declarada (`unknown`).**

- Sólo el BFF con la clave llega al endpoint, y el storefront siempre declara la IP.
- Un login sin IP cae en un balde por correo compartido, que es el comportamiento de hoy y nunca falla abierto.
- No se usa la IP del socket como respaldo: sería la del pod del BFF, un balde igual de compartido pero que cambia con los
  pods.
- No se exige la IP (`RequireVisitorIp`): cambiaría el contrato del login (hoy acepta sin IP) sin ganar nada.

**Inventario multi-réplica.** `MemoryBuyerLoginThrottle` sigue siendo el mismo tipo, en
`MultiReplicaInventory.State` y en `SharedStateSwitches` (`Valkey__Areas__RateLimiting`); sólo cambia el texto de su
evidencia (claves `qep:buyer:loginattempts:ip:*` y `:email:*`). Si el implementador saca las tablas a un tipo anidado,
corre `MultiReplicaInventoryTests` para ver que el escaneo no pide una entrada nueva.

Glosario (`docs/glosario.md`): no define términos de login ni de bloqueo. No se agrega ninguno: «par correo + IP» y «tope
por correo» son de este spec.

Alternativas descartadas:

- **Camino corto: cambiar sólo la clave de hoy a correo + IP** (opción A): deja pasar el ataque distribuido. El owner lo
  descartó.
- **Contar el tope por correo antes del par:** una sola IP (10 por minuto por el limitador `StorefrontCredentials`)
  agotaría el tope en 5 minutos y bloquearía al dueño. Es lo que CA-4 prohíbe.
- **Limpiar el tope por correo en cada login correcto:** le devuelve el presupuesto al ataque distribuido (arriba).
- **Exigir la IP en el login o usar la del socket:** lo primero cambia el contrato; lo segundo da un balde compartido que
  cambia con los pods.
- **Lua o un hash por correo con `HINCRBY`/`HEXPIRE` para limpiar todos los pares:** la ACL de producción quita Lua, y el
  TTL por campo depende de la versión del servidor. Rompe el patrón `MULTI`/`INCR`/`EXPIRE NX` de
  `infra-valkey-sesiones.md`.
- **Agrupar IPv6 por /64:** el limitador `StorefrontCredentials` particiona por la IP tal cual. El tope por correo ya
  cubre la rotación de direcciones.
- **Turnstile en el login (C) o dejarlo (D):** el owner los descartó.

## 3. Código a imitar

| Pieza | Archivo a imitar |
| --- | --- |
| Constantes del par y del correo en `BuyerLoginLockout` | `src/Modules/Buyers/Modules.Buyers.Application/BuyerLoginLockout.cs` (las de hoy) |
| Reserva atómica en Valkey de dos contadores | `src/Bootstrapper/Valkey/RateLimiting/ValkeyBuyerLoginThrottle.cs` (`TryReserveAttemptAsync`, la transacción de hoy, repetida por clave) |
| Tablas acotadas que no expulsan bloqueos | `src/Bootstrapper/Valkey/RateLimiting/MemoryBuyerLoginThrottle.cs` (`TryReserve`, `SweepExpired`, `EvictOldestUnlocked`) |
| Claves con hash | `src/Bootstrapper/Valkey/ValkeyKeys.cs` (`BuyerLoginAttempts`, `ShortHash`) |
| IP opcional del storefront en el restablecimiento | `src/Modules/Buyers/Modules.Buyers.Api/PublicBuyerEndpoints.cs` (`LoginAsync`, `:282`) |
| Doble del puerto | `tests/Modules/Buyers/Modules.Buyers.UnitTests/BuyersTestDoubles.cs` (`FakeLoginThrottle`) |
| Pruebas del adaptador en memoria | `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/MemoryBuyerLoginThrottleTests.cs` |
| Pruebas del adaptador Valkey con la ACL | `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyBuyerLoginThrottleTests.cs` y `ValkeyAclTests.TheBuyerLoginThrottlePrimitivesPassTheProductionAcl` |
| Integración con IP fija | `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyersApiHarness.cs` (`PostAsync(..., visitorIp:)`) y `BuyerPasswordRecoveryApiTests.ResettingAnUnverifiedAccountDiscardsItsPendingConsentWithoutRecordingIt` (fija `visitorIp`) |

## 4. Reglas del repo que aplican

- `.claude/rules/buyers-store.md`, viñeta «Verificar el correo exige la contraseña…»: la reserva va **antes** de verificar
  la contraseña y es atómica; el respaldo en memoria nunca expulsa una entrada bloqueada. Esa viñeta se actualiza en esta
  rama con la regla nueva (par + tope por correo, qué limpia cada camino).
- `.claude/rules/infra-valkey-sesiones.md`:
  - Un comando nuevo pasa la ACL de producción (`~qep:* … -@scripting`): sin Lua, prefijo `qep:`. Las primitivas del
    limitador las cubre `ValkeyAclTests`.
  - El contador es `MULTI` + `INCR` + `EXPIRE … NX` + `EXEC`.
  - Con más de una réplica el área compartida tiene que estar prendida (`MultiReplicaInventory.SharedStateSwitches`).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (códigos y rutas salen del código); commits con
  `Session:` y `Co-Authored-By:`; `docs/estado.md` no se toca en la rama.
- `CLAUDE.md` § Convenciones: ningún status HTTP a mano, el 429 sale por `RequestRateLimitedException` y
  `ApiExceptionHandler`; Application no referencia Bootstrapper ni StackExchange.Redis (`ArchitectureTests`).
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición (UTF-8, sin mojibake); un subagente usa rutas
  absolutas del worktree.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre mientras se itera, en Kiri
  (`-e DOCKER_HOST=npipe://./pipe/kiri`); el gate lo corre quien cierra la rama.
- Sin regla de migraciones: no hay migración.

## 5. Archivos

Producción:

- `src/Modules/Buyers/Modules.Buyers.Application/BuyerLoginLockout.cs`: constantes del par y del correo, `UnknownVisitor`
  y `VisitorKeyOf`, con el motivo del 50 por hora.
- `src/Modules/Buyers/Modules.Buyers.Application/Ports.cs`: firma nueva de `IBuyerLoginThrottle` (reserva con visitante,
  `ClearVisitorAsync`, `ClearAfterResetAsync`) y su XML doc.
- `src/Modules/Buyers/Modules.Buyers.Application/LoginBuyer.cs`: reserva por correo + visitante; limpia sólo el par;
  comentarios del handler.
- `src/Modules/Buyers/Modules.Buyers.Application/BuyerPasswordRecovery.cs`: `ResetBuyerPasswordCommand` con
  `string? VisitorIp`; el handler llama `ClearAfterResetAsync`.
- `src/Modules/Buyers/Modules.Buyers.Api/PublicBuyerEndpoints.cs`: `ResetPasswordAsync` pasa la IP declarada opcional.
- `src/Modules/Buyers/Modules.Buyers.Domain/BuyerErrorCodes.cs`: comentario de `LoginLocked` (par o tope por correo); el
  código no cambia.
- `src/Bootstrapper/Valkey/ValkeyKeys.cs`: `BuyerLoginAttemptsByVisitor` y `BuyerLoginAttemptsByEmail` reemplazan a
  `BuyerLoginAttempts`.
- `src/Bootstrapper/Valkey/RateLimiting/ValkeyBuyerLoginThrottle.cs`: dos transacciones en orden par → correo, borrados
  y claves con hash.
- `src/Bootstrapper/Valkey/RateLimiting/MemoryBuyerLoginThrottle.cs`: dos tablas acotadas; la de pares llena de
  bloqueados cae al tope por correo.
- `src/Bootstrapper/Valkey/ValkeyServiceCollectionExtensions.cs`: sólo el XML doc de `AddBuyerLoginThrottle` («por
  correo + IP y tope por correo»).

Pruebas:

- `tests/Modules/Buyers/Modules.Buyers.UnitTests/BuyersTestDoubles.cs`: `FakeLoginThrottle` anota
  `(emailKey, visitorKey)` en `Reserved`, `ClearedVisitor` y `ClearedAfterReset`.
- `tests/Modules/Buyers/Modules.Buyers.UnitTests/LoginBuyerHandlerTests.cs`: reserva con la IP, balde `unknown`, limpieza
  sólo del par.
- `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/MemoryBuyerLoginThrottleTests.cs`: par, tope, CA-4, limpiezas,
  concurrencia y cotas de las dos tablas.
- `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyBuyerLoginThrottleTests.cs`: lo mismo contra Valkey con la ACL,
  claves sin datos en claro y respaldo.
- `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyAclTests.cs`: las primitivas sobre las dos claves nuevas.
- `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerSessionApiTests.cs`: las pruebas de bloqueo pasan a IP fija;
  se agregan la de otra IP y la del tope por correo.
- `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerPasswordRecoveryApiTests.cs`: el restablecimiento levanta
  el par de su IP y el tope por correo.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: texto de evidencia de `MemoryBuyerLoginThrottle`.

Documentación (en la rama, no es `estado.md`):

- `.claude/rules/buyers-store.md`: la viñeta del login con la regla nueva.
- `README.md` (fila 4 de la tabla de compradores, `POST /buyer/session`): el texto del 429 dice «el sexto intento del
  correo desde la misma IP en 15 min, o el 51 del correo en una hora desde cualquier IP».

## 6. Pasos

Tres bloques (CLAUDE.md § Ejecución de planes por bloques). Cada paso es RED → GREEN con la salida literal. El RED de un
cambio de firma es la salida del build.

**Bloque 1: puerto, constantes y handlers (Buyers).**

1. RED: en `LoginBuyerHandlerTests`, `TheAttemptIsReservedForTheEmailAndTheVisitorIp`. Login con
   `VisitorIp = "203.0.113.7"`; afirma `Reserved == [("ana@correo.com", "203.0.113.7")]`. No compila (el doble y el
   puerto no tienen visitante). GREEN: firma nueva de `IBuyerLoginThrottle`, `BuyerLoginLockout.VisitorKeyOf`, doble
   nuevo, `LoginBuyerHandler` reserva con `VisitorKeyOf(command.VisitorIp)`. Adapta los adaptadores sólo para compilar
   (el comportamiento se prueba en el bloque 2) y ajusta las pruebas que ya existían a la tupla. Cubre CA-1 a nivel del
   handler.
2. RED: `ALoginWithoutAVisitorIpIsCountedInTheUnknownBucket`. Login con `VisitorIp = null`; afirma la reserva
   `("ana@correo.com", "unknown")`. GREEN: `VisitorKeyOf(null)` devuelve `UnknownVisitor`. Cubre CA-8.
3. RED: `ACorrectPasswordClearsOnlyTheVisitorCounter` (reemplaza a
   `ACorrectPasswordClearsTheAttemptsEvenWhenTheEmailIsNotVerified` y conserva su caso, cuenta sin verificar → 403).
   Afirma `ClearedVisitor == [("ana@correo.com", ip)]` y `ClearedAfterReset` vacío. GREEN: el handler llama
   `ClearVisitorAsync`. Cubre CA-6. `ALockedEmailIsRejectedBeforeThePasswordIsChecked` y
   `EveryAttemptIsReservedAndAFailureDoesNotClearEvenWhenThereIsNoAccount` se ajustan a la tupla, sin cambiar su caso.
4. Restablecimiento: `ResetBuyerPasswordCommand(Host, VisitorIp, Body)`. El handler llama
   `ClearAfterResetAsync(KeyOf(email), VisitorKeyOf(command.VisitorIp))` y el endpoint pasa la IP declarada opcional. El
   RED es el build (el constructor nuevo del comando); el comportamiento se prueba de punta a punta en el paso 13, porque
   hoy no hay prueba unitaria del handler de restablecimiento y las vecinas lo cubren por integración.

**Bloque 2: adaptadores (Bootstrapper).**

5. RED, `MemoryBuyerLoginThrottleTests`:
   - `TheFirstFiveAttemptsFromOneVisitorPassAndTheSixthIsLocked`: 5 `null` y el sexto `15 min`.
   - `AnotherVisitorOfTheSameEmailIsNotLocked`: tras bloquear `("ana", "203.0.113.10")`, `("ana", "203.0.113.20")` da
     `null`.

   GREEN: la tabla de pares. Cubre CA-1 y CA-2.
6. RED:
   - `TheEmailCapLocksEveryVisitorAfterFiftyAttempts`: 10 IPs × 5 dan `null`; el 51, desde una IP nueva, da `1 h`.
   - `TheEmailLockEndsWhenItsHourExpires`: con `ManualTimeProvider`, a los 59 min da `1 min` y a los 60 da `null`.
   - `AttemptsRejectedByTheVisitorLockDoNotCountTowardsTheEmailCap`: una IP hace 100 intentos y otra IP sigue pasando 5.

   GREEN: la tabla de correos, consultada sólo si el par pasa. Cubre CA-3 y CA-4.
7. RED:
   - `ClearVisitorForgetsOnlyThatVisitor`: tras 45 intentos repartidos y `ClearVisitorAsync` de una IP, esa IP vuelve a
     pasar y el intento 51 del correo sigue bloqueado.
   - `ClearAfterResetForgetsTheEmailCapAndThatVisitor`: tras el tope, la IP que restablece y una IP nueva pasan.

   GREEN: los dos `Clear*`. Cubre CA-6 y CA-7.
8. RED:
   - `ConcurrentAttemptsFromOneVisitorNeverExceedTheLimit`: 200 tareas, 5 `null`.
   - `ConcurrentAttemptsFromManyVisitorsNeverExceedTheEmailCap`: 200 tareas, cada una con su IP; 50 `null`.

   GREEN: todo bajo el mismo `lock`. Cubre CA-5.
9. RED, cotas, adaptando las cuatro de hoy a cada tabla:
   - `AFullVisitorTableOfUnlockedEntriesEvictsTheOldestUnlockedOne`.
   - `ALockedVisitorEntryStaysLockedAfterManyNewVisitorsFillTheTable`: muchas IPs no expulsan el bloqueo.
   - `AVisitorTableFullOfLockedEntriesFallsBackToTheEmailCap`: una clave nueva da `null`, y aun así el tope por correo la
     frena en el 51.
   - `AnEmailTableFullOfLockedEntriesRejectsWithAShortRetryAfter`: `FullTableRetryAfter`.
   - `AFullTableSweepsExpiredWindowsBeforeRejecting`.

   GREEN: barrido, expulsión y caída al tope por correo. Cubre CA-10.
10. RED, `ValkeyBuyerLoginThrottleTests` (contenedor con la ACL; correo nuevo por prueba). Reescribe las de hoy a la
    tupla y agrega:
    - `TwoInstancesShareTheVisitorCounter`.
    - `AnotherVisitorIsNotLocked`.
    - `TheEmailCapIsSharedAcrossVisitorsAndPods`: 50 entre dos pods y el 51 bloqueado.
    - `RejectedVisitorAttemptsDoNotCountTowardsTheEmailCap`: lee el `GET` de la clave del correo.
    - `TheRetryAfterOfTheEmailCapComesFromItsKeyTtl`.
    - `TheKeysNeverHoldTheEmailOrTheIpInTheClear`: empiezan por `qep:buyer:loginattempts:ip:` y
      `qep:buyer:loginattempts:email:` y no contienen el correo ni la IP.
    - `ClearVisitorDeletesOnlyThePairKey`.
    - `ClearAfterResetDeletesBothKeys`.
    - `WithValkeyDownTheMemoryFallbackCountsAndLocks` y `ClearAlsoForgetsTheAttemptsCountedInTheMemoryFallback`
      (adaptadas).

    Cada una afirma cero respaldos donde aplica. GREEN: `ValkeyKeys` nuevas y las dos transacciones en orden. Cubre CA-1
    a CA-7 y CA-9.
11. RED: `ValkeyAclTests.TheBuyerLoginThrottlePrimitivesPassTheProductionAcl` usa `BuyerLoginAttemptsByVisitor` y
    `BuyerLoginAttemptsByEmail` (mismo `MULTI`/`INCR`/`EXPIRE NX`/`PTTL` y `DEL`). No compila mientras exista sólo
    `BuyerLoginAttempts`. GREEN: el paso 10 ya lo deja verde. Cubre CA-9. Actualiza la evidencia en
    `MultiReplicaInventory.cs` y corre `MultiReplicaInventoryTests` y `ValkeyRegistrationTests`.

**Bloque 3: punta a punta (Buyers.IntegrationTests) y documentación.**

12. RED, `BuyerSessionApiTests`. El limitador `StorefrontCredentials` permite 10 por minuto por ruta y por IP: ninguna
    prueba manda más de 10 a `/session` desde la misma IP en un minuto.
    - `FiveFailedLoginsFromOneIpLockOnlyThatIp` reemplaza a `FiveFailedLoginsFromDifferentIpsLockTheAccount`: desde
      `203.0.113.10`, 5 veces 401 y el sexto `AssertLockedAsync`; desde `203.0.113.20`, la contraseña correcta da 200.
      Hoy falla: el sexto desde la otra IP da 429.
    - `FiftyFailedLoginsFromManyIpsLockTheEmailForEveryIp`: 50 veces 401 con IP única; el 51, con la contraseña correcta
      e IP nueva, da `AssertLockedAsync` y `Retry-After` ≤ 1 h.
    - `ConcurrentBadPasswordsFromOneIpNeverVerifyMoreThanTheLimit` reemplaza a
      `ConcurrentBadPasswordsNeverVerifyMoreThanTheLimit`: 10 concurrentes desde una IP, 5 verificaciones, 5 veces 401 y
      5 veces 429.
    - `AnUnknownEmailLocksTheSameWay` y `ACorrectPasswordClearsTheFailures` pasan a IP fija, sin cambiar su caso.

    GREEN: lo de los bloques 1 y 2. Cubre CA-1, CA-2, CA-3, CA-5, CA-6 y CA-11 (mismo código y `Retry-After`).
13. RED, `BuyerPasswordRecoveryApiTests`:
    - `ResettingThePasswordUnlocksTheLogin` pasa a IP fija: bloquear desde `203.0.113.30`, restablecer con la misma IP
      (helper `ResetAsync` con `visitorIp`) y entrar desde esa IP da 200.
    - `ResettingThePasswordLiftsTheEmailCap`: 50 veces 401 con IP única y el 51 da 429; restablecer; entrar desde una IP
      nueva da 200.
    - Un restablecimiento sin IP sigue dando 204: la prueba de hoy `ResetChangesThePasswordAndRevokesEverySession` ya lo
      cubre si se llama sin `visitorIp`, o se agrega `ResetWithoutAVisitorIpIsStill204`.

    GREEN: el paso 4. Cubre CA-7 y CA-11.
14. Documentación: la viñeta de `.claude/rules/buyers-store.md`, la fila 4 de `README.md` y los XML doc tocados. Sin
    prueba (es texto); se revisa contra el código final. `docs/estado.md` y su registro los actualiza quien mergea, en
    `develop`.

Evidencia: ninguna. No se crea ni se cambia un endpoint ni su contrato: mismas rutas, mismo
`429 store.buyer.login_locked` con `Retry-After`, y el restablecimiento sigue aceptando la llamada sin IP.

## 7. Atajos prohibidos

- Cambiar sólo `KeyOf` a «correo + IP» sin el tope por correo (opción A, descartada por el owner).
- Contar el tope por correo antes del par, o en paralelo con él: una IP sola agotaría el tope (CA-4).
- Leer el contador y contar después (dos pasos no atómicos) en vez de reservar con `INCR` en un `MULTI`.
- Usar Lua, `KEYS` o `SCAN` para limpiar todos los pares de un correo.
- Poner la IP o el correo en claro en la clave de Valkey, o reusar `qep:buyer:loginattempts:{hash}` con la semántica
  nueva.
- Exigir la IP en el login (`RequireVisitorIp`) o caer a la IP del socket.
- Expulsar entradas bloqueadas para hacer sitio, o rechazar a todos cuando se llena la tabla de pares.
- Borrar las pruebas de bloqueo por correo de hoy en vez de reescribirlas al caso nuevo; dejar pruebas que sigan
  pasando con IPs distintas sin afirmar el par.
- Ajustar el `Retry-After` o el cuerpo del 429 a mano en el handler.

## 8. Lo que queda al criterio del implementador

- Si las dos tablas del adaptador en memoria van como un tipo anidado privado o como dos diccionarios con helpers, sin
  cambiar el comportamiento ni el inventario multi-réplica.
- Los nombres exactos de las pruebas y de los helpers privados, si dicen lo mismo que los de § 6.
- Cómo se pasan los topes a las pruebas de cota (constructor `internal` con `maxEntries` para las dos tablas o uno por
  tabla).
- Si `ResetWithoutAVisitorIpIsStill204` se agrega o se cubre con una prueba que ya existe.
- La redacción de los XML doc y de la viñeta de la regla, mientras digan el motivo del 50 por hora y qué limpia cada
  camino.
