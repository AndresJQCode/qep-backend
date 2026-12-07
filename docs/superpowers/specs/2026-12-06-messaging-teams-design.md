# Equipos de la bandeja y conversaciones abiertas de cada asesor en `GET messaging/assignees`

- Tarjeta: https://trello.com/c/16VCWOo0 (`[backend]`).
- Rama `feature/messaging-teams`, desde `develop` `9b939ad78`.
- Estado del spec: **propuesta, sin aprobar**. Trae contrato HTTP nuevo, tablas nuevas, un permiso nuevo y un cambio en
  `tests/ArchitectureTests/` (el conteo de permisos de `CompositionRootTests`): vuelve al owner antes de implementar
  (ver § Decisiones pendientes del owner).

## 1. Qué y por qué

Pedido (copia literal del título de la tarjeta):

> [backend] Rol y conversaciones abiertas de cada asesor en `GET messaging/assignees`

Decisión del owner sobre la tarjeta (2026-12-06, copia literal):

> Cambiar: no usar role, crear funcionalidad para que se pueda crear equipos

El rediseño de la app Android, al transferir una conversación, muestra bajo cada asesor «Ventas · 4 abiertas» para
elegir a quién pasarla, y oculta la parte que venga nula. Hoy `GET /api/v1/tenants/{tenantId}/messaging/assignees`
devuelve sólo `{ memberId, displayName, isMe }` (`AssigneeItemDto`, `Modules.Messaging.Application/IMessagingAssignees.cs`).
El owner descartó usar el rol de la membresía como «equipo»: hay que crear los equipos como concepto propio (alta,
edición, borrado y quién pertenece) y exponer el equipo y las conversaciones abiertas de cada persona en `assignees`.
«Abiertas» = conversaciones `Open` asignadas a esa persona (recomendación aceptada al pasar la tarjeta).

Lo verificado en el código (`develop` `9b939ad78`), contra lo que dice la tarjeta:

- `AssigneeDto(Guid MemberId, string DisplayName)` en `IMessagingAssignees.cs` y `AssigneeItemDto(MemberId, DisplayName, IsMe)`
  como ítem de la respuesta: **coincide**.
- Ruta `GET …/messaging/assignees` con `messaging.conversation.manage` (`MessagingEndpoints.cs:295`, `ListAssignees.cs`):
  **coincide**. La lista la arma el adaptador `src/Bootstrapper/MessagingAssignees.cs` (Tenancy + Identity + Authorization):
  membresías `Active` cuyos roles conceden `messaging.conversation.manage`, ordenadas por nombre.
- «Equipo» no existe en ningún módulo: **coincide**. Lo confirma además el comentario de `AgentHandoff`
  (`Modules.Ai.Domain/AgentConfig.cs:100`: «"Equipo" no existe en el código (P-9)»). Lo único con «Team» en el nombre es
  la productividad de WMS (`TeamProductivity*`), que es otra cosa.
- `ConversationStatus` es `Open | Resolved` (`MessageEnums.cs`); la definición de «abiertas mías» ya existe en el contador
  `mine` de la bandeja (`ConversationQueries.CountsAsync`: `AssignedMemberId == memberId && Status == Open`, D-A10).

Criterios de aceptación:

1. Un usuario con el permiso nuevo `messaging.team.manage` crea un equipo con nombre (1 a 60 caracteres, recortado) y la
   lista de personas que lo forman; lo edita (nombre y personas, reemplazo completo) y lo borra.
2. El nombre es único por tenant sin distinguir mayúsculas: repetirlo es `409 messaging.team.name_taken`, también cuando
   dos altas compiten (lo arbitra el índice, traducido por nombre).
3. Sólo pueden ser miembros las personas que hoy aparecen en `GET /messaging/assignees` del tenant (membresía activa que
   puede atender conversaciones). Otra persona —de otro tenant, suspendida o sin `messaging.conversation.manage`— es
   `422 validation.failed` con la clave `MemberIds` en `errors`. Una persona puede estar en varios equipos (D2).
4. Editar y borrar exigen `If-Match` con la versión vista: sin él `428 precondition.if_match_required`; con una versión
   vieja `412 concurrency.conflict`. Un equipo inexistente o de otro tenant, dentro de la ruta del tenant, es
   `404 messaging.team.not_found`. Borrar un equipo borra su pertenencia en la misma transacción.
5. `GET /messaging/teams` (con `messaging.conversation.read`) devuelve los equipos por nombre, cada uno con sus personas
   vigentes por nombre, y la lista de personas elegibles para el formulario. Una persona que perdió el acceso no se
   muestra y su fila se limpia en el siguiente guardado de ese equipo.
6. Sin el permiso, en otro tenant o con Mensajería apagada, la escritura responde 403 (nunca 404); la política del
   permiso está registrada (sin ella el síntoma sería 500).
7. Crear, editar, borrar y cambiar las personas de un equipo dejan su fila en `audit.entries` en la misma transacción.
8. Cada ítem de `GET /messaging/assignees` trae además `teams` (lista de `{ teamId, name }` por nombre, **vacía** si no
   está en ninguno) y `openConversations` (entero, **0** si no tiene), calculados con una consulta agrupada por cada
   dato, sin N+1, sólo del tenant de la ruta.
9. La migración sólo crea tablas e índices: su `Up` no borra ni reescribe datos.

Prototipo: ninguno

Necesidad: https://trello.com/c/DV9JQOol

