# Reporte de mensajería: cada espera dentro de una conversación abierta — diseño

Fecha: 2026-12-02. Tarjeta: <https://trello.com/c/7ohHcTVW> (DP-6 de <https://trello.com/c/9TlxaHPo>). Rama:
`feature/messaging-reporte-esperas` (desde `develop` `d21a60aa0`). Repo: `qep-backend`, módulo Messaging.

Agrega campos a `GET …/messaging/reports/summary`, así que **pide aprobación del owner** antes de implementar. No cambia
arquitectura: mismo puerto, mismo módulo, sin permisos, rutas ni códigos de error nuevos. La pantalla va en una tarjeta
`[frontend]` aparte.

Base: [2026-12-02 reportería](2026-12-02-reporteria-mensajeria-design.md) (DP-1..DP-13) y
[2026-10-28 reporte](2026-10-28-reporte-de-mensajeria-design.md) (S1..S10). Este documento sólo dice lo que se agrega.

## 1. Pedido literal de la tarjeta

> «Hoy el reporte `/messaging/reports/summary` mide sólo la primera espera de cada sesión. Cuando el cliente vuelve a escribir en
> una conversación que sigue abierta, esa nueva espera no se mide ni cuenta, porque `Reopened` sólo se escribe si la conversación
> estaba `Resolved` y Messaging no tiene cierre automático. Lo encontró la revisión de 9TlxaHPo (hallazgo E-4), y el owner decidió
> (DP-6, 2026-12-01) tratarlo en una tarjeta aparte. Decisiones pendientes del owner: qué define una «espera» nueva dentro de una
> conversación abierta (el primer entrante después de una respuesta, o tras un silencio mínimo); si cambia
> `firstResponse`/`advisorResponse` (sería otro significado) o va en un campo nuevo.»

## 2. Hallazgos del código

Leídos en `d21a60aa0`. Abreviaturas: `Source` = `Modules.Messaging.Infrastructure/Persistence/MessagingReportSource.cs`,
`Aggregator` = `Modules.Messaging.Application/MessagingReportAggregator.cs`, `Dtos` = `…/MessagingReportDtos.cs`,
`Handler` = `…/GetMessagingReportSummary.cs`, `Context` = `…/Persistence/MessagingDbContext.cs`.

- **H-1 La tarjeta tiene razón en lo central.** Cada sesión da una fila con un solo entrante de arranque, una primera respuesta y
  una primera respuesta humana (`Source:178-193`); la sesión sólo termina en el siguiente `Reopened` (`Source:166-170`). Lo que el
  cliente escriba después de la primera respuesta no lo mira nadie.
- **H-2 Matiz: sí hay cierres que no hace un asesor, y reaperturas que no hace el cliente.**
  - `Resolved` lo escriben un miembro (`ConversationLifecycle.cs:181`) y el bloque «Resolver» de un chatbot
    (`src/Bootstrapper/AutomationConversations.cs:169`). No hay cierre por inactividad.
  - `Reopened` lo escriben la ingesta cuando el estado anterior era `Resolved` (`InboundIngestion.cs:202-206`), la reapertura
    manual (`ConversationLifecycle.cs:226`) y abrir el chat desde un cliente (`OpenCustomerConversation.cs:75-79`). Las dos últimas
    no traen entrante.
- **H-3 El `Reopened` y su entrante comparten `created_at`, y el id no los desempata bien.** Van con el mismo `now` en una
  transacción, y el mensaje se inserta **antes** (id v7 menor) que el evento (`InboundIngestion.cs:112-121` y `:202-206`). Un orden por
  `(created_at, id)` pondría el entrante antes de su propia reapertura. Aquí se ordena por `(created_at, direction DESC, id)`:
  evento (3), saliente (2), entrante (1). Así, además, un saliente del mismo instante no responde a ese entrante, igual que el `>`
  estricto de hoy (`Source:186,191`).
