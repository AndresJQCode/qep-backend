# Reporte de mensajería: tiempo de respuesta y usuarios atendidos — diseño

Fecha: 2026-12-02. Tarjeta: <https://trello.com/c/9TlxaHPo>. Rama: `feature/reporteria-mensajeria` (desde `develop`
`37946aadf`). Repo: `qep-backend` (módulo Messaging). Cambia el contrato de `GET …/messaging/reports/summary` (campos nuevos), así
que **pide aprobación del owner** antes de implementar. Lo que necesite la pantalla va en una tarjeta `[frontend]` aparte.

Base: el spec [2026-10-28 reporte de mensajería](2026-10-28-reporte-de-mensajeria-design.md) (sesiones, reloj de horario de
atención, contrato vigente). Este documento no lo reescribe: dice qué hay hoy, qué no es exacto y qué se agrega.

## Pedido literal del owner

> «Necesito que revises la api /api/v1/tenants/01a18354-50ef-734f-bd98-6c70470264bb/messaging/reports/summary?from=2026-11-17&to=2026-11-30&groupBy=day y el response debe cumplir con lo siguiente:
>  - mostrar tiempo en que se tardan en responder las conversaciones.
> - usuarios atendidos hoy, últimos 7 días, 30, este mes,
> muy importante que la información sea exacta»

## Estado actual (verificado en el código)

### Ruta, parámetros y permiso

- `GET /api/v1/tenants/{tenantId:guid}/messaging/reports/summary` (`Modules.Messaging.Api/MessagingReportEndpoints.cs:20-29`).
  Política `messaging.conversation.read`; el handler revalida tenant, permiso y módulo `messaging`
  (`GetMessagingReportSummary.cs:104`, `MessagingAuthorization.EnsureAsync`) → 403 `authorization.denied` /
  `tenancy.module_not_enabled`.
- Parámetros (`GetMessagingReportSummary.cs:14-33`), todos texto o `DateOnly` para que un valor malo sea 422 `validation.failed`
  con el mapa `errors`:
  - `from`, `to`: `yyyy-MM-dd`, obligatorios, `from ≤ to`. Son **días locales del tenant, inclusivos**.
  - `groupBy`: `day | week | month` (sin distinguir mayúsculas). Semana ISO, empieza el lunes (`MessagingReportAggregator.cs:112`).
  - `channel`: `WhatsApp | Instagram`, opcional (ausente = ambos).
  - Topes (`GetMessagingReportSummary.cs:36-57`, `:110-115`): día ≤ 92 días, semana ≤ 53, mes ≤ 24 → 422
    `messaging.report.range_too_large` (código de dominio, sin `errors`).
- **No existe** la validación «`to` ≤ hoy del tenant» que pedía el spec 2026-10-28 (línea 226): el validador
  (`GetMessagingReportSummary.cs:20-33`) no la tiene. Ver defecto E-6.

### Zona horaria y límites

- La zona es la del tenant: `ITenantClock.GetAsync` → `TenantCalendar` (`GetMessagingReportSummary.cs:118`).
- La ventana es `[StartOfDayUtc(from), StartOfDayUtc(to + 1))` en UTC (`GetMessagingReportSummary.cs:151-152`,
  `Modules.Tenancy.Application/TenantCalendar.cs:37-61`): «hasta el 30» incluye todo el 30 local. Todas las consultas filtran
  `created_at >= start AND created_at < end` (`MessagingReportSource.cs:49,55,63,116,123`).
- Los buckets de la serie se calculan convirtiendo el instante a fecha local (`MessagingReportAggregator.cs:130-131,146-153`).
- El periodo anterior tiene los mismos días, justo antes (`GetMessagingReportSummary.cs:121-123`): para el pedido del owner
  (17–30 nov) es 3–16 nov.
- Lo amarra `MessagingReportApiTests.TheScenarioProducesTheSpecNumbers` con dos conversaciones a ambos lados de la medianoche de
  Bogotá (04:59Z y 05:00Z, `MessagingReportApiTests.cs:192-196`). **No encontré error de zona ni de límites.**

