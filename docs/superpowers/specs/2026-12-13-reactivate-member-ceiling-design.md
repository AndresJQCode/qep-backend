# ReactivateMember: el techo de privilegios sobre los roles que devuelve

Tarjeta: [backend] ReactivateMember: aplicar el techo de privilegios a los roles que devuelve
(<https://trello.com/c/FErGZzoG>). Origen: pendiente de <https://trello.com/c/gVKFHBu7> (merge `318313b19`, D-1 del spec
`2026-12-11-fine-grained-permissions-design.md`). Rama `feature/reactivate-member-ceiling`.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> `ReactivateMemberHandler` (`src/Modules/Tenancy/Modules.Tenancy.Application/ReactivateMember.cs`) reactiva un miembro con
> sus roles sin pasar por `PrivilegeCeiling`. Quien reactiva puede devolverle a otro permisos que él no tiene. Los otros cuatro
> caminos que conceden (invitar, asignar roles, crear y editar rol) ya lo aplican.
>
> Decisión: opción A
> - `PrivilegeCeiling.EnsureWithin(executionContext, <permisos efectivos de los roles que se devuelven>)` antes de reactivar.
> - Si se pasa: **403 `authorization.role.exceeds_own_permissions`** (mismo código de los otros caminos). Consecuencia
>   aceptada: no se puede reactivar a un admin sin serlo.
> - Pruebas: reactivar dentro del techo pasa; reactivar con un rol por encima da 403 y no cambia nada (ni membresía ni
>   auditoría).
> - Verificar en `qep-frontend` que la pantalla de miembros ya muestra ese código (lo agregó https://trello.com/c/8SjB3kwp
>   para los otros caminos). Si no lo cubre en reactivar, crear la tarjeta `[frontend]`.
>
> Descartadas: B (reactivar recortando roles en silencio), C (reactivar sin roles). Decisiones pendientes del owner: ninguna.

Verificado en el código (develop `fdcc1345e`): `ReactivateMemberHandler.HandleAsync` (`ReactivateMember.cs:41-77`) sólo
revisa tenant y `tenancy.advisorship.manage` (`EnsureAuthorized`) y llama `membership.Reactivate(now)`; no recibe
`IRolePermissionChecker` ni llama `PrivilegeCeiling`. Los otros caminos sí: `InviteMember.cs:63-65`,
`UpdateMemberRoles.cs:99-106` y `RoleCommands.cs` (Authorization).

Criterios de aceptación:

- **CA-1.** Reactivar una membresía `Suspended` cuyos roles conceden (permisos efectivos) sólo permisos que quien reactiva
  tiene: `200`, la fila vuelve `Active` (comportamiento de hoy, sin cambio).
- **CA-2.** Reactivar una membresía `Suspended` con algún rol cuyo permiso efectivo quien reactiva no tiene:
  `403 authorization.role.exceeds_own_permissions`, y no cambia nada: la membresía sigue `Suspended` con la misma `version`,
  sin entrada de auditoría `tenancy.membership.reactivated` ni evento `tenancy.membership-reactivated.v1` en el outbox.
- **CA-3.** Se miden **todos** los roles guardados de la membresía (reactivar los devuelve todos), con los permisos
  **efectivos** de hoy (`IRolePermissionChecker.EffectivePermissionsAsync`): un rol de un módulo apagado no cuenta, y un
  administrador reactiva a otro administrador.
- **CA-4.** Una membresía que no está `Suspended` sigue respondiendo `422 tenancy.membership.not_reactivatable`, aunque sus
  roles excedan el techo de quien pide (la pantalla trata ese código como fila desactualizada y recarga).
- **CA-5.** La pantalla de miembros de `qep-frontend` muestra el código al reactivar (verificado, ver §2 «Frontend»).

Prototipo: no aplica (no hay prototipo).
Necesidad: no aplica (no hay tarjeta de necesidad; la decisión del owner está en la tarjeta, opción A, 2026-12-13).
Evidencia: API (el endpoint `POST …/memberships/{id}/reactivate` gana una respuesta `403` con código nuevo para él).

## 2. Diseño

