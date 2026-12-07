# Push con presencia activa: una pestaña oculta no frena el push

- **Fecha:** 2026-12-07
- **Tarjeta:** <https://trello.com/c/CV4CxYM4> (aprobada por el owner el 2026-12-06)
- **Rama:** `feature/push-presencia-activa` (desde `develop` `5bcb57fa9`)
- **Contrato HTTP:** no cambia (ninguna ruta, campo, permiso ni código de error).
- **Contrato del hub `/api/v1/hubs/app`:** se **agrega** un método, `ReportVisibility(visible)` (§ 3). Aditivo: un cliente que no lo llama
  sigue funcionando como hoy.
- **Contrato FCM:** no cambia. El `skip_reason` sigue siendo `connected` (§ 2.6).
- **Arquitectura:** no cambia. Ninguna referencia nueva entre módulos y ninguna prueba de `tests/ArchitectureTests/` tocada.
- **Migración:** ninguna. Todo vive en Valkey y en memoria del pod.
- **Desviación de la tarjeta:** `IsConnectedAsync` **no** cambia de significado; la regla «sólo activas» va en un método nuevo que usa
  sólo la compuerta del push (§ 1.3 y § 7, D-1).

## Pedido (literal)

> - Hoy el push `ConversationMessageReceived` se omite con `skip_reason = connected` si el miembro tiene CUALQUIER conexión abierta al hub
>   de la app (`IAppMemberPresence.IsConnectedAsync`, en `Bootstrapper/Realtime`). Un navegador olvidado en un PC lejano bloquea el push al
>   celular.
> - La app Android cierra su conexión al hub al pasar a segundo plano (`RealtimeLifecycle`). La presencia vive en Valkey
>   (`qep:rt:online:{tenantId}`) con latido (`AppPresenceHeartbeatWorker`); cerrar una pestaña la quita sólo si no queda otra conexión del
>   miembro. El gate del push re-chequea a los ~45 s del envío.
> - Decisión: contar sólo conexiones ACTIVAS. La web llama al hub con `visible: bool` al cambiar la visibilidad de la pestaña y el backend
>   guarda la última marca de actividad por conexión; una pestaña inactiva no cuenta como conectada. Android no reporta actividad: su
>   conexión sigue contando mientras exista (sólo en primer plano).
> - Umbral de inactividad: no fijado; proponer uno razonable (p. ej. 60 s, mayor que el latido de presencia) y dejarlo configurable por
>   opciones.
> - Alcance backend: presencia por conexión con marca de actividad; `IsConnectedAsync` cuenta sólo las activas; pruebas. Frontend es otra
>   tarjeta (no la hagas).
> - Al final se comenta el contrato final (método del hub, payload, frecuencia) en la tarjeta.

## 1. Lo verificado en el código

### 1.1 Causa

- `PushDeliveryProcessor` (`Modules.Notifications.Infrastructure/Push/PushDeliveryProcessor.cs:171-181`): una fila con entrada en la
  campana (`InAppNotificationId`) **o** de conversación (`ConversationId`) pregunta `ITaskNoticePresence.IsConnectedAsync`. Si responde
  `true` antes de `CreatedAt + PresenceRecheck` (45 s, línea 39) se difiere con `DeferForPresence`; después, `Skip(PushSkipReasons.Connected)`
  (`"connected"`, `PushDelivery.cs:21`). La compuerta es **la misma para los dos kinds** (push de tarea con campana y push de conversación).
- `ITaskNoticePresence` (`Modules.Notifications.Application/TaskNotices/TaskNoticePorts.cs:57`) lo implementa `TaskNoticePresence`
  (`src/Bootstrapper/TaskNoticePresence.cs`), que reenvía uno a uno a `IAppMemberPresence.IsConnectedAsync`.
