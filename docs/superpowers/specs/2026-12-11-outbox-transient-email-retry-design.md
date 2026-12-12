# Reintento de los correos del outbox ante un fallo transitorio del proveedor: diseño

Tarjeta: «[backend] Correos del outbox se pierden ante un fallo transitorio del proveedor» · Rama:
`fix/outbox-transient-email-retry` · Base: `develop` `4ede4b125`

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> `OutboxDeliveryWorker` (módulo Notifications, ~OutboxDeliveryWorker.cs:149-157) marca el correo como `Failed` y lo da por
> procesado ante CUALQUIER fallo del proveedor, aunque sea timeout o 5xx pasajero. Invitaciones, restablecimientos de contraseña y
> avisos se pierden sin reintento. Arreglo propuesto: distinguir fallo transitorio (red, timeout, 429, 5xx) de permanente (4xx de
> dirección inválida). El transitorio se reintenta con backoff y tope de intentos; después sí queda `Failed`.

**Verificado en el código (gana el código):** el hallazgo sigue vigente. `OutboxDeliveryWorker.SendAsync`
(`src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/OutboxDeliveryWorker.cs:142-157`) atrapa toda excepción
que no sea el apagado y llama `notification.MarkFailed(exception.Message, …)`; `ProcessAsync` (líneas 212-263) guarda la notificación
y pone `processed_at` en el mismo `SaveChanges`, así que el mensaje no vuelve. La prueba
`OutboxDeliveryWorkerTests.AProviderTimeoutFailsTheMessageAndTheLoopKeepsGoing` fija hoy ese comportamiento para el timeout del
`HttpClient`. Todos los workers de correo de `Messaging/` (`InvitationDeliveryWorker`, `PasswordResetDeliveryWorker`,
`BuyerEmailDeliveryWorker` y los demás) mandan por ese `SendAsync`, así que el arreglo en la base los cubre a todos.

El reintento ya existe a medias: el reclamo del inbox (`InboxClaims.TryClaimAsync`) cuenta intentos y deja un lease fijo de 2 min
(`OutboxDeliveryWorker.Lease`), y una excepción que sale de `DeliverAsync` fuera del envío deja el reclamo vivo y se reintenta al
vencer el lease, hasta `MaxAttempts = 3`. Lo que falta es que el fallo **transitorio del envío** tome ese camino en vez de cerrar el
mensaje, y que la espera crezca con cada intento.

**Criterios de aceptación:**

1. Un fallo transitorio del envío —timeout del `HttpClient` (`OperationCanceledException` que no es el apagado), red sin respuesta
   (`HttpRequestException` sin `StatusCode`) o respuesta 408, 429 o 5xx— en un intento que no es el último **no** escribe fila en
   `notifications.notifications`, deja `processed_at` en `null` y el mensaje se vuelve a reclamar cuando vence su lease.
2. El lease del reclamo crece con el intento: el reclamo número n dura `OutboxDeliveryWorker.Leases[n - 1]` = 2, 5 y 15 min, y del
   tercero en adelante, 15 min. Esa es también la espera antes del reintento. Todo lease supera el timeout de Infobip (30 s).
3. Un mensaje que falló transitoriamente y en el reintento sale bien termina con una sola notificación `Sent` y `processed_at`.
4. Un fallo transitorio en el último intento (`attempts == MaxAttempts`, con `MaxAttempts = 4`) deja la notificación `Failed` con el
   mensaje de la excepción como `FailureReason` y con su destinatario real (no la fila anónima de `delivery_attempts_exhausted`), y
   cierra el mensaje.
5. Un fallo permanente —cualquier otro status HTTP (400, 401, 403, 404, 422…) o cualquier otra excepción (un render que lanza, un
   `InvalidOperationException`)— sigue como hoy: `Failed` en el primer intento, sin reintento.
6. Un mensaje reclamado `MaxAttempts` veces sin terminar se corta en el reclamo siguiente con `delivery_attempts_exhausted`, como
   hoy pero con el tope en 4.
