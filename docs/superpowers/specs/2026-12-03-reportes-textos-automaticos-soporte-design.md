# Reportes de mensajería: los textos automáticos de Soporte no son respuesta humana

- **Fecha:** 2026-12-03
- **Tarjeta:** <https://trello.com/c/as2US1vM>
- **Rama:** `feature/reportes-textos-automaticos-soporte` (desde `develop`)
- **Estado:** borrador, **pide aprobación del owner** (§ 11)
- **Specs relacionados:** `2026-12-02-reporteria-mensajeria-design.md` (DP-2, E-2) y `2026-12-02-messaging-reporte-esperas-design.md`
  (§ 6: «Los textos automáticos de Soporte que cuentan como respuesta humana (M-1 de la revisión) van en la tarjeta as2US1vM»).

## 1. Pedido (copia literal)

> **[backend] Reportes de mensajería: dos textos automáticos de Soporte cuentan como respuesta humana**
>
> Dos mensajes que manda el sistema por Soporte llevan al asesor como autor y son texto normal, no plantilla. El filtro de plantillas
> automáticas no los ve, y los reportes los cuentan como respuesta de una persona. (Hallazgo M-1 leyendo el código; no reproducido con
> prueba.) Los dos mensajes: el que pide el comentario después de tocar la encuesta (`SupportSurveyAnswers.SendAsync`, por
> `SupportReplyOutbound.SendThreadAsync`) y el de apertura del ticket con el PIN (`SupportOpeningSender.SendThreadAsync`). Ejemplo:
> cliente escribe 10:50, nadie contesta; 11:01 toca la encuesta y sale el texto automático; el reporte dice que el asesor respondió.
> Pega en `firstResponse`, `advisorResponse`, `attendedContacts` de `/messaging/reports/summary` y en `/messaging/reports/waits/summary`;
> ambos usan `Reply`, `HumanReply` y `AutomaticOutbound` de `MessagingReportSource.cs`. Decisión del owner (2026-12-02): corregirlo en
> esta tarjeta, para los dos reportes a la vez; cambia números que ya se muestran.
>
> Para el spec: (1) cómo reconocer esos textos: marca en el mensaje al guardarlo o cruce con datos de Soporte (junto con la sugerencia
> previa de guardar el tipo de envío automático en el mensaje); (2) qué pasa con los mensajes ya guardados sin marca; (3) si hace falta
> migración o referencia entre módulos, vuelve al owner.

## 2. Problema verificado en el código

El defecto existe y es alcanzable. Rutas citadas desde la raíz del repo, en la rama partida de `develop` (`ff7faa10e`).

**Los dos textos salen con un miembro de autor, como texto normal:**

- `src/Modules/Support/Modules.Support.Application/Surveys/SupportSurveyAnswers.cs:146-155`: el mensaje que pide el comentario firma con
  `SupportSystemAuthor.AuthorAsync(ticket)` (el creador o el responsable del ticket, un miembro) y sale por
  `channels.SendThreadAsync(new SupportChannelThreadSend(..., signer, SupportSurveyPrompt.Text, UploadId: null))`.
- `src/Modules/Support/Modules.Support.Application/Opening/SupportOpeningSender.cs:148-158`: el texto de apertura con el PIN, mismo
  autor (`this.author.AuthorAsync`) y mismo camino (`channels.SendThreadAsync`).
- `src/Bootstrapper/SupportReplyChannels.cs:115-122` lo traduce 1:1 a `ISupportReplyOutbound.SendThreadAsync` de Mensajería, con el
  mismo `AuthorMemberId`.
- `src/Modules/Messaging/Modules.Messaging.Application/SupportReplyOutbound.cs:205-207` arma el borrador
  `new OutboundDraft(..., send.ClientId, text, send.AuthorMemberId, now)`: `Kind` queda en su valor por defecto `MessageKind.Text` y
  `DetailsJson` en `null` (`IOutboundMessages.cs:28-31`). `OutboundMessages.cs:62-68` escribe `sent_by_kind = 1` (miembro) por
  `AuthorKindOf(draft)`.
- `SupportReplyOutbound.SendThreadAsync` no distingue estos dos envíos de la respuesta del asesor: el tercer y único otro llamador es
  `src/Modules/Support/Modules.Support.Application/Replies/SendTicketReply.cs:486`, que sí es una persona.

