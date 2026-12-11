# Registro e inicio de sesión del comprador: pre-secuestro de cuenta y login sin bloqueo

Tarjeta: <https://trello.com/c/vUEqJyLS> · Rama: `fix/buyer-signup-hardening` · Fecha: 2026-12-11 · Módulo: Buyers
(más Bootstrapper/Valkey para el contador por cuenta).

## 1. Qué y por qué

Pedido, copiado de la tarjeta «[backend] Registro e inicio de sesión del comprador: pre-secuestro de cuenta y login sin
bloqueo»:

> 1. `BuyerSignup.ReplacePendingRegistration` permite que un atacante registre primero el correo de la víctima. Si la víctima verifica ese correo, la cuenta queda con la contraseña del atacante (pre-account takeover).
> 2. `BuyerSignup` graba el consentimiento legal en `buyers.consents` para un correo que todavía no está verificado.
> 3. El login del comprador no tiene captcha ni bloqueo por cuenta: sólo 10/min por IP. Con varias IP se puede probar contraseñas contra una cuenta.
>
> Arreglo propuesto por el revisor: al verificar, exigir que la contraseña la fije quien tiene el correo, o invalidar el registro pendiente si llega otro con el mismo correo; grabar el consentimiento al verificar; limitador por cuenta en Valkey y/o captcha tras N fallos. Prueba pedida: integración: registro pendiente del atacante → registro de la víctima → verificación → el login con la contraseña del atacante falla. Marcada «Plausible: verificar con una prueba antes de arreglar».

Criterios de aceptación:

- **CA-1.** Una cuenta sin verificar nunca queda verificada con una contraseña que no conoce quien abrió el enlace del
  correo. En los tres órdenes posibles (atacante → víctima → verificación; víctima → atacante → verificación; atacante →
  la víctima abre el enlace que no pidió), el login con la contraseña del atacante no abre sesión.
- **CA-2.** `buyers.consents` no recibe ninguna fila mientras el correo no está verificado. La fila se escribe al
  verificar (o al restablecer la contraseña de una cuenta sin verificar), con la IP, el host y el momento del registro que
  la aceptó, y una sola vez por cuenta.
- **CA-3.** El login del comprador se bloquea por cuenta (por correo), no sólo por IP: tras 5 contraseñas malas en
  15 minutos, desde cualquier mezcla de IP, el siguiente intento responde `429` aunque traiga la contraseña correcta, y
  un correo inexistente se comporta igual (sin enumeración).

Prototipo: ninguno (backend sin pantalla).
Necesidad: ninguna (tarjeta de revisión técnica).
Evidencia: API

## 2. Diseño

### Verificación de los tres puntos en el código (hecha leyendo, antes de diseñar)

- **Punto 1: real, pero no en el orden que trae la prueba pedida.** En el orden de la tarjeta (atacante → víctima →
  verificación) el login del atacante **ya falla hoy**: el registro de la víctima pasa por
  `BuyerAccount.ReplacePendingRegistration` y pone el hash de la víctima, y `BuyerEmailTokenIssuer.IssueAsync` invalida
  el token del atacante (`InvalidateUnusedAsync`). El hueco está en los otros dos órdenes:
  - **Víctima → atacante → verificación.** El registro del atacante reemplaza el hash de la víctima y le manda a la
    víctima un enlace nuevo; la víctima lo abre y `VerifyBuyerEmailHandler` marca la cuenta verificada sin mirar la
    contraseña: queda con la del atacante.
  - **Atacante → la víctima abre el enlace que no pidió.** La víctima recibe «verifica tu correo», hace clic y la cuenta
    queda verificada con la contraseña del atacante.

  El spec 2026-11-07 (`2026-11-07-cuentas-de-comprador-design.md`, «Casos borde», decididos por el diseñador y no por el
  owner) lo dejó como «Riesgo aceptado». Esta tarjeta lo cierra; no revierte ninguna decisión del owner.
  La causa: **verificar sólo prueba que se controla el correo, y la contraseña la fijó cualquiera que conociera ese
  correo.** La prueba pedida se escribe tal cual (queda en verde desde antes, como caracterización) y se suman las dos que
  sí reproducen el hueco (paso 1).
- **Punto 2: real.** `BuyerSignup.SignUpOnceAsync` hace `consents.Add(BuyerConsent.Record(...))` en los dos caminos (correo
  nuevo y sin verificar) antes de cualquier verificación. Cada re-registro suma otra fila, incluida la del atacante con
  su IP sobre el correo de la víctima. Nadie lee `buyers.consents` en el código (sólo se escribe): no hay lectura que
  mover.
- **Punto 3: real.** `POST /buyer/session` sólo lleva `RateLimiterPolicies.StorefrontCredentials` (`Program.cs`: 10 por
  minuto, partición `patrón de ruta | IP del visitante`). `LoginBuyerHandler` no cuenta fallos y `LoginBuyerBody` no
  trae captcha.