## 2. Diseño

### Módulo dueño: Messaging (D1)

Los equipos viven en **Messaging**, en su schema (`messaging.teams`, `messaging.team_members`), con el mismo patrón que
los horarios de atención (`BusinessHoursSchedule` + `ConnectionBusinessHours`): un agregado con nombre único por tenant
y una tabla de asignación que el `PUT` reemplaza completa. `member_id` es referencia blanda a la membresía de Tenancy
(otro schema), como ya lo son `conversations.assigned_member_id` y `quick_reply_orders.member_id`
(`QuickReplyOrderRecord.cs`).

Por qué ahí: el único consumidor es la bandeja (transferir); la lista de quién puede ser miembro ya existe como puerto de
Messaging (`IMessagingAssignees`); y `ListAssigneesHandler` puede leer sus propias tablas sin cruzar módulos, sin tocar
el adaptador de Bootstrapper ni `AssigneeDto`, que consumen también Automations (`AutomationMembers`), Ai (`AiMembers`)
y el webhook (`WebhookDeliveryProcessor`). No aparece ninguna referencia nueva entre módulos.

### Piezas, por capa

| Capa | Pieza | Patrón del repo |
| --- | --- | --- |
| Domain | `Team` (Id, TenantId, Name, CreatedAt, UpdatedAt, Version; `Create`, `Update`, `NormalizeName`, `NameMaxLength = 60`) | agregado con invariantes y versión, como `BusinessHoursSchedule` / `ResolutionReason` |
| Domain | `TeamMember` (TeamId, MemberId, TenantId, AddedAt; `Create`) | fila de asignación, como `ConnectionBusinessHours` |
| Domain | `MessagingErrorCodes.TeamNotFound`, `TeamNameInvalid`, `TeamNameTaken` | códigos por prefijo de recurso |
| Application | `MessagingPermissions.TeamManage = "messaging.team.manage"` | constante + política (dos mitades) |
| Application | `ITeamRepository` (en `TeamPorts.cs`) | puerto con tracking, todo método recibe `tenantId` (`IBusinessHoursRepository`) |
| Application | `Teams.cs`: DTOs, `SaveTeamRequest`, comandos, `SaveTeamRequestValidator`, `TeamMessages`, `TeamSupport`, `List/Create/Update/DeleteTeamHandler` | CQ propio + FluentValidation + auditoría atómica, como `BusinessHours.cs` |
| Application | `IMessagingAuditRecorder.RecordTeam` + `MessagingAuditActions.Team*` | auditoría atómica (`IAuditRecorder` del productor) |
| Application | `IConversationQueries.CountOpenByAssigneeAsync` | lectura agregada de la bandeja, como `CountsAsync` |
| Application | `AssigneeItemDto` + `AssigneeTeamDto`; `ListAssigneesHandler` enriquecido | BFF: el handler compone lo que la pantalla dibuja |
| Infrastructure | `MessagingDbContext.ConfigureTeams`, `TeamNameIndex`; `TeamRepository`; `MessagingSaveChanges` (409 por nombre de índice); `MessagingAuditRecorder.RecordTeam`; `ConversationQueries.CountOpenByAssigneeAsync`; migración `AddTeams` | traducción por nombre de índice en Infrastructure; índice por expresión en SQL de la migración |
| Api | `TeamEndpoints.MapTeamEndpoints` bajo el grupo de Messaging | `BusinessHoursEndpoints` (`If-Match` con `MessagingEndpoints.RequireVersion`) |
| Bootstrapper | handlers en DI, permiso en el rol de sistema `admin`, `PermissionDefinition` con `Shape`, política en `AddAuthorization` | `QepServiceCollectionExtensions` |

Toda escritura pasa por `MessagingAuthorization.EnsureAsync(..., MessagingPermissions.TeamManage, ...)` antes de tocar
nada (403 con código, módulo incluido) y valida después; el `SaveChanges` va por `IMessagingUnitOfWork`, que traduce
por `MessagingSaveChanges`.

**Pertenencia (`TeamSupport.ApplyMembersAsync`)**, calcada de `BusinessHoursSupport.ApplyConnectionsAsync`:

1. `eligible = await assignees.ListAsync(tenantId)`; si algún `memberId` pedido no está, `ValidationException` con
   `MemberIds` (`TeamMessages.UnknownMember`).
2. Las filas del equipo cuyo miembro ya no es elegible se borran (limpieza de huérfanas, no cuenta como cambio auditado).
3. Las filas de elegibles que no vienen se borran; las que faltan se agregan con `TeamMember.Create`. Si algo de esto
   pasó, `changed = true` → `RecordTeam(..., TeamMembersChanged, ...)`.
4. Devuelve los miembros vigentes (`TeamMemberDto`) ordenados por `DisplayName` con
   `StringComparer.CurrentCultureIgnoreCase` (el mismo comparador de `MessagingAssignees.ListAsync`).

**`openConversations` sin N+1:** `IConversationQueries.CountOpenByAssigneeAsync(Guid tenantId, CancellationToken)` →
`IReadOnlyDictionary<Guid, int>`, una sola sentencia:

```sql
SELECT assigned_member_id, count(*)
  FROM messaging.conversations
 WHERE tenant_id = @tenant AND status = 'Open' AND assigned_member_id IS NOT NULL
 GROUP BY assigned_member_id
```

