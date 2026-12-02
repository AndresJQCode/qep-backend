# Reporte de mensajería: tiempo de respuesta y usuarios atendidos — plan

Spec: [2026-12-02-reporteria-mensajeria-design.md](../specs/2026-12-02-reporteria-mensajeria-design.md), aprobado por el owner el
2026-12-01 con las recomendaciones DP-1..DP-13. Este plan cubre sólo el backend: DP-1 y DP-13 son del frontend, DP-6 queda para
una tarjeta aparte y DP-5 no cambia nada. Rama `feature/reporteria-mensajeria`. Un bloque, un implementador, un commit por tarea.

Reglas: RED antes de GREEN (un RED de compilación se prueba con el build, sin contenedores); integración filtrada por el nombre de
cada prueba; nunca la clase completa ni el gate.

## Tarea 1 — promedio y serie con tiempos (spec § A)

- `ResponseTimeDto.AverageSeconds` y `ResponsePreviousDto.AverageSeconds` (`long?`, redondeado al segundo, `null` sin respondidas).
- `MessagingReportPointDto` suma `AdvisorAnsweredSessions` (`int`), `AdvisorMedianSeconds` y `FirstMedianSeconds` (`long?`), por bucket
  de la fecha local del entrante de arranque.
- RED (build): `MessagingReportAggregatorTests.TheAverageIsRoundedToTheSecondAndNullWithoutAnswers`,
  `TheSeriesCarriesTheResponseMediansByTheLocalDayOfTheStartInbound`, `TheSeriesResponseMediansFollowWeeksAndMonths`.

## Tarea 2 — «respuesta humana» (DP-2, DP-4, DP-11)

- SQL de `MessagingReportSource`: una sola definición de respuesta (`Reply`) y de respuesta humana (`HumanReply`). Fuera: fallidos,
  importados, campañas, clave de API, mensajes programados (`scheduled_messages.sent_message_id`) y plantillas automáticas por el
  `kind` de `message_templates` que casa con `details.template` (`BillingReminder`, `BillingOverdue`, `WholesaleInvitationNotice`,
  `Invoice`, `AppointmentReminder`, `TaskNotice`, `HrBirthdayNotice`). La cotización y cualquier otra plantilla de un miembro siguen
  contando (S5). El eco sigue fuera de «asesor» (DP-11).
- Una reacción (`kind = 9`) no es entrante de arranque (DP-4).
- RED (integración): `MessagingReportApiTests.AutomaticTemplatesAndScheduledSendsAreNotResponses`,
  `AReactionDoesNotStartTheResponseClock`.

## Tarea 3 — campañas y avisos en «Conversaciones» (DP-12) y DP-7

- Una conversación cuyo primer mensaje (entrante o saliente) es una campaña o una plantilla automática no arranca sesión al
  crearse: la arranca su primer entrante, como la importada. Igual en `ChannelsWithDataAsync`.
- `TheScenarioProducesTheSpecNumbers`: la conversación D deja de contar (7 → 6 conversaciones).
- Spec 2026-10-28: S3 y D-13 dicen la regla nueva; la validación «`to` ≤ hoy» se quita (DP-7: el código gana).
- RED (integración): `ACampaignOrNoticeConversationCountsFromTheContactsFirstInbound`.

## Tarea 4 — usuarios atendidos (spec § B, DP-8..DP-10)

- `MessagingAttendedContactsDto(Window, From, To, Contacts)` y `MessagingReportSummaryDto.AttendedContacts`: siempre `Today`,
  `Last7Days`, `Last30Days`, `ThisMonth`, en ese orden, ancladas en el hoy del tenant, independientes de `from`/`to`/`groupBy`, con el
  filtro de canal.
- `IMessagingReportSource.AttendedContactsAsync`: una consulta con `count(DISTINCT conversation_id) FILTER (…)` sobre las respuestas
  humanas de la Tarea 2.
- RED (build y unitarias): `MessagingAttendedWindowsTests.TheWindowsAreAnchoredOnTheTenantToday` (2026-12-02, un 31 y un 1.º).
- RED (integración): `AttendedContactsCountConversationsWithAHumanReplyInEachWindow` (medianoche 04:59Z/05:00Z, importado, bot, IA,
  automáticos, programado, campaña, fallido, clave de API, eco, conversación abierta hace 40 días, muchas respuestas = 1, dos canales
  = 2, filtro de canal) y `AttendedContactsAreFourZeroWindowsWithoutDataAndDoNotLeakAcrossTenants`.