### Punto 1: la verificación exige la contraseña del registro

- **Decisión:** `POST /buyer/email/verify` recibe `{ token, password }`. `VerifyBuyerEmailHandler` (Application) busca la
  cuenta del token **sin consumirlo**, compara `password` contra `account.PasswordHash` con `IBuyerPasswordHasher.Verify`
  y sólo si coincide consume el token (`TryConsumeAsync`, sigue atómico) y marca la cuenta verificada. Contraseña mala:
  `BuyerPasswordIncorrectException("password")` → `422 store.buyer.password_incorrect` con el mapa `errors`, y el token
  sigue vivo (un error de tipeo no obliga a reenviar).
- **Por qué ataca la causa:** la cuenta sólo se verifica con el hash cuya contraseña acaba de demostrar quien tiene el
  correo. En «víctima → atacante» la víctima escribe la suya, no coincide con la del atacante y nada se verifica; en
  «enlace no pedido» la víctima no conoce la contraseña y tampoco. Lo peor que puede hacer un atacante es molestar (que
  la víctima tenga que registrarse otra vez), acotado por Turnstile y el limitador por IP del registro.
- **La carrera:** la comparación se repite **dentro** de `BuyerConcurrency.RetryOnceAsync`, contra la cuenta releída que
  se va a marcar. Si un re-registro confirmó entre la lectura y el guardado, el token de antes ya quedó invalidado (no se
  consume) o el guardado choca con `Version` y la relectura trae el hash nuevo, que no coincide: `422`. Nunca se verifica
  un hash distinto del que se comprobó.
- **Pieza nueva en el puerto:** `IBuyerEmailTokenRepository.FindUsableAccountIdAsync(tokenHash, purpose, now)` (lectura de
  `buyers.email_tokens` con las mismas condiciones de `TryConsumeAsync`: sin usar y sin vencer). Infrastructure:
  `BuyerEmailTokenRepository`.
- **Contrato HTTP que cambia (registrado, sin aprobación según `CLAUDE.md` 2026-12-06):** el cuerpo de
  `POST /buyer/email/verify` suma `password` obligatorio (validador: «no vacío», misma regla que `LoginBuyerBodyValidator`,
  sin largo para no describir una credencial válida) y la ruta suma el `422 store.buyer.password_incorrect` (código que ya
  existe en `BuyerErrorCodes`). Motivo: es la única forma de que verificar pruebe la contraseña. **Orden de despliegue:**
  primero el storefront (manda `password`; el backend de hoy lo ignora porque `System.Text.Json` descarta campos de más),
  después el backend. Al cerrar se crea la tarjeta `[storefront]` con `qcode-dev-ai:entregar-al-otro-repo`: la página
  `/cuenta/verificar` pide la contraseña y, ante el `422`, ofrece «¿No creaste esta cuenta? Regístrate de nuevo o restablece
  la contraseña».
- `ReplacePendingRegistration` se queda: un re-registro sigue reemplazando hash y perfil e invalidando los tokens
  (lo que evita que alguien «ocupe» un correo ajeno, spec 2026-11-07). Con este cambio ese reemplazo ya no le da la cuenta a
  nadie que no sepa la contraseña.
- El restablecimiento (`ResetBuyerPasswordHandler`) sigue verificando una cuenta pendiente: quien restablece prueba el
  correo **y fija su propia contraseña**, así que no hay secuestro por ahí.

### Punto 2: el consentimiento se guarda al verificar

- **Decisión:** el registro deja la evidencia **pendiente en la cuenta** y la fila de `buyers.consents` nace al verificar.
  - Domain: `BuyerAccount` suma el consentimiento pendiente (IP del visitante, host de la tienda y momento de la
    aceptación). `Register` y `ReplacePendingRegistration` lo reciben y lo pisan (el último registro manda, que es el único
    cuyo token sigue vivo). Un método nuevo, `ReleasePendingConsent(Guid consentId)`, devuelve el `BuyerConsent` armado con
    `BuyerConsent.Record` (correo de la cuenta, IP, host, `AcceptedAt` = momento del registro) y limpia lo pendiente;
    devuelve `null` si no hay nada pendiente.
  - Application: `BuyerSignup` ya no recibe `IBuyerConsentRepository`; `VerifyBuyerEmailHandler` y
    `ResetBuyerPasswordHandler` (cuando verifica una cuenta pendiente) llaman `ReleasePendingConsent` y agregan la fila en el
    mismo `SaveChanges` que la verificación.
  - Infrastructure: tres columnas nuevas, **nulas**, en `buyers.accounts` (`pending_consent_visitor_ip`,
    `pending_consent_store_host`, `pending_consent_accepted_at`), mismos largos que sus pares de `buyers.consents`.
    Migración `AddBuyerAccountPendingConsent`: el `Up` sólo agrega columnas (no borra ni pisa nada); el `Down` las quita.
