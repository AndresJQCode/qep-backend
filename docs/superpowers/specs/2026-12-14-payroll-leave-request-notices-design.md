# Avisos de solicitudes (correo y campana) — diseño

Tarjeta: <https://trello.com/c/k72stsIc> (rebanada 7 de 7). Rama `feature/payroll-leave-request-notices`, desde `develop`.

## Qué y por qué

Quien aprueba se entera cuando llega una solicitud, y el empleado cuando le responden.

Contrato aprobado por el owner (2026-12-13, <https://trello.com/c/ITycnRyH>), copiado de la tarjeta:

- Correo y notificación en la campana: a quienes tienen `payroll.request.manage` al crearse una solicitud; al empleado cuando se
  aprueba, rechaza o anula.
- Sin rutas nuevas. Ningún aviso dice el tipo de incapacidad ni datos de salud.
- Camino del repo: evento en el outbox y consumidor en Notifications.

Criterios de aceptación (literales de la tarjeta):

1. Crear una solicitud avisa a cada aprobador por los dos canales, sin avisar a quien la creó.
2. Aprobar, rechazar y anular avisan al empleado; el rechazo incluye el motivo.
3. El evento no lleva tipo de incapacidad, nota ni archivo.
4. Un reintento del consumidor no duplica el aviso.

Prototipo: no aplica (backend; el de la necesidad es <https://claude.ai/artifact/9aLugfXb6u3tkA2YrKqRcq>).

Necesidad: https://trello.com/c/ITycnRyH

Evidencia: API

Motivo: no hay ruta nueva, pero la tarjeta agrega cuatro valores de `kind` y su `data` a la respuesta de
`GET /api/v1/tenants/{tenantId}/notifications`, que es el contrato que lee la campana y lo que necesita la tarjeta
[frontend] <https://trello.com/c/e6GO78TW>. La evidencia es ese GET con las cuatro entradas (ver `Pasos`, paso 9).

## Diseño

Término del glosario (`docs/glosario.md`): **Solicitud** (`LeaveRequest`): petición de un **Empleado** de vacaciones, licencia o
reporte de incapacidad, que se aprueba o rechaza.

### Eventos (los publica Payroll en `platform.outbox_messages`)

Un mensaje **por destinatario**, escrito en la misma unidad de trabajo que el cambio de la solicitud (precedente
`TerminateContractHandler` + `MedicalExamEventPublisher`: «one message per manager, written before the commit and in the same
transaction»). El destinatario viaja como **usuario** (`subjectId`), igual que los eventos de exportación: el correo lo usa tal
cual (`OutboxDeliveryWorker.ResolveRecipientAsync`) y la campana lo traduce a membresía activa
(`ExportsInAppConsumer`, `IMembershipDirectory.FindActiveMembershipIdAsync`).

| Evento | Cuándo | A quién | Payload (camelCase, exacto) |
|---|---|---|---|
| `payroll.leave-request.submitted.v1` | Se crea una solicitud | Cada membresía **activa** cuyo rol da `payroll.request.manage`, menos el usuario que la creó | `tenantId`, `subjectId`, `requestId`, `employeeId`, `employeeName`, `startDate`, `endDate`, `occurredAt` |
| `payroll.leave-request.reviewed.v1` | Se aprueba, rechaza o anula | El usuario de la membresía activa vinculada a la ficha del empleado, salvo que sea quien actúa | `tenantId`, `subjectId`, `requestId`, `outcome` (`Approved` \| `Rejected` \| `Annulled`), `startDate`, `endDate`, `rejectionReason` (texto sólo en `Rejected`; `null` en los otros), `occurredAt` |

- Fechas `yyyy-MM-dd` (como `dueDate` de `hr.medical-exams.exit-required.v1`). `employeeName` es `"{FirstName} {LastName}"` de Hr
  (`IPayrollHrDirectory.ListEmployeeNamesAsync`), como el `employeeName` de Hr.
- **Nunca** viajan `type`, `notes`, `attachmentFileId`/`attachmentFileName`, `isExtension` ni `exceedsBalance`. Por eso un tipo
  nuevo de solicitud (`CompensatedVacation`, <https://trello.com/c/WeBX8ljn>) hereda los avisos sin tocar nada: el evento no
  conoce el tipo.
- `correlationId` (varchar(100)): `"{requestId:N}:{subjectId:N}"` en `submitted` (65) y `"{requestId:N}:{outcome}"` en
  `reviewed`.
- Sin destinatario (nadie con el permiso fuera del creador; el empleado sin membresía activa vinculada; el empleado es quien
  actúa) no se escribe ningún mensaje y el comando sigue igual.
- Si la búsqueda de destinatarios falla, falla el comando (mismo criterio de `TerminateContractHandler`: no hay cambio sin su
  aviso).

### Quién avisa a quién y por qué

| Acción | Caso de uso | ¿Avisa? |
|---|---|---|
| Crear | `CreateLeaveRequestHandler` (`payroll.request.own`) | A los aprobadores, sin el creador (criterio 1). Si el creador tiene `payroll.request.manage`, queda fuera por su `subjectId`. |
| Aprobar | `ApproveLeaveRequestHandler` | Al empleado. Aprobar la propia ya es 422 `RequestSelfApproval` (`LeaveRequest.EnsureApprovableBy`). |
| Rechazar | `RejectLeaveRequestHandler` | Al empleado, con el motivo, salvo que sea él mismo quien rechaza su propia solicitud (el dominio no lo impide). |
| Anular | `AnnulLeaveRequestHandler` (`LeaveRequestStatus.Approved` → `Annulled`) | Al empleado, salvo que sea él mismo quien anula. |
| Cancelar | `CancelLeaveRequestHandler` (el empleado retira su pendiente) | A nadie: lo hizo el propio empleado y el contrato no pide avisar a los aprobadores. Ver `Desviaciones del contrato`. |

«Anula» del contrato es `AnnulLeaveRequestHandler` (ruta de revisión con `payroll.request.manage`); no es `Cancel`.

### Piezas

**Payroll (productor)**

- `ILeaveRequestNoticePublisher` (Application, puerto) con `AddSubmitted(LeaveRequestSubmittedNotice)` y
  `AddReviewed(LeaveRequestReviewedNotice)`. No guarda: el mensaje viaja con el `SaveChangesAsync` del handler. Patrón:
  `IMedicalExamEventPublisher.AddExitRequired`.
- `LeaveRequestNotices` (Application, servicio que componen los handlers): resuelve destinatarios con los puertos de Payroll y
  llama al publicador. Patrón: `PayrollLinkedEmployees` (servicio de Application sobre dos puertos, registrado en
  `PayrollRegistration`).
- `IPayrollMemberDirectory` suma `ListUserIdsWithPermissionAsync` y `FindActiveUserIdAsync`; su adaptador
  `Bootstrapper/PayrollMemberDirectory` los implementa con `IRolePermissionChecker.AnyGrantsAsync` sobre membresías activas
  (calco de `HrMemberDirectory.ListWithPermissionAsync`).
- `IPayrollHrDirectory` suma `FindEmployeeMemberIdAsync` (la `MemberId` de la ficha); adaptador `Bootstrapper/PayrollHrDirectory`.
- `PayrollOutboxMessage` + `ConfigureOutboxProjection` en `PayrollDbContext` (`platform.outbox_messages`,
  `ExcludeFromMigrations`) y `LeaveRequestNoticePublisher` (Infrastructure). Patrón: `HrOutboxMessage` y
  `MedicalExamEventPublisher`. El timbre de `outbox` llega solo: `QueueDoorbellRegistration` pone el interceptor en todo
  `DbContext` de `Modules.*` y `platform.outbox_messages` ya está en `QueueDoorbellInterceptor.Tables`.
- Migración vacía `AddOutboxProjection` en Payroll (el snapshot cambia, ninguna tabla). Precedente
  `Automations/.../20261120025646_AddOutboxProjection.cs`. `Up` y `Down` vacíos: no borra datos.

**Notifications (consumidores)**

- Tipos de campana nuevos en `InAppNotificationKind` (se guardan por nombre, varchar(64) sin CHECK: sin migración):

  | `kind` | Evento | `resourceId` | Claves de `data` (contrato con la campana, `InAppNotificationMapper.KeysOf`) |
  |---|---|---|---|
  | `PayrollLeaveRequestSubmitted` | `submitted` | `requestId` | `requestId`, `employeeId`, `employeeName`, `startDate`, `endDate` |
  | `PayrollLeaveRequestApproved` | `reviewed`, `Approved` | `requestId` | `requestId`, `startDate`, `endDate` |
  | `PayrollLeaveRequestRejected` | `reviewed`, `Rejected` | `requestId` | `requestId`, `startDate`, `endDate`, `rejectionReason` |
  | `PayrollLeaveRequestAnnulled` | `reviewed`, `Annulled` | `requestId` | `requestId`, `startDate`, `endDate` |

  Cuatro tipos y no uno con `outcome`: es el precedente de `WmsTaskAssigned`/`WmsTaskUnassigned`/`WmsTaskUrgent`, y la pantalla
  elige el texto por `kind`.
- `PayrollInAppConsumer : InAppOutboxConsumer` (Infrastructure/InApp), consumidor `notifications.in-app.payroll`, escucha los dos
  eventos; `dedupeKey` `payroll-leave-request:{requestId:D}:{submitted|approved|rejected|annulled}`; sin membresía activa no
  hay entrada (como `ExportsInAppConsumer`). Sólo copia a `data` las claves de la tabla: nada más del payload llega a la fila.
- `PayrollLeaveRequestSubmittedDeliveryWorker` (consumidor `notifications.payroll-leave-request-submitted-email`) y
  `PayrollLeaveRequestReviewedDeliveryWorker` (consumidor `notifications.payroll-leave-request-reviewed-email`), los dos
  `OutboxDeliveryWorker` (un evento por worker, así está hecha la base). Nombres de evento literales: Notifications no
  referencia Payroll (precedente `WholesaleEmailChangedDeliveryWorker`, D-18).
- Plantillas `PayrollLeaveRequestSubmittedEmailTemplate` (`TemplateRef = "payroll.leave-request-submitted.v1"`) y
  `PayrollLeaveRequestReviewedEmailTemplate` (`TemplateRef = "payroll.leave-request-reviewed.v1"`), en Application.
- `AccountLinks.PayrollLeaveRequest(appBaseUrl, requestId)` → `/hr/requests/{requestId:D}` y
  `AccountLinks.PayrollMyRequests(appBaseUrl)` → `/payroll/my-requests`. Verificado en `qep-frontend` (`develop`):
  `src/routes/_authenticated/hr/requests/$requestId.tsx` y `src/routes/_authenticated/payroll/my-requests.tsx`.
- `EmailRegionalFormat.Date(DateOnly)` = `date.ToString(DateFormat, CultureInfo.InvariantCulture)`: la fecha del correo con el
  patrón del tenant (`ResolveEmailFormatAsync`), como `Expiry` lo hace con un instante.

### Textos (español colombiano, tuteo; ninguno nombra el tipo ni datos de salud)

`{inicio}` y `{fin}` con `EmailRegionalFormat.Date`. El nombre y el motivo vienen de personas: en HTML van con
`WebUtility.HtmlEncode`.

| Plantilla | Asunto | Cuerpo (texto; el HTML es el mismo en `<p>`) |
|---|---|---|
| Submitted | `Nueva solicitud de {employeeName}` | `Hola,` / `{employeeName} envió una solicitud del {inicio} al {fin}. Revísala en QEP: {enlace a /hr/requests/{id}}` |
| Reviewed, `Approved` | `Aprobaron tu solicitud` | `Hola,` / `Tu solicitud del {inicio} al {fin} fue aprobada. Mírala en QEP: {enlace a /payroll/my-requests}` |
| Reviewed, `Rejected` | `Rechazaron tu solicitud` | `Hola,` / `Tu solicitud del {inicio} al {fin} fue rechazada. Motivo: «{rejectionReason}». Mírala en QEP: {enlace}` |
| Reviewed, `Annulled` | `Anularon tu solicitud` | `Hola,` / `Tu solicitud del {inicio} al {fin}, que estaba aprobada, fue anulada. Mírala en QEP: {enlace}` |

La campana no guarda textos: los dibuja la pantalla por `kind` (`InAppNotificationKind`, «the screen owns the texts»). Textos
sugeridos para la tarjeta [frontend], con los mismos datos: «{employeeName} envió una solicitud (del {inicio} al {fin})»,
«Aprobaron tu solicitud del {inicio} al {fin}», «Rechazaron tu solicitud del {inicio} al {fin}: {rejectionReason}», «Anularon tu
solicitud del {inicio} al {fin}».

### Por qué un reintento no duplica (criterio 4)

- **Productor:** el mensaje se escribe en la misma transacción que el cambio; un comando que falla (412, 422) no deja mensaje, y
  un comando repetido choca con la versión (`If-Match`) o con el estado (`RequestNotPending`, `RequestNotApproved`). Cada
  transición pasa una sola vez por solicitud.
- **Campana:** el reclamo por consumidor y mensaje (`InboxClaims`) más el índice único
  `IX_in_app_notifications_member_dedupe` (`tenant_id`, `member_id`, `dedupe_key`) con `ON CONFLICT DO NOTHING`
  (`InAppNotificationWriter`). La clave es semántica (solicitud + desenlace), así que ni un mensaje repetido duplica la entrada.
- **Correo:** `OutboxDeliveryWorker` no vuelve a tomar un mensaje con `processed_at`; la notificación y el `processed_at` van en un
  solo `SaveChanges`. Queda el residual ya documentado en `OutboxDeliveryWorker` (proceso que muere entre el envío y el
  guardado, o un 5xx tras aceptarlo el proveedor): Infobip no recibe clave de idempotencia. No es nuevo de esta tarjeta.

### Alternativas descartadas

- **Un evento por solicitud y que Notifications busque a quién avisar por permiso** (camino corto en Payroll): Notifications no
  tiene puerto para eso (`IMembershipDirectory` no lista por permiso) y el precedente del repo elige al destinatario en el
  productor (`TerminateContractHandler`, «the producer already chose the recipient»). Sería un patrón nuevo.
- **Llamar a Notifications desde el handler** (sin outbox): lo prohíbe el contrato y rompe la atomicidad con el cambio.
- **Guardar el mensaje con `memberId` en vez de `subjectId`:** el correo necesita el usuario y el puerto de Notifications no
  traduce membresía → usuario; `subjectId` sirve a los dos consumidores (precedente de exportaciones).
- **Un solo `kind` con `outcome`:** obliga a la pantalla a conocer otro enum; el precedente WMS usa un `kind` por caso.
- **Cerrar (resolver) la entrada de los aprobadores cuando alguien decide** (como `WholesaleOrderPendingApproval`, D-13): el
  contrato no lo pide y agregaría la clave `resolution` al contrato de la campana. Puede venir en otra tarjeta sin romper este.
- **Push al celular:** el contrato son correo y campana.
- **Leer `payroll.leave_requests` desde Notifications con SQL crudo** para armar el texto: acoplamiento por nombre de columna
  (regla `sql-entre-modulos`); el payload ya trae lo necesario.

### Fricción esperada con `CompensatedVacation` (<https://trello.com/c/WeBX8ljn>)

Esa rama toca `CreateLeaveRequestHandler` (un camino de creación más) y `ApproveLeaveRequestHandler` (un registro más). Esta
rama agrega **una línea** en `HandleAsync` de cada uno, fuera de los métodos por tipo: en Create después de `requests.Add(created)`
y en Approve después del `if/else` de registro, ambas antes de `SaveChangesAsync`. Al mergear la segunda, el conflicto es de texto
alrededor de esas líneas; la resolución es dejar la llamada a `LeaveRequestNotices` después del bloque por tipo, sea cual sea su
forma. El evento no lleva el tipo, así que no hay nada que agregar para el tipo nuevo.

## Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| Puerto `ILeaveRequestNoticePublisher` | `src/Modules/Hr/Modules.Hr.Application/MedicalExams/IHrMedicalExamsReminderProcessor.cs` (`IMedicalExamEventPublisher`) |
| `LeaveRequestNoticePublisher` (Infrastructure) | `src/Modules/Hr/Modules.Hr.Infrastructure/Reminders/MedicalExamEventPublisher.cs` |
| `PayrollOutboxMessage` + mapeo | `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/HrOutboxMessage.cs` y `HrDbContext.ConfigureOutboxProjection` |
| Migración vacía | `src/Modules/Automations/Modules.Automations.Infrastructure/Persistence/Migrations/20261120025646_AddOutboxProjection.cs` |
| `LeaveRequestNotices` (servicio de Application) | `src/Modules/Payroll/Modules.Payroll.Application/PayrollLinkedEmployees.cs`; la publicación por destinatario, `src/Modules/Hr/Modules.Hr.Application/TerminateContract.cs` |
| `ListUserIdsWithPermissionAsync` / `FindActiveUserIdAsync` | `src/Bootstrapper/HrMemberDirectory.cs` (`ListWithPermissionAsync`, `FindBySubjectAsync`) |
| `FindEmployeeMemberIdAsync` | `src/Bootstrapper/PayrollHrDirectory.cs` (`FindEmployeeContractsAsync`) |
| `PayrollInAppConsumer` | `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/ExportsInAppConsumer.cs` (subjectId → membresía) y `HrInAppConsumer.cs` (dos eventos, `employeeName`) |
| Tipos y claves de la campana | `InAppNotificationKind.cs` y `InAppNotificationMapper.KeysOf` (caso `WmsTask*`) |
| Workers de correo | `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/QuotationsExportFailedDeliveryWorker.cs` (subjectId, `ResolveRecipientAsync`) y `ExportReadyDeliveryWorker.cs` (`IOptions<NotificationsOptions>` para `AppBaseUrl`, `ResolveEmailFormatAsync`) |
| Plantillas | `src/Modules/Notifications/Modules.Notifications.Application/SupportTaskAssignedEmailTemplate.cs` (HTML codificado, enlace a la SPA) |
| Enlaces | `AccountLinks.SupportTask` / `AccountLinks.HrEmployee` |
| Pruebas Payroll del evento | `tests/Modules/Hr/Modules.Hr.IntegrationTests/MedicalExamRemindersApiTests.cs` (`TerminatePublishesExitRequiredToEachManager`, `EventsAsync`, claves exactas del payload) |
| Pruebas de la campana | `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppHrTests.cs`; unitarias `tests/Modules/Notifications/Modules.Notifications.UnitTests/InAppHrKindsTests.cs` |
| Pruebas del correo | `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/EmailChallengeDeliveryTests.cs` (drenar un worker a mano) y `DeliveryWorkersCharacterizationTests.cs`; unitarias `SupportTaskAssignedEmailTemplateTests.cs` |
| Evidencia | `tests/Shared/ApiEvidence.cs`, usado en `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ServerErrorDetailApiTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: el `Up` de una migración nunca borra datos (aquí `Up` vacío); TDD con RED y GREEN literales;
  no inventar (rutas del frontend verificadas en `qep-frontend` `develop`); commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones: aislamiento de tenant (todo puerto recibe `tenantId`); BFF (las claves de `data` existen siempre,
  `null` explícito: `InAppNotificationMapper`); auditoría y outbox en la misma transacción.
- `CLAUDE.md` § Cómo se escriben los mensajes: español colombiano tuteando en los correos.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición (sin BOM nuevo ni mojibake); `dotnet format` no es gate.
- `.claude/rules/infra-valkey-sesiones.md`: un consumidor nuevo de `platform.outbox_messages` escucha `DoorbellQueues.Outbox`
  (lo cumple `NotificationsDeliveryWorker`, que drena los dos tipos de consumidor); el interceptor de timbre va en todo
  `DbContext` que mapee la tabla (automático por `QueueDoorbellRegistration`).
- `.claude/rules/sql-entre-modulos.md`: no se lee ninguna tabla de otro módulo por nombre; Payroll sólo inserta en
  `platform.outbox_messages` por su proyección EF, como Hr.
- `.claude/rules/pruebas-y-entorno-local.md`: pruebas compartidas por clase sólo si no tocan nada global; `OutboxBaseline`; filtrar
  por nombre mientras se itera.
- `.claude/rules/build-y-despliegue.md`: lock files y migraciones (la migración vacía cambia el snapshot de Payroll).
- `C:/.../qcode-dev-ai/0.33.0/docs/evidencia.md`: contrato del `.json` de evidencia.

## Archivos

**Payroll — producción**

- M `src/Modules/Payroll/Modules.Payroll.Application/IPayrollMemberDirectory.cs`: suma `ListUserIdsWithPermissionAsync` y
  `FindActiveUserIdAsync`.
- M `src/Modules/Payroll/Modules.Payroll.Application/IPayrollHrDirectory.cs`: suma `FindEmployeeMemberIdAsync`.
- A `src/Modules/Payroll/Modules.Payroll.Application/ILeaveRequestNoticePublisher.cs`: puerto, `LeaveRequestSubmittedNotice`,
  `LeaveRequestReviewedNotice` y `LeaveRequestNoticeOutcome`.
- A `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestNotices.cs`: resuelve destinatarios y publica.
- M `src/Modules/Payroll/Modules.Payroll.Application/CreateLeaveRequest.cs`: llama a `SubmittedAsync` antes de guardar.
- M `src/Modules/Payroll/Modules.Payroll.Application/ReviewLeaveRequest.cs`: llama a `ReviewedAsync` en aprobar, rechazar y anular.
- M `src/Modules/Payroll/Modules.Payroll.Application/CancelLeaveRequest.cs`: sólo el comentario de por qué no avisa.
- A `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollOutboxMessage.cs`: proyección de escritura del outbox.
- M `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollDbContext.cs`: `Outbox` y `ConfigureOutboxProjection`.
- A `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/LeaveRequestNoticePublisher.cs`: escribe los dos eventos.
- M `src/Modules/Payroll/Modules.Payroll.Infrastructure/PayrollInfrastructureExtensions.cs`: registra el publicador.
- A `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/<ts>_AddOutboxProjection.cs` (+ `.Designer.cs`) y M
  `PayrollDbContextModelSnapshot.cs`: migración con `Up`/`Down` vacíos.
- M `src/Bootstrapper/PayrollMemberDirectory.cs`: implementa los dos métodos (con `IRolePermissionChecker`).
- M `src/Bootstrapper/PayrollHrDirectory.cs`: implementa `FindEmployeeMemberIdAsync`.
- M `src/Bootstrapper/Registration/PayrollRegistration.cs`: registra `LeaveRequestNotices` (scoped, junto a
  `PayrollLinkedEmployees`).

**Payroll — pruebas**

- A `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollLeaveNoticesApiTests.cs`: los eventos por la API real.
- M (si hace falta) `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollApiSeeds.cs`: helper para sembrar un miembro con
  rol (reusa `SeedMemberAsync` del harness).
- M dobles de `IPayrollMemberDirectory`/`IPayrollHrDirectory` en pruebas unitarias de Payroll, si existen, sólo para que compilen.

**Notifications — producción**

- M `src/Modules/Notifications/Modules.Notifications.Domain/InAppNotificationKind.cs`: los cuatro tipos.
- M `src/Modules/Notifications/Modules.Notifications.Application/InApp/InAppNotificationMapper.cs`: claves de cada tipo.
- M `src/Modules/Notifications/Modules.Notifications.Application/EmailRegionalFormat.cs`: `Date(DateOnly)`.
- M `src/Modules/Notifications/Modules.Notifications.Application/AccountLinks.cs`: `PayrollLeaveRequest` y `PayrollMyRequests`.
- A `src/Modules/Notifications/Modules.Notifications.Application/PayrollLeaveRequestSubmittedEmailTemplate.cs`.
- A `src/Modules/Notifications/Modules.Notifications.Application/PayrollLeaveRequestReviewedEmailTemplate.cs`.
- A `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/PayrollInAppConsumer.cs`.
- A `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/PayrollLeaveRequestSubmittedDeliveryWorker.cs`.
- A `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/PayrollLeaveRequestReviewedDeliveryWorker.cs`.
- M `src/Modules/Notifications/Modules.Notifications.Infrastructure/NotificationsInfrastructureExtensions.cs`: registra los dos
  workers y el consumidor.

**Notifications — pruebas**

- A `tests/Modules/Notifications/Modules.Notifications.UnitTests/InAppPayrollKindsTests.cs`.
- A `tests/Modules/Notifications/Modules.Notifications.UnitTests/PayrollLeaveRequestEmailTemplatesTests.cs`.
- M `tests/Modules/Notifications/Modules.Notifications.UnitTests/EmailRegionalFormatTests.cs`: caso de `Date`.
- M `tests/Modules/Notifications/Modules.Notifications.UnitTests/ExportReadyLinkTests.cs` (o donde se prueben `AccountLinks`):
  los dos enlaces.
- A `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppPayrollTests.cs` (incluye la evidencia).
- A `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/PayrollLeaveRequestEmailDeliveryTests.cs`.
- M `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/DeliveryWorkersCharacterizationTests.cs`: los dos eventos en
  `Events` y en `PayloadFor`.
- M `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/DeliveryWorkersHarnessTests.cs` (y todo conteo de
  `OutboxDeliveryWorker`/`InAppOutboxConsumer` registrados, p. ej. `NotificationsDeliveryWorkerTests`): 18 → 20 workers, +1
  consumidor.

## Pasos

Bloques sugeridos: **A** (pasos 1–5, Payroll) y **B** (pasos 6–11, Notifications). Las pruebas de integración se filtran por
nombre de prueba (`--filter "FullyQualifiedName~<Nombre>"`), con Kiri (`-e DOCKER_HOST=npipe://./pipe/kiri`).

### Bloque A — Payroll publica

**1. Proyección del outbox y migración vacía.**
- RED: la compilación de la prueba del paso 2 (usa los tipos nuevos) basta como RED de compilación.
- GREEN: `PayrollOutboxMessage` y `ConfigureOutboxProjection` (calco exacto de Hr: `event_name` 200, `payload` jsonb,
  `correlation_id` 100, `occurred_at`, `processed_at`, `attempts`, `last_error`). `dotnet ef migrations add AddOutboxProjection`
  sobre `Modules.Payroll.Infrastructure`; comprobar que `Up` y `Down` quedan vacíos. Si el repo tiene una prueba de «sin cambios
  de modelo pendientes», debe seguir verde.

**2. Crear avisa a los aprobadores, sin el creador (criterio 1, criterio 3).**
- Prueba primero, `PayrollLeaveNoticesApiTests.CreatingARequestNoticesEachApproverButTheCreator`: escena
  `NewLeaveSceneAsync` (la empleada es miembro con rol `admin`, que da `payroll.request.manage`); se siembran «Admin Uno» y
  «Admin Dos» (`admin`), un `admin` quitado (`removed: true`) y uno con rol `advisor`. La empleada crea unas vacaciones por
  `POST {Url}/my/requests`. Afirma: exactamente dos filas `payroll.leave-request.submitted.v1` del tenant, con `subjectId` de Admin
  Uno y Admin Dos (ni la empleada, ni el quitado, ni el asesor); `requestId` = el de la respuesta; `employeeName` = nombre de la
  ficha; `startDate`/`endDate` `yyyy-MM-dd`; `occurredAt` = reloj del fixture; las claves del payload son exactamente
  `[employeeId, employeeName, endDate, occurredAt, requestId, startDate, subjectId, tenantId]`; `correlationId` =
  `{requestId:N}:{subjectId:N}`.
- Prueba, `CreatingAnAbsenceNoticesWithoutTypeNotesOrFile`: una incapacidad general con soporte y notas (flujo de
  `PayrollLeaveAttachmentsApiTests`). Afirma las mismas claves exactas y que el texto crudo del payload no contiene
  `GeneralIllness`, el texto de las notas, el `fileId` ni el nombre del archivo.
- Prueba, `ACreationThatFailsWritesNoNotice`: una solicitud que responde 422 (p. ej. fin antes de inicio o fuera de contrato, como
  en `PayrollLeaveRequestsApiTests`) deja cero filas `submitted`.
- GREEN:
  - `IPayrollMemberDirectory`:
    `Task<IReadOnlyList<Guid>> ListUserIdsWithPermissionAsync(Guid tenantId, string permission, CancellationToken cancellationToken);`
    (usuarios de las membresías **activas** cuyo rol da el permiso) y
    `Task<Guid?> FindActiveUserIdAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);`.
  - `IPayrollHrDirectory`: `Task<Guid?> FindEmployeeMemberIdAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken);`
    (nulo si la ficha no existe en el tenant o no tiene membresía).
  - `ILeaveRequestNoticePublisher { void AddSubmitted(LeaveRequestSubmittedNotice notice); void AddReviewed(LeaveRequestReviewedNotice notice); }`
    con `record LeaveRequestSubmittedNotice(Guid TenantId, Guid RecipientUserId, Guid RequestId, Guid EmployeeId, string EmployeeName, DateOnly StartDate, DateOnly EndDate, DateTimeOffset OccurredAt)`,
    `record LeaveRequestReviewedNotice(Guid TenantId, Guid RecipientUserId, Guid RequestId, LeaveRequestNoticeOutcome Outcome, DateOnly StartDate, DateOnly EndDate, string? RejectionReason, DateTimeOffset OccurredAt)`
    y `enum LeaveRequestNoticeOutcome { Approved, Rejected, Annulled }`.
  - `LeaveRequestNotices(IPayrollMemberDirectory members, IPayrollHrDirectory hr, ILeaveRequestNoticePublisher publisher)`:
    `Task SubmittedAsync(LeaveRequest request, Guid creatorSubjectId, DateTimeOffset now, CancellationToken cancellationToken)`
    → aprobadores = `ListUserIdsWithPermissionAsync(request.TenantId, PayrollPermissions.RequestManage)` sin `creatorSubjectId`;
    si queda alguno, el nombre sale de `ListEmployeeNamesAsync` y se publica uno por aprobador.
  - `LeaveRequestNoticePublisher(PayrollDbContext)`: payload con un record privado de nombres camelCase (como
    `ExitRequiredPayload`), `Guid.CreateVersion7()`, sin `SaveChanges`.
  - `CreateLeaveRequestHandler.HandleAsync`: tras `requests.Add(created)`,
    `await notices.SubmittedAsync(created, executionContext.SubjectId, calendar.UtcNow, cancellationToken);`.
  - Adaptadores de Bootstrapper y registros (paso de DI: `LeaveRequestNotices` scoped en `PayrollRegistration`, publicador en
    `PayrollInfrastructureExtensions`).

**3. Aprobar, rechazar y anular avisan al empleado (criterio 2).**
- Pruebas primero (mismo archivo; el revisor es `scene.Tenant.Client(Manage)`, que no es la empleada):
  - `ApprovingNoticesTheEmployee`: una fila `payroll.leave-request.reviewed.v1` con `subjectId` = usuario de la empleada,
    `outcome` `Approved`, `rejectionReason` `null`, claves exactas
    `[endDate, occurredAt, outcome, rejectionReason, requestId, startDate, subjectId, tenantId]`, `correlationId`
    `{requestId:N}:Approved`.
  - `RejectingNoticesTheEmployeeWithTheReason`: `outcome` `Rejected` y `rejectionReason` = el motivo enviado, ya recortado.
  - `AnnullingNoticesTheEmployee`: aprobar y luego anular deja dos filas `reviewed` (`Approved`, `Annulled`); la de `Annulled` sin
    motivo.
  - `ApprovingAnAbsenceCarriesNoType`: aprobar una incapacidad; el payload no contiene el nombre del tipo.
- GREEN: `LeaveRequestNotices.ReviewedAsync(LeaveRequest request, LeaveRequestNoticeOutcome outcome, Guid actorSubjectId, DateTimeOffset now, CancellationToken cancellationToken)`
  → `FindEmployeeMemberIdAsync` → `FindActiveUserIdAsync`; sin usuario, o si es `actorSubjectId`, no publica; si no, un mensaje
  con `RejectionReason = outcome == Rejected ? request.RejectionReason : null`. Llamadas, todas antes de `SaveChangesAsync`:
  Approve después del `if/else` de registro; Reject después de `found.Reject(...)`; Annul después de quitar de nómina.

**4. Lo que el propio empleado hace no le avisa a él, y cancelar no avisa a nadie.**
- Pruebas primero:
  - `RejectingYourOwnRequestNoticesNobody`: la empleada, con un cliente de su `SubjectId` y `payroll.request.manage`, rechaza su
    propia pendiente: 200 y cero filas `reviewed`.
  - `AnnullingYourOwnRequestNoticesNobody`: un revisor aprueba; la empleada (con `manage`) la anula: sólo la fila `Approved`.
  - `CancellingNoticesNobody`: la empleada cancela su pendiente: cero filas `reviewed` y las `submitted` siguen siendo las de la
    creación.
  - `AnEmployeeWithoutMembershipGetsNoNotice`: si la ficha pierde el vínculo (o la membresía queda quitada) antes de aprobar, se
    aprueba igual y no hay fila `reviewed`. Si quitar el vínculo no tiene camino por la API de Hr, usar la membresía quitada.
- GREEN: ya lo da el paso 3 (`actorSubjectId`); en `CancelLeaveRequestHandler`, sólo un comentario con el motivo.

**5. Un comando que falla no deja aviso.**
- Prueba primero, `AStaleApprovalWritesNoNotice`: aprobar con una versión vieja → 412 y cero filas `reviewed`.
- GREEN: nada nuevo si el publicador no guarda por su cuenta (es la prueba de que viaja en la unidad de trabajo).

Cierre del bloque A: la clase `PayrollLeaveNoticesApiTests` completa una vez, y `PayrollLeaveReviewApiTests` y
`PayrollLeaveRequestsApiTests` filtradas por un par de nombres para ver que nada cambió en su respuesta.

### Bloque B — Notifications consume

**6. Tipos y claves de la campana.**
- Pruebas primero, `InAppPayrollKindsTests` (unitarias, calco de `InAppHrKindsTests`):
  - `MapperKeysAreAlwaysPresentNullWhenMissing`: con `data` `{}`, cada tipo sirve exactamente sus claves (tabla de `Diseño`) en
    `null`.
  - `MapperServesOnlyTheKeysOfTheKind`: con un `data` que además trae `type`, `notes`, `fileId`, `subjectId`, el DTO no los trae.
- GREEN: los cuatro valores en `InAppNotificationKind` y sus `KeysOf`.

**7. Plantillas, enlaces y fecha.**
- Pruebas primero (unitarias):
  - `EmailRegionalFormatTests.DateUsesTheTenantPattern`: `2027-01-04` con `yyyy-MM-dd` y con `dd/MM/yyyy`.
  - `AccountLinks`: `PayrollLeaveRequest("https://app.qep.co/", id)` = `https://app.qep.co/hr/requests/{id}`;
    `PayrollMyRequests` = `https://app.qep.co/payroll/my-requests`.
  - `PayrollLeaveRequestEmailTemplatesTests.SubmittedNamesTheEmployeeTheDatesAndTheLink`: asunto `Nueva solicitud de Ana Pérez`,
    texto con `del 2027-01-04 al 2027-01-08` y el enlace.
  - `EachOutcomeHasItsSubject` (theory): `Approved` → `Aprobaron tu solicitud`, `Rejected` → `Rechazaron tu solicitud`,
    `Annulled` → `Anularon tu solicitud`; el enlace es el de Mis solicitudes.
  - `TheRejectionCarriesTheReasonEncoded`: motivo `Faltan <días>` sale literal en el texto y codificado en el HTML; `Approved` y
    `Annulled` no dicen «Motivo».
  - `TheEmployeeNameIsEncodedInHtml`.
  - `NoTemplateNamesALeaveType`: ningún cuerpo ni asunto contiene «incapacidad», «licencia», «vacaciones», «maternidad».
- GREEN: `EmailRegionalFormat.Date`, los dos enlaces y las dos plantillas con los textos de `Diseño`.

**8. Consumidor de la campana (criterios 1, 2 y 4).**
- Pruebas primero, `InAppPayrollTests` (integración, calco de `InAppHrTests`; payloads armados como los escribe Payroll):
  - `ConsumerMapsSubmittedToPayrollLeaveRequestSubmitted`: una entrada para la membresía del `subjectId`, `kind`, `resourceId` =
    `requestId`, `data` con las claves del tipo, `dedupeKey` `payroll-leave-request:{requestId}:submitted` y un aviso
    `notificationsChanged` al hub.
  - `ConsumerMapsEachReviewOutcomeToItsKind` (theory `Approved`/`Rejected`/`Annulled`): su `kind`; `rejectionReason` sólo en
    `Rejected`.
  - `ARetriedMessageDoesNotDuplicateTheEntry`: drena; con `PutInboxAsync` deja el mensaje sin `processed_at` y con el reclamo
    vencido; drena otra vez: sigue una entrada y un solo aviso al hub. Y un segundo mensaje con el mismo `requestId` y desenlace
    tampoco agrega entrada.
  - `ARecipientWithoutActiveMembershipGetsNoEntry`: `subjectId` sin membresía en el tenant: inbox procesado, cero entradas.
  - `ThePayloadExtrasNeverReachTheEntry`: un payload con `type`/`notes`/`fileId` de más: la fila guardada (`data`) no los tiene.
- GREEN: `PayrollInAppConsumer` y su registro.

**9. Evidencia de la campana.**
- Prueba, `InAppPayrollTests.TheBellListsTheFourLeaveRequestKindsWithTheirData`: inserta un mensaje `submitted` y tres
  `reviewed` (un desenlace cada uno) para el dueño sembrado por `RegisterOwnerAsync` (datos de seed), drena, hace
  `GET /api/v1/tenants/{tenantId}/notifications` con `ClientFor`, afirma 200, los cuatro `kind` y sus claves, y deja
  **`Campana_avisos_de_solicitudes.json`** en `TestResults/evidencia` con `ApiEvidence.WriteAsync("Campana_avisos_de_solicitudes.json", request, null, response)`
  (contrato `{ prueba, peticion, respuesta }` de `evidencia.md`; `ApiEvidence` ya filtra las cabeceras del stub).
- GREEN: lo da el paso 8.

**10. Workers de correo (criterios 1, 2 y 4).**
- Pruebas primero, `PayrollLeaveRequestEmailDeliveryTests` (integración, drenando el worker a mano como
  `EmailChallengeDeliveryTests`, con `RecordingEmailChannel`):
  - `TheSubmittedEmailGoesToTheApproverOnce`: un correo al email del `subjectId`, asunto `Nueva solicitud de …`, notificación
    `Sent` con `payroll.leave-request-submitted.v1`; drenar de nuevo no manda otro (criterio 4).
  - `TheRejectedEmailCarriesTheReason`: el texto trae el motivo; notificación `Sent` con `payroll.leave-request-reviewed.v1`.
  - `TheEmailDatesFollowTheTenantFormat`: con el formato del tenant (`register-tenant` lo deja `yyyy-MM-dd`) las fechas salen así.
  - `ARecipientWithoutEmailIsFailedWithoutSending`: `Failed` con `recipient_email_unavailable` (lo da `ResolveRecipientAsync`).
- GREEN: los dos workers (`IOptions<NotificationsOptions>` para `AppBaseUrl`; `ResolveRecipientAsync`, `ResolveEmailFormatAsync`,
  `SendAsync`) y su registro.

**11. Inventario de consumidores.**
- Pruebas: agregar `payroll.leave-request.submitted.v1` y `payroll.leave-request.reviewed.v1` a
  `DeliveryWorkersCharacterizationTests.Events` y a `PayloadFor` (con sus payloads exactos): heredan
  `EachWorkerDeliversItsEventOnceToItsRecipient` y `AnEventOfATenantBeingDeletedSendsNoEmailAndRecordsNothing`. Subir el conteo
  de `DeliveryWorkersHarnessTests.TheSwitchPutsTheDeliveryLoopBackWithAllItsConsumers` a 20 y cualquier otro conteo de workers o
  consumidores registrados (buscar `18` y `GetServices<InAppOutboxConsumer>`). RED: fallan por el conteo o el evento sin worker
  antes del registro del paso 10.
- GREEN: ya registrado.

Cierre del bloque B: `InAppPayrollTests` y `PayrollLeaveRequestEmailDeliveryTests` completas, y
`DeliveryWorkersCharacterizationTests` filtrada por los dos eventos nuevos.

Cobertura de criterios: 1 → pasos 2, 8, 10; 2 → pasos 3, 4, 7, 8, 10; 3 → pasos 2, 3, 6, 7, 8; 4 → pasos 5, 8, 10.

## Atajos prohibidos

- Avisar desde el handler llamando a Notifications o mandando el correo en línea, fuera del outbox.
- Leer `payroll.leave_requests` o `tenancy.memberships` con SQL crudo desde Notifications.
- Meter el tipo de la solicitud (o «incapacidad»/«licencia» en el texto) en el payload, la `data` o el correo, aunque sea para
  vacaciones.
- Guardar el mensaje del outbox con su propio `SaveChanges` en el publicador (rompe la atomicidad con el cambio).
- Resolver aprobadores por un rol fijo (`admin`) en vez de por el permiso.
- Probar los eventos con dobles de los puertos de Payroll en vez de por la API real con Testcontainers.
- Dedupe de la campana por `record.Id` solo: la clave es semántica (solicitud + desenlace).
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## Lo que queda al criterio del implementador

- Nombres internos de los records de payload y de los helpers de prueba; si los dos workers comparten una base abstracta
  pequeña (lectura del payload) o no.
- Si `LeaveRequestNotices` vive en un solo archivo con el puerto o separado.
- El orden exacto de las líneas dentro de cada handler, siempre antes de `SaveChangesAsync` y fuera de los métodos por tipo.
- Cómo sembrar en la prueba el miembro con rol sin el permiso (`advisor` es el que usa Hr; confirmar que no da
  `payroll.request.manage`).
- Si la prueba de «empleado sin membresía» usa la membresía quitada o el desvínculo de la ficha, según lo que ofrezca Hr.
- El HTML de las plantillas, mientras diga lo mismo que el texto de `Diseño`.

## Desviaciones del contrato

El contrato no las trae; son decisiones de esta tarjeta, con su motivo, para que el owner las vea en «Code Review»:

1. **Cancelar no avisa a nadie.** Lo hace el propio empleado sobre su pendiente, y el contrato sólo nombra aprobar, rechazar y
   anular. La entrada «Nueva solicitud» de los aprobadores queda en su campana; al abrirla, el detalle dice `Cancelled`.
2. **No se avisa al empleado de lo que él mismo hizo** (rechazar o anular su propia solicitud con `payroll.request.manage`), por
   la misma regla con la que crear no avisa al creador.
3. **La entrada de los aprobadores no se cierra** cuando otro decide (sin `resolution`). Se puede agregar luego sin romper el
   contrato de esta tarjeta.
4. **El payload y la campana llevan `employeeName` y las fechas** (no prohibidos por el contrato; quien aprueba ya los ve en la
   bandeja, y el empleado ve su propia solicitud). El motivo del rechazo viaja por correo y campana porque el criterio 2 lo
   exige; es texto libre del revisor.
5. **Correos sólo en español** (como las plantillas de RR. HH. y soporte) y **sin push**: el contrato son correo y campana.

Ninguna requiere decisión del owner antes de implementar.