- `IAppMemberPresence` (`src/Bootstrapper/Realtime/AppMemberPresence.cs`) es **por miembro, no por conexión**: `Connected(tenantId,
  memberId)` / `Disconnected(tenantId, memberId)` no reciben el id de conexión.
  - Sin Valkey (`LocalAppMemberPresence`): `IsConnectedAsync` = `AppHubConnections.HasMember`, es decir, cualquier conexión del miembro en
    este pod.
  - Con `Valkey:Areas:Presence` (`ValkeyAppMemberPresence`): sorted set `qep:rt:online:{tenantId}` (`ValkeyKeys.AppOnline`), miembro =
    `memberId` en formato `D`, score = segundos Unix del último latido. `IsConnectedAsync` es un `ZSCORE` con corte `score > now - 90 s`
    (`ValkeyPresence.ReadWindow`). `Disconnected` hace `ZREM` sólo si `AppHubConnections.HasMember` ya es `false`. El latido
    (`AppPresenceHeartbeatWorker`, cada 30 s, `ValkeyPresence.HeartbeatInterval`) reescribe a todos los miembros de
    `AppHubConnections.Snapshot()`, renueva `EXPIRE 120` (`KeyTtl`) y recorta lo que no latió en la ventana.
- `AppHubConnections` (`src/Bootstrapper/Realtime/AppHubConnections.cs`) sí es por conexión (`connectionId → Entry(TenantId, MemberId,
  Topics)`), pero no guarda nada de actividad ni visibilidad.
- `AppHub` (`src/Bootstrapper/Realtime/AppHub.cs`) no tiene ningún método que reporte visibilidad. Sus métodos: `Subscribe`, `Unsubscribe`,
  `SetPresence(topic, state)` (ésta es la de «está escribiendo» en un tópico, `IRealtimePresence`, otra cosa).

Conclusión: cualquier conexión abierta, visible o no, hace que la compuerta responda «conectado» y el push se omite. Lo que la tarjeta
describe es exacto.

### 1.2 Quién más lee `IsConnectedAsync`

| Consumidor | Dónde | Qué decide |
| ---------- | ----- | ---------- |
| Push (campana y conversación) | `PushDeliveryProcessor` vía `ITaskNoticePresence` | omitir el push con `connected` |
| Escalamiento de avisos de tarea | `TaskNoticeEscalationProcessor.cs:142` vía `ITaskNoticePresence` | diferir 1 min el WhatsApp/correo (`TaskNoticePolicy.PresenceRecheck`) |
| WMS, barrido de reclamos | `TaskLeaseSweep.cs:53` vía `IWmsOperatorReachability.FindConnectedAsync` (`WmsOperatorReachability`) | renovar o vencer el reclamo de la tarea en curso |
| WMS, barrido de señal | `OperatorSignalSweep.cs:40`, mismo puerto | marcar al operario «Sin señal» |
| WMS, autoasignación | `AutoAssignmentEngine.cs:137` vía `FindReachableAsync` (que suma `FindConnectedAsync`) | a quién ofrecer una tarea |

### 1.3 Por qué no se cambia `IsConnectedAsync`

Si `IsConnectedAsync` contara sólo las activas, como dice la tarjeta al pie de la letra, un operario de bodega que cambia de pestaña en el
navegador quedaría «desconectado» para WMS a los segundos: `OperatorSignalSweep` lo marcaría «Sin señal» y `TaskLeaseSweep` dejaría de
renovar su reclamo y lo vencería a su hora, aunque siga con la app abierta. La tarjeta no pide eso. Su motivo es el push. Por eso la regla
«sólo activas» va en un método nuevo, `IsActiveAsync`, que usa **sólo** la compuerta del push. WMS y el escalamiento siguen con
`IsConnectedAsync` (D-1, D-2).

## 2. Diseño

### 2.1 Estado por conexión en el pod

`AppHubConnections.Entry` suma `Hidden` (bool, `false` al registrar). Métodos nuevos:

