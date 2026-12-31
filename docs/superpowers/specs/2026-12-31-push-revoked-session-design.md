# 989 - Avisos push: una sesión revocada deja de recibirlos

- **Tarjeta:** https://trello.com/c/0cmlylS3 (`[backend]`, `Deuda:`)
- **Rama:** `fix/push-revoked-session-989`
- **Parte de:** el push de WMS (`2026-11-28-wms-tiempo-real-y-push-design.md` §4.5 y §4.6), el de mensaje entrante
  (`2026-12-04-push-mensaje-entrante-design.md`) y el de restaurante (`2026-12-31-restaurant-items-ready-push-design.md`). Lo que no se
  nombra aquí sigue como allá.

## Qué y por qué

Un celular registrado para avisos queda atado a una membresía, no a la sesión que lo registró. Si esa sesión se revoca en el servidor y la
membresía sigue activa, `PushDeliveryProcessor` le sigue enviando: lee `notifications.push_devices` sólo por tenant y miembro. Un aviso de
Mensajería lleva el nombre del contacto, así que es información que sigue llegando a un celular al que ya se le quitó el acceso. Pasa en los
tres orígenes (WMS, Mensajería y Restaurante), que comparten el procesador. Además, WMS cuenta ese celular como forma de alcanzar al
operario (`WmsOperatorReachability`).

Es una conclusión de leer el código: el paso 1 la confirma con una prueba antes de cambiar nada.

Necesidad: https://trello.com/c/lIma5Lxu

Prototipo: no hay

Evidencia: ninguna

**Criterios de aceptación** (de la tarjeta):

| CA | Criterio | Pasos |
| --- | --- | --- |
| CA-1 | Una prueba muestra que, al cerrar o revocar una sesión, el dispositivo de esa instalación deja de recibir avisos; los demás dispositivos del mismo miembro siguen recibiendo | 1 a 7 |
| CA-2 | Los tres archivos usan un solo juego de ayudantes (por ejemplo, en `InAppTestSupport`), y sus pruebas pasan sin cambiar lo que afirman | 1, 9 |

## Diseño

```
PUT …/me/devices/{installationId}
  cookie → SessionCookieAuthenticationHandler (claim qep_sid = id de la sesión)
         → RegisterPushDeviceHandler (IPushRegistrationSession.SessionId) → push_devices.session_id

PushDeliveryProcessor: … presencia → dispositivos del miembro → IPushDeviceSessions.FindRevokedAsync → envía sólo a los demás
WmsOperatorReachability: dispositivos de los miembros        → IPushDeviceSessions.FindRevokedAsync → cuenta sólo los demás
                                                                   └─ Bootstrapper lee identity.sessions
```

El dispositivo guarda el **id** de la sesión que lo registró. **Justo antes de enviar** se pregunta a Identity cuáles de esas sesiones están
revocadas, y a esos dispositivos no se les envía. No hay evento ni limpieza al revocar: `identity.sessions.revoked_at` es el punto único por
el que pasan todos los caminos.

### Piezas

| Pieza | Dónde | Qué hace |
| --- | --- | --- |
| `SessionPrincipal(Guid UserId, Guid SessionId)` | Identity.Application, `ISessionService.cs` | `ValidateAsync` devuelve también el id. `CachedSession` ya lo trae, así que un acierto de caché no lee la base |
| `QepClaimTypes.SessionId = "qep_sid"` | Bootstrapper/Authentication | Claim que pone sólo `SessionCookieAuthenticationHandler` |
| `IPushRegistrationSession { Guid? SessionId { get; } }` | Notifications.Application/Push | Puerto: la sesión de la petición que registra el dispositivo, o `null` |
| `HttpPushRegistrationSession` | Bootstrapper/Authentication | Lee el claim sólo de la identidad autenticada con el esquema `QepSession` |
| `IPushDeviceSessions` | Notifications.Application/Push | Puerto: `Task<IReadOnlySet<Guid>> FindRevokedAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)` |
| `PushDeviceSessions` | Bootstrapper | Consulta tipada sobre `IdentityDbContext.Sessions` |
| `PushDevice.SessionId` (`Guid?`), columna `session_id uuid NULL` | Notifications.Domain / Infrastructure | El enlace |
| `PushSkipReasons.SessionRevoked = "session_revoked"` | Notifications.Domain | El miembro tiene dispositivos, pero todos de sesiones revocadas |