- **H-4 Reintentar un fallido no mueve `created_at`.** El reenvío reescribe la misma fila (`status`, `occurred_at`, autor) y deja
  `created_at` en el primer intento (`OutboundMessages.cs:232-240`). Una respuesta fallida a las 9:05 y reenviada con éxito a las
  11:00 mide como si hubiera salido a las 9:05. **Ya pasa hoy** en `firstResponse` y `advisorResponse`; lo hereda este bloque (D-9).
- **H-5 Qué es respuesta ya está definido una sola vez** y se reutiliza tal cual: `AutomaticTemplateKinds` (`Source:44-49`, con
  `SupportSurvey`), `AutomaticOutbound` (`:59-67`), `Reply` (`:73-74`) y `HumanReply` (`:80`).
- **H-6 La reacción no arranca reloj** (`Source:180`), pero **el toque de la encuesta de Soporte sí** puede arrancarlo: es un entrante
  `Interactive`. Hay precedente para reconocerlo (`InboundIngestion.cs:272-297`). Hoy sólo importa si es el primer entrante de la sesión;
  midiendo cada espera, cada toque en una conversación abierta sería una espera que nadie va a responder (D-6).
- **H-7 No hay notas internas ni grupos en `messaging.messages`.** `MessageKind` (`MessageEnums.cs:40-61`) no tiene nota, y la búsqueda
  de «group» en `Webhook/` no da ningún campo de grupo. Los canales son `WhatsApp` e `Instagram` (`MessageEnums.cs:11-15`).
- **H-8 Los eventos viven en la misma tabla** (`direction = 3, kind = 13`, `details->>'type'`): tomar, transferir o liberar son
  `Taken`, `Transferred`, `Released` (`ConversationEvent.cs:4-46`). No son respuesta ni cierre.
- **H-9 Índices.**
  - `IX_messages_tenant_created (tenant_id, created_at) INCLUDE (conversation_id, direction)` (`Context:464`): sirve al barrido.
  - `IX_messages_thread (conversation_id, occurred_at DESC, id DESC)` (`Context:461-462`): es el único que entra por conversación para
    estas consultas, y **no** ordena por `created_at`. Un `LATERAL` por conversación lee y ordena todo su hilo; ya lo hacen los de hoy
    (`Source:178-197`).
  - `IX_campaign_recipients_message` (`Context:639`) y el único `(conversation_id, client_id)` de `scheduled_messages` (`Context:600`)
    sirven a `AutomaticOutbound`.
- **H-10 El copiloto recibe el DTO entero.** `get_messaging_summary` devuelve `new { summary }` (`CopilotDirectoryTools.cs:223-228`), así que
  todo campo nuevo llega al modelo. `CopilotDirectoryToolsTests.TheMessagingSummaryHasNoMessageText` prohíbe propiedades cuyo nombre
  contenga `Text`, `Body`, `Content`, `Message`, `Caption`, `Snippet`, `Preview` o `Note`.
- **H-11 La pantalla** (`qep-frontend`, rama `develop`, `4ae6d727`, sólo lectura):
  - lee cada campo por nombre e ignora los desconocidos (`messaging-report.api.ts:132-177`): agregar no la rompe;
  - consume `totals`, `series` (con `advisorAnsweredSessions`, `advisorMedianSeconds`, `firstMedianSeconds`), `firstResponse`,
    `advisorResponse`, `advisors`, `chatbots`, `channelsWithData`, `attendedContacts` y `businessHoursApplied`;
  - ficha «Sin responder» = `firstResponse.unansweredSessions`; el bloque de tiempos dice «Desde el primer mensaje del contacto hasta
    la primera respuesta» y tiene selector cualquier respuesta / asesor (`messaging-report-page.tsx:263`);
  - **si `conversations`, `newContacts` y `returningContacts` son 0 y no hay `chatbots`, sólo pinta «No hay conversaciones en este
    periodo»** (más los atendidos). Un periodo que sólo tenga esperas en conversaciones abiertas de antes las ocultaría: la tarjeta
    `[frontend]` debe cambiar esa condición.