- `bool TrySetHidden(string connectionId, bool hidden)`: `false` si la conexión no existe o ya estaba en ese estado (nada que escribir).
- `bool HasActiveMember(Guid tenantId, Guid memberId)`: alguna conexión del miembro en este pod con `Hidden == false`.
- `IReadOnlyDictionary<Guid, IReadOnlyList<(Guid MemberId, string ConnectionId)>> ActiveSnapshot()`: las conexiones no ocultas por tenant,
  lo que el latido reescribe en la clave de activas.

`HasMember` y `Snapshot()` no cambian: siguen contando toda conexión (son la base de `IsConnectedAsync` y del latido de `rt:online`).

**Compatibilidad con clientes que no reportan:** una conexión nace no oculta. Android (que nunca llama `ReportVisibility`) y la web vieja
cuentan como activas mientras la conexión exista, igual que hoy, hasta que reporten oculta o su marca venza en Valkey (§ 2.3).

### 2.2 `IAppMemberPresence`: por conexión y con lectura de activas

```csharp
void Connected(Guid tenantId, Guid memberId, string connectionId);
void Disconnected(Guid tenantId, Guid memberId, string connectionId);
Task VisibilityChangedAsync(Guid tenantId, Guid memberId, string connectionId, bool visible, CancellationToken cancellationToken);
Task<bool> IsConnectedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);   // sin cambios
Task<bool> IsActiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);      // nuevo
```

- **`LocalAppMemberPresence`** (Valkey apagado y respaldo): `Connected`, `Disconnected` y `VisibilityChangedAsync` no hacen nada (el registro
  ya es el estado); `IsActiveAsync` = `connections.HasActiveMember(...)`. No hay umbral: el estado en memoria es la verdad del pod.
- **`ValkeyAppMemberPresence`**: lo de `rt:online` queda igual y suma la clave de activas (§ 2.3). `IsActiveAsync` que falla en Valkey
  responde desde `local.IsActiveAsync`, igual que `IsConnectedAsync` hoy.

### 2.3 Estructura en Valkey: `qep:rt:active:{tenantId}:{memberId}`

- Una clave **por miembro** (`ValkeyKeys.AppActive(tenantId, memberId)`), sorted set. Miembro = `connectionId`. Score = **marca de
  actividad** de esa conexión, en segundos Unix (`ValkeyPresence.ScoreOf`).
- Clave nueva y aparte de `qep:rt:online:{tenantId}`: un pod viejo durante el `RollingUpdate` sigue leyendo y escribiendo `rt:online` con
  el formato de hoy (entrada = `memberId`), y nada se le rompe.
- **Lectura** (`IsActiveAsync`): `ZCOUNT key (cutoff +inf` con `cutoff = now - InactivityThreshold` (`SortedSetLengthAsync` con
  `Exclude.Start`). Activo si el conteo es mayor que cero. Un comando, sin traer entradas. Una clave por miembro existe justo para eso: el
  push de conversación lee una vez por destinatario, y con una clave por tenant cada lectura traería a todos los activos del tenant.
- **Escrituras:**

| Momento | Comando | Espera |
| ------- | ------- | ------ |
| `Connected` | `ZADD key connectionId now` + `EXPIRE key 120` | no (como hoy `rt:online`: el hub nunca cuelga de Valkey) |
| `ReportVisibility(true)` que cambió el estado | `ZADD key connectionId now` + `EXPIRE key 120` | sí, con el tope `OperationTimeoutMs` del gateway |
| `ReportVisibility(false)` que cambió el estado | `ZREM key connectionId` | sí |
| `Disconnected` | `ZREM key connectionId`, **siempre** (la entrada es de esa conexión: no hace falta mirar `HasMember`) | no |
| Latido (30 s) | por cada `(tenant, miembro)` de `ActiveSnapshot()`: `ZADD` de sus conexiones con `now`, `EXPIRE 120`, `ZREMRANGEBYSCORE key -inf cutoff` | en el mismo batch que `rt:online` |

