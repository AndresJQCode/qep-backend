# El chatbot responde a reacciones y stickers

Tarjeta: <https://trello.com/c/uFOT8PQV> · Rama `fix/chatbot-emoji` · 2026-12-05

## Pedido (literal)

> [backend] el chatbot no responde cuando el usuario contacto envía un emoji

## Causa verificada

`InboundIngestion.ShouldEnqueue` sólo encola para el bot los entrantes `Text`, `Interactive`, `Image`, `Document`, `Video`,
`Audio` y `Unsupported`. Una **reacción** (`type: reaction` → `MessageKind.Reaction`) y un **sticker** (`type: sticker` →
`MessageKind.Sticker`) se guardan en el hilo pero nunca llegan a `messaging.automation_inbox`, así que el motor no los ve y el
bot no contesta, sin ningún error.

Evidencia en la base local (copia de producción, últimos 30 días, entrantes):

| Tipo | Entrantes | En conexiones con chatbot activo | En `automation_inbox` |
| ---- | --------: | -------------------------------: | --------------------: |
| Reacción (`kind = 9`) | 115 | 40 | 0 |
| Sticker (`kind = 6`) | 49 | 7 | 0 |

Un emoji **escrito** (`type: text`, p. ej. «😉», «👍») sí se encola y el bot responde (`outcome` `started` / `ended`).

## Cambio

1. `ShouldEnqueue` encola también `Sticker` y `Reaction`, con las mismas reglas de ocupante, pausa y orden que los demás.
2. Una reacción **sin emoji** no se encola: es el aviso de Meta de que el contacto quitó su reacción (`reaction.emoji` vacío o
   ausente), no un mensaje.
3. `CustomerMessageKinds` (motor) suma `Sticker` y `Reaction`, porque documenta los `Kind` que encola la cola.

## Qué hace el motor con ellos (sin cambios en el motor)

- **Sin corrida:** el disparador `NewConversation` arranca el bot con cualquier entrante, también éstos; `OutsideHours`, igual
  fuera de horario. `Keyword` compara el texto: la reacción trae el emoji en `text`, así que sólo arranca si la palabra clave es
  ese emoji; el sticker no trae texto y no arranca.
- **Con la corrida esperando** en Pregunta, Botones, Lista, Pedir adjunto o Política de datos: es una respuesta inválida, como
  hoy un `Unsupported` o una imagen donde se espera texto (`CustomerReply`): reenvía el bloque y gasta un intento. No reinicia con
  la palabra de reinicio salvo que esa palabra sea el mismo emoji de la reacción.
- **Agente de IA:** el sticker ya tiene su marcador (`AgentTurnKind.Sticker`); la reacción va como `Other`.

## Riesgos

- Una reacción a un mensaje del negocio (p. ej. «👍» a una plantilla de aviso enviada por API) en una conexión con chatbot
  `NewConversation` ahora **arranca el flujo**. Es lo que pide la tarjeta; si el owner no lo quiere para reacciones, la regla 1 se
  limita a `Sticker`.
- Los reportes no cambian: `MessagingReportSource` ya excluye las reacciones como entrante de arranque.

## Contrato

Sin cambios: ni rutas, ni campos, ni códigos de error, ni permisos. Sin migraciones.

## Pruebas

Integración en `AutomationInboxTests` (Mensajería), con el payload copiado de la forma real de `webhook_deliveries`:

- un sticker entrante se encola;
- una reacción con emoji se encola;
- una reacción sin emoji (quitar la reacción) no se encola;
- la ubicación sigue sin encolarse (`KindsTheEngineDoesNotReadAreNotEnqueued`).