(en LINQ, `GroupBy(c => c.AssignedMemberId)` sobre `AsNoTracking()`, como `CountsAsync`). La sirve
`IX_conversations_tenant_assignee_status_activity` (parcial `assigned_member_id IS NOT NULL`). Es la misma definición
que `mine` de `/conversations/counts`, así que el número que ve quien transfiere coincide con la pestaña «Mías» del
asesor.

**Equipos de cada persona sin N+1:** `ITeamRepository.ListMembershipsAsync(tenantId)` →
`IReadOnlyList<TeamMembershipRow>(Guid MemberId, Guid TeamId, string TeamName)`, un `JOIN` de `team_members` con `teams`
filtrado por `tenant_id`, sin tracking.

`ListAssigneesHandler` queda: autorización (sin cambio) → `assignees.ListAsync` → `teams.ListMembershipsAsync` →
`conversations.CountOpenByAssigneeAsync` → `caller.FindAsync` → compone. Tres viajes fijos más el del adaptador, sin
importar cuántas personas haya.

### Contrato HTTP propuesto

Todas bajo `/api/v1/tenants/{tenantId:guid}/messaging`. El 422 de validación es `validation.failed` con el mapa `errors`
(`ApiExceptionHandler`); las claves van tal cual el nombre de la propiedad, como en horarios (`Name`, `MemberIds`).

**`GET /assignees`** (sin cambio de ruta ni permiso: `messaging.conversation.manage`). Campos nuevos, aditivos:

```json
{
  "items": [
    {
      "memberId": "…",
      "displayName": "Ana Pérez",
      "isMe": false,
      "teams": [ { "teamId": "…", "name": "Ventas" } ],
      "openConversations": 4
    }
  ]
}
```

`teams` viaja siempre (vacío si no está en ninguno) y ordenado por nombre; `openConversations` siempre (0 si no tiene).
La app arma «Ventas · 4 abiertas»; con varios equipos los une (`Ventas, Soporte`); con `teams` vacío oculta esa parte.
El motivo va en el XML-doc del DTO (regla BFF del repo).

**`GET /teams`** — `messaging.conversation.read` (como `GET /business-hours` y `GET /quick-replies`).

```json
{
  "items": [
    {
      "id": "…",
      "name": "Ventas",
      "members": [ { "memberId": "…", "displayName": "Ana Pérez" } ],
      "updatedAt": "2026-12-06T15:00:00Z",
      "version": 3
    }
  ],
  "people": [ { "memberId": "…", "displayName": "Ana Pérez" } ]
}
```

`people` son las personas elegibles (`IMessagingAssignees.ListAsync`) para que el formulario dibuje las casillas sin
otra llamada (mismo criterio que `BusinessHoursListDto.Connections`). `items` por nombre; `members` sólo vigentes.

**`POST /teams`** — `messaging.team.manage`. Cuerpo `SaveTeamRequest { "name": "Ventas", "memberIds": ["…"] }` (todo
opcional en el record para que lo que falte salga 422 y no 400 del binder). `201` con `TeamDto` y `Location`
`…/messaging/teams/{id}`. Errores: `409 messaging.team.name_taken`; `422 validation.failed` (`Name`, `MemberIds`).

**`PUT /teams/{teamId:guid}`** — `messaging.team.manage`, `If-Match` con la versión. Mismo cuerpo; reemplaza nombre y
personas. `200` con `TeamDto` (versión nueva). Errores: `404 messaging.team.not_found`, `409 name_taken`,
`412 concurrency.conflict`, `422 validation.failed`, `428 precondition.if_match_required`.

**`DELETE /teams/{teamId:guid}`** — `messaging.team.manage`, `If-Match`. `204`. Errores: `404 not_found`, `412`, `428`.

Comunes a las escrituras: `403 authorization.denied` sin permiso o en otro tenant, `403 tenancy.module_not_enabled` con
Mensajería apagada.

Validación (`SaveTeamRequestValidator`, textos tuteando en `TeamMessages`):

| Clave | Regla | Mensaje propuesto |
| --- | --- | --- |
| `Name` | no vacío tras `Trim`, ≤ 60 | «Escribe un nombre de hasta 60 caracteres.» |
| `MemberIds` | no `null` | «Envía la lista de personas, aunque esté vacía.» |
| `MemberIds` | sin repetidos | «Cada persona se elige una sola vez.» |
| `MemberIds` | todas elegibles (en el handler, contra `IMessagingAssignees`) | «Una de las personas no puede atender conversaciones en este negocio.» |

`Team.Create/Update` repiten la regla del nombre como última defensa (`422 messaging.team.name_invalid`, sin `errors`).

Auditoría (`resource_type = "team"`): `messaging.team.created`, `messaging.team.updated`, `messaging.team.deleted`,
`messaging.team.members_changed` (sólo si cambió la pertenencia viva, como `connections_assigned`).

### Datos (migración `AddTeams`, aditiva)

```text
messaging.teams
  id uuid PK, tenant_id uuid NOT NULL, name varchar(60) NOT NULL,
  created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL, version bigint NOT NULL (token de concurrencia)
  UNIQUE INDEX "IX_teams_tenant_name" ON messaging.teams (tenant_id, lower(name))   -- por SQL, como IX_business_hours_tenant_name

messaging.team_members
  team_id uuid NOT NULL, member_id uuid NOT NULL, tenant_id uuid NOT NULL, added_at timestamptz NOT NULL
  PK "PK_team_members" (team_id, member_id)
  FK "FK_team_members_team" team_id → messaging.teams(id) ON DELETE CASCADE
  INDEX "IX_team_members_tenant_member" (tenant_id, member_id)
```