**Una pieza, en Application de Tenancy.** `ReactivateMemberHandler` (`Modules.Tenancy.Application`, patrón caso de uso CQ
propio, `ICommandHandler<ReactivateMemberCommand, MembershipListItemDto>`) recibe `IRolePermissionChecker` por constructor
(último parámetro, después de `MembershipPhoneReader phones`) y, después de cargar la membresía y antes de
`membership.Reactivate(now)`, mide el techo:

```csharp
// Spec 2026-12-13: reactivar devuelve todos los roles guardados, así que el techo los mide enteros, con sus permisos
// efectivos de hoy (como invitar). Sólo sobre una suspendida: cualquier otro estado sigue siendo el 422
// tenancy.membership.not_reactivatable del dominio, que la pantalla lee como fila desactualizada.
if (membership.State == MembershipState.Suspended)
{
    PrivilegeCeiling.EnsureWithin(
        executionContext,
        await rolePermissionChecker.EffectivePermissionsAsync(command.TenantId, membership.Roles, cancellationToken));
}
```

- **Regla y código:** `PrivilegeCeiling.EnsureWithin` (`PrivilegeCeiling.cs:20`) lanza `RequestForbiddenException` con
  `PrivilegeCeiling.ExceedsOwnPermissions`; `ApiExceptionHandler.cs:200` la mapea a 403. No se arma status a mano ni se copia
  la regla.
- **Permisos efectivos, no crudos:** es lo que usan invitar y asignar (regla `tenancy-y-servicios.md`, «Techo de
  privilegios»): máscara de módulos y sin `operator.*`. Con los crudos un admin no podría reactivar a otro admin.
- **Todos los roles, no un diff:** asignar mide sólo lo agregado porque el miembro ya tenía el resto activo; una membresía
  suspendida no concede nada hoy (sus claims se resuelven sólo desde una activa), así que todo lo que devuelve es concesión.
- **Orden:** `EnsureAuthorized` (403 `authorization.denied`) → cargar tenant y membresía (404) → techo (403 del techo, sólo si
  `Suspended`) → `Reactivate` (422 si no está suspendida, inalcanzable desde el techo por la guarda) → auditoría, outbox, bumps
  y guardado. El rechazo ocurre antes de mutar el agregado, de auditar, de escribir el outbox y de subir la versión de acceso:
  nada que deshacer.
- **Sin cambio de DI:** `TenancyRegistration.cs:117-119` registra el handler por tipo; el contenedor resuelve el parámetro
  nuevo (`IRolePermissionChecker` ya lo consumen `InviteMemberHandler` y `UpdateMemberRolesHandler`).
- **Sin cambio de endpoint:** `MembershipEndpoints.cs:56-61` ya declara `ProducesProblem(403)`.
- **Documentación del techo:** el `<remarks>` de `PrivilegeCeiling` y la regla «Techo de privilegios» de
  `.claude/rules/tenancy-y-servicios.md` dicen «cuatro caminos»; pasan a nombrar también reactivar (con permisos efectivos y
  todos los roles). El `<remarks>` de `ReactivateMemberHandler` gana una línea sobre el techo.

**Otros caminos que devuelven permisos, revisados:**

- Re-invitar una membresía `Removed`/`Expired` (`InviteMember.cs:147-214`, `Membership.Reinvite`) usa `command.Roles`, que ya
  pasaron por el techo en `InviteMember.cs:63-65`. Cubierto.
- Aceptar una invitación (`MembershipActivationService`) activa roles que el techo midió al invitar. Cubierto.
- `ChangeTenantStatus` reactiva el **tenant** (consola del operador), no membresías. Fuera del alcance.
- Roles custom editados mientras la membresía estaba suspendida: se miden con su contenido de hoy (el checker lee el
  catálogo del tenant al reactivar), que es lo que la reactivación devuelve. Cubierto por CA-3.

**Concurrencia:** `memberships.version` es token de concurrencia (`TenancyDbContext.cs:387-389`); un `PUT …/roles` que cambie
los roles de la suspendida en paralelo con la reactivación hace que uno de los dos guarde y el otro salga
`412 concurrency.conflict` (`TenancyUnitOfWork.cs:85-91`), así que no se reactiva con roles distintos de los medidos. Queda la
carrera con la edición de un rol custom entre la medición y el commit: quien edita el rol pasa por su propio techo, así que no
concede nada que él no tenga; es el mismo residuo que ya acepta invitar. No se agrega candado.

