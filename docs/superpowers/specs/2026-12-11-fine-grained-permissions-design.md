# Permisos finos: vínculo de recursos de agenda, ticket vinculado por documento y techo de privilegios — diseño

Fecha: 2026-12-11 · Repo: `qep-backend` · Rama: `fix/fine-grained-permissions`

Tarjeta (copia literal):

> [backend] Permisos finos: memberId de recursos de agenda, ticket anónimo vinculado por cédula y techo de privilegios en roles
> Origen: revisiones de Scheduling, Soporte y Tenancy, 2026-12-11. Severidad media. Plausible: verificar cada caso.
> Casos:
> 1. Scheduling: PUT /resources/{id} (Scheduling.Application/Resources.cs:146-185) deja que quien sólo tiene availability.manage cambie el memberId, es decir, el dueño de la agenda.
> 2. Soporte: FilePublicTicket.cs:602-615 vincula un ticket anónimo al cliente que tenga el documento tecleado. Cualquiera que conozca una cédula se hace pasar por ese cliente ante el asesor y bloquea su borrado.
> 3. Tenancy: no hay techo de privilegios. Se puede invitar a alguien como admin, y quien tiene roles.manage puede editar un rol para darle permisos que él mismo no tiene.
> Decisiones que pueden salir: el caso 2 puede ser comportamiento deseado; si al revisarlo resulta que sí, se deja documentado. El caso 3 puede requerir una decisión de producto: quién puede asignar admin. Si es así, mover a «Bloqueadas».

## Verificación de los casos en el código

| Caso | Veredicto | Evidencia |
| --- | --- | --- |
| 1 | **Confirmado. Defecto.** | `UpdateResourceHandler` (`src/Modules/Scheduling/Modules.Scheduling.Application/Resources.cs:142-191`) deja pasar a quien tiene `availability.manage` sin `settings.manage` (`:146-150`), sólo exige que el recurso esté en su alcance (`:157-161`) y aplica `request.MemberId` sin mirar quién pide (`:170-185`). Dos caminos: un profesional (`scheduling_provider`, sin `agenda.read_all`) le cambia el miembro a **su** recurso, o lo deja en `null`; un gestor (`scheduling_manager`, con `agenda.read_all`, `ResourceScopeResolver.cs:17-20` le da `ResourceScope.All`) re-vincula **cualquier** recurso del tenant a cualquier miembro, y con eso le cambia el alcance a otra persona. El spec 2026-11-21 (`2026-11-21-agenda-citas-design.md:67,69`) da a `availability.manage` los «datos de los recursos» y a `settings.manage` la «estructura»; el plan (`2026-11-21-agenda-citas-backend.md:422`) dice «datos y vínculo de **su** recurso». El vínculo decide de quién es la agenda (`ResourceScopeResolver.cs:22-26`), así que es estructura: este spec corrige el plan. |
| 2 | **Comportamiento deseado, decidido por el owner.** Se documenta, no se cambia. | `FilePublicTicket.cs:600-613` vincula el ticket cuando hay **un solo** cliente con ese tipo y número (plan F21). Es la regla `[owner]` del spec 2026-11-14 §9.3 (`2026-11-14-support-tickets-pqrs-design.md:639-645`), y el riesgo ya está anotado ahí (`:659-662`): quien escribe el documento de otro cuelga su caso del expediente de esa persona, bloquea su borrado y entra en la fusión; el asesor lo corrige cambiando el cliente, y el cambio queda en la traza. La tarjeta dice «anónimo», pero un ticket **anónimo** (`isAnonymous`) nunca se vincula: no tiene solicitante (`FilePublicTicket.cs:331`, `requester` es `null` y `LinkedCustomerAsync` devuelve `null` en `:604`), y la base lo exige (`CK_tickets_anonymous`). Lo que se vincula es el ticket **sin sesión** con datos del solicitante. Lo amarra `OneMatchingCustomerIsLinkedAndTwoAreLeftAsCandidates` (`SupportPublicFilingApiTests.cs:386-414`). |
| 3 | **Confirmado. Pide decisión de producto** (ver «Decisiones abiertas»). | `InviteMemberHandler` (`src/Modules/Tenancy/Modules.Tenancy.Application/InviteMember.cs:56-59`) invita con cualquier rol del catálogo, **admin incluido**, a quien tenga `advisorship.invite` (`:247-256`); el comentario lo declara a propósito. `UpdateMemberRolesHandler` (`UpdateMemberRoles.cs:28-80`) asigna cualquier rol con `advisorship.manage`. `CreateRoleHandler` y `UpdateRoleHandler` (`src/Modules/Authorization/Modules.Authorization.Application/RoleCommands.cs:126-206`) sólo exigen `advisorship.roles.manage` y que los permisos existan y no sean `operator.*` (`:46-96`): no comparan con los permisos de quien edita. Hoy sólo `admin` trae esos tres permisos (`QepServiceCollectionExtensions.cs:3656-3668`), así que el camino es un **rol custom**: un rol con `advisorship.invite` invita a alguien como admin, y uno con `advisorship.roles.manage` se edita a sí mismo y se da cualquier permiso del tenant. |