- **Por qué ataca la causa:** la fila legal se escribe sólo cuando el correo está probado **y** (por el punto 1) quien lo
  prueba es quien aceptó en el formulario, así que la IP y el momento guardados son suyos. Una cuenta que nunca se verifica
  la borra `BuyerHousekeepingWorker` a los 7 días con su consentimiento pendiente, y `buyers.consents` no se entera.
- **Decisión 11 del spec 2026-11-07** («al crear la cuenta, el comprador acepta la política de datos de la plataforma») se
  respeta: la aceptación sigue siendo la del registro (su IP, su host, su hora); sólo cambia cuándo se escribe la prueba.
- **Cuentas pendientes de antes del despliegue:** ya tienen su fila en `buyers.consents` y no tienen nada pendiente;
  verificar no escribe otra. Las filas viejas no se tocan (`buyers.consents` nunca se borra, regla de `buyers-store`).
- **Restablecer una cuenta sin verificar también libera el consentimiento pendiente** (valor recomendado, ajustable por el
  owner). Es el caso común de quien se registró y olvidó la contraseña antes de verificar. El costo: si la víctima de un
  registro ajeno restablece, hereda la aceptación que hizo el atacante a su nombre. La alternativa (no escribir nada al
  restablecer) deja cuentas verificadas sin prueba de consentimiento.
- No hay lectura que mover: ningún código lee `buyers.consents` (búsqueda en `src/`); el atajo «guardar al verificar sin
  mover la lectura» no aplica.

### Punto 3: contador de fallos por cuenta en Valkey

- **Decisión:** puerto `IBuyerLoginThrottle` en `Modules.Buyers.Application/Ports.cs`, con tres operaciones: cuánto le
  queda al bloqueo de un correo, registrar un fallo y borrar el contador. La clave es el correo normalizado
  (`BuyerEmail.TryNormalize`, o el texto recortado en minúsculas si no normaliza), **exista o no la cuenta**.
  - `LoginBuyerHandler`: antes de hashear pregunta el bloqueo; si está bloqueado lanza
    `RequestRateLimitedException(BuyerErrorCodes.LoginLocked, …, retryAfter)` → `429` con `Retry-After` (el mapeo ya está en
    `ApiExceptionHandler`). Un `Failed` (cuenta inexistente incluida) registra el fallo antes del `401`. Una contraseña
    correcta borra el contador (también si la cuenta no está verificada y sale `403`).
  - `ResetBuyerPasswordHandler` borra el contador tras restablecer: es la salida del dueño si alguien le bloqueó la cuenta
    a propósito.
  - Bootstrapper (`src/Bootstrapper/Valkey/RateLimiting/`): `ValkeyBuyerLoginThrottle` (clave
    `qep:buyer:loginattempts:{ShortHash(correo)}` en `ValkeyKeys`, nunca el correo en claro; `MULTI` + `INCR` +
    `EXPIRE … NX` + `EXEC`, `PTTL` y `DEL`, sin Lua) y `MemoryBuyerLoginThrottle` (por pod, acotado, con `TimeProvider`).
    Se registra en `ValkeyServiceCollectionExtensions` con el interruptor **existente** `Valkey:Areas:RateLimiting`:
    apagado, el de memoria; prendido, el de Valkey, que vuelve al de memoria si Valkey falla (igual que
    `SharedRateLimitPartitions`).
- **Valores (valor recomendado, ajustable por el owner):** 5 fallos en una ventana fija de 15 minutos bloquean hasta que la
  ventana vence (el `Retry-After` es lo que le queda). Van como constantes en Application (`BuyerLoginLockout`), como
  `BuyerAccount.UnverifiedRetention` y los cupos de `Program.cs`, que tampoco salen de configuración.
- **Por qué ataca la causa:** el cupo por IP se esquiva repartiendo intentos entre IP; el contador por correo no, porque
  la partición es el blanco del ataque y no el origen. Contar también los correos inexistentes mantiene la regla de
  `LoginBuyerHandler` de que «no existe» y «contraseña mala» se ven igual.
- **Contrato HTTP que cambia (registrado):** `POST /buyer/session` ya declaraba `429` (el limitador por IP lo devuelve
  pelado); ahora también puede responder `429` con ProblemDetails y el código nuevo `store.buyer.login_locked`
  (constante nueva en `BuyerErrorCodes`) y `Retry-After`. El storefront ya traduce cualquier `429` a `account.429`
  (`qep-storefront/src/features/account/account-form-errors.ts`), así que no necesita cambio para funcionar; la tarjeta
  `[storefront]` lo anota por si quiere un texto propio.
- Riesgo que queda: un atacante puede bloquear por 15 minutos el login de un correo ajeno. Restablecer la contraseña lo
  desbloquea. Es el precio conocido de un bloqueo por cuenta, y por eso la ventana es corta.

### Alternativas descartadas

- **Sólo «invalidar el registro pendiente si llega otro con el mismo correo»** (segunda opción del revisor): ya es lo que
  hace el código hoy (`InvalidateUnusedAsync`) y no cierra «el enlace que la víctima no pidió».