- **Orden de las escrituras.** `ValkeyGateway.TryAsync` invoca el delegado de forma síncrona, así que el `ZADD` de `Connected` sale al pipe
  antes que cualquier invocación de esa conexión. SignalR procesa las invocaciones de un cliente de a una (no se configuró
  `MaximumParallelInvocationsPerClient`; el valor por defecto es 1), y `ReportVisibility` espera su escritura: un oculto→visible rápido no
  se reordena.
- **Limpieza:** desconectar quita la entrada al instante. Una entrada que quedó por un `ZREM` perdido o un pod muerto por `SIGKILL` deja de
  contar a los `InactivityThreshold` (el latido de ningún pod la renueva) y la recorta el siguiente latido que toque esa clave; si nadie la
  toca, la borra el `EXPIRE` de 120 s.
- **ACL de producción:** sólo comandos de sorted set y `EXPIRE` bajo `qep:*`. `ZCOUNT` es el único comando nuevo para el repo y se suma a
  `ValkeyAclTests` (§ 4).

### 2.4 El umbral: `AppPresence:InactivityThresholdSeconds`

- Clase nueva `AppPresenceOptions` (`src/Bootstrapper/Realtime/AppPresenceOptions.cs`), sección `AppPresence`, propiedad
  `InactivityThresholdSeconds` (int, **60** por defecto), con la convención `*Seconds` del repo (`DeliveryPollSeconds`, `PollSeconds`).
- `AppPresenceOptionsValidator` (`IValidateOptions`, `ValidateOnStart`, como `ValkeyOptionsValidator`): exige
  `30 < InactivityThresholdSeconds <= 120`, es decir, mayor que `ValkeyPresence.HeartbeatInterval` (si no, una conexión visible vencería
  entre dos latidos) y no mayor que `ValkeyPresence.KeyTtl` (la clave no puede vencer antes que la marca). El mensaje nombra la clave.
- Se registra en `AddPresence` (`ValkeyServiceCollectionExtensions`) en los dos caminos, para que la validación corra aunque el área esté
  apagada. Sólo lo leen `ValkeyAppMemberPresence` (corte de lectura) y `AppPresenceHeartbeatWorker` (recorte).
- `appsettings.json` suma `"AppPresence": { "InactivityThresholdSeconds": 60 }`.
- **Qué mide:** cuánto tiempo sin renovar deja de contar la marca de una conexión. Las conexiones visibles o que no reportan las renueva
  el latido cada 30 s; una oculta no se renueva y además se quita al instante con el `ZREM`. Así el umbral no retrasa el caso normal:
  sólo acota cuánto dura un error (una escritura perdida, un pod muerto).
- **Por qué 60 s:** son dos latidos. Más bajo no se puede (validador); más alto alarga el tiempo en que un pod caído sigue frenando
  pushes. El costo de quedarse corto es un push de más si se pierde exactamente un latido (§ 6).

### 2.5 El hub: `ReportVisibility(bool visible)`

```csharp
public async Task ReportVisibility(bool visible)
{
    var (tenantId, memberId) = Identity();                    // sin identidad: HubException realtime.topic_forbidden
    if (!_connections.TrySetHidden(Context.ConnectionId, !visible))
    {
        return;                                               // mismo estado: no escribe nada
    }

    await _memberPresence.VisibilityChangedAsync(tenantId, memberId, Context.ConnectionId, visible, CancellationToken.None);
}
```

- Envuelto en `try`/`LogMemberPresenceFailed` como `Connected`: reportar nunca rompe la conexión ni devuelve error por Valkey.
- `CancellationToken.None`, como la limpieza al desconectar: una pestaña que se cierra a mitad de la llamada no debe dejar la escritura a
  medias.
- `OnConnectedAsync` y `OnDisconnectedAsync` pasan `Context.ConnectionId` a `Connected` / `Disconnected`.
- No toca `IAppMemberConnectionObserver` (WMS): ocultar una pestaña no es cerrar QEP.

### 2.6 La compuerta del push

- `ITaskNoticePresence` suma `Task<bool> IsActiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)`, con la misma
  regla de fallas (lanza, y quien llama trata la falla como «no activo»). `TaskNoticePresence` la mapea a `IAppMemberPresence.IsActiveAsync`.