## 1. Qué y por qué

Un permiso fino tiene que conceder sólo lo que dice. Hoy, quien administra la disponibilidad de una agenda puede cambiarle el dueño,
y quien administra miembros o roles puede conceder más de lo que tiene. Este spec cierra el caso 1, deja documentado el caso 2 como
decisión del owner y deja el caso 3 como decisión abierta.

Criterios de aceptación (derivados de los casos):

- **CA-1.** `PUT /api/v1/tenants/{tenantId}/scheduling/resources/{id}` con un `memberId` **distinto** del guardado (otro miembro o
  `null`) responde `403 authorization.denied` a quien no tiene `scheduling.settings.manage`, aunque tenga `availability.manage`, el
  recurso esté en su alcance o tenga `agenda.read_all`. El recurso no cambia: ni el miembro, ni el nombre, ni la versión, y no queda
  auditoría.
- **CA-2.** El 403 de CA-1 sale antes que la validación del miembro: un `memberId` de otro tenant o inexistente, enviado por quien no
  tiene `settings.manage`, responde 403 y no `422 validation.failed`, para no decirle si ese miembro existe.
- **CA-3.** Con el mismo `memberId` guardado, quien tiene `availability.manage` sigue editando el nombre de su recurso (200), como hoy
  (`AProviderEditsTheDataOfItsOwnResourceButNotAnotherOne`).
- **CA-4.** Quien tiene `settings.manage` sigue cambiando el miembro de un recurso (200, `memberId` y `memberName` nuevos).
- **CA-5.** El caso 2 queda documentado como comportamiento deseado en `.claude/rules/soporte-formulario-publico.md` y junto al
  código (`LinkedCustomerAsync`), con la cita a la decisión del owner y al riesgo anotado, para que una revisión futura no lo vuelva a
  reportar como defecto. No cambia comportamiento.
- **CA-6.** El caso 3 no se implementa en esta rama: queda como decisión abierta del owner, con la pregunta y la recomendación.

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

  `structural` ya existe (`:146`). La comparación es la misma que decide `changed.Add("memberId")` (`:180`); conviene sacarla a una
  variable (`relinks`) y usarla en los dos lugares, para que el 403 y la auditoría no puedan discrepar.
- **Por qué 403 y no 422.** No es un dato mal escrito sino una acción que el permiso no concede; el repo responde
  `authorization.denied` en todo lo demás del módulo (`SchedulingAuthorization.Denied()`, `SchedulingAuthorization.cs:32-33`). Un 422
  con `errors.memberId` invitaría a la pantalla a marcar el input como si se pudiera corregir.
