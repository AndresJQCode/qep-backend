# Proyectos: la campana avisa que un hito por fecha quedó listo para cobrar

Tarjeta 641 (Trello, `[backend]`): <https://trello.com/c/0v6YPCLC>. Rebanada 5 de 21, segunda de dos tarjetas de backend. Rama
`feature/milestone-due-notice-641`, desde `develop` `d056000cf` (ya trae la 640).

Risk: bajo. Agrega un lector a un evento que ya se publica; no cambia el cobro, no hay migración ni rutas nuevas. Lo delicado es a quién le
llega: es información de cobros y sólo la recibe quien tiene `projects.billing.manage`.

## 1. Qué y por qué

Copia literal de la tarjeta:

> **Qué y por qué.** Avisar en la campana a quienes administran los cobros que un hito por fecha quedó listo para cobrar. Necesidad:
> https://trello.com/c/fU1UAO7s. Rebanada 5 de 21, segunda de dos tarjetas de backend.
>
> **Contrato aprobado por el owner (2026-12-22, https://trello.com/c/fU1UAO7s):**
> - Aviso nuevo en la campana con `kind` `ProjectMilestoneDue` (propuesto), para los miembros con `projects.billing.manage`.
> - Lleva lo necesario para nombrar el proyecto y el hito y abrir sus cobros. Los nombres exactos de los datos se comentan al cerrar.
> - Lo que no cambia: los demás avisos y sus rutas.
>
> **Términos:** ninguno
>
> **Criterios de aceptación:**
> - El aviso llega a cada miembro activo con `projects.billing.manage` y a nadie más.
> - Un evento repetido no crea dos avisos para la misma persona.
> - Otro tenant no lo recibe.
>
> **Fuera de esta rebanada:** el aviso del corte mensual (10).
> **Habilita:** https://trello.com/c/eVxTGItr. (tarjeta de frontend)
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación, numerados para citarlos en los pasos:

- **CA-1.** El aviso llega a cada miembro activo con `projects.billing.manage` y a nadie más.
- **CA-2.** Un evento repetido no crea dos avisos para la misma persona.
- **CA-3.** Otro tenant no lo recibe.

Prototipo: ninguno

Necesidad: https://trello.com/c/fU1UAO7s

Evidencia: API

`GET /api/v1/tenants/{tenantId}/notifications` empieza a responder un `kind` y un `data` que antes no existían, y la tarjeta 642 (frontend) se
construye contra esas claves. La forma del sobre (`InAppNotificationDto`) no cambia. El aviso del cronómetro (571) puso `ninguna` porque su
contrato ya traía las claves escritas; aquí las fija este spec, así que el owner y el frontend deben ver la respuesta real.

## 2. Diseño

**Términos.** **Hito** (`ProjectMilestone`), **Cobro** (`ProjectCharge`) y **Proyecto** (`Project`), como en `docs/glosario.md`. La campana es
`InAppNotification`, de `Modules.Notifications`; el glosario no la nombra y no cambia.

### Lo que ya existe

- `ProjectChargeWriter.ChargeDueMilestoneAsync` (640) publica `projects.milestone.due.v1` en la misma transacción que el cobro, una vez por
  cobro: `{ tenantId, projectId, projectName, milestoneId, milestoneName, chargeId, dueOn, occurredAt }`. **El productor no cambia.** El
  evento no trae destinatarios: `ProjectsEventNames.MilestoneDue` documenta que los resuelve quien lo consume.
- `ProjectsInAppConsumer` ya lee dos eventos de proyectos con el consumidor `notifications.in-app.projects`. Su base, `InAppOutboxConsumer`,
  pone el reclamo con lease, los 3 intentos, el tope de 24 horas de antigüedad y la guarda de la eliminación pedida. `InAppNotificationWriter`
  inserta con `ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING` y avisa en vivo (`notificationsChanged`) sólo de lo nuevo.
- `kind` se guarda por nombre en `varchar(64)`, sin `CHECK` (`NotificationsDbContext`): no hay migración.
- Quién tiene un permiso se resuelve en Bootstrapper: membresías `Active` del tenant más `IRolePermissionChecker.AnyGrantsAsync`. Ese
  verificador combina los roles de sistema con los que creó la empresa, así que cubre al dueño (rol `admin`, que trae el permiso de fábrica) y
  a cualquier rol propio que lo conceda. El consumidor de push de conversaciones ya hace esto (`ConversationsPushConsumer.ReadersAsync`).

### Piezas

| Capa | Pieza | Qué hace |
| --- | --- | --- |
| Notifications.Domain | `InAppNotificationKind.ProjectMilestoneDue` | El tipo nuevo, **al final** del enum |
| Notifications.Application | `ProjectMilestoneEvents.Due` (nuevo) | La copia del nombre del evento; Notifications no referencia Projects |
| Notifications.Application | `IProjectBillingNoticeRecipients` (puerto nuevo) | `Task<IReadOnlyList<Guid>> ListAsync(Guid tenantId, CancellationToken cancellationToken)`: las membresías activas que administran cobros |
| Notifications.Application | `InAppNotificationMapper.KeysOf` | Las seis claves del `kind` |
| Notifications.Infrastructure | `ProjectsInAppConsumer` | Lee el evento y crea una entrada por destinatario |
| Bootstrapper | `ActiveMembersWithPermission` (nuevo, `internal static`) | El algoritmo «membresías activas con un permiso», extraído de las dos copias idénticas que hoy existen |
| Bootstrapper | `ProjectBillingNoticeRecipients` (nuevo, `internal sealed`, scoped) | Adaptador del puerto con `ProjectsPermissions.BillingManage` |

Todo es el patrón de puerto en Application y adaptador en Bootstrapper. No hay endpoint, permiso, worker, opción, tabla ni referencia entre
módulos nuevos.

### El aviso

| Campo | Valor |
| --- | --- |
| `kind` | `ProjectMilestoneDue` |
| `resourceId` (columna, no viaja en el DTO) | `chargeId` |
| `dedupeKey` | `project-milestone-due:{chargeId:D}` |
| `sourceMessageId` | el id del mensaje del outbox |

Claves de `data`, en camelCase:

| Clave | Tipo | Nulabilidad | Para qué |
| --- | --- | --- | --- |
| `projectId` | uuid | nunca nulo | Abrir los cobros del proyecto |
| `projectName` | texto | nunca nulo | Nombrar el proyecto |
| `milestoneId` | uuid | nunca nulo | Ubicar el hito en el plan de pagos |
| `milestoneName` | texto | nunca nulo | Nombrar el hito |
| `chargeId` | uuid | nunca nulo | Ubicar el cobro que nació |
| `dueOn` | `yyyy-MM-dd` | nunca nulo | La fecha del hito, no la del aviso |

- «Nunca nulo» vale para lo que escribe el consumidor: el evento trae las ocho claves siempre, y si faltara una la lectura lanza y el mensaje
  se reintenta. El mapper, como con todos los tipos, sirve la clave con `null` si una fila guardada no la tuviera.
- **Los nombres se guardan.** La regla general de la campana es guardar ids y resolver nombres al leer, porque un miembro se renombra. Aquí no
  hace falta: `Project.Name` no tiene método para cambiarlo y el hito sale de lo congelado al aprobar. `ProjectQuotationScopeSubmitted` y
  `HrExitExamRequired` ya guardan nombres.
- **Sin montos.** El evento no los trae y la campana no los agrega: el permiso se revisa al crear el aviso y no al leerlo, así que una cifra
  seguiría visible para quien pierda el permiso después.

### Destinatarios

`ProjectsInAppConsumer` resuelve el puerto en **un scope propio por mensaje** (`IServiceScopeFactory`), como `ConversationsPushConsumer`:
`TenantRoleCatalog` recuerda los roles durante su scope, y el del tick dura todo un lote. La lectura ocurre en `BuildAsync`, antes de abrir la
transacción de Notifications. Si falla, lanza: el reclamo vence y el mensaje se reintenta.

- Se consulta con el `tenantId` del evento y nada más (CA-3).
- **Sin tope de destinatarios.** El tope de 200 del push de conversaciones no se copia: CA-1 dice «cada miembro».
- **Nadie con el permiso:** lista vacía, mensaje procesado y sin aviso. No es un error.
- No se excluye a nadie por ser quien lo causó: el cobro lo crea el proceso, no una persona.

### Evento repetido

La clave es el **cobro**, no el mensaje. El mismo mensaje entregado dos veces lo para el inbox; el mismo hecho en otro mensaje (id distinto) lo
para el índice único. El proceso nunca vuelve a marcar un hito que ya tuvo un cobro (640), así que un cobro equivale a un hito de un proyecto. La
clave no usa sólo `milestoneId`, porque los ids de hito se repiten entre cotizaciones (`.claude/rules/projects.md`).

Si alguien borra el aviso leído, la fila queda con `dismissed_at` y un evento repetido tampoco lo revive. Si entre un evento y su repetición
alguien recibe el permiso, a esa persona sí le llega: es su primer aviso.

### Guardas de la empresa

- **Eliminación pedida:** ya la pone `InAppOutboxConsumer` con el `tenantId` del evento. Sólo se agrega la prueba.
- **Módulo apagado o empresa suspendida:** no se agrega guarda. El productor ya no crea el cobro ni el evento en esos casos (`TenantSweep` y
  `ITenantDirectory.GetStatusAsync`, 640). Queda la ventana de segundos entre el evento y su lectura; ningún otro consumidor de la campana la
  cubre, el cobro ya existe y el aviso es cierto. *Para ver en Code Review.*

### Lo que no hace

- **No se resuelve solo.** Facturar, pagar o anular el cobro no cierra el aviso: Proyectos no publica eventos de esos cambios, el contrato no lo
  pide y `ProjectTimerRunningLong` tampoco se cierra. *Para ver en Code Review.*
- **Sin push, correo ni WhatsApp.** El push sólo sale de filas de `push_deliveries`, que este consumidor no escribe; `PushRecipientGate` no
  cambia de reglas. No existen preferencias por tipo de aviso.
- **Un hito marcado a mano no avisa:** no publica el evento.

### Contrato y despliegue

- Aditivo: un `kind` más. `POST …/notifications/read-by-resource` lo acepta sin cambios, porque valida contra los nombres del enum.
- **Durante el rollout**, un pod viejo no reclama el evento (no está en sus `EventNames`), pero no sabe leer una fila con el `kind` nuevo: la
  lista de la campana de ese miembro fallaría en ese pod hasta que se retire. Es la misma ventana de cada `kind` anterior; se deja escrita en el
  README. En un rollback posterior al primer aviso pasa lo mismo hasta volver a subir la versión.
- **Primer despliegue:** la primera corrida de la 640 cobra todos los hitos ya vencidos sin tocar. Saldrá un aviso por hito para cada
  destinatario, de una vez. *Para ver en Code Review.*

### Alternativas descartadas

- **Camino corto: avisar sólo a quien tenga el rol `admin`,** o leer `tenancy.memberships` por SQL desde Notifications. Deja por fuera los roles
  propios que conceden el permiso y se salta el puerto.
- **Copiar por tercera vez el ciclo de `PushRecipientGate` y `WmsMemberDirectory`.** Es menos código hoy y tres copias mañana; se extrae.
- **Agregar el método a `IPushRecipientGate`.** Evita un puerto, pero ese es la compuerta del push y este aviso no tiene push.
- **Usar `IWmsMemberDirectory`, que recibe cualquier permiso.** Ata la campana de Proyectos al módulo WMS.
- **Que Proyectos resuelva los destinatarios y publique un mensaje por miembro** (como Hr y Wms). Cambia el evento de la 640, ya mergeado, y
  mete lecturas de Tenancy en la transacción que tiene tomado el candado del consecutivo.
- **Un consumidor nuevo.** `ProjectsInAppConsumer` ya es el de Proyectos.
- **Usar el id del mensaje como clave.** Un evento republicado con otro id duplicaría el aviso (rompe CA-2).
- **Resolver los nombres al leer.** Agrega un puerto y una consulta por página para valores que no cambian.

Decisión abierta para el owner: ninguna.

## 3. Código a imitar

`N` es `src/Modules/Notifications`.

| Pieza nueva | Se imita de |
| --- | --- |
| `InAppNotificationKind.ProjectMilestoneDue` | `ProjectTimerRunningLong`, en `N/Modules.Notifications.Domain/InAppNotificationKind.cs` |
| `ProjectMilestoneEvents` | `N/Modules.Notifications.Application/ProjectTimerEvents.cs` |
| `IProjectBillingNoticeRecipients` | `IPushRecipientGate.ListConversationReadersAsync`, en `N/Modules.Notifications.Application/Push/IPushSender.cs` |
| Las claves en el mapper | El caso `ProjectTimerRunningLong` de `N/Modules.Notifications.Application/InApp/InAppNotificationMapper.cs` |
| La construcción de la entrada | `BuildTimerRunningLong`, en `N/Modules.Notifications.Infrastructure/InApp/ProjectsInAppConsumer.cs` |
| Resolver destinatarios en un scope propio | `ReadersAsync`, en `N/Modules.Notifications.Infrastructure/InApp/ConversationsPushConsumer.cs` |
| Guardar una dependencia que también va a la clase base | El campo `_logger` de `N/Modules.Notifications.Infrastructure/InApp/PayrollInAppConsumer.cs` |
| `ActiveMembersWithPermission` | El cuerpo de `ListWithPermissionAsync`, en `src/Bootstrapper/WmsMemberDirectory.cs` |
| `ProjectBillingNoticeRecipients` | `src/Bootstrapper/HrBirthdayAccess.cs` (adaptador pequeño de Notifications con un permiso de otro módulo) |
| Su registro | `AddNotificationsModuleAdapters`, en `src/Bootstrapper/Registration/NotificationsRegistration.cs` |
| Prueba de paridad del nombre | `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectTimerEventParityTests.cs` |
| Prueba de que el puerto resuelve | `ThePushPortsResolve`, en `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` |
| Pruebas de destinatarios | `AMemberWithoutConversationReadIsNotARecipient` y `NeverPushesAMemberOfAnotherTenant`, en `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/ConversationPushTests.cs` |
| Prueba de la eliminación pedida | La que usa `RequestTenantDeletionAsync`, en `InAppConversationsTests.cs` de la misma carpeta |
| Dejar la evidencia | `TheCatalogMarksWhatTheCallerCanGrant`, en `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/AuthorizationCatalogApiTests.cs` (usa `tests/Shared/ApiEvidence.cs`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: todo se consulta por `tenantId`; no inventar; TDD con evidencia literal de RED y GREEN; las APIs son para la pantalla y el
  motivo se escribe junto al dato; los `.cs` se editan con la herramienta de edición; `docs/estado.md` no se toca en la rama.
- `.claude/rules/wms.md`: «un puerto nuevo obliga a tocar `CompositionRootTests`»; un `kind` con push se agrega a la compuerta (este no lleva).
  El mismo punto describe a `ListConversationReadersAsync` como copia de Wms: se corrige al extraer.
- `.claude/rules/projects.md`: los ids de hito se repiten entre cotizaciones; el proceso no vuelve a marcar un hito con cualquier cobro; el
  dinero no sale por fuera de `projects.billing.manage`.
- `.claude/rules/tenancy-y-servicios.md`: «La guarda de eliminación»: un consumidor del outbox que escribe filas de una empresa la lleva, con su
  prueba.
- `.claude/rules/infra-valkey-sesiones.md`: el aviso en vivo lleva ids, nunca texto. `InAppNotificationWriter` ya manda sólo `notificationId`.
- `.claude/rules/sql-entre-modulos.md`: no se lee ninguna tabla de otro módulo por nombre; el adaptador usa `TenancyDbContext`.
- `.claude/rules/build-y-despliegue.md`: no aplica ningún inventario. No hay hosted service nuevo: el consumidor ya lo drena
  `NotificationsDeliveryWorker`, y `MultiReplicaInventory` y `PeriodicWorkerGuardInventory` no cambian.
- `.claude/rules/pruebas-y-entorno-local.md`: `$env:Seed__Enabled = "false"`; integración sólo para lo que toca la base.

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `N/Modules.Notifications.Domain/InAppNotificationKind.cs` | `ProjectMilestoneDue`, al final, con su comentario |
| `N/Modules.Notifications.Application/ProjectMilestoneEvents.cs` (nuevo) | La copia del nombre del evento |
| `N/Modules.Notifications.Application/InApp/IProjectBillingNoticeRecipients.cs` (nuevo) | El puerto de los destinatarios |
| `N/Modules.Notifications.Application/InApp/InAppNotificationMapper.cs` | Las seis claves del `kind`, con la nota de por qué van nombres y no montos |
| `N/Modules.Notifications.Infrastructure/InApp/ProjectsInAppConsumer.cs` | Lee el evento y crea una entrada por destinatario; su `<summary>` explica la clave |
| `src/Bootstrapper/ActiveMembersWithPermission.cs` (nuevo) | El algoritmo compartido |
| `src/Bootstrapper/ProjectBillingNoticeRecipients.cs` (nuevo) | El adaptador del puerto |
| `src/Bootstrapper/PushRecipientGate.cs` | `ListConversationReadersAsync` delega en el algoritmo compartido |
| `src/Bootstrapper/WmsMemberDirectory.cs` | `ListWithPermissionAsync` delega en el algoritmo compartido |
| `src/Bootstrapper/Registration/NotificationsRegistration.cs` | Registra el adaptador |
| `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectMilestoneEventParityTests.cs` (nuevo) | Productor y campana usan el mismo nombre |
| `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` | El puerto nuevo resuelve |
| `tests/Modules/Notifications/Modules.Notifications.UnitTests/InAppProjectsKindsTests.cs` | Las claves que se sirven |
| `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppProjectMilestoneDueTests.cs` (nuevo) | Los criterios de aceptación y la evidencia |
| `README.md` | En «Hitos por fecha (tarjeta 640)»: el aviso, sus claves, destinatarios y rollout; se quita «Nadie lo consume todavía» |
| `.claude/rules/projects.md` | Una regla: los destinatarios salen del permiso, la clave es el cobro y el aviso no lleva montos. Suma a `paths` el consumidor y el adaptador |
| `.claude/rules/wms.md` | El punto del push de conversaciones nombra el algoritmo compartido en vez de «el mismo algoritmo» |

Proyectos de prueba con cambios: cuatro (`Bootstrapper.UnitTests`, `ArchitectureTests`, `Modules.Notifications.UnitTests` y
`Modules.Notifications.IntegrationTests`). De `Modules.Wms.IntegrationTests` sólo se corre una prueba que ya existe.

## 6. Pasos

Cada paso termina en un commit. Las pruebas de integración usan `InAppTestSupport` y `NotificationsDeliveryHarness`: `RegisterOwnerAsync` crea la
empresa con su dueño (`admin`), `SeedMemberAsync` un miembro con rol `advisor`, que no trae el permiso, `InsertOutboxAsync` el evento como lo
deja Proyectos y `DrainAsync` un tick de `notifications.in-app.projects`.

### Bloque 1: el contrato y los destinatarios (pasos 1 a 3)

1. **El nombre del evento.**
   - Prueba (RED de compilación, sin contenedores): `ProjectMilestoneEventParityTests`, con `TheProducerAndTheBellUseTheSameEventName`
     (`ProjectsEventNames.MilestoneDue` igual a `ProjectMilestoneEvents.Due`) y `BothCopiesAreTheNameInTheEventContract` (las dos iguales al
     literal `projects.milestone.due.v1`).
   - Cambio: `public static class ProjectMilestoneEvents { public const string Due = "projects.milestone.due.v1"; }`.
2. **El tipo y sus claves.**
   - Prueba (RED de compilación): `InAppProjectsKindsTests.MilestoneDueServesOnlyItsSixKeys`. La fila guardada trae las seis claves más
     `amount`. Se sirven exactamente `chargeId`, `dueOn`, `milestoneId`, `milestoneName`, `projectId` y `projectName`; `dueOn` es `2027-03-31`,
     `milestoneName` es «Cierre» y `amount` no sale.
   - Cambio: el valor del enum y su caso en `KeysOf`.
3. **Quién administra los cobros.** (prepara CA-1 y CA-3)
   - Primero, un refactor sin cambio de comportamiento: `ActiveMembersWithPermission.ListAsync(TenancyDbContext tenancy, IRolePermissionChecker
     permissions, Guid tenantId, string permission, CancellationToken cancellationToken)`, y las dos copias delegan. Lo cubren pruebas que ya
     existen, corridas antes y después: `ConversationPushTests.AnUnassignedConversationPushesEveryReaderOfTheTenant`,
     `ConversationPushTests.AMemberWithoutConversationReadIsNotARecipient` y
     `TaskSupervisorActionsApiTests.AssigneesOnlyListMembersWithThePermission`. Va en su propio commit `refactor:`.
   - Prueba (RED de compilación): `CompositionRootTests.TheProjectBillingNoticeRecipientsResolve`: el puerto resuelve a
     `ProjectBillingNoticeRecipients`.
   - Cambio: el puerto, el adaptador y su registro.

### Bloque 2: el aviso (pasos 4 a 7)

4. **Llega a quien administra cobros, y a nadie más.** (CA-1)
   - Prueba: `InAppProjectMilestoneDueTests.EveryActiveMemberWhoManagesBillingGetsOneEntryAndNobodyElse`. En la empresa hay cinco miembros: el
     dueño (`admin`); uno con un rol propio `cobranza`, sembrado en `"authorization".roles` con sólo `projects.billing.manage`; uno con `advisor`;
     uno `Suspended` con rol `admin`; y uno `Removed` con rol `admin`. Quedan exactamente dos entradas, la del dueño y la de `cobranza`, cada una
     con `kind` `ProjectMilestoneDue`, `resourceId` igual al cobro, las seis claves con sus valores literales, `dedupeKey`
     `project-milestone-due:{chargeId}` y el id del mensaje. Se publican dos `notificationsChanged`, uno por destinatario.
   - RED de aserción: compila, porque el paso 2 ya existe, y no hay entradas.
   - Cambio: `ProjectsInAppConsumer` agrega `ProjectMilestoneEvents.Due` a `EventNames` y construye las entradas con el puerto. `BuildAsync` pasa
     a `async`; los otros dos eventos no cambian.
   - Prueba: `WithNobodyToTellTheMessageIsProcessedWithNoEntry`: al dueño se le deja el rol `advisor`; cero entradas y `ProcessedAt` con valor.
     No se espera cambio de código.
5. **Un evento repetido no duplica.** (CA-2)
   - Pruebas:
     - `ARepublishedEventAddsNoSecondEntry`: con dos destinatarios, el mismo cuerpo entra en dos mensajes con id distinto. Quedan dos entradas y
       dos avisos en vivo, y el segundo mensaje queda procesado.
     - `TheSameMilestoneIdInAnotherProjectNotifiesToo`: dos eventos con el mismo `milestoneId` y distintos proyecto y cobro dejan dos entradas
       para el dueño.
   - Cambio: no se espera ninguno. Para el RED se corre una vez con `record.Id` como clave (falla la primera) y otra con `milestoneId` (falla la
     segunda); se guarda la salida y se deshace.
6. **Otra empresa no se entera, y una que se elimina tampoco.** (CA-3)
   - Pruebas:
     - `AnotherTenantGetsNothing`: dos empresas, cada una con su dueño `admin`; el evento es de la primera. La segunda no tiene entradas y nadie de
       ella recibe `notificationsChanged`.
     - `ATenantBeingDeletedGetsNothing`: la eliminación se pide con `TenantDeletionTestSupport.RequestTenantDeletionAsync`; cero entradas, cero
       avisos en vivo y el mensaje procesado.
   - Cambio: no se espera ninguno. Para el RED de la primera, el adaptador se corre una vez sin filtrar por tenant y se deshace. La segunda fija una
     guarda que ya existe en la clase base; se dice así en la evidencia, sin fingir un RED.
7. **Lo que ve la pantalla, y los documentos.** (CA-1)
   - Prueba: `TheBellServesTheMilestoneNoticeToWhoManagesBilling`. Tras drenar el evento, el dueño pide
     `GET /api/v1/tenants/{tenantId}/notifications`: 200, `unreadCount` 1 y un ítem con `kind` `ProjectMilestoneDue`, `readAt` y `resolvedAt` nulos
     y las seis claves. El miembro `advisor` pide la misma ruta: 200, cero ítems y `unreadCount` 0.
   - Evidencia: esta prueba deja `TestResults/evidencia/InAppProjects_milestone_due_notice.json` con la petición y la respuesta del dueño, por
     `ApiEvidence.WriteAsync("InAppProjects_milestone_due_notice.json", request, null, response)`. Los datos son de la siembra: proyecto «Portal de
     pacientes», hito «Cierre», `dueOn` `2027-03-31`.
   - Cambio: no se espera ninguno en el código. Después, `README.md`, `.claude/rules/projects.md` y `.claude/rules/wms.md`.

Al final del bloque 2 se corren completas `InAppProjectMilestoneDueTests` e `InAppProjectsTests` (los otros dos avisos de Proyectos siguen igual).
El gate lo corre la sesión que cierra la rama. Al cerrar, las seis claves de `data` se comentan en la tarjeta 642
(<https://trello.com/c/eVxTGItr>).

### Desviaciones registradas al implementar

- **Archivos de prueba fuera de «Archivos»** (`InAppTestSupport.cs`, `InAppProjectsTests.cs` e `InAppPayrollTests.cs`): la revisión pidió dejar
  un solo `KeysOf` en vez de una tercera copia.
- **Una prueba más,** `IfTheRecipientsCannotBeReadTheMessageIsRetriedAndNothingIsLost`: envuelve al adaptador real con un interruptor sólo
  para provocar el fallo; el reintento usa el adaptador real.
- **`ProjectsMemberDirectory.ListEligibleAsync` conserva su copia del ciclo:** acepta uno de dos permisos y devuelve membresías. Va en la
  tarjeta <https://trello.com/c/KZvHAcOb>.
- **Aviso del gate «Requiere autorización del owner»:** por `CompositionRootTests.cs`, que sólo suma la prueba del puerto (paso 3).

## 7. Atajos prohibidos

Se aplica la regla de `docs/atajos.md` del plugin; esta tarjeta no trae ningún atajo aprobado. Los que tientan:

- Avisar a los `admin`, o comparar nombres de rol, en vez de preguntar por el permiso.
- Copiar otra vez el ciclo de membresías y permisos.
- Leer `tenancy.memberships` o `"authorization".roles` por SQL desde Notifications, o referenciar Projects o Tenancy.Infrastructure desde ahí.
- Escribir el literal `projects.billing.manage` en vez de `ProjectsPermissions.BillingManage`.
- Usar el id del mensaje, o sólo el `milestoneId`, como clave.
- Copiar el tope de 200 destinatarios, o recortar la lista en silencio.
- Un `catch` que devuelva una lista vacía si falla la lectura de miembros: el aviso se perdería sin rastro. Debe lanzar para que se reintente.
- Cambiar el evento o el productor de la 640.
- Agregar montos, el número del cobro o el cliente a `data`.
- Probar los destinatarios con un doble de `IProjectBillingNoticeRecipients`: la prueba seguiría en verde con el adaptador roto.
- Una prueba de otra empresa donde esa empresa no tenga a nadie con el permiso: pasaría sin aislamiento.
- Insertar el valor nuevo en medio del enum.
- Evidencia tomada a mano: el `.json` lo deja la prueba.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- El reparto de métodos privados dentro de `ProjectsInAppConsumer` y los textos de los comentarios.
- Si `ActiveMembersWithPermission` devuelve los ids o las membresías, mientras las dos copias queden delegando y el permiso se pregunte una vez
  por combinación de roles.
- Cómo se siembran el rol `cobranza` y los estados de las membresías (SQL en la prueba, como hace `ConversationPushTests`, o la ruta de roles).
- Los ayudantes privados de la clase de pruebas nueva y el orden de las claves en el JSON.
- La redacción del README y de las reglas, mientras digan lo que pide «Archivos».