- **H-12** `docs/estado.md:48` dice que falta DP-1 en el frontend; el `develop` de ese repo ya muestra la mediana del asesor como titular.
  No lo toco: las ramas de feature no editan `estado.md`.

## 3. Qué es una espera

### 3.1 Regla

Se recorre cada conversación por `(created_at, direction DESC, id)` (H-3) con tres tipos de fila; las demás no existen para el reloj.

| Fila | Qué es |
| --- | --- |
| **Entrante (E)** | `direction = 1`, no `imported`, no reacción (DP-4), no toque de la encuesta de Soporte (D-6) |
| **Respuesta (R)** | según el reloj: `Reply` (cualquiera) o `HumanReply` (asesor), sin cambios |
| **Cierre (C)** | evento `Resolved` o `Reopened` |

- **Empieza** en el primer E que no encuentra otra espera pendiente: el primero de la conversación, o el primero después de una R o un C.
- **Varios E seguidos** son una sola espera, desde el primero. Sin silencio mínimo (D-1).
- **Termina** en lo primero que ocurra:
  1. una R: **respondida**, con su tiempo;
  2. un C: **resuelta sin respuesta**, sin tiempo (D-4). `Reopened` es respaldo, para la conversación que quedó `Resolved` sin evento
     (la importación por coexistencia puede hacerlo);
  3. nada: **pendiente**, evaluada **ahora**, no al cierre del periodo (como S7 y S8).
- Varias R seguidas: cuenta la primera; las demás no abren ni cierran nada.
- **Dos relojes independientes** (D-3): una respuesta de bot, IA o eco cierra el reloj «cualquiera» y **no** el de asesor. El de asesor
  sigue corriendo desde el primer E que ninguna persona ha contestado.
- **No cierran ningún reloj** (ya fuera de `Reply`): campaña, programado, plantilla automática (encuesta de Soporte incluida), clave de API,
  fallido, importado. Tampoco las notas (no existen aquí, H-7) ni tomar, transferir, liberar o pausar el asistente.
- **Tiempo**: `BusinessHoursClock` con el horario actual de la conexión, como hoy; de corrido si no hay.
- **Instantes**: `created_at`, nunca `occurred_at` (D-3 del 2026-10-28). Límite heredado: un entrante que Meta reentrega tarde, después
  de la respuesta, abre una espera.
- **Conversación** = contacto en una conexión: WhatsApp e Instagram son hilos distintos, cada uno con sus esperas.

### 3.2 Atribución

- **Periodo, día y bucket**: la fecha local del tenant del E que **empieza** la espera. Una que empezó antes de `from` es del periodo
  anterior aunque se responda dentro; una que empieza en `to` y se responde después es de este, con su tiempo completo.
- **Asesor**: la respondida va al autor de la R humana, no al asignado. La pendiente y la resuelta sin respuesta van al asignado
  **actual** (`null` = «Sin asignar»), como S10. Reasignar no parte la espera.
- **Canal**: el filtro `channel` aplica como al resto.

### 3.3 Ejemplos (casos de prueba)

Periodo 5–11 oct 2026 por día, Bogotá, ahora = 28 oct 15:00 (el escenario de `MessagingReportApiTests`). Sin horario salvo X-12.
**Humano** = reloj de asesor.