- **Por qué antes del If-Match y de la validación del miembro.** Así se comporta ya el chequeo de alcance (403 antes de 412). Y el
  orden protege CA-2: `ResourceMemberLink.EnsureAsync` dice «El miembro no existe en esta organización» o «Ese miembro ya atiende
  otro recurso», información que quien no puede re-vincular no necesita.
- **Contrato BFF.** El cuerpo no cambia: la pantalla reenvía el `memberId` guardado y eso pasa (la comparación es contra lo guardado,
  `ResourceMemberLink` ya usa el mismo criterio en `:31`). Hoy la única pantalla que edita recursos, `settings/scheduling.tsx` de
  `qep-frontend` (rama `develop`, verificado), sólo se abre con `scheduling.settings.manage` (`:58`), así que el 403 nuevo no lo ve
  ningún usuario de la consola: no hace falta tarjeta `[frontend]`.
- **Documentos.** El `<summary>` de `UpdateResourceHandler` (`Resources.cs:125-128`) y el de la clase de pruebas
  (`SchedulingResourcesApiTests.cs:10-13`) dicen hoy «el vínculo» para `availability.manage`: se corrigen. La fila del plan
  (`docs/superpowers/plans/2026-11-21-agenda-citas-backend.md:422`) se corrige a «datos de **su** recurso (el vínculo, sólo
  `settings.manage`)», porque ante discrepancia gana el código.

Alternativas descartadas:

- **Ignorar el `memberId` en silencio** cuando quien pide no tiene `settings.manage` (aplicar sólo el nombre). Es el camino corto: no
  rompe ninguna pantalla, pero un cliente que manda un cambio recibe 200 sin que el cambio ocurra, y eso es silenciar un error
  (`atajos.md`, «Silenciar errores»).
- **Partir el endpoint** en `PUT …/resources/{id}` (nombre, `availability.manage`) y `PUT …/resources/{id}/member` (vínculo,
  `settings.manage`), con su política cada uno. Es más limpio en la tabla de rutas, pero cambia el contrato que la pantalla ya usa y
  obliga a un despliegue conjunto con el frontend, sin ganar nada que el chequeo en el handler no dé.
- **Permiso nuevo** (`scheduling.resource.link`). No hace falta: el spec 2026-11-21 ya pone la estructura en `settings.manage`, y un
  permiso nuevo exige constante, política, `Shape`, plantilla y migración de datos de roles.

### Caso 2 — documentación (sin código de producción)

- Una viñeta en `.claude/rules/soporte-formulario-publico.md`: el vínculo automático por documento es decisión del owner (spec
  2026-11-14 §9.3), el riesgo de suplantación está aceptado y se corrige a mano por el asesor; un ticket anónimo nunca se vincula. No
  se «arregla» pidiendo verificación ni quitando el vínculo sin una decisión nueva del owner.
- El comentario de `LinkedCustomerAsync` (`FilePublicTicket.cs:600-601`) suma la cita al riesgo aceptado (§9.3, «Riesgo anotado»).

Alternativa descartada: **quitar el vínculo automático** o vincular sólo si además coincide el correo o el celular del cliente. Es un
cambio de producto sobre una regla `[owner]`; se ofrece como pregunta en «Decisiones abiertas» (D-2), no se implementa.

### Caso 3 — no se implementa (decisión abierta D-1)

La pieza que la recomendación usaría ya existe: `IRolePermissionChecker` (inyectado en `UpdateMemberRolesHandler`,
`UpdateMemberRoles.cs:32`) resuelve los permisos de un conjunto de roles, y `IExecutionContext.HasPermission` da los de quien pide.
El diseño concreto se escribe cuando el owner responda.

## Decisiones abiertas

**D-1 (caso 3) — ¿Quién puede conceder qué?** Hoy quien tiene `advisorship.invite` invita con cualquier rol (admin incluido), quien
tiene `advisorship.manage` asigna cualquier rol, y quien tiene `advisorship.roles.manage` crea o edita un rol con cualquier permiso del
tenant. Preguntas:

