# Permisos finos: vínculo de recursos de agenda, ticket vinculado por documento y techo de privilegios — diseño

Fecha: 2026-12-11, rediseñado el 2026-12-13 con las decisiones del owner · Repo: `qep-backend` · Rama: `fix/fine-grained-permissions`

Tarjeta (copia literal):

> [backend] Permisos finos: memberId de recursos de agenda, ticket anónimo vinculado por cédula y techo de privilegios en roles
> Origen: revisiones de Scheduling, Soporte y Tenancy, 2026-12-11. Severidad media. Plausible: verificar cada caso.
> Casos:
> 1. Scheduling: PUT /resources/{id} (Scheduling.Application/Resources.cs:146-185) deja que quien sólo tiene availability.manage cambie el memberId, es decir, el dueño de la agenda.
> 2. Soporte: FilePublicTicket.cs:602-615 vincula un ticket anónimo al cliente que tenga el documento tecleado. Cualquiera que conozca una cédula se hace pasar por ese cliente ante el asesor y bloquea su borrado.
> 3. Tenancy: no hay techo de privilegios. Se puede invitar a alguien como admin, y quien tiene roles.manage puede editar un rol para darle permisos que él mismo no tiene.
> Decisiones que pueden salir: el caso 2 puede ser comportamiento deseado; si al revisarlo resulta que sí, se deja documentado. El caso 3 puede requerir una decisión de producto: quién puede asignar admin. Si es así, mover a «Bloqueadas».