| # | Hilo | Resultado |
| --- | --- | --- |
| X-1 | Creada el 1 oct: E 9:00, Laura 9:03. El **5 oct**: E 9:00, E 9:02, Laura 9:10, Laura 9:11, E 14:00, Pedro 14:30 | Humano y cualquiera: 600 s (Laura) y 1800 s (Pedro), ambas del 5. Periodo anterior: 180 s. Sesiones del periodo: 0 (hoy no se ve nada) |
| X-2 | Creada el 6 oct: E 9:00:00, bot 9:00:05, E 9:10:00, bot 9:10:05, E 9:20, Laura 9:50 | Cualquiera: 5, 5 y 1800 s. Humano: **una** de 3000 s (desde las 9:00) |
| X-3 | Creada el 6 oct: E 10:00, Laura 10:05, E 10:06 («gracias»), `Resolved` 11:00 | Ambos relojes: 300 s respondida y 1 resuelta sin respuesta |
| X-4 | Como X-3, pero el de 10:06 es una reacción | 300 s y nada más |
| X-5 | E **4 oct** 23:50, E 5 oct 0:05, Laura 5 oct 0:20 | Una espera de 1800 s, del periodo **anterior**; en el actual, 0 |
| X-6 | E 11 oct 23:50, Laura **12 oct** 8:00 | 29 400 s, del 11, bucket `gt4h` |
| X-7 | E 11 oct 12:00, asignada hoy a Pedro, sin nada más | 1 pendiente, de Pedro; no entra a mediana, p90, promedio ni buckets |
| X-8 | Asignada a Laura: E 7 oct 9:00, `Transferred` a Pedro 9:20, Pedro 9:45 | 2700 s para Pedro; Laura, nada |
| X-9 | E 8 oct 9:00; cobro automático 9:05, programado 9:06, campaña 9:07, fallido 9:08, clave de API 9:09; Laura 9:30 | 1800 s en ambos relojes |
| X-10 | E 8 oct 10:00, eco sin autor 10:05, Laura 10:30 | Cualquiera 300 s; humano 1800 s |
| X-11 | E 9 oct 9:00, `Resolved` 10:00; el 10 oct a las 9:00 `Reopened` y E con el **mismo** `created_at`; Laura 9:05 | El 9: 1 resuelta sin respuesta. El 10: 300 s. Con orden por id, la del 10 se perdería (H-3) |
| X-12 | Horario L–V 8:00–18:00: E viernes 9 oct 17:50, Laura lunes 12 oct 8:10 | 600 + 600 = 1200 s, del 9, bucket `15to60m` |
| X-13 | E 7 oct 10:00, Laura 10:05, encuesta de Soporte 11:00, toque de su botón 11:01; comentario libre 11:02 sin respuesta | 300 s; el toque no abre espera; el comentario sí: 1 pendiente del 7 |
| X-14 | Historial importado sin contestar; E en vivo 8 oct 9:00, Laura 9:10 | 600 s; lo importado no cuenta |

**Agregado de X-1 + X-2 + X-3** (percentil nearest-rank y promedio de hoy, `Aggregator:276-290`):

- Humano, periodo actual `[300, 600, 1800, 3000]`: `answered` 4, `resolvedWithoutReply` 1, `pending` 0, mediana 600, p90 3000,
  promedio 1425, buckets `[0, 2, 2, 0, 0]`; anterior: mediana 180.
- Cualquiera `[5, 5, 300, 600, 1800, 1800]`: `answered` 6, `resolvedWithoutReply` 1, mediana 300, p90 1800, promedio 752, buckets
  `[2, 2, 2, 0, 0]`.

## 4. Contrato propuesto

**Sólo aditivo**, misma ruta, parámetros, permiso (`messaging.conversation.read`), módulo y errores. Todos los nombres de este
apartado son **propuesta**: hoy no existen en el código. Evitan las palabras de H-10.

```jsonc
"waits": {
  "businessHoursApplied": false,        // al menos una espera del periodo usó un horario
  "anyReply": {
    "answered": 6, "pending": 0, "resolvedWithoutReply": 1,
    "medianSeconds": 300, "p90Seconds": 1800, "averageSeconds": 752,       // long?, null sin respondidas
    "previous": { "medianSeconds": 180, "p90Seconds": 180, "averageSeconds": 180 },  // ResponsePreviousDto, el de hoy
    "buckets": [ { "key": "lt5m", "count": 2 } /* …las cinco claves de hoy, completas */ ]
  },
  "advisorReply": { /* misma forma */ },
  "series": [                            // un punto por bucket, rellenada, en el orden de la serie de hoy
    { "start": "2026-10-05", "advisorAnswered": 2, "advisorMedianSeconds": 600, "anyMedianSeconds": 600 }
  ],
  "advisors": [
    { "memberId": "…", "displayName": "Laura Gómez", "answered": 3, "medianSeconds": 600,
      "answeredUnder15mRatio": 0.6667, "pending": 0, "resolvedWithoutReply": 0 }
  ]
}
```

