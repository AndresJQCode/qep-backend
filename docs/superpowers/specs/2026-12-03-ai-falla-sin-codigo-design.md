# Agentes de IA: toda falla con su código y visible en el historial

Fecha: 2026-12-03. Estado: **aprobado por el owner el 2026-12-03** (D-1 a D-7, todas como se recomiendan; cambia el contrato HTTP). Respuesta
literal, comentario en la tarjeta: «aprobado».
Tarjeta: <https://trello.com/c/Bx8aetg7>. Verificado sobre `develop` `336cc3872`; el frontend, sobre su `develop`
`1d345247`.

## Pedido

El owner, literal:

> esto probando un agente de ia (…) cuando le escribo al whatsapp inmediatamente sale: El agente IA dejó la
> conversación en la bandeja, sin asignar, porque falló (…) pero no dice el fallo, no tengo donde ver los fallos del
> agente para saber el problema y solucionar

> cambiar: veo la ruta /automations/agents/sessions pero no veo historial de la conversación que falló. dar un código
> propio a esos casos

## Qué pasó

Rutas bajo `src/Modules/Ai/`: `A/` = `Modules.Ai.Application`, `D/` = `Modules.Ai.Domain`, `I/` =
`Modules.Ai.Infrastructure`.

«Inmediatamente», «falló» a secas y sin nada en el historial es `A/AiInboxProcessor.cs:205-226`: la conversación ya
estaba `Active` a nombre del agente (alguien la devolvió al asistente) y el agente no la puede retomar. Se traspasa
**antes** de abrir sesión: por eso el historial no muestra nada. La otra salida con `null`
(`A/AgentSessionJobProcessor.cs:69-75`) es una carrera rara: borrar el agente exige que no tenga sesiones vivas.

| Causa | Código en el hilo | Probabilidad |
|---|---|---|
| **El agente estaba pausado** | `null` hasta `45d84c3e1` (2026-11-28); `agent_paused` desde ahí. El arreglo llegó a `main` en `1153fd15a` (2026-12-03 01:14); el `main` anterior (`17b100f12`, 2026-11-27) mandaba `null` | La más probable si la prueba fue antes de desplegar `1153fd15a` |
| **El agente se borró** y la conversación quedó a su nombre | `null`, también hoy | La más probable si fue después. Encaja con probar: crear, borrar y volver a crear |
| Frontend anterior a `2406325c` con `agent_paused` | Llega, pero la pantalla no lo conoce y escribe «falló» | Posible: llegó al `main` del frontend en `2af87647` (2026-12-03) |

**Cómo distinguirlas sin la base:** en la respuesta de mensajes del hilo, el evento trae `handoff.provider`. Con
`code: null`, un `provider` con valor es un agente que existía (pausado); `provider: null` es un agente borrado.

**Salida mientras tanto:** devolver otra vez al asistente repite la falla, porque `ResumeAutomation` conserva el mismo
agente. Si está pausado, se reanuda. Si se borró, hay que **resolver** la conversación (`ClearAutomation`): el
siguiente mensaje lo toma el agente que hoy ocupa la conexión.

## Caminos revisados

### Con traspaso

| Camino | Hoy | En este trabajo |
|---|---|---|
| `AiInboxProcessor.cs:213-226`, pausado | `agent_paused`, sin sesión | Sesión fallida |
| Ídem, borrado | `null`, sin sesión | `agent_deleted` y sesión fallida |
| Ídem, sin versión publicada legible | `null`, sin sesión | `agent_not_published` y sesión fallida |
| `AiInboxProcessor.cs:245-264`, devuelta y sin cuenta del proveedor | `ProviderFailed` / `ai.provider.not_configured`, sin sesión | Sesión fallida; el código no cambia (D-7) |
| `A/AgentSessionJobProcessor.cs:69-75`, agente o versión borrados con la sesión viva | `null`; la sesión queda `Failed` | `agent_deleted` o `agent_not_published` |
| `WindowClosed` y `ModuleDisabled` | `null` a propósito: el `kind` ya dice el motivo y la pantalla lo explica | Sin cambio |
| Los demás (`FailAsync`, reintentos agotados, envío, tope, herramientas) | Siempre llevan código y la pantalla los conoce todos | Sin cambio |

`agent_not_published` es defensivo: `CK_agents_published` y `Agent.Publish` no dejan volver a `Draft`, las versiones
no se borran solas, y un proveedor ilegible sólo sale de revertir el código a uno que no lo conoce.

### Silenciosos