1. ¿Quién puede invitar o asignar el rol `admin`?
2. ¿Se aplica un techo de privilegios: nadie concede (invitando, asignando roles o editando un rol) un permiso que él mismo no tiene?

**Recomendación:** techo de privilegios en los cuatro caminos (`InviteMember`, `UpdateMemberRoles`, `CreateRole`, `UpdateRole`):
cada permiso que el rol concede, o que el rol editado gana, tiene que estar entre los permisos efectivos de quien pide; si no,
`403 authorization.denied` (o un código propio `authorization.role.exceeds_own_permissions` si la pantalla tiene que explicarlo; esa
elección queda para el spec de la decisión). Con eso `admin` sólo lo concede quien tiene todos los permisos de `admin`, es decir, otro
admin, sin una regla aparte para ese rol. Al quitar roles o permisos no se aplica techo (no concede nada), y el invariante del último
administrador sigue como está. Costo: cuatro handlers, sus pruebas de integración y, en la consola, deshabilitar los roles y permisos
que la persona no puede conceder (tarjeta `[frontend]`). Alternativa más barata: sólo «`admin` lo concede un admin» (una regla para un
rol); deja abierta la autoescalada por roles custom con `advisorship.roles.manage`, que es la mitad del caso.

**D-2 (caso 2, sólo si el owner quiere revisarlo) — ¿Se mantiene el vínculo automático por documento?** Hoy es su decisión del
2026-11-14 (§9.3) con el riesgo aceptado. **Recomendación:** mantenerlo y documentarlo (lo que hace esta rama); si se quiere bajar el
riesgo, la opción apropiada es vincular sólo cuando además coincide el correo o el celular del cliente guardado, y dejar los demás casos
como candidatos para el asesor. No se implementa sin respuesta.

## 3. Código a imitar

- **Re-chequeo de permiso en el handler con 403 de Scheduling:** el propio `UpdateResourceHandler`, `Resources.cs:146-161`
  (`structural`, alcance y `SchedulingAuthorization.Denied()`), y `Blocks.cs:57-64` (`EnsureInScope`).
- **Pruebas de permisos por API en Scheduling:** `SchedulingResourcesApiTests.AProviderEditsTheDataOfItsOwnResourceButNotAnotherOne`
  (`SchedulingResourcesApiTests.cs:151-171`): `SeedMemberAsync`, `tenant.Client(userId, permisos…)`, `PutAsync(…, ifMatch)`,
  `CodeOf(problem)`. Y `AProviderWithoutReadAllListsOnlyItsOwnResources` (`:173-190`) para el cliente con `AgendaReadAll`.
- **Que el rechazo no deje auditoría:** `SchedulingAuditApiTests.CountAsync` (`SchedulingAuditApiTests.cs:37-52`).
- **Regla documentada en `.claude/rules/`:** las viñetas de `soporte-formulario-publico.md` (por ejemplo la de `CK_tickets_anonymous`,
  `:83-85`): qué es, por qué, qué prueba lo amarra.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: **aislamiento de tenant en doble capa**, el handler revalida permiso y responde **403, nunca 404**.
- `CLAUDE.md` § Convenciones: **APIs como BFF**: el cuerpo del `PUT` no cambia; el motivo del 403 se escribe en el `<summary>` del
  handler.
- `CLAUDE.md` § Convenciones: **ningún status HTTP se arma a mano**; el 403 sale de `RequestForbiddenException`
  (`SchedulingAuthorization.Denied()`) por `ApiExceptionHandler`.
- `CLAUDE.md` § Convenciones: **un permiso nuevo = constante + política en `AddAuthorization`**. No aplica: no se crea permiso.
- `CLAUDE.md` § Convenciones: **422 con mapa `errors`** para texto libre. No aplica al cambio: no hay validación nueva; la del miembro
  (`SchedulingFieldErrors`) no se toca.