### Forma de la respuesta

`MessagingReportSummaryDto` (`MessagingReportDtos.cs:90-100`):

| Campo | Qué es |
| --- | --- |
| `period` `{from, to, groupBy, timeZone}` | eco del periodo, `groupBy` en minúscula, `timeZone` = id del huso |
| `previous` `{from, to}` | periodo de comparación |
| `businessHoursApplied` | `true` si al menos una sesión medible usó un horario |
| `totals.current/previous` | `conversations`, `newContacts`, `returningContacts`, `newContactsByChannel {whatsApp, instagram}` |
| `series[]` | `{start, conversations, newContacts}`, rellenada con ceros, en orden |
| `firstResponse`, `advisorResponse` | `ResponseTimeDto`: `answeredSessions`, `unansweredSessions`, `medianSeconds?`, `p90Seconds?`, `previous {medianSeconds?, p90Seconds?}`, `buckets[5]` (`lt5m`, `5to15m`, `15to60m`, `1to4h`, `gt4h`) |
| `advisors[]` | por miembro: `sessionsAttended`, `medianAdvisorResponseSeconds?`, `answeredUnder15mRatio?`, `unansweredAssigned`; «Sin asignar» al final |
| `channelsWithData[]` | `"WhatsApp"`, `"Instagram"` con datos en el periodo actual o el anterior |
| `chatbots[]` | resoluciones por chatbot y canal |

No hay paginación: todo sale de una sola respuesta. Los percentiles son nearest-rank (`MessagingReportAggregator.cs:255-265`).

### Cómo se calcula cada número

SQL de extracción en `Modules.Messaging.Infrastructure/Persistence/MessagingReportSource.cs`, aritmética en
`MessagingReportAggregator.cs`.

- **Sesión** (`MessagingReportSource.cs:46-78`): arranca en
  1. `conversations.created_at`, si la conversación no es `imported` ni `started_by_echo` (`:47-49`);
  2. cada evento `Reopened` (`direction = 3, kind = 13, details->>'type' = 'Reopened'`) (`:51-55`);
  3. el primer entrante en vivo de una conversación importada, si no la arrancó antes un `Reopened` (`:57-67`).

  Termina en el siguiente `Reopened` de la conversación (`:69-76`).
- **`totals.conversations`** = número de **sesiones**, no de conversaciones distintas (`MessagingReportAggregator.cs:143`). La
  serie cuenta sesiones por la fecha local de su arranque (`:148`).
- **Entrante de arranque** (`:84-88`): el primer `direction = 1`, no importado, dentro de la sesión. Sin él la sesión cuenta como
  conversación pero no tiene reloj (S3, `MessagingReportAggregator.cs:169-173`).
- **Primera respuesta** (`:89-95`): el primer `direction = 2` posterior al entrante de arranque y dentro de la sesión, con
  `status <> 4` (no fallido), no importado, `sent_by_kind <> 4` (no clave de API) y que no sea de campaña
  (`campaign_recipients.message_id`). **Incluye** chatbot (`2`), agente de IA (`3`) y ecos sin autor.
- **Primera respuesta de un asesor** (`:96-103`): lo mismo con `sent_by_kind = 1 AND sent_by_member_id IS NOT NULL`. Excluye ecos,
  bot e IA. Incluye cualquier saliente con autor miembro, plantillas incluidas (S5).
- Los mensajes se leen hasta **ahora**, sin tope en `to` (S8): una sesión del 30 respondida el 1.º cuenta con su tiempo real.
- **Tiempo**: segundos de horario de atención entre el entrante y la respuesta, con el horario de la conexión (asignación →
  predeterminado → ninguno = de corrido) (`MessagingReportAggregator.cs:175-190`, `GetMessagingReportSummary.cs:155-164`,
  `Modules.Messaging.Domain/BusinessHoursClock.cs:9`). Se aplica el horario **de hoy** también al pasado.
- **Sin responder**: sesión con entrante de arranque y sin respuesta que cuente dentro de la sesión, evaluado ahora
  (`MessagingReportAggregator.cs:182-185,201-212`).