(Los números son los de X-1 + X-2 + X-3; `advisors` se abrevia: faltan Pedro, y «Sin asignar» con la resuelta sin respuesta de X-3.)

DTO nuevos, en `Dtos`: `MessagingReportWaitsDto`, `WaitTimeDto`, `WaitPointDto` y `WaitAdvisorDto`, y
`MessagingReportSummaryDto.Waits` al final. El motivo de cada uno va en su comentario (regla de BFF):

- un bloque aparte, y no campos sueltos en `firstResponse`: la pantalla sabe que todo lo de adentro se cuenta por espera;
- `advisors` propio: meter estas cifras en `advisors[]` agregaría filas con `sessionsAttended = 0` a la tabla actual, que las
  pintaría como asesores sin trabajo;
- `series` propia: `waits` usa la fecha de la espera y la serie de hoy la de la sesión;
- `advisors` ordena por `answered` desc. y nombre; «Sin asignar» al final si tiene algo; «Miembro eliminado» como hoy;
- `null`, nunca 0, en tiempos sin datos; `buckets` y `series` viajan completos.

**No cambia:** `firstResponse`, `advisorResponse`, `series`, `advisors`, `totals`, `chatbots`, `channelsWithData`,
`attendedContacts` ni `businessHoursApplied`. Dos números quedan distintos a propósito y la pantalla debe rotularlos: «primera respuesta de la
conversación» frente a «cada vez que el cliente esperó».

**Efecto en la pantalla actual:** ninguno hasta su tarjeta. Esa tarjeta `[frontend]` pide: mostrar el bloque (tolerando que falte),
cambiar la condición de periodo vacío (H-11) y explicar los tres estados.

**Copiloto:** recibe `waits` solo (H-10); hay que actualizar la descripción de `get_messaging_summary` para que no mezcle esperas con
sesiones. El resultado crece en la serie, hasta 92 puntos; no verifiqué si hay un tope de tamaño para la respuesta de una herramienta.

## 5. Consulta

Un método nuevo en `IMessagingReportSource`:
`WaitsAsync(tenantId, startUtc, endExclusiveUtc, channel, cancellationToken)`. Se llama **una vez** para `[inicio del anterior, fin del
actual)`, que son contiguos (`Handler:126-129`; igual que `ChannelsWithDataAsync`), y C# separa los periodos por el instante de inicio. Sigue
D-7: SQL extrae, C# calcula horario y percentiles.

Forma (sin probar; `{{…}}` son los fragmentos de `Source`):

```sql
WITH w AS MATERIALIZED (                       -- 1. un solo barrido del tenant, por IX_messages_tenant_created
  SELECT m.conversation_id, m.id, m.created_at, m.direction, m.sent_by_member_id,
         c.connection_id, c.assigned_member_id,
         {{WaitInbound("m")}} AS is_in, {{WaitBoundary("m")}} AS is_close,
         {{Reply("m")}} AS is_reply, {{HumanAuthor("m")}} AS by_human
  FROM messaging.messages m JOIN messaging.conversations c ON c.id = m.conversation_id
  WHERE m.tenant_id = {0} AND m.created_at >= {1} AND m.created_at < {2} AND ({3}::text IS NULL OR c.channel = {3}::text)
),
h AS (                                         -- 2. por reloj: sólo las filas que le importan (aquí, el de asesor)
  SELECT w.*, lag(is_in) OVER (PARTITION BY conversation_id ORDER BY created_at, direction DESC, id) AS prev_in
  FROM w WHERE is_in OR is_close OR (is_reply AND by_human)
),
t AS (                                         -- 3. sólo los cambios de estado: E tras no-E, y no-E tras E
  SELECT h.*, lead(created_at)        OVER o AS end_at,
              lead(direction)         OVER o AS end_direction,   -- 2 = respondida, 3 = cierre
              lead(sent_by_member_id) OVER o AS end_member
  FROM h WHERE is_in IS DISTINCT FROM prev_in
  WINDOW o AS (PARTITION BY conversation_id ORDER BY created_at, direction DESC, id)
)
SELECT … FROM t
LEFT JOIN LATERAL ( /* 4. antes de {1}: la última fila relevante, sólo si prev_in IS NULL */ ) before ON t.prev_in IS NULL
LEFT JOIN LATERAL ( /* 5. desde {2}: la primera R o C, sólo si end_at IS NULL */ ) after ON t.end_at IS NULL
WHERE t.is_in AND before.is_in IS NOT TRUE     -- si ya venía esperando, la espera no es de esta ventana
```