`Up`: sólo `CreateTable`, `CreateIndex` y el `CREATE UNIQUE INDEX` por SQL. `Down`: `DROP INDEX` y `DropTable` (permitido
en `Down`). Aditiva para el rollout: los pods viejos no leen estas tablas.

### Alternativas descartadas

- **Camino corto: el rol de la membresía como equipo.** Lo rechazó el owner («no usar role»).
- **Equipos en Tenancy (junto a la membresía).** Serían reutilizables por otros módulos, pero obligan a un puerto nuevo de
  Tenancy, a cambiar el adaptador `MessagingAssignees` y `AssigneeDto` (con tres consumidores más) y a una pantalla de
  administración fuera de Mensajería, para un concepto que hoy sólo usa la bandeja. Queda como D1 por si el owner quiere
  equipos de toda la empresa.
- **Un solo equipo por persona (`team: { … } | null`).** Encaja literal con «Ventas · 4 abiertas», pero una persona que
  atiende ventas y soporte no se podría representar, y pasar después a lista cambia el contrato. Queda como D2.
- **Contar abiertas con una consulta por persona, o cargando las conversaciones.** N+1 / memoria; descartado.
- **Guardar el conteo en una columna de la membresía o del equipo.** Desnormalización que hay que mantener en cada
  tomar, transferir, resolver y reabrir; el `GROUP BY` sobre el índice parcial ya es barato.
- **Endpoints de pertenencia aparte (`POST/DELETE /teams/{id}/members/{memberId}`).** El formulario guarda todo de una vez
  y repinta la colección entera (regla BFF «una colección que se edita vuelve entera»); el precedente es `ConnectionIds`
  de horarios.

### Rebanadas

Toda la parte backend cabe en **esta tarjeta**, en dos bloques de implementación (§ 6): A) equipos (dominio, datos,
permiso, CRUD) y B) `assignees` (`teams` + `openConversations`). B depende de A.

Tarjetas que se crean al cerrar la rama (con la skill `qcode-dev-ai:entregar-al-otro-repo`, sin escribir en esos repos):

- `[frontend]` Pantalla «Equipos» en la configuración de Mensajería (lista, alta, edición con casillas de `people`, borrado
  con confirmación; visible con `messaging.team.manage`), y opcionalmente mostrar `teams` / `openConversations` en el
  diálogo de transferir del SPA.