`FindRevokedAsync` devuelve los ids pedidos **menos** los que tienen fila con `RevokedAt == null`. Con la lista vacía responde vacío sin
consultar. No mira `ExpiresAt` ni `LastSeenAt`.

### Todos los caminos que revocan

| Camino | Código | Queda cubierto porque |
| --- | --- | --- |
| Cerrar sesión (web o app) | `POST /auth/logout` → `SessionService.RevokeAsync` | marca `revoked_at` de esa sesión; las demás del usuario siguen |
| Restablecer la contraseña | `PasswordReset` → `RevokeAllForUserAsync` | marca todas las no revocadas, también las vencidas |
| Suspender o quitar una membresía | `SessionRevocationWorker` | marca todas las del usuario, **también si sigue activo en otra empresa**: ahí la compuerta de membresía no alcanza |
| Borrar un usuario huérfano | `OrphanUserCleanupWorker` | borra la fila, y una sesión sin fila cuenta como revocada |
| SQL a mano de un runbook sobre `identity.sessions` | ninguno | se lee la misma columna |

No existe otro: no hay cambio de contraseña con sesión abierta, ni estado «desactivado» de un usuario (`UserStatus` sólo tiene `Invited` y
`Active`), ni una ruta para revocar una sesión ajena. Si se agregan y marcan `revoked_at`, quedan cubiertos sin tocar Notifications.

Cerrar sesión en el navegador revoca sólo la sesión del navegador: el celular, que tiene la suya, sigue recibiendo.

### Casos

- **Dispositivos de antes del cambio** (`session_id` nulo): siguen recibiendo. La app hace el `PUT` cada vez que arranca con sesión y
  empresa, y al recibir un token nuevo; ahí quedan enlazados. Hasta entonces una revocación no los corta.
- **Sesión nueva en la misma instalación:** el `PUT` pisa `session_id` con la nueva. Revocar la vieja no afecta al dispositivo.
- **`PUT` que se cruza con la revocación:** aunque la fila se escriba después de revocar, queda con el id revocado y no recibe. Un borrado
  por evento perdería esta carrera.
- **Entrega ya en cola, aplazada por presencia o en reintento:** se pregunta en cada intento, después de la presencia.
- **Falla la lectura de Identity:** la excepción no se atrapa. La fila conserva su reclamo y se reintenta, como con `FindReadyTableAsync`.
  Enviar sin saber sería justo el defecto.
- **Membresía suspendida y luego reactivada:** sus sesiones quedaron revocadas, así que el celular vuelve a recibir cuando la persona inicia
  sesión otra vez.
- **Stub de desarrollo:** no hay claim, `session_id` queda nulo y el dispositivo recibe como hoy. **Clave de API:** no entra a
  `…/me/devices` (sólo a `/api/v1/external`); el adaptador igual ignora esa identidad.
- **Límite que queda:** lo que FCM ya aceptó antes de revocar puede llegar después (celular apagado, dentro del TTL), igual que una revocación
  que cae entre la pregunta y el envío.

### Contrato y compatibilidad

- **HTTP:** nada cambia. Ruta, cuerpo (`platform`, `token`), respuestas y códigos de `PUT` y `DELETE …/me/devices/{installationId}` son los
  mismos; toda versión de la app sirve.
- **`qep-android` no necesita cambios.** Verificado en `develop` (`d3f6dce`), en `PushTokenSync` y `AuthRepository`: el login deja la empresa
  en nulo y al elegirla vuelve a registrar; al arrancar con sesión guardada también. Con un 401 borra el token de FCM y no intenta `DELETE`.
- **Migración:** sólo añade una columna nula. No rellena, no borra y no pisa datos. Es aditiva.
- **Rollout:** un pod viejo no escribe ni mira `session_id`. Si atiende el `PUT` de un inicio de sesión nuevo sobre una fila ya enlazada, la
  deja con la sesión anterior hasta el siguiente `PUT`. Y mientras envíe, sigue enviando a sesiones revocadas. Ambas cosas terminan con el
  rollout.

### Decisiones