7. Un fallo transitorio de un mensaje no frena a los demás del lote ni al bucle de `NotificationsDeliveryWorker`.
8. El apagado durante el envío sigue sin marcar nada (`AShutdownRightAfterTheSendStillClosesTheMessage` queda en verde sin tocarla).
9. `InAppOutboxConsumer` no cambia: lease fijo de 2 min y su propio `MaxAttempts = 3`.

Prototipo: no aplica
Necesidad: no aplica (tarjeta de revisión)
Evidencia: ninguna (worker sin UI ni contrato HTTP)

Contrato HTTP: sin cambios. Migración: ninguna (las columnas `attempts` y `claimed_until` de `notifications.inbox_messages` ya
existen; ver §2, D-3).

## 2. Diseño

**Capa y módulo.** Todo en `Modules.Notifications.Infrastructure` (`Messaging/` y `Persistence/`). No hay cambio en Domain ni en
Application, ni referencia nueva entre módulos: `IEmailChannel` queda igual.

**D-1. Clasificar el fallo: `EmailSendFailures.IsTransient(Exception)`.** Clase estática interna nueva en
`Messaging/EmailSendFailures.cs`, al estilo de `FcmErrorMapper.Map` (el mapeo de errores del proveedor de push, en el mismo
módulo):

```csharp
internal static class EmailSendFailures
{
    /// Transitorio: timeout del HttpClient, red sin respuesta, 408, 429 o 5xx. Todo lo demás es permanente.
    internal static bool IsTransient(Exception exception) => exception switch
    {
        OperationCanceledException => true,                       // el apagado ya lo filtró quien llama: es el timeout
        HttpRequestException { StatusCode: null } => true,        // DNS, conexión rechazada o cortada
        HttpRequestException { StatusCode: { } status } =>
            (int)status is 408 or 429 or >= 500,
        _ => false,
    };
}
```

Se apoya en lo que el canal real ya lanza: `InfobipEmailChannel.SendAsync` llama `response.EnsureSuccessStatusCode()`, que lanza
`HttpRequestException` con `StatusCode`, y el timeout de su `HttpClient` lanza `TaskCanceledException`. Los mismos cortes que ya usa el
repo para otros proveedores HTTP: `ShopifyAdminGateway` (429 o ≥ 500), `InstagramTokenRefreshWorker` (0, 408 o ≥ 500),
`SiigoApiClient` (429, ≥ 500, 408).

**D-2. El fallo transitorio deja el reclamo vivo.** En `OutboxDeliveryWorker.SendAsync`:

```csharp
catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
{
    if (EmailSendFailures.IsTransient(exception) && context.Attempt < MaxAttempts)
    {
        throw new TransientEmailSendException(context.Attempt, exception);
    }

    notification.MarkFailed(exception.Message, context.Clock.UtcNow);
}
```

- `TransientEmailSendException` (nueva, `internal sealed class TransientEmailSendException(int attempt, Exception inner) : Exception`,
  en `Messaging/TransientEmailSendException.cs`) lleva el intento para el log.
- `DeliveryContext` gana `public int Attempt { get; init; } = 1;` (propiedad no posicional, así el `new DeliveryContext(…)` de
  `DrainAsync` no cambia). `ProcessAsync` llama `DeliverAsync(record, context with { Attempt = attempts.Value }, stoppingToken)`.
- La excepción sube por `DeliverAsync` y `ProcessAsync` antes del `SaveChanges`, así que no se guarda notificación ni
  `processed_at`; el reclamo ya está commiteado (`InboxClaims` es una sentencia suelta) y el mensaje vuelve cuando vence su lease.
  Es el camino que el worker ya documenta para «una excepción acá deja el reclamo vivo».
- `DrainAsync` gana un `catch (TransientEmailSendException exception)` antes del `catch (Exception)` genérico, que loguea en
  **Warning** con `LogTransientSendFailed(logger, record.Id, exception.Attempt, Consumer, exception.InnerException)` (nuevo
  `[LoggerMessage]`): un tropiezo pasajero no es un `Error`. El `finally` con `ChangeTracker.Clear()` no cambia.
- En el último intento (`context.Attempt >= MaxAttempts`) el transitorio cae al `MarkFailed` de siempre: la notificación queda
  `Failed` con destinatario y motivo reales (criterio 4).