| Camino | Veredicto |
|---|---|
| `TryOpenAsync` devuelve `null`: conversación cerrada, con asesor o bloqueada; es de un chatbot; el disparador no aplica | Correcto: no le toca al agente |
| `null` con `StartAsync` rechazado (pausa `Manual` o `Handoff`) | Regla D-6/D-13b: tras un traspaso el agente no vuelve solo. El hilo ya tiene el aviso |
| Conexión con agente pausado y conversación en `None` | Regla D-A6: queda en la bandeja como si no hubiera bot |
| `None` y sin cuenta del proveedor, o versión ilegible (`:235-264`) | El agente no atiende y sólo queda un log. Es la regla C-19 («como si no hubiera bot»). **Fuera** (D-6) |
| Respuesta inválida por debajo de `maxConsecutiveFailures` (`AgentSessionJobProcessor.cs:385-390`, 2 por defecto) | El cliente queda sin respuesta hasta que vuelva a escribir. Es D-A21 y ya se ve en la actividad. **Fuera** |
| Fila de la cola que lanza cinco veces (`AutomationInbox.MaxAttempts`) | Se cierra `failed`, sólo con log. Es de Mensajería y de los dos motores. **Fuera**, se anota como pendiente |

### Bloque «Agente IA» de un chatbot

No traspasa: vuelve al flujo por `error` con un motivo (`agent_unavailable`, `module_disabled`,
`ai.provider.not_configured`). Ese `reason` lo leen los flujos de los tenants, así que **no cambia**. Ojo:
`AgentBlockReturn.For` llega a `agent_unavailable` porque la causa viene con código `null`; con los códigos nuevos hay
que traducirlos ahí, o el flujo recibiría `agent_deleted`.

## Decisiones

- **D-1. Dos códigos: `agent_deleted` y `agent_not_published`.** Recomendado. El remedio es distinto (resolver la
  conversación, o publicar el agente). Siguen la forma de `agent_paused`, pasan `AutomationHandoff.IsValidCode` y
  entran en `AgentHandoffCodes.All`. `kind` sigue siendo `AgentFailed`. Uno solo (`agent_unavailable`) no le diría al
  owner qué hacer, y ya significa otra cosa en los bloques.
- **D-2. La falla se registra como una sesión `Failed` en `ai.sessions`.** Recomendado.

  | Opción | A favor | En contra |
  |---|---|---|
  | **Sesión fallida** | Aparece donde el owner la buscó y en la actividad de la conversación; sin tabla, ruta ni migración; se borra con el cliente como las demás | Hay que cuidar los conteos (D-4) y los agentes borrados (D-3, D-5) |
  | Lista de fallas aparte | No toca las sesiones | Tabla, ruta, permiso, retención, borrado de cliente y pantalla nuevos |
  | Sólo el aviso del hilo | Lo mínimo | No cumple «no veo historial de la conversación que falló» |

- **D-3. Sin versión, `agent_version_id` guarda `Guid.Empty`.** Recomendado. Es una referencia blanda, sin FK, y la de
  un agente borrado ya apunta a nada. Volverla anulable pide migración, y un pod viejo que lea un `NULL` en
  `FindLatestAsync` lanza y no atiende la conversación.
- **D-4. Estas sesiones no cuentan en «hoy».** Recomendado. `Handled` son las conversaciones «que el agente empezó a
  atender» y acá no empezó. Se excluyen de `handled` y `handedOff` con `status = 'Failed' AND next_seq = 1`: una
  sesión de conexión real siempre tiene al menos el turno del cliente, y una de bloque no termina `Failed`.
- **D-5. El historial deja de esconder las sesiones de agentes borrados.** Recomendado. Hoy `AgentActivityReader` une
  con `INNER JOIN` a agentes y versiones, así que la falla `agent_deleted` no se vería aunque esté guardada. Pasa a
  `LEFT JOIN` en el historial y en la actividad. Efecto: **reaparecen también las sesiones viejas** de agentes ya
  borrados. Alternativa: dejarlas ocultas; el caso borrado quedaría sólo con el aviso del hilo.
- **D-6. Sin cuenta del proveedor en una conversación `None`: no se registra.** Recomendado. Cada mensaje dejaría una
  fila y cambiaría C-19. El problema ya se ve en el estado del proveedor (`/ai/settings`). Si el owner lo quiere, va
  en otra tarjeta, con una fila por conversación.