- `PushDeliveryProcessor` llama `IsActiveAsync` en lugar de `IsConnectedAsync` (línea 172). Aplica a los dos kinds que pasan por esa
  compuerta (campana y conversación): el problema es el mismo y la compuerta es una sola (D-3).
- El resto no cambia: diferir a `CreatedAt + 45 s`, segunda mirada definitiva, `Skip(PushSkipReasons.Connected)`. El valor `connected`
  se conserva (D-4): ahora quiere decir «conectado y activo».
- `TaskNoticeEscalationProcessor` sigue con `IsConnectedAsync` (D-2).

### 2.7 Cómo queda el caso de la tarjeta

| Situación | Antes | Después |
| --------- | ----- | ------- |
| Pestaña olvidada **oculta** en otro PC, celular en el bolsillo | push omitido (`connected`) | push enviado en la primera mirada |
| Pestaña visible, mensaje entra, la oculta a los 10 s | omitido a los 45 s | primera mirada difiere; a los 45 s ya no está activa: push enviado |
| App Android en primer plano | omitido | omitido (conexión que no reporta = activa) |
| App Android en segundo plano | conexión cerrada: push | igual |
| Web vieja que no llama `ReportVisibility` | omitido | omitido (igual que hoy, hasta que el frontend publique) |
| Pestaña olvidada **visible** en un PC sin bloquear | omitido | omitido: el navegador la sigue dando por visible (§ 6) |

## 3. Contrato final del hub (para la tarjeta y para el frontend)

- **Método:** `ReportVisibility`, en `/api/v1/hubs/app`.
- **Payload:** un solo argumento posicional, `visible: boolean`. Ejemplo: `connection.invoke("ReportVisibility", document.visibilityState === "visible")`.
- **Respuesta:** ninguna. No falla por Valkey. Sólo una conexión sin identidad recibe `HubException` con `realtime.topic_forbidden` (no
  pasa en la práctica: `OnConnectedAsync` la aborta antes).
- **Frecuencia:** en cada `visibilitychange`, **y una vez justo después de cada conexión y reconexión** (`start()` y `onreconnected`), porque
  una conexión nueva nace activa: una pestaña oculta que reconecta tiene que volver a decir que está oculta. Sin llamadas periódicas. Repetir
  el mismo estado no escribe nada.
- **Android:** no lo llama. Su conexión cuenta como activa mientras exista.

## 4. Criterios de aceptación y pruebas (TDD)

Proyectos: `tests/Bootstrapper/Bootstrapper.UnitTests/` (BU) y `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/` (NI).