**D-3. El backoff es el lease del reclamo, que crece con el intento.** Mismo mecanismo que `IdentityInboxClaims` y
`ClaimedOutboxConsumer` de Identity (y sus copias en Pipeline, Purchases y Messaging): el reclamo número n dura `leases[n - 1]`, y del
último en adelante, el último; el lease es a la vez la protección de quien envía y la espera antes del reintento. Así no hace falta
columna nueva (`next_attempt_at` sería otra forma de decir `claimed_until`) ni una segunda escritura al fallar.

- `InboxClaims.TryClaimAsync` gana la sobrecarga
  `TryClaimAsync(NotificationsDbContext dbContext, string consumer, Guid messageId, DateTimeOffset now, IReadOnlyList<TimeSpan> leases, CancellationToken cancellationToken)`,
  con el SQL de `IdentityInboxClaims` (arreglo `interval[]`, `LEAST(attempts + 1, cardinality(...))`) sobre
  `notifications.inbox_messages`. La sobrecarga actual con `TimeSpan lease` queda y delega en la nueva con `[lease]`: así
  `InAppOutboxConsumer`, `InboxClaimsTests` e `InAppExportsTests` no cambian (criterio 9).
- `OutboxDeliveryWorker`:
  - `internal static readonly IReadOnlyList<TimeSpan> Leases = [Lease, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];`
    (`Lease` sigue valiendo 2 min y sigue siendo el primero: es el que protege el primer envío).
  - `internal const int MaxAttempts = 4;` (antes 3). Con 2 + 5 + 15 min, el cuarto intento llega unos 22 min después del primero:
    la curva y los cuatro intentos de `ExportJob.RetryDelays` / `ExportJob.MaxAttempts` (D11), que Identity ya copió. El comentario
    de `OrphanUserCleanupWorker` explica por qué Notifications sí abandona: «un correo que llega con media hora de atraso ya no
    sirve»; 22 min queda por debajo.
  - `ProcessAsync` reclama con `InboxClaims.TryClaimAsync(dbContext, Consumer, record.Id, now, Leases, stoppingToken)`.

**Efecto colateral, registrado:** el mensaje envenenado (una excepción fuera del envío, p. ej. `GetEmailAsync` que falla) también
espera 2, 5 y 15 min y se corta al quinto reclamo en vez del cuarto; y el residual de «el proceso muere entre el envío y el guardado»
puede reenviar hasta 15 min después en vez de 2. Ninguno cambia contrato.

**Alternativas descartadas:**

- **Camino corto: un reintento en línea dentro de `SendAsync`** (un `for` con `Task.Delay`, o Polly en el `HttpClient` de Infobip).
  Bloquea el bucle único de `NotificationsDeliveryWorker` —los consumidores de correo drenan en secuencia— durante la espera, y con
  varios segundos de espera el lease de 2 min deja de cubrir el envío y otra réplica retoma el mensaje (dos correos). Rompe el patrón
  del repo, donde el reintento de un consumidor del outbox es el reclamo. Descartado.
- **Que `InfobipEmailChannel` lance una excepción tipada de Application** (`EmailDeliveryException { IsTransient }`), como
  `IPushSender` devuelve `PushTokenResult`. Es más «puerto puro», pero cambia lo que lanza el canal para los cinco adaptadores de
  `src/Bootstrapper/*EmailSender.cs`, que filtran con `exception is not OperationCanceledException`: hoy un timeout se les escapa
  como `TaskCanceledException` y, envuelto, pasaría a atraparse. Es un cambio de comportamiento fuera de esta tarjeta. El clasificador
  vive en la misma capa que el adaptador y sólo mira tipos del BCL que el canal ya lanza.
- **Columna `next_attempt_at` en `notifications.inbox_messages`** (migración aditiva). Duplica `claimed_until`, que ya es «no antes
  de» para el reclamo y para la consulta de candidatos; el repo ya resolvió esto con el lease creciente. Descartado: sin migración.