El reloj «cualquiera» es el mismo par `h`/`t` sin `by_human`, unido con `UNION ALL` y una columna que dice el reloj. Reglas:

- `HumanAuthor` sale de partir `HumanReply` en `Reply` + autor, sin duplicar el texto: sigue habiendo una sola definición.
- Los `LATERAL` usan los mismos fragmentos y el mismo orden (4 en reversa), y filtran `tenant_id`. El 5 no necesita tope en «ahora».
- La fila que sale: reloj, conexión, asignado, inicio, fin, desenlace y autor. Sin texto ni teléfonos.
- `AutomaticOutbound` se evalúa una vez por saliente del barrido, gracias a `MATERIALIZED`.

**Costo.** Crece con los **mensajes** de la ventana (actual más anterior), no con las sesiones: barrido con visita al heap, porque el índice
no incluye `kind`, `status`, `imported` ni autor; orden en memoria o disco para las ventanas; y hasta dos `LATERAL` por conversación
activa y reloj, que leen su hilo completo (H-9). En memoria quedan filas por espera, dos relojes y dos periodos; se aplica el mismo
aviso de log de 250 000 (`Handler:100`), sin 422. El peor caso es `groupBy=month` con 24 meses: barre 48 meses de mensajes (D-8).

**Índices y migración: ninguna en la primera entrega** (D-7). Candidato si la medición lo pide: `(conversation_id, created_at)` en
`messaging.messages`, para que los `LATERAL` corten en la primera fila. Es aditivo, pero esa tabla recibe cada entrante y cada saliente, y
no encontré precedente de `CREATE INDEX CONCURRENTLY` en las migraciones: uno normal bloquea la ingesta mientras se construye.

**Lo que no pude medir:** no me conecté a ninguna base. No hay `EXPLAIN`, volúmenes por tenant, largo de hilo, ni el tiempo actual del
endpoint. El SQL no se ejecutó. El bloque 1 lo mide antes de cerrar.

## 6. Decisiones

**Preguntas abiertas del owner: D-1 a D-4.** El resto son técnicas, con recomendación; se aprueban con el spec.

- **D-1 (owner, de la tarjeta) ¿Qué abre una espera nueva?** *Recomiendo* el primer entrante después de una respuesta o un cierre, sin
  silencio mínimo. Un silencio mínimo borra lo que más importa: el cliente repregunta a los 3 minutos y espera 5 horas. Además agrega un
  umbral que nadie puede justificar y que cambia los números si se mueve. *Alternativa:* silencio mínimo (por ejemplo 30 min), que filtra
  los «gracias» a cambio de perder esas repreguntas.
- **D-2 (owner, de la tarjeta) ¿Campo nuevo o cambiar `firstResponse`/`advisorResponse`?** *Recomiendo* el bloque nuevo `waits`. Cambiar los de hoy
  mueve sin aviso los números que el owner acaba de aprobar (DP-1 a DP-13), rompe el texto de la pantalla y mezcla sesiones con esperas en
  la ficha. *Alternativa:* reemplazarlos, con una sola cifra de tiempo pero sin «primera respuesta».