Respuesta del owner (2026-12-12, en la tarjeta <https://trello.com/c/gVKFHBu7>): «Aprobado», sobre las recomendaciones de D-1 y D-2.

## 1. Qué y por qué

Un permiso fino tiene que conceder sólo lo que dice. Hoy, quien administra la disponibilidad de una agenda puede cambiarle el dueño, y
quien administra miembros o roles puede conceder más de lo que tiene. Esta rama cierra el caso 1, documenta el caso 2 como decisión
del owner e implementa el caso 3 con el techo de privilegios que el owner aprobó.

### Verificación de los casos en el código

| Caso | Veredicto | Evidencia |
| --- | --- | --- |
| 1 | **Confirmado. Defecto.** | `UpdateResourceHandler` (`src/Modules/Scheduling/Modules.Scheduling.Application/Resources.cs:142-191`) deja pasar a quien tiene `availability.manage` sin `settings.manage` (`:146-150`), sólo exige que el recurso esté en su alcance (`:157-161`) y aplica `request.MemberId` sin mirar quién pide (`:170-185`). Dos caminos: un profesional (`scheduling_provider`, sin `agenda.read_all`) le cambia el miembro a **su** recurso, o lo deja en `null`; un gestor (`scheduling_manager`, con `agenda.read_all`, `ResourceScopeResolver.cs:17-20` le da `ResourceScope.All`) re-vincula **cualquier** recurso de la empresa a cualquier miembro, y con eso le cambia el alcance a otra persona. El spec 2026-11-21 (`2026-11-21-agenda-citas-design.md:67,69`) da a `availability.manage` los «datos de los recursos» y a `settings.manage` la «estructura»; el plan (`2026-11-21-agenda-citas-backend.md:422`) dice «datos y vínculo de **su** recurso». El vínculo decide de quién es la agenda (`ResourceScopeResolver.cs:22-26`), así que es estructura: este spec corrige el plan. |
| 2 | **Comportamiento deseado, decidido por el owner (D-2, aprobado).** Se documenta, no se cambia. | `FilePublicTicket.cs:600-613` vincula el ticket cuando hay **un solo** cliente con ese tipo y número (plan F21). Es la regla `[owner]` del spec 2026-11-14 §9.3 (`2026-11-14-support-tickets-pqrs-design.md:639-645`), y el riesgo ya está anotado ahí (`:659-662`): quien escribe el documento de otro cuelga su caso del expediente de esa persona, bloquea su borrado y entra en la fusión; el asesor lo corrige cambiando el cliente, y el cambio queda en la traza. La tarjeta dice «anónimo», pero un ticket **anónimo** (`isAnonymous`) nunca se vincula: no tiene solicitante (`FilePublicTicket.cs:331`, `requester` es `null` y `LinkedCustomerAsync` devuelve `null` en `:604`), y la base lo exige (`CK_tickets_anonymous`). Lo que se vincula es el ticket **sin sesión** con datos del solicitante. Lo amarra `OneMatchingCustomerIsLinkedAndTwoAreLeftAsCandidates` (`SupportPublicFilingApiTests.cs:386-414`). |
| 3 | **Confirmado. Se implementa (D-1, aprobado).** | `InviteMemberHandler` (`src/Modules/Tenancy/Modules.Tenancy.Application/InviteMember.cs:56-59`) invita con cualquier rol del catálogo, **admin incluido**, a quien tenga `advisorship.invite` (`:247-256`); el comentario lo declara a propósito. `UpdateMemberRolesHandler` (`UpdateMemberRoles.cs:28-177`) asigna cualquier rol con `advisorship.manage`. `CreateRoleHandler` y `UpdateRoleHandler` (`src/Modules/Authorization/Modules.Authorization.Application/RoleCommands.cs:126-206`) sólo exigen `advisorship.roles.manage` y que los permisos existan y no sean `operator.*` (`:46-96`): no comparan con los permisos de quien edita. Hoy sólo `admin` trae esos tres permisos, así que el camino es un **rol custom**: un rol con `advisorship.invite` invita a alguien como admin, y uno con `advisorship.roles.manage` se edita a sí mismo y se da cualquier permiso de la empresa. |

**Otros caminos que conceden roles o permisos (verificado 2026-12-13):**

- **No pasan por los cuatro handlers y el techo no los toca:** el alta de una empresa (`TenantRegistrationService.cs:373`,
  `Membership.CreateActive` con `admin`), la siembra (`TenancySeeder.cs:182,225`), los roles sembrados de plantilla
  (`TenantRoleSeeder.cs:108,146`, `Role.Create` directo) y el espacio propio de un miembro (`CreateMemberWorkspace`, por el alta). Son
  del sistema, no de una persona que concede: siguen igual.
- **La aceptación de una invitación** activa los roles que ya se concedieron al invitar: el techo actuó en ese momento. Una invitación
  creada antes del despliegue se acepta con sus roles (no se re-evalúa).
- **Las claves de API** (`CreateApiKey.cs`) conceden *scopes* de la API externa (hoy uno, `MessagingScopes.TemplatesSend`), no permisos:
  una clave nunca recibe claims `permission` (`.claude/rules/tenancy-y-servicios.md`). **Sin techo:** quien tiene `apikey.manage` crea
  una clave que envía plantillas aunque no tenga permisos de mensajería. Fuera del alcance aprobado: decisión pendiente **R-2**.
- **Reactivar un miembro suspendido** (`ReactivateMember.cs`) le devuelve sus roles a quien tenga `advisorship.manage`, **sin techo**: un
  gestor puede devolverle el acceso de admin a alguien que otro admin suspendió. No concede un rol nuevo, por eso no entra en los cuatro
  caminos aprobados. Decisión pendiente **R-1**.
- **El copiloto** (`DelegatedExecutionContext`) no ejecuta ninguno de los cuatro comandos. Las **claves de API** tampoco: no tienen
  claims `permission`, así que ninguna política interna pasa con ellas.

### Decisiones del owner

- **D-1 (aprobado 2026-12-12):** techo de privilegios en los cuatro caminos (`InviteMember`, `UpdateMemberRoles`, `CreateRole`,
  `UpdateRole`): nadie concede, invitando, asignando roles o editando un rol, un permiso que no tiene; nuevo 403. Al quitar roles o
  permisos no se aplica techo, y el invariante del último administrador sigue igual. Con eso `admin` sólo lo concede quien tiene todos
  los permisos efectivos de `admin`, sin una regla aparte para ese rol.
- **D-2 (aprobado 2026-12-12):** el caso 2 es comportamiento deseado; sólo se documenta.
- **R-1 y R-2 (pendientes, no bloquean esta rama):** si el techo se extiende a reactivar un miembro y a los scopes de una clave de API.
  Se registran en el comentario de cierre para el owner.

### Criterios de aceptación

Caso 1:

- **CA-1.** `PUT /api/v1/tenants/{tenantId}/scheduling/resources/{id}` con un `memberId` **distinto** del guardado (otro miembro o
  `null`) responde `403 authorization.denied` a quien no tiene `scheduling.settings.manage`, aunque tenga `availability.manage`, el
  recurso esté en su alcance o tenga `agenda.read_all`. El recurso no cambia: ni el miembro, ni el nombre, ni la versión, y no queda
  auditoría.
- **CA-2.** El 403 de CA-1 sale antes que la validación del miembro: un `memberId` de otra empresa o inexistente, enviado por quien no
  tiene `settings.manage`, responde 403 y no `422 validation.failed`, para no decirle si ese miembro existe.
- **CA-3.** Con el mismo `memberId` guardado, quien tiene `availability.manage` sigue editando el nombre de su recurso (200), como hoy
  (`AProviderEditsTheDataOfItsOwnResourceButNotAnotherOne`).
- **CA-4.** Quien tiene `settings.manage` sigue cambiando el miembro de un recurso (200, `memberId` y `memberName` nuevos).

Caso 2:

- **CA-5.** El caso 2 queda documentado como comportamiento deseado en `.claude/rules/soporte-formulario-publico.md` y junto al
  código (`LinkedCustomerAsync`), con la cita a la decisión del owner y al riesgo anotado, para que una revisión futura no lo vuelva a
  reportar como defecto. No cambia comportamiento.

Caso 3 (reemplaza al antiguo CA-6):

- **CA-6.** `POST /api/v1/tenants/{tenantId}/memberships` con un rol que, en esa empresa, concede algún permiso que quien invita no
  tiene responde `403` con `code = "authorization.role.exceeds_own_permissions"`. No se aprovisiona usuario, no se crea ni renueva
  membresía, no queda auditoría `tenancy.membership.invited` ni evento en el outbox. Vale para `admin`: quien no tiene **todos** los
  permisos efectivos de `admin` no invita como admin.
- **CA-7.** Quien tiene todos los permisos que el rol concede invita con él (201), y un administrador invita a otro administrador (201).
- **CA-8.** `PUT /api/v1/tenants/{tenantId}/memberships/{id}/roles` responde `403 authorization.role.exceeds_own_permissions` si un rol
  **agregado** (no lo tenía la membresía) concede un permiso que quien asigna no tiene. La membresía no cambia (roles y versión).
- **CA-9.** El techo sólo mira lo que se agrega: conservar un rol que quien asigna no podría conceder (la pantalla reenvía todos los
  roles al guardar) y quitar roles responden 200. El invariante `tenancy.membership.last_active_manager` sigue igual.
- **CA-10.** `POST /api/v1/tenants/{tenantId}/authorization/roles` responde `403 authorization.role.exceeds_own_permissions` si el rol
  concede un permiso que quien lo crea no tiene, y no se crea el rol.
- **CA-11.** `PUT /api/v1/tenants/{tenantId}/authorization/roles/{id}` responde `403 authorization.role.exceeds_own_permissions` si el
  rol **gana** un permiso que quien lo edita no tiene (incluido editar el propio rol para escalar). El rol no cambia (versión igual).
  Renombrar conservando permisos que quien edita no tiene, y quitar permisos, responden 200; `authorization.role.last_active_manager`
  sigue igual.
- **CA-12.** `GET /api/v1/tenants/{tenantId}/authorization/catalog` trae `grantable` (booleano) en cada `roles[]` y en cada
  `permissions[]`, calculado con la misma regla que los cuatro handlers, para que la pantalla no ofrezca lo que la API rechaza.
- **CA-13.** El techo no cambia ningún camino del sistema: el alta, la siembra, las plantillas y la aceptación de invitaciones siguen
  igual (las pruebas existentes que los cubren siguen en verde sin tocar su comportamiento).

Prototipo: ninguno

Necesidad: ninguna

Evidencia: API

## 2. Diseño

### Caso 1 — `UpdateResourceHandler` (Scheduling.Application, caso de uso)

- **Capa y patrón.** La regla va en el handler, junto a la revalidación de permisos que ya hace (`Resources.cs:144-161`): es la
  segunda capa del aislamiento («el handler revalida tenant y permiso antes de tocar el repositorio», `CLAUDE.md` § Convenciones). No
  es regla del agregado `Resource`: el dominio no conoce permisos.
- **Regla.** Después de cargar el recurso y del chequeo de alcance (`:155-161`), y **antes** de `SchedulingIfMatch.EnsureVersion`
  (`:163`) y de `ResourceMemberLink.EnsureAsync` (`:170-171`):

  ```text
  si !structural y request.MemberId != resource.MemberId → throw SchedulingAuthorization.Denied()
  ```

  `structural` ya existe (`:146`). La comparación es la misma que decide `changed.Add("memberId")` (`:180`); se saca a una variable
  (`relinks`) y se usa en los dos lugares, para que el 403 y la auditoría no puedan discrepar.
- **Por qué 403 y no 422.** No es un dato mal escrito sino una acción que el permiso no concede; el módulo responde
  `authorization.denied` en todo lo demás (`SchedulingAuthorization.Denied()`, `SchedulingAuthorization.cs:32-33`). Un 422 con
  `errors.memberId` invitaría a la pantalla a marcar el input como si se pudiera corregir.
- **Por qué antes del If-Match y de la validación del miembro.** Así se comporta ya el chequeo de alcance (403 antes de 412), y el
  orden protege CA-2: `ResourceMemberLink.EnsureAsync` dice «El miembro no existe en esta organización» o «Ese miembro ya atiende
  otro recurso», información que quien no puede re-vincular no necesita.
- **Contrato BFF.** El cuerpo no cambia: la pantalla reenvía el `memberId` guardado y eso pasa. La única pantalla que edita recursos,
  `settings/scheduling.tsx` de `qep-frontend` (rama `develop`, verificado), sólo se abre con `scheduling.settings.manage` (`:58`): el
  403 nuevo no lo ve ningún usuario de la consola.
- **Documentos.** El `<summary>` de `UpdateResourceHandler` (`Resources.cs:125-128`) y el de `SchedulingResourcesApiTests`
  (`:10-13`) dicen hoy «el vínculo» para `availability.manage`: se corrigen. La fila del plan
  (`docs/superpowers/plans/2026-11-21-agenda-citas-backend.md:422`) pasa a «datos de **su** recurso (el vínculo, sólo
  `settings.manage`)», porque ante discrepancia gana el código.

Alternativas descartadas: **ignorar el `memberId` en silencio** (200 sin aplicar el cambio: silenciar un error, `atajos.md`); **partir
el endpoint** en nombre y vínculo (cambia el contrato que la pantalla usa y obliga a un despliegue conjunto sin ganar nada); **permiso
nuevo** `scheduling.resource.link` (el spec 2026-11-21 ya pone la estructura en `settings.manage`, y un permiso nuevo exige constante,
política, `Shape`, plantilla y migración de datos de roles).

### Caso 2 — documentación (sin código de producción)

- Una viñeta en `.claude/rules/soporte-formulario-publico.md`: el vínculo automático por documento es decisión del owner (spec
  2026-11-14 §9.3, ratificada en D-2 el 2026-12-12), el riesgo de suplantación está aceptado y lo corrige a mano el asesor; un ticket
  anónimo nunca se vincula. No se «arregla» pidiendo verificación ni quitando el vínculo sin una decisión nueva del owner.
- El comentario de `LinkedCustomerAsync` (`FilePublicTicket.cs:600-601`) suma la cita al riesgo aceptado.

Alternativa descartada: vincular sólo si además coincide el correo o el celular del cliente. Es un cambio de producto sobre una regla
`[owner]`, y el owner eligió mantenerla (D-2).

### Caso 3 — techo de privilegios (Tenancy.Application y Authorization.Application, casos de uso)

**La regla, en una línea.** Lo que se concede se mide igual que se autoriza: cada permiso que el rol agregado daría **hoy en esa
empresa**, o que el rol editado **gana**, tiene que estar entre los permisos efectivos de quien pide, que son sus claims
(`IExecutionContext.HasPermission`). Si falta uno: `403 authorization.role.exceeds_own_permissions`.

**Piezas (todas en capas que ya existen; ninguna referencia nueva entre módulos):**

1. **`EffectivePermissions`** (nuevo, `Modules.Authorization.Application`, estático y puro, como `RoleAssignability`):
   `Resolve(IEnumerable<string> rolePermissions, TenantModuleSet? modules, bool isOperatorTenant, ModuleEntitlementMask mask)` =
   `OperatorPermissionFilter.Apply(mask.Apply(rolePermissions, modules ?? TenantModuleSet.Empty), isOperatorTenant)`. Son los pasos 3 y 4
   de `AuthorizationService.ResolvePermissionsAsync` (`AuthorizationService.cs:50-57`), que pasa a llamarla (sin cambiar su
   constructor). Así los claims de quien pide y lo que el rol concede salen de **la misma función**, y `admin ⊆ admin` se cumple en
   cualquier empresa, también en una sin todos los módulos o en la operadora (con `operator.*`).
2. **`IRolePermissionChecker.EffectivePermissionsAsync(TenantId, IReadOnlyCollection<string> roles, CancellationToken)`** (método nuevo en
   el puerto de Tenancy que ya inyecta `UpdateMemberRolesHandler`): los permisos que esos roles darían hoy en la empresa. Lo implementa
   `RolePermissionChecker` (Authorization) con `ITenantRoleCatalog.PermissionsForAsync` (sistema y custom), `ITenantModules.FindAsync`,
   `IOperatorTenant.IsOperator` y `EffectivePermissions.Resolve`. `AnyGrantsAsync` no cambia (sigue crudo, para el invariante del último
   administrador, con su advertencia).
3. **`PrivilegeCeiling`** (nuevo, `Modules.Tenancy.Application`, estático, como `RoleAssignability` lo es para `assignable`):
   `public const string ExceedsOwnPermissions = "authorization.role.exceeds_own_permissions";`, `IsWithin(IExecutionContext, IEnumerable<string>
   granted)` y `EnsureWithin(IExecutionContext, IEnumerable<string> granted)` (lanza `RequestForbiddenException(ExceedsOwnPermissions, …)`
   nombrando en el mensaje los permisos que faltan). La usan los cuatro handlers y el catálogo: una sola regla.
4. **Los cuatro handlers:**
   - `InviteMemberHandler`: después de `EnsureKnownRolesAsync` y **antes** de `BeginUserLifecycleScopeAsync` y de aprovisionar
     (`InviteMember.cs:59-71`): `EnsureWithin(context, await checker.EffectivePermissionsAsync(tenant, rolesNormalizados))`. Antes del
     aprovisionamiento porque `GetOrProvisionInvitedUserAsync` crea el usuario (CA-6: sin efectos). Aplica también a la re-invitación,
     incluida la que es no-op: pedir un rol es pedir concederlo.
   - `UpdateMemberRolesHandler`: después del 412 y del recorrido de `RoleReference` (`UpdateMemberRoles.cs:70-97`) y antes de
     `cannot_target_self`: los roles **agregados** son `requestedRoles` menos `membership.Roles` (el mismo criterio de «sólo lo que se
     agrega» que `role_unavailable` en `:88-96`); `EnsureWithin` sobre sus permisos efectivos. Sin agregados, no se consulta nada.
   - `CreateRoleHandler`: después de `EnsureKnownPermissions` (`RoleCommands.cs:140`) y antes de `Role.Create`: `EnsureWithin` sobre los
     permisos pedidos (recortados, sin vacíos, distintos, igual que los normaliza `EnsureKnownPermissions`).
   - `UpdateRoleHandler`: después del 412 (`:192-197`) y antes de `EnsureSomebodyKeepsManagingAsync`: los permisos **ganados** son los
     pedidos (normalizados) menos `role.Permissions`; `EnsureWithin` sobre ellos. La normalización y la resta viven en `RoleWriteRules`
     (las comprobaciones que los comandos de rol comparten).
5. **`GET …/authorization/catalog`** (`src/Api/AuthorizationCatalogEndpoints.cs`): `RoleCatalogItemResponse` suma `Grantable` =
   `PrivilegeCeiling.IsWithin(context, EffectivePermissions.Resolve(role.Permissions, modules, isOperator, mask))` (los módulos se leen
   una vez, como ya hace el endpoint); `PermissionCatalogItemResponse` suma `Grantable` = `context.HasPermission(permission)`. El motivo
   se escribe en el record (regla BFF): sin el campo, la pantalla tendría que repetir la máscara de módulos y el filtro de `operator.*`
   para saber qué deshabilitar, y ofrecería un rol que la API rechaza.

**Por qué roles se miden por permisos efectivos y la edición de un rol por permisos crudos.** Al asignar un rol, lo que la persona
recibe es lo que `AuthorizationService` le dará: la máscara de módulos y el filtro de `operator.*` aplican a los dos lados, y sin ella un
admin no podría invitar a otro admin en una empresa sin, por ejemplo, `pos` (el rol `admin` crudo trae `pos.*` y `operator.*`; los claims
del admin, no). Al editar un rol se compara lo **guardado** que gana: un permiso de un módulo apagado que quien edita no tiene no se
puede guardar, porque concedería sin techo el día que se prenda el módulo. Para un admin no cambia nada: el editor sólo ofrece lo que la
empresa ofrece (`RoleAssignability.OfferedPermissions` ⊆ lo que el admin tiene).

**Por qué los claims y no los roles de la membresía de quien pide.** Cada handler del repo revalida por claims
(`ModuleEntitlementMask`, «un permiso enmascarado es un 403 en las dos capas»), y los claims ya son los permisos efectivos (cookie:
`AuthorizationService`; copiloto: lo mismo; stub: `X-Permissions` enmascarado). Leer la membresía sería una segunda fuente de verdad.

**Código de error: `authorization.role.exceeds_own_permissions` y no `authorization.denied`.** Quien choca con el techo **sí** tiene el
permiso de la acción (invitar, asignar, definir roles); `authorization.denied` le diría a la pantalla «no tienes permiso para administrar
miembros» (`memberships.api.ts`, rama `case 403`), que es falso y no le dice qué cambiar. Un código propio le deja explicar «no puedes
conceder permisos que tú no tienes». Hay precedente de 403 con código propio (`ExternalApiErrorCodes.ConnectionNotAllowed` en
`CreateApiKey.cs:111-113`, `BuyerErrorCodes.EmailNotVerified`). El status es 403, el que aprobó el owner, y sale de
`RequestForbiddenException` por `ApiExceptionHandler` (`:200-201`), sin armarlo a mano. Es el nombre que el owner vio en la
recomendación de D-1.

**Contrato que le llega a `qep-frontend` (sí hace falta tarjeta `[frontend]`).** Verificado en `qep-frontend` rama `develop`
(337ae09c): `describeMembershipFailure` y `describeRoleFailure` (`features/memberships/services/memberships.api.ts`,
`features/roles/roles.api.ts`) tratan todo 403 como «No tienes permiso para administrar miembros / definir roles», sin mirar el código;
`invitableRoles`/`editableRoles` (`features/memberships/role-assignability.ts`) sólo filtran por `assignable`. La tarjeta pide:

- Mapear `authorization.role.exceeds_own_permissions` (403) en `POST …/memberships`, `PUT …/memberships/{id}/roles`,
  `POST …/authorization/roles` y `PUT …/authorization/roles/{id}` a un mensaje propio, antes del genérico de 403.
- Usar `grantable` de `GET …/authorization/catalog`: en invitar, no ofrecer (o deshabilitar con su motivo) un rol `grantable: false`; en
  editar roles de un miembro, no dejar **agregar** un rol `grantable: false`, pero sí conservarlo o quitarlo si ya lo tiene; en el editor
  de roles, no dejar **marcar** un permiso `grantable: false`, pero sí conservarlo o desmarcarlo si el rol ya lo trae.
- Sin el campo (backend viejo durante el despliegue) contar `grantable` como `true`, igual que `assignable`.
- Estado al crearla: `rama` (`fix/fine-grained-permissions`); la crea la sesión que cierra la rama, con el spec y este contrato.

**Alternativas descartadas:**

- **Sólo «`admin` lo concede un admin»** (una regla para un rol). Más barata, pero deja abierta la autoescalada por roles custom con
  `advisorship.roles.manage`, que es la mitad del caso; el owner aprobó el techo.
- **Comparar los permisos crudos del rol** también al asignar. Rompe al admin que invita a otro admin en toda empresa a la que le falte
  un módulo, y en la operadora por `operator.*`.
- **Medir a quien pide por los roles de su membresía** (`AuthorizationService.ResolvePermissionsAsync` con su `SubjectId`). Segunda fuente
  de verdad frente a los claims que revalidan todos los handlers, y deja sin techo al stub de pruebas y desarrollo.
- **Ampliar el permiso por defecto del stub** (`DevelopmentAuthenticationHandler.ResolvePermissions`, sin `X-Permissions` da hoy cinco
  permisos de Tenancy) para que las pruebas que invitan sigan pasando. Es el camino corto: un archivo, pero cambia lo que significa «sin
  header» para todas las suites de todos los módulos y esconde qué permisos usa cada prueba. El largo, que se toma: cada prueba que
  concede declara sus permisos, con un helper compartido (`StubPermissions.Admin`, abajo).
- **Puerto nuevo en vez de un método más en `IRolePermissionChecker`.** No hace falta: el puerto ya es «qué conceden estos roles en esta
  empresa», ya está inyectado en `UpdateMemberRolesHandler`, y su única implementación está en Authorization. Cuesta tocar dos dobles de
  prueba que lo implementan.
- **Lista de permisos faltantes como extensión del problema.** La pantalla ya sabe de antemano qué no puede conceder (`grantable`); el
  mensaje los nombra para el log. Una extensión nueva sería contrato sin consumidor.

**La causa del camino largo.** El techo compara con los claims, y casi todas las pruebas de integración que invitan o asignan roles lo
hacen con el stub sin `X-Permissions` (cinco permisos de Tenancy) o con dos o tres permisos explícitos: con el techo, todas responderían
403. Arreglarlas una por una, declarando los permisos del titular con un helper compartido, toca unos 25 archivos de pruebas en 8
proyectos (lista en § 5). Es más largo que cambiar el stub, pero no cambia el significado del stub para el resto del repo.

**Riesgo residual (registrado, no se cierra acá).** Un rol con permisos de un módulo apagado se puede **asignar** si quien asigna tiene
todo lo que el rol concede hoy; si luego se prende el módulo, la persona gana esos permisos. Es coherente con la doctrina del repo («un
permiso enmascarado no concede nada») y prender un módulo es acción del operador. La edición de roles sí lo cierra (compara lo guardado).

## 3. Código a imitar

Caso 1:

- **Re-chequeo de permiso en el handler con 403 de Scheduling:** el propio `UpdateResourceHandler`, `Resources.cs:146-161`
  (`structural`, alcance y `SchedulingAuthorization.Denied()`), y `Blocks.cs:57-64` (`EnsureInScope`).
- **Pruebas de permisos por API en Scheduling:** `SchedulingResourcesApiTests.AProviderEditsTheDataOfItsOwnResourceButNotAnotherOne`
  (`:151-171`): `SeedMemberAsync`, `tenant.Client(userId, permisos…)`, `PutAsync(…, ifMatch)`, `CodeOf(problem)`; y
  `AProviderWithoutReadAllListsOnlyItsOwnResources` (`:173-190`) para el cliente con `AgendaReadAll`.
- **Que el rechazo no deje auditoría:** `SchedulingAuditApiTests.CountAsync` (`SchedulingAuditApiTests.cs:37-52`).
- **Regla documentada en `.claude/rules/`:** las viñetas de `soporte-formulario-publico.md` (por ejemplo la de `CK_tickets_anonymous`,
  `:83-85`): qué es, por qué, qué prueba lo amarra.

Caso 3:

- **Una regla pura compartida por el handler y el catálogo:** `RoleAssignability` (`Modules.Authorization.Application/RoleAssignability.cs`),
  usada por `RoleReferenceValidator.CheckAsync` y por `AuthorizationCatalogEndpoints.GetCatalogAsync` (`:121-132`, campo `Assignable`).
  `PrivilegeCeiling` y `EffectivePermissions` repiten esa forma.
- **Comprobaciones compartidas de los comandos de rol:** `RoleWriteRules` (`RoleCommands.cs:34-124`).
- **«Sólo se rechaza lo que se agrega»:** `UpdateMemberRolesHandler`, `UpdateMemberRoles.cs:88-96` (`role_unavailable` con
  `!membership.Roles.Contains(role)`).
- **403 con código propio:** `CreateApiKey.cs:111-113` (`ExternalApiErrorCodes.ConnectionNotAllowed`).
- **Pruebas por HTTP de roles:** `RoleApiTests` (`CreateClient` con `X-Permissions`, `CreateAsync`, `UpdateAsync` con `If-Match`).
- **Pruebas por HTTP de membresías:** `MembershipApiTests` (`SeedSeededTenantAsync` `:1282-1307`, `InviteAsync` `:1339-1355`,
  `QueryRowAsync` para comprobar que no hay usuario ni auditoría, `:52-82`) y `MembershipLifecycleApiTests.SendRolesAsync` (`:847-866`).
- **Campo del catálogo afirmado por HTTP:** `AuthorizationCatalogApiTests` (`CatalogRolePayload`, `CatalogPermissionPayload`).
- **Evidencia de API:** `ApiEvidence.WriteAsync` (`tests/Shared/ApiEvidence.cs`), como en
  `HrFileDownloadPermissionApiTests.AMedicalExamFileWithOnlyContractReadIs403` (`:46-58`).
- **Archivo compartido de pruebas enlazado:** `tests/Directory.Build.props:7-21` (`ApiEvidence.cs`, `InMemoryObjectStorage.cs`).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: **aislamiento de tenant en doble capa**, el handler revalida permiso y responde **403, nunca 404**.
- `CLAUDE.md` § Convenciones: **APIs como BFF**. Caso 1: el cuerpo del `PUT` no cambia. Caso 3: `grantable` viaja en el catálogo para que
  la pantalla no repita la regla, y el motivo se escribe en los records `RoleCatalogItemResponse` y `PermissionCatalogItemResponse`.
- `CLAUDE.md` § Convenciones: **ningún status HTTP se arma a mano**; los dos 403 salen de `RequestForbiddenException` por
  `ApiExceptionHandler`.
- `CLAUDE.md` § Convenciones: **un permiso nuevo = constante + política**. No aplica: no se crea permiso.
- `CLAUDE.md` § Reglas duras: **TDD** con RED antes que GREEN y evidencia literal; **no inventar** (rutas, permisos y códigos usados
  existen, salvo `authorization.role.exceeds_own_permissions`, que este spec crea).
- `CLAUDE.md` § Reglas duras: **specs y contratos no piden aprobación**: el contrato nuevo (código 403 y `grantable`) se registra en el
  comentario de cierre y genera la tarjeta `[frontend]`.
- `CLAUDE.md` § Reglas duras: **la autoridad es el código**: se corrigen la fila del plan 2026-11-21, los `<summary>` y el comentario de
  `InviteMember.cs:56-58` («cualquier rol del catálogo es invitable, incluido admin» deja de ser cierto).
- `CLAUDE.md` § Verificación: el implementador corre la integración **filtrada por nombre** y nunca el gate; nunca dos corridas de
  integración a la vez; corridas en Windows con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `CLAUDE.md` § Gotchas: los `.cs` se editan con la herramienta de edición, nunca con `Set-Content` (mojibake en las tildes).
- `.claude/rules/tenancy-y-servicios.md`: «Toda plantilla es un subconjunto de `admin`» (por eso un admin puede conceder cualquier
  plantilla); «la regla vive en `RoleAssignability` … no la copies en un handler» (mismo criterio para `PrivilegeCeiling`); «una clave
  nunca recibe claims `permission`» (por eso las claves no llegan a los cuatro handlers).
- `.claude/rules/soporte-formulario-publico.md`: «Un ticket anónimo no tiene cliente ni ninguna columna `requester_*`» (base del caso 2).
- `ArchitectureTests`: `Modules.Authorization.Application` ya depende de `Modules.Tenancy.Application` (`AuthorizationLayerTests.cs:27-33`);
  no se agrega ninguna referencia entre módulos.
- Migraciones: ninguna; no aplica la regla del `Up`.

## 5. Archivos

Producción:

- `src/Modules/Scheduling/Modules.Scheduling.Application/Resources.cs` — caso 1: 403 al re-vincular sin `settings.manage`; `<summary>`.
- `src/Modules/Support/Modules.Support.Application/Public/FilePublicTicket.cs` — caso 2: sólo el comentario de `LinkedCustomerAsync`.
- `src/Modules/Authorization/Modules.Authorization.Application/EffectivePermissions.cs` — nuevo.
- `src/Modules/Authorization/Modules.Authorization.Application/AuthorizationService.cs` — pasos 3 y 4 por `EffectivePermissions.Resolve`.
- `src/Modules/Authorization/Modules.Authorization.Application/RolePermissionChecker.cs` — `EffectivePermissionsAsync`.
- `src/Modules/Authorization/Modules.Authorization.Application/RoleCommands.cs` — techo en `CreateRoleHandler` y `UpdateRoleHandler`;
  normalización y permisos ganados en `RoleWriteRules`.
- `src/Modules/Tenancy/Modules.Tenancy.Application/PrivilegeCeiling.cs` — nuevo.
- `src/Modules/Tenancy/Modules.Tenancy.Application/IRolePermissionChecker.cs` — método `EffectivePermissionsAsync` y su doc.
- `src/Modules/Tenancy/Modules.Tenancy.Application/InviteMember.cs` — techo antes de aprovisionar; comentario de `:56-58` corregido.
- `src/Modules/Tenancy/Modules.Tenancy.Application/UpdateMemberRoles.cs` — techo sobre los roles agregados.
- `src/Api/AuthorizationCatalogEndpoints.cs` — `Grantable` en roles y permisos.

Pruebas nuevas o con casos nuevos:

- `tests/Modules/Scheduling/Modules.Scheduling.IntegrationTests/SchedulingResourcesApiTests.cs` — caso 1 (CA-1, CA-2, CA-4); `<summary>`.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/PrivilegeCeilingApiTests.cs` — nuevo, caso 3 (CA-6 a CA-11).
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/AuthorizationCatalogApiTests.cs` — CA-12.
- `tests/Modules/Authorization/Modules.Authorization.UnitTests/RoleCommandsTests.cs` — sólo el `Context` por defecto de los helpers
  (paso 9): `CreateHandler` declara además `catalog.product.read`, y `UpdateHandler` `catalog.product.read` y `advisorship.manage`, que es
  lo que conceden sus pruebas (`CreateStoresTheRole`, `CreateRejectsAKeyAlreadyTakenInTheTenant`,
  `CreateUpdateAndDeleteRoleBumpTheTenantVersionBeforeAndAfterSaving("create")`, `UpdateReplacesPermissionsAndName`,
  `UpdateRefusesToRemoveTheLastWayToManageMembers`, `UpdateAllowsRemovingManageWhenSomebodyElseKeepsIt`); hoy sólo declara
  `advisorship.roles.manage` y con el techo fallan. Ningún assert cambia; `CreateIsForbiddenWithoutTheRolesManagePermission` conserva su
  `Context` explícito.
- `tests/Shared/StubPermissions.cs` — nuevo: `StubPermissions.Admin(IServiceProvider)` devuelve
  `IRoleCatalog.PermissionsFor(SystemRoleKeys.Admin)` (el stub ya enmascara y filtra `operator.*` como el camino real).
- `tests/Directory.Build.props` — enlaza `Shared/StubPermissions.cs` a los `*.IntegrationTests`.

Pruebas que se ajustan para seguir en verde (CA-13; sólo el cliente que concede declara los permisos del titular con
`StubPermissions.Admin`, o los permisos exactos que concede; ningún caso cambia lo que afirma salvo donde se dice):

- Dobles del puerto: `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantAccessVersionBumpTests.cs` (`NoManagerRoles`) y
  `tests/Modules/Integrations/Modules.Integrations.UnitTests/GetShopifyInstallHandlerTests.cs` (`FakeRolePermissionChecker`).
- Invitan con el stub (verificado con `grep '/memberships"'`): `Audit/…/AuditRecordingTests.cs`, `Identity/…/OrphanUserCleanupTests.cs`,
  `Identity/…/PasswordAuthApiHarness.cs`, `Identity/…/SessionRevocationTests.cs`, `Notifications/…/InvitationNotificationTests.cs`,
  `Pos/…/PosApiHarness.cs`, `Quotations/…/OrderExportApiTests.cs`, `Quotations/…/QuotationAdvisorNameApiTests.cs`,
  `Quotations/…/WhatsAppChannelApiTests.cs`, `Reporting/…/ReportingApiHarness.cs`, `Shopify/…/ShopifyApiHarness.cs`, y en
  `Tenancy/Modules.Tenancy.IntegrationTests/`: `AuthSessionApiTests.cs`, `CachedAuthorizationTests.cs`, `CorsApiTests.cs`,
  `InvitationApiTests.cs`, `MemberWorkspaceApiHarness.cs`, `MembershipApiTests.cs`, `MembershipLifecycleApiTests.cs`,
  `MembershipPhoneApiTests.cs`, `RealAuthenticationApiTests.cs` (sólo si usa el stub; con cookie real el titular ya es admin),
  `RequestQueryBudgetTests.cs`, `TenantDeletionApiTests.cs`, `TenantModulesApiTests.cs`, `TenantRoleSeedingTests.cs`,
  `WarehouseRoleTemplatesTests.cs`.
- Crean o editan roles, o asignan con `PUT …/roles`: `RoleApiTests.cs` (el `Manager` suma los permisos que concede:
  `catalog.product.read`, `catalog.product.manage`), y en Tenancy `CopyTenantModulesApiTests.cs`, `MembershipRoleUsageTests.cs`,
  `OperatorConsoleApiTests.cs`, `TenantRoleSeedStoreTests.cs` (cada uno, sólo si su cliente concede algo que no tiene).
- `MembershipApiTests.InviteWithAdminRoleIsAccepted` (`:427-440`) cambia de sentido: su cliente pasa a ser admin
  (`StubPermissions.Admin`) y su `<summary>` dice que el admin invita a otro admin; el 403 del no-admin lo cubre `PrivilegeCeilingApiTests`.

Documentación:

- `.claude/rules/soporte-formulario-publico.md` — viñeta del caso 2.
- `.claude/rules/tenancy-y-servicios.md` — viñeta del techo de privilegios (qué compara, por qué efectivos al asignar y crudos al editar,
  dónde vive la regla, que las pruebas que conceden declaran permisos con `StubPermissions.Admin` y no se cambia el default del stub, y
  qué pruebas lo amarran).
- `docs/superpowers/plans/2026-11-21-agenda-citas-backend.md` — fila `:422` corregida.

No se tocan: `docs/estado.md` ni su registro (se actualizan en `develop` al mergear), `DevelopmentAuthenticationHandler.cs`,
`ReactivateMember.cs` (R-1), `CreateApiKey.cs` (R-2), ninguna migración.

## 6. Pasos

Dos bloques, un implementador. Cada paso es un commit. Toda corrida de integración lleva `-e DOCKER_HOST=npipe://./pipe/kiri`, en primer
plano, y espera a que no haya otra (`Get-Process testhost, dotnet -ErrorAction SilentlyContinue`).

**Archivos de evidencia** (en `TestResults/evidencia/`, los deja `ApiEvidence.WriteAsync` al final de la prueba, después de sus asserts;
sólo datos de seed del harness):

| Archivo | Prueba que lo deja |
| --- | --- |
| `Scheduling_profesional_revincula_recurso_403.json` | `SchedulingResourcesApiTests.AProviderCannotRelinkItsOwnResource` (el `PUT` con el `memberId` de otro miembro) |
| `Techo_invitar_con_rol_que_excede_403.json` | `PrivilegeCeilingApiTests.InvitingWithARoleThatGrantsAPermissionTheInviterLacksIs403` |
| `Techo_invitar_admin_sin_ser_admin_403.json` | `PrivilegeCeilingApiTests.InvitingAsAdministratorWithoutEveryAdministratorPermissionIs403` |
| `Techo_admin_invita_admin_201.json` | `PrivilegeCeilingApiTests.AnAdministratorInvitesAnotherAdministrator` |
| `Techo_asignar_rol_que_excede_403.json` | `PrivilegeCeilingApiTests.AddingARoleThatGrantsAPermissionTheManagerLacksIs403` |
| `Techo_crear_rol_que_excede_403.json` | `PrivilegeCeilingApiTests.CreatingARoleWithAPermissionTheCreatorLacksIs403` |
| `Techo_editar_rol_para_escalar_403.json` | `PrivilegeCeilingApiTests.ARoleManagerCannotGiveARolePermissionsItLacks` |
| `Techo_catalogo_grantable.json` | `AuthorizationCatalogApiTests.TheCatalogMarksWhatTheCallerCanGrant` |

### Bloque 1 — casos 1 y 2

1. **Caso 1, RED** (CA-1, CA-2). En `SchedulingResourcesApiTests.cs`:
   - `AProviderCannotRelinkItsOwnResource`: el profesional (`AppointmentRead` + `AvailabilityManage`, sujeto = su usuario) dueño de un
     recurso vinculado a él manda `PUT` con el `memberId` de otro miembro de la empresa, después con `memberId = null`, y después con el
     `memberId` de un miembro de **otra** empresa. Los tres: `403` y `CodeOf == "authorization.denied"` (el tercero, no `422`). Al final,
     `GET …/resources` con `tenant.Admin` muestra el recurso con el `memberId` original, el nombre original y `version == 1`, y la
     cuenta de `SchedulingAuditActions.ResourceUpdated` para ese recurso es 0 (imita `SchedulingAuditApiTests.CountAsync`). Deja
     `Scheduling_profesional_revincula_recurso_403.json` con el primer `PUT` (arma el `HttpRequestMessage` para pasárselo a
     `ApiEvidence.WriteAsync`).
   - `AManagerWhoSeesEveryAgendaCannotRelinkAResource`: cliente con `AppointmentRead`, `AvailabilityManage` y `AgendaReadAll`, sin
     `SettingsManage`, re-vincula un recurso de otra persona a un tercer miembro → `403 authorization.denied`; el recurso sigue igual.

   Corre `dotnet test tests/Modules/Scheduling/Modules.Scheduling.IntegrationTests --filter "FullyQualifiedName~CannotRelink"`. RED
   esperado: los asserts de status (hoy 200, y 422 en el miembro ajeno). Guarda la salida literal.
2. **Caso 1, GREEN** (CA-1, CA-2, CA-3). En `UpdateResourceHandler`: `relinks = resource.MemberId != request.MemberId` después del
   chequeo de alcance; si `!structural && relinks`, `throw SchedulingAuthorization.Denied()`, antes de `SchedulingIfMatch.EnsureVersion` y
   de `ResourceMemberLink.EnsureAsync`; `relinks` decide también `changed.Add("memberId")`. Corrige el `<summary>` («el nombre lo edita
   también el dueño de ese recurso con `availability.manage`; el vínculo, sólo `settings.manage`»). Corre el mismo filtro (verde) y,
   una vez al final, `--filter "FullyQualifiedName~SchedulingResourcesApiTests"` para ver CA-3 en
   `AProviderEditsTheDataOfItsOwnResourceButNotAnotherOne`.
3. **Caso 1, guarda de CA-4.** `AnAdministratorRelinksAResource`: con `tenant.Admin`, un recurso vinculado a A pasa a B → `200`,
   `memberId == B`, `memberName` de B, `version == 2`. Pasa desde el principio: es la guarda de que el paso 2 no cerró de más, y el
   commit lo dice (no hay RED). Filtro `FullyQualifiedName~AnAdministratorRelinksAResource`.
4. **Documentos del caso 1.** `<summary>` de `SchedulingResourcesApiTests` y fila `:422` del plan 2026-11-21. Sin pruebas.
5. **Caso 2, documentación** (CA-5). Viñeta en `.claude/rules/soporte-formulario-publico.md` y comentario en `LinkedCustomerAsync`. Sin
   prueba nueva: lo amarra `OneMatchingCustomerIsLinkedAndTwoAreLeftAsCandidates`; `dotnet build src/Api` sigue en verde.

### Bloque 2 — caso 3

6. **Piezas sin cambio de comportamiento.** `EffectivePermissions.Resolve` y `AuthorizationService` llamándola (refactor: mismos pasos,
   mismo orden); `tests/Shared/StubPermissions.cs` y su enlace en `tests/Directory.Build.props`. Verifica con
   `dotnet build Backend.slnx` (compilan todos los `*.IntegrationTests` con el archivo enlazado) y
   `dotnet test tests/Modules/Authorization/Modules.Authorization.UnitTests` (verde). Si algún `*.IntegrationTests` no compila
   `StubPermissions` por no ver `IRoleCatalog`, enlázalo con una propiedad opt-in como `UsesQCodePdfStub` (`Directory.Build.props:23-30`)
   y dilo en el commit.
7. **Caso 3, RED** (CA-6 a CA-12). En `PrivilegeCeilingApiTests.cs` (`SharedTenancyHost`, empresa sembrada con
   `SeedSeededTenantAsync` o equivalente, roles custom creados por la API con un cliente admin `StubPermissions.Admin`). Rol de prueba
   `config` = `[tenancy.settings.update]` (permiso de núcleo, `RequiredModules: []`, ofrecido en toda empresa) y `lectura` =
   `[advisorship.read]`. Cada prueba afirma status y, en los 403, `code == "authorization.role.exceeds_own_permissions"`:
   - `InvitingWithARoleThatGrantsAPermissionTheInviterLacksIs403`: cliente `[advisorship.invite, advisorship.read]` invita con `config` →
     403; no hay fila en `identity.users` para ese correo, ni membresía, ni auditoría `tenancy.membership.invited`, ni evento
     `tenancy.membership-invited.v1` con ese correo (CA-6). Deja `Techo_invitar_con_rol_que_excede_403.json`.
   - `InvitingAsAdministratorWithoutEveryAdministratorPermissionIs403`: cliente con los cinco permisos de Tenancy del stub más
     `advisorship.roles.manage`, invita con `admin` → 403 (CA-6). Deja `Techo_invitar_admin_sin_ser_admin_403.json`.
   - `AnInviterWhoHoldsEveryPermissionOfTheRoleInvitesWithIt`: cliente `[advisorship.invite, advisorship.read, tenancy.settings.update]`
     invita con `config` → 201 (CA-7, guarda: pasa ya en RED).
   - `AnAdministratorInvitesAnotherAdministrator`: cliente `StubPermissions.Admin` invita con `admin` → 201, `roles == ["admin"]` (CA-7,
     guarda). Deja `Techo_admin_invita_admin_201.json`.
   - `AddingARoleThatGrantsAPermissionTheManagerLacksIs403`: membresía con `[lectura]` (invitada por el admin); cliente
     `[advisorship.manage, advisorship.read]` manda `PUT …/roles` con `[lectura, config]` → 403; el `GET` de la lista muestra la membresía
     con `[lectura]` y la misma versión (CA-8). Deja `Techo_asignar_rol_que_excede_403.json`.
   - `KeepingOrRemovingARoleTheManagerCouldNotGrantIsAllowed`: membresía con `[config, lectura]` (concedida por el admin); el mismo
     cliente manda primero `[lectura, config]` (reordenado, no agrega nada) → 200, y después `[lectura]` (quita `config`) → 200 (CA-9,
     guarda).
   - `CreatingARoleWithAPermissionTheCreatorLacksIs403`: cliente `[advisorship.roles.manage, advisorship.read]` crea un rol con
     `[tenancy.settings.update]` → 403; `GET …/authorization/roles` no lo trae (CA-10). Deja `Techo_crear_rol_que_excede_403.json`.
   - `ARoleManagerCannotGiveARolePermissionsItLacks`: el admin crea `gestor-roles` = `[advisorship.roles.manage, advisorship.read]`; un
     cliente con exactamente esos permisos edita `gestor-roles` sumándole `tenancy.settings.update` → 403; el rol conserva permisos y
     versión (CA-11, la autoescalada). Deja `Techo_editar_rol_para_escalar_403.json`.
   - `RenamingOrTrimmingARoleIsNeverCapped`: el admin crea `mixto` = `[tenancy.settings.update, advisorship.read]`; cliente
     `[advisorship.roles.manage, advisorship.read]` lo renombra reenviando sus dos permisos → 200; después lo deja en
     `[advisorship.read]` → 200 (CA-11, guarda).

   En `AuthorizationCatalogApiTests.cs`, `TheCatalogMarksWhatTheCallerCanGrant`: empresa sembrada con `config`; cliente
   `[advisorship.read, advisorship.invite, tenancy.settings.update]`; `GET …/authorization/catalog`: `config` con `grantable == true`,
   `admin` con `grantable == false`; el permiso `tenancy.settings.update` con `grantable == true` y `advisorship.manage` con
   `grantable == false` (CA-12). Deja `Techo_catalogo_grantable.json`.

   Corre `dotnet test tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests --filter
   "FullyQualifiedName~PrivilegeCeilingApiTests|FullyQualifiedName~TheCatalogMarksWhatTheCallerCanGrant"`. RED esperado: los cinco 403
   reciben 201/200 y el catálogo no trae `grantable`; las cuatro guardas pasan. Guarda la salida literal.
8. **GREEN de membresías** (CA-6 a CA-9). `PrivilegeCeiling`, `IRolePermissionChecker.EffectivePermissionsAsync` y su implementación en
   `RolePermissionChecker`, el techo en `InviteMemberHandler` y `UpdateMemberRolesHandler`, el comentario de `InviteMember.cs:56-58`, y los
   dos dobles del puerto (devuelven lo que su escenario necesita; `NoManagerRoles` puede devolver vacío). Corre el filtro
   `FullyQualifiedName~PrivilegeCeilingApiTests` (las de membresías en verde) y `dotnet test tests/Modules/Tenancy/Modules.Tenancy.UnitTests`
   y `tests/Modules/Integrations/Modules.Integrations.UnitTests`.
9. **GREEN de roles** (CA-10, CA-11). Techo en `CreateRoleHandler` y `UpdateRoleHandler` con la normalización y los ganados en
   `RoleWriteRules`. En el mismo commit, el `Context` por defecto de `CreateHandler` y `UpdateHandler` en `RoleCommandsTests.cs` (§ 5),
   para no dejar rojo. Mismo filtro, todo en verde, y `dotnet test tests/Modules/Authorization/Modules.Authorization.UnitTests`.
10. **GREEN del catálogo** (CA-12). `Grantable` en `RoleCatalogItemResponse` y `PermissionCatalogItemResponse`, con el motivo en el record.
    Filtro `FullyQualifiedName~TheCatalogMarksWhatTheCallerCanGrant`.
11. **Pruebas existentes** (CA-13). Ajusta los archivos de § 5 «Pruebas que se ajustan»: el cliente que invita, asigna o define roles
    declara `StubPermissions.Admin` (o los permisos exactos que concede), y `InviteWithAdminRoleIsAccepted` cambia como dice § 5. No
    cambies lo que afirma ninguna otra prueba. Corre, una clase a la vez y una sola vez al final del bloque:
    `PrivilegeCeilingApiTests`, `RoleApiTests`, `AuthorizationCatalogApiTests`, `MembershipApiTests`, `MembershipLifecycleApiTests`
    (`--filter "FullyQualifiedName~<Clase>"`). De cada harness de otro módulo (`PosApiHarness`, `ReportingApiHarness`,
    `ShopifyApiHarness`, `PasswordAuthApiHarness`…) corre una prueba que pase por su invitación, filtrada por nombre. La corrida de todos
    los módulos tocados es el gate, que corre quien cierra la rama.
12. **Documentación del caso 3.** Viñeta en `.claude/rules/tenancy-y-servicios.md`, la advertencia de `RolePermissionChecker` (que diga
    cuál de sus dos métodos es crudo y cuál efectivo) y el `<summary>` de `PrivilegeCeilingApiTests`. `dotnet build src/Api` en verde.

## 7. Atajos prohibidos

- Caso 1: ignorar el `memberId` en silencio (200 sin aplicar); responder `422 errors.memberId` en vez de `403`, o `404`; poner el
  chequeo después de `ResourceMemberLink.EnsureAsync` o de `SchedulingIfMatch.EnsureVersion`; mover la regla al agregado o al endpoint
  (`RequireAuthorization` con `settings.manage` en todo el `PUT` le quita al profesional la edición del nombre); crear un permiso nuevo.
- Caso 2: «arreglarlo» cambiando el vínculo automático.
- Caso 3: **cambiar el permiso por defecto del stub** (`DevelopmentAuthenticationHandler.ResolvePermissions`) o el stub en general para
  que las pruebas existentes pasen.
- Caso 3: comparar los permisos **crudos** del rol al invitar o asignar, o medir a quien pide por los roles de su membresía en vez de
  sus claims.
- Caso 3: una regla especial «`admin` sólo lo concede un admin» en vez del techo, o una lista fija de roles.
- Caso 3: aplicar el techo a lo que se quita o se conserva (roles reenviados, permisos que el rol ya tenía).
- Caso 3: chequear después de aprovisionar al invitado, de abrir el scope de ciclo de vida o de escribir algo.
- Caso 3: responder `authorization.denied`, `422` o `404` para el techo.
- Caso 3: repetir la máscara de módulos, el filtro de `operator.*` o la comparación en un handler o en el catálogo, en vez de
  `EffectivePermissions` y `PrivilegeCeiling`; calcular `grantable` con otra función que la de los handlers.
- Caso 3: tocar `ReactivateMember` o las claves de API (R-1, R-2 pendientes).
- Pruebas: simular `IExecutionContext`, `IRolePermissionChecker`, `ResourceScopeResolver` o un repositorio en las pruebas nuevas (las
  vecinas entran por la API con el stub, y así se hace); saltar, borrar o relajar una prueba existente para que pase; cambiar lo que
  afirma una prueba existente fuera de lo que dice § 5.
- **Evidencia tomada a mano** (un `curl`, una captura o un `.json` escrito por el agente): sólo la que dejan las pruebas con
  `ApiEvidence.WriteAsync`.
- **Datos reales en una captura o `.json`:** sólo datos de seed del harness.
- Editar los `.cs` con `Get-Content`/`Set-Content` de PowerShell.

## 8. Lo que queda al criterio del implementador

- Los nombres exactos de las pruebas, siempre que digan qué pasa, queden bajo los filtros de § 6 (`CannotRelink`,
  `PrivilegeCeilingApiTests`) y conserven los nombres de los archivos de evidencia de la tabla de § 6.
- Si `KeepingOrRemovingARoleTheManagerCouldNotGrantIsAllowed` y `RenamingOrTrimmingARoleIsNeverCapped` se parten en dos pruebas cada una.
- El texto del mensaje de `RequestForbiddenException` (en inglés, como los demás mensajes de excepción, nombrando los permisos que
  faltan), de las viñetas, los comentarios y los `<summary>` (en español con tuteo).
- Cómo se siembran la membresía de `AddingARole…` (por la API con el admin, o con los helpers de siembra de
  `MembershipLifecycleApiTests`), siempre por caminos que ya usan las pruebas vecinas.
- En cada prueba que se ajusta en el paso 11, si usa `StubPermissions.Admin` o los permisos exactos que concede; y si el paso 11 va en
  uno o varios commits (por módulo, por ejemplo).
- Si los pasos 3 y 4 van en un solo commit, y si los pasos 9 y 10 también.