- **Escribir la espera al fallar (`entry.ClaimedUntil = now + delay` y guardar)**, como `PushDelivery.RetryAt`. Funciona, pero es
  una segunda escritura y un segundo lugar donde vive la curva; con el lease creciente la espera la fija el reclamo, como en Identity.
- **Respetar el `Retry-After` de un 429.** `EnsureSuccessStatusCode` lo descarta y la curva ya espera ≥ 2 min. Fuera de alcance.

## 3. Código a imitar

- Lease creciente en el reclamo (SQL y comentario):
  `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/IdentityInboxClaims.cs` (`TryClaimAsync` con `leases`).
- Regla de la curva en C# y el comentario de «el lease es la espera»:
  `src/Modules/Identity/Modules.Identity.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` (`LeaseFor`).
- La curva 1/5/15 y los cuatro intentos: `src/Modules/Quotations/Modules.Quotations.Domain/ExportJob.cs` (`RetryDelays`,
  `MaxAttempts`), copiada en `src/Modules/Identity/Modules.Identity.Infrastructure/Messaging/OrphanUserCleanupWorker.cs`.
- Transitorio contra permanente con tope por intentos, en el mismo módulo:
  `src/Modules/Notifications/Modules.Notifications.Infrastructure/HrBirthdays/HrBirthdayDeliveryProcessor.cs` (`FailOrRetry`,
  `IsTransient`) y `src/Modules/Notifications/Modules.Notifications.Infrastructure/Push/PushDeliveryProcessor.cs` (rama
  `PushTokenResult.Retry`).
- Mapeo de errores del proveedor como clase estática: `src/Modules/Notifications/Modules.Notifications.Infrastructure/Push/FcmErrorMapper.cs`.
- Cortes de status HTTP transitorios: `src/Modules/Integrations/Modules.Integrations.Infrastructure/Shopify/ShopifyAdminGateway.cs:336`,
  `src/Modules/Integrations/Modules.Integrations.Infrastructure/Meta/InstagramTokenRefreshWorker.cs:203`.
- Pruebas: `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/OutboxDeliveryWorkerTests.cs` (`RecordingEmailChannel.OnSend`,
  `PutInboxAsync`, `FindInboxAsync`) y `tests/Modules/Notifications/Modules.Notifications.UnitTests/InfobipEmailChannelTests.cs`
  (`CapturingHandler`).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el `Up` de una migración nunca borra datos (acá no hay
  migración); commits con `Session:` y `Co-Authored-By:`; nunca a `main`.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (nunca `Set-Content`); `Api.exe` o la API del
  debugger bloquean el build de las pruebas de integración; un subagente en un worktree usa rutas absolutas.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador no corre el gate; integración filtrada por nombre de prueba;
  la clase completa una vez al final del bloque; `-e DOCKER_HOST=npipe://./pipe/kiri` en Windows.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva va en unitarias, Postgres sólo para lo que toca la base; el harness de
  Notifications usa `MigratedPostgres`; lo que activa una integración externa se fija en el harness (`Notifications:EmailProvider = log`).
- `.claude/rules/build-y-despliegue.md` (`Notifications:EmailProvider` por ambiente): el canal de producción es `InfobipEmailChannel`;
  el de log nunca lanza, así que el reintento sólo se ejerce con el doble de pruebas o con Infobip.
- `.claude/rules/tenancy-y-servicios.md` (outbox y `OrphanUserCleanupWorker`): los workers de Notifications leen el outbox con
  anti-join contra su inbox; el abandono tras el tope es a propósito en Notifications.
- `.claude/rules/infra-valkey-sesiones.md` (timbre del outbox): el bucle sigue en `NotificationsDeliveryWorker`; nada cambia en el
  timbre, y un mensaje que espera su lease no se ve como candidato.
- `.claude/rules/buyers-store.md`: los correos del comprador re-chequean el borrado de la cuenta en cada `DeliverAsync`, así que un
  reintento después de borrar la cuenta tampoco envía.

## 5. Archivos

Producción (`src/Modules/Notifications/Modules.Notifications.Infrastructure/`):