- **Contacto nuevo** (`MessagingReportSource.cs:111-125`): conversación con al menos un entrante en vivo en el periodo y cuyo
  primer entrante de toda la historia (importado con `occurred_at`) cae en el periodo. **Recurrente**: conversación con sesión en
  el periodo cuyo primer entrante es anterior (`MessagingReportAggregator.cs:135-139`).
- **Asesor**: se acredita al autor de la primera respuesta de asesor; las no respondidas van al asignado **actual**
  (`MessagingReportAggregator.cs:187-212`).
- **Notas internas**: no existen como mensajes de `messaging.messages` (el enum `MessageKind` no tiene ese tipo,
  `MessageEnums.cs:39-59`), así que no entran.

### ¿Ya existe el «tiempo de respuesta»?

**Sí.** `firstResponse` y `advisorResponse` traen mediana, p90, buckets, respondidas y sin responder, con comparación de
mediana y p90, y `advisors[]` trae la mediana por asesor. No hay **promedio** ni tiempo por bucket de `groupBy`. No encontré otra
tabla ni otro reporte del módulo que mida tiempos de respuesta (Support tiene su propio `/reports/summary` de tickets, que no es
esto).

### Qué pinta hoy el frontend

`qep-frontend` en `develop` (`cb936921`), sólo lectura. Consume el endpoint en `src/features/reports/services/messaging-report.api.ts`
y lo pinta `src/features/reports/pages/messaging-report-page.tsx`:

- Fichas: «Conversaciones» (`totals.conversations`), «Contactos nuevos» (+ recurrentes), **«Mediana de primera respuesta»
  (`firstResponse.medianSeconds`)** y «Sin responder» (`firstResponse.unansweredSessions`) (`messaging-report-page.tsx:253-285`).
- Bloque de tiempos con selector «Cualquier respuesta» / «solo asesor», mediana, percentil 90, sin respuesta y buckets
  (`:246`, `:429-480`); tabla de asesores; chatbots; nota de horario de atención (`:408`).
- **No** hay usuarios atendidos ni promedio.

## Defectos de exactitud encontrados

Cada uno con su evidencia. Los marcados «decisión» son reglas del spec 2026-10-28 que hoy dan un número que no dice lo que
parece; los demás son huecos que el spec no previó.

- **E-1 La ficha principal de tiempo mezcla bot, IA y ecos con las personas.** La ficha «Mediana de primera respuesta» lee
  `firstResponse` (`messaging-report-page.tsx:278-280`), que cuenta chatbot e IA (`MessagingReportSource.cs:89-95`: sólo excluye
  `sent_by_kind = 4`). En un tenant con bot que saluda al instante, la mediana es la del bot (segundos) aunque los asesores
  tarden horas. El dato está bien calculado; lo que engaña es cuál se muestra como titular. Es del frontend, pero lo decide el
  owner (DP-1).
- **E-2 Los envíos automáticos con autor miembro cuentan como respuesta de asesor.** Todo saliente necesita un autor
  (`OutboundMessages.cs:137-151`) y varios envíos que no hace una persona en ese momento lo llevan como miembro:
  - el núcleo `PlainTemplateOutbound` (`PlainTemplateOutbound.cs:84-86`, `send.SentByMemberId`), que usan el cobro
    (`BillingTemplateOutbound`), el aviso de invitación de Mayorista y el recordatorio de cita (`PlainTemplateOutbound.cs:31-33`;
    `.claude/rules/messaging.md`, entrada del recordatorio: «La fila de `messages` exige un autor y la elige la Agenda»);
  - el mensaje programado, que sale cuando toca con el autor que lo programó (`ScheduledMessageExecutor.cs:116-118`).

  El filtro de asesor sólo mira `sent_by_kind = 1 AND sent_by_member_id IS NOT NULL` y excluye campañas
  (`MessagingReportSource.cs:96-103`). Si uno de estos cae después del entrante de la sesión, la cierra como «atendida por un
  asesor» con el tiempo del envío automático. Por verificar en el plan, con el mismo criterio: aviso de tarea
  (`TaskNoticeOutbound`), cumpleaños de RRHH (`HrBirthdayNoticeOutbound`) y la factura de Siigo
  (`InvoiceWhatsAppDelivery`, que puede dispararse sin una persona). El mensaje no guarda el tipo de plantilla, pero hay
  precedente para deducirlo: `InboundIngestion` casa `details->'template'->>'name'/'language'` con la fila de
  `messaging.message_templates` y su `kind` (`InboundIngestion.cs`, `IsSupportSurveyTapAsync`, ~286-290).