**Frontend (CA-5), verificado leyendo `qep-frontend` en `develop` (`c81276c8`):** `reactivateMember`
(`src/features/memberships/services/memberships.api.ts:372-380`) falla por `handleManageFailure`
(`src/features/memberships/hooks/use-memberships.ts:244-256`), que pasa por `describeMembershipFailure`; su rama `403` reconoce
el código con `isPrivilegeCeilingError` (`memberships.api.ts:483-491`, `src/lib/privilege-ceiling.ts`) y muestra «No puedes
darle un rol con permisos que tú no tienes. Quita ese rol o pídeselo a alguien que tenga esos permisos.», sin recargar.
Cubierto: **no se crea tarjeta `[frontend]`**. Observación para el owner, no bloqueante: el texto habla de «darle un rol», no
de reactivar; sigue siendo accionable (quitar el rol por `PUT …/roles` no pasa por el techo y luego reactivar pasa).

Alternativas descartadas:

- B (reactivar recortando en silencio los roles que exceden) y C (reactivar sin roles): descartadas por el owner en la tarjeta.
- **Camino corto:** comparar a mano `HasPermission` contra el catálogo crudo dentro del handler: copia la regla fuera de
  `PrivilegeCeiling`/`EffectivePermissions` (la regla del repo lo prohíbe) y con permisos crudos un admin no reactivaría a otro.
- Medir el techo sin la guarda de estado: una membresía activa con roles por encima daría 403 en vez del 422
  `not_reactivatable`, que el frontend usa para recargar una fila vieja (`STALE_ROW_CODES`).
- Llamar `membership.Reactivate` primero y medir después: muta el agregado y emite el evento antes de un rechazo; los
  handlers vecinos validan antes de mutar (`UpdateMemberRoles.cs:68-150`).
- Agregar `If-Match` a reactivar: inventa una precondición que el endpoint no tiene (comentario de `MembershipEndpoints.cs:54-55`)
  y no hace falta por el token de concurrencia.

## 3. Código a imitar

- Llamada al techo con permisos efectivos: `src/Modules/Tenancy/Modules.Tenancy.Application/InviteMember.cs:62-65`.
- Inyección de `IRolePermissionChecker` en un handler de membresía:
  `src/Modules/Tenancy/Modules.Tenancy.Application/UpdateMemberRoles.cs:28-42`.
- Pruebas de integración del techo (cliente con `X-Permissions`, `CreateRoleAsync`, `InviteAsync`, `AssertExceedsAsync`,
  `CountAsync`, `ApiEvidence.WriteAsync`): `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/PrivilegeCeilingApiTests.cs`
  (en especial `InvitingWithARoleThatGrantsAPermissionTheInviterLacksIs403` y
  `AddingARoleThatGrantsAPermissionTheManagerLacksIs403`).
- Dejar una membresía en `Suspended` por SQL: `MembershipApiTests.SetStateAsync`
  (`tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/MembershipApiTests.cs:1244`).
- Doble de `IRolePermissionChecker` en unitarias: `NoManagerRoles` en
  `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantAccessVersionBumpTests.cs:161-170`.

## 4. Reglas del repo que aplican

- `.claude/rules/tenancy-y-servicios.md`, «Techo de privilegios»: la regla vive en `PrivilegeCeiling`/`EffectivePermissions`;
  al conceder roles a una membresía se miden permisos **efectivos**; la prueba declara permisos en `X-Permissions`
  (`StubPermissions.Admin`) y **no se cambia el default del stub**.
- `CLAUDE.md` § Convenciones: «Aislamiento de tenant, doble capa» (el handler sigue revalidando antes de tocar el
  repositorio); «Ningún status HTTP se arma a mano en un handler» (mapeo central en `src/Api/ApiExceptionHandler.cs`);
  «Auditoría y outbox en la misma transacción» y «una prueba que verifica sólo el status HTTP deja pasar el efecto que importa»
  (CA-2 afirma membresía, auditoría y outbox).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (el código y el status ya existen); commits
  conventional con `Session:` y `Co-Authored-By:`; editar `.cs` con la herramienta de edición, nunca con
  `Set-Content`/`Out-File`.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador corre build, unitarias e integración **filtrada por el
  nombre de sus pruebas** (`--filter "FullyQualifiedName~PrivilegeCeilingApiTests.Reactivat"`), nunca el gate; corridas de
  Testcontainers una a la vez, con `-e DOCKER_HOST=npipe://./pipe/kiri` en Windows.
