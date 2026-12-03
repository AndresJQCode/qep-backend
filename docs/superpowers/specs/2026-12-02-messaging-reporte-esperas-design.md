# Reporte de mensajería: cada espera dentro de una conversación abierta — diseño

Fecha: 2026-12-02. Tarjeta: <https://trello.com/c/7ohHcTVW> (DP-6 de <https://trello.com/c/9TlxaHPo>). Rama:
`feature/messaging-reporte-esperas` (desde `develop` `d21a60aa0`). Repo: `qep-backend`, módulo Messaging.

**Estado.** El owner aprobó D-1 a D-10 el 2026-12-02. El bloque 1 (extracción y medición, `4321ff35c`..`b3b2ea336`) pasó el umbral y reabrió
D-7 y D-8; el owner eligió ese mismo día, por chat: «A: ruta aparte». Esta versión saca las esperas de `GET …/messaging/reports/summary`,
que queda **exactamente como está**, a una ruta propia. El owner aprobó por chat, también el 2026-12-02, el contrato de § 4, D-11 y D-13
(«APROBADO esperas») y V-6 («aprobado»). Los dos bloques están implementados. No cambia arquitectura: mismo módulo, mismo puerto, sin permisos ni códigos de error nuevos. La
pantalla va en una tarjeta `[frontend]` aparte.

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

Leídos en `d21a60aa0`, salvo donde se diga `b3b2ea336` (el bloque 1 corrió líneas). Abreviaturas: `Source` = `Modules.Messaging.Infrastructure/Persistence/MessagingReportSource.cs`,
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
  todo campo nuevo de ese DTO llegaría al modelo. `CopilotDirectoryToolsTests.TheMessagingSummaryHasNoMessageText` prohíbe propiedades cuyo nombre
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
| **Cierre (C)** | evento `Resolved` o `Reopened`, no `imported` (V-2) |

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
  fallido, importado. Un evento `Resolved` o `Reopened` importado tampoco: su `created_at` es la hora de la importación y lo importado no
  cuenta (V-2, X-14); hoy la importación no escribe eventos. Tampoco las notas (no existen aquí, H-7) ni tomar, transferir, liberar o pausar el asistente.
- **Tiempo**: `BusinessHoursClock` con el horario actual de la conexión, como hoy; de corrido si no hay.
- **Instantes**: `created_at`, nunca `occurred_at` (D-3 del 2026-10-28). Límite heredado: un entrante que Meta reentrega tarde, después
  de la respuesta, abre una espera.
- **Conversación** = contacto en una conexión: WhatsApp e Instagram son hilos distintos, cada uno con sus esperas.
- **Límite aceptado (D-9):** un fallido que se reenvía con éxito conserva su `created_at`; si el cliente escribió entre el intento y el reenvío, queda una pendiente falsa.
- **Límite aceptado:** si el contacto cambia de número y se abre una conversación nueva, la espera del hilo viejo queda pendiente aunque se le responda en el nuevo.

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

### 4.1 Ruta

**`GET /api/v1/tenants/{tenantId:guid}/messaging/reports/waits/summary?from=&to=&groupBy=&channel=`**

La convención es `<grupo de reportes>/<tema>/summary` para lo agregado:

- `MessagingReportEndpoints.cs:18-24`: grupo `/reports` bajo `/messaging`, con `/summary`;
- `Modules.Reporting.Api/ReportingEndpoints.cs:17` (grupo) y `:27`, `:39`, `:51`, `:63`, `:76`: `/orders/summary`, `/quotations/summary`,
  `/price-changes/summary`, `/customers/summary`, `/margin/summary`;
- `SupportEndpoints.cs:294`: `/reports/summary`.

`/reports/waits` a secas es, en Reporting, la forma del **listado** paginado (`:20`, `:33`), que aquí no existe.

Igual que `summary`:

| Qué | Valor |
| --- | --- |
| Permiso y módulo | `messaging.conversation.read` en la política y `MessagingAuthorization.EnsureAsync` en el handler (tenant, permiso, módulo `messaging`) |
| `from`, `to` | `yyyy-MM-dd`, obligatorios, `from ≤ to`, días locales del tenant, inclusivos |
| `groupBy` | `day`, `week` o `month` |
| `channel` | `WhatsApp` o `Instagram`; ausente = ambos |
| 403 | `authorization.denied`, `tenancy.module_not_enabled` |
| 422 `validation.failed` | con el mapa `errors`, claves `from`, `to`, `groupBy`, `channel` (`Handler:18-34`) |
| 422 `messaging.report.range_too_large` | sin `errors`; el **mismo código** de hoy (`MessagingErrorCodes.cs:284`), con el tope de D-11 |

Las reglas de validación se comparten con las de `summary`; no se copian.

### 4.2 Respuesta 200, completa

Los nombres son **propuesta**, salvo los DTO reutilizados (`MessagingReportPeriodDto`, `MessagingReportPreviousDto`, `ResponsePreviousDto`,
`ResponseBucketDto`). Números de X-1 + X-2 + X-3, sin asignados, 5–11 oct por día.

```jsonc
{
  "period": { "from": "2026-10-05", "to": "2026-10-11", "groupBy": "day", "timeZone": "America/Bogota" },
  "previous": { "from": "2026-09-28", "to": "2026-10-04" },
  "businessHoursApplied": false,
  "anyReply": {
    "answered": 6, "pending": 0, "resolvedWithoutReply": 1,
    "medianSeconds": 300, "p90Seconds": 1800, "averageSeconds": 752,
    "previous": { "medianSeconds": 180, "p90Seconds": 180, "averageSeconds": 180 },
    "buckets": [ { "key": "lt5m", "count": 2 }, { "key": "5to15m", "count": 2 }, { "key": "15to60m", "count": 2 },
                 { "key": "1to4h", "count": 0 }, { "key": "gt4h", "count": 0 } ]
  },
  "advisorReply": {
    "answered": 4, "pending": 0, "resolvedWithoutReply": 1,
    "medianSeconds": 600, "p90Seconds": 3000, "averageSeconds": 1425,
    "previous": { "medianSeconds": 180, "p90Seconds": 180, "averageSeconds": 180 },
    "buckets": [ { "key": "lt5m", "count": 0 }, { "key": "5to15m", "count": 2 }, { "key": "15to60m", "count": 2 },
                 { "key": "1to4h", "count": 0 }, { "key": "gt4h", "count": 0 } ]
  },
  "series": [
    { "start": "2026-10-05", "advisorAnswered": 2, "advisorMedianSeconds": 600, "anyMedianSeconds": 600 },
    { "start": "2026-10-06", "advisorAnswered": 2, "advisorMedianSeconds": 300, "anyMedianSeconds": 5 },
    { "start": "2026-10-07", "advisorAnswered": 0, "advisorMedianSeconds": null, "anyMedianSeconds": null }
    /* …y así hasta el 11, un punto por bucket */
  ],
  "advisors": [
    { "memberId": "…", "displayName": "Laura Gómez", "answered": 3, "medianSeconds": 600,
      "answeredUnder15mRatio": 0.6667, "pending": 0, "resolvedWithoutReply": 0 },
    { "memberId": "…", "displayName": "Pedro …", "answered": 1, "medianSeconds": 1800,
      "answeredUnder15mRatio": 0, "pending": 0, "resolvedWithoutReply": 0 },
    { "memberId": null, "displayName": "Sin asignar", "answered": 0, "medianSeconds": null,
      "answeredUnder15mRatio": null, "pending": 0, "resolvedWithoutReply": 1 }
  ]
}
```