- **E-3 (decisión) Las campañas y los avisos automáticos inflan «Conversaciones».** La campaña abre la conversación si no existe
  (`CampaignDispatchStore.cs:299`, `opener.OpenAsync`) y lo mismo los avisos (`PlainTemplateOutbound.cs:79`, `OpenByPhoneAsync`).
  Esa conversación nace en vivo, no importada ni por eco (`ConversationOpener.cs:45-57,135-137`), así que su creación es una
  sesión (`MessagingReportSource.cs:47-49`). Una campaña a 2 000 números suma 2 000 «conversaciones» ese día, sin que nadie haya
  escrito. Es la regla S3 del spec 2026-10-28 y la prueba la fija (conversación D de `MessagingReportApiTests.cs:187-190`, que
  cuenta en `conversations = 7`, `:219`). Pensada para «un asesor abre la conversación», alcanza también a envíos masivos.
- **E-4 Una conversación que sigue abierta no vuelve a contar.** Sólo hay sesión nueva al crear la conversación o al reabrir una
  `Resolved`: la ingesta escribe `Reopened` únicamente si el estado anterior era `Resolved` (`InboundIngestion.cs:177,202-206`). No
  existe cierre automático por inactividad en Messaging (no hay nada parecido en `Modules/Messaging`, `Modules/Automations` ni
  `Bootstrapper`; el único auto-cierre es el de tickets de Soporte, `SupportAutoCloseFeed.cs`). Consecuencias: un cliente que
  escribe del 17 al 30 en una conversación abierta desde el 10 **no aparece** en el periodo, y de una conversación larga sólo se
  mide la espera del primer entrante. Por eso «usuarios atendidos» no puede construirse sobre sesiones (ver propuesta B).
- **E-5 (decisión) Una reacción del contacto arranca el reloj.** La reacción entra como mensaje `direction = 1`, `kind = 9`
  (`WebhookPayload.cs:120`, `WebhookPayloadParser.cs:212`; Instagram en `InstagramWebhookPayloadParser.cs:117-119`). En una
  conversación resuelta reabre (`InboundIngestion.cs:202`) y queda como entrante de arranque de una sesión que nadie «responde»:
  suma a `unansweredSessions` un 👍 a un «gracias». Lo mismo, en menor medida, el toque de un botón de la encuesta de Soporte.
- **E-6 El spec dice que `to` futuro es 422 y el código lo acepta.** `GetMessagingReportSummary.cs:20-33` no lo valida. No cambia
  ningún conteo (los días futuros salen en cero), pero el documento está mal: gana el código y se corrige el spec 2026-10-28, salvo
  que el owner quiera el 422 (DP-7).
- **E-7 (decisión) Lo que el negocio contesta desde la app del teléfono no cuenta como asesor.** El eco de coexistencia de WhatsApp
  (`CoexistenceIngestion.cs:85-86`) y el de Instagram (`InboundIngestion.cs:60-62`) se insertan sin `sent_by_kind` (queda el `1` por
  defecto, `MessageRecord.cs:25`) y sin `sent_by_member_id`: cuentan como primera respuesta y nunca como asesor (S6). Un tenant que
  atiende desde la app de WhatsApp Business ve «sin responder por un asesor» lo que una persona sí respondió. Tampoco se puede
  separar de los mensajes automáticos de la app (bienvenida, ausencia), que llegan igual como eco.