- `CLAUDE.md` § Reglas duras: **TDD** con RED antes que GREEN y evidencia literal; **no inventar** (rutas, permisos y códigos usados
  aquí existen: `authorization.denied`, `scheduling.settings.manage`, `scheduling.availability.manage`, `scheduling.agenda.read_all`).
- `CLAUDE.md` § Reglas duras: **la autoridad es el código**: se corrige la fila del plan 2026-11-21 y los `<summary>`.
- `CLAUDE.md` § Verificación: el implementador corre la integración **filtrada por nombre** y nunca el gate.
- `CLAUDE.md` § Gotchas: los `.cs` se editan con la herramienta de edición, nunca con `Set-Content` (mojibake en las tildes).
- `.claude/rules/soporte-formulario-publico.md`: «Un ticket anónimo no tiene cliente ni ninguna columna `requester_*`» (base del
  veredicto del caso 2).
- `.claude/rules/tenancy-y-servicios.md`: «Toda plantilla es un subconjunto de `admin`» y la regla de `RoleAssignability`; los usa D-1
  cuando se decida.
- Migraciones: ninguna; no aplica la regla del `Up`.

## 5. Archivos

Producción:

- `src/Modules/Scheduling/Modules.Scheduling.Application/Resources.cs` — `UpdateResourceHandler`: 403 al re-vincular sin
  `settings.manage`; `<summary>` corregido.
- `src/Modules/Support/Modules.Support.Application/Public/FilePublicTicket.cs` — sólo el comentario de `LinkedCustomerAsync`.

Pruebas:

- `tests/Modules/Scheduling/Modules.Scheduling.IntegrationTests/SchedulingResourcesApiTests.cs` — pruebas nuevas de CA-1, CA-2 y CA-4;
  `<summary>` de la clase corregido. Es también el **archivo de evidencia** (Evidencia: API).

Documentación:

- `.claude/rules/soporte-formulario-publico.md` — viñeta del caso 2.
- `docs/superpowers/plans/2026-11-21-agenda-citas-backend.md` — fila `:422` corregida.

No se tocan: `docs/estado.md` ni su registro (se actualizan en `develop` al mergear), ningún archivo de Tenancy ni de Authorization
(caso 3 abierto).

## 6. Pasos

Un solo bloque, un implementador. Cada paso es un commit.

1. **Caso 1, RED** (CA-1, CA-2). En `SchedulingResourcesApiTests.cs` escribe primero:
   - `AProviderCannotRelinkItsOwnResource`: el profesional (`AppointmentRead` + `AvailabilityManage`, sujeto = su usuario) dueño de un
     recurso vinculado a él manda `PUT` con el `memberId` de otro miembro del tenant, después con `memberId = null`, y después con el
     `memberId` de un miembro de **otro** tenant. Los tres: `403` y `CodeOf == "authorization.denied"` (el tercero, no `422`). Al final,
     `GET …/resources` con `tenant.Admin` muestra el recurso con el `memberId` original, el nombre original y `version == 1`.
   - `AManagerWhoSeesEveryAgendaCannotRelinkAResource`: cliente con `AppointmentRead`, `AvailabilityManage` y `AgendaReadAll`, sin
     `SettingsManage`, re-vincula un recurso de otra persona a un tercer miembro → `403 authorization.denied`; el recurso sigue igual.
   - Sin auditoría: en la primera prueba, la cuenta de `SchedulingAuditActions.ResourceUpdated` para ese recurso es 0 (imita
     `SchedulingAuditApiTests.CountAsync`, que llama a `CountAuditEntriesAsync` del harness).

   Corre `dotnet test tests/Modules/Scheduling/Modules.Scheduling.IntegrationTests --filter "FullyQualifiedName~CannotRelink"` con
   `-e DOCKER_HOST=npipe://./pipe/kiri`. RED esperado: las asserts de status (hoy responden 200, y 422 en el miembro ajeno). Guarda la
   salida literal.