- `CLAUDE.md` § «Un subagente en un worktree arranca con el cwd en el checkout principal»: rutas absolutas del worktree y
  `Set-Location` en cada llamada.
- `CLAUDE.md` § «Cómo se escriben los mensajes»: comentarios y documentación en español colombiano, tuteando.
- Sin migración: no aplica la regla del `Up`.

## 5. Archivos

- `src/Modules/Tenancy/Modules.Tenancy.Application/ReactivateMember.cs` (modificar): parámetro
  `IRolePermissionChecker rolePermissionChecker` al final del constructor primario; bloque del techo de §2 entre
  `MembershipLoader.LoadAsync` y `var now`; una línea en el `<remarks>` sobre el techo.
- `src/Modules/Tenancy/Modules.Tenancy.Application/PrivilegeCeiling.cs` (modificar): el `<remarks>` nombra reactivar entre los
  caminos que conceden.
- `.claude/rules/tenancy-y-servicios.md` (modificar): la regla «Techo de privilegios» suma reactivar (permisos efectivos,
  todos los roles, sólo una suspendida) y nombra las pruebas nuevas.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/PrivilegeCeilingApiTests.cs` (modificar): las tres pruebas de §6 y
  los helpers `SuspendAsync(QepApiFactory factory, Guid membershipId)` (SQL `UPDATE tenancy.memberships SET state =
  'Suspended' WHERE id = @id`, sobre `factory.ConnectionString`) y `ReactivateUrl(Guid membershipId)`; `MembershipPayload`
  suma `string State`.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantAccessVersionBumpTests.cs` (modificar): `new NoManagerRoles()` como
  último argumento de `new ReactivateMemberHandler(...)` en `ReactivatingAMemberBumpsTheTenantVersionBeforeAndAfterSaving`
  (sólo para que compile; `EffectivePermissionsAsync` devuelve `[]`, que pasa el techo).

## 6. Pasos

Un solo bloque, un implementador. Cada paso es un commit.

**Paso 1 — RED (integración, filtrada).** En `PrivilegeCeilingApiTests`, con los helpers de §5, escribe:

1. `ReactivatingAMemberWithARoleThatGrantsAPermissionTheManagerLacksIs403` (CA-2): admin crea `config`
   (`TenancyPermissions.SettingsUpdate`), invita con `["config"]`, `SuspendAsync`; un cliente con
   `AdvisorshipManage` y `AdvisorshipRead` hace `POST {MembershipsUrl}/{id}/reactivate` sin cuerpo. Afirma
   `AssertExceedsAsync`; por `GET {MembershipsUrl}?state=suspended` la fila sigue `Suspended` con la `Version` leída antes de
   reactivar (léela con el mismo `GET` tras `SuspendAsync`); `CountAsync` = 0 en `audit.entries` con
   `action = 'tenancy.membership.reactivated' AND resource_id = @value` (id de la membresía como texto) y = 0 en
   `platform.outbox_messages` con `event_name = 'tenancy.membership-reactivated.v1' AND payload::text LIKE @value`
   (`%{id}%`). Deja `ApiEvidence.WriteAsync("Techo_reactivar_con_rol_que_excede_403.json", request, null, response)`.
2. `ReactivatingAMemberWhoseRolesTheManagerHoldsIsAllowed` (CA-1, CA-3): admin crea `lectura`
   (`TenancyPermissions.AdvisorshipRead`), invita con `["lectura"]`, `SuspendAsync`; el mismo cliente
   (`AdvisorshipManage`, `AdvisorshipRead`) reactiva. Afirma `200` y `State == "Active"` en la respuesta. Deja
   `ApiEvidence.WriteAsync("Techo_reactivar_dentro_del_techo_200.json", request, null, response)`.
3. `ReactivatingAMemberThatIsNotSuspendedKeepsTheNotReactivatable422` (CA-4): admin crea `config`, invita con `["config"]`
   (queda `Invited`, sin suspender); el cliente sin `SettingsUpdate` reactiva. Afirma `422` y
   `code == "tenancy.membership.not_reactivatable"`.