- `Decisión tomada: el dispositivo guarda el id de la sesión (nunca el token ni su hash) y el servidor lo saca de la cookie ya validada; alternativa: que la app mande un identificador de sesión en el cuerpo; se deshace con: dejar de escribir y leer session_id; fuente: CachedSession.SessionId, SessionService.ValidateAsync y SessionCookieAuthenticationHandler.`
- `Decisión tomada: se pregunta por la revocación al enviar; alternativa: un evento por outbox al revocar y un consumidor que borre dispositivos, descartada porque deja pasar lo que se envíe antes de consumirlo, pierde la carrera con un PUT en vuelo y exige publicar desde cada camino; se deshace con: quitar el filtro del procesador y del adaptador de WMS; fuente: los cuatro caminos de la tabla y PushRecipientGate, que ya re-chequea así.`
- `Decisión tomada: una sesión vencida por tiempo (30 días absolutos o 7 de inactividad, las mismas para web y celular) no corta los avisos; sólo la revocación; alternativa: exigir sesión vigente, que dejaría sin avisos a un operario que pasa una semana sin abrir la app; se deshace con: comparar también ExpiresAt y LastSeenAt en PushDeviceSessions; fuente: QepSessionOptions, README (Authentication:Session) y RevokeAllForUserAsync, que también marca las vencidas.`
- `Decisión tomada: un dispositivo sin sesión conocida sigue recibiendo; alternativa: exigir el enlace, que cortaría a todos los celulares al desplegar; se deshace con: tratar null como revocada en el procesador; fuente: encargo de la tarjeta y PushTokenSync de qep-android.`
- `Decisión tomada: una sesión sin fila cuenta como revocada; alternativa: tratarla como desconocida; se deshace con: invertir la consulta de PushDeviceSessions; fuente: OrphanUserCleanupWorker, único que borra filas de sesión.`
- `Decisión tomada: el dispositivo de una sesión revocada se filtra y no se borra; sale por la purga de 270 días o al registrarse de nuevo; alternativa: borrarlo al detectarlo, que suma una escritura destructiva sin que cambie quién recibe; se deshace con: un DELETE por id y session_id en el procesador; fuente: InAppNotificationRetentionWorker.PurgeStaleDevicesAsync y el tope de PushDeviceRepository, que saca primero al que no se renueva.`
- `Decisión tomada: motivo propio session_revoked cuando no queda ningún dispositivo por esta causa; alternativa: reutilizar no_device, que esconde por qué no llegó; se deshace con: devolver NoDevice; fuente: PushSkipReasons, valores de texto sin CHECK en la base.`
- `Decisión tomada: WMS deja de contar como alcanzable a quien sólo tiene celulares de sesiones revocadas; alternativa: tocar sólo el envío, y el motor le asignaría tareas que nadie le avisa; se deshace con: quitar el filtro de WmsOperatorReachability; fuente: WmsOperatorReachability.FindReachableAsync y AutoAssignmentEngine.`
- `Decisión tomada: puerto propio IPushRegistrationSession; alternativa: sumar SessionId a IExecutionContext, que obliga a cambiar decenas de dobles de prueba por un solo consumidor; se deshace con: mover la propiedad; fuente: búsqueda de «: IExecutionContext» y HttpApiCaller como precedente.`
- `Decisión tomada: los ayudantes van en PushTestSupport.cs, con una clase base PushRig; alternativa: InAppTestSupport, que la tarjeta da como ejemplo y que ya mezcla la campana con otros módulos; se deshace con: mover el archivo; fuente: los tres Rig de hoy, que repiten también campos, dobles y DisposeAsync.`

**Descartado además:** una FK a `identity.sessions` (los módulos no tienen FK entre esquemas) y consultar `ISessionCache` (su clave es el
hash del token y una ausencia no dice nada). El camino corto, un `JOIN` en SQL crudo desde Notifications, rompe la frontera entre módulos.

## Código a imitar