**El reporte no los puede ver:**

- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingReportSource.cs:61-69` (`AutomaticOutbound`) reconoce sólo
  campaña (`campaign_recipients`), programado (`scheduled_messages`) y `kind = Template` con una fila de `message_templates` de los tipos de
  `AutomaticTemplateKinds` (`:46-51`). Un `Text` no entra por ninguna de las tres.
- `:75-76` `Reply` = saliente no fallido, no importado, no clave de API y `NOT AutomaticOutbound` → los dos textos **son** respuesta.
- `:82` `HumanReply` = `Reply` + `HumanAuthor` (`:85`, `sent_by_kind = 1 AND sent_by_member_id IS NOT NULL`) → **son** respuesta humana.
- Consumidores: `:281` (primera respuesta, `firstResponse`), `:286` (respuesta de asesor, `advisorResponse`), `:370` (contactos atendidos,
  `attendedContacts`) en `/messaging/reports/summary`, y `:168` (`is_reply`, `by_human`) en las esperas de
  `/messaging/reports/waits/summary`.

**El ejemplo de la tarjeta, contra el código:** entrante a las 10:50; a las 11:01 el contacto toca un botón de la encuesta (plantilla
`SupportSurvey`, ya excluida); el worker califica y manda `SupportSurveyPrompt.Text` como `Text` con autor miembro. Hoy: primera
respuesta y respuesta de asesor de 11 min, el contacto cuenta como atendido, y la espera de las 10:50 se cierra en los dos relojes. Debería:
sin respuesta, sin atendido, espera pendiente. No lo reproduje con una prueba (no corro integración en un spec); la prueba RED de § 9 lo
reproduce.

**Dato útil para lo histórico:** los dos textos son los **únicos** salientes con `client_id` UUID **versión 8**. `SupportOpeningSender.ClientIdFor`
(`:103-113`) y `SupportSurveyPrompt.ClientIdFor` derivan el id con SHA-256 y fijan la versión 8; ningún otro archivo de `src` fija esa
versión (búsqueda de `0x0F) | 0x80`). La respuesta del asesor por Soporte usa el id v7 de su fila; la bandeja, el `randomUUID` (v4) de la
pantalla.

## 3. Alternativas para reconocer los textos

| | Alternativa | A favor | En contra |
|---|---|---|---|
| **A** | **Marca en `messages.details` al guardar**: `{"automatic": "SupportOpening"}` o `{"automatic": "SupportSurveyPrompt"}`. Soporte dice el propósito del envío; Mensajería lo escribe en el borrador. | Sin cambio de esquema (la columna `jsonb` ya existe y es nula en estos textos). Sin referencia nueva entre módulos: viaja por el puerto que ya existe. Es la «sugerencia previa» (guardar el tipo de envío automático en el mensaje) en su forma mínima. Barato en SQL: lee la propia fila, sin `EXISTS`. | `details` hoy significa «forma de Meta» (plantilla, interactivo, ubicación); se le suma un significado. Un futuro `UPDATE ... SET details = ...` que la pise borra la marca sin error (hoy sólo `CampaignDispatchStore.cs:276`, que no toca estos mensajes, y el reintento de un `Failed`, que reescribe con el mismo borrador). |
| **B** | **Columna nueva** `messages.automatic_kind text NULL`. | Explícita, con `CHECK` y fácil de indexar. Deja lista la generalización (guardar también el tipo de las plantillas automáticas, en vez del cruce con `message_templates`). | Migración de esquema en la tabla más grande de Mensajería (expand: columna nula, sin default, es metadata-only en Postgres). Más superficie para dos textos. |
| **C** | **Cruce con datos de Soporte**: `support.ticket_surveys.prompt_message_id` para el de la encuesta. | No toca la escritura. | El texto de apertura **no** se guarda en ninguna parte (`ticket_access` sólo tiene `last_sent_channel`), así que no cubre la mitad del problema sin otra migración en Soporte. El SQL del reporte vive en `Modules.Messaging.Infrastructure` y leería una tabla de Soporte: SQL entre módulos fuera de un adaptador de `Bootstrapper` (regla `sql-entre-modulos`). Se descarta. |
| **D** | **Leer la versión 8 del `client_id`** en el SQL del reporte, siempre. | Cubre lo histórico y lo nuevo sin escribir nada. | Acopla el reporte a una convención interna de Soporte que nada amarra; un `clientId` v8 de otro origen (la API pública acepta el del llamador) pasaría como automático. Sirve como criterio de un backfill de una vez, no como regla permanente. |

**Recomendación: A** para lo nuevo, más un **backfill de una vez** para lo histórico (§ 5). Si el owner prefiere B (D-1), el diseño es el
mismo cambiando dónde se escribe y se lee la marca.

## 4. Diseño (alternativa A)

### 4.1 Soporte (`Modules.Support.Application`)

- Nuevo `enum SupportThreadSendPurpose { Reply, Opening, SurveyCommentPrompt }` en `ISupportReplyChannels.cs`.
- `SupportChannelThreadSend` gana `SupportThreadSendPurpose Purpose = SupportThreadSendPurpose.Reply` al final (opcional: `SendTicketReply`
  no cambia y sigue siendo respuesta humana).
- `SupportOpeningSender.SendThreadAsync` pasa `Purpose: Opening`; `SupportSurveyAnswers.SendAsync` pasa `Purpose: SurveyCommentPrompt`.
- Nada más cambia en Soporte: ni el autor, ni el `ClientId`, ni la auditoría, ni la anotación de la encuesta.

### 4.2 Mensajería (`Modules.Messaging.Application` / `Infrastructure`)

- Nuevo `enum OutboundAutomaticKind { SupportOpening, SupportSurveyPrompt }` en Application (Mensajería no ve los tipos de Soporte).
- `SupportThreadReplySend` gana `OutboundAutomaticKind? Automatic = null` al final.
- `SupportReplyOutbound.SendThreadAsync` (camino de texto, `:205-207`) pone `DetailsJson` con `{"automatic":"<nombre>"}` cuando `Automatic`
  viene; el camino de adjunto (`SendThreadMediaAsync`) no lo recibe de estos dos envíos (los dos mandan `UploadId: null`), pero se pasa igual
  para que la regla no dependa de eso. La serialización vive en una sola función (`OutboundAutomaticJson`), como `TemplateDetailsJson`.
- `MessagingReportSource.AutomaticOutbound` suma una cuarta rama: `OR {m}.details ->> 'automatic' IS NOT NULL`. Con eso el texto deja de ser
  `Reply` y, por lo tanto, `HumanReply`, en los dos reportes, en un solo lugar. El `summary` del XML-doc se actualiza («El mensaje no guarda el
  tipo» pasa a decir que los textos automáticos de Soporte sí lo guardan).
- Se excluye también de `Reply` (primera respuesta, bot incluido), no sólo de `HumanReply`: es lo mismo que ya se decidió para la plantilla de la
  encuesta (`AutomaticTemplateKinds`, decisión del owner del 2026-12-02) y para las esperas («no cierran ningún reloj: ... plantilla automática
  (encuesta de Soporte incluida)»).

### 4.3 Bootstrapper

- `SupportReplyChannels.SendThreadAsync` traduce `Purpose` → `Automatic` (`Reply` → `null`, `Opening` → `SupportOpening`,
  `SurveyCommentPrompt` → `SupportSurveyPrompt`), con un `switch` que lanza ante un valor desconocido, como `Translate`.

### 4.4 Capas y ArchitectureTests

Ninguna referencia nueva: Soporte ya habla con Mensajería sólo por `ISupportReplyChannels`, que implementa `Bootstrapper`. No se toca
ninguna prueba de `tests/ArchitectureTests/`.

### 4.5 Lo que se ve en el hilo

`MessagingSupport` sólo lee `details` para `Event`, `Unsupported`, `Location` y `Contacts` (`MessagingSupport.cs:243-296`): un `Text` con
`details` se dibuja igual. Lo amarra una aserción en la prueba de Mensajería (§ 9).

## 5. Lo histórico

| | Opción | Efecto |
|---|---|---|
| H1 | No tocarlo. | Los periodos anteriores al despliegue siguen contando estos textos como respuesta humana; el mismo mes mezcla dos reglas. |
| **H2** | **Backfill de una vez**: marcar los ya guardados con criterio estrecho. | Los números históricos se corrigen con la misma regla. |
| H3 | Regla permanente en el SQL por `client_id` v8. | Ver D en § 3: se descarta. |

**Recomendación: H2.** Criterio del `UPDATE`, todas las condiciones a la vez:

- `direction = 2`, `kind = 1` (`Text`), `sent_by_kind = 1`, `NOT imported`, `details IS NULL`;
- `client_id` versión 8: `substring(client_id::text, 15, 1) = '8'` (`System.Guid` guarda los bytes 6-7 en orden inverso, así que el
  `bytes[7]` que fija `ClientIdFor` es el primer dígito del tercer grupo; Npgsql conserva la forma textual);
- y el texto: `text = SupportSurveyPrompt.Text` → `SupportSurveyPrompt`; `text LIKE 'Registramos tu caso %'` → `SupportOpening`
  (`SupportOpeningSender.ThreadText`, `:96`).

Es idempotente (`details IS NULL`) y no toca nada más. El texto y el prefijo se toman de las constantes de Soporte en el momento de escribir la
migración y quedan literales en ella (una migración no cambia aunque el texto cambie después).

## 6. Migración

Con H2 hace falta **una migración de datos** en Mensajería (sin cambio de esquema: `Up` con el `UPDATE` de § 5; `Down` vacío, la marca no
estorba al código viejo).

- **Expand/contract:** es sólo expand. Un pod viejo ignora `details.automatic` (no lo lee nadie más) y sigue mandando sin marca; un pod nuevo
  la escribe y la lee. No hay fase de contract.
- **Hueco del rollout:** los textos que mande un pod viejo **después** de que corra la migración quedan sin marca (minutos). Se acepta; si el
  owner quiere cerrarlo, se repite el mismo `UPDATE` (idempotente) en una migración siguiente. Ver R-2.
- **Costo:** el `UPDATE` recorre los salientes de texto con `client_id`; hay índice parcial `IX_messages_conversation_client`
  (`client_id IS NOT NULL`), pero filtra por conversación primero, así que puede ser un recorrido de la tabla. Se mide contra una copia antes
  de desplegar y se parte en lotes si pasa del presupuesto del candado de arranque (regla `build-y-despliegue`).

Con H1 no hay migración.

## 7. Contrato HTTP

**No cambia.** Mismas rutas (`GET /api/tenants/{tenantId}/messaging/reports/summary` y `.../reports/waits/summary`), mismos campos, mismos
permisos y mismos códigos de error. Cambian **valores**: `firstResponse`, `advisorResponse` y `attendedContacts` del resumen, y las esperas
(cerradas, pendientes y tiempos) bajan donde había uno de estos textos. El owner ya decidió que cambien (2026-12-02). El frontend no necesita
tarjeta: no hay contrato nuevo.

## 8. Fuera de alcance

- Generalizar la marca a las plantillas automáticas (dejar de cruzar con `message_templates`). Ver D-3.
- El toque de la encuesta como entrante de arranque de una **sesión** del resumen: las esperas lo excluyen (D-6 de su spec), el resumen no
  (`MessagingReportSource.cs:276`, sólo excluye la reacción). No es esta tarjeta; lo dejo anotado.

## 9. Pruebas (TDD)

**Bloque 1 — Mensajería.**

- RED (integración, sin cambio de compilación): en `MessagingReportApiTests`, `AnAutomaticSupportTextIsNotAReply`, el ejemplo de la tarjeta:
  entrante 10:50; a las 11:01 un saliente `Text` de Laura (miembro) con `details = {"automatic":"SupportSurveyPrompt"}` sembrado por SQL.
  Espera: sin primera respuesta ni respuesta de asesor, `attendedContacts` en 0 y la sesión sin responder. Control en la misma prueba: el
  mismo texto **sin** marca, en otra conversación, sí cuenta (prueba que lo que cambia es la marca). Lo mismo con `SupportOpening`.
  Falla hoy porque `AutomaticOutbound` no mira `details`.
- RED: en `MessagingReportWaitsTests`, `AnAutomaticSupportTextDoesNotCloseAWait`: entrante 10:50, texto marcado 11:01 → la espera sigue
  pendiente en los dos relojes; una respuesta real a las 11:30 la cierra con 2400 s.
- RED (compilación): en `SupportReplyOutboundTests`, `AnAutomaticThreadTextIsMarkedButKeepsItsAuthor`:
  `SendThreadAsync(... Automatic: SupportSurveyPrompt)` deja `details->>'automatic' = 'SupportSurveyPrompt'`, `sent_by_kind = 1` y el
  miembro; sin `Automatic`, `details IS NULL`. El mensaje del hilo (`GET` de mensajes) sale con la misma forma que hoy. La evidencia RED es la
  salida del build (`SupportThreadReplySend` no tiene `Automatic`).
- RED: prueba del backfill. El `UPDATE` vive como constante `internal` de la migración (como el texto que mide `MessagingReportSource`) y se
  corre contra filas sembradas: v8 con el texto de la encuesta → marcada; v8 con «Registramos tu caso …» → marcada; v7 con el texto de la
  encuesta (una respuesta de asesor que lo copió) → no; v4 de la bandeja con «Registramos tu caso …» → no; v8 importada → no. Segunda
  corrida: cero filas.
- GREEN: la rama de `AutomaticOutbound`, el `DetailsJson` del borrador y la migración.
- `TheScenarioProducesTheSpecNumbers` tiene que seguir pasando **sin editarse**: su escenario no siembra textos de Soporte, así que la regla
  nueva no le mueve ningún número. Si se mueve, el cambio está mal.

**Bloque 2 — Soporte y Bootstrapper.**

- RED (compilación): en `SupportOpeningSenderTests`, el envío por el hilo lleva `Purpose = Opening`; en `SupportSurveyApiTests` (con el
  doble de `SupportReplyDoubles`), el mensaje que pide el comentario lleva `Purpose = SurveyCommentPrompt`; la respuesta del asesor
  (`SupportTicketRepliesApiTests`) sigue con `Reply`.
- RED: una prueba de `SupportReplyChannels` (traducción `Purpose` → `Automatic`, los tres valores).
- GREEN: el enum, los dos llamadores y la traducción.

La integración se corre filtrada por el nombre de cada prueba; el gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.

## 10. Decisiones abiertas para el owner

- **D-1 ¿Dónde vive la marca?** *Recomiendo* `messages.details` (A): sin cambio de esquema y basta para dos textos. La columna (B) es más
  explícita y sirve si se aprueba D-3; cuesta una migración de esquema.
- **D-2 ¿Se corrigen los datos ya guardados?** *Recomiendo* el backfill de una vez (H2, migración de datos con criterio v8 + texto). Sin él,
  los periodos anteriores siguen inflados y un mes queda con dos reglas.
- **D-3 ¿Se generaliza la marca a las plantillas automáticas** (cobro, cita, aviso de tarea, cumpleaños, factura, encuesta) para dejar el
  cruce con `message_templates`? *Recomiendo* no en esta tarjeta: el cruce funciona y está probado; cambiarlo es otra tarjeta, con
  backfill propio.
- **D-4 ¿El texto de apertura con el PIN es automático aunque el asesor haya creado el ticket desde la conversación?** La tarjeta lo trata como
  automático; lo confirmo porque es el único de los dos que sale justo después de una acción de una persona. *Recomiendo* sí: el asesor no
  lo escribió, y contarlo premia crear un ticket en vez de contestar.

## 11. ¿Pide aprobación del owner?

**Sí.** Por dos motivos de la regla: trae decisiones abiertas (D-1 a D-4) y, con la recomendación D-2, una **migración** (de datos), que la
tarjeta manda devolver al owner. No cambia contrato HTTP, permisos ni códigos de error, no agrega referencias entre módulos y no toca
`tests/ArchitectureTests/`.

## 12. Riesgos

- **R-1** Un `UPDATE` futuro que reescriba `details` de un saliente de texto borra la marca sin error. Mitigación: la prueba de
  `SupportReplyOutboundTests` y una línea en `.claude/rules/messaging.md` junto a la del toque de la encuesta.
- **R-2** Hueco del rollout: textos de pods viejos después del backfill quedan sin marca (§ 6).
- **R-3** El criterio del backfill depende del texto: si un tenant cambió un texto antes de hoy, no aplica (son constantes de código, no
  plantillas del tenant; el riesgo es bajo).
- **R-4** El `UPDATE` sobre `messages` puede tardar en producción: se mide antes y se parte en lotes si hace falta.
- **R-5** Los números del reporte bajan para los tenants que usan Soporte por WhatsApp: es el efecto buscado, pero el owner debería
  avisarlo a quien mira el reporte.

Risk: medio — cambia valores ya mostrados en dos reportes y, con D-2, corre una migración de datos sobre `messaging.messages`; sin cambio de
contrato ni de arquitectura.