Revisé además, sin encontrar error: doble conteo de sesiones por eco + `Reopened` (lo evita `started_by_echo`, amarrado por
`CoexistenceReportTests`), importados (no son entrante ni respuesta; amarrado por `CoexistenceReportTests`), fallidos y campañas
excluidos, aislamiento por tenant en cada consulta, filtro de canal, y paginación (no hay).

## Propuesta

Todo dentro de la misma respuesta de `/messaging/reports/summary`, porque el owner lo pidió ahí y la pantalla ya hace esa sola
llamada. Campos **nuevos**; ninguno se quita ni cambia de tipo, así que el frontend actual sigue funcionando.

### A. Tiempo de respuesta de las conversaciones

Definiciones (las de hoy, más las correcciones de E-2 y E-5, sujetas a DP-2 y DP-4):

- **Entrante que espera respuesta**: el entrante de arranque de la sesión (S2), en vivo, **no** reacción (`kind <> 9`, DP-4).
- **Respuesta humana**: saliente con `sent_by_kind = 1`, `sent_by_member_id IS NOT NULL`, no fallido, no importado, no de campaña
  y **no de una plantilla automática** (DP-2: se excluye por el `kind` de la fila de `message_templates` que casa con su
  `details.template`, y los programados por `scheduled_messages`). La plantilla de cotización que manda un asesor sigue contando
  (S5).
- **Primera respuesta** (cualquiera): lo anterior más chatbot, agente de IA y eco (como hoy).
- **Horario**: igual que hoy, segundos de horario de atención con el horario actual de la conexión (DP-5).
- **Estadístico**: se conservan mediana y p90 (nearest-rank) y se agrega el **promedio** (DP-3), redondeado al segundo. El
  promedio se rompe con una sola conversación olvidada; por eso viaja junto a la mediana y no la reemplaza.

Campos nuevos:

```jsonc
"firstResponse": {
  // …los de hoy…
  "averageSeconds": 95,                    // long?, null sin sesiones respondidas (nunca 0)
  "previous": { "medianSeconds": 300, "p90Seconds": 3100, "averageSeconds": 410 }  // averageSeconds: long?
},
"advisorResponse": { /* misma forma */ },
"series": [
  {
    "start": "2026-11-17", "conversations": 80, "newContacts": 31,
    // nuevos, por bucket de groupBy, según la fecha local del entrante de arranque:
    "advisorAnsweredSessions": 52,         // int, 0 si no hubo
    "advisorMedianSeconds": 420,           // long?, null si advisorAnsweredSessions = 0
    "firstMedianSeconds": 60               // long?, null si no hubo respondidas
  }
]
```

Motivos para el DTO (BFF): la mediana por bucket no se puede sacar de las medianas de cada día, así que la calcula el servidor;
`null` y no `0` para «sin datos», como el resto del reporte; el bucket sigue la fecha del entrante y no la de la respuesta, para que
una conversación del 30 respondida el 1.º quede en el 30.

Fuera de alcance (DP-6): medir **cada** espera dentro de una conversación abierta (no sólo la primera de la sesión). Es la métrica
que corrige E-4 para tiempos, pero cambia la definición de todo el bloque; se propone como tarjeta aparte si el owner la quiere.

### B. Usuarios atendidos: hoy, últimos 7 días, últimos 30 días y este mes

Definición recomendada (DP-8 a DP-11):

- **Usuario** = la conversación (contacto en una conexión: BSUID en WhatsApp, IGSID en Instagram). Es la llave exacta que tiene
  Messaging (`.claude/rules/messaging.md`: «La clave de una conversación es el BSUID»); `customer_id` es nulo en contactos sin ficha
  (`MessagingDbContext.cs:382-383`, índice con `customer_id IS NOT NULL`) y fusionar por cliente sumaría reglas de Customers.
- **Atendido en una ventana** = tuvo **al menos una respuesta humana** (definición de A) con `created_at` dentro de la ventana.
  Se cuenta por mensajes y no por sesiones, para no perder a quien escribe en una conversación que sigue abierta (E-4). Un usuario
  con diez respuestas en la ventana cuenta una vez.