| Pieza | Archivo |
| --- | --- |
| `HttpPushRegistrationSession` | `src/Bootstrapper/ApiKeys/HttpApiCaller.cs` (identidad por esquema, `IHttpContextAccessor`) |
| `PushDeviceSessions` | `src/Bootstrapper/PushRecipientGate.cs`; la lista de ids tipados, como `UserRepository.ListByIdsAsync` |
| Puertos en Notifications | `src/Modules/Notifications/Modules.Notifications.Application/Push/IPushSender.cs` |
| Migración | `…/Persistence/Migrations/20261231202502_AddRestaurantPushDeliveries.cs`, sólo su `AddColumn` |
| Prueba con sesión real | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/RealAuthenticationApiTests.cs`; el emisor del token, `MessagingApiHarness.IssueGoogleIdToken` |
| Prueba unitaria del claim | `tests/Bootstrapper/Bootstrapper.UnitTests/SupportViewerTests.cs` |
| Registro que resuelve | `CompositionRootTests.ThePushPortsResolve` |

## Reglas del repo que aplican

- `CLAUDE.md`: el `Up` nunca borra datos; TDD; Notifications no ve a Identity y el adaptador va en Bootstrapper; editar `.cs` con la
  herramienta de edición; el implementador no corre el gate ni la suite.
- `.claude/rules/wms.md` (dispositivos push, `PushDeliveryProcessor`, `IWmsOperatorReachability`): el orden del re-chequeo no se invierte y
  el token no va a logs ni a `ToString`.
- `.claude/rules/sql-entre-modulos.md`: las lecturas de otro módulo por nombre de columna. Aquí se evitan con consultas tipadas.
- `.claude/rules/infra-valkey-sesiones.md`: quien revoca saca la entrada de la caché. No se toca ese código.
- `.claude/rules/build-y-despliegue.md`: expand/contract y migraciones con el factory de diseño.
- `.claude/rules/pruebas-y-entorno-local.md`: integración sólo para lo que toca base o HTTP.

## Archivos

**Producción**

| Archivo | Cambio |
| --- | --- |
| `src/Modules/Identity/Modules.Identity.Application/ISessionService.cs` | `SessionPrincipal` con `SessionId` |
| `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/SessionService.cs` | Los dos `return` de `ValidateAsync` lo llenan |
| `src/Bootstrapper/Authentication/QepClaimTypes.cs` | `SessionId` |
| `src/Bootstrapper/Authentication/SessionCookieAuthenticationHandler.cs` | Agrega el claim |
| `src/Bootstrapper/Authentication/HttpPushRegistrationSession.cs` (nuevo) | Adaptador de `IPushRegistrationSession` |
| `src/Bootstrapper/PushDeviceSessions.cs` (nuevo) | Adaptador de `IPushDeviceSessions` |
| `src/Bootstrapper/Registration/NotificationsRegistration.cs` | Registra los dos, `AddScoped`, en `AddNotificationsModuleAdapters` |
| `src/Bootstrapper/WmsOperatorReachability.cs` | Lee dispositivos con EF tipado y descarta los de sesión revocada |
| `src/Modules/Notifications/Modules.Notifications.Application/Push/IPushDeviceSessions.cs` (nuevo) | Los dos puertos |
| `src/Modules/Notifications/Modules.Notifications.Application/Push/PushDevices.cs` | El manejador pasa la sesión; `UpsertAsync` la recibe |
| `src/Modules/Notifications/Modules.Notifications.Domain/PushDevice.cs` | `SessionId` y último parámetro opcional de `Create` |
| `src/Modules/Notifications/Modules.Notifications.Domain/PushDelivery.cs` | `PushSkipReasons.SessionRevoked` |
| `src/Modules/Notifications/Modules.Notifications.Infrastructure/Push/PushDeviceRepository.cs` | `session_id` en el `INSERT` y en el `DO UPDATE` |
| `src/Modules/Notifications/Modules.Notifications.Infrastructure/Push/PushDeliveryProcessor.cs` | El filtro y su comentario de clase |
| `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/NotificationsDbContext.cs` | Mapea `session_id` |
| `…/Persistence/Migrations/<fecha>_AddPushDeviceSession.cs`, su `Designer` y el snapshot | Generados |

**Pruebas**

| Archivo | Cambio |
| --- | --- |
| `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/PushTestSupport.cs` (nuevo) | `PushRig`, `FakePushSender`, `FakePresence` |
| `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/PushSessionTests.cs` (nuevo) | Sesión real, revocación y envío |
| `PushDeliveryTests.cs`, `ConversationPushTests.cs`, `RestaurantPushTests.cs` (mismo proyecto) | Usan `PushRig`; sin copias |
| `tests/Modules/Notifications/Modules.Notifications.UnitTests/PushDeliveryDomainTests.cs` | El motivo nuevo |
| `tests/Modules/Identity/Modules.Identity.IntegrationTests/CachedSessionTests.cs` | El id de sesión con y sin caché |
| `tests/Bootstrapper/Bootstrapper.UnitTests/HttpPushRegistrationSessionTests.cs` (nuevo) | De dónde sale la sesión |
| `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` | `ThePushPortsResolve` resuelve también los dos puertos |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/Availability/OperatorSignalApiTests.cs` | Alcanzable con sesión viva y no con revocada |