| # | Criterio | Prueba sugerida | Proyecto |
| - | -------- | --------------- | -------- |
| A1 | Una conexión que nunca reporta cuenta como activa | `LocalAppMemberPresenceTests.AConnectionThatNeverReportsIsActive` | BU |
| A2 | Una conexión oculta no cuenta como activa, pero sí como conectada | `LocalAppMemberPresenceTests.AHiddenConnectionIsConnectedButNotActive` | BU |
| A3 | Otra pestaña visible del mismo miembro lo mantiene activo | `LocalAppMemberPresenceTests.AnotherVisibleTabKeepsTheMemberActive` | BU |
| A4 | El hub guarda la visibilidad por conexión y vuelve a activa al reportar visible | `AppHubVisibilityTests.ReportingHiddenThenVisibleTogglesTheConnection` (clase nueva, harness de `AppHubMemberGroupTests`) | BU |
| A5 | Repetir el mismo estado no llama a la presencia | `AppHubVisibilityTests.RepeatingTheSameStateWritesNothing` (doble que cuenta llamadas) | BU |
| A6 | Reportar no avisa a los observadores de conexión | `AppHubVisibilityTests.ReportingVisibilityDoesNotNotifyObservers` | BU |
| A7 | Una conexión oculta en el pod A no está activa vista desde el pod B | `ValkeyAppMemberPresenceTests.AHiddenConnectionIsNotActiveOnAnotherPod` | BU |
| A8 | Una pestaña visible en otro pod mantiene activo al miembro | `ValkeyAppMemberPresenceTests.AVisibleTabOnAnotherPodKeepsTheMemberActive` | BU |
| A9 | Sin latido, la marca vence al umbral (61 s: no activa, sigue conectada) | `ValkeyAppMemberPresenceTests.WithoutHeartbeatActivityExpiresAtTheThreshold` | BU |
| A10 | El latido renueva las no ocultas y no las ocultas | `ValkeyAppMemberPresenceTests.TheHeartbeatRefreshesOnlyConnectionsThatAreNotHidden` | BU |
| A11 | Cerrar una pestaña quita sólo su entrada | `ValkeyAppMemberPresenceTests.ClosingATabRemovesOnlyItsActiveEntry` | BU |
| A12 | El umbral sale de las opciones | `ValkeyAppMemberPresenceTests.TheThresholdComesFromTheOptions` (45 s: a los 46 s ya no) | BU |
| A13 | Con Valkey caído, `IsActiveAsync` responde desde el pod | `ValkeyAppMemberPresenceTests.ActiveFallsBackToThisPodWhenValkeyIsDown` | BU |
| A14 | El umbral se valida al arrancar (30 falla, 121 falla, 60 pasa) | `AppPresenceOptionsValidatorTests.ThresholdMustBeLongerThanTheHeartbeat`, `ThresholdCannotOutliveTheKey`, `TheDefaultIsValid` | BU |
| A15 | Los comandos nuevos pasan la ACL de producción | `ValkeyAclTests.TheActivePresencePrimitivesPassTheProductionAcl` (`ZADD`, `ZCOUNT`, `ZREM`, `ZREMRANGEBYSCORE`, `EXPIRE` en `qep:rt:active:probe`) | BU |
| A16 | Push de conversación: conectado pero no activo, se envía | `ConversationPushTests.AConnectedButInactiveMemberGetsThePush` | NI |
| A17 | Push de campana: conectado pero no activo, se envía | `PushDeliveryTests.AConnectedButInactiveMemberGetsTheBellPush` | NI |
| A18 | El escalamiento sigue mirando cualquier conexión | `TaskNoticeEscalationTests.AConnectedButInactiveMemberStillDefersTheEscalation` | NI |
| A19 | Las pruebas de hoy de `connected` siguen verdes (activo = omitido) | las existentes de `PushDeliveryTests` y `ConversationPushTests` | NI |

Los `FakePresence` de NI suman `public bool? Active { get; set; }` e `IsActiveAsync => Active ?? Connected`, así las pruebas actuales no
cambian de significado. A2 cubre lo que WMS necesita (que `IsConnectedAsync` siga contando las ocultas) sin montar `WmsOperatorReachability`.

## 5. Archivos a tocar