- **Ventanas**, en días locales del tenant y anclados en **hoy** del tenant (`TenantCalendar.Today`), con fin exclusivo en
  `StartOfDayUtc(hoy + 1)`:
  - `Today`: hoy.
  - `Last7Days`: hoy y los 6 días anteriores.
  - `Last30Days`: hoy y los 29 días anteriores.
  - `ThisMonth`: del 1.º del mes en curso a hoy.
- **Independientes de `from`/`to` y de `groupBy`**: el owner pidió ventanas fijas respecto de hoy, y la pantalla las muestra igual
  sea cual sea el rango elegido. **Sí respetan `channel`** (DP-10), como todos los demás números de la respuesta.

```jsonc
"attendedContacts": [
  // siempre las cuatro, en este orden, incluso en 0 (colección de tamaño fijo)
  { "window": "Today",      "from": "2026-12-02", "to": "2026-12-02", "contacts": 12 },
  { "window": "Last7Days",  "from": "2026-11-26", "to": "2026-12-02", "contacts": 80 },
  { "window": "Last30Days", "from": "2026-11-03", "to": "2026-12-02", "contacts": 301 },
  { "window": "ThisMonth",  "from": "2026-12-01", "to": "2026-12-02", "contacts": 20 }
]
```

DTO: `MessagingAttendedContactsDto(string Window, DateOnly From, DateOnly To, int Contacts)`, lista en
`MessagingReportSummaryDto.AttendedContacts`. Motivos que van en el comentario del DTO: las cuatro viajan siempre (una que falta
obligaría a la pantalla a conocer las ventanas); `window` va por nombre porque el texto («Hoy», «Últimos 7 días») es del frontend;
`from`/`to` vienen calculados para que la pantalla no haga calendario ni zona horaria; los conteos no se suman entre sí (un usuario
está en varias ventanas).

Cálculo: una sola consulta SQL nueva en `IMessagingReportSource` (p. ej. `AttendedContactsAsync(tenantId, windows, channel)`), con
`count(DISTINCT m.conversation_id) FILTER (WHERE m.created_at >= …)` por ventana, sobre `messaging.messages` desde
`min(inicio de Last30Days, inicio de ThisMonth)` (el día 31 el mes empieza antes que los 30 días), con los mismos filtros de la
respuesta humana que el tiempo de asesor (una sola definición, en un solo lugar del SQL). Entra por `IX_messages_tenant_created`.

### Pruebas que lo amarran

TDD: RED (compilación del DTO nuevo, sin contenedores) antes de GREEN.

Unitarias (`Modules.Messaging.UnitTests/MessagingReportAggregatorTests.cs`):

- promedio redondeado y `null` sin datos, actual y anterior;
- serie: `advisorMedianSeconds`, `advisorAnsweredSessions` y `firstMedianSeconds` por bucket de día, semana y mes; bucket por la
  fecha local del entrante, también cuando la respuesta cae al día siguiente;
- ventanas de `attendedContacts`: fechas para hoy = 2026-12-02, para un 31 (mes antes que los 30 días) y para un 1.º del mes.

Integración contra Postgres (`MessagingReportApiTests`, host propio con `WithTestClock` como `TheScenarioProducesTheSpecNumbers`):

- **medianoche del tenant**: respuestas humanas a las 04:59Z y 05:00Z del mismo día UTC → una cuenta en `Today` y otra no; la de
  ayer sí cuenta en `Last7Days`;
- **importado**: una respuesta de miembro importada (`imported = true`) dentro de la ventana no cuenta como atendido ni como
  respuesta;
- **bot e IA**: una conversación respondida sólo por el chatbot (`sent_by_kind = 2`) y otra sólo por IA (`3`) no cuentan como
  atendidas ni en `advisorResponse`, y sí en `firstResponse`;
- **automáticos** (según DP-2): un cobro o recordatorio de cita con autor miembro y un programado después del entrante no son
  respuesta de asesor ni atención;
- **campaña, fallido y clave de API**: no cuentan como atención;
- **conversación abierta desde antes**: respuesta humana en la ventana sobre una conversación creada hace 40 días y nunca resuelta
  → cuenta en `Today` (prueba E-4);