2. **Caso 1, GREEN** (CA-1, CA-2, CA-3). En `UpdateResourceHandler` (`Resources.cs`): calcula `relinks = resource.MemberId !=
   request.MemberId` después del chequeo de alcance; si `!structural && relinks`, `throw SchedulingAuthorization.Denied()`, antes de
   `SchedulingIfMatch.EnsureVersion` y de `ResourceMemberLink.EnsureAsync`; usa `relinks` en el `changed.Add("memberId")`. Corrige el
   `<summary>` («el nombre lo edita también el dueño de ese recurso con `availability.manage`; el vínculo, sólo `settings.manage`»).
   Corre el mismo filtro (verde) y además
   `--filter "FullyQualifiedName~SchedulingResourcesApiTests"` (la clase entera, una vez al final del bloque) para ver CA-3 en
   `AProviderEditsTheDataOfItsOwnResourceButNotAnotherOne`.
3. **Caso 1, guarda de CA-4.** Escribe `AnAdministratorRelinksAResource`: con `tenant.Admin` (tiene `settings.manage`), un recurso
   vinculado a A pasa a B → `200`, `memberId == B`, `memberName` de B, `version == 2`. Esta prueba pasa desde el principio: es la
   guarda de que el paso 2 no cerró de más, y se dice así en el commit (no hay RED que mostrar). Corre el filtro
   `FullyQualifiedName~AnAdministratorRelinksAResource`.
4. **Documentos del caso 1.** Corrige el `<summary>` de `SchedulingResourcesApiTests` y la fila `:422` del plan 2026-11-21. Sin
   pruebas (sólo texto).
5. **Caso 2, documentación** (CA-5). Viñeta en `.claude/rules/soporte-formulario-publico.md` y comentario en `LinkedCustomerAsync`.
   Sin prueba nueva: el comportamiento ya lo amarra `OneMatchingCustomerIsLinkedAndTwoAreLeftAsCandidates`; el implementador comprueba
   que `dotnet build src/Api` sigue en verde después de tocar el comentario.

CA-6 no tiene paso: el caso 3 espera D-1.

## 7. Atajos prohibidos

- Ignorar el `memberId` en silencio para quien no tiene `settings.manage` (devolver 200 sin aplicar el cambio).
- Responder `422` con `errors.memberId` en vez de `403`, o `404` en cualquier caso.
- Poner el chequeo después de `ResourceMemberLink.EnsureAsync` o de `SchedulingIfMatch.EnsureVersion`: rompe CA-2 o deja ver un 412
  a quien no puede hacer el cambio.
- Mover la regla al agregado `Resource` o al endpoint (`RequireAuthorization` con `settings.manage` en todo el `PUT`): lo segundo le
  quita al profesional la edición del nombre (CA-3).
- Crear un permiso nuevo para el vínculo.
- Pruebas que simulen `IExecutionContext`, `ResourceScopeResolver` o el repositorio: las vecinas entran por la API con
  `tenant.Client(…)`, y así se hace.
- Tocar Tenancy o Authorization para el caso 3, o «arreglar» el caso 2 cambiando el vínculo, sin la respuesta del owner.
- Editar los `.cs` con `Get-Content`/`Set-Content` de PowerShell.

## 8. Lo que queda al criterio del implementador

- Los nombres exactos de las pruebas, siempre que digan qué pasa y queden bajo el filtro `CannotRelink` las de RED.
- Si la verificación «sin auditoría» va en `SchedulingResourcesApiTests` (copiando el helper) o en `SchedulingAuditApiTests`.
- El texto exacto de la viñeta, del comentario y de los `<summary>`, en español con tuteo.
- Si los pasos 3 y 4 van en un solo commit.