- **D-7. `ai.provider.not_configured` no se separa ahora.** Recomendado, en otra tarjeta. Hoy el mismo código cubre
  cuenta sin conectar, pausada, por revisar o con la clave ilegible (`AiCredentialUnavailableReason`), y la pantalla
  dice «no hay una cuenta conectada» en los cuatro. Es el otro hueco de «no dice el fallo», pero toca también bloques
  y playground.

## Diseño

1. **`AgentHandoffCodes`**: las dos constantes y su lugar en `All`.
2. **`AiInboxProcessor.TryOpenAsync`**: el código sale de `agent` (`null` → `agent_deleted`; `Paused` →
   `agent_paused`; el resto → `agent_not_published`). `HandOffAsync` pasa a devolver `bool`: `false` si una persona la
   tomó en el medio.
3. **Registro** (sólo en las dos salidas de una conversación devuelta y sólo si hubo traspaso):
   `AgentSession.Open(SessionFor(item.MessageId), …, versión o Guid.Empty, now)`, `MarkInbound(item.MessageId)` y
   `Finish(Failed, cause.Kind.ToString(), cause.Code, now)`. Sin turnos, trabajo, saludo ni consumo. Nunca se guarda
   `Live`.
4. **`AgentSessionJobProcessor:69-75`**: el mismo criterio. La sesión ya existe; sólo gana `failure_code`, y el
   trabajo `error_code`.
5. **`AgentBlockReturn.For`**: `agent_deleted` y `agent_not_published` → `agent_unavailable`.
6. **`AgentActivityReader`**: `LEFT JOIN` a agente y versión, y los conteos de D-4. Sin versión no hay `ConfigJson`
   que leer: las fuentes `faq` se resuelven contra una lista vacía (`AgentConfig.FromJson("{}")` no sirve: deja `Faq`
   nulo).

**Reintentos e idempotencia.** El traspaso lo confirma Mensajería antes que la fila de Ai, como hoy, y ese orden no se
invierte: con la fila primero, un corte en el medio haría que el reintento saliera `duplicate` y nadie recibiera la
conversación. Si el proceso muere entre los dos, el reintento encuentra la conversación `Paused` y se pierde la fila
del historial, nunca el traspaso ni su código. Con todo guardado, la misma fila de la cola es `duplicate` por
`last_inbound_message_id`, y el id determinista impide dos sesiones. Un `RequestConcurrencyException` deshace la
unidad entera y se reintenta. Un mensaje posterior no crea otra fila: la conversación ya no está `Active`.

**Bandeja de salida.** No hay evento nuevo de outbox: el aviso sigue siendo el evento `AutomationPaused` del hilo, con
su auditoría, en la transacción de Mensajería. La auditoría de Ai no cambia.

**Tenant.** La fila lleva `item.TenantId`; agente y conversación se leen por tenant. Los `LEFT JOIN` comparan además
`tenant_id`, para que un id ajeno nunca traiga un nombre. Las rutas y `ai.agent.read` no cambian; otro tenant sigue
recibiendo 403. El borrado de un cliente ya quita `ai.sessions` por conversación (`CustomerDeletionReferences`).

## Contrato

Sin rutas ni permisos nuevos.

**Evento del hilo** (`MessageEventDto.handoff`): misma forma. Con `kind: "AgentFailed"`, `code` puede ser
`agent_deleted` (`provider: null`) o `agent_not_published` (`provider` de la versión si la hay). `null` queda sólo en
eventos viejos, que no se reescriben.

**`GET /api/v1/tenants/{t}/ai/sessions`** (cada `items[]`) y **`GET …/ai/conversations/{id}/agent-activity`** (cada
`sessions[]`):

| Campo | Cambio |
|---|---|
| `agentDeleted: boolean` | **Nuevo**, siempre presente. `true` si el agente ya no existe |
| `agentName` | Sigue siendo texto. Con `agentDeleted: true`, `"Agente eliminado"` |
| `versionNumber`, `provider`, `model` | Siguen sin ser nulos. Sin versión: `0`, `""`, `""` |
| `status`, `endReason`, `failureCode` | Filas nuevas: `"Failed"`, `"AgentFailed"` o `"ProviderFailed"`, y el código |
| `replies`, `usage`, `responses` | Filas nuevas: `0`, `[]`, `[]`. `startedAt` = `endedAt` |

No son nulos a propósito: el parser del frontend (`parseSessionRow`, `textOf`, `numberOf`) lanza con un nulo y **una
sola fila rompería la página entera**. El nombre de respaldo sigue el precedente de «Chatbot» en los eventos del hilo.

`agents[].today.handled` y `handedOff` no suman estas sesiones. El `reason` de un bloque de chatbot no cambia.