- **Que verificar fije la contraseña** (la página pide una contraseña nueva y descarta la del registro): también cierra el
  hueco, pero vuelve inútil la contraseña del formulario de registro y del checkout; es un cambio de producto en dos
  flujos. Pedir la contraseña ya elegida cambia sólo la página de verificación.
- **No reemplazar el hash en un re-registro (gana el primero):** deja abierto el enlace no pedido y permite «ocupar» un
  correo ajeno por 7 días, lo que el spec 2026-11-07 quiso evitar.
- **Atar el consentimiento al token de verificación** (columnas en `buyers.email_tokens`): equivale al de la cuenta, porque
  cada emisión invalida las anteriores, pero obliga a que `TryConsumeAsync` devuelva más que el id y a copiar los datos en
  cada reenvío.
- **Escribir el consentimiento al verificar con la IP del request de verificación:** la aceptación ocurrió en el registro;
  la IP de quien abre el enlace no es la evidencia de esa aceptación, y obligaría a exigir la IP en `/email/verify`.
- **Bloqueo guardado en `buyers.accounts` (contador y fecha, como el PIN de Soporte):** sólo existe para correos con
  cuenta, así que el `429` delataría qué correos están registrados; además escribe en Postgres en cada fallo.
- **Captcha tras N fallos** (Turnstile en el login): `LoginBuyerBody` no trae token y el storefront no lo pinta en el
  login; es un contrato y una pantalla nuevos, y por sí solo no limita (un servicio que resuelve captchas lo pasa). Si el
  owner lo quiere, va encima del contador, en otra tarjeta.
- **Un área nueva de Valkey (`BuyerLogin`):** pide interruptor, etiqueta de métricas, caso de ACL y entrada en el
  inventario de réplicas para un contador de la misma naturaleza que los limitadores; `RateLimiting` ya cubre todo eso.
- **Camino corto: subir o endurecer sólo el cupo por IP** (por ejemplo 3/min): no cambia nada contra un ataque repartido
  entre IP y castiga a los compradores detrás de una IP compartida.

## 3. Código a imitar

- Verificar comparando contraseña antes de tocar nada: `src/Modules/Buyers/Modules.Buyers.Application/LoginBuyer.cs`
  (`hasher.Verify`, re-hash en la misma unidad de trabajo) y
  `src/Modules/Buyers/Modules.Buyers.Application/DeleteBuyerAccount.cs` (`BuyerPasswordIncorrectException` con su campo).
- Consumir token y reintentar con la cuenta releída:
  `src/Modules/Buyers/Modules.Buyers.Application/BuyerPasswordRecovery.cs` (`ResetBuyerPasswordHandler`).
- Lectura de token sin consumir: `src/Modules/Buyers/Modules.Buyers.Infrastructure/Persistence/BuyerEmailTokenRepository.cs`.
- Estado pendiente en la cuenta y método de dominio que lo cambia:
  `src/Modules/Buyers/Modules.Buyers.Domain/BuyerAccount.cs` (`ReplacePendingRegistration`, `MarkVerificationResent`).
- Mapeo de columnas nuevas: `src/Modules/Buyers/Modules.Buyers.Infrastructure/Persistence/BuyersDbContext.cs`; migración
  aditiva: `src/Modules/Buyers/Modules.Buyers.Infrastructure/Persistence/Migrations/20261108064016_AddBuyerAccountConcurrencyToken.cs`.
- Puerto de Buyers con adaptador de Valkey y su par en memoria: `IBuyerSessionCache` en
  `src/Modules/Buyers/Modules.Buyers.Application/Ports.cs`, `src/Bootstrapper/Valkey/Sessions/ValkeyBuyerSessionCache.cs`,
  `src/Bootstrapper/Valkey/Sessions/MemorySessionCache.cs`.
- Contador `MULTI`/`INCR`/`EXPIRE NX` sin Lua: `src/Bootstrapper/Valkey/RateLimiting/ValkeyFixedWindowRateLimiter.cs`;
  clave hasheada: `src/Bootstrapper/Valkey/ValkeyKeys.cs` (`ShortHash`).
- Registro según el interruptor: `src/Bootstrapper/Valkey/ValkeyServiceCollectionExtensions.cs` (`AddApiKeyTouchGate`).
- `429` con código desde un handler: `src/Modules/Store/Modules.Store.Application/SubmitOrderRequest.cs`
  (`RequestRateLimitedException`).
- Pruebas: `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerVerificationApiTests.cs` y `BuyerSessionApiTests.cs`
  (API de punta a punta con `BuyersApiHarness`, IP de visitante única por request), `tests/Modules/Buyers/Modules.Buyers.UnitTests/LoginBuyerHandlerTests.cs`,
  `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyAclTests.cs` y `ValkeyRegistrationTests.cs`.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (los códigos nuevos y las columnas nuevas están
  nombrados aquí); el `Up` de una migración nunca borra datos (esta sólo agrega columnas nulas) y se informa al owner el
  resultado de revisar el `Up` antes del merge; specs y contratos no piden aprobación, se registran en el cierre.