**Código**
- `src/Bootstrapper/Realtime/AppHubConnections.cs`: `Hidden`, `TrySetHidden`, `HasActiveMember`, `ActiveSnapshot`.
- `src/Bootstrapper/Realtime/AppMemberPresence.cs`: interfaz (§ 2.2) y `LocalAppMemberPresence`.
- `src/Bootstrapper/Realtime/AppHub.cs`: `ReportVisibility`; `Connected`/`Disconnected` con `Context.ConnectionId`.
- `src/Bootstrapper/Realtime/AppPresenceOptions.cs` (nuevo) y `AppPresenceOptionsValidator.cs` (nuevo).
- `src/Bootstrapper/Valkey/ValkeyKeys.cs`: `AppActive(tenantId, memberId)`.
- `src/Bootstrapper/Valkey/Presence/ValkeyAppMemberPresence.cs`: escrituras y lectura de activas; recibe `IOptions<AppPresenceOptions>`.
- `src/Bootstrapper/Valkey/Presence/AppPresenceHeartbeatWorker.cs`: activas en el mismo batch; recibe `IOptions<AppPresenceOptions>`.
- `src/Bootstrapper/Valkey/ValkeyServiceCollectionExtensions.cs`: registro de opciones y validador en `AddPresence`.
- `src/Bootstrapper/TaskNoticePresence.cs`: `IsActiveAsync`.
- `src/Modules/Notifications/Modules.Notifications.Application/TaskNotices/TaskNoticePorts.cs`: `ITaskNoticePresence.IsActiveAsync`.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Push/PushDeliveryProcessor.cs`: la compuerta usa `IsActiveAsync`
  (y su comentario).
- `src/Api/appsettings.json`: sección `AppPresence`.

**Pruebas**
- BU: `Realtime/LocalAppMemberPresenceTests.cs`, `Realtime/AppHubVisibilityTests.cs` (nuevo), `Realtime/AppHubMemberGroupTests.cs` (si el
  harness cambia de firma), `Valkey/ValkeyAppMemberPresenceTests.cs` (el `Pod` pasa el `connectionId` y las opciones),
  `Valkey/ValkeyAclTests.cs`, `AppPresenceOptionsValidatorTests.cs` (nuevo).
- NI: `PushDeliveryTests.cs`, `ConversationPushTests.cs`, `TaskNoticeEscalationTests.cs` (los tres `FakePresence`).

**Documentación**
- `README.md`, tabla del hub global (fila «Métodos», ~línea 6885): `ReportVisibility(visible)`.
- `.claude/rules/infra-valkey-sesiones.md`: una regla nueva: la compuerta del push lee `IsActiveAsync` y WMS y el escalamiento leen
  `IsConnectedAsync`; quien cambie uno de los dos lee § 1.3 de este spec.
- `docs/estado.md` y su registro: al mergear en `develop`, no en la rama.

## 6. Riesgos

- **Visible no es lo mismo que atento.** Una pestaña en primer plano en un PC sin bloquear sigue dando `visible`, y ahí el push se sigue
  omitiendo. Cuándo un navegador pasa a `hidden` (minimizar, otra pestaña, bloquear la pantalla) depende del navegador y del sistema, y no
  se verifica desde el backend. Si hace falta más, el siguiente paso sería que la web reporte inactividad del usuario con el mismo método;
  queda fuera de esta tarjeta.
- **Hasta que salga el frontend nada cambia en la práctica:** sin `ReportVisibility` toda conexión cuenta como activa. El backend se puede
  desplegar antes sin riesgo.
- **`RollingUpdate`:** mientras convivan un pod viejo y uno nuevo, el viejo no escribe `rt:active`. Un miembro conectado sólo al pod viejo
  se ve «no activo» desde el nuevo y puede recibir un push de más durante esos minutos. Del lado seguro (push de más, no push de menos).
- **Un latido perdido con umbral de 60 s:** si se pierde justo un latido, una conexión visible puede dejar de contar unos instantes en el
  borde de los 60 s, hasta el latido siguiente: a lo sumo un push de más. Si se mide, se sube el umbral (hasta 120 s) sin tocar código.
- **Escrituras por pestaña:** un `ZADD` o `ZREM` por cambio de visibilidad. El servidor ignora repeticiones del mismo estado, así que un
  cliente que reporta de más no genera escrituras.
- **Valkey caído:** `IsActiveAsync` responde desde el pod y sólo ve a sus propias conexiones activas; el resto cuenta como no activo y
  recibe push. Mismo lado seguro que `IsConnectedAsync` hoy.

## 7. Desviaciones / decisiones menores

- **D-1. `IsConnectedAsync` no cambia; la regla va en `IsActiveAsync`.** La tarjeta dice «`IsConnectedAsync` cuenta sólo las activas»,
  pero ese método también decide la señal y los reclamos de WMS y la autoasignación (§ 1.2). Cambiarlo vencería reclamos de operarios que
  sólo cambiaron de pestaña. Archivos: `AppMemberPresence.cs`, `TaskNoticePorts.cs`, `PushDeliveryProcessor.cs`.
- **D-2. El escalamiento de avisos de tarea (WhatsApp/correo) sigue con `IsConnectedAsync`.** Tiene el mismo síntoma, pero activarlo ahí
  manda más WhatsApp, que cuestan, y la tarjeta habla del push. Queda como decisión del owner (P-1). Archivo: `TaskNoticeEscalationProcessor.cs`
  (sin cambios).
- **D-3. «Sólo activas» aplica a los dos pushes que pasan por la compuerta** (campana de tarea y conversación), no sólo a
  `ConversationMessageReceived`: el código tiene una sola compuerta para los dos, y el problema del navegador olvidado es el mismo.
  Archivo: `PushDeliveryProcessor.cs:171`.
- **D-4. Sin `skip_reason` nuevo.** Se conserva `connected`, que ahora quiere decir «conectado y activo». Un valor nuevo exigiría tocar
  el dominio sin que nadie lo lea distinto.
- **D-5. Clave por miembro, no por tenant.** `qep:rt:active:{tenantId}:{memberId}` permite leer con un `ZCOUNT`; el precedente por tópico
  (`qep:rt:presence:{tenantId}:{topic}`, entradas `{memberId}:{connectionId}`) obligaría a traer y filtrar todas las entradas del tenant en
  cada destinatario del push.
- **D-6. La marca vive en Valkey y el estado (oculta o no) en el pod.** La tarjeta pide «la última marca de actividad por conexión»: es el
  score de la entrada. En el pod basta un booleano, porque la conexión vive en un solo pod y su estado ahí es la verdad. Sin Valkey no hay
  umbral.
- **D-7. Nombre `ReportVisibility`.** `SetPresence` ya existe y es la presencia de «está escribiendo» por tópico; reutilizarlo mezclaría
  dos conceptos.
- **D-8. Umbral 60 s con rango 31..120 s.** El piso es el latido (30 s) y el techo el `EXPIRE` de la clave (120 s).
- **D-9. El reporte de visibilidad espera su escritura; `Connected`/`Disconnected` no.** Esperar garantiza el orden entre dos reportes
  seguidos; conectar y desconectar siguen sin colgar del Valkey, como hoy.

## 8. Plan de TDD en dos bloques

**Bloque 1: presencia por conexión (Bootstrapper).** Un implementador, un commit por tarea:
1. `AppHubConnections` + `LocalAppMemberPresence.IsActiveAsync` + cambio de firma de `Connected`/`Disconnected` (A1-A3). RED: las pruebas
   no compilan o fallan; GREEN.
2. `AppHub.ReportVisibility` (A4-A6).
3. `AppPresenceOptions` + validador + registro (A14).
4. `ValkeyKeys.AppActive`, `ValkeyAppMemberPresence` y latido (A7-A13), y ACL (A15).

Corre: build y `Bootstrapper.UnitTests` filtradas por `LocalAppMemberPresenceTests|AppHubVisibilityTests|AppHubMemberGroupTests|ValkeyAppMemberPresenceTests|ValkeyAclTests|AppPresenceOptionsValidatorTests`.

**Bloque 2: compuerta del push y documentación (Notifications).**
5. `ITaskNoticePresence.IsActiveAsync`, `TaskNoticePresence`, `PushDeliveryProcessor` y los tres `FakePresence` (A16-A19).
6. README, regla en `.claude/rules/infra-valkey-sesiones.md`.

Corre: build e integración de Notifications filtrada por `ConversationPushTests|PushDeliveryTests|TaskNoticeEscalationTests`. El gate
(`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.

## 9. Decisiones del owner

- **P-1 (producto, no bloquea):** ¿el escalamiento de avisos de tarea a WhatsApp/correo también debería ignorar las pestañas ocultas?
  Recomendación: sí, en una tarjeta aparte, porque cambia cuántos WhatsApp salen. Este spec lo deja como está (D-2).
- Ningún secreto, ninguna migración y ningún `Up` que borre datos.