### Frontend y pods viejos

- **Frontend viejo:** el hilo dice «porque falló.», como hoy. El historial muestra «Falló · Otro motivo · Falla del
  agente» y, si el agente se borró, «Agente eliminado · v0». No se rompe; con `agent_paused` ya dice «El agente está
  pausado».
- **Pod viejo:** durante el despliegue puede traspasar con `null` y sin fila, y no lista las sesiones de agentes
  borrados. Lee las filas nuevas sin problema. Revertir el código no pide nada.
- **Tarjeta `[frontend]`** (la crea quien cierre la rama): frases de los dos códigos en `handoff-cause.ts` y
  `ai-labels.ts`; `agentDeleted` en tipos, parser y las dos vistas (sin versión ni modelo). Además,
  `END_REASON_LABELS` no conoce los `endReason` que son un `kind` (`AgentFailed`, `ProviderFailed`, `AgentRequested`,
  `AgentLimitReached`…) y hoy **toda** sesión fallida o traspasada dice «Otro motivo». Textos propuestos: «se eliminó.
  Resuelve la conversación para que la tome el agente actual.» y «no tiene una versión publicada que pueda atender.
  Publícalo de nuevo.»

## Migración

**Ninguna.** Columnas, `CK_sessions_status`, `CK_sessions_origin` e índices ya admiten la fila (`Failed`,
`Connection`, sin delegación). No se borra ni se pisa ningún dato, y las fallas anteriores no se rellenan.

## Pruebas (TDD)

RED por compilación o por aserción, sin contenedores; la integración corre en GREEN y filtrada por nombre.

1. `AgentSessionProcessorTests`: `AReturnedConversationOfADeletedAgentIsHandedOff` (hoy exige `null`), la de pausado y
   la de sin cuenta exigen el código y una sesión `Failed` con agente, versión, `endReason`, `failureCode` y
   `LastInboundMessageId`, sin turnos ni trabajos.
2. Ídem, nuevas: agente en borrador → `agent_not_published`; la misma fila dos veces → `duplicate` con un traspaso y
   una sesión; una persona la tomó en el medio → sin sesión; `RequestConcurrencyException` → `retry` sin guardar.
3. `AJobWhoseAgentWasDeletedHandsOff`: además exige `agent_deleted` en la causa, la sesión y el trabajo.
4. `AgentBlockSessionProcessorTests`: `ABlockSessionNeverHandsOffByItself` y `APausedAgentReturnsThroughError` siguen
   en `agent_unavailable` y sin sesión nueva. Prueba directa de `AgentBlockReturn.For` con los dos códigos.
5. `HandoffCauseKindParityTests`: `Assert.Contains` de los dos códigos.
6. `AgentActivityHandlersTests`: una sesión sin versión no lanza y pasa `agentDeleted`.
7. `AgentActivityApiTests` (integración): el historial y la actividad muestran la sesión de un agente borrado con el
   contrato exacto; «hoy» no suma una `Failed` sin turnos y sí una `Failed` con turnos; otro tenant no ve nada.

## Archivos

- `A/AgentHandoff.cs`, `A/AiInboxProcessor.cs`, `A/AgentSessionJobProcessor.cs`, `A/AgentBlockReturn.cs`,
  `A/AgentActivity.cs`, `I/Persistence/AgentActivityReader.cs`. `D/AgentSession.cs` no cambia.
- Las pruebas de arriba.
- `README.md` (§ Agentes IA) y `.claude/rules/ai-copiloto.md` (la viñeta de la conversación `Active` sin sesión viva:
  ahora deja sesión `Failed` y código). `docs/estado.md`, sólo al mergear.

## Alcance y riesgo

- **Avisos de arquitectura:** ninguno esperado; no hay pruebas de `tests/ArchitectureTests/` que tocar ni referencias
  nuevas entre módulos. El contrato HTTP sí cambia: por eso este spec pide aprobación.
- **Clase:** normal. Un bloque, un implementador.
- **Fuera:** D-6, D-7, la fila de la cola agotada, las salidas sin sesión de un bloque, y avisar o impedir que se
  devuelva una conversación a un agente pausado o borrado (es de Mensajería y evitaría la falla de raíz; candidata a
  tarjeta propia).
- **Sin verificar:** qué causa exacta tuvo la conversación del owner (no se miró producción) y cuándo se desplegó
  `1153fd15a`. No se corrió ninguna prueba.

Risk: low - additive codes and one additive response field; no migration. The visible side effect is that sessions of
deleted agents reappear in the history.