Corre `dotnet test tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests --filter
"FullyQualifiedName~PrivilegeCeilingApiTests.Reactivat" -e DOCKER_HOST=npipe://./pipe/kiri`. RED esperado: la 1 falla con
`200` en vez de `403`; la 2 y la 3 pasan (caracterizan lo que no debe cambiar). Guarda la salida literal. Commit
`test(tenancy): cover the privilege ceiling when reactivating a member`.

**Paso 2 — GREEN.** Cambia `ReactivateMemberHandler` como en §2 y agrega `new NoManagerRoles()` en
`TenantAccessVersionBumpTests`. Corre `dotnet build src/Api/Api.csproj`, las unitarias
`dotnet test tests/Modules/Tenancy/Modules.Tenancy.UnitTests --filter "FullyQualifiedName~TenantAccessVersionBumpTests"` y la
misma integración filtrada del paso 1: las tres en verde. Corre también, filtradas, las de reactivar que ya existían
(`--filter "FullyQualifiedName~MembershipApiTests.Reactivate|FullyQualifiedName~CachedAuthorizationTests.ReactivatingAMemberGrantsImmediately"`):
usan clientes con `StubPermissions.Admin`, así que deben seguir verdes. Commit
`fix(tenancy): apply the privilege ceiling to the roles a reactivation returns`.

**Paso 3 — documentación.** `<remarks>` de `PrivilegeCeiling` y la regla de `.claude/rules/tenancy-y-servicios.md` (§5).
Commit `docs(tenancy): name reactivation among the privilege ceiling paths`. `docs/estado.md` no se toca en la rama.

Cobertura: CA-1 → prueba 2; CA-2 → prueba 1; CA-3 → pruebas 1 y 2 (roles custom medidos por permisos efectivos) más el
caso admin que ya cubre `AnAdministratorInvitesAnotherAdministrator` con el mismo checker; CA-4 → prueba 3; CA-5 → verificado
en §2, sin código.

Evidencia (contrato de `qcode-dev-ai/docs/evidencia.md`; `ApiEvidence.WriteAsync` ya escribe `prueba`, `peticion` y
`respuesta` en `TestResults/evidencia/` bajo la raíz del worktree):

- `Techo_reactivar_con_rol_que_excede_403.json` — la deja `ReactivatingAMemberWithARoleThatGrantsAPermissionTheManagerLacksIs403`.
- `Techo_reactivar_dentro_del_techo_200.json` — la deja `ReactivatingAMemberWhoseRolesTheManagerHoldsIsAllowed`.

## 7. Atajos prohibidos

- Evidencia tomada a mano (un `curl` o un JSON escrito por el agente): sólo la que dejan las pruebas con `ApiEvidence`.
- Datos reales en un `.json`: sólo datos de seed (correos `invitee-…@example.com`, tenant y roles creados por la prueba).
- Copiar la comparación de permisos en el handler en vez de `PrivilegeCeiling.EnsureWithin`, o medir con permisos crudos
  (`AnyGrantsAsync`, catálogo) en vez de `EffectivePermissionsAsync`.
- Lanzar `RequestForbiddenException` a mano con el literal del código: el código sale de `PrivilegeCeiling`.
- Cambiar el default del stub de permisos o dar `StubPermissions.Admin` al cliente que debe fallar.
- Una prueba de CA-2 que sólo mire el status: tiene que afirmar membresía, auditoría y outbox.
- Medir el techo sólo sobre un diff de roles, o quitar la guarda de estado para simplificar (rompe CA-4).
- Simular `IRolePermissionChecker` en una prueba nueva para forzar el 403: las pruebas nuevas van por la API real
  (el doble `NoManagerRoles` sólo se toca para que compile la prueba vieja).
- Correr el gate o la clase de integración completa desde el implementador.

## 8. Lo que queda al criterio del implementador

- Los nombres exactos de los helpers de prueba (`SuspendAsync`, `ReactivateUrl`) y si `MembershipPayload` suma `State` o se
  usa un record aparte.
- Leer la `version` previa por `GET ?state=suspended` (recomendado) o por SQL, siempre que la afirmación de CA-2 compare
  antes contra después.
- La redacción de los comentarios y del `<remarks>`, en español colombiano y tuteando.