**Documentación**

| Archivo | Cambio |
| --- | --- |
| `README.md`, «Aviso al celular» de Restaurante | Suma `session_revoked` a los motivos, después de `no_device` |
| `.claude/rules/wms.md` | Las tres reglas citadas: el enlace con la sesión, el filtro después de «dispositivos» y la lectura tipada de WMS |
| `.claude/rules/sql-entre-modulos.md` | Quita la entrada de `WmsOperatorReachability`: deja de leer por nombre |
| `.claude/rules/infra-valkey-sesiones.md` | Regla nueva: un camino que revoque marca `revoked_at` o borra la fila, y con eso corta el push; el claim `qep_sid` lleva el id, nunca el token |

`docs/estado.md` no se toca en la rama.

## Pasos

Las pruebas de integración se corren filtradas por nombre.

### Bloque 1: el fallo y su arreglo en el envío

**Paso 1. La prueba que confirma el fallo (cubre CA-1; prepara CA-2).**
Crea `PushTestSupport.cs` con lo que necesita la prueba nueva, para no hacer una cuarta copia:

```csharp
internal abstract class PushRig(PostgreSqlContainer database, NotificationsApiFactory factory, Guid tenantId,
    FakePushSender sender, FakePresence presence) : IAsyncDisposable
{
    // Factory, TenantId, Sender, Presence, ConnectionString
    protected static void UseDoubles(IServiceCollection services, FakePushSender? sender, FakePresence presence);
    public Task<Guid> AddDeviceAsync(Guid memberId, string token, Guid? tenantId = null);   // devuelve installation_id
    public Task<int> RunAsync(DateTimeOffset? now = null);
    public Task ExecuteAsync(string sql);
    public Task<T> ScalarAsync<T>(string sql);
    public Task<Guid> NoticeAsync(Guid memberId, string kind, Guid? taskId = null, Guid? eventId = null);
    public ValueTask DisposeAsync();
}
```

`UseDoubles` hace lo que hoy repiten los tres `StartAsync`: publicador, sender (si no es nulo), presencia y
`TenantDeletionTestSupport.RemoveTenantDeletionWorker`. `FakePresence` es la de `PushDeliveryTests` (`Connected`, `Active`, `Throws`) y
`FakePushSender` también (`Sent`, `ResultOf`).

En `PushSessionTests.cs`, un `Rig : PushRig` propio con autenticación real: `NotificationsApiFactory` con
`Authentication:UseDevelopmentStub=false`, `Authentication:Audience`, `Authentication:TestSigningKey` (32 bytes al azar),
`Registration:PublicTenantSignupEnabled=true` y `Notifications:Push:Provider=log`, y el módulo `wms` prendido por SQL. Cada «celular» es un
`HttpClient` con su propia cookie: el primero entra con `POST /api/v1/auth/register-tenant` y los demás con `POST /api/v1/auth/session`, con
un bearer del mismo `sub` y correo. Todos mandan `X-Tenant-Id` y `X-Qep-Client`.

- `ALogoutStopsThePushToItsPhoneAndKeepsTheOthers`: dos celulares del mismo miembro se registran por `PUT` con `token-a` y `token-b`; el
  primero hace `POST /api/v1/auth/logout` (204, y su `GET /auth/me` da 401); se encola un aviso con `NoticeAsync` y corre el procesador.
  Afirma que sólo se envió a `token-b`.

Córrela **antes de tocar producción**. Debe fallar en esa afirmación, con `token-a` entre los enviados: esa salida es la evidencia del fallo.
Si falla antes, la prueba está mal armada. Si pasa, el pendiente 1 es falso: detente y repórtalo con la salida.

**Paso 2. La sesión llega al registro (cubre CA-1).**
Primero, en rojo:

- `HttpPushRegistrationSessionTests`: `ReadsTheSessionOfTheCookie`; `IsNullWithoutASessionClaim` (identidad del stub);
  `IgnoresAnotherScheme` (el claim en una identidad `ApiKey`); `IsNullOutsideARequest`.