- `CLAUDE.md` § Convenciones del backend: BFF (el motivo de cada campo nuevo va en el DTO o el cuerpo); ningún status HTTP a
  mano en un handler (`RequestRateLimitedException`, `BuyerPasswordIncorrectException`, mapeo central en
  `src/Api/ApiExceptionHandler.cs`); el 422 de validación lleva `errors`. «403 nunca 404 por tenant» y «permiso nuevo =
  constante + política» no aplican: las rutas son públicas, anónimas, sin tenant en la ruta y sin permisos.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición, nunca `Set-Content`; `dotnet format` no es
  gate; un build con pipe a `tail` miente.
- `.claude/rules/buyers-store.md`: `buyers.consents` es prueba legal, nunca se borra y ninguna purga la toca; todo
  `/buyer/*` lleva `no-store` por `BuyerNoStoreMiddleware` (nada que hacer); las rutas de Buyers leen el cuerpo con
  `ReadBodyAsync`, no con el binder; no devolver `401` con sesión válida (aquí no hay sesión: el `422` de contraseña mala
  sigue el precedente de `password_incorrect`); `BuyerParityTests` amarra las reglas de contraseña con Identity.
- `.claude/rules/infra-valkey-sesiones.md`: todo comando nuevo contra Valkey pasa la ACL de producción (`~qep:*`, sin Lua,
  sin `KEYS`) y suma su caso en `ValkeyAclTests`; un fallo de Valkey se ve como `qep_valkey_fallbacks_total{area=…}`, no
  como error; con más de una réplica el área tiene que estar prendida para que el contador sea compartido.
- `.claude/rules/build-y-despliegue.md` (migraciones y expand/contract): columnas nuevas nulas, sin backfill.
- `tests/ArchitectureTests/ArchitectureTests/BuyersLayerTests.cs`: Application no referencia Infrastructure, EF ni
  StackExchange.Redis; el adaptador de Valkey vive en Bootstrapper, que ya referencia `Modules.Buyers.Application`.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: todo estado en memoria por pod se clasifica, y el
  que tiene versión compartida declara su interruptor en `SharedStateSwitches`.

## 5. Archivos

Producción:

- `src/Modules/Buyers/Modules.Buyers.Domain/BuyerAccount.cs` — consentimiento pendiente; `Register` y
  `ReplacePendingRegistration` lo reciben; `ReleasePendingConsent` lo devuelve como `BuyerConsent` y lo limpia.
- `src/Modules/Buyers/Modules.Buyers.Domain/BuyerErrorCodes.cs` — `LoginLocked = "store.buyer.login_locked"`.
- `src/Modules/Buyers/Modules.Buyers.Application/BuyerSignup.cs` — deja de escribir `buyers.consents`; pasa IP y host al
  dominio.
- `src/Modules/Buyers/Modules.Buyers.Application/VerifyBuyerEmail.cs` — `VerifyBuyerEmailBody` con `Password`, su
  validador, y el handler: busca sin consumir, compara, consume, verifica y libera el consentimiento.
- `src/Modules/Buyers/Modules.Buyers.Application/BuyerPasswordRecovery.cs` — al restablecer, libera el consentimiento
  pendiente y borra el contador de fallos.
- `src/Modules/Buyers/Modules.Buyers.Application/LoginBuyer.cs` — pregunta el bloqueo, registra fallos y borra el contador.
- `src/Modules/Buyers/Modules.Buyers.Application/BuyerLoginLockout.cs` (nuevo) — constantes: 5 fallos, ventana de 15 min,
  y la normalización de la clave.
- `src/Modules/Buyers/Modules.Buyers.Application/Ports.cs` — `IBuyerLoginThrottle` y
  `IBuyerEmailTokenRepository.FindUsableAccountIdAsync`.
- `src/Modules/Buyers/Modules.Buyers.Infrastructure/Persistence/BuyerEmailTokenRepository.cs` — `FindUsableAccountIdAsync`.
- `src/Modules/Buyers/Modules.Buyers.Infrastructure/Persistence/BuyersDbContext.cs` — mapeo de las tres columnas.
- `src/Modules/Buyers/Modules.Buyers.Infrastructure/Persistence/Migrations/<fecha>_AddBuyerAccountPendingConsent.cs` (+
  `.Designer.cs` y `BuyersDbContextModelSnapshot.cs`) — `Up`: tres `AddColumn` nulas; `Down`: sus `DropColumn`.
- `src/Modules/Buyers/Modules.Buyers.Api/PublicBuyerEndpoints.cs` — comentario de `VerifyEmailAsync` y `.ProducesProblem`
  sin cambio de status (ya declara 422 y 429); nada más.