| Campo | Tipo | Qué es |
| --- | --- | --- |
| `period`, `previous` | DTO de hoy | eco del periodo y del de comparación (mismos días, justo antes) |
| `businessHoursApplied` | `bool` | al menos una espera del periodo actual es de una conexión con horario de atención, aunque siga pendiente (V-6, la regla de `summary`); con cero esperas es `false` |
| `anyReply`, `advisorReply` | `WaitTimeDto` | los dos relojes de § 3.1; no se suman entre sí |
| `….answered` | `int` | esperas respondidas |
| `….pending` | `int` | sin respuesta ni cierre, evaluado ahora |
| `….resolvedWithoutReply` | `int` | cerradas sin respuesta (D-4); sin tiempo |
| `….medianSeconds`, `p90Seconds`, `averageSeconds` | `long?` | sólo de las respondidas; `null` si no hay, nunca 0 |
| `….previous` | `ResponsePreviousDto` | los mismos tres del periodo anterior |
| `….buckets[]` | `{key, count}` | las cinco claves de hoy, completas y en orden |
| `series[].start` | `DateOnly` | primer día del bucket; serie completa, por la fecha local en que empieza la espera |
| `series[].advisorAnswered` | `int` | respondidas por un asesor; 0 si no hubo |
| `series[].advisorMedianSeconds`, `anyMedianSeconds` | `long?` | mediana de cada reloj |
| `advisors[].memberId`, `displayName` | `Guid?`, `string` | `null` = «Sin asignar», al final y sólo si tiene algo; «Miembro eliminado» como hoy |
| `advisors[].answered`, `medianSeconds`, `answeredUnder15mRatio` | `int`, `long?`, `double?` | lo que respondió ese miembro |
| `advisors[].pending`, `resolvedWithoutReply` | `int` | del asignado actual, en el reloj de asesor |

DTO nuevos en `Dtos`: `MessagingWaitsReportDto`, `WaitTimeDto`, `WaitPointDto`, `WaitAdvisorDto`. `advisors` ordena por `answered` desc. y
nombre. Los motivos de BFF van en su comentario: la mediana de un bucket no sale de las de sus días; `period` viaja para que la pantalla
no mezcle esta respuesta con un `summary` de otro rango.

### 4.3 Qué no cambia

`summary`: ni un campo, ni un valor, ni una consulta más. `MessagingReportSummaryDto` **no** gana `Waits`. Las dos cifras son distintas a
propósito y la pantalla las rotula: «primera respuesta de la conversación» y «cada vez que el cliente esperó».

### 4.4 Frontend

Frente a la versión anterior (bloque `waits` dentro de `summary`), la tarjeta `[frontend]` pide:

- una segunda petición con los mismos `params`, con su propio cargando, error y «Reintentar»: el reporte de hoy se pinta sin esperarla y su
  falla no lo tumba;
- desaparece el «campo opcional» de `summary`. Con un backend viejo la ruta da 404: la sección no se muestra;
- 422 `range_too_large` **propio**: hoy el texto dice «24 meses por mes» (`messaging-report-page.tsx`) y `clampRange` deja elegir 24
  (`messaging-report-range.ts`). Si se aprueba D-11, con más de 12 meses la pantalla no pide las esperas y lo explica;
- sigue igual lo de H-11: la condición de periodo vacío no puede ocultar esta sección. Ahora depende de otra respuesta;
- cancelar la petición vieja al cambiar de filtro: hoy `queryFn` no recibe `signal` (`use-messaging-report.ts`) y nada la aborta (§ 5.3).

### 4.5 Copiloto

Con `summary` intacto, `get_messaging_summary` no cambia y **no ve las esperas**. Recomendación y alternativa en D-13.

## 5. Consulta

### 5.1 Forma

Un método nuevo en `IMessagingReportSource`:
`WaitsAsync(tenantId, startUtc, endExclusiveUtc, channel, cancellationToken)`, ya hecho en el bloque 1. El handler nuevo lo llama **una vez** para `[inicio del anterior, fin del
actual)`, que son contiguos (`Handler:126-129`; igual que `ChannelsWithDataAsync`), y C# separa los periodos por el instante de inicio. Sigue
D-7 del 2026-10-28: SQL extrae, C# calcula horario y percentiles.