- **D-3 (owner) Con un bot respondiendo, ¿desde cuándo espera el cliente a una persona?** *Recomiendo* desde el primer entrante que ninguna persona ha
  contestado (X-2: 3000 s), con los dos relojes a la vista. Es la regla de `advisorResponse` hoy. Riesgo: un bot que atiende semanas sin
  resolver deja una espera humana larguísima cuando alguien entra; la mediana y `anyReply` lo amortiguan. *Alternativa:* contar desde el
  último entrante antes de la persona (X-2: 1800 s), que esconde las veces que el cliente pidió ayuda y sólo contestó el bot. Contar desde el
  traspaso (`AutomationPaused` con `Handoff`) es más fiel, pero no cubre al asesor que toma por su cuenta; quedaría para otra tarjeta.
- **D-4 (owner) ¿Resolver sin contestar es «sin responder»?** *Recomiendo* contarlo aparte (`resolvedWithoutReply`), fuera de tiempos y
  pendientes: dentro de una conversación, el caso común es el «gracias» que se cierra sin contestar. Se aparta de S7 («resolver no es
  responder») **sólo en este bloque**; mostrarlo aparte evita que se esconda quien cierra sin atender. *Alternativa:* sumarlo a `pending` y
  seguir S7, con un «sin responder» inflado por cortesías.
- **D-5 Atribución.** *Recomiendo* la de § 3.2: por inicio de la espera, y la pendiente al asignado actual. *Por qué:* son S8 y S10. *Alternativa:*
  reconstruir el asignado de ese momento con los eventos; más justo al reasignar, pero la tabla usaría dos reglas distintas.
- **D-6 Toque de la encuesta de Soporte.** *Recomiendo* que no abra espera (H-6): es un `Interactive` cuyo `reply_to_wamid` es, en la misma
  conexión, un saliente con plantilla `SupportSurvey`; entra por `IX_messages_connection_wamid`. El comentario libre sí abre. El entrante de
  arranque de las sesiones **no** se toca. *Alternativa:* dejarlo y aceptar una pendiente por encuesta contestada.
- **D-7 Índice.** *Recomiendo* medir primero y no migrar. *Alternativa:* crearlo ya, pagando escrituras y un bloqueo al desplegar sin saber
  si hace falta.
- **D-8 ¿Siempre se calcula?** *Recomiendo* sí, en la misma respuesta: la pantalla hace una sola llamada. *Alternativa,* si la medición sale
  mal: una ruta aparte que la pantalla pida después. Cambia el contrato, así que **vuelve al owner**.
- **D-9 Reintento de un fallido (H-4).** *Recomiendo* dejarlo igual que en el bloque actual y crear tarjeta aparte: afecta también a
  `firstResponse`, `advisorResponse` y `attendedContacts`. *Alternativa:* usar `occurred_at` en los salientes, que contradice D-3 del 2026-10-28.
- **D-10 `channelsWithData`.** *Recomiendo* no tocarlo: sigue hablando de sesiones. Sólo se nota con un canal desconectado que tenga esperas
  y ninguna sesión en los dos periodos. *Alternativa:* unir los canales con esperas, lo que cambia su significado.

## 7. Bloques, pruebas, riesgos y despliegue

Dos bloques, un implementador cada uno, un commit por tarea. RED antes de GREEN; el RED de compilación se prueba con el build, sin
contenedores. Integración filtrada por el nombre de cada prueba; el gate lo corre quien cierra la rama.

### Bloque 1 — extracción

1. `WaitsAsync`, su fila y el SQL de § 5. RED: build (el puerto no existe) y luego integración con host propio (`WithTestClock`).
   Pruebas contra el puerto, en `MessagingReportWaitsTests` (nueva, `Modules.Messaging.IntegrationTests`):
   - `EveryWaitOfAnOpenConversationIsExtracted` (X-1)
   - `ABotReplyClosesOnlyTheAnyReplyClock` (X-2, X-10)
   - `ResolvingWithoutReplyingClosesTheWaitWithoutATime` (X-3), y con el bloque «Resolver» de un chatbot
   - `AReactionOrASurveyTapDoesNotStartAWait` (X-4, X-13)
   - `AWaitBelongsToThePeriodWhereItStarts` (X-5, X-6)
   - `AutomaticSendsAndTransfersDoNotCloseAWait` (X-8, X-9)
   - `AReopeningAndItsInboundAtTheSameInstantStartAWait` (X-11, con el id del evento mayor que el del mensaje)
   - `ImportedHistoryNeitherStartsNorClosesAWait` (X-14)
   - `WaitsRespectTheChannelAndDoNotLeakAcrossTenants`