- `src/Bootstrapper/Valkey/RateLimiting/ValkeyBuyerLoginThrottle.cs` (nuevo) — contador compartido con respaldo en memoria.
- `src/Bootstrapper/Valkey/RateLimiting/MemoryBuyerLoginThrottle.cs` (nuevo) — contador por pod, acotado.
- `src/Bootstrapper/Valkey/ValkeyKeys.cs` — `BuyerLoginAttempts(string emailHash)`.
- `src/Bootstrapper/Valkey/ValkeyServiceCollectionExtensions.cs` — registro según `Valkey:Areas:RateLimiting`.

Pruebas:

- `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerAccountTakeoverTests.cs` (nuevo) — los tres órdenes del
  pre-secuestro (CA-1).
- `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerVerificationApiTests.cs` — verify con contraseña: falta,
  mala sin quemar el token, buena; consentimiento al verificar; helper `VerifyAsync` con contraseña.
- `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerRegistrationApiTests.cs` — registrar no escribe consentimiento;
  las afirmaciones de IP y política pasan a después de verificar.
- `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerSessionApiTests.cs` — bloqueo por cuenta (CA-3).
- `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerPasswordRecoveryApiTests.cs` — restablecer libera el
  consentimiento y desbloquea el login.
- `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerSignupRequestedWorkerTests.cs`, `BuyerSignupRaceTests.cs`,
  `BuyerPersistenceTests.cs`, `BuyerHousekeepingTests.cs`, `BuyerAccountApiTests.cs` y `BuyersApiHarness.cs`
  (`RegisterVerifiedAsync`) — se ajustan al consentimiento diferido y al cuerpo nuevo de verify.
- `tests/Modules/Store/Modules.Store.IntegrationTests/BuyerLoginOrderLinkApiTests.cs`, `PublicBuyerOrdersApiTests.cs`,
  `PublicOrderBuyerAccountApiTests.cs` — verify con contraseña; consentimiento del checkout después de verificar.
- `tests/Modules/Buyers/Modules.Buyers.UnitTests/BuyerAccountTests.cs` — consentimiento pendiente y su liberación.
- `tests/Modules/Buyers/Modules.Buyers.UnitTests/BuyerSignupTests.cs`, `LoginBuyerHandlerTests.cs`,
  `BuyersTestDoubles.cs` — dobles del throttle (borde: Valkey) y de la lectura de token; sin `FakeConsents` en el alta.
- `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/MemoryBuyerLoginThrottleTests.cs` (nuevo) — ventana, vencimiento y tope.
- `tests/Bootstrapper/Bootstrapper.UnitTests/Valkey/ValkeyAclTests.cs` y `ValkeyRegistrationTests.cs` — primitivas bajo la
  ACL y elección del adaptador por interruptor.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` — `MemoryBuyerLoginThrottle` como
  `StateClassification.SharedWithLocalFallback` y su interruptor `Valkey__Areas__RateLimiting` en `SharedStateSwitches`
  (estado en memoria por pod: sin la entrada, el inventario de réplicas queda en rojo).

Documentación (en la rama; `docs/estado.md` no se toca aquí):

- `README.md` (filas de `POST /buyer/email/verify` y `POST /buyer/session`, ~línea 1353) — cuerpo y códigos nuevos.
- `.claude/rules/buyers-store.md` — viñeta: verificar exige la contraseña, el consentimiento nace al verificar y el login
  cuenta fallos por correo.
- `docs/superpowers/specs/2026-11-07-cuentas-de-comprador-design.md` — el «Riesgo aceptado» de «Casos borde» apunta a este
  spec como cerrado.

## 6. Pasos

Cada paso: primero la prueba (RED con su salida literal), después el cambio (GREEN). Integración filtrada por nombre
(`--filter "FullyQualifiedName~<Prueba>"`), con `-e DOCKER_HOST=npipe://./pipe/kiri` en Windows.

1. **Pre-secuestro (CA-1, confirma el punto 1).** En `BuyerAccountTakeoverTests`:
   - `AVictimWhoRegistersAfterTheAttackerKeepsTheirOwnPassword` — la prueba pedida en la tarjeta: atacante registra el
     correo de Ana con su contraseña, Ana registra con la suya, Ana verifica con el último enlace, el login con la contraseña
     del atacante responde `401`. **Se espera verde antes del cambio** (caracterización); se anota así en la evidencia.
   - `AnAttackerWhoRegistersAfterTheVictimCannotTakeTheAccountWhenSheVerifies` — Ana registra, el atacante registra el mismo
     correo, Ana abre el último enlace y manda su contraseña: afirma `422 store.buyer.password_incorrect` y que el login con
     la contraseña del atacante **no** abre sesión (`403 store.buyer.email_not_verified`). RED hoy: verify responde `204` y
     el login del atacante `200`.
   - `AVerificationLinkTheVictimDidNotRequestDoesNotActivateTheAttackersPassword` — el atacante registra, Ana abre ese
     enlace con una contraseña cualquiera: `422`, cuenta sin verificar, login del atacante sin sesión. RED hoy por la misma
     razón.

   Cambio: `FindUsableAccountIdAsync` en puerto y repositorio; `VerifyBuyerEmailBody(Token, Password)` con su validador;
   el handler compara antes de consumir y vuelve a comparar contra la cuenta releída dentro de `RetryOnceAsync`. Se
   actualizan el helper `VerifyAsync`, `RegisterVerifiedAsync` y los verify de las pruebas de Store para mandar la
   contraseña.