Forma resumida (`{{…}}` son los fragmentos de `Source`); el texto que corre es `MessagingReportSource.WaitsSql` (`b3b2ea336`), y manda sobre este:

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
LEFT JOIN LATERAL ( /* 4. antes de {1}: la última fila relevante, con t.is_in AND t.prev_in IS NULL en su WHERE */ ) before ON true
LEFT JOIN LATERAL ( /* 5. desde {2}: la primera R o C, con t.is_in AND t.end_at IS NULL en su WHERE */ ) after ON true
WHERE t.is_in AND before.is_in IS NOT TRUE     -- si ya venía esperando, la espera no es de esta ventana
```

El reloj «cualquiera» es el mismo par `h`/`t` sin `by_human`, unido con `UNION ALL` y una columna que dice el reloj. Reglas:

- `HumanAuthor` sale de partir `HumanReply` en `Reply` + autor, sin duplicar el texto: sigue habiendo una sola definición.
- Los `LATERAL` usan los mismos fragmentos y el mismo orden (4 en reversa), y filtran `tenant_id`. El 5 no necesita tope en «ahora».
- La fila que sale: reloj, conexión, asignado, inicio, fin, desenlace y autor. Sin texto ni teléfonos.
- `AutomaticOutbound` se evalúa una vez por saliente del barrido, gracias a `MATERIALIZED`.

### 5.2 Costo medido y filas en memoria

Detalle, distribución y advertencias en el [plan](../plans/2026-12-02-messaging-reporte-esperas.md). **Son datos sintéticos en el PC de
desarrollo, no producción.** Cada rango se midió con su periodo anterior:

| Empresa y rango | Mensajes en la ventana | Tiempo en caliente | Filas |
| --- | --- | --- | --- |
| 2,16 M de mensajes, 7 días | 58 236 | 2,4–2,5 s | no consta |
| 2,16 M de mensajes, 92 días | 409 307 | 5,7 s | 207 272 |
| 0,81 M de mensajes, 92 días | 151 980 | 2,9–3,0 s | no consta |
| 2,16 M de mensajes, 24 meses | 2 162 165 | 9,9–10,9 s | 1 097 583 |

Con los mismos datos, las dos llamadas a `LoadAsync` de `summary` sumaron 51 s (92 días) y 254–265 s (24 meses). Es un costo previo, ajeno a
esta rama, y merece su propia tarjeta.

`summary` sólo limita por buckets: 92 días, 53 semanas o 24 meses (`MessagingReportRange`, `Handler:37-58`). Sobre 250 000 sesiones escribe
un aviso, sin cortar. `WaitsAsync` materializa dos listas, la de EF (`WaitSql`) y la de `ReportWaitRow`. **Estimo, sin medir,** unos 240 B por
espera entre las dos: 50 MB con 92 días y 260 MB con 24 meses, por petición, en un pod con límite de 1 GiB y una sola réplica
(`k8s/prod-deployment.yaml`, `limits` y `replicas`). Las tres salidas se comparan en D-11.

### 5.3 Tiempo, cancelación y concurrencia hoy

Lo que se ve en el código:

- **Cancelación:** el token del endpoint llega al handler y a `ToListAsync` (`MessagingReportEndpoints.cs`, `Source.WaitsAsync`). Si el navegador
  corta, la consulta recibe la cancelación. Pero el frontend no aborta la petición vieja al cambiar un filtro (§ 4.4).
- **Tiempo:** Messaging registra `UseNpgsql` sin `CommandTimeout` (`MessagingInfrastructureExtensions.cs:26`). El valor por defecto de Npgsql es
  30 s, como anota `StartupLock.cs:112`; la cadena de conexión es un secreto y podría cambiarlo. No hay `AddRequestTimeouts`. El ingress
  espera 240 s (`k8s/prod-ingress.yaml:13-15`).
- **Si vence:** la excepción de Npgsql cae en el caso por defecto de `ApiExceptionHandler.cs:191-194`: **500 `server.unexpected`**, con log. No hay
  código propio para «tardó demasiado».
- **Concurrencia:** ninguna ruta de reportes lleva `RequireRateLimiting` y no hay `GlobalLimiter`; el único limitador de concurrencia es el del
  webhook (`Program.cs:171-184`). Varias personas pueden pedir a la vez el reporte más caro. El pod tiene límite de 1 CPU.

Con lo medido, las esperas caben en 30 s. Por los mismos números, cada `LoadAsync` de 24 meses (unos 127 s de media) no cabría: un rango que hoy
ya puede dar 500 en un tenant de ese tamaño. Lo infiero; no lo probé.

## 6. Decisiones

**Aprobadas el 2026-12-02:** D-1 a D-10 con su recomendación. El mismo día D-8 cambió a «ruta aparte», y con ella la forma de D-2.

**Aprobadas después, el mismo día:** el contrato de § 4 (ruta y respuesta), **D-11** (tope de meses), **D-13** (copiloto) y las técnicas D-7
(actualizada), D-12 y D-14, con su recomendación. Los textos automáticos de Soporte que cuentan como respuesta humana (M-1 de la revisión)
van en la tarjeta <https://trello.com/c/as2US1vM>, para los dos reportes.

- **D-1 (owner, de la tarjeta) ¿Qué abre una espera nueva?** *Recomiendo* el primer entrante después de una respuesta o un cierre, sin
  silencio mínimo. Un silencio mínimo borra lo que más importa: el cliente repregunta a los 3 minutos y espera 5 horas. Además agrega un
  umbral que nadie puede justificar y que cambia los números si se mueve. *Alternativa:* silencio mínimo (por ejemplo 30 min), que filtra
  los «gracias» a cambio de perder esas repreguntas.
- **D-2 (owner; actualizada) ¿Campo nuevo o cambiar `firstResponse`/`advisorResponse`?** Aprobado: no se tocan los de hoy. Con D-8 las esperas
  dejan de ser un bloque `waits` de `summary` y son la respuesta de su ruta. *Por qué:* cambiar los de hoy movería los números recién
  aprobados (DP-1 a DP-13) y mezclaría sesiones con esperas. *Alternativa descartada:* reemplazarlos.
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
- **D-7 (reabierta) Índice y JIT.** *Recomiendo* **no** migrar ni tocar JIT en esta entrega. *Por qué:* `jit=off` más el índice
  `(conversation_id, created_at)` bajan 92 días de 5,7 a 2,7 s, todavía sobre el umbral, y el índice no mejora 24 meses. Cuesta escrituras en la
  tabla que recibe cada mensaje; no encontré precedente de `CREATE INDEX CONCURRENTLY` en las migraciones, y uno normal bloquea la ingesta
  mientras se construye. En ruta aparte, esos segundos no frenan el reporte. *Alternativa:* primero `jit=off` sólo para esta consulta (sin
  migración: de unos 3 a 1,3 s en el tenant chico y de 5,7 a 4,1–4,7 s en el grande), que exige una transacción con `SET LOCAL`; el índice, sólo
  tras medir con datos reales.
- **D-8 (owner, decidida el 2026-12-02: «A: ruta aparte») ¿Siempre se calcula?** No: `summary` no la ejecuta. *Por qué:* 5,7 s para 92 días
  sobre un umbral de 1 s. *Alternativa descartada:* dentro de `summary`, sumando ese tiempo a la pantalla entera.
- **D-9 Reintento de un fallido (H-4).** *Recomiendo* dejarlo igual que en el bloque actual y crear tarjeta aparte: afecta también a
  `firstResponse`, `advisorResponse` y `attendedContacts`. *Alternativa:* usar `occurred_at` en los salientes, que contradice D-3 del 2026-10-28.
- **D-10 `channelsWithData`.** Aprobado no tocarlo. Vive sólo en `summary` y la ruta nueva no lo repite.
- **D-11 (owner, aprobada) Rangos largos.** *Recomiendo* un **tope propio: 92 días, 53 semanas o 12 meses**, con el código que ya existe
  (`messaging.report.range_too_large`). *Por qué:* sólo cambia el de meses, de 24 a 12; cubre el rango por defecto de la pantalla (12 meses,
  `messaging-report-range.ts`) y baja el peor caso a algo como la mitad de filas (unas 550 000 y 130 MB: proporción, no medición). No duplica
  lógica. Se aparta de «mismos límites que `summary`», y por eso decide el owner. Alternativas:
  - *sumar en la base:* gasta poca memoria, pero obliga a reescribir en SQL el horario de atención (franjas por día, excepciones, zona y horario por
    conexión; hoy `BusinessHoursClock`), con dos relojes que pueden divergir. Tampoco quita el barrido, que es el tiempo;
  - *dejarlo igual* (24 meses): sin cambio para el usuario, con 1,1 M de filas por petición y unos 260 MB estimados en un pod de 1 GiB.

  **Un código de error nuevo** sería decisión del owner; no lo recomiendo: cada ruta tiene su límite y la pantalla sabe a cuál llamó.
- **D-12 Tiempo de espera y concurrencia.** *Recomiendo* no agregar nada: heredar el límite de Npgsql y la cancelación de hoy. *Por qué:* lo medido
  cabe en 30 s, y un límite sólo aquí no protege de `summary`, que cuesta más con los mismos datos. *Alternativa:* limitar concurrencia o
  tiempo en **todos** los reportes, en otra tarjeta; un 429, 503 o 504 nuevo en estas rutas, y su código, serían decisión del owner.
- **D-13 (owner, aprobada) Copiloto.** *Recomiendo* que **no vea las esperas** en esta entrega. *Por qué:* nadie lo pidió; cada llamada gasta
  segundos del plazo total del trabajo, 120 s por defecto (`AiOptions.cs:147`, `ModelToolLoop.cs:95-104`); y un vencimiento de Npgsql no está entre
  las excepciones que `CopilotToolExecutor.cs:137-149` convierte en error de herramienta. *Alternativa:* una herramienta nueva sobre la misma consulta,
  con el permiso y el módulo de esta ruta; suma su prueba en `CopilotDirectoryToolsTests`, el nombre en `EvalSetValidator.cs` y el README.
- **D-14 Nombre de la ruta.** *Recomiendo* `reports/waits/summary` (§ 4.1). *Alternativa:* `reports/waits`, más corta, pero con la forma de un listado.

### Desviaciones del bloque 1 que tocan este spec

- **V-1** La condición de los `LATERAL` va en su `WHERE` y no en el `ON`. Corregido en § 5.1; mismo resultado.
- **V-2** Un evento `imported` **no cierra** una espera. Este spec no lo decía para el cierre; ahora sí (§ 3.1). Es regla de negocio, aunque hoy
  no cambia ningún número porque la importación no escribe eventos.
- **V-3** Los ayudantes de siembra de `MessagingReportApiTests` pasan a `internal`. No afecta el diseño.
- **V-4** La medición no deja prueba en el repo: la tarea 2 de § 7 queda cumplida con los números del plan.
- **V-5** El toque de la encuesta (D-6) se reconoce con `COALESCE((SELECT true … LIMIT 1), false)` y no con `EXISTS`, cuyo plan leería
  `messages` entera. Mismo resultado.

## 7. Bloques, pruebas, riesgos y despliegue

Dos bloques, un implementador cada uno, un commit por tarea. RED antes de GREEN; el RED de compilación se prueba con el build, sin
contenedores. Integración filtrada por el nombre de cada prueba; el gate lo corre quien cierra la rama.

### Bloque 1 — extracción (hecho: `2316a699a`, `b3b2ea336`)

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

### Bloque 2 — agregación y ruta propia

3. DTO y agregación de esperas, sin tocar `MessagingReportSummaryDto` ni el resultado de `MessagingReportAggregator.Build`. RED: build.
   Unitarias en `MessagingWaitsAggregatorTests` (nueva):
   - `WaitsCarryCountsPercentilesAverageAndBuckets` (el agregado de § 3.3)
   - `WaitTimesAreNullWithoutAnswers`
   - `WaitsCountOnlyBusinessHoursWhenTheConnectionHasASchedule` (X-12)
   - `TheWaitSeriesIsZeroFilledByTheLocalDayOfTheStart` (día, semana y mes)
   - `WaitAdvisorsCreditWhoAnsweredAndChargeTheCurrentAssignee` (X-7, X-8, «Sin asignar», «Miembro eliminado»)
4. Consulta, validador, handler, ruta y su registro en `QepServiceCollectionExtensions` (como `:2256`). Una llamada a `WaitsAsync`, separación de
   periodos por `StartedAt`, nombres de miembros y aviso de 250 000 filas. Unitarias: `TheWaitsRangeIsLimitedPerGrouping` (D-11), con el tope de
   `summary` intacto. Integración en `MessagingReportWaitsApiTests` (nueva): `TheWaitsReportCarriesTheSpecNumbers` (§ 4.2 por HTTP),
   `WithoutThePermissionOrTheModuleItIsForbidden`, `BadFiltersAndLongRangesAreUnprocessable`, `TheWaitsReportDoesNotLeakAcrossTenants`.
   `MessagingReportApiTests.TheScenarioProducesTheSpecNumbers` pasa **sin editarla**.
5. Comentarios de `MessagingReportSource` y de `MessagingErrorCodes.ReportRangeTooLarge` (hoy dice sólo 92/53/24), y la regla del orden de H-3 en
   `.claude/rules/messaging.md`. El copiloto no se toca si se aprueba D-13.

Al mergear: fila de `docs/estado.md`, registro y tarjeta `[frontend]` con el contrato final.

### Riesgos

- **Rendimiento en producción desconocido:** lo medido es sintético (§ 5.2). La ruta aparte aísla la pantalla, **no la base ni el pod**: comparte
  CPU, memoria y conexiones con la ingesta. Después de desplegar, se mira el tiempo de la ruta en un tenant real.
- **Cifras que no cuadran a simple vista** con `firstResponse`: se explica en la pantalla, no se fuerza la suma.
- **Los «gracias» sin resolver** quedan como `pending` hasta que alguien resuelva: en un tenant que nunca resuelve, ese número crece. Es dato
  cierto según D-1, pero hay que mostrarlo con cuidado.
- **`details->>'type'` se lee por nombre**: renombrar el tipo de evento compila y deja la consulta sin cierres. Las pruebas siembran `Resolved`
  con el serializador real, como `MessagingReportApiTests.ResolvedAsync`.

### Despliegue

Aditivo: una ruta nueva, sin migración, sin configuración y sin datos que rellenar. Durante el rollout los pods viejos responden 404 en ella, y el
frontend lo tolera. Backend primero, pantalla después. Reversa: volver a la imagen anterior; `summary` no se entera.

## 8. Qué verifiqué y qué supongo

- **Leído en el código:** § 2 en `d21a60aa0`; `WaitsSql`, `WaitsAsync`, las rutas de reportes, los limitadores, el manejo de errores, los manifiestos
  de `k8s/` y el ejecutor del copiloto en `b3b2ea336`; la pantalla en `qep-frontend` `develop` (`23606c35`), sólo lectura.
- **Tomado del plan, sin repetirlo:** todos los tiempos y las cantidades de filas de § 5.2.
- **Calculado a mano:** los números de § 3.3 y § 4.2.
- **Supuesto:** los bytes por fila, la memoria y las 550 000 filas de 12 meses; que producción usa los 30 s de Npgsql (no vi la cadena de conexión) y
  los manifiestos del repo tal cual; que el vencimiento sale como 500 (leído en el mapeo, no probado); que un cierre sin evento sólo viene de la
  coexistencia; que los «gracias» son frecuentes.