- `[android]` Mostrar «<equipos> · <N> abiertas» en el selector de transferir con los campos nuevos de `assignees`
  (la tarjeta de origen es https://trello.com/c/DV9JQOol).

Fuera de alcance (posible tarjeta futura, no se propone ahora): transferir a un equipo o que el bot/agente IA suelte la
conversación a un equipo (P-9 de `AgentHandoff`).

## 3. Código a imitar

| Pieza nueva | Modelo en el repo |
| --- | --- |
| `Team` | `src/Modules/Messaging/Modules.Messaging.Domain/BusinessHoursSchedule.cs` (nombre, versión, `Create`/`Update` que valida antes de asignar) y `ResolutionReason.cs` (`NormalizeName`) |
| `TeamMember` | `src/Modules/Messaging/Modules.Messaging.Domain/ConnectionBusinessHours.cs` |
| `ITeamRepository` | `src/Modules/Messaging/Modules.Messaging.Application/BusinessHoursPorts.cs` (`IBusinessHoursRepository`) |
| `Teams.cs` (DTOs, validador, `TeamSupport`, handlers) | `src/Modules/Messaging/Modules.Messaging.Application/BusinessHours.cs` (`ApplyConnectionsAsync`, `EnsureVersion`, `NotFound`, handlers con `If-Match`) y `QuickReplies.cs` (validador con mensajes tuteando) |
| `TeamEndpoints` | `src/Modules/Messaging/Modules.Messaging.Api/BusinessHoursEndpoints.cs` |
| `TeamRepository` | `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/BusinessHoursRepository.cs` |
| Configuración EF + constantes de índice | `MessagingDbContext.ConfigureBusinessHours` y `BusinessHoursNameIndex` (`MessagingDbContext.cs:118`, `:778`) |
| 409 por nombre de índice | rama `BusinessHoursNameIndex` de `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingSaveChanges.cs` |
| Migración con índice por expresión | `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/Migrations/20261021152644_AddBusinessHours.cs` |
| `RecordTeam` + acciones | `RecordBusinessHours` en `IMessagingAuditRecorder.cs` y `MessagingAuditRecorder.cs:102` |
| `CountOpenByAssigneeAsync` | `ConversationQueries.CountsAsync` (`src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/ConversationQueries.cs:112`) |
| `ListAssigneesHandler` enriquecido | el propio `ListAssignees.cs` y la composición de `ListBusinessHoursHandler` (`BusinessHours.cs:296`) |
| Permiso, rol `admin`, `PermissionDefinition`, política | entradas de `BusinessHoursManage` en `src/Bootstrapper/QepServiceCollectionExtensions.cs` (rol ~l.3630, definición ~l.4670, política ~l.5840) |
| Prueba del permiso | `CompositionRootTests.AdminCarriesBusinessHoursManageAndAdvisorDoesNot` |
| Pruebas de API | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/BusinessHoursApiTests.cs` y `AssigneesApiTests.cs` |
| Pruebas de persistencia | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/BusinessHoursPersistenceTests.cs` |
| Pruebas de dominio y validador | `tests/Modules/Messaging/Modules.Messaging.UnitTests/BusinessHoursScheduleTests.cs`, `QuickReplyValidatorsTests.cs` |
| Prueba unitaria del handler | `tests/Modules/Messaging/Modules.Messaging.UnitTests/ListAssigneesHandlerTests.cs` |

Todas las piezas tienen modelo: no hay patrón ni capa nuevos.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: BFF (motivo escrito en el DTO; colección editada vuelve entera; colecciones
  siempre presentes), doble capa tenant + permiso con 403 nunca 404, permiso nuevo = constante + política,
  FluentValidation para texto libre aunque el dominio valide, mapeo central de errores, traducción de errores de base en
  Infrastructure por nombre de índice, auditoría en la misma transacción.
- `CLAUDE.md` § Reglas duras: el `Up` de una migración nunca borra datos; TDD con evidencia literal; no inventar;
  «Un cambio de arquitectura lo autoriza el owner antes del merge» (contrato HTTP nuevo sin spec aprobado y prueba de
  `tests/ArchitectureTests/` modificada).
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición, nunca `Set-Content`; `dotnet build | tail`
  esconde el exit code; subagente en worktree con rutas absolutas.
- `CLAUDE.md` § Verificación y § Ejecución de planes: TDD filtrado por nombre de prueba, sin gate del implementador; un
  implementador por bloque.
- `.claude/rules/messaging.md`: «cualquier `SaveChanges` fuera de `MessagingUnitOfWork` pasa por
  `MessagingSaveChanges.SaveAsync`»; la bandeja es Messaging, que no referencia Tenancy/Identity/Authorization salvo por
  puertos con adaptador en Bootstrapper (`IMessagingAssignees`).
- `.claude/rules/tenancy-y-servicios.md`: sólo `admin` es rol de sistema; un permiso nuevo en una plantilla (`advisor`)
  sólo llega a tenants nuevos; toda plantilla es subconjunto de `admin` (`EveryRoleTemplateIsASubsetOfAdmin`).
- `.claude/rules/build-y-despliegue.md`: migración expand/contract (ésta es aditiva) y generada con
  `dotnet ef migrations add AddTeams --project src/Modules/Messaging/Modules.Messaging.Infrastructure --context MessagingDbContext -o Persistence/Migrations`.
- `.claude/rules/pruebas-y-entorno-local.md`: harness de integración (`MessagingApiHarness`), un Postgres por clase.
- `.claude/rules/sql-entre-modulos.md`: **no aplica** (no se lee ninguna tabla de otro módulo por nombre).
- `.claude/rules/infra-valkey-sesiones.md`: **no aplica** (el permiso nuevo no cambia permisos efectivos en caliente;
  entra con el despliegue).

## 5. Archivos

Producción:

- `src/Modules/Messaging/Modules.Messaging.Domain/Team.cs` — crear: agregado del equipo (nombre normalizado, versión).
- `src/Modules/Messaging/Modules.Messaging.Domain/TeamMember.cs` — crear: fila de pertenencia equipo–membresía.
- `src/Modules/Messaging/Modules.Messaging.Domain/MessagingErrorCodes.cs` — modificar: `TeamNotFound`, `TeamNameInvalid`, `TeamNameTaken`.
- `src/Modules/Messaging/Modules.Messaging.Application/MessagingPermissions.cs` — modificar: `TeamManage` con su XML-doc.
- `src/Modules/Messaging/Modules.Messaging.Application/TeamPorts.cs` — crear: `ITeamRepository` y `TeamMembershipRow`.
- `src/Modules/Messaging/Modules.Messaging.Application/Teams.cs` — crear: DTOs, request, comandos, validador, mensajes, `TeamSupport`, cuatro handlers.
- `src/Modules/Messaging/Modules.Messaging.Application/IMessagingAuditRecorder.cs` — modificar: `RecordTeam` y `MessagingAuditActions.Team*`.
- `src/Modules/Messaging/Modules.Messaging.Application/IConversationQueries.cs` — modificar: `CountOpenByAssigneeAsync`.
- `src/Modules/Messaging/Modules.Messaging.Application/IMessagingAssignees.cs` — modificar: `AssigneeItemDto` con `Teams` y `OpenConversations`, `AssigneeTeamDto`.
- `src/Modules/Messaging/Modules.Messaging.Application/ListAssignees.cs` — modificar: compone equipos y abiertas.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingDbContext.cs` — modificar: `DbSet`s, `ConfigureTeams`, `TeamNameIndex`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingSaveChanges.cs` — modificar: `IX_teams_tenant_name` → `ResourceConflictException(TeamNameTaken)`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/TeamRepository.cs` — crear: implementación de `ITeamRepository`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/ConversationQueries.cs` — modificar: `CountOpenByAssigneeAsync`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingAuditRecorder.cs` — modificar: `RecordTeam`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/MessagingInfrastructureExtensions.cs` — modificar: registrar `ITeamRepository`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/Migrations/<ts>_AddTeams.cs` (+ `.Designer.cs`, `MessagingDbContextModelSnapshot.cs`) — crear/regenerar: tablas e índices.
- `src/Modules/Messaging/Modules.Messaging.Api/TeamEndpoints.cs` — crear: las cuatro rutas.
- `src/Modules/Messaging/Modules.Messaging.Api/MessagingEndpoints.cs` — modificar: `group.MapTeamEndpoints()`.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — modificar: handlers, permiso en `admin`, `PermissionDefinition`, política.
- `README.md` — modificar: subsección «Equipos» junto a «Horarios de atención» y los campos nuevos de `GET /messaging/assignees`.

Pruebas:

- `tests/Modules/Messaging/Modules.Messaging.UnitTests/TeamTests.cs` — crear: invariantes del agregado.
- `tests/Modules/Messaging/Modules.Messaging.UnitTests/TeamValidatorsTests.cs` — crear: reglas y claves de `errors`.
- `tests/Modules/Messaging/Modules.Messaging.UnitTests/ListAssigneesHandlerTests.cs` — modificar: equipos y abiertas.
- `tests/Modules/Messaging/Modules.Messaging.UnitTests/MessagingTestBed.cs` — modificar: `InMemoryConversationQueries.CountOpenByAssigneeAsync` (y un `InMemoryTeamRepository` si el handler lo necesita).
- `tests/Bootstrapper/Bootstrapper.UnitTests/CustomersConversationsTests.cs` — modificar: `StubConversationQueries` implementa el método nuevo.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TeamPersistenceTests.cs` — crear: índice, cascada, token de concurrencia.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TeamApiTests.cs` — crear: contrato HTTP y auditoría.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/AssigneesApiTests.cs` — modificar: `teams` y `openConversations` de punta a punta.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/MessagingApiHarness.cs` — modificar: `TeamsUrl`, `TeamPermissions`.
- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` — modificar: conteo de permisos +1 y `AdminCarriesTeamManageAndAdvisorDoesNot` (**requiere autorización del owner**).

## 6. Pasos

Bloque A — equipos (un implementador, un commit por paso). Bloque B — `assignees` (otro implementador o el mismo, después
de A). Cada RED se registra con su salida literal; cuando el fallo esperado es de compilación, la evidencia es el build.

**A1. Agregado `Team` y `TeamMember`** (criterio 1).
RED `TeamTests`:
- `CreateTrimsTheNameAndStartsAtVersionOne` — `Team.Create(tenant, "  Ventas ", now)` → `Name == "Ventas"`, `Version == 1`, `CreatedAt == UpdatedAt == now`.
- `AnEmptyOrTooLongNameIsNameInvalid` — `""`, `"   "`, `null` y 61 caracteres lanzan `MessagingDomainException` con `messaging.team.name_invalid`; 60 pasa.
- `UpdateRenamesAndBumpsTheVersion` — `Update("Soporte", later)` → `Name`, `UpdatedAt == later`, `Version == 2`.
- `ARejectedUpdateLeavesTheTeamAsItWas` — `Update("", later)` lanza y `Name`/`Version`/`UpdatedAt` no cambian.
- `TeamMemberCreateCarriesTheTeamTheMemberAndTheTenant`.
GREEN: `Team.cs`, `TeamMember.cs`, códigos en `MessagingErrorCodes`. Firmas:
`public static Team Create(Guid tenantId, string? name, DateTimeOffset now)`, `public void Update(string? name, DateTimeOffset now)`,
`public static string NormalizeName(string? name)`, `public static TeamMember Create(Guid teamId, Guid memberId, Guid tenantId, DateTimeOffset now)`.

**A2. Validador** (criterio 3, parte de forma).
RED `TeamValidatorsTests`:
- `TheNameIsRequiredAndUpTo60` — `errors` con clave `Name` para vacío y 61; ninguna para 60.
- `MemberIdsAreRequiredEvenIfEmpty` — `null` → clave `MemberIds`; `[]` válido.
- `ARepeatedMemberIsRejectedOnMemberIds`.
GREEN: `SaveTeamRequest(string? Name, IReadOnlyList<Guid>? MemberIds)`, `SaveTeamRequestValidator`, `TeamMessages` en `Teams.cs`.

**A3. Persistencia y migración** (criterios 2, 4 —cascada—, 9).
RED `TeamPersistenceTests` (con `MessagingDbContext` contra el contenedor):
- `TheNameIndexIgnoresCaseAndIsTranslatedByName` — dos equipos «Ventas» / «ventas» del mismo tenant: el segundo
  `SaveChanges` por `MessagingUnitOfWork` lanza `ResourceConflictException` con `messaging.team.name_taken`.
- `TheSameNameInAnotherTenantIsAllowed`.
- `DeletingATeamCascadesItsMembers` — borrar el equipo deja `team_members` sin sus filas.
- `AStaleVersionIsAConcurrencyConflict` — dos contextos cargan el equipo; el segundo `Update` + guardado lanza
  `RequestConcurrencyException` (`concurrency.conflict`).
- `ListMembershipsReturnsEveryTeamOfEachMemberOnlyForTheTenant` — `ListMembershipsAsync` trae `(MemberId, TeamId, TeamName)`
  de las dos tablas y nada de otro tenant.
GREEN: `ConfigureTeams` + `TeamNameIndex`, rama en `MessagingSaveChanges`, `ITeamRepository`/`TeamRepository`, registro en
DI, migración `AddTeams` (revisar a mano que el `Up` sólo crea). Firmas de `ITeamRepository`:
`Task<Team?> FindAsync(Guid tenantId, Guid id, CancellationToken)`, `Task<IReadOnlyList<Team>> ListAsync(Guid tenantId, CancellationToken)` (por nombre),
`Task<IReadOnlyList<TeamMember>> ListMembersAsync(Guid tenantId, Guid teamId, CancellationToken)`,
`Task<IReadOnlyList<TeamMembershipRow>> ListMembershipsAsync(Guid tenantId, CancellationToken)`,
`void Add(Team)`, `void Remove(Team)`, `void AddMember(TeamMember)`, `void RemoveMember(TeamMember)`.

**A4. Permiso** (criterio 6, mitad de composición). Requiere autorización del owner (modifica `tests/ArchitectureTests/`).
RED `CompositionRootTests.AdminCarriesTeamManageAndAdvisorDoesNot` — `"messaging.team.manage"`, presente en `admin`,
ausente en `advisor`, `billing` y `cashier`, categoría `Messaging`, `RequiredModules` vacío; y
`PermissionDiscoveryFindsEveryPermissionConstant` con el conteo +1 (hoy 142; verificar el número vigente al implementar).
GREEN: constante, entrada en el rol `admin`, `PermissionDefinition` («Administrar equipos», «Permite crear, editar y
borrar los equipos de la bandeja y elegir quién pertenece a cada uno.», `Shape = new("messaging.team", "Equipos", "manage")`)
y `.AddPolicy(MessagingPermissions.TeamManage, …)`.

**A5. Handlers y rutas** (criterios 1 a 7).
RED `TeamApiTests` (cada uno filtrado por nombre mientras se itera):
- `CreateReturnsTheTeamWithItsMembersByName` — `POST` 201, `Location`, `members` ordenados, `version == 1`; una fila
  `messaging.team.created` y una `messaging.team.members_changed` en `audit.entries`.
- `TheListBringsTheTeamsByNameAndThePeopleWhoCanReply` — `GET` con sólo `conversation.read`: `items` por nombre y `people`
  igual a `GET /assignees` (sin `isMe`).
- `ANameInUseIs409AndAnInvalidBodyIs422WithTheField` — 409 `messaging.team.name_taken` (sin distinguir mayúsculas);
  422 con `errors.Name` y con `errors.MemberIds` (`null` y repetido).
- `AMemberWhoCannotReplyIs422OnMemberIds` — membresía de otro tenant, suspendida y con rol `billing`: 422 `MemberIds`.
- `APersonCanBelongToSeveralTeams` — la misma persona en «Ventas» y «Soporte».
- `UpdateNeedsIfMatchAndReplacesTheMembers` — sin `If-Match` 428; versión vieja 412; con la vigente 200, nombre y
  personas reemplazados, `version + 1`, auditoría `updated` y `members_changed`.
- `ARenameWithoutMemberChangesIsNotAuditedAsMembersChanged`.
- `DeleteNeedsIfMatchAndRemovesTheMembers` — 428, 412, 204; el equipo y su pertenencia ya no están; auditoría `deleted`.
- `AMemberWhoLostAccessIsHiddenAndDroppedOnTheNextSave` — suspender a un miembro: `GET /teams` ya no lo muestra; el
  siguiente `PUT` borra su fila sin auditar `members_changed` si nada más cambió.
- `ManagingNeedsThePermissionTheTenantAndTheModule` — sin `messaging.team.manage`: `GET` 200, `POST/PUT/DELETE` 403;
  ruta de otro tenant 403; Mensajería apagada 403 `tenancy.module_not_enabled`.
- `AnUnknownTeamIs404` — `PUT` y `DELETE` sobre un id inexistente y sobre uno de otro tenant (en la ruta del propio): 404
  `messaging.team.not_found`.
GREEN: `Teams.cs` (handlers `ListTeamsHandler`, `CreateTeamHandler`, `UpdateTeamHandler(…ExpectedVersion…)`,
`DeleteTeamHandler`; `TeamSupport.ApplyMembersAsync(ITeamRepository, IMessagingAssignees, Guid tenantId, Team team, IReadOnlyList<Guid> memberIds, DateTimeOffset now, CancellationToken)`
→ `(IReadOnlyList<TeamMemberDto> Members, bool Changed)`), `RecordTeam`, `TeamEndpoints`, registro de handlers en
Bootstrapper, `TeamsUrl`/`TeamPermissions` en el harness. Al final del bloque, la clase `TeamApiTests` completa una vez.

**B1. Conteo de abiertas** (criterio 8, mitad `openConversations`).
RED `AssigneesApiTests.OpenConversationsCountOnlyOpenOnesAssignedToEachPerson` — sembrar para Beatriz 2 abiertas
asignadas + 1 resuelta asignada, 1 abierta sin asignar y 1 abierta de otro tenant asignada a una membresía de allá:
`openConversations` de Beatriz = 2, del owner = 0. (RED: el campo no existe.)
GREEN: `IConversationQueries.CountOpenByAssigneeAsync` + `ConversationQueries` (un `GroupBy`), fakes de
`MessagingTestBed.InMemoryConversationQueries` y `CustomersConversationsTests.StubConversationQueries`.

**B2. Equipos en `assignees`** (criterio 8, mitad `teams`).
RED `ListAssigneesHandlerTests`:
- `EachAssigneeCarriesItsTeamsByNameAndItsOpenConversations` — Ana en «Ventas» y «Soporte» con 4 abiertas → `teams`
  `[Soporte, Ventas]`, `openConversations == 4`.
- `AnAssigneeWithoutTeamsOrConversationsGetsAnEmptyListAndZero`.
- `TheHandlerAsksEachSourceOnce` — los fakes cuentan una llamada a `ListMembershipsAsync` y una a `CountOpenByAssigneeAsync`
  con tres personas (amarra el «sin N+1»).
RED `AssigneesApiTests.AssigneesCarryTheirTeamsAndOpenConversations` — de punta a punta con un equipo creado por la API.
GREEN: `AssigneeTeamDto(Guid TeamId, string Name)`, `AssigneeItemDto(..., IReadOnlyList<AssigneeTeamDto> Teams, int OpenConversations)`
con el motivo BFF en el XML-doc, y `ListAssigneesHandler` con `ITeamRepository` e `IConversationQueries` inyectados.
`OnlyActiveMembersThatCanReplyAreListedByName` sigue verde sin cambios de aserción.

**B3. Documentación.** README: subsección «Equipos» (tablas, rutas, permisos, errores, auditoría) con el formato de
«Horarios de atención», y los dos campos nuevos donde se describe `GET /messaging/assignees`. Commit `docs:`.

Cobertura: criterio 1 → A1, A5; 2 → A3, A5; 3 → A2, A5; 4 → A3, A5; 5 → A5; 6 → A4, A5; 7 → A5; 8 → B1, B2; 9 → A3.

## 7. Atajos prohibidos

- Usar el rol de la membresía (o un rol custom) como equipo: el owner lo rechazó.
- Contar las abiertas por persona en un bucle, o cargando conversaciones en memoria: una sola consulta agrupada.
- Cambiar `AssigneeDto` o `IMessagingAssignees` para meter equipos o conteos (rompe Automations, Ai y el webhook): se
  compone en `ListAssigneesHandler`.
- Validar `memberIds` con SQL a `tenancy`/`identity` o con otra regla de elegibilidad: se usa `IMessagingAssignees.ListAsync`.
- Arbitrar el nombre único sólo con una consulta previa, traducir `23505` sin mirar el nombre del índice, o hacerlo en
  Application.
- Un `SaveChanges` directo del `DbContext` fuera de `MessagingUnitOfWork` / `MessagingSaveChanges`.
- La constante del permiso sin su política en `AddAuthorization` (500 en vez de 403), o el permiso en `advisor` sin D3.
- Un `Up` que toque filas existentes, o meter `DELETE`/`UPDATE` de datos en la migración.
- Pruebas que sólo miran el status HTTP sin afirmar la auditoría, la pertenencia guardada o el conteo.
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- Nombres de métodos privados, de los fakes y de los records internos (`TeamMembershipRow` puede ser `record struct`).
- Si `TeamSupport` es `internal static` en `Teams.cs` o archivo aparte; el orden de los `[Fact]` dentro de cada clase.
- La redacción final de los mensajes de `TeamMessages` y de la `PermissionDefinition`, tuteando y sin cambiar su sentido.
- El timestamp de la migración y el nombre exacto de las propiedades de navegación (si las usa) de EF.
- Si `ListAssigneesHandlerTests` usa fakes propios o `MessagingTestBed`.

## Decisiones pendientes del owner

| # | Decisión | Recomendación | Alternativa |
| --- | --- | --- | --- |
| D1 | Módulo dueño de los equipos | **Messaging** (tablas `messaging.teams` / `team_members`): único consumidor la bandeja, sin cruces nuevos ni cambios a `AssigneeDto`, mismo patrón que horarios. | **Tenancy**: equipos de toda la empresa, reutilizables por Soporte, Préstamos o Pipeline; exige puerto nuevo, cambiar el adaptador de Bootstrapper y una pantalla fuera de Mensajería. |
| D2 | ¿Una persona en varios equipos? | **Sí**, y `assignees` lleva `teams: [{ teamId, name }]` (vacía si ninguno); la app une los nombres. Es lo usual en bandejas compartidas y no obliga a cambiar el contrato después. | **Uno solo**: `team: { teamId, name } \| null`, índice único `(tenant_id, member_id)`; encaja literal con «Ventas · 4 abiertas», pero pasar luego a varios cambia el contrato. |
| D3 | Permiso y roles de fábrica | **`messaging.team.manage`**, de núcleo, sólo en `admin` (como horarios, plantillas y respuestas rápidas: es configuración del negocio). Leer `GET /teams` con `messaging.conversation.read`. | También en la plantilla `advisor` (sólo llegaría a tenants nuevos), o leer `GET /teams` sólo con `manage`. |
| D4 | Borrar un equipo con personas | **Se permite** y borra la pertenencia en la misma transacción (el equipo no condiciona nada más todavía); la pantalla confirma. | Rechazar con `422 messaging.team.in_use` mientras tenga personas, como `business_hours.in_use`. |
| D5 | Quién puede ser miembro | **Sólo quien puede atender** (los mismos de `GET /assignees`); quien pierde el acceso se oculta y su fila se limpia al guardar el equipo. | Cualquier membresía activa del tenant, aunque no pueda responder conversaciones. |
| D6 | Autorización de arquitectura | Autorizar el cambio en `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` (conteo de permisos +1 y prueba nueva del permiso) y el contrato HTTP nuevo de este spec. | — (sin esta autorización la rama no se mergea). |

Confirmado al pasar la tarjeta (no pendiente): `openConversations` = conversaciones `Open` asignadas a la persona, la
misma definición que `mine` de `/conversations/counts`.