2. **Contrato de verify.** En `BuyerVerificationApiTests`:
   - `VerifyWithoutAPasswordIs422ValidationFailed` — sin `password`: `422 validation.failed` con `errors.password`.
   - `AWrongPasswordDoesNotBurnTheToken` — mala y luego buena con el mismo token: `422` y después `204`, cuenta verificada.
   RED: hoy el primero da `204` y el segundo `204` a la primera. Cambio: lo del paso 1 ya lo cubre si el validador y el
   orden «comparar antes de consumir» están; si alguna queda verde antes de tiempo, se anota.
3. **Consentimiento diferido (CA-2).**
   - `BuyerAccountTests.RegisteringKeepsTheConsentPendingUntilItIsReleased` y
     `ReplacingAPendingRegistrationReplacesItsPendingConsent` (unitarias, dominio). RED: no compila (no existe el método).
   - `BuyerRegistrationApiTests.RegisteringRecordsNoConsentUntilTheEmailIsVerified` — registrar desde `203.0.113.55`:
     `buyers.consents` vacía; verificar: una fila con esa IP, `acme.lulocrm.com` y la URL de la política. RED hoy: una fila
     tras registrar.
   - `BuyerVerificationApiTests.TheConsentIsTheOneOfTheRegistrationThatGetsVerified` — dos registros del mismo correo desde
     IP distintas y verify con la contraseña del segundo: exactamente una fila, con la IP del segundo. RED hoy: dos filas.
   - `BuyerVerificationApiTests.VerifyingAnAccountWithNoPendingConsentWritesNone` — cuenta pendiente insertada por SQL sin
     columnas pendientes (como las de antes del despliegue): `204` y cero filas nuevas.
   - `BuyerSignupRequestedWorkerTests` (alta del checkout): tras el worker, cero filas; tras verificar, una con la IP y el
     host del pedido (reemplaza las afirmaciones de hoy en las líneas ~108 y ~153).

   Cambio: dominio, mapeo, migración `AddBuyerAccountPendingConsent` (revisar que el `Up` sólo tenga `AddColumn`),
   `BuyerSignup` sin `consents.Add`, `VerifyBuyerEmailHandler` libera y agrega la fila.
4. **Restablecer libera el consentimiento.** `BuyerPasswordRecoveryApiTests.ResettingAnUnverifiedAccountRecordsItsPendingConsent`
   — registro sin verificar, olvidé y restablecer: una fila con la IP del registro. RED: hoy ya hay fila desde el registro
   y la prueba pide cero antes de restablecer. Cambio: `ResetBuyerPasswordHandler` llama `ReleasePendingConsent`.
5. **Bloqueo por cuenta (CA-3).** En `BuyerSessionApiTests` (cada request con IP de visitante distinta, que el harness da por
   defecto):
   - `FiveFailedLoginsFromDifferentIpsLockTheAccount` — cuenta verificada, 5 contraseñas malas, la sexta con la correcta:
     `429`, `code = store.buyer.login_locked` y `Retry-After` > 0. RED hoy: `200`.
   - `AnUnknownEmailLocksTheSameWay` — mismo guion con un correo sin cuenta: el sexto intento es `429` con el mismo código.
   - `ACorrectPasswordClearsTheFailures` — 4 malas, una buena (`200`), 4 malas, una buena: `200`.
   - `BuyerPasswordRecoveryApiTests.ResettingThePasswordUnlocksTheLogin` — bloqueada, restablecer, login con la nueva:
     `200`.
   - `LoginBuyerHandlerTests.ALockedEmailIsRejectedBeforeThePasswordIsChecked` (unitaria, con el doble del throttle) — el
     `429` sale sin crear sesión.

   Cambio: `IBuyerLoginThrottle`, `BuyerLoginLockout`, `BuyerErrorCodes.LoginLocked`, uso en `LoginBuyerHandler` y en el
   restablecimiento, `MemoryBuyerLoginThrottle` registrado con el área apagada (así corre el harness).