- `Messaging/EmailSendFailures.cs` (nuevo): `EmailSendFailures.IsTransient(Exception)`, la regla de §2 D-1.
- `Messaging/TransientEmailSendException.cs` (nuevo): la señal interna de «reintentar», con `Attempt` y la excepción original como
  `InnerException`.
- `Messaging/OutboxDeliveryWorker.cs`: `MaxAttempts = 4`, `Leases`, `DeliveryContext.Attempt`, `SendAsync` con la rama transitoria,
  `ProcessAsync` con `context with { Attempt = … }` y el reclamo por `Leases`, `DrainAsync` con el `catch` y el `LogTransientSendFailed`
  nuevos; resúmenes XML de la clase, de `MaxAttempts` y de `SendAsync` al día.
- `Persistence/InboxClaims.cs`: sobrecarga con `IReadOnlyList<TimeSpan> leases`; la de `TimeSpan lease` delega en ella.
- `Channels/InfobipEmailChannel.cs`: sólo el comentario de `RequestTimeout` (nombra `OutboxDeliveryWorker.Leases`).

Comentarios que quedan falsos (Identity, sólo texto):

- `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/IdentityInboxClaims.cs`: «allá es uno fijo» pasa a decir que
  Notifications también crece para los correos (y sigue fijo para `InAppOutboxConsumer`).

Pruebas:

- `tests/Modules/Notifications/Modules.Notifications.UnitTests/EmailSendFailuresTests.cs` (nuevo): la tabla transitorio/permanente.
- `tests/Modules/Notifications/Modules.Notifications.UnitTests/InfobipEmailChannelTests.cs`: lo que lanza el canal real ante 503 y
  400 se clasifica bien; la prueba del lease pasa a recorrer `Leases`.
- `tests/Modules/Notifications/Modules.Notifications.UnitTests/OutboxDeliveryWorkerTests.cs`: la curva y el tope.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InboxClaimsTests.cs`: el reclamo con curva.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/OutboxDeliveryWorkerTests.cs`: el timeout reescrito, el
  reintento que sale, el último intento, el permanente, y las dos `Theory` del tope movidas a 4.

## 6. Pasos

Dos bloques. Bloque A (pasos 1-3) es unitario; bloque B (pasos 4-6) toca la base. Un commit por paso.

**Paso 1 — clasificador (criterios 1 y 5).**
Prueba primero, `EmailSendFailuresTests`:
- `[Theory] ATransientProviderFailureIsRetried(Exception failure)` con `HttpRequestException("x", null, null)`, con status 408, 429,
  500, 502, 503 y 504 (`new HttpRequestException("x", null, HttpStatusCode.X)`), y
  `new TaskCanceledException("…HttpClient.Timeout…", new TimeoutException())`: afirma `IsTransient == true`.
- `[Theory] APermanentProviderFailureIsNotRetried(Exception failure)` con status 400, 401, 403, 404 y 422, y
  `new InvalidOperationException("render")`: afirma `false`.
(Los datos van por `TheoryData<Exception>` o por status con `MemberData`.) RED: no compila (`EmailSendFailures` no existe).
Cambio: `Messaging/EmailSendFailures.cs`.

**Paso 2 — el canal real lanza lo que el clasificador espera (criterios 1 y 5).**
Prueba primero, en `InfobipEmailChannelTests` (extender `CapturingHandler` con un status configurable):
- `AServiceUnavailableAnswerIsATransientFailure`: el handler responde 503; `InfobipEmailChannel.SendAsync` lanza y
  `EmailSendFailures.IsTransient(lanzada)` es `true`.
- `ABadRequestAnswerIsAPermanentFailure`: responde 400; `IsTransient` es `false`.
Sin cambio de producción esperado: si alguna queda en rojo, el clasificador se corrige (es la guarda de que D-1 lee lo que el canal
lanza de verdad). RED: compila sólo tras el paso 1; si pasan en verde a la primera, se deja constancia en el commit.

**Paso 3 — curva y tope (criterio 2 y 6).**
Prueba primero:
- En `OutboxDeliveryWorkerTests` (unitarias): `TheClaimLeaseGrowsTwoFiveFifteenMinutes` afirma
  `Leases == [2 min, 5 min, 15 min]` con literales; `AMessageIsTriedFourTimesBeforeItIsCut` afirma `MaxAttempts == 4`.