- `CachedSessionTests.TheSessionIdIsTheSameWithAndWithoutTheCache`: `ISessionService.ValidateAsync` dos veces con el mismo token, la segunda
  desde la caché; las dos devuelven el `id` de la fila de `identity.sessions`.

Luego: `SessionPrincipal`, `ValidateAsync`, `QepClaimTypes.SessionId`, el claim en `SessionCookieAuthenticationHandler`,
`IPushRegistrationSession` y su adaptador.

**Paso 3. Guardar el enlace (cubre CA-1).**
`PushDevice.SessionId`, su mapeo y la migración:

```powershell
dotnet ef migrations add AddPushDeviceSession --project src/Modules/Notifications/Modules.Notifications.Infrastructure --context NotificationsDbContext -o Persistence/Migrations
```

El `Up` debe tener sólo el `AddColumn` de `session_id` (`uuid`, `nullable: true`). Sin índice: siempre se llega por tenant y miembro.
`UpsertAsync(Guid tenantId, Guid memberId, Guid installationId, string platform, string token, Guid? sessionId, DateTimeOffset now, CancellationToken cancellationToken)`
escribe `session_id` en el `INSERT` y `session_id = EXCLUDED.session_id` en el `DO UPDATE`, también cuando es nulo: manda la última escritura.
`RegisterPushDeviceHandler` recibe `IPushRegistrationSession` y pasa `SessionId`.

**Paso 4. Filtrar al enviar (cubre CA-1).**
Primero, en rojo: `ThePushPortsResolve` pide `IPushRegistrationSession` e `IPushDeviceSessions`; `PushDeliveryDomainTests` afirma que
`SessionRevoked` vale `session_revoked` y cabe en 32 caracteres.

Luego `PushDeviceSessions` y el procesador, que ya proyecta `Id` y `Token` y suma `SessionId`:

1. Sin dispositivos: `NoDevice`, como hoy.
2. Si alguno tiene sesión, `FindRevokedAsync` con las distintas. Quedan los de sesión nula o no revocada.
3. Si no queda ninguno: `Skip(PushSkipReasons.SessionRevoked, now)`.
4. Sigue igual: `RenewOwnershipAsync`, nombre del contacto y envío, sólo a los que quedaron.

Sin `try`. La prueba del paso 1 pasa a verde.

**Paso 5. Los demás caminos y casos, en `PushSessionTests` (cubre CA-1).** Para cada una, comprueba que falla si quitas el filtro del
paso 4 (o, en las que afirman que sí llega, si tratas esa sesión como revocada), y deja el código como estaba con la herramienta de edición.

- `AQueuedNoticeDoesNotReachARevokedPhone` (`[Theory]`: `logout`, `revoke_all`, `row_deleted`): un solo celular; el aviso se encola
  **antes** de revocar. `logout` va por la API; `revoke_all`, por `ISessionService.RevokeAllForUserAsync`, que es lo que llama el
  restablecimiento de contraseña; `row_deleted`, por SQL, como el borrado de un huérfano. Afirma cero envíos y `Skipped` con
  `session_revoked`.
- `ASuspensionInAnotherCompanyStopsThePhone`: se inserta en el outbox `tenancy.membership-suspended.v1` con el `userId`, se espera a que
  `/auth/me` dé 401 (lo procesa `SessionRevocationWorker`, hasta 30 s) y la membresía de esta empresa sigue activa. Cero envíos.
- `ANewLoginOnTheSamePhoneOutlivesTheOldSession`: la misma instalación y token se registran con la sesión 1 y luego con la 2; revocar la 1
  no corta el aviso; revocar la 2, sí.
- `AnExpiredSessionKeepsReceiving`: `expires_at` y `last_seen_at` de la sesión quedan en el pasado por SQL. El aviso llega.
- `APhoneRegisteredBeforeTheLinkKeepsReceivingUntilItRegistersAgain`: `AddDeviceAsync` (sin sesión) y se revocan todas las sesiones: el
  aviso llega. La misma instalación hace `PUT` con una sesión nueva y esa se cierra: el siguiente no llega.

Commit: `fix(notifications): stop pushing to devices of a revoked session`.

### Bloque 2: WMS y documentación