2. Medición: `EXPLAIN (ANALYZE, BUFFERS)` con datos sembrados (un hilo de miles de mensajes incluido), 92 días y 24 meses. El resultado va en la
   tarjeta. Umbral propuesto, **sin respaldo en el código**: si 92 días añade más de 1 s, se reabren D-7 y D-8.

### Bloque 2 — agregación y contrato

3. DTO y `MessagingReportAggregator`. RED: build. Unitarias en `MessagingReportAggregatorTests`:
   - `WaitsCarryCountsPercentilesAverageAndBuckets` (el agregado de § 3.3)
   - `WaitTimesAreNullWithoutAnswers`
   - `WaitsCountOnlyBusinessHoursWhenTheConnectionHasASchedule` (X-12)
   - `TheWaitSeriesIsZeroFilledByTheLocalDayOfTheStart` (día, semana y mes)
   - `WaitAdvisorsCreditWhoAnsweredAndChargeTheCurrentAssignee` (X-7, X-8, «Sin asignar», «Miembro eliminado»)
   - `WaitsDoNotChangeTheSessionBlocks`
4. Handler: una llamada, separación de periodos, y los nombres de miembros que sólo aparecen en esperas (hoy salen únicamente de las sesiones,
   `Handler:141-148`). Integración: `MessagingReportApiTests.TheReportCarriesTheWaitsBlock` (agregado de § 3.3 por HTTP).
   `TheScenarioProducesTheSpecNumbers` debe pasar **sin editarla**: es la prueba de que nada viejo cambió.
5. Descripción de `get_messaging_summary`; `CopilotDirectoryToolsTests.TheMessagingSummaryHasNoMessageText` en verde. Comentarios de
   `MessagingReportSource` y regla en `.claude/rules/messaging.md`: el orden de H-3.

Al mergear: fila de `docs/estado.md`, registro y tarjeta `[frontend]` con el contrato final.

### Riesgos

- **Rendimiento** (sin medir): es la primera consulta del reporte que ordena todos los mensajes de los dos periodos. `AttendedContactsAsync` ya barre
  hasta 31 días, pero sin ventanas. Mitigación: tarea 2, D-7 y D-8.
- **Cifras que no cuadran a simple vista** con `firstResponse`: se explica en la pantalla, no se fuerza la suma.
- **Los «gracias» sin resolver** quedan como `pending` hasta que alguien resuelva: en un tenant que nunca resuelve, ese número crece. Es dato
  cierto según D-1, pero hay que mostrarlo con cuidado.
- **`details->>'type'` se lee por nombre**: renombrar el tipo de evento compila y deja la consulta sin cierres. Las pruebas siembran `Resolved`
  con el serializador real, como `MessagingReportApiTests.ResolvedAsync`.

### Despliegue

Aditivo: sin migración, sin configuración y sin datos que rellenar. Durante el rollout unos pods responden sin `waits`, así que el frontend lo
trata como opcional. Backend primero, pantalla después. Reversa: volver a la imagen anterior.

## 8. Qué verifiqué y qué supongo

- **Leído en el código:** todo § 2, los índices en `MessagingDbContext`, las fórmulas del agregador y los campos que consume la pantalla.
- **Calculado a mano:** los números de § 3.3. No corrí nada.
- **Supuesto:** que el plan usará los índices como describe § 5; que un cierre sin evento sólo viene de la coexistencia (leí los que escriben
  `Resolved` y la regla de importación, no cada camino posible); que los «gracias» son frecuentes (razón de D-4, sin datos de ningún tenant).