- En `InfobipEmailChannelTests`, `TheClaimLeaseOutlastsTheProviderTimeout` pasa a `EveryClaimLeaseOutlastsTheProviderTimeout`:
  todo elemento de `OutboxDeliveryWorker.Leases` es mayor que `InfobipEmailChannel.RequestTimeout`.
RED: no compila (`Leases` no existe). Cambio: `Leases` y `MaxAttempts = 4` en `OutboxDeliveryWorker` (todavía sin usarlos en el
reclamo).

**Paso 4 — el reclamo con curva (criterio 2, 9).**
Prueba primero, en `InboxClaimsTests`:
- `[Theory] ARetakenClaimLastsTheLeaseOfItsAttempt(int seededAttempts, int expectedMinutes)` con `(0, 2)` (sin fila: el primer
  reclamo), `(1, 5)`, `(2, 15)` y `(5, 15)`: siembra con `PutInboxAsync` (lease vencido) salvo el caso 0, reclama con la sobrecarga
  nueva y `OutboxDeliveryWorker.Leases`, y afirma con `FindInboxAsync` que `ClaimedUntil == now + expectedMinutes` (el `now` que se
  pasó, con tolerancia de 1 ms por la precisión de Postgres) y que `Attempts == seededAttempts + 1`.
- Las pruebas actuales de `InboxClaimsTests` siguen con la sobrecarga de `TimeSpan` y en verde (criterio 9).
RED: no compila (no existe la sobrecarga). Cambio: sobrecarga en `InboxClaims` con el SQL de `IdentityInboxClaims`; la de `TimeSpan`
delega. Integración filtrada: `--filter "FullyQualifiedName~InboxClaimsTests.ARetakenClaimLastsTheLeaseOfItsAttempt"`.

**Paso 5 — el worker reintenta el transitorio (criterios 1, 3, 4, 5, 7).**
Prueba primero, en `OutboxDeliveryWorkerTests` (integración):
- Reescribir `AProviderTimeoutFailsTheMessageAndTheLoopKeepsGoing` como
  `AProviderTimeoutKeepsTheMessageForARetryAndTheLoopKeepsGoing`: mismo arranque con el bucle real; afirma que el dueño **no** tiene
  notificación, que el inbox del mensaje queda con `ProcessedAt == null`, `Attempts == 1` y `ClaimedUntil` unos 2 min adelante; y
  que el segundo mensaje sale `Sent` (el bucle sigue).
- `AServerErrorIsRetriedWhenItsLeaseExpiresAndThenSent`: `OnSend` lanza `HttpRequestException("infobip down", null,
  HttpStatusCode.ServiceUnavailable)` en la llamada 1 y nada después; `DrainAsync` → sin notificación ni `processed_at`; se vence el
  lease con `PutInboxAsync(processedAt: null, claimedUntil: ahora − 1 min, attempts: 1)`; `DrainAsync` → una sola notificación
  `Sent`, `Assert.Single(channel.Sent)`, `Attempts == 2`, `ProcessedAt` no nulo.
- `ATransientFailureOnTheLastAttemptFailsTheMessageWithItsRecipient`: siembra `attempts: 3` vencido; `OnSend` lanza 503; afirma una
  notificación `Failed` del dueño (consultada por `ownerUserId`, no por `Guid.Empty`) con `RecipientAddress` no vacío y
  `FailureReason == "infobip down"`, `Attempts == 4`, `ProcessedAt` no nulo.
- `APermanentProviderRejectionFailsAtOnce`: `OnSend` lanza `HttpRequestException("invalid address", null, HttpStatusCode.BadRequest)`;
  un solo `DrainAsync` → notificación `Failed` con ese motivo, `Attempts == 1`, `ProcessedAt` no nulo.
- `AClaimWhoseLeaseExpiredIsRetakenAndCountsTheAttempt`: agregar `[InlineData(3)]` (el reclamo llega a 4, el borde, y envía).
- `AMessageClaimedThreeTimesOrMoreWithoutFinishingIsFailedWithoutSending` pasa a
  `AMessageClaimedFourTimesOrMoreWithoutFinishingIsFailedWithoutSending` con `[InlineData(4)]` y `[InlineData(5)]`.