6. **Adaptadores de Valkey.**
   - `MemoryBuyerLoginThrottleTests.TheLockEndsWhenTheWindowExpires` (con `FakeTimeProvider`: bloqueado a los 14 min,
     libre a los 15) y `MemoryBuyerLoginThrottleTests.ItKeepsABoundedNumberOfEmails`.
   - `ValkeyAclTests.TheBuyerLoginThrottlePrimitivesPassTheProductionAcl` — `INCR`, `EXPIRE NX`, `PTTL` y `DEL` sobre
     `qep:buyer:loginattempts:*` con el usuario de la ACL, sin respaldo.
   - `ValkeyRegistrationTests` — área `RateLimiting` apagada: `MemoryBuyerLoginThrottle`; prendida:
     `ValkeyBuyerLoginThrottle`.
   - `MultiReplicaInventory` (ArchitectureTests): al aparecer `MemoryBuyerLoginThrottle` el inventario pide clasificarlo;
     se agrega como `SharedWithLocalFallback` con `Valkey__Areas__RateLimiting` en `SharedStateSwitches`.

   RED: no compila (y luego el inventario en rojo). Cambio: los dos adaptadores, `ValkeyKeys.BuyerLoginAttempts`, el
   registro y la entrada del inventario.
7. **Documentación y cierre de bloque.** README (filas de verify y session), viñeta en `.claude/rules/buyers-store.md`,
   nota en el spec 2026-11-07. Corren una vez completas `BuyerVerificationApiTests`, `BuyerSessionApiTests`,
   `BuyerAccountTakeoverTests` y las unitarias de Buyers y de `Bootstrapper.UnitTests/Valkey`. El gate
   (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama, no el implementador. Al cerrar: tarjeta
   `[storefront]` (verify con contraseña, desplegar antes que el backend, texto opcional del `429 login_locked`) y aviso al
   owner del resultado de revisar el `Up` de la migración.

Cobertura: CA-1 → pasos 1 y 2; CA-2 → pasos 3 y 4; CA-3 → pasos 5 y 6.

## 7. Atajos prohibidos

- Subir o endurecer sólo el cupo por IP de `StorefrontCredentials`: no limita un ataque repartido entre IP.
- Captcha en el login sin contador por cuenta: el captcha se resuelve por servicio y no pone tope a una cuenta.
- Contar fallos sólo de cuentas existentes (en `buyers.accounts` o con su id como clave): el `429` delata qué correos
  existen.
- Poner el correo en claro en la clave de Valkey, o un contador con `GetFixedWindowLimiter` en memoria registrado
  directamente (queda por pod sin respaldo ni interruptor), o Lua en Valkey.
- Verificar comparando la contraseña fuera del bloque de reintento, o consumir el token antes de comparar (un tipeo quema
  el enlace) o después sin volver a comparar contra la cuenta releída.
- Hacer `password` opcional en verify «por compatibilidad»: deja el hueco abierto para todo cliente que no lo mande. La
  compatibilidad se resuelve con el orden de despliegue (storefront primero).
- Mover la escritura del consentimiento a verify usando la IP o la hora del request de verificación, o escribir otra fila
  en cada verificación o restablecimiento: la prueba legal es la del registro, una por cuenta.
- Borrar o «limpiar» las filas de `buyers.consents` de cuentas sin verificar que ya existen, o un `Up` que pise algo: la
  tabla nunca se borra y el `Up` es sólo aditivo.
- Armar el `422` o el `429` a mano en el handler o en el endpoint (`Results.Problem`): van por excepción y
  `ApiExceptionHandler`.
- Simular en las pruebas de integración el hasher, el repositorio de tokens o el throttle: la integración corre con los
  reales (el de memoria con el área apagada); los dobles quedan para las unitarias, como las vecinas.
- Pruebas que miran la tabla en vez del efecto donde hay interfaz: el bloqueo se prueba por el `429` de la API, no por el
  contenido de Valkey. Para `buyers.consents` sí se mira la tabla: es lo guardado lo que se prueba.

## 8. Lo que queda al criterio del implementador

- Forma del consentimiento pendiente en el dominio (tres propiedades o un tipo propio mapeado con `OwnsOne` o
  `ComplexProperty`) y nombres finales de las columnas, siempre nulas y con los largos de `buyers.consents`.
- Firma exacta de `IBuyerLoginThrottle` (por ejemplo `GetLockAsync` / `RecordFailureAsync` / `ClearAsync`) y de
  `FindUsableAccountIdAsync`, mientras ninguna operación del throttle lance por un fallo de Valkey.
- Estructura del contador en memoria (`MemoryCache` con tamaño o diccionario con barrido) y su tope, mientras quede
  acotado y use `TimeProvider`.
- Si el re-hash (`SuccessRehashNeeded`) también se aplica al verificar, como en el login.
- Los textos de los logs (sin correos ni hashes; sólo ids y tipo de excepción) y de los `message` de las excepciones.
- Si las pruebas nuevas de verify van en `BuyerVerificationApiTests` o en `BuyerAccountTakeoverTests`, mientras las del
  paso 1 queden juntas y con esos nombres.
- Los valores de 5 fallos y 15 minutos son **valor recomendado, ajustable por el owner**, igual que liberar el
  consentimiento al restablecer: si el owner los cambia en la tarjeta, se cambian las constantes y su prueba.