**Paso 6. La prueba de alcanzabilidad (cubre CA-1).**
`OperatorSignalApiTests.APhoneOfARevokedSessionDoesNotMakeTheOperatorReachable`: `ISessionService.IssueAsync` emite una sesión,
`ValidateAsync` da su id, y se inserta un dispositivo con ese `session_id`. Con el adaptador real en `fcm` (como la prueba vecina), el
operario es alcanzable; tras `RevokeAsync`, no. `ReachabilityAdapterReadsThePushDevicesSchema`, con sesión nula, sigue verde sin tocarla.

**Paso 7. El adaptador (cubre CA-1).**
`WmsOperatorReachability` recibe `IPushDeviceSessions`, lee `MemberId` y `SessionId` con
`notifications.PushDevices.AsNoTracking()` filtrado por tenant y miembros, pregunta por las sesiones distintas y suma a los miembros con al
menos un dispositivo que no sea de sesión revocada. Actualiza su comentario de clase, que hoy habla de SQL crudo. `FindConnectedAsync` no cambia.

Commit: `fix(wms): do not count phones of a revoked session as reachable`.

**Paso 8. Documentación.** `README.md` y las tres reglas de la tabla. Commit: `docs(notifications): describe the push and session link`.

### Bloque 3: un solo juego de ayudantes, en su propio commit

**Paso 9. Los tres archivos usan `PushRig` (cubre CA-2).**
Es una refactorización: la red son las pruebas que ya existen. Corre las tres clases antes y después, y compara la cantidad de casos.

- Cada `Rig` privado hereda de `PushRig` y conserva sólo lo suyo: `StartAsync`, sembrar miembros, escribir y leer sus entregas, `TokensAsync`.
- Se borran de los tres archivos las copias de `AddDeviceAsync`, `ExecuteAsync`, `RunAsync`, `ScalarAsync` (sólo estaba en dos),
  `NoticeAsync` (de `PushDeliveryTests`), `FakePushSender`, `FakePresence` y `DisposeAsync`.
- `RestaurantPushTests.ALateRetryAsksAgain` prepara el resultado con `Sender.ResultOf = _ => PushTokenResult.Retry` en vez de
  `Sender.Result`. Es preparación, no afirmación. Con `fakeSender: false`, `UseDoubles` recibe `null`.
- Los `DeliveryRow` de cada archivo quedan: leen columnas distintas.

Comprueba con `git diff` que ninguna línea con `Assert.` cambió en esos tres archivos.

Commit: `test(notifications): share the push test helpers`.

**Al cerrar los bloques:** build de `src/Api`, `ArchitectureTests`, las unitarias de Notifications y Bootstrapper, y completas las clases
`PushSessionTests`, `PushDeliveryTests`, `ConversationPushTests`, `RestaurantPushTests`, `PushDeviceEndpointsTests`, `CachedSessionTests` y
`OperatorSignalApiTests`.

## Atajos prohibidos

- Borrar dispositivos dentro de `SessionService` o de un worker de Identity: acopla Identity con Notifications y deja caminos por fuera.
- SQL crudo contra `identity.sessions` desde Notifications o Bootstrapper: `IdentityDbContext` ya está disponible y tipado.
- Guardar en `push_devices` el token de sesión o su hash, o escribir el token de FCM en un log o en el mensaje de una prueba.
- Atrapar la falla de `FindRevokedAsync` y enviar igual.
- Filtrar por `user_id` («¿tiene alguna sesión viva?»): dejaría recibiendo al celular revocado mientras haya otra sesión.
- Rellenar `session_id` en la migración adivinando la sesión de los dispositivos viejos.
- Simular `IPushDeviceSessions` en `PushSessionTests`: ahí se prueba el adaptador real.
- Cambiar una afirmación para que la refactorización pase, o mezclar el bloque 3 con otro commit.

## Lo que queda al criterio del implementador

- Los nombres internos de `PushSessionTests` (cómo se representa un «celular») y si la espera de `SessionRevocationWorker` es un método propio.
- Si `PushRig` usa constructor primario o clásico, y si sus ayudantes de SQL se apoyan en `HrBirthdayTestSupport.ExecuteAsync`.
- La redacción de comentarios y reglas, en el idioma de cada archivo.
- Si el filtro del procesador es un método privado o va en línea.