RED: las cuatro primeras fallan por aserción (hoy el timeout y el 503 cierran el mensaje `Failed`; el último intento sale con
`MaxAttempts` del paso 3 pero sin reclamo por curva). Cambio: `TransientEmailSendException`, `DeliveryContext.Attempt`, la rama de
`SendAsync`, `ProcessAsync` con `context with { Attempt = attempts.Value }` y el reclamo por `Leases`, el `catch` y
`LogTransientSendFailed` en `DrainAsync`. Integración filtrada por cada nombre; al final del bloque, la clase completa
`OutboxDeliveryWorkerTests` y las vecinas que pasan por la base común (`BuyerEmailDeliveryTests`, `DeliveryWorkersCharacterizationTests`,
`InvitationNotificationTests`), una vez.

**Paso 6 — documentación en el código (sin prueba).**
Resúmenes XML de `OutboxDeliveryWorker` (clase, `MaxAttempts`, `SendAsync`, `DrainAsync`), comentario de `InfobipEmailChannel.RequestTimeout`
y de `IdentityInboxClaims`. Commit `docs:` o dentro del commit del paso 5, a criterio. Build de `src/Api` en verde.

Cobertura: criterio 1 (pasos 1, 2, 5), 2 (3, 4), 3 (5), 4 (5), 5 (1, 2, 5), 6 (3, 5), 7 (5), 8 (prueba existente, sin tocar, en la
corrida de la clase), 9 (4).

## 7. Atajos prohibidos

- Reintentar en línea dentro de `SendAsync` (`for` + `Task.Delay`, Polly o un `DelegatingHandler` de reintento en el `HttpClient` de
  Infobip): bloquea el bucle único y rompe la garantía del lease (§2).
- Agregar una columna `next_attempt_at` o cualquier migración: la espera es `claimed_until`.
- Copiar el SQL del reclamo en una segunda sentencia en vez de que la sobrecarga de `TimeSpan` delegue en la de la curva.
- Clasificar por el texto de `exception.Message` (`Contains("503")`): se clasifica por tipo y por `StatusCode`.
- Tragar la excepción transitoria sin log, o loguearla en `Error` como la falla genérica.
- Tocar `InAppOutboxConsumer`, su `MaxAttempts` o su lease.
- Cambiar `IEmailChannel` o lo que lanza `InfobipEmailChannel` (afecta a los `*EmailSender` del Bootstrapper; §2).
- Dejar en verde la prueba vieja del timeout cambiando sólo su aserción a lo que salga: se reescribe con el comportamiento del
  criterio 1 y su nombre nuevo.
- Simular `InboxClaims`, `OutboxDeliveryWorker` u otra pieza propia: el único doble es el canal (`RecordingEmailChannel`) y el
  `HttpMessageHandler` del canal real, que son el borde.
- Pruebas tautológicas: los valores esperados (2/5/15 min, 4, los status) van como literales, no leídos de `Leases` ni de
  `MaxAttempts`, salvo en la prueba de «todo lease supera el timeout», que es un invariante.

## 8. Lo que queda al criterio del implementador

- Si `IsTransient` usa `switch` de patrones o `if` encadenados, y si los status van como `HttpStatusCode` o como `int`.
- La forma de los datos de las `Theory` (`TheoryData<Exception>`, `MemberData` o status como `int`).
- El texto exacto de `LogTransientSendFailed` (en inglés, como los demás `[LoggerMessage]` del archivo) y su `EventId`, si lo pone.
- Cómo extender `CapturingHandler` para devolver otro status (constructor o propiedad).
- Si el paso 6 va en su propio commit `docs:` o dentro del paso 5.
- La tolerancia de tiempo al comparar `ClaimedUntil` (precisión de microsegundos de Postgres), siempre que distinga 2 de 5 y de 15 min.
- Si la prueba de la curva en `InboxClaimsTests` es una `Theory` o varias `Fact`.