- **un usuario, muchas respuestas** → 1; **un usuario en WhatsApp e Instagram** → 2 (según DP-8);
- **reacción** (según DP-4): una reacción en una conversación resuelta no suma a `unansweredSessions`;
- **canal** y **aislamiento por tenant** para `attendedContacts`;
- las cuatro ventanas presentes con 0 en un tenant sin datos.

## Decisiones pendientes del owner

Cada una con mi recomendación. Nada se implementa sin respuesta.

- **DP-1 Titular de tiempo (E-1).** ¿La ficha principal muestra la respuesta de un asesor o la primera respuesta (bot incluido)?
  *Recomiendo* asesor como titular y dejar «cualquier respuesta» en el selector que ya existe. Es un cambio del frontend.
- **DP-2 Envíos automáticos con autor miembro (E-2).** ¿Se excluyen de «respuesta de asesor» y de «atendido» el cobro, el aviso de
  Mayorista, el recordatorio de cita, el aviso de tarea, el cumpleaños, la factura de Siigo y los mensajes programados? *Recomiendo*
  excluirlos todos menos la plantilla de cotización que manda el asesor (S5), y confirmar la factura en el plan.
- **DP-3 Promedio.** ¿Se agrega `averageSeconds` junto a mediana y p90? *Recomiendo* sí, pero mostrar la mediana como titular: el
  promedio lo dispara una sola conversación de días.
- **DP-4 Reacciones (E-5).** ¿Una reacción del contacto deja de arrancar el reloj de respuesta? *Recomiendo* sí: un 👍 no espera
  respuesta. La sesión sigue contando como conversación.
- **DP-5 Horario de atención.** ¿El tiempo sigue contando sólo horas de atención (hoy) o de corrido? *Recomiendo* dejarlo como está
  (decisión D-6 del 2026-10-28); la pantalla ya lo explica en la nota.
- **DP-6 Esperas dentro de una conversación abierta (E-4).** ¿Se mide cada espera del cliente y no sólo la primera de la sesión?
  *Recomiendo* tarjeta aparte: cambia la definición de todo el bloque y su costo de consulta.
- **DP-7 `to` en el futuro (E-6).** ¿422 o se acepta? *Recomiendo* aceptarlo (como hoy) y corregir el spec 2026-10-28.
- **DP-8 Qué es un «usuario».** ¿La conversación (contacto por conexión y canal) o el cliente (`customer_id`, con la conversación
  como respaldo cuando no hay ficha)? *Recomiendo* la conversación: es exacta y no depende de fusiones de Customers. Con cliente,
  quien escribe por WhatsApp e Instagram contaría uno.
- **DP-9 Qué es «atendido».** ¿Al menos una respuesta humana en la ventana, cualquier respuesta (bot incluido), o simplemente
  «escribió»? *Recomiendo* respuesta humana; si el owner también quiere «escribieron», se agrega como segundo número en cada
  ventana (`contactsWhoWrote`).
- **DP-10 Filtro de canal en las ventanas.** *Recomiendo* que lo respeten, como el resto de la respuesta.
- **DP-11 Ecos de la app del teléfono (E-7).** ¿Cuenta como «atendido» lo que el negocio responde desde WhatsApp Business o
  Instagram? *Recomiendo* no por ahora: el eco no distingue a una persona de la bienvenida o la ausencia automáticas de la app.
  Si el owner sabe que su equipo atiende desde el teléfono, es la decisión contraria y hay que decirlo en la pantalla.
- **DP-12 Campañas y avisos en «Conversaciones» (E-3).** ¿Una conversación que abrió una campaña o un aviso automático cuenta
  como conversación antes de que el contacto escriba? *Recomiendo* que no: que cuente sólo la que abre un asesor a mano (S3), y que
  la de campaña o aviso empiece a contar con el primer entrante, como la importada.
- **DP-13 Etiqueta «Conversaciones».** Hoy cuenta sesiones (una conversación reabierta tres veces suma tres). *Recomiendo* mantener
  el número y aclarar en la pantalla «conversaciones (incluye reaperturas)», en lugar de cambiar la definición.
